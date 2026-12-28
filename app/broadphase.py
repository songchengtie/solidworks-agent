"""Sweep on the sparsest axis. Report only candidates; keep the spatial index bounded."""

from collections import Counter
from atlas import ROOT, page, ensure
from sweep6 import index


COVERAGE = ("unmeasured", "blocked", "unknown", "review", "classified")


def local_coverage(v, ids):
    """One bucket per candidate. A scan hit alone is not a local measurement."""
    row = v.pairs.get(ids)
    if row is not None:
        if row["status"] == "unknown":
            # A scan can downgrade a determinate local classification. Its
            # preserved evidence belongs with disputes, not failed local reads.
            if row.get("local_evidence", {}).get("status") in (
                "overlap", "separated", "zero_within_tolerance"
            ):
                return "review", None
            return "unknown", None
        scan = row.get("whole_scan", {}).get("status")
        if scan in ("positive_but_conflicting_volume", "review") or (
            scan == "not_reported" and row["status"] == "overlap"
        ) or (ids in v.detected and row["status"] != "overlap"):
            return "review", None
        return "classified", None
    a, b = (v.nodes[i] for i in ids)
    if not a.resolved or not b.resolved or a.gap or b.gap or not a.box or not b.box:
        return "blocked", "unverified_geometry"
    if a.space["solids"] * b.space["solids"] > 256:
        return "blocked", "body_pair_limit"
    if not v.rebuilt:
        return "blocked", "rebuild_required"
    return "unmeasured", None


def candidates(v, scope=ROOT, other="", direct=False, offset=0, limit=8, coverage="all", scan_only=False):
    ensure(coverage in ("all", *COVERAGE), "coverage 可选 all、" + "、".join(COVERAGE))
    ensure(not scan_only or v.scan is not None, "没有整装扫描记录，无法筛选仅整装报告的候选")
    ensure(not scan_only or coverage in ("all", "unmeasured", "blocked"),
           "scan_only 只可配合 all、unmeasured 或 blocked")
    left = v.subtree(v.get(scope).id)
    right = v.subtree(v.get(other).id) if other else set()
    ensure(not left.intersection(right), "两个模块范围不能互相包含")
    page([], offset, limit)
    selected = left | right
    parts = [v.nodes[i] for i in v.parts if i in selected and v.nodes[i].box]
    missed = [i for i in v.parts if i in selected and not v.nodes[i].box]
    count_a = sum(n.id in left for n in parts)
    all_count = count_a * (len(parts) - count_a) if other else len(parts) * (len(parts) - 1) // 2
    ax, spatial = index(v)
    counts = Counter()
    coverage_counts = Counter()
    rows = []

    def selected_pair(i, j):
        return i in selected and j in selected and (not other or (i in left) != (j in left))

    for i, j in spatial:
        if not selected_pair(i, j):
            continue
        ids = i, j
        links = v.graph.get(i, {}).get(j, ())
        fallback = not v.nodes[i].box or not v.nodes[j].box
        if fallback:
            counts["candidate_only"] += 1
        counts["candidates"] += 1
        counts["direct_mates" if links else "without_direct_mates"] += 1
        if ids in v.detected:
            counts["confirmed_positive_pairs"] += 1
        if direct and not links:
            continue
        bucket, blocked = local_coverage(v, ids)
        coverage_counts[bucket] += 1
        only_scan = ids in v.detected and ids not in v.pairs
        if only_scan:
            counts["scan_without_local"] += 1
        if scan_only and not only_scan:
            continue
        if coverage != "all" and bucket != coverage:
            continue
        if offset <= counts["returned_scope"] < offset + limit:
            rows.append(
                dict(
                    a=v.nodes[i].short(),
                    b=v.nodes[j].short(),
                    candidate_only=fallback,
                    coverage=bucket,
                    blocked_reason=blocked,
                    mate_count=len(links),
                    local=v.pairs.get(ids),
                    scan_hit=v.detected.get(ids),
                )
            )
        counts["returned_scope"] += 1
    missing_hits = [
        v.detected[i, j]
        for i, j in v.detected
        if selected_pair(i, j) and (not v.nodes[i].box or not v.nodes[j].box)
    ]
    total = counts["returned_scope"]
    return v.result(
        scope=scope,
        other=other or None,
        axis="XYZ"[ax],
        measured_parts=len(parts),
        unknown_parts=len(missed),
        all_measured_pairs=all_count,
        all_box_pairs=all_count,
        coverage=coverage,
        coverage_counts={k: coverage_counts[k] for k in COVERAGE},
        whole_scan_measured=v.scan is not None,
        scan_only=scan_only,
        scan_without_local=counts["scan_without_local"] if v.scan is not None else None,
        candidates=counts["candidates"],
        candidates_with_verified_boxes=counts["candidates"] - counts["candidate_only"],
        candidate_only=counts["candidate_only"],
        direct_mates=counts["direct_mates"],
        without_direct_mates=counts["without_direct_mates"],
        scan_positives_in_candidates=counts["confirmed_positive_pairs"] if v.scan else None,
        scan_hits_without_box=len(missing_hits),
        unbounded_sample=missing_hits[:5],
        extra_filter="with_direct_mate" if direct else None,
        offset=offset,
        total=total,
        next_offset=offset + limit if offset + limit < total else None,
        rows=rows,
        meaning="包围盒间距不超过 0.0001 mm 的候选，边界不一致时用三个范围的并集并标记 candidate_only。"
                "all_box_pairs 与兼容字段 all_measured_pairs 只计有包围盒的组合，不代表实体对已测。"
                "coverage_counts 与 scan_without_local 按范围与 direct 筛选后、分页与 coverage、scan_only 筛选前统计。"
                "scan_only 只列整装已报且局部无记录的候选。"
                "unmeasured 可补测，blocked 当前不能测，unknown 局部未定，review 与整装待核，"
                "classified 局部已分类且无已知争议。整装未测或未报告均不证明有净空。",
    )


def external_candidates(v, covered, offset, limit):
    page([], offset, limit)
    rows = []
    count = 0
    missing = sum(n.box is None for n in (v.nodes[k] for k in v.parts))
    _, spatial = index(v)
    for ids in spatial:
        i, j = ids
        if (i in covered) == (j in covered):
            continue
        if j in covered:
            i, j = j, i
        if offset <= count < offset + limit:
            rows.append(
                dict(
                    inside=v.nodes[i].short(),
                    outside=v.nodes[j].short(),
                    candidate_only=not v.nodes[i].box or not v.nodes[j].box,
                    direct_mates=len(v.graph.get(i, {}).get(j, ())),
                    local=v.pairs.get(ids),
                    scan_hit=v.detected.get(ids),
                )
            )
        count += 1
    unbounded = [
        entry
        for (i, j), entry in v.detected.items()
        if (i in covered) != (j in covered) and (not v.nodes[i].box or not v.nodes[j].box)
    ]
    return dict(
        total=count,
        offset=offset,
        next_offset=offset + limit if offset + limit < count else None,
        rows=rows,
        unmeasured_parts=missing,
        scan_hits_without_box=len(unbounded),
        unbounded_sample=unbounded[:5],
    )
