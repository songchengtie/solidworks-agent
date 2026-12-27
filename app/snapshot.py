"""Exact lookup in a local, immutable trace snapshot. Never starts SW. Reads are historical by default."""

from __future__ import annotations

import hashlib
import json
import os
import sqlite3
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get("SWJOB_HOME") or Path(os.environ["LOCALAPPDATA"]) / "SwJob")
sys.path.insert(0, str(Path(__file__).resolve().parent))
SCHEMA = 402
KINDS = ("features", "sketches", "dimensions", "instances", "mates", "mate_users")
DDL = """
CREATE TABLE locator(id TEXT PRIMARY KEY,job TEXT,file TEXT,cfg TEXT,clean INTEGER,sketches INTEGER,
                     annulus INTEGER,tested INTEGER,sha TEXT,words TEXT) WITHOUT ROWID;
CREATE INDEX content_key ON locator(sha);
CREATE TABLE mate_index(job TEXT, ord INTEGER, file TEXT,cfg TEXT,label TEXT,kind TEXT,
                        PRIMARY KEY(job,ord)) WITHOUT ROWID;
CREATE TABLE endpoints(job TEXT, ord INTEGER, pos INTEGER, instance TEXT, part TEXT,
                       PRIMARY KEY(job,ord,pos)) WITHOUT ROWID;
CREATE TABLE checks(job TEXT PRIMARY KEY, body TEXT NOT NULL) WITHOUT ROWID;
CREATE TABLE profiles(job TEXT, file TEXT, cfg TEXT, body TEXT NOT NULL,
                      PRIMARY KEY(job,file,cfg)) WITHOUT ROWID;
CREATE TABLE ends(job TEXT, file TEXT, cfg TEXT, ord INTEGER, body TEXT NOT NULL,
                  PRIMARY KEY(job,file,cfg,ord)) WITHOUT ROWID;
CREATE TABLE meta(job TEXT PRIMARY KEY, state_sha TEXT NOT NULL, details TEXT NOT NULL) WITHOUT ROWID;
CREATE TABLE doc(job TEXT, file TEXT, cfg TEXT, details TEXT NOT NULL, PRIMARY KEY(job,file,cfg)) WITHOUT ROWID;
CREATE TABLE items(job TEXT, topic TEXT, file TEXT, cfg TEXT, label TEXT, ord INTEGER, body TEXT NOT NULL,
                   PRIMARY KEY(job,topic,file,cfg,label,ord)) WITHOUT ROWID;
CREATE TABLE uses(job TEXT, assembly TEXT, cfg TEXT, component TEXT, mate TEXT, ord INTEGER,
                  PRIMARY KEY(job,assembly,cfg,component,mate,ord)) WITHOUT ROWID;
"""
EXACT = "SELECT body FROM items WHERE job=? AND topic=? AND file=? AND cfg=? AND label=? ORDER BY ord"
REVERSE = """SELECT i.body FROM uses AS u JOIN items AS i ON
    (i.job,i.topic,i.file,i.cfg,i.label,i.ord)=(u.job,'mates',u.assembly,u.cfg,u.mate,u.ord)
    WHERE u.job=? AND u.assembly=? AND u.cfg=? AND u.component=? ORDER BY u.mate,u.ord"""


def settings_restored(session):
    """Require positive exit evidence even if the add-in started disabled."""
    addin = session.get("addin")
    if not isinstance(addin, dict) or addin.get("pending_exit"):
        return False
    before, after = session.get("options_before"), session.get("options_after")
    ids = session.get("option_ids", [10, 119, 372])
    return (isinstance(before, list) and ids in ([10, 119, 372], [10, 119, 372, 446])
            and len(before) == len(ids) and before == after
            and all(type(v) is bool for v in before + after)
            and all(type(addin.get(k)) is int for k in ("before", "restored", "after_exit"))
            and addin["before"] == addin["restored"] == addin["after_exit"])


def ensure(ok, msg):
    if not ok:
        raise ValueError(str(msg))


def encode(data):
    return json.dumps(data, ensure_ascii=False, separators=(",", ":"), sort_keys=True, allow_nan=False)


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def identifier(job, file, cfg):
    return sha(encode([job, file, cfg]).encode())[:16]


def unjson(raw):
    return json.loads(raw.decode("utf-8-sig"))


def state(job):
    from swplan import check_id

    path = HOME / "jobs" / check_id(job)
    raw = (path / "state.json").read_bytes()
    s = unjson(raw)
    ensure(
        s["id"] == job and s["state"] == "succeeded" and not s.get("saved") and s["changed"] == [],
        job + " 非成功只读任务",
    )
    folder = path / f"attempt-{s['number']:03d}"
    # The normal record contains the exact path we just constructed. Only
    # aliases require two filesystem resolutions to establish equality.
    ensure(s["attempt"] == str(folder) or folder.resolve() == Path(s["attempt"]).resolve(), job + " 工位不一致")
    return s, folder, sha(raw)


def load(s, folder, file):
    ensure(Path(file).name == file and file in s["record_hashes"], "未登记的记录")
    raw = (folder / file).read_bytes()
    ensure(sha(raw) == s["record_hashes"][file], file + " 摘要变化")
    return unjson(raw)


def validate(job, expected):
    from swplan import query

    v = query(job, "steps", current=True, rehash=True)
    ensure(
        v["exit_code"] == 0
        and not v.get("unsealed_records")
        and v["checked_files"] == v["checked_inputs"] == expected,
        v.get("error", "清单不完整"),
    )


def verified_trace(job, expected_state=None):
    s, d, h = state(job)
    ensure(not expected_state or expected_state == h, "任务已变化，需重新建库")
    inputs = load(s, d, "input.json")
    ensure(inputs == load(s, d, "output.json"), "源与产物不同")
    validate(job, len(inputs))
    steps = [item["step"] for item in load(s, d, "steps.json") if item["op"] == "trace"]
    ensure(len(steps) == 1, "此实验只接受一次完整 trace")
    name = f"trace-{steps[0]}.json"
    t = load(s, d, name)
    part = t["file"].lower().endswith(".sldprt")
    if part:
        ensure(
            len(t["records"]) == 1
            and not t["records"][0]["assembly"]
            and not t["records"][0]["requested"]
            and t["file"] == t["records"][0]["file"],
            "不接受定向零件采集",
        )
    else:
        ensure(t["scopes"]["all_loaded"] and t["scopes"]["full_mates"], "不接受局部采集")
    request = load(s, d, "request.json")
    ensure(request["id"] == job and s["session"]["exit"] == "clean", "需要正常退出且请求一致")
    meta = {
        "job": job,
        "source": request["source"],
        "totals": t["totals"],
        "step": steps[0],
        "root": t["file"],
        "root_config": t["config"],
        "rebuilt": t["rebuilt"],
        "diagnostic": t["diagnostic"],
        "scopes": t["scopes"],
        "context_issues": len(t["context"]["issues"]),
        "manifest": sha(encode(inputs).encode()),
        "files": len(inputs),
        "at": s["at"],
        "trace": name,
        "trace_sha": s["record_hashes"][name],
        "core": s["runtime"]["core"],
        "sw": s["runtime"]["sw"],
    }
    source = Path(meta["source"])
    if source.name == "input" and source.parent.name == job and source.parent.parent.name == "single":
        original = unjson((source.parent / "origin.json").read_bytes())
        ensure(
            part
            and len(inputs) == 1
            and Path(original["path"]).name == t["file"]
            and sha(Path(original["path"]).read_bytes()) == original["sha256"] == inputs[t["file"]],
            "独立暂存来源变化",
        )
        meta["original"] = original["path"]
    ensure(h == state(job)[2], "采集状态已改变")
    return t, h, meta, inputs


def document(r):
    return {
        "owner": r["owner"],
        "sha256": r["sha256"],
        "config_rebuilt": r["config_rebuilt"],
        "issues": len(r["issues"]),
        "references": len(r["references"]),
        "partial": bool(r["requested"]),
        "feature_errors": sum(bool(x["error"]) for x in r["features"]),
        "sketch_concerns": sum(x.get("status") != 3 or x.get("fixed") != 0 for x in r["sketches"]),
    }


def materialize(db, job):
    t, h, meta, inputs = verified_trace(job)
    db.execute("INSERT INTO meta VALUES (?,?,?)", (job, h, encode(meta)))

    def put(kind, file, cfg, n, value):
        label = value["name"]
        db.execute(
            "INSERT INTO items VALUES (?,?,?,?,?,?,?)", (job, kind, file, cfg, label, n, encode(value))
        )

    from policy import constraints

    db.execute("INSERT INTO checks VALUES (?,?)", (job, encode(constraints(t))))
    from evidence import profile

    st, folder, _ = state(job)
    trials = [
        load(st, folder, f"part-{n}.json")
        for n in range(1, meta["step"])
        if f"part-{n}.json" in st["record_hashes"]
    ]
    for r in t["records"]:
        ensure(not r["requested"], "拒绝局部特征记录")

        card = profile(r, meta, trials)
        methods = card["methods"]
        db.execute(
            "INSERT INTO locator VALUES (?,?,?,?,?,?,?,?,?,?)",
            (
                identifier(job, r["file"], r["config"]),
                job,
                r["file"],
                r["config"],
                not card["concerns"],
                len(methods),
                any(m["annulus_candidate"] for m in methods),
                any(m["proof"] for m in methods),
                None if r["owner"] else r["sha256"],
                (r["file"] + " " + meta["root"] + " " + meta["source"]).casefold(),
            ),
        )
        db.execute("INSERT INTO profiles VALUES (?,?,?,?)", (job, r["file"], r["config"], encode(card)))
        file, cfg = r["file"], r["config"]
        ensure(inputs.get(r["owner"] or file) == r["sha256"], file + " 来源不一致")
        details = document(r)
        # Multiple virtual documents with the same file and config are rejected by this key.
        db.execute("INSERT INTO doc VALUES (?,?,?,?)", (job, file, cfg, encode(details)))
        for kind in ("features", "sketches", "dimensions"):
            for n, row in enumerate(r[kind]):
                put(kind, file, cfg, n, dict(row, config=cfg))
    for kind in ("instances", "mates"):
        for n, row in enumerate(t["context"][kind]):
            file, cfg = row["file"], row["config"]
            put(kind, file, cfg, n, row)
            if kind == "mates":
                db.execute(
                    "INSERT INTO mate_index VALUES (?,?,?,?,?,?)",
                    (job, n, file, cfg, row["name"], (row.get("kind") or "").casefold()),
                )
                for pos, e in enumerate(row.get("entities") or []):
                    db.execute(
                        "INSERT INTO endpoints VALUES (?,?,?,?,?)",
                        (
                            job,
                            n,
                            pos,
                            (e.get("component") or "").casefold(),
                            (e.get("file") or "").casefold(),
                        ),
                    )
                for target in {
                    (e["file"], e["config"])
                    for e in row.get("entities") or []
                    if e.get("file") and e.get("config")
                }:
                    db.execute("INSERT INTO ends VALUES (?,?,?,?,?)", (job, *target, n, encode(row)))
                # A component name is relative to this particular assembly and configuration.
                for c in {e.get("component") for e in row.get("entities") or []} - {None, ""}:
                    db.execute("INSERT INTO uses VALUES (?,?,?,?,?,?)", (job, file, cfg, c, row["name"], n))
    ensure(h == state(job)[2], "采集状态已改变")
    return meta


def build(path, jobs):
    start = time.perf_counter()
    path = path.resolve()
    ensure(len(jobs) > 0 and len(jobs) == len(set(jobs)), "任务为空或重复")
    ensure(path.suffix == ".sqlite" and path.parent.is_dir(), "需指定新的 .sqlite 文件")
    ensure(not path.exists(), "需新文件名，拒绝覆盖")
    with tempfile.TemporaryDirectory(dir=path.parent, prefix="read-cache-") as folder:
        fresh = Path(folder) / "fresh.sqlite"
        result = populate(fresh, jobs)
        # Publish only a complete index and never replace an existing snapshot.
        os.link(fresh, path)
    return dict(
        **result, bytes=path.stat().st_size, build_ms=round((time.perf_counter() - start) * 1000, 3)
    )


def populate(path, jobs):
    db = sqlite3.connect(path)
    try:
        with db:
            db.executescript(DDL)
            data = [materialize(db, j) for j in jobs]
            db.execute(f"PRAGMA user_version={SCHEMA}")
        ensure(db.execute("PRAGMA integrity_check").fetchall() == [("ok",)], "SQLite 检查失败")
        counts = dict(db.execute("SELECT topic,count(*) FROM items GROUP BY topic"))
        counts.update(
            doc=db.execute("SELECT count(*) FROM doc").fetchone()[0],
            uses=db.execute("SELECT count(*) FROM uses").fetchone()[0],
        )
    finally:
        db.close()
    return {"counts": counts, "samples": data}


def connect(path):
    db = sqlite3.connect(path.resolve(strict=True).as_uri() + "?mode=ro", uri=True)
    try:
        db.execute("PRAGMA query_only=ON")
        ensure(db.execute("PRAGMA user_version").fetchone() == (SCHEMA,), "版本不符或建库未完成")
        return db
    except Exception:
        db.close()
        raise


def lookup(db, job, topic, file, cfg, label, *, current=False):
    return _one(db, job, topic, file, cfg, label, {} if current else None)


def batch(db, keys, *, current=False):
    """Cache validation only within this call. Never reuse a prior call's freshness check."""
    ensure(isinstance(keys, list) and keys, "批查需非空数组")
    ensure(
        all(
            isinstance(k, (list, tuple)) and len(k) == 5 and all(isinstance(x, str) for x in k)
            for k in keys
        ),
        "每条为任务、类型、文件、配置、名称",
    )
    checked = {} if current else None
    results = [_one(db, *key, checked) for key in keys]
    return {"checked_jobs": sorted(checked or {}), "answers": results}


def _one(db, job, topic, file, cfg, label, checked):
    ensure(
        topic in KINDS and all(isinstance(x, str) and x.strip() for x in (job, file, cfg, label)),
        "需提供任务、类型、文件、配置和精确名称",
    )
    entry = db.execute("SELECT state_sha,details FROM meta WHERE job=?", (job,)).fetchone()
    ensure(entry, "未收录此任务")
    meta = json.loads(entry[1])
    doc = db.execute(
        "SELECT details FROM doc WHERE job=? AND file=? AND cfg=?", (job, file, cfg)
    ).fetchone()
    ensure(doc, "未覆盖文件或配置，不能推断不存在")
    sql, params = (
        (REVERSE, (job, file, cfg, label))
        if topic == "mate_users"
        else (EXACT, (job, topic, file, cfg, label))
    )
    rows = [json.loads(t[0]) for t in db.execute(sql, params)]
    if checked is not None:
        # Deliberately slower. Recheck on-disk inputs, work files and sealed records.
        if job not in checked:
            checked[job] = verified_trace(job, entry[0])
        t, ref, original, _ = checked[job]
        ensure(ref == entry[0], "任务状态不一致")
        matches = [r for r in t["records"] if (r["file"], r["config"]) == (file, cfg)]
        ensure(
            len(matches) == 1 and encode(document(matches[0])) == doc[0] and encode(original) == entry[1],
            "快照来源不一致",
        )
        if topic in ("instances", "mates", "mate_users"):
            source = t["context"]["mates" if topic == "mate_users" else topic]
            expected = [e for e in source if (e["file"], e["config"]) == (file, cfg)]
            if topic == "mate_users":
                expected = sorted(
                    [
                        e
                        for e in expected
                        if any(z.get("component") == label for z in e.get("entities") or [])
                    ],
                    key=lambda e: e["name"],
                )
            else:
                expected = [e for e in expected if e["name"] == label]
        else:
            expected = [dict(e, config=cfg) for e in matches[0][topic] if e["name"] == label]
        ensure(encode(rows) == encode(expected), "索引与原始记录不一致，拒绝给出当前值")
    return {
        "scope": "磁盘输入与工位已复核" if checked is not None else "历史快照，未核对当前文件",
        "source": meta,
        "file": file,
        "config": cfg,
        "topic": topic,
        "label": label,
        "document": json.loads(doc[0]),
        "total": len(rows),
        "rows": rows,
    }
