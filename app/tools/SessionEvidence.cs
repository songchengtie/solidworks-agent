using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    internal static class SessionEvidence
    {
        internal static D ReadPhase(string directory, string engine, string failure = null, bool detailed = false)
        {
            string file = Path.Combine(directory, "session.json");
            string digest = FileHash(file);
            var session = Read(file);
            Require(session.S("exit") == "clean" && session.B("exit_signalled") &&
                    session.S("exit_code") == "0x00000000", "exit " + directory);
            Require(!File.Exists(Path.Combine(directory, "postmortem.json")), "late exit failure " + directory);
            int pid = session.I("sw_pid");
            Require(pid > 0 && !session.Arr("existing").Select(Convert.ToInt32).Contains(pid)
                    && session.S("task") == (failure == null ? "completed" : "failed")
                    && session.Arr("fault_events").Length == 0 && session.S("event_check") == "read"
                    && session.I("doc_count") == 0 && session.B("cwd_restored")
                    && Equal(session.Arr("options_before"), session.Arr("options_after")),
                    "session validation " + directory);
            var addin = session.Obj("addin");
            string action = addin.S("action");
            if (action == "session_unload")
                Require(Equal(addin["before"], addin["restored"]) && addin.I("code") == 0, "add-in restore");
            if (action == "skip_startup")
            {
                Require(addin.I("before") == 1 && addin.I("restored_at_start") == 1 && addin.I("restored") == 1
                        && addin.I("lease_exit") == 0, "startup flag not restored");
                if (engine == "inproc")
                {
                    var modules = Serializer().DeserializeObject(ReadText(Path.Combine(directory, "managed-modules.json")));
                    bool loaded = modules is D entries ? entries.ContainsKey("Ican工具箱") :
                                  Values(modules).Any(x => x as string == "Ican工具箱");
                    Require(!loaded, "add-in still present");
                }
            }
            D result = new D
            {
                ["pid"] = pid, ["revision"] = session["revision"], ["startup_ms"] = session["startup_ms"],
                ["task_ms"] = session.V("task_ms"), ["elapsed_ms"] = session["elapsed_ms"],
                ["exit_wait_ms"] = session["exit_wait_ms"], ["exit"] = session["exit_code"],
                ["signalled"] = session["exit_signalled"], ["documents"] = session["doc_count"],
                ["addin"] = action, ["options"] = session["options_after"], ["events"] = 0,
                ["flag_restored"] = addin.V("restored"), ["hold_ms"] = addin.V("held_ms")
            };
            if (engine == "inproc")
            {
                D worker = session.Obj("worker");
                if (failure != null)
                {
                    Require(worker.ContainsKey("ok") && !worker.B("ok") && worker.Obj("error").S("code") == failure
                            && worker.I("pid") == pid, "unexpected failure");
                    D entered = Events(directory).FirstOrDefault(e => e.S("stage") == "worker.enter");
                    Require(entered != null, "missing worker entry");
                    worker = entered.Obj("detail");
                }
                else Require(worker.B("ok"), "failed worker");
                Require(worker.I("pid") == pid && worker.I("thread") == worker.I("ui"), "wrong thread or PID");
                result["thread"] = worker["thread"];
                result["ui"] = worker["ui"];
            }
            else
            {
                Require(engine == "direct" && session.B("command_in_progress"),
                        "external baseline was not optimized");
            }
            if (detailed) AddDetails(directory, session, result, failure, digest);
            Require(digest == FileHash(file) && !File.Exists(Path.Combine(directory, "postmortem.json")),
                    "exit evidence changed");
            return result;
        }

        internal static void ValidateSettings(D session)
        {
            int[] ids = session.ContainsKey("option_ids")
                ? session.Arr("option_ids").Select(Convert.ToInt32).ToArray()
                : new[] { 10, 119, 372 };
            Require((ids.SequenceEqual(new[] { 10, 119, 372 }) || ids.SequenceEqual(Util.Options)) &&
                    session.Arr("options_before").Length == ids.Length &&
                    session.Arr("options_before").All(x => x is bool) &&
                    Equal(session["options_before"], session["options_after"]), "setting mismatch");
            var addin = session.Obj("addin");
            Require(!addin.B("pending_exit") && addin.V("before") is int original &&
                    addin.V("restored") is int restored && addin.V("after_exit") is int after &&
                    original == restored && original == after, "startup state not restored");
            Require(session.B("exit_requested") && session.B("frame_policy") && session.B("frame_restored") &&
                    session.V("frame_visible_begin") is bool begin && !begin &&
                    session.V("frame_visible_end") is bool end && !end, "frame or exit");
            Require(session.V("cleanup_error") == null && (session.V("preserved") == null || Equal(session["preserved"], false)), "incomplete cleanup");
        }

        static void AddDetails(string directory, D session, D result, string failure, string digest)
        {
            ValidateSettings(session);
            int active = 0, batches = 0, profiles = 0;
            foreach (D e in Events(directory))
            {
                Require(e.I("sw_pid") == session.I("sw_pid"), "foreign event");
                switch (e.S("stage"))
                {
                    case "updates.begin":
                        ++active;
                        break;
                    case "updates.end":
                        Require(active > 0 && !Unrestored(e.Obj("detail")), "restore flags");
                        --active;
                        ++batches;
                        break;
                    case "build_part.restored":
                        Require(!Unrestored(e.Obj("detail")), "sketch option restoration");
                        ++profiles;
                        break;
                }
            }
            Require(active == 0, "unclosed update scope");
            foreach (var key in new[] { "start", "end", "born_utc" }) result[key] = session[key];
            result["error"] = failure;
            result["frame_hidden_at_boundaries"] = true;
            result["prior_processes"] = session.Arr("existing").Length;
            result["restored_profiles"] = profiles;
            result["restored_batches"] = batches;
            result["session_sha256"] = digest;
        }

        static bool Unrestored(D detail)
        {
            object value = detail["failed"];
            if (value is bool failed) return failed;
            if (value is object[] items) return items.Length != 0;
            return detail.I("failed") != 0;
        }

        internal static D Model(string folder, D state, int stepCount)
        {
            string engine = state.S("engine");
            if (state.V("model_sessions") == null || state.Arr("model_sessions").Length == 0)
                return ReadPhase(folder, engine);
            Require(state.Arr("model_sessions").Length == stepCount, "segmented job count");
            D[] sessions = Enumerable.Range(1, stepCount)
                .Select(i => ReadPhase(Path.Combine(folder, "segment-" + i.ToString("000")), engine)).ToArray();
            int[] pids = sessions.Select(x => x.I("pid")).ToArray();
            Require(pids.Distinct().Count() == pids.Length, "segmented job PID reuse");
            return new D
            {
                ["pids"] = pids, ["sessions"] = sessions,
                ["task_ms"] = sessions.Sum(x => x.I("task_ms")),
                ["startup_ms"] = sessions.Sum(x => x.I("startup_ms")),
                ["elapsed_ms"] = sessions.Sum(x => x.I("elapsed_ms"))
            };
        }
    }
}
