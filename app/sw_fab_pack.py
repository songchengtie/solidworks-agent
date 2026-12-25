"""Native Robotics Team Fabrication Package CLI (`fab_pack`).

Single-session read-only batch output by material/manufacturing rules:
  - CNC Aluminum / Steel -> STEP (+ optional GB 2D engineering drawing PDF/SLDDRW)
  - Carbon / FR4 Plates  -> 1:1 largest-face DXF (education watermark stripped)
  - 3D Printed Parts     -> STL
  - COTS / Fasteners     -> BOM summary only
  - Full BOM CSV (UTF-8 BOM) + fab_manifest.json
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
DEFAULT_GB_A3 = Path(r"C:\ProgramData\SOLIDWORKS\SOLIDWORKS 2024\templates\gb_a3.drwdot")


def _run_manifest(manifest_path: Path, execute: bool) -> int:
    verb = "run" if execute else "plan"
    proc = subprocess.run([str(EXE), verb, str(manifest_path), "--json"], check=False)
    return proc.returncode


def _cmd_spec(verb: str, spec_path: Path) -> int:
    spec = json.loads(spec_path.read_text(encoding="utf-8-sig"))
    job = Job(spec["id"], spec["source"], engine=spec.get("engine"), notes=spec.get("notes", "native fab pack"))
    job.fab_pack(
        spec["file"],
        config=spec.get("config", ""),
        out_dir=spec.get("out_dir", ""),
        drawing_template=spec.get("drawing_template", ""),
        generate_drawings=spec.get("generate_drawings", False),
        strip_dxf_watermark=spec.get("strip_dxf_watermark", True),
        bom_csv=spec.get("bom_csv", True),
        rebuild=spec.get("rebuild", "auto"),
        include_patterns=spec.get("include_patterns", ()),
        exclude_patterns=spec.get("exclude_patterns", ()),
        max_parts=spec.get("max_parts"),
        font=spec.get("font", "仿宋"),
    )
    out = spec_path.with_suffix(".plan.json")
    out.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(out, verb == "run")


def _cmd_quick(argv: list[str]) -> int:
    p = argparse.ArgumentParser(prog="swjob.cmd fab-pack quick")
    p.add_argument("id")
    p.add_argument("path", type=Path)
    p.add_argument("--config", default="")
    p.add_argument("--out", required=True, help="战队加工包输出目录")
    p.add_argument("--drawings", action="store_true", help="为 CNC 铝件/钢件自动生成 GB 工程图 PDF+SLDDRW")
    p.add_argument("--template", default=str(DEFAULT_GB_A3), help="GB .drwdot 模板路径")
    p.add_argument("--max-parts", type=int, default=None, help="最多导出的非标件数量上限")
    p.add_argument("--engine", default=None)
    p.add_argument("--execute", action="store_true")
    args = p.parse_args(argv)
    target = args.path.resolve(strict=True)
    job = Job(check_id(args.id), target.parent, engine=args.engine, notes="quick fab pack")
    job.fab_pack(
        target.name,
        config=args.config,
        out_dir=args.out,
        drawing_template=args.template if args.drawings else "",
        generate_drawings=args.drawings,
        max_parts=args.max_parts,
    )
    plan_dir = Path(tempfile.gettempdir()) / "swjob-fab-plans"
    plan_dir.mkdir(parents=True, exist_ok=True)
    plan_path = plan_dir / f"{args.id}.plan.json"
    plan_path.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(plan_path, args.execute)


def main(argv: list[str]) -> int:
    if len(argv) >= 2 and argv[1].lower() in ("fab-pack", "fab_pack"):
        argv = [argv[0], *argv[2:]]
    if len(argv) >= 2 and argv[1] == "quick":
        return _cmd_quick(argv[2:])
    if len(argv) == 3 and argv[1] in ("plan", "run"):
        return _cmd_spec(argv[1], Path(argv[2]))
    print(
        "用法:\n"
        "  swjob.cmd fab-pack plan|run SPEC.json\n"
        "  swjob.cmd fab-pack quick ID ASM.SLDASM --out DIR [--drawings] [--template gb_a3.drwdot] [--max-parts N] [--execute]",
        file=sys.stderr,
    )
    return 0 if (len(argv) >= 2 and argv[1] in ("-h", "--help", "help")) else 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
