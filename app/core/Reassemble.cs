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
    static void RestorePlan(D s,HashSet<string> files){
        s.Only("op file config before replace mates");
        RequireDoc(s,files);s.S("config");
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldasm"),"wrong_file",s.S("file"));
        var counts=s.Obj("before");counts.Only("components mates");
        var instances=s.Items("replace");var names=Strings(s.Arr("mates"));
        Check(instances.Length>0&&instances.Length<counts.I("components")&&names.Length>0&&names.Length<=counts.I("mates"),
            "invalid_restore","重建时需保留基准件并提供待复建的配合");
        var unique=new HashSet<string>(CI);
        foreach(var x in instances){
            x.Only("name file config module role installation");PlacementInfo(x);RequireDoc(x,files);x.S("config");
            Check(!CI.Equals(s.S("file"),x.S("file"))&&unique.Add(x.S("name")),"invalid_component",x.S("name"));
        }
        unique.Clear();
        foreach(var name in names)Check(!String.IsNullOrWhiteSpace(name)&&unique.Add(name),"invalid_mate",name);
    }
}
public sealed partial class Batch {
    sealed class Endpoint {
        public string component,file,config,partReference;
        public double[] point,axis;
        public double radius;
        public bool cylinder,inner;
    }
    sealed class Recipe {
        public Endpoint a,b;
        public string name;
        public int type,alignment;
        public bool rotation,flip;
        public double distance;
    }
    static IComponent2 Nested(Dictionary<string,IComponent2> top,string path){
        var parts=path.Split('/');
        var c=Member(top,parts[0]);
        for(int i=1;i<parts.Length;i++){
            string prefix=String.Join("/",parts.Take(i+1));
            var children=Values(c.GetChildren()).Cast<IComponent2>().Where(x=>CI.Equals(x.Name2,prefix)).ToArray();
            Check(children.Length==1,"child_path",prefix);
            c=children[0];
        }
        return c;
    }
    Endpoint CaptureFace(IMateEntity2 entity){
        var c=(IComponent2)entity.ReferenceComponent;
        var f=entity.Reference as IFace2;
        Check(c!=null&&f!=null,"unsupported_entity","只支持标识到原生零件的面");
        var part=c.GetModelDoc2() as IModelDoc2;
        Check(part!=null&&!IsAssembly(part)&&UnderDir(part.GetPathName(),C.Work),"invalid_part",c.Name2);
        var underlying=part.Extension.GetCorresponding2(f) as IFace2;
        Check(underlying!=null,"missing_part_face",c.Name2);
        var geom=Surface.Read(underlying);
        Check(geom!=null,"unsupported_surface",c.Name2);
        return new Endpoint{component=c.Name2,file=Leaf(part),config=c.ReferencedConfiguration,partReference=Persist(part,underlying),
            cylinder=geom.Cylinder,inner=geom.Inner,radius=geom.Radius,point=geom.Point,axis=geom.Axis};
    }
    Recipe Capture(IFeature f){
        var m=(IMate2)f.GetSpecificFeature2();
        Check(new[]{0,1,3,5}.Contains(m.Type)&&m.GetMateEntityCount()==2,"unsupported_mate",f.Name+" 类型 "+m.Type);
        var r=new Recipe{name=f.Name,type=m.Type,alignment=m.Alignment,a=CaptureFace(m.MateEntity(0)),b=CaptureFace(m.MateEntity(1))};
        Check(r.alignment==0||r.alignment==1,"mate_alignment",f.Name);
        if(r.type==1)r.rotation=((IConcentricMateFeatureData)f.GetDefinition()).LockRotation;
        if(r.type==5){
            var data=(IDistanceMateFeatureData)f.GetDefinition();
            Check(!data.IsAdvancedMate,"limit_mate","不支持限距 "+f.Name);
            r.distance=data.Distance;r.flip=data.FlipDimension;
        }
        return r;
    }
    static void Rebind(Endpoint ep,Dictionary<string,string> mapping){
        string name=ep.component.Split('/')[0];
        if(mapping.TryGetValue(name,out var alias))ep.component=alias+ep.component.Substring(name.Length);
    }
    IFace2 RestoreFace(Endpoint ep,Dictionary<string,IComponent2> scope){
        var c=Nested(scope,ep.component);
        var part=c.GetModelDoc2() as IModelDoc2;
        Check(part!=null&&CI.Equals(Leaf(part),ep.file)&&ep.config==c.ReferencedConfiguration,"reference_config",ep.component);
        object face=part.Extension.GetObjectByPersistReference3(Convert.FromBase64String(ep.partReference),out int code);
        Check(code==0&&face is IFace2,"unresolved_face",ep.component+" 持久引用状态 "+code);
        var current=Surface.Read((IFace2)face);
        Check(current!=null&&current.Cylinder==ep.cylinder&&current.Inner==ep.inner,"different_surface",ep.component);
        Near(current.Point,ep.point,.0001,ep.component+" 局部面基准");Near(current.Axis,ep.axis,.000001,ep.component+" 局部方向");
        Near(current.Radius,ep.radius,.0001,ep.component+" 半径");
        var result=c.GetCorresponding(face) as IFace2;
        Check(result!=null&&EntityOwner(result)==c.Name2,"foreign_face",ep.component);
        return result;
    }
    void VerifyRecipe(IModelDoc2 d,IFeature f,Recipe r,Dictionary<string,IComponent2> all){
        var mate=f?.GetSpecificFeature2() as IMate2;
        Check(mate!=null&&f.GetErrorCode2(out bool warn)==0&&!warn&&mate.GetMateEntityCount()==2&&
            mate.Type==r.type&&mate.Alignment==r.alignment,"restored_mate",r.name+" 类型、方向或错误状态不符");
        var left=RestoreFace(r.a,all);var right=RestoreFace(r.b,all);
        string leftId=Persist(d,left),rightId=Persist(d,right);
        var first=(IMateEntity2)mate.MateEntity(0);
        var second=(IMateEntity2)mate.MateEntity(1);
        if(second.ReferenceComponent?.Name2==r.a.component){var tmp=first;first=second;second=tmp;}
        SameFace(d,first.Reference,r.a.component,leftId);
        SameFace(d,second.Reference,r.b.component,rightId);
        if(r.type==1)Check(((IConcentricMateFeatureData)f.GetDefinition()).LockRotation==r.rotation,"lost_lock",r.name);
        if(r.type==5){
            var data=(IDistanceMateFeatureData)f.GetDefinition();
            Near(data.Distance,r.distance,.0000001,r.name+" 定位距离");
            Check(!data.IsAdvancedMate&&data.FlipDimension==r.flip,"flipped",r.name);
        }
    }
    object CheckReassembly(IModelDoc2 doc,D s,Dictionary<string,ComponentState> expected,Dictionary<string,string> mapping,
                           IEnumerable<string> names,Recipe[] recipes){
        C.CancelPoint();CheckDocs();
        Check(doc.ForceRebuild3(false),"rebuild_failed",Leaf(doc));
        var all=Components(doc);
        var tree=Walk(doc);
        CountAssembly(s.Obj("before"),all,tree,"重装后");Poses(all,expected);
        Check(new HashSet<string>(names,CI).SetEquals(tree.Mates.Keys),"mate_set","重装后配合名称集合变化");
        foreach(string name in mapping.Values){
            var c=Member(all,name);
            Check(!c.IsFixed()&&c.GetConstrainedStatus()==3,"invalid_constraints",name);
        }
        int n=0;
        foreach(var item in recipes){
            VerifyRecipe(doc,tree.Mates[item.name],item,all);
            if(++n%10==0)C.CancelPoint();
        }
        return new{file=Leaf(doc),components=all.Count,rebuilt_components=mapping.Count,mates=tree.Mates.Count,new_links=n};
    }
    object Reassemble(D s){
        string file=s.S("file");
        var timer=Stopwatch.StartNew();long lap=0;
        var timings=new Dictionary<string,long>();
        void Mark(string phase){
            long elapsed=timer.ElapsedMilliseconds;timings[phase]=elapsed-lap;lap=elapsed;
            C.Report("reassemble."+phase,new{file,ms=timings[phase]});C.CancelPoint();Guard();
        }
        var doc=Open(s,true);Mark("opened");
        RequireWrite(doc,C.FileOf(file));
        Check(doc.GetConfigurationCount()==1,"multiconfig_reassembly","批量复建仅处理单配置装配");
        Check(doc.ForceRebuild3(false),"rebuild_failed",file);
        var top=Components(doc);
        var t=Walk(doc);
        CountAssembly(s.Obj("before"),top,t,"复建前");
        var original=top.ToDictionary(k=>k.Key,k=>ComponentState.Read(k.Value),CI);
        var unaffected=new Dictionary<string,ComponentState>(original,CI);
        var removed=s.Items("replace");var inserts=new List<D>();
        foreach(var x in removed){
            string n=x.S("name");var c=Member(top,n);
            MatchComponent(c,x);
            Check(!c.IsFixed()&&c.GetConstrainedStatus()==3,"not_constrained","待复建件须以配合完全约束 "+n);
            var v=original[n];
            inserts.Add(new D{{"key",n},{"file",v.file},{"config",v.config},{"pose",v.pose.Cast<object>().ToArray()}});
            unaffected.Remove(n);
        }
        var names=t.Mates.Keys.OrderBy(k=>k,CI).ToArray();
        Mark("baseline");
        var recipes=new List<Recipe>();
        foreach(string n in Strings(s.Arr("mates"))){
            C.CancelPoint();
            if(recipes.Count%10==0)C.Report("reassemble.capture",new{file,name=n,done=recipes.Count});
            Check(t.Mates.TryGetValue(n,out IFeature f),"unknown_mate",n);
            var recipe=Capture(f);
            VerifyRecipe(doc,f,recipe,top);
            recipes.Add(recipe);
        }
        C.Save("capture-"+(C.Index+1),new{file,original,names,recipes});
        Mark("captured");
        C.Report("reassemble.remove",new{file,count=removed.Length});C.CancelPoint();RequireWrite(doc,C.FileOf(file));
        try{
            SelectComponents(doc,removed.Select(x=>Member(top,x.S("name"))).ToList());
            Check(doc.Extension.DeleteSelection2(0),"delete_failed",file);
        }finally{doc.ClearSelection2(true);}
        Check(doc.ForceRebuild3(false),"rebuild_failed",file+" 删除后");
        var survivors=Walk(doc,false,true);survivors.RequireClean("重建剩余结构");
        Poses(Components(doc),unaffected);
        var lost=new HashSet<string>(names.Except(survivors.Mates.Keys,CI),CI);
        Check(lost.SetEquals(recipes.Select(x=>x.name))&&survivors.Mates.Keys.All(n=>names.Contains(n,CI)),
            "unexpected_mate_set","实际连带删除的配合与计划不一致 "+file);
        var ids=new HashSet<int>(survivors.Mates.Values.Select(x=>x.GetID()));
        var mapping=new Dictionary<string,string>(CI);
        Mark("removed");
        C.Report("reassemble.insert",new{file,count=inserts.Count});
        Insert(doc,inserts.ToArray(),mapping,unaffected);
        var all=Components(doc);Poses(all,unaffected);
        Mark("inserted");
        foreach(var r in recipes){Rebind(r.a,mapping);Rebind(r.b,mapping);}
        RequireWrite(doc,C.FileOf(file));
        WithDeferredUpdates(doc,()=>{
            foreach(var r in recipes){
                C.CancelPoint();C.Report("reassemble.mate",new{file,name=r.name,type=r.type});
                var left=RestoreFace(r.a,all);var right=RestoreFace(r.b,all);
                var f=MakeStandard(doc,r.name,r.type,r.alignment,r.rotation,r.flip,r.distance,
                    left,right,Persist(doc,left),Persist(doc,right));
                Check(ids.Add(f.GetID()),"reused_mate",r.name);
                VerifyRecipe(doc,f,r,all);
                f.Name=r.name;
                Check(f.Name==r.name,"mate_rename",r.name);
            }
        });
        Mark("mated");
        C.Report("reassemble.validate",file);
        var stats=CheckReassembly(doc,s,unaffected,mapping,names,recipes.ToArray());
        Mark("verified");
        var placements=Placements(removed,"name",mapping,unaffected,new HashSet<string>(mapping.Keys,CI));
        var interfaces=recipes.Select(ExistingMateEvidence).ToArray();
        C.Save("reassemble-"+(C.Index+1),new{file,config=Active(doc),expected=unaffected,mapping,names,recipes,stats,placements,interfaces,mechanical_audit="pending"});
        SaveModel(doc,s);Mark("saved");
        return new{stats,timings};
    }
}
}
