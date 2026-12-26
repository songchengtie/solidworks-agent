"""Offline tests for exported STEP evidence. No native binaries or CAD needed."""

from contextlib import ExitStack
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import records6 as db
import stepcheck
import portal
import swai


def leaf(volume=25, issues=()):
    return dict(
        measured_mm3=volume, issues=list(issues), solids=int(volume is not None)
    )


class StepTests(unittest.TestCase):
    def test_volume_cutoff_must_be_stable(self):
        # Both values differ by less than the comparison tolerance, but the
        # verdict against the independent CAD volume changes with integration.
        for first, second in ((100.008, 100.013), (100.013, 100.008)):
            r = stepcheck.summarize([dict(leaf(first), refined_mm3=second)], 100, 0)
            self.assertEqual(r["status"], "review")
            self.assertIn("integration_sensitive", r["issues"])
            self.assertIsNone(r["volume_agrees"])
            self.assertEqual(r["refined_solid_mm3"], second)
            self.assertEqual(r["measured_solid_mm3"], first)
        for first, second, expected in (
            (100.008, 100.009, True),
            (100.015, 100.013, False),
        ):
            r = stepcheck.summarize([dict(leaf(first), refined_mm3=second)], 100, 0)
            self.assertIs(r["volume_agrees"], expected)
            self.assertNotIn("integration_sensitive", r["issues"])

    def test_integration_cancellation_in_bom_and_installed(self):
        part = dict(file="spring.sldprt", config="A", volume_mm3=100, count=2)
        bom = dict(unique_parts=1, part_instances=2, items=[part])
        rows = [
            dict(leaf(100 + d * 0.008), name="spring", refined_mm3=100 + d * 0.013)
            for d in (1, -1)
        ]
        scope = dict(
            inspected_parts=2,
            solid_bodies=2,
            sheet_bodies=0,
            hidden_parts=0,
            suppressed=0,
            unread=0,
            review=[],
            installed=[part, part],
        )
        r = stepcheck.summarize(rows, 200, 0, bom=bom, step_input=scope)
        self.assertTrue(r["volume_agrees"])
        self.assertEqual(r["status"], "review")
        self.assertEqual(r["bom"]["integration_sensitive"], 2)
        self.assertEqual(r["bom"]["checked_volumes"], 0)
        self.assertEqual(r["bom"]["volume_disagreements"], 0)
        self.assertEqual(r["installed"]["unknown_groups"], 1)
        self.assertEqual(r["installed"]["checked_occurrences"], 0)
        self.assertIn("integration_sensitive", r["review"][0]["issues"])
        self.assertIn("bom_integration_sensitive", r["review"][1]["bom_issues"])
        self.assertIsNone(r["review"][1]["bom"]["volume_agrees"])

    def test_missing_recheck_cannot_confirm_primary(self):
        r = stepcheck.summarize([dict(leaf(100), refined_mm3=None)], 100, 0)
        self.assertEqual(r["status"], "review")
        self.assertIsNone(r["volume_agrees"])
        self.assertIsNone(r["refined_solid_mm3"])
        self.assertIn("integration_sensitive", r["issues"])
        r = stepcheck.summarize([dict(leaf(100), refined_mm3=100.02)], None, 0)
        self.assertEqual(r["status"], "review")
        self.assertIsNone(r["volume_agrees"])

    def test_free_faces_include_closed_open_and_loose_faces(self):
        info = stepcheck.shell_topology(15, [(True, 6), (False, 3), (False, 5)])
        self.assertEqual(info["closed_shells"], 1)
        self.assertEqual(info["open_shells"], 2)
        self.assertEqual(info["closed_shell_faces"], 6)
        self.assertEqual(info["open_shell_faces"], 8)
        self.assertEqual(info["faces_without_shell"], 1)
        self.assertEqual(stepcheck.shell_topology(3, [])["faces_without_shell"], 3)
        self.assertIsNone(
            stepcheck.shell_topology(4, [(True, 6)])["faces_without_shell"]
        )

    def test_closed_shell_does_not_supply_a_solid_or_volume(self):
        row = dict(
            leaf(None, ("no_solid", "faces_outside_solids")),
            shell_topology=stepcheck.shell_topology(6, [(True, 6)]),
        )
        result = stepcheck.summarize([row], 100, 0)
        self.assertEqual(result["review"][0]["shell_topology"]["closed_shells"], 1)
        self.assertEqual(result["status"], "review")
        self.assertEqual(result["solids"], 0)
        self.assertIsNone(result["measured_solid_mm3"])
        self.assertIsNone(result["volume_agrees"])

    def test_partial_and_missing_solids(self):
        open_face = leaf(None, ["no_solid", "open_shell"])
        result = stepcheck.summarize([leaf(), open_face], 30, 0)
        self.assertEqual(result["status"], "review")
        self.assertEqual(result["issues"], ["geometry_review", "volume_disagreement"])
        self.assertEqual(result["measured_solid_mm3"], 25)
        self.assertEqual(result["measured_occurrences"], 1)
        self.assertEqual(result["delta_mm3"], -5)
        self.assertIsNone(result["review"][0]["measured_mm3"])
        none = stepcheck.summarize([open_face], 30, 0)
        self.assertIsNone(none["measured_solid_mm3"])
        self.assertIsNone(none["volume_agrees"])
        self.assertIsNone(none["delta_mm3"])
        self.assertEqual(none["status"], "review")
        self.assertEqual(
            stepcheck.summarize([leaf(), open_face], 25, 0)["status"], "review"
        )

    def test_warning_paging_and_thresholds(self):
        self.assertEqual(
            stepcheck.summarize([leaf()], None, 0)["status"], "no_native_volume"
        )
        self.assertEqual(stepcheck.summarize([leaf()], 25, 1)["status"], "review")
        self.assertEqual(
            stepcheck.summarize([leaf()], 25.001, 0)["status"], "consistent"
        )
        self.assertEqual(stepcheck.summarize([leaf()], 25.003, 0)["status"], "review")
        self.assertEqual(
            stepcheck.summarize([leaf(0.3)], 0.30099, 0)["status"], "consistent"
        )
        rows = [leaf(None, ["invalid_shape"]) for _ in range(10)]
        self.assertEqual(stepcheck.summarize(rows, None, 0)["next_offset"], 8)
        self.assertEqual(len(stepcheck.summarize(rows, None, 0, 8, 8)["review"]), 2)
        with self.assertRaises(ValueError):
            stepcheck.summarize([leaf()], float("nan"), 0)

    def test_bom_exposes_cancelled_volume_errors(self):
        rows = [dict(leaf(27), name="rod"), dict(leaf(23), name="Cap")]
        bom = dict(
            part_instances=2,
            unique_parts=2,
            items=[
                dict(file=name + ".SLDPRT", config="A", count=1, volume_mm3=25)
                for name in ["Rod", "cap"]
            ],
        )
        result = stepcheck.summarize(rows, 50, 0, limit=1, bom=bom)
        self.assertTrue(result["volume_agrees"])
        self.assertEqual(result["status"], "review")
        self.assertEqual(result["issues"], ["bom_review"])
        self.assertEqual(result["bom"]["volume_disagreements"], 2)
        self.assertEqual(result["review_count"], 2)
        self.assertEqual(result["next_offset"], 1)
        self.assertEqual(result["review"][0]["bom"]["delta_mm3"], 2)
        self.assertEqual(result["review"][0]["bom_issues"], ["bom_volume_disagreement"])
        self.assertNotIn("bom", rows[0])

    def test_bom_duplicates_absent_names_and_ambiguous_configs(self):
        part = dict(file="Pin.SLDPRT", config="A", count=2, volume_mm3=25)
        rows = [dict(leaf(), name="pin") for _ in range(2)]
        bom = dict(part_instances=2, unique_parts=1, items=[part])
        result = stepcheck.summarize(rows, 50, 0, bom=bom)
        self.assertEqual(result["status"], "consistent")
        self.assertEqual(result["bom"]["checked_volumes"], 2)
        short = stepcheck.summarize(rows[:1], 25, 0, bom=bom)
        self.assertEqual(short["review"][0]["bom_issues"], ["bom_quantity"])
        unknown = stepcheck.summarize([dict(leaf(), name="")], 25, 0, bom=bom)
        self.assertEqual(unknown["review_count"], 2)
        self.assertEqual(unknown["review"][0]["bom_issues"], ["bom_unmapped"])
        self.assertEqual(unknown["review"][1]["kind"], "bom_only")
        self.assertEqual(unknown["bom"]["missing_rows"], 1)
        ambiguous = dict(
            bom,
            unique_parts=2,
            items=[dict(part, count=1), dict(part, count=1, config="B")],
        )
        check = stepcheck.summarize(rows, 50, 0, bom=ambiguous)
        self.assertEqual(check["bom"]["checked_volumes"], 0)
        self.assertEqual(
            check["review"][0]["bom_issues"], ["bom_ambiguous_configuration"]
        )
        with self.assertRaises(ValueError):
            stepcheck.summarize(rows, 50, 0, bom=dict(bom, part_instances=3))

    def test_bom_unknowns_do_not_count_as_zero_or_contribute_twice(self):
        rows = [dict(leaf(None, ["no_solid"]), name="A"), dict(leaf(4), name="B")]
        bom = dict(
            part_instances=2,
            unique_parts=2,
            items=[
                dict(file=n + ".SLDPRT", count=1, config="Default", volume_mm3=v)
                for n, v in [("A", 2), ("B", 0)]
            ],
        )
        result = stepcheck.summarize(rows, 6, 0, bom=bom)
        self.assertEqual(result["review_count"], 2)
        self.assertEqual(result["bom"]["checked_volumes"], 0)
        self.assertEqual(
            result["issues"], ["geometry_review", "bom_review", "volume_disagreement"]
        )
        for rec in result["review"]:
            self.assertIsNone(rec["bom"]["delta_mm3"])
            self.assertIsNone(rec["bom"]["volume_agrees"])
            self.assertEqual(rec["bom_issues"], ["bom_volume_unknown"])

    def test_bom_configured_or_plain_names_and_collision(self):
        pin = dict(file="Pin.sldprt", config="L", count=2, volume_mm3=25)
        bom = dict(part_instances=2, unique_parts=1, items=[pin])
        rows = [dict(leaf(), name=n) for n in ["Pin", "PIN_l"]]
        check = stepcheck.summarize(rows, 50, 0, bom=bom)
        self.assertEqual(check["status"], "consistent")
        self.assertEqual(check["bom"]["configured_matches"], 1)
        self.assertEqual(check["bom"]["checked_volumes"], 2)
        for alt, name in [
            (dict(pin, file="Pin_L.sldprt"), "Pin_L"),
            (dict(pin, config="R"), "Pin"),
        ]:
            both = dict(bom, part_instances=4, unique_parts=2, items=[pin, alt])
            other = [dict(leaf(), name=name) for _ in range(4)]
            r = stepcheck.summarize(other, 100, 0, bom=both)
            self.assertEqual(r["status"], "review")
            self.assertEqual(r["bom"]["checked_volumes"], 0)
            self.assertEqual(r["bom"]["missing_rows"], 0)
            self.assertEqual(
                r["review"][0]["bom_issues"], ["bom_ambiguous_configuration"]
            )
        split = [dict(leaf(), name=n) for n in ["Pin_L", "Pin_R"] * 2]
        self.assertEqual(
            stepcheck.summarize(split, 100, 0, bom=both)["status"], "consistent"
        )
        split[-1]["name"] = "Pin"
        mixed = stepcheck.summarize(split, 100, 0, bom=both)
        self.assertEqual(mixed["bom"]["checked_volumes"], 3)
        self.assertEqual(mixed["bom"]["quantity_disagreements"], 0)
        self.assertEqual(mixed["review"][0]["bom_issues"], ["bom_quantity_unknown"])
        suffix = stepcheck.summarize([dict(leaf(), name="Pin_X")], 25, 0, bom=bom)
        self.assertEqual(suffix["bom"]["missing_rows"], 1)
        self.assertEqual(suffix["review"][0]["bom_issues"], ["bom_unmapped"])

    def test_bom_group_shortage_and_separate_volume_warning(self):
        pin = dict(file="Pin.sldprt", config="L", count=7, volume_mm3=25)
        bom = dict(part_instances=7, unique_parts=1, items=[pin])
        rows = [dict(leaf(), name="pin_L") for _ in range(5)]
        rows[-1]["measured_mm3"] += 1
        report = stepcheck.summarize(rows, 175, 0, bom=bom)
        self.assertEqual(report["review_count"], 2)
        self.assertEqual(report["bom"]["review_occurrences"], 5)
        self.assertEqual(report["bom"]["quantity_disagreements"], 1)
        self.assertEqual(report["review"][0]["kind"], "bom_group")
        self.assertEqual(report["review"][0]["bom"]["quantity_delta"], -2)
        self.assertIn("bom_volume_disagreement", report["review"][1]["bom_issues"])

    def test_step_input_visibility_partial_and_legacy(self):
        rows = [leaf()]
        self.assertIsNone(stepcheck.summarize(rows, 25, 0)["native_input"])
        scope = dict(
            inspected_parts=1,
            solid_bodies=1,
            sheet_bodies=0,
            hidden_parts=0,
            suppressed=1,
            unread=0,
            review=[],
        )
        clean = stepcheck.summarize(rows, 25, 0, step_input=scope)
        self.assertEqual(clean["status"], "consistent")
        self.assertEqual(clean["native_input"]["solid_delta"], 0)
        hidden = dict(
            scope,
            inspected_parts=3,
            solid_bodies=4,
            hidden_parts=2,
            review=[dict(instance=f"x-{n}", hidden=True) for n in range(2)],
        )
        result = stepcheck.summarize(rows, 25, 0, limit=1, step_input=hidden)
        self.assertEqual(result["issues"], ["native_input_review"])
        self.assertEqual(result["status"], "review")
        self.assertEqual(result["native_input"]["occurrence_delta"], -2)
        self.assertEqual(result["native_input"]["solid_delta"], -3)
        self.assertEqual(result["review_count"], 2)
        self.assertEqual(result["review"][0]["kind"], "native_input")
        self.assertEqual(result["next_offset"], 1)
        self.assertNotIn("kind", hidden["review"][0])
        partial = dict(hidden, unread=1)
        result = stepcheck.summarize(rows, 25, 0, step_input=partial)
        self.assertIsNone(result["native_input"]["occurrence_delta"])
        self.assertIsNone(result["native_input"]["solid_delta"])
        self.assertIn("native_incomplete", result["native_input"]["issues"])
        for item in [dict(scope, unread=True), dict(scope, inspected_parts=-1), {}]:
            with self.assertRaises(ValueError):
                stepcheck.summarize(rows, 25, 0, step_input=item)

    def test_step_input_mixed_or_invisible_body(self):
        scope = dict(
            inspected_parts=1,
            solid_bodies=1,
            sheet_bodies=1,
            hidden_parts=0,
            suppressed=0,
            unread=0,
            review=[dict(instance="pin", sheets=1)],
        )
        mixed = stepcheck.summarize([leaf()], 25, 0, step_input=scope)
        self.assertEqual(mixed["native_input"]["issues"], ["sheet_bodies"])
        scope.update(sheet_bodies=0, review=[dict(instance="pin", visible_solids=0)])
        flag = stepcheck.summarize([leaf()], 25, 0, step_input=scope)
        self.assertEqual(flag["native_input"]["issues"], ["component_review"])
        self.assertEqual(flag["status"], "review")

    def test_review_kinds_do_not_count_groups_as_occurrences(self):
        part = dict(file="link.sldprt", config="A", volume_mm3=25, count=2)
        extra = dict(file="extra.sldprt", config="B", volume_mm3=3, count=1)
        short = dict(file="short.sldprt", config="A", volume_mm3=1, count=2)
        bom = dict(unique_parts=3, part_instances=5, items=[part, extra, short])
        rows = [dict(leaf(v), name="link") for v in (21, 20)] + [
            dict(leaf(1), name="short")
        ]
        scope = dict(
            inspected_parts=5,
            solid_bodies=5,
            sheet_bodies=0,
            hidden_parts=1,
            suppressed=0,
            unread=0,
            review=[dict(hidden=True)],
            installed=[dict(part, volume_mm3=v) for v in (20, 21)]
            + [extra, short, short],
        )
        expected = dict(
            native_input=1,
            installed_group=3,
            step_occurrence=2,
            bom_group=1,
            bom_only=1,
        )
        got = []
        for offset in (0, 3, 6, 9):
            result = stepcheck.summarize(rows, 42, 0, 3, offset, bom, scope)
            self.assertEqual(result["review_by_kind"], expected)
            self.assertEqual(result["review_count"], sum(expected.values()))
            self.assertEqual(result["next_offset"], offset + 3 if offset < 6 else None)
            got.extend(r["kind"] for r in result["review"])
        self.assertEqual(got, [k for k, n in expected.items() for _ in range(n)])
        clean = stepcheck.summarize([leaf(3)], 3, 0)
        self.assertEqual(clean["review_by_kind"], dict.fromkeys(expected, 0))

    def test_volume_deltas_name_their_comparison(self):
        part = dict(file="spring.sldprt", config="A", volume_mm3=12, count=2)
        bom = dict(unique_parts=1, part_instances=2, items=[part])
        rows = [dict(leaf(v), name="spring") for v in (10, 9)]

        def first(values):
            scope = dict(
                inspected_parts=2,
                solid_bodies=2,
                sheet_bodies=0,
                hidden_parts=0,
                suppressed=0,
                unread=0,
                review=[],
                installed=[dict(part, volume_mm3=v) for v in values],
            )
            return stepcheck.summarize(rows, 19, 0, bom=bom, step_input=scope)[
                "review"
            ][0]

        for native, step_delta, part_delta in (
            ([9, 10], 0, 3),
            ([8, 11], 1, 4),
            ([None, 11], None, None),
        ):
            row = first(native)
            self.assertEqual(row["max_abs_delta_mm3"], step_delta)
            self.assertEqual(row["max_abs_step_vs_installed_mm3"], step_delta)
            self.assertEqual(row["max_abs_installed_vs_part_mm3"], part_delta)

    def test_installed_volumes_are_not_the_standalone_bom(self):
        part = dict(file="link.sldprt", config="A", volume_mm3=25, count=2)
        bom = dict(unique_parts=1, part_instances=2, items=[part])
        rows = [dict(leaf(v), name="link") for v in (21, 20)]
        scope = dict(
            inspected_parts=2,
            solid_bodies=2,
            sheet_bodies=0,
            hidden_parts=0,
            suppressed=0,
            unread=0,
            review=[],
            installed=[dict(part, volume_mm3=v) for v in (20, 21)],
        )
        result = stepcheck.summarize(rows, 41, 0, bom=bom, step_input=scope)
        self.assertEqual(result["status"], "review")
        self.assertEqual(result["bom"]["volume_disagreements"], 2)
        self.assertEqual(result["installed"]["differing_from_part_groups"], 1)
        self.assertEqual(result["installed"]["checked_occurrences"], 2)
        self.assertEqual(result["installed"]["volume_disagreement_groups"], 0)
        self.assertEqual(result["review"][0]["max_abs_delta_mm3"], 0)
        self.assertEqual(result["review"][0]["issues"], ["assembly_differs_from_part"])
        scope["installed"][0]["volume_mm3"] = 19
        scope["installed"][1]["volume_mm3"] = 22
        altered = stepcheck.summarize(rows, 41, 0, bom=bom, step_input=scope)
        self.assertEqual(altered["installed"]["volume_disagreement_groups"], 1)
        self.assertEqual(altered["review"][0]["max_abs_delta_mm3"], 1)
        self.assertTrue(altered["volume_agrees"])
        for invalid in [None, 0, True]:
            scope["installed"][0]["volume_mm3"] = invalid
            x = stepcheck.summarize(rows, 41, 0, bom=bom, step_input=scope)
            self.assertEqual(x["installed"]["checked_occurrences"], 0)
            self.assertEqual(x["installed"]["unknown_groups"], 1)
            self.assertIsNone(x["review"][0]["max_abs_delta_mm3"])
        with self.assertRaises(ValueError):
            stepcheck.summarize(
                rows, 41, 0, bom=bom, step_input=dict(scope, installed=[])
            )

    def test_installed_group_does_not_hide_ambiguous_names(self):
        parts = [
            dict(file="link.sldprt", config=c, volume_mm3=25, count=1) for c in "AB"
        ]
        bom = dict(unique_parts=2, part_instances=2, items=parts)
        scope = dict(
            inspected_parts=2,
            solid_bodies=2,
            sheet_bodies=0,
            hidden_parts=0,
            suppressed=0,
            unread=0,
            review=[],
            installed=parts,
        )
        rows = [dict(leaf(), name="link") for _ in parts]
        result = stepcheck.summarize(rows, 50, 0, bom=bom, step_input=scope)
        self.assertEqual(result["installed"]["unknown_groups"], 2)
        rows = [dict(leaf(), name="link_" + c) for c in "BA"]
        clean = stepcheck.summarize(rows, 50, 0, bom=bom, step_input=scope)
        self.assertEqual(clean["status"], "consistent")
        self.assertEqual(clean["installed"]["checked_occurrences"], 2)
        rows[0]["issues"] = ["invalid_shape"]
        invalid = stepcheck.summarize(rows, 50, 0, bom=bom, step_input=scope)
        self.assertEqual(invalid["installed"]["unknown_groups"], 1)

    def fixture(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        home = Path(stack.enter_context(TemporaryDirectory())).resolve()
        job = "case"
        root = home / "jobs" / job / "attempt-001"
        out = root / "exports"
        out.mkdir(parents=True)
        sample = out / "sample.STEP"
        sample.write_bytes(b"placeholder")
        rec = dict(
            file=sample.name,
            format="step",
            job_path=str(sample),
            errors=0,
            warnings=0,
            bytes=len(sample.read_bytes()),
            sha256=db.snap.sha(sample.read_bytes()),
        )
        report = dict(
            file="body.SLDPRT",
            config="A",
            saved=False,
            parts=[],
            files=[rec],
            mass=dict(volume_mm3=25.0),
        )
        req = dict(id=job, steps=[dict(op="export", file=report["file"], config="A")])
        recorded = {}
        for name, data in [("request.json", req), ("export-1.json", report)]:
            raw = json.dumps(data).encode()
            (root / name).write_bytes(raw)
            recorded[name] = db.snap.sha(raw)
        state = dict(
            id=job,
            state="succeeded",
            number=1,
            attempt=str(root),
            saved=False,
            changed=[],
            record_hashes=recorded,
        )
        (root.parent / "state.json").write_text(json.dumps(state), encoding="utf8")
        stack.enter_context(patch.object(db.snap, "HOME", home))
        stack.enter_context(patch.object(db, "sealed"))
        return sample, report

    def test_step_selection_and_digest(self):
        path, report = self.fixture()
        with patch.object(stepcheck, "read_step", return_value=[leaf()]) as read:
            result = portal.main(["step-check", "case", "--file", "Sample.step"])
            self.assertEqual(result["status"], "consistent")
            self.assertEqual(result["cad_release"], "not_assessed")
            self.assertFalse(result["source_checked_now"])
            for option in (
                dict(step=2),
                dict(step=0),
                dict(file="../sample.STEP"),
                dict(file="missing.STEP"),
                dict(limit=31),
            ):
                with self.assertRaises(ValueError):
                    swai.step_check("case", **option)
            path.write_bytes(b"PLACEHOLDER")
            with self.assertRaisesRegex(ValueError, "摘要"):
                swai.step_check("case")
            read.assert_called_once()
        report["parts"] = [dict(files=report["files"])]
        with self.assertRaises(ValueError):
            stepcheck.select_export(report, path.name)

    def test_cached_paging_keeps_digest_checks_and_private_rows(self):
        path, _ = self.fixture()
        rows = [dict(leaf(None, ["no_solid"]), name=str(i)) for i in range(3)]
        with patch.object(stepcheck, "read_step", return_value=rows) as read:
            first = swai.step_check("case", limit=2)
            self.assertEqual(first["next_offset"], 2)
            first["review"][0]["issues"].clear()
            last = swai.step_check("case", limit=2, offset=2)
            self.assertEqual([v["name"] for v in last["review"]], ["2"])
            self.assertEqual(swai.step_check("case")["review_count"], 3)
            path.write_bytes(b"PLACEHOLDER")
            with self.assertRaisesRegex(ValueError, "摘要"):
                swai.step_check("case")
            read.assert_called_once()

    def test_changed_during_inspection(self):
        path, _ = self.fixture()

        def change(_raw):
            path.write_bytes(b"PLACEHOLDER")
            return [leaf()]

        with patch.object(stepcheck, "read_step", side_effect=change):
            with self.assertRaisesRegex(ValueError, "证据改变"):
                swai.step_check("case")


if __name__ == "__main__":
    unittest.main()
