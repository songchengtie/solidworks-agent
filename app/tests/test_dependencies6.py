"""Offline dependency hints must preserve root scope, ambiguity and evidence checks."""
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import dependencies6 as deps
import records6 as db


class Candidates(unittest.TestCase):
    def setUp(self):
        self.inputs = {"A/main.SLDASM": "root", "A/ref/sub.SLDASM": "sub", "A2/x.SLDPRT": "x",
                       "B/X.sldprt": "x", "A/dir/y.SLDPRT": "y", "A/dir/z.SLDPRT": "z",
                       "B/Y.SLDPRT": "different", "A/z.SLDPRT": "other"}
        self.rows = [dict(file="A/main.SLDASM",
                          issues=[dict(file="A/main.SLDASM", name="X.SLDPRT", code="missing_dependency"),
                                  dict(file="A/ref/sub.SLDASM", name="unknown.SLDPRT", code="missing_dependency"),
                                  dict(file="A/ref/sub.SLDASM", name="z.SLDPRT", code="ambiguous_dependency")],
                          path_review=[dict(file="A/main.SLDASM", name="Y.SLDPRT", different_directory=True,
                                            candidate="A/dir/y.SLDPRT"),
                                       dict(file="A/main.SLDASM", name="z.SLDPRT", different_directory=False,
                                            candidate="A/z.SLDPRT")])]

    def test_missing_never_reclassified_by_sibling_or_same_hash(self):
        items = deps.hints(self.rows, self.inputs)
        match, miss, ambiguous, indirect, local = items
        self.assertEqual(deps.counts(items), {
            "by_kind": dict(missing=2, missing_configuration=None, ambiguous=1, indirect=1, duplicates=1),
            "missing_with_name_match": 1, "indirect_without_local": 1, "conflicting_rows": 2})
        self.assertEqual((match["kind"], match["in_scope"], match["candidates"], match["distinct_content"]),
                         ("missing", 0, 2, 1))
        self.assertIsNone(match["preflight_candidate"])
        self.assertFalse(match["beside_owner"])
        self.assertEqual(miss["owner_relative"], "A/ref/unknown.SLDPRT")
        self.assertFalse(miss["candidates"])
        self.assertFalse(ambiguous["beside_owner"])
        self.assertTrue(ambiguous["conflicts"])
        self.assertFalse(indirect["conflicts"])
        self.assertEqual(indirect["paths"], ["A/dir/y.SLDPRT"])
        self.assertTrue(local["beside_owner"])
        self.assertTrue(local["conflicts"])

    def test_truncate_paths_after_counting_distinct_content(self):
        self.inputs.update({f"C{i}/X.SLDPRT":str(i) for i in range(20)})
        row = deps.hints(self.rows, self.inputs)[0]
        self.assertEqual((len(row["paths"]), row["candidates"], row["distinct_content"]), (12, 22, 21))
        self.assertTrue(row["paths_truncated"])
        self.assertTrue(row["conflicts"])

    def test_name_and_owner_scope_do_not_expand_unicode(self):
        root = "Maß/Main.SLDASM"
        inputs = {root: "root", "Maß/gear/FLÜGEL.SLDPRT": "g",
                  "Mass/FLÜGEL.SLDPRT": "other", "Maß/Strasse.SLDPRT": "s",
                  "Maß/fi.SLDPRT": "f"}
        row = dict(file=root, issues=[
            dict(file=root, name="Straße.sldprt", code="missing_dependency"),
            dict(file=root, name="ﬁ.sldprt", code="missing_dependency")],
            path_review=[dict(file=root, name="flügel.sldprt",
                              different_directory=True,
                              candidate="Maß/gear/FLÜGEL.SLDPRT")])
        first, second, indirect = deps.hints([row], inputs)
        self.assertEqual((first["paths"], second["paths"]), ([], []))
        self.assertEqual(indirect["paths"], ["Maß/gear/FLÜGEL.SLDPRT"])
        self.assertFalse(indirect["beside_owner"])
        self.assertFalse(indirect["conflicts"])

    def test_root_filter_and_request_preserve_distinct_unicode_names(self):
        roots = ["Maß/main.SLDASM", "Mass/main.SLDASM"]
        request = dict(id="read", steps=[dict(op="dependencies", preflight=True, files=roots)])
        inputs = dict.fromkeys(roots, "root")
        rows = [dict(file=f, issues=[], path_review=[]) for f in roots]
        records = {"request.json": request, "input.json": inputs, "output.json": inputs,
                   "references-1.json": rows}
        with (patch.object(db, "state", return_value=({}, Path(), "same")),
              patch.object(db, "sealed"), patch.object(db, "native_status"),
              patch.object(deps.snap, "load", side_effect=lambda s, d, name: records[name])):
            self.assertEqual(deps.report("read", file="Maß\\MAIN.sldasm")["assemblies"], 1)
            rows.reverse()
            with self.assertRaisesRegex(ValueError, "清单不一致"):
                deps.report("read")
            rows[1] = rows[0]
            request["steps"][0]["files"] = ["Mass/main.SLDASM", "Mass/MAIN.SLDASM"]
            with self.assertRaisesRegex(ValueError, "路径重复"):
                deps.report("read")

    def test_configuration_shortfall_is_not_a_missing_file(self):
        self.rows[0]["issues"] = [dict(file="A/main.SLDASM", name="z.SLDPRT",
                                       code="missing_configuration", missing=["small", "large"])]
        self.rows[0]["configuration_view"] = dict(review=True, opened=True, unmatched_library=["other"],
                                                  entries=[dict(status="missing_configuration")])
        items = deps.hints(self.rows, self.inputs)
        self.assertEqual(items[0]["missing_configurations"], ["small", "large"])
        self.assertTrue(items[0]["beside_owner"])
        self.assertEqual(deps.counts(items, True)["by_kind"]["missing_configuration"], 1)
        self.assertEqual(deps.counts(items, True)["by_kind"]["missing"], 0)
        with self.assertRaises(ValueError):
            deps.counts(items, False)
        coverage = deps.config_coverage(self.rows, True)
        self.assertEqual(coverage["review_roots"], ["A/main.SLDASM"])
        self.assertEqual(coverage["by_status"], {"missing_configuration": 1})
        self.assertEqual(coverage["unmatched_library"], 1)
        with self.assertRaises(ValueError):
            deps.config_coverage(self.rows, False)

    def test_report_filter_page_and_current_state_change(self):
        request = dict(id="read", steps=[dict(op="dependencies", preflight=True, files=["A/main.SLDASM"])])
        records = {"request.json": request, "input.json": self.inputs, "output.json": self.inputs,
                   "references-1.json": self.rows}
        record = ({}, Path(), "before")
        with (patch.object(db, "state", return_value=record) as state, patch.object(db, "sealed"),
              patch.object(deps.snap, "load", side_effect=lambda s, d, name: records[name]),
              patch.object(db, "native_status") as verify):
            result = deps.report("read", file="a\\Main.SLDASM", kind="missing", limit=1)
            self.assertEqual((result["total"], result["next_offset"]), (2, 1))
            self.assertEqual(result["counts"]["by_kind"]["indirect"], 1)
            verify.assert_called_once_with("read", len(self.inputs))
            self.assertIsNone(result["configuration_coverage"]["review_count"])
            with self.assertRaisesRegex(ValueError, "未读取配置"):
                deps.report("read", kind="missing_configuration")
            for args in (dict(file="main.SLDASM"), dict(kind="all"), dict(limit=0), dict(offset=-1)):
                with self.assertRaises(ValueError):
                    deps.report("read", **args)
            request["steps"][0]["preflight"] = False
            with self.assertRaisesRegex(ValueError, "preflight"):
                deps.report("read")
            request["steps"][0]["preflight"] = True
            records["output.json"] = {}
            with self.assertRaisesRegex(ValueError, "输入输出"):
                deps.report("read")
            records["output.json"] = self.inputs
            state.side_effect = [record, ({}, Path(), "after")]
            with self.assertRaisesRegex(ValueError, "变更"):
                deps.report("read")
