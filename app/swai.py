"""SwAI v0.4.0 — CLI / Python / MCP over the same read-only evidence."""

import argparse
import inspect
import json
import os
import sys
from contextlib import closing
from pathlib import Path
from typing import Any

import catalog as papers
import engine
import snapshot as snap

HOME = Path(os.environ.get("SWAI_HOME", os.path.join(os.environ.get("LOCALAPPDATA", "."), "SwJob", "ai")))
DB = Path(os.environ.get("SWAI_DB", HOME / "models.sqlite"))
CAT = Path(os.environ.get("SWAI_CATALOG", HOME / "national.json"))


def read(fn, *args, **kw):
    with closing(snap.connect(DB)) as db:
        return fn(db, *args, **kw)


def catalog(
    edition: int = 0, text: str = "", kind: str = "", limit: int = 8, offset: int = 0
) -> dict[str, Any]:
    """按届次、文件名或试卷文字找同届候选。kind 可选 pdf、sldasm、sldprt 等。少字页用 page。"""
    engine.window(limit, offset)
    data = json.loads(CAT.read_bytes())
    report = papers.browse(data, edition, text, kind, limit, offset)
    if DB.is_file():
        hashes = {item["id"]: item["sha256"] for item in data}
        targets = {hashes[row["id"]]: row for row in report["rows"] if row["kind"] in ("sldprt", "sldasm")}
        if targets:
            with closing(snap.connect(DB)) as db:
                for h, target in targets.items():
                    for k, j, f, c in db.execute(
                        "SELECT id,job,file,cfg FROM locator WHERE sha=? ORDER BY job,file,cfg", (h,)
                    ):
                        target.setdefault("same_content", []).append(
                            {"id": k, "job": j, "file": f, "config": c}
                        )
    return report


def jobs() -> dict[str, Any]:
    """列出已测装配和采集范围。只读快照。"""
    return read(engine.jobs)


def facets() -> dict[str, Any]:
    """查本库特征和关系的准确英文类型及计数。"""
    return read(engine.facets)


def find(
    text: str = "",
    job: str = "",
    feature: str = "",
    relation: str = "",
    annulus: bool = False,
    tested: bool = False,
    include_risk: bool = False,
    sketches: int = -1,
    limit: int = 6,
    offset: int = 0,
) -> dict[str, Any]:
    """按路径关键词、特征类型或同一草图的约束查画法。默认隐藏有风险或无草图的文档。tested 限实测内径和厚度。"""
    return read(
        engine.find,
        text,
        job,
        feature,
        relation,
        annulus,
        tested,
        not include_risk,
        None if sketches == -1 else sketches,
        limit,
        offset,
    )


def inspect_doc(
    id: str, feature: str = "", dimension: str = "", current: bool = False, limit: int = 8, offset: int = 0
) -> dict[str, Any]:
    """用 find 的 id 查草图、驱动尺寸、下游特征与配合。feature / dimension 二选一。current 重核输入和记录。"""
    return read(
        engine.current_doc if current else engine.inspect_doc,
        id,
        feature=feature,
        dimension=dimension,
        limit=limit,
        offset=offset,
    )


def checks(job: str, current: bool = False, limit: int = 5, offset: int = 0) -> dict[str, Any]:
    """查草图硬限制、覆盖缺口、组件自由度和配合错误。不会给 CAD 放行。"""
    return read(engine.checks, job, current, limit, offset)


def mates(
    job: str = "", component: str = "", other: str = "", kind: str = "", limit: int = 6, offset: int = 0
) -> dict[str, Any]:
    """按端点实例名或文件名子串和配合类型查直接配合。other 必须匹配另一端。"""
    return read(engine.mates, job, component, other, kind, limit, offset)


def exact(
    job: str, topic: str, file: str, config: str, label: str, current: bool = False
) -> dict[str, Any]:
    """精确查 features/sketches/dimensions/instances/mates，或用 mate_users 按实例查配合。"""
    return read(snap.lookup, job, topic, file, config, label, current=current)


def trial_plan(id: str, dimension: str, value: float) -> dict[str, Any]:
    """核对当前记录后生成单件可逆试改清单。单位沿用实测值。只返回 JSON，不会提交。"""
    return read(engine.trial_plan, id, dimension, value)


def rotation(
    job: str, component: str, axis_mate: str, degrees: float = 5.0, result_job: str = ""
) -> dict[str, Any]:
    """从实测顶层同心配合生成双向试转清单。填 result_job 可复核同源已完成试转。不会提交。"""
    from motion import rotation as resolve_rotation

    return read(resolve_rotation, job, component, axis_mate, degrees, result_job)


def step_check(job: str, step: int = 1, file: str = "", limit: int = 8,
               offset: int = 0, snapshot: str = "") -> dict[str, Any]:
    """复读只读 export 任务中的 STEP，检查遗漏实体、开壳与原生体积。有 BOM 时按名称复核数量和单件体积。file 填导出文件名，默认检查顶层。snapshot 可填同输入装配快照 JOB，核对总装坐标系和逐安装位体积。不会启动 SW。"""
    import stepcheck

    engine.window(limit, offset)
    return stepcheck.check(job, step, file, limit, offset, snapshot)


TOOLS = (jobs, facets, catalog, step_check, find, inspect_doc, checks, mates, exact, trial_plan, rotation)


def page_png(paper, page, width):
    return papers.render(json.loads(CAT.read_bytes()), paper, page, width)


def serve():
    from mcp.server.fastmcp import FastMCP, Image
    from mcp.types import ToolAnnotations

    mcp = FastMCP(
        "SwAI",
        instructions=(
            "先查 jobs、facets 或 catalog，再 find → inspect_doc → checks。默认快照。禁止以其代替交付验收。"
            "遇到脚手架异常、COM/模板兼容 bug 或能力缺口时，先给出排查结论，再主动询问用户是否用 swmodel.cmd feedback 生成脱敏报告向 songchengtie/solidworks-agent 提交 Issue；"
            "若在本地修复了脚手架代码或文档并通过离线测试，主动询问用户是否提交 PR（必须经用户确认再提交，严禁上传涉密模型或本机路径）。"
        ),
    )
    notes = ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False)
    for fn in TOOLS:
        mcp.tool(annotations=notes)(fn)

    @mcp.tool(annotations=notes)
    def page(paper: str, page: int, width: int = 1400):
        """用 catalog 返回的试卷 id 和从 1 开始的 PDF 页码取图。"""
        return Image(data=page_png(paper, page, width), format="png")

    mcp.run(transport="stdio")


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise ValueError(message)


def main(argv=None):
    parser = Parser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--db", type=Path, default=DB)
    parser.add_argument("--catalog", type=Path, default=CAT)
    sub = parser.add_subparsers(dest="action", required=True)
    for fn in TOOLS:
        cmd = sub.add_parser(fn.__name__.replace("_", "-"), help=fn.__doc__, allow_abbrev=False)
        for k, p in inspect.signature(fn).parameters.items():
            if p.default is inspect.Parameter.empty:
                cmd.add_argument(k, type=p.annotation)
            else:
                option = "--" + k.replace("_", "-")
                if fn is step_check and k == "snapshot":
                    cmd.add_argument(option, default=p.default, help="同输入的已登记装配快照 JOB，核对 STEP 安装位及其体积")
                elif p.annotation is bool:
                    cmd.add_argument(option, action="store_true")
                else:
                    cmd.add_argument(option, default=p.default, type=p.annotation)
        if fn in (trial_plan, rotation):
            cmd.add_argument("--out", type=Path, help="另存可供 swjob plan 读取的新清单，不提交")
        cmd.set_defaults(fn=fn)
    c = sub.add_parser("collect", help="预检新文件，显式 --execute 才用独立 SW 采集", allow_abbrev=False)
    c.add_argument("job")
    c.add_argument("path", type=Path)
    c.add_argument("--config", default="")
    c.add_argument("--execute", action="store_true")
    c.add_argument("--single", action="store_true", help="单独暂存原生零件，避免同目录无关装配缺件影响预检")
    sub.add_parser("serve", help="MCP stdio，只读，无 SW 执行工具")
    sub.add_parser("scan", help="建国赛目录，不处理压缩包和视频").add_argument("root", type=Path)
    sub.add_parser("build", help="从完整采集任务建新的 SQLite 库").add_argument("jobs", nargs="+")
    b = sub.add_parser("batch", help="批查 JSON 数组，每项 [job,topic,file,config,label]")
    b.add_argument("input", type=Path)
    b.add_argument("--current", action="store_true")
    p = sub.add_parser("page", help="试卷页转新 PNG 文件")
    p.add_argument("paper")
    p.add_argument("page", type=int)
    p.add_argument("out", type=Path)
    p.add_argument("--width", type=int, default=1400)
    args = vars(parser.parse_args(argv))
    globals()["DB"] = args.pop("db")
    globals()["CAT"] = args.pop("catalog")
    action = args.pop("action")
    if action == "collect":
        from collect_native import collect

        return collect(HOME, **args)
    if action == "serve":
        serve()
        return
    if action == "scan":
        return papers.catalog(CAT, args["root"])
    if action == "build":
        r = snap.build(DB, args["jobs"])
        return {
            "path": str(DB),
            "counts": r["counts"],
            "jobs": len(r["samples"]),
            "bytes": r["bytes"],
            "build_ms": r["build_ms"],
        }
    if action == "batch":
        return read(snap.batch, snap.unjson(args["input"].read_bytes()), current=args["current"])
    if action == "page":
        out = args["out"]
        snap.ensure(out.suffix.lower() == ".png", "需指定新 PNG 文件")
        png = page_png(args["paper"], args["page"], args["width"])
        with out.open("xb") as f:
            f.write(png)
        return {"path": str(out.resolve()), "bytes": len(png)}
    fn = args.pop("fn")
    output = args.pop("out", None)
    if output is not None:
        snap.ensure(output.suffix.lower() == ".json" and not output.exists(), "清单必须是新的 JSON 文件")
    result = fn(**args)
    if output is not None:
        with output.open("x", encoding="utf8") as stream:
            stream.write(
                json.dumps(result["manifest"], ensure_ascii=False, indent=2, allow_nan=False) + "\n"
            )
        result["path"] = str(output.resolve())
    return result


if __name__ == "__main__":
    try:
        result = main()
        if result is not None:
            print(snap.encode(dict(version=engine.VERSION, ok=True, **result)))
    except Exception as exc:  # noqa: BLE001 - CLI exposes one JSON error even for optional SDK failures
        payload = {
            "version": engine.VERSION,
            "ok": False,
            "error": {"code": type(exc).__name__, "message": str(exc)},
        }
        try:
            import feedback

            if feedback.should_suggest_feedback(exc):
                hint = feedback.build_feedback_hint(command=" ".join(sys.argv[1:]))
                payload["feedback"] = hint
                print(feedback.stderr_hint(hint), file=sys.stderr)
        except Exception:
            pass
        print(snap.encode(payload))
        sys.exit(2)
