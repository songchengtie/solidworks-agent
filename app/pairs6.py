"""Selected component pairs. No unmeasured pair is emitted as a negative."""

import math

import records6 as db
import geometry6
from records6 import snap, ensure, Job, sha, encode
from atlas import page
from perception import pair_key
import spatial as geo

VOLUME_ABS_MM3 = 1e-6
VOLUME_REL = 1e-6


def positive(values):
    return isinstance(values, list) and all(
        type(v) in (int, float) and math.isfinite(v) and v > 0 for v in values
    )


def failed_check(index, hit, reason):
    """Expose the failed operation without promoting an empty result to zero volume."""
    code = hit.get("boolean_status")
    x, y = hit.get("intersection_mm3"), hit.get("boolean_mm3")
    report = dict(
        check_index=index,
        reason=reason,
        interference=hit.get("hit") if type(hit.get("hit")) is bool else None,
        boolean_status=code if type(code) is int else None,
        interference_sum_mm3=sum(x) if x and positive(x) else None,
        boolean_sum_mm3=sum(y) if y and positive(y) else None,
    )
    if report["boolean_status"] == 547:
        report["error_name"] = "swBodyOperationNonManifold"
        report["note"] = "临时实体求交返回非流形错误。无法据此判断原零件是否有缺陷。"
    elif reason == "volume_disagreement":
        report["note"] = "干涉检测和布尔求交的体积不一致。两项仅列原始读数。"
    return report


def solid_pair(row, a, b, key, rebuilt):
    result = dict(a=a.id, b=b.id, job=key, status="unknown", overlap_mm3=None, distance_mm=None)
    reasons = []
    counts = row.get("body_counts")
    checks = row.get("checks")
    if not isinstance(checks, list) or not all(isinstance(item, dict) for item in checks):
        checks = []
    if not rebuilt:
        reasons.append("rebuild_failed")
    if not a.resolved or not b.resolved:
        reasons.append("unresolved_pair")
    if a.gap or b.gap:
        reasons.append("unverified_bounds")
    if "pair_error" in row:
        reasons.append("pair_error")
    if (
        not isinstance(counts, list)
        or counts != [a.space.get("solids"), b.space.get("solids")]
        or any(type(n) is not int or n < 1 for n in counts)
        or not checks
        or len(checks) != math.prod(counts)
    ):
        reasons.append("body_count")
    total = 0.0
    empty_hit = False
    for index, hit in enumerate(checks):
        x, y = hit.get("intersection_mm3"), hit.get("boolean_mm3")
        success = type(hit.get("boolean_status")) is int and hit["boolean_status"] == 0
        if hit.get("hit") is True and x == [] and y == [] and success:
            empty_hit = True
            reasons.append("hit_without_solid")
            if "failed_check" not in result:
                result["failed_check"] = failed_check(index, hit, reasons[-1])
            continue
        if (
            not positive(x)
            or not positive(y)
            or not success
            or hit.get("hit") is not bool(x)
            or bool(x) != bool(y)
        ):
            reasons.append("boolean_status")
            result["failed_check"] = failed_check(index, hit, reasons[-1])
            break
        if not math.isclose(sum(x), sum(y), abs_tol=1e-6, rel_tol=1e-6):
            reasons.append("volume_disagreement")
            result["failed_check"] = failed_check(index, hit, reasons[-1])
            break
        total += sum(x)
    d = row.get("distance_mm")
    p = row.get("point_a_mm")
    q = row.get("point_b_mm")
    if "distance_error" in row or not (
        type(d) in (int, float)
        and math.isfinite(d)
        and d >= 0
        and geo.inside(p, a.box)
        and geo.inside(q, b.box)
        and abs(math.dist(p, q) - d) <= geo.TOL
    ):
        reasons.append("distance_witness")
    elif total > 0 and (
        geo.gap(a.box, b.box) > geo.TOL or total > geo.overlap_capacity(a.box, b.box) + 1e-6
    ):
        reasons.append("collision_outside_bounds")
    elif total > 0 and d > geo.TOL and not reasons:
        reasons.append("distance_contradicts_overlap")
    elif d + geo.TOL < geo.gap(a.box, b.box):
        reasons.append("distance_below_box_gap")
    if (
        total > 0
        and d is not None
        and type(d) in (int, float)
        and math.isfinite(d)
        and d > geo.TOL
        and "distance_contradicts_overlap" not in reasons
    ):
        reasons.append("inconsistent_evidence")
    if reasons:
        result["reasons"] = sorted(set(reasons))
        if "distance_contradicts_overlap" in reasons:
            result["conflicting_observations"] = dict(
                closest_mm=d,
                point_a_mm=p,
                point_b_mm=q,
                intersection_sum_mm3=sum(sum(hit["intersection_mm3"]) for hit in checks),
                boolean_sum_mm3=sum(sum(hit["boolean_mm3"]) for hit in checks),
            )
            result["note"] = "最近距离为正但两种实体求交均为正。读数冲突，禁止作为可用间隙。"
        elif (
            rebuilt
            and a.resolved
            and b.resolved
            and not a.gap
            and not b.gap
            and not set(reasons).intersection(
                {
                    "distance_witness",
                    "distance_below_box_gap",
                    "collision_outside_bounds",
                    "inconsistent_evidence",
                }
            )
        ):
            result.update(distance_mm=d, point_a_mm=p, point_b_mm=q)
        if empty_hit and set(reasons) == {"hit_without_solid"} and result.get("distance_mm") is not None and d <= geo.TOL:
            spans = geo.signed_overlap(a.box, b.box)
            result["box_span_overlap_mm"] = spans
            result["note"] = (
                "两条及以上坐标轴无可分辨的交叠厚度，可能棱边相碰。零距已测，交叠量未定。"
                if sum(abs(t) <= geo.TOL for t in spans) >= 2
                else "零距已测，干涉标志为真但两种求交均无实体。"
            )
        return result
    classification = "overlap" if total > 0 else "zero_within_tolerance" if d <= geo.TOL else "separated"
    result.update(
        status=classification,
        overlap_mm3=total,
        distance_mm=d,
        point_a_mm=p,
        point_b_mm=q,
        body_pairs=len(checks),
    )
    return result


def check_report(v, key, expected, inputs, sw):
    # Only sealed measurements with identical SW inputs, root config, and poses can be joined.
    from scan import check_positions

    st, d, digest = db.state(key)
    ensure(digest == expected and st["runtime"]["sw"] == sw, "配对测量已变化或 SW 版本不同")
    db.sealed(st)
    ensure(snap.load(st, d, "input.json") == inputs == snap.load(st, d, "output.json"), "装配源文件不一致")
    req = snap.load(st, d, "request.json")
    step, name = geometry6.select(st, req, "pairs", v.file, v.config)
    report = snap.load(st, d, name)
    ensure(req["id"] == key, "配对步骤不一致")
    ensure(
        report["file"] == v.file == step["file"]
        and report["config"] == v.config == step["config"]
        and report["saved"] is False
        and report["coincidence"] is False,
        "配置、文档、选项或保存状态不一致",
    )
    data = report["rows"]
    ensure([dict(a=x["a"], b=x["b"]) for x in data] == step["pairs"], "配对结果与清单不符")
    sample = {"context": {"instances": [v.nodes[i].row for i in v.instances]}}
    skipped = check_positions(sample, report["components"])
    out = {}
    for item in data:
        a = v.get(item["a"])
        b = v.get(item["b"])
        k = pair_key(a.id, b.id)
        ensure(
            k not in out
            and a.id != b.id
            and not a.assembly
            and not b.assembly
            and a.name not in skipped
            and b.name not in skipped,
            "测量对象重复或位姿不全",
        )
        out[k] = solid_pair(item, a, b, key, v.rebuilt and report["rebuilt"] is True)
    return out


def _readings(row):
    for section, names in (
        (None, ("distance_mm", "overlap_mm3")),
        ("conflicting_observations", ("closest_mm", "intersection_sum_mm3", "boolean_sum_mm3")),
        ("failed_check", ("interference_sum_mm3", "boolean_sum_mm3")),
    ):
        data = row if section is None else row.get(section, {})
        for name in names:
            value = data.get(name)
            if value is not None:
                yield (section, name), value


def _check_range(v, key, old, item):
    """Tolerance is not transitive. Keep actual low/high witnesses per scalar."""
    if not equivalent(old, item):
        return old
    if not hasattr(v, "_pair_bounds"):
        v._pair_bounds = {}
    bounds = v._pair_bounds.setdefault(key, {})
    if not bounds:
        for field, value in _readings(old):
            bounds[field] = ((value, old), (value, old))
    # Discrete fields already agree. For each nonnegative reading the valid
    # interval is contiguous. Only an expanding range can create a new conflict.
    for field, value in _readings(item):
        point = (value, item)
        low, high = bounds.get(field, (point, point))
        if value < low[0]:
            if not equivalent(high[1], item):
                return high[1]
            low = point
        if value > high[0]:
            if not equivalent(low[1], item):
                return low[1]
            high = point
        bounds[field] = low, high
    return None


def attach(v, key, expected, inputs, sw):
    reg = db.unjson(db.evidence_link(v.meta["job"], "pairs", key).read_bytes())
    ensure(reg == dict(job=key, state_sha=expected, trace_sha=v.seed), "配对记录变更")
    rows = check_report(v, key, expected, inputs, sw)
    for k, item in rows.items():
        old = v.pairs.get(k)
        if old is not None and "conflicting_pair_reports" in old.get("reasons", ()):
            # Replacing the second report could show two agreeing witnesses
            # for A/B/A, losing the evidence that made the pair uncertain.
            old.setdefault("additional_jobs", []).append(key)
            continue
        conflict = _check_range(v, k, old, item) if old is not None else None
        if conflict is not None:
            item = dict(
                a=k[0],
                b=k[1],
                status="unknown",
                reasons=["conflicting_pair_reports"],
                job=key,
                other_job=conflict["job"],
                reports=[conflict, item],
            )
        v.pairs[k] = item
    v.pair_jobs.append(key)


def equivalent(x, y):
    if x["status"] != y["status"] or "conflicting_pair_reports" in x.get("reasons", ()):
        return False
    if x["status"] == "unknown":
        dx, dy = x.get("distance_mm"), y.get("distance_mm")
        first, second = x.get("conflicting_observations"), y.get("conflicting_observations")
        if first is not None or second is not None:
            if not isinstance(first, dict) or not isinstance(second, dict):
                return False
            for field in ("closest_mm", "intersection_sum_mm3", "boolean_sum_mm3"):
                a, b = first.get(field), second.get(field)
                if type(a) not in (int, float) or type(b) not in (int, float):
                    return False
                if not math.isfinite(a) or not math.isfinite(b):
                    return False
                if field == "closest_mm":
                    if abs(a - b) > geo.TOL:
                        return False
                elif not math.isclose(a, b, rel_tol=VOLUME_REL, abs_tol=VOLUME_ABS_MM3):
                    return False
        left, right = x.get("failed_check", {}), y.get("failed_check", {})
        if any(left.get(k) != right.get(k) for k in ("reason", "interference", "boolean_status")):
            return False
        for name in ("interference_sum_mm3", "boolean_sum_mm3"):
            a, b = left.get(name), right.get(name)
            if a != b and (a is None or b is None or not math.isclose(a, b, rel_tol=VOLUME_REL, abs_tol=VOLUME_ABS_MM3)):
                return False
        return x.get("reasons") == y.get("reasons") and (
            (dx is None and dy is None) or (dx is not None and dy is not None and abs(dx - dy) <= geo.TOL)
        )
    return (
        math.isclose(x["overlap_mm3"], y["overlap_mm3"], rel_tol=VOLUME_REL, abs_tol=VOLUME_ABS_MM3)
        and abs(x["distance_mm"] - y["distance_mm"]) <= geo.TOL
    )


def show(v, instance="", other="", offset=0, limit=8):
    i = v.get(instance).id if instance else None
    j = v.get(other).id if other else None
    ensure(not other or instance and i != j, "请先指定第一个零件，第二个零件应当不同")
    filtered = [(k, x) for k, x in v.pairs.items() if (not i or i in k) and (not j or j in k)]
    section = page(filtered, offset, limit)
    section["rows"] = [
        dict(x, path_a=v.nodes[x["a"]].name, path_b=v.nodes[x["b"]].name) for _, x in section["rows"]
    ]
    return v.result(
        jobs=v.pair_jobs,
        whole_scan_measured=v.scan is not None,
        **section,
        tolerance_mm=geo.TOL,
        meaning="空结果表示没测。zero_within_tolerance 为容差内零距，unknown 无法定性。"
                "overlap_mm3 是局部结果，整装对照见 whole_scan，not_reported 表示整装未报告这一对。"
                "重复报告不一致时保留两份冲突读数，additional_jobs 列出此后载入的任务。仅限当前静态姿态。",
    )


def link_report(job, key):
    v = db.opened(job)
    _, h, meta, inputs = db.verified(job)
    st, _, digest = db.state(key)
    ensure("pairs-3.json" not in st["record_hashes"], "请用原 asm collect 命令整体登记")
    db.native_status(key, len(inputs))
    ensure(st["session"]["exit"] == "clean" and meta["trace_sha"] == v.seed, "请使用相同采集快照")
    rows = check_report(v, key, digest, inputs, meta["sw"])
    ensure(db.state(job)[2] == h and db.state(key)[2] == digest, "记录已变化")
    db.freeze(db.HOME / "pairs" / job / (key + ".json"), dict(job=key, state_sha=digest, trace_sha=v.seed))
    active = db.opened(job)
    return active.result(measurement=key, count=len(rows), results=[active.pairs[k] for k in rows])


def requested_pairs(v, requests, *, legacy_order=False):
    ensure(1 <= len(requests) <= 48, "每次指定 1 至 48 对")
    ordered = {}
    for first, second in requests:
        a = v.get(first)
        b = v.get(second)
        ensure(
            a.id != b.id and not a.assembly and not b.assembly and a.resolved and b.resolved,
            "请从已解析的叶子零件中选两个不同的实例",
        )
        ensure(not a.gap and not b.gap, "实体范围未核实，拒绝把此配对作为已验结果")
        ensure(a.space["solids"] * b.space["solids"] <= 256, "单对包含超过 256 组实体组合，请缩小范围")
        k = pair_key(a.id, b.id)
        ensure(k not in ordered, "重复配对")
        ordered[k] = {"a": v.nodes[k[0]].name, "b": v.nodes[k[1]].name}
    if legacy_order:
        return [ordered[k] for k in sorted(ordered)]
    # Instance IDs change with the trace digest. Keep both the direction of
    # each boolean operation and the batch order stable across recaptures.
    paths = sorted(pair_key(row["a"], row["b"]) for row in ordered.values())
    return [dict(a=a, b=b) for a, b in paths]


def planned_pairs(v, requests, key_for):
    pairs = requested_pairs(v, requests)
    key = key_for(pairs)
    jobs = snap.HOME / "jobs"
    if not (jobs / key).exists():
        # Never run another job just because it used the former ID ordering.
        # Its request, inputs and sealed output still undergo normal checks.
        old = requested_pairs(v, requests, legacy_order=True)
        if old != pairs:
            legacy = key_for(old)
            if (jobs / legacy).exists():
                return old, legacy
    return pairs, key


def measure(job, requests, execute=False):
    v = db.opened(job)
    ensure(v.rebuilt, "总装重建失败，禁止归因，请先修复后另行采集")
    _, _, meta, _ = db.verified(job)
    ensure(meta["trace_sha"] == v.seed, "登记记录已变化")
    def key_for(rows):
        return "pairs6-" + sha(encode([job, v.seed, rows]).encode())[:20]

    pairs, key = planned_pairs(v, requests, key_for)
    if (snap.HOME / "jobs" / key).exists():
        if execute:
            return link_report(job, key)
        return dict(
            mode="existing", id=key, pairs=pairs, action="可用 --execute 核验并登记，不会重复启动 SW"
        )
    task = Job(key, meta["source"]).step("pairs", file=v.file, config=v.config, pairs=pairs)
    r = db.submit(task, db.HOME / "plans" / (key + ".json"), execute)
    return link_report(job, key) if execute else dict(**r, pairs=pairs)
