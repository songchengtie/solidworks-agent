using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using Pair = System.Tuple<string, string>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    internal sealed class PairCohort
    {
        internal readonly PairScene Scene;
        internal readonly Dictionary<Pair, LocalMeasurement> Observations = new Dictionary<Pair, LocalMeasurement>();
        internal readonly List<Pair> Order = new List<Pair>();
        internal readonly ScanReview Scan;
        internal readonly D Readings = new D();
        internal readonly D Issues = new D();
        internal readonly D Coverage = new D();

        internal PairCohort(D specification, Func<string, SealedJob> fetch, PairScene scene = null, bool allowEmpty = false)
        {
            specification.Only("snapshot pairs scan");
            Scene = scene != null && !specification.ContainsKey("snapshot") ? scene :
                    new PairScene(fetch(specification.S("snapshot")));
            if (scene != null && scene != Scene) scene.Compare(Scene);
            foreach (var entry in specification.Items("pairs", allowEmpty))
            {
                entry.Only("job step");
                SealedJob job = fetch(entry.S("job"));
                job.CheckAgainst(Scene.Snapshot);
                if (entry.ContainsKey("step")) Attach(job, entry.I("step"));
                else
                {
                    int before = Observations.Count;
                    for (int i = 0; i < job.Steps.Length; i++)
                        if (job.Steps[i].S("op") == "pairs") Attach(job, i + 1);
                    Require(Observations.Count > before, "No pair measurements " + job.Id);
                }
            }
            Require(allowEmpty || Observations.Count > 0, "No pair measurements");
            if (specification.ContainsKey("scan"))
            {
                var scan = specification.Obj("scan");
                scan.Only("job step");
                Scan = new ScanReview(Scene, fetch(scan.S("job")), scan.I("step", 1));
            }
        }

        void Attach(SealedJob job, int step)
        {
            D report = job.Report("pairs", step);
            var absent = Scene.Positions(report);
            D[] observations = report.Items("rows");
            D[] requested = job.Steps[step - 1].Items("pairs");
            Require(report.V("coincidence") is false && report.V("saved") is false &&
                    observations.Length == requested.Length && observations.Length != 0 &&
                    job.Results[step - 1].Obj("result").I("pairs") == requested.Length,
                    "Unmatched pair report " + job.Id);
            for (int i = 0; i < requested.Length; i++)
            {
                D row = observations[i];
                string a = row.S("a"), b = row.S("b");
                Pair key = PairScene.Key(a, b);
                Require(a == requested[i].S("a") && b == requested[i].S("b"), "Unexpected pair or order " + job.Id);
                Require(Scene.Nodes.ContainsKey(a) && Scene.Nodes.ContainsKey(b) &&
                        !Scene.Nodes[a].Assembly && !Scene.Nodes[b].Assembly &&
                        !absent.Contains(a) && !absent.Contains(b), "Missing part placement " + job.Id);
                Require(!Observations.ContainsKey(key), "Repeated pair in one selection " + job.Id + " step " + step);
                Order.Add(key);
                Observations.Add(key, new LocalMeasurement(Scene.Nodes[a], Scene.Nodes[b], row, job.Id, step, i));
            }
        }

        internal D Inspect(Pair key)
        {
            LocalMeasurement value = Observations[key];
            D scan = Scan?.Review(key, value);
            bool dispute = scan != null && scan.Arr("reasons").Length > 0;
            string flag = value.Unknown ? "unknown" : dispute ? "review" : "classified";
            Count(Readings, value.Status);
            Count(Coverage, flag);
            foreach (string reason in value.Reasons) Count(Issues, reason);
            return new D { ["local"] = value.Result, ["whole_scan"] = scan, ["coverage"] = flag };
        }

        internal D Summary()
        {
            var result = new D
            {
                ["snapshot"] = Scene.Snapshot.Id, ["measured"] = Observations.Count,
                ["readings"] = Readings, ["issues"] = Issues, ["coverage"] = Coverage,
                ["scan"] = Scan?.Summary(Order)
            };
            return result;
        }
    }

    internal sealed class PairComparison
    {
        readonly Dictionary<string, SealedJob> jobs = new Dictionary<string, SealedJob>(StringComparer.OrdinalIgnoreCase);

        internal SealedJob Fetch(string id)
        {
            if (!jobs.TryGetValue(id, out var item)) jobs.Add(id, item = new SealedJob(id));
            Require(item.Id == id, "Ambiguous job id " + id);
            return item;
        }

        internal D[] Confirm()
        {
            foreach (var job in jobs.Values) job.CheckEnd();
            return jobs.Values.OrderBy(j => j.Id, StringComparer.Ordinal).Select(j => j.Source()).ToArray();
        }

        internal D Analyze(D specification, int offset, int limit, string filter)
        {
            specification.Only("snapshot pairs scan control");
            var baseline = new D(specification);
            baseline.Remove("control");
            var trial = new PairCohort(baseline, Fetch);
            PairCohort control = null;
            if (specification.ContainsKey("control"))
            {
                control = new PairCohort(specification.Obj("control"), Fetch, trial.Scene);
                Require(control.Observations.Count == trial.Observations.Count &&
                        trial.Order.All(control.Observations.ContainsKey), "Pair sets differ between selections");
            }
            Check(limit >= 0 && limit <= 10000 && offset >= 0, "usage", "Invalid offset or limit (0..10000)");
            Check(new[] { "all", "attention", "changed", "moved", "review", "unknown" }.Contains(filter),
                  "usage", "Unknown selection " + filter);
            Check(control != null || (filter != "changed" && filter != "moved"), "usage", "Control required for " + filter);
            var totals = new D();
            var page = new List<D>();
            int found = 0;
            foreach (Pair key in trial.Order)
            {
                D row = trial.Inspect(key);
                string coverage = row.S("coverage");
                bool moved = false, changed = false, needsReview = coverage == "review", unknown = coverage == "unknown";
                if (control != null)
                {
                    D other = control.Inspect(key);
                    D diff = trial.Observations[key].Compare(control.Observations[key]);
                    foreach (string label in new[] { "same_class", "same_readings", "reversed", "both_unknown",
                                                       "witness_compared", "witness_moved" })
                        if (diff.B(label)) Count(totals, label);
                    moved = diff.B("witness_moved");
                    changed = !diff.B("same_readings");
                    needsReview |= other.S("coverage") == "review";
                    unknown |= other.S("coverage") == "unknown";
                    row["control"] = other;
                    row["comparison"] = diff;
                }
                if (changed) Count(totals, "different_readings");
                if (needsReview || unknown || changed) Count(totals, "attention");
                bool include = filter == "all" || (filter == "review" && needsReview) ||
                               (filter == "unknown" && unknown) || (filter == "moved" && moved) ||
                               (filter == "changed" && changed) ||
                               (filter == "attention" && (unknown || needsReview || changed));
                if (!include || found++ < offset || page.Count >= limit) continue;
                var local = trial.Observations[key];
                row["first"] = local.First.Label();
                row["second"] = local.Second.Label();
                if (local.Spans != null) row["box_gap_mm"] = Geometry.LowerBound(local.Spans);
                page.Add(row);
            }
            PairScene scene = trial.Scene;
            long possible = (long)scene.Parts.Length * (scene.Parts.Length - 1) / 2;
            return new D
            {
                ["schema"] = 1, ["file"] = scene.File, ["config"] = scene.Config,
                ["runtime"] = scene.Snapshot.Runtime, ["part_occurrences"] = scene.Parts.Length,
                ["unmeasured_part_pairs"] = possible - trial.Order.Count,
                ["distance_tolerance_mm"] = Geometry.DistanceTolerance, ["volume_absolute_mm3"] = Geometry.AbsoluteVolume,
                ["volume_relative"] = Geometry.RelativeVolume, ["baseline"] = trial.Summary(),
                ["control"] = control?.Summary(), ["totals"] = totals, ["filter"] = filter, ["matching"] = found,
                ["offset"] = offset, ["limit"] = limit, ["rows"] = page.ToArray(),
                ["sources"] = Confirm(),
                ["source_checked_now"] = false, ["cad_release"] = "not_assessed"
            };
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 1 && Options.IsHelp(args[0]))
                return Commands.Print(new
                {
                    usage = "swjob.cmd compare-pairs SPEC.json [--filter all|attention|changed|moved|unknown|review] [--offset 0] [--limit 10] [--out NEW.json]",
                    example = new { snapshot = "trace-job", pairs = new[] { new { job = "aba", step = 1 } },
                                    control = new { pairs = new[] { new { job = "aba", step = 2 } } } },
                    scan = new { job = "optional-scan", step = 1 },
                    scope = "Local readings only. Totals precede filtering and pagination. An absent scan hit cannot rule out overlap."
                });
            var options = new Options(args, "out offset limit filter", "json");
            Check(options.Arguments.Count == 1, "usage", "Expected one comparison file");
            string file = Path.GetFullPath(options.Arguments[0]);
            string digest = FileHash(file);
            D report = new PairComparison().Analyze(Read(file), options.Number("offset", 0), options.Number("limit", 10),
                                                    options.Get("filter", "all"));
            Require(FileHash(file) == digest, "Comparison file changed");
            report["spec_sha256"] = digest;
            if (!options.Has("out")) return Commands.Print(report);
            string output = Path.GetFullPath(options.Get("out"));
            Check(!UnderDir(output, Home) && Path.GetExtension(output).Equals(".json", StringComparison.OrdinalIgnoreCase),
                  "usage", "Use a new JSON file outside the job store");
            byte[] bytes = Utf.GetBytes(Json(report));
            using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes, 0, bytes.Length);
            return Commands.Print(new { file = output, sha256 = Sha(bytes), rows = report.Arr("rows").Length,
                                        matching = report.I("matching"), totals = report.Obj("totals") });
        }
    }
}
