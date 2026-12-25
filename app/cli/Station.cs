using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using static SwJob.Util;
namespace SwJob {
// Serialize even when two callers supply different cache roots or legacy lock locations.
sealed class Station:IDisposable {
    Mutex mutex;
    FileStream ticket;
    public readonly string Name;
    readonly bool fast;
    static string QueueRoot=>Path.Combine(Env("SWJOB_OFFLINE_ONLY")=="1"?Home:
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SwJob"),"queue");
    static bool IsWaiting(string path){
        // A ticket is valid only while another process still has it open exclusively.
        try{using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))return false;}
        catch(IOException e){return (e.HResult&65535)==32;}
        catch(UnauthorizedAccessException){return true;}
    }
    public static int Ahead(string name){
        if(!Directory.Exists(QueueRoot))return 0;
        return Directory.EnumerateFiles(QueueRoot,"*.wait").Select(Path.GetFileName)
            .Count(n=>n.Length==name.Length&&String.CompareOrdinal(n,name)<0&&IsWaiting(Path.Combine(QueueRoot,n)));
    }
    FileLease lease;
    bool held;
    public bool Abandoned {get;private set;}
    public Station(){
        fast=DevFast;
        if(fast){
            Name="dev-fast-"+Process.GetCurrentProcess().Id+"-"+DateTime.UtcNow.Ticks;
            return;
        }
        Directory.CreateDirectory(QueueRoot);
        Name=DateTime.UtcNow.Ticks.ToString("D19")+"-"+Guid.NewGuid().ToString("N")+".wait";
        ticket=new FileStream(Path.Combine(QueueRoot,Name),FileMode.CreateNew,FileAccess.ReadWrite,
            FileShare.None,4096,FileOptions.DeleteOnClose);
        using(var user=WindowsIdentity.GetCurrent())
            mutex=new Mutex(false,@"Local\SwJob-SW2024-"+user.User.Value+(Env("SWJOB_OFFLINE_ONLY")=="1"?"-offline":""));
    }
    public void Enter(string cancel){
        if(fast){
            Check(!File.Exists(cancel),"cancelled","已取消等待");
            // Do not wait behind a global lock in development. Refuse
            // immediately if another SW instance exists so a fast run cannot
            // silently collide with an interactive session.
            Check(Host.Pids().Length==0,"dev_fast_busy","开发快速模式要求没有其他 SolidWorks 进程");
            return;
        }
        Check(Directory.Exists(Path.GetDirectoryName(LegacyLock)),"missing_lock_dir",LegacyLock);
        for(;;){
            if(File.Exists(cancel))throw new JobError("cancelled","已取消等待");
            if(Ahead(Name)>0){Thread.Sleep(250);continue;}
            lease=FileLease.Try(LegacyLock);
            if(lease!=null){
                try{held=mutex.WaitOne(0);}
                catch(AbandonedMutexException){held=Abandoned=true;}
                if(held)return;
                lease.Dispose();lease=null;
            }
            Thread.Sleep(250);
        }
    }
    byte[] previous;
    string announced;
    DateTime lastWritten;
    static string Notice=>LegacyLock+".json";
    public string Announce(string id){
        if(fast)return "dev_fast_no_lock";
        if(!held||lease==null)return "no_lock";
        try{
            if(File.Exists(Notice)){
                var file=new FileInfo(Notice);
                if(file.Length>16384||(file.Attributes&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))!=0)return "not_metadata";
                var old=Read(Notice);
                if(!new[]{"pid","script","since"}.All(old.ContainsKey))return "not_metadata";
                previous=File.ReadAllBytes(Notice);lastWritten=file.LastWriteTimeUtc;
            }
            var record=new{pid=System.Diagnostics.Process.GetCurrentProcess().Id,script="swjob "+id,since=DateTime.Now.ToString("MM-dd HH:mm:ss")};
            Write(Notice,record);
            announced=Json(record);
            return "published";
        }catch(Exception){return "unavailable";}
    }
    void Withdraw(){
        if(announced==null)return;
        // Never change another owner's newer notice, or use this metadata to grant access.
        try{
            if(!File.Exists(Notice)||File.ReadAllText(Notice,Utf)!=announced)return;
            if(previous==null){File.Delete(Notice);return;}
            string tmp=Notice+".tmp."+Guid.NewGuid().ToString("N");
            try{
                File.WriteAllBytes(tmp,previous);
                File.Replace(tmp,Notice,null);
                File.SetLastWriteTimeUtc(Notice,lastWritten);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public void Dispose(){
        try{try{Withdraw();}finally{lease?.Dispose();}}
        finally{
            try{if(held)mutex.ReleaseMutex();}
            finally{mutex?.Dispose();ticket?.Dispose();}
        }
    }
}
}
