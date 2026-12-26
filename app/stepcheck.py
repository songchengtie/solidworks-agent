"""Read back a STEP produced by a sealed, read-only export. Does not launch CAD."""

from collections import Counter, deque
import io
import json
import math
from pathlib import Path
from string import ascii_lowercase, ascii_uppercase

from snapshot import ensure, sha

_ASCII_LOWER = str.maketrans(ascii_uppercase, ascii_lowercase)


def name_key(name):
    """Ignore ASCII case only. Unicode casefold can merge distinct CAD paths."""
    return name.lower() if name.isascii() else name.translate(_ASCII_LOWER)


def _entities(shape, kind, avoid=None):
    from OCP.TopExp import TopExp_Explorer

    it = (
        TopExp_Explorer(shape, kind)
        if avoid is None
        else TopExp_Explorer(shape, kind, avoid)
    )
    while it.More():
        yield it.Current()
        it.Next()


def shell_topology(free, counts):
    """Count only shells outside solids. A closed shell can also be a cavity."""
    closed = sum(is_closed for is_closed, _ in counts)
    closed_faces = sum(n for is_closed, n in counts if is_closed)
    open_faces = sum(n for is_closed, n in counts if not is_closed)
    loose = free - closed_faces - open_faces
    return dict(
        closed_shells=closed,
        open_shells=len(counts) - closed,
        closed_shell_faces=closed_faces,
        open_shell_faces=open_faces,
        faces_without_shell=loose if loose >= 0 else None,
        scope="free_faces 包括实体外开壳、闭壳上的面和未归入壳的面。闭壳不计作实体或实料体积。",
    )


def _measure(shape):
    from OCP.TopAbs import TopAbs_SOLID, TopAbs_FACE, TopAbs_SHELL
    from OCP.BRep import BRep_Tool
    from OCP.BRepCheck import BRepCheck_Analyzer
    from OCP.BRepGProp import BRepGProp
    from OCP.GProp import GProp_GProps

    valid = BRepCheck_Analyzer(shape).IsValid()
    free = sum(1 for _ in _entities(shape, TopAbs_FACE, TopAbs_SOLID))
    shells = list(_entities(shape, TopAbs_SHELL, TopAbs_SOLID))
    shell_counts = [
        (bool(BRep_Tool.IsClosed_s(s)), sum(1 for _ in _entities(s, TopAbs_FACE)))
        for s in shells
    ]
    topology = shell_topology(free, shell_counts) if shells or free else None
    opened = topology["open_shells"] if topology else 0
    # A single adaptive quadrature setting can move a small curved part
    # across the acceptance boundary. Keep both estimates, never average.
    volumes = []
    refined = []
    for body in _entities(shape, TopAbs_SOLID):
        for eps, target in ((1e-8, volumes), (1e-12, refined)):
            prop = GProp_GProps()
            error = BRepGProp.VolumeProperties_s(body, prop, eps, True, False)
            v = prop.Mass()
            target.append(
                v
                if math.isfinite(error) and error >= 0 and math.isfinite(v) and v > 0
                else None
            )
    issues = []
    if not valid:
        issues.append("invalid_shape")
    if not volumes:
        issues.append("no_solid")
    if free:
        issues.append("faces_outside_solids")
    if opened:
        issues.append("open_shell")
    if None in volumes or None in refined:
        issues.append("invalid_volume")
    if any(volume_agrees(a, b) is False for a, b in zip(volumes, refined, strict=True)):
        issues.append("integration_sensitive")
    return dict(
        solids=len(volumes),
        free_faces=free,
        free_shells=len(shells),
        open_shells=opened,
        **({"shell_topology": topology} if topology is not None else {}),
        valid_shape=valid,
        issues=issues,
        measured_mm3=math.fsum(volumes) if volumes and None not in volumes else None,
        refined_mm3=math.fsum(refined) if refined and None not in refined else None,
    )


def read_step(raw):
    """Inspect definitions once and count their solid volumes per occurrence."""
    try:
        from OCP.STEPCAFControl import STEPCAFControl_Reader
        from OCP.TopLoc import TopLoc_Location
        from OCP.IFSelect import IFSelect_RetDone
        from OCP.XCAFDoc import XCAFDoc_DocumentTool as Doc, XCAFDoc_ShapeTool as Shape
        from OCP.TDocStd import TDocStd_Document
        from OCP.TCollection import TCollection_ExtendedString
        from OCP.TDataStd import TDataStd_Name
        from OCP.TDF import TDF_Label

        try:
            from OCP.TDF import TDF_LabelSequence as Labels
        except ImportError:
            from OCP.collections import Sequence_TDF_Label as Labels
    except ImportError as exc:
        raise ValueError("STEP 复读需要支持 XCAF 和 ReadStream 的 OCP") from exc

    def name(label, fallback=True):
        attr = TDataStd_Name()
        if label.FindAttribute(TDataStd_Name.GetID_s(), attr):
            return attr.Get().ToExtString()
        return str(label.Tag()) if fallback else ""

    def walk(label, branch, parent):
        ensure(len(branch) < 128, "STEP 装配层次异常")
        obj = label
        position = parent
        if Shape.IsReference_s(label):
            obj = TDF_Label()
            ensure(Shape.GetReferredShape_s(label, obj), "STEP 引用缺失")
            local = Shape.GetLocation_s(label)
            placement = local.Transformation()
            position = parent.Multiplied(local)
            ensure(abs(abs(placement.ScaleFactor()) - 1) < 1e-10, "STEP 安装位缩放未核")
        path = branch + [name(label)]
        if Shape.IsAssembly_s(obj):
            children = Labels()
            ensure(
                Shape.GetComponents_s(obj, children) and children.Length() > 0,
                "STEP 子装配缺件",
            )
            for i in range(1, children.Length() + 1):
                yield from walk(children.Value(i), path, position)
        else:
            # Use definition identity, not a display name or a part number.
            for label2, value in measured:
                if obj.IsEqual(label2):
                    break
            else:
                shape = Shape.GetShape_s(obj)
                ensure(not shape.IsNull(), "STEP 零件缺少几何")
                value = _measure(shape)
                measured.append((obj, value))
            matrix = position.Transformation()
            # SolidWorks stores the three column vectors followed by the origin (mm).
            pose = [matrix.Value(i, j) for j in (1, 2, 3, 4) for i in (1, 2, 3)]
            yield dict(path=path, name=name(obj, False), step_pose=pose, **value)

    reader = STEPCAFControl_Reader()
    ensure(hasattr(reader, "ReadStream"), "当前 OCP 不支持从内存复读 STEP")
    ensure(
        reader.ReadStream("export.step", io.BytesIO(raw)) == IFSelect_RetDone,
        "无法读取 STEP",
    )
    ensure(reader.Reader().SystemLengthUnit() == 1.0, "当前 STEP 读取单位不是毫米")
    doc = TDocStd_Document(TCollection_ExtendedString("step"))
    ensure(reader.Transfer(doc), "STEP 转换失败")
    root = Doc.ShapeTool_s(doc.Main())
    labels = Labels()
    root.GetFreeShapes(labels)
    measured = []
    rows = [
        row for i in range(1, labels.Length() + 1)
        for row in walk(labels.Value(i), [], TopLoc_Location())
    ]
    ensure(rows, "STEP 为空")
    return rows


VOLUME_ABS = 0.001
VOLUME_REL = 1e-4


def volume_agrees(actual, reference):
    if actual is None or reference is None:
        return None
    return math.isclose(actual, reference, rel_tol=VOLUME_REL, abs_tol=VOLUME_ABS)


def sensitive(primary, refined, reference):
    if primary is None:
        return False
    return (
        refined is None
        or not volume_agrees(primary, refined)
        or volume_agrees(primary, reference) != volume_agrees(refined, reference)
    )


def compare_bom(rows, bom):
    """Match exact file stems or stem_configuration, never guess by volume."""
    from collections import defaultdict

    if bom is None:
        return rows, None, []
    expected = defaultdict(list)
    items = bom["items"]
    for i, item in enumerate(items):
        key = name_key(Path(item["file"]).stem)
        ensure(
            key
            and isinstance(item["config"], str)
            and item["config"]
            and type(item["count"]) is int
            and item["count"] > 0,
            "BOM 名称、配置或数量异常",
        )
        expected[key].append(i)
        expected[key + "_" + name_key(item["config"])].append(i)
    count = sum(item["count"] for item in items)
    ensure(
        count == bom["part_instances"] and len(items) == bom["unique_parts"],
        "BOM 计数不一致",
    )
    # A literal file stem can collide with another file's configured alias.
    # Aggregate different spellings only after the target is unambiguous.
    names = Counter(name_key(r["name"]) for r in rows)
    seen = {i for name in names for i in expected.get(name, ())}
    actual = Counter()
    ambiguous = set()
    for name, n in names.items():
        choices = expected.get(name, ())
        if len(choices) == 1:
            actual[choices[0]] += n
        elif choices:
            ambiguous.update(choices)
    compared = []
    for row in rows:
        key = name_key(row["name"])
        choices = expected.get(key, ())
        detail = dict(group_occurrences=names[key], candidates=len(choices))
        flags = []
        if not choices:
            flags.append("bom_unmapped")
        elif len(choices) != 1:
            flags.append("bom_ambiguous_configuration")
        else:
            i = choices[0]
            item = items[i]
            detail["group_occurrences"] = actual[i]
            detail["match"] = (
                "stem" if key == name_key(Path(item["file"]).stem) else "configured"
            )
            if i in ambiguous:
                flags.append("bom_quantity_unknown")
            elif item["count"] != actual[i]:
                flags.append("bom_quantity")
                detail["quantity_delta"] = actual[i] - item["count"]
            volume = item.get("volume_mm3")
            if (
                type(volume) not in (int, float)
                or not math.isfinite(volume)
                or volume <= 0
            ):
                volume = None
            measured = row["measured_mm3"]
            agrees = volume_agrees(measured, volume)
            refined = row.get("refined_mm3", measured)
            if sensitive(measured, refined, volume):
                agrees = None
                flags.append("bom_integration_sensitive")
            elif agrees is None:
                flags.append("bom_volume_unknown")
            elif not agrees:
                flags.append("bom_volume_disagreement")
            detail.update(
                file=item["file"],
                config=item["config"],
                expected=item["count"],
                volume_mm3=volume,
                volume_agrees=agrees,
                delta_mm3=measured - volume if agrees is not None else None,
            )
        compared.append(dict(row, bom=detail, bom_issues=flags))
    missing = [
        dict(
            kind="bom_only",
            file=item["file"],
            config=item["config"],
            expected=item["count"],
            issues=["bom_name_missing"],
        )
        for i, item in enumerate(items)
        if i not in seen
    ]
    flagged = sum(bool(r["bom_issues"]) for r in compared)
    summary = dict(
        status="review" if missing or flagged or count != len(rows) else "consistent",
        part_instances=count,
        unique_parts=bom["unique_parts"],
        checked_volumes=sum(
            r["bom"].get("volume_agrees") is not None for r in compared
        ),
        configured_matches=sum(r["bom"].get("match") == "configured" for r in compared),
        quantity_disagreements=sum(
            n != items[i]["count"] for i, n in actual.items() if i not in ambiguous
        ),
        volume_disagreements=sum(
            r["bom"].get("volume_agrees") is False for r in compared
        ),
        integration_sensitive=sum(
            "bom_integration_sensitive" in r["bom_issues"] for r in compared
        ),
        review_occurrences=flagged,
        missing_rows=len(missing),
        scope="按 STEP 定义名精确匹配 BOM 文件主名或主名_配置，仅忽略 ASCII 字母大小写。歧义、缺名或数量差需复核。装配切除等因素可能造成体积差。未核位置及各组件的完整几何。",
    )
    return compared, summary, missing


def _review_rows(rows):
    """Show a quantity-only mismatch once per BOM record, keeping all other defects."""
    seen = set()
    for row in rows:
        flags = row.get("bom_issues")
        other = row["issues"] or row.get("placement", {}).get("issues")
        if not other and not flags:
            continue
        if not other and flags == ["bom_quantity"]:
            detail = row["bom"]
            key = (detail["file"], detail["config"])
            if key in seen:
                continue
            seen.add(key)
            yield dict(kind="bom_group", bom=detail, issues=[], bom_issues=flags)
        else:
            yield dict(row, kind="step_occurrence")


def compare_input(scope, occurrences, solids):
    """Compare measured STEP totals to what the active assembly exposed before export."""
    if scope is None:
        return None, []
    fields = (
        "inspected_parts",
        "solid_bodies",
        "sheet_bodies",
        "hidden_parts",
        "suppressed",
        "unread",
    )
    ensure(
        isinstance(scope, dict)
        and all(type(scope.get(k)) is int and scope[k] >= 0 for k in fields)
        and scope["hidden_parts"] <= scope["inspected_parts"]
        and isinstance(scope.get("review"), list)
        and all(isinstance(item, dict) for item in scope["review"]),
        "原生导出范围记录异常",
    )
    flags = []
    parts_delta = bodies_delta = None
    if scope["unread"]:
        flags.append("native_incomplete")
    else:
        parts_delta = occurrences - scope["inspected_parts"]
        bodies_delta = solids - scope["solid_bodies"]
        if parts_delta:
            flags.append("occurrence_count")
        if bodies_delta:
            flags.append("solid_count")
    if scope["hidden_parts"]:
        flags.append("hidden_parts")
    if scope["sheet_bodies"]:
        flags.append("sheet_bodies")
    details = [dict(item, kind="native_input") for item in scope["review"]]
    if details and not flags:
        flags.append("component_review")
    return dict(
        **{k: scope[k] for k in fields},
        status="review" if flags else "consistent",
        issues=flags,
        review_count=len(details),
        occurrence_delta=parts_delta,
        solid_delta=bodies_delta,
        scope="写出前的未压缩零件和实体计数，差值为 STEP 减原生。包含隐藏件。隐藏、曲面、分体等差异均需结合导出目标复核。未核实例位置。",
    ), details


def compare_installed(rows, scope):
    """Compare volume multisets, not placement or identity within a group."""
    from collections import defaultdict

    if not scope or scope.get("installed") is None:
        return None, []
    items = scope["installed"]
    ensure(
        isinstance(items, list)
        and len(items) == scope["inspected_parts"]
        and all(isinstance(r, dict) for r in items),
        "原生装配内体积记录不完整",
    )
    groups = defaultdict(list)
    actual = defaultdict(list)

    def group(item):
        file, config = item.get("file"), item.get("config")
        ensure(
            isinstance(file, str) and file and isinstance(config, str) and config,
            "原生装配体积缺文件或配置",
        )
        return name_key(file), name_key(config)

    def known(v):
        return type(v) in (float, int) and math.isfinite(v) and v > 0

    for item in items:
        groups[group(item)].append(item)
    for row in rows:
        if row.get("bom", {}).get("file"):
            actual[group(row["bom"])].append(row)
    problems = []
    checked = disagreements = different = unknown = 0
    for key, refs in groups.items():
        step = actual.get(key, [])
        volumes = [r.get("volume_mm3") for r in refs]
        measured = [r["measured_mm3"] for r in step]
        refined = [r.get("refined_mm3", r["measured_mm3"]) for r in step]
        complete = all(map(known, volumes))
        issues = []
        high = None
        part = step[0]["bom"]["volume_mm3"] if step else None
        if (
            complete
            and known(part)
            and any(not volume_agrees(v, part) for v in volumes)
        ):
            different += 1
            issues.append("assembly_differs_from_part")
        if (
            scope["unread"]
            or len(step) != len(refs)
            or not complete
            or not all(map(known, measured))
            or not all(map(known, refined))
            or any(
                r["issues"] or "bom_quantity_unknown" in r["bom_issues"] for r in step
            )
        ):
            unknown += 1
            issues.append("installed_unknown")
        else:
            triples = list(
                zip(sorted(measured), sorted(refined), sorted(volumes), strict=True)
            )
            if any(sensitive(a, b, ref) for a, b, ref in triples):
                unknown += 1
                issues.append("integration_sensitive")
            else:
                checked += len(step)
                high = max(abs(a - ref) for a, _, ref in triples)
                if any(not volume_agrees(a, ref) for a, _, ref in triples):
                    disagreements += 1
                    issues.append("installed_volume_disagreement")
        if issues:
            problems.append(
                dict(
                    kind="installed_group",
                    file=refs[0]["file"],
                    config=refs[0]["config"],
                    issues=issues,
                    installed_count=len(refs),
                    mapped_occurrences=len(step),
                    part_mm3=part,
                    min_installed_mm3=min(volumes) if complete else None,
                    max_installed_mm3=max(volumes) if complete else None,
                    max_abs_delta_mm3=high,  # Backward-compatible STEP vs installed.
                    max_abs_step_vs_installed_mm3=high,
                    max_abs_installed_vs_part_mm3=(
                        max(abs(v - part) for v in volumes)
                        if complete and known(part) and not scope["unread"]
                        else None
                    ),
                )
            )
    summary = dict(
        status="review"
        if problems or checked != len(rows) or scope["unread"]
        else "consistent",
        groups=len(groups),
        checked_occurrences=checked,
        differing_from_part_groups=different,
        volume_disagreement_groups=disagreements,
        unknown_groups=unknown,
        scope="按文件和配置分组。max_abs_delta_mm3 为 STEP 与原生装配内体积各自排序后的最大绝对差。max_abs_installed_vs_part_mm3 比较原生装配内与独立零件。均不推断实例对应或安装位置。",
    )
    return summary, problems


def _occurrence_review(rows, *, bom, positions):
    geometry = [bool(r["issues"]) for r in rows]
    part = [bool(r.get("bom_issues")) for r in rows]
    placement = [bool(r.get("placement", {}).get("issues")) for r in rows]
    by_issue = Counter(code for r in rows for code in set(r["issues"]))
    return dict(
        affected=sum(any(flags) for flags in zip(geometry, part, placement, strict=True)),
        geometry=sum(geometry),
        geometry_by_issue=dict(sorted(by_issue.items())),
        bom=sum(part) if bom else None,
        placement=sum(placement) if positions else None,
        scope="按 STEP 安装位去重计数，各原因可重叠。未检查的类别为 null。"
              "不含只有原生记录的安装位。snapshot_position 只统计快照侧未配对的明细行。",
    )


def summarize(rows, reference, warnings, limit=8, offset=0, bom=None, step_input=None, positions=None):
    ensure(rows, "STEP 为空")
    rows, comparison, missing = compare_bom(rows, bom)
    solids = sum(x["solids"] for x in rows)
    native, details = compare_input(step_input, len(rows), solids)
    installed, groups = compare_installed(rows, step_input)
    # Show context before repeated per-occurrence discrepancies. Otherwise a
    # long BOM can push the relevant native warning onto a much later page.
    groups.sort(key=lambda g: "assembly_differs_from_part" not in g["issues"])
    extra, unmatched = {}, []
    if positions is not None:
        import stepplacement
        rows, extra["placement"], unmatched = stepplacement.compare(rows, positions)
    rows = [{k: v for k, v in row.items() if k != "step_pose"} for row in rows]
    flagged = details + unmatched + groups + list(_review_rows(rows)) + missing
    counts = Counter(r["kind"] for r in flagged)
    kinds = (
        "native_input",
        "installed_group",
        "step_occurrence",
        "bom_group",
        "bom_only",
    )
    if positions is not None:
        kinds += ("snapshot_position",)
    usable = [r["measured_mm3"] for r in rows if r["measured_mm3"] is not None]
    measured = math.fsum(usable) if usable else None
    second = [
        r.get("refined_mm3", r["measured_mm3"])
        for r in rows
        if r["measured_mm3"] is not None
    ]
    refined = math.fsum(second) if second and None not in second else None
    has_recheck = any("refined_mm3" in r for r in rows)
    known = reference is not None
    if known:
        ensure(
            type(reference) in (int, float)
            and math.isfinite(reference)
            and reference > 0,
            "原生体积记录无效",
        )
    consistent = volume_agrees(measured, reference)
    issues = []
    if sensitive(measured, refined, reference):
        consistent = None
        issues.append("integration_sensitive")
    if warnings:
        issues.append("export_warning")
    if any(r["issues"] for r in rows):
        issues.append("geometry_review")
    if comparison and comparison["status"] == "review":
        issues.append("bom_review")
    if native and native["status"] == "review":
        issues.append("native_input_review")
    if installed and installed["status"] == "review":
        issues.append("installed_review")
    if positions is not None and extra["placement"]["status"] == "review":
        issues.append("placement_review")
    if consistent is False:
        issues.append("volume_disagreement")
    return dict(
        status="review" if issues else "consistent" if known else "no_native_volume",
        issues=issues,
        occurrences=len(rows),
        solids=solids,
        occurrence_review=_occurrence_review(
            rows, bom=comparison is not None, positions=positions is not None
        ),
        native_input=native,
        installed=installed,
        **extra,
        review_count=len(flagged),
        review_by_kind={kind: counts[kind] for kind in kinds},
        offset=offset,
        next_offset=offset + limit if offset + limit < len(flagged) else None,
        review=flagged[offset : offset + limit],
        measured_occurrences=len(usable),
        measured_solid_mm3=measured,
        refined_solid_mm3=refined if has_recheck else None,
        reported_mm3=reference,
        delta_mm3=measured - reference if consistent is not None else None,
        volume_agrees=consistent,
        volume_abs_mm3=VOLUME_ABS,
        volume_relative=VOLUME_REL,
        bom=comparison,
    )


def select_export(report, file):
    ensure(
        isinstance(file, str) and (not file or Path(file).name == file),
        "请传导出目录中的 STEP 文件名，不要带路径",
    )
    items = [report, *report["parts"]] if file else [report]
    choices = [
        (item, r)
        for item in items
        for r in item["files"]
        if r["format"].lower() == "step"
        and (not file or name_key(file) == name_key(r["file"]))
    ]
    ensure(len(choices) == 1, "需要唯一的已导出 STEP，请检查步骤号和文件名")
    return choices[0]


def checked_path(folder, item):
    dest = (folder / "exports").resolve(strict=True)
    name = item["file"]
    p = Path(item["job_path"])
    ensure(
        not item["errors"]
        and p.name == name
        and p.suffix.lower() in (".step", ".stp")
        and not p.is_symlink()
        and p.resolve(strict=True).parent == dest
        and dest.parent == folder.resolve(strict=True),
        "导出路径或错误记录异常",
    )
    ensure(
        p.stat().st_size == item["bytes"] and 0 < item["bytes"] <= 256 * 1024**2,
        "导出件长度不符或超过 256 MiB",
    )
    return p


# Paging a diagnosis should not make OCCT import the entire assembly again.
# Retain only immutable numeric reports and labels, never a STEP or CAD object.
_recent = deque(maxlen=4)


def check(job, step, file, limit=8, offset=0, snapshot=""):
    import records6 as db
    from catalog import digest

    state, folder, seal = db.state(job)
    db.sealed(state)
    load = lambda key: db.snap.load(state, folder, key)
    req = load("request.json")
    ensure(
        type(step) is int and 1 <= step <= len(req["steps"]),
        "请给出从 1 开始的导出步骤号",
    )
    spec = req["steps"][step - 1]
    ensure(spec["op"] == "export", "该步骤不是 export")
    report = load(f"export-{step}.json")
    ensure(
        report["file"] == spec["file"]
        and report["saved"] is False
        and (not spec.get("config") or spec["config"] == report["config"]),
        "导出对象或配置不符",
    )
    item, link = select_export(report, file)
    path = checked_path(folder, link)
    positions = None
    if snapshot:
        import stepplacement
        ensure(item is report, "位姿核对仅限总装 STEP")
        positions = stepplacement.reference(db, snapshot, state, folder, report, link)
    key = (path, link["sha256"], seal)
    cached = dict(_recent.copy()).get(key)
    if cached is None:
        raw = path.read_bytes()
        ensure(sha(raw) == link["sha256"], "STEP 摘要已改变")
        rows = read_step(raw)
    else:
        ensure(digest(path) == link["sha256"], "STEP 摘要已改变")
        rows = json.loads(cached)
    volume = (item.get("mass") or {}).get("volume_mm3")
    result = summarize(
        rows,
        volume,
        link["warnings"],
        limit,
        offset,
        item.get("bom"),
        link.get("step_input"),
        positions,
    )
    if positions is not None:
        ensure(
            stepplacement.reference(db, snapshot, state, folder, report, link) == positions,
            "复读期间装配位姿证据发生变化",
        )
    ensure(
        db.state(job)[2] == seal
        and digest(path) == link["sha256"]
        and load("request.json") == req
        and load(f"export-{step}.json") == report,
        "复读过程中导出证据改变",
    )
    if cached is None:
        data = json.dumps(rows, allow_nan=False, ensure_ascii=False).encode("utf-8")
        if len(data) <= 4 * 1024**2:
            _recent.append((key, data))
    return dict(
        job=job,
        step=step,
        source=item["file"],
        config=item["config"],
        file=link["file"],
        sha256=link["sha256"],
        engine="OCCT/XCAF",
        export_warnings=link["warnings"],
        cad_release="not_assessed",
        source_checked_now=False,
        scope="只读工位导出的 STEP。按安装次数累加可计实体体积。两档积分若改变容差判定或彼此超差，保留待核。review_count 是各类明细总行数，按 review_by_kind 区分组与安装位。游离面及开壳需复核。不能据此确认装配完整性、配合、草图或下游可用性。",
        **result,
    )
