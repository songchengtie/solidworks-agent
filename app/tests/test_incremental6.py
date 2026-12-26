import sys
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from incremental6 import invalidation_plan


class FakeView:
    def __init__(self, names, docs):
        self.file = "车.SLDASM"
        self.config = "默认"
        self.docs = {(file, config): {} for file, config in docs}
        self.paths = {"": "root"}
        self.nodes = {
            "root": SimpleNamespace(name="", doc=(self.file, self.config), parent=None)
        }
        for path, file, config, parent in names:
            ident = path.replace("/", "_")
            self.paths[path] = ident
            self.nodes[ident] = SimpleNamespace(
                name=path, doc=(file, config), parent=self.paths[parent]
            )

    def chain(self, ident):
        result = []
        while ident and ident != "root":
            result.append(ident)
            ident = self.nodes[ident].parent
        return list(reversed(result))


class IncrementalPlanTests(unittest.TestCase):
    def setUp(self):
        docs = [("车.SLDASM", "默认"), ("垫.SLDPRT", "默认"), ("螺钉.SLDPRT", "默认")]
        names = [
            ("模块/垫", "垫.SLDPRT", "默认", ""),
            ("模块/螺钉", "螺钉.SLDPRT", "默认", ""),
        ]
        self.before = FakeView(names, docs)
        self.after = FakeView(names, docs)

    def test_unchanged_reuses_everything(self):
        result = invalidation_plan(self.before, self.after, [], [], {"changes": 0}, [])
        self.assertEqual(result["mode"], "reuse_unchanged")
        self.assertEqual(result["invalidated"], [])
        self.assertFalse(result["fallback_full_reread"])
        self.assertEqual(len(result["reusable_documents"]), 3)

    def test_placement_invalidates_affected_evidence(self):
        ident = self.before.paths["模块/垫"]
        row = {
            "path": "模块/垫",
            "before": ident,
            "after": self.after.paths["模块/垫"],
            "changes": ["placement"],
        }
        result = invalidation_plan(self.before, self.after, [row], [], {"changes": 0}, [])
        self.assertEqual(result["mode"], "invalidate_affected")
        self.assertEqual(result["affected_instances"], ["模块/垫"])
        self.assertEqual(result["dependency_scopes"], ["root", "模块/垫"])
        self.assertEqual(result["invalidated"], ["trace", "mates", "pairs", "shapes", "clashes"])
        self.assertFalse(result["fallback_full_reread"])

    def test_unmatched_path_falls_back_to_full_reread(self):
        ident = self.after.paths["模块/垫"]
        row = {"path": "模块/垫", "before": None, "after": ident, "changes": ["added"]}
        result = invalidation_plan(self.before, self.after, [row], [], {"changes": 0}, [])
        self.assertEqual(result["mode"], "full_reread")
        self.assertTrue(result["fallback_full_reread"])
        self.assertEqual(result["invalidated"], ["trace", "mates", "pairs", "shapes", "clashes"])
        self.assertEqual(len(result["affected_documents"]), 3)

    def test_mate_change_keeps_shape_cache(self):
        result = invalidation_plan(
            self.before,
            self.after,
            [],
            [{"scope": "模块", "name": "同心1", "changes": "modified"}],
            {"changes": 0},
            [],
        )
        self.assertEqual(result["invalidated"], ["trace", "mates", "pairs", "clashes"])
        self.assertNotIn("shapes", result["invalidated"])

    def test_overlap_only_keeps_trace_cache(self):
        result = invalidation_plan(
            self.before,
            self.after,
            [],
            [],
            {"changes": 1, "excluded_keys": 0},
            [{"pair": ("模块/垫", "模块/螺钉"), "change": "increased"}],
        )
        self.assertEqual(result["invalidated"], ["clashes"])

    def test_excluded_overlaps_do_not_grant_reuse(self):
        result = invalidation_plan(self.before, self.after, [], [], {"excluded_keys": 1}, [])
        self.assertEqual(result["invalidated"], ["clashes"])
        self.assertEqual(result["mode"], "invalidate_affected")

    def test_incomplete_overlap_scan_is_not_equivalence(self):
        result = invalidation_plan(self.before, self.after, [], [],
                                   {"both_measured": True, "comparable_all": False}, [])
        self.assertEqual(result["invalidated"], ["clashes"])


if __name__ == "__main__":
    unittest.main()
