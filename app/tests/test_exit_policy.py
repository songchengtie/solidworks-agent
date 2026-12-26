"""Check the late-exit policy with simulated time, process and add-in state."""
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
PS = r"""
$ErrorActionPreference = "Stop"
$hostType = [Reflection.Assembly]::LoadFrom((Resolve-Path 'bin\swjob.exe')).GetType('SwJob.Host')
$fn = $hostType.GetMethod("ReadBackAfterExit", [Reflection.BindingFlags]"Static,NonPublic")
function Test-LateExit([int]$initial, [int]$exitAt, [bool]$busy, [bool]$persist) {
    $script:value = $initial
    $script:elapsed = 0
    $script:changes = 0
    $wait = [Func[int,bool]]{param($ms) $script:elapsed += $ms; return ($script:elapsed -ge $exitAt)}
    $owner = [Func[bool]]{return $busy}
    $read = [Func[int]]{return $script:value}
    $restore = [Action]{$script:changes++; if ($persist) {$script:value = 1}}
    $reason = $fn.Invoke($null,[object[]]@($wait, $owner, $read, $restore))
    [Console]::Out.WriteLine(("{0} {1}" -f $reason, $script:changes))
}
Test-LateExit 1 500 $false $true
Test-LateExit 0 500 $false $true
Test-LateExit 0 2100 $false $true
Test-LateExit 0 8000 $false $true
Test-LateExit 0 500 $true $true
Test-LateExit -1 500 $false $true
Test-LateExit 0 500 $false $false
Test-LateExit 1 900000 $false $true
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class ExitPolicy(unittest.TestCase):
    def test_never_reenable_in_unconfirmed_sessions(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", PS],
                                capture_output=True, cwd=APP, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        self.assertEqual(result.stdout.decode().splitlines(), [
            "unchanged 0", "restored 1", "restored 1", "changed_while_active 0", "another_instance 0",
            "manual_review 0", "manual_review 1", "pending 0",
        ])


if __name__ == "__main__":
    unittest.main()
