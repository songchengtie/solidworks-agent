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
public sealed partial class Batch {
    static string Active(IModelDoc2 d)=>((IConfiguration)d.GetActiveConfiguration()).Name;
    static string Leaf(IModelDoc2 d)=>Path.GetFileName(d.GetPathName());
    static bool IsAssembly(IModelDoc2 d)=>Path.GetExtension(d.GetPathName()).Equals(".sldasm",StringComparison.OrdinalIgnoreCase);
    static void Count(D totals,string name,int delta=1)=>totals[name]=totals.I(name,0)+delta;
    static string DimKey(IDimension d){
        string full=d.FullName; int k=full.LastIndexOf('@');
        return k>full.IndexOf('@')?full.Substring(0,k):full;
    }
    sealed class Tree {
        public readonly List<D> Sketches=new List<D>();
        public readonly List<object> Errors=new List<object>();
        public readonly Dictionary<string,IDimension> Dims=new Dictionary<string,IDimension>(CI);
        public readonly Dictionary<string,IFeature> Mates=new Dictionary<string,IFeature>(CI);
        public readonly List<object> MateErrors=new List<object>();
        public int FeatureCount;
        public void RequireClean(string name,bool allowFixed=false){
            Check(Errors.Count==0,"feature_errors",name+" 特征报错 "+Json(Errors.Take(3)));
            Check(MateErrors.Count==0,"mate_errors",name+" 配合报错 "+Json(MateErrors.Take(3)));
            foreach(var sk in Sketches){
                Check(sk.I("status")==3,"sketch_not_defined",name+" "+Json(sk));
                Check(sk.I("fixed")==0||allowFixed,"fixed_sketch",name+" 需人工核实固定关系 "+Json(sk));
            }
        }
    }
    Tree Walk(IModelDoc2 doc,bool dimensions=false,bool onlyMates=false){
        bool assembly=IsAssembly(doc);
        var t=new Tree();
        var seen=new HashSet<int>();
        var names=new HashSet<string>(CI);
        void Mates(IFeature group){
            for(var f=group.GetFirstSubFeature() as IFeature;f!=null;f=f.GetNextSubFeature() as IFeature){
                string name=f.Name;
                int e=f.GetErrorCode2(out bool warning);
                Check(!t.Mates.ContainsKey(name),"duplicate_mate",name);
                t.Mates.Add(name,f);
                if(e!=0)t.MateErrors.Add(new{name,code=e,warning});
                if(t.Mates.Count%128==0)C.CancelPoint();
            }
        }
        void Visit(IFeature f,int depth,string parent){
            int siblings=0;
            while(f!=null){
                Check(++siblings<100000&&depth<128,"tree_limit","特征树可能有循环");
                string kind=f.GetTypeName2();
                if(kind=="MateGroup"&&assembly)Mates(f);
                if(!onlyMates&&seen.Add(f.GetID())){
                    if(++t.FeatureCount%128==0)C.CancelPoint();
                    int e=f.GetErrorCode2(out bool warning);
                    if(e!=0)t.Errors.Add(new{name=f.Name,kind,code=e,warning,parent});
                    if(kind=="ProfileFeature"||kind=="3DProfileFeature"){
                        string name=f.Name;
                        Check(names.Add(name),"duplicate_sketch",name);
                        var sk=(ISketch)f.GetSpecificFeature2();
                        Check(sk!=null,"unknown_sketch",name);
                        var owner=parent??(f.GetOwnerFeature() as IFeature)?.Name;
                        int fixes=Values(sk.RelationManager.GetRelations(0)).Count(r=>((ISketchRelation)r).GetRelationType()==17);
                        t.Sketches.Add(new D{{"name",name},{"parent",owner},{"status",sk.GetConstrainedStatus()},{"fixed",fixes},{"kind",kind}});
                    }
                    if(dimensions){
                        int n=0;
                        for(var dd=f.GetFirstDisplayDimension() as IDisplayDimension;dd!=null;dd=f.GetNextDisplayDimension(dd) as IDisplayDimension){
                            Check(++n<10000,"dimension_limit","无法遍历尺寸 "+f.Name);
                            IDimension d=dd.GetDimension2(0);
                            if(d!=null)t.Dims[DimKey(d)]=d;
                        }
                    }
                    if(!(assembly&&(kind=="Reference"||kind=="MateGroup"||kind=="MateInPlace"))){
                        var sub=f.GetFirstSubFeature() as IFeature;
                        if(sub!=null)Visit(sub,depth+1,f.Name);
                    }
                }
                f=(depth>0?f.GetNextSubFeature():f.GetNextFeature()) as IFeature;
            }
        }
        Visit(doc.FirstFeature() as IFeature,0,null);
        return t;
    }
    static double[] Pose(IComponent2 component){
        var tr=(IMathTransform)component.Transform2;
        Check(tr!=null,"missing_transform",component.Name2);
        var a=Numbers(tr.ArrayData);
        Check(a.Length==16&&Math.Abs(a[12]-1)<1e-7,"unsupported_scale",component.Name2);
        for(int j=9;j<12;j++)a[j]*=1000.0;
        return a.Take(12).ToArray();
    }
    Dictionary<string,IComponent2> Components(IModelDoc2 doc,bool topOnly=true,bool allowSuppressed=false){
        var map=new Dictionary<string,IComponent2>(CI);
        foreach(IComponent2 c in Values(((IAssemblyDoc)doc).GetComponents(topOnly))){
            string name=c.Name2;int status=c.GetSuppression2();
            Check(status==2||status==3||(allowSuppressed&&status==0),"unresolved_component",name+" 解析状态 "+status);
            var path=c.GetPathName();
            Check(!String.IsNullOrEmpty(path)&&UnderDir(path,C.Work)&&File.Exists(path),"external_component",name+" "+path);
            Check(!map.ContainsKey(name),"ambiguous_component",name);
            map.Add(name,c);
            if(map.Count%100==0)C.CancelPoint();
        }
        return map;
    }
    // Only accept references that SW resolves to the task directory.
    List<string> ExternalTargets(IModelDoc2 d){
        var targets=new List<string>();
        if(d.Extension.ListExternalFileReferencesCount()==0)return targets;
        var deps=Strings(Sw.GetDocumentDependencies2(d.GetPathName(),true,true,false));
        Check(deps.Length>0&&deps.Length%2==0,"unknown_references",Leaf(d));
        for(int i=1;i<deps.Length;i+=2){
            string p=deps[i];
            Check(Path.IsPathRooted(p)&&UnderDir(p,C.Work)&&File.Exists(p),"foreign_reference",Leaf(d)+" → "+p);
            if(!new[]{".sldasm",".sldprt",".slddrw"}.Contains(Path.GetExtension(p),CI))targets.Add(Path.GetFileName(p));
        }
        Check(targets.Count>0||deps.Length>0,"unknown_references",Leaf(d));
        return targets;
    }
    static void Expected(D s,D counts){
        if(!s.ContainsKey("expect"))return;
        foreach(var kv in s.Obj("expect")){
            Check(counts.ContainsKey(kv.Key),"bad_expect",kv.Key+" 无此指标");
            Check(counts.I(kv.Key)==s.Obj("expect").I(kv.Key),"count_mismatch",s.S("file")+" "+kv.Key+" 期望 "+kv.Value+"，实际 "+counts[kv.Key]);
        }
    }
    object Inspect(D s){
        var doc=Open(s,false);
        bool deep=s.B("deep"),tree=s.B("tree",true),strict=s.B("strict",true);
        var totals=new D();
        foreach(var key in Plan.Metrics)totals[key]=0;
        var records=new List<object>();
        var instances=new List<object>();
        var deps=new HashSet<string>(CI);
        var root=Leaf(doc);
        int loaded=Sw.GetDocumentCount();
        totals["loaded"]=loaded;
        if(tree){
            C.Report("inspect.rebuild",root);
            bool rebuilt=doc.ForceRebuild3(false);
            C.Report("inspect.rebuild.return",rebuilt);
            Check(rebuilt,"rebuild_failed",root);
            totals["loaded"]=Sw.GetDocumentCount();
            CheckDocs();
            if(IsAssembly(doc)){
                var cs=Components(doc,false);
                var byFile=new HashSet<string>(CI){root};
                foreach(var pair in cs){
                    var c=pair.Value;string file=Path.GetFileName(c.GetPathName());
                    byFile.Add(file);
                    if(Path.GetExtension(file).Equals(".sldprt",StringComparison.OrdinalIgnoreCase))Count(totals,"leaves");
                    string cfg=c.ReferencedConfiguration;
                    Check(cfg.Length>0,"unknown_config",pair.Key);
                    instances.Add(new{name=pair.Key,file,config=cfg,fixed_position=c.IsFixed(),pose=Pose(c)});
                }
                if(deep){
                    var activeDocs=Values(Sw.GetDocuments()).Cast<IModelDoc2>().Select(Leaf);
                    Check(byFile.SetEquals(activeDocs),"doc_mismatch","已加载的文件与实际装配引用不一致");
                }
            }
            var docs=deep?Values(Sw.GetDocuments()).Cast<IModelDoc2>().OrderBy(Leaf,CI).ToArray():new[]{doc};
            int n=0;
            foreach(var d in docs){
                C.CancelPoint();
                string name=Leaf(d);bool asm=IsAssembly(d);
                var orig=Active(d);
                var configs=deep?Strings(d.GetConfigurationNames()):new[]{orig};
                Check(configs.Length>0&&(!deep||configs.Length==d.GetConfigurationCount()),"config_count",name);
                Count(totals,"docs");Count(totals,asm?"asm":"parts");
                if(n++%10==0||asm)C.Report("inspect.tree",new{file=name,done=n-1,files=docs.Length});
                try{
                    foreach(string cfg in configs){
                        if(Active(d)!=cfg){
                            Check(d.ShowConfiguration2(cfg)&&Active(d)==cfg,"switch_config",name+" "+cfg);
                            Check(d.ForceRebuild3(false),"rebuild_failed",name+" "+cfg);
                        }
                        var result=Walk(d);
                        var ext=ExternalTargets(d);
                        foreach(string f in ext)deps.Add(f);
                        Count(totals,"configs");Count(totals,"sketches",result.Sketches.Count);
                        Count(totals,"absorbed",result.Sketches.Count(k=>k["parent"]!=null));
                        Count(totals,"fixed",result.Sketches.Sum(k=>k.I("fixed")));
                        Count(totals,"undefined",result.Sketches.Count(k=>k.I("status")!=3));
                        Count(totals,"feature_errors",result.Errors.Count);
                        Count(totals,"mates",result.Mates.Count);
                        Count(totals,"mate_errors",result.MateErrors.Count);
                        records.Add(new{file=name,config=cfg,features=result.FeatureCount,sketches=result.Sketches,errors=result.Errors,
                            mates=result.Mates.Keys.ToArray(),mate_errors=result.MateErrors,dependencies=ext});
                    }
                }finally{
                    if(Active(d)!=orig)Check(d.ShowConfiguration2(orig)&&Active(d)==orig,"config_restore",name);
                }
            }
            totals["dependencies"]=deps.Count;
        }
        string tag="inspect-"+(C.Index+1);
        C.SaveArtifact(tag,new{file=root,tree,deep,initially_loaded=loaded,totals,dependencies=deps,records,instances});
        if(tree&&strict){
            foreach(var k in new[]{"undefined","fixed","feature_errors","mate_errors"})
                Check(totals.I(k)==0,"inspect_failed",root+" "+k+"="+totals[k]+"，见 "+tag+".json");
        }
        Expected(s,totals);
        return new {file=root,tree,deep,strict,totals,report=tag+".json"};
    }
}
}
