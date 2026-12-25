using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    delegate bool WindowReader(IntPtr hwnd,IntPtr user);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowReader proc,IntPtr user);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder result,int length);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder result,int length);
    static long Age(D record,string key){
        if(!DateTimeOffset.TryParse(record.S(key,""),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var stamp))return -1;
        return Math.Max(0,(long)(DateTimeOffset.Now-stamp).TotalMilliseconds);
    }
    // Read process data only. Even if a worker is blocked inside a COM method, status can be queried.
    static void Telemetry(D state){
        state["elapsed_live_ms"]=Terminal(state)?state.V("elapsed_ms"):Age(state,"started");
        if(state.S("state")=="queued"){
            state["queue_live_ms"]=Age(state,"at");
            if(state.ContainsKey("queue_ticket"))state["ahead"]=Station.Ahead(state.S("queue_ticket"));
        }
        if(state.V("progress") is D p)state["progress_age_ms"]=Age(p,"at");
        if(Terminal(state))return;
        var rec=state.V("reopen_session") as D??state.V("session") as D;
        if(rec==null||!rec.ContainsKey("sw_pid"))return;
        int target=rec.I("sw_pid");
        if(target<=0||Numbers(rec.V("existing")).Contains((double)target))return;
        try{
            using(var process=Process.GetProcessesByName("SLDWORKS").FirstOrDefault(x=>x.Id==target)){
                if(process==null)return;
                if(!CI.Equals(process.ProcessName,"SLDWORKS")||process.StartTime.ToUniversalTime().ToString("o")!=rec.S("born_utc")||process.WaitForExit(0))return;
                var dialogs=new List<string>();
                bool scanned=EnumWindows((h,u)=>{
                    GetWindowThreadProcessId(h,out uint pid);
                    if(pid==target&&IsWindowVisible(h)){
                        var k=new StringBuilder(128);
                        GetClassName(h,k,k.Capacity);
                        if(k.ToString()=="#32770"){
                            var t=new StringBuilder(192);
                            GetWindowText(h,t,t.Capacity);dialogs.Add(t.ToString());
                        }
                    }
                    return true;
                },IntPtr.Zero);
                state["live"]=new{sw_pid=target,threads=process.Threads.Count,cpu_ms=(long)process.TotalProcessorTime.TotalMilliseconds,
                    private_mib=process.PrivateMemorySize64/1048576,scanned,visible_win32_dialogs=dialogs};
            }
        }catch(Exception e){state["probe_error"]=e.Message;}
    }
}
}
