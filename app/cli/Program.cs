using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
sealed class FileLease:IDisposable {
    readonly FileStream file;
    FileLease(FileStream f){file=f;}
    public static FileLease Try(string path,bool create=true){
        var f=new FileStream(path,create?FileMode.OpenOrCreate:FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);
        try{f.Lock(0,1);return new FileLease(f);}
        catch(IOException e){f.Dispose();if((e.HResult&65535)==33)return null;throw;}
    }
    public void Dispose(){file.Dispose();}
}
static partial class Program {
    static readonly int MyPid=Process.GetCurrentProcess().Id;
    static string Job(string id)=>Path.Combine(Home,"jobs",Plan.IdCheck(id));
    static object Doctor(){
        string exe=SwExe();
        string lk=LegacyLock;
        string lkStatus="absent";
        if(File.Exists(lk))using(var l=FileLease.Try(lk,false))lkStatus=l==null?"busy":"free";
        var interop=new[]{"sldworks","swconst","swpublished"}.Select(k=>{
            var path=Path.Combine(Path.GetDirectoryName(exe),"api","redist","SolidWorks.Interop."+k+".dll");
            return new{file=Path.GetFileName(path),version=FileVersionInfo.GetVersionInfo(path).FileVersion};
        }).ToArray();
        return new{version=Util.Version,engine_default=Plan.DefaultEngine,inproc_ready=Plan.AdapterReady,skip_known_ican=Plan.SkipKnownIcan,sw=exe,sw_version=FileVersionInfo.GetVersionInfo(exe).FileVersion,interop,pids=Host.Pids(),legacy_lock=lk,lock_state=lkStatus,
            home=Home,free_bytes=new DriveInfo(Path.GetPathRoot(Home)).AvailableFreeSpace,core_sha256=FileHash(typeof(Plan).Assembly.Location)};
    }
    static bool Alive(int pid,string born){
        try{using(var p=Process.GetProcessById(pid))return p.StartTime.ToUniversalTime().ToString("o")==born&&!p.HasExited;}catch{return false;}
    }
    static bool Terminal(D s)=>new[]{"succeeded","failed","cancelled","needs_review"}.Contains(s.S("state"));
    static string CurrentFolder(D state){
        string root=state.S("attempt");
        if(state.ContainsKey("reopen_session"))return Path.Combine(root,"verify");
        if(state.ContainsKey("segment"))return Path.Combine(root,"segment-"+state.I("segment").ToString("000"));
        return root;
    }
    static D Status(string dir){
        var file=Path.Combine(dir,"state.json");
        Check(File.Exists(file),"not_found",Path.GetFileName(dir));
        var s=Read(file);
        string after=Path.Combine(s.S("attempt"),"postmortem.json");
        if(File.Exists(after)){
            var evidence=Read(after);s["postmortem"]=evidence;
            if(evidence.S("exit")=="abnormal"){
                s["state"]="needs_review";s["error"]=new{code="late_exit_failure",message="退出码到达后进程未真正终止，见 postmortem.json"};
            }
        }
        string dirOfProgress=CurrentFolder(s);
        string progress=Path.Combine(dirOfProgress,"progress.json");
        if(File.Exists(progress))s["progress"]=Read(progress);
        if(!Terminal(s)&&!Alive(s.I("owner"),s.S("owner_start")))s["state"]="needs_review";
        if(File.Exists(Path.Combine(dir,"cancel")))s["cancel_requested"]=true;
        Telemetry(s);
        return s;
    }
    static int Print(object o,int code=0){Console.WriteLine(Json(o));return code;}
    static int StateCode(D s)=>s.S("state")=="succeeded"?0:s.S("state")=="cancelled"?3:s.S("state")=="needs_review"?4:Terminal(s)?2:1;
    static int Run(Plan p,bool resume){
        string root=Job(p.Id);
        Directory.CreateDirectory(root);
        using(var claim=FileLease.Try(Path.Combine(root,"owner.lock"))){
            string status=Path.Combine(root,"state.json"), cancel=Path.Combine(root,"cancel");
            if(claim==null){
                for(int i=0;i<40&&!File.Exists(status);i++)Thread.Sleep(50);
                D active=Status(root);
                Check(active.S("hash")==p.Hash,"id_conflict","相同 ID 的任务内容不同");
                return Print(active,StateCode(active));
            }
            int number=1;
            string previous=null;
            var seed=p.Files;
            bool writing=p.Steps.Any(Plan.Writes);
            D prior=null;
            if(File.Exists(status)){
                D old=Status(root);
                Check(old.S("hash")==p.Hash,"id_conflict","此 ID 对应的任务或源文件已改变，请改用新 ID");
                if(old.S("state")=="succeeded"){
                    string priorDir=Path.Combine(root,"attempt-"+old.I("number").ToString("000"));
                    Check(Same(priorDir,old.S("attempt")),"invalid_attempt","旧任务路径不匹配");
                    var live=writing?Checkpoint(p,priorDir):Inventory(Path.Combine(priorDir,"work"));
                    Check(Json(live)==Json(Read(Path.Combine(priorDir,"output.json"))),"output_changed","已完成任务的副本已变化");
                    return Print(old,0);
                }
                if(!resume)return Print(old,StateCode(old));
                CheckProcess(old,"session");CheckProcess(old,"reopen_session");
                string earlier=Path.Combine(root,"attempt-"+old.I("number").ToString("000"));
                Check(Same(earlier,old.S("attempt")),"invalid_attempt","旧任务路径不匹配");
                if(writing&&File.Exists(Path.Combine(earlier,"saved.json"))){
                    previous=earlier;seed=Checkpoint(p,previous);prior=old;
                }
                number=old.I("number")+1;
            }else Check(!resume,"not_found",p.Id);
            string dir=Path.Combine(root,"attempt-"+number.ToString("000"));
            Check(!Directory.Exists(dir),"attempt_exists",dir);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"request.json"),p.Text,Utf);
            if(File.Exists(cancel))File.Delete(cancel);
            var s=new D{{"id",p.Id},{"hash",p.Hash},{"plan",p.From},{"owner",MyPid},{"owner_start",Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("o")},
                {"attempt",dir},{"number",number},{"engine",p.Engine},{"runtime",p.Runtime},{"started",Now()},{"profile",Profile},{"mechanical_audit","not_run"}};
            var t=Stopwatch.StartNew();
            Action<string,object> state=(label,session)=>{
                s["state"]=label;s["at"]=Now();s["elapsed_ms"]=t.ElapsedMilliseconds;
                if(session!=null)s["session"]=session;
                Write(status,s);
                Console.Error.WriteLine(Now()+" "+p.Id+" "+label);
            };
            Host host=null;
            try{
                string input=previous!=null?Path.Combine(previous,"work"):p.Source;
                if(writing)s["verification"]="pending";
                if(previous!=null){
                    s["resume_mode"]="verify_saved_copy";s["prior_attempt"]=previous;
                    s["prior_state"]=prior.S("state");s["prior_exit"]=(prior.V("session") as D)?.V("exit")??prior.V("prior_exit");
                }else if(resume)s["resume_mode"]="fresh_copy";
                state("preparing",null);
                string work=Path.Combine(dir,"work");Directory.CreateDirectory(work);
                Check(new DriveInfo(Path.GetPathRoot(work)).AvailableFreeSpace>seed.Keys.Sum(f=>new FileInfo(Path.Combine(input,f)).Length)+512L*1024*1024,"disk_full","没有足够空间建立隔离副本");
                foreach(var f in seed.Keys){
                    if(File.Exists(cancel))throw new JobError("cancelled",p.Id);
                    var rel=f.Replace('/',Path.DirectorySeparatorChar);
                    var target=Path.Combine(work,rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(Path.Combine(input,rel),target,false);
                    File.SetAttributes(target,FileAttributes.Normal);
                }
                Write(Path.Combine(dir,"input.json"),p.Files);
                Check(Inventory(work).SequenceEqual(seed),"source_changed","复制期间输入文件发生变化");
                if(previous!=null){
                    foreach(string proof in WriteProofs(p).Concat(new[]{"saved.json"}))File.Copy(Path.Combine(previous,proof),Path.Combine(dir,proof),false);
                    if(HasPostVerify(p))File.Copy(Path.Combine(dir,"steps-write.json"),Path.Combine(dir,"steps.json"),true);
                    seed=Checkpoint(p,dir);s["saved"]=true;s["changed"]=Changes(p,seed);
                }
                s["copy_ms"]=t.ElapsedMilliseconds;
                using(var station=new Station()){
                    s["queue_ticket"]=station.Name;
                    state("queued",null);
                    station.Enter(cancel);
                    if(station.Abandoned)s["abandoned_lock"]=true;
                    s["legacy_notice"]=station.Announce(p.Id);
                    s["queue_ms"]=t.ElapsedMilliseconds-(long)s["copy_ms"];
                    if(File.Exists(cancel))throw new JobError("cancelled",p.Id);
                    string request=Path.Combine(dir,"request.json");
                    Check(ReadText(request)==p.Text,"request_changed","排队期间清单副本发生变化");
                    Check(Inventory(work).SequenceEqual(seed),"work_changed","排队期间工作副本发生变化，未启动 SW");
                    if(previous==null){
                        bool split=p.Split;
                        int count=split?p.Steps.Length:1;
                        var history=new List<D>();var results=new List<D>();
                        for(int i=0;i<count;i++){
                            if(File.Exists(cancel))throw new JobError("cancelled",p.Id);
                            Check(Json(p.Runtime)==Json(Plan.Fingerprint(p.Engine)),"runtime_changed","执行组件在排队期间已变更");
                            D data=p.Data;string folder=dir;
                            if(split){
                                // Repeated cross-file redirects exhibited pathological process detach on SW 32.5.
                                // Each step gets a new process, same protected work directory, same job lock.
                                data=new D(p.Data){{"_step",i}};
                                folder=Path.Combine(dir,"segment-"+(i+1).ToString("000"));
                                Directory.CreateDirectory(folder);
                                Write(Path.Combine(folder,"request.json"),data);
                                s["segment"]=i+1;s["model_sessions"]=history;
                            }
                            host=new Host(folder,data,state);
                            history.Add(host.Summary);
                            try{host.Execute();}
                            catch(JobError e)when(!split&&writing&&e.Code=="abnormal_exit"&&host.Summary.S("exit")=="abnormal"){
                                MakeCheckpoint(p,dir,host.Summary,s);throw;
                            }
                            if(split){
                                var list=Serializer().Deserialize<D[]>(File.ReadAllText(Path.Combine(folder,"steps.json"),Utf));
                                Check(list.Length==1&&list[0].I("step")==i+1,"bad_step_record",folder);
                                results.Add(list[0]);
                                foreach(var path in Directory.GetFiles(folder,"*-"+(i+1)+".json"))
                                    File.Copy(path,Path.Combine(dir,Path.GetFileName(path)),false);
                                Write(Path.Combine(dir,"steps.json"),results);
                            }
                        }
                        if(writing)seed=MakeCheckpoint(p,dir,host.Summary,s);
                    }
                    if(writing){
                        if(File.Exists(cancel))throw new JobError("cancelled",p.Id);
                        Check(Json(p.Runtime)==Json(Plan.Fingerprint(p.Engine)),"runtime_changed","复开前执行组件已变更");
                        if(DevFast){
                            s["verification"]="skipped_dev_fast";
                            s["verification_reason"]="开发快速模式跳过独立冷复开，仍保留隔离副本、保存摘要和进程收尾检查";
                            state("verification_skipped",null);
                        }else Verify(p,dir,s,state,seed);
                    }
                }
                Check(ReadText(Path.Combine(dir,"request.json"))==p.Text,"request_changed","任务清单副本发生变化，未发布结果");
                Check(Inventory(p.Source).SequenceEqual(p.Files),"source_changed","输入已变化，未发布结果");
                var output=Inventory(work);
                Write(Path.Combine(dir,"output.json"),output);
                s["changed"]=Changes(p,output);
                Check(!writing||output.SequenceEqual(seed),"verification_write","独立复开后副本摘要改变");
                SealReports(dir,p,s);
                s["work"]=work;s["steps"]=Path.Combine(dir,"steps.json");
                state("succeeded",host?.Summary);
            }catch(Exception e){
                s["error"]=Err(e);
                string errScope=CurrentFolder(s);
                if(File.Exists(Path.Combine(errScope,"last-operation.json")))s["last_operation"]=Read(Path.Combine(errScope,"last-operation.json"));
                File.WriteAllText(Path.Combine(dir,"error.txt"),e.ToString(),Utf);
                string result=e is JobError j&&j.Code=="cancelled"?"cancelled":"failed";
                if(host!=null&&((string)host.Summary.V("exit","")!="clean"||host.Summary.ContainsKey("cleanup_error")||e is COMException||e is JobError x&&x.Code=="abnormal_exit"))result="needs_review";
                if(s.B("saved")||s.ContainsKey("reopen_session"))result="needs_review";
                var fb=Util.FeedbackHint(p.Id,result,s["error"] as D);
                if(fb!=null){
                    s["feedback"]=fb;
                    Console.Error.WriteLine("[solidworks-agent] 疑似脚手架异常，可运行 "+fb.S("helper_command")+" 生成脱敏 Issue/PR 草稿："+Util.IssueUrl);
                }
                state(result,host?.Summary);
            }
            return Print(s,StateCode(s));
        }
    }
    [STAThread]
    static int Main(string[] args){
        Console.InputEncoding=new UTF8Encoding(false);
        Console.OutputEncoding=new UTF8Encoding(false);
        Bootstrap();
        try{
            if(args.Length==1&&args[0]=="--startup-lease")return Host.LeaseMain();
            var a=args.Where(x=>x!="--json").ToArray();
            string verb=a.Length==0?"help":a[0];
            if(verb=="help"||verb=="--help")return Print(new{version=Util.Version,usage="swjob doctor | plan FILE | run FILE | drawing plan|run SPEC | assembly plan|run SPEC | export quick|plan|run ... | props read|set ... | sheet quick|plan|run ... | fab-pack quick|plan|run ... | feedback [--job ID] [--pr] | trace ID PATH | pick ID ... | status ID | brief ID | cancel ID | resume ID | query ID [topic] [--json]",query=QueryUsage,trace=TraceUsage,pick=PickUsage,feedback=new{repo=Util.RepoUrl,issue_url=Util.IssueUrl,pr_url=Util.PrUrl,command="swjob.cmd feedback [--job ID] [--pr]"}});
            if(verb=="pick")return Print(Pick(a));
            if(verb=="trace")return TraceCommand(a);
            if(verb=="doctor"&&a.Length==1)return Print(Doctor());
            if(verb=="query"&&a.Length>=2)return Print(Query(a));
            Check(a.Length==2,"usage","swjob help");
            if(verb=="plan")return Print(Plan.Load(a[1]).Info());
            if(verb=="run")return Run(Plan.Load(a[1]),false);
            string dir=Job(a[1]);
            if(verb=="status")return Print(Status(dir));
            if(verb=="brief")return Print(Brief(Status(dir)));
            if(verb=="cancel"){
                var s=Status(dir);
                if(!Terminal(s))File.WriteAllText(Path.Combine(dir,"cancel"),Now(),Utf);
                return Print(Status(dir));
            }
            if(verb=="resume"){
                Plan plan=Plan.Load(Status(dir).S("plan"));
                Check(plan.Id==a[1],"id_conflict","源任务 ID 已变化");
                return Run(plan,true);
            }
            throw new JobError("usage","swjob help");
        }catch(Exception e){
            var err=Err(e);
            var fb=Util.FeedbackHint(null,"rejected",err);
            if(fb!=null){
                Console.Error.WriteLine("[solidworks-agent] 疑似脚手架异常，可运行 "+fb.S("helper_command")+" 生成脱敏 Issue/PR 草稿："+Util.IssueUrl);
                return Print(new{state="rejected",error=err,feedback=fb},2);
            }
            return Print(new{state="rejected",error=err},2);
        }
    }
}
}
