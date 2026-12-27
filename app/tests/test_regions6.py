"""Region-level evidence is distinct from the aggregate interference volume."""

from pathlib import Path
import sys
import unittest
from unittest.mock import patch

APP = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(APP), str(APP / "tests")]
import portal
import server6
import clash6
import scan
from test_map import view


class InterferenceRegions(unittest.TestCase):
    def setUp(self):
        self.v = view()
        self.a = "arm-1/bolt-1"
        self.b = "case-1"
        self.c = "arm-2/bolt-1"
        self.names = [self.a, self.b]
        self.hit = dict(
            names=self.names,
            possible=False,
            ignored=False,
            reported=1.2e-9,
            body_mm3=1.2,
            centroid_mm=[2.0, 0.0, 3.0],
        )

    def apply(self, rows):
        v = self.v
        report = dict(
            hits=rows,
            count=len(rows),
            components=[dict(name=n) for n in [self.a, self.b, self.c]],
        )
        reasons = []
        legacy = scan.validated_hits(report)
        self.assertEqual(scan.validated_hits(report, region_reasons=reasons), legacy)
        v.scan = dict(job="whole", reported_regions=len(rows))
        v.regions = clash6.region_rows(v, rows, reasons)
        return v

    def test_cli_filter_and_paging(self):
        v = self.apply(
            [
                self.hit,
                dict(self.hit, names=[self.c, self.b]),
                dict(self.hit, names=self.names[::-1]),
            ]
        )
        with patch.object(server6, "opened", return_value=v):
            q = [
                "asm",
                "clashes",
                "case",
                "--regions",
                "--instance",
                "arm-1",
                "--other",
                self.b,
                "--limit",
                "1",
            ]
            first = portal.main(q)
            second = portal.main(q + ["--offset", "1"])
            self.assertEqual(
                (first["total"], first["next_offset"], second["next_offset"]),
                (2, 1, None),
            )
            self.assertEqual(
                [part["rows"][0]["index"] for part in (first, second)], [0, 2]
            )
            self.assertEqual(first["rows"][0]["centroid_mm"], [2, 0, 3])
            self.assertEqual(first["rows"][0]["reported_mm3"], 1.2)
            self.assertEqual(second["rows"][0]["names"], self.names[::-1])
            first["rows"][0]["centroid_mm"][0] = 99
            reverse = server6.assembly_clashes(
                "case", instance=self.b, regions=True, other="arm-1"
            )
            self.assertEqual(reverse["rows"][0]["centroid_mm"], [2, 0, 3])
            self.assertNotIn("regions", server6.assembly_clashes("case"))

    def test_same_occurrence_unknowns_and_disputed_numbers(self):
        v = self.apply(
            [
                dict(self.hit, reported=4e-9),
                dict(self.hit, names=[self.c, self.c]),
                dict(self.hit, names=[self.c]),
                dict(self.hit, names=[]),
            ]
        )
        report = clash6.show(v, regions=True)
        row = report["rows"][0]
        self.assertEqual((row["reported_mm3"], row["body_mm3"]), (4.0, 1.2))
        self.assertEqual(row["reasons"], ["volume_disagreement"])
        self.assertEqual(report["total"], 4)
        self.assertEqual(clash6.show(v, scope="within", regions=True)["total"], 1)
        self.assertEqual(clash6.show(v, scope="cross", regions=True)["total"], 1)
        self.assertEqual(clash6.show(v, instance="arm-2", regions=True)["total"], 2)
        self.assertEqual(report["rows"][-1]["scope"], "unassigned")

    def test_invalid_centroid_not_zero_and_unsuitable_as_witness(self):
        rows = [
            dict(self.hit, centroid_mm=x)
            for x in (None, [1, 2], [0, 0, False], [1, float("nan"), 3])
        ]
        rows += [
            dict(self.hit, body_mm3=float("inf"), reported=float("nan"), possible=True)
        ]
        v = self.apply(rows)
        report = clash6.show(v, regions=True)
        self.assertTrue(all(r["centroid_mm"] is None for r in report["rows"][:4]))
        self.assertIsNone(report["rows"][4]["reported_mm3"])
        self.assertIsNone(report["rows"][4]["body_mm3"])
        self.assertIn("possible_or_ignored", report["rows"][4]["reasons"])
        self.assertIn("missing_or_invalid_volume", report["rows"][4]["reasons"])

    def test_summary_covers_all_pages_and_handles_conflicts(self):
        v = self.apply(
            [
                self.hit,
                dict(self.hit, names=self.names[::-1]),
                dict(self.hit, names=[self.c, self.c]),
                dict(self.hit, names=[self.c, self.b], reported=4e-9),
            ]
        )
        ids = tuple(sorted(v.get(k).id for k in self.names))
        v.detected[ids] = dict(overlap_mm3=2.4)
        all_rows = clash6.show(v, regions=True, limit=1)
        summary = all_rows["region_summary"]
        self.assertEqual(
            summary, clash6.show(v, regions=True, offset=3)["region_summary"]
        )
        self.assertEqual((summary["cross_regions"], summary["cross_pairs"]), (3, 2))
        self.assertEqual(
            (summary["within_regions"], summary["within_instances"]), (1, 1)
        )
        self.assertEqual(summary["review_cross_pairs"], 1)
        self.assertIsNone(summary["cross_pair_sum_mm3"])
        pair = clash6.show(v, regions=True, instance=self.a, other=self.b, limit=1)
        self.assertEqual(pair["region_summary"]["cross_pair_sum_mm3"], 2.4)
        self.assertEqual(pair["region_summary"]["within_instances"], 0)
        v.detected[ids] = dict(volume_status="positive_but_conflicting_volume")
        self.assertIsNone(
            clash6.show(v, regions=True, instance=self.a)["region_summary"][
                "cross_pair_sum_mm3"
            ]
        )
        self.assertIsNone(
            clash6.show(v, regions=True, scope="within")["region_summary"][
                "cross_pair_sum_mm3"
            ]
        )

    def test_no_scan_and_bad_combinations(self):
        report = clash6.show(self.v, regions=True)
        self.assertFalse(report["measured"])
        self.assertEqual(report["rows"], [])
        for opts in (
            dict(uncertain=True, regions=True),
            dict(regions=True, scope="other"),
            dict(instance="arm-1", other=self.b),
            dict(regions=True, other=self.a),
            dict(regions=True, instance="arm-1", other=self.a),
            dict(regions=True, limit=0),
        ):
            with self.subTest(opts=opts), self.assertRaises(ValueError):
                clash6.show(self.v, **opts)


if __name__ == "__main__":
    unittest.main()
