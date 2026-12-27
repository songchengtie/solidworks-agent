using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;

namespace SwJob.Tools
{
    // Bind reads to a specific attempt. Never substitute the current working
    // directory, a registered link, or a second job with a similar filename.
    internal sealed class SealedJob
    {
        internal readonly string Id;
        internal readonly string Folder;
        internal readonly string Stamp;
        internal readonly D Input;
        internal readonly D Runtime;
        internal readonly D[] Steps;
        internal readonly D[] Results;
        readonly string stateFile;
        readonly string sessionHash;
        readonly D hashes;
        readonly HashSet<string> used = new HashSet<string>();

        internal SealedJob(string id)
        {
            Id = Plan.IdCheck(id);
            stateFile = Path.Combine(Home, "jobs", Id, "state.json");
            Stamp = FileHash(stateFile);
            D state = State(Id, out Folder);
            Require(state.S("state") == "succeeded" && state.Arr("changed").Length == 0 &&
                    !state.B("saved") && state.V("reopen_session") == null &&
                    state.V("model_sessions") == null, "Expected a completed read-only attempt " + id);
            Runtime = state.Obj("runtime");
            hashes = state.Obj("record_hashes");
            sessionHash = FileHash(Path.Combine(Folder, "session.json"));
            var session = Read(Path.Combine(Folder, "session.json"));
            Require(Equal(session, state.Obj("session")), "Session differs from final state " + id);
            SessionEvidence.ValidateSettings(session);
            var phase = SessionEvidence.ReadPhase(Folder, state.S("engine"));
            Require(phase.I("pid") == state.Obj("session").I("sw_pid") &&
                    state.Obj("session").S("exit") == "clean" && state.Obj("session").B("exit_signalled"),
                    "Unconfirmed session " + id);
            Input = Document("input.json");
            Require(Input.Count > 0 && Equal(Input, Document("output.json")), "Input and output differ " + id);
            D request = Document("request.json");
            Require(request.S("id") == Id && request.S("units") == "mm-deg" && request.I("schema") == 1,
                    "Wrong request or units " + id);
            Steps = request.Items("steps");
            Results = Rows(VerifiedPath("steps.json"));
            Require(Steps.Length == Results.Length && Steps.Length > 0, "Missing or extra steps " + id);
            for (int i = 0; i < Steps.Length; ++i)
            {
                Require(Results[i].I("step") == i + 1 && Steps[i].S("op") == Results[i].S("op") &&
                        Equal(Steps[i].V("file"), Results[i].V("file")), "Mismatched step " + id);
            }
        }

        internal void CheckAgainst(SealedJob snapshot)
        {
            Require(Equal(Input, snapshot.Input), "Input hashes differ " + Id);
            foreach (string key in new[] { "sw", "core", "cli" })
                Require(Runtime.S(key) == snapshot.Runtime.S(key), "Different " + key + " runtime " + Id);
        }

        string VerifiedPath(string name)
        {
            string file = Path.Combine(Folder, Base(name));
            Require(hashes.ContainsKey(name) && FileHash(file) == hashes.S(name), "Missing or changed proof " + Id + "/" + name);
            used.Add(name);
            return file;
        }

        D Document(string name) => Read(VerifiedPath(name));

        internal D Trial(int number)
        {
            Require(number > 0 && number <= Steps.Length && Steps[number - 1].S("op") == "part",
                    "No trial step " + number + " in " + Id);
            string name = "part-" + number + ".json";
            var trial = Document(name);
            var planned = Steps[number - 1];
            var result = Results[number - 1].Obj("result");
            string file = planned.S("file");
            Require(result.S("report") == name && result.V("saved") is false &&
                    trial.V("commit") is false && trial.S("file") == file && result.S("file") == file &&
                    trial.S("source_sha256") == Input.S(file), "Invalid trial source " + Id);
            var changes = planned.Items("trials", true);
            var actual = trial.Items("runs");
            Require(changes.Length == actual.Length && actual.Length == result.I("trials") &&
                    actual.Select((run, i) => run.B("restored") && Equal(changes[i], run.Obj("trial"))).All(x => x),
                    "Trial requests or restoration differ " + Id);
            return trial;
        }

        internal D Report(string operation, int number)
        {
            Require(number > 0 && number <= Steps.Length && Steps[number - 1].S("op") == operation,
                    "No " + operation + " step " + number + " in " + Id);
            string file = operation + "-" + number + ".json";
            var row = Document(file);
            var request = Steps[number - 1];
            var result = Results[number - 1].Obj("result");
            Require(result.S("report") == file && result.B("rebuilt") && result.S("file") == row.S("file") &&
                    result.S("config", "") == row.S("config", ""), "Different report " + Id);
            Require(row.S("file") == request.S("file") && (row.S("config", "") == request.S("config", "") ||
                    (operation == "trace" && request.S("config", "") == "")) &&
                    row.B("rebuilt") && !row.B("saved") && !result.B("saved"),
                    "Unrebuilt or mismatched result " + Id + "/" + file);
            return row;
        }

        internal void CheckEnd()
        {
            foreach (string name in used)
                Require(FileHash(Path.Combine(Folder, name)) == hashes.S(name), "Record changed during query " + name);
            Require(FileHash(Path.Combine(Folder, "session.json")) == sessionHash, "Session changed " + Id);
            Require(!File.Exists(Path.Combine(Folder, "postmortem.json")) && FileHash(stateFile) == Stamp,
                    "Attempt changed during query " + Id);
        }

        internal D Source()
        {
            return new D
            {
                ["job"] = Id, ["state_sha256"] = Stamp, ["session_sha256"] = sessionHash,
                ["records"] = used.OrderBy(name => name, StringComparer.Ordinal)
                                  .ToDictionary(name => name, name => (object)hashes.S(name))
            };
        }
    }
}
