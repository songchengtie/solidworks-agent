"""Native export CLI (STEP / STL / DXF / PDF / PNG views & sections / Mass / BOM).

Runs behind swjob.exe with isolated copies and ASCII temp export paths. No pywin32.
"""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

from swplan import Job, check_id

EXE = Path(__file__).resolve().parent / "bin" / "swjob.exe"


def _run_manifest(manifest_path: Path, execute: bool) -> int:
    verb = "run" if execute else "plan"
    proc = subprocess.run([str(EXE), verb, str(manifest_path), "--json"], check=False)
    return proc.returncode


def _cmd_spec(verb: str, spec_path: Path) -> int:
    spec = json.loads(spec_path.read_text(encoding="utf-8-sig"))
    job = Job(spec["id"], spec["source"], engine=spec.get("engine"), notes=spec.get("notes", "native export"))
    job.export(
        spec["file"],
        config=spec.get("config", ""),
        formats=spec.get("formats", ()),
        views=spec.get("views", ()),
        parts=spec.get("parts", ()),
        out_dir=spec.get("out_dir", ""),
        rebuild=spec.get("rebuild", ""),
        strip_dxf_watermark=spec.get("strip_dxf_watermark"),
    )
    out = spec_path.with_suffix(".plan.json")
    out.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(out, verb == "run")


def _cmd_quick(argv: list[str]) -> int:
    p = argparse.ArgumentParser(prog="swjob.cmd export quick")
    p.add_argument("id")
    p.add_argument("path", type=Path)
    p.add_argument("--config", default="")
    p.add_argument("--formats", default="mass", help="逗号分隔: step,stl,dxf,pdf,mass,bom")
    p.add_argument("--views", default="", help="逗号分隔视图: iso,front,back,left,right,top,bottom")
    p.add_argument("--out", default="", help="导出副本的目标目录")
    p.add_argument("--rebuild", default="", choices=["", "full", "auto", "none"], help="重建模式（默认 auto）")
    p.add_argument("--no-strip-dxf-watermark", action="store_true", help="保留 DXF 中的 TEXT/MTEXT 实体")
    p.add_argument("--engine", default=None)
    p.add_argument("--execute", action="store_true")
    args = p.parse_args(argv)
    target = args.path.resolve(strict=True)
    formats = [x.strip() for x in args.formats.split(",") if x.strip()]
    views = [{"name": f"{target.stem}_{v.strip()}", "view": v.strip()} for v in args.views.split(",") if v.strip()]
    job = Job(check_id(args.id), target.parent, engine=args.engine, notes="quick export")
    job.export(
        target.name,
        config=args.config,
        formats=formats,
        views=views,
        out_dir=args.out,
        rebuild=args.rebuild,
        strip_dxf_watermark=False if args.no_strip_dxf_watermark else None,
    )
    plan_dir = Path(tempfile.gettempdir()) / "swjob-export-plans"
    plan_dir.mkdir(parents=True, exist_ok=True)
    plan_path = plan_dir / f"{args.id}.plan.json"
    plan_path.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(plan_path, args.execute)


def main(argv: list[str]) -> int:
    if len(argv) >= 2 and argv[1].lower() == "export":
        argv = [argv[0], *argv[2:]]
    if len(argv) >= 2 and argv[1] == "quick":
        return _cmd_quick(argv[2:])
    if len(argv) == 3 and argv[1] in ("plan", "run"):
        return _cmd_spec(argv[1], Path(argv[2]))
    print(
        "用法:\n"
        "  swjob.cmd export plan|run SPEC.json\n"
        "  swjob.cmd export quick ID FILE.SLDASM|SLDPRT [--config CFG] [--formats step,stl,dxf,pdf,mass,bom] [--views iso,front] [--out DIR] [--execute]\n"
        "说明: mass/bom 数据写入任务报告 export-1.json（传 --out 时同时输出 mass.json/bom.json）；高质量离线装配渲染请用 swmodel.cmd asm render。",
        file=sys.stderr,
    )
    return 0 if (len(argv) >= 2 and argv[1] in ("-h", "--help", "help")) else 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
