"""SwModel v0.5.1. The v0.5.0 plan and evidence identities are kept intact."""

from typing import Any

import scan
import model
import native as n
import flow
import diagnosis
import examples as demo


def combined(
    recipe,
    targets,
    *,
    read=False,
    execute=False,
    diagnose=False,
    check_interference=False,
    plan_id=None,
    progress=None,
):
    r = flow.adapt(
        recipe,
        targets,
        read=read,
        execute=execute,
        diagnose=diagnose and not check_interference,
        plan_id=plan_id,
        progress=progress,
    )
    if not check_interference:
        return r
    if not (read or execute):
        return dict(
            r,
            check_interference=True,
            diagnose_on_fault_or_motion=diagnose,
            diagnose_on_increased_overlap=diagnose,
            extra_scope="试装后检查原装配及副本静态交叠。开启对照后可能为每项目标额外生成一个变体。",
        )
    return measure(r, read=read, execute=execute, diagnose=diagnose, progress=progress)


def with_interference(r, extra):
    n.ensure(
        extra["job"] == r["id"]
        and extra["context"] == r["assembly"]["context"]
        and extra["source_job"] == r["source_job"]
        and extra["occurrences"] == r["assembly"]["instances"],
        "干涉与试装不是同一变体、来源或实例",
    )
    r["interference"] = extra
    r["scope"] = "已核单件、装配重建和当前姿态的静态交叠。未覆盖全行程、加工、强度及配合公差。"
    if extra["new_or_increased"]:
        r["assembly_disposition"] = "blocked"
        r["next"] = (
            "存在新增或增大的实体交叠。按 interference.new_or_increased 逐对核实，保留原设计目标。"
            + r["next"]
        )
    if not extra["comparison_complete"] or extra["static_interference"] != "none_observed":
        r["overlap_review"] = "检测到交叠或有未核实项。按组件及设计意图逐对检查。"
    return r


def measure(r, *, read=False, execute=False, diagnose=False, progress=None):
    n.ensure(read != execute, "需要选择读已有结果或运行检查")
    asm = r["assembly"]
    extra, base = scan.pair_results(
        r["source_job"], asm["context"], asm["instances"], read=read, execute=execute, progress=progress
    )
    scan.compact(extra)
    extra["job"] = r["id"]
    with_interference(r, extra)
    if not diagnose or not (
        extra["new_or_increased"] or asm["impact"] == "new_or_changed_fault" or asm["moved_count"]
    ):
        return r
    record = model.result(r["id"])
    controls = diagnosis.examine(
        dict(record, targets_mm=r["requested_mm"]), read=read, execute=execute, progress=progress
    )
    n.ensure(
        controls["job"] == r["id"] and controls["observed"]["context"] == asm["context"], "对照主任务不一致"
    )
    r.update(
        controls=[],
        controls_complete=controls["complete"],
        controls_scope=controls["scope"]
        + "no_longer_increased 表示该对组件的交叠回到原始值或更低，仍可能存在原有交叠。measured_effects_complete 仅针对主组已核实的增量。未核实的其他组件对仍会使整组 controls_complete 为 false。",
    )
    for case in controls["cases"]:
        obs = case.get("observed", {})
        row = dict(
            restore=case["restore"],
            back_to_mm=case["back_to_mm"],
            keep_mm=case["keep_mm"],
            job=case.get("job"),
            cleared_errors=case.get("cleared_errors", []),
            motion_gone=case.get("motion_gone", []),
            remaining_errors=obs.get("errors", case.get("errors")),
            unverified=case.get("unverified"),
        )
        r["controls"].append(row)
        if row["unverified"] is not None:
            r["controls_complete"] = False
            continue
        try:
            if case["control"] == "original":
                n.ensure(case["job"] == r["source_job"], "原方案与基线不同")
                tag = extra["clash_jobs"][0]
                trial = base
                if asm.get("measured_rebuild") == [True, True] and case.get("rebuilt"):
                    row["cleared_errors"] = [err for err in asm["new_errors"] if err not in case["errors"]]
                    row["motion_gone"] = [x["component"] for x in controls["observed"]["moved"]]
            else:
                n.ensure(obs["id"] == case["job"], "对照与任务不一致")
                if progress:
                    progress("核对撤回 " + row["restore"] + " 后的干涉 " + obs["context"])
                tag, trial = scan.run(obs["context"], read=read, execute=execute)
            comparison = scan.compare(base, trial, asm["instances"])
            row.update(clash_job=tag, **scan.effects(extra, comparison))
            if not row["comparison_complete"]:
                r["controls_complete"] = False
                row["unverified"] = "仍有未核实的组件对。仅解释已核实的交叠增量。"
        except (OSError, ValueError, KeyError) as exc:
            row.update(unverified=str(exc))
            r["controls_complete"] = False
    return r


def adapt(
    recipe: str,
    targets: dict[str, Any],
    read: bool = False,
    diagnose: bool = False,
    check_interference: bool = False,
) -> dict[str, Any]:
    """用实测 learn 号和目标 mm 预测。read=true 读已有试装。diagnose 看逐项目标对照。check_interference 读已有静态干涉。"""
    return combined(recipe, targets, read=read, diagnose=diagnose, check_interference=check_interference)


def serve(allowed=None):
    from mcp.server.fastmcp import FastMCP, Image
    from mcp.types import ToolAnnotations

    info = "新窗口先用 examples 查离线样例。用 recipes 与 describe 选本机参考，adapt 预测或读证据，interference 查静态干涉。配合无报错不能证明装得下。草图必须完全定义，组件自由度单独看。"
    if allowed:
        info += "原生生成仅允许 " + "、".join(allowed) + "。"
    app = FastMCP("SwModel", instructions=info)
    notes = ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False)
    for fn in (
        *n.swai.TOOLS,
        model.recipes,
        model.describe,
        model.predict,
        model.result,
        model.context,
        model.diagnose,
        adapt,
        scan.interference,
        demo.examples,
    ):
        app.tool(annotations=notes)(fn)

    @app.tool(annotations=notes)
    def page(paper: str, page: int, width: int = 1400):
        """用 catalog 的试卷 id 和从 1 开始的 PDF 页码取图。"""
        return Image(data=n.swai.page_png(paper, page, width), format="png")

    if allowed:
        generate_scoped = model.generate_tool(allowed)
        for key in set(allowed):
            n.ensure((n.HOME / "recipes" / (key + ".json")).is_file(), "本机没有此实测参考 " + key)
        n.native_server_env()

        @app.tool(
            annotations=ToolAnnotations(
                readOnlyHint=False, destructiveHint=False, openWorldHint=False, idempotentHint=True
            )
        )
        def generate(
            recipe: str,
            targets: dict[str, Any],
            plan_id: str,
            diagnose: bool = False,
            check_interference: bool = False,
        ) -> dict[str, Any]:
            """用启动时允许的参考、目标值和 adapt 预览的任务号生成副本。check_interference 会启动静态干涉检查。"""
            r = generate_scoped(recipe, targets, plan_id, diagnose and not check_interference)
            if not check_interference:
                return r
            return measure(r, execute=True, diagnose=diagnose)

    app.run(transport="stdio")
