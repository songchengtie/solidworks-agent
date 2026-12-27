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
        static void PlanTests()
        {
            var small = Selection("order");
            D InventoryOf(string group, D spec, int offset = 0, int limit = 10)
                => new PairPlan(spec, group, offset, limit, false).Summarize();
            var report = InventoryOf("all", small);
            Test("all combinations", report.I("combinations") == 3 && report.I("bounded_pairs") == 3);
            Test("unmeasured far pairs", report.Obj("groups").I("far") == 2 && report.Obj("groups").I("measured") == 1);
            Test("only candidate measured", report.Obj("candidate_coverage").I("classified") == 1);
            var fresh = new D { ["snapshot"] = "snapshot" };
            report = InventoryOf("near", fresh);
            Test("trace without attached jobs", report.I("matching") == 1 && report.I("eligible_on_page") == 1);
            Test("without scan distinct from empty scan", report.V("scan_without_local") == null);
            Reject("scan filter without scan", () => InventoryOf("scan-only", fresh));
            var scanSpec = new D(fresh) { ["scan"] = new D { ["job"] = "disputed" } };
            report = InventoryOf("scan-review", scanSpec);
            Test("unmeasured disputed scan", report.I("scan_without_local") == 0 &&
                report.I("scan_review_without_local") == 1 && report.Items("rows")[0].B("unverified_scan_only"));
            Test("dispute excluded from confirmed hits", InventoryOf("scan-only", scanSpec).I("matching") == 0);
            scanSpec.Obj("scan")["job"] = "twoHits";
            Test("multiple regions form one scan-only pair", InventoryOf("scan-only", scanSpec).I("matching") == 1);
            scanSpec["pairs"] = small["pairs"];
            Test("scan and local excluded from scan-only", InventoryOf("scan-only", scanSpec).I("matching") == 0);

            D uncertain = Component("uncertain", .1);
            uncertain.Obj("space")["max_delta_mm"] = .01;
            var blocked = new[] { Component("max", 0, 16), Component("ok", 1, 16), Component("over", 1, 17), uncertain };
            Job("bounded", Describe("trace", Trace(blocked)));
            var spec = new D { ["snapshot"] = "bounded" };
            report = InventoryOf("blocked", spec);
            Test("body limit and incomplete geometry", report.I("matching") == 5 &&
                report.Obj("blocked_reasons").I("unverified_geometry") == 3 &&
                report.Obj("blocked_reasons").I("body_pair_limit") == 2);
            Test("fallback candidate never scheduled", report.I("eligible_on_page") == 0 &&
                report.Items("rows").Count(x => x.B("candidate_only")) == 3);
            Test("exactly 256 body combinations accepted", InventoryOf("near", spec).I("matching") == 1);
            var blockedPlan = new PairPlan(spec, "blocked", 0, 10, false);
            var refuse = blockedPlan.Summarize();
            Reject("no blocked manifest", () =>
                blockedPlan.Prepare(refuse, "refuse", Source, "direct", Path.Combine(Root, "refuse.json"), false));
            Job("similar", Describe("trace", Trace(Component("same", 0), Component("SAME", 0))));
            Test("ambiguous names not runnable", InventoryOf("blocked", new D { ["snapshot"] = "similar" })
                .Obj("blocked_reasons").I("ambiguous_name") == 1);
            Job("nested", Describe("trace", Trace(Component(Left, 0), Component(Right, 1),
                new D(Component("sub-1", 0)) { ["file"] = "sub.SLDASM" })));
            Test("exclude assembly instances", InventoryOf("near", new D { ["snapshot"] = "nested" }).I("combinations") == 1);

            Job("dense", Describe("trace", Trace(Enumerable.Range(0, 21).Select(i => Component("p" + i, 0)).ToArray())));
            spec = new D { ["snapshot"] = "dense" };
            var page = new PairPlan(spec, "near", 1, 192, false);
            report = page.Summarize();
            Test("limit applied after counting", report.I("next_offset") == 193 && report.I("matching") == 210 &&
                report.I("eligible_on_page") == 192);
            var tail = InventoryOf("near", spec, 193, 192);
            Test("last page", tail.I("eligible_on_page") == 17 && tail.V("next_offset") == null);
            Test("pages disjoint", report.Items("rows").Concat(tail.Items("rows")).Select(q =>
                PairScene.Key(q.S("a"), q.S("b"))).Distinct().Count() == 209);
            var file = Path.Combine(Root, "batch plan.json");
            page.Prepare(report, "batch", Source, "direct", file, false);
            var steps = Read(file).Items("steps");
            Test("split to worker limit", steps.Length == 4 && steps.All(s => s.Arr("pairs").Length == 48));
            Test("rehash when preparing", report.B("source_checked_now") && !report.B("executed") &&
                report.Obj("manifest").S("sha256") == FileHash(file));
            Test("no job created", !File.Exists(StatePath("batch")));
            Reject("order trial limited to one step", () =>
                page.Prepare(report, "ordertrial", Source, "direct", Path.Combine(Root, "aba.json"), true));
            var only = new PairPlan(small, "measured", 0, 1, true);
            report = only.Summarize();
            var aba = Path.Combine(Root, "reversal.json");
            only.Prepare(report, "reversal", Source, "direct", aba, true);
            var requests = Read(aba).Items("steps").Select(s => s.Items("pairs").Single()).ToArray();
            Test("explicit reverse followed by A-B-A", requests.Select(r => r.S("a")).SequenceEqual(new[] { Right, Left, Right }) &&
                requests.Select(r => r.S("b")).SequenceEqual(new[] { Left, Right, Left }));
            Reject("destination inside source", () =>
                only.Prepare(report, "nestedplan", Source, "direct", Path.Combine(Source, "new.json"), false));
            Reject("destination inside job store", () =>
                only.Prepare(report, "storedplan", Source, "direct", Path.Combine(Home, "new.json"), false));
            Reject("job name reuse", () =>
                only.Prepare(report, "snapshot", Source, "direct", Path.Combine(Root, "duplicate.json"), false));
            var changed = Path.Combine(Source, "extra.SLDPRT");
            File.WriteAllText(changed, "different input");
            Reject("changed source", () =>
                only.Prepare(report, "changedplan", Source, "direct", Path.Combine(Root, "changed.json"), false));
            File.Delete(changed);
            Test("failure leaves no plan", !File.Exists(Path.Combine(Root, "changed.json")));
            var path = Path.Combine(Root, "selection.json");
            Write(path, small);
            var prior = FileHash(aba);
            Invoke(2, "pair-plan", path, "--id", "unique", "--engine", "direct", "--source", Source,
                   "--group", "measured", "--out", aba);
            Test("existing plan preserved", FileHash(aba) == prior);
            Test("no temporary plan left", !Directory.EnumerateFiles(Root, "*.tmp").Any());
            Test("complete ID and source options required",
                Invoke(2, "pair-plan", path, "--source", Source).Obj("error").S("code") == "usage");
        }
    }
}
