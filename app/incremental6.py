"""Conservative cache invalidation for two sealed assembly snapshots.

The planner only decides which evidence classes may be reused. It never claims
that a changed document is geometrically equivalent, and it falls back to a
full reread when occurrence alignment cannot be proven.
"""

GEOMETRY_CHANGES = frozenset(
    {
        "reference",
        "file_bytes",
        "embedded_owner_changed",
        "placement",
        "bounds_coverage",
        "box",
    }
)
STATE_CHANGES = frozenset(
    {
        "suppression",
        "constraint_status",
        "fixed_position",
        "pattern_instance",
        "mirrored",
        "virtual",
        "hidden",
    }
)


def _path(view, node_id):
    node = view.nodes.get(node_id) if node_id else None
    return node.name if node else None


def _doc(node):
    if not node:
        return None
    file, config = node.doc
    return {"file": file, "config": config}


def _doc_key(value):
    return (value["file"], value["config"])


def _all_docs(view):
    return {_doc_key({"file": file, "config": config}) for file, config in view.docs}


def _chain_paths(view, node_id):
    if not node_id:
        return set()
    return {(_path(view, item) or "root") for item in view.chain(node_id)}


def invalidation_plan(before, after, instances, mates, overlap_detail, overlap_rows):
    """Return a deterministic, conservative reuse/invalidations decision.

    ``instances`` and ``mates`` are the rows already produced by ``delta6``.
    The result is deliberately data-only so the same decision can be exposed by
    CLI, MCP, and offline tests without starting SOLIDWORKS.
    """

    changed_paths = set()
    dependency_paths = set()
    affected_docs = set()
    reasons = set()
    geometry = False
    state = False
    alignment_failure = False

    for row in instances:
        old_id, new_id = row.get("before"), row.get("after")
        path = _path(after, new_id) or _path(before, old_id)
        if path:
            changed_paths.add(path)
        for view, node_id in ((before, old_id), (after, new_id)):
            dependency_paths.update(_chain_paths(view, node_id))
            node = view.nodes.get(node_id) if node_id else None
            value = _doc(node)
            if value:
                affected_docs.add(_doc_key(value))
        changes = set(row.get("changes", ()))
        reasons.update(changes)
        geometry |= bool(changes & GEOMETRY_CHANGES)
        state |= bool(changes & STATE_CHANGES)
        if changes & {"added", "removed"}:
            alignment_failure = True

    if mates:
        reasons.add("mate_changes")
        state = True
    if overlap_rows:
        reasons.add("overlap_changes")
    if overlap_detail.get("excluded_keys"):
        reasons.add("overlap_exclusions")

    # A changed boundary or an unpaired path cannot safely reuse dependent
    # records. The caller already enforces same root file and configuration.
    for row in instances:
        if "bounds_coverage" in row.get("changes", ()):
            alignment_failure = True
    if before.paths.keys() != after.paths.keys():
        alignment_failure = True
        reasons.add("path_set_changed")

    all_docs = _all_docs(before) | _all_docs(after)
    if alignment_failure:
        changed_paths = {
            node.name for view in (before, after) for node in view.nodes.values() if node.name
        }
        dependency_paths = {"root"}
        affected_docs = all_docs
        invalidated = ["trace", "mates", "pairs", "shapes", "clashes"]
        mode = "full_reread"
        fallback = True
    elif not instances and not mates and not overlap_rows:
        invalidated = []
        mode = "reuse_unchanged"
        fallback = False
    else:
        invalidated = ["trace"] if instances or mates else []
        if mates or geometry or state:
            invalidated.extend(("mates", "pairs"))
        if geometry:
            invalidated.append("shapes")
        if geometry or state or overlap_rows:
            invalidated.append("clashes")
        # Preserve order while removing duplicates.
        invalidated = list(dict.fromkeys(invalidated))
        mode = "invalidate_affected"
        fallback = False

    def doc_rows(values):
        return [dict(file=file, config=config) for file, config in sorted(values)]

    return {
        "mode": mode,
        "fallback_full_reread": fallback,
        "invalidated": invalidated,
        "affected_instances": sorted(changed_paths),
        "dependency_scopes": sorted(dependency_paths),
        "affected_documents": doc_rows(affected_docs),
        "reusable_documents": doc_rows(all_docs - affected_docs),
        "reasons": sorted(reasons),
        "meaning": "只复用未受影响且已对齐的记录；无法证明实例对齐时退回全量重读。",
    }


CAD_EXTS = frozenset({".sldasm", ".sldprt", ".slddrw", ".stp", ".step", ".x_t", ".x_b"})
SKIP_DIRS = frozenset({".git", ".orca", "__pycache__", "tmp", ".ruff_cache"})


def scan_cad_hashes(source_dir):
    """Hash all CAD files under source_dir using the same relative-path rules as Common.Inventory."""
    import hashlib
    from pathlib import Path

    root = Path(source_dir).resolve(strict=True)
    result = {}

    def walk(folder):
        for item in sorted(folder.iterdir(), key=lambda p: p.name.casefold()):
            if item.is_symlink():
                continue
            if item.is_dir():
                if item.name.casefold() in SKIP_DIRS:
                    continue
                walk(item)
            elif item.is_file() and item.suffix.lower() in CAD_EXTS and not item.name.startswith("~$"):
                rel = item.relative_to(root).as_posix()
                h = hashlib.sha256()
                with item.open("rb") as f:
                    for chunk in iter(lambda: f.read(131072), b""):
                        h.update(chunk)
                result[rel] = h.hexdigest()

    walk(root)
    return result


def source_delta(base_inputs, source_dir):
    """Compare sealed input.json hashes against current source_dir without starting SOLIDWORKS."""
    current = scan_cad_hashes(source_dir)
    base_ci = {k.casefold(): (k, v) for k, v in base_inputs.items()}
    cur_ci = {k.casefold(): (k, v) for k, v in current.items()}
    added = sorted(cur_ci[k][0] for k in cur_ci.keys() - base_ci.keys())
    removed = sorted(base_ci[k][0] for k in base_ci.keys() - cur_ci.keys())
    changed = sorted(
        cur_ci[k][0]
        for k in cur_ci.keys() & base_ci.keys()
        if cur_ci[k][1].casefold() != base_ci[k][1].casefold()
    )
    unchanged = len(cur_ci.keys() & base_ci.keys()) - len(changed)
    mode = "reuse_unchanged" if not (added or removed or changed) else "incremental_reread"
    return {
        "mode": mode,
        "base_files": len(base_inputs),
        "current_files": len(current),
        "unchanged_files": unchanged,
        "changed_files": changed,
        "added_files": added,
        "removed_files": removed,
    }
