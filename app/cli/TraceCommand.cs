using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    const string TraceUsage="trace ID PATH [--config NAME] [--feature NAME ...] [--within ASSEMBLY] [--root-config NAME] [--trial DIM FROM TO mm|deg ...] [--mates] [--all-loaded] [--display] [--diagnostic] [--direct] [--plan]";
    // Persist the exact manifest for normal idempotency, cancellation and recovery.
    // A generated request cannot overwrite a manually prepared plan or the user's CAD.
    static Plan Generated(D data){
        string text=Json(data);
        string folder=Path.Combine(Home,"requests");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,Plan.IdCheck(data.S("id"))+"-"+Sha(Utf.GetBytes(text)).Substring(0,16)+".json");
        if(!File.Exists(path)){
            string tmp=path+".tmp."+Guid.NewGuid().ToString("N");
            try{
                File.WriteAllText(tmp,text,Utf);
                try{File.Move(tmp,path);}catch(IOException)when(File.Exists(path)){}
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        Check(ReadText(path)==text,"request_changed",path);
        return Plan.Load(path);
    }
    static int TraceCommand(string[] args){
        Check(args.Length>=3,"usage",TraceUsage);
        string id=Plan.IdCheck(args[1]),path=Path.GetFullPath(args[2]);
        string folder=Path.GetDirectoryName(path),part=Base(Path.GetFileName(path));
        var features=new List<string>();var options=new Dictionary<string,string>();
        var trials=new List<D>();
        string[] flags={"--all-loaded","--mates","--diagnostic","--display","--direct","--plan"};
        for(int i=3;i<args.Length;i++){
            string arg=args[i];
            Check(!options.ContainsKey(arg),"usage",TraceUsage);
            if(flags.Contains(arg)){options[arg]="true";continue;}
            if(arg=="--trial"){
                Check(i+4<args.Length,"usage",TraceUsage);
                string dimension=args[++i],from=args[++i],to=args[++i],unit=args[++i];
                Check(double.TryParse(from,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double a)
                    &&!double.IsInfinity(a)&&!double.IsNaN(a),"invalid_number",from);
                Check(double.TryParse(to,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double b)
                    &&!double.IsInfinity(b)&&!double.IsNaN(b),"invalid_number",to);
                Check((unit=="mm"||unit=="deg")&&dimension.Contains("@"),"usage",TraceUsage);
                trials.Add(new D{{"name",dimension},{"from",a},{"to",b},{"unit",unit}});
                continue;
            }
            Check(new[]{"--within","--config","--root-config","--feature"}.Contains(arg)&&
                ++i<args.Length&&!String.IsNullOrWhiteSpace(args[i])&&!args[i].StartsWith("--"),"usage",TraceUsage);
            if(arg=="--feature")features.Add(args[i]);else options[arg]=args[i];
        }
        bool Has(string option)=>options.ContainsKey("--"+option);
        string Opt(string key)=>Has(key)?options["--"+key]:"";
        bool within=Has("within"),all=Has("all-loaded");
        Check(!Has("root-config")||within,"usage","--root-config 与 --within 配合使用");
        Check(!all||(!within&&features.Count==0),"usage","--all-loaded 与定向查询互斥");
        Check(!within||!Has("display"),"usage","--display 仅支持直接打开的根文档");
        string root=part;
        if(within){
            string parent=Opt("within");
            if(parent==Path.GetFileName(parent))parent=Path.Combine(folder,parent);
            parent=Path.GetFullPath(parent);
            Check(Same(Path.GetDirectoryName(parent),folder)&&CI.Equals(Path.GetExtension(parent),".sldasm")
                 &&!Same(path,parent),"bad_scope","指定同一目录中包含该组件的装配");
            root=Base(Path.GetFileName(parent));
        }
        var step=new D{{"op","trace"},{"file",root},{"config",Opt(within?"root-config":"config")},
            {"diagnostic",Has("diagnostic")},{"display",Has("display")},{"mates",Has("mates")},{"all_loaded",all}};
        if(within||features.Count>0){
            var target=new D{{"file",part},{"config",Opt("config")},{"impact",within&&CI.Equals(Path.GetExtension(part),".sldprt")}};
            if(features.Count>0)target["features"]=features.ToArray();
            step["targets"]=new[]{target};
        }
        var steps=new List<D>();
        if(trials.Count>0){
            Check(CI.Equals(Path.GetExtension(part),".sldprt")&&Has("config")&&trials.Count<=100,
                "usage","--trial 需要原生零件与明确 --config，最多 100 项");
            steps.Add(new D{{"op","part"},{"file",part},{"config",Opt("config")},{"trials",trials}});
        }
        steps.Add(step);
        var p=Generated(new D{{"schema",1},{"id",id},{"units","mm-deg"},{"source",folder},
            {"engine",Has("direct")?"direct":Plan.DefaultEngine},{"steps",steps}});
        if(Has("plan"))return Print(p.Info());
        return Run(p,false);
    }
}
}
