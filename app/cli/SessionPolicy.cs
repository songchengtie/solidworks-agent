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
    void RestoreStartup(bool closing){
        if(!disconnected)return;
        int current=StartupValue();
        workaround[closing?"after_exit":"after_unload"]=current;
        if(current==0){
            using(var k=Registry.CurrentUser.OpenSubKey(IcanStartup,true)){
                Check(k!=null&&k.GetValueKind("")==RegistryValueKind.DWord,"restore_failed","无法验证 Ican 启动项类型");
                if(k.GetValue("") is int v&&v==0){k.SetValue("",1,RegistryValueKind.DWord);k.Flush();}
            }
        }
        int restored=StartupValue();
        workaround["restored"]=restored;
        C.Save("exit-policy",workaround);
        Check(restored==workaround.I("before"),"restore_failed","Ican 启动项未回到进入任务时的值");
    }
}
}
