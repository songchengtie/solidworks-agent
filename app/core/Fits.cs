using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void FitPlan(D w,HashSet<string> known){
        w.Only("carrier shaft feature bore_mm shaft_mm expected seat_radius_mm");
        Check(known.Contains(Base(w.S("carrier"))),"missing_file",w.S("carrier"));
        Base(w.S("shaft"));w.S("feature","");
        Check(w.N("bore_mm")>0&&w.N("shaft_mm")>0&&w.I("expected")>0,"bad_fit","需指定孔、轴直径和预期对数");
        if(w.ContainsKey("seat_radius_mm"))Check(w.N("seat_radius_mm")>w.N("bore_mm")/2,"bad_fit","座面采样点应在孔外");
    }
}
public sealed partial class Batch {
    sealed class FitPair {
        public string plate,bolt,hole_id,shaft_id,feature;
        public double? sample;
    }
    sealed class FitFace {
        public string Name,Feature;
        public double[][] Ends;
        public double[] Axis,Pose;
        public double Diameter;
        public IFace2 Face;
        public static FitFace From(IFace2 f,IComponent2 c,Surface sf,double[][] rims){
            var pose=Batch.Pose(c);
            return new FitFace{Name=c.Name2,Feature=(f.GetFeature() as IFeature)?.Name,Face=f,Diameter=2*sf.Radius,
                Ends=rims.Select(x=>GlobalPoint(x,pose)).ToArray(),Axis=GlobalPoint(sf.Axis,pose,true),Pose=pose};
        }
        public double Overlap(FitFace mate){
            var a=Ends.Select(p=>Dot(p,Axis)).ToArray();var b=mate.Ends.Select(p=>Dot(p,Axis)).ToArray();
            return Math.Min(a.Max(),b.Max())-Math.Max(a.Min(),b.Min());
        }
    }
    static IEnumerable<FitFace> FitFaces(IComponent2 c,bool hole,double diameter,string feature){
        foreach(IBody2 body in Values(c.GetBodies2(0)))foreach(IFace2 face in Values(body.GetFaces())){
            var sf=Surface.Read(face);
            if(sf==null||!sf.Cylinder||sf.Inner!=hole||Math.Abs(2*sf.Radius-diameter)>.0001)continue;
            var ends=Rims(sf);if(ends==null)continue;
            var data=FitFace.From(face,c,sf,ends);
            if(feature==""||CI.Equals(data.Feature,feature))yield return data;
        }
    }
    static List<FitPair> CaptureFits(IModelDoc2 doc,D w){
        var cs=Values(((IAssemblyDoc)doc).GetComponents(true)).Cast<IComponent2>().ToArray();
        var holes=cs.Where(x=>CI.Equals(Path.GetFileName(x.GetPathName()),w.S("carrier")))
            .SelectMany(c=>FitFaces(c,true,w.N("bore_mm"),w.S("feature",""))).ToList();
        var bolts=cs.Where(x=>CI.Equals(Path.GetFileName(x.GetPathName()),w.S("shaft")))
            .SelectMany(c=>FitFaces(c,false,w.N("shaft_mm"),"")).ToArray();
        var pairs=new List<FitPair>();
        foreach(var h in holes){
            var matches=bolts.Where(x=>Math.Abs(Dot(h.Axis,x.Axis))>.9999999&&
                LineGap(h.Ends[0],x.Ends[0],h.Axis)<=AxisTolerance&&h.Overlap(x)>AxisTolerance).ToArray();
            Check(matches.Length==1,"fit_count",h.Name+" "+h.Feature+" 孔 "+Json(h.Ends[0])+" 对应轴段 "+matches.Length);
            var b=matches[0];
            Check(CI.Equals(EntityOwner(h.Face),h.Name)&&CI.Equals(EntityOwner(b.Face),b.Name),"fit_owner","圆柱面组件不匹配");
            pairs.Add(new FitPair{plate=h.Name,bolt=b.Name,hole_id=Persist(doc,h.Face),shaft_id=Persist(doc,b.Face),feature=h.Feature,
                sample=w.ContainsKey("seat_radius_mm")?w.N("seat_radius_mm"):(double?)null});
        }
        Check(pairs.Count==w.I("expected")&&pairs.Select(p=>p.bolt).Distinct(CI).Count()==pairs.Count,
            "fit_count","孔轴不唯一或数量不符 "+pairs.Count+"/"+w.I("expected"));
        return pairs.OrderBy(p=>p.bolt,CI).ToList();
    }
    static FitFace ResolveFit(IModelDoc2 d,string id,string name,bool hole){
        var obj=d.Extension.GetObjectByPersistReference3(Convert.FromBase64String(id),out int code);
        Check(code==0&&obj is IFace2&&CI.Equals(EntityOwner(obj),name),"fit_identity",name+" 面身份不匹配 "+code);
        var sf=Surface.Read((IFace2)obj);
        Check(sf!=null&&sf.Cylinder&&sf.Inner==hole,"fit_surface",name);
        var ends=Rims(sf);
        Check(ends!=null,"fit_incomplete",name+" 圆柱面不完整");
        return FitFace.From((IFace2)obj,(IComponent2)((IEntity)obj).GetComponent(),sf,ends);
    }
    static double[] CrossAxis(double[] a,double[] b)=>new[]{a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]};
    static IEnumerable<Surface> PlaneFaces(FitFace f){
        var component=(IComponent2)((IEntity)f.Face).GetComponent();
        foreach(IBody2 body in Values(component.GetBodies2(0)))foreach(IFace2 face in Values(body.GetFaces())){
            var s=Surface.Read(face);
            if(s!=null&&!s.Cylinder&&Math.Abs(Dot(GlobalPoint(s.Axis,f.Pose,true),f.Axis))>.9999999)yield return s;
        }
    }
    static bool OnTrimmedPlane(Surface s,double[] pose,double[] point){
        var p=Local(point,pose);
        var closest=Numbers(s.Face.GetClosestPointOn(p[0]/1000,p[1]/1000,p[2]/1000));
        return closest.Length>=3&&Length(Sub(p,Times(closest.Take(3).ToArray(),1000)))<=AxisTolerance;
    }
    // Four coplanar witnesses on both trimmed faces. This is not a preload/contact-area proof.
    static int SeatSamples(FitFace h,FitFace b,double radius){
        var a=h.Axis;
        var radial=CrossAxis(a,Math.Abs(a[0])<.8?new[]{1.0,0,0}:new[]{0.0,1,0});
        radial=Times(radial,radius/Length(radial));
        var other=CrossAxis(a,radial);
        int best=0;
        var bolts=PlaneFaces(b).ToArray();
        foreach(var end in h.Ends)foreach(var plate in PlaneFaces(h)){
            var normal=GlobalPoint(plate.Axis,h.Pose,true);
            if(Math.Abs(Dot(Sub(end,GlobalPoint(plate.Point,h.Pose)),normal))>AxisTolerance)continue;
            foreach(var bolt in bolts){
                if(Dot(normal,GlobalPoint(bolt.Axis,b.Pose,true))>-.9999999)continue;
                if(Math.Abs(Dot(Sub(end,GlobalPoint(bolt.Point,b.Pose)),normal))>AxisTolerance)continue;
                var points=new[]{radial,other,Times(radial,-1),Times(other,-1)}.Select(t=>Sub(end,t));
                int passed=points.Count(p=>OnTrimmedPlane(plate,h.Pose,p)&&OnTrimmedPlane(bolt,b.Pose,p));
                best=Math.Max(best,passed);
                if(best==4)return best;
            }
        }
        return best;
    }
    static D MeasureFit(IModelDoc2 doc,FitPair p){
        var h=ResolveFit(doc,p.hole_id,p.plate,true);
        var b=ResolveFit(doc,p.shaft_id,p.bolt,false);
        Check(CI.Equals(h.Feature,p.feature),"fit_feature",p.plate+" 孔归属变化");
        bool parallel=Math.Abs(Dot(h.Axis,b.Axis))>.9999999;
        double gap=LineGap(h.Ends[0],b.Ends[0],h.Axis),overlap=h.Overlap(b);
        bool measured=parallel&&overlap>AxisTolerance;
        double clearance=(h.Diameter-b.Diameter)/2-gap;
        int? seats=p.sample.HasValue?(int?)SeatSamples(h,b,p.sample.Value):null;
        return new D{{"plate",p.plate},{"shaft",p.bolt},{"feature",p.feature},{"bore_mm",h.Diameter},{"shaft_mm",b.Diameter},
            {"hole_center_mm",Times(h.Ends[0].Zip(h.Ends[1],(x,y)=>x+y).ToArray(),.5)},
            {"shaft_origin_mm",b.Pose.Skip(9).ToArray()},{"shaft_axis",b.Axis},{"parallel",parallel},
            {"overlap_mm",parallel?(double?)overlap:null},{"offset_mm",measured?(double?)gap:null},
            {"remaining_radial_mm",measured?(double?)clearance:null},{"seat_witnesses",seats},
            {"state",!measured?"unknown":clearance<-.00001?"radial_overlap":gap>AxisTolerance?"offset":"aligned"}};
    }
}
}
