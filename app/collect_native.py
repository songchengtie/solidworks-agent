"""Explicit CLI-only bridge. Planning never opens SolidWorks. No hand-crafted command strings."""

import subprocess
from contextlib import closing

import engine
import snapshot as snap


def collect(home, job, path, config="", execute=False, single=False):
    from swplan import EXE, check_id

    check_id(job)
    file = path.resolve(strict=True)
    ext = file.suffix.lower()
    snap.ensure(ext in (".sldprt", ".sldasm") and file.is_file(), "请选择一个原生零件或装配")
    if single:
        snap.ensure(ext == ".sldprt", "--single 仅用于独立零件")
        stage = home / "single" / job
        dest = stage / "input" / file.name
        raw = file.read_bytes()
        proof = snap.encode({"path": str(file), "sha256": snap.sha(raw)})
        if not stage.exists():
            dest.parent.mkdir(parents=True, exist_ok=False)
            with dest.open("xb") as out:
                out.write(raw)
            (stage / "origin.json").write_text(proof, encoding="utf8")
        snap.ensure(
            (stage / "origin.json").read_text(encoding="utf8") == proof
            and list(dest.parent.iterdir()) == [dest]
            and dest.read_bytes() == raw,
            "暂存与原件不一致，请换任务号",
        )
        file = dest
    args = [str(EXE), "trace", job, str(file), "--diagnostic", "--json"]
    if ext == ".sldasm":
        args.extend(["--all-loaded", "--mates"])
    if config:
        args.extend(["--config", config])

    def call(argv):
        child = subprocess.run(argv, stdout=subprocess.PIPE, check=False)
        result = snap.unjson(child.stdout)
        snap.ensure(child.returncode == 0, result.get("error") or result.get("state"))
        return result

    pre = call([*args, "--plan"])
    snap.ensure(pre["planned_writes"] == [] and pre["steps"] == ["trace"], "预检发现非只读步骤")
    if not execute:
        return {"executed": False, "plan": pre, "next": "显式加 --execute 才提交独立 SW 只读采集"}
    out = home / "sessions" / (job + ".sqlite")
    out.parent.mkdir(parents=True, exist_ok=True)
    result = call(args)
    snap.ensure(
        result.get("state") == "succeeded" and result.get("hash") == pre["sha256"],
        "预检后输入变化或运行失败，请核任务",
    )
    if not out.exists():
        snap.build(out, [job])
    with closing(snap.connect(out)) as db:
        snap.ensure(list(engine.sources(db)) == [job], "会话库已被其他任务使用")
        return {
            "executed": True,
            "db": str(out),
            "job": job,
            "checks": engine.checks(db, job, current=True, limit=2),
            "next_args": ["--db", str(out), "find", "--include-risk"],
        }
