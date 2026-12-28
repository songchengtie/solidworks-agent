using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    public static readonly string[] Metrics="loaded docs asm parts configs leaves sketches absorbed fixed undefined feature_errors mates mate_errors dependencies".Split(' ');
    public string Id, Source, Hash, Engine, Text, From;
    public SortedDictionary<string,string> Files;
    public const string DefaultEngine="inproc";
    public static bool SkipKnownIcan=>Env("SWJOB_KEEP_ADDINS")!="1"&&Env("SWJOB_SKIP_ICAN")!="0";
    static readonly string[] BridgeFiles={"SwJob.Adapter.dll","SwJob.swb"};
    static string Bin=>AppDomain.CurrentDomain.BaseDirectory;
    public static bool AdapterReady=>BridgeFiles.All(name=>File.Exists(Path.Combine(Bin,name)));
    public static D Fingerprint(string engine){
        string sw=SwExe();
        var info=new D{{"sw",System.Diagnostics.FileVersionInfo.GetVersionInfo(sw).FileVersion},
            {"keep_addins",Env("SWJOB_KEEP_ADDINS")=="1"},{"skip_ican",SkipKnownIcan},{"allow_frame",Env("SWJOB_ALLOW_FRAME")=="1"},{"core",FileHash(typeof(Plan).Assembly.Location)},
            {"cli",FileHash(System.Reflection.Assembly.GetEntryAssembly().Location)}};
        if(engine=="inproc"){
            Check(AdapterReady,"missing_adapter","缺少进程内适配器。请完整编译或显式指定 engine=direct");
            Check(Home.All(c=>c>=32&&c<=126&&c!='"'),"path_encoding","请将 SWJOB_HOME 设为本机 ASCII 目录，或指定 engine=direct");
            foreach(string k in BridgeFiles)info[k]=FileHash(Path.Combine(Bin,k));
        }
        return info;
    }
    public D Data,Runtime;
    public D[] Steps;
    public static string IdCheck(string id){
        Check(Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]{1,64}\z")&&!Regex.IsMatch(id,@"^(con|nul|aux|prn|com[0-9]|lpt[0-9])$",RegexOptions.IgnoreCase),"bad_id","任务 ID 限字母、数字、-、_，最长 64");
        return id;
    }
    public static Plan Load(string path){
        var p=new Plan{From=Path.GetFullPath(path)};
        p.Text=ReadText(p.From).TrimStart('\uFEFF');
        var a=p.Data=Parse(p.Text);
        a.Only("schema id engine source units steps notes");
        Check(a.I("schema")==1 && a.S("units")=="mm-deg","bad_schema","需要 schema=1, units=mm-deg");
        p.Id=IdCheck(a.S("id")); p.Engine=a.S("engine",DefaultEngine);
        Check(new[]{"direct","inproc"}.Contains(p.Engine),"bad_engine",p.Engine);
        p.Source=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p.From),a.S("source")));
        Check(Directory.Exists(p.Source),"missing_source",p.Source);
        Check(!p.Source.StartsWith(Path.Combine(Home,"jobs")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"private_source","请先把上个任务的成品复制到独立输入目录");
        p.Files=Inventory(p.Source);
        p.Steps=a.Items("steps");
        Check(p.Steps.Length>0 && p.Steps.Length<=1000,"bad_batch","任务需要 1 到 1000 个步骤");
        var known=new HashSet<string>(p.Files.Keys,CI);
        var targets=new HashSet<string>(CI);
        var outputs=new HashSet<string>(CI);
        foreach(D step in p.Steps){
            string op=step.S("op");
            switch(op){
                case "empty":step.Only("op");break;
                case "dependencies":
                    step.Only("op files repeat expected_refs preflight stored_configs");
                    Check(!step.B("stored_configs")||step.B("preflight"),"bad_scope","stored_configs 仅用于递归装配预检");
                    Check(step.I("repeat",1)>=1&&step.I("repeat",1)<=5,"repeat","1..5");
                    string[] names=Strings(step.Arr("files"));
                    Check(names.Length>0 && names.All(m=>known.Contains(RelPath(m)) && m.EndsWith(".SLDASM",StringComparison.OrdinalIgnoreCase)),"missing_file","files 必须是输入目录内装配文件的相对路径");
                    if(step.B("preflight")){
                        Check(!step.ContainsKey("repeat")&&!step.ContainsKey("expected_refs"),"bad_scope","递归预检不使用直接引用计数或 repeat");
                        Check(names.Select(RelPath).Distinct(CI).Count()==names.Length,"duplicate_target","装配预检路径重复");
                    }
                    break;
                case "reassemble":RestorePlan(step,known);break;
                case "build_part":BuildPlan(step,known,p.Files);break;
                case "assembly_create":AssemblyCreatePlan(step,known);break;
                case "part":PartPlan(step,known);break;
                case "clash":ClashPlan(step,known);break;
                case "pairs":LocalPairsPlan(step,known);break;
                case "shape":ShapePlan(step,known);break;
                case "trace":TracePlan(step,known);break;
                case "probe":ProbePlan(step,known);break;
                case "turn":TurnPlan(step,known);break;
                case "stock":CatalogPlan(step,p.Files);break;
                case "pattern":PatternPlan(step,p.Files,p.Steps.Length);break;
                case "export":ExportPlan(step,known);break;
                case "props":PropsPlan(step,known);break;
                case "drawing_sheet":DrawingSheetPlan(step,known);break;
                case "fab_pack":FabPackPlan(step,known);break;
                case "inspect":
                    step.Only("op file config tree deep strict expect");
                    RequireDoc(step,known); step.S("config","");step.B("strict",true);
                    Check(step.B("tree",true)||!step.B("deep"),"bad_scope","deep 需要 tree");
                    if(step.ContainsKey("expect"))foreach(string k in step.Obj("expect").Keys){
                        Check(Metrics.Contains(k)&&step.Obj("expect").I(k)>=0&&(step.B("tree",true)||k=="loaded"),"bad_expect",k);
                    }
                    break;
                default: ValidateModel(step,known);ReusePlan(step,p.Files);break;
            }
            if(op=="assembly")ValidateAssemblyInsert(step);
            if(op=="export"||op=="drawing_sheet"||op=="fab_pack")p.ReserveExports(step,outputs);
            if(Writes(step))Check(targets.Add(step.S("file")),"duplicate_output","同一文档的写入请合并为一步，保证逐份复开 "+step.S("file"));
        }
        p.Runtime=Fingerprint(p.Engine);
        p.Hash=Sha(Utf.GetBytes(Util.Version+"\n"+Json(p.Runtime)+"\n"+p.Source+"\n"+Json(p.Files)+"\n"+p.Text));
        return p;
    }
    public static void RequireDoc(D step,HashSet<string> known){
        string raw=step.S("file");
        string rel=RelPath(raw);
        bool ok=known.Contains(rel);
        if(!ok&&!rel.Contains("/")){
            var hits=known.Where(k=>CI.Equals(Path.GetFileName(k),rel)).ToArray();
            ok=hits.Length==1;
        }
        Check(ok && new[]{".sldprt",".sldasm"}.Contains(Path.GetExtension(rel),CI),"missing_file","找不到原生零件或总装 "+raw);
    }
    public static bool PostVerifyReadOnly(D[] steps,int index){
        if(DevFast||Writes(steps[index]))return false;
        int lastWrite=-1;
        for(int i=0;i<steps.Length;i++)if(Writes(steps[i]))lastWrite=i;
        return lastWrite>=0&&index>lastWrite;
    }
    static void ValidateModel(D step,HashSet<string> known){
        if(step.S("op")=="assembly")AssemblyPlan(step,known);
        else throw new JobError("unsupported_operation",step.S("op"));
    }
    public bool Split=>Steps.Count(x=>x.S("op")=="assembly"&&x.Items("redirect",true).Length>0)>1;
    public object Info()=>new {
        id=Id,model_sessions=Split?Steps.Length:1,cold_reopen=Steps.Any(Writes)&&!DevFast,profile=Profile,engine=Engine,
        source=Source,plan=From,job_dir=Path.Combine(Home,"jobs",Id),files=Files.Count,
        bytes=Files.Keys.Sum(f=>new FileInfo(Path.Combine(Source,f)).Length),
        steps=Steps.Select(s=>s.S("op")).ToArray(),planned_writes=Steps.Where(Writes).Select(s=>s.S("file")).ToArray(),
        sha256=Hash,runtime=Runtime,geometry="pending",mechanical_audit="not_run",units="mm-deg"
    };
}
public sealed class RunContext {
    public readonly string Dir,Work,CancelFile,OutputDir;
    public readonly int Pid,First,End;
    public readonly bool Verify;
    public readonly D[] Steps;
    public readonly string Engine;
    public readonly List<object> Results=new List<object>();
    public readonly System.Diagnostics.Stopwatch Clock=System.Diagnostics.Stopwatch.StartNew();
    public int Index=-1;
    Dictionary<string,List<string>> workByBase;
    public RunContext(string dir,int pid,D data){
        Dir=dir;Verify=data.B("_verify");
        bool split=data.ContainsKey("_step");
        var parent=Verify||split?Path.GetDirectoryName(dir):dir;
        Work=Path.Combine(parent,"work"); Pid=pid;
        OutputDir=Verify?parent:dir;
        CancelFile=Path.Combine(Path.GetDirectoryName(parent),"cancel");
        Steps=data.Items("steps");Engine=data.S("engine",Plan.DefaultEngine);
        First=data.I("_step",0);End=split?First+1:Steps.Length;
        Check(First>=0&&End<=Steps.Length&&(!Verify||!split),"bad_range","执行范围无效");
    }
    public void CancelPoint(){
        if(File.Exists(CancelFile))throw new JobError("cancelled","已在安全边界停止，本次工作副本隔离");
    }
    void EnsureWorkIndex(){
        if(workByBase!=null)return;
        workByBase=new Dictionary<string,List<string>>(CI);
        if(!Directory.Exists(Work))return;
        foreach(var f in Models(Work)){
            string name=Path.GetFileName(f);
            if(!workByBase.TryGetValue(name,out var list))workByBase[name]=list=new List<string>();
            list.Add(f);
        }
    }
    public string TryFindInWork(string nameOrRel,string storedHint=null,string scope=null){
        return FindInScope(nameOrRel,storedHint,scope,out _);
    }
    public string[] MatchingPaths(string leaf,string scope){
        EnsureWorkIndex();
        if(!workByBase.TryGetValue(leaf,out var list))return Array.Empty<string>();
        return list.Where(f=>(scope==null||UnderDir(f,scope))&&File.Exists(f)).ToArray();
    }
    public string FindInScope(string nameOrRel,string storedHint,string scope,out bool ambiguous){
        ambiguous=false;
        if(String.IsNullOrWhiteSpace(nameOrRel))return null;
        string rel=RelPath(nameOrRel);
        string folder=scope??Work;
        Check(Same(folder,Work)||UnderDir(folder,Work),"unsafe_name","引用范围超出工作副本");
        string direct=Path.Combine(folder,rel.Replace('/',Path.DirectorySeparatorChar));
        if(File.Exists(direct))return direct;
        if(!rel.Contains("/")){
            var alive=MatchingPaths(rel,scope);
            if(alive.Length>0){
                if(alive.Length==1)return alive[0];
                ambiguous=alive.Length>1;
                if(alive.Length>1&&!String.IsNullOrWhiteSpace(storedHint)){
                    string workRoot=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
                    string hintNorm="/"+storedHint.Replace('\\','/').TrimStart('/');
                    int bestLen=-1;
                    var best=new List<string>();
                    foreach(var cand in alive){
                        string candRel="/"+Path.GetFullPath(cand).Substring(workRoot.Length).Replace('\\','/');
                        if(hintNorm.EndsWith(candRel,StringComparison.OrdinalIgnoreCase)){
                            if(candRel.Length>bestLen){bestLen=candRel.Length;best.Clear();best.Add(cand);}
                            else if(candRel.Length==bestLen)best.Add(cand);
                        }
                    }
                    if(best.Count==1){ambiguous=false;return best[0];}
                }
            }
        }
        return null;
    }
    public string FileOf(string name){
        string rel=RelPath(name);
        string direct=Path.Combine(Work,rel.Replace('/',Path.DirectorySeparatorChar));
        if(File.Exists(direct)||rel.Contains("/"))return direct;
        string found=TryFindInWork(rel);
        return found??direct;
    }
    public void Report(string stage,object info=null){
        D s=Index<0?null:Steps[Index];
        var o=new {at=Now(),elapsed_ms=Clock.ElapsedMilliseconds,step=Index+1,op=s?.V("op"),
            file=s?.V("file"),config=s?.V("config"),stage,detail=info,sw_pid=Pid};
        Write(Path.Combine(Dir,"progress.json"),o);
        File.AppendAllText(Path.Combine(Dir,"events.jsonl"),Json(o)+"\n",Utf);
    }
    public void Save(string label,object data)=>Write(Path.Combine(Dir,Base(label)+".json"),data);
    public void SaveArtifact(string label,object data)=>Write(Path.Combine(OutputDir,Base(label)+".json"),data);
}
}
