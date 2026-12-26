"""Exercise the Windows .NET process handoff without launching a CAD program."""
from __future__ import annotations

import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest

APP = Path(__file__).resolve().parents[1]
PS = r"""
$ErrorActionPreference = "Stop"
$info = [Diagnostics.ProcessStartInfo]::new($env:SW_TEST_PY)
$info.Arguments = '-I -B "' + $env:SW_TEST_CHILD + '"'
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$info.EnvironmentVariables["SW_TEST_RELAY"] = "yes"
$hostType = [Reflection.Assembly]::LoadFrom($env:SW_TEST_CLI).GetType('SwJob.Host')
$spawn = $hostType.GetMethod("StartWorkerProcess", [Reflection.BindingFlags]"Static,NonPublic")
$child = $spawn.Invoke($null, [object[]]@($info))
if ($env:SW_TEST_EXIT -eq "1") {
    if (-not $child.WaitForExit(10000)) {throw "child did not exit"}
    if ($child.Handle -eq [IntPtr]::Zero -or -not $child.HasExited -or $child.ExitCode -ne 37) {
        throw "final exit code unavailable"
    }
}
$child.Dispose()
[Console]::Out.WriteLine("launcher exited")
"""
CHILD = """
from pathlib import Path
import os, time
folder = Path(__file__).parent
assert os.environ.get("SW_TEST_RELAY") == "yes"
(folder / "started").touch()
until = time.monotonic() + 15
while not (folder / "release").exists() and time.monotonic() < until:
    time.sleep(.05)
(folder / "done").touch()
"""


@unittest.skipUnless(sys.platform == "win32", "Windows .NET launcher")
class ProcessPipes(unittest.TestCase):
    def test_worker_handle_survives_process_exit(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            child = folder / "出口 with spaces.py"
            child.write_text("import time; time.sleep(.3); raise SystemExit(37)", encoding="utf-8")
            script = folder / "launch.ps1"
            script.write_text(PS, encoding="utf-8-sig")
            env = dict(os.environ, SW_TEST_CLI=str(APP / "bin" / "swjob.exe"),
                       SW_TEST_CHILD=str(child), SW_TEST_PY=sys.executable, SW_TEST_EXIT="1")
            result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-File", str(script)],
                                    env=env, capture_output=True, timeout=30,
                                    creationflags=subprocess.CREATE_NO_WINDOW)
            self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
            self.assertEqual(result.stdout.strip(), b"launcher exited")

    def test_preserved_worker_does_not_keep_result_pipes_open(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            child = folder / "wait_for_release.py"
            child.write_text(CHILD, encoding="utf-8")
            script = folder / "launch.ps1"
            script.write_text(PS, encoding="utf-8-sig")
            env = dict(os.environ, SW_TEST_CLI=str(APP / "bin" / "swjob.exe"),
                       SW_TEST_CHILD=str(child), SW_TEST_PY=sys.executable, SW_TEST_EXIT="0")
            with subprocess.Popen(["powershell.exe", "-NoProfile", "-NonInteractive", "-File", str(script)],
                                  env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as launcher:
                code = None
                blocked = False
                try:
                    code = launcher.wait(timeout=30)
                    try:
                        out, err = launcher.communicate(timeout=2)
                    except subprocess.TimeoutExpired:
                        blocked = True
                finally:
                    (folder / "release").touch()
                    out, err = launcher.communicate(timeout=20)
                    deadline = time.monotonic() + 8
                    while not (folder / "done").exists() and time.monotonic() < deadline and code == 0:
                        time.sleep(.05)
                self.assertEqual(code, 0, err.decode(errors="replace"))
                self.assertEqual(out.strip(), b"launcher exited")
                self.assertEqual(err, b"")
                self.assertTrue((folder / "started").exists() and (folder / "done").exists())
                self.assertFalse(blocked, "child kept stdout or stderr open after the launcher exited")


if __name__ == "__main__":
    unittest.main()
