"""Optional native full-cylinder and display surface capture. Kept separate from the light occurrence index."""

from __future__ import annotations

from functools import lru_cache
import base64
import math
import zlib

import records6 as db
from records6 import ensure, sha, encode, snap
import spatial as geo
import clash6
import geometry6

EXE = db.HERE / "bin/swjob.exe"
CORE = EXE.with_name("SwJob.Core.dll")
LAYOUT = "f32le-triangles-m-local-gzip"


def location(job):
    return db.evidence_link(job, "shapes")


def pointer(v):
    p = location(v.meta["job"])
    if not p.exists():
        return ()
    r = db.unjson(p.read_bytes())
    key = db.check_id(r["job"])
    st, d, h = db.read_state(key)
    name = geometry6.artifact(st, "shape")
    combined = p == db.collection_path(v.meta["job"])
    ensure(
        r["trace_sha"] == v.seed
        and r["state_sha"] == h
        and (name == "shape-2.json" if combined else r["shape_sha"] == st["record_hashes"][name]),
        "曲面记录与当前快照不符",
    )
    return key, h, db.signature(p), db.signature(d / name)


def triangle_data(key, blob):
    import numpy as np

    z = zlib.decompressobj(16 + zlib.MAX_WBITS)
    raw = z.decompress(base64.b64decode(blob, validate=True), 128 * 1024 * 1024 + 1)
    ensure(
        len(raw) > 0
        and len(raw) <= 128 * 1024 * 1024
        and len(raw) % 36 == 0
        and z.eof
        and not z.unused_data
        and sha(raw) == key,
        "三角片数据长度或摘要错误",
    )
    data = np.frombuffer(raw, dtype="<f4").reshape(-1, 3)
    ensure(np.isfinite(data).all(), "三角片坐标异常")
    return data * 1000.0


def cylinder(row, node):
    p = node.row["pose"]
    a, b = row["start"], row["end"]
    d = row["d"]
    ensure(
        geo.finite(a, 3)
        and geo.finite(b, 3)
        and type(row["inner"]) is bool
        and type(d) in (float, int)
        and math.isfinite(d)
        and d > 0
        and math.dist(a, b) > 1.0e-5,
        "圆柱面坐标无效",
    )
    start, end = geo.transform(a, p), geo.transform(b, p)
    length = math.dist(start, end)
    center = [(x + y) * 0.5 for x, y in zip(start, end, strict=True)]
    axis = [(y - x) / length for x, y in zip(start, end, strict=True)]
    # Both complete circular rims must lie inside the verified envelope.
    for rim in (start, end):
        for k in range(3):
            radius = d / 2 * math.sqrt(max(0.0, 1.0 - axis[k] ** 2))
            if rim[k] - radius < node.box[k] - 0.002 or rim[k] + radius > node.box[k + 3] + 0.002:
                return None
    return dict(
        body=row["body"],
        face=row["face"],
        role="bore" if row["inner"] else "outer",
        diameter_mm=d,
        length_mm=length,
        center_mm=center,
        axis=axis,
        rims_mm=[start, end],
    )


class Shapes:
    def __init__(self, v, key, data):
        import numpy as np

        self.job = key
        self.seed = v.seed
        self.parts = {}
        self.triangles = {}
        self.cylinders = {}
        self.notes = {}
        self.render = {}
        total = faces = skipped = missing = unread = other = rejected = 0
        worst = 0.0
        names = set()
        for part in data["parts"]:
            path = part["name"]
            i = v.paths[path]
            node = v.nodes[i]
            ensure(
                i not in names and not node.assembly and node.resolved, "重复、未解析或类型错误的几何记录"
            )
            names.add(i)
            if part.get("error") or not node.box or node.gap or part["bodies"] != node.space["solids"]:
                self.notes[i] = ["shape_error" if part.get("error") else node.gap or "body_count"]
                continue
            self.parts[i] = part
            faces += part["faces"]
            other += part["other_cylinders"]
            missing += part["missing_mesh_faces"]
            unread += part["unread_faces"]
            note = []
            if part["unread_faces"]:
                note.append("unread_faces")
            rows = []
            seen = set()
            for r in part["cylinders"]:
                ensure(
                    0 <= r["body"] < part["bodies"]
                    and 1 <= r["face"] <= part["faces"]
                    and r["face"] not in seen,
                    "圆柱面序号无效",
                )
                seen.add(r["face"])
                c = cylinder(r, node)
                if c:
                    rows.append(c)
                else:
                    rejected += 1
                    if "cylinder_outside_body" not in note:
                        note.append("cylinder_outside_body")
            self.cylinders[i] = rows
            mesh = part.get("mesh")
            if not mesh or part["missing_mesh_faces"]:
                note.append("missing_mesh_faces")
            else:
                if mesh not in self.triangles:
                    self.triangles[mesh] = triangle_data(mesh, data["blobs"][mesh])
                pts = self.triangles[mesh]
                ensure(len(pts) == part["triangles"] * 3, "三角片数量不符")
                p = node.row["pose"]
                xyz = (pts @ np.array(p[:9], dtype=np.float64).reshape(3, 3)) + p[9:]
                b = np.r_[xyz.min(axis=0), xyz.max(axis=0)]
                delta = float(np.abs(b - node.box).max())
                worst = max(worst, delta)
                # Visual cross-check only, never a tolerance for a fit or a change in material.
                if delta > 0.25:
                    note.append("tessellation_extent")
                    skipped += 1
                else:
                    self.render[i] = mesh
                    total += part["triangles"]
            if note:
                self.notes[i] = note
        expected = {i for i in v.parts if v.nodes[i].resolved}
        ensure(names == expected, "形状记录未覆盖所有已解析零件")
        self.summary = dict(
            job=key,
            read_parts=len(self.parts),
            parts=len(v.parts),
            checked_faces=faces,
            unread_faces=unread,
            full_cylinders=sum(map(len, self.cylinders.values())),
            other_cylindrical_faces=other,
            invalid_cylinders=rejected,
            display_parts=len(self.render),
            display_meshes=len(set(self.render.values())),
            display_triangles=total,
            display_max_extent_delta_mm=worst,
            display_extent_rejected=skipped,
            display_missing_faces=missing,
            issues=len(self.notes),
        )


def validate(v, key, digest):
    src, folder, _ = db.pointer(v.meta["job"])
    inputs = snap.load(src, folder, "input.json")
    st, d, h = db.state(key)
    ensure(h == digest and st["runtime"]["sw"] == src["runtime"]["sw"], "原生版本或形状记录发生变化")
    db.sealed(st, EXE)
    req = snap.load(st, d, "request.json")
    step, name = geometry6.select(st, req, "shape", v.file, v.config)
    ensure(
        req["id"] == key
        and step == dict(op="shape", file=v.file, config=v.config)
        and snap.load(st, d, "input.json") == inputs == snap.load(st, d, "output.json"),
        "源文件或几何任务不一致",
    )
    r = snap.load(st, d, name)
    ensure(
        r["file"] == v.file
        and r["config"] == v.config
        and r["format"] == LAYOUT
        and r["cylinder_units"] == "mm-local"
        and r["saved"] is False
        and r["rebuilt"] is True
        and v.rebuilt,
        "重建、保存、配置或单位不符",
    )
    clash6.legacy().check_positions(
        {"context": {"instances": [v.nodes[i].row for i in v.instances]}}, r["components"]
    )
    shapes = Shapes(v, key, r)
    ensure(db.state(key)[2] == digest, "几何记录已变化")
    return shapes


@lru_cache(maxsize=2)
def cached(job, seed, record):
    v = db.opened(job)
    ensure(v.seed == seed, "装配变化")
    r = validate(v, record[0], record[1])
    ensure(pointer(v) == record, "读取期间几何发生变化")
    return r


def read(v):
    p = pointer(v)
    ensure(p, "该装配没有原生圆柱与网格记录，可先用 asm shapes JOB 查看采集计划")
    return cached(v.meta["job"], v.seed, p)


def issues(v, offset=0, limit=8):
    from atlas import page

    if not pointer(v):
        return v.result(measured=False, meaning="没有附加实体几何记录", **page([], offset, limit))
    data = read(v)
    rows = [
        dict(**v.nodes[i].short(), reasons=data.notes.get(i, ["unresolved_or_unavailable"]))
        for i in v.parts
        if i in data.notes or i not in data.parts
    ]
    return v.result(
        measured=True,
        shapes=data.summary,
        **page(rows, offset, limit),
        meaning="完整圆柱面和显示网格分别验收。被截断的圆柱面不用于配合推理。未复核的显示网格不会用于定位。",
    )


def status(v):
    p = pointer(v)
    return dict(registered=bool(p), job=p[0] if p else None)


def verify(v, inputs, reference):
    if not reference:
        ensure(not pointer(v), "形状记录已变化")
        return None
    key, h, _, _ = reference
    db.native_status(key, len(inputs), EXE)
    data = validate(v, key, h)
    ensure(pointer(v) == reference, "复核期间形状记录发生变化")
    return data.summary


def register(job, key):
    v = db.opened(job)
    _, _, meta, inputs = db.verified(job)
    ensure(v.seed == meta["trace_sha"], "采集记录发生变化")
    st, _, h = db.state(key)
    ensure("shape-2.json" not in st["record_hashes"], "请用原 asm collect 命令整体登记")
    db.native_status(key, len(inputs), EXE)
    data = validate(v, key, h)
    db.register_single(
        job, "shapes",
        dict(job=key, trace_sha=v.seed, state_sha=h,
             shape_sha=st["record_hashes"][geometry6.artifact(st, "shape")]),
    )
    ensure(pointer(v)[:2] == (key, h), "形状登记发生变化")
    return v.result(shapes=data.summary)


def run(job, execute=False):
    v = db.opened(job)
    ensure(v.rebuilt, "总装重建失败，禁止追加几何归因")
    _, _, meta, _ = db.verified(job)
    ensure(v.seed == meta["trace_sha"], "采集记录已变化")
    key = "shape6-" + sha(encode([job, v.seed, sha(CORE.read_bytes())]).encode())[:20]
    if pointer(v):
        return v.result(mode="registered", shapes=read(v).summary)
    if (snap.HOME / "jobs" / key).exists():
        return register(job, key) if execute else dict(mode="existing", id=key)
    task = db.Job(key, meta["source"]).step("shape", file=v.file, config=v.config)
    result = db.submit(task, db.HOME / "plans" / (key + ".json"), execute, exe=EXE)
    return register(job, key) if execute else result
