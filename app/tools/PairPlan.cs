using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using Pair = System.Tuple<string, string>;
using static SwJob.Util;
using static SwJob.Tools.Records;
using static SwJob.Tools.Geometry;

namespace SwJob.Tools
{
    // All combinations are accounted for, including missing geometry. Keep
    // only the requested page in memory. No SW instance or queue is opened.
    internal sealed class PairPlan
    {
        const int StepSize = 48;
        const int PageSize = 192;
        readonly PairComparison proof = new PairComparison();
        readonly PairCohort data;
        readonly PairScene scene;
        readonly string group;
        readonly int offset;
        readonly int limit;
        readonly D groups = new D();
        readonly D candidates = new D();
        readonly D excluded = new D();
        readonly List<D> list = new List<D>();
        readonly List<D> selected = new List<D>();
        readonly HashSet<string> ambiguous;
        readonly bool reverse;
        long examined, withBoxes, scanOnly, scanReview, near, found;
        static readonly string[] Groups = { "near", "far", "blocked", "measured", "review", "unknown", "scan-only", "scan-review", "all" };

        internal PairPlan(D spec, string filter, int first, int count, bool swapped)
        {
            Check(first >= 0 && count >= 0 && count <= 10000, "usage", "Invalid page bounds");
            Check(Groups.Contains(filter), "usage", "Unknown group " + filter);
            data = new PairCohort(spec, proof.Fetch, allowEmpty: true);
            scene = data.Scene;
            group = filter;
            offset = first;
            limit = count;
            reverse = swapped;
            Check((group != "scan-only" && group != "scan-review") || data.Scan != null,
                  "usage", "Include a scan to filter scan records");
            ambiguous = new HashSet<string>(scene.Nodes.Keys.GroupBy(k => k, CI)
                                               .Where(g => g.Count() > 1).Select(g => g.Key), CI);
        }

        string Block(Occurrence a, Occurrence b)
        {
            if (ambiguous.Contains(a.Name) || ambiguous.Contains(b.Name)) return "ambiguous_name";
            if (a.Problem != null || b.Problem != null) return "unverified_geometry";
            if ((long)a.SolidCount * b.SolidCount > 256) return "body_pair_limit";
            return null;
        }

        void Examine(Occurrence a, Occurrence b)
        {
            ++examined;
            string problem = Block(a, b);
            bool verified = a.Bounds != null && b.Bounds != null;
            if (verified) ++withBoxes;
            bool bounded = a.Screen != null && b.Screen != null;
            double? gap = bounded ? (double?)LowerBound(Overlap(a.Screen, b.Screen)) : null;
            bool candidate = gap.HasValue && gap.Value <= DistanceTolerance;
            Pair key = PairScene.Key(a.Name, b.Name);
            bool measured = data.Observations.TryGetValue(key, out var local);
            D reading = measured ? data.Inspect(key) : null;
            string status = measured ? reading.S("coverage") : problem != null ? "blocked" : "unmeasured";
            if (candidate) { ++near; Count(candidates, status); }
            string bucket = problem != null ? "blocked" : measured ? "measured" : candidate ? "near" : "far";
            Count(groups, bucket);
            if (problem != null) Count(excluded, problem);

            bool hasHit = data.Scan != null && data.Scan.HasRegion(key);
            bool scanHitOnly = !measured && hasHit && data.Scan.Confirmed(key);
            bool scanNeedsReview = !measured && hasHit && !scanHitOnly;
            if (scanNeedsReview) ++scanReview;
            if (scanHitOnly) ++scanOnly;
            if (!(group == "all" || group == bucket || group == status ||
                  (group == "scan-only" && scanHitOnly) || (group == "scan-review" && scanNeedsReview))) return;
            if (found++ < offset || list.Count >= limit) return;
            // For a reversal use the order actually submitted, not display
            // order. Unmeasured pairs are ordered by full occurrence paths.
            string left = measured ? local.First.Name : a.Name;
            string right = measured ? local.Second.Name : b.Name;
            D pair = new D { ["a"] = reverse ? right : left, ["b"] = reverse ? left : right };
            if (problem == null) selected.Add(pair);
            list.Add(new D(pair)
            {
                ["group"] = bucket, ["coverage"] = status, ["block"] = problem,
                ["box_gap_mm"] = verified ? gap : null, ["candidate"] = bounded ? (object)candidate : null,
                ["candidate_only"] = bounded && !verified, ["unverified_scan_only"] = scanNeedsReview, ["has_scan_region"] = data.Scan == null ? null : (object)hasHit,
                ["body_pairs"] = (long)a.SolidCount * b.SolidCount, ["evidence"] = reading
            });
        }

        D Step(D[] pairs) => new D
        {
            ["op"] = "pairs", ["file"] = scene.File, ["config"] = scene.Config, ["pairs"] = pairs
        };

        internal D Summarize()
        {
            Require(examined == 0, "This plan was already enumerated");
            for (int i = 0; i < scene.Parts.Length; ++i)
                for (int j = i + 1; j < scene.Parts.Length; ++j)
                    Examine(scene.Parts[i], scene.Parts[j]);
            var parts = (long)scene.Parts.Length;
            Require(examined == parts * (parts - 1) / 2 &&
                    groups.Values.Sum(Convert.ToInt64) == examined &&
                    data.Coverage.Values.Sum(Convert.ToInt64) == data.Observations.Count,
                    "Incomplete pair inventory");
            return new D
            {
                ["snapshot"] = scene.Snapshot.Id, ["file"] = scene.File, ["config"] = scene.Config,
                ["parts"] = parts, ["combinations"] = examined, ["bounded_pairs"] = withBoxes,
                ["candidates"] = near, ["candidate_coverage"] = candidates, ["groups"] = groups,
                ["blocked_reasons"] = excluded, ["measured"] = data.Summary(),
                ["scan_without_local"] = data.Scan == null ? null : (object)scanOnly,
                ["scan_review_without_local"] = data.Scan == null ? null : (object)scanReview,
                ["distance_tolerance_mm"] = DistanceTolerance, ["group"] = group, ["reverse"] = reverse,
                ["offset"] = offset, ["limit"] = limit, ["matching"] = found,
                ["next_offset"] = offset + list.Count < found && limit > 0 ? (object)((long)offset + list.Count) : null,
                ["rows"] = list.ToArray(), ["eligible_on_page"] = selected.Count, ["sources"] = proof.Confirm(),
                ["source_checked_now"] = false, ["executed"] = false, ["cad_release"] = "not_assessed"
            };
        }

        internal void Prepare(D report, string id, string directory, string engine, string destination, bool aba)
        {
            string path = Path.GetFullPath(destination);
            string source = Path.GetFullPath(directory);
            Plan.IdCheck(id);
            Check(engine == "inproc" || engine == "direct", "bad_engine", engine);
            Check(group != "all" && group != "blocked" && selected.Count > 0 && selected.Count == list.Count,
                  "usage", "Select a nonempty page of eligible pairs, without blocked entries");
            Check(selected.Count <= (aba ? StepSize : PageSize), "pair_limit",
                  aba ? "Use --limit 48 or less for an order trial" : "Use --limit 192 or less for a batch");
            Check(!Directory.Exists(Path.Combine(Home, "jobs", id)), "job_exists", id);
            Check(!UnderDir(path, Home) && !UnderDir(path, source) &&
                  Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase),
                  "usage", "Use a new JSON file outside both the source and the job store");
            Check(!UnderDir(source, Path.Combine(Home, "jobs")) && !Same(source, Path.Combine(Home, "jobs")),
                  "private_source", "Use a separate input folder");
            var inventory = Inventory(source);
            Require(inventory.Count == scene.Snapshot.Input.Count &&
                    inventory.All(entry => entry.Value == scene.Snapshot.Input.V(entry.Key) as string),
                    "Current input differs from the selected snapshot");
            var steps = new List<D>();
            for (int i = 0; i < selected.Count; i += StepSize)
                steps.Add(Step(selected.Skip(i).Take(StepSize).ToArray()));
            if (aba)
            {
                steps.Add(Step(selected.Select(item => new D
                    { ["a"] = item["b"], ["b"] = item["a"] }).ToArray()));
                steps.Add(Step(selected.ToArray()));
            }
            var request = new D
            {
                ["schema"] = 1, ["id"] = id, ["engine"] = engine, ["source"] = source,
                ["units"] = "mm-deg", ["steps"] = steps.ToArray()
            };
            // Run exactly the worker's manifest validator on the temporary
            // file. A failed validation never publishes a runnable request.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] bytes = Utf.GetBytes(Json(request));
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(bytes, 0, bytes.Length);
                var validation = Plan.Load(temp);
                Require(validation.Steps.Length == steps.Count && !validation.Steps.Any(Plan.Writes) &&
                        inventory.SequenceEqual(validation.Files) && FileHash(temp) == Sha(bytes),
                        "Inputs changed or unexpected planned writes");
                proof.Confirm();
                File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            report["source_checked_now"] = true;
            report["manifest"] = new D
            {
                ["id"] = id, ["path"] = path, ["sha256"] = Sha(bytes), ["steps"] = steps.Count,
                ["engine"] = engine, ["order_trial"] = aba, ["planned_writes"] = Array.Empty<string>()
            };
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 1 && Options.IsHelp(args[0]))
                return Commands.Print(new
                {
                    usage = "swjob.cmd pair-plan SPEC.json [--group GROUP] [--offset 0] [--limit 192] [--reverse] [--id ID --source DIR --out NEW.json [--engine inproc|direct] [--aba]]",
                    groups = Groups, example = new { snapshot = "trace-job", pairs = new[] { new { job = "batch" } } },
                    scope = "Offline only. A scan region may itself be disputed. Missing geometry cannot be scheduled."
                });
            var options = new Options(args, "group offset limit id source engine out", "reverse aba json");
            Check(options.Arguments.Count == 1, "usage", "Expected a selection file");
            bool write = options.Has("out");
            Check(write == options.Has("source") && write == options.Has("id") &&
                  (write || !(options.Has("engine") || options.Has("aba"))),
                  "usage", "Pass --out, --source and --id together to prepare a manifest");
            string file = Path.GetFullPath(options.Arguments[0]);
            string hash = FileHash(file);
            var plan = new PairPlan(Read(file), options.Get("group", "near"), options.Number("offset", 0),
                                    options.Number("limit", options.Has("aba") ? StepSize : PageSize), options.Has("reverse"));
            var report = plan.Summarize();
            Require(hash == FileHash(file), "Selection changed");
            report["spec_sha256"] = hash;
            if (write) plan.Prepare(report, options.Get("id"), options.Get("source"), options.Get("engine", Plan.DefaultEngine),
                                    options.Get("out"), options.Has("aba"));
            return Commands.Print(report);
        }
    }
}
