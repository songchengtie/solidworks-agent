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


def invalidation_plan(before, after, instances, mates, overlap_detail, overlap_rows, references=(), *, pair_stats=None):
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

    def affect(view, node_id):
        if node_id:
            for key in (view.paths[""], *view.chain(node_id)):
                node = view.nodes[key]
                dependency_paths.add(node.name or "root")
                affected_docs.add(node.doc)

    # The occurrence diff deliberately skips the root. Its features or mate
    # definitions can change without moving a single child.
    root = (before.file, before.config)
    root_changed = before.docs[root].get("sha256") != after.docs[root].get("sha256")
    if root_changed:
        reasons.add("root_file_bytes")
        affect(before, before.paths[""])
        geometry = True

    for row in instances:
        old_id, new_id = row.get("before"), row.get("after")
        for view, node_id in ((before, old_id), (after, new_id)):
            if node_id:
                changed_paths.add(view.nodes[node_id].name)
                affect(view, node_id)
        changes = set(row.get("changes", ()))
        reasons.update(changes)
        geometry |= bool(changes & GEOMETRY_CHANGES)
        state |= bool(changes & STATE_CHANGES)
        if changes & {"added", "removed"}:
            alignment_failure = True

    if mates:
        reasons.add("mate_changes")
        state = True
        for row in mates:
            scope = row["scope"]
            for view in (before, after):
                affect(view, view.paths.get("" if scope == "root" else scope))
    # The native collector rereads driven features even when the bytes of
    # the part itself are unchanged. Include both sides of any dependency edit.
    reference_docs = {(r["file"], r["config"]) for r in references}
    context_parts = set()
    if references:
        reasons.add("reference_changes")
        geometry = True
    if root_changed or instances or mates or references:
        for view in (before, after):
            context_parts.update(getattr(view, "context_parts", ()))
        if context_parts:
            reasons.add("context_part_refresh")
            geometry = True
        for view in (before, after):
            affected_docs.update(doc for doc in view.docs if doc[0] in context_parts or doc in reference_docs)
            for key, node in view.nodes.items():
                if node.doc[0] in context_parts or node.doc in reference_docs:
                    affect(view, key)
    uncertain = bool(overlap_detail.get("excluded_keys") or overlap_detail.get("comparable_all") is False)
    if overlap_rows:
        reasons.add("overlap_changes")
    if uncertain:
        reasons.add("overlap_exclusions")
    scan_scope_changed = overlap_detail.get("before_measured") != overlap_detail.get("after_measured")
    if scan_scope_changed:
        reasons.add("overlap_coverage_changed")

    # A repeatable unknown is still not a measured clearance. Only the
    # observations are invalidated here, not the underlying document cache.
    pairs = pair_stats or {}
    pair_reasons = {
        "pair_coverage_changed": pairs.get("before_only") or pairs.get("after_only"),
        "pair_reference_changed": pairs.get("reference_changed"),
        "pair_unknown": pairs.get("unknown"),
        "pair_scan_review": pairs.get("scan_review"),
        "pair_changes": pairs.get("changed"),
    }
    recheck_pairs = any(pair_reasons.values())
    reasons.update(k for k, value in pair_reasons.items() if value)
    recheck_scan = uncertain or scan_scope_changed or pairs.get("scan_review")

    # A changed boundary or an unpaired path cannot safely reuse dependent
    # records. The caller already enforces same root file and configuration.
    for row in instances:
        if "bounds_coverage" in row.get("changes", ()):
            alignment_failure = True
    if before.paths.keys() != after.paths.keys():
        alignment_failure = True
        reasons.add("path_set_changed")

    all_docs = before.docs.keys() | after.docs.keys()
    if alignment_failure:
        changed_paths = {
            node.name for view in (before, after) for node in view.nodes.values() if node.name
        }
        dependency_paths = {"root"}
        affected_docs = all_docs
        invalidated = ["trace", "mates", "pairs", "shapes", "clashes"]
        mode = "full_reread"
        fallback = True
    elif not (root_changed or instances or mates or references or overlap_rows or recheck_scan or recheck_pairs):
        invalidated = []
        mode = "reuse_unchanged"
        fallback = False
    else:
        invalidated = ["trace"] if root_changed or instances or mates or references else []
        if mates or geometry or state:
            invalidated.extend(("mates", "pairs"))
        elif recheck_pairs:
            invalidated.append("pairs")
        if geometry:
            invalidated.append("shapes")
        if geometry or state or overlap_rows or recheck_scan:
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
        "context_parts": sorted(context_parts),
        "reusable_documents": doc_rows(all_docs - affected_docs),
        "reasons": sorted(reasons),
        "meaning": "只复用未受影响且已对齐的记录。无法证明实例对齐时退回全量重读。"
                   "局部未知或存疑的配对不能当作已确认结果复用，文件本身仍可独立复用。",
    }


CAD_EXTS = (".sldasm", ".sldprt", ".slddrw", ".stp", ".step", ".x_t", ".x_b")
SKIP_DIRS = frozenset({".git", ".orca", "__pycache__", "tmp", ".ruff_cache"})


def scan_cad_hashes(source_dir):
    """Hash all CAD files under source_dir using the same relative-path rules as Common.Inventory."""
    import hashlib
    import stat
    from pathlib import Path

    root = Path(source_dir).resolve(strict=True)
    result = {}

    def walk(folder):
        for item in sorted(folder.iterdir(), key=lambda p: p.name.casefold()):
            info = item.lstat()
            # Path.GetExtension(".STEP") returns ".STEP", unlike pathlib's suffix.
            cad = item.name.lower().endswith(CAD_EXTS) and not item.name.startswith("~$")
            attrs = getattr(info, "st_file_attributes", 0)
            if stat.S_ISLNK(info.st_mode) or attrs & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                # Junctions are not symlinks. Match Common.Models and Inventory.
                if cad and not attrs & stat.FILE_ATTRIBUTE_DIRECTORY:
                    raise ValueError("不允许模型链接 " + str(item))
                continue
            if stat.S_ISDIR(info.st_mode):
                if item.name.casefold() in SKIP_DIRS:
                    continue
                walk(item)
            elif stat.S_ISREG(info.st_mode) and cad:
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
    # Native verification compares inventory entries by exact relative spelling.
    # Full Unicode case folding can collapse separate Windows files (ß and ss).
    common = current.keys() & base_inputs.keys()
    added = sorted(current.keys() - base_inputs.keys())
    removed = sorted(base_inputs.keys() - current.keys())
    changed = sorted(k for k in common if current[k].lower() != base_inputs[k].lower())
    unchanged = len(common) - len(changed)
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
