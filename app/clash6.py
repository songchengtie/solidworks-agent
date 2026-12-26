"""Join the previous whole-assembly interference detector only on a proven identical scene."""

from collections import Counter
import math

import records6 as db
import geometry6
from records6 import ensure, snap, Job, sha
from atlas import ROOT, page
from perception import pair_key
import spatial as geo


def legacy():
    import scan

    return scan


def path(job):
    return db.evidence_link(job, "scans")


def pointer(job):
    p = path(job)
    if not p.exists():
        return ()
    data = db.unjson(p.read_bytes())
    key = db.check_id(data["job"])
    _, d, h = db.read_state(key)
    ensure(data.get("state_sha") == h, "整装检测工位变化")
    return key, h, db.signature(p), db.signature(d / "clash-1.json")


def request(key, meta):
    return Job(key, meta["source"]).step("clash", file=meta["root"], config=meta["root_config"])


def verify_link(job, key):
    t, _, meta, inputs = db.verified(job)
    scan = legacy()
    expected = request(key, meta)
    # Older sealed clash requests omit the engine while newer swjob requests
    # include it.  Match the request shape that was actually sealed before
    # the legacy reader performs its exact evidence comparison.
    scan_state, scan_folder, _ = db.state(key)
    actual_request = db.snap.load(scan_state, scan_folder, "request.json")
    if len(actual_request["steps"]) != 1:
        db.sealed(scan_state)
        expected.data["steps"] = geometry6.validate_steps(
            actual_request["steps"], meta["root"], meta["root_config"]
        )
    if "engine" in actual_request:
        expected.data["engine"] = actual_request["engine"]
    else:
        expected.data.pop("engine", None)
    before = db.state(key)[2]
    result = scan.read_job(expected, meta, t, inputs)
    ensure(db.state(key)[2] == before, "干涉记录变化")
    ensure(result["rebuilt"] is True and t["rebuilt"] is True, "装配重建失败，不能挂接干涉结论")
    return dict(job=key, state_sha=before, trace_sha=meta["trace_sha"])


def register(job, key):
    db.pointer(job)
    ensure("shape-2.json" not in db.state(key)[0]["record_hashes"], "请用原 asm collect 命令整体登记")
    record = verify_link(job, key)
    db.register_single(job, "scans", record)
    v = db.opened(job)
    return v.result(scan=v.scan)


def run(job, execute=False):
    db.pointer(job)
    trace, _, meta, _ = db.verified(job)
    ensure(trace["rebuilt"] is True, "重建失败，不执行整装干涉归因")
    scan = legacy()
    task = scan.plan(job, meta)
    key = task.data["id"]
    if pointer(job):
        return db.opened(job).result(mode="registered", scan=db.opened(job).scan)
    if (snap.HOME / "jobs" / key).exists():
        if execute:
            return register(job, key)
        return dict(mode="existing", id=key)
    plan = db.HOME / "plans" / (key + ".json")
    pre = task.submit(plan, exe=scan.EXE)
    ensure(
        pre.get("exit_code") == 0
        and not pre["cold_reopen"]
        and pre["planned_writes"] == []
        and pre["steps"] == ["clash"],
        pre.get("error", "必须是单次只读整装检测"),
    )
    if not execute:
        return dict(
            mode="plan",
            **{k: pre[k] for k in ("id", "files", "bytes", "planned_writes", "steps", "sha256")},
        )
    doctor = db.command("doctor", exe=scan.EXE)
    ensure(
        doctor["inproc_ready"] and not doctor["pids"] and doctor["lock_state"] == "free", "SW 或旧锁正占用"
    )
    st = db.command("run", plan, exe=scan.EXE)
    ensure(
        st["exit_code"] == 0 and st["state"] == "succeeded" and st["hash"] == pre["sha256"],
        {"id": key, "state": st.get("state"), "error": st.get("error")},
    )
    return register(job, key)


def attach(v, ref):
    key, h, _, _ = ref
    record = db.unjson(path(v.meta["job"]).read_bytes())
    ensure(record == dict(job=key, state_sha=h, trace_sha=v.seed), "整装测量不属于此快照")
    st, d, now = db.state(key)
    ensure(now == h, "整装测量变化")
    apply_report(v, key, st, d)


def apply_report(v, key, st, d):
    report = snap.load(st, d, "clash-1.json")
    scan = legacy()
    ensure(
        st["runtime"]["core"] == sha(scan.CORE.read_bytes())
        and st["runtime"]["cli"] == sha(scan.EXE.read_bytes()),
        "干涉扩展版本不符",
    )
    ensure(
        report["file"] == v.file
        and report["config"] == v.config
        and report["rebuilt"] is True
        and v.rebuilt
        and report["restored"] is True
        and report["saved"] is False
        and report["flags"] == scan.FLAGS,
        "整装测量范围或设置不匹配",
    )
    missing = scan.check_positions(
        {"context": {"instances": [v.nodes[i].row for i in v.instances]}}, report["components"]
    )
    v.missing_scan_poses = frozenset(missing)
    flags = []
    good, unknown = scan.validated_hits(report, region_reasons=flags)
    v.regions = region_rows(v, report["hits"], flags)
    doubtful = {tuple(sorted(x["names"])) for x in unknown}
    for names, vol in good.items():
        ids = pair_key(*(v.paths[n] for n in names))
        nodes = [v.nodes[k] for k in ids]
        reasons = []
        if names in doubtful:
            reasons.append("other_unverified_hit_same_pair")
        if any(n.assembly or n.name in missing or not n.resolved for n in nodes):
            reasons.append("unresolved_part")
        if all(n.box for n in nodes) and (
            geo.gap(*[n.box for n in nodes]) > geo.TOL
            or vol > geo.overlap_capacity(*[n.box for n in nodes]) + 1e-6
        ):
            reasons.append("positive_volume_outside_boxes")
        selected = v.pairs.get(ids)
        if (
            selected
            and selected["status"] == "overlap"
            and abs(vol - selected["overlap_mm3"]) > max(1e-6, vol * 1e-6)
        ):
            reasons.append("local_volume_differs")
        elif selected and selected["status"] not in ("unknown", "overlap"):
            reasons.append("local_result_disagrees")
            v.pairs[ids] = dict(
                a=ids[0],
                b=ids[1],
                status="unknown",
                reasons=reasons,
                job=selected["job"],
                local_evidence=selected,
            )
        if reasons:
            unknown.append(dict(names=names, reasons=reasons, body_mm3=vol))
            continue
        v.clashes[ids] = dict(a=ids[0], b=ids[1], overlap_mm3=vol, job=key)
    for ids, r in list(v.pairs.items()):
        if any(v.nodes[i].name in v.missing_scan_poses for i in ids):
            unknown.append(dict(names=[v.nodes[i].name for i in ids], reasons=["missing_scan_pose"]))
        if r["status"] == "overlap" and ids not in v.clashes:
            if not any(set(item["names"]) == {v.nodes[i].name for i in ids} for item in unknown):
                unknown.append(dict(names=[v.nodes[i].name for i in ids], reasons=["local_only_positive"]))
                v.pairs[ids] = dict(
                    a=ids[0],
                    b=ids[1],
                    status="unknown",
                    reasons=["local_only_positive"],
                    job=r["job"],
                    local_evidence=r,
                )
    v.detected.update(v.clashes)
    grouped = {}
    for r in unknown:
        ids = tuple(sorted(v.paths[x] for x in r["names"]))
        qual = (
            "within"
            if len(set(ids)) == 1 and len(ids) == 2
            else "cross"
            if len(set(ids)) == len(ids) == 2
            else "unassigned"
        )
        v.uncertain.append(
            dict(
                ids=ids,
                reasons=r["reasons"],
                scope=qual,
                reported_mm3=r.get("reported_mm3"),
                body_mm3=r.get("body_mm3"),
            )
        )
        if qual == "cross":
            grouped.setdefault(ids, set()).update(r["reasons"])
    for ids, reasons in grouped.items():
        local = v.pairs.get(ids)
        if (
            local
            and local["status"] == "overlap"
            and reasons <= {"volume_disagreement", "other_unverified_hit_same_pair", "local_volume_differs"}
        ):
            v.detected[ids] = dict(
                a=ids[0],
                b=ids[1],
                job=key,
                overlap_mm3=None,
                local_mm3=local["overlap_mm3"],
                local_job=local["job"],
                volume_status="positive_but_conflicting_volume",
            )
    annotate_pairs(v, key, grouped)
    v.uncertain.sort(key=lambda r: r["scope"] != "cross")
    v.scan = dict(
        job=key,
        reported_regions=report["count"],
        positive_pairs=len(v.clashes),
        detected_pairs_including_local=len(v.detected),
        volume_disputed_positive=len(v.detected) - len(v.clashes),
        cross_check_pairs=len(grouped),
        unresolved_cross_pairs=len(set(grouped) - set(v.detected)),
        uncertain_entries=len(v.uncertain),
        uncertain_scope=dict(Counter(r["scope"] for r in v.uncertain)),
        uncertain_reasons=dict(Counter(k for row in v.uncertain for k in row["reasons"])),
        missing_poses=len(missing),
        note="按实例对汇总。positive_pairs 的整装体积读数一致，另列局部复测也为正但体积矛盾的对象。螺纹简化等需另判。",
    )


def annotate_pairs(v, key, grouped):
    """Keep a local measurement identifiable even when the whole assembly disagrees."""
    for ids, local in v.pairs.items():
        positive = v.detected.get(ids)
        reasons = sorted(grouped.get(ids, ()))
        if positive:
            status = positive.get("volume_status", "overlap")
        elif reasons:
            status = "review"
        else:
            status = "not_reported"
        whole = dict(job=key, status=status, overlap_mm3=positive.get("overlap_mm3") if positive else None)
        if reasons:
            whole["reasons"] = reasons
        row = dict(local, whole_scan=whole)
        if status == "positive_but_conflicting_volume":
            row["volume_status"] = status
            row["volume_note"] = "两件有交叠，体积读数有分歧。overlap_mm3 仅为局部值，综合体积未确认。"
        v.pairs[ids] = row


def region_rows(v, hits, reasons):
    """Preserve the native report order, including unassigned and self hits."""
    def finite(x):
        return type(x) in (int, float) and math.isfinite(x)

    rows = []
    for index, (hit, flags) in enumerate(zip(hits, reasons, strict=True)):
        names = hit["names"]
        ids = [v.paths[n] for n in names]
        scope = "unassigned"
        if len(ids) == 2:
            scope = "within" if ids[0] == ids[1] else "cross"
        center = hit.get("centroid_mm")
        if not (isinstance(center, list) and len(center) == 3 and all(finite(x) for x in center)):
            center = None
        body = hit.get("body_mm3")
        reported = hit.get("reported")
        stated = reported * 1e9 if finite(reported) else None
        rows.append(dict(
            index=index, names=names, ids=ids, scope=scope, centroid_mm=center,
            body_mm3=body if finite(body) else None,
            reported_mm3=stated if finite(stated) else None,
            possible=hit.get("possible") if type(hit.get("possible")) is bool else None,
            ignored=hit.get("ignored") if type(hit.get("ignored")) is bool else None,
            reasons=flags,
        ))
    return rows


def summarize_regions(rows):
    """Count the whole filtered set before paging. A disputed pair has no trusted total."""
    pairs = {}
    within = set()
    kinds = Counter()
    flags = 0
    for r in rows:
        kinds[r["scope"]] += 1
        flags += bool(r["reasons"])
        if r["scope"] == "within":
            within.add(r["ids"][0])
        if r["scope"] == "cross":
            pairs.setdefault(pair_key(*r["ids"]), []).append(r)
    good = []
    for items in pairs.values():
        if all(r["pair_status"] == "overlap" and not r["reasons"]
               and r["body_mm3"] is not None and r["body_mm3"] > 0 for r in items):
            good.append(math.fsum(r["body_mm3"] for r in items))
    return dict(
        cross_regions=kinds["cross"], cross_pairs=len(pairs),
        within_regions=kinds["within"], within_instances=len(within),
        unassigned_regions=kinds["unassigned"], flagged_regions=flags,
        review_cross_pairs=len(pairs) - len(good),
        cross_pair_sum_mm3=math.fsum(good) if good and len(good) == len(pairs) else None,
    )


def show_regions(v, k, other, scope, offset, limit):
    selected = v.subtree(k)
    opposite = v.subtree(v.get(other).id) if other else None
    ensure(opposite is None or selected.isdisjoint(opposite), "需要两个不相交的实例或子树")
    rows = []
    for row in v.regions:
        ids = row["ids"]
        if scope != "all" and scope != row["scope"]:
            continue
        if k != ROOT and selected.isdisjoint(ids):
            continue
        if opposite is not None and (row["scope"] != "cross" or opposite.isdisjoint(ids)):
            continue
        pair = v.detected.get(pair_key(*ids)) if row["scope"] == "cross" else None
        status = pair.get("volume_status", "overlap") if pair else "review"
        rows.append(dict(row, pair_status=status))
    return v.result(
        measured=v.scan is not None, scan=v.scan, regions=True, region_summary=summarize_regions(rows),
        **page(rows, offset, limit),
        meaning="region_summary 统计筛选后全部页。cross_pair_sum_mm3 只合计跨件对，可能重复计量。"
                "无跨件对或任一跨件对待核时为空。index 从 0 数整装原始条目。reported_mm3 是报告值，body_mm3 是交叠体体积。"
                "reasons 只针对本条，整对结论见 pair_status。centroid_mm 是装配坐标系形心，可能落在空处。"
                "形心缺失时为空。条目数不等于零件对数，未报告不能排除交叠。",
    )


def show(v, instance="root", uncertain=False, offset=0, limit=8, scope="all", regions=False, other=""):
    k = v.get(instance).id
    ensure(scope in ("all", "cross", "within", "unassigned"), "scope 选 all、cross、within 或 unassigned")
    ensure(not other or regions, "other 需要启用 regions")
    if regions:
        ensure(not uncertain, "原始区域和待核事项请分开查看")
        return show_regions(v, k, other, scope, offset, limit)
    ensure(uncertain or scope == "all", "scope 需要启用 uncertain 或 regions")
    selected = v.subtree(k)
    rows = []
    if uncertain:
        rows = [
            dict(
                **item, names=[v.nodes[x].name for x in item["ids"]], local=v.pairs.get(tuple(item["ids"]))
            )
            for item in v.uncertain
            if (scope == "all" or item["scope"] == scope)
            and (k == ROOT or selected.intersection(item["ids"]))
        ]
    else:
        for (i, j), item in sorted(
            v.detected.items(), key=lambda r: -(r[1]["overlap_mm3"] or r[1]["local_mm3"])
        ):
            if i in selected or j in selected:
                rows.append(
                    dict(
                        **item,
                        path_a=v.nodes[i].name,
                        path_b=v.nodes[j].name,
                        direct_mates=len(v.graph.get(i, {}).get(j, [])),
                    )
                )
    return v.result(
        measured=v.scan is not None, scan=v.scan, uncertain=uncertain, **page(rows, offset, limit)
    )
