import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
EXE = ROOT / "bin" / "swjob.exe"
sys.path.insert(0, str(ROOT))
import feedback


class FeedbackTests(unittest.TestCase):
    def test_sanitize_text_redacts_paths_unc_and_custom_terms(self):
        raw = (
            r"Error reading C:\Users\Alice\SecretProject\Part.SLDPRT "
            r"and C:/Users/Alice/Desktop/doc.md from \\fileserver\share\CAD "
            r"at CUSTOM_HOME_TOKEN for SecretBot"
        )
        with patch.dict(os.environ, {"SWJOB_HOME": r"D:\MySwHome"}):
            cleaned = feedback.sanitize_text(
                raw + r" inside D:\MySwHome\jobs\j1",
                extra_redact=["SecretBot", "CUSTOM_HOME_TOKEN"],
            )
        self.assertNotIn("Alice", cleaned)
        self.assertNotIn("SecretBot", cleaned)
        self.assertNotIn("CUSTOM_HOME_TOKEN", cleaned)
        self.assertNotIn("fileserver", cleaned)
        self.assertNotIn(r"D:\MySwHome", cleaned)
        self.assertIn("<USERPROFILE>", cleaned)
        self.assertIn("<UNC_SHARE>", cleaned)
        self.assertIn("<SWJOB_HOME>", cleaned)
        self.assertIn("<REDACTED>", cleaned)

    def test_should_suggest_feedback_classification(self):
        with patch.dict(os.environ, {"SWJOB_NO_FEEDBACK_HINT": "0"}):
            self.assertTrue(feedback.should_suggest_feedback(RuntimeError("boom")))
            self.assertTrue(feedback.should_suggest_feedback(KeyError("missing")))
            self.assertTrue(feedback.should_suggest_feedback(TypeError("bad")))
            self.assertTrue(
                feedback.should_suggest_feedback(json.JSONDecodeError("bad", "{", 1))
            )
            self.assertFalse(feedback.should_suggest_feedback(ValueError("未登记")))
            self.assertFalse(feedback.should_suggest_feedback(FileNotFoundError("no file")))
        with patch.dict(os.environ, {"SWJOB_NO_FEEDBACK_HINT": "1"}):
            self.assertFalse(feedback.should_suggest_feedback(RuntimeError("boom")))

    def test_issue_draft_generation_from_synthetic_job(self):
        with tempfile.TemporaryDirectory(prefix="swjob-fb-issue-") as tmpdir:
            home = Path(tmpdir)
            job_dir = home / "jobs" / "demo-fail"
            attempt = job_dir / "attempt-001"
            attempt.mkdir(parents=True)
            state = {
                "id": "demo-fail",
                "state": "needs_review",
                "engine": "inproc",
                "profile": "production",
                "number": 1,
                "attempt": str(attempt),
                "error": {
                    "code": "com_error",
                    "message": r"Failed at C:\Users\Alice\SecretBot\A.SLDASM",
                    "hresult": "0x80010105",
                },
                "session": {"exit": "abnormal", "exit_signalled": False},
                "last_operation": {"op": "drawing_sheet", "file": r"C:\Users\Alice\SecretBot\A.SLDASM"},
            }
            (job_dir / "state.json").write_text(json.dumps(state, ensure_ascii=False), encoding="utf-8")
            (attempt / "error.txt").write_text(
                r"System.Runtime.InteropServices.COMException: C:\Users\Alice\SecretBot\A.SLDASM",
                encoding="utf-8",
            )
            with patch.dict(os.environ, {"SWJOB_HOME": str(home)}):
                payload = feedback.build_payload(
                    job_id="demo-fail",
                    command=r"swjob.cmd sheet quick demo-fail C:\Users\Alice\SecretBot\A.SLDASM --execute",
                    summary="SecretBot A1 图纸导出异常",
                    redact=["SecretBot"],
                    run_doctor=False,
                )
        md = payload["markdown"]
        self.assertIn("### 想完成什么？实际发生了什么？", md)
        self.assertIn("### 怎么复现？", md)
        self.assertIn("### 使用环境", md)
        self.assertIn(feedback.ISSUE_URL, payload["url"])
        self.assertIn("gh issue create --repo songchengtie/solidworks-agent", payload["gh_command"])
        self.assertNotIn("Alice", md)
        self.assertNotIn("SecretBot", md)
        self.assertNotIn("Alice", payload["title"])
        self.assertNotIn("SecretBot", payload["title"])

    def test_pr_draft_generation_flags_cad_files(self):
        with tempfile.TemporaryDirectory(prefix="swjob-fb-pr-") as tmpdir:
            repo = Path(tmpdir)
            subprocess.run(["git", "init", "-q"], cwd=repo, check=True)
            subprocess.run(["git", "config", "user.email", "dev@example.com"], cwd=repo, check=True)
            subprocess.run(["git", "config", "user.name", "Dev"], cwd=repo, check=True)
            target = repo / "helper.py"
            target.write_text("print('v1')\n", encoding="utf-8")
            subprocess.run(["git", "add", "helper.py"], cwd=repo, check=True)
            subprocess.run(["git", "commit", "-q", "-m", "init"], cwd=repo, check=True)
            target.write_text("print('v2')\n", encoding="utf-8")
            (repo / "secret.SLDPRT").write_bytes(b"fake cad")

            payload = feedback.build_payload(
                summary="fix: improve error handling",
                pr_mode=True,
                run_doctor=False,
                repo_dir=repo,
            )
        self.assertEqual(payload["pr"]["cad_warnings"], ["secret.SLDPRT"])
        self.assertIn("helper.py", payload["pr"]["changed_files"])
        self.assertIn("## 解决了什么问题？", payload["markdown"])
        self.assertIn("## 改了什么？", payload["markdown"])
        self.assertIn("## 怎么验证的？", payload["markdown"])
        self.assertIn("secret.SLDPRT", payload["markdown"])
        self.assertEqual(payload["url"], feedback.PR_URL)

    def test_swjob_help_and_error_feedback_behavior(self):
        if not EXE.is_file():
            self.skipTest("swjob.exe not built")
        with tempfile.TemporaryDirectory(prefix="swjob-fb-cli-") as tmpdir:
            home = Path(tmpdir)
            env = dict(os.environ, SWJOB_HOME=str(home), SWJOB_OFFLINE_ONLY="1")

            help_proc = subprocess.run(
                [str(EXE), "help", "--json"],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=env,
                check=False,
            )
            self.assertEqual(help_proc.returncode, 0, help_proc.stderr)
            help_data = json.loads(help_proc.stdout.lstrip("\ufeff"))
            self.assertIn("feedback", help_data)
            self.assertEqual(help_data["feedback"]["issue_url"], feedback.ISSUE_URL)
            self.assertEqual(help_data["feedback"]["pr_url"], feedback.PR_URL)

            # Routine validation rejection must NOT attach feedback nagging.
            bad_manifest = home / "bad.json"
            bad_manifest.write_text(
                json.dumps(
                    {
                        "schema": 1,
                        "id": "../bad",
                        "units": "mm-deg",
                        "source": str(home),
                        "steps": [{"op": "empty"}],
                    }
                ),
                encoding="utf-8",
            )
            plan_proc = subprocess.run(
                [str(EXE), "plan", str(bad_manifest), "--json"],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=env,
                check=False,
            )
            self.assertEqual(plan_proc.returncode, 2)
            plan_data = json.loads(plan_proc.stdout.lstrip("\ufeff"))
            self.assertEqual(plan_data["error"]["code"], "bad_id")
            self.assertNotIn("feedback", plan_data)

            # Synthetic needs_review job MUST emit feedback hint in brief.
            job_dir = home / "jobs" / "review-case"
            attempt = job_dir / "attempt-001"
            attempt.mkdir(parents=True)
            (job_dir / "state.json").write_text(
                json.dumps(
                    {
                        "id": "review-case",
                        "state": "needs_review",
                        "engine": "inproc",
                        "number": 1,
                        "attempt": str(attempt),
                        "error": {"code": "com_error", "message": "RPC failed", "hresult": "0x800706be"},
                        "session": {"exit": "abnormal", "exit_signalled": False},
                    }
                ),
                encoding="utf-8",
            )
            brief_proc = subprocess.run(
                [str(EXE), "brief", "review-case", "--json"],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=env,
                check=False,
            )
            self.assertEqual(brief_proc.returncode, 0, brief_proc.stderr)
            brief_data = json.loads(brief_proc.stdout.lstrip("\ufeff"))
            self.assertIsInstance(brief_data.get("feedback"), dict)
            self.assertEqual(
                brief_data["feedback"]["helper_command"],
                "swjob.cmd feedback --job review-case",
            )

    def test_portal_feedback_cli_json(self):
        proc = subprocess.run(
            [
                sys.executable,
                "-X",
                "utf8",
                "-B",
                str(ROOT / "portal.py"),
                "feedback",
                "--no-doctor",
                "--format",
                "json",
            ],
            cwd=ROOT,
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        data = json.loads(proc.stdout)
        self.assertEqual(data["mode"], "issue")
        self.assertEqual(data["repo"], feedback.REPO)
        self.assertIn(feedback.ISSUE_URL, data["url"])

    def test_mcp_instructions_include_proactive_feedback(self):
        server6_text = (ROOT / "server6.py").read_text(encoding="utf-8")
        swai_text = (ROOT / "swai.py").read_text(encoding="utf-8")
        for name, text in (("server6.py", server6_text), ("swai.py", swai_text)):
            with self.subTest(file=name):
                self.assertIn("songchengtie/solidworks-agent", text)
                self.assertIn("swmodel.cmd feedback", text)
                self.assertIn("Issue", text)
                self.assertIn("PR", text)


if __name__ == "__main__":
    unittest.main()
