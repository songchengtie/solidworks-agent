"""Directed feature-reference evidence from one trace. Keep every API row."""
from collections import Counter
from pathlib import PureWindowsPath

from snapshot import ensure

STATES = {0: "Broken", 1: "Locked", 3: "InContext", 4: "OutOfContext", 5: "Dangling"}
RULE = ("按文件正反查，record_file 为记录所在文档，target 为被引用文档。"
        "草图、特征和装配关联可能重复记录同一关系。行数不等于独立约束数。"
        "owner 与 entity 保留 API 文本，不据此绑定实例。目标配置为空时未核实。")


def local_path(value):
    # Absolute paths in older snapshots may point at a different work tree.
    # Never use a matching basename to bind them.
    if not isinstance(value, str) or not value:
        return None
    path = PureWindowsPath(value)
    if path.anchor or ".." in path.parts or not path.parts:
        return None
    return path.as_posix()


def reference_index(records, documents):
    rows, gaps = [], []
    context_parts = set()
    captured = {}
    for record in records:
        file, cfg = record["file"], record["config"]
        refs = record.get("references")
        counts = [f.get("external_count") for f in record["features"]]
        incomplete = (not isinstance(refs, list) or not counts or record.get("requested")
                      or any(type(n) is not int or n < 0 for n in counts)
                      or sum(counts) != len(refs)
                      or any(x.get("reason") == "external_refs" for x in record["issues"]))
        if incomplete:
            gaps.append(dict(file=file, config=cfg))
        captured[(file, cfg)] = not incomplete
        if not record["assembly"] and (incomplete or refs or record["issues"]):
            context_parts.add(file)
        for n, ref in enumerate(refs or [], 1):
            state = STATES.get(ref.get("status"), "Unknown")
            if ref.get("state") != state:
                state = "Unknown"
            item = {key: ref.get(key) for key in ("name", "owner", "feature", "entity", "data_type",
                                                   "config_option", "referenced_config", "status")}
            rows.append(dict(item, record_file=file, record_config=cfg,
                             assembly_record=record["assembly"], reference_index=n,
                             context_model=local_path(ref.get("model")),
                             target=local_path(ref.get("component")), state=state))
    for file, cfg in sorted(documents.keys() - captured.keys()):
        gaps.append(dict(file=file, config=cfg))
        if not documents[(file, cfg)].get("assembly"):
            context_parts.add(file)
    counts = Counter(r["state"] for r in rows)
    coverage = dict(scope="assembly", rows=len(rows), by_state=dict(counts),
                    review_rows=len(rows) - counts["InContext"], incomplete_records=len(gaps),
                    unscoped_targets=sum(r["target"] is None for r in rows))
    if rows:
        coverage["note"] = "同一关系可能由草图、特征和装配重复记录。统计按原始行，独立问题数需核对来源。"
    if gaps:
        coverage["incomplete_sample"] = gaps[:4]
    return rows, coverage, context_parts, captured


def select(view, file="", instance="", direction="both", state="", record_config=""):
    ensure(direction in ("incoming", "outgoing", "both"), "direction 取 incoming、outgoing 或 both")
    ensure(not (file and instance), "file 与 instance 只选一个")
    if instance:
        file = view.get(instance).doc[0]
        ensure(file, "实例没有可核实的文件名")
    ensure(file or direction == "both", "正反查请提供文件名或实例")
    ensure(not state or state in (*STATES.values(), "Unknown", "review"), "未知引用状态")
    if file:
        file = local_path(file)
        ensure(file, "请用快照中的文件名或相对路径")
        key = file.casefold()
        ensure(any(k[0].casefold() == key for k in view.docs) or
               any((r["target"] or "").casefold() == key for r in view.reference_rows),
               "文件不在快照或引用记录中")
    recorded = [(name, cfg, complete) for (name, cfg), complete in view.reference_documents.items()
                if not record_config or cfg == record_config]
    if record_config:
        ensure(recorded, "未采集该记录配置")
    coverage = {"record_documents": len(recorded)}
    if file and direction != "incoming":
        captured = {cfg for name, cfg in view.reference_documents if name.casefold() == key}
        known = {cfg for (name, _), doc in view.docs.items() if name.casefold() == key
                 for cfg in (doc.get("configurations") or [])}
        unread = known - captured
        coverage.update(captured_configs=sorted(captured)[:40], captured_count=len(captured),
                        known_unread_configs=sorted(unread)[:40], known_unread_count=len(unread))
        scoped = [complete for name, _, complete in recorded if name.casefold() == key]
        if direction == "outgoing":
            ensure(scoped, "未采集该文件的记录配置，不能判断它引用了谁")
        coverage["outgoing"] = "not_captured" if not scoped else "captured" if all(scoped) else "incomplete"
        if not scoped:
            coverage["note"] = "该文件在指定记录配置下未采集，仅列已采集文档对它的引用。"
        elif unread:
            coverage["note"] = "传出结果仅覆盖已采集的配置。已知未读配置另列，配置名称各显示前 40 个。"
    if file and direction != "outgoing":
        coverage["incoming"] = "recorded_documents_only"
    result = []
    for row in view.reference_rows:
        if state and (row["state"] == "InContext" if state == "review" else row["state"] != state):
            continue
        if record_config and row["record_config"] != record_config:
            continue
        if file:
            outgoing = row["record_file"].casefold() == key
            incoming = (row["target"] or "").casefold() == key
            if not ((direction != "incoming" and outgoing) or (direction != "outgoing" and incoming)):
                continue
            relation = "both" if incoming and outgoing else "incoming" if incoming else "outgoing"
            row = dict(row, direction=relation)
        result.append(row)
    return file, result, coverage
