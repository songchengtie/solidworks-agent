"""Offline position comparisons for exported assemblies. No SW or OCCT required."""

from copy import deepcopy
from pathlib import Path
from types import SimpleNamespace
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import portal
import spatial
import stepcheck
import stepplacement
import swai


def pose(x=0):
    return [*spatial.UNIT[:9], x, 0, 0]


def assembled(x, label, volume=10):
    return dict(
        instance=label, file="clip.sldprt", config="A", volume_mm3=volume, pose=pose(x)
    )


def leaf(x, volume=10):
    return dict(
        name="clip",
        path=["root", str(x)],
        step_pose=pose(x),
        solids=1,
        issues=[],
        measured_mm3=volume,
        refined_mm3=volume,
    )


def check(native, rows, *, use_trace=True, **options):
    n = len(native)
    bom = dict(
        unique_parts=1,
        part_instances=n,
        items=[dict(file="clip.sldprt", config="A", count=n, volume_mm3=10)],
    )
    sample = [
        dict(
            file=x["file"],
            config=x["config"],
            instance=x["instance"],
            volume_mm3=x["volume_mm3"],
        )
        for x in native
    ]
    scope = dict(
        inspected_parts=n,
        solid_bodies=n,
        sheet_bodies=0,
        hidden_parts=0,
        suppressed=0,
        unread=0,
        review=[],
        installed=sample,
    )
    ref = dict(snapshot="old", native=native) if use_trace else None
    return stepcheck.summarize(
        rows, 10 * n, 0, bom=bom, step_input=scope, positions=ref, **options
    )


class Placements(unittest.TestCase):
    def test_step_name_is_not_an_expanded_alias(self):
        for actual, file, config in (
            ("mass", "maß.sldprt", "A"),
            ("clip_mass", "clip.sldprt", "maß"),
            ("K", "K.sldprt", "A"),
        ):
            with self.subTest(actual=actual):
                part = dict(file=file, config=config, count=1, volume_mm3=10)
                bom = dict(items=[part], part_instances=1, unique_parts=1)
                r = stepcheck.summarize([dict(leaf(0), name=actual)], 10, 0, bom=bom)
                self.assertEqual(r["status"], "review")
                self.assertTrue(
                    any(
                        "bom_unmapped" in item.get("bom_issues", ())
                        for item in r["review"]
                    )
                )

    def test_distinct_stems_have_separate_installed_groups(self):
        items = [
            dict(file=name + ".sldprt", config="A", count=1, volume_mm3=10)
            for name in ("maß", "mass")
        ]
        bom = dict(items=items, part_instances=2, unique_parts=2)
        scope = dict(inspected_parts=2, unread=0, installed=items)
        rows = [dict(leaf(i), name=name) for i, name in enumerate(("Maß_a", "MASS_A"))]
        linked, stats, missing = stepcheck.compare_bom(rows, bom)
        self.assertEqual(stats["status"], "consistent")
        self.assertEqual(missing, [])
        checked, problems = stepcheck.compare_installed(linked, scope)
        self.assertEqual(
            (checked["groups"], checked["checked_occurrences"], problems), (2, 2, [])
        )

    def test_identical_frame_does_not_override_reference_conflict(self):
        native = [dict(assembled(0, "one"), file="maß.sldprt")]
        for test in ("mass.sldprt", "Maß.SLDPRT"):
            row = dict(leaf(0), bom=dict(file=test, config="A"))
            _, summary, _ = stepplacement.compare(
                [row], dict(snapshot="sealed", native=native)
            )
            self.assertEqual(summary["matched_occurrences"], int(test == "Maß.SLDPRT"))

    def test_export_selector_rejects_lookalikes(self):
        report = dict(parts=[], files=[dict(format="STEP", file="Maß.STEP")])
        with self.assertRaises(ValueError):
            stepcheck.select_export(report, "mass.step")
        self.assertEqual(
            stepcheck.select_export(report, "maß.step")[1]["file"], "Maß.STEP"
        )

    def setUp(self):
        self.native = [assembled(0, "clip-1"), assembled(12, "clip-2")]
        self.rows = [leaf(12), leaf(0)]

    def test_order_independent_and_legacy_scope(self):
        rows = deepcopy(self.rows)
        data = check(self.native, rows)
        self.assertEqual((data["status"], data["review_count"]), ("consistent", 0))
        self.assertEqual(data["placement"]["matched_occurrences"], 2)
        self.assertEqual(data["placement"]["checked_volumes"], 2)
        self.assertEqual(rows, self.rows)
        default = check(self.native, rows, use_trace=False)
        self.assertNotIn("placement", default)
        self.assertNotIn("snapshot_position", default["review_by_kind"])

    def test_issue_counts_are_not_review_row_counts(self):
        self.rows[1].update(
            issues=["invalid_shape", "no_solid", "open_shell"],
            solids=0,
            measured_mm3=None,
            refined_mm3=None,
        )
        first = check(self.native, self.rows, limit=1)
        tail = check(self.native, self.rows, offset=1, limit=1)
        self.assertEqual(first["occurrence_review"], tail["occurrence_review"])
        examined = first["occurrence_review"]
        self.assertEqual(examined["affected"], 1)
        self.assertEqual(
            (examined["geometry"], examined["bom"], examined["placement"]), (1, 1, 1)
        )
        self.assertEqual(examined["geometry_by_issue"]["no_solid"], 1)
        self.assertEqual(first["placement"]["frame_status"], "consistent")
        self.assertEqual(first["placement"]["matched_volume_status"], "review")
        self.assertEqual(first["review_by_kind"]["snapshot_position"], 0)
        self.assertGreater(first["review_count"], examined["affected"])

    def test_no_snapshot_and_no_matches_are_distinct(self):
        data = stepcheck.summarize(self.rows, 20, 0)
        self.assertIsNone(data["occurrence_review"]["bom"])
        self.assertIsNone(data["occurrence_review"]["placement"])
        self.assertEqual(data["occurrence_review"]["geometry"], 0)
        no_matches = check(self.native, [leaf(3), leaf(6)])
        self.assertEqual(no_matches["occurrence_review"]["placement"], 2)
        self.assertEqual(no_matches["placement"]["frame_status"], "review")
        self.assertEqual(
            no_matches["placement"]["matched_volume_status"], "not_measured"
        )

    def test_quantity_group_covers_several_occurrences(self):
        data = check(self.native + [assembled(15, "clip-3")], self.rows)
        self.assertEqual(data["review_by_kind"]["bom_group"], 1)
        self.assertEqual(data["occurrence_review"]["affected"], 2)
        self.assertEqual(data["occurrence_review"]["placement"], 0)
        self.assertEqual(data["placement"]["unmatched_native"], 1)
        self.assertEqual(data["placement"]["matched_volume_status"], "consistent")

    def test_identical_counts_and_volumes_cannot_rule_out_relocation(self):
        self.rows[0] = leaf(13)
        self.assertEqual(
            check(self.native, self.rows, use_trace=False)["status"], "consistent"
        )
        first = check(self.native, self.rows, limit=1)
        second = check(self.native, self.rows, limit=1, offset=1)
        self.assertEqual(first["placement"], second["placement"])
        self.assertEqual(first["issues"], ["placement_review"])
        self.assertEqual(first["placement"]["matched_occurrences"], 1)
        self.assertEqual(first["placement"]["unmatched_native"], 1)
        self.assertEqual(first["placement"]["unmatched_step"], 1)
        self.assertEqual(first["review_count"], 2)
        self.assertEqual(first["review"][0]["instance"], "clip-2")
        self.assertEqual(first["review"][0]["kind"], "snapshot_position")
        self.assertEqual(second["review"][0]["placement"]["issues"], ["no_pose_match"])
        self.assertNotIn("step_pose", second["review"][0])

    def test_rotation_and_thresholds(self):
        self.rows[0]["step_pose"][:9] = [0, 1, 0, -1, 0, 0, 0, 0, 1]
        self.assertEqual(
            check(self.native, self.rows)["placement"]["unmatched_step"], 1
        )
        for dx, n in ((5e-5, 2), (2e-4, 1)):
            r = check(self.native, [leaf(12 + dx), leaf(0)])
            self.assertEqual(r["placement"]["matched_occurrences"], n)

    def test_both_directions_must_be_unique(self):
        for native, rows in (
            (self.native, [leaf(0), leaf(0)]),
            ([assembled(0, "first"), assembled(0, "second")], self.rows),
        ):
            data = check(native, rows)
            self.assertEqual(data["placement"]["matched_occurrences"], 0)
            self.assertEqual(data["placement"]["max_origin_delta_mm"], None)
            self.assertTrue(
                any("ambiguous_pose" in x["issues"] for x in data["review"])
            )
            self.assertTrue(
                any(
                    "ambiguous_pose" in x.get("placement", {}).get("issues", [])
                    for x in data["review"]
                )
            )

    def test_malformed_or_missing_pose_and_unmapped_name(self):
        self.native[0]["pose"] = None
        self.rows[0]["step_pose"][0] = 1.5
        self.rows[1]["name"] = "not_in_bom"
        result = check(self.native, self.rows)
        self.assertEqual(result["placement"]["matched_occurrences"], 0)
        flags = {
            f
            for r in result["review"]
            for f in (*r["issues"], *r.get("placement", {}).get("issues", []))
        }
        self.assertTrue(
            {"native_pose_unknown", "step_pose_unknown", "step_reference_unknown"}
            <= flags
        )

    def test_sibling_with_missing_pose_prevents_false_uniqueness(self):
        for on_native in (True, False):
            native = deepcopy(self.native)
            rows = deepcopy(self.rows)
            if on_native:
                native[0]["pose"] = None
            else:
                rows[1]["step_pose"] = None
            data = check(native, rows)
            self.assertEqual(data["placement"]["matched_occurrences"], 0)
            issues = [r["placement"] for r in data["review"] if "placement" in r]
            self.assertIn("pose_group_incomplete", issues[0]["issues"])
            self.assertIsNone(issues[0]["candidates"])

    def test_multiset_cannot_hide_swap(self):
        native = [assembled(0, "clip-1", 8), assembled(12, "clip-2", 12)]
        rows = [leaf(0, 12), leaf(12, 8)]
        doc = check(native, rows)
        self.assertEqual(doc["installed"]["volume_disagreement_groups"], 0)
        self.assertEqual(doc["placement"]["volume_disagreements"], 2)
        self.assertEqual(doc["placement"]["matched_occurrences"], 2)
        pairs = [
            (r["placement"]["instance"], r["placement"]["delta_mm3"])
            for r in doc["review"]
            if r.get("placement")
        ]
        self.assertEqual(pairs, [("clip-1", 4), ("clip-2", -4)])

    def test_uncertain_volumes_have_no_delta(self):
        self.rows[0]["refined_mm3"] = 10.01
        self.rows[1]["issues"] = ["invalid_shape"]
        out = check(self.native, self.rows)
        self.assertEqual(out["placement"]["checked_volumes"], 0)
        self.assertEqual(out["placement"]["unknown_volumes"], 2)
        by = [x["placement"] for x in out["review"] if x.get("placement")]
        self.assertEqual(len(by), 2)
        self.assertTrue(all(x["delta_mm3"] is x["volume_agrees"] is None for x in by))
        self.assertEqual(by[0]["issues"], ["position_volume_sensitive"])
        self.assertEqual(by[1]["issues"], ["position_volume_unknown"])

    def test_cli_option_and_method(self):
        with patch.object(stepcheck, "check", return_value={"ok": True}) as call:
            cli = portal.main(
                ["step-check", "export", "--snapshot", "scene", "--offset", "4"]
            )
            self.assertEqual(cli, swai.step_check("export", snapshot="scene", offset=4))
            self.assertEqual(call.call_args_list[0], call.call_args_list[1])
            self.assertEqual(call.call_args.args[-1], "scene")


class References(unittest.TestCase):
    def data(self):
        inputs = {"clip.sldprt": "stored", "set.sldasm": "root"}
        files = {k: deepcopy(inputs) for k in ("input.json", "output.json")}
        root = dict(file="set.sldasm", config="A")
        trace = dict(
            **root,
            rebuilt=True,
            scopes=dict(all_loaded=True, full_mates=True),
            context=dict(
                instances=[
                    dict(
                        name="clip-1",
                        file="clip.sldprt",
                        config="A",
                        suppression=2,
                        pose=pose(12),
                    )
                ]
            ),
        )
        records = dict(
            files,
            **{
                "trace-1.json": trace,
                "request.json": dict(id="s", steps=[dict(op="trace", **root)]),
            },
        )
        paths = {"trace": records, "export": files}
        runtime = dict(
            runtime={"core": "same"}, record_hashes={"trace-1.json": "trace_digest"}
        )
        link = dict(step_input=dict(installed=[assembled(12, "clip-1")], unread=0))
        report = dict(**root, bom={"items": []}, rebuilt=True)
        db = SimpleNamespace(
            pointer=Mock(return_value=(deepcopy(runtime), "trace", "abc")),
            sealed=Mock(),
            snap=SimpleNamespace(load=lambda s, path, k: paths[path][k]),
        )
        return (db, "s", runtime, "export", report, link), paths

    def test_mismatches_rejected(self):
        args, paths = self.data()
        self.assertEqual(stepplacement.reference(*args)["native"][0]["pose"], pose(12))
        for key in ("input.json", "output.json"):
            for which in ("trace", "export"):
                args, paths = self.data()
                paths[which][key]["clip.sldprt"] = "changed"
                with self.assertRaises(ValueError):
                    stepplacement.reference(*args)
        for i in range(7):
            args, paths = self.data()
            trace = paths["trace"]["trace-1.json"]
            if i == 0:
                args[2]["runtime"]["core"] = "other"
            if i == 1:
                args[4]["config"] = "other"
            if i == 2:
                trace["rebuilt"] = False
            if i == 3:
                trace["context"]["instances"][0]["file"] = "new.sldprt"
            if i == 4:
                trace["context"]["instances"].append(
                    dict(trace["context"]["instances"][0])
                )
            if i == 5:
                args[5]["step_input"]["unread"] = 1
            if i == 6:
                trace["context"]["instances"][0]["name"] = "other"
            with self.assertRaises(ValueError):
                stepplacement.reference(*args)


if __name__ == "__main__":
    unittest.main()
