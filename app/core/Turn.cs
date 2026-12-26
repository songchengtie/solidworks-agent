using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void TurnPlan(D s,HashSet<string> files){
        s.Only("op file config cases method diagnostic");
        s.B("diagnostic");
        Check(new[]{"drag","absolute","angle"}.Contains(s.S("method","drag")),"turn_method","试转方式为 drag、absolute 或 angle");
        RequireDoc(s,files);s.S("config");
        Check(s.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase),"bad_scope","试转需要装配");
        var names=new HashSet<string>(CI);
        var cases=s.Items("cases");
        Check(cases.Length>0&&cases.Length<=100,"bad_cases","每步 1 至 100 项");
        foreach(var x in cases){
            x.Only("name component axis_mate angle_deg watch");
            x.S("axis_mate");x.S("component");
            if(x.ContainsKey("watch")){
                var w=x.Obj("watch");w.Only("feature bore_mm expected");w.S("feature");
                Check(w.N("bore_mm")>0&&w.I("expected")>0,"bad_watch","观察孔直径和数量必须为正");
            }
            Check(names.Add(x.S("name"))&&Math.Abs(x.N("angle_deg"))>=.01&&Math.Abs(x.N("angle_deg"))<180,
                "bad_turn","需不同试验名称，角度绝对值在 [0.01,180) 度内");
        }
    }
}
public sealed partial class Batch {
    // SW poses contain three basis vectors followed by the local origin in assembly mm.
    static double[] Along(double[] v,double[] axis,double rad){
        double cos=Math.Cos(rad),sin=Math.Sin(rad),z=Dot(v,axis)*(1-cos);
        var normal=CrossAxis(axis,v);
        return Enumerable.Range(0,3).Select(i=>cos*v[i]+sin*normal[i]+axis[i]*z).ToArray();
    }
    static double[] TurnPose(double[] pose,double[] center,double[] axis,double angle){
        double rad=angle*Math.PI/180;
        var result=new List<double>();
        for(int j=0;j<3;j++)result.AddRange(Along(pose.Skip(j*3).Take(3).ToArray(),axis,rad));
        result.AddRange(Along(Sub(pose.Skip(9).ToArray(),center),axis,rad).Zip(center,(x,y)=>x+y));
        return result.ToArray();
    }
    static double? ParallelAngle(double[] a,double[] b,double[] axis){
        int row=Enumerable.Range(0,3).OrderBy(i=>Math.Abs(Dot(a.Skip(3*i).Take(3).ToArray(),axis))).First();
        double[] Project(double[] pose){
            var v=pose.Skip(row*3).Take(3).ToArray();
            return Sub(v,Times(axis,Dot(v,axis)));
        }
        var u=Project(a);var v2=Project(b);
        double rad=Math.Atan2(Dot(CrossAxis(u,v2),axis),Dot(u,v2));
        for(int i=0;i<3;i++){
            var predicted=Along(a.Skip(i*3).Take(3).ToArray(),axis,rad);
            if(Length(Sub(predicted,b.Skip(i*3).Take(3).ToArray()))>.000001)return null;
        }
        return rad*180/Math.PI;
    }
    static IFeature FindAxialRefPlane(IComponent2 comp,double[] axis,out double[] normalGlobal){
        var pose=Pose(comp);
        double[][] stdN={new[]{0.0,0,1},new[]{0.0,1,0},new[]{1.0,0,0}}; // Front, Top, Right
        var planes=new List<IFeature>();
        for(var f=comp.FirstFeature() as IFeature;f!=null&&planes.Count<3;f=f.GetNextFeature() as IFeature)
            if(f.GetTypeName2()=="RefPlane")planes.Add(f);
        for(int i=0;i<planes.Count&&i<3;i++){
            var ng=GlobalPoint(stdN[i],pose,true);
            if(Math.Abs(Dot(ng,axis))<1e-5){normalGlobal=ng;return planes[i];}
        }
        normalGlobal=null;return null;
    }
    IFeature AngleTurn(IModelDoc2 d,string component,double[] axis,double angleDeg,out double[] driverInitialNormal,out double[] refNormal){
        var asm=(IAssemblyDoc)d;
        var driver=PatternMember(d,component);
        var fixedComp=Values(asm.GetComponents(true)).Cast<IComponent2>().FirstOrDefault(c=>c.IsFixed()&&!CI.Equals(c.Name2,component));
        Check(fixedComp!=null,"turn_no_fixed","angle 试转需要装配内存在固定参考组件");
        var pm=FindAxialRefPlane(driver,axis,out driverInitialNormal);
        var pr=FindAxialRefPlane(fixedComp,axis,out refNormal);
        Check(pm!=null&&pr!=null,"turn_no_plane","找不到平行于转轴的基准面");
        double dot=Math.Max(-1.0,Math.Min(1.0,Dot(driverInitialNormal,refNormal)));
        double curDeg=Math.Acos(dot)*180.0/Math.PI;
        double tgtDeg=curDeg+angleDeg;
        if(tgtDeg<0)tgtDeg=-tgtDeg;
        if(tgtDeg>179.9)tgtDeg=360.0-tgtDeg;
        d.ClearSelection2(true);
        Check(pm.Select2(false,1)&&pr.Select2(true,1),"turn_select_plane",component);
        var sm=(ISelectionMgr)d.SelectionManager;
        var a=(IAngleMateFeatureData)asm.CreateMateData(6);
        a.EntitiesToMate=new[]{new DispatchWrapper(sm.GetSelectedObject6(1,1)),new DispatchWrapper(sm.GetSelectedObject6(2,1))};
        a.IsAdvancedMate=false;a.MateAlignment=0;a.FlipDimension=false;
        a.Angle=tgtDeg*Math.PI/180.0;
        d.ClearSelection2(true);
        var ft=asm.CreateMate(a) as IFeature;
        Check(ft!=null,"turn_angle_mate","无法创建临时角度驱动配合");
        return ft;
    }
    bool SolveTurn(IModelDoc2 d,string name,double[] target){
        var data=new double[16];Array.Copy(target,data,12);
        data[12]=1;
        for(int i=9;i<12;i++)data[i]/=1000;
        var transform=(MathTransform)((IMathUtility)Sw.GetMathUtility()).CreateTransform(data);
        Check(transform!=null,"turn_transform",name);
        return PatternMember(d,name).SetTransformAndSolve3(transform,true);
    }
    // Like the existing rc6_drag.py test, apply small relative steps through SW's drag
    // solver. A direct pose request followed by rebuild need not drive a gear mate.
    bool DragTurn(IModelDoc2 d,string component,double[] center,double[] axis,double angle,bool restoring=false){
        Guard();
        if(Math.Abs(angle)<1e-8)return true;
        var mu=(IMathUtility)Sw.GetMathUtility();
        int n=Math.Max(1,(int)Math.Ceiling(Math.Abs(angle)-1e-8));
        var move=(MathTransform)mu.CreateTransformRotateAxis(mu.CreatePoint(Times(center,.001)),
            mu.CreateVector(axis),angle*Math.PI/(180*n));
        for(int i=0;i<n;i++){
            if(i%8==0){Guard();if(!restoring)C.CancelPoint();}
            var op=(IDragOperator)((IAssemblyDoc)d).GetDragOperator();
            if(op==null||!op.AddComponent(PatternMember(d,component),false))return false;
            op.CollisionDetectionEnabled=false;op.DynamicClearanceEnabled=false;
            op.TransformType=2;op.DragMode=2;op.UseAbsoluteTransform=false;
            op.ApplyToThisConfiguration=true;op.IsRelaxationEval=false;
            if(i==0)C.Report("turn.operator",new{op.DragMode,op.IsDragSpecific,op.IsRelaxationEval,op.TransformType,
                op.UseAbsoluteTransform,op.ApplyToThisConfiguration});
            if(!op.BeginDrag())return false;
            try{if(!op.Drag(move))return false;}
            finally{Check(op.EndDrag(),"turn_end",component);}
        }
        return true;
    }
    static D TurnAxis(IModelDoc2 d,Tree tree,string mateName,string component){
        Check(tree.Mates.TryGetValue(mateName,out var f)&&f.GetSpecificFeature2() is IMate2,"turn_axis",mateName);
        var axisMate=MateRow(f,(IMate2)f.GetSpecificFeature2(),Leaf(d),Active(d));
        Check(ActiveMate(axisMate)&&axisMate.I("type")==1&&Ends(axisMate).Count()==2,"turn_axis",mateName+" 需要有效同心配合");
        var refs=Ends(axisMate).ToArray();
        Check(refs.Count(x=>CI.Equals(x.V("component") as string,component))==1&&refs.All(x=>
              (x.V("surface") as string)=="cylinder"||(x.V("curve") as string)=="circle"),"turn_axis",mateName+" 轴未核实");
        var a=Numbers(refs[0]["axis"]);var b=Numbers(refs[1]["axis"]);
        Check(Math.Abs(Dot(a,b))>.9999999&&LineGap(Numbers(refs[0]["point_mm"]),Numbers(refs[1]["point_mm"]),a)<=AxisTolerance,
            "turn_axis","两端轴线不重合");
        return refs.First(x=>CI.Equals(x.V("component") as string,component));
    }
    static double[] BoreCenter(FitFace h)=>Times(h.Ends[0].Zip(h.Ends[1],(a,b)=>a+b).ToArray(),.5);
    static D[] TurnHoles(IModelDoc2 d,string name,D x){
        if(!x.ContainsKey("watch"))return Array.Empty<D>();
        var w=x.Obj("watch");
        var holes=FitFaces(PatternMember(d,name),true,w.N("bore_mm"),w.S("feature"))
            .Select(h=>new D{{"token",Persist(d,h.Face)},{"center",BoreCenter(h)},{"axis",h.Axis}}).ToArray();
        Check(holes.Length==w.I("expected"),"turn_bores",name+" 观察孔数 "+holes.Length);
        return holes;
    }
    static D[] BoreMotion(IModelDoc2 d,string name,D x,D[] holes,bool restore=false){
        return holes.Select(item=>{
            var h=ResolveFit(d,item.S("token"),name,true);
            var before=Numbers(item["center"]);var after=BoreCenter(h);var a=Numbers(item["axis"]);
            Check(h.Feature==x.Obj("watch").S("feature"),"turn_bores",name+" 孔特征变化");
            Near(h.Diameter,x.Obj("watch").N("bore_mm"),.0001,name+" 孔径");
            if(restore){
                Near(after,before,.0001,name+" 恢复孔心");
                Near(h.Axis,a,.000001,name+" 恢复轴向");
            }
            return new D{{"feature",h.Feature},{"bore_mm",h.Diameter},{"before_mm",before},{"after_mm",after},
                {"offset_mm",Math.Abs(Dot(h.Axis,a))>.9999999?(double?)LineGap(before,after,a):null}};
        }).ToArray();
    }
    object Turn(D s){
        string file=s.S("file"),method=s.S("method","drag");
        StoredReferences(file);
        var doc=Open(s,false);
        Check(doc.IsOpenedReadOnly(),"not_readonly",file);
        var active=Sw.ActiveDoc as IModelDoc2;
        Check(active!=null&&Same(active.GetPathName(),doc.GetPathName()),"turn_activate",file);
        CheckDocs();
        var pairs=new List<FitPair>();
        var before=ProbeFrame(doc,pairs,doc.ForceRebuild3(false));
        Check(before.rebuilt&&before.errors.All(o=>s.B("diagnostic")&&Parse(Json(o)).B("warning")),
            "turn_baseline",file+" 基线重建或特征错误 "+Json(before.errors.Take(3)));
        C.Report("turn.baseline",new{method,active=(Sw.ActiveDoc as IModelDoc2)?.GetTitle(),model_visible=doc.Visible,
            view=doc.ActiveView!=null,command=Sw.CommandInProgress,baseline=before.errors});
        var cases=new List<object>();int missed=0,recovered=0;
        foreach(var x in s.Items("cases")){
            Guard();C.CancelPoint();
            string component=x.S("component"),name=x.S("name");
            Check(before.components.TryGetValue(component,out var driver)&&!driver.fixed_position,"turn_component",component);
            var reference=TurnAxis(doc,Walk(doc,false,true),x.S("axis_mate"),component);
            var center=Numbers(reference["point_mm"]);var axis=Numbers(reference["axis"]);
            int major=Enumerable.Range(0,3).OrderByDescending(i=>Math.Abs(axis[i])).First();
            axis=Times(axis,(axis[major]<0?-1:1)/Length(axis));
            var target=TurnPose(driver.pose,center,axis,x.N("angle_deg"));
            var holes=TurnHoles(doc,component,x);
            D[] observed=null;
            C.Report("turn.solve",new{name,component,axis,center,method});
            var timer=Stopwatch.StartNew();
            bool accepted=false;D[] moved=null;ProbeState after=null;D[] dragged=null;
            string recovery="reverse";
            D[] residual=Array.Empty<D>();
            IFeature tempAngleMate=null;
            try{
                if(method=="angle"){
                    tempAngleMate=AngleTurn(doc,component,axis,x.N("angle_deg"),out _,out _);
                    accepted=tempAngleMate!=null;
                    dragged=Array.Empty<D>();
                    bool rb=doc.ForceRebuild3(false);
                    doc.ClearSelection2(true);
                    tempAngleMate.Select2(false,0);
                    doc.Extension.DeleteSelection2(0);
                    doc.ClearSelection2(true);
                    tempAngleMate=null;
                    after=ProbeFrame(doc,pairs,rb);
                }else{
                    accepted=method=="drag"?DragTurn(doc,component,center,axis,x.N("angle_deg")):SolveTurn(doc,component,target);
                    dragged=before.CompareComponents(ProbeFrame(doc,pairs,true));
                    after=ProbeFrame(doc,pairs,doc.ForceRebuild3(false));
                }
                observed=BoreMotion(doc,component,x,holes);
                moved=before.CompareComponents(after);
            }finally{
                Guard();
                if(tempAngleMate!=null){
                    doc.ClearSelection2(true);
                    tempAngleMate.Select2(false,0);
                    doc.Extension.DeleteSelection2(0);
                    doc.ClearSelection2(true);
                }
                var actual=ParallelAngle(driver.pose,Pose(PatternMember(doc,component)),axis);
                bool reset=method=="drag"&&actual.HasValue?DragTurn(doc,component,center,axis,-actual.Value,true):
                    SolveTurn(doc,component,driver.pose);
                var restored=ProbeFrame(doc,pairs,doc.ForceRebuild3(false));
                var drift=before.CompareComponents(restored);
                if(drift.Length>0&&s.B("diagnostic")){
                    // Independent, freely rotating components can retain a different angle.
                    // Preserve that evidence. Discard this unsaved trial and verify the
                    // entire reloaded baseline before admitting another diagnostic trial.
                    residual=drift;recovery="discard_and_reopen";recovered++;
                    C.Report("turn.drift",new{name,instances=drift.Select(m=>m.S("name")).ToArray()});
                    Check(doc.IsOpenedReadOnly()&&restored.rebuilt&&Json(restored.errors)==Json(before.errors),
                        "turn_restore",name+" 反转后重建或状态异常");
                    doc=null;DrainObjects();Close();
                    doc=Open(s,false);
                    Check(doc.IsOpenedReadOnly(),"not_readonly",file);
                    restored=ProbeFrame(doc,pairs,doc.ForceRebuild3(false));
                    drift=before.CompareComponents(restored);
                }
                BoreMotion(doc,component,x,holes,true);
                Check(restored.rebuilt&&Json(restored.errors)==Json(before.errors)&&drift.Length==0&&Active(doc)==s.S("config"),
                    "turn_restore",name+" 还原后漂移或约束错误 "+Json(drift.Take(3)));
                C.Report("turn.restored",new{name,reset,recovery});
            }
            var pose=after.components[component].pose;
            bool reached=accepted&&after.rebuilt&&Json(after.errors)==Json(before.errors)&&target.Zip(pose,(a,b)=>Math.Abs(a-b))
                .Select((value,index)=>value<(index<9?.00001:.002)).All(v=>v);
            if(!reached)missed++;
            var changes=moved.Select(row=>{
                var initial=before.components[row.S("name")].pose;
                var current=Numbers(row["pose"]);
                double cos=(Dot(initial.Take(9).ToArray(),current.Take(9).ToArray())-1)*.5;
                return new{component=row.S("name"),angle_deg=ParallelAngle(initial,current,axis),
                    magnitude_deg=Math.Acos(Math.Max(-1,Math.Min(1,cos)))*180/Math.PI,translation_mm=row["translation_mm"]};
            }).ToArray();
            var summary=new{name,method,config=Active(doc),driver=component,axis_mate=x.S("axis_mate"),axis,center_mm=center,
                requested_deg=x.N("angle_deg"),actual_deg=ParallelAngle(driver.pose,pose,axis),
                accepted,reached,after.rebuilt,after.errors,changes,observed,restored=true,recovery,
                residual=residual.Select(r=>r.S("name")).ToArray(),elapsed_ms=timer.ElapsedMilliseconds,
                evidence="assembly_solver",tooth_contact="not_evaluated"};
            cases.Add(new{name,summary,moved,before_rebuild=dragged,residual});
        }
        string tag="turn-"+(C.Index+1);
        C.SaveArtifact(tag,new{file,config=Active(doc),baseline=before,cases});
        return new{file,config=Active(doc),cases=cases.Count,missed,recovered,baseline_warnings=before.errors.Length,
            report=tag+".json",saved=false,restored=true,cad_release="not_evaluated"};
    }
}
}
