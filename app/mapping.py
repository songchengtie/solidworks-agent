"""Infer local response from native measurements. Every prediction is checked again by SW."""

import math
from itertools import pairwise
import numpy as np


class AlreadyMatches(ValueError):
    """The requested measurements are present. There is nothing to change."""


def require(ok, msg):
    if not ok:
        raise ValueError(msg)


def near(a, b):
    return math.isclose(a, b, rel_tol=0, abs_tol=2e-5)


def extents(a):
    return [a["box"][i + 3] - a["box"][i] for i in range(3)]


def signatures(a):
    return np.array([*a["box"], *sorted_cylinders(a)], float)


def sorted_cylinders(a):
    return [v for c in sorted(a["cylinders"]) for v in c]


ROLES = ("bore", "outside", "length", "cross_bore", "pcd", "hole")


def ring(a):
    # A unique coaxial pair must span the two radial extents. Allow one
    # perpendicular, intersecting cylinder. The derivative confirms removal.
    if len(a["cylinders"]) < 2 or a["bodies"] != 1:
        return None
    groups = {}
    for row in a["cylinders"]:
        groups.setdefault(tuple(row[:3]), []).append(row[3])
    pairs = [(k, sorted(v)) for k, v in groups.items() if len(v) == 2]
    if len(pairs) != 1:
        return None
    (axis, u, v), (bore, od) = pairs[0]
    if axis not in (0, 1, 2) or not 0 < bore < od:
        return None
    axis = int(axis)
    other = [i for i in range(3) if i != axis]
    for i, center in zip(other, (u, v), strict=True):
        if not near(extents(a)[i], od) or not near((a["box"][i] + a["box"][i + 3]) / 2, center):
            return None
    model = dict(axis=axis, bore=bore, outside=od, length=extents(a)[axis])
    if len(groups) == 2:
        singles = [(k, d) for k, d in groups.items() if len(d) == 1]
        if len(singles) != 1:
            return None
        (c, x, y), diameters = singles[0]
        if c not in other or not 0 < diameters[0] < bore:
            return None
        pos = dict(zip([i for i in range(3) if i != c], (x, y), strict=True))
        common = next(i for i in other if i != c)
        if not near(pos[common], (a["box"][common] + a["box"][common + 3]) / 2):
            return None
        radius = diameters[0] / 2
        if not a["box"][axis] + radius < pos[axis] < a["box"][axis + 3] - radius:
            return None
        model["cross_bore"] = diameters[0]
    elif len(groups) > 2:
        holes = [(k, d[0]) for k, d in groups.items() if len(d) == 1]
        if len(holes) != len(groups) - 1 or len(holes) < 3:
            return None
        (_, x, y), hole = holes[0]
        pcd = 2 * math.hypot(x - u, y - v)
        if (
            hole <= 0
            or pcd - hole <= bore
            or pcd + hole >= od
            or pcd * math.sin(math.pi / len(holes)) <= hole
        ):
            return None
        if not all(
            i == axis and near(d, hole) and near(2 * math.hypot(x - u, y - v), pcd)
            for (i, x, y), d in holes
        ):
            return None
        angles = sorted(math.atan2(y - v, x - u) for (_, x, y), _ in holes)
        if not all(near(y - x, 2 * math.pi / len(angles)) for x, y in pairwise(angles)):
            return None
        model.update(hole=hole, pcd=pcd, hole_count=len(holes))
    return model


def valid_shape(a):
    require(
        len(a["box"]) == 6
        and all(math.isfinite(v) for v in a["box"])
        and a["bodies"] == 1
        and math.isfinite(a["volume"])
        and a["volume"] > 0
        and all(v > 0 for v in extents(a)),
        "仅支持单实体正体积零件",
    )
    require(
        all(
            len(c) == 4 and c[0] in (0, 1, 2) and c[3] > 0 and all(math.isfinite(v) for v in c)
            for c in a["cylinders"]
        ),
        "无效圆柱数据",
    )
    require(
        a["dimensions"] == len(a["dims"])
        and a["dims"].keys() == a["units"].keys()
        and all(math.isfinite(v[1]) for v in a["dims"].values()),
        "尺寸信息缺失",
    )
    require(
        a["sketches"] == len(a["sketch_data"]) > 0
        and all(s.get("status") == 3 and s.get("fixed") == 0 for s in a["sketch_data"]),
        "草图状态或固定关系不符合要求",
    )


def verify_dims(a, b, edits):
    valid_shape(a)
    valid_shape(b)
    require(
        b["config"] == a["config"]
        and b["sketch_data"] == a["sketch_data"]
        and b["units"] == a["units"]
        and a["dims"].keys() == b["dims"].keys(),
        "配置、草图清单或尺寸集合已变化",
    )
    values = {}
    for t in edits:
        k = t["name"]
        require(
            k in a["dims"]
            and k not in values
            and a["dims"][k][0] == 2
            and a["units"][k] == "mm"
            and t["unit"] == "mm"
            and near(a["dims"][k][1], t["from"])
            and abs(t["to"] - t["from"]) > 1e-6,
            "无法确认原值或驱动类型 " + k,
        )
        values[k] = t["to"]
    for k, (kind, value) in a["dims"].items():
        require(
            b["dims"][k][0] == kind and near(b["dims"][k][1], values.get(k, value)),
            "改值未命中或其他参数漂移 " + k,
        )


def same_shape(a, b):
    verify_dims(a, b, [])
    require(
        len(a["cylinders"]) == len(b["cylinders"])
        and np.allclose(signatures(a), signatures(b), atol=2e-5, rtol=0)
        and math.isclose(a["volume"], b["volume"], abs_tol=1e-5, rel_tol=1e-8),
        "还原或复开后实体数据发生漂移",
    )


def verified_trials(probe, trials):
    require(len(probe["runs"]) == len(trials) > 0, "缺少驱动试验")
    for run, t in zip(probe["runs"], trials, strict=True):
        require(
            run["trial"] == t
            and run["restored"] is True
            and run["delta"]["name"] == t["name"]
            and run["delta"]["unrelated_dimensions"] == probe["initial"]["dimensions"] - 1,
            "试改或还原记录不完整",
        )
        verify_dims(probe["initial"], run["changed"], [t])
        a, b = probe["initial"], run["changed"]
        require(
            len(b["cylinders"]) == len(a["cylinders"])
            and all(
                c[0] == d[0] for c, d in zip(sorted(b["cylinders"]), sorted(a["cylinders"]), strict=True)
            ),
            "试改改变圆柱数量或轴向，无法安全外推",
        )
        require(
            abs(b["volume"] - a["volume"]) > 1e-7 or np.max(abs(signatures(b) - signatures(a))) > 1e-6,
            "驱动未产生可验证的几何变化 " + t["name"],
        )
    if not probe["commit"]:
        same_shape(probe["initial"], probe["final"])


def analyze(probe):
    a = probe["initial"]
    valid_shape(a)
    require(probe["commit"] is False, "探测必须只读且还原")
    verified_trials(probe, [run["trial"] for run in probe["runs"]])
    base = ring(a)
    responses = []
    for run in probe["runs"]:
        t = run["trial"]
        b = run["changed"]
        name = t["name"]
        step = t["to"] - t["from"]
        require(step > 1e-5, "探测步幅无效 " + name)
        response = (signatures(b) - signatures(a)) / step
        response[np.abs(response) < 1e-7] = 0
        role = None
        after = ring(b)
        if base and after and base["axis"] == after["axis"] and base.keys() == after.keys():
            moved = [k for k in ROLES if k in base and not near(base[k], after[k])]
            if len(moved) == 1:
                k = moved[0]
                dv = b["volume"] - a["volume"]
                same_axes = all(
                    x[:3] == y[:3]
                    for x, y in zip(sorted(a["cylinders"]), sorted(b["cylinders"]), strict=True)
                )
                if k == "pcd":
                    consistent = not same_axes and abs(dv) < 1e-4
                else:
                    consistent = same_axes and dv * (-1 if k in ("bore", "cross_bore", "hole") else 1) > 0
                if consistent and near(after[k] - base[k], step) and near(base[k], t["from"]):
                    role = k
        responses.append(
            dict(
                name=name,
                mm=t["from"],
                trial_mm=t["to"],
                role=role,
                extent_per_mm=[round(float(x), 7) for x in response[3:6] - response[:3]],
                response=response.tolist(),
                volume_delta_mm3=b["volume"] - a["volume"],
            )
        )
    require(responses and len({r["name"] for r in responses}) == len(responses), "未取得唯一响应")
    if (
        base
        and any(r["role"] for r in responses)
        and all(sum(r["role"] == k for r in responses) <= 1 for k in ROLES)
    ):
        base["drivers"] = {r["role"]: r["name"] for r in responses if r["role"]}
    else:
        base = None
    return dict(ring=base, box_mm=[round(v, 7) for v in extents(a)], responses=responses)


def predict(a, changes, analysis):
    y = signatures(a)
    for r in analysis["responses"]:
        if r["name"] in changes:
            y += (changes[r["name"]] - r["mm"]) * np.array(r["response"])
    cylinders = y[6:].reshape(-1, 4).round(5).tolist()
    require(np.isfinite(y).all() and all(c[3] > 0 for c in cylinders), "预测圆柱直径或位置无效")
    return dict(
        box=y[:6].round(7).tolist(),
        cylinders=cylinders,
        bodies=1,
        sketches=a["sketches"],
        dimensions=a["dimensions"],
    )


def solve(probe, targets):
    a = probe["initial"]
    model = analyze(probe)
    require(
        isinstance(targets, dict)
        and targets
        and all(type(v) in (float, int) and math.isfinite(v) and v > 0 for v in targets.values()),
        "目标必须是有限正数，单位 mm",
    )
    rs = model["responses"]
    names = {r["name"]: r for r in rs}
    fields = set(targets)
    if fields <= set(ROLES):
        rr = model["ring"]
        require(rr, "没有完整实测的同轴内外径和长度驱动关系")
        require(fields <= rr["drivers"].keys(), "该参考没有目标孔或长度的唯一实测驱动")
        goal = rr | targets
        require(goal["bore"] < goal["outside"], "内径必须小于外径")
        changes = {
            rr["drivers"][k]: round(names[rr["drivers"][k]]["mm"] + v - rr[k], 7)
            for k, v in targets.items()
        }
    elif fields <= set("xyz"):
        active = [r for r in rs if any(r["extent_per_mm"])]
        mat = np.array([r["extent_per_mm"] for r in active]).T
        require(
            active
            and len(active) <= 3
            and np.linalg.matrix_rank(mat) == len(active)
            and np.linalg.cond(mat) < 1e5,
            "外形驱动不唯一或数值不稳定，请指定原生尺寸",
        )
        goal = [targets.get(k, v) for k, v in zip("xyz", model["box_mm"], strict=True)]
        delta = np.array(goal) - np.array(model["box_mm"])
        step = np.linalg.lstsq(mat, delta, rcond=None)[0]
        require(np.max(abs(mat @ step - delta)) < 1e-6, "目标外形与参考约束矛盾，未指定的轴默认保持")
        changes = {r["name"]: round(float(r["mm"] + x), 7) for r, x in zip(active, step, strict=True)}
    else:
        require(fields <= names.keys(), "请使用 bore/outside/length、x/y/z 或实测原生尺寸名，不得混用")
        changes = {k: round(v, 7) for k, v in targets.items()}
    order = [rr["drivers"][k] for k in ROLES if k in rr["drivers"]] if fields <= set(ROLES) else list(names)
    changes = {
        k: (int(changes[k]) if float(changes[k]).is_integer() else changes[k])
        for k in order
        if k in changes and abs(changes[k] - names[k]["mm"]) > 1e-6
    }
    if not changes:
        raise AlreadyMatches("目标已在参考尺寸的分辨率内。无需生成重复件，使用 describe 核对现有参考。")
    require(min(changes.values()) > 0, "反求尺寸非正")
    after = predict(a, changes, model)
    require(min(extents(after)) > 0, "预测外形非正")
    if model["ring"]:
        for name in changes:
            one = ring(predict(a, {name: changes[name]}, model))
            require(one, "逐项试改会使圆柱关系失效，不能安全应用")
        final = ring(after)
        require(
            final
            and set(final) == set(model["ring"]) - {"drivers"}
            and all(
                near(final[k], changes.get(model["ring"]["drivers"].get(k), model["ring"][k]))
                for k in final
            ),
            "预测内外径顺序、轴线或外形不符",
        )
    if fields <= set("xyz"):
        require(
            all(near(v, w) for v, w in zip(goal, extents(after), strict=True)),
            "目标外形无法通过局部响应复现",
        )
    edits = []
    for name, value in changes.items():
        edits.append({"name": name, "from": names[name]["mm"], "to": value, "unit": "mm"})
    return edits, after
