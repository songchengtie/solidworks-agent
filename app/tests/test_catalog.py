"""Exercise catalog listing and cache invalidation using synthetic sealed records."""
from contextlib import ExitStack
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import records6 as db


class Catalog(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        base = Path(stack.enter_context(tempfile.TemporaryDirectory())).resolve()
        self.maps = base / "maps"
        self.maps.mkdir()
        self.exe = base / "swjob.exe"
        for path in db._collector_files(self.exe).values():
            path.write_bytes(b"test-only-" + path.name.encode())
        stack.enter_context(patch.object(db, "HOME", base))
        stack.enter_context(patch.object(db, "CATALOG", self.maps))
        stack.enter_context(patch.object(db, "EXE", self.exe))
        stack.enter_context(patch.object(db.snap, "HOME", base))
        stack.enter_context(patch("clash6.pointer", return_value=None))
        stack.enter_context(patch.object(db, "View", return_value=object()))
        self.addCleanup(db.validated_state.cache_clear)
        self.addCleanup(db._load.cache_clear)

    def make_job(self, job, *, old=False, pending=False):
        runtime = db._collector(self.exe)
        if old:
            runtime["cli"] = "0" * 64
        folder = db.snap.HOME / "jobs" / job / "attempt-001"
        folder.mkdir(parents=True)
        req = dict(source=str(folder / "source"), steps=[dict(file="A.SLDASM", config="test")])
        store = {}
        for name, obj in [("request.json", req), ("trace-1.json", {"fixture": True})]:
            raw = db.encode(obj).encode()
            (folder / name).write_bytes(raw)
            store[name] = db.sha(raw)
        session = dict(exit="clean", doc_count=0, frame_restored=True, cwd_restored=True,
                       options_before=[True, True, False], options_after=[True, True, False],
                       addin=dict(before=1, restored=1, after_exit=1, pending_exit=pending))
        state = dict(id=job, state="succeeded", at="time", number=1, attempt=str(folder), saved=False,
                     changed=[], engine="inproc", runtime=runtime, session=session, record_hashes=store)
        raw = db.encode(state).encode()
        (folder.parent / "state.json").write_bytes(raw)
        db.freeze(self.maps / (job + ".json"), dict(job=job, schema=db.VERSION,
                  state_sha=db.sha(raw), trace_sha=store["trace-1.json"]))
        return folder

    def test_distinguish_unreadable_old_and_incomplete_before_paging(self):
        self.make_job("a-old", old=True)
        self.make_job("b-pending", pending=True)
        self.make_job("c-match")
        self.make_job("d-match")
        (self.maps / "broken.json").write_bytes(b"{}")
        rows = {r["job"]: r for r in db.listing()["rows"]}
        self.assertEqual(rows["a-old"]["reason"], "collector_mismatch")
        self.assertEqual(rows["b-pending"]["reason"], "incomplete_session")
        self.assertEqual(rows["broken"]["reason"], "invalid_record")
        self.assertEqual(db.listing(text="other")["total"], 0)
        self.assertEqual(db.listing(text="broken")["total"], 1)
        result = db.listing(0, 1, "source test", True)
        self.assertEqual((result["total"], result["next_offset"], result["rows"][0]["job"]), (2, 1, "c-match"))
        self.assertFalse(result["source_checked_now"])
        self.assertEqual(db.listing(1, 1, compatible_only=True)["rows"][0]["job"], "d-match")

    def test_cached_view_cannot_mask_a_replaced_collector(self):
        self.make_job("current")
        self.assertIs(db.opened("current"), db.opened("current"))
        for path in db._collector_files(self.exe).values():
            with self.subTest(file=path.name):
                original = path.read_bytes()
                path.write_bytes(original + b" replaced")
                with self.assertRaisesRegex(ValueError, "采集器版本不符"):
                    db.opened("current")
                self.assertEqual(db.listing(compatible_only=True)["total"], 0)
                path.write_bytes(original)
                self.assertIsNotNone(db.opened("current"))

    def test_missing_binary_and_mutated_record_do_not_match(self):
        folder = self.make_job("current")
        self.assertEqual(db.listing(compatible_only=True)["total"], 1)
        self.exe.unlink()
        self.assertEqual(db.listing()["rows"][0]["reason"], "collector_unavailable")
        self.assertEqual(db.listing(compatible_only=True)["total"], 0)
        (folder.parent / "state.json").write_bytes(b"{}")
        self.assertEqual(db.listing()["rows"][0]["reason"], "invalid_record")

    def test_attempt_alias_is_resolved_and_wrong_attempt_is_rejected(self):
        folder = self.make_job("current")
        state = folder.parent / "state.json"
        raw = db.unjson(state.read_bytes())
        raw["attempt"] = str(folder / ".." / folder.name)
        state.write_bytes(db.encode(raw).encode())
        self.assertEqual(db.state("current")[1], folder)
        raw["attempt"] = str(folder.parent / "attempt-002")
        state.write_bytes(db.encode(raw).encode())
        with self.assertRaisesRegex(ValueError, "工位不一致"):
            db.state("current")


if __name__ == "__main__":
    unittest.main()
