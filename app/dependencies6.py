"""Compare stored reference diagnostics to the sealed batch. No path probing or substitution."""
from __future__ import annotations

from collections import Counter, defaultdict
import ntpath
from pathlib import PurePosixPath

from atlas import page
from snapshot import ensure
import snapshot as snap

KINDS = ("missing", "missing_configuration", "ambiguous", "indirect", "duplicates")


def normalized(text):
    # Match Windows paths, not search tokens. Full text folding would merge
    # separate dependencies (e.g. ß and ss) and even sibling root folders.
    return ntpath.normcase(text).replace("\\", "/")


def hints(rows, inputs):
    # The whole batch may contain unrelated assemblies. Never treat an out-of-scope
    # match as a resolution, even if it is unique or all candidates have equal bytes.
    by_name = defaultdict(list)
    for path in sorted(inputs, key=normalized):
        by_name[normalized(path).rsplit("/", 1)[-1]].append(path)
    output = []
    for root in rows:
        folder = PurePosixPath(normalized(root["file"])).parent
        for item in [*root["issues"], *root["path_review"]]:
            name = normalized(item["name"])
            owner = PurePosixPath(normalized(item["file"])).parent
            requested = PurePosixPath(item["file"].replace("\\", "/")).parent / item["name"]
            code = item.get("code")
            if code == "missing_dependency":
                kind = "missing"
            elif code == "missing_configuration":
                kind = "missing_configuration"
            elif code == "ambiguous_dependency":
                kind = "ambiguous"
            elif not code and "different_directory" in item:
                kind = "indirect" if item["different_directory"] else "duplicates"
            else:
                raise ValueError("未知引用诊断类型")
            all_names = by_name[name]
            inside = [f for f in all_names if PurePosixPath(normalized(f)).is_relative_to(folder)]
            local = [f for f in inside if PurePosixPath(normalized(f)).parent == owner]
            # For missing items only, offer *name* matches elsewhere in this batch.
            paths = all_names if kind == "missing" else inside
            digests = {inputs[f] for f in paths}
            output.append(dict(
                root=root["file"], owner=item["file"], name=item["name"], kind=kind,
                owner_relative=requested.as_posix(), beside_owner=bool(local),
                in_scope=len(inside), candidates=len(paths), distinct_content=len(digests),
                conflicts=len(digests) > 1, paths=paths[:12], paths_truncated=len(paths) > 12,
                # Kept separate from the match list. This is what preflight found,
                # never a claim that SOLIDWORKS loaded this exact path.
                preflight_candidate=item.get("candidate"),
                **(dict(missing_configurations=item["missing"]) if kind == "missing_configuration" else {}),
            ))
    return sorted(output, key=lambda r: KINDS.index(r["kind"]))


def counts(items, stored_configs=False):
    tally = Counter(x["kind"] for x in items)
    by_kind = {k: tally[k] for k in KINDS}
    if not stored_configs:
        ensure(not tally["missing_configuration"], "缺配置记录与预检范围不符")
        by_kind["missing_configuration"] = None
    return dict(by_kind=by_kind,
                missing_with_name_match=sum(x["kind"] == "missing" and bool(x["candidates"]) for x in items),
                indirect_without_local=sum(x["kind"] == "indirect" and not x["beside_owner"] for x in items),
                conflicting_rows=sum(x["conflicts"] for x in items))


def config_coverage(roots, requested):
    ensure(all(("configuration_view" in row) == requested for row in roots), "配置视图与预检范围不符")
    if not requested:
        return dict(requested=False, opened=None, review_count=None, review_roots=None, by_status=None)
    reviews = [r["file"] for r in roots if r["configuration_view"]["review"]]
    views = [r["configuration_view"] for r in roots]
    statuses = Counter(item["status"] for v in views for item in v["entries"])
    return dict(requested=True, opened=sum(v["opened"] is True for v in views),
                review_count=len(reviews), review_roots=reviews[:40], roots_truncated=len(reviews) > 40,
                by_status=dict(statuses), unmatched_library=sum(len(v["unmatched_library"]) for v in views))


def report(job, file="", kind="", offset=0, limit=8):
    import records6 as db

    ensure(kind in ("", *KINDS), "kind 可选 " + "、".join(KINDS))
    page([], offset, limit)
    state, folder, stamp = db.state(job)
    db.sealed(state)
    req = snap.load(state, folder, "request.json")
    ensure(req["id"] == job and len(req["steps"]) == 1, "需要单步装配预检记录")
    step = req["steps"][0]
    ensure(step["op"] == "dependencies" and step.get("preflight") is True, "需要 preflight 记录")
    inputs = snap.load(state, folder, "input.json")
    ensure(inputs == snap.load(state, folder, "output.json"), "预检输入输出不一致")
    data = snap.load(state, folder, "references-1.json")
    roots = [normalized(r["file"]) for r in data]
    ensure(roots == [normalized(f) for f in step["files"]], "预检根装配清单不一致")
    ensure(len(set(roots)) == len(roots), "预检根装配路径重复，无法唯一识别")
    ensure(not file or normalized(file) in roots, "请指定预检中的完整装配相对路径")
    db.native_status(job, len(inputs))
    ensure(db.state(job)[2] == stamp, "核验期间预检任务已变更")
    scope = [r for r in data if not file or normalized(r["file"]) == normalized(file)]
    stored_configs = step.get("stored_configs") is True
    ensure(kind != "missing_configuration" or stored_configs, "此预检未读取配置，请用 --stored-configs 重新预检")
    configurations = config_coverage(scope, stored_configs)
    items = hints(scope, inputs)
    selected = [x for x in items if not kind or x["kind"] == kind]
    return dict(job=job, file=file, kind=kind, assemblies=len(scope), source_checked_now=True,
                counts=counts(items, stored_configs), configuration_coverage=configurations,
                **page(selected, offset, limit), cad_release="not_assessed",
                meaning="按引用行统计，不按零件去重。仅缺件行在整批中找同名候选。其余行仅看本装配目录树。"
                        "同名或同摘要不证明适用。owner_relative 给出引用方同目录位置供工作副本试验。"
                        "配置覆盖按总装及其保存视图中的文件统计。未复制、改名或修改引用，未确认实际加载路径、配置和几何。")
