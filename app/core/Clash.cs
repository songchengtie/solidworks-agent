using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Plan {
    static void ClashPlan(D s,HashSet<string> files){
        s.Only("op file config rebuild");
        RequireDoc(s,files);
        string rb=s.S("rebuild","full");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldasm") && !String.IsNullOrWhiteSpace(s.S("config")),
              "bad_scope","请指定装配文件和配置");
    }
}

public sealed partial class Batch {
    static D[] ClashInstances(IAssemblyDoc root){
        var rows=new List<D>();
        foreach(IComponent2 c in Values(root.GetComponents(false))){
            int state=c.GetSuppression2();
            var item=new D{{"name",c.Name2},{"file",Path.GetFileName(c.GetPathName())},
                           {"config",c.ReferencedConfiguration},{"suppression",state}};
            if(state==2||state==3)item["pose"]=Pose(c);
            rows.Add(item);
        }
        Check(rows.Count>0 && rows.Select(x=>x.S("name")).Distinct(CI).Count()==rows.Count,
              "invalid_components","组件为空或实例名重复");
        return rows.OrderBy(x=>x.S("name"),CI).ToArray();
    }
    static bool[] ClashFlags(IInterferenceDetectionMgr m){
        return new[]{m.TreatCoincidenceAsInterference,m.TreatSubAssembliesAsComponents,
                     m.ShowIgnoredInterferences,m.IgnoreHiddenBodies,m.IncludeMultibodyPartInterferences,
                     m.MakeInterferingPartsTransparent,m.UseTransform};
    }
    static void ApplyClashFlags(IInterferenceDetectionMgr m,bool[] b){
        m.TreatCoincidenceAsInterference=b[0];
        m.TreatSubAssembliesAsComponents=b[1];
        m.ShowIgnoredInterferences=b[2];
        m.IgnoreHiddenBodies=b[3];
        m.IncludeMultibodyPartInterferences=b[4];
        m.MakeInterferingPartsTransparent=b[5];
        m.UseTransform=b[6];
    }
    object Clash(D step){
        var name=step.S("file");
        StoredReferences(name);
        var doc=OpenReadCached(step,out bool wasRebuilt);
        Check(doc.IsOpenedReadOnly(),"unexpected_write","只读打开失败");
        bool rebuilt=EnsureRebuild(doc,step.S("rebuild","full"),wasRebuilt);
        if(rebuilt&&step.S("rebuild","full")=="full")cachedReadRebuilt=true;
        CheckDocs();
        var root=(IAssemblyDoc)doc;
        var components=ClashInstances(root);
        var componentNames=new HashSet<string>(components.Select(x=>x.S("name")),CI);
        var mgr=(IInterferenceDetectionMgr)root.InterferenceDetectionManager;
        Check(mgr!=null,"manager","无法取得干涉检查器");
        var original=ClashFlags(mgr);
        var profile=new[]{false,false,true,false,true,false,false};
        var rows=new List<D>();
        int count=-1;
        long detectMs=0,witnessMs=0,recheckMs=0,withinMs=0,crossMs=0,otherMs=0,maxHitMs=0;
        int within=0,cross=0,other=0;
        string[] maxHitNames=Array.Empty<string>();
        try{
            ApplyClashFlags(mgr,profile);
            Check(ClashFlags(mgr).SequenceEqual(profile),"options","干涉检查设置回读不符 "+Json(ClashFlags(mgr)));
            C.Report("clash.start",new{file=name,components=components.Length});
            var detectSw=Stopwatch.StartNew();
            var collisions=Values(mgr.GetInterferences());
            count=mgr.GetInterferenceCount();
            detectSw.Stop();
            detectMs=detectSw.ElapsedMilliseconds;
            Check(count==collisions.Length,"interference_count","干涉条数不一致 "+count+"/"+collisions.Length);
            C.Report("clash.detected",new{file=name,count,detect_ms=detectMs});
            var witnessSw=Stopwatch.StartNew();
            long lastReportMs=-5000;
            for(int idx=0;idx<collisions.Length;idx++){
                C.CancelPoint();
                var hit=(IInterference)collisions[idx];
                var hitSw=Stopwatch.StartNew();
                var pair=Values(hit.Components).Cast<IComponent2>().Select(c=>c.Name2).OrderBy(x=>x,CI).ToArray();
                Check(pair.Length==hit.GetComponentCount() && pair.All(componentNames.Contains),
                      "pair_identity","干涉组件身份不明 "+Json(pair));
                var row=new D{{"names",pair},{"possible",hit.IsPossibleInterference},{"ignored",hit.Ignore},
                              {"reported",hit.Volume}};
                try{
                    var body=hit.GetInterferenceBody() as IBody2;
                    if(body!=null){
                        var props=Numbers(body.GetMassProperties(1));
                        Check(props.Length>=4,"interference_mass","未返回交叠体积");
                        row["body_mm3"]=props[3]*1e9;
                        row["centroid_mm"]=Times(props.Take(3).ToArray(),1000);
                    }
                }catch(Exception ex){
                    row["witness_error"]=Err(ex);
                }
                hitSw.Stop();
                long hitMs=hitSw.ElapsedMilliseconds;
                if(pair.Length==2&&CI.Equals(pair[0],pair[1])){within++;withinMs+=hitMs;}
                else if(pair.Length==2){cross++;crossMs+=hitMs;}
                else{other++;otherMs+=hitMs;}
                if(hitMs>maxHitMs){maxHitMs=hitMs;maxHitNames=pair;}
                rows.Add(row);
                long nowMs=witnessSw.ElapsedMilliseconds;
                int done=idx+1;
                if(done==collisions.Length||done%100==0||nowMs-lastReportMs>=5000){
                    lastReportMs=nowMs;
                    C.Report("clash.witness",new{index=done,total=count,within,cross,other,witness_ms=nowMs,within_ms=withinMs,cross_ms=crossMs,max_hit_ms=maxHitMs});
                }
            }
            witnessSw.Stop();
            witnessMs=witnessSw.ElapsedMilliseconds;
        }finally{
            try{
                ApplyClashFlags(mgr,original);
                Check(ClashFlags(mgr).SequenceEqual(original),"restore","干涉检查选项未恢复");
            }finally{
                mgr.Done();
            }
        }
        CheckDocs();
        var recheckSw=Stopwatch.StartNew();
        Check(Json(ClashInstances(root))==Json(components),"component_drift","运行干涉检查期间组件发生变化");
        recheckSw.Stop();
        recheckMs=recheckSw.ElapsedMilliseconds;
        var timings=new D{{"detect_ms",detectMs},{"witness_ms",witnessMs},{"recheck_ms",recheckMs},
                          {"within",within},{"within_ms",withinMs},{"cross",cross},{"cross_ms",crossMs},
                          {"other",other},{"other_ms",otherMs},{"max_hit_ms",maxHitMs},{"max_hit_names",maxHitNames}};
        string tag="clash-"+(C.Index+1);
        C.SaveArtifact(tag,new{file=name,config=Active(doc),rebuilt,components,count,hits=rows,timings,
                       original_flags=original,flags=profile,restored=true,saved=false,cad_release="not_assessed"});
        return new{file=name,config=Active(doc),rebuilt,components=components.Length,count,timings,
                   report=tag+".json",restored=true,saved=false,cad_release="not_assessed"};
    }
}
}

