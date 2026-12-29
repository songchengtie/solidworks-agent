"""Validate explicit drawing dimensions with the native planner, without launching SOLIDWORKS."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from swplan import EXE, Job


@unittest.skipUnless(sys.platform == "win32" and EXE.is_file(), "requires the native Windows build")
class DrawingDimensionPlans(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="swjob-dimensions-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.source = self.root / "source"
        self.source.mkdir()
        (self.source / "plate.SLDPRT").touch()
        (self.source / "fixture.SLDASM").touch()
        self.template = self.root / "sheet.drwdot"
        self.template.touch()
        self.env = dict(os.environ, SWJOB_HOME=str(self.root / "jobs"),
                        SWLIB_LOCK_FILE=str(self.root / "sw.lock"), SWJOB_OFFLINE_ONLY="1")
        # Target coordinates and nominal lengths are in model mm, even at 2:1.
        hole = dict(xy_mm=[18, 12], diameter_mm=6)
        self.horizontal = dict(view="main", axis="h", scale=2, at_mm=[18, -32],
                               targets=[hole, dict(xy_mm=[0, 12])], value_mm=18,
                               tolerance_mm=[-0.03, 0.03])
        self.vertical = dict(view="main", axis="v", scale=2, at_mm=[-20, 12],
                             targets=[dict(xy_mm=[18, 0]), hole], value_mm=12)
        self.diameter = dict(view="main", axis="d", scale=2, at_mm=[60, 48],
                             targets=[hole], value_mm=6, tolerance_mm=[0, 0.08],
                             prefix="4×<MOD-DIAM>", suffix="×90°")

    def plan(self, file="plate.SLDPRT", **options):
        job = Job("dimensions", self.source, engine="direct")
        job.drawing_sheet(file, self.template, sheet_scale=[2, 1],
                          views=[dict(name="main", view="front", x_mm=120, y_mm=90)], **options)
        step = job.data["steps"][0]
        if options.get("dimensions") is None:
            self.assertNotIn("dimensions", step)
        else:
            self.assertEqual(step["dimensions"], options["dimensions"])
        if "auto_dimensions" in options:
            self.assertIs(step["auto_dimensions"], options["auto_dimensions"])
        manifest = self.root / "plan.json"
        manifest.write_text(json.dumps(job.data, ensure_ascii=False, allow_nan=False), encoding="utf-8")
        proc = subprocess.run([str(EXE), "plan", str(manifest), "--json"], env=self.env,
                              capture_output=True, timeout=20)
        self.assertTrue(proc.stdout, proc.stderr.decode(errors="replace"))
        return proc.returncode, json.loads(proc.stdout.decode("utf-8-sig"))

    def assert_valid(self, **options):
        status, data = self.plan(**options)
        self.assertEqual(status, 0, data)
        self.assertEqual(data["steps"], ["drawing_sheet"])
        self.assertEqual(data["planned_writes"], [])

    def assert_rejected(self, **options):
        status, data = self.plan(**options)
        self.assertNotEqual(status, 0, data)
        self.assertEqual(data.get("state"), "rejected", data)
        self.assertTrue(data["error"]["message"].strip(), data)

    def test_omitted_dimensions_preserve_legacy_plans(self):
        self.assert_valid()
        self.assert_valid(dimensions=None, auto_dimensions=True)

    def test_linear_and_diameter_dimensions(self):
        self.assert_valid(dimensions=[self.horizontal, self.vertical, self.diameter])
        self.assert_valid(dimensions=[self.vertical], auto_dimensions=False)
        self.assert_valid(dimensions=[dict(self.diameter, tolerance_mm=[-0.005, 0.012])])

    def test_empty_dimensions_and_conflicting_import(self):
        self.assert_rejected(dimensions=[])
        self.assert_rejected(dimensions=[self.horizontal], auto_dimensions=True)

    def test_explicit_dimensions_are_part_only(self):
        self.assert_valid(file="fixture.SLDASM")
        self.assert_rejected(file="fixture.SLDASM", dimensions=[self.horizontal])

    def test_invalid_dimension(self):
        h, v, d = self.horizontal, self.vertical, self.diameter
        cases = {
            "unknown view": dict(h, view="missing"),
            "unknown axis": dict(h, axis="z"),
            "zero length": dict(h, value_mm=0, targets=v["targets"]),
            "paper length instead of model length": dict(h, value_mm=36),
            "wrong vertical distance": dict(v, value_mm=11),
            "radius instead of diameter": dict(d, value_mm=3),
            "diameter requires a circle": dict(d, targets=[dict(xy_mm=[18, 12])]),
            "leader inside scaled circle": dict(d, at_mm=[37, 24]),
            "diameter prefix on linear mark": dict(h, prefix="<MOD-DIAM>"),
            "missing diameter symbol": dict(d, prefix="4×"),
            "override token in suffix": dict(d, suffix="<DIM>"),
            "two targets for a diameter": dict(d, targets=d["targets"] * 2),
            "one target for a distance": dict(v, targets=d["targets"]),
            "nonpositive scale": dict(h, scale=0),
            "inverted tolerance": dict(h, tolerance_mm=[0.03, -0.03]),
            "lower limit reaches zero": dict(d, tolerance_mm=[-6, 0]),
            "incomplete tolerance": dict(h, tolerance_mm=[-0.03]),
            "excess tolerance precision": dict(h, tolerance_mm=[0, 0.0000001]),
            "incomplete annotation position": dict(v, at_mm=[72]),
            "incomplete target": dict(d, targets=[dict(xy_mm=[18], diameter_mm=6)]),
        }
        for reason, invalid in cases.items():
            with self.subTest(reason=reason):
                self.assert_rejected(dimensions=[invalid])


if __name__ == "__main__":
    unittest.main()
