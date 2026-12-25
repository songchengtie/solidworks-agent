"""Native custom property reader/writer CLI. Runs behind swjob.exe without pywin32."""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

from swplan import Job, check_id

EXE = Path(__file__).resolve().parent / "bin" / "swjob.exe"


def _parse_kv(items: list[str]) -> list[dict]:
    out = []
    for raw in items:
        if "=" not in raw:
            raise ValueError(f"属性赋值须为 KEY=VALUE 格式: {raw}")
        k, v = raw.split("=", 1)
        if not k.strip():
            raise ValueError(f"属性名不能为空: {raw}")
        out.append({"name": k.strip(), "value": v, "type": 30})
    return out


def main(argv: list[str]) -> int:
    if len(argv) >= 2 and argv[1].lower() == "props":
        argv = [argv[0], *argv[2:]]
    p = argparse.ArgumentParser(
        prog="swjob.cmd props",
        description="读取或修改 SolidWorks 零件/装配自定义属性（默认只预检，加 --execute 才启动 SW；set 会自动冷复开验证）。",
        epilog="示例: swjob.cmd props set my-props01 Model.SLDASM 代号=ASM-01 备注=test --config 默认 --execute",
    )
    p.add_argument("action", choices=("read", "set"))
    p.add_argument("id")
    p.add_argument("path", type=Path)
    p.add_argument("pairs", nargs="*", help="KEY=VALUE（仅 set 使用，默认文本类型 type=30）")
    p.add_argument("--config", default="", help="打开模型使用的配置名")
    p.add_argument("--prop-config", default="", help="目标自定义属性页：留空为文档级自定义，填配置名为配置特定")
    p.add_argument("--delete", action="append", default=[], help="要删除的属性名（可重复）")
    p.add_argument("--engine", default=None)
    p.add_argument("--execute", action="store_true", help="真正执行 SW 任务（不加则只预检计划）")
    args = p.parse_args(argv[1:])

    target = args.path.resolve(strict=True)
    edits = _parse_kv(args.pairs) if args.action == "set" else []
    deletes = args.delete if args.action == "set" else []
    if args.action == "set" and not edits and not deletes:
        raise SystemExit("set 模式至少需要一个 KEY=VALUE 或 --delete KEY")
    job = Job(check_id(args.id), target.parent, engine=args.engine, notes=f"props {args.action}")
    job.props(target.name, config=args.config, prop_config=args.prop_config, edits=edits, delete=deletes)
    plan_dir = Path(tempfile.gettempdir()) / "swjob-props-plans"
    plan_dir.mkdir(parents=True, exist_ok=True)
    plan_path = plan_dir / f"{args.id}.plan.json"
    plan_path.write_text(json.dumps(job.data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    verb = "run" if args.execute else "plan"
    return subprocess.run([str(EXE), verb, str(plan_path), "--json"], check=False).returncode


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
