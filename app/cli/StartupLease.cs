using System;
using System.Diagnostics;
using System.IO;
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
