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
        feature = dict(name="s", kind="ProfileFeature", id=4)
        records.append(
            dict(
                d,
                features=[feature],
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

    def test_candidate_only(self):
        s = scene()
        obj = s["context"]["instances"][1]["space"]
        obj.update(sw_box_mm=[-1, 0, 0, 3, 2, 2], copy_box_mm=[0, 0, 0, 1, 2, 2], max_delta_mm=1)
        v = view(s)
        n = v.get("arm-1/bolt-1")
        self.assertIsNone(n.box)
        self.assertTrue(n.screen_box)
        self.assertEqual(candidates(v)["candidate_only"], 1)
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
