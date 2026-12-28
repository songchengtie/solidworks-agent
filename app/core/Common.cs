using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using D = System.Collections.Generic.Dictionary<string,object>;
[assembly:AssemblyVersion("1.0.0.0")]
[assembly:ComVisible(false)]
namespace SwJob {
public sealed class JobError : Exception {
    public readonly string Code;
    public JobError(string code, string text) : base(text) { Code=code; }
}
public static class Util {
    public const string Version = "1.0.0";
    public const string RepoUrl = "https://github.com/songchengtie/solidworks-agent";
    public const string IssueUrl = "https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md";
    public const string PrUrl = "https://github.com/songchengtie/solidworks-agent/compare";
    static readonly HashSet<string> RoutineErrorCodes = new HashSet<string>(new[]{
        "assembly_mates_required","assembly_all_fixed","assembly_disconnected",
        "usage","bad_id","bad_schema","bad_engine","bad_batch","unsupported_operation","missing_file",
        "unsafe_name","invalid_field","unknown_field","invalid_number","invalid_vector","invalid_json",
        "no_change","duplicate_dimension","duplicate_output","duplicate_target","duplicate_component",
        "duplicate_stock","count_contract","installation_claim","rotation","id_conflict","not_found",
        "not_ready","cancelled","dev_fast_busy","disk_full","source_changed","work_changed",
        "request_changed","output_changed","record_changed","bad_scope","bad_features","bad_cases",
        "bad_fit","bad_turn","turn_method","pattern_source","pattern_carrier","pattern_shaft",
        "pattern_recipe","stock_hash","stock_grip","stock_head","stock_identity","replace_removed",
        "state_conflict","no_step","unknown_topic","not_installed","overlapping_circles","link",
        "attempt_exists","invalid_attempt","missing_dependency","ambiguous_dependency","bad_base_trace",
        "bad_unit","bad_count","invalid_cylinders","bad_expect","toolbox_configuration","missing_reference_config"
    }, CI);
    public static bool ShouldSuggestFeedback(string state, D err){
        if(Env("SWJOB_NO_FEEDBACK_HINT")=="1")return false;
        if(state=="needs_review")return true;
        if(state!="failed"&&state!="rejected")return false;
        string code=err?.V("code") as string ?? "";
        if(String.IsNullOrEmpty(code))return true;
        return !RoutineErrorCodes.Contains(code);
    }
    public static D FeedbackHint(string jobId, string state, D err){
        if(!ShouldSuggestFeedback(state, err))return null;
        string cmd=String.IsNullOrEmpty(jobId)?"swjob.cmd feedback":"swjob.cmd feedback --job "+jobId;
        return new D{
            {"action","report_issue_or_pr"},
            {"repo","songchengtie/solidworks-agent"},
            {"issue_url",IssueUrl},
            {"pr_url",PrUrl},
            {"helper_command",cmd},
            {"message","如确认为脚手架缺陷或环境兼容问题，可运行 "+cmd+" 生成脱敏草稿并提交 Issue；若已在本地修复，欢迎提交 PR（提交前请核对脱敏内容并确认，勿附涉密模型）。"}
        };
    }
    public static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
    public static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    public const int ToolboxDefaultSearch=(int)SolidWorks.Interop.swconst.swUserPreferenceToggle_e.swUseFolderAsDefaultSearchLocation;
    public static readonly int[] Options={10,119,372,ToolboxDefaultSearch};
    public static string Env(string name) => Environment.GetEnvironmentVariable(name);
    // Development can opt into a short feedback loop without changing the
    // production default. The profile only removes queue waiting and the
    // independent cold-reopen pass. Copy isolation, process ownership and
    // normal SolidWorks cleanup remain active in both profiles.
    public static bool DevFast => Env("SWJOB_PROFILE")=="dev-fast" || Env("SWJOB_DEV_FAST")=="1";
    public static string Profile => DevFast ? "dev-fast" : "production";
    public static string Home => Path.GetFullPath(Env("SWJOB_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SwJob"));
    public static string LegacyLock => Path.GetFullPath(Env("SWLIB_LOCK_FILE") ?? Path.Combine(Home,".sw_lock"));
    public static string SwExe(){
        var key=(string)Registry.ClassesRoot.OpenSubKey(@"SldWorks.Application.32\CLSID")?.GetValue("");
        string cmd=(string)Registry.ClassesRoot.OpenSubKey(@"CLSID\"+key+@"\LocalServer32")?.GetValue("");
        Check(cmd!=null && cmd.IndexOf(".exe",StringComparison.OrdinalIgnoreCase)>0,"not_installed","SolidWorks 2024 未注册");
        return new FileInfo(cmd.Substring(0,cmd.IndexOf(".exe",StringComparison.OrdinalIgnoreCase)+4).Trim('"')).FullName;
    }
    public static void Bootstrap(){
        AppDomain.CurrentDomain.AssemblyResolve += (sender,args)=>{
            var name=new AssemblyName(args.Name).Name;
            if(!new[]{"SolidWorks.Interop.sldworks","SolidWorks.Interop.swconst","SolidWorks.Interop.swpublished"}.Contains(name,CI))return null;
            return Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(SwExe()),"api","redist",name+".dll"));
        };
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
    }
    public static string Now() => DateTimeOffset.Now.ToString("o");
    public static void Check(bool ok,string code,string info){ if(!ok)throw new JobError(code,info); }
    public static D Err(Exception e) => new D{{"code",(e as JobError)?.Code ?? (e is COMException ? "com_error" : e.GetType().Name)},{"message",e.Message},{"hresult","0x"+e.HResult.ToString("x8")}};
    public static string Sha(byte[] b){using(var h=SHA256.Create())return Hex(h.ComputeHash(b));}
    public static string FileHash(string p){using(var h=new SHA256Cng())using(var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,131072,FileOptions.SequentialScan)) return Hex(h.ComputeHash(f));}
    public static string Hex(byte[] h)=>BitConverter.ToString(h).Replace("-","").ToLowerInvariant();
    public static JavaScriptSerializer Serializer()=>new JavaScriptSerializer{ MaxJsonLength=256*1024*1024,RecursionLimit=120 };
    public static string Json(object obj)=>Serializer().Serialize(obj);
    public static D Parse(string json)=>Serializer().DeserializeObject(json) as D ?? throw new JobError("invalid_json","输入须为 JSON 对象");
    // A reader using FileShare.Read (including some Python and PowerShell readers) can
    // briefly block ReplaceFile. Only retry file sharing, never a model/API operation.
    static T ShareRetry<T>(Func<T> once){
        for(int n=0;;n++){
            try{return once();}
            catch(Exception e)when(n<7&&(e is IOException||e is UnauthorizedAccessException)&&
                    ((e.HResult&65535)==5||(e.HResult&65535)==32||(e.HResult&65535)==33)){
                System.Threading.Thread.Sleep(Math.Min(100,5<<n));
            }
        }
    }
    public static string ReadText(string file)=>ShareRetry(()=>{
        using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var r=new StreamReader(f,Utf,true))return r.ReadToEnd();
    });
    public static D Read(string file)=>Parse(ReadText(file));
    public static void Write(string path,object o){
        string tmp=path+".tmp."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(tmp,Json(o),Utf);
            if(File.Exists(path))ShareRetry(()=>{File.Replace(tmp,path,null);return true;});
            else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static object V(this D d,string k,object fallback=null)=>d.TryGetValue(k,out object v)?v:fallback;
    public static string S(this D d,string k,string fallback=null){
        object v=d.V(k,fallback);
        if(v is string s && (s.Length>0||fallback==""))return s;
        throw new JobError("invalid_field","缺少非空文本或类型错误 "+k);
    }
    public static bool B(this D d,string k,bool f=false)=>d.V(k,f) is bool b?b:throw new JobError("invalid_field",k+" 须为布尔值");
    public static double Num(object x,string name){
        Check(x is double||x is int||x is long||x is decimal,"invalid_number",name+" 必须是数字");
        double n=Convert.ToDouble(x);
        Check(!double.IsNaN(n)&&!double.IsInfinity(n),"invalid_number",name);
        return n;
    }
    public static double N(this D d,string k,double? f=null)=>Num(d.V(k,f),k);
    public static int I(this D d,string k,int? f=null){double n=d.N(k,f);Check(n==Math.Truncate(n)&&n>=int.MinValue&&n<=int.MaxValue,"invalid_number",k);return (int)n;}
    public static D Obj(this D d,string k)=>d.V(k) as D ?? throw new JobError("invalid_field",k+" 必须为对象");
    public static object[] Arr(this D d,string k,bool optional=false){
        if(optional&&!d.ContainsKey(k))return Array.Empty<object>();
        object value=d.V(k);
        if(value is object[] array)return array;
        // The worker bridge can materialize JSON arrays as ArrayList.  Accept
        // any non-string enumerable while keeping scalars and dictionaries out.
        if(value is IEnumerable enumerable && value is not string && value is not D)
            return enumerable.Cast<object>().ToArray();
        throw new JobError("invalid_field",k+" 必须为数组");
    }
    public static D[] Items(this D d,string k,bool optional=false)=>d.Arr(k,optional).Select(v=>v as D??throw new JobError("invalid_field",k+" 的元素必须为对象")).ToArray();
    public static double[] Vec(this D d,string k,int len=3){
        var v=d.Arr(k).Select(x=>Num(x,k)).ToArray(); Check(v.Length==len,"invalid_vector",k+" 需要 "+len+" 个数");return v;
    }
    public static void Only(this D d,string names){
        var fields=names.Split(' ');
        foreach(string k in d.Keys) Check(fields.Contains(k),"unknown_field","无法识别的字段 "+k);
    }
    public static object[] Values(object o)=>o==null?Array.Empty<object>():((IEnumerable)o).Cast<object>().ToArray();
    public static string[] Strings(object o)=>Values(o).Select(x=>x as string??throw new JobError("unexpected_type","期望字符串数组")).ToArray();
    public static double[] Numbers(object o)=>Values(o).Select(x=>Num(x,"COM 数组")).ToArray();
    public static bool Same(string a,string b)=>CI.Equals(Path.GetFullPath(a),Path.GetFullPath(b));
    public static bool UnderDir(string path,string root){
        if(String.IsNullOrEmpty(path))return false;
        string full=Path.GetFullPath(path),r=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        return full.StartsWith(r+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    public static string Base(string file){
        Check(!String.IsNullOrWhiteSpace(file)&&file==Path.GetFileName(file)&&file.IndexOfAny(Path.GetInvalidFileNameChars())<0
              &&file.Trim()==file&&!file.EndsWith(".")&&file!="."&&file!="..","unsafe_name","必须为单层文件名 "+file);
        return file;
    }
    public static string RelPath(string file){
        Check(!String.IsNullOrWhiteSpace(file)&&!Path.IsPathRooted(file),"unsafe_name","必须为相对路径 "+file);
        var parts=file.Replace('\\','/').Split('/');
        Check(parts.Length>0&&parts.All(s=>s.Length>0),"unsafe_name","路径含空段 "+file);
        for(int i=0;i<parts.Length;i++)Base(parts[i]);
        return String.Join("/",parts);
    }
    public static bool Cad(string name)=>new[]{".sldasm",".sldprt",".slddrw",".stp",".step",".x_t",".x_b"}.Contains(Path.GetExtension(name),CI)&&!name.StartsWith("~$");
    static readonly HashSet<string> SkipDirs=new HashSet<string>(new[]{".git",".orca","__pycache__","tmp",".ruff_cache"},CI);
    public static string[] Models(string folder){
        var list=new List<string>();
        void WalkDir(string dir){
            foreach(var f in Directory.GetFiles(dir))if(Cad(Path.GetFileName(f)))list.Add(f);
            foreach(var sub in Directory.GetDirectories(dir)){
                string name=Path.GetFileName(sub);
                if(SkipDirs.Contains(name))continue;
                if((File.GetAttributes(sub)&FileAttributes.ReparsePoint)!=0)continue;
                WalkDir(sub);
            }
        }
        WalkDir(folder);
        string root=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        return list.OrderBy(p=>Path.GetFullPath(p).Substring(root.Length).Replace('\\','/'),CI).ToArray();
    }
    public static SortedDictionary<string,string> Inventory(string folder){
        var hashes=new SortedDictionary<string,string>(CI);
        string root=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        foreach(var f in Models(folder)){
            Check((File.GetAttributes(f)&FileAttributes.ReparsePoint)==0,"link","不允许模型链接 "+f);
            string rel=RelPath(Path.GetFullPath(f).Substring(root.Length));
            hashes.Add(rel,FileHash(f));
        }
        return hashes;
    }
}
}
