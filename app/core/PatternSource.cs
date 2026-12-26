using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void PatternPlan(D s,SortedDictionary<string,string> files,int steps){
        s.Only("op action file config sha256 carrier_sha256 shaft_sha256 origin linear mirror seed count spacing_mm trial_mm fit");
        string file=Base(s.S("file"));
        Check(steps==1&&file.EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase)&&
            files.TryGetValue(file,out var sha)&&CI.Equals(sha,s.S("sha256")),"pattern_source","要求单步、同版本参考装配");
        s.S("config");s.S("origin");s.S("seed");
        Check(s.S("linear")!=s.S("mirror")&&new[]{"read","trial","replay"}.Contains(s.S("action")),"pattern_recipe","需指定线性阵列、镜向和操作");
        FitPlan(s.Obj("fit"),new HashSet<string>(files.Keys,CI));
        var fit=s.Obj("fit");
        Check(files.TryGetValue(fit.S("carrier"),out var plate)&&CI.Equals(plate,s.S("carrier_sha256")),
            "pattern_carrier","承载件版本不匹配");
        if(files.TryGetValue(fit.S("shaft"),out var shaft))
            Check(CI.Equals(shaft,s.S("shaft_sha256")),"pattern_shaft","种子零件版本不匹配");
        else Check(!s.ContainsKey("shaft_sha256"),"pattern_shaft","装配内嵌件由装配版本和 API 归属核实");
        Check(s.I("count")>=2&&s.I("count")<=500&&s.I("count")*2==s.Obj("fit").I("expected")&&
            s.N("spacing_mm")>0&&s.N("trial_mm")>0&&Math.Abs(s.N("trial_mm")-s.N("spacing_mm"))>.001&&
            s.Obj("fit").ContainsKey("seat_radius_mm"),"pattern_recipe","检查阵列数量、试改间距和座面采样半径");
    }
}
public sealed partial class Batch {
    static IFeature NamedFeature(IModelDoc2 doc,string name,string type){
        var f=((IAssemblyDoc)doc).FeatureByName(name) as IFeature;
        Check(f!=null&&CI.Equals(f.Name,name)&&f.GetTypeName2()==type&&Suppressed(f)==false,"pattern_feature",name+" / "+type);
        return f;
    }
    static string[] GeneratedMembers(IFeature f){
        var names=new List<string>();
        int count=0;
        for(var m=f.GetFirstSubFeature() as IFeature;m!=null;m=m.GetNextSubFeature() as IFeature){
            Check(++count<10000,"pattern_limit",f.Name);
            if(!ComponentNode(m.GetTypeName2()))continue;
            Check(Values(m.GetParents()).Cast<IFeature>().Any(x=>x.GetID()==f.GetID()&&x.Name==f.Name),"pattern_parent",m.Name);
            names.Add(m.Name);
        }
        return names.ToArray();
    }
    static string ObjectKind(object o)=>o is IEdge?"edge":o is IFace2?"face":o is IRefPlane?"plane":
        o is IFeature f?f.GetTypeName2():o is IComponent2?"component":o==null?"null":"other";
    static string InstanceName(object o)=>o is IComponent2 c?c.Name2:o is IFeature f?f.Name:null;
    D PatternRecipe(IModelDoc2 d,D s){
        string linear=s.S("linear"),mirror=s.S("mirror"),seed=s.S("seed");
        var q=new D();
        var lin=NamedFeature(d,linear,"LocalLPattern");
        var parameters=PatternParameters(lin);
        Check(parameters!=null&&parameters.I("d1")==s.I("count")&&parameters.I("d2")==1&&parameters.I("skipped_count")==0&&
            parameters.I("seed_count")==1&&Strings(parameters.V("seeds")).SequenceEqual(new[]{seed}),"pattern_seed",linear);
        Near(parameters.N("spacing_mm"),s.N("spacing_mm"),.0001,linear+" 原间距");
        q["parameters"]=parameters;
        string[] row=GeneratedMembers(lin);
        string[] other=GeneratedMembers(NamedFeature(d,mirror,"MirrorCompFeat"));
        Check(row.Length==s.I("count")-1&&other.Length==s.I("count"),"pattern_members","成员数异常");
        q["row"]=row;q["mirror_members"]=other;
        q["linear_id"]=lin.GetID();
        C.Report("pattern.direction",linear);
        var def=(ILocalLinearPatternFeatureData)lin.GetDefinition();
        Check(def.AccessSelections(d,null),"pattern_access",linear);
        try{
            object axis=def.D1Axis;
            q["axis_kind"]=ObjectKind(axis);
            q["axis_type"]=def.GetD1AxisType();
            q["axis"]=Persist(d,axis);
            q["reverse"]=def.D1ReverseDirection;
            q["end"]=def.D1EndCondition;
            q["rotate"]=def.RotateInstances;
            q["force_config"]=def.ForceUseSeedConfiguration;
            q["modified_count"]=Values(def.GetModifiedInstances()).Length;
        }finally{def.ReleaseSelectionAccess();d.ClearSelection2(true);}
        CheckDocs();
        C.Report("pattern.mirror",mirror);
        var m=NamedFeature(d,mirror,"MirrorCompFeat");
        q["mirror_id"]=m.GetID();
        var md=m.GetDefinition() as IMirrorComponentFeatureData;
        Check(md!=null&&md.AccessSelections(d,null),"pattern_access",mirror);
        try{
            var plane=md.MirrorPlane;
            q["plane_kind"]=ObjectKind(plane);
            q["plane"]=Persist(d,plane);
            q["mirror_type"]=md.MirrorType;
            q["mirror_force_config"]=md.ForceUseSeedConfiguration;
            q["orientations"]=Values(md.ComponentOrientationsAlignToComponentOrigin).Select(x=>Convert.ToInt32(x)).ToArray();
            q["inputs"]=Values(md.ComponentsToInstanceAlignToComponentOrigin).Select(InstanceName).ToArray();
            q["aligned_count"]=Values(md.ComponentsToInstanceAlignToSelection).Length;
            q["opposite_count"]=Values(md.OppositeHandComponents).Length;
        }finally{md.ReleaseSelectionAccess();d.ClearSelection2(true);}
        CheckDocs();
        return q;
    }
    object Pattern(D s){
        string file=s.S("file"),action=s.S("action");
        Check(CI.Equals(FileHash(C.FileOf(file)),s.S("sha256")),"pattern_source",file);
        StoredReferences(file);
        var root=Open(s,Plan.Writes(s));
        Check(root.GetConfigurationCount()==1&&root.ForceRebuild3(false),"pattern_baseline",file);
        var seed=PatternMember(root,s.S("seed"));
        if(!s.ContainsKey("shaft_sha256")){
            var part=seed.GetModelDoc2() as IModelDoc2;
            Check(seed.IsVirtual&&part!=null&&CI.Equals(TraceOwner(part,Values(Sw.GetDocuments()).Cast<IModelDoc2>()),file),
                "pattern_shaft","内嵌件所属装配不匹配");
        }else Check(!seed.IsVirtual&&Same(seed.GetPathName(),C.FileOf(s.Obj("fit").S("shaft"))),
            "pattern_shaft","外部种子路径不匹配");
        var pairs=CaptureFits(root,s.Obj("fit"));
        var baseline=ProbeFrame(root,pairs,true);
        baseline.ValidateBase(s.Obj("fit"));
        var recipe=PatternRecipe(root,s);
        C.Save("recipe-"+(C.Index+1),recipe);
        string tag="pattern-"+(C.Index+1);
        if(action!="read"){
            bool save=Plan.Writes(s);
            if(save)RequireWrite(root,C.FileOf(file));else Check(root.IsOpenedReadOnly(),"not_readonly",file);
            var mapping=RecreatePattern(root,s,recipe,baseline);
            var actual=PatternRecipe(root,s);
            var fits=CaptureFits(root,s.Obj("fit"));
            var rebuilt=ProbeFrame(root,fits,root.ForceRebuild3(false));
            rebuilt.ValidateBase(s.Obj("fit"));
            PatternScope(s,actual,rebuilt);
            PatternSurvivors(baseline,rebuilt,mapping);
            SamePatternFits(baseline.fits,rebuilt.fits,mapping);
            CompareRecipe(root,recipe,actual,mapping);
            var test=PatternTest(root,s,actual,rebuilt,fits);
            if(save)SaveModel(root,s);
            C.SaveArtifact(tag,new{file,config=Active(root),action,recipe,baseline,mapping,actual,rebuilt,test,
                origin=s.S("origin"),sha256=s.S("sha256"),saved=save,cad_release="not_assessed"});
            return new{file,config=Active(root),action,report=tag+".json",fits=fits.Count,saved=save,patterns=2,
                components=rebuilt.components.Count,mates=rebuilt.mate_names.Length,restored=true};
        }
        C.SaveArtifact(tag,new{file,config=Active(root),action,recipe,baseline});
        return new{file,config=Active(root),action,report=tag+".json",fits=pairs.Count,saved=false};
    }
}
}
