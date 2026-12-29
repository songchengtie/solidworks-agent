"""Offline, view-relative dimension requests for rectangular hole arrays.

Adapted from row_location.py and turret_chains.py in
topsoname/solidworks-drawing-skill. See docs/third-party/hole-chains-MIT.txt.
"""
from __future__ import annotations

import math


def _number(value, field, *, positive=False):
    if (isinstance(value, bool) or not isinstance(value, (int, float))
            or not math.isfinite(value) or (positive and value <= 0)):
        raise ValueError(f"Invalid {field}: expected a {'positive ' if positive else ''}finite number")
    return float(value)


def _pair(pair, field, *, positive=False):
    if not isinstance(pair, (tuple, list)) or len(pair) != 2:
        raise ValueError(f"{field} requires two values")
    return [_number(v, field, positive=positive) for v in pair]


def _symmetric(value, field):
    if value is None:
        return None
    t = _number(value, field, positive=True)
    return [-t, t]


def _stations(values, name, extent, diameter):
    if not isinstance(values, (tuple, list)) or not values:
        raise ValueError(f"{name} must list at least one hole center")
    levels = sorted(_number(x, name) for x in values)
    radius = diameter / 2
    if levels[0] <= radius or levels[-1] >= extent - radius:
        raise ValueError(f"{name} rim must lie inside the projected rectangle")
    if any(b - a <= diameter for a, b in zip(levels, levels[1:])):
        raise ValueError(f"Duplicate, touching or overlapping holes along {name}")
    return [round(x - extent / 2, 9) for x in levels]


def _rim(item, *, countersink=False):
    fields = {"diameter_mm", "leader_mm", "tolerance_mm"}
    fields.update({"suffix"} if countersink else {"x_mm", "y_mm", "countersink"})
    if not isinstance(item, dict) or item.keys() - fields:
        raise ValueError("Unexpected hole or countersink specification")
    diameter = _number(item.get("diameter_mm"), "diameter_mm", positive=True)
    leader = _pair(item.get("leader_mm"), "leader_mm")
    extra = {}
    if "tolerance_mm" in item:
        limits = _pair(item["tolerance_mm"], "tolerance_mm")
        if limits[0] >= limits[1] or diameter + limits[0] <= 0:
            raise ValueError("tolerance_mm requires ordered limits and a positive minimum diameter")
        extra["tolerance_mm"] = limits
    if "suffix" in item:
        if not isinstance(item["suffix"], str):
            raise ValueError("suffix must be text")
        extra["suffix"] = item["suffix"]
    return diameter, leader, extra


def _target(xy, diameter=None):
    target = {"xy_mm": list(xy)}
    if diameter is not None:
        target["diameter_mm"] = diameter
    return target


def _place(segments, half_span, side, scale):
    """Adapt the upstream common lane and label clearance rule in paper mm."""
    occupied = []
    for mark in segments:
        along = "hv".index(mark["axis"])
        mid = sum(p["xy_mm"][along] for p in mark["targets"]) * scale / 2
        text = f"{mark['value_mm']:.6f}".rstrip("0").rstrip(".")
        half = (2.1 * len(text) + 1.7) / 2
        # Adjacent links share a line unless even their nominal labels collide.
        level = 0
        while any(row == level and mid - half < end + 1 for row, end in occupied):
            level += 1
        occupied.append((level, mid + half))
        lane = side * (half_span * scale + 10 + 8 * level)
        mark["at_mm"] = [round(p, 5) for p in ((mid, lane) if not along else (lane, mid))]
    return max(row for row, _ in occupied)


def hole_chains(view, size_mm, scale, groups, *, overall=True,
                overall_tol_mm=None, position_tol_mm=None) -> list[dict]:
    """Plan one or two confirmed rectangular arrays in a true-size projection.

    Each group lists all column and row stations (x_mm, y_mm) measured from
    the left and bottom edges in model mm. Their Cartesian product is the
    hole pattern. Pass the outer group first. Chains run below/left, then
    above/right. Both use the same origin edges. Place the diameter leaders
    explicitly using leader_mm in paper mm relative to the view center.

    Returned target coordinates are model mm from the view center. at_mm
    uses paper mm from the same center. A position tolerance is applied to
    the first link only. Any separate all-hole tolerance requirement belongs
    in the drawing notes. This planner cannot check neighboring sheet views.
    """
    if not isinstance(view, str) or not view.strip():
        raise ValueError("A named view is required")
    if not isinstance(overall, bool):
        raise ValueError("overall must be boolean")
    if not isinstance(groups, (tuple, list)) or not 1 <= len(groups) <= 2:
        raise ValueError("Provide one or two rectangular hole groups")
    size = _pair(size_mm, "size_mm", positive=True)
    scale = _number(scale, "scale", positive=True)
    if not all(math.isfinite(x * scale) for x in size):
        raise ValueError("Nonfinite projection size")
    position = _symmetric(position_tol_mm, "position_tol_mm")
    extent = _symmetric(overall_tol_mm, "overall_tol_mm")
    result, leaders = [], []
    outer_lanes = [0, 0]

    def dimension(axis, targets, value, tolerance=None):
        mark = dict(view=view, axis=axis, targets=targets, value_mm=value, scale=scale)
        if tolerance is not None:
            mark["tolerance_mm"] = tolerance.copy()
        return mark

    def edge(axis, side):
        pt = [0., 0.]
        pt[axis] = side * size[axis] / 2
        return _target(pt)

    for side, group in zip((-1, 1), groups):
        rims = [_rim(group)]
        diameter, leader, _ = rims[0]
        if "countersink" in group:
            rims.append(_rim(group["countersink"], countersink=True))
            if rims[-1][0] <= diameter:
                raise ValueError("Countersink diameter must exceed through diameter")
        radius = rims[-1][0] / 2
        grid = [_stations(group.get(key), key, size[i], 2 * radius)
                for i, key in enumerate(("x_mm", "y_mm"))]
        if side < 0:
            first_grid, first_radius = grid, radius
        else:
            gaps = [min(abs(a - b) for a in old for b in new)
                    for old, new in zip(first_grid, grid)]
            if math.hypot(*gaps) <= first_radius + radius:
                raise ValueError("The projected hole groups overlap")

        # Use the nearest complete row or column on the dimensioned side.
        # Each consecutive pair owns its actual gap, even for unequal pitches.
        for i, axis in enumerate("hv"):
            cross = grid[1 - i][0 if side < 0 else -1]
            points = [edge(i, -1)]
            for station in grid[i]:
                xy = [station, cross] if i == 0 else [cross, station]
                points.append(_target(xy, diameter))
            chain = []
            for j, (a, b) in enumerate(zip(points, points[1:])):
                value = round(b["xy_mm"][i] - a["xy_mm"][i], 9)
                chain.append(dimension(axis, [a, b], value, position if j == 0 else None))
            level = _place(chain, size[1 - i] / 2, side, scale)
            if side < 0:
                outer_lanes[i] = level + 1
            result.extend(chain)

        count = len(grid[0]) * len(grid[1])
        center = [min(row, key=lambda v: abs(v * scale - leader[i]))
                  for i, row in enumerate(grid)]
        for rim, at, extra in rims:
            if math.dist([v * scale for v in center], at) <= rim * scale / 2:
                raise ValueError("leader_mm must be outside the selected circle")
            mark = dimension("d", [_target(center, rim)], rim)
            mark.update(at_mm=at, prefix=(f"{count}×" if count > 1 else "") + "<MOD-DIAM>", **extra)
            leaders.append(mark)

    if overall:
        for i, axis in enumerate("hv"):
            mark = dimension(axis, [edge(i, -1), edge(i, 1)], size[i], extent)
            at = [0., 0.]
            at[1 - i] = round(-size[1 - i] * scale / 2 - 10 - 8 * outer_lanes[i], 5)
            mark["at_mm"] = at
            result.append(mark)
    return result + leaders
