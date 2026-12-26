"""Unknown suppression or missing endpoints must force a fresh mate read."""
import json
from pathlib import Path
import subprocess
import sys
import unittest

APP = Path(__file__).resolve().parents[1]
SCRIPT = r"""
$ErrorActionPreference = "Stop"
$core = [Reflection.Assembly]::LoadFrom((Resolve-Path "bin\SwJob.Core.dll"))
$check = $core.GetType("SwJob.Batch").GetMethod("HasMateCacheEvidence", [Reflection.BindingFlags]"Static,NonPublic")
$parse = $core.GetType("SwJob.Util").GetMethod("Parse")
$sample = '{"feature_id":16,"suppressed":false,"warning":false,"error":0,"entities":[{"component":"a","file":"a.SLDPRT","config":"A"},{"component":"base","file":"base.SLDASM","config":""}]}'
@(
    $sample,
    $sample.Replace('"suppressed":false','"suppressed":true'),
    $sample.Replace('"suppressed":false','"suppressed":null'),
    $sample.Replace('"warning":false,',''),
    $sample.Replace('"error":0','"error":null'),
    $sample.Replace('"feature_id":16,',''),
    $sample.Replace('"component":"a"','"component":null'),
    $sample.Replace('"file":"a.SLDPRT"','"file":""'),
    $sample.Replace('"config":"A"','"config":null'),
    $sample.Replace(',{"component":"base","file":"base.SLDASM","config":""}', '')
) | ForEach-Object {
    $row = $parse.Invoke($null, [object[]]@([string]$_))
    $check.Invoke($null, [object[]]@($row))
} | ConvertTo-Json -Compress
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class MateCache(unittest.TestCase):
    def test_incomplete_evidence(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        self.assertEqual(json.loads(result.stdout), [True, True] + [False] * 8)


if __name__ == "__main__":
    unittest.main()
