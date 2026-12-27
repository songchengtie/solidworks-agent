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
        static D RingRecord()
        {
            var parent = new { id = 91, name = "Boss", kind = "Extrusion", suppressed = false };
            var sketch = new { id = 41, name = "Section", kind = "ProfileFeature", owner = parent, suppressed = false,
                fixedCount = 0, status = 3, fully_defined = true,
                relations = new[] { new { kind = "COINCIDENT", count = 1 }, new { kind = "DIAMETER", count = 2 } } };
            D Dimension(string name, double value, object owner) => Parse(Json(new
            {
                name, value, owner, driving = true, linked = false, read_only = false, unit = "mm"
            }));
            var record = Parse(Json(new
            {
                file = PartFile, config = Config, assembly = false, configurations = new[] { Config },
                sha256 = FileHash(Path.Combine(Source, PartFile)), config_rebuilt = true,
                requested = new string[0], issues = new string[0], references = new string[0],
                features = new object[] { parent, sketch }, sketches = new[] { sketch },
                dimensions = new[] { Dimension("bore", 6, sketch), Dimension("outside", 14, sketch), Dimension("depth", 2, parent) }
            }));
            record.Items("sketches")[0]["fixed"] = 0;
            return record;
        }

        static D RoundTrip()
        {
            D State(double bore, double depth) => Parse(Json(new
            {
                config = Config, bodies = 1, sketches = 1, dimensions = 3,
                sketch_data = new[] { new D { ["name"] = "Section", ["status"] = 3, ["fixed"] = 0 } },
                dims = new { bore = new[] { 2, bore }, outside = new[] { 2, 14 }, depth = new[] { 2, depth } },
                box = new[] { -7, -7, 0, 7, 7, depth },
                cylinders = new[] { new[] { 2, 0, 0, bore }, new double[] { 2, 0, 0, 14 } }
            }));
            D Change(bool bore) => Parse(Json(new
            {
                restored = true, trial = new { name = bore ? "bore" : "depth", from = bore ? 6 : 2,
                                               to = bore ? 7 : 3, unit = "mm" },
                changed = State(bore ? 7 : 6, bore ? 2 : 3),
                delta = new
                {
                    box_delta = new[] { 0, 0, 0, 0, 0, bore ? 0 : 1 },
                    volume_delta = bore ? -6.5 * Math.PI : 40 * Math.PI,
                    removed = bore ? new[] { new[] { 2, 0, 0, 6 } } : new int[0][],
                    added = bore ? new[] { new[] { 2, 0, 0, 7 } } : new int[0][],
                    unrelated_dimensions = 2
                }
            }));
            return Parse(Json(new
            {
                file = PartFile, source_sha256 = FileHash(Path.Combine(Source, PartFile)), commit = false,
                initial = State(6, 2), final = State(6, 2), runs = new[] { Change(true), Change(false) }
            }));
        }

        static void SketchTests()
        {
            D metadata = new D { ["rebuilt"] = true, ["context_issues"] = 0 };
            D Profile(D input, params D[] trials) => new SketchProfiles(input, metadata, trials).Profile(true);
            D Method(D input, params D[] trials) => Profile(input, trials).Items("methods")[0];
            var record = RingRecord();
            var trial = RoundTrip();
            D result = Method(record);
            Test("candidate does not imply proof", result.B("annulus_candidate") && result.V("proof") == null);
            Test("sketch ownership excludes extrusion dimension", result.I("drivers") == 2);
            Test("profile includes feature dimension", Profile(record).I("drivers") == 3);
            var proof = Method(record, trial).Obj("proof");
            Test("two independent edits", proof.N("bore_mm") == 6 && proof.N("outside_mm") == 14 &&
                proof.N("thickness_mm") == 2 && proof.Obj("drivers").S("bore") == "bore" &&
                proof.Obj("drivers").S("thickness") == "depth");
            Test("both observations visible", Profile(record, trial).Arr("trials").Length == 2);
            void RejectProof(string name, Action<D> edit)
            {
                var copy = Copy(trial);
                edit(copy);
                Test(name, Method(record, copy).V("proof") == null);
            }
            RejectProof("committed change excluded", x => x["commit"] = true);
            RejectProof("other configuration excluded", x => x.Obj("initial")["config"] = "Other");
            RejectProof("other content excluded", x => x["source_sha256"] = "different");
            RejectProof("no independent depth run", x => x["runs"] = x.Items("runs").Take(1).ToArray());
            RejectProof("unrestored change", x => x.Items("runs")[0]["restored"] = false);
            RejectProof("changed final extent", x => x.Obj("final").Arr("box")[5] = 3);
            RejectProof("final sketch not restored", x => x.Obj("final").Items("sketch_data")[0]["status"] = 2);
            RejectProof("empty changed sketch list", x => x.Items("runs")[0].Obj("changed")["sketch_data"] = new D[0]);
            RejectProof("unrelated drift", x => x.Items("runs")[0].Obj("changed").Obj("dims").Arr("outside")[1] = 13);
            RejectProof("unreported extent drift", x => x.Items("runs")[0].Obj("changed").Arr("box")[1] = -6);
            RejectProof("unexpected diameter direction", x => x.Items("runs")[0].Obj("delta")["volume_delta"] = 3);
            RejectProof("changed cylinder axis", x => ((object[])x.Items("runs")[0].Obj("delta").Arr("added")[0])[0] = 1);
            RejectProof("incomplete unrelated count", x => x.Items("runs")[0].Obj("delta")["unrelated_dimensions"] = 1);
            RejectProof("bore test substituted for thickness", x => x.Items("runs")[1].Obj("trial")["name"] = "bore");
            var changed = Copy(record);
            changed.Items("dimensions")[2]["linked"] = true;
            Test("linked thickness not a driver", Method(changed, trial).V("proof") == null);
            changed = Copy(record);
            changed.Items("dimensions")[0]["read_only"] = true;
            Test("read-only sketch dimension", Method(changed, trial).I("drivers") == 1);
            changed = Copy(record);
            changed.Items("sketches")[0]["fixed"] = 2;
            Test("fixed geometry requires review", Profile(changed, trial).Obj("concerns").I("fixed_or_unknown") == 1 &&
                Method(changed, trial).V("proof") == null);
            changed.Items("features")[1]["id"] = 42;
            Test("same name different internal ID", Profile(changed).Obj("concerns").B("sketch_inventory_mismatch"));
            changed = Copy(record);
            changed["sketches"] = new[] { record.Items("sketches")[0], record.Items("sketches")[0] };
            Test("duplicate absorbed sketch", Profile(changed).Obj("concerns").B("sketch_inventory_mismatch"));

            D TraceWith(D source)
            {
                D trace = Trace();
                trace["file"] = PartFile;
                trace["records"] = new[] { source };
                trace.Obj("totals")["sketches"] = 1;
                trace.Obj("totals")["selected"] = 1;
                return trace;
            }
            Job("driverTest", Describe("part", trial), Describe("trace", TraceWith(record)));
            result = Invoke(0, "sketch-evidence", "driverTest", "--file", PartFile, "--config", Config, "--filter", "tested");
            Test("sealed trial plus trace", result.I("tested_annuli") == 1 && result.I("matching") == 1 &&
                result.I("editable_sketch_dimensions") == 2 && result.I("sketches") == 1);
            Test("readback never grants release", result.S("sketch_gate") == "observed_3" &&
                result.S("cad_release") == "not_assessed");
            result = Invoke(0, "sketch-evidence", "driverTest", "--filter", "failures");
            Test("filters do not hide unfiltered counts", result.I("matching") == 0 && result.I("sketches") == 1);
            Test("wrong configuration", Invoke(2, "sketch-evidence", "driverTest", "--file", PartFile,
                "--config", "Other").Obj("error").S("code") == "bad_scope");
            var partial = Copy(record);
            partial["configurations"] = new[] { Config, "Other" };
            Job("partial", Describe("trace", TraceWith(partial)));
            result = Invoke(0, "sketch-evidence", "partial");
            Test("unread configuration prevents coverage", result.S("sketch_gate") == "unverified" &&
                result.Items("coverage_gaps")[0].Arr("unread").Single() as string == "Other");
            var under = Copy(record);
            under.Items("sketches")[0]["status"] = 2;
            under.Items("sketches")[0]["fixed"] = 1;
            Job("under", Describe("trace", TraceWith(under)));
            result = Invoke(0, "sketch-evidence", "under", "--filter", "attention");
            Test("failure and review can coexist", result.S("sketch_gate") == "blocked" &&
                result.I("sketch_failures") == 1 && result.I("sketch_review") == 1 && result.I("matching") == 1);
            Alter("driverTest", "part-1.json", d => d.Items("runs")[0]["restored"] = false);
            Reject("reject trial with failed restoration", () => new SealedJob("driverTest").Trial(1));
        }
    }
}
