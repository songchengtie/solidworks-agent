import sys
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from incremental6 import invalidation_plan, scan_cad_hashes, source_delta


class SourceInventoryTests(unittest.TestCase):
    def test_distinct_casefold_siblings_remain_distinct(self):
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            for name in ("mass.SLDPRT", "maß.SLDPRT"):
                (root / name).write_bytes(b"part")
            base = scan_cad_hashes(root)
            self.assertEqual(len(base), 2)
            self.assertEqual(source_delta(base, root)["unchanged_files"], 2)
            for name in base:
                with self.subTest(name=name):
                    (root / name).write_bytes(b"edit")
                    delta = source_delta(base, root)
                    self.assertEqual(delta["mode"], "incremental_reread")
                    self.assertEqual(delta["changed_files"], [name])
                    self.assertEqual(delta["unchanged_files"], 1)
                    (root / name).write_bytes(b"part")

    def test_remove_casefold_sibling_and_rename_with_identical_bytes(self):
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            first, second = "mass.SLDPRT", "maß.SLDPRT"
            (root / second).write_bytes(b"same")
            digest = scan_cad_hashes(root)[second]
            renamed = source_delta({first: digest}, root)
            self.assertEqual(renamed["mode"], "incremental_reread")
            self.assertEqual((renamed["added_files"], renamed["removed_files"]), ([second], [first]))
            dropped = source_delta({first: digest, second: digest}, root)
            self.assertEqual(dropped["removed_files"], [first])
            self.assertEqual(dropped["unchanged_files"], 1)

    def test_extension_only_name_is_in_native_inventory(self):
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / ".STEP").write_bytes(b"input")
            self.assertEqual(source_delta({}, root)["added_files"], [".STEP"])
            base = scan_cad_hashes(root)
            self.assertEqual(source_delta({".STEP": base[".STEP"].upper()}, root)["mode"], "reuse_unchanged")

    def test_exact_relative_spelling_matches_native_verification(self):
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "Sub").mkdir()
            (root / "Sub" / "part.SLDPRT").write_bytes(b"unchanged")
            digest = scan_cad_hashes(root)["Sub/part.SLDPRT"]
            change = source_delta({"sub/part.SLDPRT": digest}, root)
            self.assertEqual(change["removed_files"], ["sub/part.SLDPRT"])
            self.assertEqual(change["added_files"], ["Sub/part.SLDPRT"])

    @unittest.skipUnless(sys.platform == "win32", "Windows directory junction")
    def test_junction_does_not_add_external_cad(self):
        import _winapi
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            source, external = Path(tmp) / "src", Path(tmp) / "outside"
            source.mkdir()
            external.mkdir()
            (source / "root.SLDASM").write_bytes(b"assembly")
            (external / "child.SLDPRT").write_bytes(b"unrelated")
            base = scan_cad_hashes(source)
            link = source / "linked"
            _winapi.CreateJunction(str(external), str(link))
            try:
                self.assertEqual(source_delta(base, source)["mode"], "reuse_unchanged")
                self.assertEqual(scan_cad_hashes(source), base)
            finally:
                link.rmdir()

    def test_nested_inputs_are_relative_and_case_insensitive_for_extensions(self):
        from tempfile import TemporaryDirectory

        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            for name in ("sub/part.SldPrt", "sub/~$part.SLDPRT", "TMP/x.step", "old.txt"):
                path = root / name
                path.parent.mkdir(exist_ok=True)
                path.write_bytes(b"model")
            self.assertEqual(list(scan_cad_hashes(root)), ["sub/part.SldPrt"])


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
