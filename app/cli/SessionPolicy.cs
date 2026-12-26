using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
internal sealed partial class Host {
    // SW 2024 SP5.0 on this workstation. These are the ONLY add-in and startup bit covered.
    const string IcanGuid="{09a1056b-a871-4c51-9d1d-f20d5902b06b}";
    const string IcanStartup=@"Software\SolidWorks\AddinsStartup\"+IcanGuid;
    readonly D workaround=new D();
    bool disconnected;
    static int StartupValue(){
        using(var k=Registry.CurrentUser.OpenSubKey(IcanStartup))
            return k?.GetValue("") is int n?n:-1;
    }
    void SnapshotExitPolicy(){
        Summary["addin"]=workaround;
        workaround["guid"]=IcanGuid;
        workaround["before"]=StartupValue();
        workaround["action"]="unchanged";
    }
    void IsolateAddin(){
        if(skipIcan||workaround.I("before",-1)!=1||StartupValue()!=1||!Summary.S("revision").StartsWith("32.5."))return;
        string path=KnownIcan();if(path==null)return;
        Check(sw.GetProcessID()==proc.Id&&sw.GetDocumentCount()==0&&!proc.HasExited&&!(sw.Visible&&sw.UserControl),"takeover","启动后实例状态已改变");
        string digest=FileHash(path);
        C.Report("session.unload",Path.GetFileName(path));
        workaround["action"]="session_unload";
        workaround["sha256"]=digest;
        C.Save("exit-policy",workaround);
        disconnected=true;
        try { workaround["code"]=sw.UnloadAddIn(path); }
        finally { RestoreStartup(false); }
    }
    static void RestoreIcanBit(){
        using(var k=Registry.CurrentUser.OpenSubKey(IcanStartup,true)){
            Check(k!=null&&k.GetValueKind("")==RegistryValueKind.DWord,"restore_failed","无法验证 Ican 启动项类型");
            if(k.GetValue("") is int v&&v==0){k.SetValue("",1,RegistryValueKind.DWord);k.Flush();}
        }
    }
    void RestoreStartup(bool closing){
        int current=StartupValue();
        bool exited=closing&&Summary.B("exit_signalled");
        workaround[exited?"observed_at_exit":closing?"at_handoff":"after_unload"]=current;
        if(disconnected&&current==0)RestoreIcanBit();
        int restored=StartupValue();
        workaround["restored"]=restored;
        if(exited)workaround["after_exit"]=restored;
        else if(closing)workaround["pending_exit"]=true;
        C.Save("exit-policy",workaround);
        Check(restored==workaround.I("before"),"restore_failed",disconnected?
            "Ican 启动项未回到进入任务时的值":"Ican 启动项在会话中变化，脚手架未更改该设置");
        if(closing&&!exited)WatchDelayedExit();
    }
}
}
