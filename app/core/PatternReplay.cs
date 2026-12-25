using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    static string[] PatternNames(D recipe)=>Strings(recipe["row"]).Concat(Strings(recipe["mirror_members"])).ToArray();
    static void PatternScope(D s,D q,ProbeState before){
        int count=s.I("count");
        string[] inputs=Strings(q["inputs"]),members=PatternNames(q);
        string[] expected=members.Concat(new[]{s.S("seed")}).ToArray();
        Check(q.I("end")==0&&!q.B("rotate")&&q.S("axis_kind")=="edge"&&q.S("plane_kind")=="RefPlane"&&
              q.I("modified_count")==0&&q.I("aligned_count")==0&&q.I("opposite_count")==0&&
              inputs.Length==count&&Values(q["orientations"]).Length==count&&
              new HashSet<string>(inputs,CI).SetEquals(Strings(q["row"]).Concat(new[]{s.S("seed")})),
              "pattern_scope","限单方向等距直线阵列及对整行做的基准面镜向，禁用跳过、单例偏移和异侧件");
        Check(expected.Distinct(CI).Count()==count*2&&
              new HashSet<string>(expected,CI).SetEquals(before.fits.Select(x=>x.S("shaft"))),
              "pattern_unrelated","逐孔测得的螺钉与阵列、镜向和种子不一致");
        foreach(string name in expected){
            var item=before.components[name];
            Check(!item.fixed_position&&CI.Equals(item.file,s.Obj("fit").S("shaft"))&&
                  item.config==before.components[s.S("seed")].config,"pattern_component",name);
        }
    }
    static object PatternRef(IModelDoc2 d,D recipe,string key){
        var id=Convert.FromBase64String(recipe.S(key));
        var value=d.Extension.GetObjectByPersistReference3(id,out int status);
        Check(status==0&&value!=null&&ObjectKind(value)==recipe.S(key+"_kind"),"pattern_reference",key+" 状态 "+status);
        return value;
    }
    void DropPattern(IModelDoc2 d,string name,string type,int id){
        C.CancelPoint();CheckDocs();
        C.Report("pattern.remove",new{name,type,id});
        var f=NamedFeature(d,name,type);
        d.ClearSelection2(true);
        try{
            Check(f.GetID()==id&&f.Select2(false,0),"pattern_selection",name);
            var sel=(ISelectionMgr)d.SelectionManager;
            var selected=sel.GetSelectedObject6(1,-1) as IFeature;
            Check(sel.GetSelectedObjectCount2(-1)==1&&selected!=null&&selected.GetID()==id&&
                  selected.GetTypeName2()==type&&CI.Equals(selected.Name,name),"pattern_selection",name+" 选中对象不符");
            Check(d.Extension.DeleteSelection2(0),"pattern_delete",name);
        }finally{d.ClearSelection2(true);}
        Check(d.ForceRebuild3(true)&&((IAssemblyDoc)d).FeatureByName(name)==null,"pattern_delete",name+" 删除后");
    }
    static IComponent2 PatternMember(IModelDoc2 d,string name){
        var c=((IAssemblyDoc)d).GetComponentByName(name);
        Check(c!=null&&c.Name2==name,"pattern_component",name+" 不在当前层");
        return c;
    }
    IFeature MakePattern(IModelDoc2 d,D s,D source,Dictionary<string,string> map,bool mirror){
        C.CancelPoint();CheckDocs();
        var name=s.S(mirror?"mirror":"linear");
        string type=mirror?"MirrorCompFeat":"LocalLPattern";
        d.ClearSelection2(true);
        C.Report("pattern.create",new{name,type});
        object data;
        var fm=d.FeatureManager;
        if(!mirror){
            // SW 2024 needs a preselection. Re-read both marked objects before CreateDefinition.
            var sel=(ISelectionMgr)d.SelectionManager;
            var dir=sel.CreateSelectData();dir.Mark=2;
            var component=sel.CreateSelectData();component.Mark=1;
            var axis=PatternRef(d,source,"axis");
            var seed=PatternMember(d,s.S("seed"));
            Check(((IEntity)axis).Select4(false,dir)&&seed.Select4(true,component,false),"pattern_selection",name);
            var edge=sel.GetSelectedObject6(1,2);
            var instance=sel.GetSelectedObject6(1,1) as IComponent2;
            Check(sel.GetSelectedObjectCount2(-1)==2&&instance!=null&&instance.GetID()==seed.GetID()&&instance.Name2==seed.Name2&&
                  edge is IEdge&&(Sw.IsSame(axis,edge)==1||Persist(d,edge)==source.S("axis")),"pattern_selection","方向边或种子不符");
            var def=(ILocalLinearPatternFeatureData)fm.CreateDefinition((int)swFeatureNameID_e.swFmLocalLPattern);
            def.D1EndCondition=source.I("end");
            def.D1ReverseDirection=source.B("reverse");
            def.D1Spacing=s.N("spacing_mm")/1000;
            def.D1TotalInstances=s.I("count");
            def.D2TotalInstances=1;
            def.ForceUseSeedConfiguration=source.B("force_config");
            data=def;
        }else{
            var md=(IMirrorComponentFeatureData)fm.CreateDefinition((int)swFeatureNameID_e.swFmMirrorComponent);
            md.MirrorPlane=PatternRef(d,source,"plane");
            md.MirrorType=source.I("mirror_type");
            md.ComponentsToInstanceAlignToComponentOrigin=Strings(source["inputs"])
                .Select(n=>new DispatchWrapper(PatternMember(d,map[n]))).ToArray();
            md.ComponentOrientationsAlignToComponentOrigin=Values(source["orientations"]).Select(x=>Convert.ToInt32(x)).ToArray();
            md.ForceUseSeedConfiguration=source.B("mirror_force_config");
            data=md;
        }
        var f=fm.CreateFeature(data);
        d.ClearSelection2(true);
        if(f==null){
            int errors=fm.GetCreateFeatureErrors(out object msgs,out string featureType);
            throw new JobError("pattern_create",name+" "+featureType+" "+errors+" "+Json(msgs));
        }
        int id=f.GetID();
        C.Report("pattern.created",new{name,id,kind=f.GetTypeName2(),label=f.Name});
        Check(f.GetTypeName2()==type&&id!=source.I(mirror?"mirror_id":"linear_id"),"pattern_identity",name);
        if(f.Name!=name)f.Name=name;
        // The edits here affect only assembly pattern features. Full rebuilds bracket
        // the complete operation and both sides of the spacing and restoration checks.
        Check(d.ForceRebuild3(true),"pattern_rebuild",name);
        var current=NamedFeature(d,name,type);
        Check(current.GetID()==id&&current.GetErrorCode2(out bool warn)==0&&!warn,"pattern_rebuild",name);
        return current;
    }
    // Only generated instances may change their names. Never pair arbitrary coincident
    // fasteners elsewhere in the assembly, even if they use the same configuration.
    static void MapPatternMembers(IModelDoc2 d,IFeature feature,string[] original,ProbeState before,Dictionary<string,string> map){
        var members=GeneratedMembers(feature);
        Check(members.Length==original.Length,"pattern_count",feature.Name);
        var created=members.ToDictionary(n=>n,n=>ComponentState.Read(PatternMember(d,n)),CI);
        foreach(var old in original){
            var a=before.components[old];
            var matches=created.Where(kv=>CI.Equals(kv.Value.file,a.file)&&kv.Value.config==a.config&&
                  kv.Value.fixed_position==a.fixed_position&&kv.Value.pose.Zip(a.pose,(x,y)=>Math.Abs(x-y))
                  .Select((delta,i)=>delta<=(i<9?.00001:.002)).All(b=>b)).Select(kv=>kv.Key).ToArray();
            Check(matches.Length==1,"pattern_pose",old+" 位姿对应数 "+matches.Length+" "+Json(created));
            map.Add(old,matches[0]);created.Remove(matches[0]);
        }
    }
    static void PatternSurvivors(ProbeState before,ProbeState now,Dictionary<string,string> map){
        Check(now.rebuilt&&now.errors.Length==0&&now.mate_names.SequenceEqual(before.mate_names)&&
              map.Count==now.components.Count&&map.Values.Distinct(CI).Count()==map.Count,
              "pattern_survivors","配合或实例集合发生非预期变化 "+Json(now.errors.Take(3)));
        foreach(var pair in map){
            var a=before.components[pair.Key];
            Check(now.components.TryGetValue(pair.Value,out var b)&&CI.Equals(a.file,b.file)&&
                a.config==b.config&&a.fixed_position==b.fixed_position,"pattern_component",pair.Value);
            ComparePose(b.pose,a.pose,pair.Value);
        }
    }
    void CompareRecipe(IModelDoc2 d,D source,D result,Dictionary<string,string> map){
        foreach(var key in new[]{"axis","plane"}){
            var original=PatternRef(d,source,key);
            var current=PatternRef(d,result,key);
            Check(Sw.IsSame(original,current)==1||source.S(key)==result.S(key),"pattern_reference",key+" 引用已变化");
        }
        foreach(var key in new[]{"reverse","end","rotate","axis_type","mirror_type","force_config","mirror_force_config"})
            Check(Equals(source[key],result[key]),"pattern_definition",key+" 变化");
        foreach(var key in new[]{"row","mirror_members"})
            Check(new HashSet<string>(Strings(source[key]).Select(n=>map[n]),CI).SetEquals(Strings(result[key])),
                "pattern_members",key+" 归属变化");
        var order=Strings(source["inputs"]).Select(n=>map[n]).ToArray();
        var directions=Numbers(source["orientations"]);
        var actual=Strings(result["inputs"]);var values=Numbers(result["orientations"]);
        for(int i=0;i<actual.Length;i++){
            int j=Array.FindIndex(order,n=>CI.Equals(n,actual[i]));
            Check(j>=0&&directions[j]==values[i],"pattern_orientation",actual[i]);
        }
    }
    Dictionary<string,string> RecreatePattern(IModelDoc2 d,D s,D source,ProbeState before){
        PatternScope(s,source,before);
        PatternRef(d,source,"plane");PatternRef(d,source,"axis");
        var remove=new HashSet<string>(PatternNames(source),CI);
        var map=before.components.Keys.Where(n=>!remove.Contains(n)).ToDictionary(n=>n,n=>n,CI);
        DropPattern(d,s.S("mirror"),"MirrorCompFeat",source.I("mirror_id"));
        DropPattern(d,s.S("linear"),"LocalLPattern",source.I("linear_id"));
        PatternSurvivors(before,ProbeFrame(d,new List<FitPair>(),true),map);
        foreach(bool mirror in new[]{false,true}){
            var feature=MakePattern(d,s,source,map,mirror);
            MapPatternMembers(d,feature,Strings(source[mirror?"mirror_members":"row"]),before,map);
            PatternSurvivors(before,ProbeFrame(d,new List<FitPair>(),true),map);
        }
        return map;
    }
}
}
