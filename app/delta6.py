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


def overlaps(a, b):
    if not a.scan or not b.scan:
        return {"both_measured": False, "meaning": "两份快照均需登记整装检测"}, []

    def mapped(v):
        return {
            tuple(sorted((v.nodes[i].name, v.nodes[j].name))): x["overlap_mm3"]
            for (i, j), x in v.clashes.items()
        }

    previous, current = mapped(a), mapped(b)
    excluded = set()
    for v in (a, b):
        for item in v.uncertain:
            excluded.add(tuple(sorted(v.nodes[k].name for k in item["ids"])))
    changed = []
    for names in sorted(set(previous) | set(current)):
        if names in excluded or any(k not in a.paths or k not in b.paths for k in names):
            excluded.add(names)
            continue
        old = previous.get(names, 0.0)
        new = current.get(names, 0.0)
        if math.isclose(old, new, abs_tol=1e-6, rel_tol=1e-6):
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
        excluded_keys=len(excluded),
        changes=len(changed),
        counts=dict(Counter(it["change"] for it in changed)),
        meaning="两次静态检测的报告差值。零代表未报告正交叠，有疑点或无法匹配的记录单独排除。",
    ), changed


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
    detail, changed = overlaps(a, b)
    references = reference_changes(a, b)
    cache_plan = invalidation_plan(a, b, rows, links, detail, changed, references)
    sections = {"instances": rows, "mates": links, "overlaps": changed, "references": references}
    ensure(show in sections, "show 取 instances、mates、references 或 overlaps")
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
        **page(sections[show], offset, limit),
        caveat="按完整实例路径、配合所有者和名称对齐。文件摘要变化不等于几何变化。重命名按移除和新增报告。配合比较涵盖状态、类型、参考件、特征名、直径和部分设置，不判拓扑等价。",
    )
