"""The full local feedback payload must honor masking before producing links."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from urllib.parse import unquote

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import feedback


class FeedbackPrivacy(unittest.TestCase):
    def test_complete_paths_without_hiding_web_links(self):
        with patch.object(feedback, "_env_replacements", return_value=[
                (r"C:\Users\Sample", "<USERPROFILE>"),
                (r"D:\Lab Data", "<SWJOB_HOME>")]):
            paths = [r"D:\RedTeam Alpha\folder\A.sldasm", r"C:\Users\Sample\RedTeam\B.sldprt",
                     r"\\FakeHost\Share\RedTeam\C.step", "/opt/RedTeam/D.sldprt",
                     "F:/RedTeam/assembly/E.sldasm", r"C:\Users\Sample2\RedTeam\F.sldprt",
                     r"D:\Lab Data\RedTeam\G.sldprt", r"D:\Lab Data2\RedTeam\H.sldprt"]
            safe = feedback.sanitize_text(' '.join(f'"{p}"' for p in paths) + " https://example.org/a/b")
        for term in ("RedTeam", "FakeHost", "Sample2", "sldprt", "<USERPROFILE>2", "<SWJOB_HOME>2"):
            self.assertNotIn(term, safe)
        self.assertIn("https://example.org/a/b", safe)
        self.assertIn("<SWJOB_HOME>", safe)
        self.assertIn("<UNC_SHARE>", safe)

    def test_all_job_values_are_sanitized_before_title_url_and_markdown(self):
        with tempfile.TemporaryDirectory() as td, patch.dict(os.environ, {"SWJOB_HOME": td}):
            home = Path(td)
            job = home / "jobs" / "fake-job"
            attempt = job / "attempt-001"
            attempt.mkdir(parents=True)
            path = r"D:\Private Team\assembly.sldasm"
            state = dict(number=1, state="failed", engine="inproc", profile="fake-profile",
                         attempt=str(attempt), error={"code": "fake-error", "message": f"could not open {path}"},
                         last_operation={"op": "trace", "stage": "resolved", "file": "secret.sldasm",
                                         "config": "secret-config", "detail": {"local": "secret-detail"},
                                         "path": path, "fake-job": "fake-profile"})
            (job / "state.json").write_text(json.dumps(state), encoding="utf-8")
            (attempt / "error.txt").write_text(path, encoding="utf-8")
            draft = feedback.build_payload(job_id="fake-job", command="open "+path, out_file=path+".md",
                                           repo_dir=home, run_doctor=False,
                                           redact=["fake-job", "fake-error", "fake-profile"])
            missing = feedback.build_payload(job_id="fake-missing", redact=["fake-missing"], repo_dir=home,
                                             run_doctor=False)
        self.assertIn("could not open", draft["title"])
        self.assertIn("resolved", draft["job"]["last_operation"])
        for term in ("Private Team", "assembly.sldasm", "fake-job", "fake-error", "fake-profile", "fake-missing",
                     "secret.sldasm", "secret-config", "secret-detail"):
            self.assertNotIn(term, unquote(json.dumps([draft, missing], ensure_ascii=False)))

    def test_redact_before_truncation_and_quote_powershell_title(self):
        with tempfile.TemporaryDirectory() as td:
            for pr in (False, True):
                draft = feedback.build_payload(pr_mode=pr, summary="it's \"quoted\" $x " + "a"*59 + "PrivateTerm",
                                               repo_dir=Path(td), run_doctor=False, redact=["PrivateTerm"])
                self.assertNotIn("Priv", unquote(json.dumps(draft)))
                self.assertIn("--title 'it''s \"quoted\" $x ", draft["gh_command"])
                self.assertLessEqual(len(draft["title"]), 80)

    def test_untracked_nested_cad_and_renamed_files_use_decoded_git_paths(self):
        with tempfile.TemporaryDirectory() as td:
            repo = Path(td)

            def git(*args):
                subprocess.run(["git", *args], cwd=repo, capture_output=True, check=True)

            git("init", "-q")
            git("config", "core.quotePath", "true")
            (repo / "old.txt").write_text("hello", encoding="utf-8")
            (repo / "假项目.py").write_text("one\n", encoding="utf-8")
            git("add", ".")
            git("-c", "user.email=test@example.org", "-c", "user.name=Test", "commit", "-qm", "seed")
            git("mv", "old.txt", "renamed.stp")
            (repo / "假项目.py").write_text("two\n", encoding="utf-8")
            folder = repo / "nested"
            folder.mkdir()
            (folder / "假项目.SLDPRT").write_bytes(b"fixture")
            draft = feedback.build_payload(pr_mode=True, repo_dir=repo, run_doctor=False, redact=["假项目"])
        self.assertEqual(set(draft["pr"]["cad_warnings"]), {"nested/<REDACTED>.SLDPRT", "renamed.stp"})
        self.assertNotIn("old.txt", draft["pr"]["changed_files"])
        self.assertNotIn("假项目", str(draft))
        self.assertNotIn(r"\345", str(draft))


if __name__ == "__main__":
    unittest.main()
