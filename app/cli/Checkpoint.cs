using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    static string[] Changes(Plan p,SortedDictionary<string,string> current){
        var expected=new HashSet<string>(p.Files.Keys,CI);
        foreach(var write in p.Steps.Where(Plan.Writes))expected.Add(write.S("file"));
        Check(expected.SetEquals(current.Keys),"inventory_changed","工作文件列表发生意外变化");
        var changed=current.Where(k=>!p.Files.ContainsKey(k.Key)||k.Value!=p.Files[k.Key]).Select(k=>k.Key).ToArray();
        var allowed=new HashSet<string>(p.Steps.Where(Plan.Writes).Select(x=>x.S("file")),CI);
        Check(changed.All(allowed.Contains),"unplanned_write","非计划文件有改动 "+Json(changed.Where(k=>!allowed.Contains(k))));
        return changed;
    }
    static string ReportName(string op,int n){
        if(op=="empty")return null;
        Check(new[]{"dependencies","build_part","part","reassemble","assembly","assembly_create","inspect","trace","probe","turn","stock","pattern","clash","pairs","shape","export","props","drawing_sheet","fab_pack"}.Contains(op),"unknown_record",op);
        if(op=="assembly_create")return "assembly-create-"+n+".json";
        if(op=="drawing_sheet")return "drawing-sheet-"+n+".json";
        if(op=="fab_pack")return "fab-pack-"+n+".json";
        return (op=="dependencies"?"references":op)+"-"+n+".json";
    }
    static bool HasPostVerify(Plan p)=>Enumerable.Range(0,p.Steps.Length).Any(i=>Plan.PostVerifyReadOnly(p.Steps,i));
    static string[] WriteProofs(Plan p)=>p.Steps.Select((s,i)=>Plan.PostVerifyReadOnly(p.Steps,i)?null:ReportName(s.S("op"),i+1))
        .Where(n=>n!=null).Concat(new[]{HasPostVerify(p)?"steps-write.json":"steps.json"}).ToArray();
    static string[] Proofs(Plan p)=>p.Steps.Select((s,i)=>ReportName(s.S("op"),i+1))
        .Where(n=>n!=null).Concat(HasPostVerify(p)?new[]{"steps-write.json","steps.json"}:new[]{"steps.json"}).ToArray();
    static void SealReports(string dir,Plan p,D state){
        var sealedFiles=Proofs(p).Concat(new[]{"request.json","input.json","output.json"})
            .ToDictionary(k=>k,k=>FileHash(Path.Combine(dir,k)));
        if(state.B("saved")&&state.S("verification","")=="verified"){
            var checkpoint=Read(Path.Combine(dir,"saved.json")).Obj("proofs");
            foreach(string key in WriteProofs(p))Check(checkpoint.S(key)==sealedFiles[key],"checkpoint_record","复开前后证据不一致 "+key);
            var verification=Path.Combine(dir,"verify");
            sealedFiles["verify/steps.json"]=FileHash(Path.Combine(verification,"steps.json"));
            for(int i=0;i<p.Steps.Length;i++)if(Plan.Writes(p.Steps[i])){
                string name="checked-"+(i+1)+".json";
                sealedFiles["verify/"+name]=FileHash(Path.Combine(verification,name));
            }
        }
        state["record_hashes"]=sealedFiles;
    }
    static SortedDictionary<string,string> MakeCheckpoint(Plan p,string dir,D summary,D state){
        Check(summary.S("task")=="completed" && summary.I("doc_count",-1)==0&&summary.S("exit")!="still_running","incomplete_session","任务不完整，不能记为已存盘");
        if(HasPostVerify(p))File.Copy(Path.Combine(dir,"steps.json"),Path.Combine(dir,"steps-write.json"),true);
        var files=Inventory(Path.Combine(dir,"work"));
        string[] changed=Changes(p,files);
        Write(Path.Combine(dir,"saved.json"),new{hash=p.Hash,files,changed,proofs=WriteProofs(p).ToDictionary(k=>k,k=>FileHash(Path.Combine(dir,k)))});
        state["changed"]=changed;state["saved"]=true;
        return files;
    }
    static SortedDictionary<string,string> Checkpoint(Plan plan,string old){
        var saved=Read(Path.Combine(old,"saved.json"));
        Check(saved.S("hash")==plan.Hash,"checkpoint_plan","检查点对应另一份计划");
        var files=Inventory(Path.Combine(old,"work"));
        Check(Json(files)==Json(saved.Obj("files")),"checkpoint_changed","存档后副本摘要变化，不允许恢复");
        Changes(plan,files);
        foreach(var name in WriteProofs(plan))
            Check(FileHash(Path.Combine(old,name))==saved.Obj("proofs").S(name),"checkpoint_record","旧检查点记录已变化 "+name);
        return files;
    }
    static void CheckProcess(D status,string key){
        if(status.V(key) is D h && h.ContainsKey("sw_pid"))
            Check(!Host.Listed(h.I("sw_pid"),h.S("born_utc")),"prior_session_alive","上个 SW 实例仍在，请先检查");
    }
    static void Verify(Plan p,string dir,D state,Action<string,object> update,SortedDictionary<string,string> saved){
        string path=Path.Combine(dir,"verify");
        Directory.CreateDirectory(path);
        var request=new D(p.Data){{"_verify",true}};
        File.WriteAllText(Path.Combine(path,"request.json"),Json(request),Utf);
        state["verification"]="pending";
        Action<string,object> trace=(phase,value)=>{
            state["reopen_session"]=value;update("verify_"+phase,null);
        };
        var host=new Host(path,request,trace);
        JobError exitFailure=null;
        try{host.Execute();}
        catch(JobError ex)when(Host.IsSessionError(ex)&&host.Summary.S("task")=="completed"&&
            host.Summary.I("doc_count",-1)==0&&host.Summary.B("exit_signalled")){
            // Preserve completed geometry checks, but keep the job under review for session failures.
            exitFailure=ex;
        }
        finally{state["reopen_session"]=host.Summary;}
        var current=Inventory(Path.Combine(dir,"work"));
        Check(current.SequenceEqual(saved),"verification_write","独立复开改变了存档");
        // Merge any trailing post-verify read-only step results into parent steps.json
        var postSteps=Enumerable.Range(0,p.Steps.Length).Where(i=>Plan.PostVerifyReadOnly(p.Steps,i)).ToHashSet();
        if(postSteps.Count>0){
            var mainList=Values(Serializer().DeserializeObject(ReadText(Path.Combine(dir,"steps.json")))).Cast<D>().ToList();
            var verList=Values(Serializer().DeserializeObject(ReadText(Path.Combine(path,"steps.json")))).Cast<D>().ToList();
            foreach(var row in verList)if(postSteps.Contains(row.I("step")-1))mainList.Add(row);
            Write(Path.Combine(dir,"steps.json"),mainList.OrderBy(r=>r.I("step")).ToList());
        }
        state["verification"]="verified";state["reopen_steps"]=Path.Combine(path,"steps.json");
        if(exitFailure!=null)throw exitFailure;
    }
}
}
