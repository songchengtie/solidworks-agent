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

from companion import read_json


def make(spec: dict) -> dict:
    return read_json("manifest", "assembly", payload=spec)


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
    try:
        manifest = make(spec)
    except ValueError as exc:
        print(json.dumps({"state": "rejected", "error": {"message": str(exc)}}, ensure_ascii=False))
        raise SystemExit(2) from None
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
