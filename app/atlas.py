"""An occurrence index from one sealed full SW trace. No API calls, saves, or guesses by basename."""

from __future__ import annotations

from collections import Counter, defaultdict
from dataclasses import dataclass, field
from functools import cached_property
from hashlib import sha256
from itertools import combinations
from pathlib import Path
import sys
import unicodedata

import spatial as geo

BASE = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(Path(__file__).resolve().parent))
from policy import constraints
from references6 import reference_index
from snapshot import ensure

ROOT = "root"
VERSION = "1.0.0"


def token(seed, name, prefix="i"):
    return prefix + sha256((seed + "\0" + name).encode("utf8")).hexdigest()[:12]


def normal(text):
    return (
        unicodedata.normalize("NFKC", text).casefold().replace("×", "x").replace("*", "x").replace("φ", "ø")
    )


def page(rows, offset, limit):
    ensure(
        type(offset) is int and 0 <= offset <= 10_000_000 and type(limit) is int and 1 <= limit <= 40,
        "offset 从 0 开始，limit 取 1 至 40",
    )
    return {
        "total": len(rows),
        "offset": offset,
        "next_offset": offset + limit if offset + limit < len(rows) else None,
        "rows": rows[offset : offset + limit],
    }


@dataclass
class Node:
    id: str
    row: dict
    assembly: bool
    parent: str | None = None
    children: list = field(default_factory=list)
    box: list | None = None
    screen_box: list | None = None
    gap: str | None = None
    leaves: int = 0
    measured: int = 0
    branch: str = ROOT
    depth: int = 0
    search: str = ""

    @property
    def name(self):
        return self.row["name"]

    @property
    def doc(self):
        return self.row["file"], self.row["config"]

    @cached_property
    def resolved(self):
        return self.row.get("suppression") in (2, 3) and geo.rigid(self.row.get("pose"))

    @property
    def space(self):
        return self.row.get("space") or {}

    def short(self):
        return {"id": self.id, "path": self.name}

    def summary(self):
        out = {
            **self.short(),
            "file": self.doc[0],
            "config": self.doc[1],
            "type": "assembly" if self.assembly else "part",
            "parent": self.parent,
        }
        if self.assembly:
            out.update(children=len(self.children), leaves=self.leaves, measured_leaves=self.measured)
        if self.box:
            out["box_mm"] = self.box
        if self.gap:
            out["bounds_gap"] = self.gap
            if self.screen_box:
                out["candidate_only_mm"] = self.screen_box
        return out


@dataclass
class Link:
    id: str
    source: dict
    scope: str
    ends: tuple
    issues: tuple
    active: bool
    owner_positions: tuple = ()

    @property
    def nodes(self):
        return {i for i in self.ends if i}

    @property
    def axial_status(self):
        if self.source["kind"] != "concentric":
            return None
        axial = self.source.get("axial")
        if not axial:
            return "not_evaluated"
        if axial.get("engagement") == "cannot_reach_selected_bore":
            return "cannot_reach_selected_bore"
        return "unknown"

    def summary(self):
        m = self.source
        row = dict(
            id=self.id,
            scope=self.scope,
            name=m["name"],
            kind=m["kind"],
            ends=self.ends,
            active=self.active,
            error=m.get("error"),
            warning=m.get("warning"),
            suppressed=m.get("suppressed"),
            unresolved=list(self.issues),
        )
        if self.owner_positions:
            row["owner_references"] = [
                dict(position=i, feature=(m["entities"][i].get("feature") or {}).get("name"))
                for i in self.owner_positions
            ]
        status = self.axial_status
        if status:
            row["axial_engagement"] = status
            if status == "cannot_reach_selected_bore":
                row["solid_gap_mm"] = m["axial"].get("solid_gap_mm")
        return row


class Atlas:
    def __init__(self, t, meta):
        self.meta = meta
        self.seed = meta["trace_sha"]
        self.file = t["file"]
        self.config = t["config"]
        self.rebuilt = t["rebuilt"] is True
        self.totals = t["totals"]
        self.audit = constraints(t)
        ctx = t["context"]
        ensure(
            self.file.lower().endswith(".sldasm")
            and t["scopes"]["all_loaded"]
            and t["scopes"]["full_mates"],
            "仅接受装配体的全量采集",
        )
        ensure(
            len(ctx["instances"]) == self.totals["instances"] and len(ctx["mates"]) == self.totals["mates"],
            "记录计数不一致",
        )
        self.docs = {(d["file"], d["config"]): d for d in t["files"]}
        ensure(
            len(self.docs) == len(t["files"]) and (self.file, self.config) in self.docs,
            "文档配置重复或缺少根装配",
        )
        self.root = Node(
            ROOT, dict(name="", file=self.file, config=self.config, suppression=2, pose=geo.UNIT), True
        )
        self.nodes = {ROOT: self.root}
        self.paths = {"": ROOT}
        self.occ = defaultdict(list)
        self.by_file = defaultdict(list)
        self.occ[self.root.doc].append(ROOT)
        self.instances = []
        self.parts = []
        self.groups = []
        self.issues = []
        self.incident = defaultdict(set)
        self.graph = defaultdict(lambda: defaultdict(list))
        self.links = {}
        self.anchors = set()
        self.pairs = {}
        self.pair_jobs = []
        self.clashes = {}
        self.detected = {}
        self.uncertain = []
        self.regions = []
        self.scan = None
        self._candidates = None
        self._tree(ctx["instances"])
        self._mates(ctx)
        self._audit(t)
        (self.reference_rows, self.reference_coverage, self.context_parts,
         self.reference_documents) = reference_index(t["records"], self.docs)
        self.issues.extend(dict(kind="reference", **row) for row in self.reference_rows
                           if row["state"] != "InContext")
        self.counts = self._counts()
        self.mate_coverage = self._mate_coverage(ctx)

    def _mate_coverage(self, ctx):
        # A read failure has no trustworthy endpoints. Keep it at assembly
        # level, separate from invalid links and occurrence-level counts.
        reasons = Counter(item.get("reason") for item in ctx["issues"])
        gaps = {k: reasons[k] for k in ("mate_unavailable", "mate_read", "mate_group") if reasons[k]}
        issues = self.counts["issues"]
        for k in ("mate_config_unread", "mate_count_gap", "unmounted_definition", "unread_instance"):
            if issues.get(k):
                gaps[k] = issues[k]
        data = dict(scope="assembly", indexed_definitions=self.definitions,
                    indexed_occurrences=len(self.links), reported_gaps=gaps,
                    axial_gap_occurrences=issues.get("axial_gap", 0))
        # Use the same occurrence expansion and activation rule as focus and impact.
        # Unknown includes overlapping axial projections. Those alone cannot certify fit.
        statuses = [(link.active, link.axial_status) for link in self.links.values()
                    if link.source["kind"] == "concentric"]

        def coverage(active_only):
            counts = Counter(status for active, status in statuses if active or not active_only)
            return dict(concentric=sum(counts.values()),
                        cannot_reach_selected_bore=counts["cannot_reach_selected_bore"],
                        unknown=counts["unknown"], not_evaluated=counts["not_evaluated"])

        data["axial_coverage"] = dict(all=coverage(False), active=coverage(True))
        if gaps:
            data["limits"] = "配合统计仅含已索引记录。缺口按全装配列出，不能直接归给当前实例。用 issues 查 context 及对应类别。"
        if statuses:
            data["axial_note"] = ("按同心配合实例统计。unknown 表示有轴向记录但无法判定接合，"
                                  "not_evaluated 表示没有轴向记录。零提示不能证明已接合。")
            if data["axial_gap_occurrences"]:
                data["axial_note"] += "所选孔段与轴实体的分离提示见 issues --kind axial_gap，需复核设计意图。"
        return data

    def _tree(self, rows):
        seen = set()
        for r in sorted(rows, key=lambda v: (v["name"].count("/"), v["name"].casefold())):
            path = r["name"]
            parent = r.get("parent") or ""
            ensure(
                path and path.casefold() not in seen and not path.endswith("/"), "重复或空实例路径 " + path
            )
            ensure(parent == path.rpartition("/")[0] and parent in self.paths, "上级路径无法核对 " + path)
            seen.add(path.casefold())
            id_ = token(self.seed, path)
            ensure(id_ not in self.nodes, "实例标识碰撞")
            key = (r.get("file"), r.get("config"))
            doc = self.docs.get(key, {})
            assembly = doc.get("assembly", str(key[0]).lower().endswith(".sldasm"))
            if "space" in r:
                ensure(r["space"]["assembly"] == assembly, "组件类型不一致 " + path)
            p = self.nodes[self.paths[parent]]
            ensure(p.assembly and p.depth < 256, "父项为零件或层级异常 " + path)
            n = Node(id_, r, assembly, p.id)
            n.depth = p.depth + 1
            n.branch = id_ if p.id == ROOT else p.branch
            n.search = normal(f"{path} {key[0]} {key[1]}")
            p.children.append(id_)
            self.paths[path] = id_
            self.nodes[id_] = n
            self.instances.append(id_)
            (self.groups if assembly else self.parts).append(id_)
            self.occ[key].append(id_)
            self.by_file[key[0]].append(id_)
            if not doc or not n.resolved:
                self.issues.append(dict(kind="unread_instance", id=id_, path=path))
            if not assembly:
                n.box, n.gap = geo.solid(r)
                n.screen_box = n.box
                if n.gap == "inconsistent_extent":
                    # Never promote the display box or one of two conflicting measurements to verified geometry.
                    boxes = [n.space.get(key) for key in ("box_mm", "copy_box_mm", "sw_box_mm")]
                    if all(geo.valid(b) for b in boxes):
                        n.screen_box = geo.merge(boxes)
                n.leaves = 1
                n.measured = int(n.box is not None)
                if n.gap:
                    self.issues.append(dict(kind="bounds", reason=n.gap, id=id_))
                if n.space.get("max_body_delta_mm", 0) > geo.TOL:
                    self.issues.append(
                        dict(
                            kind="body_extent",
                            id=id_,
                            path=path,
                            delta_mm=n.space["max_body_delta_mm"],
                            aggregate_delta_mm=n.space.get("max_delta_mm"),
                            body_indices=[
                                x["body_index"]
                                for x in n.space.get("body_disagreements", [])
                                if x["max_mm"] > geo.TOL
                            ],
                            note="单个实体的两次边界测量存在差异。整件范围另验，不能用整件包围盒判断内部空间。",
                        )
                    )
        for k in reversed([ROOT] + self.groups):
            n = self.nodes[k]
            children = [self.nodes[c] for c in n.children]
            n.leaves = sum(c.leaves for c in children)
            n.measured = sum(c.measured for c in children)
            n.box = geo.merge([c.box for c in children if c.box])
            if children and n.resolved and all(c.screen_box for c in children):
                n.screen_box = geo.merge([c.screen_box for c in children])
            if not n.children or not n.resolved or any(c.gap for c in children):
                n.gap = "partial_subtree" if n.box else "unknown_subtree"

    def _bind(self, scope, e):
        owner = self.nodes[scope]
        name = e.get("component")
        file = e.get("file")
        cfg = e.get("config")
        if not name or not file:
            return None, "missing_identity"
        if file == owner.doc[0] and name == Path(file).stem and cfg in ("", owner.doc[1]):
            # A reference plane of the owner is not an occurrence or a physical edge.
            return None, "owner_reference"
        path = owner.name + "/" + name if owner.name else name
        key = self.paths.get(path)
        if not key:
            return None, "not_in_scope"
        n = self.nodes[key]
        if (file, cfg) != n.doc:
            return None, "configuration_or_file_mismatch"
        if not n.resolved or n.doc not in self.docs:
            return key, "unresolved_component"
        return key, ""

    def _mates(self, ctx):
        self.definitions = len(ctx["mates"])
        self.orphan_definitions = 0
        self.end_counts = Counter()
        for seq, m in enumerate(ctx["mates"]):
            scopes = self.occ.get((m["file"], m["config"]), ())
            if not scopes:
                self.orphan_definitions += 1
                self.issues.append(
                    dict(kind="unmounted_definition", file=m["file"], config=m["config"], name=m["name"])
                )
            for scope in scopes:
                lid = token(self.seed, f"{scope}:{seq}", "m")
                ensure(lid not in self.links, "配合标识碰撞")
                pairs = [self._bind(scope, e) for e in m["entities"]]
                faults = []
                for pos, (_, reason) in enumerate(pairs):
                    self.end_counts[reason or "instance"] += 1
                    if reason == "owner_reference":
                        self.anchors.add(lid)
                    elif reason:
                        faults.append({"position": pos, "reason": reason})
                if len(pairs) < 2:
                    faults.append({"reason": "incomplete_endpoints"})
                if not self.nodes[scope].resolved:
                    faults.append({"reason": "unresolved_owner"})
                ends = tuple(k for k, why in pairs)
                if len(ends) > 1 and all(ends) and len(set(ends)) == 1:
                    faults.append({"reason": "same_occurrence"})
                active = (
                    not faults
                    and m.get("error") == 0
                    and m.get("warning") is False
                    and m.get("suppressed") is False
                )
                owner_positions = tuple(pos for pos, (_, why) in enumerate(pairs) if why == "owner_reference")
                link = Link(lid, m, scope, ends, tuple(faults), active, owner_positions)
                self.links[lid] = link
                for u in link.nodes:
                    self.incident[u].add(lid)
                if faults or m.get("error") or m.get("warning"):
                    self.issues.append(dict(kind="mate", detail=link.summary()))
                if link.axial_status == "cannot_reach_selected_bore":
                    self.issues.append(dict(kind="axial_gap", mate=lid, active=active, axial=m["axial"]))
                if not active:
                    continue
                # Pairwise adjacency means shared active mate. Preserve all ends of a multi-entity mate.
                for u, v in combinations(sorted(link.nodes), 2):
                    self.graph[u][v].append(lid)
                    self.graph[v][u].append(lid)
        for k in self.groups:
            node = self.nodes[k]
            d = self.docs.get(node.doc)
            if not d or d.get("initial_config") != node.doc[1]:
                self.issues.append(dict(kind="mate_config_unread", id=k))
        # Partial reuse still scans each feature. Whole-group reuse skips that scan.
        scanned, measured = ctx["scanned_mates"], ctx["measured_mates"]
        grouped, partial = ctx.get("group_reused_mates", 0), ctx.get("partial_reused_mates", 0)
        if (min(scanned, measured, grouped, partial) < 0 or scanned != measured + partial
                or scanned + grouped != self.definitions):
            self.issues.append(
                dict(kind="mate_count_gap", scanned=scanned, measured=measured,
                     group_reused=grouped, partial_reused=partial)
            )

    def _audit(self, t):
        if not self.rebuilt:
            self.issues.append(dict(kind="rebuild_failed"))
        for k in ("sketch_failures", "sketch_review", "coverage_gaps", "component_faults_or_unknown"):
            self.issues.extend(dict(kind=k, detail=r) for r in self.audit[k])
        for item in t["context"]["issues"]:
            self.issues.append(dict(kind="context", detail=item))
        for record in t["records"]:
            self.issues.extend(
                dict(kind="document", file=record["file"], config=record["config"], detail=d)
                for d in record["issues"]
            )
            for f in record["features"]:
                if f.get("error") or f.get("warning"):
                    self.issues.append(
                        dict(
                            kind="feature",
                            file=record["file"],
                            config=record["config"],
                            feature=f["name"],
                            error=f.get("error"),
                            warning=f.get("warning"),
                        )
                    )

    def _counts(self):
        return dict(
            instances=len(self.instances),
            parts=len(self.parts),
            subassemblies=len(self.groups),
            files=len(self.by_file),
            documents_including_root=self.totals["loaded"],
            doc_configs=len(self.docs),
            max_depth=max((n.depth for n in self.nodes.values()), default=0),
            measured_parts=self.root.measured,
            solids=sum(self.nodes[i].space.get("solids", 0) for i in self.parts),
            definitions=self.definitions,
            mate_occurrences=len(self.links),
            active_mates=sum(m.active for m in self.links.values()),
            suppressed_mates=sum(m.source.get("suppressed") is True for m in self.links.values()),
            datum_mates=len(self.anchors),
            unmounted_definitions=self.orphan_definitions,
            endpoints=dict(self.end_counts),
            invalid_links=sum(bool(m.issues) for m in self.links.values()),
            adjacent_pairs=sum(map(len, self.graph.values())) // 2,
            component_states=self.audit["component_counts"],
            sketch_counts=self.audit["sketch_counts"],
            sketch_gate=self.audit["sketch_gate"],
            mobility_review=len(self.audit["mobility_review"]),
            issues=dict(Counter(x["kind"] for x in self.issues)),
        )

    def get(self, key):
        ensure(isinstance(key, str) and key, "请提供实例 ID 或完整路径")
        if key in self.nodes:
            return self.nodes[key]
        if key in self.paths:
            return self.nodes[self.paths[key]]
        raise ValueError("实例不在这个快照中。先用 find 找到完整路径或 ID，不能只给零件文件名")

    def subtree(self, k):
        result = set()
        queue = [k]
        while queue:
            i = queue.pop()
            result.add(i)
            queue.extend(self.nodes[i].children)
        return result

    def chain(self, k):
        items = []
        while k and k != ROOT:
            items.append(k)
            k = self.nodes[k].parent
        return list(reversed(items))

    def world_pose(self, scope):
        if scope == ROOT:
            return geo.UNIT
        path = self.chain(scope)
        if all(self.nodes[n].space.get("solving") == 0 for n in path) and self.nodes[scope].resolved:
            return self.nodes[scope].row["pose"]
        return None
