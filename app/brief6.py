"""Small, evidence-based, drillable summaries for large assemblies."""

from collections import Counter

from atlas import ROOT, ensure, page
from sweep6 import index
import spatial as geo

BARE = "direct_parts"


def boundary(v, instance, scope):
    n = v.get(instance)
    ensure(scope in ("file", "config", "occurrence"), "scope 取 file、config 或 occurrence")
    if n.id == ROOT:
        return n, [ROOT], set(v.instances)
    if scope == "file":
        ensure(n.doc[0], "文件未知，请按 occurrence 单独查看")
        picks = v.by_file[n.doc[0]]
    elif scope == "config":
        ensure(n.doc[0] and n.doc[1], "配置未知，请按 occurrence 单独查看")
        picks = v.occ[n.doc]
    else:
        picks = [n.id]
    return n, picks, set().union(*(v.subtree(k) for k in picks))


class Group:
    def __init__(self, name, drill):
        self.name = name
        self.drill = drill
        self.stats = Counter()
        self.local = Counter()
        self.gaps = []
        self.samples = {}
        self.neighbours = set()
        self.mates = set()

    def add_pair(self, v, ids, inside, other, internal, kind):
        if internal:
            self.stats["internal_" + kind] += 1
            return
        proof = v.pairs.get(ids)
        evidence = v.detected.get(ids)
        if kind == "candidate":
            self.stats["candidates"] += 1
            if not v.graph.get(inside, {}).get(other):
                self.stats["no_direct_mate"] += 1
            if not v.nodes[inside].box or not v.nodes[other].box:
                self.stats["coarse_only"] += 1
        if kind == "local":
            self.local[proof["status"]] += 1
            if proof["status"] == "separated":
                self.gaps.append(proof["distance_mm"])
        if kind == "overlap":
            self.stats["reported_positive"] += 1
            if evidence.get("volume_status"):
                self.stats["volume_disputed"] += 1
        if kind == "unresolved":
            self.stats["scan_unresolved"] += 1
        sample = kind if kind != "local" else proof["status"]
        self.samples.setdefault(sample, [inside, other])

    def row(self):
        result = dict(name=self.name, **self.drill, active_mates=len(self.mates), **dict(self.stats))
        if self.local:
            result["local"] = dict(self.local)
        if self.gaps:
            result["positive_gap_range_mm"] = [min(self.gaps), max(self.gaps)]
        if self.samples:
            for key in (
                "unresolved",
                "unknown",
                "overlap",
                "separated",
                "zero_within_tolerance",
                "candidate",
            ):
                if key in self.samples:
                    result["example_pair"] = dict(source=key, ids=self.samples[key])
                    break
        return result


def review(v, instance=ROOT, scope="file", offset=0, limit=6):
    page([], offset, limit)
    n, picks, covered = boundary(v, instance, scope)
    top = n.id == ROOT
    groups = {}
    roots = {i for i in v.root.children if v.nodes[i].assembly}

    def branch(i):
        b = v.nodes[i].branch
        return b if b in roots else BARE

    if top:
        for k in sorted(roots):
            module = v.nodes[k]
            groups[k] = Group(
                module.name, dict(id=k, parts=module.leaves, unmeasured=module.leaves - module.measured)
            )
        direct = [v.nodes[i] for i in v.root.children if i not in roots]
        if direct:
            groups[BARE] = Group(
                "直接装在总装下的零件",
                dict(id=None, parts=len(direct), unmeasured=sum(not x.box for x in direct)),
            )

    def outside(i):
        a = v.nodes[i]
        doc = a.doc if all(a.doc) else ("", a.id)
        if doc not in groups:
            groups[doc] = Group(a.doc[0] or a.name, dict(config=a.doc[1], id=i))
        groups[doc].neighbours.add(i)
        return groups[doc]

    active = excluded = anchor = 0
    for m in v.links.values():
        ends = m.nodes
        if not top and not ends.intersection(covered):
            continue
        if not m.active:
            excluded += 1
            continue
        if top:
            bucket = {branch(i) for i in ends}
            if len(bucket) > 1:
                active += 1
                for k in bucket:
                    groups[k].mates.add(m.id)
            elif bucket:
                groups[next(iter(bucket))].stats["internal_mate"] += 1
                if m.id in v.anchors and m.scope == ROOT:
                    anchor += 1
        else:
            out = ends - covered
            if out:
                active += 1
                for i in sorted(out):
                    outside(i).mates.add(m.id)
            elif m.id in v.anchors and m.scope not in covered:
                anchor += 1

    total = Group("all", {})
    internal = Counter()

    def add(ids, kind):
        i, j = ids
        if top:
            a, b = branch(i), branch(j)
            if a == b:
                groups[a].add_pair(v, ids, i, j, True, kind)
                internal[kind] += 1
                return
            groups[a].add_pair(v, ids, i, j, False, kind)
            groups[b].add_pair(v, ids, j, i, False, kind)
        else:
            if i in covered and j in covered:
                internal[kind] += 1
                return
            if i not in covered and j not in covered:
                return
            if j in covered:
                i, j = j, i
            outside(j).add_pair(v, ids, i, j, False, kind)
        total.add_pair(v, ids, i, j, False, kind)

    for ids in index(v)[1]:
        add(ids, "candidate")
    for ids in v.pairs:
        add(ids, "local")
    for ids in v.detected:
        add(ids, "overlap")
    doubts = {tuple(r["ids"]) for r in v.uncertain if r["scope"] == "cross"}
    for ids in sorted(doubts - set(v.detected)):
        add(ids, "unresolved")

    def key(group):
        info = group.stats
        return (
            -(info["scan_unresolved"] + group.local["unknown"]),
            -info["reported_positive"],
            -info["internal_overlap"],
            -info["candidates"],
            -len(group.mates),
            group.name,
            group.drill.get("config") or "",
            group.drill.get("id") or "",
        )

    display = page(sorted(groups.values(), key=key), offset, limit)
    display["rows"] = [
        dict(g.row(), **({} if top else {"positions": len(g.neighbours)})) for g in display["rows"]
    ]
    cross = total.row()
    cross.pop("name")
    cross.update(active_mates=active, datum_only=anchor)
    leaves = [v.nodes[i] for i in v.parts if i in covered]
    measured = [a.box for a in leaves if a.box]
    return v.result(
        instance=n.short() if not top else ROOT,
        scope="top_level" if top else scope,
        uses=len(picks),
        parts=len(leaves),
        missing_in_scope=len(leaves) - len(measured),
        missing_in_assembly=len(v.parts) - v.root.measured,
        measured_box_mm=geo.merge(measured),
        scan_measured=v.scan is not None,
        inactive_or_unresolved_mates=excluded,
        mate_coverage=v.mate_coverage,
        boundary=cross,
        internal_pairs=dict(internal),
        **display,
        axes="总装 XYZ，单位 mm。positive_gap_range_mm 仅含已实测的正间隙，零距与未知单列。",
        meaning=(
            "按顶层子装配分组，顶层散件合为一组。跨组对各记入两行，boundary 只计一次。点入模块用 scope=occurrence。"
            if top
            else "按边界外的文件和配置合并。id 是一个安装位置，example_pair 按范围内、外排序。多端点配合汇总只计一次。"
        ),
        caution="优先列未决与已报交叠。candidates 仅为相邻候选。省略的计数为该类零条记录，未测不能判定安全。",
    )
