using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    readonly ISldWorks Sw;
    readonly RunContext C;
    public Batch(ISldWorks app,RunContext c){Sw=app;C=c;}
    bool? toolboxDefault;
    int referencesCheckedAt=-1;
    string referencesCheckedPath;
    List<D> referencesAtOpen;
    void UseAssemblyCopy(){
        // A silent, read-only assembly open can still create configurations in the
        // system Toolbox before CheckDocs has a chance to reject the foreign part.
        if(!toolboxDefault.HasValue)toolboxDefault=Sw.GetUserPreferenceToggle(ToolboxDefaultSearch);
        if(Sw.GetUserPreferenceToggle(ToolboxDefaultSearch))Sw.SetUserPreferenceToggle(ToolboxDefaultSearch,false);
        bool active=Sw.GetUserPreferenceToggle(ToolboxDefaultSearch);
        C.Report("toolbox.search",new{before=toolboxDefault.Value,during=active});
        Check(!active,"toolbox_search","不能关闭系统 Toolbox 优先搜索，未打开装配");
    }
    void RestoreToolboxSearch(){
        if(!toolboxDefault.HasValue)return;
        bool before=toolboxDefault.Value;
        if(Sw.GetUserPreferenceToggle(ToolboxDefaultSearch)!=before)Sw.SetUserPreferenceToggle(ToolboxDefaultSearch,before);
        bool after=Sw.GetUserPreferenceToggle(ToolboxDefaultSearch);
        C.Report("toolbox.restore",new{before,after});
        Check(before==after,"restore_failed","Toolbox 搜索设置未恢复");
    }
    IModelDoc2 cachedReadDoc;
    string cachedReadFile;
    string cachedReadConfig;
    bool cachedReadRebuilt;
    static bool IsReusableReadOp(string op)=>op=="trace"||op=="clash"||op=="shape"||op=="export"||op=="drawing_sheet"||op=="fab_pack";
    static bool SameReadTarget(D cur,D next,string activeCfg=null){
        if(!CI.Equals(RelPath(cur.S("file")),RelPath(next.S("file"))))return false;
        string c1=cur.S("config",""),c2=next.S("config","");
        if(c1==c2)return true;
        if(!String.IsNullOrEmpty(activeCfg)&&(c2==""||c2==activeCfg))return true;
        return false;
    }
    bool NextSharesReadDoc(int i){
        if(!IsReusableReadOp(C.Steps[i].S("op"))&&!(C.Verify&&Plan.Writes(C.Steps[i])))return false;
        for(int j=i+1;j<C.End;j++){
            D next=C.Steps[j];
            if(C.Verify){
                if(!Plan.Writes(next)&&!Plan.PostVerifyReadOnly(C.Steps,j))continue;
            }else{
                if(Plan.PostVerifyReadOnly(C.Steps,j))continue;
            }
            return IsReusableReadOp(next.S("op"))&&SameReadTarget(C.Steps[i],next,cachedReadConfig);
        }
        return false;
    }
    bool EnsureRebuild(IModelDoc2 doc,string mode,bool alreadyRebuilt){
        if(mode=="none")return alreadyRebuilt;
        if(mode=="auto"){
            if(alreadyRebuilt)return true;
            return doc.EditRebuild3();
        }
        if(alreadyRebuilt)return true;
        return doc.ForceRebuild3(false);
    }
    IModelDoc2 OpenReadCached(D step,out bool wasRebuilt){
        string file=RelPath(step.S("file")),cfg=step.S("config","");
        if(cachedReadDoc!=null&&CI.Equals(cachedReadFile,file)&&(cfg==""||cfg==cachedReadConfig)){
            bool alive=false;
            try{
                string p=cachedReadDoc.GetPathName();
                alive=!String.IsNullOrEmpty(p)&&Values(Sw.GetDocuments()).Cast<IModelDoc2>().Any(d=>Same(d.GetPathName(),p));
            }catch{alive=false;}
            if(alive){
                CheckDocs();
                wasRebuilt=cachedReadRebuilt;
                C.Report("open.reused",new{file=step.S("file"),config=cachedReadConfig,rebuilt=wasRebuilt});
                return cachedReadDoc;
            }
            cachedReadDoc=null;cachedReadFile=null;cachedReadConfig=null;cachedReadRebuilt=false;
        }
        if(cachedReadDoc!=null){cachedReadDoc=null;cachedReadFile=null;cachedReadConfig=null;cachedReadRebuilt=false;Close();}
        var doc=Open(step,false);
        cachedReadDoc=doc;cachedReadFile=file;cachedReadConfig=Active(doc);cachedReadRebuilt=false;wasRebuilt=false;
        return doc;
    }
    public void Guard(){
        Check(Sw.GetProcessID()==C.Pid,"wrong_instance","自动化进程身份已改变");
        if(Sw.Visible&&Sw.UserControl&&AllowFrame&&!IsSwForeground(C.Pid)){
            Sw.UserControl=false;
            C.Report("control.reclaimed",new{stage="guard",visible=Sw.Visible});
        }
        Check(!(Sw.Visible && Sw.UserControl),"taken_over","实例已转入交互，保留现场");
    }
    [StructLayout(LayoutKind.Sequential)] struct InputInfo {public uint Size,At;}
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref InputInfo info);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr hwndInsertAfter,int x,int y,int cx,int cy,uint uFlags);
    const int SW_SHOWNOACTIVATE=4;
    const uint SWP_NOACTIVATE=0x0010,SWP_SHOWWINDOW=0x0040;
    static readonly IntPtr HWND_BOTTOM=new IntPtr(1);
    bool graphicsFrameActive,savedKeepInvisible,savedVisible;
    public bool AllowFrame => Env("SWJOB_ALLOW_FRAME")=="1"||graphicsFrameActive;
    public static uint InputTime(){
        var input=new InputInfo{Size=(uint)Marshal.SizeOf(typeof(InputInfo))};
        Check(GetLastInputInfo(ref input),"input_state","无法确认输入状态");
        return input.At;
    }
    public static bool IsSwForeground(int pid){
        IntPtr fg=GetForegroundWindow();
        if(fg==IntPtr.Zero)return false;
        GetWindowThreadProcessId(fg,out uint fgPid);
        return fgPid==(uint)pid;
    }
    public void ReclaimControl(uint inputBefore,string stage){
        Check(Sw.GetProcessID()==C.Pid,"wrong_instance","自动化进程身份已改变");
        if(!Sw.UserControl)return;
        bool noInput=InputTime()==inputBefore;
        bool notFocused=!IsSwForeground(C.Pid);
        bool hidden=!Sw.Visible;
        if(hidden||noInput||(AllowFrame&&notFocused)){
            Sw.UserControl=false;
            C.Report("control.reclaimed",new{stage,visible=Sw.Visible,no_input=noInput,not_focused=notFocused});
        }
    }
    public void PositionBackgroundFrame(){
        var frame=Sw.Frame() as IFrame;
        if(frame==null)return;
        IntPtr hwnd=new IntPtr(frame.GetHWndx64());
        if(hwnd==IntPtr.Zero)return;
        ShowWindow(hwnd,SW_SHOWNOACTIVATE);
        SetWindowPos(hwnd,HWND_BOTTOM,40,40,1280,800,SWP_NOACTIVATE|SWP_SHOWWINDOW);
        System.Windows.Forms.Application.DoEvents();
    }
    public bool EnterGraphicsFrame(string reason){
        if(graphicsFrameActive){PositionBackgroundFrame();return false;}
        var frame=Sw.Frame() as IFrame;
        savedKeepInvisible=frame!=null&&frame.KeepInvisible;
        savedVisible=Sw.Visible;
        graphicsFrameActive=true;
        if(frame!=null&&frame.KeepInvisible)frame.KeepInvisible=false;
        uint input=InputTime();
        if(!Sw.Visible)Sw.Visible=true;
        ReclaimControl(input,"graphics_frame.enter");
        PositionBackgroundFrame();
        C.Report("graphics_frame.enter",new{reason,visible=Sw.Visible,keep_invisible=frame!=null&&frame.KeepInvisible});
        return true;
    }
    public void ExitGraphicsFrame(){
        if(!graphicsFrameActive)return;
        try{
            if(Sw.GetProcessID()==C.Pid){
                if(Sw.UserControl&&!IsSwForeground(C.Pid))Sw.UserControl=false;
                if(Env("SWJOB_ALLOW_FRAME")!="1"){
                    if(!savedVisible&&Sw.Visible)Sw.Visible=false;
                    var frame=Sw.Frame() as IFrame;
                    if(frame!=null)frame.KeepInvisible=savedKeepInvisible;
                }
            }
        }catch{}finally{graphicsFrameActive=false;}
    }
    public void CheckDocs()=>CheckDocs(null);
    void CheckDocs(IAssemblyDoc verifyAssembly,SavedView saved=null){
        Guard();
        var docs=Values(Sw.GetDocuments());
        Check(docs.Length==Sw.GetDocumentCount(),"doc_count","无法确认完整的文档清单");
        foreach(IModelDoc2 doc in docs){
            string path=doc.GetPathName();
            if(!String.IsNullOrEmpty(path)&&UnderDir(path,C.Work))continue;
            // Embedded documents have temporary paths outside work. A name containing ^ or
            // VC~~ is never proof. Require an API-proven owner chain. A write may only
            // be a stand-alone replay of the pinned assembly containing the pattern.
            bool pattern=C.Steps.Length==1&&C.Steps[0].S("op")=="pattern";
            Check((pattern||C.Verify||C.Steps.Any(s=>s.S("op")=="clash"||s.S("op")=="pairs"||s.S("op")=="shape"||s.S("op")=="trace"||s.S("op")=="probe"||s.S("op")=="turn"||s.S("op")=="export"||s.S("op")=="props"||s.S("op")=="drawing_sheet"||s.S("op")=="fab_pack")&&!C.Steps.Any(Plan.Writes))&&
                TraceOwner(doc,docs.Cast<IModelDoc2>())!=null,"foreign_document","发现非任务文档，保留现场 "+path);
        }
        if(verifyAssembly!=null)CheckToolboxReferences(verifyAssembly,docs,saved);
    }
    // SW can silently bind a missing size to the master's preview. Test each
    // occurrence's referenced configuration, never just the active document.
    internal static bool InvalidToolboxConfig(int kind,string config,string[] known){
        if(kind==(int)swToolBoxPartType_e.swNotAToolboxPart)return false;
        return String.IsNullOrWhiteSpace(config)||CI.Equals(config,"PreviewCfg")||
            (kind==(int)swToolBoxPartType_e.swToolboxStandardPart&&CI.Equals(config,"Default"))||
            !known.Contains(config,CI);
    }
    void CheckToolboxReferences(IAssemblyDoc asm,object[] loaded,SavedView saved){
        var parts=new Dictionary<string,(int kind,string[] known,SavedOccurrence[] requested)>(CI);
        var library=saved==null?new HashSet<string>(CI):
            new HashSet<string>(referencesAtOpen.Where(LibraryReference).Select(l=>l.S("name")),CI);
        foreach(IModelDoc2 doc in loaded){
            if(!(doc is IPartDoc))continue;
            int kind=doc.Extension.ToolboxPartType;
            string file=doc.GetPathName();
            bool storedLibrary=library.Contains(Path.GetFileName(file));
            if(kind==(int)swToolBoxPartType_e.swNotAToolboxPart&&!storedLibrary)continue;
            var proof=storedLibrary?SavedRequests(saved,file):null;
            parts[file]=(kind,Strings(doc.GetConfigurationNames()),proof);
        }
        if(parts.Count==0)return;
        int checkedCount=0,compared=0;
        var invalid=new List<string>();
        foreach(IComponent2 component in Values(asm.GetComponents(false))){
            if(component.IsSuppressed())continue;
            var part=component.GetModelDoc2() as IModelDoc2;
            string path=part?.GetPathName()??component.GetPathName();
            if(String.IsNullOrEmpty(path)||!parts.TryGetValue(path,out var item))continue;
            checkedCount++;
            string config=component.ReferencedConfiguration;
            string wanted=null;
            if(item.requested!=null){
                wanted=RequestedConfig(item.requested,component.GetSelectByIDString());
                if(!String.IsNullOrEmpty(wanted))compared++;
            }
            if(part==null||InvalidToolboxConfig(item.kind,config,item.known)||
                (item.requested!=null&&(String.IsNullOrWhiteSpace(wanted)||!CI.Equals(wanted,config))))
                invalid.Add(component.Name2+" ["+config+"]"+(item.requested==null?"":" 需 ["+(wanted??"待核实")+"]"));
        }
        C.Report("toolbox.references",new{files=parts.Count,instances=checkedCount,compared,invalid});
        Check(invalid.Count==0,"toolbox_configuration",
            "Toolbox 规格缺失、不符或无法核实，请在输入副本中核对原规格。共 "+invalid.Count+" 处 "+String.Join(", ",invalid.Take(4)));
    }
    string TraceOwner(IModelDoc2 doc,IEnumerable<IModelDoc2> loaded){
        if(!doc.Extension.IsVirtualComponent3(out object paths,out object titles))return null;
        string owner=Strings(paths).LastOrDefault();
        if(String.IsNullOrEmpty(owner)||!Path.IsPathRooted(owner)||!File.Exists(owner)||
           !owner.EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase)||!UnderDir(owner,C.Work))return null;
        var parent=loaded.FirstOrDefault(d=>CI.Equals(d.GetPathName(),owner));
        if(parent==null||!IsAssembly(parent))return null;
        return Leaf(parent);
    }
    // Flush out-of-scope RCWs on the calling STA before SW invalidates model objects.
    // Explicit ReleaseComObject on shared face/component wrappers may invalidate other users.
    public static void DrainObjects(){
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Marshal.CleanupUnusedObjectsInCurrentContext();
        GC.Collect();
    }
    public void Close(){
        cachedReadDoc=null;cachedReadFile=null;cachedReadConfig=null;cachedReadRebuilt=false;
        CheckDocs();
        if(Sw.GetDocumentCount()>0){
            var active=Sw.ActiveDoc as IModelDoc2;
            if(active!=null){var title=active.GetTitle();active=null;Sw.CloseDoc(title);}
            if(Sw.GetDocumentCount()>0){CheckDocs();Sw.CloseAllDocuments(true);}
        }
        Check(Sw.GetDocumentCount()==0,"not_empty","有文档未关闭，保留实例");
    }
    public void Run(){
        Guard();
        Check(Sw.GetDocumentCount()==0,"not_empty","新实例已有文档");
        C.Report("batch.start",new{engine=C.Engine,execute_pid=Process.GetCurrentProcess().Id,thread=Thread.CurrentThread.GetApartmentState().ToString()});
        try{
        for(int i=C.First;i<C.End;i++){
            C.Index=i; C.CancelPoint();Guard();
            D s=C.Steps[i];string op=s.S("op");
            bool postRead=Plan.PostVerifyReadOnly(C.Steps,i);
            if(C.Verify){
                if(!Plan.Writes(s)&&!postRead)continue;
            }else{
                if(postRead)continue;
            }
            C.Report((C.Verify&&!postRead?"verify.":"")+op+".start",s.V("file"));
            var t=Stopwatch.StartNew();
            object r;
            if(C.Verify&&!postRead)r=ColdRead(s);else switch(op){
                case "empty":r=new{docs=Sw.GetDocumentCount(),rev=Sw.RevisionNumber()};break;
                case "dependencies":r=Dependencies(s);break;
                case "reassemble":r=Reassemble(s);break;
                case "build_part":r=BuildPart(s);break;
                case "assembly_create":r=AssemblyCreate(s);break;
                case "part":r=Part(s);break;
                case "inspect":r=Inspect(s);break;
                case "clash":r=Clash(s);break;
                case "pairs":r=LocalPairs(s);break;
                case "shape":r=Shape(s);break;
                case "trace":r=Trace(s);break;
                case "probe":r=Probe(s);break;
                case "turn":r=Turn(s);break;
                case "stock":r=Stock(s);break;
                case "pattern":r=Pattern(s);break;
                case "export":r=Export(s);break;
                case "props":r=Props(s);break;
                case "drawing_sheet":r=DrawingSheet(s);break;
                case "fab_pack":r=FabPack(s);break;
                default:r=Model(s);break;
            }
            long work=t.ElapsedMilliseconds;
            if(!NextSharesReadDoc(i)){
                if(Sw.GetDocumentCount()>1){
                    C.Report("release.references",s.V("file"));
                    DrainObjects();
                }
                Close();
            }
            C.Results.Add(new{step=i+1,op,file=s.V("file"),work_ms=work,total_ms=t.ElapsedMilliseconds,result=r});
            C.Save("steps",C.Results);
            C.Report(op+".done",new{work_ms=work,total_ms=t.ElapsedMilliseconds});
        }
        }finally{
            try{RestoreToolboxSearch();}finally{ExitGraphicsFrame();}
        }
        if(Sw.GetDocumentCount()>0){DrainObjects();Close();}
    }
    object Dependencies(D s){
        var rows=new List<object>();
        int[] counts=new int[s.I("repeat",1)];
        var all=Strings(s.Arr("files"));
        if(s.B("preflight")){
            int blocked=0;
            bool opened=false;
            foreach(var file in all.Select(RelPath)){
                C.Report("dependencies.preflight",file);
                var issues=new List<D>();
                var review=new List<D>();
                var links=StoredReferences(file,issues,review);
                int embedded=links.Count(x=>x.B("embedded_candidate"));
                if(s.B("stored_configs")){
                    var view=ReviewSavedView(file,links,issues,out bool viewed);
                    opened|=viewed;
                    rows.Add(new{file,references=links.Count,embedded_candidates=embedded,issues,path_review=review,configuration_view=view});
                }else rows.Add(new{file,references=links.Count,embedded_candidates=embedded,issues,path_review=review});
                if(issues.Count>0)blocked++;
            }
            C.SaveArtifact("references-"+(C.Index+1),rows);
            return new{assemblies=all.Length,blocked,opened};
        }
        var first=new Dictionary<string,string>(CI);
        for(int i=0;i<counts.Length;i++){
            foreach(var name in all){
                C.CancelPoint();
                string path=C.FileOf(name);
                C.Report("dependencies.read",new{file=name,pass=i+1});
                string[] refs=Strings(Sw.GetDocumentDependencies2(path,false,false,false));
                Check(refs.Length%2==0&&refs.Length>0,"bad_dependencies","无引用或返回格式异常 "+name);
                var links=new List<object>();
                for(int k=0;k<refs.Length;k+=2){
                    var target=Path.GetFileName(refs[k+1]);
                    links.Add(new{name=refs[k],path=refs[k+1],in_batch=File.Exists(C.FileOf(target))});
                    counts[i]++;
                }
                string digest=Sha(Utf.GetBytes(Json(links)));
                if(i==0){first[name]=digest;rows.Add(new{file=name,links});}
                else Check(first[name]==digest,"unstable_dependencies","两次读取引用不同 "+name);
            }
            if(s.ContainsKey("expected_refs"))Check(counts[i]==s.I("expected_refs"),"wrong_count","引用条目 "+counts[i]);
        }
        C.SaveArtifact("references-"+(C.Index+1),rows);
        return new{assemblies=all.Length,refs_per_pass=counts};
    }
    IModelDoc2 Open(D step,bool write){
        Guard();
        string path=C.FileOf(step.S("file"));
        string cfg=step.S("config","");
        int err=0,warn=0, type=path.EndsWith(".SLDASM",StringComparison.OrdinalIgnoreCase)?2:1;
        SavedView saved=null;
        if(type==2){
            if(referencesCheckedAt!=C.Index||!CI.Equals(referencesCheckedPath,path))
                StoredReferences(step.S("file"));
            if(referencesAtOpen.Any(LibraryReference)){
                saved=ReadSavedView(step.S("file"),cfg);
                Check(saved.problem==null,"toolbox_configuration","无法读取装配保存的规格 "+saved.problem);
            }else UseAssemblyCopy();
        }
        C.Report("open",new{path,cfg,write});
        uint input=InputTime();
        IModelDoc2 doc=(IModelDoc2)Sw.OpenDoc6(path,type,(write?1:3)|(type==2?64:0),cfg,ref err,ref warn);
        ReclaimControl(input,"open");
        C.Report("open.return",new{err,warn,visible=Sw.Visible,control=Sw.UserControl});
        Check((warn&(int)swFileLoadWarning_e.swFileLoadWarning_ComponentMissingReferencedConfig)==0,
            "missing_reference_config","装配引用的零件配置缺失，请补齐配置后重试 "+Path.GetFileName(path));
        Check(doc!=null&&err==0&&(warn&~(write?32:34))==0,"open_failed",path+" error="+err+" warn="+warn);
        Check(Same(doc.GetPathName(),path),"wrong_document",doc.GetPathName());
        if(cfg!="") Check(((IConfiguration)doc.GetActiveConfiguration()).Name==cfg,"wrong_config",cfg);
        if(saved!=null)Check(CI.Equals(saved.active,Active(doc)),"wrong_config","审阅和解析的装配配置不同");
        if(type==2){
            var asm=(IAssemblyDoc)doc;
            C.Report("resolve.start",Path.GetFileName(path));
            int resolved=asm.ResolveAllLightWeightComponents(false);
            int lwLeft=asm.GetLightWeightComponentCount();
            int fallbackResolved=0;
            if(lwLeft>0){
                foreach(IComponent2 c in Values(asm.GetComponents(false))){
                    int st=c.GetSuppression2();
                    if(st==1||st==4){
                        try{if(c.SetSuppression2(3)==2)fallbackResolved++;}catch{}
                    }
                }
                lwLeft=asm.GetLightWeightComponentCount();
            }
            C.Report("resolved",new{code=resolved,fallback_resolved=fallbackResolved,lightweight_left=lwLeft});
        }
        CheckDocs(type==2?(IAssemblyDoc)doc:null,saved);
        return doc;
    }
    object Model(D s){if(s.S("op")=="assembly")return Assembly(s);throw new JobError("unsupported_operation",s.S("op"));}
}
}
