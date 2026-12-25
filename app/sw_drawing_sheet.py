"""Native 2D GB engineering drawing CLI (`drawing_sheet`).

Generates standard 1st-angle views, sections, auto-dimensions, assembly BOM tables,
auto-balloons, technical notes, and exports SLDDRW / PDF / DWG / DXF with zero pywin32.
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
DEFAULT_GB_A4 = Path(r"C:\ProgramData\SOLIDWORKS\SOLIDWORKS 2024\templates\gb_a4.drwdot")


def _run_manifest(manifest_path: Path, execute: bool) -> int:
    verb = "run" if execute else "plan"
    proc = subprocess.run([str(EXE), verb, str(manifest_path), "--json"], check=False)
    return proc.returncode


def _cmd_spec(verb: str, spec_path: Path) -> int:
    spec = json.loads(spec_path.read_text(encoding="utf-8-sig"))
    job = Job(spec["id"], spec["source"], engine=spec.get("engine"), notes=spec.get("notes", "native 2D drawing"))
    job.drawing_sheet(
        spec["file"],
        spec["template"],
        config=spec.get("config", ""),
        sheet_scale=spec.get("sheet_scale", "auto"),
        first_angle=spec.get("first_angle", True),
        font=spec.get("font", "仿宋"),
        views=spec.get("views", ()),
        auto_dimensions=spec.get("auto_dimensions"),
        bom=spec.get("bom"),
        notes=spec.get("notes", ()),
        formats=spec.get("formats", ("slddrw", "pdf")),
        out_dir=spec.get("out_dir", ""),
        rebuild=spec.get("rebuild", "auto"),
        strip_dxf_watermark=spec.get("strip_dxf_watermark", True),
    )
    out = spec_path.with_suffix(".plan.json")
    out.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(out, verb == "run")


def _cmd_quick(argv: list[str]) -> int:
    p = argparse.ArgumentParser(prog="swjob.cmd sheet quick")
    p.add_argument("id")
    p.add_argument("path", type=Path)
    p.add_argument("--config", default="")
    p.add_argument("--template", default=str(DEFAULT_GB_A3), help="GB .drwdot 模板绝对路径")
    p.add_argument("--formats", default="slddrw,pdf", help="逗号分隔: slddrw,pdf,dwg,dxf")
    p.add_argument("--bom", action="store_true", help="装配图插入明细栏与自动序号")
    p.add_argument("--no-auto-dims", action="store_true", help="禁用自动导入模型尺寸")
    p.add_argument("--out", default="", help="输出目录")
    p.add_argument("--engine", default=None)
    p.add_argument("--execute", action="store_true")
    args = p.parse_args(argv)
    target = args.path.resolve(strict=True)
    formats = [x.strip() for x in args.formats.split(",") if x.strip()]
    bom_cfg = {"enabled": True, "auto_balloons": True} if args.bom else None
    job = Job(check_id(args.id), target.parent, engine=args.engine, notes="quick 2D drawing")
    job.drawing_sheet(
        target.name,
        args.template,
        config=args.config,
        formats=formats,
        auto_dimensions=False if args.no_auto_dims else None,
        bom=bom_cfg,
        out_dir=args.out,
    )
    plan_dir = Path(tempfile.gettempdir()) / "swjob-sheet-plans"
    plan_dir.mkdir(parents=True, exist_ok=True)
    plan_path = plan_dir / f"{args.id}.plan.json"
    plan_path.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return _run_manifest(plan_path, args.execute)


def main(argv: list[str]) -> int:
    if len(argv) >= 2 and argv[1].lower() == "sheet":
        argv = [argv[0], *argv[2:]]
    if len(argv) >= 2 and argv[1] == "quick":
        return _cmd_quick(argv[2:])
    if len(argv) == 3 and argv[1] in ("plan", "run"):
        return _cmd_spec(argv[1], Path(argv[2]))
    print(
        "用法:\n"
        "  swjob.cmd sheet plan|run SPEC.json\n"
        "  swjob.cmd sheet quick ID FILE.SLDPRT|SLDASM [--template gb_a3.drwdot] [--formats slddrw,pdf,dwg] [--bom] [--out DIR] [--execute]",
        file=sys.stderr,
    )
    return 0 if (len(argv) >= 2 and argv[1] in ("-h", "--help", "help")) else 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
