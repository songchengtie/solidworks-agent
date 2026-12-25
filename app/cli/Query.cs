using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
// Search recorded results only. A query never launches SW or resolves a CAD reference.
static partial class Program {
    const string Topics="steps files instances mates interfaces placements sketches dimensions trials references features controls external impact patterns issues findings probes fits stock reuse reopen";
    const string QueryUsage="query ID ["+Topics+"] [--step N] [--file NAME] [--config NAME] [--feature NAME] [--dimension NAME] [--match TEXT] [--offset N] [--limit 1..100] [--rehash] [--current]";
    static object Query(string[] args){
        string root=Job(args[1]);
        var s=Status(root);
        Check(s.S("state")=="succeeded","not_ready","只查询已完成任务，当前状态 "+s.S("state"));
        string dir=Path.Combine(root,"attempt-"+s.I("number").ToString("000"));
        Check(Same(dir,s.S("attempt"))&&Same(Path.Combine(dir,"work"),s.S("work")),"invalid_attempt",dir);
        string topic=args.Length>2&&!args[2].StartsWith("--")?args[2]:"steps";
        Check(Topics.Split(' ').Contains(topic),"unknown_topic",QueryUsage);
        int offset=0,limit=12,step=0;
        string needle="",onlyFile="",onlyConfig="",onlyFeature="",onlyDimension="";
        bool rehash=false,current=false;
        var seen=new HashSet<string>();
        for(int i=args.Length>2&&!args[2].StartsWith("--")?3:2;i<args.Length;i++){
            string key=args[i];
            Check(seen.Add(key),"usage",QueryUsage);
            if(key=="--rehash"){rehash=true;continue;}
            if(key=="--current"){current=true;continue;}
            Check(++i<args.Length,"usage",QueryUsage);
            if(key=="--match"){needle=args[i];continue;}
            if(key=="--file"){onlyFile=Base(args[i]);continue;}
            if(key=="--config"||key=="--feature"||key=="--dimension"){
                Check(!String.IsNullOrWhiteSpace(args[i]),"usage",QueryUsage);
                if(key=="--config")onlyConfig=args[i];else if(key=="--feature")onlyFeature=args[i];else onlyDimension=args[i];
                continue;
            }
            Check(Int32.TryParse(args[i],out int value)&&value>=0,"usage",QueryUsage);
            if(key=="--step"&&value>0)step=value;
            else if(key=="--offset")offset=value;
            else if(key=="--limit"&&value>=1&&value<=100)limit=value;
            else throw new JobError("usage",QueryUsage);
        }
        var hashes=s.V("record_hashes") as D;
        if(hashes==null&&s.B("saved"))hashes=Read(Path.Combine(dir,"saved.json")).Obj("proofs");
        var unknown=new List<string>();
        int verified=0;
        string Record(string name){
            string path=name.StartsWith("verify/",StringComparison.Ordinal)?Path.Combine(dir,"verify",Base(name.Substring(7))):Path.Combine(dir,Base(name));
            string body=ReadText(path);
            if(hashes!=null&&hashes.ContainsKey(name)){
                Check(Sha(Utf.GetBytes(body))==hashes.S(name),"record_changed","记录摘要已变化 "+name);
                verified++;
            }else{
                Check(!s.ContainsKey("record_hashes"),"record_missing","缺少记录摘要 "+name);
                unknown.Add(name);
            }
            return body;
        }
        Check(onlyFeature==""||new[]{"features","sketches","dimensions","controls","trials","external","impact","patterns","mates","findings"}.Contains(topic),"usage","该主题不能按特征筛选");
        Check(onlyDimension==""||new[]{"dimensions","controls","trials","impact"}.Contains(topic),"usage","该主题不能按尺寸筛选");
        int fileCount=0,sourceCount=0;
        if(current){
            var request=Parse(Record("request.json"));
            var expected=Parse(Record("input.json"));
            Check(hashes!=null&&hashes.ContainsKey("request.json")&&hashes.ContainsKey("input.json"),"unsealed_input","旧存档未封存输入");
            string path=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(s.S("plan")),request.S("source")));
            Check(Directory.Exists(path),"source_missing",path);
            var source=Inventory(path);
            Check(source.Count==expected.Count&&source.All(k=>CI.Equals(expected.V(k.Key) as string,k.Value)),"source_changed","当前输入与任务存档不同，请换新任务号重新测量");
            sourceCount=source.Count;
        }
        if(rehash){
            var actual=Inventory(Path.Combine(dir,"work"));
            var output=Parse(Record("output.json"));
            Check(actual.Count==output.Count&&actual.All(k=>output.S(k.Key)==k.Value),"output_changed","工作文件不再匹配存档");
            fileCount=actual.Count;
        }
        int matches=0;
        var rows=new List<D>();
        var covered=new List<int>();
        var scopes=new List<object>();
        var items=Values(Serializer().DeserializeObject(Record("steps.json"))).Cast<D>().ToArray();
        D[] reopen=null;
        if(topic=="reopen"&&s.S("verification","")=="verified"&&hashes?.ContainsKey("verify/steps.json")==true)
            reopen=Values(Serializer().DeserializeObject(Record("verify/steps.json"))).Cast<D>().ToArray();
        Check(step==0||items.Any(row=>row.I("step")==step),"no_step","步骤编号不存在");
        foreach(var item in items){
            int n=item.I("step");
            if(step!=0&&n!=step)continue;
            string op=item.S("op"),file=item.V("file") as string;
            void Filtered(string label,object data,string cfg,string feature){
                if(onlyFile!=""&&!CI.Equals(onlyFile,file))return;
                if(onlyConfig!=""&&onlyConfig!=cfg)return;
                if(onlyFeature!=""&&!CI.Equals(onlyFeature,feature)&&
                    !(topic=="impact"&&data is D detail&&Strings(detail.V("parent_sketches")).Contains(onlyFeature,CI)))return;
                if(onlyDimension!=""&&(topic=="impact"?!(data is D b&&b.Items("controls",true).Any(c=>CI.Equals(c.S("name"),onlyDimension))):
                    !CI.Equals(onlyDimension,label)))return;
                var row=new D{{"step",n},{"op",op},{"file",file},{"name",label},{"data",data}};
                if(needle!=""&&Json(row).IndexOf(needle,StringComparison.OrdinalIgnoreCase)<0)return;
                if(matches++>=offset&&rows.Count<limit)rows.Add(row);
            }
            void Emit(string label,object data){
                string cfg=null,feature=null;
                if(onlyConfig!=""||onlyFeature!=""){
                    var dict=data as D??Parse(Json(data));
                    cfg=dict.V("config") as string;
                    if(topic=="mates"||topic=="sketches")feature=label;
                    if(new[]{"dimensions","controls","trials"}.Contains(topic)&&label.Contains("@"))feature=label.Substring(label.IndexOf('@')+1);
                }
                Filtered(label,data,cfg,feature);
            }
            if(topic=="steps"){covered.Add(n);Emit(file??op,item.Obj("result"));continue;}
            if(topic=="reopen"){
                var checkedStep=reopen?.SingleOrDefault(x=>x.I("step")==n);
                if(checkedStep==null)continue;
                var report=Parse(Record("verify/checked-"+n+".json"));
                var summary=checkedStep.Obj("result");
                var test=(report.V("test") as D)?.V("summary");
                string cfg=summary.V("config") as string??(report.V("actual") as D)?.V("config") as string;
                covered.Add(n);
                Filtered(file,new{config=cfg,result=summary,test,elapsed_ms=checkedStep.I("total_ms")},cfg,null);
                continue;
            }
            if(op=="pattern"&&new[]{"patterns","fits","probes"}.Contains(topic)){
                var v=Parse(Record(ReportName(op,n)));
                if(topic=="probes"&&!v.ContainsKey("test"))continue;
                covered.Add(n);
                PatternRows(topic,v,Parse(Record("request.json")).Items("steps")[n-1],Filtered);
                continue;
            }
            if(op=="stock"&&topic=="stock"){
                var v=Parse(Record(ReportName(op,n)));
                covered.Add(n);
                foreach(var entry in v.Items("items")){
                    file=entry.Obj("entry").S("file");Filtered(file,entry,entry.Obj("entry").S("config"),null);
                }
                continue;
            }
            if(op=="assembly"&&topic=="reuse"){
                var v=Parse(Record(ReportName(op,n)));
                if(!v.ContainsKey("reuse"))continue;
                covered.Add(n);
                foreach(var entry in v.Items("reuse")){
                    file=entry.Obj("entry").S("file");Filtered(entry.S("instance"),entry,entry.Obj("entry").S("config"),null);
                }
                continue;
            }
            if(op=="turn"&&topic=="probes"){
                var v=Parse(Record(ReportName(op,n)));
                covered.Add(n);
                foreach(var test in v.Items("cases"))Emit(test.S("name"),test.Obj("summary"));
                continue;
            }
            if(op=="probe"&&(topic=="probes"||topic=="fits")){
                var v=Parse(Record(ReportName(op,n)));
                covered.Add(n);
                foreach(var test in v.Items("cases")){
                    if(topic=="probes")Emit(test.S("name"),test.Obj("summary"));
                    else foreach(var fit in test.Items("fits"))Emit(test.S("name"),new{config=v.S("config"),fit});
                }
                continue;
            }
            if(op=="trace"){
                var result=item.Obj("result");
                if(!TraceCovers(topic,result))continue;
                var v=Parse(Record(ReportName(op,n)));
                int links=topic=="impact"?JoinControls(items,n,v,Record):0;
                if(topic=="impact"&&onlyDimension!=""&&!v.Obj("context").Items("impact").Any(b=>
                        (onlyFile==""||CI.Equals(b.S("file"),onlyFile))&&(onlyConfig==""||b.S("config")==onlyConfig)&&
                        b.Items("controls",true).Any(c=>CI.Equals(c.S("name"),onlyDimension))))continue;
                covered.Add(n);
                scopes.Add(new{step=n,root=file,config=v.S("config"),diagnostic=v.B("diagnostic"),rebuilt=v.B("rebuilt"),
                    selection=v.Obj("scopes"),totals=v.Obj("totals"),measured_links=links});
                TraceRows(topic,v,(path,label,data,config,feature)=>{file=path;Filtered(label,data,config,feature);});
                continue;
            }
            if(op=="dependencies"&&topic=="references"){
                covered.Add(n);
                foreach(D doc in Values(Serializer().DeserializeObject(Record(ReportName(op,n))))){
                    file=doc.S("file");
                    foreach(var link in doc.Items("links"))Emit(link.S("name"),link);
                }
                continue;
            }
            if(op=="inspect"&&new[]{"files","instances","mates","sketches"}.Contains(topic)){
                var v=Parse(Record(ReportName(op,n)));
                if(!v.B("tree"))continue;
                covered.Add(n);
                if(topic=="instances")foreach(var x in v.Items("instances").OrderBy(z=>z.S("name"),CI)){
                    file=x.V("file") as string??(onlyFile==""?item.V("file") as string:null);Emit(x.S("name"),x);
                }
                else foreach(var doc in v.Items("records")){
                    file=doc.S("file");var config=doc.S("config");
                    if(topic=="files")Emit(file,new{config,features=doc.I("features"),sketches=doc.Arr("sketches").Length,
                        mates=doc.Arr("mates").Length,errors=doc.Arr("errors").Length,mate_errors=doc.Arr("mate_errors").Length,
                        dependencies=doc.Arr("dependencies")});
                    if(topic=="mates")foreach(string k in Strings(doc.Arr("mates")))Emit(k,new{config});
                    if(topic=="sketches")foreach(var x in doc.Items("sketches"))Emit(x.S("name"),new{config,sketch=x});
                }
            }else if((op=="part"||op=="build_part")&&new[]{"dimensions","trials","controls","sketches","files"}.Contains(topic)){
                var v=Parse(Record(ReportName(op,n)));
                var final=v.Obj("final");string config=final.S("config");
                if(topic=="controls"&&v.Arr("runs").Length==0)continue;
                covered.Add(n);
                if(topic=="dimensions")foreach(var pair in final.Obj("dims").OrderBy(x=>x.Key,CI)){
                    var value=Numbers(pair.Value);
                    var units=final.V("units") as D;
                    Emit(pair.Key,new{config,driven_state=(int)value[0],driving=value[0]==2,value=value[1],unit=units?.V(pair.Key,"unknown")??"unknown"});
                }
                if(topic=="sketches")foreach(var x in final.Items("sketch_data"))Emit(x.S("name"),new{config,sketch=x});
                if(topic=="trials")foreach(var x in v.Items("runs"))Emit(x.Obj("trial").S("name"),
                    new{config,trial=x.Obj("trial"),delta=x.V("delta"),restored=x.B("restored")});
                if(topic=="controls")foreach(var x in v.Items("runs"))Emit(x.Obj("trial").S("name"),ControlChange(config,x));
                if(topic=="files")Emit(file,new{config,dimensions=final.I("dimensions"),sketches=final.I("sketches"),
                    bodies=final.I("bodies"),box=final.Arr("box"),volume_mm3=final.N("volume"),kg=final.N("kg")});
            }else if((op=="assembly"||op=="reassemble")&&new[]{"instances","mates","interfaces","placements","files"}.Contains(topic)){
                var v=Parse(Record(ReportName(op,n)));
                if((topic=="interfaces"||topic=="placements")&&!v.ContainsKey(topic))continue;
                covered.Add(n);
                if(topic=="instances")foreach(var pair in v.Obj("expected").OrderBy(x=>x.Key,CI)){
                    file=((D)pair.Value).S("file");Emit(pair.Key,pair.Value);
                }
                if(topic=="mates")foreach(var name in Strings(v.Arr("names")))Emit(name,new{config=v.V("config")});
                if(topic=="interfaces")foreach(var x in v.Items("interfaces"))Emit(x.S("mate"),x);
                if(topic=="placements")foreach(var x in v.Items("placements"))Emit(x.S("instance"),x);
                if(topic=="files")Emit(file,new{config=v.V("config"),components=v.Obj("expected").Count,mates=v.Arr("names").Length});
            }
        }
        return new{id=s.S("id"),attempt=s.I("number"),source="recorded_results",topic,match=needle,covered_steps=covered,
            offset,total=matches,returned=rows.Count,next_offset=(long)offset+rows.Count<matches?(int?)(offset+rows.Count):null,
            checked_records=verified,unsealed_records=unknown,checked_files=rehash?(int?)fileCount:null,
            checked_inputs=current?(int?)sourceCount:null,coverage=covered.Count>0?"recorded":"not_recorded",scopes,
            filters=new{file=onlyFile,config=onlyConfig,feature=onlyFeature,dimension=onlyDimension},mechanical_audit=s.S("mechanical_audit","not_run"),rows};
    }
}
}
