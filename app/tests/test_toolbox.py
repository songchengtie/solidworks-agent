"""Test the production Toolbox decision without opening a CAD document."""
import json
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
SCRIPT = r"""
$ErrorActionPreference = "Stop"
$batch = [Reflection.Assembly]::LoadFrom((Resolve-Path "bin\SwJob.Core.dll")).GetType("SwJob.Batch")
$check = $batch.GetMethod("InvalidToolboxConfig", [Reflection.BindingFlags]"Static,NonPublic")
$known = [string[]]@("PreviewCfg", "Default", "M6x12")
@(
    @(0, "PreviewCfg"),
    @(0, "Default"),
    @(1, "PreviewCfg"),
    @(1, "PREVIEWCFG"),
    @(1, "Default"),
    @(1, "M6x12"),
    @(1, "M8x12"),
    @(2, "PreviewCfg"),
    @(2, "Default"),
    @(2, "m6X12"),
    @(1, "")
) | ForEach-Object {
    $check.Invoke($null, [object[]]@([int]$_[0], [string]$_[1], $known))
} | ConvertTo-Json -Compress
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class ToolboxConfiguration(unittest.TestCase):
    def test_master_copy_and_ordinary_part(self):
        test = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                              cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(test.returncode, 0, test.stderr.decode(errors="replace"))
        self.assertEqual(json.loads(test.stdout),
                         [False, False, True, True, True, False, True, True, False, False, True])


if __name__ == "__main__":
    unittest.main()
