using System;
using System.Runtime.InteropServices;
using System.Threading;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
[ComImport,Guid("00000016-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IOleCallFilter {
    [PreserveSig] int HandleInComingCall(int type,IntPtr caller,uint ticks,IntPtr info);
    [PreserveSig] int RetryRejectedCall(IntPtr target,uint ticks,int reason);
    [PreserveSig] int MessagePending(IntPtr target,uint ticks,int pending);
}
// Lives on the CLI STA only. No resubmission after a lost RPC result, timeout or application error.
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
sealed class BusyFilter:IOleCallFilter,IDisposable {
    [DllImport("ole32.dll")]
    static extern int CoRegisterMessageFilter(IOleCallFilter filter,out IOleCallFilter previous);
    readonly IOleCallFilter prior;
    public readonly D Info=new D{{"deferred",0},{"refused",0}};
    public BusyFilter(){
        Check(System.Windows.Forms.Application.OleRequired()==ApartmentState.STA,"wrong_thread","需要 STA");
        int hr=CoRegisterMessageFilter(this,out prior);
        Check(hr==0,"com_filter","无法注册 COM 消息筛选器 "+hr);
    }
    public int HandleInComingCall(int type,IntPtr caller,uint ticks,IntPtr data)=>0;
    public int MessagePending(IntPtr target,uint ticks,int pending)=>2;
    public int RetryRejectedCall(IntPtr target,uint ticks,int reason){
        // SERVERCALL_RETRYLATER means the server explicitly deferred the incoming call.
        if(reason==2&&ticks<10000){
            Info["deferred"]=Info.I("deferred")+1;
            return ticks<1000?150:400;
        }
        Info["refused"]=Info.I("refused")+1;return -1;
    }
    public void Dispose(){
        int hr=CoRegisterMessageFilter(prior,out var _);
        Check(hr==0,"com_filter","COM 消息筛选器未恢复 "+hr);
    }
}
}
