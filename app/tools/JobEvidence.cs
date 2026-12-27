using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    internal sealed class JobEvidence
    {
        readonly string folder;
        readonly string stateFile;
        readonly string stateDigest;
        readonly D state;
        readonly D input;
        readonly D output;
        readonly D request;
        readonly D counts = new D();
        readonly D stages = new D();
        readonly D mateTypes = new D();
        readonly List<object> parts = new List<object>();
        readonly List<object> assemblies = new List<object>();
        readonly List<D> configurations = new List<D>();
        readonly Dictionary<int, D> reopened = new Dictionary<int, D>();
        readonly D result;
        readonly D[] planned;
        readonly bool strict;

        internal JobEvidence(string job, bool rehash, bool strict)
        {
            stateFile = Path.Combine(Home, "jobs", Plan.IdCheck(job), "state.json");
            stateDigest = FileHash(stateFile);
            state = State(job, out folder);
            Require(state.S("state") == "succeeded", job + ": " + state.S("state"));
            this.strict = strict;
            if (strict) Seals(folder, state);
            input = Read(Path.Combine(folder, "input.json"));
            output = Read(Path.Combine(folder, "output.json"));
            request = Read(Path.Combine(folder, "request.json"));
            Require(request.S("id") == job, "Different request ID");
            if (rehash)
            {
                var work = Path.Combine(folder, "work");
                foreach (var entry in output)
                    Require(FileHash(Child(work, entry.Key)) == entry.Value as string, "work file changed " + entry.Key);
            }

            planned = request.Items("steps");
            var plan = new D(request);
            plan.Remove("id");
            plan.Remove("engine");
            string engine = state.S("engine");
            D model = SessionEvidence.Model(folder, state, planned.Length);
            result = new D
            {
                ["job"] = job, ["attempt"] = state["number"], ["input_sha256"] = Fingerprint(input),
                ["steps_sha256"] = Fingerprint(plan), ["runtime"] = state.V("runtime"),
                ["engine"] = engine, ["elapsed_ms"] = state["elapsed_ms"], ["copy_ms"] = state["copy_ms"],
                ["queue_ms"] = state["queue_ms"], ["files"] = input.Count, ["changed"] = state.Arr("changed").Length,
                ["session"] = model, ["mechanical_audit"] = state["mechanical_audit"]
            };
            if (state.B("saved")) VerifyWrites(engine, model);
            else Require(Equal(input, output), "unplanned change");
        }

        void VerifyWrites(string engine, D model)
        {
            Require(state.S("verification") == "verified", "unverified writes");
            string verify = Path.Combine(folder, "verify");
            D cold = SessionEvidence.ReadPhase(verify, engine);
            int pid = cold.I("pid");
            Require(model.ContainsKey("pids")
                ? !model.Arr("pids").Select(x => Convert.ToInt32(x)).Contains(pid) : model.I("pid") != pid,
                "same process for verify");
            result["reopen"] = cold;
            D saved = Read(Path.Combine(folder, "saved.json"));
            Require(Equal(saved["files"], output) && saved.S("hash") == state.S("hash"), "checkpoint mismatch");
            foreach (var proof in saved.Obj("proofs"))
                Require(FileHash(Child(folder, proof.Key)) == proof.Value as string, "proof mismatch " + proof.Key);
            var steps = Rows(Path.Combine(verify, "steps.json"));
            foreach (var row in steps)
            {
                int index = row.I("step");
                Require(index > 0 && index <= planned.Length && !reopened.ContainsKey(index),
                        "invalid or duplicate cold step");
                reopened.Add(index, row.Obj("result"));
            }
            var files = new HashSet<string>(reopened.Values.Select(x => x.S("file")), StringComparer.Ordinal);
            Require(files.SetEquals(Strings(state["changed"])), "cold file list");
            if (steps.Length > 0) result["cold_steps_ms"] = steps.Select(r => r["total_ms"]).ToArray();
        }

        D Proof(string name)
        {
            if (strict) Require(state.Obj("record_hashes").ContainsKey(name), "unsealed report " + name);
            return Read(Child(folder, name));
        }

        void Part(int number, D step, D record)
        {
            D report = Proof(record.S("report"));
            D final = report.Obj("final");
            var sketches = final.Items("sketch_data");
            Require(sketches.Length == final.I("sketches") &&
                    sketches.All(x => x.I("status") == 3 && x.I("fixed") == 0), "sketch status");
            var runs = report.Items("runs");
            Require(runs.Length == step.Arr("trials", true).Length && runs.All(x => x.B("restored")), "trial count");
            if (reopened.ContainsKey(number))
            {
                D file = Read(Path.Combine(folder, "verify", "checked-" + number + ".json"));
                Require(Equal(file["hash"], output[step.S("file")]) &&
                        Equal(file.Obj("actual")["dims"], final["dims"]), "dimensions");
            }
            Count(counts, "parts");
            Count(counts, "sketches", sketches.Length);
            Count(counts, "absorbed", sketches.Count(x => !string.IsNullOrEmpty(x.V("parent") as string)));
            foreach (var key in new[] { "dimensions", "bodies" }) Count(counts, key, final.I(key));
            Count(counts, "trials", runs.Length);
            if (step.S("op") == "build_part")
            {
                Count(counts, "copied", step.B("copy") ? 1 : 0);
                Count(counts, "generated", step.B("copy") ? 0 : 1);
            }
            var box = final.Arr("box").Select(v => Math.Round(Num(v, "box"), 5)).ToArray();
            parts.Add(new object[] { final["config"], final["dims"], box, Math.Round(final.N("volume"), 4),
                                     final["cylinders"] });
        }

        void Assembly(int number, D step, D record)
        {
            D witness = Proof(record.S("report"));
            D expected = step.Obj("after");
            D cold = reopened[number];
            Require(step.Arr("mates", true).Length == witness.Arr("links").Length &&
                    witness.Arr("links").Length == cold.I("new_links") &&
                    Equal(cold["hash"], output[step.S("file")]) &&
                    cold.I("components") == expected.I("components") && cold.I("mates") == expected.I("mates"),
                    "assembly readback");
            Count(counts, "assemblies");
            foreach (var key in new[] { "moved", "stationary", "removed", "inserted" })
                Count(counts, key, record.I(key));
            Count(counts, "deleted_mates", record.I("lost_mates"));
            Count(counts, "created_mates", record.I("added_mates"));
            Count(counts, "components", cold.I("components"));
            Count(counts, "mates", cold.I("mates"));
            assemblies.Add(new object[] { record["file"], SortedNames(witness, "names"), SortedNames(witness, "lost") });
        }

        static string[] SortedNames(D witness, string key)
        {
            // Artifacts may use either a set of names or a name-to-record index.
            IEnumerable<string> names = witness.V(key) is D keyed ? keyed.Keys : (IEnumerable<string>)Strings(witness[key]);
            return names.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        }

        void Reassemble(int number, D step)
        {
            D witness = Proof("reassemble-" + number + ".json");
            D cold = reopened[number];
            Require(Equal(witness["stats"], cold) && step.Arr("mates").Length == cold.I("new_links") &&
                    step.Arr("replace").Length == cold.I("rebuilt_components"), "reassembly readback");
            Count(counts, "assemblies");
            Count(counts, "inserted", cold.I("rebuilt_components"));
            Count(counts, "created_mates", cold.I("new_links"));
            foreach (var recipe in witness.Items("recipes")) Count(mateTypes, Convert.ToString(recipe["type"]));
            assemblies.Add(new object[] { cold["file"], SortedNames(witness, "names") });
        }

        internal D Audit(bool requireComparable = false)
        {
            D[] steps = Rows(Path.Combine(folder, "steps.json"));
            Require(steps.Length > 0 && steps.Length == planned.Length, "wrong step count");
            result["steps_ms"] = steps.Select(s => s["total_ms"]).ToArray();
            for (int i = 0; i < steps.Length; ++i)
            {
                D step = planned[i], item = steps[i], record = item.Obj("result");
                int n = i + 1;
                string op = step.S("op");
                Require(item.I("step") == n && item.S("op") == op && Equal(item["file"], step.V("file")),
                        "file or operation mismatch");
                if (record.ContainsKey("timings")) Merge(stages, record.Obj("timings"));
                Count(stages, "close", item.I("total_ms") - item.I("work_ms"));
                switch (op)
                {
                    case "part":
                    case "build_part": Part(n, step, record); break;
                    case "assembly": Assembly(n, step, record); break;
                    case "reassemble": Reassemble(n, step); break;
                    case "inspect":
                        Merge(counts, record.Obj("totals"));
                        configurations.Add(record.Obj("totals"));
                        break;
                    default:
                        Require(!requireComparable, "No model fingerprint for " + op + ". Use the operation-specific report.");
                        break;
                }
            }
            result["counts"] = counts;
            result["stage_ms"] = stages;
            result["mate_types"] = mateTypes;
            result["results_sha256"] = Fingerprint(new object[] { parts, assemblies, configurations });
            if (strict) Seals(folder, state);
            Require(FileHash(stateFile) == stateDigest, "job changed during audit");
            return result;
        }

        internal static D Summarize(D[] rows)
        {
            Require(rows.Length > 0, "no workloads");
            foreach (var key in new[] { "input_sha256", "steps_sha256", "results_sha256", "counts" })
                Require(rows.All(r => Equal(r[key], rows[0][key])), "workloads differ: " + key);
            var summary = new D();
            foreach (var group in rows.GroupBy(x => x.S("engine")).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var stats = new D { ["runs"] = group.Count() };
                foreach (string field in new[] { "elapsed_ms", "excluding_queue_ms", "task_ms", "client_ms" })
                {
                    var samples = new List<double>();
                    foreach (D r in group)
                    {
                        if (field == "task_ms") samples.Add(r.Obj("session").N(field));
                        else if (field == "excluding_queue_ms") samples.Add(r.N("elapsed_ms") - r.N("queue_ms"));
                        else if (r.ContainsKey(field)) samples.Add(r.N(field));
                    }
                    if (samples.Count > 0)
                        stats[field] = new { values = samples, median = Median(samples), worst = samples.Max() };
                }
                summary[group.Key] = stats;
            }
            return summary;
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 1 && Tools.Options.IsHelp(args[0]))
            {
                Console.WriteLine("swjob.cmd evidence JOB [JOB ...] [--compare] [--rehash] [--out FILE]");
                Console.WriteLine("Check sealed job records. / 核对已封存任务，--rehash 另核工作件。");
                return 0;
            }
            var opt = new Tools.Options(args, "out", "rehash compare");
            Require(opt.Arguments.Count > 0, "missing job");
            Require(opt.Arguments.Distinct(CI).Count() == opt.Arguments.Count, "duplicate job");
            D[] runs = opt.Arguments.Select(job => new JobEvidence(job, opt.Has("rehash"), true).Audit(opt.Has("compare"))).ToArray();
            var matched = opt.Has("compare") ? Summarize(runs) : new D();
            var data = new { runs, matched };
            if (opt.Has("out"))
            {
                string path = Path.GetFullPath(opt.Get("out"));
                Require(!UnderDir(path, Path.Combine(Home, "jobs")) && !File.Exists(path), "Choose a new output outside the job directory");
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, Utf)) writer.WriteLine(Json(data));
            }
            return Commands.Print(data);
        }
    }
}
