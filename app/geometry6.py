"""One native read-only session for a full scan, shape capture and optional entity pairs."""

from snapshot import ensure, encode, sha


def steps(file, config, pairs=None):
    ensure(isinstance(file, str) and file.lower().endswith(".sldasm")
           and isinstance(config, str) and config.strip(), "请指定总装文件和配置")
    target = dict(file=file, config=config)
    result = [dict(op="clash", **target), dict(op="shape", **target)]
    if pairs is not None:
        ensure(isinstance(pairs, list) and 1 <= len(pairs) <= 48, "每次指定 1 至 48 对")
        seen = set()
        for pair in pairs:
            ensure(isinstance(pair, dict) and set(pair) == {"a", "b"}
                   and all(isinstance(s, str) and s.strip() for s in pair.values()), "配对对象不完整")
            key = frozenset(s.casefold() for s in pair.values())
            ensure(len(key) == 2 and key not in seen, "配对重复或对象相同")
            seen.add(key)
        result.append(dict(op="pairs", pairs=pairs, **target))
    return result


def validate_steps(actual, file, config):
    ensure(isinstance(actual, list) and len(actual) in (2, 3)
           and all(isinstance(row, dict) for row in actual), "联合采集步骤不完整")
    expected = steps(file, config, actual[-1].get("pairs") if len(actual) == 3 else None)
    ensure(actual == expected, "联合采集仅支持同一总装、同一配置、固定顺序的只读检查")
    return expected


def artifact(state, op):
    # Use only names covered by the sealed record set. Never pick a loose file from the worktree.
    extra = {"shape": 2, "pairs": 3}
    names = [f"{op}-{i}.json" for i in (1, extra[op]) if f"{op}-{i}.json" in state["record_hashes"]]
    ensure(len(names) == 1, "原生记录缺失或有多份 " + op)
    return names[0]


def select(state, request, op, file, config):
    rows = request["steps"]
    if len(rows) == 1:
        at = 0
    else:
        validate_steps(rows, file, config)
        at = {"shape": 1, "pairs": 2}[op]
    ensure(at < len(rows) and rows[at].get("op") == op, "任务缺少步骤 " + op)
    name = artifact(state, op)
    ensure(name == f"{op}-{at + 1}.json", "原生记录序号和步骤不符")
    return rows[at], name


def compatible_links(key, scan, shapes):
    ensure(all(not ref or ref[0] == key for ref in (scan, shapes)),
           "此快照已有其他整装或几何记录。保留原记录，请单独补测缺项，或对新快照联合采集")


def report_revisions(state, folder, work):
    """A state digest alone cannot detect changes to the referenced reports."""
    from records6 import signature

    names = ["request.json", "input.json", "output.json"]
    names.extend(f"{s['op']}-{i}.json" for i, s in enumerate(work, 1))
    revisions = []
    for name in names:
        p = folder / name
        before = signature(p)
        ensure(sha(p.read_bytes()) == state["record_hashes"].get(name)
               and before == signature(p), "联合采集报告已变化 " + name)
        revisions.append(before)
    return tuple(revisions)


def publish(job, record, verify):
    """Publish one verified stamp. No reader can see just one role of a new collection."""
    import os
    import tempfile
    from pathlib import Path
    import records6 as db

    dst = db.collection_path(job)
    dst.parent.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=dst.parent) as tmp:
        pending = Path(tmp) / "collection.json"
        db.freeze(pending, record)
        verify()
        with db.publishing(job):
            ensure(not (db.HOME / "scans" / (job + ".json")).exists()
                   and not (db.HOME / "shapes" / (job + ".json")).exists()
                   and not (db.HOME / "pairs" / job / (record["job"] + ".json")).exists(),
                   "已有单步证据，请保留并单独补测")
            try:
                if os.name == "nt":
                    os.rename(pending, dst)  # Windows rename never replaces an existing file.
                else:
                    os.link(pending, dst)
            except FileExistsError:
                ensure(dst.read_bytes() == pending.read_bytes(), "已有不同联合采集记录，保留原证据")


def run(job, requests=None, execute=False):
    import records6 as db
    import clash6
    import pairs6
    import shape6

    v = db.opened(job)
    ensure(v.rebuilt, "总装重建失败，禁止联合采集")
    trace, before, meta, inputs = db.verified(job)
    ensure(v.seed == meta["trace_sha"], "采集记录已变化")
    collector = db._collector(db.EXE)

    def key_for(rows):
        payload = [job, v.seed, meta["manifest"], steps(v.file, v.config, rows), collector]
        return "collect6-" + sha(encode(payload).encode())[:20]

    pairs, key = (None, key_for(None)) if requests is None else pairs6.planned_pairs(v, requests, key_for)
    work = steps(v.file, v.config, pairs)
    scan, shapes = clash6.pointer(job), shape6.pointer(v)
    compatible_links(key, scan, shapes)
    if scan and shapes and (pairs is None or key in v.pair_jobs):
        paired = db.pair_files(job)
        verified = db.current(job)
        ensure(scan == clash6.pointer(job) and shapes == shape6.pointer(v)
               and paired == db.pair_files(job) and before == db.state(job)[2],
               "读取期间联合采集登记已变化")
        return summary(db.opened(job), key, verified["shapes"], pairs, "registered")

    task = db.Job(key, meta["source"])
    task.data["steps"] = work
    if (db.snap.HOME / "jobs" / key).exists():
        if not execute:
            return dict(mode="existing", id=key, pairs=pairs or [],
                        action="用 --execute 核验已有任务并登记，失败记录保留")
    else:
        plan = db.submit(task, db.HOME / "plans" / (key + ".json"), execute, combined=True)
        if not execute:
            return dict(**plan, pairs=pairs or [])

    # Validate all reports before publishing any link. On restart an identical
    # link is reusable. A different snapshot or a different report cannot replace it.
    st, folder, digest = db.state(key)
    db.sealed(st)
    ensure(db.snap.load(st, folder, "request.json") == task.data, "联合采集任务与请求不符")
    record = clash6.verify_link(job, key)
    ensure(record == dict(job=key, state_sha=digest, trace_sha=v.seed), "联合采集证据已变化")
    data = shape6.validate(v, key, digest)
    probe = db.View(trace, meta)
    if pairs:
        probe.pairs.update(pairs6.check_report(probe, key, digest, inputs, meta["sw"]))
    clash6.apply_report(probe, key, st, folder)
    ensure(before == db.state(job)[2] and digest == db.state(key)[2], "校验期间记录变化")
    compatible_links(key, clash6.pointer(job), shape6.pointer(v))
    revisions = report_revisions(st, folder, work)
    def before_publish():
        ensure(revisions == report_revisions(st, folder, work) and before == db.state(job)[2]
               and digest == db.state(key)[2], "登记前联合采集证据已变化")
        compatible_links(key, clash6.pointer(job), shape6.pointer(v))

    publish(job, record, before_publish)
    linked = db.opened(job)
    ensure(clash6.pointer(job)[:2] == shape6.pointer(linked)[:2] == (key, digest)
           and (not pairs or key in linked.pair_jobs), "联合采集未完整登记")
    ensure(revisions == report_revisions(st, folder, work) and before == db.state(job)[2]
           and digest == db.state(key)[2], "登记期间联合采集证据已变化")
    return summary(linked, key, data.summary, pairs, "linked")


def summary(v, key, shapes, pairs, mode):
    from perception import pair_key

    rows = [v.pairs[pair_key(v.get(p["a"]).id, v.get(p["b"]).id)] for p in pairs or ()]
    return v.result(mode=mode, id=key, shapes=shapes, scan=v.scan, count=len(rows), results=rows)
