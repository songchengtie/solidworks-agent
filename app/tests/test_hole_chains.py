"""Offline checks for view-relative rectangular hole dimensions."""
from copy import deepcopy
import json
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from hole_chains import hole_chains


class HoleChains(unittest.TestCase):
    def setUp(self):
        self.outer = {
            "x_mm": [72, 12], "y_mm": [14, 54], "diameter_mm": 7.5,
            "leader_mm": [106, 91], "tolerance_mm": [-.03, .09],
            "countersink": {"diameter_mm": 13, "leader_mm": [117, 49],
                            "tolerance_mm": [0, .12], "suffix": "×82°"},
        }
        self.inner = {"x_mm": [33, 43, 59], "y_mm": [23, 39],
                      "diameter_mm": 4.4, "leader_mm": [118, 27]}
        self.groups = [self.outer, self.inner]

    def plan(self, **kw):
        return hole_chains("Face", [84, 64], 2, self.groups, **kw)

    def test_opposite_sides_same_datums_and_uneven_links(self):
        original = deepcopy(self.groups)
        marks = self.plan(overall_tol_mm=.18, position_tol_mm=.07)
        self.assertEqual(self.groups, original)
        self.assertEqual(json.loads(json.dumps(marks, allow_nan=False)), marks)
        self.assertEqual(len(marks), 14)
        self.assertTrue(all(m["view"] == "Face" and m["scale"] == 2. for m in marks))
        for chain, axis, expected, lane in [
            (marks[:2], "h", [12, 60], -74),
            (marks[2:4], "v", [14, 40], -94),
            (marks[4:7], "h", [33, 10, 16], 74),
            (marks[7:9], "v", [23, 16], 94),
        ]:
            i = "hv".index(axis)
            self.assertEqual([m["value_mm"] for m in chain], expected)
            self.assertEqual(chain[0]["tolerance_mm"], [-.07, .07])
            self.assertEqual(chain[0]["targets"][0],
                             {"xy_mm": [[-42, 0], [0, -32]][i]})
            for m in chain:
                self.assertEqual(m["axis"], axis)
                self.assertEqual(m["at_mm"][1 - i], lane)
                a, b = (p["xy_mm"][i] for p in m["targets"])
                self.assertEqual(m["at_mm"][i], a + b)
                self.assertEqual(m["value_mm"], b - a)
            for a, b in zip(chain, chain[1:]):
                self.assertEqual(a["targets"][1], b["targets"][0])
                self.assertNotIn("tolerance_mm", b)
        self.assertEqual(marks[0]["targets"][1], {"xy_mm": [-30, -18], "diameter_mm": 7.5})
        self.assertEqual(marks[4]["targets"][1]["xy_mm"], [-9, 7])
        self.assertEqual(marks[7]["targets"][1]["xy_mm"], [17, -9])
        width, height = marks[9:11]
        self.assertEqual([width["at_mm"], height["at_mm"]], [[0, -82], [-102, 0]])
        self.assertEqual(width["targets"], [{"xy_mm": [-42, 0]}, {"xy_mm": [42, 0]}])
        self.assertEqual(height["targets"], [{"xy_mm": [0, -32]}, {"xy_mm": [0, 32]}])
        self.assertEqual([m["value_mm"] for m in (width, height)], [84, 64])
        for m in width, height:
            self.assertEqual(m["tolerance_mm"], [-.18, .18])

    def test_callouts_and_no_implicit_tolerances(self):
        marks = self.plan(overall=False)
        self.assertEqual(len(marks), 12)
        self.assertTrue(all("tolerance_mm" not in m for m in marks[:-3]))
        hole, sink, inner = marks[-3:]
        self.assertEqual(hole["targets"], [{"xy_mm": [30, 22], "diameter_mm": 7.5}])
        self.assertEqual(sink["targets"], [{"xy_mm": [30, 22], "diameter_mm": 13}])
        self.assertEqual([hole["prefix"], sink["prefix"], inner["prefix"]],
                         ["4×<MOD-DIAM>", "4×<MOD-DIAM>", "6×<MOD-DIAM>"])
        self.assertEqual(hole["tolerance_mm"], [-.03, .09])
        self.assertEqual(sink["tolerance_mm"], [0, .12])
        self.assertEqual(sink["suffix"], "×82°")
        self.assertEqual(sink["at_mm"], [117, 49])
        self.assertNotIn("tolerance_mm", inner)
        self.assertNotIn("suffix", inner)
        self.assertEqual({m["axis"] for m in marks[-3:]}, {"d"})

    def test_single_column_single_row_and_single_hole(self):
        for xs, ys in [([26], [17, 45]), ([26, 47], [17]), ([26], [17])]:
            group = dict(self.inner, x_mm=xs, y_mm=ys, leader_mm=[-123, -51])
            marks = hole_chains("End", [84, 64], .75, [group], overall=False)
            self.assertEqual(len(marks), len(xs) + len(ys) + 1)
            self.assertEqual(marks[0]["at_mm"], [-21.75, -34])
            self.assertEqual(marks[-1]["targets"][0]["xy_mm"], [-16, -15])
            self.assertEqual(marks[-1]["at_mm"], [-123, -51])
            self.assertTrue(all("tolerance_mm" not in m for m in marks))
        self.assertEqual(marks[-1]["prefix"], "<MOD-DIAM>")

    def test_cramped_labels_use_an_extra_lane_below_the_chain(self):
        group = dict(self.inner, x_mm=[8, 15], y_mm=[24])
        marks = hole_chains("Face", [84, 64], .5, [group])
        self.assertEqual([m["at_mm"][1] for m in marks if m["axis"] == "h"],
                         [-26, -34, -42])

    def test_reject_malformed_and_ambiguous_requests(self):
        for invalid in (0, -1, float("nan"), float("inf"), True, "2"):
            with self.subTest(scale=invalid), self.assertRaises(ValueError):
                hole_chains("Face", [84, 64], invalid, self.groups)
        for kw in [{"overall_tol_mm": -1}, {"position_tol_mm": float("nan")}, {"position_tol_mm": 0},
                   {"overall": 1}]:
            with self.subTest(options=kw), self.assertRaises(ValueError):
                self.plan(**kw)
        for invalid in (
            [], self.groups * 2, [self.outer, self.outer],
            [dict(self.inner, x_mm=[])], [dict(self.inner, y_mm=[23, 23])],
            [dict(self.inner, x_mm=[-5, 39])], [dict(self.inner, y_mm=[63])],
            [dict(self.inner, diameter_mm=0)], [dict(self.outer, x_mm=[6])],
            [dict(self.inner, tolerance_mm=[.18, .12])],
            [dict(self.inner, tolerance_mm=[0, 0])],
            [dict(self.inner, tolerance_mm=[-100, 0])],
            [dict(self.inner, leader_mm=[0])], [dict(self.inner, leader_mm=[2, 14])],
            [dict(self.inner, countersink={"diameter_mm": 4, "leader_mm": [91, 88]})],
        ):
            with self.subTest(groups=invalid), self.assertRaises(ValueError):
                hole_chains("Face", [84, 64], 2, invalid)


if __name__ == "__main__":
    unittest.main()
