"""SwModel 以实测参考为起点。先用 recipes 查找，describe 查看驱动，再用 adapt 预测或试装。默认不启动 SW。"""

from pathlib import Path
import argparse
import math
import re
import sys
from typing import Any

import native as n
import mapping as m
import variant as v


def describe(doc: str, drivers: list[str] | None = None) -> dict[str, Any]:
    """用 recipes 返回的 learn 号或 find 文档 id 查特征顺序、草图、驱动关系和试改结果。"""
    src, tag, probe = v.obtain(doc, drivers, readonly=True)
    model = m.analyze(probe)
    for r in model["responses"]:
        del r["response"]
    return dict(
        reference=src,
        job=tag,
        **model,
        steps=n.feature_steps(tag, model),
        scope="特征按原生树顺序展示，尺寸沿用各自单位。响应仅在探测点实测，目标仍需重建检验。",
    )


def predict(doc: str, targets: dict[str, float], drivers: list[str] | None = None) -> dict[str, Any]:
    """用 learn 号或文档 id 反求变体。目标用 bore/outside/length/cross_bore/pcd/hole 或 x/y/z 或原生驱动名，mm。只计算。"""
    src, tag, job = v.compile_plan(doc, targets, drivers, readonly=True)
    step = job.data["steps"][0]
    return dict(
        id=job.data["id"],
        learn=tag,
        reference=src,
        edits=step["set"],
        expected=step["after"],
        scope="局部线性预测，未执行，成品需原生验证",
    )


def result(job: str) -> dict[str, Any]:
    """核对变体、原件和保存后反向试改记录。只读，不启动 SolidWorks。"""
    n.ensure(re.fullmatch("make-[a-f0-9]{20}", job), "请使用 make 任务号")
    folder = n.HOME / "variants" / job
    r = n.unjson((folder / "evidence.json").read_bytes())
    file = folder / (job + ".SLDPRT")
    n.ensure(
        r["version"] == n.VERSION
        and r["executed"] is True
        and r["id"] == job
        and r["file"] == str(file)
        and n.sha(file.read_bytes()) == r["sha256"],
        "变体内容、版本或路径变化",
    )
    tag = "post-" + job[5:]
    proof = n.measured(tag)
    n.ensure(
        r["post"] == tag
        and r["sha256"] == proof["source_sha256"]
        and r["restored"] == [t["delta"] for t in proof["runs"]]
        and all(t["restored"] for t in proof["runs"]),
        "反向试验记录不一致",
    )
    src, learn, expected = v.compile_plan(r["learn"], r["targets_mm"], readonly=True)
    step = expected.data["steps"][0]
    n.ensure(
        learn == r["learn"]
        and expected.data["id"] == job
        and r["reference"] == src
        and r["edits"] == step["set"]
        and r["expected"] == step["after"],
        "目标、参数或来源不一致",
    )
    state = n.unjson((n.snap.HOME / "jobs" / job / "state.json").read_bytes())
    d = Path(state["attempt"])
    n.ensure(
        d.resolve() == (n.snap.HOME / "jobs" / job / f"attempt-{state['number']:03d}").resolve()
        and state["id"] == job
        and state["state"] == "succeeded"
        and state["verification"] == "verified"
        and state["saved"] is True
        and state["changed"] == [src["file"]]
        and state["session"]["exit"] == state["reopen_session"]["exit"] == "clean"
        and n.snap.load(state, d, "request.json") == expected.data
        and n.snap.load(state, d, "output.json") == {src["file"]: r["sha256"]},
        "建模或冷复开记录不匹配",
    )
    n.snap.validate(job, 1)
    cold = n.cold_check(state, d)
    actual = cold["actual"]
    part = n.snap.load(state, d, "part-1.json")
    n.ensure(
        cold["file"] == src["file"]
        and part["source_sha256"] == src["sha256"]
        and n.snap.load(state, d, "input.json") == {src["file"]: src["sha256"]},
        "建模输入不符",
    )
    v.check_build(step, part, actual)
    v.check_post(step, actual, proof)
    n.ensure(
        cold["hash"] == r["sha256"]
        and r["cold_reopen"] == "verified"
        and actual["dims"] == proof["initial"]["dims"]
        and actual["sketch_data"] == r["sketches"]
        and m.extents(actual) == r["box_mm"]
        and actual["volume"] == r["volume_mm3"]
        and r["mechanical_audit"] == "not_run"
        and r["cad_release"] == "not_assessed",
        "冷复开形状或验收范围不匹配",
    )
    return dict(r, checked=True)


def recipes(targets: dict[str, float] | None = None, text: str = "", limit: int = 6) -> dict[str, Any]:
    """列出已测参考。指定目标时先反求可行的参数组合，按相对改动量排序。"""
    from library import suggest

    return suggest(targets, text, limit)


def context(job: str) -> dict[str, Any]:
    """复查已完成的整套装配副本试装。仅比较重建与配合，不表示无干涉。"""
    import assembly

    return assembly.check(result(job), read=True)


def diagnose(job: str) -> dict[str, Any]:
    """逐项撤销目标的已完成对照。给出每个目标还原前后的配合错误和轴偏移。未实测时保留未验证。"""
    import diagnosis

    return diagnosis.examine(result(job), read=True)


def adapt(
    recipe: str, targets: dict[str, float], read: bool = False, diagnose: bool = False
) -> dict[str, Any]:
    """传 recipes 的 learn 号和目标 mm，默认预测。read=true 复核已完成的变体与试装，diagnose=true 同看出错时的实测对照。只读。"""
    import flow

    return flow.adapt(recipe, targets, read=read, diagnose=diagnose)


def generate_tool(allow):
    allowed = frozenset(allow)
    n.ensure(
        allowed and all(re.fullmatch("learn-[0-9a-f]{20}", key) for key in allowed),
        "请点名已有 learn 号，不能传通配符或路径",
    )

    def generate(
        recipe: str, targets: dict[str, Any], plan_id: str, diagnose: bool = False
    ) -> dict[str, Any]:
        """在本机独立 SW 里生成副本、复验并试装。传 adapt 预览返回的 id，原始参数须保持一致。diagnose 可生成额外对照。"""
        import flow

        n.ensure(recipe in allowed, "此服务没有授权该实测参考")
        n.ensure(re.fullmatch("make-[0-9a-f]{20}", plan_id), "先用 adapt 预测得到 make 任务号")
        return flow.adapt(recipe, targets, execute=True, diagnose=diagnose, plan_id=plan_id)

    return generate


def serve(allow=None):
    from mcp.server.fastmcp import FastMCP, Image
    from mcp.types import ToolAnnotations

    info = "先用 recipes 找实测参考，describe 看驱动与草图，adapt 预测或读结果。ok 仅表示软件完成，不能据此放行 CAD。"
    if allow:
        info += "允许原生执行的参考为 " + "、".join(allow) + "。用 generate 生成独立副本。"
    server = FastMCP("SwModel", instructions=info)
    readonly = ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False)
    for fn in (*n.swai.TOOLS, recipes, describe, predict, result, context, diagnose, adapt):
        server.tool(annotations=readonly)(fn)

    @server.tool(annotations=readonly)
    def page(paper: str, page: int, width: int = 1400):
        """用 catalog 返回的试卷 id 和从 1 开始的 PDF 页码取图。"""
        return Image(data=n.swai.page_png(paper, page, width), format="png")

    if allow:
        generate = generate_tool(allow)
        for tag in set(allow):
            n.ensure((n.HOME / "recipes" / (tag + ".json")).is_file(), "本机不存在该实测参考 " + tag)
        n.native_server_env()
        opts = ToolAnnotations(
            readOnlyHint=False, destructiveHint=False, openWorldHint=False, idempotentHint=True
        )
        server.tool(annotations=opts)(generate)
    server.run(transport="stdio")


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise ValueError(message)


def parse_pairs(items):
    targets = {}
    for item in items:
        k, sep, v = item.rpartition("=")
        n.ensure(sep and k.strip() and k == k.strip() and k not in targets, "目标必须是唯一的 名称=数值")
        value = float(v)
        n.ensure(math.isfinite(value) and value > 0, "请输入有限正数，单位 mm")
        targets[k] = value
    return targets


def progress(message):
    print("[SwModel] " + message, file=sys.stderr, flush=True)


def main():
    parser = Parser(description=__doc__, allow_abbrev=False)
    sub = parser.add_subparsers(dest="mode", required=True)
    a = sub.add_parser("adapt", help="按实测参考一键生成、复验、试装。默认只预测", allow_abbrev=False)
    a.add_argument("recipe", help="recipes 返回的 learn 任务号")
    a.add_argument("targets", nargs="+", help="例如 pcd=76 hole=11.4")
    a.add_argument("--diagnose", action="store_true", help="故障新增、变化或位姿移动时逐项撤回目标做对照")
    mode = a.add_mutually_exclusive_group()
    mode.add_argument("--read", action="store_true", help="只读已完成的实测结果")
    mode.add_argument("--execute", action="store_true", help="执行单件改参、复开、反向验证和装配副本试装")
    for cmd, helptext in [
        ("learn", "预检来源与驱动参数，--execute 才逐项试改并恢复"),
        ("describe", "查看已学参数、内外径或外形驱动关系"),
        ("make", "预检新变体，--execute 才生成、冷复开和反向验证"),
    ]:
        p = sub.add_parser(cmd, help=helptext, allow_abbrev=False)
        p.add_argument(
            "doc", help="swai.cmd find 的文档 id。describe 和 make 也可直接传 recipes 的 learn 号"
        )
        if cmd == "make":
            p.add_argument("targets", nargs="+", help="例如 bore=18.2 outside=20.4 length=22 或 z=8.4")
        p.add_argument("--driver", action="append", help="精确的长度驱动名，可重复。使用 learn 号时省略")
        if cmd != "describe":
            p.add_argument("--execute", action="store_true")
    r = sub.add_parser("recipes", help="找已实测参考，可按目标反求和排序", allow_abbrev=False)
    r.add_argument("targets", nargs="*")
    r.add_argument("--text", default="")
    r.add_argument("--limit", type=int, default=6)
    for cmd, helptext in [
        ("context", "把变体放回独立装配副本，默认预检"),
        ("diagnose", "对已试装变体逐项撤回一个目标，默认只列预案"),
    ]:
        c = sub.add_parser(cmd, help=helptext, allow_abbrev=False)
        c.add_argument("job", help="make 任务号")
        mode = c.add_mutually_exclusive_group()
        mode.add_argument("--execute", action="store_true", help="在独立副本上执行")
        mode.add_argument("--read", action="store_true", help="复核已有实测记录")
    sub.add_parser("result", help="从源文件核对保存后证据").add_argument("job")
    s = sub.add_parser("serve", help="启动 MCP，默认 18 个只读工具", allow_abbrev=False)
    s.add_argument("--allow-recipe", action="append", help="仅为指定 learn 号启用原生生成工具，可重复")
    a = parser.parse_args()
    if a.mode == "adapt":
        import flow

        return flow.adapt(
            a.recipe,
            parse_pairs(a.targets),
            execute=a.execute,
            read=a.read,
            diagnose=a.diagnose,
            progress=progress if a.execute or a.read else None,
        )
    if a.mode == "serve":
        return serve(a.allow_recipe)
    if a.mode == "recipes":
        return recipes(parse_pairs(a.targets) if a.targets else None, a.text, a.limit)
    if a.mode == "context":
        import assembly

        return assembly.check(result(a.job), execute=a.execute, read=a.read)
    if a.mode == "diagnose":
        import diagnosis

        progress("核验原变体和来源装配")
        return diagnosis.examine(result(a.job), execute=a.execute, read=a.read, progress=progress)
    if a.mode == "result":
        return result(a.job)
    if a.mode == "make":
        return v.build(a.doc, parse_pairs(a.targets), a.driver, a.execute)
    if a.mode == "learn":
        if not a.execute:
            src = n.source(a.doc)
            trials = n.trials_for(src, a.driver)
            return dict(reference=src, trials=trials, executed=False)
        v.obtain(a.doc, a.driver, execute=True)
    return describe(a.doc, a.driver)


if __name__ == "__main__":
    try:
        data = main()
        if data is not None:
            print(
                n.encode(
                    dict(data, ok=True, version=n.VERSION, ok_scope="请求执行成功，不能据此放行 CAD。")
                )
            )
    except Exception as e:  # noqa: BLE001
        detail = e.args[0] if e.args and isinstance(e.args[0], dict) else str(e)
        print(n.encode(dict(ok=False, version=n.VERSION, error=dict(code=type(e).__name__, detail=detail))))
        sys.exit(2)
