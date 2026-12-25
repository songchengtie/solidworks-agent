"""Pure read interface over a sealed SwJob snapshot. No COM, writes or eval."""

import json
import math
import sqlite3
from contextlib import closing
from pathlib import Path

import snapshot as snap
from evidence import compact, dependencies, editable, mate_summary, ref
from snapshot import encode, ensure, identifier

VERSION = "0.4.0"
SCOPE = "历史快照，未核对当前文件。仅含已加载配置。"
LIMIT = "仅为建模证据。未证明改后装配随动、全行程、加工或交付合格。"


def window(limit, offset):
    ensure(
        type(limit) is int and 1 <= limit <= 30 and type(offset) is int and offset >= 0,
        "limit 取 1 到 30，offset 为非负整数",
    )


def rows(db, table, job, file, cfg, topic=None):
    if table == "items":
        cursor = db.execute(
            "SELECT body FROM items WHERE job=? AND topic=? AND file=? AND cfg=? ORDER BY ord",
            (job, topic, file, cfg),
        )
    else:
        cursor = db.execute(
            "SELECT body FROM ends WHERE job=? AND file=? AND cfg=? ORDER BY ord", (job, file, cfg)
        )
    return [json.loads(x[0]) for x in cursor]


def sources(db):
    return {j: json.loads(b) for j, b in db.execute("SELECT job,details FROM meta")}


def profiles(db, job=""):
    sql = "SELECT job,file,cfg,body FROM profiles"
    cursor = db.execute(sql + " WHERE job=?", (job,)) if job else db.execute(sql)
    for j, f, c, b in cursor:
        yield {"id": identifier(j, f, c), "job": j, "file": f, "config": c}, json.loads(b)


def resolve(db, key):
    row = db.execute(
        """SELECT l.job,l.file,l.cfg,p.body FROM locator l JOIN profiles p USING(job,file,cfg)
                    WHERE l.id=?""",
        (key,),
    ).fetchone()
    ensure(row and identifier(*row[:3]) == key, "未找到唯一文档。先用 find 获取本库 id")
    return {"id": key, "job": row[0], "file": row[1], "config": row[2]}, json.loads(row[3])


def candidates(db, job, text, clean, sketches, annulus, tested):
    sql = """SELECT l.id,l.job,l.file,l.cfg,p.body FROM locator l JOIN profiles p USING(job,file,cfg)
            WHERE l.clean>=? AND l.annulus>=? AND l.tested>=?"""
    args = [clean, annulus, tested]
    if job:
        sql += " AND l.job=?"
        args.append(job)
    if sketches is not None:
        sql += " AND l.sketches=?"
        args.append(sketches)
    if text:
        sql += " AND instr(l.words,?)"
        args.append(text.casefold())
    for k, j, f, c, b in db.execute(sql, args):
        yield {"id": k, "job": j, "file": f, "config": c}, json.loads(b)


def find(
    db,
    text="",
    job="",
    feature="",
    relation="",
    annulus=False,
    tested=False,
    clean=True,
    sketches=None,
    limit=6,
    offset=0,
):
    """Find a file or a sketch method. Feature and relation must hold on the same sketch when combined."""
    window(limit, offset)
    src = sources(db)
    ensure(not job or job in src, "任务未收录，先查 jobs")
    ensure(sketches is None or type(sketches) is int and sketches >= 0, "草图数应为非负整数")
    hits = []
    for key, p in candidates(db, job, text, clean, sketches, annulus, tested):
        m = src[key["job"]]
        if text.casefold() not in (key["file"] + " " + m["root"] + " " + m["source"]).casefold():
            continue
        if (clean and p["concerns"]) or sketches is not None and len(p["methods"]) != sketches:
            continue
        kind = next((k for k in p["features"] if k.casefold() == feature.casefold()), None)
        if feature and not kind:
            continue
        methods = [
            s
            for s in p["methods"]
            if (not kind or s["kind"] == kind)
            and (not relation or relation.upper() in s["relations"])
            and (not annulus or s["annulus_candidate"])
            and (not tested or s["proof"])
        ]
        if (relation or annulus or tested) and not methods:
            continue
        methods.sort(key=lambda s: (not s["proof"], s["status"] != 3, s["fixed"] != 0))
        first = methods[0] if methods else None
        proof = first and first["proof"]
        item = dict(
            **key,
            root=m["root"],
            sketches=len(p["methods"]),
            drivers=p["drivers"],
            concerns=p["concerns"],
            root_sketch_exceptions=m["totals"]["undefined"],
            available_configs=len(p["configs"]),
            match=first,
            matching_sketches=len(methods),
            evidence="bore_thickness_tested" if proof else "trace_only",
        )
        hits.append(
            (
                (not proof, bool(p["concerns"]), len(p["methods"]), key["job"], key["file"], key["config"]),
                item,
            )
        )
    hits.sort(key=lambda pair: pair[0])
    return {
        "total": len(hits),
        "rows": [x[1] for x in hits[offset : offset + limit]],
        "scope": SCOPE,
        "next": "inspect-doc ID 查该文档，检查其他配置请看 checks。无命中可加 --include-risk 诊断。环形筛选仅匹配约束结构，用途须另核。",
    }


def inspect_doc(db, id, feature="", dimension="", limit=8, offset=0):
    window(limit, offset)
    key, p = resolve(db, id)
    job, file, cfg = key["job"], key["file"], key["config"]
    meta = sources(db)[job]

    def data(topic):
        return rows(db, "items", job, file, cfg, topic)

    fs, ds, ss = data("features"), data("dimensions"), data("sketches")
    ensure(not (feature and dimension), "feature 和 dimension 二选一")
    start = None
    selected = None
    if dimension:
        matches = [d for d in ds if d["name"] == dimension]
        ensure(len(matches) == 1, "未找到唯一尺寸，先按文档列出尺寸")
        selected = matches[0]
        start = ref(selected.get("owner"))
        ensure(start, "未测得尺寸归属")
    if feature:
        matches = [f for f in fs if f["name"] == feature]
        ensure(len(matches) == 1, "未找到唯一特征，请用完整名称")
        start = ref(matches[0])
    if start:
        ensure(sum(ref(f) == start for f in fs) == 1, "特征引用无法唯一解析")
    downstream = dependencies(fs, start) if start else {}
    related = {start} if start else set()
    if start:
        for s in ss:
            owner = ref(s.get("owner"))
            if owner == start or ref(s) == start:
                related.update((owner, ref(s)))
        related.discard(None)
        ds = [d for d in ds if ref(d.get("owner")) in related]
    methods = [m for m, s in zip(p["methods"], ss, strict=True) if not start or ref(s) in related]
    mates = [mate_summary(m, (file, cfg), downstream) for m in rows(db, "ends", job, file, cfg)]
    mates.sort(key=lambda m: not m["via"])

    def page(items):
        return {"total": len(items), "rows": items[offset : offset + limit]}

    result = dict(
        **key,
        scope=SCOPE,
        limits=LIMIT,
        source={
            "original": meta.get("original"),
            "path": str(Path(meta["source"]) / (p["owner"] or file)),
            "sha256": p["sha256"],
            "root": meta["root"],
            "root_config": meta["root_config"],
            "trace": meta["trace"],
            "trace_sha": meta["trace_sha"],
            "at": meta["at"],
            "rebuilt": meta["rebuilt"],
            "root_totals": meta["totals"],
        },
        concerns=p["concerns"],
        configurations=p["configs"],
        features=p["features"],
        trials=page([v for v in p["trials"] if not dimension or v["change"]["name"] == dimension]),
        methods=page(methods),
        dimensions=page([compact(d) for d in ds]),
        downstream=page([{"name": k[2], "kind": k[1], "via": v[2]} for k, v in downstream.items() if v]),
        direct_mates=page(mates),
        via_feature=sum(bool(m["via"]) for m in mates),
        interpretation="direct_mates 是文件和配置的直接配合。via 仅表示端点特征在依赖路径中，不能推断实际位移。",
    )
    if selected:
        result["selected"] = dict(
            **compact(selected), owner=selected["owner"], driver_candidate=editable(selected)
        )
    return result


def current_doc(db, id, **params):
    key, _ = resolve(db, id)
    job = key["job"]
    state_sha = db.execute("SELECT state_sha FROM meta WHERE job=?", (job,)).fetchone()[0]
    ensure(snap.state(job)[2] == state_sha, "任务已变化，需重建索引")
    archived = inspect_doc(db, id, **params)
    with closing(sqlite3.connect(":memory:")) as fresh:
        fresh.executescript(snap.DDL)
        snap.materialize(fresh, job)
        live = inspect_doc(fresh, id, **params)
        ensure(encode(live) == encode(archived) and snap.state(job)[2] == state_sha, "索引与实测记录不一致")
    live["scope"] = "已核磁盘输入、工位、封存记录和本次返回字段，未重新打开 SW"
    return live


def trial_plan(db, id, dimension, value):
    """Compile one reversible change with a full assembly re-read. Never submit."""
    from swplan import Job, change

    ensure(type(value) in (int, float) and math.isfinite(value), "目标值必须为有限数")
    info = current_doc(db, id, dimension=dimension)
    d = info["selected"]
    key, p = resolve(db, id)
    ensure(not p["assembly"] and not p["concerns"], "仅支持无已知局部风险的外置零件，先核 concerns")
    ensure(
        d["driver_candidate"] and abs(value - d["value"]) > 1e-7, "需要可写、未链接、不同于原值的驱动参数"
    )
    source = info["source"]
    job = Job(
        "trial-" + snap.sha(encode([key, source["trace_sha"], dimension, value]).encode())[:18],
        Path(source["path"]).parent,
    )
    job.part(key["file"], key["config"], trials=[change(dimension, d["value"], value, d["unit"])])
    assembly = source["root"].lower().endswith(".sldasm")
    job.trace(
        source["root"], config=source["root_config"], all_loaded=assembly, mates=assembly, diagnostic=True
    )
    return {
        "scope": info["scope"],
        "manifest": job.data,
        "expected_source_sha256": source["sha256"],
        "execution": "未提交。仅单件试改并还原，随后读取原始根文档。改后联动另用 probe。",
    }


def jobs(db):
    return {
        "scope": SCOPE,
        "rows": [
            {
                "job": j,
                "root": m["root"],
                "config": m["root_config"],
                "rebuilt": m["rebuilt"],
                "documents": m["totals"]["selected"],
                "mates": m["totals"]["mates"],
                "issues": m["totals"]["issues"],
                "undefined": m["totals"]["undefined"],
            }
            for j, m in sources(db).items()
        ],
    }


def facets(db):
    from collections import Counter

    kinds, rels = Counter(), Counter()
    for _, p in profiles(db):
        kinds.update(p["features"])
        for s in p["methods"]:
            rels.update(s["relations"])
    return {
        "active_features": dict(kinds.most_common()),
        "relations": dict(rels.most_common()),
        "scope": SCOPE,
    }


def checks(db, job, current=False, limit=5, offset=0):
    window(limit, offset)
    row = db.execute(
        "SELECT checks.body,meta.state_sha FROM checks JOIN meta USING(job) WHERE job=?", (job,)
    ).fetchone()
    ensure(row, "任务未收录")
    result = json.loads(row[0])
    if current:
        from policy import constraints

        t, *_ = snap.verified_trace(job, row[1])
        ensure(encode(constraints(t)) == row[0], "约束索引与记录不一致")
    result.update(scope="已复核输入、工位和记录，未重新打开 SW" if current else SCOPE, job=job)
    for k, v in list(result.items()):
        if isinstance(v, list):
            result[k] = {"total": len(v), "rows": v[offset : offset + limit]}
    return result


def mates(db, job="", component="", other="", kind="", limit=6, offset=0):
    """Same mate, two different endpoints. Never join repeated instance names across assemblies."""
    window(limit, offset)
    ensure(not job or job in sources(db), "任务未收录")
    sql = " FROM mate_index m WHERE 1"
    args = []
    if job:
        sql += " AND m.job=?"
        args.append(job)
    if kind:
        sql += " AND m.kind=?"
        args.append(kind.casefold())
    if component or other:
        sql += " AND EXISTS (SELECT 1 FROM endpoints a WHERE a.job=m.job AND a.ord=m.ord AND (instr(a.instance,?) OR instr(a.part,?))"
        args.extend([component.casefold()] * 2)
        if other:
            sql += " AND EXISTS (SELECT 1 FROM endpoints b WHERE b.job=m.job AND b.ord=m.ord AND b.pos!=a.pos AND (instr(b.instance,?) OR instr(b.part,?)))"
            args.extend([other.casefold()] * 2)
        sql += ")"
    total = db.execute("SELECT count(*)" + sql, args).fetchone()[0]
    hits = []
    for j, f, c, n, i in db.execute(
        "SELECT m.job,m.file,m.cfg,m.label,m.ord"
        + sql
        + " ORDER BY m.job,m.file,m.cfg,m.label,m.ord LIMIT ? OFFSET ?",
        [*args, limit, offset],
    ):
        body = db.execute(
            "SELECT body FROM items WHERE job=? AND topic='mates' AND file=? AND cfg=? AND label=? AND ord=?",
            (j, f, c, n, i),
        ).fetchone()
        ensure(body, "配合索引不完整")
        m = json.loads(body[0])
        ends = m.get("entities") or []
        hits.append(
            {
                "job": j,
                "assembly": m["file"],
                "config": m["config"],
                "name": m["name"],
                "kind": m["kind"],
                "error": m.get("error"),
                "suppressed": m.get("suppressed"),
                "ends": [
                    {k: e.get(k) for k in ("component", "file", "config", "surface", "feature")}
                    for e in ends
                ],
            }
        )
    return {
        "scope": SCOPE,
        "total": total,
        "rows": hits,
        "limits": "仅返回直接配合。端点缺失或经中间件传递时可能无命中。",
    }
