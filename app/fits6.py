"""Candidate fit of two finite, near-parallel full cylinders. Dimensions come from analytic faces."""

from collections import Counter
import math

from atlas import ensure, page
from brief6 import boundary
import spatial as geo
import shape6
from sweep6 import index

PARALLEL = 1.0e-6


def cylinders(v, instance, role="all", diameter_mm=None, offset=0, limit=8):
    n = v.get(instance)
    ensure(not n.assembly, "按零件安装位置查看圆柱面，装配模块请先查 find")
    ensure(role in ("all", "bore", "outer"), "role 取 all、bore、outer")
    ensure(
        diameter_mm is None
        or type(diameter_mm) in (int, float)
        and math.isfinite(diameter_mm)
        and diameter_mm > 0,
        "直径需为正数",
    )
    data = shape6.read(v)
    part = data.parts.get(n.id)
    rows = [
        c
        for c in data.cylinders.get(n.id, ())
        if (role == "all" or c["role"] == role)
        and (diameter_mm is None or abs(c["diameter_mm"] - diameter_mm) <= geo.TOL)
    ]
    rows.sort(key=lambda c: (c["role"], c["diameter_mm"], c["face"]))
    return v.result(
        shape_job=data.job,
        instance=n.short(),
        measured=part is not None,
        issues=data.notes.get(n.id, []),
        scope="仅统计实测两端整圆且侧面积吻合的完整圆柱面。面序号只在该几何记录的此实例中有效。总装坐标 mm。孔段可能是盲孔、台阶孔的一段或轴套。",
        observed={k: part[k] for k in ("faces", "other_cylinders", "unread_faces")} if part else None,
        **page(rows, offset, limit),
    )


def dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def sub(a, b):
    return [a[k] - b[k] for k in range(3)]


def test_fit(bore, shaft, band):
    axis = bore["axis"]
    orient = dot(axis, shaft["axis"])
    if abs(orient) < 1.0 - 1.0e-10:
        return None
    if math.sqrt(max(0.0, 1.0 - min(1.0, orient**2))) > PARALLEL:
        return None
    origin = bore["center_mm"]
    ends = [sub(r, origin) for r in shaft["rims_mm"]]
    t = [dot(q, axis) for q in ends]
    radius = bore["diameter_mm"] * 0.5
    r = shaft["diameter_mm"] * 0.5
    half = bore["length_mm"] * 0.5
    lo = max(-half, min(t))
    hi = min(half, max(t))
    if hi - lo <= geo.TOL:
        return None

    # Compute the radial offset at both ends of the actual axial intersection.
    def error(at):
        fraction = (at - t[0]) / (t[1] - t[0])
        return math.sqrt(
            sum((ends[0][k] + (ends[1][k] - ends[0][k]) * fraction - axis[k] * at) ** 2 for k in range(3))
        )

    delta = [error(lo), error(hi)]
    if max(delta) >= radius or max(delta) - min(delta) > geo.TOL:
        return None
    gap = radius - r - max(delta)
    if abs(gap) > band + geo.TOL:
        return None
    prediction = (
        "radial_clearance" if gap > geo.TOL else "radial_excess" if gap < -geo.TOL else "nominal_fit"
    )
    shaft_span = sorted(max(0.0, min(shaft["length_mm"], (at - t[0]) / orient)) for at in (lo, hi))
    return dict(
        axis_offset_mm=max(delta),
        radial_gap_mm=gap,
        axial_overlap_mm=hi - lo,
        outer_interval_mm=shaft_span,
        bore_interval_mm=[lo + half, hi + half],
        axial_coverage_of_bore=(hi - lo) / bore["length_mm"],
        geometry=prediction,
    )


def matches(v, instance, scope="file", other="", band_mm=1.0, offset=0, limit=8, order="gap"):
    page([], offset, limit)
    ensure(order in ("gap", "axial"), "order 取 gap 或 axial")
    n, picks, covered = boundary(v, instance, scope)
    ensure(not n.assembly, "选择叶子零件的一个安装位置。scope=file 可查看同一零件的所有位置")
    ensure(
        type(band_mm) in (int, float) and math.isfinite(band_mm) and 0 <= band_mm <= 100,
        "带宽需为 0 至 100 mm",
    )
    target = v.get(other) if other else None
    alternatives = v.subtree(target.id) if target else None
    ensure(
        not target or not covered.intersection(alternatives),
        "两个范围含同一实例，缩小范围或改用 occurrence",
    )
    data = shape6.read(v)
    count = Counter()
    tested = set(picks)
    pairs = set()
    result = []

    def end(k, c):
        return dict(id=k, face=c["face"], diameter_mm=c["diameter_mm"], length_mm=c["length_mm"])

    for ids in index(v)[1]:
        i, j = ids
        if (i in covered) == (j in covered):
            continue
        if j in covered:
            i, j = j, i
        if target and j not in alternatives:
            continue
        count["candidate_pairs"] += 1
        tested.add(j)
        if i not in data.parts or j not in data.parts:
            count["unmeasured_pairs"] += 1
            continue
        for a in data.cylinders[i]:
            for b in data.cylinders[j]:
                if a["role"] == b["role"]:
                    continue
                left, x, right, y = (i, a, j, b) if a["role"] == "bore" else (j, b, i, a)
                fit = test_fit(x, y, band_mm)
                if fit is None:
                    continue
                pairs.add(ids)
                direct = v.graph.get(i, {}).get(j, ())
                result.append(
                    dict(
                        bore=end(left, x),
                        outer=end(right, y),
                        direct_mates=len(direct),
                        local=v.pairs.get(ids),
                        scan_hit=v.detected.get(ids),
                        **fit,
                    )
                )
                count[fit["geometry"]] += 1
                if not direct:
                    count["no_direct_mate"] += 1
    result.sort(
        key=lambda r: (
            r["radial_gap_mm"],
            r["axis_offset_mm"],
            -r["axial_overlap_mm"],
            r["bore"]["id"],
            r["bore"]["face"],
            r["outer"]["id"],
            r["outer"]["face"],
        )
    )
    if order == "axial":
        result.sort(
            key=lambda r: (r["outer"]["id"], r["outer"]["face"], r["outer_interval_mm"], r["bore"]["id"])
        )
    section = page(result, offset, limit)
    for row in section["rows"]:
        for k in ("bore", "outer"):
            row[k]["path"] = v.nodes[row[k]["id"]].name
    unresolved = sorted(
        i
        for i in tested
        if i not in data.parts
        or any(k in data.notes.get(i, ()) for k in ("cylinder_outside_body", "unread_faces"))
    )
    return v.result(
        instance=n.short(),
        order=order,
        intervals="每段从 cylinders 给出的该圆柱面 rims_mm 第一端起算，沿该面 axis 取正。不同外柱面的里程不可串接。",
        uses=len(picks),
        scope=scope,
        other=other or None,
        shape_job=data.job,
        band_mm=band_mm,
        counts=dict(count),
        paired_occurrences=len(pairs),
        **section,
        missing_bounds_in_assembly=len(v.parts) - v.root.measured,
        partial_positions=len(unresolved),
        partial_sample=unresolved[:5],
        excluded_cylindrical_faces=sum(data.parts[i]["other_cylinders"] for i in tested if i in data.parts),
        meaning="筛选有轴向重合的平行整圆柱面，外柱轴线在孔半径内，按半径差减轴距估算单边余量，绝对值不超过 band_mm。负值表示可能越过孔壁。多段面分列。local 是整对零件复测。不能据此判定螺纹、受力、可装入或全行程。",
    )
