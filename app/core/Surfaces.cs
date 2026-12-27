using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    static double[] Sub(double[] a,double[] b)=>a.Zip(b,(u,v)=>u-v).ToArray();
    static double[] Times(double[] a,double scale)=>a.Select(x=>x*scale).ToArray();
    static double Dot(double[] a,double[] b)=>a.Zip(b,(u,v)=>u*v).Sum();
    static double Length(double[] a)=>Math.Sqrt(Dot(a,a));
    static double[] Local(double[] p,double[] pose,bool vector=false){
        var result=new double[3];
        for(int j=0;j<3;j++)for(int i=0;i<3;i++)result[j]+=(p[i]-(vector?0:pose[9+i]))*pose[j*3+i];
        return result;
    }
    sealed class Surface {
        public IFace2 Face;
        public double[] Point,Axis;
        public bool Cylinder,Inner;
        public double Radius;
        public static Surface Read(IFace2 f){
            var s=(ISurface)f.GetSurface();
            bool cyl=s.IsCylinder();
            if(!cyl&&!s.IsPlane())return null;
            bool inner=f.FaceInSurfaceSense();
            double[] p=Numbers(cyl?s.CylinderParams:s.PlaneParams);
            var axis=p.Skip(cyl?3:0).Take(3).ToArray();
            return new Surface{Face=f,Cylinder=cyl,Inner=inner,Radius=cyl?p[6]*1000:0,
                Axis=Times(axis,(!cyl&&inner?-1:1)/Length(axis)),Point=Times(p.Skip(cyl?0:3).Take(3).ToArray(),1000)};
        }
        public bool Fits(D spec,double[] pose,bool cyl,out double edgeError){
            edgeError=-1;
            if(cyl!=Cylinder)return false;
            var axis=Local(spec.Vec(cyl?"axis":"normal"),pose,true);
            double cosine=Dot(Axis,axis);
            if(cyl){
                if(Math.Abs(cosine)<.9999999||Math.Abs(Radius-spec.N("radius"))>.001||Inner!=spec.B("inner"))return false;
                var line=Sub(Local(spec.Vec("center"),pose),Point);
                if(Length(Sub(line,Times(Axis,Dot(line,Axis))))>.002)return false;
            }else if(cosine<.9999999)return false;
            var w=Local(spec.Vec("witness"),pose);
            if(!cyl&&Math.Abs(Dot(Sub(w,Point),Axis))>.002)return false;
            // A point on the trimmed face rejects distant coaxial segments and disjoint coplanar faces.
            var q=Numbers(Face.GetClosestPointOn(w[0]/1000,w[1]/1000,w[2]/1000));
            Check(q.Length>=3,"closest_point","无法取得修剪面最近点");
            edgeError=Length(Sub(Times(q.Take(3).ToArray(),1000),w));
            return edgeError<=.002;
        }
    }
    sealed class Picked {
        public IFace2 Face;
        public string Component,Persist;
        public double Error,Direction;
        public object Info()=>new{component=Component,persist=Persist,witness_error_mm=Error};
    }
    // This cache lives only between insertion and the next rebuild. It never crosses a document, pose or configuration.
    sealed class SurfaceIndex {
        readonly Dictionary<string,Surface[]> faces=new Dictionary<string,Surface[]>(CI);
        readonly Dictionary<string,double[]> poses=new Dictionary<string,double[]>(CI);
        public Surface[] For(IComponent2 c,string name,double[] pose){
            if(faces.TryGetValue(name,out var value)){
                Near(poses[name],pose,.000001,name+" 选面前姿态已变");
                return value;
            }
            var result=new List<Surface>();
            foreach(IBody2 body in Values(c.GetBodies2(0)))
                foreach(IFace2 face in Values(body.GetFaces())){
                    var s=Surface.Read(face);if(s!=null)result.Add(s);
                }
            poses.Add(name,pose);faces.Add(name,result.ToArray());return result.ToArray();
        }
    }
    static string EntityOwner(object f)=>((IComponent2)((IEntity)f).GetComponent())?.Name2;
    static string Persist(IModelDoc2 d,object face){
        var b=d.Extension.GetPersistReference3(face) as byte[];
        Check(b!=null&&b.Length>0,"no_persistent_reference","无法取得选面持久引用");
        return Convert.ToBase64String(b);
    }
    Picked Resolve(IModelDoc2 d,IComponent2 c,D spec,bool cyl,SurfaceIndex cache){
        string name=c.Name2;
        var pose=Pose(c);
        var candidates=cache.For(c,name,pose);
        var good=new List<Picked>();var rejected=new List<double>();
        foreach(var s in candidates){
            if(!s.Fits(spec,pose,cyl,out var dist)){
                if(dist>=0)rejected.Add(dist);
                continue;
            }
            Check(CI.Equals(EntityOwner(s.Face),name),"face_owner",name+" 候选面所属组件错误");
            good.Add(new Picked{Face=s.Face,Component=name,Error=dist,Direction=Dot(s.Axis,Local(spec.Vec(cyl?"axis":"normal"),pose,true)),Persist=Persist(d,s.Face)});
        }
        if(good.Count!=1){
            var potentials=candidates.Where(k=>k.Cylinder==cyl).Select(k=>new{k.Point,k.Axis,k.Inner,k.Radius}).ToArray();
            string label="candidates-"+(C.Index+1);
            double? nearest=rejected.Count>0?(double?)rejected.Min():null;
            C.Save(label,new{name,spec,pose,good=good.Select(g=>g.Info()),witness_errors=rejected,
                nearest_rejected_mm=nearest,local_surfaces=potentials});
            string hint=good.Count>0?"多个匹配面，请改选面内点":
                nearest.HasValue?"校验点距最近匹配修剪面 "+nearest.Value.ToString("G6",CultureInfo.InvariantCulture)+
                " mm（容差 0.002 mm），请检查槽口、切除和轴向范围":"没有匹配的基准面，请核对装配坐标、方向和孔轴内外侧";
            throw new JobError(good.Count==0?"face_not_found":"ambiguous_face",name+" 命中 "+good.Count+" 个面 "+
                Json(spec)+"，"+hint+"，见 "+label+".json");
        }
        return good[0];
    }
    sealed class EdgePicked {
        public object Entity;
        public string Component, Persist, SelectionName;
        public double Error;
        public object Info()=>new{component=Component,persist=Persist,witness_error_mm=Error,
            entity_kind=Entity is ISketchSegment?"sketch_segment":"edge"};
    }
    static double[] EdgeParams(IEdge edge,bool circle){
        var curve=edge.GetCurve() as ICurve;Check(curve!=null,"edge_curve","无法取得边曲线");
        return Numbers(circle?curve.CircleParams:curve.LineParams);
    }
    EdgePicked ResolveEdge(IModelDoc2 d,IComponent2 c,D spec,bool circular,SurfaceIndex cache=null){
        if(circular&&CI.Equals(spec.S("entity",""),"face")){
            var picked=Resolve(d,c,spec,true,cache??new SurfaceIndex());
            return new EdgePicked{Entity=picked.Face,Component=picked.Component,Error=picked.Error,Persist=picked.Persist};
        }
        if(circular&&CI.Equals(spec.S("entity"),"sketch_segment"))return ResolveSketchCircle(d,c,spec);
        string name=c.Name2;var pose=Pose(c);var good=new List<EdgePicked>();var rejected=new List<double>();
        var wantedAxis=Local(spec.Vec(circular?"axis":"line_direction"),pose,true);
        var wantedPoint=Local(spec.Vec("witness"),pose);
        foreach(IBody2 body in Values(c.GetBodies2(0)))foreach(IEdge edge in Values(body.GetEdges())){
            var curve=edge.GetCurve() as ICurve;if(curve==null||curve.IsCircle()!=circular||(!circular&&!curve.IsLine()))continue;
            try{
                var p=EdgeParams(edge,circular);double[] center,axis;double radius=0;
                if(circular){
                    Check(p.Length>=7,"edge_params","圆边参数不足");center=Times(p.Take(3).ToArray(),1000);axis=p.Skip(3).Take(3).ToArray();radius=p[6]*1000;
                }else{
                    Check(p.Length>=6,"edge_params","直边参数不足");center=Times(p.Take(3).ToArray(),1000);axis=p.Skip(3).Take(3).ToArray();
                }
                axis=Times(axis,1/Length(axis));double cosine=Math.Abs(Dot(axis,wantedAxis));
                if(cosine<.999999)continue;
                var closest=Numbers(curve.GetClosestPointOn(wantedPoint[0]/1000,wantedPoint[1]/1000,wantedPoint[2]/1000));
                Check(closest.Length>=3,"closest_point","无法取得边的最近点");
                double trimError=Length(Sub(Times(closest.Take(3).ToArray(),1000),wantedPoint));
                double error;
                if(circular){
                    var q=Sub(wantedPoint,center);double axial=Math.Abs(Dot(q,axis));
                    double radial=Math.Abs(Length(Sub(q,Times(axis,Dot(q,axis))))-spec.N("radius"));
                    error=Math.Max(Math.Sqrt(axial*axial+radial*radial),trimError);
                    if(error>.002)rejected.Add(error);
                }else{
                    error=Math.Max(Length(Sub(Sub(wantedPoint,center),Times(axis,Dot(Sub(wantedPoint,center),axis)))),trimError);
                    if(error>.002)rejected.Add(error);
                }
                if(error<=.002)good.Add(new EdgePicked{Entity=edge,Component=name,Error=error,Persist=Persist(d,edge)});
            }catch(JobError){throw;}catch(COMException){ }
        }
        if(good.Count!=1){C.Save("edge-candidates-"+(C.Index+1),new{name,spec,pose,good=good.Select(x=>x.Info()),witness_errors=rejected});throw new JobError(good.Count==0?"edge_not_found":"ambiguous_edge",name+" 命中 "+good.Count+" 条边 "+Json(spec));}
        return good[0];
    }
    static string SketchToken(D spec,double[] ids,double radius){
        return "sketch-segment|"+spec.S("feature")+"|"+String.Join(",",ids.Select(x=>x.ToString("R",CultureInfo.InvariantCulture)))+
            "|"+radius.ToString("R",CultureInfo.InvariantCulture);
    }
    EdgePicked ResolveSketchCircle(IModelDoc2 d,IComponent2 c,D spec){
        string name=c.Name2;C.Report("gear.sketch.resolve.start",new{component=name,feature=spec.S("feature")});
        var part=c.GetModelDoc2() as IPartDoc;
        Check(part!=null,"missing_part_document",name);
        C.Report("gear.sketch.resolve.part",new{component=name});
        var feature=part.FeatureByName(spec.S("feature")) as IFeature;
        Check(feature!=null&&CI.Equals(feature.Name,spec.S("feature")),"unknown_sketch",name+" / "+spec.S("feature"));
        C.Report("gear.sketch.resolve.feature",new{component=name,feature=feature.Name});
        var sketch=feature.GetSpecificFeature2() as ISketch;
        Check(sketch!=null,"not_sketch",name+" / "+spec.S("feature"));
        C.Report("gear.sketch.resolve.sketch",new{component=name});
        var wanted=Numbers(spec.Arr("segment_id"));var good=new List<EdgePicked>();
        var rawSegments=sketch.GetSketchSegments();
        C.Report("gear.sketch.resolve.segments",new{component=name,count=Values(rawSegments).Length});
        foreach(var raw in Values(rawSegments)){
            var seg=raw as ISketchSegment;var arc=seg as ISketchArc;if(seg==null||arc==null)continue;
            var id=Numbers(seg.GetID());if(id.Length!=wanted.Length||!id.Zip(wanted,(a,b)=>Math.Abs(a-b)<.000001).All(x=>x))continue;
            double radius=arc.GetRadius()*1000; if(Math.Abs(radius-spec.N("radius"))>.002)continue;
            C.Report("gear.sketch.resolve.match",new{component=name,segment_id=id,radius_mm=radius});
            var token=SketchToken(spec,id,radius);C.Report("gear.sketch.resolve.token",new{component=name});
            var picked=new EdgePicked{Entity=seg,Component=name,Error=Math.Abs(radius-spec.N("radius")),Persist=token};
            picked.SelectionName=seg.GetName()+"@"+spec.S("feature")+"@"+c.GetSelectByIDString();
            good.Add(picked);C.Report("gear.sketch.resolve.added",new{component=name,selection=picked.SelectionName});
        }
        if(good.Count!=1){C.Save("sketch-circle-candidates-"+(C.Index+1),new{name,spec,feature=spec.S("feature"),segment_id=wanted,
            good=good.Select(x=>x.Info())});throw new JobError(good.Count==0?"sketch_circle_not_found":"ambiguous_sketch_circle",
            name+" / "+spec.S("feature")+" 命中 "+good.Count+" 个草图圆");}
        return good[0];
    }
    static bool SameSketchSegment(object expected,object actual){
        if(expected is not ISketchSegment a||actual is not ISketchSegment b)return false;
        var ai=Numbers(a.GetID());var bi=Numbers(b.GetID());
        return ai.Length==bi.Length&&ai.Zip(bi,(x,y)=>Math.Abs(x-y)<.000001).All(x=>x);
    }
    void SameEntity(IModelDoc2 doc,object entity,string owner,string token,IComponent2 component=null,D spec=null){
        if(token.StartsWith("sketch-segment|",StringComparison.Ordinal)){
            Check(entity is ISketchSegment,"entity_changed",owner+" 配合引用对象不是草图段");
            Check(component!=null&&spec!=null,"persistent_reference","草图圆缺少重解析上下文");
            var resolved=ResolveSketchCircle(doc,component,spec);
            Check(Sw.IsSame(resolved.Entity,entity)==1||SameSketchSegment(resolved.Entity,entity),
                "persistent_reference",owner+" 无法确认同一草图圆");
            return;
        }
        var item=entity as IEntity;var entityComponent=item?.GetComponent() as IComponent2;
        Check((item!=null&&entityComponent!=null&&CI.Equals(entityComponent.Name2,owner))||entity is ISketchSegment,
            "entity_changed",owner+" 配合引用对象不匹配");
        object expected=doc.Extension.GetObjectByPersistReference3(Convert.FromBase64String(token),out int status);
        Check(status==0&&(expected is IEntity||expected is ISketchSegment)&&
            (Sw.IsSame(expected,entity)==1||Persist(doc,entity)==token),"persistent_reference",owner+" 无法确认同一实体，引用状态 "+status);
    }
    void SameFace(IModelDoc2 doc,object face,string owner,string token){
        Check(face is IFace2&&CI.Equals(EntityOwner(face),owner),"entity_changed",owner+" 配合引用对象不匹配");
        byte[] id=Convert.FromBase64String(token);
        object expected=doc.Extension.GetObjectByPersistReference3(id,out int status);
        Check(status==0&&expected is IFace2&&CI.Equals(EntityOwner(expected),owner)&&
            (Sw.IsSame(expected,face)==1||Persist(doc,face)==token),"persistent_reference",owner+" 无法确认同一面，引用状态 "+status);
    }
    sealed class Link {
        public string Name,Left,Right,LeftId,RightId;
        public string[] ExtraComponents,ExtraIds;
        public D Spec;
        public int FeatureId,Alignment;
        public double[] Errors;
    }
    static int MateTypeCode(string kind){
        switch(kind){
            case "coincident":return 0;
            case "concentric":return 1;
            case "perpendicular":return 2;
            case "parallel":return 3;
            case "tangent":return 4;
            case "distance":case "limit_distance":return 5;
            case "angle":case "limit_angle":return 6;
            case "symmetric":return 8;
            case "gear":return 10;
            case "width":return 11;
            case "rack_pinion":return 13;
            default:throw new JobError("unsupported_mate",kind);
        }
    }
    void CheckWidthFaces(IModelDoc2 doc,IMate2 mate,Link link){
        // Keep the two groups distinct. The solver may reorder faces inside a group.
        var owners=new[]{link.Left,link.ExtraComponents[0],link.Right,link.ExtraComponents[1]};
        var tokens=new[]{link.LeftId,link.ExtraIds[0],link.RightId,link.ExtraIds[1]};
        var fields=new[]{"width_a","width_b","tab_a","tab_b"};
        var used=new HashSet<int>();
        for(int i=0;i<4;i++){
            var end=mate.MateEntity(i) as IMateEntity2;
            var face=end?.Reference as IFace2;
            Check(face!=null&&end.ReferenceComponent!=null,"wrong_mate_pair",link.Name+" 宽度配合面缺失");
            string owner=end.ReferenceComponent.Name2;
            var surface=Surface.Read(face);
            bool matched=false;
            for(int j=i/2*2;j<i/2*2+2;j++){
                if(used.Contains(j)||!CI.Equals(owners[j],owner)||surface==null||
                   !surface.Fits(link.Spec.Obj(fields[j]),Pose(end.ReferenceComponent),false,out _))continue;
                SameFace(doc,face,owner,tokens[j]);
                used.Add(j);matched=true;break;
            }
            Check(matched,"geometry_changed",link.Name+" 宽度配合引用面 "+(i+1)+" 与指定面不符");
        }
    }
    void ValidateMate(IModelDoc2 doc,IFeature f,Link link,bool created){
        string name=link.Name,kind=link.Spec.S("kind");
        bool cyl=kind=="concentric",dist=kind=="distance",ang=kind=="angle",tan=kind=="tangent",
             perp=kind=="perpendicular",special=kind=="gear"||kind=="rack_pinion",
             limDist=kind=="limit_distance",limAng=kind=="limit_angle",
             width=kind=="width",sym=kind=="symmetric";
        int err=f.GetErrorCode2(out bool warn);
        Check(err==0&&!warn,"mate_error",name+" "+err);
        var mate=f.GetSpecificFeature2() as IMate2;
        int expectedType=MateTypeCode(kind);
        int expectedCount=width?4:sym?3:2;
        Check(mate!=null&&mate.Type==expectedType&&mate.GetMateEntityCount()==expectedCount,"wrong_mate",name+" count="+mate?.GetMateEntityCount());
        if(width){
            var def=f.GetDefinition() as IWidthMateFeatureData;Check(def!=null,"width_definition",name);
            string ct=link.Spec.S("constraint_type","centered");
            int wantCt=ct=="centered"?0:ct=="free"?1:ct=="dimension"?2:3;
            Check(def.ConstraintType==wantCt,"width_constraint",name+" 实际="+def.ConstraintType);
            if(wantCt==2)Near(def.DistanceFromEnd,link.Spec.N("distance")/1000.0,1e-5,name+" 宽度距离");
            if(wantCt==3)Near(def.PercentDistanceFromEnd,link.Spec.N("percent"),1e-4,name+" 宽度百分比");
            if(created){link.Alignment=mate.Alignment;link.FeatureId=f.GetID();}
            else{
                Check(f.GetID()==link.FeatureId,"mate_changed",name);
                CheckWidthFaces(doc,mate,link);
            }
            return;
        }
        if(sym){
            var def=f.GetDefinition() as ISymmetricMateFeatureData;Check(def!=null,"symmetric_definition",name);
            if(created){link.Alignment=mate.Alignment;link.FeatureId=f.GetID();}
            else Check(f.GetID()==link.FeatureId,"mate_changed",name);
            return;
        }
        var actual0=(IMateEntity2)mate.MateEntity(0);
        var actual1=(IMateEntity2)mate.MateEntity(1);
        bool swapped=false;
        if(CI.Equals(actual1.ReferenceComponent?.Name2,link.Left)){var tmp=actual0;actual0=actual1;actual1=tmp;swapped=true;}
        Check(CI.Equals(actual0.ReferenceComponent?.Name2,link.Left)&&CI.Equals(actual1.ReferenceComponent?.Name2,link.Right),
            "wrong_mate_pair",name+" 期望 "+link.Left+" / "+link.Right);
        if(special){SameEntity(doc,actual0.Reference,link.Left,link.LeftId,actual0.ReferenceComponent,link.Spec.Obj("a"));SameEntity(doc,actual1.Reference,link.Right,link.RightId,actual1.ReferenceComponent,link.Spec.Obj("b"));}
        else {SameFace(doc,actual0.Reference,link.Left,link.LeftId);SameFace(doc,actual1.Reference,link.Right,link.RightId);}
        if(kind=="gear"){
            var def=f.GetDefinition() as IGearMateFeatureData;Check(def!=null,"gear_definition",name);
            double wantNum=swapped?link.Spec.N("ratio_denominator"):link.Spec.N("ratio_numerator");
            double wantDen=swapped?link.Spec.N("ratio_numerator"):link.Spec.N("ratio_denominator");
            bool directMatch=Math.Abs(def.GearRatioNumerator-wantNum)<=1e-7&&Math.Abs(def.GearRatioDenominator-wantDen)<=1e-7;
            bool flippedMatch=Math.Abs(def.GearRatioNumerator-wantDen)<=1e-7&&Math.Abs(def.GearRatioDenominator-wantNum)<=1e-7;
            C.Report("gear.definition",new{name,swapped,ratio_flipped=flippedMatch&&!directMatch,
                actual_num=def.GearRatioNumerator,actual_den=def.GearRatioDenominator,
                want_num=wantNum,want_den=wantDen,
                requested_reverse=link.Spec.B("reverse",false),actual_reverse=def.Reverse,
                selection_path=link.LeftId.StartsWith("sketch-segment|",StringComparison.Ordinal)});
            Check(directMatch||flippedMatch,"value_mismatch",name+" 传动比 期望 "+wantNum+":"+wantDen+" 实际 "+def.GearRatioNumerator+":"+def.GearRatioDenominator);
            Check(def.Reverse==link.Spec.B("reverse",false),"gear_reverse",name);
        }else if(kind=="rack_pinion"){
            var def=f.GetDefinition() as IRackPinionMateFeatureData;Check(def!=null,"rack_definition",name);
            Near(def.DiameterVal,link.Spec.N("diameter")/1000,.0000001,name+" 节距直径");
            bool requestedReverse=link.Spec.B("reverse",false),expectedReverse=requestedReverse;
            C.Report("rack.definition",new{name,actual_reverse=def.Reverse,requested_reverse=requestedReverse,
                native_set_reverse=!requestedReverse,expected_native_read=expectedReverse,diameter=def.DiameterVal});
            Check(def.Reverse==expectedReverse,"rack_reverse",name+" 原生实际="+def.Reverse+" 清单期望="+expectedReverse);
        }else if(cyl){
            var def=f.GetDefinition() as IConcentricMateFeatureData;
            Check(def!=null&&def.LockRotation==link.Spec.B("lock",false),"rotation_lock",name+" 旋转锁定与要求不符");
        }else if(dist){
            var def=f.GetDefinition() as IDistanceMateFeatureData;
            Check(def!=null,"distance_definition",name);
            Near(def.Distance,link.Spec.N("distance")/1000,.000001,name+" 距离");
        }else if(limDist){
            var def=f.GetDefinition() as IDistanceMateFeatureData;
            Check(def!=null&&def.IsAdvancedMate,"limit_distance_definition",name);
            Near(def.MinimumDistance,link.Spec.N("min_distance")/1000,.000005,name+" 最小距离");
            Near(def.MaximumDistance,link.Spec.N("max_distance")/1000,.000005,name+" 最大距离");
        }else if(ang){
            var def=f.GetDefinition() as IAngleMateFeatureData;
            Check(def!=null,"angle_definition",name);
            Near(def.Angle,link.Spec.N("angle_deg")*Math.PI/180.0,.00005,name+" 角度");
        }else if(limAng){
            var def=f.GetDefinition() as IAngleMateFeatureData;
            Check(def!=null&&def.IsAdvancedMate,"limit_angle_definition",name);
            Near(def.MinimumAngle,link.Spec.N("min_angle_deg")*Math.PI/180.0,.0001,name+" 最小角度");
            Near(def.MaximumAngle,link.Spec.N("max_angle_deg")*Math.PI/180.0,.0001,name+" 最大角度");
        }
        if(created){
            link.Alignment=mate.Alignment;link.FeatureId=f.GetID();
            Check(special||perp||link.Alignment==0||link.Alignment==1||link.Alignment==2,"mate_alignment",name+" 返回 "+link.Alignment);
        }else{
            Check(mate.Alignment==link.Alignment&&f.GetID()==link.FeatureId,"mate_changed",name+" 配合方向或 ID 变化");
            foreach(int j in new[]{0,1}){
                var m=j==0?actual0:actual1;
                if(special)continue;
                var endSpec=link.Spec.Obj(j==0?"a":"b");
                bool isCyl=tan?endSpec.ContainsKey("radius"):cyl;
                var face=Surface.Read((IFace2)m.Reference);
                Check(face!=null&&face.Fits(endSpec,Pose(m.ReferenceComponent),isCyl,out _),"geometry_changed",name+" 复核几何不匹配");
            }
        }
    }
    Link CreateAdvancedMate(IModelDoc2 doc,D spec,Func<string,IComponent2> compOf,SurfaceIndex cache,HashSet<int> ids){
        string name=spec.S("name"),kind=spec.S("kind");
        var asm=(IAssemblyDoc)doc;
        if(kind=="width"){
            var wa=Resolve(doc,compOf(spec.Obj("width_a").S("key")),spec.Obj("width_a"),false,cache);
            var wb=Resolve(doc,compOf(spec.Obj("width_b").S("key")),spec.Obj("width_b"),false,cache);
            var ta=Resolve(doc,compOf(spec.Obj("tab_a").S("key")),spec.Obj("tab_a"),false,cache);
            var tb=Resolve(doc,compOf(spec.Obj("tab_b").S("key")),spec.Obj("tab_b"),false,cache);
            var data=(IWidthMateFeatureData)asm.CreateMateData(11);
            string ct=spec.S("constraint_type","centered");
            int ctCode=ct=="centered"?0:ct=="free"?1:ct=="dimension"?2:3;
            data.ConstraintType=ctCode;
            if(ctCode==2)data.DistanceFromEnd=spec.N("distance")/1000.0;
            if(ctCode==3)data.PercentDistanceFromEnd=spec.N("percent");
            data.FlipDimension=spec.B("flip",false);
            data.WidthSelection=new[]{new DispatchWrapper(wa.Face),new DispatchWrapper(wb.Face)};
            // In a centered width mate the two tab faces are interchangeable.
            // SW 2024 can rotate the tab 180 degrees if the first normals oppose.
            // Never exchange the reference end of a dimensioned/percent mate.
            bool swap=ctCode==0&&
                Dot(spec.Obj("width_a").Vec("normal"),spec.Obj("tab_a").Vec("normal"))<-.999999&&
                Dot(spec.Obj("width_b").Vec("normal"),spec.Obj("tab_b").Vec("normal"))<-.999999&&
                Dot(spec.Obj("width_a").Vec("normal"),spec.Obj("tab_b").Vec("normal"))>.999999;
            data.TabSelection=swap?new[]{new DispatchWrapper(tb.Face),new DispatchWrapper(ta.Face)}
                                  :new[]{new DispatchWrapper(ta.Face),new DispatchWrapper(tb.Face)};
            C.Report("width.selection",new{name,tab_order_reversed=swap});
            doc.ClearSelection2(true);
            var ft=asm.CreateMate(data) as IFeature;
            Check(ft!=null,"mate_failed",name+" width CreateMate 返回 null");
            var link=new Link{Name=name,Left=wa.Component,Right=ta.Component,LeftId=wa.Persist,RightId=ta.Persist,
                ExtraComponents=new[]{wb.Component,tb.Component},ExtraIds=new[]{wb.Persist,tb.Persist},
                Spec=spec,Errors=new[]{wa.Error,wb.Error,ta.Error,tb.Error}};
            ValidateMate(doc,ft,link,true);
            Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");
            ft.Name=name;Check(ft.Name==name,"mate_rename",name);
            return link;
        }
        if(kind=="symmetric"){
            var fa=Resolve(doc,compOf(spec.Obj("a").S("key")),spec.Obj("a"),false,cache);
            var fb=Resolve(doc,compOf(spec.Obj("b").S("key")),spec.Obj("b"),false,cache);
            var plSpec=spec.Obj("plane");
            object symPlane;string planeComp="";string planeId="";double plErr=0;
            if(plSpec.ContainsKey("assembly_plane")){
                string pname=plSpec.S("assembly_plane");
                var pf=asm.FeatureByName(pname) as IFeature;
                Check(pf!=null&&pf.GetTypeName2()=="RefPlane","unknown_plane",pname);
                symPlane=pf;planeComp=pname;
            }else{
                var fp=Resolve(doc,compOf(plSpec.S("key")),plSpec,false,cache);
                symPlane=fp.Face;planeComp=fp.Component;planeId=fp.Persist;plErr=fp.Error;
            }
            var data=(ISymmetricMateFeatureData)asm.CreateMateData(8);
            data.EntitiesToMate=new[]{new DispatchWrapper(fa.Face),new DispatchWrapper(fb.Face)};
            data.SymmetryPlane=symPlane;
            data.MateAlignment=2;
            doc.ClearSelection2(true);
            var ft=asm.CreateMate(data) as IFeature;
            Check(ft!=null,"mate_failed",name+" symmetric CreateMate 返回 null");
            var link=new Link{Name=name,Left=fa.Component,Right=fb.Component,LeftId=fa.Persist,RightId=fb.Persist,
                ExtraComponents=new[]{planeComp},ExtraIds=new[]{planeId},
                Spec=spec,Errors=new[]{fa.Error,fb.Error,plErr}};
            ValidateMate(doc,ft,link,true);
            Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");
            ft.Name=name;Check(ft.Name==name,"mate_rename",name);
            return link;
        }
        throw new JobError("unsupported_mate",kind);
    }
    Link CreateMate(IModelDoc2 doc,D spec,IComponent2 a,IComponent2 b,SurfaceIndex cache,HashSet<int> ids){
        string name=spec.S("name"),kind=spec.S("kind");
        bool cyl=kind=="concentric",dist=kind=="distance",ang=kind=="angle",par=kind=="parallel",
             perp=kind=="perpendicular",tan=kind=="tangent",gear=kind=="gear",rack=kind=="rack_pinion",
             limDist=kind=="limit_distance",limAng=kind=="limit_angle";
        EdgePicked le=null,re=null;Picked lf=null,rf=null;
        if(gear){C.Report("gear.resolve.left.start",new{component=a.Name2});le=ResolveEdge(doc,a,spec.Obj("a"),true,cache);C.Report("gear.resolve.left.done",new{component=a.Name2});C.Report("gear.resolve.right.start",new{component=b.Name2});re=ResolveEdge(doc,b,spec.Obj("b"),true,cache);C.Report("gear.resolve.right.done",new{component=b.Name2});}
        else if(rack){le=ResolveEdge(doc,a,spec.Obj("a"),false);rf=Resolve(doc,b,spec.Obj("b"),true,cache);}
        else if(tan){
            bool aCyl=spec.Obj("a").ContainsKey("radius"),bCyl=spec.Obj("b").ContainsKey("radius");
            lf=Resolve(doc,a,spec.Obj("a"),aCyl,cache);rf=Resolve(doc,b,spec.Obj("b"),bCyl,cache);
        }
        else {lf=Resolve(doc,a,spec.Obj("a"),cyl,cache);rf=Resolve(doc,b,spec.Obj("b"),cyl,cache);}
        var link=new Link{Name=name,Left=gear||rack?le.Component:lf.Component,Right=gear?re.Component:rf.Component,
                          LeftId=gear||rack?le.Persist:lf.Persist,RightId=gear?re.Persist:rf.Persist,Spec=spec,
                          Errors=gear?new[]{le.Error,re.Error}:rack?new[]{le.Error,rf.Error}:new[]{lf.Error,rf.Error}};
        if(gear||rack){
            var asm=(IAssemblyDoc)doc;
            if(gear&&le.Entity is ISketchSegment&&re.Entity is ISketchSegment){
                C.Report("gear.native.selection.start",new{name,left=le.SelectionName,right=re.SelectionName});doc.ClearSelection2(true);
                bool left=doc.Extension.SelectByID2(le.SelectionName,"EXTSKETCHSEGMENT",0,0,0,false,1,null,0);
                bool right=doc.Extension.SelectByID2(re.SelectionName,"EXTSKETCHSEGMENT",0,0,0,true,1,null,0);
                Check(left&&right,"gear_selection",name+" 左/右草图圆");
                C.Report("gear.native.selection.done",new{name});
                var sm=doc.SelectionManager as ISelectionMgr;var selected0=sm.GetSelectedObject6(1,-1);var selected1=sm.GetSelectedObject6(2,-1);
                Check(selected0!=null&&selected1!=null,"gear_selection",name+" 选中对象未返回");
                var g=(IGearMateFeatureData)asm.CreateMateData(10);g.EntitiesToMate=new[]{new DispatchWrapper(selected0),new DispatchWrapper(selected1)};g.GearRatioNumerator=spec.N("ratio_numerator");g.GearRatioDenominator=spec.N("ratio_denominator");g.Reverse=!spec.B("reverse",false);C.Report("gear.native.reverse.map",new{name,requested_reverse=spec.B("reverse",false),native_set_reverse=g.Reverse});
                var selected=asm.CreateMate(g) as IFeature;
                doc.ClearSelection2(true);Check(selected!=null,"mate_failed",name+" CreateMate 未返回新特征");
                ValidateMate(doc,selected,link,true);Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");selected.Name=name;Check(selected.Name==name,"mate_rename",name);return link;
            }
            var data=gear?(object)(IGearMateFeatureData)asm.CreateMateData(10):(IRackPinionMateFeatureData)asm.CreateMateData(13);
            if(gear){C.Report("gear.native.data",new{name});var g=(IGearMateFeatureData)data;g.GearRatioNumerator=spec.N("ratio_numerator");g.GearRatioDenominator=spec.N("ratio_denominator");g.Reverse=spec.B("reverse",false);C.Report("gear.native.properties.done",new{name});C.Report("gear.native.entities.start",new{name});g.EntitiesToMate=new[]{new DispatchWrapper(le.Entity),new DispatchWrapper(re.Entity)};C.Report("gear.native.entities.done",new{name});}
            else {var r=(IRackPinionMateFeatureData)data;r.set_EntitiesToMate(0,(IEdge)le.Entity);r.set_EntitiesToMate(1,rf.Face);r.DiameterType=0;r.DiameterVal=spec.N("diameter")/1000;r.Reverse=!spec.B("reverse",false);}
            var specialFt=asm.CreateMate(data) as IFeature;Check(specialFt!=null,"mate_failed",name+" CreateMate 未返回新特征");ValidateMate(doc,specialFt,link,true);Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");specialFt.Name=name;Check(specialFt.Name==name,"mate_rename",name);return link;
        }
        int alignment=cyl&&lf.Direction*rf.Direction*Dot(spec.Obj("a").Vec("axis"),spec.Obj("b").Vec("axis"))>0?0:1;
        if(kind=="coincident"||dist||limDist||par||ang||limAng)alignment=Dot(spec.Obj("a").Vec("normal"),spec.Obj("b").Vec("normal"))<0?1:0;
        if(perp||tan)alignment=2; // swMateAlignCLOSEST
        if(limDist||limAng){
            var asm=(IAssemblyDoc)doc;
            IFeature lft;
            doc.ClearSelection2(true);
            if(limDist){
                var ddata=(IDistanceMateFeatureData)asm.CreateMateData(5);
                ddata.EntitiesToMate=new[]{new DispatchWrapper(lf.Face),new DispatchWrapper(rf.Face)};
                ddata.IsAdvancedMate=true;ddata.MateAlignment=alignment;ddata.FlipDimension=false;
                ddata.MinimumDistance=spec.N("min_distance")/1000.0;
                ddata.MaximumDistance=spec.N("max_distance")/1000.0;
                ddata.Distance=spec.N("distance",spec.N("min_distance"))/1000.0;
                lft=asm.CreateMate(ddata) as IFeature;
            }else{
                var adata=(IAngleMateFeatureData)asm.CreateMateData(6);
                adata.EntitiesToMate=new[]{new DispatchWrapper(lf.Face),new DispatchWrapper(rf.Face)};
                adata.IsAdvancedMate=true;adata.MateAlignment=alignment;adata.FlipDimension=false;
                adata.MinimumAngle=spec.N("min_angle_deg")*Math.PI/180.0;
                adata.MaximumAngle=spec.N("max_angle_deg")*Math.PI/180.0;
                adata.Angle=spec.N("angle_deg",spec.N("min_angle_deg"))*Math.PI/180.0;
                lft=asm.CreateMate(adata) as IFeature;
            }
            Check(lft!=null,"mate_failed",name+" limit CreateMate 返回 null");
            ValidateMate(doc,lft,link,true);
            Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");
            lft.Name=name;Check(lft.Name==name,"mate_rename",name+" 实际 "+lft.Name);
            return link;
        }
        double scalar=dist?spec.N("distance")/1000:ang?spec.N("angle_deg")*Math.PI/180.0:0;
        var ft=MakeStandard(doc,name,MateTypeCode(kind),alignment,spec.B("lock",false),false,scalar,lf.Face,rf.Face,lf.Persist,rf.Persist);
        ValidateMate(doc,ft,link,true);
        Check(ids.Add(link.FeatureId),"reused_mate",name+" 编号已存在");
        ft.Name=name;
        Check(ft.Name==name,"mate_rename",name+" 实际 "+ft.Name);
        return link;
    }
}
}
