"""Three orthogonal, true-scale-per-panel projections of measured solid bounding boxes."""

import io
import math
import os
from collections import Counter
from pathlib import Path

from atlas import ROOT, ensure
import spatial as geo

INK = "#122e43"
GRAY = "#516b78"
MUTED = "#D0DEE2"
TEAL = "#047871"
ORANGE = "#C14E24"
BLUE = "#3555AD"
PALETTE = ["#156897", "#C55532", "#0A8067", "#9153A6", "#B17D15", "#3C58B6", "#66904C"]


def draw(view, instance=ROOT, around_mm=40, highlight=""):
    from PIL import Image, ImageDraw, ImageFont

    ensure(
        type(around_mm) in (int, float) and math.isfinite(around_mm) and 0 <= around_mm <= 1e5,
        "邻域需在 0 至 100000 mm",
    )
    fonts = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts"
    buf = {}

    def font(size, bold=False):
        key = (size, bold)
        if key not in buf:
            for name in ["msyhbd.ttc", "msyh.ttc", "simhei.ttf"] if bold else ["msyh.ttc", "simhei.ttf"]:
                if (fonts / name).is_file():
                    buf[key] = ImageFont.truetype(str(fonts / name), size)
                    break
            else:
                raise ValueError("本机缺少微软雅黑或黑体，不能可靠绘制中文")
        return buf[key]

    def label(x, y, text, size=19, color=INK, bold=False, width=None, anchor="lt"):
        face = font(size, bold)
        if width and face.getlength(text) > width:
            cut = len(text)
            while cut > 3 and face.getlength(text[:cut] + "…") > width:
                cut -= 1
            text = text[:cut] + "…"
        pen.text((x, y), text, font=face, fill=color, anchor=anchor)

    def fill(x, y, w, h, background, stroke=None):
        pen.rounded_rectangle((x, y, x + w, y + h), radius=12, fill=background, outline=stroke, width=1)

    focus = view.get(instance)
    other = view.get(highlight) if highlight else None
    ensure(focus.box and (not other or other.box), "所选项没有实测范围")
    top = focus.id == ROOT
    target = view.subtree(focus.id)
    mark = view.subtree(other.id) if other else set()
    linked = set()
    if not top:
        linked = {j for i in target for j in view.graph.get(i, ())} - target

    bounds = geo.merge([focus.box, other.box]) if other else focus.box
    pad = 0 if top else around_mm
    window = [x + (-pad if k < 3 else pad) for k, x in enumerate(bounds)]
    visible = [n for k in view.parts if (n := view.nodes[k]).box and geo.gap(window, n.box) < geo.TOL]
    ensure(visible, "这个区域没有可展示的实测零件")
    modules = Counter(n.branch for n in visible if n.id not in mark and view.nodes[n.branch].assembly)
    palette = {
        k: c for c, (k, _) in zip(PALETTE, modules.most_common(6 if other else len(PALETTE)), strict=False)
    }

    def style(n):
        if n.id in mark:
            return 4, ORANGE
        if top:
            return (1, palette[n.branch]) if n.branch in palette else (0, "#8295A0")
        if n.id in target:
            return 3, TEAL
        if n.id in linked:
            return 2, BLUE
        return 0, "#8196A2"

    visible.sort(key=lambda n: (style(n)[0], -math.prod(geo.span(n.box))))
    img = Image.new("RGB", (1740, 1260), "#EEF3F5")
    pen = ImageDraw.Draw(img)
    label(42, 30, "装配空间范围", 37, INK, True)
    label(298, 40, view.file + "   /   " + view.config, 24, GRAY, False, 1040)
    label(1697, 40, view.meta["job"] + "   ·   mm", 22, TEAL, True, 335, "rt")
    text = "总装视图" if top else focus.name
    label(44, 92, text, 22, INK, True, 1350)
    label(1697, 92, view.seed[:12], 18, GRAY, False, 300, "rt")

    def panel(left, upper, a, b, title):
        fill(left, upper, 817, 487, "white", MUTED)
        label(left + 22, upper + 18, title, 23, INK, True)
        sa = window[a + 3] - window[a]
        sb = window[b + 3] - window[b]
        scale = min(682 / max(sa, 1e-6), 351 / max(sb, 1e-6))
        xa = left + 421 - sa * scale / 2
        yb = upper + 251 + sb * scale / 2
        x = lambda val: xa + (val - window[a]) * scale
        y = lambda val: yb - (val - window[b]) * scale
        step = 10 ** math.floor(math.log10(max(sa, sb, 1e-6) / 5))
        while max(sa, sb) / step > 10:
            step *= 2
        label(left + 793, upper + 23, f"网格 {step:g} mm", 17, GRAY, False, None, "rt")
        for axis, func in ((a, x), (b, y)):
            for idx in range(math.ceil(window[axis] / step), math.floor(window[axis + 3] / step) + 1):
                pos = func(idx * step)
                p = (
                    (pos, y(window[b]), pos, y(window[b + 3]))
                    if axis == a
                    else (x(window[a]), pos, x(window[a + 3]), pos)
                )
                pen.line(p, fill=("#D4DFE4" if idx == 0 else "#E9EFF1"), width=2 if idx == 0 else 1)
        layer = ImageDraw.Draw(img, "RGBA")
        for n in visible:
            z, c = style(n)
            bl = n.box
            box = (
                x(max(bl[a], window[a])),
                y(min(bl[b + 3], window[b + 3])),
                x(min(bl[a + 3], window[a + 3])),
                y(max(bl[b], window[b])),
            )
            if box[2] < box[0] or box[3] < box[1]:
                continue
            alpha = ["09", "12", "1E", "40", "40"][z]
            layer.rectangle(
                box, fill=c + alpha, outline=c + ["75", "B0", "DF", "FF", "FF"][z], width=[1, 1, 2, 3, 3][z]
            )
        for node, color in ((None if top else focus, TEAL), (other, ORANGE)):
            if not node:
                continue
            pt = geo.center(node.box)
            px, py = x(pt[a]), y(pt[b])
            pen.ellipse((px - 6, py - 6, px + 6, py + 6), fill=color, outline="white", width=2)
        label(left + 24, upper + 452, f"{'XYZ'[a]} →   {window[a]:.2f} 至 {window[a + 3]:.2f}", 17, GRAY)
        label(
            left + 793,
            upper + 452,
            f"{'XYZ'[b]} ↑   {window[b]:.2f} 至 {window[b + 3]:.2f}",
            17,
            GRAY,
            False,
            None,
            "rt",
        )

    panel(42, 144, 0, 1, "XY")
    panel(879, 144, 2, 1, "ZY")
    panel(42, 651, 0, 2, "XZ")

    fill(879, 651, 817, 487, "white", MUTED)
    label(904, 676, "视图内的零件" if top else "选中位置与邻件", 24, INK, True)
    label(1670, 681, f"{len(visible):,} 个安装位置", 20, GRAY, True, None, "rt")
    dim = "  ×  ".join(f"{v:.2f}" for v in geo.span(focus.box))
    label(905, 729, "包围范围   X / Y / Z", 19, GRAY)
    label(1670, 729, dim + "  mm", 20, TEAL, True, None, "rt")
    if top:
        items = [(c, view.nodes[k].name, modules[k]) for k, c in palette.items()]
        items.append(("#8295A0", "其他模块和顶层零件", sum(style(n)[0] == 0 for n in visible)))
    else:
        categories = Counter(style(n)[0] for n in visible)
        items = [
            (TEAL, "选中的零件或子树", categories[3]),
            (BLUE, "有直接有效配合", categories[2]),
            ("#8196A2", "其他空间候选", categories[0]),
        ]
    if other:
        items = items + [(ORANGE, "另标   " + other.name, len([n for n in visible if n.id in mark]))]
    for k, (c, title, count) in enumerate(items[:8]):
        y = 788 + 41 * k
        pen.rounded_rectangle((906, y, 924, y + 17), radius=3, fill=c)
        label(942, y, title, 18, INK, False, 640)
        label(1670, y, f"{count:,}", 18, GRAY, True, None, "rt")
    if not top:
        label(905, 984, "当前实例", 18, GRAY)
        label(905, 1020, focus.id, 22, INK, True)
        label(
            905, 1068, "中心   " + ",   ".join(f"{v:.3f}" for v in geo.center(focus.box)) + "  mm", 19, GRAY
        )
    missing = view.root.leaves - view.root.measured
    label(
        42,
        1171,
        f"已测 {view.root.measured:,} / {view.root.leaves:,} 个零件位置    ·    未核实 {missing:,} 个不绘制    ·    总装重建"
        + ("成功" if view.rebuilt else "失败，仅用于定位"),
        19,
        INK,
        True,
    )
    label(
        42,
        1210,
        "各投影按窗口等比缩放。矩形仅表示实体包围盒，可能包含空腔。请用实测距离与求交结果判断接触和干涉。",
        18,
        GRAY,
    )
    result = io.BytesIO()
    img.save(result, format="PNG")
    return result.getvalue()
