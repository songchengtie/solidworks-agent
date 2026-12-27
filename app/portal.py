"""SwModel v1.0.0 (unified). Single app/ directory and single swjob.exe."""

import argparse
import json
from pathlib import Path
import runpy
import sys

HERE = Path(__file__).resolve().parent
VERSION = "1.0.0"
HELPTEXT = """SwModel v1.0.0   统一脚手架（建模、装配、感知、增量失效、改型）
  swmodel.cmd step-check JOB [--step 1] [--file FILE.STEP] [--snapshot ASM_JOB]  复读 STEP，可核对位姿
  swmodel.cmd asm list [--text 名称] [--compatible-only]
  swmodel.cmd asm summary JOB
  swmodel.cmd asm review JOB [ID] [--scope occurrence|file|config]        模块及外部邻件汇总
  swmodel.cmd asm find JOB [关键词] [--file FILE] [--config CONFIG] [--kind assembly] [--parent ID] [--direct]
  swmodel.cmd asm focus JOB ID               位置、复用次数与直接配合
  swmodel.cmd asm mate JOB MATE_ID           单个端点的面、特征与轴线
  swmodel.cmd asm impact JOB ID [--scope file|config|occurrence] [--show uses|interfaces|neighbours|branches|spatial|excluded]
  swmodel.cmd asm path JOB FROM TO           仅查有效配合链
  swmodel.cmd asm nearby JOB ID [--within 5] [--parent ID]   按包围盒间隙下界筛候选
  swmodel.cmd asm nearby JOB --box X0 Y0 Z0 X1 Y1 Z1
  swmodel.cmd asm pairs JOB [ID [OTHER]]     只读已测实体对
  swmodel.cmd asm candidates JOB [--scope ID] [--other ID] [--direct] [--coverage all|unmeasured|blocked|unknown|review|classified] [--scan-only]    空间范围筛查
  swmodel.cmd asm clashes JOB [--instance ID] [--uncertain --scope cross|within|all]   整装干涉证据
  swmodel.cmd asm clashes JOB --regions [--instance ID --other ID] [--scope cross|within|all]   逐区形心与体积
  swmodel.cmd asm shapes JOB [--execute]     原生圆柱与显示网格
  swmodel.cmd asm collect JOB [--pair ID OTHER ...] [--execute]   一次启动做整装扫描、几何和可选测距
  swmodel.cmd asm shape-link JOB SHAPE_JOB   同源同姿态检查后登记几何
  swmodel.cmd asm cylinders JOB ID [--role bore|outer] [--diameter 3.2]
  swmodel.cmd asm fits JOB ID [--scope file|config|occurrence] [--other ID] [--band 1] [--order gap|axial]
  swmodel.cmd asm scan JOB [--execute]       整装 SW 静态干涉检测
  swmodel.cmd asm scan-link JOB CLASH_JOB    核验并挂接同一姿态的已测干涉
  swmodel.cmd asm issues JOB [--kind sketch_failures|mate|axial_gap|reference|mobile|bounds|shapes]
  swmodel.cmd asm refs JOB [FILE | --instance ID] [--direction incoming|outgoing|both] [--record-config CFG]
      [--state InContext|OutOfContext|Dangling|Broken|Locked|Unknown|review] 按文件查特征外部引用
  swmodel.cmd asm explore JOB --out FILE.html  离线点选、查邻件与复制 AI 查询命令
  swmodel.cmd asm render JOB --out FILE.png [--instance ID] [--highlight ID] [--direction iso] [--mode context] [--around 20]
  swmodel.cmd asm pick JOB X Y [--instance ID] [--highlight ID] [--direction iso] [--mode context] [--around 20]
  点选与出图使用相同参数，原图 1720×1180 左上为 (0,0)。绘图区 x=22..1293，y=100..1093。
  方向 iso / reverse / front / back / top / bottom / left / right。默认 isolated 只看选择，context 加邻件，xray 淡化遮挡物。
  swmodel.cmd asm view JOB --out FILE.png [--instance ID] [--around 40] [--highlight ID]
  swmodel.cmd asm diff BEFORE AFTER [--show instances|mates|references|overlaps|excluded|pairs]
  swmodel.cmd asm invalidate BEFORE AFTER       增量缓存失效计划
  swmodel.cmd asm verify JOB                 复核源与采集文件
  swmodel.cmd asm preflight-report JOB [FILE.SLDASM] [--kind missing|missing_configuration|ambiguous|indirect|duplicates]  核验预检结果并查看同名候选
  swmodel.cmd asm preflight JOB SOURCE_DIR FILE.SLDASM [FILE2.SLDASM ...] [--stored-configs] [--execute]  按总装所在目录查缺件，可选只读大型设计审阅查保存的配置
  swmodel.cmd asm capture JOB SOURCE_DIR FILE.SLDASM CONFIG [--execute]
  swmodel.cmd asm capture-incremental JOB BASE_JOB SOURCE_DIR [--rebuild auto|full|none] [--execute]
  swmodel.cmd asm register JOB               登记本版已完成的全量采集
  swmodel.cmd asm measure JOB ID OTHER [OTHER ...] [--execute]
  swmodel.cmd asm measure JOB --pair ID OTHER [--pair ID OTHER ...] [--execute]
  swmodel.cmd asm link JOB PAIRS_JOB         核查并挂接已完成的测距记录
  swmodel.cmd serve [--assembly-only | --allow-recipe LEARN_ID]   默认只读，--assembly-only 仅暴露装配查询
  swmodel.cmd feedback [--job JOB] [--pr] [--out FILE]          生成脱敏 Issue/PR 草稿（不启动 SW，不自动提交）
  Issue: https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md
  PR:    https://github.com/songchengtie/solidworks-agent/compare
  用 --offset 0 --limit 8 翻页。asm 列表 1 至 40 条。其他命令请查各自的 --help。
  asm find 搜索会命中完整路径，找模块请加 --kind assembly。
  空间坐标用总装 mm。测量与采集默认只写清单和校验。
  examples / recipes / describe / adapt / clash / learn / make / result / context / diagnose
  原改型命令已合并到 app/entry.py，用各命令 --help 查看参数。"""


class Parser(argparse.ArgumentParser):
    def error(self, msg):
        raise ValueError(msg)


def main(argv):
    if not argv or argv[0] in ("-h", "--help") or argv in (["asm"], ["asm", "-h"], ["asm", "--help"]):
        print(HELPTEXT)
        return
    if argv[0] == "step-check":
        import swai
        return swai.main(argv)
    if argv[0] == "feedback":
        sys.path.insert(0, str(HERE))
        import feedback

        raise SystemExit(feedback.run_cli(argv[1:]))
    if argv[0] not in ("asm", "serve"):
        sys.path.insert(0, str(HERE))
        runpy.run_path(str(HERE / "entry.py"), run_name="__main__")
        return
    import server6 as api
    import records6 as db

    if argv[0] == "serve":
        p = Parser(prog="swmodel.cmd serve", allow_abbrev=False)
        mode = p.add_mutually_exclusive_group()
        mode.add_argument("--allow-recipe", action="append")
        mode.add_argument("--assembly-only", action="store_true")
        options = p.parse_args(argv[1:])
        return api.serve(options.allow_recipe, options.assembly_only)
    cmd = argv[1]
    p = Parser(prog="swmodel.cmd asm " + cmd, allow_abbrev=False)
    if cmd not in ("list", "diff", "invalidate"):
        p.add_argument("job")
    if cmd in (
        "list",
        "summary",
        "review",
        "pick",
        "cylinders",
        "fits",
        "find",
        "focus",
        "impact",
        "path",
        "nearby",
        "pairs",
        "issues",
        "refs",
        "preflight-report",
        "diff",
        "clashes",
        "candidates",
    ):
        p.add_argument("--offset", type=int, default=0)
        p.add_argument("--limit", type=int, default=8, help="每页 1 至 40 条，默认 8")
    if cmd == "list":
        p.add_argument("--text", default="")
        p.add_argument("--compatible-only", action="store_true")
    if cmd in ("find", "nearby"):
        p.add_argument("--parent", default="root")
    if cmd in ("focus", "impact"):
        p.add_argument("instance")
    if cmd == "review":
        p.add_argument("instance", nargs="?", default="root")
        p.add_argument("--scope", default="file")
    elif cmd == "find":
        p.add_argument("text", nargs="?", default="", help="关键词在路径、文件和配置中按子串查找")
        p.add_argument("--file", help="精确文件名，带目录时匹配完整相对路径，忽略大小写")
        p.add_argument("--config", help="精确配置名，区分大小写")
        p.add_argument("--kind", default="all")
        p.add_argument("--direct", action="store_true")
    elif cmd == "mate":
        p.add_argument("mate")
    elif cmd == "impact":
        p.add_argument("--scope", default="file")
        p.add_argument("--show", default="interfaces")
    elif cmd == "path":
        p.add_argument("source")
        p.add_argument("target")
    elif cmd == "nearby":
        p.add_argument("instance", nargs="?", default="")
        p.add_argument("--box", dest="box_mm", type=float, nargs=6)
        p.add_argument("--within", dest="within_mm", type=float, default=0.0,
                       help="包围盒间隙下界的上限（毫米）。候选的实体实测距离可能更大，用 pairs 复核。")
    elif cmd == "candidates":
        p.add_argument("--scope", default="root")
        p.add_argument("--other", default="")
        p.add_argument("--direct", action="store_true")
        p.add_argument("--coverage", default="all", help="用 unmeasured 查可补测候选，blocked 查无法测量原因")
        p.add_argument("--scan-only", action="store_true", help="只列整装已报告交叠且局部无记录的空间候选")
    elif cmd == "clashes":
        p.add_argument("--instance", default="root")
        p.add_argument("--regions", action="store_true")
        p.add_argument("--other", default="")
        p.add_argument("--scope", default="all")
        p.add_argument("--uncertain", action="store_true")
    elif cmd == "shapes":
        import shape6

        p.add_argument("--execute", action="store_true")
        return shape6.run(**vars(p.parse_args(argv[2:])))
    elif cmd == "shape-link":
        import shape6

        p.add_argument("key")
        return shape6.register(**vars(p.parse_args(argv[2:])))
    elif cmd == "cylinders":
        p.add_argument("instance")
        p.add_argument("--role", default="all")
        p.add_argument("--diameter", dest="diameter_mm", type=float)
    elif cmd == "fits":
        p.add_argument("instance")
        p.add_argument("--scope", default="file")
        p.add_argument("--other", default="")
        p.add_argument("--band", dest="band_mm", type=float, default=1.0)
        p.add_argument("--order", default="gap")
    elif cmd == "scan":
        p.add_argument("--execute", action="store_true")
        return api.clash6.run(**vars(p.parse_args(argv[2:])))
    elif cmd == "scan-link":
        p.add_argument("report")
        args = p.parse_args(argv[2:])
        return api.clash6.register(args.job, args.report)
    elif cmd == "issues":
        p.add_argument("--kind", default="")
    elif cmd == "refs":
        p.add_argument("file", nargs="?", default="")
        p.add_argument("--instance", default="")
        p.add_argument("--direction", default="both")
        p.add_argument("--record-config", default="")
        p.add_argument("--state", default="")
    elif cmd == "pairs":
        p.add_argument("instance", nargs="?", default="")
        p.add_argument("other", nargs="?", default="")
    elif cmd == "diff":
        p.add_argument("before")
        p.add_argument("after")
        p.add_argument("--show", default="instances", help="instances、mates、references、overlaps、excluded（整装排除路径和两侧原因）或 pairs（局部实测和待核项，默认实例页附配对计数）")
    elif cmd == "invalidate":
        p.add_argument("before")
        p.add_argument("after")
    elif cmd == "explore":
        p.add_argument("--out", type=Path, required=True)
        args = p.parse_args(argv[2:])
        from explorer6 import export

        return export(db.opened(args.job), args.out)
    elif cmd == "pick":
        p.add_argument("x", type=int)
        p.add_argument("y", type=int)
        p.add_argument("--instance", default="root")
        p.add_argument("--highlight", default="")
        p.add_argument("--around", type=float, dest="around_mm", default=20.0)
        p.add_argument("--mode", default="isolated")
        p.add_argument("--direction", default="iso")
    elif cmd in ("view", "render"):
        p.add_argument("--out", type=Path, required=True)
        p.add_argument("--instance", default="root")
        p.add_argument("--around", type=float, default=40.0 if cmd == "view" else 20.0)
        if cmd == "render":
            p.add_argument("--mode", default="isolated")
            p.add_argument("--direction", default="iso")
        p.add_argument("--highlight", default="")
        args = p.parse_args(argv[2:])
        if args.out.suffix.lower() != ".png":
            raise ValueError("输出需为新的 PNG 文件")
        view = db.opened(args.job)
        if cmd == "render":
            from render6 import draw

            raw = draw(view, args.instance, args.highlight, args.direction, args.mode, args.around)
        else:
            from diagram6 import draw

            raw = draw(view, args.instance, args.around, args.highlight)
        with args.out.open("xb") as f:
            f.write(raw)
        return view.result(png=str(args.out.resolve()), bytes=len(raw))
    elif cmd == "preflight-report":
        p.add_argument("file", nargs="?", default="")
        p.add_argument("--kind", default="")
        return api.assembly_preflight_report(**vars(p.parse_args(argv[2:])))
    elif cmd == "preflight":
        p.add_argument("source")
        p.add_argument("files", nargs="+")
        p.add_argument("--stored-configs", action="store_true", help="额外用大型设计审阅打开总装，读取保存的配置")
        p.add_argument("--execute", action="store_true")
        return db.preflight(**vars(p.parse_args(argv[2:])))
    elif cmd == "capture":
        p.add_argument("source")
        p.add_argument("file")
        p.add_argument("config")
        p.add_argument("--execute", action="store_true")
        return db.capture(**vars(p.parse_args(argv[2:])))
    elif cmd == "capture-incremental":
        p.add_argument("base_job")
        p.add_argument("source")
        p.add_argument("--rebuild", default="auto", choices=["auto", "full", "none"])
        p.add_argument("--execute", action="store_true")
        return db.capture_incremental(**vars(p.parse_args(argv[2:])))
    elif cmd == "collect":
        import geometry6

        p.add_argument("--pair", dest="requests", action="append", nargs=2, metavar=("ID", "OTHER"),
                       help="可重复指定最多 48 对已解析的零件，省略时只做整装干涉和几何采集")
        p.add_argument("--execute", action="store_true", help="执行核验通过的计划，默认只列计划")
        return geometry6.run(**vars(p.parse_args(argv[2:])))
    elif cmd == "measure":
        p.add_argument("ids", nargs="*")
        p.add_argument("--pair", action="append", nargs=2)
        p.add_argument("--execute", action="store_true")
        args = p.parse_args(argv[2:])
        if args.ids and args.pair or not args.pair and len(args.ids) < 2:
            raise ValueError("给出两个以上实例，或用 --pair 分别指定")
        rows = args.pair or [(args.ids[0], x) for x in args.ids[1:]]
        return api.pairs6.measure(args.job, rows, args.execute)
    elif cmd == "link":
        p.add_argument("report")
        args = p.parse_args(argv[2:])
        return api.pairs6.link_report(args.job, args.report)
    elif cmd == "register":
        return db.register(p.parse_args(argv[2:]).job)
    functions = {f.__name__.removeprefix("assembly_"): f for f in api.TOOLS}
    if cmd not in functions:
        raise ValueError("未知子命令。用 swmodel.cmd asm --help 查用法")
    return functions[cmd](**vars(p.parse_args(argv[2:])))


def display(obj):
    print(json.dumps(obj, ensure_ascii=False, allow_nan=False, separators=(",", ":")))


if __name__ == "__main__":
    try:
        result = main(sys.argv[1:])
        if result is not None:
            display(dict(result, ok=True, version=VERSION))
    except Exception as exc:
        detail = exc.args[0] if exc.args and isinstance(exc.args[0], dict) else str(exc)
        payload = dict(ok=False, version=VERSION, error=dict(code=type(exc).__name__, detail=detail))
        try:
            sys.path.insert(0, str(HERE))
            import feedback

            if feedback.should_suggest_feedback(exc):
                hint = feedback.build_feedback_hint(command=" ".join(sys.argv[1:]))
                payload["feedback"] = hint
                print(feedback.stderr_hint(hint), file=sys.stderr)
        except Exception:
            pass
        display(payload)
        sys.exit(2)
