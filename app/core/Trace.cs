using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void TracePlan(D s,HashSet<string> files){
        s.Only("op file config targets all_loaded diagnostic display mates rebuild base_trace base_trace_sha256");
        RequireDoc(s,files);s.S("config","");s.B("diagnostic");s.B("display");
        string rb=s.S("rebuild","full");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        bool assembly=CI.Equals(Path.GetExtension(s.S("file")),".sldasm");
        bool all=s.B("all_loaded");
        if(s.ContainsKey("base_trace_sha256"))
            Check(s.ContainsKey("base_trace"),"bad_base_trace","指定摘要时必须提供 base_trace");
        if(s.ContainsKey("base_trace")){
            string bt=s.S("base_trace");
            Check(assembly&&all&&Path.IsPathRooted(bt)&&bt.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&File.Exists(bt),
                "bad_base_trace","base_trace 必须是已存在的完整装配体 trace JSON 绝对路径");
            if(s.ContainsKey("base_trace_sha256"))
                Check(CI.Equals(FileHash(bt),s.S("base_trace_sha256")),"bad_base_trace","基线 trace 摘要变化");
        }
        Check(assembly||(!s.B("mates")&&!all),"bad_scope","mates 和 all_loaded 需要装配根文档");
        s.B("mates");
        var targets=s.Items("targets",true);
        Check(!s.ContainsKey("targets")||(!all&&targets.Length>0),"bad_scope","使用非空 targets 或 all_loaded 其中之一");
        Check(!s.B("display")||(!all&&targets.All(t=>CI.Equals(t.S("file"),s.S("file")))),
            "bad_scope","display 只读取根文档的显示尺寸，请单独对根文档取数");
        var seen=new HashSet<string>(CI);
        foreach(var t in targets){
            t.Only("file config features impact");
            RequireDoc(t,files);
            string name=t.S("file");t.S("config","");
            Check(seen.Add(name),"duplicate_target",name);
            Check(assembly||CI.Equals(s.S("file"),name),"bad_scope","零件不能包含其他文档 "+name);
            Check(!t.B("impact")||(assembly&&CI.Equals(Path.GetExtension(name),".sldprt")),"bad_scope","impact 需要装配内的零件");
            if(t.ContainsKey("features")){
                var keys=Strings(t.Arr("features"));
                Check(keys.Length>0&&keys.Length<=1000&&keys.All(x=>!String.IsNullOrWhiteSpace(x)&&x.Length<=255)
                     &&keys.Distinct(CI).Count()==keys.Length,"bad_features","特征使用不重复的精确名称");
            }
        }
    }
}
public sealed partial class Batch {
    // A trace is evidence, never a release gate. Read each referenced part configuration
    // under its real name. Changing an assembly configuration requires opening that root.
    sealed class TraceFile {
        public string file,config,owner,sha256,initial_config;
        public bool? config_rebuilt;
        public string[] configurations,requested;
        public int traversed;
        public bool assembly;
        public readonly List<D> features=new List<D>(),sketches=new List<D>(),dimensions=new List<D>(),
            references=new List<D>(),issues=new List<D>(),patterns=new List<D>();
        public object Summary()=>new{file,config,owner,sha256,assembly,initial_config,config_rebuilt,configurations,requested,traversed,
            features=features.Count,sketches=sketches.Count,undefined=sketches.Count(x=>x.I("status",-1)!=3),
            fixed_relations=sketches.Sum(x=>x.I("fixed",0)),dimensions=dimensions.Count,issues=issues.Count,
            errors=features.Count(x=>x.I("error",0)!=0&&!x.B("warning")),references=references.Count,patterns=patterns.Count};
        public void Issue(string scope,string reason,string detail){
            issues.Add(new D{{"scope",scope},{"reason",reason},{"detail",detail}});
        }
        public static TraceFile FromDict(D raw){
            var r=new TraceFile{
                file=raw.S("file"),config=raw.S("config",""),owner=raw.V("owner") as string,
                sha256=raw.S("sha256",""),initial_config=raw.S("initial_config",""),
                config_rebuilt=raw.V("config_rebuilt") is bool cb?(bool?)cb:null,
                configurations=Strings(raw.Arr("configurations",true)),
                requested=Strings(raw.Arr("requested",true)),
                traversed=raw.I("traversed",0),
                assembly=raw.B("assembly",false),
            };
            r.features.AddRange(raw.Items("features",true));
            r.sketches.AddRange(raw.Items("sketches",true));
            r.dimensions.AddRange(raw.Items("dimensions",true));
            r.references.AddRange(raw.Items("references",true));
            r.issues.AddRange(raw.Items("issues",true));
            r.patterns.AddRange(raw.Items("patterns",true));
            return r;
        }
    }
    // Suppression can legitimately be unknown in the trace. Do not use a
    // missing bool as false, or feed null into the strict cached.B reader.
    internal static bool HasMateCacheEvidence(D row){
        if(!(row.V("suppressed") is bool)||!(row.V("warning") is bool)||
           !(row.V("error") is int)||!(row.V("feature_id") is int))return false;
        var ends=row.Items("entities",true);
        return ends.Length>=2&&ends.All(e=>!String.IsNullOrEmpty(e.V("component") as string)&&
            !String.IsNullOrEmpty(e.V("file") as string)&&e.V("config") is string);
    }
    // Unchanged bytes cannot establish the geometry of an in-context part.
    // Missing external reference counts are not evidence of independence.
    internal static bool IndependentPartRecord(D row){
        foreach(string key in new[]{"issues","requested","references"})
            if(row.V(key)==null||row.Arr(key).Length!=0)return false;
        if(row.V("features")==null)return false;
        var features=row.Items("features");
        return features.Length>0&&features.All(x=>x.V("external_count") is int count&&count==0);
    }
    sealed class IncrementalBase {
        public string Path;
        public readonly Dictionary<string,D> Records=new Dictionary<string,D>(CI);
        public readonly Dictionary<string,string> FileSha=new Dictionary<string,string>(CI);
        public readonly HashSet<string> ContextParts=new HashSet<string>(CI);
        public readonly Dictionary<string,D> Instances=new Dictionary<string,D>(CI);
        public readonly Dictionary<string,List<D>> MatesByAsm=new Dictionary<string,List<D>>(CI);
        public int ReusedRecords,RereadRecords,ReusedMateAssemblies,RereadMateAssemblies;
        public static IncrementalBase Load(D step,string activeConfig){
            string path=step.S("base_trace","");
            if(String.IsNullOrWhiteSpace(path))return null;
            var raw=File.ReadAllBytes(path);
            if(step.ContainsKey("base_trace_sha256"))
                Check(CI.Equals(Sha(raw),step.S("base_trace_sha256")),"bad_base_trace","执行前基线 trace 摘要变化");
            var root=Parse(Utf.GetString(raw).TrimStart('\uFEFF'));
            Check(CI.Equals(RelPath(root.S("file")),RelPath(step.S("file")))&&root.S("config")==activeConfig
                  &&root.Obj("scopes").B("all_loaded")&&root.Obj("scopes").B("full_mates"),
                  "bad_base_trace","增量基线需要同一总装、配置与完整配合");
            if(!root.B("rebuilt"))return null;
            var b=new IncrementalBase{Path=path};
            foreach(var rec in root.Items("records",true)){
                string f=rec.S("file"),cfg=rec.S("config",""),sha=rec.S("sha256","");
                if(!rec.B("assembly",false)){
                    if(IndependentPartRecord(rec))b.Records[f+"|"+cfg+"|"+sha]=rec;
                    else b.ContextParts.Add(f);
                }
                if(!String.IsNullOrEmpty(sha)&&!b.FileSha.ContainsKey(f))b.FileSha[f]=sha;
            }
            var ctx=root.V("context") as D;
            if(ctx!=null){
                foreach(var inst in ctx.Items("instances",true))b.Instances[inst.S("name")]=inst;
                var mateRows=ctx.Items("mates",true);
                int scanned=ctx.I("scanned_mates",-1),measured=ctx.I("measured_mates",-1);
                int grouped=ctx.I("group_reused_mates",0),partial=ctx.I("partial_reused_mates",0);
                // Keep independently valid part records, but reread incomplete mate groups.
                if(scanned<0||measured<0||grouped<0||partial<0||scanned!=measured+partial||
                    scanned+grouped!=mateRows.Length||!mateRows.All(HasMateCacheEvidence)||ctx.Items("issues",true).Any(x=>
                        x.S("reason","").StartsWith("mate_",StringComparison.Ordinal)))return b;
                foreach(var m in mateRows){
                    string key=m.S("file")+"|"+m.S("config","");
                    if(!b.MatesByAsm.TryGetValue(key,out var list))b.MatesByAsm[key]=list=new List<D>();
                    list.Add(m);
                }
            }
            return b;
        }
    }
    static string TraceName(IModelDoc2 d){
        var p=d.GetPathName();
        return String.IsNullOrEmpty(p)?d.GetTitle():Path.GetFileName(p);
    }
    // Read stored references without asking Windows or SW to search other directories.
    // Names that look embedded are only candidates. CheckDocs verifies actual ancestry.
    List<D> StoredReferences(string root,List<D> problems=null,List<D> reviews=null){
        var list=new List<D>();
        var seen=new HashSet<string>(CI);
        string workRoot=Path.GetFullPath(C.Work).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string rootPath=C.FileOf(root);
        // Preflight may include unrelated datasets with identical file names.
        // Scope each root exactly as if its directory were submitted alone.
        string scope=problems==null?null:Path.GetDirectoryName(rootPath);
        var issues=problems??new List<D>();
        string rootRel=UnderDir(rootPath,C.Work)?RelPath(Path.GetFullPath(rootPath).Substring(workRoot.Length)):RelPath(root);
        var q=new Queue<string>();q.Enqueue(rootRel);
        while(q.Count>0){
            string file=q.Dequeue();
            if(!seen.Add(file))continue;
            C.CancelPoint();
            var refs=Strings(Sw.GetDocumentDependencies2(C.FileOf(file),false,false,false));
            Check(refs.Length%2==0,"bad_dependencies",file);
            var origins=new Dictionary<string,string>(CI);
            for(int i=0;i<refs.Length;i+=2){
                string path=refs[i+1],name=Base(Path.GetFileName(path));
                bool embedded=path.IndexOf(@"\VC~~\",StringComparison.OrdinalIgnoreCase)>=0&&name.Contains("^");
                string found=C.FindInScope(name,path,scope,out bool ambiguous);
                bool available=found!=null;
                bool conflict=origins.TryGetValue(name,out var other)&&!CI.Equals(other,path);
                if(conflict||(!embedded&&!available)){
                    string code=conflict||ambiguous?"ambiguous_dependency":"missing_dependency";
                    issues.Add(new D{{"file",file},{"name",name},{"code",code}});
                }
                origins[name]=path;
                string foundRel=available&&UnderDir(found,C.Work)?RelPath(Path.GetFullPath(found).Substring(workRoot.Length)):name;
                if(reviews!=null&&available&&!embedded){
                    bool across=!CI.Equals(Path.GetDirectoryName(file),Path.GetDirectoryName(foundRel));
                    var choices=C.MatchingPaths(name,scope);
                    if(across||choices.Length>1){
                        var candidates=choices.Select(x=>RelPath(Path.GetFullPath(x).Substring(workRoot.Length)))
                            .OrderBy(x=>x,CI).ToArray();
                        reviews.Add(new D{{"file",file},{"name",name},{"candidate",foundRel},
                            {"different_directory",across},{"alternatives",candidates}});
                    }
                }
                list.Add(new D{{"file",file},{"name",name},{"stored_path",path},{"in_batch",available},
                    {"embedded_candidate",embedded},{"work_rel",available?foundRel:null}});
                if(available&&!embedded&&new[]{".sldasm",".sldprt"}.Contains(Path.GetExtension(name),CI))q.Enqueue(foundRel);
            }
        }
        if(problems==null&&issues.Count>0){
            string label="dependency-issues-"+(C.Index+1);
            C.Save(label,new{root,issues});
            var brief=issues.Take(8).Select(x=>x.S("file")+" → "+x.S("name")+
                (x.S("code")=="ambiguous_dependency"?"（同名歧义）":"（缺件）"));
            throw new JobError(issues[0].S("code"),"未打开，共 "+issues.Count+" 条引用待处理："+String.Join("、",brief)+"，见 "+label+".json");
        }
        if(problems==null){
            referencesCheckedAt=C.Index;
            referencesCheckedPath=rootPath;
            referencesAtOpen=list;
        }
        return list;
    }
    static Dictionary<string,string> OccurrenceConfigs(IModelDoc2 root){
        var map=new Dictionary<string,string>(CI);
        if(!IsAssembly(root))return map;
        foreach(IComponent2 c in Values(((IAssemblyDoc)root).GetComponents(false))){
            if(c.GetSuppression2()!=2&&c.GetSuppression2()!=3)continue;
            string key=Path.GetFileName(c.GetPathName())+"|"+c.Name2;
            Check(!map.ContainsKey(key),"ambiguous_component",key);
            map.Add(key,c.ReferencedConfiguration);
        }
        return map;
    }
    object Trace(D s){
        string file=s.S("file");
        bool diagnostic=s.B("diagnostic"),all=s.B("all_loaded");
        var t=Stopwatch.StartNew();
        C.Report("trace.references",file);
        var stored=StoredReferences(file);
        long refs_ms=t.ElapsedMilliseconds;
        IModelDoc2 root;
        bool wasRebuilt;
        try{root=OpenReadCached(s,out wasRebuilt);}
        catch(JobError ex) when(ex.Code=="open_failed"){
            // A leaf found somewhere under the source may still fail the SW search order.
            var indirect=stored.Where(x=>!x.B("embedded_candidate")&&x.B("in_batch")&&
                !CI.Equals(Path.GetDirectoryName(x.S("file")),Path.GetDirectoryName(x.S("work_rel"))))
                .Select(x=>new{owner=x.S("file"),candidate=x.S("work_rel")}).ToArray();
            if(indirect.Length==0)throw;
            string label="open-references-"+(C.Index+1);
            C.Save(label,new{file,indirect});
            throw new JobError(ex.Code,ex.Message+"，有 "+indirect.Length+" 条跨目录引用候选，需核实实际解析路径，见 "+label+".json");
        }
        Check(root.IsOpenedReadOnly(),"not_readonly",file);
        long open_ms=t.ElapsedMilliseconds-refs_ms;
        C.Report("trace.rebuild",file);
        bool rebuilt=EnsureRebuild(root,s.S("rebuild","full"),wasRebuilt);
        if(rebuilt&&s.S("rebuild","full")=="full")cachedReadRebuilt=true;
        long rebuild_ms=t.ElapsedMilliseconds-open_ms-refs_ms;
        C.Report("trace.rebuild.return",new{rebuilt,rebuild_ms});
        Check(rebuilt||diagnostic,"rebuild_failed",file+" 可用 diagnostic=true 只读定位，结果不能放行");
        CheckDocs();
        var docs=Values(Sw.GetDocuments()).Cast<IModelDoc2>().OrderBy(TraceName,CI).ToArray();
        var before=OccurrenceConfigs(root);
        var configs=before.ToLookup(x=>x.Key.Split('|')[0],x=>x.Value,CI);
        var requests=s.Items("targets",true);
        var selection=new List<KeyValuePair<IModelDoc2,D>>();
        if(all)foreach(var d in docs)selection.Add(new KeyValuePair<IModelDoc2,D>(d,new D()));
        else if(requests.Length==0)selection.Add(new KeyValuePair<IModelDoc2,D>(root,new D()));
        foreach(var x in requests){
            string name=x.S("file");
            var hit=docs.Where(d=>CI.Equals(d.GetPathName(),C.FileOf(name))).ToArray();
            Check(hit.Length==1,"not_loaded",name+" 未在已解析装配中唯一命中");
            string cfg=x.S("config","");
            Check(cfg==""||(CI.Equals(file,name)?Active(root)==cfg:configs[name].Contains(cfg)),"wrong_config",name+" 本装配并未使用 "+cfg);
            selection.Add(new KeyValuePair<IModelDoc2,D>(hit[0],x));
        }
        var hashes=new Dictionary<string,string>(CI);
        var fileHashes=new Dictionary<string,string>(CI);
        var incBase=IncrementalBase.Load(s,Active(root));
        var records=new List<TraceFile>();
        bool switched=false;
        foreach(var pair in selection){
            C.CancelPoint();Guard();
            var d=pair.Key;
            string name=TraceName(d);
            if(records.Count%10==0||IsAssembly(d))C.Report("trace.features",new{file=name,done=records.Count,count=selection.Count});
            string owner=TraceOwner(d,docs),source=owner??name;
            string sourcePath=owner==null&&!String.IsNullOrEmpty(d.GetPathName())&&UnderDir(d.GetPathName(),C.Work)
                ?d.GetPathName()
                :(owner!=null?docs.FirstOrDefault(x=>CI.Equals(TraceName(x),owner))?.GetPathName()??C.FileOf(source):C.FileOf(source));
            if(!hashes.TryGetValue(sourcePath,out string sha))hashes[sourcePath]=sha=FileHash(sourcePath);
            fileHashes[name]=sha;
            var initial=Active(d);
            var wanted=configs[name].Distinct().OrderBy(x=>x,CI).ToArray();
            string one=pair.Value.S("config","");
            if(one!="")wanted=new[]{one};
            if(wanted.Length==0||CI.Equals(name,file))wanted=new[]{initial};
            var known=Strings(d.GetConfigurationNames());
            try{
                foreach(var cfg in wanted){
                    string baseKey=name+"|"+cfg+"|"+sha;
                    // An assembly's own bytes do not cover child geometry or mate errors.
                    if(incBase!=null&&!IsAssembly(d)&&pair.Value.Arr("features",true).Length==0&&!s.B("display")&&
                       incBase.Records.TryGetValue(baseKey,out var cachedRec)&&cachedRec.S("config","")==cfg&&
                       cachedRec.S("initial_config","")==initial&&CI.Equals(cachedRec.V("owner") as string,owner)){
                        records.Add(TraceFile.FromDict(cachedRec));
                        incBase.ReusedRecords++;
                        continue;
                    }
                    if(incBase!=null)incBase.RereadRecords++;
                    var r=new TraceFile{file=name,owner=owner,sha256=sha,config=cfg,initial_config=initial,assembly=IsAssembly(d),
                        requested=Strings(pair.Value.Arr("features",true)),configurations=known};
                    records.Add(r);
                    if(Active(d)!=cfg){
                        switched=true;
                        C.Report("trace.switch",new{file=name,cfg});
                        if(r.assembly||!known.Contains(cfg)||!d.ShowConfiguration2(cfg)||Active(d)!=cfg){
                            Check(diagnostic&&all,"switch_config",name+" "+cfg);
                            r.Issue(name,"unread_config","此配置未核实 "+cfg);continue;
                        }
                        r.config_rebuilt=d.ForceRebuild3(false);
                        if(r.config_rebuilt!=true){
                            Check(diagnostic,"rebuild_failed",name+" "+cfg);
                            r.Issue(name,"config_rebuild","零件切换后重建失败 "+cfg);
                        }
                    }
                    ReadFeatures(d,r,s.B("display")&&CI.Equals(name,file));
                    Check(Active(d)==r.config,"config_changed",name);
                }
            }finally{
                if(Active(d)!=initial)Check(d.ShowConfiguration2(initial)&&Active(d)==initial,"config_restore",name);
            }
        }
        if(switched){
            var after=OccurrenceConfigs(root);
            Check(before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var cfg)&&p.Value==cfg),
                "reference_changed","取数后装配引用发生变化");
            CheckDocs();
        }
        long features_ms=t.ElapsedMilliseconds-refs_ms-open_ms-rebuild_ms;
        var context=new TraceContext();
        if(IsAssembly(root)){
            C.Report("trace.instances",file);
            ReadContext(root,docs,s,records,context,incBase,fileHashes);
        }
        long context_ms=t.ElapsedMilliseconds-refs_ms-open_ms-rebuild_ms-features_ms;
        CheckDocs();
        var timing=new{refs_ms,open_ms,rebuild_ms,features_ms,context_ms};
        int issues=records.Sum(x=>x.issues.Count)+context.issues.Count;
        var incremental=incBase==null?null:new{
            base_trace=incBase.Path,reused_records=incBase.ReusedRecords,reread_records=incBase.RereadRecords,
            context_parts=incBase.ContextParts.OrderBy(x=>x,CI).ToArray(),
            reused_mate_assemblies=incBase.ReusedMateAssemblies,reread_mate_assemblies=incBase.RereadMateAssemblies};
        var totals=new{loaded=docs.Length,selected=records.Count,traversed=records.Sum(x=>x.traversed),
            features=records.Sum(x=>x.features.Count),dimensions=records.Sum(x=>x.dimensions.Count),
            sketches=records.Sum(x=>x.sketches.Count),undefined=records.Sum(x=>x.sketches.Count(y=>y.I("status",-1)!=3)),
            fixed_relations=records.SelectMany(x=>x.sketches).Sum(y=>y.I("fixed",0)),
            feature_errors=records.SelectMany(x=>x.features).Count(y=>y.I("error",0)!=0&&!y.B("warning")),
            warnings=records.SelectMany(x=>x.features).Count(y=>y.B("warning")),mate_errors=context.mates.Count(y=>y.I("error",0)!=0&&!y.B("warning")),
            virtual_docs=records.Where(x=>x.owner!=null).Select(x=>x.file).Distinct(CI).Count(),patterns=records.Sum(x=>x.patterns.Count),
            stored=stored.Count,instances=context.instances.Count,scanned_mates=context.scanned_mates,
            measured_mates=context.measured_mates,
            group_reused_mates=context.group_reused_mates,partial_reused_mates=context.partial_reused_mates,
            mates=context.mates.Count,impacts=context.impact.Count,issues,
            axial_gaps=context.mates.Count(x=>ActiveMate(x)&&(x.V("axial") as D)?.V("engagement") as string=="cannot_reach_selected_bore")};
        string tag="trace-"+(C.Index+1);
        var config=Active(root);
        var scopes=new{all_loaded=all,full_mates=s.B("mates"),impact=requests.Any(x=>x.B("impact")),display=s.B("display"),incremental=incBase!=null};
        C.SaveArtifact(tag,new{file,config,diagnostic,rebuilt,scopes,timing,incremental,totals,stored,records,
            files=records.Select(x=>x.Summary()).ToArray(),context});
        return new{file,config,diagnostic,rebuilt,scopes,timing,incremental,totals,report=tag+".json",cad_release="not_evaluated"};
    }
}
}
