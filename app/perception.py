"""Bounded, occurrence-aware questions over a captured assembly."""

from collections import Counter, deque
import math

from atlas import ROOT, Atlas, ensure, normal, page
from policy import STATUS
import references6
import spatial as geo

WARNING = "只读采集快照，当前源文件需另核。组件可动性另审，草图必须完全定义。"
GEOMETRY = "总装坐标，单位 mm。包围盒间距是下界，重叠只表示需查实体。未测项不按零间隙处理。"


def pair_key(i, j):
    return tuple(sorted((i, j)))


def compact(data):
    if isinstance(data, dict):
        # A positive volume may be smaller than the display resolution.
        # Keep it distinguishable from "no positive report" in pair and scan results.
        return {
            key: v if (isinstance(key, str) and key.endswith("_mm3") and isinstance(v, float)
                       and v != 0 and round(v, 8) == 0) else compact(v)
            for key, v in data.items()
        }
    if isinstance(data, (list, tuple)):
        return [compact(v) for v in data]
    if isinstance(data, float):
        return round(data, 8)
    return data


class View(Atlas):
    def result(self, **items):
        return compact(
            dict(
                job=self.meta["job"],
                snapshot=self.seed[:16],
                source_checked_now=False,
                rebuilt=self.rebuilt,
                sketch_gate=self.audit["sketch_gate"],
                cad_release="not_assessed",
                notice=WARNING,
                **items,
            )
        )

    def summary(self, offset=0, limit=10):
        import shape6

        uses = sorted(self.by_file.items(), key=lambda p: (-len(p[1]), p[0] or ""))
        samples = [
            {
                "file": f,
                "occurrences": len(ids),
                "configs": len({self.nodes[i].doc[1] for i in ids}),
                "example": ids[0],
            }
            for f, ids in uses[:5]
        ]
        top = sorted(
            (self.nodes[i] for i in self.root.children), key=lambda n: (not n.assembly, -n.leaves, n.name)
        )
        subset = page(top, offset, limit)
        subset["rows"] = [n.summary() for n in subset["rows"]]
        return self.result(
            file=self.file,
            config=self.config,
            at=self.meta["at"],
            counts=self.counts,
            mate_coverage=self.mate_coverage,
            reference_coverage=self.reference_coverage,
            root_box_mm=self.root.box,
            bounds_gap=self.root.gap,
            geometry=GEOMETRY,
            top=subset,
            frequent_files=samples,
            shapes=shape6.status(self),
            pair_evidence=dict(pairs=len(self.pairs), reports=len(self.pair_jobs)),
            whole_assembly_scan=self.scan,
            next="find 搜索，focus 看安装位置，impact 查同文件的其它位置与外部配合，refs 查草图和特征外部引用。",
        )

    def find(self, text="", parent=ROOT, kind="all", direct=False, offset=0, limit=8,
             file=None, config=None):
        ensure(
            kind
            in ("all", "assembly", "part", "mobile", "missing", "hidden", "fixed", "pattern", "virtual"),
            "未知筛选类型",
        )
        scope = self.get(parent)
        for value in (file, config):
            ensure(value is None or (isinstance(value, str) and value.strip() and len(value) <= 4096),
                   "文件或配置筛选值不能为空，且长度不能超过 4096")
        wanted = file.replace("\\", "/").casefold() if file else ""
        by_name = bool(wanted and "/" not in wanted)
        ensure(len(text) <= 512, "检索词过长")
        words = normal(text).split()
        keys = scope.children if direct else self.subtree(scope.id) - {scope.id}
        options = []
        for i in keys:
            n = self.nodes[i]
            if wanted:
                path = (n.doc[0] or "").replace("\\", "/").casefold()
                if (path.rsplit("/", 1)[-1] if by_name else path) != wanted:
                    continue
            if config is not None and n.doc[1] != config:
                continue
            if kind == "assembly" and not n.assembly or kind == "part" and n.assembly:
                continue
            if kind == "mobile" and not (
                n.row.get("constraint_status") == 2 and n.row.get("fixed_position") is False
            ):
                continue
            if kind == "missing" and not n.gap:
                continue
            if kind == "hidden" and n.space.get("hidden") is not True:
                continue
            key = {"pattern": "pattern_instance", "virtual": "virtual", "fixed": "fixed_position"}.get(kind)
            if key and not n.row.get(key):
                continue
            if not all(w in n.search for w in words):
                continue
            label = normal(n.name.rsplit("/", 1)[-1])
            rank = (
                normal(text) not in (label, normal(n.name), normal(n.doc[0] or "")),
                -sum(w in label for w in words),
                not n.assembly,
                n.depth,
                n.name,
            )
            options.append((rank, i))
        options.sort()
        part = page(options, offset, limit)
        part["rows"] = [self.nodes[i].summary() for _, i in part["rows"]]
        if file is not None or config is not None:
            docs = {self.nodes[i].doc for _, i in options}
            paths = sorted({name for name, _ in docs if name})
            part["filters"] = dict(file=file, config=config,
                                   file_match=("basename" if by_name else "path") if wanted else None,
                                   file_count=len(paths), files=paths[:8], document_config_count=len(docs))
        return self.result(parent=scope.id, query=text, kind=kind, direct=direct, **part)

    def focus(self, instance, offset=0, limit=8):
        node = self.get(instance)
        i = node.id
        if i == ROOT:
            return self.summary(offset, limit)
        r = node.row
        same = self.occ[node.doc]
        entry = node.summary()
        entry.update(
            {
                k: r.get(k)
                for k in (
                    "pose",
                    "virtual",
                    "embedded_in",
                    "suppression",
                    "fixed_position",
                    "pattern_instance",
                    "mirrored",
                )
            }
        )
        entry.update(
            constraint=STATUS.get(r.get("constraint_status"), "unknown"),
            hidden=node.space.get("hidden"),
            envelope=node.space.get("envelope"),
            solving=node.space.get("solving"),
            solids=node.space.get("solids"),
            sum_solid_volume_mm3=node.space.get("sum_solid_volume_mm3"),
        )
        if node.space.get("body_disagreements"):
            entry["extent_check"] = dict(
                part_delta_mm=node.space.get("max_delta_mm"),
                max_body_delta_mm=node.space.get("max_body_delta_mm"),
                body_examples=node.space["body_disagreements"][:2],
            )
        if node.box:
            entry.update(center_mm=geo.center(node.box), size_mm=geo.span(node.box))
        entry["constraint_note"] = "组件欠约束时核运动意图与限位。固定组件和固定草图关系分别检查。"
        doc = self.docs.get(node.doc, {})
        sketch = {
            k: doc.get(k)
            for k in ("sketches", "undefined", "fixed_relations", "features", "issues", "errors")
        }
        rows = sorted(
            (self.links[k] for k in self.incident.get(i, ())),
            key=lambda m: (m.active, m.source["name"], m.id),
        )
        section = page(rows, offset, limit)
        section["rows"] = [m.summary() for m in section["rows"]]
        known = [v for k, v in self.pairs.items() if i in k]
        return self.result(
            instance=entry,
            geometry=GEOMETRY,
            document=sketch,
            pose_convention="局部行向量乘前九项组成的 3×3 旋转矩阵，再加末三项的 mm 平移。原点可能远离实体。",
            ancestors=[self.nodes[j].short() for j in self.chain(i)[:-1]],
            occurrence_counts=dict(same_config=len(same), all_configs=len(self.by_file[node.doc[0]])),
            direct_mates=section,
            mate_coverage=self.mate_coverage,
            active_neighbours=len(self.graph.get(i, {})),
            measured_pair_count=len(known),
            measured_sample=known[:3],
            whole_scan_positive_pairs=sum(i in key for key in self.detected) if self.scan else None,
            children_action="find --parent ID --direct" if node.assembly else None,
            interface_action="impact 选 occurrence 查本项跨边界配合，file 分析同文件复用位置",
        )

    def mate(self, mate):
        ensure(mate in self.links, "配合 ID 不属于当前快照")
        m = self.links[mate]
        source = m.source
        owner = self.nodes[m.scope]
        pose = self.world_pose(m.scope)
        ends = []
        for uid, e in zip(m.ends, source["entities"], strict=True):
            kind = self._bind(m.scope, e)[1] or "instance"
            val = dict(
                instance=self.nodes[uid].short() if uid else None,
                role=kind,
                local_name=e.get("component"),
                file=e.get("file"),
                config=e.get("config"),
            )
            component_transform = (
                geo.relative_pose(e.get("definition_pose"), self.nodes[uid].row.get("pose"))
                if uid
                else None
            )
            # A flexible subassembly does not have one common rigid transform for its mate endpoints.
            use = (component_transform or pose) if not m.issues else None
            val["frame"] = (
                "by_occurrence" if component_transform and use else "by_owner" if use else "omitted"
            )
            val.update(geo.world_detail(e, use))
            ends.append(val)
        return self.result(
            mate=m.summary(),
            mate_coverage=self.mate_coverage,
            owner=owner.summary(),
            entities=ends,
            coordinates="root_mm"
            if all(e["frame"] != "omitted" for e in ends)
            else "root_mm_when_available",
            measured={
                k: source[k]
                for k in (
                    "feature_id",
                    "in_place_component",
                    "alignment",
                    "lock_rotation",
                    "limit",
                    "distance_mm",
                    "numerator",
                    "denominator",
                    "reverse",
                    "error_name",
                    "axial",
                )
                if k in source
            },
            caution="端点几何来自配合定义。平面或轴线上一点可能不在有限实体内。配合、啮合与实体接触分别验证。",
        )

    def impact(self, instance, scope="file", show="interfaces", offset=0, limit=8):
        node = self.get(instance)
        ensure(
            node.id != ROOT and scope in ("occurrence", "config", "file"),
            "请选择实例并指定 occurrence、config 或 file",
        )
        if scope == "file":
            selected = self.by_file[node.doc[0]]
        elif scope == "config":
            selected = self.occ[node.doc]
        else:
            selected = [node.id]
        covered = set().union(*(self.subtree(i) for i in selected))
        links = {l for i in covered for l in self.incident.get(i, ())}
        exterior = set()
        interfaces = []
        suspect = []
        internal = 0
        for lid in sorted(links):
            m = self.links[lid]
            if not m.active:
                suspect.append(m)
                continue
            outside = m.nodes - covered
            if outside or (lid in self.anchors and m.scope not in covered):
                interfaces.append(m)
                exterior.update(outside)
            else:
                internal += 1
        instances = Counter(self.nodes[i].branch for i in selected)
        branches = [dict(**self.nodes[i].short(), uses=n) for i, n in instances.most_common()]
        if show == "uses":
            result = page([self.nodes[i].short() for i in selected], offset, limit)
        elif show == "neighbours":
            result = page(
                [self.nodes[i].short() for i in sorted(exterior, key=lambda k: self.nodes[k].name)],
                offset,
                limit,
            )
        elif show in ("interfaces", "excluded"):
            result = page(interfaces if show == "interfaces" else suspect, offset, limit)
            result["rows"] = [
                dict(m.summary(), outside=[self.nodes[j].short() for j in sorted(m.nodes - covered)])
                for m in result["rows"]
            ]
        elif show == "branches":
            result = page(branches, offset, limit)
        elif show == "spatial":
            from broadphase import external_candidates

            result = external_candidates(self, covered, offset, limit)
        else:
            raise ValueError("show 取 uses、neighbours、interfaces、branches、spatial 或 excluded")
        return self.result(
            instance=node.short(),
            scope=scope,
            uses=len(selected),
            covered_instances=len(covered),
            same_file_configs=dict(Counter(self.nodes[k].doc[1] for k in self.by_file[node.doc[0]])),
            branches=len(branches),
            top_branches=branches[:4],
            active_internal=internal,
            interfaces=len(interfaces),
            external_occurrences=len(exterior),
            excluded_mates=len(suspect),
            mate_coverage=self.mate_coverage,
            reference_coverage=self.reference_coverage,
            show=show,
            **result,
            measured_overlap_pairs=sum(bool(covered.intersection(p)) for p in self.detected)
            if self.scan
            else None,
            limits="包含子树。spatial 为外部包围盒相交候选及已测交叠，缺测不按零计算。另用 refs 查文件外部引用，运动需另核。",
        )

    def path(self, source, target, offset=0, limit=12):
        start = self.get(source)
        end = self.get(target)
        ensure(start.id != end.id and ROOT not in (start.id, end.id), "选择两个不同的非根实例")
        aa = self.subtree(start.id)
        bb = self.subtree(end.id)
        ensure(not aa & bb, "两个范围有包含关系，先细化到不相交的模块或零件")
        queue = deque(sorted(aa))
        prev = dict.fromkeys(aa)
        found = None
        while queue:
            i = queue.popleft()
            if i in bb:
                found = i
                break
            for nxt in sorted(self.graph.get(i, {})):
                if nxt not in prev:
                    prev[nxt] = i
                    queue.append(nxt)
        hops = []
        cur = found
        while cur and prev[cur]:
            k = prev[cur]
            links = self.graph[k][cur]
            hops.append(
                {
                    "a": self.nodes[k].short(),
                    "b": self.nodes[cur].short(),
                    "mates": [self.links[l].summary() for l in links[:4]],
                    "mate_count": len(links),
                }
            )
            cur = k
        hops.reverse()
        return self.result(
            found=bool(found),
            from_scope=start.short(),
            to_scope=end.short(),
            meaning="最少共享有效配合的步数。装配体代表整个子树。忽略压缩、错误、警告与未定位配合。无路径不代表没有接触，路径也不能证明传力。",
            **page(hops, offset, limit),
        )

    def nearby(self, instance="", box_mm=None, within_mm=0.0, parent=ROOT, offset=0, limit=8):
        ensure(bool(instance) != (box_mm is not None), "instance 与 6 项 box_mm 二选一")
        ensure(
            type(within_mm) in (float, int) and math.isfinite(within_mm) and 0 <= within_mm <= 1e6,
            "距离必须在 0 至 1000000 mm 之间",
        )
        base = self.get(instance) if instance else None
        if base:
            ensure(base.screen_box, "目标范围尚未核实或不完整，不能做邻域查询")
            box_mm = base.screen_box
        ensure(
            geo.valid(box_mm), "box_mm 采用总装轴序 [xmin,ymin,zmin,xmax,ymax,zmax]，最小值不得大于最大值"
        )
        scope = self.get(parent)
        excluded = self.subtree(base.id) if base else set()
        candidates = self.subtree(scope.id) - excluded
        origin = geo.center(box_mm)
        missing = []
        rows = []
        for i in candidates:
            n = self.nodes[i]
            if n.assembly:
                continue
            if not n.box:
                missing.append(i)
            if not n.screen_box:
                continue
            delta = geo.gap(box_mm, n.screen_box)
            if delta > within_mm + geo.TOL:
                continue
            measured = self.pairs.get(pair_key(i, base.id)) if base else None
            related = self.graph.get(base.id, {}).get(i, []) if base else []
            score = (
                delta > geo.TOL,
                delta if delta > geo.TOL else 0,
                not measured,
                not related,
                math.dist(origin, geo.center(n.screen_box)),
                n.name,
            )
            rows.append((score, i, measured, related))
        rows.sort()
        section = page(rows, offset, limit)

        def rank_item(i):
            if self.nodes[i].gap or (base and base.gap):
                return dict(
                    candidate="uncertain_extent",
                    box_gap_lower_mm=None,
                    candidate_only=True,
                    note="边界测量不一致，合并两次实测与 SW 粗略范围，仅供筛选。",
                )
            return dict(geo.region_score(box_mm, self.nodes[i].box), candidate_only=False)

        section["rows"] = [
            dict(
                **self.nodes[i].short(),
                **rank_item(i),
                direct_mates=links[:4],
                direct_mate_count=len(links),
                measured_pair=measured,
                measured_overlap=self.detected.get(pair_key(base.id, i)) if base else None,
            )
            for _, i, measured, links in section["rows"]
        ]
        known_unbounded = [
            self.nodes[k].short() for k in missing if base and pair_key(k, base.id) in self.detected
        ]
        return self.result(
            parent=scope.id,
            instance=base.id if base else None,
            query_box_mm=box_mm,
            query_candidate_only=bool(base and base.gap),
            within_mm=within_mm,
            scan=self.scan,
            known_hits_without_box=known_unbounded[:8],
            known_hits_without_box_count=len(known_unbounded),
            geometry=GEOMETRY,
            unmeasured=len(missing),
            unmeasured_sample=sorted(missing)[:5],
            **section,
        )

    def refs(self, file="", instance="", direction="both", state="", record_config="", offset=0, limit=8):
        file, rows, coverage = references6.select(self, file, instance, direction, state, record_config)
        return self.result(file=file, scope="file" if file else "assembly", direction=direction,
                           state=state, record_config=record_config, query_coverage=coverage,
                           selected_by_state=dict(Counter(r["state"] for r in rows)),
                           reference_coverage=self.reference_coverage, limits=references6.RULE,
                           **page(rows, offset, limit))

    def problems(self, kind="", offset=0, limit=8):
        rows = [i for i in self.issues if not kind or i["kind"] == kind]
        if kind == "mobile":
            rows = [dict(kind="mobile", **v) for v in self.audit["mobility_review"]]
        ensure(
            not kind
            or kind == "mobile"
            or kind in self.counts["issues"]
            or kind
            in (
                "mate",
                "sketch_failures",
                "sketch_review",
                "bounds",
                "body_extent",
                "axial_gap",
                "reference",
                "coverage_gaps",
                "feature",
                "context",
                "component_faults_or_unknown",
                "unread_instance",
                "mate_config_unread",
                "mate_count_gap",
                "rebuild_failed",
                "unmounted_definition",
                "document",
            ),
            "未知问题类别",
        )
        return self.result(
            kind=kind,
            counts=self.counts["issues"],
            mate_coverage=self.mate_coverage,
            reference_coverage=self.reference_coverage,
            mobility_review=self.counts["mobility_review"],
            rule=self.audit["assembly_rule"],
            **page(rows, offset, limit),
        )
