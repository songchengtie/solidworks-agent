"""Export a local file for visual inspection. No HTTP fetches, no raw CAD, no attached scripts from the model."""

from base64 import b64encode
from collections import defaultdict
from io import BytesIO
from pathlib import Path

from atlas import ensure
from perception import compact
from render6 import draw
from sweep6 import index
import records6 as db
import shape6

ANGLES = ("iso", "reverse", "front", "top")


def png(image):
    data = BytesIO()
    image.save(data, format="PNG")
    return "data:image/png;base64," + b64encode(data.getvalue()).decode()


def content(v):
    ensure(v.rebuilt, "请先修复装配重建问题")
    shapes = shape6.read(v)
    views = []
    aligned = None
    for camera in ANGLES:
        record = {}
        draw(v, direction=camera, atlas=record)
        order = record["ids"]
        if aligned is None:
            aligned = order
        ensure(order == aligned, "切换相机时实例顺序发生变化")
        views.append(dict(angle=camera, image=png(record["image"]), mask=png(record["mask"])))
    missing = [k for k in v.parts if k not in shapes.render]
    nodes = aligned + missing
    ordinal = {i: k + 1 for k, i in enumerate(nodes)}
    entries = [None]
    for i in nodes:
        n = v.nodes[i]
        key = n.branch if v.nodes[n.branch].assembly else None
        doc = v.docs.get(n.doc, {})
        entry = dict(
            id=i,
            name=n.name,
            ref=n.doc[0],
            cfg=n.doc[1],
            group=v.nodes[key].name if key else "顶层散件",
            box=n.box,
            uses=len(v.by_file[n.doc[0]]),
            mates=sum(v.links[k].active for k in v.incident.get(i, ())),
            sketches=doc.get("sketches"),
            under=doc.get("undefined"),
            fixed=doc.get("fixed_relations"),
            original_hidden=n.space.get("hidden"),
            covered=i in shapes.render,
            cylinders=len(shapes.cylinders[i]) if i in shapes.cylinders else None,
            neighbours=[],
        )
        entries.append(entry)
    # Bound the offline file even if the spatial sweep is dense. CLI gives all the pages.
    edges = defaultdict(dict)

    def edge(i, j, **info):
        if i in ordinal and j in ordinal:
            edges[i].setdefault(j, {}).update(info)
            edges[j].setdefault(i, {}).update(info)

    for (i, j), value in v.detected.items():
        edge(i, j, volume=value["overlap_mm3"], hit=True)
    for item in v.uncertain:
        if item["scope"] == "cross" and tuple(item["ids"]) not in v.detected:
            edge(*item["ids"], unresolved=True)
    for (i, j), row in v.pairs.items():
        edge(i, j, local=row["status"], distance=row.get("distance_mm"))
    for i in v.parts:
        for j, links in v.graph.get(i, {}).items():
            if i < j:
                edge(i, j, mates=len(links))
    cap = 150000
    candidates = 0
    for i, j in index(v)[1]:
        candidates += 1
        if candidates <= cap:
            edge(i, j, coarse=True)

    def priority(t):
        i, x = t
        return (
            not (x.get("unresolved") or x.get("local") == "unknown"),
            not x.get("hit"),
            not x.get("mates"),
            not x.get("coarse"),
            not x.get("local"),
            v.nodes[i].name,
        )

    for i, items in edges.items():
        entries[ordinal[i]]["neighbours"] = [
            dict(to=ordinal[j], **r) for j, r in sorted(items.items(), key=priority)
        ]
    return dict(
        file=v.file,
        config=v.config,
        job=v.meta["job"],
        stamp=v.seed[:16],
        parts=entries,
        angles=views[:],
        summary=v.counts,
        scan=v.scan,
        candidates=candidates,
        clipped=candidates > cap,
        shown=len(aligned),
        version=db.VERSION,
        at=v.meta["at"],
    )


def export(v, out):
    p = Path(out)
    ensure(p.suffix.lower() == ".html" and not p.exists(), "输出需为新的 .html 文件")
    job = v.meta["job"]
    st, d, _ = db.pointer(job)
    source = Path(db.snap.load(st, d, "request.json")["source"])
    ensure(
        not p.resolve().is_relative_to(source.resolve())
        and not p.resolve().is_relative_to((db.snap.HOME / "jobs").resolve()),
        "请把页面写到原生参考和封存工位之外",
    )
    data = content(v)
    template = (db.HERE / "explorer6.html").read_text("utf8")
    payload = (
        db.encode(compact(data)).replace("<", r"\u003c").replace(">", r"\u003e").replace("&", r"\u0026")
    )
    ensure(template.count("__SW_SNAPSHOT__") == 1, "显示模板缺少数据入口")
    final = template.replace("__SW_SNAPSHOT__", payload).encode("utf8")
    with p.open("xb") as stream:
        stream.write(final)
    return v.result(
        file=str(p.resolve()),
        bytes=len(final),
        sha256=db.sha(final),
        views=list(ANGLES),
        positions=len(v.parts),
        displayed=data["shown"],
        private="含本机装配位置、零件名及部分测量数据，只供内部查看。",
    )
