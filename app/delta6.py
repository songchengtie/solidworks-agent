"""Conservative comparison. A path change is removal plus addition, not an inferred rename."""

from __future__ import annotations
from collections import Counter, defaultdict
import json
import math
from atlas import ROOT, ensure, page
import spatial as geo
from incremental6 import invalidation_plan


def mate_signature(v, link):
    m = link.source
    # Component identity is scoped by the parent path. Entity order is significant.
    entities = tuple(
        (
            e.get("component"),
            e.get("file"),
            e.get("config"),
            e.get("entity"),
            e.get("surface"),
            (e.get("feature") or {}).get("name"),
            tuple(e.get("segment_id") or ()),
            e.get("inner"),
            round(e["diameter_mm"], 6) if e.get("diameter_mm") is not None else None,
        )
        for e in m["entities"]
    )
    return (
        m["kind"],
        m.get("error"),
        m.get("warning"),
        m.get("suppressed"),
        link.active,
        m.get("lock_rotation"),
        m.get("alignment"),
        m.get("in_place_component"),
        m.get("distance_mm"),
        m.get("limit"),
        m.get("numerator"),
        m.get("denominator"),
        m.get("reverse"),
        entities,
    )


def mates(v):
    grouped = defaultdict(Counter)
    for link in v.links.values():
        owner = v.nodes[link.scope]
        grouped[(owner.name, owner.doc[0], owner.doc[1], link.source["name"])][mate_signature(v, link)] += 1
    return grouped


def reference_changes(a, b):
    """Compare reference evidence as multisets. Enumeration order can change."""
    def index(view):
        groups = defaultdict(Counter)
        for row in view.reference_rows:
            label = (row["record_file"], row["record_config"], row["name"] or "")
            evidence = {k: v for k, v in row.items() if k != "reference_index"}
            groups[label][json.dumps(evidence, sort_keys=True, ensure_ascii=False)] += 1
        return groups

    left, right = index(a), index(b)
    return [dict(file=k[0], config=k[1], name=k[2],
                 removed=sum((left[k] - right[k]).values()), added=sum((right[k] - left[k]).values()))
            for k in sorted(left.keys() | right.keys()) if left[k] != right[k]]


def overlaps(a, b, *, excluded_rows=None):
    if not a.scan or not b.scan:
        return dict(both_measured=False, before_measured=bool(a.scan), after_measured=bool(b.scan),
                    meaning="两份快照均需登记整装检测"), []

    def mapped(v):
        return {
            tuple(sorted((v.nodes[i].name, v.nodes[j].name))): x["overlap_mm3"]
            for (i, j), x in v.clashes.items()
        }

    previous, current = mapped(a), mapped(b)
    def review(v):
        by_path = defaultdict(list)
        for item in v.uncertain:
            key = tuple(sorted(v.nodes[k].name for k in item["ids"]))
            by_path[key].append(item)
        absent = frozenset(getattr(v, "missing_scan_poses", ()))
        return by_path, absent, len(absent) != v.scan["missing_poses"]

    before, gaps_a, gap_unknown_a = review(a)
    after, gaps_b, gap_unknown_b = review(b)
    excluded = 0
    scopes = Counter()
    reasons = Counter()
    changed = []

    def side(v, hits, gaps, unknown, positive, names):
        entries = hits.get(names, ())
        why = {code for entry in entries for code in (entry.get("reasons") or ["unverified_hit"])}
        if unknown:
            why.add("unlocated_pose_gap")
        if not gaps.isdisjoint(names):
            why.add("missing_scan_pose")
        if any(k not in v.paths for k in names):
            why.add("missing_path")
        return dict(job=v.scan.get("job"), positive_mm3=positive.get(names),
                    uncertain_entries=len(entries), reasons=sorted(why))

    for names in sorted(previous.keys() | current.keys() | before.keys() | after.keys()):
        if (gap_unknown_a or gap_unknown_b or names in before or names in after
                or not gaps_a.isdisjoint(names) or not gaps_b.isdisjoint(names)
                or any(k not in a.paths or k not in b.paths for k in names)):
            left = side(a, before, gaps_a, gap_unknown_a, previous, names)
            right = side(b, after, gaps_b, gap_unknown_b, current, names)
            scope = ("unassigned" if len(names) != 2 else
                     "within" if names[0] == names[1] else "cross")
            excluded += 1
            scopes[scope] += 1
            reasons.update(set(left["reasons"]) | set(right["reasons"]))
            if excluded_rows is not None:
                excluded_rows.append(dict(paths=names, scope=scope, before=left, after=right, delta_mm3=None))
            continue
        old = previous.get(names, 0.0)
        new = current.get(names, 0.0)
        if names in previous and names in current and math.isclose(old, new, abs_tol=1e-6, rel_tol=1e-6):
            continue
        changed.append(
            dict(
                pair=names,
                before_mm3=old,
                after_mm3=new,
                delta_mm3=new - old,
                change="new_report"
                if old == 0
                else "no_longer_reported"
                if new == 0
                else "increased"
                if new > old
                else "decreased",
            )
        )
    complete = (
        not excluded
        and not (a.scan["missing_poses"] or b.scan["missing_poses"])
        and a.paths.keys() == b.paths.keys()
    )
    return dict(
        both_measured=True,
        comparable_all=complete,
        excluded_keys=excluded,
        excluded_by_scope=dict(sorted(scopes.items())),
        excluded_by_reason=dict(sorted(reasons.items())),
        missing_poses=dict(before=a.scan["missing_poses"], after=b.scan["missing_poses"]),
        unmatched_paths=dict(before=len(a.paths.keys() - b.paths.keys()), after=len(b.paths.keys() - a.paths.keys())),
        changes=len(changed),
        counts=dict(Counter(it["change"] for it in changed)),
        meaning="overlaps 只列可比的静态报告差值。零代表未报告正交叠。用 show=excluded 查排除的路径组合，"
                "同一原因每组只计一次，不同原因可重叠。positive_mm3 仅列该侧可核的正值，空值不能当零。"
                "空页不代表可比，仍需查 comparable_all、缺位姿数和未对齐的路径数。",
    ), changed


def pair_changes(a, b):
    """Compare local evidence only on the same paths and document/config pairs."""
    from pairs6 import VOLUME_ABS_MM3, VOLUME_REL, equivalent

    def index(v):
        result = {}
        for ids, row in v.pairs.items():
            paths = tuple(sorted(v.nodes[i].name for i in ids))
            ensure(paths not in result, "重复安装位对")
            result[paths] = row
        return result

    def brief(row):
        if row is None:
            return None
        data = {k: row[k] for k in (
            "job", "status", "distance_mm", "overlap_mm3", "reasons", "failed_check",
            "whole_scan", "conflicting_observations", "other_job", "additional_jobs"
        ) if k in row}
        if "local_evidence" in row:
            data["local_evidence"] = brief(row["local_evidence"])
        return data

    before, after = index(a), index(b)
    rows = []
    counts = Counter()
    for paths in sorted(before.keys() | after.keys()):
        x, y = before.get(paths), after.get(paths)
        distance = volume = same = None
        if x is None or y is None:
            change = "before_only" if y is None else "after_only"
        elif any(a.nodes[a.paths[p]].doc != b.nodes[b.paths[p]].doc for p in paths):
            change = "reference_changed"
        else:
            # The scan may have replaced a definite local result with an unknown.
            left, right = (item.get("local_evidence", item) for item in (x, y))
            same = equivalent(left, right) and equivalent(right, left)
            counts["matching_status"] += left["status"] == right["status"]
            counts["matching_readings"] += same
            if "unknown" in (left["status"], right["status"]):
                change = "unknown"
            elif any("local_evidence" in item or item.get("whole_scan", {}).get("status") in
                     ("review", "positive_but_conflicting_volume") for item in (x, y)):
                change = "scan_review"
            elif same:
                counts["equivalent"] += 1
                continue
            else:
                change = "changed"
                distance = y["distance_mm"] - x["distance_mm"]
                volume = y["overlap_mm3"] - x["overlap_mm3"]
        counts[change] += 1
        rows.append(dict(pair=paths, change=change, before=brief(x), after=brief(y),
                         matching_readings=same, local_delta_mm=distance, local_delta_mm3=volume))
    return dict(
        before=len(before), after=len(after), both_measured=bool(before and after),
        common=len(before.keys() & after.keys()),
        before_scan=a.scan is not None, after_scan=b.scan is not None,
        distance_abs_mm=geo.TOL, volume_abs_mm3=VOLUME_ABS_MM3, volume_relative=VOLUME_REL,
        listed=len(rows),
        **{key: counts[key] for key in (
            "before_only", "after_only", "reference_changed", "unknown", "scan_review",
            "equivalent", "changed", "matching_status", "matching_readings"
        )},
        meaning="按完整安装位路径对齐。单侧测过的配对不记零。matching_status 与 matching_readings 统计同引用的局部记录复现，"
                "可包含两次相同的未知或争议。仅当局部均已判定且整装无已知冲突时计算局部差值（后减前）。"
                "局部容差见 distance_abs_mm、volume_abs_mm3 和 volume_relative，体积满足绝对或相对任一项即可。"
                "用 show=pairs 查看 listed 项，equivalent 对不展开。没有整装记录时只核局部。",
    ), rows


def compare(a, b, show="instances", offset=0, limit=8):
    ensure(
        a.file == b.file and a.config == b.config, "仅比较同名总装、同一根配置。不会猜版本改名或坐标重置。"
    )
    rows = []
    totals = Counter()
    for path in sorted((a.paths.keys() | b.paths.keys()) - {""}):
        old = a.nodes.get(a.paths.get(path))
        new = b.nodes.get(b.paths.get(path))
        changes = []
        detail = {}
        if old is None or new is None:
            changes.append("added" if new else "removed")
        else:
            if old.doc != new.doc:
                changes.append("reference")
                detail.update(before_doc=old.doc, after_doc=new.doc)
            f = a.docs.get(old.doc, {})
            g = b.docs.get(new.doc, {})
            if f.get("owner") or g.get("owner"):
                if f.get("sha256") != g.get("sha256"):
                    changes.append("embedded_owner_changed")
            elif f.get("sha256") != g.get("sha256"):
                changes.append("file_bytes")
            fields = (
                "suppression",
                "constraint_status",
                "fixed_position",
                "pattern_instance",
                "mirrored",
                "virtual",
            )
            for key in fields:
                if old.row.get(key) != new.row.get(key):
                    changes.append(key)
                    detail[key] = [old.row.get(key), new.row.get(key)]
            if old.resolved and new.resolved:
                p = old.row["pose"]
                q = new.row["pose"]
                dt = math.dist(p[9:], q[9:])
                dr = math.dist(p[:9], q[:9])
                if dt > geo.TOL or dr > 1e-6:
                    changes.append("placement")
                    detail.update(origin_shift_mm=dt, rotation_matrix_delta=dr)
            if old.gap != new.gap:
                changes.append("bounds_coverage")
            if not old.gap and not new.gap and old.box and new.box:
                delta = max(abs(x - y) for x, y in zip(old.box, new.box, strict=True))
                if delta > geo.TOL:
                    changes.append("box")
                    detail["max_extent_change_mm"] = delta
            if old.space.get("hidden") != new.space.get("hidden"):
                changes.append("hidden")
        if changes:
            totals.update(changes)
            rows.append(
                dict(
                    path=path,
                    before=old.id if old else None,
                    after=new.id if new else None,
                    changes=changes,
                    **detail,
                )
            )
    before = mates(a)
    after = mates(b)
    links = []
    for key in sorted(before.keys() | after.keys()):
        if before[key] != after[key]:
            links.append(
                dict(
                    scope=key[0] or ROOT,
                    file=key[1],
                    config=key[2],
                    name=key[3],
                    changes="added" if not before[key] else "removed" if not after[key] else "modified",
                )
            )
    excluded = []
    detail, changed = overlaps(a, b, excluded_rows=excluded if show == "excluded" else None)
    references = reference_changes(a, b)
    sections = {"instances": rows, "mates": links, "overlaps": changed, "references": references,
                "excluded": excluded}
    extra = {}
    pair_stats = None
    # Evidence reuse cannot depend on which page the user is viewing.
    if show == "pairs" or a.pairs or b.pairs:
        pair_stats, sections["pairs"] = pair_changes(a, b)
        if show in ("pairs", "instances"):
            extra["pair_comparison"] = pair_stats
    cache_plan = invalidation_plan(a, b, rows, links, detail, changed, references, pair_stats=pair_stats)
    ensure(show in sections, "show 取 instances、mates、references、overlaps、excluded 或 pairs")
    return b.result(
        before_job=a.meta["job"],
        before_snapshot=a.seed[:16],
        before_rebuilt=a.rebuilt,
        before_gate=a.audit["sketch_gate"],
        changed_instances=len(rows),
        counts=dict(totals),
        changed_mates=len(links),
        changed_reference_features=len(references),
        overlap_comparison=detail,
        cache_plan=cache_plan,
        show=show,
        **extra,
        **page(sections[show], offset, limit),
        caveat="按完整实例路径、配合所有者和名称对齐。文件摘要变化不等于几何变化。重命名按移除和新增报告。配合比较涵盖状态、类型、参考件、特征名、直径和部分设置，不判拓扑等价。",
    )
