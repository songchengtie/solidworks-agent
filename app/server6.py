"""MCP surface for both the existing modeller and the occurrence index. No SW writes by default."""

import sys
from typing import Any

import records6 as db
from records6 import opened
import pairs6
import broadphase
import clash6
from delta6 import compare


def assembly_list(offset: int = 0, limit: int = 8, text: str = "", compatible_only: bool = False) -> dict[str, Any]:
    """列出装配记录，可按目录、文件或 job 筛选。compatible_only 只列采集器匹配且收尾完整的记录。打开时仍校验证据，当前源文件另用 assembly_verify 核对。"""
    return db.listing(offset, limit, text, compatible_only)


def assembly_summary(job: str, offset: int = 0, limit: int = 8) -> dict[str, Any]:
    """看装配规模、分层、复用、空间覆盖、配合与草图风险。top 只列顶层，页长 1 到 40。"""
    return opened(job).summary(offset, limit)


def assembly_find(
    job: str,
    text: str = "",
    parent: str = "root",
    kind: str = "all",
    direct: bool = False,
    offset: int = 0,
    limit: int = 8,
    file: str | None = None,
    config: str | None = None,
) -> dict[str, Any]:
    """text 按子串检索装配路径、文件和配置。file 精确匹配文件名或带目录的相对路径，忽略大小写。config 区分大小写。parent 限制范围，direct 只看直接子项。kind 可选 assembly、part、mobile、hidden、missing、fixed、pattern、virtual。ID 仅限本快照。"""
    return opened(job).find(text, parent, kind, direct, offset, limit, file=file, config=config)


def assembly_review(
    job: str, instance: str = "root", scope: str = "file", offset: int = 0, limit: int = 6
) -> dict[str, Any]:
    """快速读懂大型装配。默认列顶层模块与跨模块接口。传实例则按外部邻件文件汇总配合、未配合候选、已测间隙和交叠疑点。scope=file 含全部复用，config 同配置，occurrence 只看这一次安装。"""
    from brief6 import review

    return review(opened(job), instance, scope, offset, limit)


def assembly_cylinders(
    job: str,
    instance: str,
    role: str = "all",
    diameter_mm: float | None = None,
    offset: int = 0,
    limit: int = 8,
) -> dict[str, Any]:
    """读取已登记的实体圆柱面直径、有限长度、轴和圆口位置。role 为 bore 内圆柱、outer 外圆柱或 all。被截断的面不计入完整圆柱。"""
    from fits6 import cylinders

    return cylinders(opened(job), instance, role, diameter_mm, offset, limit)


def assembly_fits(
    job: str,
    instance: str,
    scope: str = "file",
    other: str = "",
    band_mm: float = 1.0,
    offset: int = 0,
    limit: int = 6,
    order: str = "gap",
) -> dict[str, Any]:
    """即使没有配合，仍按有限圆柱面检查相邻孔轴的轴距、轴向重合和单边余量。scope=file、config、occurrence。other 限定第二个实例或模块，band_mm 是最大绝对单边余量。order=axial 沿每个轴段依次看穿过的孔。仅候选。"""
    from fits6 import matches

    return matches(opened(job), instance, scope, other, band_mm, offset, limit, order)


def assembly_pick(
    job: str,
    x: int,
    y: int,
    instance: str = "root",
    highlight: str = "",
    direction: str = "iso",
    mode: str = "isolated",
    around_mm: float = 20.0,
    offset: int = 0,
    limit: int = 6,
) -> dict[str, Any]:
    """从 assembly_render 原图 1720×1180 的像素点定位安装位置，左上角为 (0,0)。使用同样的实例、方向与邻域，返回从前向后各零件的 ID。网格只用于定位。"""
    from render6 import pick

    return pick(opened(job), x, y, instance, highlight, direction, mode, around_mm, offset, limit)


def assembly_focus(job: str, instance: str, offset: int = 0, limit: int = 6) -> dict[str, Any]:
    """以实例 ID 或完整路径查看所在模块、总装位置、实体范围、直接配合、约束状态和重复次数。勿传零件文件名。"""
    return opened(job).focus(instance, offset, limit)


def assembly_mate(job: str, mate: str) -> dict[str, Any]:
    """按 mate ID 查这一个安装位置的配合端点、特征、面、轴线和直径，坐标可核实时用总装 mm。"""
    return opened(job).mate(mate)


def assembly_impact(
    job: str, instance: str, scope: str = "file", show: str = "interfaces", offset: int = 0, limit: int = 6
) -> dict[str, Any]:
    """改件前查复用及直接外部配合。scope 选 file 全部配置、config 本配置、occurrence 单一安装位置。show 选 uses、branches、interfaces、neighbours、spatial、excluded。spatial 会补查未直接配合的相邻候选。"""
    return opened(job).impact(instance, scope, show, offset, limit)


def assembly_path(job: str, source: str, target: str, offset: int = 0, limit: int = 8) -> dict[str, Any]:
    """两个实例或模块间最短有效配合链。逐步列端点和 mate ID。不能用来推断实际接触、啮合或传力。"""
    return opened(job).path(source, target, offset, limit)


def assembly_nearby(
    job: str,
    instance: str = "",
    box_mm: list[float] | None = None,
    within_mm: float = 0,
    parent: str = "root",
    offset: int = 0,
    limit: int = 8,
) -> dict[str, Any]:
    """按实例或 [xmin,ymin,zmin,xmax,ymax,zmax] 总装毫米范围找附近零件。within_mm 为包围盒间隙下界的上限。parent 限定模块。未测、相邻候选与原生实测分开。"""
    return opened(job).nearby(instance, box_mm, within_mm, parent, offset, limit)


def assembly_pairs(
    job: str, instance: str = "", other: str = "", offset: int = 0, limit: int = 8
) -> dict[str, Any]:
    """读两零件静态距离、最近点和局部体积。空列表表示没测。whole_scan 为整装对照。positive_but_conflicting_volume 只确认有交叠，体积有分歧。"""
    return pairs6.show(opened(job), instance, other, offset, limit)


def assembly_refs(job: str, file: str = "", instance: str = "", direction: str = "both",
                  state: str = "", record_config: str = "", offset: int = 0, limit: int = 8) -> dict[str, Any]:
    """按文件查特征外部引用。incoming 查谁引用它，outgoing 查它引用谁。实例只定位文件。record_config 筛记录侧配置。state 支持 review 或 InContext、OutOfContext、Dangling、Broken、Locked、Unknown。"""
    return opened(job).refs(file, instance, direction, state, record_config, offset, limit)


def assembly_issues(job: str, kind: str = "", offset: int = 0, limit: int = 8) -> dict[str, Any]:
    """查快照的疑点。kind 例如 sketch_failures、sketch_review、mate、axial_gap、reference、bounds、coverage_gaps。mobile 单列运动，shapes 单列圆柱面与显示网格覆盖。"""
    if kind == "shapes":
        import shape6

        return shape6.issues(opened(job), offset, limit)
    return opened(job).problems(kind, offset, limit)


def assembly_diff(
    before: str, after: str, show: str = "instances", offset: int = 0, limit: int = 8
) -> dict[str, Any]:
    """同名同根配置两次采集的差异。show 选 instances、mates、references、overlaps、excluded 或 pairs。默认有配对记录即附 pair_comparison，pairs 按容差比较局部测距并分列单侧、未知和整装争议。excluded 列出被整装差值排除的路径组合及两侧原因，空的 overlaps 不代表均可比。引用按记录特征统计增减行。结果附带保守缓存失效计划。"""
    return compare(opened(before), opened(after), show, offset, limit)


def assembly_invalidate(before: str, after: str) -> dict[str, Any]:
    """只返回两次采集的增量缓存决策，不启动 SW。无法证明实例对齐时返回 full_reread。"""
    result = compare(opened(before), opened(after), "instances", 0, 1)
    return {
        "before": before,
        "after": after,
        "before_snapshot": result["before_snapshot"],
        "after_snapshot": result["snapshot"],
        "changed_instances": result["changed_instances"],
        "changed_mates": result["changed_mates"],
        "changed_reference_features": result["changed_reference_features"],
        "overlap_changes": result["overlap_comparison"].get("changes", 0),
        "overlap_comparison": result["overlap_comparison"],
        **({"pair_comparison": result["pair_comparison"]} if "pair_comparison" in result else {}),
        "cache_plan": result["cache_plan"],
    }


def assembly_candidates(
    job: str, scope: str = "root", other: str = "", direct: bool = False, offset: int = 0, limit: int = 8,
    coverage: str = "all", scan_only: bool = False,
) -> dict[str, Any]:
    """扫查空间候选。other 限不相交子树间，direct 限直接配合。coverage 选 all、unmeasured 可补测、blocked 不可测、unknown 局部未定、review 整装待核或 classified 局部已分类。scan_only 只列整装已报而局部无记录的候选。"""
    return broadphase.candidates(opened(job), scope, other, direct, offset, limit, coverage, scan_only)


def assembly_clashes(
    job: str,
    instance: str = "root",
    uncertain: bool = False,
    offset: int = 0,
    limit: int = 8,
    scope: str = "all",
    regions: bool = False,
    other: str = "",
) -> dict[str, Any]:
    """按子树读 SW 静态交叠。uncertain=true 看疑点。regions=true 看原始分区、形心及跨页统计 region_summary，可用 other 限定与第二子树之间的交叠。两种模式分开用，scope 可选 cross 跨零件、within 同一零件内部、all 全部。形心可能在空处。measured=false 表示未做整装检测。"""
    return clash6.show(opened(job), instance, uncertain, offset, limit, scope, regions, other)


def assembly_preflight_report(job: str, file: str = "", kind: str = "",
                              offset: int = 0, limit: int = 8) -> dict[str, Any]:
    """核验已完成的预检，按装配相对路径查候选。kind 可选 missing、missing_configuration、ambiguous、indirect、duplicates。缺配置须已读取保存的配置。无 SW 启动，不替换文件。"""
    from dependencies6 import report

    return report(job, file, kind, offset, limit)


def assembly_verify(job: str) -> dict[str, Any]:
    """重新核对源目录、工位副本与已封存记录的摘要。无 SW 启动或重建。使用快照作当前决策前调用。"""
    return db.current(job)


TOOLS = (
    assembly_list,
    assembly_summary,
    assembly_find,
    assembly_review,
    assembly_cylinders,
    assembly_fits,
    assembly_pick,
    assembly_focus,
    assembly_mate,
    assembly_impact,
    assembly_path,
    assembly_nearby,
    assembly_pairs,
    assembly_issues,
    assembly_refs,
    assembly_diff,
    assembly_invalidate,
    assembly_verify,
    assembly_preflight_report,
    assembly_candidates,
    assembly_clashes,
)


def serve(allowed=None, assembly_only=False):
    from mcp.server.fastmcp import FastMCP, Image
    from mcp.types import ToolAnnotations

    db.ensure(not (allowed and assembly_only), "装配只读入口不能启用生成工具")
    description = (
        "大型装配先 assembly_list 再 assembly_review 看模块，find 后按实例 review 汇总邻件。用实例 ID 查 focus、impact、mate、path。render 看实体，pick 可按图上像素查实例。"
        "nearby 和 view 只筛候选，pairs 读实体实测，fits 查未配合的孔轴，issues 看缺口。引用当前文件前先 assembly_verify。"
        "refs 按文件查草图与特征外部引用。装配体可按意图留自由度，草图必须完全定义。"
        "遇到脚手架异常、COM/模板兼容 bug 或能力缺口时，先给出排查结论，再主动询问用户是否用 swmodel.cmd feedback 生成脱敏报告向 songchengtie/solidworks-agent 提交 Issue；"
        "若在本地修复了脚手架代码或文档并通过离线测试，主动询问用户是否提交 PR（必须经用户确认再提交，严禁上传涉密模型或本机路径）。"
    )
    if not assembly_only:
        import swengine as old

        description += "改参用 recipes、describe、adapt。examples 为离线回归样例。"
    if allowed:
        description += "仅允许生成这些已学参考的副本 " + "、".join(allowed)
    app = FastMCP("SwModel", instructions=description)
    read = ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False)
    if not assembly_only:
        model = old.model
        # Preserve all original tools when launched in full mode.
        for function in (
            *old.n.swai.TOOLS,
            model.recipes,
            model.describe,
            model.predict,
            model.result,
            model.context,
            model.diagnose,
            old.adapt,
            old.scan.interference,
            old.demo.examples,
        ):
            app.tool(annotations=read)(function)

        @app.tool(annotations=read)
        def page(paper: str, page: int, width: int = 1400):
            """用 catalog 的试卷 ID 和从 1 开始的 PDF 页码取图。"""
            return Image(data=old.n.swai.page_png(paper, page, width), format="png")

    for function in TOOLS:
        app.tool(annotations=read)(function)

    @app.tool(annotations=read)
    def assembly_view(job: str, instance: str = "root", around_mm: float = 40, highlight: str = ""):
        """返回总装坐标 XY、XZ、ZY 三个方向的实体包围盒投影。指定实例可放大邻域，highlight 可另标一件。此图不判断真实外形或干涉。"""
        from diagram6 import draw

        return Image(data=draw(opened(job), instance, around_mm, highlight), format="png")

    @app.tool(annotations=read)
    def assembly_render(
        job: str,
        instance: str = "root",
        highlight: str = "",
        direction: str = "iso",
        mode: str = "isolated",
        around_mm: float = 20.0,
    ):
        """渲染已采集的原生实体三角面。默认单独看所选件，highlight 可另标一件，mode=context 加周边，xray 淡化遮挡。direction 选 iso、reverse、front、back、left、right、top、bottom。只供定位。"""
        from render6 import draw

        return Image(data=draw(opened(job), instance, highlight, direction, mode, around_mm), format="png")

    if allowed:
        scoped = model.generate_tool(allowed)
        for key in set(allowed):
            old.n.ensure((old.n.HOME / "recipes" / (key + ".json")).is_file(), "本机没有此实测参考 " + key)
        old.n.native_server_env()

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
            """按启动时允许的参考和 adapt 预览号生成副本。可附静态干涉检查。"""
            r = scoped(recipe, targets, plan_id, diagnose and not check_interference)
            return old.measure(r, execute=True, diagnose=diagnose) if check_interference else r

    # Loading the SciPy BLAS extension from the first Numba call can block on
    # Windows once a worker is reading stdin. Load it before starting stdio.
    # Ordinary text queries must also work without scientific Python installed.
    if sys.platform == "win32":
        from importlib import import_module

        try:
            import_module("scipy.linalg.blas")
        except (ImportError, OSError):
            pass
    app.run(transport="stdio")
