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
        static D Selection(string id, int step = 1, string snapshot = "snapshot")
            => Parse(Json(new { snapshot, pairs = new[] { new { job = id, step } } }));

        static D Compare(D spec, string filter = "all", int offset = 0, int limit = 10)
            => new PairComparison().Analyze(spec, offset, limit, filter);

        static void ReportTests()
        {
            var components = new[] { Component(Left, 0), Component(Right, 1), Component("third", 10) };
            Job("snapshot", Describe("trace", Trace(components)));
            var one = Describe("pairs", Pairs(components, Reading(0, 1)));
            var two = Describe("pairs", Pairs(components, Reading(0, 2, true)));
            Job("order", one, two, one);
            var selection = Selection("order");
            selection["control"] = Selection("order", 2);
            D result = Compare(selection, "changed");
            Test("one pair changed", result.I("matching") == 1 && result.Obj("totals").I("different_readings") == 1);
            Test("signed volume difference", result.Items("rows")[0].Obj("comparison").N("delta_overlap_mm3") == 1);
            Test("missing combinations visible", result.I("unmeasured_part_pairs") == 2);
            Test("trace and pair provenance", result.Items("sources").Length == 2 &&
                result.Items("sources").Single(x => x.S("job") == "order").Obj("records").ContainsKey("pairs-2.json"));
            Test("no mechanical claim", result.S("cad_release") == "not_assessed" && !result.B("source_checked_now"));
            var page = Compare(selection, "attention", 1);
            Test("pagination never shrinks totals", page.I("matching") == 1 && page.Arr("rows").Length == 0 &&
                page.Obj("totals").I("different_readings") == 1);
            selection["control"] = Selection("order", 3);
            result = Compare(selection, "changed");
            Test("order trial same direction", result.I("matching") == 0 && result.Obj("totals").I("same_readings") == 1);
            selection.Remove("control");
            Reject("comparison filter without control", () => Compare(selection, "moved"));
            Reject("negative offset", () => Compare(selection, "all", -1));
            Reject("wrong step", () => Compare(Selection("order", 4)));
            Reject("duplicate pair across steps", () =>
                Compare(Parse(Json(new { snapshot = "snapshot", pairs = new[] { new { job = "order" } } }))));
            D next = Reading();
            next["b"] = "third";
            Job("other", Describe("pairs", Pairs(components, next)));
            selection["control"] = Selection("other");
            Reject("different sets", () => Compare(selection));
            selection.Remove("control");
            var shifted = new[] { Component(Left, .001), Component(Right, 1), Component("third", 10) };
            Job("shifted", Describe("pairs", Pairs(shifted, Reading())));
            Reject("different transform", () => Compare(Selection("shifted")));
            var missing = new[] { Component(Left, 0), Component(Right, 1) };
            Job("absent", Describe("pairs", Pairs(missing, Reading())));
            Reject("missing unrelated component", () => Compare(Selection("absent")));
            Job("badOrder", one);
            Alter("badOrder", "pairs-1.json", d => {
                D item = d.Items("rows")[0];
                item["a"] = Right;
                item["b"] = Left;
            });
            Reject("unrequested order", () => Compare(Selection("badOrder")));
            Job("tampered", one);
            Alter("tampered", "pairs-1.json", d => d["extra"] = true, false);
            Reject("unsealed edit", () => Compare(Selection("tampered")));
            Job("differentConfig", one);
            Alter("differentConfig", "request.json", d => d.Items("steps")[0]["config"] = "Alternate");
            Reject("requested configuration mismatch", () => Compare(Selection("differentConfig")));
            Job("coincidence", one);
            Alter("coincidence", "pairs-1.json", d => d["coincidence"] = true);
            Reject("changed coincidence setting", () => Compare(Selection("coincidence")));
            Job("postmortem", one);
            var before = new SealedJob("postmortem");
            Write(Path.Combine(before.Folder, "postmortem.json"), new { late = true });
            Reject("failure during review", before.CheckEnd);
            Reject("late failure already known", () => new SealedJob("postmortem"));
            Job("unfinished", one);
            Alter("unfinished", "state.json", d => d["state"] = "needs_review");
            Reject("unfinished job", () => Compare(Selection("unfinished")));
            Job("edited", one);
            Alter("edited", "output.json", d => d[PartFile] = "other");
            Reject("work set changed", () => Compare(Selection("edited")));
            Job("mismatch", one);
            foreach (string file in new[] { "input.json", "output.json" })
                Alter("mismatch", file, d => d[PartFile] = "other");
            Reject("different assembly inputs", () => Compare(Selection("mismatch")));
            Job("differentBuild", one);
            Alter("differentBuild", "state.json", d => d.Obj("runtime")["core"] = "newer");
            Reject("different runtime", () => Compare(Selection("differentBuild")));
            Job("changed", one);
            var attempt = new SealedJob("changed");
            Alter("changed", "session.json", d => d["task_ms"] = 541);
            Reject("changed session", attempt.CheckEnd);

            void BadSession(string id, Action<D> alter)
            {
                Job(id, one);
                Alter(id, "session.json", alter);
                Reject("session " + id, () => new SealedJob(id));
            }
            BadSession("noSignal", d => d["exit_signalled"] = false);
            BadSession("badExit", d => d["exit_code"] = "0x00000001");
            BadSession("leftOpen", d => d["doc_count"] = 1);
            BadSession("frameVisible", d => d["frame_visible_end"] = true);
            BadSession("otherProcess", d => d["sw_pid"] = 789);
            BadSession("startupChanged", d => d.Obj("addin")["after_exit"] = 1);
            BadSession("pendingRestore", d => d.Obj("addin")["pending_exit"] = true);
            BadSession("optionsMismatch", d => d.Arr("options_after")[2] = true);
            BadSession("unreadEvents", d => d["event_check"] = "unknown");
            BadSession("crashEvent", d => d["fault_events"] = new[] { "unexpected" });

            D Scan(string id, params D[] hits)
            {
                Job(id, Describe("clash", Clash(components, hits)));
                selection["scan"] = new D { ["job"] = id };
                return Compare(selection).Items("rows")[0];
            }
            result = Scan("twoHits", Region(.4, .4), Region(.6, .6));
            Test("sum regions by unordered pair", result.S("coverage") == "classified" &&
                result.Obj("whole_scan").N("overlap_mm3") == 1 && result.Obj("whole_scan").Arr("regions").Length == 2);
            result = Scan("noHit");
            Test("positive not in scan", result.S("coverage") == "review" &&
                result.Obj("whole_scan").Arr("reasons").Contains("local_only_positive"));
            result = Scan("disputed", Region(1, .95));
            Test("reported and body volume differ", result.Obj("whole_scan").S("status") == "positive_but_conflicting_volume" &&
                result.Obj("whole_scan").V("overlap_mm3") == null);
            result = Scan("mixed", Region(1, 1), Region(.2, .3));
            Test("good hit cannot hide bad one", result.Obj("whole_scan").Arr("reasons").Contains("other_unverified_hit_same_pair"));
            result = Scan("different", Region(2, 2));
            Test("regional sum differs", result.S("coverage") == "review" &&
                result.Obj("local").N("overlap_mm3") == 1);
            var possible = Region(1, 1);
            possible["possible"] = true;
            result = Scan("possible", possible);
            Test("possible collision", result.Obj("whole_scan").Arr("reasons").Contains("possible_or_ignored"));
            var badHit = Reading();
            badHit.Items("checks")[0]["hit"] = true;
            Job("emptyHit", Describe("pairs", Pairs(components, badHit)));
            selection = Selection("emptyHit");
            result = Scan("alsoPositive", Region(1, 1));
            Test("unknown not promoted by scan", result.S("coverage") == "unknown" &&
                result.Obj("whole_scan").S("status") == "overlap");
            Job("separated", Describe("pairs", Pairs(components, Reading(.5))));
            selection = Selection("separated");
            result = Scan("contradiction", Region(1, 1));
            Test("local separation disputed", result.S("coverage") == "review" &&
                result.Obj("whole_scan").Arr("reasons").Contains("local_result_disagrees"));
            Alter("contradiction", "clash-1.json", d => d.Arr("flags")[2] = false);
            Reject("changed scan options", () => Compare(selection));
        }
    }
}
