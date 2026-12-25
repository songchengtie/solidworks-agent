"""Local recipe directory. A hint for retrieval, never trusted to generate CAD."""

import math
from contextlib import closing
from pathlib import Path
import native as n
import mapping as m


def register(src, tag, probe):
    model = m.analyze(probe)
    entry = dict(
        version=n.VERSION,
        doc=src["id"],
        job=tag,
        file=src["file"],
        config=src["config"],
        sha256=src["sha256"],
        source_job=src["job"],
        drivers=[r["name"] for r in model["responses"]],
        box_mm=model["box_mm"],
        ring=model["ring"],
    )
    n.write_once(n.HOME / "recipes" / (tag + ".json"), n.encode(entry).encode())


def suggest(targets: dict[str, float] | None = None, text: str = "", limit: int = 6) -> dict:
    """List measured references without opening SW. If targets are provided, solve and rank by relative driver change."""
    n.ensure(1 <= limit <= 30, "limit 为 1 到 30")
    if targets is not None:
        n.ensure(
            targets
            and all(type(v) in (int, float) and v > 0 and math.isfinite(v) for v in targets.values()),
            "目标必须是有限正数",
        )
    rows = []
    skipped = []
    roots = {}
    if n.swai.DB.is_file():
        with closing(n.snap.connect(n.swai.DB)) as db:
            roots = n.engine.sources(db)
    for path in sorted((n.HOME / "recipes").glob("learn-*.json")):
        try:
            card = n.unjson(path.read_bytes())
            meta = roots.get(card["source_job"], {})
            title = " ".join(Path(meta.get("source", "")).parts[-2:])
            tokens = " ".join([card["source_job"], card["file"], meta.get("root", ""), title]).casefold()
            if not all(word in tokens for word in text.casefold().split()):
                continue
            state, folder, _ = n.snap.state(path.stem)
            probe = n.snap.load(state, folder, "part-1.json")
            analysis = m.analyze(probe)
            n.ensure(
                card["job"] == path.stem
                and card["version"] == n.VERSION
                and probe["source_sha256"] == card["sha256"]
                and card["file"] == probe["file"]
                and card["config"] == probe["initial"]["config"]
                and card["doc"] == n.snap.identifier(card["source_job"], card["file"], card["config"])
                and card["drivers"] == [r["name"] for r in analysis["responses"]]
                and card["box_mm"] == analysis["box_mm"]
                and card["ring"] == analysis["ring"],
                "来源或版本不符",
            )
            card["root"] = meta.get("root")
            if targets:
                try:
                    edits, after = m.solve(probe, targets)
                except m.AlreadyMatches:
                    card.update(edits=[], max_change=0, exact_reference=True, predicted_box=card["box_mm"])
                    rows.append(card)
                    continue
                except ValueError:
                    continue
                card.update(
                    edits=edits,
                    exact_reference=False,
                    max_change=round(max(abs(e["to"] / e["from"] - 1) for e in edits), 6),
                    predicted_box=[round(x, 6) for x in m.extents(after)],
                )
            rows.append(card)
        except (OSError, KeyError, TypeError, ValueError) as exc:
            skipped.append(dict(job=path.stem, error=str(exc)))
    rows.sort(key=lambda r: (r.get("max_change", 0), len(r.get("edits", [])), r["job"]))
    return dict(
        total=len(rows),
        rows=rows[:limit],
        skipped=skipped[:limit],
        scope="历史测量，尚未复核当前原件。按最大相对改变量、改动数排序，须核用途和接口。制作前重新求解。",
    )
