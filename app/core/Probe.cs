using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void ProbePlan(D s,HashSet<string> files){
        s.Only("op file config target target_config cases fit");
        RequireDoc(s,files);
        string file=s.S("file"),target=Base(s.S("target"));
        Check(CI.Equals(Path.GetExtension(file),".sldasm")&&files.Contains(target)&&
              (CI.Equals(target,file)||CI.Equals(Path.GetExtension(target),".sldprt")),"bad_scope","probe 只改当前装配阵列或直属零件的尺寸");
        s.S("config");s.S("target_config");
        FitPlan(s.Obj("fit"),files);
        var cases=s.Items("cases");
        var seen=new HashSet<string>(CI);
        Check(cases.Length>0&&cases.Length<=100,"bad_cases","每步 1 到 100 组试验");
        foreach(var row in cases){
            row.Only("name set");
            var edits=row.Items("set");
            Check(seen.Add(row.S("name"))&&edits.Length>0&&edits.Length<=100,"bad_cases","试验名称不能重复且至少指定一项变化");
            Changes(edits);
            foreach(var e in edits){
                Check(e.S("name").Contains("@")&&e.S("unit","mm")!="count","probe_dimension","试验限定长度或角度驱动尺寸");
                if(CI.Equals(target,file))Check(e.N("to")>0,"probe_dimension","阵列间距或角度必须大于零");
            }
        }
    }
}
public sealed partial class Batch {
    sealed class ProbeState {
        public Dictionary<string,ComponentState> components;
        public string[] mate_names;
        public object[] errors;
        public bool rebuilt;
        public D[] fits;
        public void ValidateBase(D fit){
            Check(rebuilt&&errors.Length==0,"probe_baseline","基线重建或配合错误 "+Json(errors.Take(4)));
            Check(fits.All(x=>x.S("state")=="aligned"&&(!fit.ContainsKey("seat_radius_mm")||x.I("seat_witnesses")==4)),
                "probe_baseline","基线存在未对齐、未覆盖或座面采样未通过的孔");
        }
        public D[] CompareComponents(ProbeState now){
            Check(components.Count==now.components.Count&&mate_names.SequenceEqual(now.mate_names),"topology_changed","实例数或配合名称变化");
            var moved=new List<D>();
            foreach(var x in components){
                var a=x.Value;
                Check(now.components.TryGetValue(x.Key,out var b)&&a.file==b.file&&a.config==b.config&&a.fixed_position==b.fixed_position,
                    "component_changed",x.Key+" 引用或固定状态改变");
                var delta=Sub(b.pose,a.pose);
                if(delta.Take(9).Any(v=>Math.Abs(v)>1e-6)||Length(delta.Skip(9).ToArray())>.0001)
                    moved.Add(new D{{"name",x.Key},{"translation_mm",delta.Skip(9).ToArray()},
                        {"rotation_changed",delta.Take(9).Any(v=>Math.Abs(v)>1e-6)},{"pose",b.pose}});
            }
            return moved.ToArray();
        }
    }
    ProbeState ProbeFrame(IModelDoc2 doc,List<FitPair> pairs,bool rebuilt){
        CheckDocs();
        var cs=new Dictionary<string,ComponentState>(CI);
        foreach(IComponent2 c in Values(((IAssemblyDoc)doc).GetComponents(true))){
            string name=c.Name2;int status=c.GetSuppression2();
            Check(status==2||status==3,"unresolved_component",name);
            Check(!cs.ContainsKey(name),"duplicate_component",name);
            cs.Add(name,ComponentState.Read(c));
        }
        var tree=Walk(doc);
        return new ProbeState{components=cs,mate_names=tree.Mates.Keys.OrderBy(n=>n,CI).ToArray(),
            errors=tree.MateErrors.Concat(tree.Errors).ToArray(),rebuilt=rebuilt,fits=pairs.Select(p=>MeasureFit(doc,p)).ToArray()};
    }
    static void AssertTrialTarget(IModelDoc2 target,D x,bool pattern){
        string name=x.S("name");
        var dim=Lookup(target,name);
        Check(dim.DrivenState==2&&!dim.ReadOnly,"not_driving",name);
        if(pattern){
            var feature=dim.GetFeatureOwner();
            Check(feature!=null&&new[]{"LocalCirPattern","LocalLPattern"}.Contains(feature.GetTypeName2()),"not_component_pattern",name);
        }
        AssertDimension(target,x,true);
    }
    object Probe(D s){
        string file=s.S("file"),subject=s.S("target");
        bool pattern=CI.Equals(file,subject);
        var w=s.Obj("fit");
        StoredReferences(file);
        var root=Open(s,false);
        Check(root.IsOpenedReadOnly(),"not_readonly",file);
        C.Report("probe.baseline",file);
        Check(root.ForceRebuild3(false),"rebuild_failed",file);
        CheckDocs();
        IModelDoc2 Target(){
            var doc=Values(Sw.GetDocuments()).Cast<IModelDoc2>().SingleOrDefault(x=>CI.Equals(x.GetPathName(),C.FileOf(subject)));
            Check(doc!=null&&Active(doc)==s.S("target_config"),"wrong_config",subject);
            return doc;
        }
        if(!pattern){
            var instances=Values(((IAssemblyDoc)root).GetComponents(true)).Cast<IComponent2>()
                .Where(c=>CI.Equals(c.GetPathName(),C.FileOf(subject))).ToArray();
            Check(instances.Length>0&&instances.All(c=>c.ReferencedConfiguration==s.S("target_config")),"bad_scope","需要同配置直属实例 "+subject);
        }
        var pairs=CaptureFits(root,w);
        var baseline=ProbeFrame(root,pairs,true);
        baseline.ValidateBase(w);
        var original=pattern?null:Snapshot(Target());
        var cases=new List<object>();
        int notAligned=0,overlaps=0,unknowns=0,failed=0;
        foreach(var test in s.Items("cases")){
            C.CancelPoint();Guard();
            string name=test.S("name");
            var edits=test.Items("set");
            foreach(var x in edits)AssertTrialTarget(Target(),x,pattern);
            var t=Stopwatch.StartNew();
            ProbeState changed=null;
            D[] moved=null;
            C.Report("probe.change",new{name,subject,edits});
            try{
                foreach(var x in edits)SetDim(Lookup(Target(),x.S("name")),x);
                if(!pattern)original.Unrelated(Snapshot(Target()),edits.Select(x=>x.S("name")));
                bool rebuilt=root.ForceRebuild3(false);
                foreach(var x in edits)AssertDimension(Target(),x);
                changed=ProbeFrame(root,pairs,rebuilt);
                moved=baseline.CompareComponents(changed);
            }finally{
                Guard();
                foreach(var x in edits.Reverse()){
                    var now=Lookup(Target(),x.S("name"));
                    if(Math.Abs(Value(now,x.S("unit","mm"))-x.N("from"))>1e-7)SetDim(now,x,true);
                }
                if(!pattern)original.SameAs(Snapshot(Target()));
                bool rebuilt=root.ForceRebuild3(false);
                var restored=ProbeFrame(root,pairs,rebuilt);
                restored.ValidateBase(w);
                Check(baseline.CompareComponents(restored).Length==0,"restore_pose","恢复后仍有实例漂移 "+name);
                for(int i=0;i<pairs.Count;i++)foreach(var key in new[]{"hole_center_mm","shaft_origin_mm","shaft_axis"})
                    Near(Numbers(restored.fits[i][key]),Numbers(baseline.fits[i][key]),.00001,name+" 恢复 "+key);
                foreach(var x in edits)AssertTrialTarget(Target(),x,pattern);
                C.Report("probe.restored",new{name,elapsed_ms=t.ElapsedMilliseconds});
            }
            var fits=changed.fits;
            double[] offsets=fits.Where(x=>x["offset_mm"]!=null).Select(x=>x.N("offset_mm")).ToArray();
            var summary=new{name,config=Active(root),subject,edits,changed.rebuilt,changed.errors,moved=moved.Length,
                moved_instances=moved.Select(x=>x.S("name")).ToArray(),count=fits.Length,
                aligned=fits.Count(x=>x.S("state")=="aligned"),radial_overlap=fits.Count(x=>x.S("state")=="radial_overlap"),
                unknown=fits.Length-offsets.Length,max_offset_mm=offsets.Length>0?(double?)offsets.Max():null,
                seated=w.ContainsKey("seat_radius_mm")?(int?)fits.Count(x=>x.I("seat_witnesses")==4):null,
                restored=true,elapsed_ms=t.ElapsedMilliseconds};
            cases.Add(new{name,summary,fits,moved});
            notAligned+=summary.count-summary.aligned-summary.unknown;
            overlaps+=summary.radial_overlap;
            unknowns+=summary.unknown;
            if(!changed.rebuilt||changed.errors.Length!=0)failed++;
        }
        string tag="probe-"+(C.Index+1);
        C.SaveArtifact(tag,new{file,config=Active(root),subject,pattern,baseline,pairs,cases});
        return new{file,config=Active(root),subject,pattern,report=tag+".json",components=baseline.components.Count,
            mates=baseline.mate_names.Length,cases=cases.Count,fits=pairs.Count,restored=true,saved=false,
            cases_with_errors_or_warnings=failed,offset_observations=notAligned,radial_overlaps=overlaps,
            unknown_observations=unknowns,cad_release="not_evaluated"};
    }
}
}
