"""Exercise the production unit classifier against fractional and invalid turns."""
import json
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
SCRIPT = r"""
$ErrorActionPreference = "Stop"
$batch = [Reflection.Assembly]::LoadFrom((Resolve-Path "bin\SwJob.Core.dll")).GetType("SwJob.Batch")
$check = $batch.GetMethod("ConfirmTurns", [Reflection.BindingFlags]"Static,NonPublic")
$inf = [double]::PositiveInfinity
@(
    @(0.5, 0.5, 0.015, 0.03, 2, $false),
    @(19.5, 19.5, 0.091845, 0.00471, 0, $false),
    @(7, 7.000000000000001, 0.07, 0.01, 1, $false),
    @(0.5, 0.5, 0.015, 0.03, 2, $true),
    @(0.5, 0.5, 0.015, 0.03, 3, $false),
    @(0.5, 0.5, 0.015, 0.03, -1, $false),
    @(10, 10, 0.08, 0.006, 2, $false),
    @(9, 10, 0.06, 0.006, 2, $false),
    @(1, 1, 0.01, 0, 2, $false),
    @([double]::NaN, 1, 0.01, 0.01, 2, $false),
    @($inf, 1, 0.01, 0.01, 2, $false),
    @(1, 1, [double]::MaxValue, [double]::MaxValue, 2, $false)
) | ForEach-Object {
    $check.Invoke($null, [object[]]@([double]$_[0], [double]$_[1], [double]$_[2],
                                     [double]$_[3], [int]$_[4], [bool]$_[5]))
} | ConvertTo-Json -Compress
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class HelixTurns(unittest.TestCase):
    def test_constant_pitch_and_cross_checks(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        self.assertEqual(json.loads(result.stdout), [True] * 3 + [False] * 9)


if __name__ == "__main__":
    unittest.main()
