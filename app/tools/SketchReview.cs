using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    internal sealed class SketchReview
    {
        readonly SealedJob job;
        readonly D trace;
        readonly D meta;
        readonly D[] trials;
        readonly D status = new D(), components = new D();
        readonly List<D> gaps = new List<D>();
        readonly List<D> rows = new List<D>();
        readonly List<D> attempts = new List<D>();
        readonly Dictionary<string, Coverage> configs = new Dictionary<string, Coverage>();
        readonly string filter;
        readonly string instanceFile, config;
        readonly int offset, limit;
        int failures, review, sketches, drivers, proven, found;
        int mobile, faults;
        static readonly string[] Status = {
            "unknown", "unknown", "under", "fully", "over", "no_solution", "invalid_solution", "autosolve_off"
        };

        sealed class Coverage
        {
            internal readonly HashSet<string> Listed = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
        }

        internal SketchReview(SealedJob snapshot, Options options)
        {
            job = snapshot;
            filter = options.Get("filter", "all");
            instanceFile = options.Get("file");
            config = options.Get("config");
            offset = options.Number("offset", 0);
            limit = options.Number("limit", 10);
            Check(offset >= 0 && limit >= 0 && limit <= 10000 &&
                  new[] { "all", "attention", "failures", "review", "drivers", "tested" }.Contains(filter),
                  "usage", "Invalid filter, offset or limit");
            Check(!options.Has("file") || instanceFile.Length > 0, "usage", "Empty file name");
            Check(!options.Has("config") || (instanceFile.Length > 0 && config.Length > 0),
                  "usage", "Supply a document name and configuration together");
            int n = job.Steps.Length;
            Require(job.Steps[n - 1].S("op") == "trace" &&
                    job.Steps.Take(n - 1).All(s => s.S("op") == "part"), "Expected optional part trials and a final trace");
            trace = job.Report("trace", n);
            meta = new D
            {
                ["rebuilt"] = trace.B("rebuilt"),
                ["context_issues"] = trace.Obj("context").Arr("issues").Length
            };
            trials = Enumerable.Range(1, n - 1).Select(job.Trial).ToArray();
        }

        static string Decode(object value) => value is int code && code >= 1 && code < Status.Length ? Status[code] : "unknown";

        void Issue(string reason, string file, string cfg = null, string component = null)
        {
            var item = new D { ["reason"] = reason, ["file"] = file };
            if (cfg != null) item["config"] = cfg;
            if (component != null) item["instance"] = component;
            gaps.Add(item);
        }

        void Document(D record)
        {
            string file = record.S("file"), cfg = record.S("config");
            string source = record.V("owner") as string;
            if (string.IsNullOrEmpty(source)) source = file;
            Require(record.S("sha256") == job.Input.S(source), "Unmatched document source " + file);
            if (!configs.TryGetValue(file, out var known)) configs.Add(file, known = new Coverage());
            Require(known.Seen.Add(cfg), "Duplicate document and configuration " + file);
            known.Listed.UnionWith(Strings(record.Arr("configurations")));
            if (record.Arr("requested").Length != 0 || record.Arr("features").Length == 0 ||
                record.V("config_rebuilt") is false) Issue("incomplete_tree", file, cfg);

            var card = new SketchProfiles(record, meta, trials).Profile(true);
            if (card.Obj("concerns").ContainsKey("sketch_inventory_mismatch"))
                Issue("sketch_inventory_mismatch", file, cfg);
            foreach (D method in card.Items("methods"))
            {
                ++sketches;
                Count(status, Decode(method.V("status")));
                bool bad = !Equal(method.V("status"), 3) || !(method.V("fully_defined") is true);
                bool flagged = !Equal(method.V("fixed"), 0) || !(method.V("suppressed") is false);
                if (bad) ++failures;
                if (flagged) ++review;
                drivers += method.I("drivers");
                if (method.V("proof") != null) ++proven;
                if (instanceFile != "" && instanceFile != file || config != "" && config != cfg) continue;
                bool selected = filter == "all" || filter == "attention" && (bad || flagged) ||
                                filter == "failures" && bad || filter == "review" && flagged ||
                                filter == "drivers" && method.I("drivers") > 0 ||
                                filter == "tested" && method.V("proof") != null;
                if (!selected || found++ < offset || rows.Count >= limit) continue;
                rows.Add(new D(method)
                {
                    ["file"] = file, ["config"] = cfg, ["assembly"] = record.B("assembly"),
                    ["source_sha256"] = record["sha256"], ["document_owner"] = record.V("owner"),
                    ["concerns"] = card.Obj("concerns"), ["failure"] = bad, ["review"] = flagged
                });
            }
            foreach (var trial in card.Items("trials"))
                attempts.Add(new D(trial) { ["file"] = file, ["config"] = cfg });
        }

        void InspectScope()
        {
            foreach (var entry in configs)
            {
                var coverage = entry.Value;
                if (!coverage.Seen.SetEquals(coverage.Listed))
                    gaps.Add(new D
                    {
                        ["file"] = entry.Key, ["reason"] = "config_coverage",
                        ["unread"] = coverage.Listed.Except(coverage.Seen).OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                        ["unlisted"] = coverage.Seen.Except(coverage.Listed).OrderBy(x => x, StringComparer.Ordinal).ToArray()
                    });
            }
            var totals = trace.Obj("totals");
            if (totals.I("issues") != 0 || (trace.S("file").EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) &&
                !trace.Obj("scopes").B("all_loaded"))) Issue("trace_issues_or_rebuild", trace.S("file"));
            if (totals.I("sketches") != sketches || totals.I("selected") != trace.Arr("records").Length)
                Issue("trace_count_mismatch", trace.S("file"));
            foreach (D row in trace.Obj("context").Items("instances"))
            {
                string kind = Decode(row.V("constraint_status"));
                Count(components, kind);
                if (kind == "under" && row.V("fixed_position") is false) ++mobile;
                else if (kind != "fully") ++faults;
                string file = row.V("file") as string ?? "", cfg = row.V("config") as string ?? "";
                if (!configs.TryGetValue(file, out var coverage) || !coverage.Seen.Contains(cfg))
                    Issue("unread_instance", file, cfg, row.S("name"));
            }
            if (sketches == 0) Issue("no_sketch_evidence", trace.S("file"));
            if (instanceFile.Length > 0)
                Check(configs.TryGetValue(instanceFile, out var selected) &&
                      (config == "" || selected.Seen.Contains(config)), "bad_scope", "Unknown document or configuration");
        }

        internal D Summarize()
        {
            foreach (var record in trace.Items("records")) Document(record);
            InspectScope();
            job.CheckEnd();
            return new D
            {
                ["snapshot"] = job.Source(), ["file"] = trace.S("file"), ["config"] = trace.S("config"),
                ["documents"] = configs.Count, ["records"] = trace.Arr("records").Length,
                ["sketches"] = sketches, ["sketch_counts"] = status, ["sketch_failures"] = failures,
                ["sketch_review"] = review, ["coverage_gaps"] = gaps.ToArray(),
                ["sketch_gate"] = failures > 0 ? "blocked" : gaps.Count > 0 ? "unverified" : review > 0 ? "review" : "observed_3",
                ["component_counts"] = components, ["mobile_components"] = mobile,
                ["component_faults_or_unknown"] = faults, ["mate_errors"] = trace.Obj("totals").I("mate_errors"),
                ["editable_sketch_dimensions"] = drivers, ["tested_annuli"] = proven, ["trials"] = attempts.ToArray(),
                ["filter"] = filter, ["document_filter"] = instanceFile, ["configuration_filter"] = config,
                ["offset"] = offset, ["limit"] = limit, ["matching"] = found, ["rows"] = rows.ToArray(),
                ["source_checked_now"] = false, ["cad_release"] = "not_assessed"
            };
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 1 && Options.IsHelp(args[0]))
                return Commands.Print(new
                {
                    usage = "swjob.cmd sketch-evidence JOB [--file NAME [--config NAME]] [--filter all|attention|failures|review|drivers|tested] [--offset 0] [--limit 10]",
                    scope = "Historical snapshot. Counts, coverage and trials cover the full trace. Filters limit the sketch list only.",
                    trials = "An editable dimension is a candidate. Only a recorded reversible trial provides evidence of a change."
                });
            var options = new Options(args, "filter file config offset limit", "json");
            Check(options.Arguments.Count == 1, "usage", "Expected a trace job");
            return Commands.Print(new SketchReview(new SealedJob(options.Arguments[0]), options).Summarize());
        }
    }
}
