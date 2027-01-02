using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
internal sealed partial class Host {
    [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved,out IRunningObjectTable table);
    [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved,out IBindCtx ctx);
    // A worker preserved for review can outlive the CLI. Framework Process.Start
    // inherits handles, including redirected JSON pipes and duplicated handles.
    // Launch only our hidden worker, with its own environment and no inheritance.
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo {
        public int size;
        public IntPtr reserved,desktop,title;
        public int x,y,width,height,xChars,yChars,fill,flags;
        public short showWindow,reservedSize;
        public IntPtr reservedBytes,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {
        public IntPtr process,thread;
        public int pid,tid;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessW(string application,System.Text.StringBuilder command,
        IntPtr processSecurity,IntPtr threadSecurity,bool inheritHandles,uint flags,byte[] environment,
        string directory,ref StartupInfo startup,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static Process StartWorkerProcess(ProcessStartInfo info){
        const uint NoWindow=0x08000000,UnicodeEnv=0x400;
        var start=new StartupInfo{size=Marshal.SizeOf(typeof(StartupInfo)),flags=1,showWindow=0};
        var args=new System.Text.StringBuilder("\""+info.FileName+"\" "+info.Arguments);
        var env=info.EnvironmentVariables;
        var entries=env.Keys.Cast<string>().OrderBy(k=>k,StringComparer.OrdinalIgnoreCase)
            .Select(k=>k+"="+env[k]);
        var block=System.Text.Encoding.Unicode.GetBytes(String.Join("\0",entries)+"\0\0");
        if(!CreateProcessW(info.FileName,args,IntPtr.Zero,IntPtr.Zero,false,NoWindow|UnicodeEnv,
            block,null,ref start,out ProcessInfo pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try{
            var worker=Process.GetProcessById(pi.pid);
            // Retain a managed handle before returning. ObserveExit needs the
            // same process after the PID has disappeared from the process list.
            try{_ = worker.Handle;return worker;}
            catch{worker.Dispose();throw;}
        }
        finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
    }
    static void Release(object o){if(o!=null&&Marshal.IsComObject(o))Marshal.ReleaseComObject(o);}
    [MethodImpl(MethodImplOptions.NoInlining)]
    static ISldWorks Find(int pid){
        IRunningObjectTable rot=null; IBindCtx ctx=null; IEnumMoniker en=null;
        try{
            Marshal.ThrowExceptionForHR(GetRunningObjectTable(0,out rot));
            Marshal.ThrowExceptionForHR(CreateBindCtx(0,out ctx));
            rot.EnumRunning(out en);
            var list=new IMoniker[1];
            while(en.Next(1,list,IntPtr.Zero)==0){
                try{
                    list[0].GetDisplayName(ctx,null,out string name);
                    name=name.TrimStart('!').ToLowerInvariant();
                    if(name!="solidworks_pid_"+pid && name!="sldworks_pid_"+pid)continue;
                    rot.GetObject(list[0],out object o);
                    var app=(ISldWorks)o;
                    Check(app.GetProcessID()==pid,"pid_mismatch","运行对象表的进程号不匹配");
                    return app;
                }catch(COMException){ /* 暂未就绪，不调用活动对象 */ }
                finally{ Release(list[0]); }
            }
            return null;
        }finally{Release(en);Release(ctx);Release(rot);}
    }
    public static int[] Pids()=>Process.GetProcessesByName("SLDWORKS").Select(p=>p.Id).OrderBy(x=>x).ToArray();
    public static void Pump(int ms){
        var w=Stopwatch.StartNew();
        do {Application.DoEvents();Thread.Sleep(20);}while(w.ElapsedMilliseconds<ms);
    }
    static void Collect(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
    public readonly D Summary=new D();
    public RunContext C;
    Process proc;
    ISldWorks sw;
    bool owned;
    bool[] options;
    string cwd;
    bool command;
    readonly string attempt;
    readonly D data;
    readonly Action<string,object> state;
    public Host(string attempt,D data,Action<string,object> state){this.attempt=attempt;this.data=data;this.state=state;}
    public void Execute(){
        using(var filter=new BusyFilter()){
            Summary["com_filter"]=filter.Info;
            try{RunSession();}finally{ReleaseStartup();}
        }
    }
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    bool keepFrame,frameManaged;
    void HideFrame(){
        if(Env("SWJOB_ALLOW_FRAME")=="1")return;
        var frame=(IFrame)sw.Frame();
        keepFrame=frame.KeepInvisible;
        frameManaged=true;
        Summary["frame_initial"]=keepFrame;
        frame.KeepInvisible=true;
        Summary["frame_policy"]=frame.KeepInvisible;
        Summary["frame_visible_begin"]=IsWindowVisible(new IntPtr(frame.GetHWndx64()));
        Check(frame.KeepInvisible,"frame_mode","独立会话不能保持后台运行");
    }
    void RestoreFrame(){
        if(!frameManaged||sw==null||proc.HasExited)return;
        Check(sw.GetProcessID()==proc.Id,"wrong_pid","窗口归属改变");
        var frame=(IFrame)sw.Frame();
        Summary["frame_visible_end"]=IsWindowVisible(new IntPtr(frame.GetHWndx64()));
        frame.KeepInvisible=keepFrame;
        Summary["frame_restored"]=frame.KeepInvisible==keepFrame;
        frameManaged=false;
        Check(Summary.B("frame_restored"),"frame_mode","当前自动化窗口状态未恢复");
    }
    const string InitialDirectoryUnavailable="initial_working_directory_unavailable";
    const string DirectoryRestoreFailed="working_directory_restore_failed";
    internal static bool IsSessionError(JobError error)=>
        error.Code=="abnormal_exit" || error.Code==InitialDirectoryUnavailable || error.Code==DirectoryRestoreFailed;

    // Store availability only. The user's last folder can contain private project names.
    static bool CanSwitchDirectory(D session,string initial){
        bool available=Directory.Exists(initial);
        session["cwd_initial_exists"]=available;
        return available;
    }
    static void CheckSessionEnd(D session){
        // A process or event-log failure takes priority even when a folder is also unavailable.
        Check(session.S("exit")=="clean" && session.V("fault_events") is List<object> faults &&
              faults.Count==0 && session.S("event_check")=="read",
              "abnormal_exit","SW 退出异常，请核对 session.json 和独立复开结果");
        Check(session.B("cwd_initial_exists"),InitialDirectoryUnavailable,
              "SW 启动时的工作目录不存在或不可访问，任务未执行。请在 SolidWorks 中打开有效目录下的文件后重试。");
        Check(session.B("cwd_restored"),DirectoryRestoreFailed,
              "SW 未能恢复原工作目录。请检查该目录是否仍可访问，并核对 session.json。");
    }
    void RunSession(){
        var clock=Stopwatch.StartNew();
        Check(Env("SWJOB_OFFLINE_ONLY")!="1","offline","当前进程禁止启动 SW");
        EnsureVacant();
        var previous=Pids();
        Summary["existing"]=previous; Summary["task"]="not_started"; Summary["exit"]="unknown";
        Summary["start"]=Now();
        SnapshotExitPolicy();
        string flags="/b /r";
        Summary["flags"]=flags;
        var info=new ProcessStartInfo(SwExe(),flags){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        info.EnvironmentVariables["SWJOB_ATTEMPT"]=attempt;
        info.EnvironmentVariables["SWJOB_REQUEST_SHA"]=FileHash(Path.Combine(attempt,"request.json"));
        info.EnvironmentVariables["SWJOB_WORKER_SHA"]=FileHash(typeof(Plan).Assembly.Location);
        AcquireStartup();
        proc=StartWorkerProcess(info);
        Summary["sw_pid"]=proc.Id;Summary["born_utc"]=proc.StartTime.ToUniversalTime().ToString("o");
        C=new RunContext(attempt,proc.Id,data);
        Exception fail=null;
        try{
            Reserve();
            C.Report("launch",new{previous});
            state("starting",Summary);
            Check(!previous.Contains(proc.Id),"preexisting","拒绝使用已运行实例");
            while(clock.Elapsed.TotalSeconds<145){
                Check(!proc.HasExited,"startup_exit","独立进程在注册前退出");
                sw=Find(proc.Id);
                if(sw!=null)break;
                Pump(350);
            }
            Check(sw!=null,"no_rot","未注册独立实例，未触碰其他进程");
            C.Report("rot.matched");
            Check(sw.GetProcessID()==proc.Id&&!proc.HasExited&&sw.GetDocumentCount()==0&&sw.RevisionNumber().StartsWith("32."),"identity","无法确认是本次创建的空白 SW 2024");
            Summary["rot_ms"]=clock.ElapsedMilliseconds;
            C.Report("startup.wait");
            while(!sw.StartupProcessCompleted && clock.Elapsed.TotalSeconds<100)Pump(200);
            Check(sw.StartupProcessCompleted,"startup_timeout","SolidWorks 启动尚未完成");
            C.Report("startup.complete");
            Check(sw.GetProcessID()==proc.Id&&sw.GetDocumentCount()==0,"identity","启动等待期间实例出现文档");
            Summary["visible_initial"]=sw.Visible;
            Summary["control_initial"]=sw.UserControl;
            Summary["revision"]=sw.RevisionNumber(); Summary["startup_ms"]=clock.ElapsedMilliseconds;
            options=Options.Select(i=>sw.GetUserPreferenceToggle(i)).ToArray();
            Summary["option_ids"]=Options;
            Summary["options_before"]=options;cwd=sw.GetCurrentWorkingDirectory();
            command=sw.CommandInProgress;
            owned=true; sw.UserControl=false; if(sw.Visible)sw.Visible=false;
            ReleaseStartup();
            IsolateAddin();
            HideFrame();
            C.Report("startup.directory");
            if(CanSwitchDirectory(Summary,cwd)){
                Check(sw.SetCurrentWorkingDirectory(C.Work),"working_directory","无法进入任务副本目录");
                Summary["task"]="running";
                C.Report("ready",Summary);state("running",Summary);
                var t=Stopwatch.StartNew();
                if(C.Engine=="direct") Direct(); else Plugin();
                Summary["task_ms"]=t.ElapsedMilliseconds;Summary["task"]="completed";
            }
        }catch(Exception e){
            fail=e;Summary["task_error"]=Err(e);
            string last=Path.Combine(attempt,"progress.json");
            if(File.Exists(last))C.Save("last-operation",Read(last));
            if((string)Summary["task"]=="running")Summary["task"]="failed";
            File.WriteAllText(Path.Combine(attempt,"failure.txt"),e.ToString(),Utf);
        }finally{
            try{
                C.Report("closing");state("closing",Summary);
                if(owned&&!proc.HasExited) Clean();
                else if(!proc.HasExited) Summary["preserved"]="无法验证实例归属，未关闭";
            }catch(Exception e){ Summary["cleanup_error"]=Err(e); if(fail==null)fail=e; }
            finally{
                try{RestoreFrame();}catch(Exception e){Summary["frame_restore_error"]=Err(e);if(fail==null)fail=e;}
                sw=null;
                Collect();
                ObserveExit();
                Summary["elapsed_ms"]=clock.ElapsedMilliseconds;
                Summary["end"]=Now();
                Summary["fault_events"]=Events();
                try{RestoreStartup(true);}catch(Exception e){Summary["cleanup_error"]=Err(e);if(fail==null)fail=e;}
                C.Save("session",Summary);
                proc.Dispose();
            }
        }
        if(fail!=null)throw fail;
        CheckSessionEnd(Summary);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    void Direct(){
        sw.CommandInProgress=true;
        Summary["command_in_progress"]=sw.CommandInProgress;
        try{new Batch(sw,C).Run();}
        finally{if(!proc.HasExited&&sw.GetProcessID()==proc.Id)sw.CommandInProgress=command;}
    }
    void Plugin(){
        string path=Path.Combine(attempt,"SwJob.swb");
        string bin=AppDomain.CurrentDomain.BaseDirectory;
        string dll=Path.Combine(attempt,"SwJob.Adapter.dll");
        File.Copy(Path.Combine(bin,"SwJob.Adapter.dll"),dll);
        File.Copy(typeof(Plan).Assembly.Location,Path.Combine(attempt,"SwJob.Core.dll"));
        var source=File.ReadAllText(Path.Combine(bin,"SwJob.swb"),Utf);
        Check(dll.All(c=>c>=32&&c<=126&&c!='"'),"path_encoding","进程内执行需将 SWJOB_HOME 设为本机 ASCII 目录");
        File.WriteAllText(path,source.Replace("__ADAPTER__",dll).Replace("\r\n","\n").Replace("\n","\r\n"),System.Text.Encoding.ASCII);
        C.Report("worker.call");
        bool ran=sw.RunMacro2(path,"","main",1,out int err);
        Summary["macro"]=new{ran,err};
        string detail=Path.Combine(attempt,"macro-error.txt");
        Check(!File.Exists(detail),"macro_failed",File.Exists(detail)?File.ReadAllText(detail,System.Text.Encoding.Default):"");
        Check(ran && err==0,"macro_failed","RunMacro2 返回 "+ran+"，错误 "+err);
        string file=Path.Combine(attempt,"worker-result.json");
        Check(File.Exists(file),"worker_missing","宏返回后没有执行回执");
        D result=Read(file);Summary["worker"]=result;
        Check(result.I("pid")==proc.Id,"wrong_pid","进程内回执不匹配");
        if(!result.B("ok"))throw new JobError(result.Obj("error").S("code"),result.Obj("error").S("message"));
        Check(result.I("thread")==result.I("ui"),"wrong_thread","回执线程不匹配");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    void Clean(){
        var b=new Batch(sw,C);
        b.Guard();
        if(sw.CommandInProgress!=command)sw.CommandInProgress=command;
        for(int i=0;i<Options.Length;i++)
            if(sw.GetUserPreferenceToggle(Options[i])!=options[i])sw.SetUserPreferenceToggle(Options[i],options[i]);
        var after=Options.Select(i=>sw.GetUserPreferenceToggle(i)).ToArray();
        Summary["options_after"]=after;
        Check(options.SequenceEqual(after),"restore_failed","用户选项未恢复");
        C.Report("cleanup.references");
        Batch.DrainObjects();
        b.Close();b=null;
        if(Env("SWJOB_ALLOW_FRAME")=="1"){
            if(sw.UserControl&&!Batch.IsSwForeground(proc.Id))sw.UserControl=false;
            if(sw.Visible&&!sw.UserControl)sw.Visible=false;
        }
        RestoreFrame();
        if(!String.IsNullOrEmpty(cwd)&&Directory.Exists(cwd))sw.SetCurrentWorkingDirectory(cwd);
        Summary["cwd_restored"]=CI.Equals(cwd,sw.GetCurrentWorkingDirectory());
        Summary["doc_count"]=sw.GetDocumentCount();
        Collect();Pump(300);
        Check(sw.GetProcessID()==proc.Id&&!proc.HasExited&&sw.GetDocumentCount()==0&&!(sw.Visible&&sw.UserControl),"takeover","退出前发现外来文档或交互接管");
        try{
            var modules=proc.Modules.Cast<ProcessModule>().Select(m=>m.ModuleName).OrderBy(m=>m).ToArray();
            C.Save("loaded-modules",modules);
        }catch(Exception e){ Summary["modules_read_error"]=e.Message; }
        Check(sw.GetProcessID()==proc.Id&&sw.GetDocumentCount()==0&&!(sw.Visible&&sw.UserControl),"takeover","退出前实例被接管");
        C.Report("exit.request");Summary["exit_requested"]=true;
        sw.ExitApp();
    }
    // ExitProcess can publish an exit code while DLL_PROCESS_DETACH is still running.
    // Process.HasExited is not a completion fence. WaitForExit polls the process HANDLE.
    void ObserveExit(){
        var elapsed=Stopwatch.StartNew();
        bool requested=(bool)Summary.V("exit_requested",false);
        long next=3000;
        while(requested && !proc.WaitForExit(0) && elapsed.Elapsed.TotalMinutes<10){
            if(disconnected&&StartupValue()==0&&!workaround.ContainsKey("early_restore")){
                RestoreStartup(false);workaround["early_restore"]=true;
            }
            if(elapsed.ElapsedMilliseconds>=next){
                var detail=new D{{"ms",elapsed.ElapsedMilliseconds}};
                try{
                    using(var live=Process.GetProcessesByName("SLDWORKS").FirstOrDefault(q=>q.Id==proc.Id)){
                        if(live!=null){
                            detail["threads"]=live.Threads.Count;detail["cpu_ms"]=(long)live.TotalProcessorTime.TotalMilliseconds;
                            detail["private_bytes"]=live.PrivateMemorySize64;
                            if(live.HasExited&&!proc.WaitForExit(0))Summary["early_exit_code"]=true;
                        }
                    }
                }catch(Exception e){detail["probe"]=e.Message;}
                C.Report("exit.wait",detail);state("exiting",Summary);
                next=elapsed.ElapsedMilliseconds+10000;
            }
            Pump(110);
        }
        Summary["exit_wait_ms"]=elapsed.ElapsedMilliseconds;
        bool signalled=proc.WaitForExit(0);
        Summary["exit_signalled"]=signalled;
        if(signalled){
            // GetExitCodeProcess can change during the final teardown; read after the kernel signal.
            Check(GetExitCodeProcess(proc.Handle,out uint code),"exit_unknown","无法读取最终退出码");
            Summary["exit_code"]="0x"+code.ToString("x8");
            Summary["exit"]=code==0?"clean":"abnormal";
        }else Summary["exit"]="still_running";
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    static string ActiveRecord=>Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),"SwJob","active-session.json");
    public static bool Listed(int pid,string birth){
        foreach(var p in Process.GetProcessesByName("SLDWORKS")){
            using(p){
                if(p.Id!=pid)continue;
                try{return p.StartTime.ToUniversalTime().ToString("o")==birth&&!p.WaitForExit(0);}
                catch{return true;}
            }
        }
        return false;
    }
    public static void EnsureVacant(){
        if(!File.Exists(ActiveRecord))return;
        var record=Read(ActiveRecord);
        Check(!Listed(record.I("pid"),record.S("born")),"pending_process","先前会话仍未结束 "+record.I("pid")+"，请检查 "+record.S("attempt"));
    }
    void Reserve(){
        Directory.CreateDirectory(Path.GetDirectoryName(ActiveRecord));
        Write(ActiveRecord,new{pid=proc.Id,born=Summary["born_utc"],attempt});
    }
    List<object> Events(){
        var hits=new List<object>();
        try{
            var start=proc.StartTime.AddSeconds(-1);
            using(var log=new EventLog("Application")){
                int last=log.Entries.Count-1;
                for(int n=last;n>=0&&n>last-1000;n--){
                    var item=log.Entries[n];if(item.TimeGenerated<start)break;
                    if((item.InstanceId&0xffff)!=1000)continue;
                    string[] v=item.ReplacementStrings;
                    if(v.Length<=8||!CI.Equals(v[0],"sldworks.exe"))continue;
                    if(v[8]!=proc.Id.ToString()&&!(v[8].StartsWith("0x")&&Convert.ToInt32(v[8].Substring(2),16)==proc.Id))continue;
                    hits.Add(new{time=item.TimeGenerated.ToString("o"),id=item.Index,module=v[3],exception=v[6]});
                }
            }
            Summary["event_check"]="read";
        }catch(Exception e){Summary["event_check"]=e.Message;}
        return hits;
    }
}
}
