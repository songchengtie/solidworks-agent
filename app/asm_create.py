"""Prepare and run a small native assembly manifest.

The manifest is intentionally explicit.  Parts are opened with OpenDoc6 before
the in-process runner calls AddComponents3, and mates use the same measured face
bindings as the larger assembly operation.  This keeps the old AddComponent4
COM fallback out of the supported path.
"""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


def _pose(value):
    if value is None:
        return [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]
    if not isinstance(value, list) or len(value) != 12 or not all(isinstance(x, (int, float)) for x in value):
        raise ValueError("pose 必须是 12 个数的行向量变换")
    return value


def make(spec: dict) -> dict:
    required = ("id", "file", "template", "parts")
    missing = [k for k in required if k not in spec]
    if missing:
        raise ValueError("缺少字段 " + ", ".join(missing))
    template = Path(spec["template"]).resolve()
    if template.suffix.lower() != ".asmdot" or not template.is_file():
        raise ValueError("template 必须是存在的 .asmdot")
    output = Path(spec["file"])
    if output.is_absolute() or output.name != str(output):
        raise ValueError("file 必须是任务工作目录内的单层文件名")
    parts = spec["parts"]
    if not isinstance(parts, list) or not parts:
        raise ValueError("parts 必须是非空数组")
    rows = []
    keys = set()
    for i, raw in enumerate(parts):
        if not isinstance(raw, dict) or not raw.get("file") or not raw.get("key"):
            raise ValueError(f"parts[{i}] 需要 file 和 key")
        key = raw["key"]
        if key.casefold() in keys:
            raise ValueError(f"parts[{i}] key 重复")
        keys.add(key.casefold())
        item = {"file": raw["file"], "key": key, "config": raw.get("config", spec.get("config", "默认")),
                "pose": _pose(raw.get("pose"))}
        if "fixed" in raw:
            item["fixed"] = bool(raw["fixed"])
        rows.append(item)
    mates = spec.get("mates", [])
    if not isinstance(mates, list):
        raise ValueError("mates 必须是数组")
    after = spec.get("after", {"components": len(rows), "mates": len(mates)})
    return {
        "schema": 1,
        "id": spec["id"], "engine": spec.get("engine", "inproc"),
        "source": str(Path(spec.get("source", template.parent)).resolve()),
        "units": "mm-deg",
        "steps": [{
            "op": "assembly_create", "file": output.as_posix(), "template": str(template),
            "template_sha256": hashlib.sha256(template.read_bytes()).hexdigest(),
            "config": spec.get("config", ""), "parts": rows, "mates": mates,
            "defined": spec.get("defined", []), "after": after, "scan": bool(spec.get("scan", False)),
        }],
        "notes": "OpenDoc6 + AddComponents3 minimal assembly. AddComponent4 is not used.",
    }


def _scan_job_id(job: str) -> str:
    """Keep the read-only evidence job distinct from the write job."""
    suffix = "-trace"
    candidate = job + suffix
    if len(candidate) <= 64:
        return candidate
    digest = hashlib.sha256(job.encode("utf-8")).hexdigest()[:10]
    return job[: 64 - len(suffix) - len(digest) - 1] + suffix + "-" + digest


def _json_line(raw: str) -> dict:
    for line in reversed(raw.splitlines()):
        line = line.strip()
        if not line:
            continue
        try:
            value = json.loads(line)
        except json.JSONDecodeError:
            continue
        if isinstance(value, dict):
            return value
    raise RuntimeError("swmodel 没有返回 JSON 结果")


def _prepare_scan_source(job: str, file_name: str) -> Path:
    """Copy the sealed build work to an independent read-only input directory."""
    home = Path(os.environ.get("SWJOB_HOME") or (Path(os.environ["LOCALAPPDATA"]) / "SwJob")).resolve()
    state_path = home / "jobs" / job / "state.json"
    if not state_path.is_file():
        raise RuntimeError("找不到建装任务状态，无法准备整装扫描输入")
    state = json.loads(state_path.read_text(encoding="utf-8-sig"))
    work = Path(state.get("work", "")).resolve()
    if not work.is_dir():
        raise RuntimeError("建装任务没有可复核的工作副本")
    target = Path(tempfile.mkdtemp(prefix="swjob-asm-scan-"))
    for item in work.iterdir():
        if item.is_file() and item.suffix.lower() in {".sldprt", ".sldasm", ".slddrw"}:
            shutil.copy2(item, target / item.name)
    if not (target / file_name).is_file():
        raise RuntimeError("建装工作副本缺少总装文件，无法执行整装扫描")
    return target


def _run_scan(spec: dict) -> None:
    """Create a trace, plan a clash scan, execute it in isolation, and link it."""
    root = Path(__file__).parents[1]
    scan_source = _prepare_scan_source(spec["id"], spec["file"])
    config = spec.get("config") or "默认"
    trace_job = _scan_job_id(spec["id"])
    trace_plan = scan_source.parent / (trace_job + ".trace.plan.json")
    trace_manifest = {
        "schema": 1,
        "id": trace_job,
        "engine": "inproc",
        "source": str(scan_source),
        "units": "mm-deg",
        "steps": [{
            "op": "trace",
            "file": spec["file"],
            "config": config,
            "all_loaded": True,
            "diagnostic": True,
            "mates": True,
            "display": False,
        }],
    }
    trace_plan.write_text(json.dumps(trace_manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    trace_exe = Path(__file__).parent / "bin" / "swjob.exe"
    clash_exe = trace_exe
    swmodel = root / "swmodel.cmd"
    subprocess.run([str(trace_exe), "run", str(trace_plan)], check=True)
    subprocess.run([str(swmodel), "asm", "register", trace_job], check=True)

    # Plan through the portal so its pinned clash key and legacy flags remain
    # authoritative.  Execute that plan with the unified swjob.exe binary.
    planned = subprocess.run(
        [str(swmodel), "asm", "scan", trace_job],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    plan_result = _json_line(planned.stdout)
    clash_job = plan_result.get("id")
    if plan_result.get("mode") != "plan" or not isinstance(clash_job, str):
        raise RuntimeError("整装扫描没有生成新的只读计划")
    asm_home = Path(os.environ.get("SWASM_HOME") or os.path.join(os.environ.get("LOCALAPPDATA", "."), "SwJob", "asm")).resolve()
    clash_plan = asm_home / "plans" / (clash_job + ".json")
    if not clash_plan.is_file():
        raise RuntimeError("找不到整装扫描计划")
    subprocess.run([str(clash_exe), "run", str(clash_plan)], check=True)
    subprocess.run([str(swmodel), "asm", "scan-link", trace_job, clash_job], check=True)


def main(argv):
    if len(argv) >= 2 and argv[1].lower() == "assembly":
        argv = [argv[0], *argv[2:]]
    if len(argv) != 3 or argv[1] not in ("plan", "run"):
        raise SystemExit("用法: assembly.py plan|run SPEC.json")
    spec_path = Path(argv[2])
    spec = json.loads(spec_path.read_text(encoding="utf-8"))
    manifest = make(spec)
    out = spec_path.with_suffix(".plan.json")
    out.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"manifest": str(out.resolve()), "state": "planned", "execute": argv[1] == "run"}, ensure_ascii=False))
    if argv[1] == "run":
        exe = Path(__file__).parent / "bin" / "swjob.exe"
        subprocess.run([str(exe), "run", str(out)], check=True)
        if bool(spec.get("scan", False)):
            _run_scan(spec)


if __name__ == "__main__":
    main(sys.argv)
