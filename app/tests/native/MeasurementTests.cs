using System;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using SwJob.Tools;
using static SwJob.Util;

namespace SwJob.Tests
{
    internal static partial class NativeTests
    {
        static LocalMeasurement Local(D row, D first = null, D second = null)
        {
            var left = new Occurrence(first ?? Component(Left, 0));
            var right = new Occurrence(second ?? Component(Right, 1));
            return row.S("a") == Left ? new LocalMeasurement(left, right, row, "unit", 2, 4)
                                       : new LocalMeasurement(right, left, row, "unit", 3, 4);
        }

        static void MeasurementTests()
        {
            var zero = Local(Reading());
            Test("coincident witnesses", zero.Status == "zero_within_tolerance" && zero.Result.N("distance_mm") == 0);
            Test("tolerance included", Local(Reading(Geometry.DistanceTolerance)).Status == "zero_within_tolerance");
            Test("above tolerance", Local(Reading(.0001001)).Status == "separated");
            var overlap = Local(Reading(0, 2));
            Test("volume preserved", overlap.Status == "overlap" && overlap.Result.N("overlap_mm3") == 2);
            Test("volume tolerance included", overlap.Equivalent(Local(Reading(0, 2.000001))));
            Test("volume materially changed", !overlap.Equivalent(Local(Reading(0, 2.00001))));
            Test("classification change near zero", !zero.Equivalent(Local(Reading(0, 1e-8))));
            Test("gap tolerance", Local(Reading(.4)).Equivalent(Local(Reading(.40009))));
            Test("gap difference", !Local(Reading(.4)).Equivalent(Local(Reading(.40011))));
            Test("volume exceeds shared bounds", Local(Reading(0, 5)).Reasons.Contains("collision_outside_bounds"));
            var conflict = Local(Reading(.1, 1));
            Test("distance versus overlap", conflict.Unknown && conflict.Result.V("distance_mm") == null &&
                conflict.Result.Obj("conflicting_observations").N("closest_mm") == .1);
            Test("unknown scalar compared", !conflict.Equivalent(Local(Reading(.2, 1))));
            Test("unknown volume compared", !conflict.Equivalent(Local(Reading(.1, 2))));
            Test("unresolved bounds", Local(Reading(), Component(Left, 0, 0)).Reasons.Contains("unverified_bounds"));

            var row = Reading();
            row.Items("checks")[0]["hit"] = true;
            var empty = Local(row);
            Test("empty hit remains unknown", empty.Unknown && empty.Reasons.SetEquals(new[] { "hit_without_solid" }));
            Test("empty hit retains distance", empty.Result.N("distance_mm") == 0 && empty.Result.V("overlap_mm3") == null);
            Test("empty hit cannot equal zero", !empty.Equivalent(zero));
            row.Items("checks")[0]["boolean_status"] = 547;
            var failure = Local(row);
            Test("non-manifold operation identified",
                failure.Result.Obj("failed_check").S("error_name") == "swBodyOperationNonManifold");
            Test("failure preserves zero gap", failure.Result.N("distance_mm") == 0);
            row.Items("checks")[0]["boolean_status"] = 546;
            Test("same reason different status", !failure.Equivalent(Local(row)));
            row.Items("checks")[0]["hit"] = false;
            row.Items("checks")[0]["boolean_status"] = 547;
            Test("same status different hit", !failure.Equivalent(Local(row)));
            row = Reading(0, 1);
            row.Items("checks")[0]["boolean_mm3"] = new object[] { 1.01 };
            var disagree = Local(row);
            Test("both disputed numbers", disagree.Reasons.Contains("volume_disagreement") &&
                disagree.Result.Obj("failed_check").N("interference_sum_mm3") == 1 &&
                disagree.Result.Obj("failed_check").N("boolean_sum_mm3") == 1.01);
            row.Items("checks")[0]["boolean_mm3"] = new object[] { 1.02 };
            Test("unknown comparison includes failed volume", !disagree.Equivalent(Local(row)));
            row.Items("checks")[0]["boolean_mm3"] = new object[] { -1 };
            Test("nonpositive solid", Local(row).Reasons.Contains("boolean_status"));
            row.Items("checks")[0]["boolean_mm3"] = new object[] { true };
            Test("boolean cannot stand for volume", Local(row).Unknown);
            row.Items("checks")[0]["boolean_mm3"] = new object[] { double.NaN };
            Test("nonfinite solid rejected", Local(row).Unknown);
            row = Reading();
            row["body_counts"] = new object[] { true, 1 };
            Test("boolean cannot stand for count", Local(row).Reasons.Contains("body_count"));
            row["body_counts"] = new object[] { 2, 1 };
            Test("missing body combination", Local(row, Component(Left, 0, 2)).Reasons.Contains("body_count"));
            row["checks"] = new object[] { Check(1), Check(2) };
            var multi = Local(row, Component(Left, 0, 2));
            Test("complete body product", multi.Result.N("overlap_mm3") == 3 && multi.Result.I("body_pairs") == 2);
            row["checks"] = new object[] { Check(1), "invalid" };
            Test("malformed body list", Local(row, Component(Left, 0, 2)).Unknown);
            Test("body limit enforced", Local(Reading(), Component(Left, 0, 257)).Reasons.Contains("body_limit"));

            row = Reading(.5);
            row["point_a_mm"] = new object[] { 20, 0, 0 };
            var outside = Local(row);
            Test("outside witness discarded", outside.Unknown && outside.Result.V("distance_mm") == null);
            Test("no comparison for absent witness", !outside.Compare(zero).B("witness_compared"));
            row["point_a_mm"] = new object[] { 0, 0, 0 };
            Test("witness length mismatch", Local(row).Reasons.Contains("distance_witness"));
            row["distance_mm"] = -1;
            Test("negative distance", Local(row).Unknown);
            row = Reading(0, 1);
            row["pair_error"] = "operation failed";
            Test("explicit error with apparently good data", Local(row).Reasons.Contains("pair_error"));
            row = Reading(.5);
            row["distance_error"] = "missing";
            Test("distance operation failed", Local(row).Result.V("distance_mm") == null);
            var baseline = Local(Reading(.5));
            var reversed = Reading(.5, 0, true);
            var comparison = baseline.Compare(Local(reversed));
            Test("swap endpoints before comparing", comparison.B("reversed") && !comparison.B("witness_moved"));
            reversed.Arr("point_a_mm")[2] = 1;
            reversed.Arr("point_b_mm")[2] = 1;
            comparison = baseline.Compare(Local(reversed));
            Test("nonunique closest points", comparison.B("witness_moved") && comparison.B("same_readings"));
            Test("both witness deltas", comparison.N("witness_a_delta_mm") == 1 && comparison.N("witness_b_delta_mm") == 1);
            var pose = Component(Left, 0);
            pose.Arr("pose")[0] = 2;
            Test("scaled transform", !new Occurrence(pose).Resolved);
            pose = Component(Left, 0);
            pose.Obj("space").Arr("copy_box_mm")[4] = 8;
            var extent = new Occurrence(pose);
            Test("display extent only for screening", extent.Bounds == null && extent.Screen[4] == 8);
            pose.Obj("space").Remove("sw_box_mm");
            Test("incomplete display extent not promoted", new Occurrence(pose).Screen == null);
            var missing = Component(Left, 0);
            missing.Obj("space")["checked_solids"] = 0;
            Test("unchecked body copy", new Occurrence(missing).Problem == "copy_unchecked");
            Test("diagonal box distance", Geometry.LowerBound(new double[] { -3, -4, 5 }) == 5);
            Test("invalid box", !Geometry.ValidBox(new double[] { 2, 0, 0, 1, 1, 1 }));
            Reject("self pair", () => PairScene.Key(Left, Left));
        }
    }
}
