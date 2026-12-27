using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;
using static SwJob.Tools.Geometry;

namespace SwJob.Tools
{
    // Work from the original component order. Boolean operations can be
    // asymmetric, even when a distance query is symmetric.
    internal sealed class LocalMeasurement
    {
        internal readonly Occurrence First;
        internal readonly Occurrence Second;
        internal readonly D Result;
        internal readonly double[] Spans;
        internal readonly double[] Start;
        internal readonly double[] End;
        internal readonly SortedSet<string> Reasons = new SortedSet<string>(StringComparer.Ordinal);
        internal string Status => Result.S("status");
        internal bool Unknown => Status == "unknown";

        static bool Volumes(object item, out double total)
        {
            total = 0;
            if (!(item is object[] values)) return false;
            foreach (object value in values)
            {
                if (!Finite(value) || Convert.ToDouble(value) <= 0) return false;
                total += Convert.ToDouble(value);
            }
            return Finite(total);
        }

        void Failure(int number, D check, string reason)
        {
            Reasons.Add(reason);
            if (reason == "hit_without_solid" && Result.ContainsKey("failed_check")) return;
            var detail = new D
            {
                ["reason"] = reason, ["check_index"] = number,
                ["boolean_status"] = check.V("boolean_status") is int code ? (object)code : null,
                ["interference"] = check.V("hit") is bool hit ? (object)hit : null,
                ["interference_sum_mm3"] = Volumes(check.V("intersection_mm3"), out var a) && a > 0 ? (object)a : null,
                ["boolean_sum_mm3"] = Volumes(check.V("boolean_mm3"), out var b) && b > 0 ? (object)b : null
            };
            if (Equal(detail.V("boolean_status"), 547)) detail["error_name"] = "swBodyOperationNonManifold";
            Result["failed_check"] = detail;
        }

        void ReadSolids(D row, out double sum, out double booleanSum)
        {
            sum = booleanSum = 0;
            if (row.ContainsKey("pair_error")) Reasons.Add("pair_error");
            var counts = row.V("body_counts") as object[];
            var checks = row.V("checks") as object[];
            long expected = (long)First.SolidCount * Second.SolidCount;
            if (checks == null || !checks.All(o => o is D)) checks = Array.Empty<object>();
            if (counts == null || counts.Length != 2 ||
                !(counts[0] is int a) || a <= 0 || a != First.SolidCount ||
                !(counts[1] is int b) || b <= 0 || b != Second.SolidCount ||
                checks.Length == 0 || checks.Length != expected)
                Reasons.Add("body_count");
            if (expected > 256) Reasons.Add("body_limit");
            for (int i = 0; i < checks.Length; ++i)
            {
                var check = (D)checks[i];
                bool ok = check.V("boolean_status") is int code && code == 0;
                bool x = Volumes(check.V("intersection_mm3"), out double left);
                bool y = Volumes(check.V("boolean_mm3"), out double right);
                if (ok && x && y && left == 0 && right == 0 && check.V("hit") is true)
                {
                    Failure(i, check, "hit_without_solid");
                    continue;
                }
                if (!ok || !x || !y || !(check.V("hit") is bool hit) || hit != (left > 0) || hit != (right > 0))
                {
                    Failure(i, check, "boolean_status");
                    break;
                }
                if (!CloseVolume(left, right))
                {
                    Failure(i, check, "volume_disagreement");
                    break;
                }
                sum += left;
                booleanSum += right;
                Require(Finite(sum) && Finite(booleanSum), "Unrepresentable volume");
            }
        }

        internal LocalMeasurement(Occurrence first, Occurrence second, D row, string job, int step, int index)
        {
            First = first;
            Second = second;
            Result = new D
            {
                ["a"] = first.Name, ["b"] = second.Name, ["job"] = job, ["step"] = step,
                ["index"] = index, ["status"] = "unknown", ["overlap_mm3"] = null, ["distance_mm"] = null
            };
            if (!first.Resolved || !second.Resolved) Reasons.Add("unresolved_pair");
            if (first.Problem != null || second.Problem != null) Reasons.Add("unverified_bounds");
            else Spans = Overlap(first.Bounds, second.Bounds);
            ReadSolids(row, out var volume, out var other);

            double[] p = Vector(row.V("point_a_mm"), 3);
            double[] q = Vector(row.V("point_b_mm"), 3);
            bool numeric = Finite(row.V("distance_mm"));
            double d = numeric ? row.N("distance_mm") : -1;
            bool valid = !row.ContainsKey("distance_error") && d >= 0 &&
                         Contains(first.Bounds, p) && Contains(second.Bounds, q) &&
                         Math.Abs(Distance(p, q) - d) <= DistanceTolerance;
            if (!valid) Reasons.Add("distance_witness");
            else if (volume > 0 && !PossibleVolume(Spans, volume)) Reasons.Add("collision_outside_bounds");
            else if (volume > 0 && d > DistanceTolerance && Reasons.Count == 0)
            {
                Reasons.Add("distance_contradicts_overlap");
                Result["conflicting_observations"] = new D
                {
                    ["closest_mm"] = d, ["point_a_mm"] = p, ["point_b_mm"] = q,
                    ["intersection_sum_mm3"] = volume, ["boolean_sum_mm3"] = other
                };
            }
            else if (d + DistanceTolerance < LowerBound(Spans)) Reasons.Add("distance_below_box_gap");
            if (volume > 0 && d > DistanceTolerance && !Reasons.Contains("distance_contradicts_overlap"))
                Reasons.Add("inconsistent_evidence");

            if (valid)
            {
                Start = p;
                End = q;
                if (!Reasons.Contains("collision_outside_bounds") && !Reasons.Contains("distance_below_box_gap") &&
                    !(volume > 0 && d > DistanceTolerance))
                {
                    Result["distance_mm"] = d;
                    Result["point_a_mm"] = p;
                    Result["point_b_mm"] = q;
                }
            }
            if (Reasons.Count != 0)
            {
                Result["reasons"] = Reasons.ToArray();
                if (Reasons.Count == 1 && Reasons.Contains("hit_without_solid") && d <= DistanceTolerance)
                    Result["box_span_overlap_mm"] = Spans;
                return;
            }
            Result["status"] = volume > 0 ? "overlap" : d <= DistanceTolerance ? "zero_within_tolerance" : "separated";
            Result["overlap_mm3"] = volume;
            Result["body_pairs"] = (long)first.SolidCount * second.SolidCount;
        }

        static bool Scalar(D left, D right, string key, bool length = false)
        {
            object a = left.V(key), b = right.V(key);
            if (a == null || b == null) return a == b;
            return length ? Math.Abs(left.N(key) - right.N(key)) <= DistanceTolerance :
                            CloseVolume(left.N(key), right.N(key));
        }

        internal bool Equivalent(LocalMeasurement other)
        {
            if (Status != other.Status || !Reasons.SetEquals(other.Reasons) ||
                !Scalar(Result, other.Result, "distance_mm", true) ||
                !Scalar(Result, other.Result, "overlap_mm3")) return false;
            if (!Unknown) return true;
            var a = Result.V("conflicting_observations") as D ?? new D();
            var b = other.Result.V("conflicting_observations") as D ?? new D();
            if (!Scalar(a, b, "closest_mm", true) || !Scalar(a, b, "intersection_sum_mm3") ||
                !Scalar(a, b, "boolean_sum_mm3")) return false;
            a = Result.V("failed_check") as D ?? new D();
            b = other.Result.V("failed_check") as D ?? new D();
            return Equal(a.V("reason"), b.V("reason")) &&
                   Equal(a.V("interference"), b.V("interference")) &&
                   Equal(a.V("boolean_status"), b.V("boolean_status")) &&
                   Scalar(a, b, "interference_sum_mm3") && Scalar(a, b, "boolean_sum_mm3");
        }

        internal D Compare(LocalMeasurement control)
        {
            bool reverse = First.Name != control.First.Name;
            bool comparable = Start != null && control.Start != null;
            D result = new D
            {
                ["reversed"] = reverse, ["same_class"] = Status == control.Status,
                ["same_readings"] = Equivalent(control), ["both_unknown"] = Unknown && control.Unknown,
                ["witness_compared"] = comparable
            };
            if (comparable)
            {
                double da = Distance(Start, reverse ? control.End : control.Start);
                double db = Distance(End, reverse ? control.Start : control.End);
                result["witness_a_delta_mm"] = da;
                result["witness_b_delta_mm"] = db;
                result["witness_moved"] = Math.Max(da, db) > DistanceTolerance;
            }
            foreach (string key in new[] { "distance_mm", "overlap_mm3" })
                if (Result.V(key) != null && control.Result.V(key) != null)
                    result["delta_" + key] = control.Result.N(key) - Result.N(key);
            return result;
        }
    }
}
