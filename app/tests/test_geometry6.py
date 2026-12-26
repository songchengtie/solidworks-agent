"""Read-only session compatibility, evidence binding and CLI routing."""

from copy import deepcopy
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch, Mock

APP = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APP))

import geometry6 as g
import records6 as db
import portal


class GeometryTests(unittest.TestCase):
    def setUp(self):
        self.target = ("Test.SLDASM", "A")
        self.pairs = [dict(a="L-1", b="R-1")]
        self.both = g.steps(*self.target)
        self.all = g.steps(*self.target, self.pairs)
        self.st = {"record_hashes": {"clash-1.json": "x", "shape-2.json": "y", "pairs-3.json": "z"}}

    def test_order_and_config(self):
        for rows in (self.both, self.all):
            self.assertEqual(g.validate_steps(rows, *self.target), rows)
        for rows in ([], self.all[1:], self.all[::-1], [*self.all, self.all[-1]],
                     [self.all[0], {"op": "props"}], self.both + [{}], self.both + [None]):
            with self.assertRaises(ValueError):
                g.validate_steps(rows, *self.target)
        for k, v in (("config", "B"), ("file", "Else.SLDASM"), ("rebuild", "none"),
                     ("save", True), ("op", "assembly")):
            for i in range(3):
                rows = deepcopy(self.all)
                rows[i][k] = v
                with self.subTest(k=k, i=i), self.assertRaises(ValueError):
                    g.validate_steps(rows, *self.target)

    def test_pair_constraints(self):
        pairs = [dict(a="A", b=str(i)) for i in range(48)]
        g.steps(*self.target, pairs)
        for bad in (pairs + [dict(a="B", b="C")], pairs * 2, [], [dict(a="A", b="A")],
                    [dict(a="A", b="B"), dict(a="B", b="A")], [dict(a="A", b=" ")],
                    [dict(a="A", b="B", other=False)], [17], ["unbound"]):
            with self.assertRaises(ValueError):
                g.steps(*self.target, bad)

    def test_record_index_follows_sealed_request(self):
        for i, op in enumerate(("shape", "pairs"), 1):
            row, name = g.select(self.st, dict(steps=self.all), op, *self.target)
            self.assertEqual(row, self.all[i])
            self.assertEqual(name, f"{op}-{i + 1}.json")
            single = {"record_hashes": {f"{op}-1.json": "a"}}
            self.assertEqual(g.select(single, dict(steps=[row]), op, *self.target)[1], f"{op}-1.json")
            for bad in ({"record_hashes": {}}, self.st,
                        {"record_hashes": {**self.st["record_hashes"], **single["record_hashes"]}}):
                with self.assertRaises(ValueError):
                    g.select(bad, dict(steps=[row]), op, *self.target)
            with self.assertRaises(ValueError):
                g.select(single, dict(steps=self.all), op, *self.target)
        with self.assertRaises(ValueError):
            g.select(self.st, dict(steps=self.both), "pairs", *self.target)

    def test_submit_requires_clean_read_only_plan(self):
        with TemporaryDirectory() as tmp, patch.object(db.snap, "HOME", Path(tmp)), \
                patch.object(db, "CATALOG", Path(tmp) / "maps"), patch.object(db, "command") as call:
            task = SimpleNamespace(data={"id": "t1", "source": str(Path(tmp) / "source"), "steps": self.all},
                                   submit=Mock())
            path = Path(tmp) / "plan.json"
            ok = dict(exit_code=0, cold_reopen=False, planned_writes=[], steps=["clash", "shape", "pairs"],
                      id="t1", files=12, bytes=120, sha256="00")
            task.submit.return_value = ok
            with self.assertRaises(ValueError):
                db.submit(task, path, False)
            self.assertEqual(db.submit(task, path, False, combined=True)["mode"], "plan")
            for change in (dict(cold_reopen=True), dict(planned_writes=["A"]), dict(steps=ok["steps"][:2]),
                           dict(exit_code=2), dict(steps=["shape", "clash", "pairs"])):
                task.submit.return_value = dict(ok, **change)
                with self.assertRaises(ValueError):
                    db.submit(task, path, True, combined=True)
            call.assert_not_called()
            task.submit.return_value = ok
            call.return_value = dict(pids=[123], lock_state="free", inproc_ready=True)
            with self.assertRaises(ValueError):
                db.submit(task, path, True, combined=True)
            self.assertEqual([a.args[0] for a in call.call_args_list], ["doctor"])

    def test_existing_links_preserved(self):
        g.compatible_links("keep", (), ())
        g.compatible_links("keep", (), ("keep", 1))
        g.compatible_links("keep", ("keep", 1), ("keep", 1))
        for scan, shapes in ((("other",), ()), ((), ("other",)), (("keep",), ("other",))):
            with self.assertRaises(ValueError):
                g.compatible_links("keep", scan, shapes)

    def test_edited_reports_with_unchanged_state_are_rejected(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)
            files = ("request.json", "input.json", "output.json", "clash-1.json", "shape-2.json", "pairs-3.json")
            state = {"record_hashes": {name: g.sha(b"{}") for name in files}}
            for name in files:
                (folder / name).write_bytes(b"{}")
            g.report_revisions(state, folder, self.all)
            for name in files:
                (folder / name).write_bytes(b"[]")
                with self.subTest(name=name), self.assertRaises(ValueError):
                    g.report_revisions(state, folder, self.all)
                (folder / name).write_bytes(b"{}")

    def test_verify_rechecks_shape_pointer_after_validation(self):
        import shape6
        import clash6

        v = SimpleNamespace(seed="same", pair_jobs=[], scan=None, rebuilt=True)
        old = ("shape", "digest", "before")
        new = ("shape", "digest", "after")
        meta = dict(trace_sha="same", manifest="same")
        with (patch.object(db, "pointer", return_value=({}, Path("."), "hash")),
              patch.object(db, "signature", return_value="trace"),
              patch.object(db, "pair_files", return_value=()),
              patch.object(clash6, "pointer", return_value=()),
              patch.object(db, "opened", return_value=v),
              patch.object(db, "verified", return_value=({"rebuilt": True}, "hash", meta, {})),
              patch.object(shape6, "pointer", side_effect=[old, new]),
              patch.object(shape6, "verify", return_value={"job": "shape"})):
            with self.assertRaisesRegex(ValueError, "证据有变化"):
                db.current("source")

    def test_repeated_measurement_keeps_the_conflicting_witnesses(self):
        import pairs6

        key = ("A", "B")
        view = SimpleNamespace(meta={"job":"src"}, seed="trace", pairs={}, pair_jobs=[])
        rows = []
        for i, distance in enumerate((1.0, 2.0, 1.0, 1.0)):
            rows.append(dict(a="A", b="B", job=f"test{i}", distance_mm=distance,
                             overlap_mm3=0.0, status="separated"))
        link = Mock()
        with (patch.object(db, "evidence_link", return_value=link),
              patch.object(db, "unjson", side_effect=[
                  dict(job=r["job"], state_sha="hash", trace_sha="trace") for r in rows
              ]),
              patch.object(pairs6, "check_report", side_effect=[{key:r} for r in rows])):
            for row in rows:
                pairs6.attach(view, row["job"], "hash", {}, "test")
        result = view.pairs[key]
        self.assertEqual(result["status"], "unknown")
        self.assertEqual(result["reasons"], ["conflicting_pair_reports"])
        self.assertEqual([r["distance_mm"] for r in result["reports"]], [1.0, 2.0])
        self.assertEqual(result["other_job"], result["reports"][0]["job"])
        self.assertEqual(result["job"], result["reports"][1]["job"])
        self.assertEqual(result["additional_jobs"], ["test2", "test3"])
        self.assertEqual(view.pair_jobs, [r["job"] for r in rows])

    def combine(self, sample):
        import pairs6
        key = ("A", "B")
        view = SimpleNamespace(meta={"job": "src"}, seed="trace", pairs={}, pair_jobs=[])
        rows = [dict(row, job=f"obs{i}", a="A", b="B") for i, row in enumerate(sample)]
        with (patch.object(db, "evidence_link", return_value=Mock()),
              patch.object(db, "unjson", side_effect=[
                  dict(job=r["job"], state_sha="hash", trace_sha="trace") for r in rows
              ]),
              patch.object(pairs6, "check_report", side_effect=[{key: r} for r in rows])):
            for r in rows:
                pairs6.attach(view, r["job"], "hash", {}, "test")
        self.assertEqual(view.pair_jobs, [r["job"] for r in rows])
        return view.pairs[key]

    def test_chained_drift_does_not_depend_on_load_order(self):
        from itertools import permutations
        import pairs6
        import spatial
        # Adjacent readings agree, but the two extremes do not.
        for sample in (
            [dict(status="separated", distance_mm=1 + t * spatial.TOL, overlap_mm3=0.0)
             for t in (0, .75, 1.5)],
            [dict(status="overlap", distance_mm=0.0, overlap_mm3=10 + t * 1e-5)
             for t in (0, .75, 1.5)],
            [dict(status="unknown", distance_mm=None, reasons=["volume_disagreement"],
                  failed_check=dict(reason="volume_disagreement", boolean_status=0, interference=True,
                                    interference_sum_mm3=2.0, boolean_sum_mm3=1 + t * 1e-6))
             for t in (0, .75, 1.5)],
            [dict(status="unknown", distance_mm=None, reasons=["distance_contradicts_overlap"],
                  conflicting_observations=dict(closest_mm=1 + t * spatial.TOL,
                                                intersection_sum_mm3=1, boolean_sum_mm3=1))
             for t in (0, .75, 1.5)],
        ):
            self.assertTrue(pairs6.equivalent(sample[0], sample[1]))
            self.assertTrue(pairs6.equivalent(sample[1], sample[2]))
            self.assertFalse(pairs6.equivalent(sample[0], sample[2]))
            for order in permutations(sample):
                result = self.combine(order)
                self.assertEqual(result.get("reasons"), ["conflicting_pair_reports"])
                a, b = result["reports"]
                self.assertFalse(pairs6.equivalent(a, b))
                self.assertEqual(result["other_job"], a["job"])
                self.assertEqual(result["job"], b["job"])
            result = self.combine(sample[:2] * 3)
            self.assertEqual(result["status"], sample[0]["status"])
            self.assertNotIn("reports", result)
            self.assertEqual(result["job"], "obs5")

    def test_two_sided_drift_around_first_measurement(self):
        import spatial
        # Comparing to just the first or just the last reading both miss this.
        sample = [dict(status="separated", overlap_mm3=0.0, distance_mm=2 + t * spatial.TOL)
                  for t in (0, -.75, 0, .75, .1)]
        result = self.combine(sample)
        self.assertEqual(result.get("reasons"), ["conflicting_pair_reports"])
        self.assertEqual([item["job"] for item in result["reports"]], ["obs1", "obs3"])
        self.assertEqual(result["additional_jobs"], ["obs4"])

    def test_unknowns_with_different_contradictory_observations(self):
        import pairs6

        first = dict(
            status="unknown", reasons=["distance_contradicts_overlap"], distance_mm=None,
            conflicting_observations=dict(
                closest_mm=0.5, intersection_sum_mm3=1.0, boolean_sum_mm3=1.0,
                point_a_mm=[0,0,0], point_b_mm=[0,0,0.5],
            ),
        )
        self.assertTrue(pairs6.equivalent(first, deepcopy(first)))
        # Witness positions are not unique on two parallel surfaces.
        other = deepcopy(first)
        other["conflicting_observations"].update(
            point_a_mm=[1,0,0], point_b_mm=[1,0,0.5], boolean_sum_mm3=1.0000001
        )
        self.assertTrue(pairs6.equivalent(first, other))
        for key in ("closest_mm", "intersection_sum_mm3", "boolean_sum_mm3"):
            changed = deepcopy(first)
            changed["conflicting_observations"][key] += 0.1
            self.assertFalse(pairs6.equivalent(first, changed))
            self.assertFalse(pairs6.equivalent(changed, first))
        missing = deepcopy(first)
        del missing["conflicting_observations"]
        self.assertFalse(pairs6.equivalent(first, missing))

    def test_local_overlap_must_disclose_conflicting_volume(self):
        import clash6
        key = ("A","B")
        local = dict(job="pairs", status="overlap", overlap_mm3=2.5)
        v = SimpleNamespace(pairs={key: local}, detected={key: dict(
            volume_status="positive_but_conflicting_volume", overlap_mm3=None, local_mm3=2.5)})
        clash6.annotate_pairs(v, "scan", {key: {"volume_disagreement"}})
        row = v.pairs[key]
        self.assertEqual(row["volume_status"], "positive_but_conflicting_volume")
        self.assertEqual(row["overlap_mm3"], 2.5)
        self.assertEqual(row["whole_scan"]["status"], row["volume_status"])
        self.assertIsNone(row["whole_scan"]["overlap_mm3"])
        self.assertEqual(row["whole_scan"]["reasons"], ["volume_disagreement"])
        self.assertNotIn("whole_scan", local)

    def test_boolean_failure_retains_code_and_observations(self):
        import pairs6
        left, right = self.pair_nodes()
        page = dict(hit=True, boolean_status=547, intersection_mm3=[0.1, 0.2], boolean_mm3=[])
        witness = dict(body_counts=[1, 1], checks=[page], distance_mm=0,
                       point_a_mm=[1, 1, 1], point_b_mm=[1, 1, 1])

        def run(**changes):
            return pairs6.solid_pair(witness | changes, left, right, "sample", True)

        row = run()
        self.assertEqual(row["status"], "unknown")
        self.assertIsNone(row["overlap_mm3"])
        self.assertEqual(row["failed_check"]["boolean_status"], 547)
        self.assertEqual(row["failed_check"]["error_name"], "swBodyOperationNonManifold")
        self.assertAlmostEqual(row["failed_check"]["interference_sum_mm3"], 0.3)
        self.assertIsNone(row["failed_check"]["boolean_sum_mm3"])
        self.assertFalse(pairs6.equivalent(row, run(checks=[dict(page, boolean_status=1058)])))
        self.assertFalse(pairs6.equivalent(row, run(checks=[dict(page, intersection_mm3=[0.7])])))
        disagree = run(checks=[dict(page, boolean_status=0, boolean_mm3=[0.4])])
        self.assertEqual(disagree["failed_check"]["reason"], "volume_disagreement")
        self.assertEqual(disagree["failed_check"]["boolean_sum_mm3"], 0.4)
        self.assertEqual(disagree["status"], "unknown")
        empty = run(checks=[dict(page, boolean_status=0, intersection_mm3=[])])
        self.assertIsNone(empty["failed_check"]["interference_sum_mm3"])
        self.assertEqual(empty["status"], "unknown")

    @staticmethod
    def pair_nodes():
        def node(i):
            return SimpleNamespace(id=i, resolved=True, gap=False, space={"solids":1},
                                   box=[0,0,0,2,2,2])
        return node("a"), node("b")

    def test_invalid_check_cannot_count_as_zero_clearance(self):
        import pairs6
        a, b = self.pair_nodes()
        clear = dict(hit=False, boolean_status=0, intersection_mm3=[], boolean_mm3=[])
        witness = dict(body_counts=[1, 1], checks=[clear], distance_mm=0,
                       point_a_mm=[1, 1, 1], point_b_mm=[1, 1, 1])
        self.assertEqual(pairs6.solid_pair(witness, a, b, "one", True)["status"], "zero_within_tolerance")
        for bad in (dict(checks=[dict(clear, boolean_status=False)]), dict(checks=[None]),
                    dict(checks={}), dict(body_counts=[True, 1]), dict(checks="invalid")):
            result = pairs6.solid_pair(witness | bad, a, b, "one", True)
            self.assertEqual(result["status"], "unknown")
            self.assertIsNone(result["overlap_mm3"])

    def test_scan_absence_is_not_a_negative_interference_result(self):
        import clash6
        a,b,c = ("A","B"),("A","C"),("B","C")
        v = SimpleNamespace(pairs={k: {"status":"unknown"} for k in (a,b,c)},
                            detected={c: {"overlap_mm3":1.2}})
        clash6.annotate_pairs(v, "scan", {b: {"boolean_status"}})
        self.assertEqual([r["whole_scan"]["status"] for r in v.pairs.values()],
                         ["not_reported", "review", "overlap"])
        self.assertEqual(v.pairs[c]["whole_scan"]["overlap_mm3"], 1.2)

    def test_failed_validation_leaves_no_partial_link(self):
        with TemporaryDirectory() as tmp, patch.object(db, "HOME", Path(tmp)):
            stamp = dict(job="capture", state_sha="s", trace_sha="t")
            check = Mock(side_effect=ValueError("stale"))
            with self.assertRaisesRegex(ValueError, "stale"):
                g.publish("base", stamp, check)
            self.assertEqual(list(Path(tmp).rglob("*.json")), [])
            g.publish("base", stamp, lambda: None)
            g.publish("base", stamp, lambda: None)
            with self.assertRaises(ValueError):
                g.publish("base", dict(stamp, job="other"), lambda: None)
            link = db.collection_path("base")
            self.assertEqual(db.unjson(link.read_bytes()), stamp)
            self.assertEqual(list(Path(tmp).rglob("*.json")), [link])
            self.assertEqual(db.evidence_link("base", "scans"), link)
            self.assertEqual(db.evidence_link("base", "shapes"), link)
            self.assertEqual(db.evidence_link("base", "pairs", "capture"), link)
            self.assertNotEqual(db.evidence_link("base", "pairs", "another"), link)
            db.freeze(Path(tmp)/"scans"/"base.json", dict(stamp, job="conflict"))
            with self.assertRaises(ValueError):
                db.evidence_link("base", "scans")

    def test_single_and_combined_publication_choose_only_one(self):
        with TemporaryDirectory() as tmp, patch.object(db, "HOME", Path(tmp)):
            one = dict(job="scan", state_sha="s", trace_sha="t")
            both = dict(job="both", state_sha="b", trace_sha="t")
            with self.assertRaisesRegex(ValueError, "已有单步"):
                g.publish("first", both, lambda: db.register_single("first", "scans", one))
            self.assertFalse(db.collection_path("first").exists())
            self.assertEqual(db.unjson(db.evidence_link("first", "scans").read_bytes()), one)

            g.publish("second", both, lambda: None)
            with self.assertRaisesRegex(ValueError, "已有联合"):
                db.register_single("second", "shapes", one)
            self.assertFalse((Path(tmp)/"shapes"/"second.json").exists())
            self.assertEqual(db.unjson(db.collection_path("second").read_bytes()), both)

            with db.publishing("third"):
                with self.assertRaisesRegex(ValueError, "正在登记"):
                    db.register_single("third", "scans", one)
                with self.assertRaisesRegex(ValueError, "正在登记"):
                    g.publish("third", both, lambda: None)
                db.register_single("unrelated", "scans", one)
            g.publish("third", both, lambda: None)
            self.assertEqual(db.unjson(db.collection_path("third").read_bytes()), both)

    def test_optional_pairs_read_from_one_stamp(self):
        with TemporaryDirectory() as tmp, patch.object(db, "HOME", Path(tmp)):
            stamp = dict(job="capture", state_sha="s", trace_sha="t")
            g.publish("base", stamp, lambda: None)
            directory = Path(tmp)/"native"
            directory.mkdir()
            (directory / "pairs-3.json").write_bytes(b"{}")
            state = deepcopy(self.st)
            with patch.object(db,"read_state", return_value=(state,directory,"s")):
                self.assertEqual(db.pair_files("base")[0][0], "capture")
                del state["record_hashes"]["pairs-3.json"]
                self.assertEqual(db.pair_files("base"), ())
                del state["record_hashes"]["shape-2.json"]
                with self.assertRaises(ValueError):
                    db.pair_files("base")

    def test_path_order_independent_of_capture_ids(self):
        import pairs6

        def sample(ids):
            nodes = {i: SimpleNamespace(id=i, name=n, assembly=False, resolved=True,
                                        gap=False, space={"solids": 1})
                     for i, n in zip(ids, ("b/bolt-1", "a/bolt-1", "a/plate-1"))}
            return SimpleNamespace(nodes=nodes, get=nodes.__getitem__)

        v = sample(("1", "2", "3"))
        w = sample(("7", "0", "5"))
        requested = [("1", "2"), ("1", "3")]
        reversed_batch = [("5", "7"), ("0", "7")]
        expected = [dict(a="a/bolt-1", b="b/bolt-1"), dict(a="a/plate-1", b="b/bolt-1")]
        self.assertEqual(pairs6.requested_pairs(v, requested), expected)
        self.assertEqual(pairs6.requested_pairs(w, reversed_batch), expected)
        with self.assertRaisesRegex(ValueError, "重复配对"):
            pairs6.requested_pairs(v, [("1", "2"), ("2", "1")])
        old = pairs6.requested_pairs(v, requested, legacy_order=True)
        self.assertEqual(old[0], dict(a="b/bolt-1", b="a/bolt-1"))

        def key_for(rows):
            return "old" if rows == old else "latest"

        with TemporaryDirectory() as tmp, patch.object(db.snap, "HOME", Path(tmp)):
            self.assertEqual(pairs6.planned_pairs(v, requested, key_for), (expected, "latest"))
            (Path(tmp)/"jobs"/"old").mkdir(parents=True)
            self.assertEqual(pairs6.planned_pairs(v, requested, key_for), (old, "old"))
            (Path(tmp)/"jobs"/"latest").mkdir()
            self.assertEqual(pairs6.planned_pairs(v, requested, key_for), (expected, "latest"))

    def test_cli_and_repeated_pairs(self):
        with patch.object(g, "run", return_value="plan") as run:
            self.assertEqual(portal.main(["asm", "collect", "sample"]), "plan")
            run.assert_called_once_with(job="sample", requests=None, execute=False)
            portal.main(["asm", "collect", "sample", "--pair", "a", "b", "--pair", "b", "c", "--execute"])
            run.assert_called_with(job="sample", requests=[["a", "b"], ["b", "c"]], execute=True)
            with self.assertRaises(ValueError):
                portal.main(["asm", "collect", "sample", "--pair", "a"])


if __name__ == "__main__":
    unittest.main()
