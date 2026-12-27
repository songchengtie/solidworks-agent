using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    internal static class Geometry
    {
        internal const double DistanceTolerance = 0.0001;
        internal const double RotationTolerance = 0.000001;
        internal const double AbsoluteVolume = 0.000001;
        internal const double RelativeVolume = 0.000001;

        internal static bool Finite(object item) => IsNumber(item) &&
            !double.IsNaN(Convert.ToDouble(item)) && !double.IsInfinity(Convert.ToDouble(item));

        internal static double[] Vector(object value, int count)
        {
            var values = value as object[];
            if (values == null || values.Length != count || !values.All(Finite)) return null;
            return values.Select(x => Convert.ToDouble(x)).ToArray();
        }

        internal static double Distance(double[] a, double[] b, int start = 0, int count = 3)
        {
            double sum = 0;
            for (int i = start; i < start + count; ++i)
            {
                double d = a[i] - b[i];
                sum += d * d;
            }
            return Math.Sqrt(sum);
        }

        internal static bool ValidRotation(double[] pose)
        {
            if (pose == null || pose.Length != 12) return false;
            for (int i = 0; i < 3; ++i)
                for (int j = 0; j < 3; ++j)
                {
                    double dot = 0;
                    for (int k = 0; k < 3; ++k) dot += pose[3 * i + k] * pose[3 * j + k];
                    if (Math.Abs(dot - (i == j ? 1 : 0)) >= RotationTolerance) return false;
                }
            return true;
        }

        internal static bool CloseVolume(double a, double b) =>
            Math.Abs(a - b) <= Math.Max(AbsoluteVolume, Math.Max(Math.Abs(a), Math.Abs(b)) * RelativeVolume);

        internal static bool ValidBox(double[] b) => b != null && b.Length == 6 &&
            b[0] <= b[3] && b[1] <= b[4] && b[2] <= b[5];

        internal static bool Contains(double[] box, double[] point)
        {
            if (point == null || !ValidBox(box)) return false;
            for (int k = 0; k < 3; ++k)
                if (point[k] < box[k] - DistanceTolerance || point[k] > box[k + 3] + DistanceTolerance)
                    return false;
            return true;
        }

        internal static double[] Overlap(double[] a, double[] b)
        {
            var result = new double[3];
            for (int i = 0; i < 3; ++i)
                result[i] = Math.Min(a[i + 3], b[i + 3]) - Math.Max(a[i], b[i]);
            return result;
        }

        internal static double LowerBound(double[] overlap)
        {
            double square = 0;
            foreach (double value in overlap) if (value < 0) square += value * value;
            return Math.Sqrt(square);
        }

        internal static bool PossibleVolume(double[] overlap, double volume)
        {
            if (LowerBound(overlap) > DistanceTolerance) return false;
            double capacity = 1;
            foreach (double axis in overlap) capacity *= Math.Max(0.0, axis + 2 * DistanceTolerance);
            return volume <= capacity + AbsoluteVolume;
        }
    }

    internal sealed class Occurrence
    {
        internal readonly string Name;
        internal readonly D Reference;
        internal readonly bool Assembly;
        internal readonly int SolidCount;
        internal readonly double[] Bounds;
        internal readonly double[] Pose;
        internal readonly double[] Screen;
        internal readonly bool Resolved;
        internal readonly string Problem;

        internal Occurrence(D item)
        {
            Reference = item;
            Name = item.S("name");
            Pose = Geometry.Vector(item.V("pose"), 12);
            var space = item.V("space") as D;
            Assembly = space?.B("assembly") == true ||
                       (item.V("file") as string ?? "").EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            SolidCount = space?.I("solids", 0) ?? 0;
            int state = item.I("suppression", -1);
            Resolved = (state == 2 || state == 3) && Geometry.ValidRotation(Pose);
            if (!Resolved) Problem = "unresolved_or_suppressed";
            else if (Assembly) Problem = "assembly";
            else if (space == null || SolidCount <= 0 || space.V("solid_error") != null)
                Problem = "no_solid_extent";
            else
            {
                double[] box = Geometry.Vector(space.V("box_mm"), 6);
                double[] copy = Geometry.Vector(space.V("copy_box_mm"), 6);
                if (!Geometry.ValidBox(box)) Problem = "no_solid_extent";
                else if (!Geometry.ValidBox(copy) || space.I("checked_solids", 0) != SolidCount ||
                         space.V("check_error") != null) Problem = "copy_unchecked";
                else if (!Geometry.Finite(space.V("max_delta_mm")) || space.N("max_delta_mm") < 0 ||
                         space.N("max_delta_mm") > Geometry.DistanceTolerance ||
                         box.Zip(copy, (a, b) => Math.Abs(a - b)).Max() > Geometry.DistanceTolerance)
                    Problem = "inconsistent_extent";
                else Bounds = box;
                Screen = Bounds;
                if (Problem == "inconsistent_extent")
                {
                    double[] display = Geometry.Vector(space.V("sw_box_mm"), 6);
                    if (Geometry.ValidBox(display))
                    {
                        Screen = new double[6];
                        for (int i = 0; i < 3; ++i)
                        {
                            Screen[i] = Math.Min(display[i], Math.Min(box[i], copy[i]));
                            Screen[i + 3] = Math.Max(display[i + 3], Math.Max(box[i + 3], copy[i + 3]));
                        }
                    }
                }
            }
        }

        internal bool SamePlacement(D actual)
        {
            foreach (var key in new[] { "file", "config", "suppression" })
                Require(Equal(actual.V(key), Reference.V(key)), "Changed " + key + ": " + Name);
            if (actual.V("pose") == null || Reference.V("pose") == null) return false;
            double[] seen = Geometry.Vector(actual["pose"], 12);
            Require(Geometry.ValidRotation(seen) && Geometry.ValidRotation(Pose) &&
                    Geometry.Distance(Pose, seen, 0, 9) <= Geometry.RotationTolerance &&
                    Geometry.Distance(Pose, seen, 9, 3) <= Geometry.DistanceTolerance, "Changed placement " + Name);
            return true;
        }

        internal D Label() => new D
        {
            ["name"] = Name, ["file"] = Reference.V("file"), ["config"] = Reference.V("config"),
            ["solids"] = SolidCount, ["bounds_issue"] = Problem
        };
    }

    internal sealed class PairScene
    {
        internal readonly SealedJob Snapshot;
        internal readonly string File;
        internal readonly string Config;
        internal readonly Dictionary<string, Occurrence> Nodes = new Dictionary<string, Occurrence>(StringComparer.Ordinal);
        internal readonly Occurrence[] Parts;

        internal PairScene(SealedJob job)
        {
            Snapshot = job;
            Require(job.Steps.Length == 1, "Expected one assembly trace");
            D trace = job.Report("trace", 1);
            File = trace.S("file");
            Config = trace.S("config");
            Require(File.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) &&
                    trace.Obj("scopes").B("all_loaded"), "Expected a full assembly trace");
            foreach (D row in trace.Obj("context").Items("instances"))
            {
                var occurrence = new Occurrence(row);
                Require(!Nodes.ContainsKey(occurrence.Name), "Duplicate occurrence " + occurrence.Name);
                Nodes.Add(occurrence.Name, occurrence);
            }
            Require(Nodes.Count > 0, "Empty snapshot");
            Parts = Nodes.Values.Where(o => !o.Assembly).OrderBy(o => o.Name, StringComparer.Ordinal).ToArray();
        }

        internal HashSet<string> Positions(D report)
        {
            Require(report.S("file") == File && report.S("config") == Config,
                    "Assembly or configuration changed");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var skipped = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in report.Items("components"))
            {
                string name = row.S("name");
                Require(Nodes.ContainsKey(name) && seen.Add(name), "Unexpected or duplicate occurrence " + name);
                if (!Nodes[name].SamePlacement(row)) skipped.Add(name);
            }
            Require(seen.Count == Nodes.Count, "Incomplete occurrence list");
            return skipped;
        }

        internal void Compare(PairScene control)
        {
            control.Snapshot.CheckAgainst(Snapshot);
            Require(File == control.File && Config == control.Config && Nodes.Count == control.Nodes.Count,
                    "Snapshots differ in scope");
            foreach (var pair in Nodes)
            {
                Require(control.Nodes.ContainsKey(pair.Key), "Missing occurrence " + pair.Key);
                var other = control.Nodes[pair.Key];
                Occurrence current = pair.Value;
                bool matched = current.SamePlacement(other.Reference);
                Require((matched || (!other.Resolved && !current.Resolved)) && current.Assembly == other.Assembly &&
                        current.SolidCount == other.SolidCount && current.Problem == other.Problem,
                        "Snapshots differ at " + pair.Key);
                if (current.Bounds != null)
                    Require(current.Bounds.Zip(other.Bounds, (a, b) => Math.Abs(a - b)).Max() <= Geometry.DistanceTolerance,
                            "Changed solid bounds " + pair.Key);
            }
        }

        internal static Tuple<string, string> Key(string a, string b)
        {
            Require(a != b, "Expected two different occurrences");
            return string.CompareOrdinal(a, b) < 0 ? Tuple.Create(a, b) : Tuple.Create(b, a);
        }
    }
}
