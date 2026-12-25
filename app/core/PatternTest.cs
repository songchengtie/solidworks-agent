using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    static void SamePatternFits(D[] original,D[] current,Dictionary<string,string> map=null){
        Check(current.Length==original.Length,"fit_count","恢复或复开时匹配数量变化");
        foreach(var old in original){
            string name=map==null?old.S("shaft"):map[old.S("shaft")];
            var row=current.SingleOrDefault(q=>q.S("shaft")==name);
            Check(row!=null&&row.S("plate")==old.S("plate")&&row.S("feature")==old.S("feature"),"fit_identity",name);
            foreach(string key in new[]{"hole_center_mm","shaft_origin_mm","shaft_axis"})
                Near(Numbers(row[key]),Numbers(old[key]),.0001,name+" "+key);
            foreach(string key in new[]{"bore_mm","shaft_mm","overlap_mm","offset_mm","remaining_radial_mm"})
                Near(row.N(key),old.N(key),.0001,name+" "+key);
        }
    }
    object PatternTest(IModelDoc2 d,D s,D actual,ProbeState baseline,List<FitPair> pairs){
        string feature=s.S("linear");
        var driver=NamedFeature(d,feature,"LocalLPattern");
        var dims=new HashSet<string>(CI);
        int n=0;
        for(var dd=driver.GetFirstDisplayDimension() as IDisplayDimension;dd!=null;dd=driver.GetNextDisplayDimension(dd) as IDisplayDimension){
            Check(++n<10000,"dimension_limit",feature);
            IDimension dim=dd.GetDimension2(0);
            if(dim!=null&&dim.GetType()==0&&!dim.ReadOnly&&dim.DrivenState==2&&Math.Abs(Value(dim,"mm")-s.N("spacing_mm"))<.00001)
                dims.Add(DimKey(dim));
        }
        Check(dims.Count==1,"pattern_driver",feature+" 缺少唯一间距驱动尺寸 "+Json(dims));
        var change=new D{{"name",dims.Single()},{"unit","mm"},{"from",s.N("spacing_mm")},{"to",s.N("trial_mm")}};
        AssertTrialTarget(d,change,true);
        Guard();C.CancelPoint();C.Report("pattern.trial",change);
        ProbeState shifted=null;D[] moved=null;
        try{
            SetDim(Lookup(d,change.S("name")),change);
            shifted=ProbeFrame(d,pairs,d.ForceRebuild3(false));
            AssertDimension(d,change);
            Check(shifted.rebuilt&&shifted.errors.Length==0&&shifted.fits.All(x=>x.I("seat_witnesses")==4&&
                 (x.S("state")=="aligned"||x.S("state")=="offset")),"pattern_trial","试改时配合、径向间隙或座面采样有误");
            moved=baseline.CompareComponents(shifted);
            double step=Math.Abs(change.N("to")-change.N("from"));
            foreach(string key in new[]{"row","mirror_members"}){
                string[] members=Strings(actual[key]);
                var changes=moved.Where(x=>members.Contains(x.S("name"),CI)).ToArray();
                var delta=changes.Select(x=>Length(Numbers(x["translation_mm"]))).OrderBy(x=>x).ToArray();
                Near(delta,Enumerable.Range(1,s.I("count")-1).Select(i=>i*step).ToArray(),.0001,key+" 位移");
                foreach(var c in changes){
                    string name=c.S("name");
                    var fit=shifted.fits.Single(x=>x.S("shaft")==name);
                    Near(fit.N("offset_mm"),Length(Numbers(c["translation_mm"])),.0001,name+" 轴线偏移");
                }
            }
            Check(moved.Length==2*(s.I("count")-1)&&moved.All(x=>!x.B("rotation_changed"))&&
                  shifted.fits.Count(x=>x.S("state")=="aligned")==2,"pattern_trial","非阵列件移动、转向或未按间距随动");
        }finally{
            Guard();
            var now=Lookup(d,change.S("name"));
            if(Math.Abs(Value(now,"mm")-change.N("from"))>1e-7)SetDim(now,change,true);
            var restored=ProbeFrame(d,pairs,d.ForceRebuild3(false));
            restored.ValidateBase(s.Obj("fit"));
            AssertTrialTarget(d,change,true);
            Check(baseline.CompareComponents(restored).Length==0,"restore_pose","阵列试改还原后位姿漂移");
            SamePatternFits(baseline.fits,restored.fits);
            C.Report("pattern.restored",change);
        }
        var summary=new{name=feature,edit=change,shifted.rebuilt,shifted.errors,moved=moved.Length,count=pairs.Count,
            aligned=shifted.fits.Count(x=>x.S("state")=="aligned"),seated=shifted.fits.Count(x=>x.I("seat_witnesses")==4),
            max_offset_mm=shifted.fits.Max(x=>x.N("offset_mm")),restored=true};
        return new{summary,moved,fits=shifted.fits};
    }
    object ColdPattern(IModelDoc2 doc,D s,D saved,string hash){
        string file=s.S("file"),config=Active(doc);
        Check(saved.B("saved")&&saved.S("config")==config&&doc.ForceRebuild3(false),"pattern_reopen",file);
        var expected=saved.Obj("rebuilt");
        var before=new ProbeState{
            components=expected.Obj("components").ToDictionary(x=>x.Key,x=>Serializer().ConvertToType<ComponentState>(x.Value),CI),
            mate_names=Strings(expected["mate_names"]),fits=expected.Items("fits")};
        var recipe=PatternRecipe(doc,s);
        var actual=saved.Obj("actual");
        Check(actual.I("linear_id")==recipe.I("linear_id")&&actual.I("mirror_id")==recipe.I("mirror_id"),
            "pattern_identity","复开特征标识变化");
        var pairs=CaptureFits(doc,s.Obj("fit"));
        var after=ProbeFrame(doc,pairs,doc.ForceRebuild3(false));
        after.ValidateBase(s.Obj("fit"));
        PatternScope(s,recipe,after);
        Check(before.CompareComponents(after).Length==0,"pattern_reopen","复开后实例漂移");
        SamePatternFits(before.fits,after.fits);
        CompareRecipe(doc,actual,recipe,before.components.Keys.ToDictionary(n=>n,n=>n,CI));
        var test=PatternTest(doc,s,recipe,after,pairs);
        var stats=new{file,config,hash,fits=pairs.Count,components=after.components.Count,mates=after.mate_names.Length,
            patterns=2,restored=true,cad_release="not_assessed"};
        C.Save("checked-"+(C.Index+1),new{stats,recipe,after,test});
        return stats;
    }
}
}
