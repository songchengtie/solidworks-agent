"""No CAD required. Small artificial records exercise rejection paths and repeated-subassembly semantics."""

import copy
import math
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from atlas import page
from perception import View, pair_key
from delta6 import compare
from broadphase import candidates
from pairs6 import solid_pair, equivalent
from brief6 import review
from fits6 import test_fit as fit_values
from shape6 import cylinder, triangle_data
import spatial as g


def scene():
    # Two copies of the same flexible document. Child origins differ in assembly coordinates.
    def instance(name, file, x, assembly=False):
        box = [x, 0, 0, x + 2, 2, 2]
        common = dict(
            name=name,
            file=file,
            parent=name.rpartition("/")[0] or None,
            config="A",
            suppression=2,
            pose=g.UNIT[:9] + [x, 0, 0],
            fixed_position=False,
            constraint_status=3,
        )
        space = (
            {"assembly": True, "solving": 1}
            if assembly
            else dict(
                assembly=False,
                solids=1,
                checked_solids=1,
                max_delta_mm=0,
                box_mm=box,
                copy_box_mm=box.copy(),
            )
        )
        return dict(**common, space=space)

    def entity(name, file):
        return dict(
            component=name,
            file=file,
            config="A",
            definition_pose=g.UNIT,
            point_mm=[1, 1, 1],
            axis=[1, 0, 0],
        )

    def relation(owner, title, a, b):
        return dict(
            name=title,
            file=owner,
            config="A",
            kind="coincident",
            suppressed=False,
            warning=False,
            error=0,
            entities=[a, b],
        )

    data = []
    for suffix, x in (("1", 0), ("2", 10)):
        p = "arm-" + suffix
        data.extend(
            [
                instance(p, "arm.SLDASM", x, True),
                instance(p + "/bolt-1", "b.SLDPRT", x),
                instance(p + "/wall-1", "w.SLDPRT", x + 2),
            ]
        )
    data.append(instance("case-1", "case.SLDPRT", 4))
    data[1]["constraint_status"] = 2
    data[2]["space"]["hidden"] = True
    refs = [
        relation("arm.SLDASM", "meet", entity("bolt-1", "b.SLDPRT"), entity("wall-1", "w.SLDPRT")),
        relation("arm.SLDASM", "base", entity("arm", "arm.SLDASM"), entity("wall-1", "w.SLDPRT")),
        relation(
            "top.SLDASM", "interface", entity("arm-1/wall-1", "w.SLDPRT"), entity("case-1", "case.SLDPRT")
        ),
    ]
    files = []
    records = []
    for name in ("top.SLDASM", "arm.SLDASM", "case.SLDPRT", "b.SLDPRT", "w.SLDPRT"):
        d = dict(file=name, config="A", initial_config="A", assembly=name.endswith("ASM"), sha256="s")
        files.append(dict(d, sketches=1, undefined=0, fixed_relations=0, issues=0, errors=0))
        feature = dict(name="s", kind="ProfileFeature", id=4, external_count=0)
        records.append(
            dict(
                d,
                features=[feature],
                references=[],
                sketches=[dict(feature, fully_defined=True, status=3, suppressed=False, fixed=0)],
                requested=[],
                configurations=["A"],
                issues=[],
            )
        )
    return dict(
        file="top.SLDASM",
        config="A",
        rebuilt=True,
        records=records,
        files=files,
        scopes=dict(all_loaded=True, full_mates=True),
        context=dict(instances=data, mates=refs, measured_mates=3, scanned_mates=3, issues=[]),
        totals=dict(loaded=5, mates=3, instances=len(data), issues=0, mate_errors=0),
    )


def view(s=None, digest="a"):
    return View(s or scene(), dict(at="t", job="test", trace_sha=digest * 64))


class TestAssembly(unittest.TestCase):
    def test_feature_reference_directions_and_raw_rows(self):
        data = scene()
        for record in data["records"]:
            record["features"][0]["external_count"] = 0
            record["references"] = []
        by_file = {r["file"]: r for r in data["records"]}
        ref = dict(name="Sketch", owner="base<7>", status=4, state="OutOfContext",
                   model="top.SLDASM", component="b.SLDPRT", entity="edge")
        by_file["case.SLDPRT"]["references"] = [ref, dict(ref)]
        by_file["case.SLDPRT"]["features"][0]["external_count"] = 2
        by_file["b.SLDPRT"]["references"] = [dict(ref, status=3, state="InContext", component="w.SLDPRT")]
        by_file["b.SLDPRT"]["features"][0]["external_count"] = 1
        v = view(data)
        report = v.refs("b.sldprt", direction="incoming", limit=1)
        self.assertEqual(report["total"], 2)
        self.assertEqual(report["next_offset"], 1)
        self.assertEqual(report["reference_coverage"]["incomplete_records"], 0)
        item = report["rows"][0]
        self.assertEqual((item["record_file"], item["owner"]), ("case.SLDPRT", "base<7>"))
        self.assertIsNone(item["referenced_config"])
        second = v.refs(instance="arm-2/bolt-1", direction="incoming", offset=1)
        self.assertEqual((second["scope"], second["rows"][0]["reference_index"]), ("file", 2))
        self.assertEqual(v.refs("b.SLDPRT", direction="outgoing")["rows"][0]["target"], "w.SLDPRT")
        self.assertEqual(v.refs("b.SLDPRT")["total"], 3)
        self.assertEqual(v.problems("reference")["total"], 2)
        self.assertEqual(v.refs(state="review")["total"], 2)
        self.assertEqual(v.refs(state="Dangling")["total"], 0)
        self.assertEqual(v.refs(record_config="A")["total"], 3)

    def test_record_config_belongs_to_the_outgoing_document(self):
        data = scene()
        for key in ("records", "files"):
            extra = copy.deepcopy(data[key][2])
            extra.update(config="B", initial_config="A")
            data[key].append(extra)
        data["records"][-1]["features"][0]["external_count"] = 1
        data["records"][-1]["references"] = [dict(name="s", status=3, state="InContext", component="b.SLDPRT")]
        data["files"][-1]["configurations"] = ["A", "B", "C"]
        v = view(data)
        with self.assertRaisesRegex(ValueError, "未采集该文件"):
            v.refs("b.SLDPRT", direction="outgoing", record_config="B")
        inbound = v.refs("b.SLDPRT", direction="incoming", record_config="B")
        self.assertEqual(inbound["total"], 1)
        self.assertNotIn("outgoing", inbound["query_coverage"])
        both = v.refs(instance="arm-1/bolt-1", record_config="B")
        self.assertEqual(both["query_coverage"]["outgoing"], "not_captured")
        self.assertEqual(both["rows"][0]["direction"], "incoming")
        self.assertEqual(v.refs("case.SLDPRT", direction="outgoing", record_config="B")["total"], 1)
        coverage = v.refs("case.SLDPRT")["query_coverage"]
        self.assertEqual(coverage["captured_configs"], ["A", "B"])
        self.assertEqual(coverage["known_unread_configs"], ["C"])

    def test_invalidation_rechecks_unchanged_driven_documents(self):
        original = scene()
        record = original["records"][2]
        record["features"][0]["external_count"] = 1
        record["references"] = [dict(name="sketch", status=3, state="InContext", component="b.SLDPRT")]
        after = copy.deepcopy(original)
        for section in ("files", "records"):
            after[section][3]["sha256"] = "changed"
        diff = compare(view(original), view(after, "b"))
        self.assertEqual(diff["changed_reference_features"], 0)
        plan = diff["cache_plan"]
        self.assertEqual(plan["context_parts"], ["case.SLDPRT"])
        self.assertIn("case-1", plan["dependency_scopes"])
        self.assertEqual([r["file"] for r in plan["reusable_documents"]], ["w.SLDPRT"])
        self.assertNotIn("case-1", plan["affected_instances"])

    def test_reference_diff_uses_status_and_multiplicity_but_not_order(self):
        original = scene()
        record = original["records"][2]
        record["features"][0]["external_count"] = 2
        record["references"] = [dict(name="s", status=3, state="InContext", component=f)
                                for f in ("b.SLDPRT", "w.SLDPRT")]
        changed = copy.deepcopy(original)
        refs = changed["records"][2]["references"]
        refs.reverse()
        self.assertEqual(compare(view(original), view(changed))["cache_plan"]["mode"], "reuse_unchanged")
        refs[0].update(status=5, state="Dangling")
        diff = compare(view(original), view(changed), "references")
        self.assertEqual(diff["changed_reference_features"], 1)
        self.assertEqual(diff["rows"][0]["removed"], 1)
        self.assertEqual(diff["rows"][0]["added"], 1)
        self.assertIn("reference_changes", diff["cache_plan"]["reasons"])
        self.assertIn("shapes", diff["cache_plan"]["invalidated"])
        refs.append(dict(refs[0]))
        self.assertEqual(compare(view(original), view(changed), "references")["rows"][0]["added"], 2)

    def test_external_paths_unknown_state_and_missing_coverage(self):
        data = scene()
        data["records"][0]["references"] = [
            dict(name="a", component=r"C:\other\b.SLDPRT", status=5, state="Dangling"),
            dict(name="b", component="../b.SLDPRT", status=5, state="InContext"),
            dict(name="c", component="module/b.SLDPRT", status=41),
        ]
        v = view(data)
        report = v.refs()
        self.assertEqual(report["reference_coverage"]["unscoped_targets"], 2)
        self.assertGreater(report["reference_coverage"]["incomplete_records"], 0)
        self.assertNotIn("other", str(report))
        self.assertEqual(v.refs("b.SLDPRT", direction="incoming")["total"], 0)
        self.assertEqual(v.refs("module/b.SLDPRT", direction="incoming")["total"], 1)
        self.assertEqual(v.refs(state="Unknown")["total"], 2)
        self.assertEqual(v.problems("reference")["total"], 3)
        self.assertEqual(v.refs(state="Dangling")["total"], 1)

    def test_reference_query_rejects_invalid_filters(self):
        v = view()
        for kw in (dict(file="oops"), dict(file="b.SLDPRT", instance="case-1"), dict(direction="outgoing"),
                   dict(record_config="not-captured"), dict(state="bad"), dict(file="../b.SLDPRT"),
                   dict(offset=-1), dict(limit=41)):
            with self.subTest(**kw), self.assertRaises(ValueError):
                v.refs(**kw)
        self.assertEqual(v.problems("reference")["total"], 0)

    def test_in_place_owner_datum_binds_once_per_copy_without_a_part_pair(self):
        sample = scene()
        m = sample["context"]["mates"][1]
        m.update(kind="inplace", type=7, in_place_component="wall-1")
        m["entities"][0].update(entity="feature", feature=dict(name="Side", kind="RefPlane", id=3))
        v = view(sample)
        links = [l for l in v.links.values() if l.source["kind"] == "inplace"]
        self.assertEqual(len(links), 2)
        self.assertNotEqual(links[0].scope, links[1].scope)
        for link in links:
            result = v.mate(link.id)
            self.assertTrue(result["mate"]["active"])
            self.assertEqual(len(link.nodes), 1)
            self.assertIn(link.id, v.anchors)
            self.assertEqual([e["role"] for e in result["entities"]], ["owner_reference", "instance"])
            self.assertEqual(result["mate"]["owner_references"], [{"position": 0, "feature": "Side"}])
            part = next(iter(link.nodes))
            interface = next(r for r in v.impact(part, scope="occurrence")["rows"] if r["id"] == link.id)
            self.assertEqual(interface["outside"], [])
            self.assertEqual(interface["owner_references"], result["mate"]["owner_references"])
            self.assertEqual(result["measured"]["in_place_component"], "wall-1")
            self.assertNotIn("alignment", result["measured"])
        m["entities"][0]["config"] = "wrong"
        altered = view(sample)
        self.assertTrue(all(not l.active for l in altered.links.values() if l.source["kind"] == "inplace"))
        self.assertEqual(altered.counts["invalid_links"], 2)

    def test_unread_mates_are_global_and_do_not_turn_into_invalid_links(self):
        sample = scene()
        sample["context"]["issues"] = [
            dict(scope="arm.SLDASM/one", reason="mate_unavailable", detail="MateInPlace"),
            dict(scope="top.SLDASM/two", reason="mate_read", detail="unknown"),
            dict(scope="case-1", reason="unrelated", detail="other"),
        ]
        v = view(sample)
        i = v.paths["case-1"]
        for result in [v.summary(), v.focus(i), v.impact(i), review(v), review(v, i), v.problems("mate")]:
            cov = result["mate_coverage"]
            self.assertEqual(cov["scope"], "assembly")
            self.assertEqual(cov["indexed_definitions"], 3)
            self.assertEqual(cov["indexed_occurrences"], 5)
            self.assertEqual(cov["reported_gaps"], {"mate_unavailable": 1, "mate_read": 1})
            self.assertIn("limits", cov)
        self.assertEqual(v.counts["invalid_links"], 0)
        self.assertEqual(v.impact(i)["excluded_mates"], 0)
        self.assertEqual(v.problems("mate")["rows"], [])

    def test_axial_signal_is_visible_on_an_active_link_without_claiming_an_error(self):
        sample = scene()
        sample["context"]["mates"][2].update(kind="concentric", axial={
            "engagement": "cannot_reach_selected_bore", "solid_gap_mm": 4.25})
        v = view(sample)
        i = v.paths["case-1"]
        self.assertEqual(review(v)["mate_coverage"]["axial_gap_occurrences"], 1)
        self.assertEqual(v.summary()["mate_coverage"]["reported_gaps"], {})
        for row in [v.focus(i)["direct_mates"]["rows"][0], v.impact(i)["rows"][0]]:
            self.assertTrue(row["active"])
            self.assertEqual(row["error"], 0)
            self.assertEqual(row["solid_gap_mm"], 4.25)
        sample["context"]["mates"][2]["axial"] = {"engagement": "unknown", "solid_gap_mm": 0}
        v = view(sample)
        row = v.impact(i)["rows"][0]
        self.assertEqual(row["axial_engagement"], "unknown")
        self.assertNotIn("solid_gap_mm", row)
        self.assertEqual(v.mate_coverage["axial_gap_occurrences"], 0)
        del sample["context"]["mates"][2]["axial"]
        v = view(sample)
        row = v.impact(i)["rows"][0]
        self.assertEqual(row["axial_engagement"], "not_evaluated")
        self.assertEqual(v.mate(row["id"])["mate_coverage"], v.mate_coverage)
        self.assertNotIn("solid_gap_mm", row)

    def test_zero_axial_hints_still_show_unknown_and_unread_occurrences(self):
        sample = scene()
        mates = sample["context"]["mates"]
        mates[0].update(kind="concentric", axial=None)
        mates[2].update(kind="concentric", axial={"engagement": "unknown", "solid_gap_mm": 0})
        v = view(sample)
        expected = dict(concentric=3, cannot_reach_selected_bore=0, unknown=1, not_evaluated=2)
        for result in [v.summary(), review(v), v.focus(v.paths["case-1"]), v.problems("axial_gap")]:
            coverage = result["mate_coverage"]
            self.assertEqual(coverage["axial_gap_occurrences"], 0)
            self.assertEqual(coverage["axial_coverage"], dict(all=expected, active=expected))
            self.assertIn("零提示", coverage["axial_note"])
        mates[0].update(suppressed=True, axial={"engagement": "cannot_reach_selected_bore", "solid_gap_mm": 3})
        v = view(sample)
        coverage = v.mate_coverage
        self.assertEqual(coverage["axial_gap_occurrences"], 2)
        self.assertEqual(coverage["axial_coverage"]["all"],
                         dict(concentric=3, cannot_reach_selected_bore=2, unknown=1, not_evaluated=0))
        self.assertEqual(coverage["axial_coverage"]["active"],
                         dict(concentric=1, cannot_reach_selected_bore=0, unknown=1, not_evaluated=0))
        self.assertEqual([r["active"] for r in v.problems("axial_gap")["rows"]], [False, False])
        self.assertEqual(view().mate_coverage["axial_coverage"]["all"]["concentric"], 0)

    def test_mate_reuse_counts_distinguish_skipped_groups_from_scanned_rows(self):
        for scanned, measured, group, partial, gap in [
            (0, 0, 3, 0, False), (3, 1, 0, 2, False), (2, 1, 1, 1, False),
            (3, 1, 0, 1, True), (1, 1, 1, 0, True), (2, 2, 1, 1, True),
        ]:
            with self.subTest(scanned=scanned, measured=measured, group=group, partial=partial):
                sample = scene()
                sample["context"].update(scanned_mates=scanned, measured_mates=measured,
                                         group_reused_mates=group, partial_reused_mates=partial)
                alerts = [x for x in view(sample).issues if x["kind"] == "mate_count_gap"]
                self.assertEqual(bool(alerts), gap)
        legacy = scene()
        legacy["context"].update(scanned_mates=0, measured_mates=0)
        self.assertIn("mate_count_gap", [x["kind"] for x in view(legacy).issues])

    def test_box_gap_matches_signed_overlap_on_boundary_and_diagonals(self):
        import random

        def check(a, b):
            reference = math.sqrt(sum(min(v, 0) ** 2 for v in g.signed_overlap(a, b)))
            self.assertEqual(g.gap(a, b), reference)
            self.assertEqual(g.gap(b, a), reference)

        box = [-2, -4, -6, 0, 0, 0]
        for gap in (0, -1, g.TOL, math.nextafter(g.TOL, 0), math.nextafter(g.TOL, 1)):
            check(box, [gap, -1, -1, 2, 2, 2])
        check(box, [-1, -1, -1, -1, -1, -1])
        check(box, [3, 4, 12, 4, 5, 13])
        rng = random.Random(20261226)
        for _ in range(1000):
            a = [rng.uniform(-100, 100) for _ in range(3)]
            b = [rng.uniform(-100, 100) for _ in range(3)]
            check(a + [x + rng.random() * 50 for x in a], b + [x + rng.random() * 50 for x in b])

    def test_changed_root_is_not_reusable_with_unchanged_children(self):
        data = scene()
        for section in ("files", "records"):
            data[section][0]["sha256"] = "changed"
        result = compare(view(), view(data, "b"))
        self.assertEqual(result["changed_instances"], 0)
        plan = result["cache_plan"]
        self.assertEqual(plan["mode"], "invalidate_affected")
        self.assertEqual(plan["affected_documents"], [{"file": "top.SLDASM", "config": "A"}])
        self.assertEqual(plan["dependency_scopes"], ["root"])
        self.assertIn("clashes", plan["invalidated"])

    def test_mate_ratio_and_reverse_are_evidence(self):
        first = scene()
        first["context"]["mates"][-1].update(kind="gear", numerator=3, denominator=4, reverse=False)
        for key, value in (("numerator", 5), ("denominator", 6), ("reverse", True)):
            second = copy.deepcopy(first)
            second["context"]["mates"][-1][key] = value
            result = compare(view(first), view(second, "b"), show="mates")
            self.assertEqual(result["changed_mates"], 1, key)
            self.assertEqual(result["cache_plan"]["dependency_scopes"], ["root"])
            self.assertIn({"file": "top.SLDASM", "config": "A"}, result["cache_plan"]["affected_documents"])

    def test_changed_member_invalidates_owning_assemblies(self):
        data = scene()
        for section in ("files", "records"):
            data[section][3]["sha256"] = "revision2"
        plan = compare(view(), view(data, "b"))["cache_plan"]
        self.assertEqual({d["file"] for d in plan["affected_documents"]},
                         {"arm.SLDASM", "b.SLDPRT", "top.SLDASM"})
        self.assertEqual({d["file"] for d in plan["reusable_documents"]}, {"case.SLDPRT", "w.SLDPRT"})

    def test_repeat_and_datum(self):
        v = view()
        self.assertEqual(v.counts["mate_occurrences"], 5)
        self.assertEqual(v.counts["endpoints"], {"instance": 8, "owner_reference": 2})
        self.assertEqual(v.counts["adjacent_pairs"], 3)
        self.assertTrue(v.path("arm-1", "case-1")["found"])
        self.assertFalse(v.path("arm-1", "arm-2")["found"])
        a = v.impact("arm-1/bolt-1")
        self.assertEqual((a["uses"], a["interfaces"], a["branches"]), (2, 2, 2))
        self.assertEqual(v.impact("arm-1", "occurrence")["interfaces"], 1)
        self.assertEqual(v.impact("arm-2", "occurrence")["interfaces"], 0)
        self.assertEqual(v.impact("arm-1", "occurrence", "spatial")["total"], 1)
        self.assertRaises(ValueError, v.path, "arm-1", "arm-1/bolt-1")

    def test_flexible_owner(self):
        v = view()
        m = v.focus("arm-2/bolt-1")["direct_mates"]["rows"][0]
        end = v.mate(m["id"])["entities"][0]
        self.assertEqual(end["frame"], "by_occurrence")
        self.assertEqual(end["point_mm"], [11, 1, 1])
        s = scene()
        s["context"]["mates"][0]["entities"][0].pop("definition_pose")
        self.assertNotIn("point_mm", view(s).mate(m["id"])["entities"][0])

    def test_pose_inverse(self):
        source = [0, 1, 0, -1, 0, 0, 0, 0, 1, 18, 30, -5]
        target = [1, 0, 0, 0, 0, 1, 0, 1, 0, 8, 12, 30]
        for p in ([13, 21, 2], [0, 0, 0]):
            for vector in (False, True):
                pt = g.transform(p, source, vector)
                self.assertEqual(
                    g.transform(pt, g.relative_pose(source, target), vector), g.transform(p, target, vector)
                )
        self.assertIsNone(g.relative_pose(None, target))

    def test_identity(self):
        v = view()
        self.assertRaises(ValueError, v.get, "b.SLDPRT")
        self.assertRaises(ValueError, v.get, "bolt-1")
        self.assertRaises(ValueError, v.get, view(digest="b").get("arm-1").id)
        for name in ["arm-1/bolt-1", "Arm-1/BOLT-1"]:
            s = scene()
            s["context"]["instances"][4]["name"] = name
            self.assertRaises(ValueError, view, s)
        s = scene()
        s["context"]["instances"][1]["parent"] = "arm-2"
        self.assertRaises(ValueError, view, s)

    def test_mismatch_is_not_a_link(self):
        for key, value in [
            ("config", "other"),
            ("file", "unknown.SLDPRT"),
            ("component", None),
            ("component", "arm-2/bolt-1"),
        ]:
            s = scene()
            s["context"]["mates"][0]["entities"][0][key] = value
            v = view(s)
            self.assertEqual(v.counts["invalid_links"], 2)
            self.assertFalse(v.path("arm-1/bolt-1", "arm-1/wall-1")["found"])

    def test_inactive_mate(self):
        for change in ({"error": 51}, {"suppressed": True}, {"warning": True}, {"error": None}):
            s = scene()
            s["context"]["mates"][2].update(change)
            v = view(s)
            self.assertFalse(v.path("arm-1", "case-1")["found"])
            self.assertEqual(v.impact("arm-1", "occurrence", "excluded")["total"], 1)

    def test_sketch_vs_mobility(self):
        s = scene()
        v = view(s)
        self.assertEqual(v.audit["sketch_gate"], "observed_3")
        self.assertEqual(v.counts["mobility_review"], 1)
        s["records"][0]["sketches"][0]["fixed"] = 1
        self.assertEqual(view(s).audit["sketch_gate"], "review")
        s["records"][0]["sketches"][0]["status"] = None
        self.assertEqual(view(s).audit["sketch_gate"], "blocked")
        s["records"][0]["sketches"].clear()
        self.assertEqual(view(s).audit["sketch_gate"], "unverified")
        s["scopes"]["all_loaded"] = False
        self.assertRaises(ValueError, view, s)

    def test_spatial_and_limits(self):
        v = view()
        self.assertEqual(v.find("wall", kind="hidden")["total"], 1)
        self.assertEqual(candidates(v)["total"], 3)
        self.assertEqual(candidates(v, "arm-1", "case-1")["total"], 1)
        self.assertEqual(candidates(v, "arm-2", "case-1")["total"], 0)
        self.assertRaises(ValueError, candidates, v, "arm-1", "arm-1/bolt-1")
        self.assertEqual(v.nearby(box_mm=[1, 1, 1, 1, 1, 1])["total"], 1)
        self.assertEqual(v.nearby("arm-1/bolt-1", within_mm=2)["total"], 2)
        self.assertRaises(ValueError, v.nearby, "case-1", [0, 0, 0, 4, 4, 4])
        self.assertRaises(ValueError, v.nearby, box_mm=[1, 0, 0, -1, 0, 0])
        self.assertRaises(ValueError, v.nearby, "case-1", within_mm=math.nan)
        self.assertRaises(ValueError, v.find, limit=41)
        self.assertRaises(ValueError, v.find, offset=-1)
        self.assertEqual(page([1, 2], 0, 1)["next_offset"], 1)
        self.assertIsNone(page([1, 2], 1, 1)["next_offset"])
        self.assertEqual(v.find("arm", kind="assembly")["total"], 2)

    def test_uncertain_extent(self):
        for broken in (
            {"checked_solids": 0},
            {"copy_box_mm": None},
            {"box_mm": None},
            {"max_delta_mm": 1},
            {"copy_box_mm": [0, 0, 0, 1, 1, 1]},
        ):
            s = scene()
            s["context"]["instances"][1]["space"].update(broken)
            v = view(s)
            self.assertEqual(v.root.measured, 4)
            self.assertEqual(v.get("arm-1").gap, "partial_subtree")
            self.assertRaises(ValueError, v.nearby, "arm-1")
            self.assertEqual(v.nearby("arm-1/wall-1")["unmeasured"], 1)
            self.assertEqual(candidates(v)["unknown_parts"], 1)

    def test_local_coverage_keeps_scan_and_local_evidence_separate(self):
        v = view(scene())
        result = candidates(v, limit=1, coverage="unmeasured")
        self.assertEqual(result["coverage_counts"]["unmeasured"], 3)
        self.assertEqual(result["next_offset"], 1)
        self.assertGreater(result["all_box_pairs"], result["total"])
        self.assertFalse(result["whole_scan_measured"])
        self.assertIsNone(result["scan_without_local"])
        with self.assertRaisesRegex(ValueError, "没有整装扫描"):
            candidates(v, scan_only=True)
        keys = [(r["a"]["id"], r["b"]["id"]) for r in candidates(v)["rows"]]
        v.scan = {"job": "scan"}
        v.detected[keys[0]] = {"job": "scan", "overlap_mm3": 1}
        v.pairs[keys[1]] = dict(status="unknown", reasons=["boolean_status"])
        v.pairs[keys[2]] = dict(status="overlap", whole_scan={"status":"not_reported"})
        one = candidates(v, coverage="unmeasured")
        self.assertTrue(one["whole_scan_measured"])
        self.assertEqual(one["coverage_counts"],
                         dict(unmeasured=1, blocked=0, unknown=1, review=1, classified=0))
        self.assertEqual(one["rows"][0]["scan_hit"]["overlap_mm3"], 1)
        self.assertEqual(one["scan_without_local"], 1)
        self.assertEqual(candidates(v, scan_only=True)["rows"], one["rows"])
        self.assertEqual(candidates(v, scan_only=True, coverage="blocked")["total"], 0)
        with self.assertRaises(ValueError):
            candidates(v, scan_only=True, coverage="unknown")
        self.assertIsNone(one["rows"][0]["local"])
        self.assertEqual(candidates(v, coverage="review")["total"], 1)
        self.assertEqual(candidates(v, coverage="unknown", offset=1)["rows"], [])
        v.pairs[keys[2]]["whole_scan"] = {"status":"positive_but_conflicting_volume"}
        self.assertEqual(candidates(v, coverage="review")["total"], 1)
        v.pairs[keys[2]]["whole_scan"] = {"status":"overlap"}
        self.assertEqual(candidates(v, coverage="classified")["total"], 1)
        v.pairs[keys[2]] = dict(status="unknown", reasons=["local_only_positive"],
                                local_evidence={"status":"overlap"})
        self.assertEqual(candidates(v, coverage="review")["total"], 1)
        self.assertEqual(candidates(v, coverage="unknown")["total"], 1)
        with self.assertRaises(ValueError):
            candidates(v, coverage="missing")

    def test_coverage_filters_after_scope_and_before_page(self):
        v = view(scene())
        v.graph.clear()
        self.assertEqual(sum(candidates(v, direct=True)["coverage_counts"].values()), 0)
        v.get("arm-1/bolt-1").space["solids"] = 257
        blocked = candidates(v, coverage="blocked")
        self.assertEqual(blocked["total"], 1)
        self.assertEqual(blocked["rows"][0]["blocked_reason"], "body_pair_limit")
        self.assertEqual(candidates(v, scope="arm-2", coverage="unmeasured")["total"], 1)
        self.assertEqual(candidates(v, scope="arm-1", other="case-1",
                                    coverage="unmeasured")["total"], 1)
        v.rebuilt = False
        self.assertEqual(candidates(v, coverage="unmeasured")["total"], 0)
        self.assertEqual(candidates(v, coverage="blocked")["total"], 3)

    def test_candidate_only(self):
        s = scene()
        obj = s["context"]["instances"][1]["space"]
        obj.update(sw_box_mm=[-1, 0, 0, 3, 2, 2], copy_box_mm=[0, 0, 0, 1, 2, 2], max_delta_mm=1)
        v = view(s)
        n = v.get("arm-1/bolt-1")
        self.assertIsNone(n.box)
        self.assertTrue(n.screen_box)
        self.assertEqual(candidates(v)["candidate_only"], 1)
        self.assertEqual(candidates(v, coverage="blocked")["rows"][0]["blocked_reason"],
                         "unverified_geometry")
        self.assertEqual(v.root.measured, 4)
        query = v.nearby(n.id)
        self.assertTrue(query["query_candidate_only"])
        self.assertIsNone(query["rows"][0]["box_gap_lower_mm"])
        self.assertTrue(query["rows"][0]["candidate_only"])
        self.assertEqual(v.get("arm-1").gap, "partial_subtree")

    def test_diff(self):
        s = scene()
        v = view(copy.deepcopy(s))
        self.assertEqual(compare(v, view(copy.deepcopy(s)))["changed_instances"], 0)
        s["files"][3]["sha256"] = "other"
        s["context"]["mates"][0]["error"] = 51
        new = view(s, "b")
        self.assertEqual(compare(v, new)["counts"]["file_bytes"], 2)
        self.assertEqual(compare(v, new)["changed_mates"], 2)
        self.assertFalse(compare(v, new)["overlap_comparison"]["both_measured"])
        key = pair_key(v.get("arm-1/bolt-1").id, v.get("arm-1/wall-1").id)
        v.scan = new.scan = {"missing_poses": 0}
        v.clashes[key] = {"overlap_mm3": 0.42}
        self.assertEqual(compare(v, new, "overlaps")["rows"][0]["change"], "no_longer_reported")
        v.uncertain = [{"ids": key}]
        self.assertFalse(compare(v, new, "overlaps")["overlap_comparison"]["comparable_all"])
        self.assertEqual(compare(v, new, "overlaps")["total"], 0)

    def test_grouping(self):
        v = view()
        r = review(v)
        self.assertEqual(r["total"], 3)
        self.assertEqual(sum(x["parts"] for x in r["rows"]), 5)
        self.assertEqual(r["boundary"]["active_mates"], 1)
        self.assertEqual(r["boundary"]["candidates"], 1)
        self.assertEqual(sum(x.get("candidates", 0) for x in r["rows"]), 2)
        self.assertEqual(r["internal_pairs"]["candidate"], 2)
        a = review(v, "arm-1")
        self.assertEqual(a["uses"], 2)
        self.assertEqual(a["rows"][0]["name"], "case.SLDPRT")
        self.assertEqual(a["rows"][0]["positions"], 1)
        self.assertEqual(review(v, "arm-2", "occurrence")["total"], 0)
        b = review(v, "arm-1/bolt-1", "config")
        self.assertEqual(b["total"], 1)
        self.assertEqual(b["rows"][0]["positions"], 2)
        self.assertEqual(b["boundary"]["candidates"], 2)
        self.assertEqual(review(v, "arm-2/wall-1", "occurrence")["boundary"]["datum_only"], 1)
        self.assertRaises(ValueError, review, v, "root", "bad")

    def test_measurement_conflicts(self):
        bad = dict(status="unknown", reasons=["inconclusive"], distance_mm=0)
        self.assertTrue(equivalent(bad, bad))
        self.assertFalse(equivalent(bad, bad | dict(distance_mm=1.0)))
        self.assertFalse(equivalent(bad, bad | dict(reasons=["unavailable"])))
        self.assertFalse(equivalent(bad, bad | dict(distance_mm=None)))
        v = view()
        pair = pair_key(v.get("arm-1/wall-1").id, v.get("case-1").id)
        v.pairs[pair] = bad
        v.uncertain.append(dict(ids=pair, scope="cross"))
        self.assertEqual(review(v)["boundary"]["scan_unresolved"], 1)
        self.assertEqual(review(v, "case-1")["rows"][0]["local"], {"unknown": 1})
        v.detected[pair] = {"volume_status": "positive_but_conflicting_volume"}
        self.assertEqual(review(v, "case-1")["boundary"]["volume_disputed"], 1)
        self.assertNotIn("scan_unresolved", review(v)["boundary"])

    def test_finite_cylinders(self):
        node = view().get("arm-2/bolt-1")
        row = dict(start=[0, 1, 1], end=[2, 1, 1], inner=True, d=2.0, body=0, face=5)
        bore = cylinder(row, node)
        self.assertEqual(bore["center_mm"], [11, 1, 1])
        self.assertIsNone(cylinder(row | dict(d=3.0), node))
        shaft = cylinder(row | dict(inner=False, d=1.8), node)
        test = fit_values(bore, shaft, 1.0)
        self.assertEqual(test["geometry"], "radial_clearance")
        self.assertAlmostEqual(test["radial_gap_mm"], 0.1)
        self.assertAlmostEqual(test["axial_overlap_mm"], 2)
        self.assertEqual(test["outer_interval_mm"], [0.0, 2.0])
        self.assertEqual(test["bore_interval_mm"], [0.0, 2.0])
        self.assertIsNone(fit_values(bore, shaft, 0.05))
        eccentric = shaft | dict(axis=[-1, 0, 0], length_mm=3.0, rims_mm=[[14, 1.3, 1], [11, 1.3, 1]])
        test = fit_values(bore, eccentric, 1.0)
        self.assertEqual(test["geometry"], "radial_excess")
        self.assertAlmostEqual(test["radial_gap_mm"], -0.2)
        self.assertAlmostEqual(test["axial_coverage_of_bore"], 0.5)
        self.assertEqual(test["outer_interval_mm"], [2.0, 3.0])
        for rims in ([[12, 1, 1], [14, 1, 1]], [[22, 1, 1], [24, 1, 1]], [[10, 2, 1], [12, 2, 1]]):
            self.assertIsNone(fit_values(bore, shaft | dict(rims_mm=rims), 1.0))
        self.assertIsNone(fit_values(bore, shaft | dict(axis=[0, 1, 0]), 1.0))

    def test_display_mesh_guard(self):
        import base64, gzip, hashlib, struct

        raw = struct.pack("<9f", 0, 0, 0, 1, 0, 0, 0, 1, 0)
        key = hashlib.sha256(raw).hexdigest()
        blob = base64.b64encode(gzip.compress(raw)).decode()
        self.assertEqual(triangle_data(key, blob)[1, 0], 1000)
        self.assertRaises(ValueError, triangle_data, "wrong", blob)
        self.assertRaises(ValueError, triangle_data, key, base64.b64encode(gzip.compress(raw) * 2).decode())

    def test_exact_file_and_configuration_filters(self):
        v = view()
        self.assertEqual(v.find(file="b.sldprt")["total"], 2)
        self.assertEqual(v.find(text="arm-1", file="B.SLDPRT", config="A")["total"], 1)
        self.assertEqual(v.find(parent="arm-2", file="b.SLDPRT", direct=True)["total"], 1)
        self.assertEqual(v.find(file="b.SLDPRT", kind="assembly")["total"], 0)
        self.assertEqual(v.find(config="a")["total"], 0)
        self.assertNotIn("filters", v.find("wall"))
        for args in (dict(file=""), dict(config="  "), dict(config=True), dict(file=5)):
            with self.assertRaises(ValueError):
                v.find(**args)
        a,b,c = (v.get(p) for p in ("arm-1/bolt-1", "arm-2/bolt-1", "case-1"))
        for node, name in ((a, "x/8.SLDPRT"), (b, "y/8.SLDPRT"), (c, "y/18.SLDPRT")):
            node.row["file"] = name
            node.search = name.lower()
        self.assertEqual(v.find("8.SLDPRT")["total"], 3)
        page = v.find(file="8.SLDPRT", limit=1)
        self.assertEqual(page["total"], 2)
        self.assertEqual(page["filters"]["file_count"], 2)
        self.assertEqual(page["filters"]["files"], ["x/8.SLDPRT", "y/8.SLDPRT"])
        self.assertEqual(v.find(file=r"Y\8.sldprt")["rows"][0]["id"], b.id)
        self.assertEqual(v.find(file="y/8.SLDPRT",config="a")["total"], 0)
        self.assertEqual(v.find(file="8")["total"], 0)

    def test_file_filter_cli_and_server(self):
        import portal
        import server6
        from unittest.mock import patch

        v = view()
        with patch.object(server6, "opened", return_value=v):
            cmd = portal.main(["asm", "find", "sample", "--file", "b.SLDPRT", "--config", "A"])
            api = server6.assembly_find("sample", file="b.SLDPRT", config="A")
            self.assertEqual(cmd, api)
            self.assertEqual(api["total"], 2)
            self.assertEqual(api["filters"]["document_config_count"], 1)

    def test_solid_evidence(self):
        v = view()
        a = v.get("arm-1/bolt-1")
        b = v.get("arm-1/wall-1")
        witness = dict(
            body_counts=[1, 1],
            checks=[dict(hit=False, boolean_status=0, intersection_mm3=[], boolean_mm3=[])],
            distance_mm=0.0,
            point_a_mm=[2, 1, 1],
            point_b_mm=[2, 1, 1],
        )

        def state(row, ok=True):
            return solid_pair(row, a, b, "t", ok)["status"]

        self.assertEqual(state(witness), "zero_within_tolerance")
        self.assertEqual(state(witness, False), "unknown")
        for bad in (
            {"distance_mm": float("inf")},
            {"point_a_mm": [20, 1, 1]},
            {"checks": []},
            {"body_counts": [2, 1]},
            {"distance_mm": -1},
            {"distance_error": {}},
            {"pair_error": {}},
        ):
            self.assertEqual(state(witness | bad), "unknown")
        witness["checks"][0].update(hit=True, intersection_mm3=[1], boolean_mm3=[2])
        self.assertEqual(state(witness), "unknown")
        edge = copy.deepcopy(witness)
        edge["checks"][0].update(intersection_mm3=[], boolean_mm3=[])
        uncertain = solid_pair(edge, a, b, "t", True)
        self.assertEqual(uncertain["status"], "unknown")
        self.assertEqual(uncertain["distance_mm"], 0)
        self.assertIn("hit_without_solid", uncertain["reasons"])
        witness["checks"][0]["boolean_mm3"] = [1]
        # A zero-volume box intersection cannot contain positive solid volume.
        self.assertEqual(state(witness), "unknown")
        b.box[0] = 1.0
        self.assertEqual(state(witness), "overlap")
        opposed = witness | dict(distance_mm=0.5, point_a_mm=[1.5, 1.0, 1.0])
        conflict = solid_pair(opposed, a, b, "t", True)
        self.assertEqual(conflict["status"], "unknown")
        self.assertIsNone(conflict["distance_mm"])
        self.assertEqual(conflict["conflicting_observations"]["closest_mm"], 0.5)
        self.assertEqual(conflict["conflicting_observations"]["boolean_sum_mm3"], 1.0)
        witness["checks"][0]["boolean_status"] = 5
        self.assertEqual(state(witness), "unknown")


if __name__ == "__main__":
    unittest.main()
