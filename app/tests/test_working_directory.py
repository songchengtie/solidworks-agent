"""Exercise the compiled directory and exit checks without starting SOLIDWORKS."""
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
PS = r"""
$ErrorActionPreference = "Stop"
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path 'bin\swjob.exe'))
$type = $assembly.GetType('SwJob.Host')
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$before = $type.GetMethod('CanSwitchDirectory', $flags)
$after = $type.GetMethod('CheckSessionEnd', $flags)
$review = $type.GetMethod('IsSessionError', $flags)
$valid = (Get-Location).Path
$missing = Join-Path $valid ([Guid]::NewGuid().ToString())
function Test-Directory([string]$initial, [bool]$restored, [string]$exitState='clean',
                        [string]$events='read', [bool]$fault=$false) {
    $session = [Collections.Generic.Dictionary[string,object]]::new()
    $available = $before.Invoke($null, [object[]]@($session, $initial))
    if ($session.Count -ne 1 -or $session['cwd_initial_exists'] -isnot [bool] -or
        $available -ne $session['cwd_initial_exists']) { throw 'unexpected path information' }
    $session['exit'] = $exitState
    $session['event_check'] = $events
    $session['fault_events'] = [Collections.Generic.List[object]]::new()
    if ($fault) { $session['fault_events'].Add('synthetic fault') }
    $session['cwd_restored'] = $restored
    try {
        $after.Invoke($null, [object[]]@($session))
        $code = 'ok'
    } catch {
        $failure = $_.Exception.GetBaseException()
        if (-not $review.Invoke($null, [object[]]@($failure))) { throw 'lost needs_review' }
        if ($failure.Message.Contains($valid)) { throw 'private path in diagnostic' }
        $code = $failure.Code
    }
    [Console]::Out.WriteLine(("{0} {1}" -f $available, $code))
}
Test-Directory $valid $true
Test-Directory $missing $true
Test-Directory '' $false
Test-Directory $valid $false
Test-Directory $missing $false 'abnormal'
Test-Directory $valid $false 'still_running'
Test-Directory $valid $false 'clean' 'unavailable'
Test-Directory $valid $true 'clean' 'read' $true
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class WorkingDirectoryPolicy(unittest.TestCase):
    def test_unavailable_restoration_and_exit_precedence(self):
        process = subprocess.run(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", PS],
            cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.assertEqual(process.returncode, 0, process.stderr.decode(errors="replace"))
        self.assertEqual(process.stdout.decode().splitlines(), [
            "True ok",
            "False initial_working_directory_unavailable",
            "False initial_working_directory_unavailable",
            "True working_directory_restore_failed",
            "False abnormal_exit",
            "True abnormal_exit",
            "True abnormal_exit",
            "True abnormal_exit",
        ])


if __name__ == "__main__":
    unittest.main()
