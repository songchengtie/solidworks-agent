using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;

namespace SwJob.Tools
{
    internal static class Shortcuts
    {
        internal static readonly string[] Names = { "drawing", "assembly", "export", "props", "sheet", "fab-pack" };

        static int Help(string command)
        {
            const string quick = " quick ID FILE [--config NAME] [--out DIR] [--engine ENGINE] [--execute]";
            string name = "swjob.cmd " + command;
            var lines = new List<string>();
            if (command != "props") lines.Add(name + " plan|run SPEC.json");
            switch (command)
            {
                case "export":
                    lines.Add(name + quick + " [--formats mass,bom,step,stl,dxf,pdf] [--views iso,front] " +
                              "[--rebuild auto|full|none] [--no-strip-dxf-watermark]");
                    break;
                case "props":
                    lines.Add(name + " read|set ID FILE [KEY=VALUE ...] [--delete KEY] [--prop-config NAME] " +
                              "[--config NAME] [--engine ENGINE] [--execute]");
                    break;
                case "sheet":
                    lines.Add(name + quick + " [--template FILE.drwdot] [--formats slddrw,pdf,dwg,dxf] [--bom] [--no-auto-dims]");
                    break;
                case "fab-pack":
                    lines.Add(name + " quick ID FILE --out DIR [--config NAME] [--drawings] [--template FILE.drwdot] " +
                              "[--max-parts N] [--engine ENGINE] [--execute]");
                    break;
            }
            lines.Add("Plan only unless run or --execute is explicit. / 仅 run 或 --execute 启动工位。");
            Console.WriteLine(string.Join(Environment.NewLine, lines));
            return 0;
        }

        internal static int Run(string command, string[] args)
        {
            if (args.Length != 0 && (Options.IsHelp(args[0]) ||
                (args.Length == 2 && Options.IsHelp(args[1]) && args[0] == "quick")))
                return Help(command);
            if (command == "props" || (args.Length > 0 && args[0] == "quick"))
            {
                bool execute;
                D plan = Quick(command, args, out execute);
                string suffix = command == "fab-pack" ? "fab" : command;
                string folder = Path.Combine(Path.GetTempPath(), "swjob-" + suffix + "-plans");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, plan.S("id") + ".plan.json");
                Write(path, plan);
                return Commands.Submit(path, execute);
            }
            Check(args.Length == 2 && (args[0] == "plan" || args[0] == "run"),
                  "usage", "swjob.cmd " + command + " plan|run SPEC.json");
            string spec = Path.GetFullPath(args[1]);
            var manifest = Manifest(command, Read(spec));
            bool run = args[0] == "run";
            if (command == "assembly" && run && manifest.Items("steps")[0].B("scan"))
                throw new JobError("usage", "Use swjob.cmd assembly run for the subsequent scan");
            string file = Path.ChangeExtension(spec, ".plan.json");
            Check(!Same(file, spec), "unsafe_name", "Output would overwrite input");
            Write(file, manifest);
            if (command == "drawing" || command == "assembly")
            {
                Commands.Print(new { manifest = file, state = "planned", execute = run });
                if (!run) return 0;
            }
            return Commands.Submit(file, run);
        }

        static string Template => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                                 "SOLIDWORKS", "SOLIDWORKS 2024", "templates", "gb_a3.drwdot");

        internal static D Quick(string command, string[] args, out bool execute)
        {
            Check(args.Length > 0, "usage", "Missing action");
            var action = args[0];
            string values = "config engine";
            string flags = "execute";
            string note;
            switch (command)
            {
                case "props":
                    Check(action == "read" || action == "set", "usage", "props read|set ID FILE");
                    values += " prop-config delete";
                    note = "props " + action;
                    break;
                case "export":
                    values += " out formats views rebuild";
                    flags += " no-strip-dxf-watermark";
                    note = "quick export";
                    break;
                case "sheet":
                    values += " out template formats";
                    flags += " no-auto-dims bom";
                    note = "quick 2D drawing";
                    break;
                case "fab-pack":
                    values += " out template max-parts";
                    flags += " drawings";
                    note = "quick fab pack";
                    break;
                default: throw new JobError("usage", command + " does not support quick");
            }
            var op = new Options(args.Skip(1).ToArray(), values, flags, "delete");
            var rest = op.Arguments;
            Check(rest.Count == 2 || (action == "set" && rest.Count > 2), "usage", "Expected ID and FILE");
            string id = Plan.IdCheck(rest[0]);
            string file = Path.GetFullPath(rest[1]);
            Check(File.Exists(file), "missing_file", file);
            execute = op.Has("execute");
            var spec = new D
            {
                ["id"] = id, ["source"] = Path.GetDirectoryName(file), ["file"] = Path.GetFileName(file),
                ["config"] = op.Get("config"), ["engine"] = op.Get("engine"), ["out_dir"] = op.Get("out")
            };
            switch (command)
            {
                case "export":
                    var names = op.Csv("views");
                    spec["formats"] = op.Csv("formats", "mass");
                    spec["views"] = names.Select(v => new D
                    {
                        ["name"] = Path.GetFileNameWithoutExtension(file) + "_" + v, ["view"] = v
                    }).ToArray();
                    spec["rebuild"] = op.Get("rebuild");
                    if (op.Has("no-strip-dxf-watermark")) spec["strip_dxf_watermark"] = false;
                    break;
                case "props":
                    spec["prop_config"] = op.Get("prop-config");
                    string[] deletes = op.All("delete");
                    Check(action == "set" || deletes.Length == 0, "usage", "--delete requires props set");
                    var edits = rest.Skip(2).Select(ParseProperty).ToArray();
                    Check(action == "read" || edits.Length + deletes.Length > 0, "usage", "Expected KEY=VALUE or --delete KEY");
                    spec["set"] = edits;
                    spec["delete"] = deletes;
                    break;
                case "sheet":
                    spec["formats"] = op.Csv("formats", "slddrw,pdf");
                    spec["template"] = op.Get("template", Template);
                    if (op.Has("bom")) spec["bom"] = new D { ["enabled"] = true, ["auto_balloons"] = true };
                    if (op.Has("no-auto-dims")) spec["auto_dimensions"] = false;
                    break;
                case "fab-pack":
                    Check(!string.IsNullOrWhiteSpace(op.Get("out")), "usage", "Expected --out DIR");
                    spec["generate_drawings"] = op.Has("drawings");
                    if (op.Has("drawings")) spec["drawing_template"] = op.Get("template", Template);
                    if (op.Has("max-parts")) spec["max_parts"] = op.Number("max-parts", 0);
                    break;
            }
            return Standard(command, spec, note);
        }

        static D ParseProperty(string token)
        {
            int eq = token.IndexOf('=');
            Check(eq > 0 && token.Substring(0, eq).Trim().Length > 0, "usage", "Expected property KEY=VALUE");
            return new D { ["name"] = token.Substring(0, eq).Trim(), ["value"] = token.Substring(eq + 1), ["type"] = 30 };
        }

        internal static D Manifest(string command, D spec)
        {
            switch (command)
            {
                case "drawing": return BuildSpecs.Drawing(spec);
                case "assembly": return BuildSpecs.Assembly(spec);
                case "export": return Standard(command, spec, "native export");
                case "sheet": return Standard(command, spec, "native 2D drawing");
                case "fab-pack": return Standard(command, spec, "native fab pack");
                default: throw new JobError("usage", "Unknown specification type " + command);
            }
        }

        static void CopyArrays(D source, D target, params string[] keys)
        {
            foreach (var key in keys)
            {
                var items = source.Arr(key, true);
                if (items.Length != 0) target[key] = items;
            }
        }

        static D Standard(string command, D spec, string note)
        {
            string source = Path.GetFullPath(spec.S("source"));
            Check(Directory.Exists(source), "missing_file", source);
            var step = new D
            {
                ["op"] = command == "sheet" ? "drawing_sheet" : command.Replace('-', '_'),
                ["file"] = spec.S("file"), ["config"] = spec.S("config", "")
            };
            var manifest = new D
            {
                ["schema"] = 1, ["id"] = Plan.IdCheck(spec.S("id")), ["source"] = source,
                ["units"] = "mm-deg", ["steps"] = new[] { step }
            };
            if (spec.V("engine") != null && spec.S("engine", "") != "") manifest["engine"] = spec["engine"];
            object notes = spec.V("notes", note);
            if (notes is string text && text.Length != 0) manifest["notes"] = text;
            else if (notes is object[] list && list.Length > 0) manifest["notes"] = list;
            if (spec.S("out_dir", "") != "") step["out_dir"] = Path.GetFullPath(spec.S("out_dir"));

            if (command == "props")
            {
                step["prop_config"] = spec.S("prop_config", "");
                CopyArrays(spec, step, "set", "delete");
            }
            else if (command == "export")
            {
                CopyArrays(spec, step, "formats", "views", "parts");
                if (spec.S("rebuild", "") != "") step["rebuild"] = spec.S("rebuild");
                if (spec.V("strip_dxf_watermark") != null)
                    step["strip_dxf_watermark"] = spec.B("strip_dxf_watermark");
            }
            else
            {
                step["rebuild"] = spec.S("rebuild", "auto");
                step["font"] = spec.S("font", "仿宋");
                step["strip_dxf_watermark"] = spec.B("strip_dxf_watermark", true);
                if (command == "sheet")
                {
                    step["template"] = Path.GetFullPath(spec.S("template"));
                    step["sheet_scale"] = spec.V("sheet_scale", "auto");
                    step["first_angle"] = spec.B("first_angle", true);
                    step["formats"] = spec.ContainsKey("formats") ? spec.Arr("formats") : new[] { "slddrw", "pdf" };
                    if (spec.V("auto_dimensions") != null) step["auto_dimensions"] = spec.B("auto_dimensions");
                    if (spec.V("bom") != null) step["bom"] = spec.Obj("bom");
                    CopyArrays(spec, step, "views", "notes");
                    // Forward empty requests too so plan validation cannot fall back to model import.
                    if (spec.ContainsKey("dimensions")) step["dimensions"] = spec.Arr("dimensions");
                }
                else
                {
                    step["generate_drawings"] = spec.B("generate_drawings");
                    step["bom_csv"] = spec.B("bom_csv", true);
                    if (spec.S("drawing_template", "") != "")
                        step["drawing_template"] = Path.GetFullPath(spec.S("drawing_template"));
                    CopyArrays(spec, step, "include_patterns", "exclude_patterns");
                    if (spec.V("max_parts") != null) step["max_parts"] = spec.I("max_parts");
                }
            }
            return manifest;
        }
    }
}
