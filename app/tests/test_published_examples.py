"""Read the archived evidence used by the quick start. No CAD process needed."""

from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import examples


class PublishedExamples(unittest.TestCase):
    def test_spacer_controls(self):
        report = examples.examples(job="make-704652985be796408ef9")
        self.assertFalse(report["release_approved"])
        self.assertFalse(report["current_files_checked"])
        controls = report["evidence_detail"]["controls"]
        self.assertEqual(len(controls), 2)
        self.assertEqual(
            {c["restore"]: c["still_added_or_increased_count"] for c in controls},
            {"cross_bore": 1, "length": 0},
        )

    def test_bushing_with_zero_mate_errors(self):
        report = examples.examples(text="轴套 20.4", signal="silent", limit=1)
        self.assertEqual(len(report["rows"]), 1)
        first = report["rows"][0]
        self.assertEqual(first["mate_error_count"], 0)
        self.assertEqual(first["added_pairs"], 4)

    def test_changed_evidence_is_rejected(self):
        with TemporaryDirectory() as folder:
            for key in ("BASE", "STATIC", "SUPPLEMENT"):
                with self.subTest(file=key):
                    copy = Path(folder) / (key + ".json")
                    copy.write_bytes(getattr(examples, key).read_bytes() + b" ")
                    with patch.object(examples, key, copy):
                        with self.assertRaises(ValueError):
                            examples.examples()


if __name__ == "__main__":
    unittest.main()
