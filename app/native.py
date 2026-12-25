"""Pinned input -> isolated SwJob trial. Never connect to a user's SW session."""

import os
import sys
from contextlib import closing
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import swai
import snapshot as snap
import engine
from evidence import editable
from snapshot import ensure, sha, encode, unjson

HOME = Path(os.environ.get("SWMODEL_HOME", os.path.join(os.environ.get("LOCALAPPDATA", "."), "SwJob", "model"))).resolve()
VERSION = "0.5.0"


def native_server_env():
    """Supply missing Windows directories in this opt-in stdio process only. Never import arbitrary environment values."""
    if os.name != "nt":
        return []
    keys = {
        "ProgramFiles": "PROGRAM_FILES",
        "ProgramFiles(x86)": "PROGRAM_FILESX86",
        "CommonProgramFiles": "PROGRAM_FILES_COMMON",
        "CommonProgramFiles(x86)": "PROGRAM_FILES_COMMONX86",
        "ProgramW6432": "PROGRAM_FILES",
        "CommonProgramW6432": "PROGRAM_FILES_COMMON",
        "ProgramData": "COMMON_APPDATA",
        "ALLUSERSPROFILE": "COMMON_APPDATA",
        "windir": "WINDOWS",
    }
    added = []
    if any(k not in os.environ for k in keys):
        from win32com.shell import shell, shellcon

        for name, csidl in keys.items():
            if name not in os.environ:
                folder = shell.SHGetFolderPath(0, getattr(shellcon, "CSIDL_" + csidl), 0, 0)
                if folder and Path(folder).is_dir():
                    os.environ[name] = folder
                    added.append(name)
    if "COMSPEC" not in os.environ and "windir" in os.environ:
        path = Path(os.environ["windir"]) / "System32" / "cmd.exe"
        if path.is_file():
            os.environ["COMSPEC"] = str(path)
            added.append("COMSPEC")
    if "TMP" not in os.environ and os.environ.get("TEMP"):
        os.environ["TMP"] = os.environ["TEMP"]
        added.append("TMP")
    return added


def write_once(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    if not path.exists():
        with path.open("xb") as f:
            f.write(data)
    ensure(not path.is_symlink() and path.read_bytes() == data, "已存在不同内容，拒绝覆盖 " + str(path))


def fingerprint(data):
    return sha(encode(data).encode("utf8"))


def source(doc_id, current=True):
    with closing(snap.connect(swai.DB)) as db:
        key, profile = engine.resolve(db, doc_id)
        ensure(
            not profile["assembly"] and not profile["concerns"] and profile["configs"] == [key["config"]],
            "只处理无已知风险的单配置外置原生零件。请先查 swai.cmd inspect-doc " + doc_id,
        )
        if current:
            details = engine.current_doc(db, doc_id)
        else:
            details = engine.inspect_doc(db, doc_id)
        info = details["source"]
        dims = engine.rows(db, "items", key["job"], key["file"], key["config"], "dimensions")
        if current:
            # Never use unverified dimensions outside an inspect page to drive a write.
            st, folder, _ = snap.state(key["job"])
            trace = snap.load(st, folder, info["trace"])
            (r,) = [r for r in trace["records"] if (r["file"], r["config"]) == (key["file"], key["config"])]
            ensure(
                encode(dims) == encode([dict(d, config=key["config"]) for d in r["dimensions"]]),
                "尺寸索引变化",
            )
        drivers = [
            dict(name=d["name"], mm=d["value"], owner=d["owner"]["name"])
            for d in dims
            if editable(d) and d["unit"] == "mm" and d["value"] > 0
        ]
        ensure(drivers and len({x["name"] for x in drivers}) == len(drivers), "无法唯一定位驱动长度")
        return dict(
            **key,
            path=info["path"],
            sha256=info["sha256"],
            trace_sha=info["trace_sha"],
            sketches=len(profile["methods"]),
            drivers=drivers,
        )


def prepare(src, seed):
    path = Path(src["path"])
    ensure(path.name == src["file"] and path.suffix.lower() == ".sldprt", "来源路径不符")
    raw = path.read_bytes()
    ensure(sha(raw) == src["sha256"], "原件发生变化，需重新采集")
    target = HOME / "inputs" / seed
    write_once(target / path.name, raw)
    ensure(list(target.iterdir()) == [target / path.name], "输入目录混入其他文件")
    return target


def run(job, expected, initial_hash):
    from swplan import command

    path = HOME / "plans" / (job.data["id"] + ".json")
    pre = job.submit(path)
    ensure(
        not pre["exit_code"] and pre["planned_writes"] == expected and pre["cold_reopen"] == bool(expected),
        pre.get("error", "写入范围异常"),
    )
    result = job.submit(path, execute=True)
    ensure(
        not result["exit_code"] and result.get("state") == "succeeded",
        dict(job=job.data["id"], error=result.get("error")),
    )
    brief = command("brief", job.data["id"])
    ensure(
        brief["model_exit"] == "clean"
        and result["hash"] == pre["sha256"]
        and result["changed"] == expected,
        "退出、清单或写入范围不符",
    )
    if expected:
        ensure(brief["verification"] == "verified" and brief["reopen_exit"] == "clean", "冷复开未通过")
    folder = Path(brief["records"])
    ensure(snap.load(result, folder, "request.json") == job.data, "请求不符")
    ensure(
        snap.load(result, folder, "input.json") == {job.data["steps"][0]["file"]: initial_hash},
        "输入摘要不符",
    )
    snap.validate(job.data["id"], 1)
    return result, folder


def cold_check(state, folder):
    name = "verify/checked-1.json"
    raw = (folder / name).read_bytes()
    ensure(sha(raw) == state["record_hashes"][name], "冷复开记录摘要变化")
    return unjson(raw)


def trials_for(src, selected=None):
    from swplan import change

    selected = sorted(selected or [d["name"] for d in src["drivers"]])
    ensure(
        1 <= len(selected) <= 40 and len(set(selected)) == len(selected),
        "每次探测 1 到 40 个不同的长度尺寸",
    )
    trials = []
    for d in src["drivers"]:
        if d["name"] in selected:
            value = d["mm"]
            to = round(value + min(0.1, value * 0.02), 6)
            ensure(to - value > 1e-5, "尺寸过小，超出当前探测精度")
            trials.append(change(d["name"], value, to))
    ensure(len(trials) == len(selected), "含未知、只读、链接或非长度参数")
    return trials


def probe_job(src, selected=None, readonly=False):
    from swplan import Job

    trials = trials_for(src, selected)
    tag = "learn-" + fingerprint([VERSION, src, trials])[:20]
    if readonly:
        ensure((HOME / "inputs" / tag).is_dir(), "尚未学过此参考与参数组合，请先 learn --execute")
    return (
        Job(tag, HOME / "inputs" / tag if readonly else prepare(src, tag))
        .part(src["file"], src["config"], trials=trials)
        .trace(src["file"], config=src["config"])
    )


def measured(tag):
    from swplan import check_id
    from policy import constraints

    check_id(tag)
    ensure(tag.startswith(("learn-", "post-")), "需要 learn 或 post 任务号")
    t, _, _, inputs = snap.verified_trace(tag)
    st, folder, _ = snap.state(tag)
    probe = snap.load(st, folder, "part-1.json")
    (rec,) = t["records"]
    ensure(
        not probe["commit"]
        and probe["source_sha256"] == inputs[t["file"]] == rec["sha256"]
        and t["rebuilt"]
        and t["totals"]["issues"] == 0
        and t["totals"]["undefined"] == 0
        and t["totals"]["fixed_relations"] == 0
        and t["totals"]["feature_errors"] == 0
        and constraints(t)["sketch_gate"] == "observed_3"
        and not rec["references"]
        and rec["configurations"] == [rec["config"]] == [probe["initial"]["config"]]
        and sorted(s["name"] for s in rec["sketches"])
        == sorted(s["name"] for s in probe["initial"]["sketch_data"]),
        "独立探测的配置、草图、外部引用或重建有异常",
    )
    return probe


def feature_steps(tag, model):
    """Read native order and dependencies from the verified part, including absorbed sketches."""
    from evidence import ref

    state, folder, _ = snap.state(tag)
    (record,) = snap.load(state, folder, "trace-2.json")["records"]
    sketches = {ref(s): s for s in record["sketches"]}
    tested = {r["name"]: r for r in model["responses"]}
    steps = []
    for f in record["features"]:
        dims = [d for d in record["dimensions"] if ref(d.get("owner")) == ref(f)]
        if not (dims or ref(f) in sketches or f.get("parents") or f.get("children")):
            continue
        if f["kind"] in ("RefPlane", "OriginProfileFeature", "RefAxis", "RefPoint") and not dims:
            continue
        row = dict(
            feature=f["name"],
            kind=f.get("native_kind", f["kind"]),
            suppressed=f["suppressed"],
            parents=[x["name"] for x in f.get("parents") or []],
            dimensions=[
                dict(
                    name=d["name"],
                    value=d["value"],
                    unit=d["unit"],
                    tested=d["name"] in tested,
                    role=tested.get(d["name"], {}).get("role"),
                )
                for d in dims
            ],
        )
        if ref(f) in sketches:
            s = sketches[ref(f)]
            row.update(
                owner=(s.get("owner") or {}).get("name"),
                status=s["status"],
                fixed=s["fixed"],
                relations={rel["kind"]: rel["count"] for rel in s["relations"]},
            )
        steps.append(row)
    ensure(
        sum("status" in s for s in steps) == len(sketches)
        and set(tested) == {d["name"] for step in steps for d in step["dimensions"] if d["tested"]},
        "特征归属不完整",
    )
    return steps
