"""Real collector predicates on synthetic records. This does not start SOLIDWORKS."""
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
$check = $batch.GetMethod("IndependentPartRecord",$flags)
$path = $batch.GetMethod("ReferencePath",$flags)
$parse = $core.GetType("SwJob.Util").GetMethod("Parse")
$sample = '{"issues":[],"requested":[],"references":[],"features":[{"external_count":0}]}'
$inputs = @(
    $sample,
    $sample.Replace('"external_count":0','"external_count":1'),
    $sample.Replace('"external_count":0','"external_count":null'),
    $sample.Replace('"external_count":0',''),
    $sample.Replace('"references":[],',''),
    $sample.Replace('"references":[]','"references":[{"state":"InContext"}]'),
    $sample.Replace('"issues":[]','"issues":[{"reason":"external_refs"}]'),
    $sample.Replace('"requested":[]','"requested":["f"]'),
    $sample.Replace('{"external_count":0}','')
)
$ok = foreach($raw in $inputs){
    $row = $parse.Invoke($null, [object[]]@([string]$raw))
    $check.Invoke($null, [object[]]@($row))
}
$paths = foreach($file in @("C:\case\work\one\A.SLDPRT","c:\CASE\Work\two\A.SLDPRT",
                            "C:\case\work-copy\A.SLDPRT","C:\case\work\..\A.SLDPRT",
                            "C:\case\work\root.SLDASM","Already/relative","foreign")){
    $path.Invoke($null,[object[]]@($file,"C:\case\work\"))
}
@{ok=$ok;paths=$paths}|ConvertTo-Json -Compress
"""


@unittest.skipUnless(sys.platform == "win32", "requires the native .NET build")
class ReferenceCache(unittest.TestCase):
    def test_evidence_and_local_paths(self):
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                cwd=APP, capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        values = json.loads(result.stdout)
        self.assertEqual(values["ok"], [True] + [False] * 8)
        self.assertEqual(values["paths"], ["one/A.SLDPRT", "two/A.SLDPRT", r"C:\case\work-copy\A.SLDPRT",
                                           r"C:\case\work\..\A.SLDPRT", "root.SLDASM", "Already/relative", "foreign"])


if __name__ == "__main__":
    unittest.main()
