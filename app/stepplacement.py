"""Optional comparison of XCAF occurrence frames with a registered assembly trace."""

from collections import Counter, defaultdict
import math

import spatial
from snapshot import ensure

ROTATION_TOL = 1e-6


def reference(db, snapshot, state, folder, report, link):
    """Use sealed inputs only. The two independent rebuilds may differ."""
    scope = link.get("step_input") or {}
    installed = scope.get("installed")
    ensure(
        report.get("rebuilt") is True
        and report.get("bom")
        and isinstance(installed, list)
        and installed
        and not scope.get("unread"),
        "位姿核对需要已重建且完整记录装配内零件的总装 STEP 和 BOM",
    )
    st, path, seal = db.pointer(snapshot)
    db.sealed(st)
    trace = db.snap.load(st, path, "trace-1.json")
    req = db.snap.load(st, path, "request.json")
    inputs = db.snap.load(st, path, "input.json")
    ensure(
        req["id"] == snapshot
        and len(req["steps"]) == 1
        and req["steps"][0]["op"] == "trace"
        and req["steps"][0]["file"] == trace["file"] == report["file"]
        and req["steps"][0]["config"] == trace["config"] == report["config"]
        and trace["file"].lower().endswith(".sldasm")
        and trace["rebuilt"] is True
        and trace["scopes"]["all_loaded"] is True
        and trace["scopes"]["full_mates"] is True
        and st["runtime"] == state["runtime"]
        and inputs
        and inputs
        == db.snap.load(st, path, "output.json")
        == db.snap.load(state, folder, "input.json")
        == db.snap.load(state, folder, "output.json"),
        "装配快照与导出任务的总装、配置、输入、重建或采集器不符",
    )
    nodes = {}
    for r in trace["context"]["instances"]:
        if (
            r.get("suppression") == 0
            or (r.get("space") or {}).get("assembly")
            or r["file"].lower().endswith(".sldasm")
        ):
            continue
        ensure(r["name"] and r["name"] not in nodes, "快照中安装位重名或空缺")
        nodes[r["name"]] = r
    names = {r["instance"] for r in installed}
    ensure(
        len(names) == len(installed) and nodes.keys() == names,
        "快照与导出前零件清单不同或有重名",
    )
    native = []
    for item in installed:
        row = nodes[item["instance"]]
        ensure(
            row["file"] == item["file"] and row["config"] == item["config"],
            "快照与导出前零件引用不同",
        )
        pose = row.get("pose") if row.get("suppression") in (2, 3) else None
        native.append(dict(item, pose=pose))
    return dict(
        snapshot=snapshot,
        seal=seal,
        native=native,
        trace_sha=st["record_hashes"]["trace-1.json"],
    )


def compare(rows, reference):
    """Claim a match only when both ends have a single candidate. Never match by volume."""
    from stepcheck import name_key, sensitive, volume_agrees

    native = reference["native"]

    def document(item):
        return name_key(item["file"]), name_key(item["config"])

    by_doc = defaultdict(list)
    incomplete = set()
    for i, item in enumerate(native):
        key = document(item)
        if spatial.rigid(item["pose"]):
            by_doc[key].append(i)
        else:
            incomplete.add(key)
    for row in rows:
        info = row.get("bom", {})
        if info.get("file") and (
            not spatial.rigid(row.get("step_pose"))
            or "bom_quantity_unknown" in row.get("bom_issues", ())
        ):
            incomplete.add(document(info))
    # Only remember the last candidate and the count at each end.
    # Many coincident components must not produce a quadratic result.
    candidates = []
    hits = Counter()
    for row in rows:
        pose = row.get("step_pose")
        info = row.get("bom", {})
        reason = None
        first = None
        count = 0
        if not spatial.rigid(pose):
            reason = "step_pose_unknown"
        elif not info.get("file"):
            reason = "step_reference_unknown"
        elif document(info) in incomplete:
            reason = "pose_group_incomplete"
        else:
            for i in by_doc[document(info)]:
                other = native[i]["pose"]
                delta = math.dist(pose[9:], other[9:])
                if delta > spatial.TOL:
                    continue
                rotation = math.dist(pose[:9], other[:9])
                if rotation <= ROTATION_TOL:
                    hits[i] += 1
                    count += 1
                    first = (i, delta, rotation)
        candidates.append((reason, count, first))

    paired = set()
    checked = mismatches = 0
    origins, rotations = [], []
    enriched = []
    for row, (reason, count, match) in zip(rows, candidates, strict=True):
        issues = []
        detail = dict(candidates=None if reason else count, issues=issues)
        if reason:
            issues.append(reason)
        elif match is None:
            issues.append("no_pose_match")
        elif count != 1 or hits[match[0]] != 1:
            issues.append("ambiguous_pose")
        else:
            i, delta, rotation = match
            paired.add(i)
            item = native[i]
            origins.append(delta)
            rotations.append(rotation)
            volume = item.get("volume_mm3")
            a = row["measured_mm3"]
            b = row.get("refined_mm3", a)
            agrees = None
            if (
                row["issues"]
                or type(volume) not in (int, float)
                or not math.isfinite(volume)
                or volume <= 0
                or a is None
            ):
                issues.append("position_volume_unknown")
            elif sensitive(a, b, volume):
                issues.append("position_volume_sensitive")
            else:
                checked += 1
                agrees = volume_agrees(a, volume)
                if not agrees:
                    mismatches += 1
                    issues.append("position_volume_disagreement")
            detail.update(
                instance=item["instance"],
                origin_delta_mm=delta,
                axes_matrix_delta=rotation,
                installed_mm3=volume,
                volume_agrees=agrees,
                delta_mm3=a - volume if agrees is not None else None,
            )
        enriched.append(dict(row, placement=detail))
    pending = []
    for i, item in enumerate(native):
        if i in paired:
            continue
        reason = (
            "native_pose_unknown"
            if not spatial.rigid(item["pose"])
            else "pose_group_incomplete"
            if document(item) in incomplete
            else "ambiguous_pose"
            if hits[i]
            else "no_pose_match"
        )
        pending.append(
            dict(
                kind="snapshot_position",
                instance=item["instance"],
                file=item["file"],
                config=item["config"],
                candidates=None if document(item) in incomplete else hits[i],
                issues=[reason],
            )
        )
    matched = len(paired)
    summary = dict(
        snapshot=reference["snapshot"],
        snapshot_trace_sha256=reference.get("trace_sha"),
        status="consistent"
        if len(rows) == len(native) == matched == checked and not mismatches
        else "review",
        frame_status="consistent" if len(rows) == len(native) == matched else "review",
        matched_volume_status=(
            "not_measured" if not matched else
            "consistent" if matched == checked and not mismatches else "review"
        ),
        native_instances=len(native),
        step_occurrences=len(rows),
        matched_occurrences=matched,
        unmatched_native=len(native) - matched,
        unmatched_step=len(rows) - matched,
        checked_volumes=checked,
        volume_disagreements=mismatches,
        unknown_volumes=matched - checked,
        max_origin_delta_mm=max(origins, default=None),
        max_axes_matrix_delta=max(rotations, default=None),
        origin_tolerance_mm=spatial.TOL,
        axes_matrix_tolerance=ROTATION_TOL,
        scope="按同输入装配快照的零件文件、配置、原点及方向矩阵双向唯一匹配。按匹配位置核对装配内体积。"
        "快照和写出是两次重建。坐标系重定义、可动件和重合安装位需复核。位姿与体积相符不证明形状相同。",
    )
    return enriched, summary, pending
