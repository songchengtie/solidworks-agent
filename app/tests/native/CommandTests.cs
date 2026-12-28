using System;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using SwJob.Tools;
using static SwJob.Util;

namespace SwJob.Tests
{
    internal static partial class NativeTests
    {
        static void CommandTests()
        {
            var path = Path.Combine(Source, PartFile);
            D Quick(string cmd, string action, params string[] tail)
            {
                var args = new[] { action, "example", path }.Concat(tail).ToArray();
                var plan = Shortcuts.Quick(cmd, args, out bool execute);
                if (execute) throw new InvalidOperationException("Unexpected execution");
                return plan.Items("steps").Single();
            }
            var info = Quick("export", "quick");
            Test("quick export defaults", info.S("op") == "export" &&
                info.Arr("formats").Single() as string == "mass" && !info.ContainsKey("views"));
            info = Quick("export", "quick", "--views", "front, iso", "--config", Config,
                         "--formats", "mass,step", "--rebuild", "full", "--no-strip-dxf-watermark");
            Test("separate views", info.Items("views").Select(v => v.S("view")).SequenceEqual(new[] { "front", "iso" }));
            Test("explicit format and config", info.S("config") == Config && info.S("rebuild") == "full" &&
                !info.B("strip_dxf_watermark") && info.Arr("formats").Length == 2);
            info = Quick("props", "set", "说明=值=2", "--delete", "old", "--delete", "old2", "--prop-config", Config);
            Test("preserve equals and UTF-8", info.Items("set")[0].S("value") == "值=2");
            Test("repeated property deletions", info.Arr("delete").Length == 2 && info.S("prop_config") == Config);
            Reject("empty edit", () => Quick("props", "set"));
            Reject("blank property name", () => Quick("props", "set", " =3"));
            Reject("read cannot delete", () => Quick("props", "read", "--delete", "old"));
            Reject("invalid property assignment", () => Quick("props", "set", "broken"));
            Reject("unrecognized flag", () => Quick("export", "quick", "--force"));
            Reject("duplicate option", () => Quick("export", "quick", "--config", Config, "--config", "Other"));
            Reject("missing option", () => Quick("export", "quick", "--views"));
            Reject("flag with value", () => Quick("export", "quick", "--execute=false"));
            Reject("fabrication destination required", () => Quick("fab-pack", "quick"));
            Reject("invalid part limit", () => Quick("fab-pack", "quick", "--out", Root, "--max-parts", "1.5"));
            Reject("invalid ID", () => Shortcuts.Quick("export", new[] { "quick", "../id", path }, out _));
            Shortcuts.Quick("export", new[] { "quick", "planned", path, "--execute" }, out bool requested);
            Test("explicit execution only", requested);
            info = Quick("sheet", "quick", "--template", Path.Combine(Root, "page.drwdot"), "--bom", "--no-auto-dims");
            Test("drawing flags", info.S("op") == "drawing_sheet" && info.B("first_angle") &&
                !info.B("auto_dimensions") && info.Obj("bom").B("enabled"));
            Test("sheet output defaults", Strings(info["formats"]).SequenceEqual(new[] { "slddrw", "pdf" }));

            string template = Path.Combine(Root, "part.prtdot");
            File.WriteAllText(template, "fixture");
            var spec = Parse(Json(new
            {
                id = "drawing", config = Config, material = "fixture", database = "fixture", template,
                parts = new object[]
                {
                    new { file = "parts/base.SLDPRT", features = new object[]
                    {
                        new { title = "Profile", polygons = new[] { new[] {0, 0}, new[] {3, 0}, new[] {3, 2} } },
                        new { title = "Blend", kind = "fillet" }
                    } },
                    new { file = "cap.SLDPRT", config = "Alt", features = new[] { new { title = "Cap" } } }
                }
            }));
            var batch = BuildSpecs.Drawing(spec).Items("steps");
            Test("shared defaults and override", batch[0].S("config") == Config && batch[1].S("config") == "Alt");
            Test("template digest", batch.All(x => x.S("template_sha256") == FileHash(template)));
            Test("sketch count ignores fillet", batch[0].Obj("expect").I("sketches") == 1);
            Test("normalize flat polygon", batch[0].Items("features")[0].Arr("polygons").Length == 1);
            D changed = Copy(spec);
            changed.Items("parts")[0]["expect"] = new D { ["sketches"] = 2 };
            Reject("wrong sketch expectation", () => BuildSpecs.Drawing(changed));
            changed = Copy(spec);
            changed.Items("parts")[0]["file"] = "../x.SLDPRT";
            Reject("part path escape", () => BuildSpecs.Drawing(changed));
            changed = Copy(spec);
            changed["template"] = path;
            Reject("wrong template extension", () => BuildSpecs.Drawing(changed));
            template = Path.Combine(Root, "assembly.asmdot");
            File.WriteAllText(template, "fixture");
            spec = Parse(Json(new
            {
                id = "assembly", file = AssemblyFile, config = Config, source = Source, template,
                parts = new[] { new { key = "a", file = PartFile }, new { key = "b", file = PartFile } }
            }));
            Reject("shortcut refuses coordinate-only assembly", () => BuildSpecs.Assembly(spec));
            D face(string key) => new D { ["key"] = key, ["normal"] = new[] { 0, 0, 1 }, ["witness"] = new[] { 0, 0, 0 } };
            spec["mates"] = new[] { new D { ["kind"] = "parallel", ["name"] = "align",
                                              ["a"] = face("a"), ["b"] = face("b") } };
            spec = Copy(spec);
            var assembly = Copy(BuildSpecs.Assembly(spec)).Items("steps").Single();
            Test("default poses", assembly.Items("parts").All(p => Records.Equal(p.Arr("pose"), Pose)));
            Test("expected component count", assembly.Obj("after").I("components") == 2 && assembly.Obj("after").I("mates") == 1);
            var fixedSpec = Copy(spec);
            foreach (var part in fixedSpec.Items("parts")) part["fixed"] = true;
            Reject("shortcut refuses all fixed with mate", () => BuildSpecs.Assembly(fixedSpec));
            spec.Items("parts")[1]["key"] = "A";
            Reject("case insensitive duplicate component", () => BuildSpecs.Assembly(spec));
            spec.Items("parts")[1]["key"] = "b";
            spec.Items("parts")[1]["pose"] = new object[] { 1, 0, 0 };
            Reject("incomplete pose", () => BuildSpecs.Assembly(spec));

            var one = new D
            {
                ["engine"] = "direct", ["input_sha256"] = "source", ["steps_sha256"] = "plan",
                ["results_sha256"] = "results", ["counts"] = new D { ["sketches"] = 2 },
                ["session"] = new D { ["task_ms"] = 100 }, ["elapsed_ms"] = 300, ["queue_ms"] = 20
            };
            var two = Copy(one);
            two["elapsed_ms"] = 400;
            D summary = Copy(JobEvidence.Summarize(new[] { one, two })).Obj("direct");
            Test("summary separates queue", summary.Obj("excluding_queue_ms").N("median") == 330);
            Test("summary reports worst run", summary.Obj("elapsed_ms").N("worst") == 400);
            two["results_sha256"] = "unmatched";
            Reject("different measurements cannot be timed together", () => JobEvidence.Summarize(new[] { one, two }));
            Test("independent of key order", Records.Fingerprint(new D { ["one"] = 1, ["two"] = 2 }) ==
                Records.Fingerprint(new D { ["two"] = 2, ["one"] = 1 }));
            Test("booleans distinct from counts", !Records.Equal(true, 1));
            Reject("nonfinite fingerprint", () => Records.Fingerprint(double.PositiveInfinity));
            Test("actual binary lists new commands", Invoke(0, "--help").Arr("commands").Contains("compare-pairs"));
            Test("invalid command returns usage", Invoke(2, "unknown").Obj("error").S("code") == "usage");
            string query = Path.Combine(Root, "paired query.json");
            string output = Path.Combine(Root, "new report.json");
            Write(query, new D(Selection("order")) { ["control"] = Selection("order", 2) });
            var response = Invoke(0, "compare-pairs", query, "--filter", "changed", "--out", output);
            Test("saved comparison digest", FileHash(output) == response.S("sha256") && response.I("rows") == 1);
            Invoke(2, "compare-pairs", query, "--out", output);
            Test("saved comparison immutable", FileHash(output) == response.S("sha256"));
            Invoke(2, "compare-pairs", query, "--out", Path.Combine(Home, "out.json"));
            Test("no writes in job store", !File.Exists(Path.Combine(Home, "out.json")));
            Test("unknown plan group", Invoke(2, "pair-plan", query, "--group", "maybe").Obj("error").S("code") == "usage");
        }
    }
}
