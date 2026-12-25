import json
import subprocess
import sys
import unittest
from unittest.mock import patch
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


class PortalTests(unittest.TestCase):
    def test_invalidate_without_scan_report_returns_zero_overlap_changes(self):
        sys.path.insert(0, str(ROOT))
        import server6

        compared = {
            "before_snapshot": "before-seed",
            "snapshot": "after-seed",
            "changed_instances": 0,
            "changed_mates": 0,
            "overlap_comparison": {"both_measured": False},
            "cache_plan": {"mode": "reuse_unchanged"},
        }
        with patch.object(server6, "opened", side_effect=[object(), object()]), patch.object(
            server6, "compare", return_value=compared
        ):
            result = server6.assembly_invalidate("before", "after")
        self.assertEqual(result["overlap_changes"], 0)
        self.assertEqual(result["cache_plan"]["mode"], "reuse_unchanged")

    def test_capture_gate_allows_idle_existing_sw_process(self):
        sys.path.insert(0, str(ROOT))
        import records6

        self.assertTrue(
            records6.capture_ready(
                {"inproc_ready": True, "lock_state": "free", "pids": [28228]}
            )
        )
        self.assertFalse(
            records6.capture_ready(
                {"inproc_ready": True, "lock_state": "held", "pids": [28228]}
            )
        )

    def test_invalidate_cli_does_not_pass_paging_args(self):
        result = subprocess.run(
            [
                sys.executable,
                "-X",
                "utf8",
                "-B",
                str(ROOT / "portal.py"),
                "asm",
                "invalidate",
                "missing-a",
                "missing-b",
            ],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )
        payload = json.loads(result.stdout)
        self.assertEqual(result.returncode, 2)
        self.assertEqual(payload["error"]["code"], "ValueError")
        self.assertIn("未登记", payload["error"]["detail"])
        self.assertNotIn("unexpected keyword argument", payload["error"]["detail"])
