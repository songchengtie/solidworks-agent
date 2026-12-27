using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using SwJob.Tools;
using static SwJob.Util;

namespace SwJob.Tests
{
    // Synthetic JSON and plain text only. The copied executables run in an
    // isolated store with the native offline switch set before any command.
    internal static partial class NativeTests
    {
        static readonly List<string> Results = new List<string>();
        static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string Source = Path.Combine(Root, "model input 模型");
        const string AssemblyFile = "assembly.SLDASM";
        const string PartFile = "part.SLDPRT";
        const string Config = "Default";
        const string Left = "sub-1/pin-1";
        const string Right = "sub-1/plate-1";
        static readonly int[] Pose = { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };
        static string Attempt(string name) => Path.Combine(Home, "jobs", name, "attempt-001");
        static string StatePath(string name) => Path.Combine(Home, "jobs", name, "state.json");
        static D Copy(D item) => Parse(Json(item));

        static void Test(string name, bool value)
        {
            if (!value || Results.Contains(name)) throw new Exception("Failed or duplicated test: " + name);
            Results.Add(name);
        }

        static void Reject(string name, Action call)
        {
            try { call(); }
            catch (JobError) { Test(name, true); return; }
            throw new Exception("Expected rejection: " + name);
        }

        static D Invoke(int exit, string command, params string[] args)
        {
            var info = new ProcessStartInfo(Path.Combine(Root, "SwJob.Tools.exe"),
                string.Join(" ", new[] { command }.Concat(args).Select(Commands.Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Utf, StandardErrorEncoding = Utf
            };
            using (Process process = Process.Start(info))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) throw new TimeoutException(command);
                var result = Parse(stdout.Result);
                if (process.ExitCode != exit || stderr.Result != "" || (exit != 0 && result.S("state") != "rejected"))
                    throw new Exception("Unexpected command result: " + command + " " + stdout.Result + stderr.Result);
                return result;
            }
        }

        static D Settings() => Parse(Json(new
        {
            sw_pid = 123, existing = new[] { 789 }, exit = "clean", exit_code = "0x00000000", exit_signalled = true,
            exit_requested = true, task = "completed", event_check = "read", doc_count = 0, fault_events = new int[0],
            revision = "fixture", startup_ms = 110, exit_wait_ms = 10, task_ms = 120, elapsed_ms = 240,
            command_in_progress = true, option_ids = new[] { 10, 119, 372, 446 },
            options_before = new[] { true, true, false, true }, options_after = new[] { true, true, false, true },
            frame_policy = true, frame_restored = true, frame_visible_begin = false, frame_visible_end = false,
            cwd_restored = true, addin = new { action = "disabled", before = 0, restored = 0, after_exit = 0 }
        }));

        static D Component(string name, double x, int solids = 1)
        {
            var bounds = new[] { x, 0, 0, x + 2, 2, 2 };
            var pose = Pose.Select(v => (double)v).ToArray();
            pose[9] = x;
            return Parse(Json(new
            {
                name, file = PartFile, config = Config, suppression = 2, pose, fixed_position = false, constraint_status = 2,
                space = new { assembly = false, solids, checked_solids = solids, box_mm = bounds, copy_box_mm = bounds,
                              sw_box_mm = bounds, max_delta_mm = 0 }
            }));
        }

        static D Trace(params D[] components)
        {
            return Parse(Json(new
            {
                file = AssemblyFile, config = Config, rebuilt = true,
                scopes = new { all_loaded = true, full_mates = true },
                totals = new { issues = 0, mate_errors = 0, selected = 0, sketches = 0 },
                records = new D[0], context = new { instances = components, issues = new int[0] }
            }));
        }

        static D Check(double volume)
        {
            var values = volume > 0 ? new[] { volume } : Array.Empty<double>();
            return Parse(Json(new { hit = volume > 0, intersection_mm3 = values, boolean_status = 0, boolean_mm3 = values }));
        }

        static D Reading(double distance = 0, double volume = 0, bool reverse = false)
        {
            var start = new[] { 1.0, 0, 0 };
            var end = new[] { 1.0 + distance, 0, 0 };
            return Parse(Json(new
            {
                a = reverse ? Right : Left, b = reverse ? Left : Right, distance_mm = distance,
                point_a_mm = reverse ? end : start, point_b_mm = reverse ? start : end,
                body_counts = new[] { 1, 1 }, checks = new[] { Check(volume) }
            }));
        }

        static D Pairs(D[] components, params D[] rows) => Parse(Json(new
        {
            file = AssemblyFile, config = Config, components, rows, coincidence = false, saved = false, rebuilt = true
        }));

        static D Region(double volume, double report) => Parse(Json(new
        {
            names = new[] { Right, Left }, possible = false, ignored = false, reported = report * 1e-9, body_mm3 = volume
        }));

        static D Clash(D[] components, params D[] hits) => Parse(Json(new
        {
            file = AssemblyFile, config = Config, components, rebuilt = true, saved = false, restored = true,
            count = hits.Length, hits, flags = new[] { false, false, true, false, true, false, false }
        }));

        static D Describe(string operation, D data) => new D { ["op"] = operation, ["data"] = data };

        static void Job(string id, params D[] reports)
        {
            string folder = Attempt(id);
            Directory.CreateDirectory(folder);
            var hashes = new D();
            void Record(string name, object data)
            {
                string file = Path.Combine(folder, name);
                Write(file, data);
                hashes.Add(name, FileHash(file));
            }
            var request = new List<D>();
            var results = new List<D>();
            foreach (var entry in reports)
            {
                D data = entry.Obj("data");
                string op = entry.S("op");
                string file = data.S("file");
                int step = request.Count + 1;
                string report = op + "-" + step + ".json";
                var input = new D { ["op"] = op, ["file"] = file, ["config"] = Config };
                var result = new D
                {
                    ["file"] = file, ["config"] = Config, ["rebuilt"] = true, ["saved"] = false, ["report"] = report
                };
                if (op == "pairs")
                {
                    input["pairs"] = data.Items("rows").Select(r => new { a = r.S("a"), b = r.S("b") }).ToArray();
                    result["pairs"] = data.Arr("rows").Length;
                }
                if (op == "clash") result["count"] = data.I("count");
                if (op == "part")
                {
                    input["trials"] = data.Items("runs").Select(r => r.Obj("trial")).ToArray();
                    result["trials"] = data.Arr("runs").Length;
                }
                Record(report, data);
                request.Add(input);
                results.Add(new D { ["step"] = step, ["op"] = op, ["file"] = file, ["result"] = result });
            }
            Record("request.json", new { schema = 1, units = "mm-deg", source = Source, id, steps = request });
            Record("steps.json", results);
            Record("input.json", Inventory(Source));
            Record("output.json", Inventory(Source));
            D session = Settings();
            Write(Path.Combine(folder, "session.json"), session);
            Write(StatePath(id), new
            {
                id, attempt = folder, number = 1, state = "succeeded", engine = "direct", session,
                changed = new string[0], runtime = new { sw = "fixture", core = "same", cli = "same" },
                record_hashes = hashes
            });
        }

        static void Alter(string id, string name, Action<D> edit, bool reseal = true)
        {
            string path = name == "state.json" ? StatePath(id) : Path.Combine(Attempt(id), name);
            D changed = Read(path);
            edit(changed);
            Write(path, changed);
            if (name == "state.json" || !reseal) return;
            var state = Read(StatePath(id));
            if (name == "session.json") state["session"] = changed;
            else state.Obj("record_hashes")[name] = FileHash(path);
            Write(StatePath(id), state);
        }

        static int Main()
        {
            try { return Run(); }
            catch (Exception error)
            {
                Console.Error.WriteLine("After {0} checks: {1}", Results.Count, error);
                return 1;
            }
        }

        static int Run()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Environment.SetEnvironmentVariable("SWJOB_HOME", Path.Combine(Root, "store"));
            Environment.SetEnvironmentVariable("SWLIB_LOCK_FILE", Path.Combine(Root, "fixture.lock"));
            Environment.SetEnvironmentVariable("SWJOB_OFFLINE_ONLY", "1");
            Directory.CreateDirectory(Source);
            foreach (var file in new[] { AssemblyFile, PartFile }) File.WriteAllText(Path.Combine(Source, file), file);
            MeasurementTests();
            ReportTests();
            PlanTests();
            SketchTests();
            CommandTests();
            Console.WriteLine(Json(new { passed = Results.Count, checks = Results }));
            return 0;
        }
    }
}
