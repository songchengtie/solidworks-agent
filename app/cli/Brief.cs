using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    static string ExitLabel(D state,string key){
        var proc=state.V(key) as D;
        if(proc==null)return "not_started";
        if(proc.ContainsKey("cleanup_error"))return "cleanup_failed";
        if(proc.V("fault_events") is object[] events&&events.Length>0)return "windows_fault";
        if(proc.S("exit","unknown")=="clean"&&!proc.B("exit_signalled"))return "unconfirmed";
        return proc.S("exit","unknown");
    }
    static object Brief(D s){
        string dir=s.S("attempt");
        bool saved=s.B("saved");
        string materialized=Path.Combine(dir,"steps.json");
        var rows=File.Exists(materialized)?Serializer().Deserialize<D[]>(ReadText(materialized)):new D[0];
        var totals=new Dictionary<string,int>();
        void Count(string name,int n){totals[name]=(totals.TryGetValue(name,out int x)?x:0)+n;}
        foreach(var row in rows){
            var r=row.Obj("result");
            switch(row.S("op")){
                case "assembly":
                    Count("assemblies",1);
                    if(r.ContainsKey("reused"))Count("reused",r.I("reused"));
                    foreach(string key in new[]{"moved","stationary","removed","inserted","added_mates","lost_mates"})Count(key,r.I(key));
                    break;
                case "reassemble":
                    var v=r.Obj("stats");
                    Count("assemblies",1);Count("reassembled",v.I("rebuilt_components"));Count("rebuilt_mates",v.I("new_links"));break;
                case "part":case "build_part":
                    Count("parts",1);Count("sketches",r.I("sketches"));Count("trials",r.I("trials"));Count("dimensions",r.I("dimensions"));break;
                case "stock":Count("stock",r.I("stock"));break;
                case "pattern":Count("patterns",2);Count("fits",r.I("fits"));break;
                case "probe":
                    Count("probe_cases",r.I("cases"));Count("fits",r.I("fits"));
                    if(r.B("restored"))Count("restored_probes",r.I("cases"));
                    foreach(string key in new[]{"cases_with_errors_or_warnings","offset_observations","radial_overlaps","unknown_observations"})
                        if(r.ContainsKey(key))Count(key,r.I(key));
                    break;
                case "turn":Count("turns",r.I("cases"));Count("missed_turns",r.I("missed"));
                    Count("recovered_turns",r.I("recovered",0));Count("warnings",r.I("baseline_warnings",0));break;
                case "trace":
                    if(r.B("diagnostic"))Count("diagnostic_steps",1);
                    if(!r.B("rebuilt"))Count("failed_rebuilds",1);
                    goto case "inspect";
                case "inspect":
                    foreach(var pair in r.Obj("totals"))Count(pair.Key,r.Obj("totals").I(pair.Key));
                    break;
                case "dependencies":Count("reference_scans",r.I("assemblies"));break;
                case "empty":Count("empty",1);break;
            }
        }
        var err=s.V("error") as D;
        bool findings=new[]{"undefined","fixed_relations","feature_errors","mate_errors","warnings","issues","failed_rebuilds","missed_turns","axial_gaps","recovered_turns",
            "cases_with_errors_or_warnings","offset_observations","radial_overlaps","unknown_observations"}
            .Any(k=>totals.TryGetValue(k,out var value)&&value>0);
        bool recovered=s.S("resume_mode","")=="verify_saved_copy";
        var hint=s.S("state")=="succeeded"?(recovered?"旧存档已单独复开，本次没有再次建模，前次异常记录保留":
            findings?"采集完成，存在异常或待核项目。查看 totals 和 query 证据，不得直接放行":
            "读取 work 内的副本及 steps 明细，机械安装另核"):
            !Terminal(s)?"查看 progress 和 live，等待安全边界":
            err?.S("code","")=="pending_process"?"先核实上一次自建进程是否结束":
            File.Exists(Path.Combine(dir,"saved.json"))?"保留工作副本，resume 校验摘要后仅复开":
            "未发布，检查错误。resume 会从未改的输入另建副本";
        var feedback=Util.FeedbackHint(s.S("id"),s.S("state"),err);
        return new{id=s.S("id"),state=s.S("state"),engine=s.S("engine"),attempt=s.I("number"),
            elapsed_ms=s.V("elapsed_live_ms",s.V("elapsed_ms")),queue_ms=s.V("queue_ms",s.V("queue_live_ms")),
            ahead=s.V("ahead"),completed_steps=rows.Length,totals,saved,verification=s.S("verification","not_required"),
            model_exit=s.ContainsKey("postmortem")?"abnormal":s.S("resume_mode","")=="verify_saved_copy"?
                s.V("prior_exit","see_prior_attempt"):ExitLabel(s,"session"),
            reopen_exit=ExitLabel(s,"reopen_session"),resume_mode=s.V("resume_mode"),prior=s.V("prior_attempt"),
            mechanical_audit=s.S("mechanical_audit","not_run"),cad_release="not_assessed",
            changed_count=Values(s.V("changed")).Length,changed_preview=Values(s.V("changed")).Take(5).ToArray(),work=s.V("work"),records=dir,error=err,
            progress=Terminal(s)?s.V("last_operation"):s.V("progress"),age_ms=s.V("progress_age_ms"),
            live=s.V("live"),cancel_requested=s.B("cancel_requested"),next=hint,feedback};
    }
}
}
