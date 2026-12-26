"""SwModel CLI and Python entry. Help and the bundled examples require only the standard library."""

import argparse
import json
import sys
from typing import Any
import examples as demo


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise ValueError(message)


def adapt(
    recipe: str,
    targets: dict[str, Any],
    read: bool = False,
    diagnose: bool = False,
    check_interference: bool = False,
):
    """Predict or re-read an existing record. Only the explicit CLI and scoped MCP paths can submit."""
    import swengine

    return swengine.adapt(
        recipe, targets, read=read, diagnose=diagnose, check_interference=check_interference
    )


def encode(data):
    return json.dumps(data, ensure_ascii=False, sort_keys=True, allow_nan=False, separators=(",", ":"))


def main():
    cmd = sys.argv[1] if len(sys.argv) > 1 else ""
    if cmd in ("", "-h", "--help"):
        print("SwModel v1.0.0  使用 recipes → describe → adapt 生成及验证原生副本。")
        print("  adapt RECIPE 名称=数值 ... [--read | --execute] [--diagnose] [--interference]")
        print("  clash MAKE_ID [--read | --execute] [--detail]    比对参考与变体各自试装姿态的实体交叠")
        print("  examples [--text 轴套] [--signal silent] [--job MAKE_ID]    离线查发布记录及复核命令")
        print("  serve [--allow-recipe LEARN_ID]                 MCP 默认 20 个只读工具")
        print(
            "  learn / make / result / context / diagnose / recipes / describe    各命令后加 --help 查看参数"
        )
        return
    parser = Parser(prog="swmodel.cmd " + cmd, allow_abbrev=False)
    if cmd == "examples":
        parser.add_argument("--text", default="", help="多个关键词用空格隔开")
        parser.add_argument("--job", default="", help="指定已发布的 make 号查看完整案例")
        parser.add_argument(
            "--signal",
            choices=demo.FILTERS,
            default="all",
            help="silent 表示配合无报错却出现交叠增量，可能同时有未核实项。mate 新增配合报错，uncertain 测量不完整，movement 实例移动，increased 交叠增量，indirect 非改动件间交叠增量",
        )
        parser.add_argument("--limit", type=int, default=5)
        return demo.examples(**vars(parser.parse_args(sys.argv[2:])))
    try:
        import swengine as engine
    except ModuleNotFoundError as exc:
        raise ValueError(
            f"本机缺少 {exc.name}。建模依赖见 app/requirements.txt，可先用 examples 查看离线样本。"
        ) from exc
    model = engine.model
    if cmd not in ("adapt", "clash", "serve"):
        return model.main()
    if cmd == "serve":
        parser.add_argument("--allow-recipe", action="append", help="只为指定 learn 号启用生成工具，可重复")
        return engine.serve(parser.parse_args(sys.argv[2:]).allow_recipe)
    if cmd == "clash":
        parser.add_argument("job", help="已经试装过的 make 任务号")
        parser.add_argument("--detail", action="store_true", help="包括未改变的非目标组件对")
    else:
        parser.add_argument("recipe", help="recipes 返回的 learn 号")
        parser.add_argument("targets", nargs="+", help="目标尺寸，例如 bore=18.2 outside=20.4 length=22")
        parser.add_argument(
            "--diagnose", action="store_true", help="配合、偏轴、位姿或已测交叠恶化时逐项恢复目标做对照"
        )
        parser.add_argument(
            "--interference", action="store_true", help="另核原始、试装及所需对照的静态实体交叠"
        )
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument(
        "--execute", action="store_true", help="在独立实例副本上执行。已有结果先查封存和摘要"
    )
    modes.add_argument("--read", action="store_true", help="只读已有结果，不启动 SW")
    a = parser.parse_args(sys.argv[2:])
    progress = model.progress if a.execute or a.read else None
    if cmd == "clash":
        return engine.scan.inspect(a.job, a.read, a.execute, a.detail, progress)
    return engine.combined(
        a.recipe,
        model.parse_pairs(a.targets),
        read=a.read,
        execute=a.execute,
        diagnose=a.diagnose,
        check_interference=a.interference,
        progress=progress,
    )


if __name__ == "__main__":
    try:
        answer = main()
        if answer is not None:
            if "version" in answer:
                answer["evidence_version"] = answer["version"]
            print(
                encode(
                    dict(answer, ok=True, version=demo.VERSION, ok_scope="请求执行成功，不能据此放行 CAD。")
                )
            )
    except Exception as e:
        detail = e.args[0] if e.args and isinstance(e.args[0], dict) else str(e)
        payload = dict(ok=False, version=demo.VERSION, error=dict(code=type(e).__name__, detail=detail))
        try:
            import feedback

            if feedback.should_suggest_feedback(e):
                hint = feedback.build_feedback_hint(command=" ".join(sys.argv[1:]))
                payload["feedback"] = hint
                print(feedback.stderr_hint(hint), file=sys.stderr)
        except Exception:
            pass
        print(encode(payload))
        sys.exit(2)
