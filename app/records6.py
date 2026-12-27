"""Read sealed jobs. A catalog holds pointers, never copied CAD or mutable geometric answers."""

from __future__ import annotations

import os
from contextlib import contextmanager
from pathlib import Path
from functools import lru_cache

from perception import View
from atlas import VERSION, page
import snapshot as snap
from snapshot import ensure, encode, sha, unjson
from swplan import Job, check_id, command, query
import geometry6

HERE = Path(__file__).resolve().parent
HOME = Path(os.environ.get("SWASM_HOME", os.path.join(os.environ.get("LOCALAPPDATA", "."), "SwJob", "asm"))).resolve()
EXE = HERE / "bin" / "swjob.exe"
CORE = HERE / "bin" / "SwJob.Core.dll"
CATALOG = HOME / "maps"


def _session_ready(st):
    session = st.get("session") or {}
    return (
        st.get("engine") == "inproc"
        and isinstance(session, dict)
        and session.get("exit") == "clean"
        and session.get("doc_count") == 0
        and session.get("frame_restored") is True
        and session.get("cwd_restored") is True
        and snap.settings_restored(session)
    )


def _collector_files(exe):
    return {
        "core": exe.with_name("SwJob.Core.dll"),
        "cli": exe,
        "SwJob.Adapter.dll": exe.with_name("SwJob.Adapter.dll"),
        "SwJob.swb": exe.with_name("SwJob.swb"),
    }


def _collector(exe):
    return {name: sha(path.read_bytes()) for name, path in _collector_files(exe).items()}


def _matches(st, current):
    runtime = st.get("runtime")
    return isinstance(runtime, dict) and all(runtime.get(k) == v for k, v in current.items())


def sealed(st, exe=None):
    ensure(
        _session_ready(st),
        "需要正常退出、零残留文档及完整的选项和加载项恢复记录，旧记录缺项请用新任务号重新采集",
    )
    ensure(
        _matches(st, _collector(exe or EXE)),
        "采集器版本不符，请用本版重新采集，旧记录留在原工位",
    )


def state(job):
    return snap.state(check_id(job))


# Repeated listing passes over multiple batches otherwise evict every
# previous entry. The state file is still read and hashed on every lookup.
@lru_cache(maxsize=256)
def validated_state(job, base, digest):
    st, d, h = state(job)
    ensure(h == digest and base == snap.HOME, "读取期间工位已变化")
    return st, d, h


def read_state(job):
    raw = (snap.HOME / "jobs" / check_id(job) / "state.json").read_bytes()
    return validated_state(job, snap.HOME, sha(raw))


def freeze(path, data):
    path.parent.mkdir(exist_ok=True, parents=True)
    raw = (encode(data) + "\n").encode("utf8")
    if path.exists():
        ensure(path.read_bytes() == raw, "已有不同记录，保留原证据，请使用新任务号 " + path.name)
        return
    with path.open("xb") as f:
        f.write(raw)


def preflight(job, source, files, execute=False, stored_configs=False):
    """Read stored links. Optionally open each root in Large Design Review."""
    path = HOME / "plans" / (check_id(job) + ".json")
    flags = {"stored_configs": True} if stored_configs else {}
    step = Job(job, source).step("dependencies", files=files, preflight=True, **flags)
    result = submit(step, path, execute)
    if not execute:
        return result
    st, folder, _ = state(job)
    sealed(st)
    rows = snap.load(st, folder, "references-1.json")
    from dependencies6 import hints, counts

    candidates = counts(hints(rows, snap.load(st, folder, "input.json")), stored_configs)
    blocked = sum(bool(row["issues"]) for row in rows)
    review = sum(bool(row["path_review"]) for row in rows)
    if stored_configs:
        views = [row["configuration_view"] for row in rows]
        return dict(job=job, mode="preflight", assemblies=len(rows), blocked=blocked, path_review=review,
                    opened=any(v["opened"] for v in views), stored_configs=True, candidate_counts=candidates,
                    config_review=sum(bool(v["review"]) for v in views), rows=rows, cad_release="not_assessed",
                    meaning="按各总装所在目录查缺件，并用大型设计审阅核对保存的活动配置与副本配置名。"
                            "缺失、改名和未能读取的项目需复核。未解析实体，未验证配合或几何。")
    return dict(job=job, mode="preflight", assemblies=len(rows), blocked=blocked, path_review=review,
                opened=False, rows=rows, cad_release="not_assessed", candidate_counts=candidates,
                meaning="每个总装只查所在目录及子目录。跨目录或同名候选单列，未打开模型，未证实实际路径、配置或虚拟件可用。")


def capture(job, source, file, config, execute=False):
    path = HOME / "plans" / (check_id(job) + ".json")
    ensure(config and config.strip() and file.lower().endswith(".sldasm"), "请指定总装文件和配置")
    step = Job(job, source).trace(file, config=config, all_loaded=True, mates=True, diagnostic=True)
    result = submit(step, path, execute)
    if execute:
        return register(job)
    return result


def capture_incremental(job, base_job, source, execute=False, rebuild="auto"):
    """Incrementally recapture an assembly reusing unchanged document/mate records from a sealed base_job."""
    from incremental6 import source_delta

    st_base, folder_base, _ = pointer(base_job)
    sealed(st_base)
    req_base = snap.load(st_base, folder_base, "request.json")
    inputs_base = snap.load(st_base, folder_base, "input.json")
    step0 = req_base["steps"][0]
    file = step0["file"]
    config = step0["config"]
    base_trace = (folder_base / "trace-1.json").resolve(strict=True)
    digest = st_base["record_hashes"]["trace-1.json"]
    ensure(sha(base_trace.read_bytes()) == digest, "基线 trace-1.json 摘要变化，禁止复用")
    ensure(rebuild in ("auto", "full", "none"), "重建模式须为 auto、full 或 none")
    # Use the sealed step result so the unchanged path need not parse a large trace.
    rebuilt = snap.load(st_base, folder_base, "steps.json")[0]["result"]["rebuilt"] is True
    delta = source_delta(inputs_base, source)
    if delta["mode"] == "reuse_unchanged" and (rebuild == "none" or (rebuild == "auto" and rebuilt)):
        return dict(mode="reuse_unchanged", base_job=base_job, file=file, config=config,
                    rebuilt=rebuilt, delta=delta)
    path = HOME / "plans" / (check_id(job) + ".json")
    step = Job(job, source).trace(
        file,
        config=config,
        all_loaded=True,
        mates=True,
        diagnostic=True,
        rebuild=rebuild,
        base_trace=base_trace if rebuilt else "",
        base_trace_sha256=digest if rebuilt else "",
    )
    result = submit(step, path, execute)
    if execute:
        reg = register(job)
        st_new, folder_new, _ = pointer(job)
        t_new = snap.load(st_new, folder_new, "trace-1.json")
        return dict(reg, base_job=base_job, delta=delta, incremental=t_new.get("incremental"), timing=t_new.get("timing"))
    return dict(result, base_job=base_job, delta=delta)


def capture_ready(info):
    """Return whether a read-only trace may start beside an existing SW PID."""
    return bool(info.get("inproc_ready") and info.get("lock_state") == "free")


def submit(step, path, execute, exe=EXE, *, combined=False):
    job = step.data["id"]
    folder = Path(step.data["source"])
    ensure(
        not path.resolve().is_relative_to(folder) and not CATALOG.is_relative_to(folder),
        "工位必须设在参考目录之外",
    )
    ensure(not (snap.HOME / "jobs" / job).exists(), "任务号已存在。成功任务可 register，失败任务先核对记录")
    rows = step.data["steps"]
    if combined:
        ensure(rows and isinstance(rows[0], dict), "无联合采集步骤")
        geometry6.validate_steps(rows, rows[0].get("file"), rows[0].get("config"))
    else:
        ensure(len(rows) == 1, "必须是单步只读检查")
    ops = [row["op"] for row in rows]
    p = step.submit(path, exe=exe)
    ensure(
        p["exit_code"] == 0 and not p["cold_reopen"] and p["planned_writes"] == [] and p["steps"] == ops,
        p.get("error", "原生只读计划与请求步骤不一致"),
    )
    if not execute:
        return dict(
            mode="plan", **{k: p[k] for k in ("id", "files", "bytes", "steps", "planned_writes", "sha256")}
        )
    info = command("doctor", exe=exe)
    # Assembly capture is a single read-only trace. An existing SolidWorks PID
    # does not by itself prove that this isolated job is busy. The worker and
    # the legacy entry have both run cleanly with the resident PID, so gate on
    # bridge and legacy-lock readiness instead of PID count.
    ensure(capture_ready(info), "锁占用或本机桥未就绪，本次不提交")
    if combined:
        ensure(not info["pids"], "整装干涉检测要求工位空闲")
    st = command("run", path, exe=exe)
    ensure(
        st["exit_code"] == 0 and st["state"] == "succeeded" and st["hash"] == p["sha256"],
        {"id": job, "state": st.get("state"), "error": st.get("error")},
    )
    return st


def verified(job, expected=None):
    # Reuse the older trace validator with its source/current and output/rehash checks.
    t, digest, meta, inputs = snap.verified_trace(job, expected)
    st, folder, h = state(job)
    sealed(st)
    ensure(digest == h and st["record_hashes"]["trace-1.json"] == meta["trace_sha"], "任务在验证中变更")
    request = snap.load(st, folder, "request.json")
    ensure(
        len(request["steps"]) == 1
        and request["steps"][0]["config"] == t["config"]
        and t["file"] == request["steps"][0]["file"],
        "总装或配置不一致",
    )
    ensure(
        meta["root"].lower().endswith(".sldasm")
        and t["scopes"]["full_mates"]
        and t["scopes"]["all_loaded"],
        "需要完整装配体记录",
    )
    return t, digest, meta, inputs


def register(job):
    t, h, meta, inputs = verified(job)
    v = View(t, meta)
    ensure(v.instances, "没有可识别的组件")
    stamp = dict(job=job, trace_sha=meta["trace_sha"], state_sha=h, schema=VERSION)
    freeze(CATALOG / (job + ".json"), stamp)
    return dict(mode="registered", current_files=len(inputs), source_verified=True, **v.summary(limit=4))


def pointer(job):
    p = CATALOG / (check_id(job) + ".json")
    if not p.is_file():
        raise ValueError("此装配未登记。先查 list，已有完整采集可用 register " + job)
    stamp = unjson(p.read_bytes())
    ensure(stamp["job"] == job and stamp["schema"] == VERSION, "装配索引和当前版本不一致")
    st, d, h = read_state(job)
    ensure(
        stamp["state_sha"] == h
        and stamp["trace_sha"] == st["record_hashes"]["trace-1.json"]
        and st["session"]["exit"] == "clean",
        "采集记录发生变化",
    )
    return st, d, h


def signature(path):
    s = path.stat()
    return path.as_posix(), s.st_size, s.st_mtime_ns, s.st_ctime_ns, s.st_ino


def collection_path(job):
    return HOME / "collections" / (check_id(job) + ".json")


@contextmanager
def publishing(job):
    """Only serialize the final pointer check and write. No CAD call or report read here."""
    marker = collection_path(job).with_suffix(".publishing")
    marker.parent.mkdir(exist_ok=True, parents=True)
    with marker.open("a+b") as handle:
        try:
            if os.name == "nt":
                import msvcrt
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as exc:
            raise ValueError("此快照正在登记或目录不可用，稍后请用原命令重试") from exc
        yield  # Closing the handle releases ownership, including on process exit.


def register_single(job, kind, record):
    ensure(kind in ("shapes", "scans"), "仅允许登记几何或整装干涉")
    with publishing(job):
        ensure(not collection_path(job).exists(), "已有联合采集登记，保留原记录")
        freeze(evidence_link(job, kind), record)


def evidence_link(job, kind, key=None):
    """One collect stamp represents every role in that sealed native job."""
    combined = collection_path(job)
    normal = (HOME / kind / check_id(job) / (check_id(key) + ".json") if kind == "pairs"
              else HOME / kind / (check_id(job) + ".json"))
    if not combined.exists():
        return normal
    if kind == "pairs" and unjson(combined.read_bytes())["job"] != key:
        return normal
    ensure(not normal.exists(), "单步和联合采集登记发生冲突，请检查留存的证据")
    return combined


def pair_files(job):
    folder = HOME / "pairs" / check_id(job)
    keys = [check_id(item.stem) for item in folder.glob("*.json")]
    combined = collection_path(job)
    if combined.exists():
        record = unjson(combined.read_bytes())
        key = check_id(record["job"])
        st, _, h = read_state(key)
        ensure(h == record["state_sha"] and "shape-2.json" in st["record_hashes"],
               "联合采集登记与原生记录不符")
        if "pairs-3.json" in st["record_hashes"]:
            keys.append(key)
    rows = []
    for key in sorted(keys):
        st, d, h = read_state(key)
        item = evidence_link(job, "pairs", key)
        rows.append((key, h, signature(item), signature(d / geometry6.artifact(st, "pairs"))))
    return tuple(rows)


def _collector_revision():
    return tuple(signature(path) for path in _collector_files(EXE).values())


@lru_cache(maxsize=5)
def _load(job, h, revision, paired, scan, collector):
    st, d, h2 = pointer(job)
    ensure(h2 == h, "登记记录已经变化")
    sealed(st)
    t = snap.load(st, d, "trace-1.json")
    meta = dict(job=job, at=st["at"], trace_sha=st["record_hashes"]["trace-1.json"])
    view = View(t, meta)
    if paired:
        from pairs6 import attach

        inputs = snap.load(st, d, "input.json")
        for key, expected, _, _ in paired:
            attach(view, key, expected, inputs, st["runtime"]["sw"])
    import clash6

    if scan:
        clash6.attach(view, scan)
    ensure(
        signature(d / "trace-1.json") == revision
        and _collector_revision() == collector
        and state(job)[2] == h
        and pair_files(job) == paired
        and clash6.pointer(job) == scan,
        "读取期间记录有变化，请重新读取",
    )
    return view


def opened(job):
    import clash6

    _, d, h = pointer(job)
    return _load(job, h, signature(d / "trace-1.json"), pair_files(job), clash6.pointer(job),
                 _collector_revision())


def current(job):
    import clash6
    import pairs6
    import shape6

    _, folder, h = pointer(job)
    revision = signature(folder / "trace-1.json")
    paired = pair_files(job)
    scan = clash6.pointer(job)
    view = opened(job)
    shape = shape6.pointer(view)
    t, _, meta, inputs = verified(job, h)
    ensure(view.seed == meta["trace_sha"], "快照与复核不符")
    seen = []
    for key, old, _, _ in paired:
        native_status(key, len(inputs))
        record = unjson(evidence_link(job, "pairs", key).read_bytes())
        ensure(record == dict(job=key, state_sha=old, trace_sha=view.seed), "配对记录与快照不符")
        pairs6.check_report(view, key, old, inputs, meta["sw"])
        seen.append(key)
    if scan:
        record = clash6.verify_link(job, scan[0])
        ensure(unjson(clash6.path(job).read_bytes()) == record, "干涉记录与快照不符")
    shapes = shape6.verify(view, inputs, shape)
    ensure(
        pointer(job)[2] == h
        and signature(folder / "trace-1.json") == revision
        and pair_files(job) == paired
        and clash6.pointer(job) == scan
        and shape6.pointer(view) == shape
        and seen == view.pair_jobs
        and (view.scan or {}).get("job") == (scan[0] if scan else None),
        "复核期间证据有变化，请重新复核",
    )
    return dict(
        job=job,
        snapshot=view.seed[:16],
        source_checked_now=True,
        files=len(inputs),
        trace_sha=meta["trace_sha"],
        manifest=meta["manifest"],
        shapes=shapes,
        pair_jobs=seen,
        clash_job=(view.scan or {}).get("job"),
        cad_release="not_assessed",
        rebuilt=t["rebuilt"],
        meaning="已核源文件、工位副本和证据摘要。没有启动 SW 或重新求解。",
    )


def native_status(key, expected, exe=EXE):
    status = query(key, "steps", current=True, rehash=True, exe=exe)
    ensure(
        status["exit_code"] == 0
        and not status.get("unsealed_records")
        and status["checked_inputs"] == status["checked_files"] == expected,
        status.get("error", "工位文件数或摘要不一致"),
    )


def listing(offset=0, limit=8, text="", compatible_only=False):
    try:
        current = _collector(EXE)
    except OSError:
        current = None
    tokens = text.casefold().split()
    rows = []
    for p in sorted(CATALOG.glob("*.json")):
        try:
            st, d, _ = pointer(p.stem)
            if compatible_only and (current is None or not _matches(st, current) or not _session_ready(st)):
                continue
            req = snap.load(st, d, "request.json")
            r = req["steps"][0]
            folder = Path(req["source"]).name
            haystack = " ".join((p.stem, folder, r["file"], r["config"])).casefold()
            if not all(k in haystack for k in tokens):
                continue
            reason = None
            if current is None:
                reason = "collector_unavailable"
            elif not _matches(st, current):
                reason = "collector_mismatch"
            elif not _session_ready(st):
                reason = "incomplete_session"
            runtime = st.get("runtime") or {}
            rows.append(
                dict(
                    job=p.stem,
                    folder_hint=folder,
                    file=r["file"],
                    config=r["config"],
                    at=st["at"],
                    snapshot=st["record_hashes"]["trace-1.json"][:16],
                    collector_core=str(runtime.get("core") or "")[:12] if isinstance(runtime, dict) else "",
                    **({"unavailable": True, "reason": reason} if reason else {}),
                )
            )
        except (ValueError, OSError, KeyError, TypeError, IndexError):
            if not compatible_only and all(k in p.stem.casefold() for k in tokens):
                rows.append(dict(job=p.stem, unavailable=True, reason="invalid_record"))
    return dict(source_checked_now=False, collector_core=current["core"][:12] if current else None,
                compatible_only=compatible_only, **page(rows, offset, limit))
