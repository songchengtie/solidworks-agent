"""A trace is evidence, never a CAD release. Component mobility is separate from sketch solvability."""

from collections import Counter

from evidence import ref

STATUS = {
    1: "unknown",
    2: "under",
    3: "fully",
    4: "over",
    5: "no_solution",
    6: "invalid_solution",
    7: "autosolve_off",
}


def constraints(trace):
    failures, review, mobile, faults, missing = [], [], [], [], []
    sketch_counts, instance_counts = Counter(), Counter()
    configs = {}
    for r in trace["records"]:
        doc = {"file": r["file"], "config": r["config"], "assembly": r["assembly"]}
        known, seen = configs.setdefault(r["file"], (set(), set()))
        known.update(r["configurations"])
        seen.add(r["config"])
        if r["requested"] or not r["features"] or r.get("config_rebuilt") is False:
            missing.append(dict(**doc, reason="incomplete_tree"))
        expected = Counter(
            ref(f) for f in r["features"] if f["kind"] in ("ProfileFeature", "3DProfileFeature")
        )
        actual = Counter(ref(s) for s in r["sketches"])
        if expected != actual:
            missing.append(dict(**doc, reason="sketch_inventory_mismatch"))
        for s in r["sketches"]:
            status = s.get("status")
            sketch_counts[STATUS.get(status, "unknown")] += 1
            item = dict(**doc, sketch=s["name"], status=status, owner=(s.get("owner") or {}).get("name"))
            if status != 3 or s.get("fully_defined") is not True:
                failures.append(item)
            if s.get("fixed") != 0 or s.get("suppressed") is not False:
                review.append(dict(**item, fixed=s.get("fixed"), suppressed=s.get("suppressed")))
    for f, (known, seen) in configs.items():
        if known != seen:
            missing.append(
                {
                    "file": f,
                    "reason": "config_coverage",
                    "unread": sorted(known - seen),
                    "unlisted": sorted(seen - known),
                }
            )
    if (
        trace["totals"]["issues"]
        or not trace["rebuilt"]
        or (trace["file"].lower().endswith(".sldasm") and not trace["scopes"]["all_loaded"])
    ):
        missing.append({"reason": "trace_issues_or_rebuild"})
    for row in trace["context"]["instances"]:
        status = row.get("constraint_status")
        instance_counts[STATUS.get(status, "unknown")] += 1
        item = {k: row.get(k) for k in ("name", "file", "config", "constraint_status", "fixed_position")}
        if status == 2 and row.get("fixed_position") is False:
            mobile.append(item)
        elif status != 3:
            faults.append(item)
        if (
            not row.get("file")
            or row["file"] not in configs
            or row.get("config") not in configs[row["file"]][1]
        ):
            missing.append(dict(**item, reason="unread_instance"))
    if not sketch_counts:
        missing.append({"reason": "no_sketch_evidence"})
    return {
        "sketch_rule": "所有零件及装配草图必须为 3。固定关系另审用途，不能以固定替代驱动约束。",
        "sketch_gate": "blocked"
        if failures
        else "unverified"
        if missing
        else "review"
        if review
        else "observed_3",
        "sketch_counts": dict(sketch_counts),
        "sketch_failures": failures,
        "sketch_review": review,
        "coverage_gaps": missing,
        "assembly_rule": "组件欠约束须核对预期自由度、方向、限位及实际运动，不自动判错或放行。配合错误另列。",
        "component_counts": dict(instance_counts),
        "mobility_review": mobile,
        "component_faults_or_unknown": faults,
        "mate_errors": trace["totals"]["mate_errors"],
        "cad_release": "not_assessed",
    }
