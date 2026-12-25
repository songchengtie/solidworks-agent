using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SolidWorks.Interop.sldworks;
using static SwJob.Util;
namespace SwJob {
// One validated work request per private SW process. No arbitrary program or method in the request.
public sealed class Worker {
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    static int started;
    public void Execute(object app){
        string dir=Env("SWJOB_ATTEMPT");
        var me=Process.GetCurrentProcess();
        Check(!String.IsNullOrEmpty(dir)&&CI.Equals(me.ProcessName,"SLDWORKS")&&Interlocked.Exchange(ref started,1)==0,"out_of_scope","仅限 swjob 新建的单次会话");
        string result=Path.Combine(dir,"worker-result.json");
        var prev=CultureInfo.CurrentCulture;
        try{
            Bootstrap();
            string path=Path.Combine(dir,"request.json");
            string raw=File.ReadAllText(path,Utf);
            Check(Sha(Utf.GetBytes(raw))==Env("SWJOB_REQUEST_SHA"),"request_changed","任务清单已变化");
            Check(FileHash(typeof(Worker).Assembly.Location)==Env("SWJOB_WORKER_SHA"),"worker_changed","执行组件版本不一致");
            var ctx=new RunContext(dir,me.Id,Parse(raw));
            Check(ctx.Engine=="inproc","wrong_engine","请求执行器与当前进程不一致");
            var sw=(ISldWorks)app;
            Check(sw.GetProcessID()==me.Id,"wrong_pid","宏未在目标 SW 内运行");
            var frame=(IFrame)sw.Frame();
            uint ui=GetWindowThreadProcessId(new IntPtr(frame.GetHWndx64()),out uint pid);
            uint thread=GetCurrentThreadId();
            ctx.Report("worker.enter",new{pid,thread,ui});
            ctx.Save("managed-modules",AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetName().Name).OrderBy(a=>a).ToArray());
            Check(pid==me.Id && ui==thread && Thread.CurrentThread.GetApartmentState()==ApartmentState.STA,
                "not_ui_thread","执行入口没有运行在 SW 主线程");
            try{new Batch(sw,ctx).Run();}
            finally{Batch.DrainObjects();}
            Write(result,new{ok=true,pid,thread,ui});
        }catch(Exception e){
            Write(result,new{ok=false,pid=me.Id,error=Err(e)});
            File.WriteAllText(Path.Combine(dir,"worker-error.txt"),e.ToString(),Utf);
        }finally{CultureInfo.CurrentCulture=prev;}
    }
}
}
