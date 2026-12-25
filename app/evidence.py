"""Extract bounded, explainable evidence from one complete native trace."""

from collections import Counter, deque

from roundtrip import has_round_trip


def ref(item):
    if item:
        return tuple(item.get(k) for k in ("id", "kind", "name"))


def editable(d):
    return (
        d.get("driving") is True
        and d.get("linked") is False
        and d.get("read_only") is False
        and d.get("unit") in ("mm", "deg")
        and d.get("value") is not None
        and bool(d.get("owner"))
    )


def compact(d):
    return {k: d.get(k) for k in ("name", "value", "unit", "mode", "read_only", "linked")}


def profile(r, meta, trials):
    sketches, features = r["sketches"], r["features"]
    inventory = Counter(ref(f) for f in features if f["kind"] in ("ProfileFeature", "3DProfileFeature"))
    flags = {
        "sketch_inventory_mismatch": inventory != Counter(ref(s) for s in sketches),
        "root_rebuild_failed": not meta["rebuilt"],
        "config_rebuild_failed": r["config_rebuilt"] is False,
        "context_issues": meta["context_issues"],
        "issues": len(r["issues"]),
        "external_refs": len(r["references"]),
        "feature_codes": sum(bool(f.get("error")) for f in features),
        "sketch_status": sum(s.get("status") != 3 or s.get("fully_defined") is not True for s in sketches),
        "fixed_or_unknown": sum(s.get("fixed") != 0 for s in sketches),
        "suppressed_or_unknown": sum(s.get("suppressed") is not False for s in sketches),
        "no_sketch": not sketches,
        "virtual": bool(r.get("owner")),
    }
    concerns = {k: v for k, v in flags.items() if v}
    methods = []
    by_ref = {ref(f): f for f in features}
    for s in sketches:
        owner = by_ref.get(ref(s.get("owner")))
        relations = Counter()
        for rel in s.get("relations") or []:
            relations[rel["kind"]] += rel["count"]
        dims = [d for d in r["dimensions"] if ref(d.get("owner")) == ref(s) and editable(d)]
        mm = [d for d in dims if d["unit"] == "mm"]
        candidate = (
            not r["assembly"]
            and len(sketches) == 1
            and owner is not None
            and owner["kind"] == "Extrusion"
            and owner.get("suppressed") is False
            and s.get("status") == 3
            and s.get("fixed") == 0
            and s.get("suppressed") is False
            and relations["COINCIDENT"] == 1
            and relations["DIAMETER"] == 2
            and len(mm) == 2
        )
        proof = None
        if candidate and not concerns:
            for t in trials:
                proof = has_round_trip(t, r, s, mm)
                if proof:
                    break
        methods.append(
            {
                "sketch": s["name"],
                "owner": owner["name"] if owner else None,
                "kind": owner["kind"] if owner else None,
                "relations": dict(relations),
                "drivers": len(dims),
                "status": s.get("status"),
                "fixed": s.get("fixed"),
                "annulus_candidate": bool(candidate),
                "proof": proof,
            }
        )
    tests = []
    for trial in trials:
        if (
            trial["commit"]
            or trial["file"] != r["file"]
            or trial["initial"]["config"] != r["config"]
            or trial["source_sha256"] != r["sha256"]
        ):
            continue
        for run in trial["runs"]:
            delta = run["delta"]
            tests.append(
                {
                    "change": run["trial"],
                    "restored": run["restored"],
                    "volume_delta_mm3": delta["volume_delta"],
                    "box_delta_mm": delta["box_delta"],
                    "added": delta["added"],
                    "removed": delta["removed"],
                    "unrelated_dimensions": delta["unrelated_dimensions"],
                }
            )
    return {
        "trials": tests,
        "assembly": r["assembly"],
        "sha256": r["sha256"],
        "owner": r["owner"],
        "configs": r["configurations"],
        "concerns": concerns,
        "methods": methods,
        "features": dict(Counter(f["kind"] for f in features if f.get("suppressed") is False)),
        "drivers": sum(editable(d) for d in r["dimensions"]),
        "dimensions": len(r["dimensions"]),
    }


def dependencies(features, start):
    # Never infer edges from tree display order, names or GetOwnerFeature alone.
    graph = {}
    for f in features:
        graph.setdefault(ref(f), set()).update(ref(c) for c in f.get("children") or [])
        for parent in f.get("parents") or []:
            graph.setdefault(ref(parent), set()).add(ref(f))
    queue = deque([start])
    seen = {start: None}
    while queue:
        here = queue.popleft()
        for child in sorted(graph.get(here, ()), key=str):
            if child not in seen:
                seen[child] = here
                queue.append(child)
    return seen


def mate_summary(m, target, downstream):
    ends = m.get("entities") or []
    hits = [e for e in ends if (e.get("file"), e.get("config")) == target]
    linked = [e["feature"]["name"] for e in hits if ref(e.get("feature")) in downstream]
    return {
        "assembly": m["file"],
        "config": m["config"],
        "name": m["name"],
        "kind": m["kind"],
        "error": m.get("error"),
        "suppressed": m.get("suppressed"),
        "via": linked,
        "components": [e.get("component") for e in ends],
        "selections": [e.get("surface") or e.get("selection_type") for e in ends],
    }
