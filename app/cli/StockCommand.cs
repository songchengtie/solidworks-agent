using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    const string PickUsage="pick ID --head socket_cap --diameter MM --length MM --grip MM|none --config NAME --revision NAME [--file NAME]";
    static object Pick(string[] args){
        Check(args.Length>=14&&args.Length%2==0,"usage",PickUsage);
        var fields=new Dictionary<string,string>();
        for(int i=2;i<args.Length;i+=2){
            string key=args[i];
            Check(new[]{"--head","--diameter","--length","--grip","--config","--revision","--file"}.Contains(key)&&
                  !fields.ContainsKey(key)&&!String.IsNullOrWhiteSpace(args[i+1]),"usage",PickUsage);
            fields.Add(key,args[i+1]);
        }
        Check(new[]{"--head","--diameter","--length","--grip","--config","--revision"}.All(fields.ContainsKey),"usage",PickUsage);
        double Measure(string key){
            Check(double.TryParse(fields[key],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double v)&&v>0&&
                  !Double.IsInfinity(v),"usage",PickUsage);
            return v;
        }
        double dia=Measure("--diameter"),length=Measure("--length");
        bool nut=fields["--grip"]!="none";double grip=nut?Measure("--grip"):0;
        var selected=new List<D>();int offset=0;
        do{
            var request=new List<string>{"query",args[1],"stock","--limit","100","--offset",offset.ToString()};
            if(offset==0){request.Add("--current");request.Add("--rehash");}
            var page=Parse(Json(Query(request.ToArray())));
            Check(page.Arr("unsealed_records").Length==0&&page.Arr("covered_steps").Length>0,"no_stock","该任务没有已核实的标准件记录");
            foreach(var row in page.Items("rows")){
                var e=row.Obj("data").Obj("entry");
                if(e.S("head")==fields["--head"]&&e.N("diameter_mm")==dia&&e.N("length_mm")==length&&
                   e.S("config")==fields["--config"]&&e.S("revision")==fields["--revision"]&&
                   e.B("nut")==nut&&(!nut||e.N("grip_mm")==grip)&&
                   (!fields.TryGetValue("--file",out var name)||CI.Equals(name,e.S("file"))))selected.Add(e);
            }
            offset=page.V("next_offset")==null?-1:page.I("next_offset");
        }while(offset>=0);
        Check(selected.Count>0,"stock_not_found","未找到完全匹配的已测标准件，请核对夹厚、头型、版本和配置");
        Check(selected.Count==1,"stock_ambiguous","多份标准件同时命中，请指定 --file "+Json(selected.Select(x=>x.S("file")).Take(8)));
        var picked=selected.Single();
        return new{id=args[1],file=picked.S("file"),config=picked.S("config"),reuse=picked,
            verified="record_source_work_geometry",procurement="unverified"};
    }
}
}
