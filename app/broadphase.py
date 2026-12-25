"""Sweep on the sparsest axis. Report only candidates; keep the spatial index bounded."""

from collections import Counter
from atlas import ROOT, page, ensure
from sweep6 import index


def candidates(v, scope=ROOT, other="", direct=False, offset=0, limit=8):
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
        if offset <= counts["returned_scope"] < offset + limit:
            rows.append(
                dict(
                    a=v.nodes[i].short(),
                    b=v.nodes[j].short(),
                    candidate_only=fallback,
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
        meaning="实测包围盒距离不超过 0.0001 mm 的候选，附加边界不一致时三个范围并集的候选。后者标记 candidate_only，不认定净空。未核实件不计入 all_measured_pairs。",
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
