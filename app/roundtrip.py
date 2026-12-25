"""Annulus validation from 验证/按结构找例子.py."""

import math


def near(a, b):
    return math.isclose(a, b, rel_tol=0, abs_tol=1e-5)


def has_round_trip(trial, r, sketch, dims):
    """Allow only the measured concentric annulus and two independent reversible changes."""
    if not trial or trial["commit"] or trial["file"] != r["file"] or trial["source_sha256"] != r["sha256"]:
        return None
    a = trial["initial"]
    if a["config"] != r["config"] or a["bodies"] != 1 or a["sketches"] != 1 or len(a["cylinders"]) != 2:
        return None
    if (
        len(a["sketch_data"]) != 1
        or a["sketch_data"][0]["name"] != sketch["name"]
        or any(s["status"] != 3 or s["fixed"] != 0 for s in a["sketch_data"])
    ):
        return None
    if any(a[k] != trial["final"][k] for k in ("dims", "box", "cylinders", "config", "bodies")):
        return None
    inner, outer = sorted(a["cylinders"], key=lambda x: x[3])
    if not (
        0 < inner[3] < outer[3]
        and inner[0] in (0, 1, 2)
        and all(near(x, y) for x, y in zip(inner[:3], outer[:3]))
    ):
        return None
    axis = int(inner[0])
    thickness = a["box"][axis + 3] - a["box"][axis]
    if len(dims) != 2 or not all(
        near(x, y) for x, y in zip(sorted(d["value"] for d in dims), [inner[3], outer[3]])
    ):
        return None
    tested = {}
    for test in trial["runs"]:
        change, delta = test["trial"], test["delta"]
        candidate = next(
            (d for d in r["dimensions"] if d["name"] == change["name"] and d.get("owner")), None
        )
        if (
            not candidate
            or not candidate.get("driving")
            or candidate.get("unit") != "mm"
            or not test["restored"]
            or candidate.get("read_only") is not False
            or change.get("unit", "mm") != "mm"
        ):
            continue
        if candidate["name"] not in a["dims"] or not near(a["dims"][candidate["name"]][1], change["from"]):
            continue
        observed = test["changed"]
        if not (
            observed["bodies"] == 1
            and observed["config"] == a["config"]
            and observed["sketches"] == 1
            and all(s["status"] == 3 and s["fixed"] == 0 for s in observed["sketch_data"])
            and observed["dims"].keys() == a["dims"].keys()
            and all(
                near(v[1], change["to"] if k == candidate["name"] else a["dims"][k][1])
                for k, v in observed["dims"].items()
            )
        ):
            continue
        if (
            not near(candidate["value"], change["from"])
            or delta["unrelated_dimensions"] != a["dimensions"] - 1
        ):
            continue
        step = change["to"] - change["from"]
        controls = delta["box_delta"]
        if (
            candidate["owner"] == sketch["owner"]
            and near(change["from"], thickness)
            and observed["cylinders"] == a["cylinders"]
            and near(controls[axis + 3] - controls[axis], step)
            and all(near(x, 0) for k, x in enumerate(controls) if k % 3 != axis)
            and delta["volume_delta"] * step > 0
        ):
            tested["thickness"] = change["name"]
        if (
            candidate in dims
            and near(change["from"], inner[3])
            and delta["removed"] == [inner]
            and len(delta["added"]) == 1
            and near(delta["added"][0][3], change["to"])
            and len(observed["cylinders"]) == 2
            and delta["added"][0] in observed["cylinders"]
            and outer in observed["cylinders"]
            and all(near(x, y) for x, y in zip(delta["added"][0][:3], inner[:3]))
            and all(near(x, 0) for x in controls)
            and delta["volume_delta"] * step < 0
        ):
            tested["bore"] = change["name"]
    if len(tested) == 2:
        return {"bore_mm": inner[3], "outside_mm": outer[3], "thickness_mm": thickness, "drivers": tested}
