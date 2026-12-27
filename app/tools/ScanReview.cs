using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using Pair = System.Tuple<string, string>;
using static SwJob.Util;
using static SwJob.Tools.Records;
using static SwJob.Tools.Geometry;

namespace SwJob.Tools
{
    internal sealed class ScanReview
    {
        internal readonly string Job;
        internal readonly int Step;
        readonly PairScene scene;
        readonly HashSet<string> skipped;
        readonly Dictionary<Pair, List<D>> grouped = new Dictionary<Pair, List<D>>();
        readonly List<D> other = new List<D>();
        readonly int regions;
        static readonly bool[] Expected = { false, false, true, false, true, false, false };

        internal ScanReview(PairScene source, SealedJob job, int number)
        {
            Job = job.Id;
            Step = number;
            scene = source;
            job.CheckAgainst(scene.Snapshot);
            D report = job.Report("clash", number);
            Require(report.B("restored") && report.V("saved") is false && Equal(report.Arr("flags"), Expected),
                    "Unrestored or incompatible scan " + Job);
            skipped = source.Positions(report);
            D[] hits = report.Items("hits");
            regions = hits.Length;
            Require(report.I("count") == regions && job.Results[number - 1].Obj("result").I("count") == regions,
                    "Wrong scan region count " + Job);
            for (int i = 0; i < hits.Length; i++) Region(hits[i], i);
        }

        void Region(D hit, int index)
        {
            var reasons = new List<string>();
            string[] names = Strings(hit.Arr("names"));
            Require(names.All(scene.Nodes.ContainsKey), "Scan region outside assembly " + Job);
            bool cross = names.Length == 2 && names[0] != names[1];
            if (!cross) reasons.Add(names.Length == 2 ? "same_instance_multiple_bodies" : "pair_unresolved");
            if (!(hit.V("possible") is false) || !(hit.V("ignored") is false)) reasons.Add("possible_or_ignored");
            double? body = Finite(hit.V("body_mm3")) ? (double?)hit.N("body_mm3") : null;
            double? stated = Finite(hit.V("reported")) ? (double?)(hit.N("reported") * 1e9) : null;
            if (!Finite(stated)) stated = null;
            if (!(body > 0) || !(stated > 0)) reasons.Add("missing_or_invalid_volume");
            else if (!CloseVolume(body.Value, stated.Value)) reasons.Add("volume_disagreement");
            var region = new D
            {
                ["index"] = index, ["names"] = names, ["body_mm3"] = body,
                ["reported_mm3"] = stated, ["centroid_mm"] = Vector(hit.V("centroid_mm"), 3),
                ["reasons"] = reasons.ToArray()
            };
            if (!cross) { other.Add(region); return; }
            var pair = PairScene.Key(names[0], names[1]);
            if (!grouped.TryGetValue(pair, out var entries)) grouped.Add(pair, entries = new List<D>());
            entries.Add(region);
        }

        internal bool HasRegion(Pair key) => grouped.ContainsKey(key);

        internal bool Confirmed(Pair key)
        {
            if (!grouped.TryGetValue(key, out var entries) || entries.Any(x => x.Arr("reasons").Length != 0))
                return false;
            Occurrence a = scene.Nodes[key.Item1], b = scene.Nodes[key.Item2];
            if (a.Assembly || b.Assembly || !a.Resolved || !b.Resolved ||
                skipped.Contains(a.Name) || skipped.Contains(b.Name)) return false;
            double volume = entries.Sum(x => x.N("body_mm3"));
            return Finite(volume) && (a.Bounds == null || b.Bounds == null ||
                                      PossibleVolume(Overlap(a.Bounds, b.Bounds), volume));
        }

        internal D Summary(IEnumerable<Pair> selected)
        {
            var keys = new HashSet<Pair>(selected);
            return new D
            {
                ["job"] = Job, ["step"] = Step, ["regions"] = regions,
                ["cross_pairs"] = grouped.Count, ["other_regions"] = other.Count,
                ["within_regions"] = other.Count(x => x.Arr("names").Length == 2),
                ["cross_pairs_without_local_result"] = grouped.Keys.Count(k => !keys.Contains(k)),
                ["missing_poses"] = skipped.OrderBy(x => x, StringComparer.Ordinal).ToArray()
            };
        }

        internal D Review(Pair pair, LocalMeasurement local)
        {
            var reasons = new SortedSet<string>(StringComparer.Ordinal);
            var a = local.First;
            var b = local.Second;
            bool missing = skipped.Contains(a.Name) || skipped.Contains(b.Name);
            if (missing) reasons.Add("missing_scan_pose");
            var entries = grouped.TryGetValue(pair, out var items) ? items : new List<D>();
            double volume = 0;
            foreach (D region in entries)
            {
                string[] problems = Strings(region.Arr("reasons"));
                if (problems.Length == 0) volume += region.N("body_mm3");
                else reasons.UnionWith(problems);
            }
            Require(Finite(volume), "Unrepresentable region volume");
            if (volume > 0)
            {
                if (entries.Any(x => x.Arr("reasons").Length != 0)) reasons.Add("other_unverified_hit_same_pair");
                if (!a.Resolved || !b.Resolved || missing) reasons.Add("unresolved_part");
                if (local.Spans != null && !PossibleVolume(local.Spans, volume))
                    reasons.Add("positive_volume_outside_boxes");
                if (local.Status == "overlap")
                {
                    if (Math.Abs(volume - local.Result.N("overlap_mm3")) > Math.Max(AbsoluteVolume, volume * RelativeVolume))
                        reasons.Add("local_volume_differs");
                }
                else if (!local.Unknown) reasons.Add("local_result_disagrees");
            }
            if (entries.Count == 0 && reasons.Count == 0 && local.Status == "overlap")
                reasons.Add("local_only_positive");
            bool conflicting = reasons.Count > 0 && local.Status == "overlap" &&
                reasons.IsSubsetOf(new[] { "other_unverified_hit_same_pair", "volume_disagreement", "local_volume_differs" });
            return new D
            {
                ["job"] = Job, ["step"] = Step,
                ["status"] = conflicting ? "positive_but_conflicting_volume" : reasons.Count > 0 ? "review" :
                             volume > 0 ? "overlap" : "not_reported",
                ["overlap_mm3"] = reasons.Count == 0 && volume > 0 ? (object)volume : null,
                ["reasons"] = reasons.ToArray(), ["regions"] = entries.ToArray()
            };
        }
    }
}
