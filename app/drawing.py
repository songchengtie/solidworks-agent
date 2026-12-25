"""Create a source-free build_part manifest from a drawing-derived JSON spec."""
from __future__ import annotations
import hashlib, json, sys
from pathlib import Path

def _part_specs(spec: dict) -> list[dict]:
    """Normalize the legacy single-part form and the batch form.

    A batch deliberately stays a list of ordinary ``build_part`` steps.  The
    C# runner already keeps one owned SolidWorks session for the whole manifest,
    so this avoids changing the execution and verification contract.
    """
    if "parts" in spec:
        parts = spec["parts"]
        if not isinstance(parts, list) or not parts:
            raise ValueError("parts 必须是非空数组")
        common = {k: spec[k] for k in ("template", "config", "database", "material") if k in spec}
        result = []
        for i, part in enumerate(parts):
            if not isinstance(part, dict):
                raise ValueError(f"parts[{i}] 必须是对象")
            merged = dict(common)
            merged.update(part)
            result.append(merged)
        return result
    return [spec]


def _make_step(part: dict, template_default: Path | None) -> dict:
    required = ("file", "config", "database", "material", "features")
    missing = [k for k in required if k not in part]
    if missing:
        raise ValueError("缺少字段 " + ", ".join(missing))
    template = Path(part.get("template", template_default or "")).resolve()
    if template.suffix.lower() != ".prtdot" or not template.is_file():
        raise ValueError("template 必须是存在的 .prtdot")
    features = part["features"]
    if not isinstance(features, list) or not features:
        raise ValueError("features 必须是非空数组")
    normalized = []
    for i, raw in enumerate(features):
        if not isinstance(raw, dict) or not raw.get("title"):
            raise ValueError(f"features[{i}] 缺少 title")
        f = dict(raw)
        polygons = f.get("polygons", [])
        circles = f.get("circles", [])
        if not isinstance(polygons, list) or not isinstance(circles, list):
            raise ValueError(f"features[{i}] 的 polygons/circles 必须是数组")
        # Accept one polygon as [[x,y], ...] and normalize it to the C# schema.
        if (
            polygons
            and isinstance(polygons[0], list)
            and len(polygons[0]) == 2
            and all(isinstance(x, (int, float)) and not isinstance(x, bool) for x in polygons[0])
        ):
            f["polygons"] = [polygons]
        f["polygons"] = f.get("polygons", polygons)
        f["circles"] = circles
        normalized.append(f)
    expect = dict(part.get("expect", {}))
    # Post-processing features operate on the preceding solid and do not
    # create sketches.  Keep this count aligned with BuildPlan's hard check.
    post_kinds = {"fillet", "chamfer", "circular_pattern"}
    sketch_count = sum(1 for f in normalized if f.get("kind", "boss") not in post_kinds)
    if "sketches" in expect and expect["sketches"] != sketch_count:
        raise ValueError(f"expect.sketches ({expect['sketches']}) 与草图特征数量 ({sketch_count}) 不一致")
    expect["sketches"] = sketch_count
    output = Path(part["file"])
    if output.is_absolute():
        raise ValueError("file 必须是任务工作目录内的相对路径")
    step = {
        "op": "build_part", "file": output.as_posix(), "config": part["config"],
        "origin": part.get("origin", "drawing"), "template": str(template),
        "template_sha256": hashlib.sha256(template.read_bytes()).hexdigest(),
        "database": part["database"], "material": part["material"],
        "features": normalized, "copy": False, "trials": [],
        "expect": expect,
    }
    return step


def make(spec: dict) -> dict:
    if "id" not in spec:
        raise ValueError("缺少字段 id")
    parts = _part_specs(spec)
    template_default = Path(spec["template"]).resolve() if "template" in spec else None
    steps = [_make_step(part, template_default) for part in parts]
    # Every step is source-free and uses the same template directory.  The
    # runner executes all steps in one owned session and cold-reopens each part.
    source = Path(spec.get("source", steps[0]["template"])).resolve()
    return {"schema": 1, "id": spec["id"], "engine": spec.get("engine", "inproc"),
            "source": str(source.parent if source.suffix else source),
            "units": "mm-deg", "steps": steps,
            "notes": "source-free drawing build. reference intentionally omitted; batch steps share one session"}

def main(argv):
    if len(argv) >= 2 and argv[1].lower() == "drawing":
        argv = [argv[0], *argv[2:]]
    if len(argv) != 3 or argv[1] not in ("plan", "run"):
        raise SystemExit("用法: drawing.py plan|run SPEC.json")
    spec = json.loads(Path(argv[2]).read_text(encoding="utf-8"))
    manifest = make(spec)
    out = Path(argv[2]).with_suffix(".plan.json")
    out.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"manifest": str(out.resolve()), "state": "planned", "execute": argv[1] == "run"}, ensure_ascii=False))
    if argv[1] == "run":
        import subprocess
        exe = Path(__file__).parent / "bin" / "swjob.exe"
        subprocess.run([str(exe), "run", str(out)], check=True)

if __name__ == "__main__":
    main(sys.argv)
