using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;

namespace SwJob.Tools
{
    // The companion only prepares plans and reads records. The existing worker
    // remains the single owner of validation, execution and the station lease.
    internal static class Commands
    {
        internal static readonly string Bin = AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly string Worker = Path.Combine(Bin, "swjob.exe");

        // ProcessStartInfo on the desktop framework does not expose ArgumentList.
        // Quote individual arguments, including trailing slashes before a quote.
        internal static string Quote(string text)
        {
            var output = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in text)
            {
                if (c == '\\') { ++slashes; continue; }
                output.Append('\\', c == '"' ? 2 * slashes + 1 : slashes);
                slashes = 0;
                output.Append(c);
            }
            return output.Append('\\', 2 * slashes).Append('"').ToString();
        }

        internal static ProcessStartInfo WorkerInfo(IEnumerable<string> args)
        {
            return new ProcessStartInfo(Worker, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }

        internal static int Submit(string file, bool execute)
        {
            var start = WorkerInfo(new[] { execute ? "run" : "plan", file, "--json" });
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            using (var proc = Process.Start(start))
            {
                var stdout = proc.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput());
                var stderr = proc.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError());
                proc.WaitForExit();
                System.Threading.Tasks.Task.WaitAll(stdout, stderr);
                return proc.ExitCode;
            }
        }

        internal static D Query(params string[] args)
        {
            Check(args.Length >= 2 && (args[0] == "query" || args[0] == "brief" || args[0] == "status"),
                  "usage", "Expected a read-only worker query");
            Plan.IdCheck(args[1]);
            var info = WorkerInfo(args.Concat(new[] { "--json" }));
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Utf;
            info.StandardErrorEncoding = Utf;
            using (var proc = Process.Start(info))
            {
                var errors = proc.StandardError.ReadToEndAsync();
                string raw = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                {
                    var failure = Parse(raw);
                    var error = failure.V("error") as D;
                    throw new JobError(error?.S("code", "query_failed") ?? "query_failed",
                                       error?.S("message", "") ?? errors.Result.Trim());
                }
                return Parse(raw);
            }
        }

        internal static int Print(object data)
        {
            Console.WriteLine(Json(data));
            return 0;
        }

        static int Main(string[] args)
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                if (args.Length == 0 || Options.IsHelp(args[0]))
                    return Print(new { commands = Shortcuts.Names.Concat(new[] { "show", "evidence", "compare-pairs", "pair-plan", "sketch-evidence" }).ToArray(), usage = "swjob.cmd COMMAND --help" });
                var tail = args.Skip(1).ToArray();
                string command = args[0].ToLowerInvariant();
                if (command == "show") return Show.Run(tail);
                if (command == "sketch-evidence") return SketchReview.Run(tail);
                if (command == "pair-plan") return PairPlan.Run(tail);
                if (command == "compare-pairs") return PairComparison.Run(tail);
                if (command == "evidence") return JobEvidence.Run(tail);
                if (command == "record")
                {
                    D request = Parse(Console.In.ReadToEnd());
                    switch (request.S("op"))
                    {
                        case "profiles":
                            return Print(SketchProfiles.Batch(request));
                        case "annulus":
                            return Print(DriverTrials.Annulus(request.V("trial") as D, request.Obj("record"),
                                                             request.Obj("sketch"), request.Items("dimensions")));
                        case "phase":
                            return Print(SessionEvidence.ReadPhase(request.S("folder"), request.S("engine"),
                                                                   request.V("failure") as string, request.B("detailed")));
                        case "audit":
                            return Print(new JobEvidence(request.S("job"), request.B("rehash"), false).Audit(request.B("compare")));
                        case "summary":
                            return Print(JobEvidence.Summarize(request.Items("rows")));
                        default: throw new JobError("usage", "Unknown record request");
                    }
                }
                if (command == "manifest" && tail.Length == 1)
                    return Print(Shortcuts.Manifest(tail[0], Parse(Console.In.ReadToEnd())));
                if (Shortcuts.Names.Contains(command))
                    return Shortcuts.Run(command, tail);
                throw new JobError("usage", "Unknown command: " + command);
            }
            catch (Exception e)
            {
                Console.WriteLine(Json(new { state = "rejected", error = Err(e) }));
                return 2;
            }
        }
    }

    internal sealed class Options
    {
        readonly Dictionary<string, List<string>> options = new Dictionary<string, List<string>>();
        internal readonly List<string> Arguments = new List<string>();

        internal static bool IsHelp(string value) => value == "-h" || value == "--help" || value == "help";

        internal Options(string[] args, string values, string flags, string repeatable = "")
        {
            var names = new HashSet<string>(values.Split(' '));
            var toggles = new HashSet<string>(flags.Split(' '));
            var many = new HashSet<string>(repeatable.Split(' '));
            bool positional = false;
            for (int i = 0; i < args.Length; ++i)
            {
                string token = args[i];
                if (!positional && token == "--") { positional = true; continue; }
                if (positional || !token.StartsWith("--", StringComparison.Ordinal))
                {
                    Check(positional || !token.StartsWith("-", StringComparison.Ordinal),
                          "usage", "Unknown option " + token);
                    Arguments.Add(token);
                    continue;
                }
                string[] split = token.Substring(2).Split(new[] { '=' }, 2);
                var key = split[0];
                Check(key.Length > 0 && (names.Contains(key) || toggles.Contains(key)),
                      "usage", "Unknown option " + token);
                if (!options.TryGetValue(key, out var items))
                    options[key] = items = new List<string>();
                Check(items.Count == 0 || many.Contains(key), "usage", "Duplicate option --" + key);
                if (toggles.Contains(key))
                {
                    Check(split.Length == 1, "usage", "Flag does not take a value: --" + key);
                    items.Add("true");
                }
                else if (split.Length == 2) items.Add(split[1]);
                else
                {
                    Check(i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal),
                          "usage", "Missing value for --" + key);
                    items.Add(args[++i]);
                }
            }
        }

        internal bool Has(string key) => options.ContainsKey(key);
        internal string Get(string key, string other = "") => Has(key) ? options[key][0] : other;
        internal string[] All(string key) => Has(key) ? options[key].ToArray() : Array.Empty<string>();
        internal string[] Csv(string key, string fallback = "") =>
            Get(key, fallback).Split(',').Select(x => x.Trim()).Where(x => x.Length != 0).ToArray();
        internal int Number(string key, int fallback)
        {
            if (!Has(key)) return fallback;
            Check(int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n),
                  "invalid_number", "--" + key);
            return n;
        }
    }
}
