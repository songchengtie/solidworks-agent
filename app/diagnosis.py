"""Re-evaluate one requested field at a time against the very same assembly and inputs."""

import native as n
import variant
import assembly
import mapping
from snapshot import ensure


def baseline(probe, targets):
    analysis = mapping.analyze(probe)
    if set(targets) <= set(mapping.ROLES):
        current = analysis["ring"]
    elif set(targets) <= set("xyz"):
        current = dict(zip("xyz", analysis["box_mm"], strict=True))
    else:
        current = {r["name"]: r["mm"] for r in analysis["responses"]}
    return {key: current[key] for key in targets}


def signal(report):
    return dict(
        id=report["variant"],
        context=report["assembly_job"],
        static_gate=report["static_gate"],
        impact=report["impact"],
        errors=report["errors_after"],
        new_errors=report["new_mate_errors"],
        warnings=len(report["warnings_after"]),
        offsets=report["axis_conflicts"],
        unmeasured_axes=report["unmeasured_axes"],
        sketch_gate=report["sketch_gate"],
        changed=len(report["changed"]),
        moved=[x for x in report["changed"] if x["rotated"] or x["shift_mm"] > 1e-4],
    )


def examine(record, execute=False, read=False, observed=None, progress=None):
    from model import result

    ensure(not (execute and read), "只读与执行不能并用")
    main = observed if observed is not None else assembly.check(record, read=True)
    ensure(main["variant"] == record["id"], "对照与主任务不匹配")
    tag = record["learn"]
    probe = n.measured(tag)
    goals = record["targets_mm"]
    original = baseline(probe, goals)
    changed = [k for k in goals if abs(goals[k] - original[k]) > 1e-6]
    ensure(changed, "无可分离的目标改动")
    rows = []
    for i, key in enumerate(changed, start=1):
        if progress:
            progress(f"核对第 {i}/{len(changed)} 组对照，撤回 {key}")
        remaining = {k: v for k, v in goals.items() if k != key}
        item = dict(restore=key, from_mm=goals[key], back_to_mm=original[key], keep_mm=remaining)
        rows.append(item)
        if len(changed) == 1:
            item.update(
                control="original",
                job=main["source_job"],
                errors=main["errors_before"],
                warnings=len(main["warnings_before"]),
                sketch_gate=main["sketch_gate_before"],
                rebuilt=main["rebuilt"][0],
            )
            continue
        try:
            edits, after = mapping.solve(probe, remaining)
            expected = variant.make_id(tag, edits, after)
            item.update(control="variant", job=expected, edits=edits)
            if execute:
                created = variant.build(tag, remaining, execute=True)
                ensure(created["id"] == expected, "对照结果与计划不符")
            if read or execute:
                other = result(expected)
                ensure(
                    other["reference"] == record["reference"] and other["learn"] == tag, "对照组来源不符"
                )
                trial = assembly.check(other, execute=execute, read=read)
                ensure(
                    trial["source_job"] == main["source_job"]
                    and trial["errors_before"] == main["errors_before"]
                    and trial["occurrences"] == main["occurrences"],
                    "装配基线不一致",
                )
                item.update(observed=signal(trial))
                if trial["rebuilt"] == [True, True]:
                    item["cleared_errors"] = [
                        e for e in main["new_mate_errors"] if e not in trial["errors_after"]
                    ]
                    unresolved = set(trial["unmeasured"]) | {
                        x["component"] for x in item["observed"]["moved"]
                    }
                    item["motion_gone"] = [
                        x["component"] for x in signal(main)["moved"] if x["component"] not in unresolved
                    ]
        except (OSError, ValueError, KeyError) as exc:
            item.update(unverified=str(exc))
    complete = all(
        "unverified" not in item and (item.get("control") == "original" or "observed" in item)
        for item in rows
    )
    return dict(
        job=record["id"],
        requested_mm=goals,
        observed=signal(main),
        cases=rows,
        complete=complete,
        mode="execute" if execute else "read" if read else "plan",
        cad_release="not_assessed",
        scope="逐一撤回目标并保持其他要求。若只改一项，直接列原装配作对照。错误消失只用于定位，不能替代原目标或证明可加工。",
    )
