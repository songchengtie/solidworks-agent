"""Axis-aligned solid extents in the root assembly, in millimetres."""

import math
from itertools import product


TOL = 1e-4
UNIT = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]


def finite(seq, size):
    return (
        isinstance(seq, (tuple, list))
        and len(seq) == size
        and all(type(z) in (float, int) and math.isfinite(z) for z in seq)
    )


def valid(box):
    return finite(box, 6) and all(box[i] <= box[i + 3] for i in range(3))


def span(box):
    return [box[i + 3] - box[i] for i in range(3)]


def center(box):
    return [(box[i] + box[i + 3]) / 2 for i in range(3)]


def merge(boxes):
    if not boxes:
        return None
    return [(min if i < 3 else max)(b[i] for b in boxes) for i in range(6)]


def signed_overlap(a, b):
    return [min(a[k + 3], b[k + 3]) - max(a[k], b[k]) for k in range(3)]


def overlap_capacity(a, b):
    return math.prod(max(0.0, z + 2 * TOL) for z in signed_overlap(a, b))


def gap(a, b):
    """Shortest distance between two validated axis-aligned boxes."""
    # Only disjoint axes contribute. This is the inner loop of nearby().
    x = a[0] - b[3] if a[0] > b[3] else b[0] - a[3] if b[0] > a[3] else 0
    y = a[1] - b[4] if a[1] > b[4] else b[1] - a[4] if b[1] > a[4] else 0
    z = a[2] - b[5] if a[2] > b[5] else b[2] - a[5] if b[2] > a[5] else 0
    return math.sqrt(sum((x ** 2, y ** 2, z ** 2)))


def inside(point, box, tol=TOL):
    return (
        finite(point, 3)
        and valid(box)
        and all(box[k] - tol <= point[k] <= box[k + 3] + tol for k in range(3))
    )


def transform(local, pose, vector=False):
    return [
        sum(local[k] * pose[3 * k + i] for k in range(3)) + (0 if vector else pose[i + 9]) for i in range(3)
    ]


def relative_pose(source, target):
    # From definition coordinates back to this component, then out to its root occurrence.
    if not rigid(source) or not rigid(target):
        return None
    m = [
        sum(source[3 * k + i] * target[3 * k + j] for k in range(3)) for i, j in product(range(3), repeat=2)
    ]
    origin = transform(source[9:12], m, True)
    return m + [target[9 + i] - origin[i] for i in range(3)]


def rigid(m):
    return finite(m, 12) and all(
        abs(sum(m[3 * i + k] * m[3 * j + k] for k in range(3)) - int(i == j)) < 1e-6
        for i, j in product(range(3), repeat=2)
    )


def solid(row):
    """Do not fall back to the approximate display box or the component origin."""
    if row.get("suppression") not in (2, 3):
        return None, "unresolved_or_suppressed"
    if not rigid(row.get("pose")):
        return None, "pose"
    data = row.get("space") or {}
    if not data:
        return None, "no_solid_capture"
    if not valid(data.get("box_mm")) or data.get("solid_error") or not data.get("solids"):
        return None, "no_solid_extent"
    if data.get("checked_solids") != data["solids"] or data.get("check_error"):
        return None, "copy_unchecked"
    if not 0 <= data.get("max_delta_mm", math.inf) <= TOL:
        return None, "inconsistent_extent"
    if not valid(data.get("copy_box_mm")):
        return None, "copy_unchecked"
    if any(abs(a - b) > TOL for a, b in zip(data["copy_box_mm"], data["box_mm"], strict=True)):
        return None, "inconsistent_extent"
    return data["box_mm"], None


def world_detail(e, pose):
    """Coordinates in a face definition are expressed in the mate owner's frame."""
    data = {
        k: e[k]
        for k in ("entity", "surface", "selection_type", "feature", "diameter_mm", "inner", "curve")
        if k in e
    }
    if pose:
        for key in ("point_mm", "axis"):
            if finite(e.get(key), 3):
                data[key] = transform(e[key], pose, key == "axis")
        if e.get("rims_mm") and all(finite(v, 3) for v in e["rims_mm"]):
            data["rims_mm"] = [transform(v, pose) for v in e["rims_mm"]]
    return data


def region_score(query, bounds):
    distance = gap(query, bounds)
    overlap = signed_overlap(query, bounds)
    return {
        "box_gap_lower_mm": distance,
        "span_overlap_mm": overlap,
        "candidate": "separate_boxes" if distance > TOL else "requires_solid_check",
    }
