"""National contest references. No archive extraction or video indexing."""

import re
from collections import Counter
from hashlib import file_digest
from pathlib import Path

from snapshot import encode, ensure, sha


def digest(path):
    with path.open("rb") as f:
        return file_digest(f, "sha256").hexdigest()


def scan(root):
    root = Path(root).resolve(strict=True)
    folders = [p for p in root.rglob("1-18模型参考") if (p.parent / "1-19届成图大赛题目").is_dir()]
    ensure(len(folders) == 1, "请选择包含一组 1-18模型参考 和 1-19届成图大赛题目 的展开目录")
    models = folders[0]
    papers = models.parent / "1-19届成图大赛题目"
    data = []
    for category, folder in [("reference", models), ("paper", papers)]:
        for p in sorted(folder.rglob("*")):
            rel = p.relative_to(folder)
            if not p.is_file() or p.name.startswith("~$") or "省赛" in str(rel) or "选拔赛" in str(rel):
                continue
            match = re.fullmatch(r"第(\d+)届" + ("国赛" if category == "reference" else ""), rel.parts[0])
            if not match:
                continue
            ext = p.suffix.lower()
            if category == "reference":
                if ext not in (".sldasm", ".sldprt", ".slddrw", ".step", ".stp"):
                    continue
            elif (
                ext != ".pdf"
                or re.search("评分|答案|成果", str(rel))
                or not re.search("计算机|试题|建模", p.name)
            ):
                continue
            ensure(p.resolve().is_relative_to(root), "目录联接越界")
            item = {
                "path": str(p),
                "edition": int(match[1]),
                "kind": ext[1:],
                "sha256": digest(p),
                "size": p.stat().st_size,
                "id": sha(str(p).encode())[:12],
            }
            if ext == ".pdf":
                import pypdfium2 as pdf

                with pdf.PdfDocument(p) as doc:
                    pages = []
                    for page in doc:
                        tp = page.get_textpage()
                        text = "".join(tp.get_text_bounded().split())
                        tp.close()
                        page.close()
                        pages.append(text)
                    item["pages"] = pages
            data.append(item)
    ensure(len(data) == len({x["id"] for x in data}), "目录条目标识冲突")
    return data


def summary(data):
    pages = [p for x in data for p in x.get("pages", [])]
    return {
        "files": len(data),
        "distinct_contents": len({x["sha256"] for x in data}),
        "types": dict(Counter(x["kind"] for x in data)),
        "bytes": sum(x["size"] for x in data),
        "pages": len(pages),
        "sparse_pages": sum(len(p) < 30 for p in pages),
        "editions": sorted({x["edition"] for x in data}),
    }


def catalog(path, root):
    data = scan(root)
    with path.open("x", encoding="utf8") as dst:
        dst.write(encode(data))
    return summary(data)


def browse(data, edition=0, text="", kind="", limit=8, offset=0):
    rows = []
    for item in data:
        if edition and item["edition"] != edition or kind and item["kind"] != kind.lower():
            continue
        pages = item.get("pages", [])
        word = "".join(text.split()).casefold()
        hits = [i + 1 for i, p in enumerate(pages) if word and word in p.casefold()]
        if word and word not in Path(item["path"]).name.casefold() and not hits:
            continue
        row = {k: item[k] for k in ("id", "edition", "path", "kind")}
        if pages:
            row.update(
                pages=len(pages),
                text_hits=hits,
                sparse_pages=[i + 1 for i, p in enumerate(pages) if len(p) < 30],
            )
        rows.append(row)
    rows.sort(key=lambda r: (r["edition"], r["kind"] not in ("sldasm", "pdf"), r["path"]))
    return {
        "total": len(rows),
        "rows": rows[offset : offset + limit],
        "scope": "同届候选，未核题模对应。文字命中不含 OCR，少字页请看图。",
    }


def render(data, paper, page, width=1400):
    from io import BytesIO

    import pypdfium2 as pdf

    matches = [x for x in data if x["id"] == paper and x["kind"] == "pdf"]
    ensure(len(matches) == 1, "先用 catalog 查询试卷 id")
    item = matches[0]
    ensure(1 <= page <= len(item["pages"]) and 400 <= width <= 3000, "页码从 1 开始，宽度限 400 至 3000")
    raw = Path(item["path"]).read_bytes()
    ensure(sha(raw) == item["sha256"], "PDF 内容已改变，请重建目录")
    with pdf.PdfDocument(raw) as doc:
        sheet = doc[page - 1]
        scale = width / sheet.get_width()
        ensure(width * sheet.get_height() * scale <= 16000000, "页面过大")
        buf = BytesIO()
        bitmap = sheet.render(scale=scale)
        bitmap.to_pil().save(buf, format="PNG")
        bitmap.close()
        sheet.close()
        return buf.getvalue()
