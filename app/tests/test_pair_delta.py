"""Cross-snapshot pair reports must preserve unknowns and coverage differences."""

from pathlib import Path
import sys
import unittest
from unittest.mock import patch

APP = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(APP), str(APP / "tests")]
import delta6
import portal
import server6
from perception import pair_key
from test_map import view

A, B, C, D = "arm-1/bolt-1", "case-1", "arm-2/bolt-1", "arm-2/wall-1"


def add(v, x, y, status="separated", distance=1.0, volume=0.0, scan=None):
    key = pair_key(v.get(x).id, v.get(y).id)
    row = dict(
        a=key[0],
        b=key[1],
        job="probe",
        status=status,
        distance_mm=distance,
        overlap_mm3=volume,
    )
    if scan:
        row["whole_scan"] = dict(status=scan, job="full", overlap_mm3=None)
    if status == "unknown":
        row["reasons"] = ["boolean_status"]
    v.pairs[key] = row
    return key


class PairDelta(unittest.TestCase):
    def setUp(self):
        self.a, self.b = view(), view(digest="b")

    def test_excluded_combines_regions_and_reasons_without_assigning_a_volume(self):
        a, b = self.a, self.b
        a.scan, b.scan = (
            dict(missing_poses=0, job="s1"),
            dict(missing_poses=0, job="s2"),
        )
        ids = pair_key(a.get(A).id, a.get(B).id)
        a.uncertain = [
            dict(ids=ids, reasons=["x", "y"], body_mm3=3),
            dict(ids=ids, reasons=["x"]),
        ]
        b.uncertain = [dict(ids=[b.get(B).id, b.get(A).id], reasons=["x"])]
        r = delta6.compare(a, b, "excluded")
        self.assertEqual(r["total"], 1)
        m = r["overlap_comparison"]
        self.assertEqual(m["excluded_keys"], 1)
        self.assertEqual(m["excluded_by_scope"], {"cross": 1})
        self.assertEqual(m["excluded_by_reason"], {"x": 1, "y": 1})
        row = r["rows"][0]
        self.assertEqual(row["paths"], sorted((A, B)))
        self.assertEqual(row["before"]["uncertain_entries"], 2)
        self.assertEqual(row["before"]["reasons"], ["x", "y"])
        self.assertEqual(row["after"]["job"], "s2")
        self.assertIsNone(row["delta_mm3"])
        self.assertIsNone(row["before"]["positive_mm3"])
        self.assertEqual(delta6.compare(a, b, "overlaps")["total"], 0)
        self.assertEqual(r["cache_plan"], delta6.compare(a, b)["cache_plan"])

    def test_excluded_missing_pose_no_synthetic_zero(self):
        a, b = self.a, self.b
        a.scan, b.scan = dict(missing_poses=0), dict(missing_poses=1)
        a.clashes[pair_key(a.get(A).id, a.get(B).id)] = {"overlap_mm3": 0.5}
        b.missing_scan_poses = {A}
        ab = delta6.compare(a, b, "excluded")["rows"][0]
        ba = delta6.compare(b, a, "excluded")["rows"][0]
        self.assertEqual(ab["before"]["positive_mm3"], 0.5)
        self.assertEqual(ab["after"]["reasons"], ["missing_scan_pose"])
        self.assertIsNone(ab["after"]["positive_mm3"])
        self.assertEqual(ab["before"], ba["after"])
        self.assertEqual(ab["after"], ba["before"])
        del b.missing_scan_poses
        self.assertIn(
            "unlocated_pose_gap",
            delta6.compare(a, b, "excluded")["rows"][0]["after"]["reasons"],
        )

    def test_empty_exclusions_are_not_proof_of_coverage(self):
        a, b = self.a, self.b
        self.assertFalse(
            delta6.compare(a, b, "excluded")["overlap_comparison"]["both_measured"]
        )
        a.scan = b.scan = dict(missing_poses=1)
        r = delta6.compare(a, b, "excluded")
        self.assertEqual(r["total"], 0)
        self.assertFalse(r["overlap_comparison"]["comparable_all"])
        self.assertEqual(
            r["overlap_comparison"]["missing_poses"], {"before": 1, "after": 1}
        )

    def test_excluded_cli_paging_distinguishes_within_and_unassigned(self):
        a, b = self.a, self.b
        a.scan = b.scan = dict(missing_poses=0)
        t = a.get(A).id
        a.uncertain = [dict(ids=(t, t)), dict(ids=()), dict(ids=(t, t))]
        with patch.object(server6, "opened", side_effect=lambda j: {"a": a, "b": b}[j]):
            first = server6.assembly_diff("a", "b", "excluded", 0, 1)
            second = server6.assembly_diff("a", "b", "excluded", 1, 1)
            cli = portal.main(
                ["asm", "diff", "a", "b", "--show", "excluded", "--limit", "1"]
            )
        self.assertEqual(first, cli)
        self.assertEqual(first["next_offset"], 1)
        self.assertIsNone(second["next_offset"])
        self.assertEqual(first["overlap_comparison"], second["overlap_comparison"])
        self.assertEqual(
            first["overlap_comparison"]["excluded_by_scope"],
            {"within": 1, "unassigned": 1},
        )
        self.assertEqual(first["rows"][0]["paths"], [])
        self.assertEqual(second["rows"][0]["paths"], [A, A])
        self.assertEqual(second["rows"][0]["before"]["uncertain_entries"], 2)

    def test_missing_position_is_not_a_disappearing_report(self):
        a, b = self.a, self.b
        a.scan, b.scan = dict(missing_poses=0), dict(missing_poses=1)
        b.missing_scan_poses = {A}
        for x, y in ((A, B), (C, D)):
            a.clashes[pair_key(a.get(x).id, a.get(y).id)] = {"overlap_mm3": 1.0}
        for x, y, kind in ((a, b, "no_longer_reported"), (b, a, "new_report")):
            meta, rows = delta6.overlaps(x, y)
            self.assertEqual([r["pair"] for r in rows], [tuple(sorted((C, D)))])
            self.assertEqual(rows[0]["change"], kind)
            self.assertEqual(meta["excluded_keys"], 1)
            self.assertFalse(meta["comparable_all"])
        del b.missing_scan_poses
        self.assertEqual(delta6.overlaps(a, b)[1], [])

    def test_positive_report_below_volume_tolerance_remains_visible(self):
        a, b = self.a, self.b
        a.scan = b.scan = dict(missing_poses=0)
        a.clashes[pair_key(a.get(A).id, a.get(B).id)] = {"overlap_mm3": 1e-8}
        meta, rows = delta6.overlaps(a, b)
        self.assertEqual(meta["changes"], 1)
        self.assertEqual(rows[0]["change"], "no_longer_reported")
        b.clashes[pair_key(b.get(A).id, b.get(B).id)] = {"overlap_mm3": 2e-8}
        self.assertFalse(delta6.overlaps(a, b)[1])

    def test_cli_mcp_and_coverage(self):
        a, b = self.a, self.b
        add(a, A, B)
        add(b, B, A, distance=1.4)
        add(a, C, B)
        add(b, D, B)
        add(a, A, C)
        add(b, A, C, distance=1.000001)
        with patch.object(server6, "opened", side_effect=lambda j: {"a": a, "b": b}[j]):
            cli = portal.main(
                ["asm", "diff", "a", "b", "--show", "pairs", "--limit", "2"]
            )
            first = server6.assembly_diff("a", "b", "pairs", 0, 2)
            self.assertEqual(cli, first)
            last = server6.assembly_diff("a", "b", "pairs", 2, 2)
        self.assertEqual(first["pair_comparison"], last["pair_comparison"])
        self.assertEqual(
            (first["total"], first["next_offset"], last["next_offset"]), (3, 2, None)
        )
        rows = {r["change"]: r for r in first["rows"] + last["rows"]}
        self.assertAlmostEqual(rows["changed"]["local_delta_mm"], 0.4)
        self.assertIsNone(rows["before_only"]["after"])
        self.assertIsNone(rows["after_only"]["before"])
        self.assertIsNone(rows["before_only"]["local_delta_mm3"])
        stats = first["pair_comparison"]
        self.assertEqual(
            (stats["before"], stats["after"], stats["common"], stats["equivalent"]),
            (3, 3, 2, 1),
        )
        self.assertEqual(first["cache_plan"], delta6.compare(a, b)["cache_plan"])

    def test_unknowns_conflicts_and_replaced_references(self):
        a, b = self.a, self.b
        add(a, A, B, "unknown", None, None)
        add(b, A, B, "unknown", None, None)
        add(a, C, B, "overlap", 0.0, 3.0, "positive_but_conflicting_volume")
        add(b, C, B, "overlap", 0.0, 3.0, "overlap")
        add(a, A, D)
        add(b, A, D)
        b.get(D).row["file"] = "different.sldprt"
        meta, items = delta6.pair_changes(a, b)
        self.assertEqual(meta["equivalent"], 0)
        rows = {r["change"]: r for r in items}
        self.assertEqual(set(rows), {"unknown", "scan_review", "reference_changed"})
        self.assertEqual(rows["unknown"]["before"]["reasons"], ["boolean_status"])
        self.assertEqual(
            rows["scan_review"]["before"]["whole_scan"]["status"],
            "positive_but_conflicting_volume",
        )
        self.assertTrue(all(r["local_delta_mm3"] is None for r in items))

    def test_scan_cannot_mask_different_local_measurements(self):
        a, b = self.a, self.b
        for v, volume in ((a, 0.2), (b, 0.5)):
            k = add(v, A, C, "overlap", 0.0, volume)
            v.pairs[k] = dict(
                a=k[0],
                b=k[1],
                job="probe",
                status="unknown",
                reasons=["local_only_positive"],
                local_evidence=v.pairs[k],
                whole_scan=dict(status="review", job="full", overlap_mm3=None),
            )
        meta, rows = delta6.pair_changes(a, b)
        self.assertEqual(
            (meta["matching_status"], meta["matching_readings"], meta["scan_review"]),
            (1, 0, 1),
        )
        self.assertEqual(rows[0]["before"]["local_evidence"]["overlap_mm3"], 0.2)
        self.assertIsNone(rows[0]["local_delta_mm3"])

    def test_small_positive_values_survive_cli_presentation(self):
        a, b = self.a, self.b
        a.scan = b.scan = dict(missing_poses=0)
        k = add(a, A, B, "overlap", 0.0, 1e-12)
        add(b, A, B, "zero_within_tolerance", 0.0, 0.0)
        a.clashes[k] = {"overlap_mm3": 1e-12}
        report = delta6.compare(a, b, "overlaps")["rows"][0]
        self.assertEqual(report["before_mm3"], 1e-12)
        self.assertEqual(report["delta_mm3"], -1e-12)
        pair = delta6.compare(a, b, "pairs")["rows"][0]
        self.assertEqual(pair["before"]["overlap_mm3"], 1e-12)
        self.assertEqual(pair["local_delta_mm3"], -1e-12)

    def test_default_overview_keeps_unknown_pairs_and_instance_count_separate(self):
        a, b = self.a, self.b
        self.assertNotIn("pair_comparison", delta6.compare(a, b))
        add(a, A, B, "unknown", 0.0, None)
        add(b, A, B, "unknown", 3e-6, None)
        overview = delta6.compare(a, b)
        data = delta6.compare(a, b, "pairs")
        stats = overview["pair_comparison"]
        self.assertEqual(stats, data["pair_comparison"])
        self.assertEqual(stats["listed"], data["total"])
        self.assertEqual((stats["unknown"], stats["matching_readings"]), (1, 1))
        self.assertEqual(overview["total"], overview["changed_instances"])
        self.assertEqual(stats["distance_abs_mm"], 0.0001)
        self.assertEqual(stats["volume_abs_mm3"], 1e-6)
        self.assertEqual(stats["volume_relative"], 1e-6)

    def test_one_sided_measurements_appear_on_default_page(self):
        add(self.b, A, B)
        doc = delta6.compare(self.a, self.b)
        self.assertEqual(doc["pair_comparison"]["after_only"], 1)
        self.assertFalse(doc["pair_comparison"]["both_measured"])
        self.assertNotIn("pair_comparison", delta6.compare(self.a, self.b, "mates"))

    def test_unknown_is_not_reusable_as_a_measured_result(self):
        a, b = self.a, self.b
        for side in (a, b):
            add(side, A, B, "unknown", None, None)
        plans = [
            delta6.compare(a, b, tab)["cache_plan"]
            for tab in ("instances", "pairs", "overlaps", "mates", "references")
        ]
        self.assertTrue(all(x == plans[0] for x in plans))
        self.assertEqual(plans[0]["mode"], "invalidate_affected")
        self.assertEqual(plans[0]["invalidated"], ["pairs"])
        self.assertEqual(plans[0]["reasons"], ["pair_unknown"])
        self.assertFalse(plans[0]["affected_documents"])
        self.assertEqual(len(plans[0]["reusable_documents"]), len(a.docs))
        with patch.object(server6, "opened", side_effect=[a, b]):
            doc = server6.assembly_invalidate("a", "b")
        self.assertEqual(doc["pair_comparison"]["unknown"], 1)
        self.assertEqual(doc["cache_plan"], plans[0])

    def test_known_change_and_coverage_preserve_document_cache(self):
        a, b = self.a, self.b
        add(a, A, B)
        for x, y in ((a, b), (b, a)):
            info = delta6.compare(x, y)["cache_plan"]
            self.assertEqual(info["invalidated"], ["pairs"])
            self.assertEqual(info["reasons"], ["pair_coverage_changed"])
        add(b, A, B, distance=1.0000002)
        self.assertEqual(delta6.compare(a, b)["cache_plan"]["mode"], "reuse_unchanged")
        add(b, A, B, distance=1.5)
        diff = delta6.compare(a, b)["cache_plan"]
        self.assertEqual(diff["invalidated"], ["pairs"])
        self.assertEqual(diff["reasons"], ["pair_changes"])

    def test_scan_coverage_and_dispute_are_not_reusable(self):
        a, b = self.a, self.b
        a.scan = {"missing_poses": 0}
        for x, y in ((a, b), (b, a)):
            plan = delta6.compare(x, y)["cache_plan"]
            self.assertEqual(plan["invalidated"], ["clashes"])
            self.assertEqual(plan["reasons"], ["overlap_coverage_changed"])
        b.scan = {"missing_poses": 0}
        add(a, A, B, "overlap", 0, 3.0, "positive_but_conflicting_volume")
        add(b, A, B, "overlap", 0, 3.0, "overlap")
        plan = delta6.compare(a, b)["cache_plan"]
        self.assertEqual(plan["invalidated"], ["pairs", "clashes"])
        self.assertEqual(plan["reasons"], ["pair_scan_review"])

    def test_unmeasured_and_changed_status(self):
        a, b = self.a, self.b
        meta, rows = delta6.pair_changes(a, b)
        self.assertFalse(meta["both_measured"])
        self.assertEqual(rows, [])
        add(a, A, B)
        add(b, A, B, "overlap", 0.0, 0.5)
        meta, rows = delta6.pair_changes(a, b)
        self.assertTrue(meta["both_measured"])
        self.assertEqual(rows[0]["change"], "changed")
        self.assertEqual(rows[0]["local_delta_mm"], -1)
        self.assertEqual(rows[0]["local_delta_mm3"], 0.5)


if __name__ == "__main__":
    unittest.main()
