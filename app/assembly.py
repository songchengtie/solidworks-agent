"""Rebuild an isolated assembly with exactly one file replaced. Never save it."""

import math
from pathlib import Path
import native as n
from snapshot import ensure
from policy import constraints


def axis_check(mate):
    """Measure parallel axes in one coordinate frame. Never interpret axis separation as interference."""
    if mate.get("kind") != "concentric" or mate.get("suppressed") is not False:
        return None
    ends = mate.get("entities") or []
    if len(ends) != 2:
        return dict(state="unknown")
    for e in ends:
        for k in ("axis", "point_mm"):
            vec = e.get(k)
            if (
                not vec
                or len(vec) != 3
                or not all(isinstance(x, (int, float)) and math.isfinite(x) for x in vec)
            ):
                return dict(state="unknown")
    directions = []
    for e in ends:
        a = e["axis"]
        size = math.hypot(*a)
        if size < 1e-9:
            return dict(state="unknown")
        directions.append([x / size for x in a])

    def dot(a, b):
        return sum(x * y for x, y in zip(a, b, strict=True))

    a, b = directions
    angle = math.acos(min(1.0, abs(dot(a, b))))
    if angle > 1e-6:
        return dict(state="skew", angle_deg=math.degrees(angle))
    delta = [x - y for x, y in zip(ends[0]["point_mm"], ends[1]["point_mm"], strict=True)]
    along = dot(delta, a)
    gap = math.dist(delta, [along * x for x in a])
    return dict(state="offset" if gap > 1e-4 else "aligned", offset_mm=round(gap, 7))


def compare(before, after, target, cfg):
    def instances(t):
        return {x["name"]: x for x in t["context"]["instances"]}

    def mates(t):
        return {(x["file"], x["config"], x["name"]): x for x in t["context"]["mates"]}

    def errors(t, warnings=False):
        return [
            dict(assembly=m["file"], config=m["config"], name=m["name"], code=m["error"])
            for m in t["context"]["mates"]
            if m.get("error") and bool(m.get("warning")) == warnings
        ]

    old, new = instances(before), instances(after)
    ensure(
        set(old) == set(new)
        and len(old) == len(before["context"]["instances"]) == len(after["context"]["instances"]),
        "装配实例清单变化或重名",
    )
    changed = []
    unknown = []
    replacements = []
    for name, a in old.items():
        b = new[name]
        ensure(
            all(a.get(k) == b.get(k) for k in ("file", "config", "parent", "suppression", "virtual")),
            "引用或配置变化 " + name,
        )
        if a.get("file") == target and a.get("config") == cfg:
            replacements.append(name)
        if not a.get("pose") or not b.get("pose"):
            unknown.append(name)
            continue
        distance = math.dist(a["pose"][9:12], b["pose"][9:12])
        rot = max(abs(x - y) for x, y in zip(a["pose"][:9], b["pose"][:9], strict=True)) > 1e-6
        if distance > 1e-4 or rot or a.get("constraint_status") != b.get("constraint_status"):
            changed.append(
                dict(
                    component=name,
                    shift_mm=distance,
                    rotated=rot,
                    status=[a.get("constraint_status"), b.get("constraint_status")],
                )
            )
    ensure(replacements, "未找到目标实例")
    a, b = mates(before), mates(after)
    ensure(
        set(a) == set(b) and len(a) == len(before["context"]["mates"]) == len(after["context"]["mates"]),
        "配合清单发生变化或名称有歧义",
    )
    related = []
    breaks = []
    incomplete = []
    updated = []
    for key, m in a.items():

        def ends(row):
            return sorted(
                [
                    (e.get("component") or "", e.get("file") or "", e.get("config") or "")
                    for e in row.get("entities") or []
                ]
            )

        direct = any(f == target and c == cfg for _, f, c in ends(m) + ends(b[key]))
        old_axis, new_axis = axis_check(m), axis_check(b[key])
        label = dict(assembly=key[0], config=key[1], mate=key[2])
        if new_axis and new_axis["state"] in ("skew", "offset"):
            breaks.append(dict(label, before=old_axis, after=new_axis, changed=old_axis != new_axis))
        if (new_axis and new_axis["state"] == "unknown") or b[key].get("suppressed") is None:
            incomplete.append(label)
        if ends(m) != ends(b[key]) or any(
            m.get(k) != b[key].get(k) for k in ("kind", "suppressed", "alignment")
        ):
            updated.append(label)
        if not direct:
            continue

        def summary(row):
            return dict(
                error=row["error"],
                warning=row.get("warning"),
                suppressed=row.get("suppressed"),
                axis=axis_check(row),
                ends=[
                    dict(
                        component=e.get("component"),
                        feature=(e.get("feature") or {}).get("name"),
                        surface=e.get("surface"),
                        inner=e.get("inner"),
                        diameter_mm=e.get("diameter_mm"),
                    )
                    for e in row.get("entities") or []
                ],
            )

        related.append(
            dict(
                assembly=key[0],
                config=key[1],
                mate=key[2],
                same_endpoints=ends(m) == ends(b[key]),
                before=summary(m),
                after=summary(b[key]),
            )
        )
    q = constraints(after)
    baseline = constraints(before)
    e0, e1 = errors(before), errors(after)
    w0, w1 = errors(before, True), errors(after, True)
    ensure(
        len(e0) == before["totals"]["mate_errors"] and len(e1) == after["totals"]["mate_errors"],
        "配合错误计数与记录不一致",
    )
    status_change = [x for x in changed if x["status"][0] != x["status"][1]]
    faults = q["component_faults_or_unknown"]
    new_errors = [x for x in e1 if x not in e0]
    new_offsets = [x for x in breaks if x["changed"]]
    new_faults = [x for x in changed if x["status"][0] != x["status"][1] and x["status"][1] in (4, 5, 6)]
    if (
        new_errors
        or new_offsets
        or new_faults
        or (before["rebuilt"] and not after["rebuilt"])
        or before["totals"]["feature_errors"] < after["totals"]["feature_errors"]
    ):
        impact = "new_or_changed_fault"
    elif (
        updated
        or changed
        or unknown
        or incomplete
        or w0 != w1
        or e0 != e1
        or before["totals"]["issues"]
        or after["totals"]["issues"]
        or not before["rebuilt"]
    ):
        impact = "review"
    else:
        impact = "no_change_detected"
    # A mobile component is not a failed mate. Sketch and release decisions stay separate.
    if (
        not after["rebuilt"]
        or e1
        or breaks
        or after["totals"]["feature_errors"]
        or any(x["constraint_status"] in (4, 5, 6) for x in faults)
    ):
        gate = "blocked"
    elif (
        not before["rebuilt"]
        or unknown
        or incomplete
        or updated
        or w1
        or faults
        or e0
        or status_change
        or before["totals"]["issues"]
        or after["totals"]["issues"]
    ):
        gate = "review"
    else:
        gate = "no_fault_observed"
    return dict(
        replaced_instances=replacements,
        changed=changed,
        unmeasured=unknown,
        related_mates=related,
        rebuilt=[before["rebuilt"], after["rebuilt"]],
        errors_before=e0,
        errors_after=e1,
        new_mate_errors=new_errors,
        warnings_before=w0,
        warnings_after=w1,
        impact=impact,
        changed_axis_conflicts=new_offsets,
        changed_mates=updated,
        static_gate=gate,
        axis_conflicts=breaks,
        unmeasured_axes=incomplete,
        component_faults=faults,
        read_issues=[before["totals"]["issues"], after["totals"]["issues"]],
        sketch_gate=q["sketch_gate"],
        sketch_failures=len(q["sketch_failures"]),
        sketch_counts=q["sketch_counts"],
        sketch_gate_before=baseline["sketch_gate"],
        sketch_failures_before=len(baseline["sketch_failures"]),
        sketch_scope="整套装配已加载的文档与配置，含装配草图及其他零件。",
        new_sketch_failures=[x for x in q["sketch_failures"] if x not in baseline["sketch_failures"]],
        mobility_review=len(q["mobility_review"]),
        cad_release="not_assessed",
        scope="同一引用的全部实例一起替换。激活的同心配合按两轴线夹角和轴距复核，阈值 1e-6 rad 和 0.0001 mm。静态检查不含干涉、行程或实际配合间隙。",
    )


def check(record, execute=False, read=False):
    from swplan import Job

    src = record["reference"]
    before, _, meta, inputs = n.snap.verified_trace(src["job"])
    target = src["file"]
    ensure(
        meta["trace_sha"] == src["trace_sha"]
        and meta["root"].lower().endswith(".sldasm")
        and inputs.get(target) == src["sha256"],
        "需要来源装配的全量同版采集",
    )
    tag = "context-" + n.fingerprint([record["id"], record["sha256"], meta["manifest"]])[:20]
    stage = n.HOME / "context" / tag
    names = [x["name"] for x in before["context"]["instances"] if x.get("file") == target]
    ensure(names, "原装配未引用该零件")
    expected = inputs | {target: record["sha256"]}
    response = dict(
        assembly_job=tag,
        variant=record["id"],
        source_job=src["job"],
        assembly=meta["root"],
        files=len(inputs),
        occurrences=names,
        executed=False,
    )
    if not (execute or read):
        return response
    if execute:
        for name, digest in expected.items():
            ensure(Path(name).name == name, "来源文件名无效")
            p = Path(record["file"]) if name == target else Path(meta["source"]) / name
            raw = p.read_bytes()
            ensure(n.sha(raw) == digest, "来源发生变化 " + name)
            n.write_once(stage / name, raw)
        ensure({p.name for p in stage.iterdir()} == set(expected), "工位包含额外文件")
    job = Job(tag, stage).trace(
        meta["root"], config=meta["root_config"], all_loaded=True, mates=True, diagnostic=True
    )
    if execute:
        plan = n.HOME / "plans" / (tag + ".json")
        pre = job.submit(plan)
        ensure(not pre["exit_code"] and pre["planned_writes"] == [], pre.get("error"))
        run = job.submit(plan, execute=True)
        ensure(
            not run["exit_code"] and run["state"] == "succeeded" and run["hash"] == pre["sha256"],
            run.get("error"),
        )
    after, _, info, observed = n.snap.verified_trace(tag)
    ensure(
        info["root"] == meta["root"]
        and info["root_config"] == meta["root_config"]
        and observed == expected
        and info["core"] == meta["core"]
        and info["sw"] == meta["sw"]
        and Path(info["source"]) == stage,
        "装配版本或依赖不匹配",
    )
    matches = [r for r in after["records"] if r["file"] == target and r["config"] == src["config"]]
    ensure(len(matches) == 1 and matches[0]["sha256"] == record["sha256"], "未读到正确版本的变体")
    dims = {d["name"]: d["value"] for d in matches[0]["dimensions"]}
    ensure(all(abs(dims[x["name"]] - x["to"]) < 1e-5 for x in record["edits"]), "装配内尺寸未命中变体")
    data = compare(before, after, target, src["config"])
    return dict(response, executed=True, **data)
