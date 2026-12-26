"""Check the same tolerance and view bounds code used before drawing export."""
import json
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
SCRIPT = r"""
$ErrorActionPreference = "Stop"
$core = [Reflection.Assembly]::LoadFrom((Resolve-Path "bin\SwJob.Core.dll"))
$batch = $core.GetType("SwJob.Batch")
$flags = [Reflection.BindingFlags]"Static,NonPublic"
$loc = $batch.GetMethod("SheetLocation",$flags)
$ratio = $batch.GetMethod("SameScale",$flags)
function Test-ViewLocation([double[]]$box) {
    $loc.Invoke($null,[object[]]@($box,[double]0.42,[double]0.297))
}
function Test-ViewScale([double[]]$scale) {
    $ratio.Invoke($null,[object[]]@($scale,[double[]]@(1,2)))
}
@(
    Test-ViewLocation @(0,0,0.42,0.297)
    Test-ViewLocation @(-0.01,0.01,0.2,0.25)
    Test-ViewLocation @(0.01,0.01,0.5,0.3)
    Test-ViewLocation @(0.42,0.1,0.5,0.2)
    Test-ViewLocation @(-0.2,0.1,0,0.2)
    Test-ViewLocation @(0.1,-0.2,0.2,-0.1)
    Test-ViewLocation @(0.1,0.4,0.2,0.5)
    Test-ViewLocation @(0.1,0.1,0.1,0.2)
    Test-ViewLocation @(0,0,0)
    Test-ViewLocation @(0,0,[double]::NaN,1)
    Test-ViewScale @(2,4)
    Test-ViewScale @(1.00000001,2)
    Test-ViewScale @(1,3)
    Test-ViewScale @(1,0)
    Test-ViewScale @(1)
    Test-ViewScale @([double]::NaN,1)
) | ConvertTo-Json -Compress
"""


TABLE = r"""
$ErrorActionPreference = "Stop"
$core = [Reflection.Assembly]::LoadFrom((Resolve-Path "bin\SwJob.Core.dll"))
$batch = $core.GetType("SwJob.Batch")
$flags = [Reflection.BindingFlags]"Static,NonPublic"
$rect = $batch.GetMethod("TableOutline", $flags)
$numbers = $batch.GetMethod("BalloonSummary", $flags)
$mode = $batch.GetMethod("UseBomAnchor", $flags)
$outside = $batch.GetMethod("BomDefinitelyOutside", $flags)
function Read-NumberCoverage([string[]]$lines, [string[]]$labels, [int]$unread, [int]$expected) {
    $numbers.Invoke($null,[object[]]@($lines,$labels,$unread,$expected))
}
$cases = @(
    Read-NumberCoverage @("1","2","3") @("3","1","2") 0 3
    Read-NumberCoverage @("1","2","3") @("2","1","2") 0 3
    Read-NumberCoverage @("1","2") @("1") 1 1
    Read-NumberCoverage @("1","2") @("1","7") 0 2
    Read-NumberCoverage @("1","2") @("2") 0 2
    Read-NumberCoverage @("1","1") @("1","1") 0 2
    Read-NumberCoverage @("1","2") @() 0 0
)
$rects = 1..5 | ForEach-Object {
    $val = $rect.Invoke($null,[object[]]@([double[]]@(20,40),[double]5,[double]10,[int]$_))
    [PSCustomObject]@{outline=$val}
}
$modes = @(@{},@{x_mm=22},@{y_mm=32},@{x_mm=1;y_mm=2;use_anchor=$true},@{use_anchor=$false}) | ForEach-Object {
    $settings = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    foreach ($pair in $_.GetEnumerator()) { $settings.Add($pair.Key,$pair.Value) }
    $mode.Invoke($null,[object[]]@($settings.PSObject.BaseObject))
}
$early = @(@{},@{x_mm=0},@{y_mm=297},@{x_mm=820;y_mm=120},@{y_mm=-12},
           @{use_anchor=$true;x_mm=-1;y_mm=400},@{x_mm=30;y_mm=296.9}) | ForEach-Object {
    $settings = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    foreach ($pair in $_.GetEnumerator()) { $settings.Add($pair.Key,$pair.Value) }
    $outside.Invoke($null,[object[]]@($settings.PSObject.BaseObject,[double]297))
}
[PSCustomObject]@{rects=$rects;cases=$cases;modes=$modes;early=$early} | ConvertTo-Json -Depth 9 -Compress
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class DrawingReadback(unittest.TestCase):
    def test_table_anchors_and_number_coverage(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", TABLE],
                                cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        data = json.loads(result.stdout)
        self.assertEqual(data["modes"], [True, False, False, True, False])
        self.assertEqual(data["early"], [False, True, True, False, False, False, False])
        self.assertEqual([r["outline"] for r in data["rects"]],
                         [[20, 30, 25, 40], [15, 30, 20, 40], [20, 40, 25, 50], [15, 40, 20, 50], None])
        cases = data["cases"]
        self.assertEqual([x["state"] for x in cases],
                         ["all_numbers_seen", "missing_numbers"] + 4*["review"] + ["missing_numbers"])
        self.assertEqual(cases[1]["missing_numbers"], ["3"])
        self.assertEqual(cases[3]["unexpected_numbers"], ["7"])
        self.assertEqual(cases[-1]["missing_numbers"], ["1", "2"])
        self.assertTrue(all(c["missing_numbers"] is None for c in cases[2:-1]))

    def test_outline_and_scale(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        self.assertEqual(json.loads(result.stdout), ["inside", "partial", "partial"] + ["outside"] * 4
                         + ["unknown"] * 3 + [True, True] + [False] * 4)


if __name__ == "__main__":
    unittest.main()
