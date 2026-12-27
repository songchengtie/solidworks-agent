using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using static SwJob.Util;
namespace SwJob {
internal sealed partial class Host {
    // The child owns the startup flag for a bounded interval. EOF (including parent death),
    // "release" or the timeout all run the same restore and readback path.
    static string KnownIcan(){
        if(Env("SWJOB_KEEP_ADDINS")=="1"||!FileVersionInfo.GetVersionInfo(SwExe()).FileVersion.StartsWith("32.5."))return null;
        string uri;
        using(var k=Registry.ClassesRoot.OpenSubKey(@"CLSID\"+IcanGuid+@"\InprocServer32"))uri=k?.GetValue("CodeBase") as string;
        if(!Uri.TryCreate(uri,UriKind.Absolute,out var file)||!file.IsFile||file.IsUnc||!File.Exists(file.LocalPath))return null;
        string path=file.LocalPath;
        return CI.Equals(Path.GetFileName(path),"Ican工具箱.dll")&&
               CI.Equals(FileHash(path),"c274bea87ad8ad3d9046b4f1f0675082e0993515614e8e022fd9ac25dac47505")?path:null;
    }
    public static int LeaseMain(){
        if(Env("SWJOB_START_HOLD")=="finish")return FinishStartup();
        Check(Console.IsInputRedirected&&Console.IsOutputRedirected&&Env("SWJOB_START_HOLD")=="once"&&KnownIcan()!=null,
            "bad_lease","不支持独立运行启动保护进程");
        using(var key=Registry.CurrentUser.OpenSubKey(IcanStartup,true)){
            Check(key!=null&&key.GetValueKind("")==RegistryValueKind.DWord&&StartupValue()==1,"lease_changed","启动设置发生变化，保持原样");
            try{
                key.SetValue("",0,RegistryValueKind.DWord);key.Flush();
                Check(StartupValue()==0,"lease_unavailable","启动项未暂时关闭");
                Console.WriteLine("ready");Console.Out.Flush();
                var read=Task.Run(()=>Console.ReadLine());
                return read.Wait(60000)&&read.Result=="release"?0:3;
            }finally{
                if(StartupValue()==0){key.SetValue("",1,RegistryValueKind.DWord);key.Flush();}
                Check(StartupValue()==1,"restore_failed","未恢复启动项");
            }
        }
    }
    // A retained instance may overwrite the startup bit during ExitApp, long
    // after the caller has received needs_review. Only observe our exact PID.
    void WatchDelayedExit(){
        if(!owned||!disconnected||workaround.I("before")!=1||!workaround.B("pending_exit")||
           Summary.B("exit_requested")||Values(Summary["existing"]).Length!=0||KnownIcan()==null)return;
        var start=new ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location,"--startup-lease"){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.EnvironmentVariables["SWJOB_START_HOLD"]="finish";
        start.EnvironmentVariables["SWJOB_EXIT_BIRTH"]=Summary.S("born_utc");
        using(var child=StartWorkerProcess(start))workaround["exit_observer_pid"]=child.Id;
    }
    static int FinishStartup(){
        var active=Read(ActiveRecord);
        int pid=active.I("pid");string born=active.S("born"),folder=active.S("attempt");
        Check(born==Env("SWJOB_EXIT_BIRTH")&&UnderDir(folder,Path.Combine(Home,"jobs"))&&KnownIcan()!=null,
            "bad_lease","无匹配的保留实例");
        var policy=Read(Path.Combine(folder,"exit-policy.json"));
        Check(policy.B("pending_exit")&&policy.I("before")==1&&policy.S("guid")==IcanGuid&&
            policy.S("sha256")==FileHash(KnownIcan()),"bad_lease","保留实例启动设置不匹配");
        int Finish(string outcome){
            Write(Path.Combine(folder,"exit-readback.json"),new{pid,born,outcome,at=Now(),value=StartupValue()});
            return outcome=="restored"||outcome=="unchanged"?0:3;
        }
        using(var worker=Process.GetProcessById(pid)){
            Check(CI.Equals(worker.ProcessName,"SLDWORKS")&&worker.StartTime.ToUniversalTime().ToString("o")==born&&
                CI.Equals(worker.MainModule.FileName,SwExe()),"bad_lease","保留实例身份已变化");
            return Finish(ReadBackAfterExit(worker.WaitForExit,
                ()=>Pids().Any(p=>p!=pid)||Read(ActiveRecord).S("born")!=born,StartupValue,RestoreIcanBit));
        }
    }
    static string ReadBackAfterExit(Func<int,bool> wait,Func<bool> changedOwner,Func<int> read,Action restore){
        // Stop on another SW, an earlier manual change, or ten minutes
        // without a shutdown. Only the short shutdown window can restore.
        for(int seconds=0;!wait(1000);seconds++){
            if(seconds>=599)return "pending";
            if(changedOwner())return "another_instance";
            if(read()!=1){
                if(!wait(3000))return "changed_while_active";
                break;
            }
        }
        if(changedOwner())return "another_instance";
        int current=read();
        if(current==1)return "unchanged";
        if(current!=0)return "manual_review";
        restore();
        return read()==1?"restored":"manual_review";
    }
    Process lease;
    Stopwatch held;
    bool skipIcan;
    void AcquireStartup(){
        if(!Plan.SkipKnownIcan||workaround.I("before",-1)!=1||KnownIcan()==null)return;
        var start=new ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location,"--startup-lease"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.EnvironmentVariables["SWJOB_START_HOLD"]="once";
        workaround["action"]="skip_startup";
        workaround["sha256"]=FileHash(KnownIcan());
        Write(Path.Combine(attempt,"exit-policy.json"),workaround);
        held=Stopwatch.StartNew();
        lease=Process.Start(start);
        var ready=lease.StandardOutput.ReadLineAsync();
        Check(ready.Wait(6000)&&ready.Result=="ready"&&StartupValue()==0,"lease_unavailable","没有取得启动项保护，未启动 SW");
        skipIcan=disconnected=true;
    }
    void ReleaseStartup(){
        if(lease==null)return;
        var child=lease;lease=null;
        using(child){
            try{
                if(!child.HasExited){
                    child.StandardInput.WriteLine("release");child.StandardInput.Close();
                }
            }finally{
                bool ended=child.WaitForExit(5000);
                workaround["held_ms"]=held.ElapsedMilliseconds;
                workaround["restored_at_start"]=StartupValue();
                if(ended)workaround["lease_exit"]=child.ExitCode;
                Write(Path.Combine(attempt,"exit-policy.json"),workaround);
                Check(ended&&StartupValue()==1&&child.ExitCode==0,"lease_failed","启动项保护超时或恢复未核实，任务已停止");
            }
        }
    }
}
}
