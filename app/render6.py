"""Off-screen CAD preview from measured native face tessellations. No OpenGL or network access."""

from __future__ import annotations

from collections import Counter
from functools import lru_cache
from io import BytesIO
from itertools import product
import math
import os
from pathlib import Path
import numpy as np

from atlas import ROOT, ensure, page
import shape6
import spatial as geo

CAMERAS = {
    "iso": (1.05, 0.76, 1.45),
    "reverse": (-1.05, 0.76, -1.45),
    "front": (0, 0, 1),
    "back": (0, 0, -1),
    "right": (1, 0, 0),
    "left": (-1, 0, 0),
    "top": (0, 1, 0),
    "bottom": (0, -1, 0),
}
NAMES = ("斜视图", "反向斜视", "向 −Z 看", "向 +Z 看", "向 −X 看", "向 +X 看", "向 −Y 看", "向 +Y 看")
COLORS = ("#477799", "#148879", "#5375C5", "#A86C37", "#80698D", "#D37942", "#598980")
FOCUS = "#058B83"
OTHER = "#E27539"
STEEL = "#9CB0BC"
INK = "#133248"


def basis(direction):
    ensure(direction in CAMERAS, "direction 选 " + ", ".join(CAMERAS))
    sight = np.array(CAMERAS[direction], dtype=np.float64)
    sight /= np.linalg.norm(sight)
    up = (
        np.array([0.0, 1.0, 0.0])
        if abs(sight[1]) < 0.99
        else np.array([0.0, 0.0, -1.0 if sight[1] > 0 else 1.0])
    )
    right = np.cross(up, sight)
    right /= np.linalg.norm(right)
    return np.stack((right, np.cross(right, sight), sight), axis=1)


def raster(pts, key, depth, ids, normals):
    # Screen axes right, down, towards viewer. Two-sided for mirrored components.
    height, width = depth.shape
    for k in range(0, len(pts), 3):
        a = pts[k]
        b = pts[k + 1]
        c = pts[k + 2]
        abx = b[0] - a[0]
        aby = b[1] - a[1]
        abz = b[2] - a[2]
        acx = c[0] - a[0]
        acy = c[1] - a[1]
        acz = c[2] - a[2]
        nz = abx * acy - aby * acx
        if abs(nz) < 1.0e-9:
            continue
        x0 = max(0, math.ceil(min(a[0], b[0], c[0])))
        x1 = min(width - 1, math.floor(max(a[0], b[0], c[0])))
        y0 = max(0, math.ceil(min(a[1], b[1], c[1])))
        y1 = min(height - 1, math.floor(max(a[1], b[1], c[1])))
        if x0 > x1 or y0 > y1:
            continue
        nx = aby * acz - abz * acy
        ny = abz * acx - abx * acz
        scale = 1.0 / math.sqrt(nx * nx + ny * ny + nz * nz)
        if nz < 0.0:
            scale = -scale
        ix = acy / nz
        iy = -acx / nz
        jx = -aby / nz
        jy = abx / nz
        for y in range(y0, y1 + 1):
            u = (x0 - a[0]) * ix + (y - a[1]) * iy
            v = (x0 - a[0]) * jx + (y - a[1]) * jy
            for x in range(x0, x1 + 1):
                if u >= -1.0e-8 and v >= -1.0e-8 and u + v <= 1.00000001:
                    z = a[2] + abz * u + acz * v
                    if z > depth[y, x]:
                        depth[y, x] = z
                        ids[y, x] = key
                        normals[y, x, 0] = nx * scale
                        normals[y, x, 1] = ny * scale
                        normals[y, x, 2] = nz * scale
                u += ix
                v += jx


def shade(depth, ids, normals, colors, out):
    h, w = ids.shape
    for y in range(h):
        for x in range(w):
            k = ids[y, x]
            if k == 0:
                continue
            a = normals[y, x]
            sun = max(0.0, -0.43 * a[0] - 0.66 * a[1] + 0.61 * a[2])
            gloss = max(0.0, -0.20 * a[0] - 0.35 * a[1] + 0.915 * a[2]) ** 20
            edge = 0.0
            occlusion = 0.0
            for dx, dy in ((1, 0), (0, 1), (-1, 0), (0, -1)):
                t = x + dx
                q = y + dy
                if t < 0 or q < 0 or t >= w or q >= h:
                    continue
                b = normals[q, t]
                if k != ids[q, t]:
                    edge = max(edge, 0.46)
                elif a[0] * b[0] + a[1] * b[1] + a[2] * b[2] < 0.805:
                    edge = max(edge, 0.34)
                elif abs(depth[q, t] - depth[y, x]) > 7.0:
                    edge = max(edge, 0.31)
                for gap in (3, 9, 21):
                    t = x + dx * gap
                    q = y + dy * gap
                    if 0 <= t < w and 0 <= q < h and ids[q, t] != 0:
                        d = depth[q, t] - depth[y, x]
                        if d > gap * 1.4:
                            occlusion += 0.022
            light = (0.57 + 0.5 * sun + 0.055 * a[2]) * (1.0 - edge) * (1.0 - occlusion)
            for ch in range(3):
                out[y, x, ch] = min(255.0, colors[k, ch] * light + (1.0 - edge) * (5.0 + 36.0 * gloss))


@lru_cache(maxsize=1)
def kernel():
    from numba import njit

    return njit(raster), njit(shade)


def viewport(v, data, instance, highlight, direction, mode, around_mm):
    ensure(mode in ("isolated", "context", "xray"), "mode 取 isolated、context 或 xray")
    ensure(
        type(around_mm) in (float, int) and math.isfinite(around_mm) and 0 <= around_mm <= 1.0e5,
        "邻域需在 0 至 100000 mm",
    )
    focus = v.get(instance)
    second = v.get(highlight) if highlight else None
    primary = v.subtree(focus.id)
    secondary = v.subtree(second.id) if second else set()
    selected = primary | secondary
    top = focus.id == ROOT
    ensure(mode != "xray" or not top or second, "总装透视需指定 highlight 或局部 instance")
    ensure(focus.box and (not second or second.box), "所选项没有实测边界")
    ensure(
        primary.intersection(data.render) and (not second or secondary.intersection(data.render)),
        "所选对象没有可用显示网格",
    )
    box = geo.merge([focus.box, second.box]) if second else focus.box
    r = basis(direction)
    center = np.array(geo.center(box))
    corners = np.array(list(product(*zip(box[:3], box[3:], strict=True))))
    ranges = np.ptp((corners - center) @ r, axis=0)
    pad = around_mm if mode in ("context", "xray") and not top else 0
    nodes = [
        v.nodes[i]
        for i in v.parts
        if i in data.render
        and (i in selected or mode in ("context", "xray") and geo.gap(v.nodes[i].box, box) <= pad + geo.TOL)
    ]
    branches = Counter(
        node.branch for node in nodes if v.nodes[node.branch].assembly and node.id not in secondary
    )
    palette = {k: c for c, (k, _) in zip(COLORS, branches.most_common(6 if second else 7), strict=False)}

    def color(node):
        if node.id in secondary:
            return OTHER
        if top:
            return palette.get(node.branch, STEEL)
        return FOCUS if node.id in primary else STEEL

    legends = []
    if not top:
        legends = [(FOCUS, focus.name)]
    else:
        legends = [(c, v.nodes[k].name) for k, c in palette.items()]
    if second:
        legends.append((OTHER, second.name))
    if any(color(n) == STEEL for n in nodes):
        legends.append((STEEL, "其余零件" if top else "周边零件"))
    return nodes, color, legends, center, r, ranges, pad


W, H = 1272, 994
LEFT, TOP = 22, 100
AA = 2
CANVAS = (1720, 1180)


def project_scale(ranges, pad):
    return 0.947 * min(W * AA / max(ranges[0] + pad * 2, 0.01), H * AA / max(ranges[1] + pad * 2, 0.01))


def ray_depth(xyz):
    # Intersect a camera-space ray through XY = (0,0), independently of the rasterizer.
    p = xyz.reshape(-1, 3, 3)
    a = p[:, 0]
    e = p[:, 1] - a
    f = p[:, 2] - a
    cross = e[:, 0] * f[:, 1] - e[:, 1] * f[:, 0]
    ok = np.abs(cross) > 1.0e-12
    with np.errstate(divide="ignore", invalid="ignore"):
        u = (a[:, 1] * f[:, 0] - a[:, 0] * f[:, 1]) / cross
        w = (e[:, 1] * a[:, 0] - e[:, 0] * a[:, 1]) / cross
        take = ok & (u >= -1.0e-8) & (w >= -1.0e-8) & (u + w <= 1.00000001)
    if not np.any(take):
        return None
    return float((a[take, 2] + u[take] * e[take, 2] + w[take] * f[take, 2]).max())


def pick(
    v,
    x,
    y,
    instance=ROOT,
    highlight="",
    direction="iso",
    mode="isolated",
    around_mm=20.0,
    offset=0,
    limit=6,
):
    page([], offset, limit)
    ensure(
        type(x) is int and type(y) is int and LEFT <= x < LEFT + W and TOP <= y < TOP + H,
        "请在原始 1720×1180 PNG 的绘图区点选，x 为 22 至 1293，y 为 100 至 1093",
    )
    data = shape6.read(v)
    nodes, _, _, center, rot, ranges, pad = viewport(
        v, data, instance, highlight, direction, mode, around_mm
    )
    scale = project_scale(ranges, pad)
    loc = np.array(
        [((x - LEFT) * AA + 0.5 - W * AA / 2) / scale, ((y - TOP) * AA + 0.5 - H * AA / 2) / scale, 0.0]
    )
    line_origin = center + loc @ rot.T
    hits = []
    for n in nodes:
        b = n.box
        half = (np.array(b[3:]) - b[:3]) * 0.5 + 0.25
        dist = (np.array(geo.center(b)) - line_origin) @ rot[:, :2]
        if (np.abs(dist) > half @ np.abs(rot[:, :2]) + 1.0e-6).any():
            continue
        pose = n.row["pose"]
        xyz = (
            data.triangles[data.render[n.id]] @ (np.array(pose[:9]).reshape(3, 3) @ rot)
            + (pose[9:] - line_origin) @ rot
        )
        z = ray_depth(xyz)
        if z is not None:
            hits.append((z, n))
    hits.sort(key=lambda t: (-t[0], t[1].name))
    marked = marked_ids(v, instance, highlight)
    rows = [
        dict(
            **n.short(),
            selected=n.id in marked,
            depth_from_first_mm=hits[0][0] - z,
            display_point_mm=(line_origin + rot[:, 2] * z).tolist(),
            config=n.doc[1],
        )
        for z, n in hits
    ]
    ambiguous = len(hits) > 1 and hits[0][0] - hits[1][0] < 0.01
    return v.result(
        shape_job=data.job,
        pixel=[x, y],
        canvas=list(CANVAS),
        view_direction=direction,
        mode=mode,
        display_parts=len(nodes),
        missing_in_assembly=len(v.parts) - len(data.render),
        near_tie=ambiguous,
        **page(rows, offset, limit),
        meaning="与 render 使用相同视图参数。取像素中心射线命中的各安装位置，按第一层至后方排序，每个位置只列最近表面。xray 仍按实际遮挡顺序，selected 标出选中项。仅供定位，深度差不能作间隙。图例和坐标轴不参与点选。",
    )


def marked_ids(v, instance, highlight):
    node = v.get(instance)
    marked = v.subtree(node.id) if node.id != ROOT else set()
    return marked | v.subtree(v.get(highlight).id) if highlight else marked


def draw(v, instance=ROOT, highlight="", direction="iso", mode="isolated", around_mm=20.0, atlas=None):
    from PIL import Image, ImageColor, ImageDraw, ImageFont

    data = shape6.read(v)
    nodes, color, legends, center, rot, ranges, pad = viewport(
        v, data, instance, highlight, direction, mode, around_mm
    )
    width, height = W, H
    factor = AA
    h, w = height * factor, width * factor
    scale = project_scale(ranges, pad)
    buffer = np.empty((h, w, 3), np.uint8)
    buffer[:] = [247, 250, 251]
    depth = np.full((h, w), -np.inf, dtype=np.float32)
    ids = np.zeros((h, w), np.int32)
    normals = np.empty((h, w, 3), np.float32)
    palette = np.zeros((len(nodes) + 1, 3), np.uint8)
    origin = np.array([w / 2.0, h / 2.0, 0.0])
    rasterize, paint = kernel()
    tri_count = 0
    marked = marked_ids(v, instance, highlight)
    # Preserve the physical depth buffer. In xray mode the hidden selection is then overlaid separately.
    hidden = []
    if atlas is not None:
        # The colour sample uses 2x antialiasing. A *separate* center sample matches the pick ray.
        center_z = np.full((H, W), -np.inf, dtype=np.float64)
        owner = np.zeros((H, W), np.int32)
        scratch = np.empty((H, W, 3), np.float32)
    for key, n in enumerate(nodes, 1):
        p = n.row["pose"]
        xyz = data.triangles[data.render[n.id]]
        tri_count += len(xyz) // 3
        matrix = np.array(p[:9]).reshape(3, 3) @ rot * scale
        current = (p[9:] - center) @ rot * scale + origin
        points = xyz @ matrix + current
        palette[key] = ImageColor.getrgb(color(n))
        rasterize(points, key, depth, ids, normals)
        if atlas is not None:
            centers = points.copy()
            centers[:, :2] = (centers[:, :2] - 0.5) / AA
            rasterize(centers, key, center_z, owner, scratch)
        if mode == "xray" and n.id in marked:
            hidden.append((key, n))
    paint(depth, ids, normals, palette, buffer)
    if hidden:
        base = buffer.copy()
        front = depth.copy()
        depth.fill(-np.inf)
        ids.fill(0)
        for key, n in hidden:
            p = n.row["pose"]
            pts = (
                data.triangles[data.render[n.id]] @ (np.array(p[:9]).reshape(3, 3) @ rot * scale)
                + (p[9:] - center) @ rot * scale
                + origin
            )
            rasterize(pts, key, depth, ids, normals)
        paint(depth, ids, normals, palette, buffer)
        behind = (ids != 0) & (front > depth + 0.001)
        background = ids == 0
        buffer[background] = (base[background].astype(np.uint16) * 6 + 250 * 4) // 10
        buffer[behind] = (buffer[behind].astype(np.uint16) * 8 + base[behind].astype(np.uint16) * 2) // 10
    scene = Image.fromarray(buffer).resize((width, height), Image.Resampling.LANCZOS)
    if atlas is not None:
        ensure(
            instance == ROOT and not highlight and mode == "isolated" and AA == 2,
            "离线索引只接受默认总装视图",
        )
        ensure(len(nodes) < 2**22, "超出像素索引容量")
        # Mark pixels where the four subpixels do not all show the same surface owner.
        a, b, c, d = (ids[j::2, i::2] for j in range(2) for i in range(2))
        border = (a != b) | (a != c) | (a != d) | (owner != a)
        mask = np.stack(
            [owner & 255, (owner >> 8) & 255, ((owner >> 16) & 63) | (border.astype(np.int32) << 6)], axis=2
        ).astype(np.uint8)
        atlas.update(image=scene, mask=Image.fromarray(mask), ids=[n.id for n in nodes])
        return None
    canvas = Image.new("RGB", CANVAS, "white")
    canvas.paste(scene, (LEFT, TOP))
    pen = ImageDraw.Draw(canvas)
    fonts = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts"

    @lru_cache(maxsize=20)
    def font(size, bold):
        for file in ["msyhbd.ttc", "msyh.ttc", "simhei.ttf"] if bold else ["msyh.ttc", "simhei.ttf"]:
            if (fonts / file).is_file():
                return ImageFont.truetype(str(fonts / file), size)
        raise ValueError("缺少中文字体")

    def label(x, y, text, size=18, c=INK, b=False, span=0, lines=1):
        face = font(size, b)
        for li in range(lines):
            if not text:
                break
            line = text
            if span and face.getlength(line) > span:
                ell = "…" if li == lines - 1 else ""
                while len(line) > 1 and face.getlength(line + ell) > span:
                    line = line[:-1]
                text = text[len(line) :]
                line += ell
            else:
                text = ""
            pen.text((x, y + li * (size + 5)), line, font=face, fill=c, anchor="lt")

    muted = "#546C7D"
    label(30, 30, "装配实体视图", 32, INK, True)
    label(276, 37, v.file + "    /    " + v.config, 22, muted, False, 1060)
    label(1340, 37, v.meta["job"] + "   ·   " + v.seed[:12], 18, FOCUS, True, 360)
    label(1323, 117, "总装" if instance == ROOT else "局部", 29, INK, True)
    extra = "  ·  透视标注，遮挡已淡化" if hidden else "  ·  附邻件" if pad else ""
    label(1323, 176, NAMES[list(CAMERAS).index(direction)] + extra, 19, muted)
    label(1323, 231, f"{len(nodes):,} 处放置   ·   {tri_count:,} 个三角片", 17, INK, True, 362)
    pen.line([1323, 270, 1685, 270], fill="#D6E1E8")
    for k, (c, title) in enumerate(legends):
        y = 300 + k * 81
        pen.rounded_rectangle([1324, y + 1, 1342, y + 19], radius=4, fill=c)
        label(1357, y, title, 17, INK, False, 330, 2 if len(legends) > 3 else 3)
    length = 10 ** math.floor(math.log10(160 * factor / scale))
    for m in (5, 2, 1):
        if m * length * scale / factor <= 200:
            length *= m
            break
    x = 1324
    y = 1013
    tip = x + length * scale / factor
    pen.line((x, y, tip, y), fill=INK, width=3)
    for i in (x, tip):
        pen.line((i, y - 6, i, y + 6), fill=INK, width=2)
    label(1324, 1036, f"{length:g} mm  ·  正交投影", 17, muted)
    for j, c in enumerate(("#BC5441", "#228271", "#3D62B5")):
        dx, dy = rot[j, :2]
        x, y = 116, 1006
        if math.hypot(dx, dy) > 0.01:
            pen.line((x, y, x + 55 * dx, y + 55 * dy), fill=c, width=4)
            label(x + 74 * dx - 6, y + 74 * dy - 7, "XYZ"[j], 15, c, True)
    missing = len(v.parts) - len(data.render)
    label(
        30,
        1126,
        f"整装可用网格 {len(data.render):,} / {len(v.parts):,} 处零件，缺测 {missing:,} 处。颜色按选中项或模块分组。尺寸、孔轴和交叠须另查实体数据。",
        19,
        muted,
        False,
        1660,
    )
    out = BytesIO()
    canvas.save(out, format="PNG")
    return out.getvalue()
