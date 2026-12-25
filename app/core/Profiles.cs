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
    // Coordinate convention and constraints follow BRPart2.poly, locate and circle in br2_cad.py.
    sealed class Profiles {
        readonly Batch parent;
        readonly ISldWorks sw;
        readonly IModelDoc2 d;
        readonly ISketchManager sk;
        readonly IFeatureManager fm;
        readonly IMathUtility math;
        readonly ISketchPoint origin;
        readonly Dictionary<string,IFeature> planes=new Dictionary<string,IFeature>();
        readonly Dictionary<string,IFeature> axes=new Dictionary<string,IFeature>();
        string axis,label;
        IMathTransform inverse;
        IFeature lastFeature;
        public Profiles(Batch owner,IModelDoc2 doc){
            parent=owner;sw=parent.Sw;d=doc;
            sk=(ISketchManager)d.SketchManager;fm=(IFeatureManager)d.FeatureManager;
            math=(IMathUtility)sw.GetMathUtility();
            for(var f=d.FirstFeature() as IFeature;f!=null;f=f.GetNextFeature() as IFeature){
                if(f.GetTypeName2()!="OriginProfileFeature")continue;
                var os=(ISketch)f.GetSpecificFeature2();
                origin=(ISketchPoint)Values(os.GetSketchPoints2()).First();
                break;
            }
            Check(origin!=null,"missing_origin",Leaf(d));
        }
        IFeature BasePlane(string key){
            var part=(IPartDoc)d;
            string[] names=key=="x"?new[]{"右视基准面","Right Plane"}:key=="y"?new[]{"上视基准面","Top Plane"}:new[]{"前视基准面","Front Plane"};
            var basis=names.Select(n=>part.FeatureByName(n) as IFeature).FirstOrDefault(f=>f!=null&&f.GetTypeName2()=="RefPlane");
            Check(basis!=null,"no_plane",key);
            return basis;
        }
        IFeature AxisFeature(string key){
            if(axes.TryGetValue(key,out var cached))return cached;
            string[][] pair=key=="x"?new[]{new[]{"上视基准面","Top Plane"},new[]{"前视基准面","Front Plane"}}:
                key=="y"?new[]{new[]{"前视基准面","Front Plane"},new[]{"右视基准面","Right Plane"}}:new[]{new[]{"右视基准面","Right Plane"},new[]{"上视基准面","Top Plane"}};
            d.ClearSelection2(true);
            bool SelectByName(string[] names,int mark){foreach(var name in names)if(d.Extension.SelectByID2(name,"PLANE",0,0,0,true,mark,null,0))return true;return false;}
            Check(SelectByName(pair[0],1)&&SelectByName(pair[1],2)&&d.InsertAxis(),"insert_axis",key);
            var ax=LastFeature();
            Check(ax!=null&&ax.GetTypeName2()=="RefAxis","axis_type",key);
            string axId="基准轴_"+key.ToUpperInvariant();
            ax.Name=axId;Check(ax.Name==axId,"name_collision",axId);
            d.ClearSelection2(true);
            return axes[key]=ax;
        }
        IFeature Plane(string key,double mm,string tiltAxis="",double tiltDeg=0){
            var basis=BasePlane(key);
            bool tilted=!String.IsNullOrEmpty(tiltAxis)&&Math.Abs(tiltDeg)>1e-6;
            if(tilted){
                string tid=key.ToUpperInvariant()+"_绕"+tiltAxis.ToUpperInvariant()+tiltDeg.ToString("G6",System.Globalization.CultureInfo.InvariantCulture)+"度";
                if(!planes.TryGetValue(tid,out var tplane)){
                    var ax=AxisFeature(tiltAxis);
                    d.ClearSelection2(true);
                    Check(basis.Select2(false,0)&&ax.Select2(true,1),"select_tilt_refs",tid);
                    int c1=16|(tiltDeg<0?256:0);
                    double rad=Math.Abs(tiltDeg)*Math.PI/180.0;
                    tplane=fm.InsertRefPlane(c1,rad,4,0,0,0) as IFeature;
                    Check(tplane!=null&&tplane.GetTypeName2()=="RefPlane","tilt_plane",tid);
                    tplane.Name=tid;Check(tplane.Name==tid,"name_collision",tid);
                    planes[tid]=tplane;
                }
                basis=tplane;
            }
            if(Math.Abs(mm)<.0000001)return basis;
            string prefix=tilted?basis.Name:key.ToUpperInvariant();
            string id=prefix+"="+mm.ToString("G6",System.Globalization.CultureInfo.InvariantCulture)+" 截面";
            if(planes.TryGetValue(id,out var previous))return previous;
            d.ClearSelection2(true);
            Check(basis.Select2(false,0),"select_plane",key);
            var plane=fm.InsertRefPlane(8|(mm<0?256:0),Math.Abs(mm)/1000,0,0,0,0) as IFeature;
            Check(plane!=null&&plane.GetTypeName2()=="RefPlane","offset_plane",id);
            plane.Name=id;Check(plane.Name==id,"name_collision",id);
            return planes[id]=plane;
        }
        void Pick(params object[] items){
            d.ClearSelection2(true);
            for(int i=0;i<items.Length;i++){
                bool ok=items[i] is ISketchPoint p?p.Select4(i!=0,null):((ISketchSegment)items[i]).Select4(i!=0,null);
                Check(ok,"select_sketch_element",label+" 第 "+(i+1)+" 项");
            }
        }
        void Constraint(string name,params object[] items){
            Pick(items);
            d.SketchAddConstraints(name);
        }
        void Drive(int kind,double measure,double x,double y,params object[] items){
            Pick(items);
            var point=(IMathPoint)math.CreatePoint(new[]{x,y,0});
            var pos=Numbers(((IMathPoint)point.MultiplyTransform(inverse)).ArrayData);
            var display=(kind==0?d.AddHorizontalDimension2(pos[0],pos[1],pos[2]):
                        kind==1?d.AddVerticalDimension2(pos[0],pos[1],pos[2]):
                        kind==3?d.AddRadialDimension2(pos[0],pos[1],pos[2]):
                        d.AddDiameterDimension2(pos[0],pos[1],pos[2])) as IDisplayDimension;
            var dimension=display?.GetDimension2(0) as IDimension;
            Check(dimension!=null&&dimension.DrivenState==2,"create_driving_dimension",label+" 类别 "+kind+" 尺寸 "+measure*1000);
            Near(dimension.SystemValue,Math.Abs(measure),1e-6,label+" 驱动尺寸");
        }
        bool TryDrive(int kind,double measure,double x,double y,params object[] items){
            Pick(items);
            var point=(IMathPoint)math.CreatePoint(new[]{x,y,0});
            var pos=Numbers(((IMathPoint)point.MultiplyTransform(inverse)).ArrayData);
            var display=(kind==0?d.AddHorizontalDimension2(pos[0],pos[1],pos[2]):
                        kind==1?d.AddVerticalDimension2(pos[0],pos[1],pos[2]):
                        kind==3?d.AddRadialDimension2(pos[0],pos[1],pos[2]):
                        d.AddDiameterDimension2(pos[0],pos[1],pos[2])) as IDisplayDimension;
            var dimension=display?.GetDimension2(0) as IDimension;
            if(dimension!=null&&dimension.DrivenState==2&&Math.Abs(dimension.SystemValue-Math.Abs(measure))<=1e-6)return true;
            if(display!=null){
                try{
                    var ann=display.GetAnnotation() as IAnnotation;
                    if(ann!=null){d.ClearSelection2(true);if(ann.Select3(false,null))d.Extension.DeleteSelection2(0);}
                }catch{}
            }
            d.ClearSelection2(true);
            return false;
        }
        void DriveLength(ISketchSegment segment,double measure,double x,double y){
            Pick(segment);
            var point=(IMathPoint)math.CreatePoint(new[]{x,y,0});
            var pos=Numbers(((IMathPoint)point.MultiplyTransform(inverse)).ArrayData);
            var display=d.AddDimension2(pos[0],pos[1],pos[2]) as IDisplayDimension;
            var dimension=display?.GetDimension2(0) as IDimension;
            Check(dimension!=null&&dimension.DrivenState==2,"create_driving_dimension",label+" 回转轴长度 "+measure*1000);
            Near(dimension.SystemValue,Math.Abs(measure),1e-6,label+" 回转轴长度");
        }
        void Locate(ISketchPoint p,double x,double y,bool horizontal=true,bool vertical=true){
            if(horizontal&&vertical&&Math.Max(Math.Abs(x),Math.Abs(y))<1e-9){Constraint("sgCOINCIDENT",origin,p);return;}
            if(horizontal){
                if(Math.Abs(x)<1e-9)Constraint("sgVERTICALPOINTS2D",origin,p);
                else Drive(0,x,x/2,y-.009,origin,p);
            }
            if(vertical){
                if(Math.Abs(y)<1e-9)Constraint("sgHORIZONTALPOINTS2D",origin,p);
                else Drive(1,y,x-.009,y/2,origin,p);
            }
        }
        double[] XY(double u,double v)=>new[]{(axis=="x"?-u:u)*.001,(axis=="y"?-v:v)*.001};
        void Polygon(double[][] xy,List<double[]> placedIds){
            int n=xy.Length;
            var edges=new ISketchLine[n];var points=new ISketchPoint[n];
            sk.AddToDB=true;
            for(int i=0;i<n;i++){
                var a=xy[i];var b=xy[(i+1)%n];
                edges[i]=sk.CreateLine(a[0],a[1],0,b[0],b[1],0) as ISketchLine;
                Check(edges[i]!=null,"create_line",label+" 第 "+(i+1)+" 条边");
                points[i]=(ISketchPoint)edges[i].GetStartPoint2();
                placedIds.Add(Numbers(points[i].GetID()));
            }
            sk.AddToDB=false;
            for(int i=0;i<n;i++){
                var end=(ISketchPoint)edges[i].GetEndPoint2();var next=points[(i+1)%n];
                if(!Numbers(end.GetID()).SequenceEqual(Numbers(next.GetID())))Constraint("sgCOINCIDENT",end,next);
            }
            // One driven coordinate per connected group, no bulk Fix.
            for(int j=0;j<2;j++){
                var group=Enumerable.Range(0,n).ToArray();
                for(int i=0;i<n;i++){
                    int next=(i+1)%n;
                    if(Math.Abs(xy[i][j]-xy[next][j])>=1e-7||group[i]==group[next])continue;
                    Constraint(j==0?"sgVERTICAL2D":"sgHORIZONTAL2D",(ISketchSegment)edges[i]);
                    int old=group[next];
                    for(int m=0;m<n;m++)if(group[m]==old)group[m]=group[i];
                }
                foreach(int i in group.Distinct().OrderBy(v=>v))Locate(points[i],xy[i][0],xy[i][1],j==0,j==1);
            }
            d.ClearSelection2(true);
        }
        void Circles(IEnumerable<double[]> circles){
            var centers=new Dictionary<Tuple<double,double>,ISketchPoint>();
            foreach(var row in circles){
                var c=XY(row[0],row[1]);double radius=row[2]*.5;
                sk.AddToDB=true;
                var segment=(ISketchSegment)sk.CreateCircleByRadius(c[0],c[1],0,radius/1000);
                Check(segment!=null,"create_circle",label);
                var p=(ISketchPoint)((ISketchArc)segment).GetCenterPoint2();
                sk.AddToDB=false;
                var k=Tuple.Create(c[0],c[1]);
                if(centers.TryGetValue(k,out var same))Constraint("sgCOINCIDENT",same,p);else Locate(p,c[0],c[1]);
                centers[k]=p;
                Drive(2,row[2]/1000,c[0]+radius/550,c[1]+radius/660,segment);
                d.ClearSelection2(true);
            }
        }
        static void MergeIfDistinct(Profiles self,ISketchPoint a,ISketchPoint b){
            if(!Numbers(a.GetID()).SequenceEqual(Numbers(b.GetID())))self.Constraint("sgCOINCIDENT",a,b);
        }
        static void ArcEndpoints(ISketchArc arc,double sx,double sy,double ex,double ey,out ISketchPoint pStart,out ISketchPoint pEnd){
            var s=(ISketchPoint)arc.GetStartPoint2();
            var e=(ISketchPoint)arc.GetEndPoint2();
            double dDirect=(s.X-sx)*(s.X-sx)+(s.Y-sy)*(s.Y-sy)+(e.X-ex)*(e.X-ex)+(e.Y-ey)*(e.Y-ey);
            double dSwap=(e.X-sx)*(e.X-sx)+(e.Y-sy)*(e.Y-sy)+(s.X-ex)*(s.X-ex)+(s.Y-ey)*(s.Y-ey);
            if(dDirect<=dSwap){pStart=s;pEnd=e;}else{pStart=e;pEnd=s;}
        }
        void Slots(D[] slots,List<double[]> placedIds=null){
            short ccwDir=(axis=="x"||axis=="y")?(short)-1:(short)1;
            foreach(var sl in slots){
                string skind=sl.S("kind","straight");
                if(skind=="straight"){
                    var p1=XY(sl.Vec("p1",2)[0],sl.Vec("p1",2)[1]);
                    var p2=XY(sl.Vec("p2",2)[0],sl.Vec("p2",2)[1]);
                    double r=sl.N("width")*.0005;
                    double dx=p2[0]-p1[0],dy=p2[1]-p1[1],len=Math.Sqrt(dx*dx+dy*dy);
                    Check(len>1e-7,"bad_slot",label);
                    double nx=-dy/len,ny=dx/len;
                    double a1x=p1[0]+r*nx,a1y=p1[1]+r*ny,a2x=p2[0]+r*nx,a2y=p2[1]+r*ny;
                    double b2x=p2[0]-r*nx,b2y=p2[1]-r*ny,b1x=p1[0]-r*nx,b1y=p1[1]-r*ny;
                    sk.AddToDB=true;
                    var l1=sk.CreateLine(a1x,a1y,0,a2x,a2y,0) as ISketchLine;
                    var arc2=sk.CreateArc(p2[0],p2[1],0,a2x,a2y,0,b2x,b2y,0,-1) as ISketchSegment;
                    var l2=sk.CreateLine(b2x,b2y,0,b1x,b1y,0) as ISketchLine;
                    var arc1=sk.CreateArc(p1[0],p1[1],0,b1x,b1y,0,a1x,a1y,0,-1) as ISketchSegment;
                    sk.AddToDB=false;
                    Check(l1!=null&&l2!=null&&arc1!=null&&arc2!=null,"create_slot",label);
                    var c1=(ISketchPoint)((ISketchArc)arc1).GetCenterPoint2();
                    var c2=(ISketchPoint)((ISketchArc)arc2).GetCenterPoint2();
                    ArcEndpoints((ISketchArc)arc2,a2x,a2y,b2x,b2y,out var a2s,out var a2e);
                    ArcEndpoints((ISketchArc)arc1,b1x,b1y,a1x,a1y,out var a1s,out var a1e);
                    MergeIfDistinct(this,(ISketchPoint)l1.GetEndPoint2(),a2s);
                    MergeIfDistinct(this,a2e,(ISketchPoint)l2.GetStartPoint2());
                    MergeIfDistinct(this,(ISketchPoint)l2.GetEndPoint2(),a1s);
                    MergeIfDistinct(this,a1e,(ISketchPoint)l1.GetStartPoint2());
                    if(placedIds!=null){
                        placedIds.Add(Numbers(a1s.GetID()));placedIds.Add(Numbers(a1e.GetID()));
                        placedIds.Add(Numbers(a2s.GetID()));placedIds.Add(Numbers(a2e.GetID()));
                    }
                    Constraint("sgTANGENT",(ISketchSegment)l1,arc2);
                    Constraint("sgTANGENT",arc2,(ISketchSegment)l2);
                    Constraint("sgTANGENT",(ISketchSegment)l2,arc1);
                    Constraint("sgTANGENT",arc1,(ISketchSegment)l1);
                    Constraint("sgSAMELENGTH",arc1,arc2);
                    Locate(c1,p1[0],p1[1]);Locate(c2,p2[0],p2[1]);
                    Drive(3,r,p2[0]+r*1.5,p2[1]+r*1.5,arc2);
                    d.ClearSelection2(true);
                }else{
                    var ctr=sl.Vec("center",2);
                    double Rmm=sl.N("radius"),rmm=sl.N("width")*.5;
                    double a1=sl.N("start_deg")*Math.PI/180.0,a2=sl.N("end_deg")*Math.PI/180.0;
                    double[] Pt(double radMm,double ang)=>XY(ctr[0]+radMm*Math.Cos(ang),ctr[1]+radMm*Math.Sin(ang));
                    var O=XY(ctr[0],ctr[1]);
                    var c1=Pt(Rmm,a1);var c2=Pt(Rmm,a2);
                    var o1=Pt(Rmm+rmm,a1);var o2=Pt(Rmm+rmm,a2);
                    var i2=Pt(Rmm-rmm,a2);var i1=Pt(Rmm-rmm,a1);
                    sk.AddToDB=true;
                    var arcOut=sk.CreateArc(O[0],O[1],0,o1[0],o1[1],0,o2[0],o2[1],0,ccwDir) as ISketchSegment;
                    var end2=sk.CreateArc(c2[0],c2[1],0,o2[0],o2[1],0,i2[0],i2[1],0,(short)-ccwDir) as ISketchSegment;
                    var arcIn=sk.CreateArc(O[0],O[1],0,i2[0],i2[1],0,i1[0],i1[1],0,(short)-ccwDir) as ISketchSegment;
                    var end1=sk.CreateArc(c1[0],c1[1],0,i1[0],i1[1],0,o1[0],o1[1],0,(short)-ccwDir) as ISketchSegment;
                    sk.AddToDB=false;
                    Check(arcOut!=null&&arcIn!=null&&end1!=null&&end2!=null,"create_arc_slot",label);
                    var oOut=(ISketchPoint)((ISketchArc)arcOut).GetCenterPoint2();
                    var oIn=(ISketchPoint)((ISketchArc)arcIn).GetCenterPoint2();
                    var pC1=(ISketchPoint)((ISketchArc)end1).GetCenterPoint2();
                    var pC2=(ISketchPoint)((ISketchArc)end2).GetCenterPoint2();
                    ArcEndpoints((ISketchArc)arcOut,o1[0],o1[1],o2[0],o2[1],out var outS,out var outE);
                    ArcEndpoints((ISketchArc)end2,o2[0],o2[1],i2[0],i2[1],out var e2S,out var e2E);
                    ArcEndpoints((ISketchArc)arcIn,i2[0],i2[1],i1[0],i1[1],out var inS,out var inE);
                    ArcEndpoints((ISketchArc)end1,i1[0],i1[1],o1[0],o1[1],out var e1S,out var e1E);
                    MergeIfDistinct(this,outE,e2S);
                    MergeIfDistinct(this,e2E,inS);
                    MergeIfDistinct(this,inE,e1S);
                    MergeIfDistinct(this,e1E,outS);
                    if(placedIds!=null){
                        placedIds.Add(Numbers(outS.GetID()));placedIds.Add(Numbers(outE.GetID()));
                        placedIds.Add(Numbers(inS.GetID()));placedIds.Add(Numbers(inE.GetID()));
                    }
                    Constraint("sgCOINCIDENT",oOut,oIn);
                    Constraint("sgTANGENT",arcOut,end2);Constraint("sgTANGENT",end2,arcIn);
                    Constraint("sgTANGENT",arcIn,end1);Constraint("sgTANGENT",end1,arcOut);
                    Locate(oOut,O[0],O[1]);Locate(pC1,c1[0],c1[1]);
                    // |O - C2| = R is already locked by tangency to arcOut and arcIn, so C2 has 1 DOF along the pitch circle.
                    bool fixC2X=Math.Abs(Math.Sin(a2))>=Math.Abs(Math.Cos(a2));
                    Locate(pC2,c2[0],c2[1],fixC2X,!fixC2X);
                    Drive(3,rmm/1000.0,c2[0]+rmm*.0015,c2[1]+rmm*.0015,end2);
                    d.ClearSelection2(true);
                }
            }
        }
        void Contours(D[] contours,bool closed=true,List<double[]> placedIds=null){
            short ccwDir=(axis=="x"||axis=="y")?(short)-1:(short)1;
            // GetID() is scoped to the active sketch (never compare against OriginProfileFeature's origin ID).
            var lockedCenters=new List<double[]>();
            if(placedIds!=null)foreach(var pid in placedIds)lockedCenters.Add(pid);
            foreach(var ct in contours){
                var startUv=ct.Vec("start",2);
                var segDefs=ct.Items("segments");
                var startCoord=XY(startUv[0],startUv[1]);
                var cur=startCoord;
                var segObjs=new List<ISketchSegment>();
                var startPts=new List<ISketchPoint>();
                var endPts=new List<ISketchPoint>();
                var endCoords=new List<double[]>();
                var arcInfo=new List<Tuple<int,ISketchSegment,double[],double[],double[],double,short>>();
                sk.AddToDB=true;
                for(int si=0;si<segDefs.Length;si++){
                    var sd=segDefs[si];
                    var toUv=sd.Vec("to",2);
                    var nxt=XY(toUv[0],toUv[1]);
                    if(sd.S("type")=="line"){
                        var ln=sk.CreateLine(cur[0],cur[1],0,nxt[0],nxt[1],0) as ISketchLine;
                        Check(ln!=null,"create_line",label);
                        segObjs.Add((ISketchSegment)ln);
                        startPts.Add((ISketchPoint)ln.GetStartPoint2());
                        endPts.Add((ISketchPoint)ln.GetEndPoint2());
                    }else{
                        var cUv=sd.Vec("center",2);
                        var ctr=XY(cUv[0],cUv[1]);
                        short dir=sd.B("ccw",true)?ccwDir:(short)-ccwDir;
                        var arc=sk.CreateArc(ctr[0],ctr[1],0,cur[0],cur[1],0,nxt[0],nxt[1],0,dir) as ISketchSegment;
                        Check(arc!=null,"create_arc",label);
                        double r=Math.Sqrt((cur[0]-ctr[0])*(cur[0]-ctr[0])+(cur[1]-ctr[1])*(cur[1]-ctr[1]));
                        segObjs.Add(arc);
                        ArcEndpoints((ISketchArc)arc,cur[0],cur[1],nxt[0],nxt[1],out var aS,out var aE);
                        startPts.Add(aS);
                        endPts.Add(aE);
                        arcInfo.Add(Tuple.Create(si,arc,cur,nxt,ctr,r,dir));
                    }
                    endCoords.Add(nxt);
                    cur=nxt;
                }
                sk.AddToDB=false;
                int m=segObjs.Count;
                for(int i=0;i<(closed?m:m-1);i++)MergeIfDistinct(this,endPts[i],startPts[(i+1)%m]);
                if(placedIds!=null){
                    for(int i=0;i<m;i++){
                        placedIds.Add(Numbers(startPts[i].GetID()));
                        placedIds.Add(Numbers(endPts[i].GetID()));
                    }
                }
                // An arc has 5 DOF. If its center was auto-merged with origin or an already-locked concentric arc center
                // (2 DOF consumed), locking both endpoints (2+2) would over-constrain (6>5). Reduce its end vertex to 1 DOF
                // along the circle tangent so total constraints = 2 + 2 + 1 = 5.
                var reducedEnd=new Dictionary<int,double[]>();
                var skipArcConstraint=new HashSet<int>();
                for(int k=0;k<arcInfo.Count;k++){
                    var ai=arcInfo[k];
                    var cp=(ISketchPoint)((ISketchArc)ai.Item2).GetCenterPoint2();
                    var cpId=Numbers(cp.GetID());
                    if(lockedCenters.Any(id=>id.SequenceEqual(cpId))){
                        if(!reducedEnd.ContainsKey(ai.Item1)){
                            reducedEnd[ai.Item1]=ai.Item5;
                            skipArcConstraint.Add(k);
                        }
                    }else{
                        lockedCenters.Add(cpId);
                    }
                }
                if(!closed)Locate(startPts[0],startCoord[0],startCoord[1]);
                for(int i=0;i<m;i++){
                    if(reducedEnd.TryGetValue(i,out var rCtr)){
                        double tx=-(endCoords[i][1]-rCtr[1]),ty=endCoords[i][0]-rCtr[0];
                        bool fixX=Math.Abs(tx)>=Math.Abs(ty);
                        Locate(endPts[i],endCoords[i][0],endCoords[i][1],fixX,!fixX);
                    }else{
                        Locate(endPts[i],endCoords[i][0],endCoords[i][1]);
                    }
                }
                for(int k=0;k<arcInfo.Count;k++){
                    if(skipArcConstraint.Contains(k))continue;
                    var ai=arcInfo[k];
                    var arc=ai.Item2;var pA=ai.Item3;var pB=ai.Item4;var ctr=ai.Item5;double r=ai.Item6;short dir=ai.Item7;
                    var cp=(ISketchPoint)((ISketchArc)arc).GetCenterPoint2();
                    double chord=Math.Sqrt((pB[0]-pA[0])*(pB[0]-pA[0])+(pB[1]-pA[1])*(pB[1]-pA[1]));
                    double a0=Math.Atan2(pA[1]-ctr[1],pA[0]-ctr[0]);
                    double a1=Math.Atan2(pB[1]-ctr[1],pB[0]-ctr[0]);
                    double sweep=a1-a0;
                    if(dir>0){while(sweep<=1e-9)sweep+=2*Math.PI;}
                    else{while(sweep>=-1e-9)sweep-=2*Math.PI;}
                    double absSweep=Math.Abs(sweep);
                    double aMid=a0+sweep*0.5;
                    bool majorOrSemicircle=chord>=2*r-1e-5||absSweep>1.5*Math.PI||chord<0.35*r;
                    bool lockCenter=majorOrSemicircle;
                    if(!lockCenter){
                        double mx=ctr[0]+r*1.25*Math.Cos(aMid),my=ctr[1]+r*1.25*Math.Sin(aMid);
                        if(!TryDrive(3,r,mx,my,arc))lockCenter=true;
                    }
                    if(lockCenter){
                        // Endpoints are fixed; center has 1 DOF along chord perpendicular bisector.
                        bool fixX=Math.Abs(pB[1]-pA[1])>=Math.Abs(pB[0]-pA[0]);
                        Locate(cp,ctr[0],ctr[1],fixX,!fixX);
                    }
                }
                d.ClearSelection2(true);
            }
        }
        string Kind(D op)=>op.S("kind",op.B("revolve",false)?(op.B("cut",false)?"revolve_cut":"revolve"):(op.B("cut",false)?"cut":"boss"));
        IFeature LastFeature(){
            IFeature last=null;
            for(var f=d.FirstFeature() as IFeature;f!=null;f=f.GetNextFeature() as IFeature)last=f;
            return last;
        }
        void SelectEdges(D op){
            d.ClearSelection2(true);
            if(op.B("all_edges",false)){
                var body=Values(((IPartDoc)d).GetBodies2(0,false)).Cast<IBody2>().FirstOrDefault();
                Check(body!=null,"no_body",label);
                foreach(var edge in Values(body.GetEdges()).Cast<IEntity>())Check(edge.Select4(true,null),"select_edge",label);
            }else{
                var body=Values(((IPartDoc)d).GetBodies2(0,false)).Cast<IBody2>().FirstOrDefault();
                Check(body!=null,"no_body",label);
                var faceSpecs=op.Items("face_edges",true);
                if(faceSpecs.Length>0){
                    var faces=Values(body.GetFaces()).Cast<IFace2>().Select(Surface.Read).Where(s=>s!=null).ToArray();
                    var idPose=new double[]{1,0,0,0,1,0,0,0,1,0,0,0};
                    foreach(var fs in faceSpecs){
                        var hits=faces.Where(s=>s.Fits(fs,idPose,false,out _)).ToArray();
                        Check(hits.Length==1,"face_edge_match",label+" 命中 "+hits.Length);
                        foreach(var edge in Values(hits[0].Face.GetEdges()).Cast<IEntity>())Check(edge.Select4(true,null),"select_edge",label);
                    }
                }
                var edges=Values(body.GetEdges()).Cast<IEdge>().ToArray();
                foreach(var p in op.Arr("edge_points",true)){
                    var q=Numbers(p);Check(q.Length==3,"edge_point",label);
                    double qx=q[0]/1000,qy=q[1]/1000,qz=q[2]/1000;
                    IEdge best=null;double bestDist=double.MaxValue;
                    foreach(var edge in edges){
                        var curve=edge.GetCurve() as ICurve;if(curve==null)continue;
                        var pt=Numbers(curve.GetClosestPointOn(qx,qy,qz));
                        if(pt.Length<3)continue;
                        double dx=pt[0]-qx,dy=pt[1]-qy,dz=pt[2]-qz;
                        double dist=Math.Sqrt(dx*dx+dy*dy+dz*dz)*1000;
                        if(dist<bestDist){bestDist=dist;best=edge;}
                    }
                    if(best!=null&&bestDist<=0.5){
                        Check(((IEntity)best).Select4(true,null),"select_edge",label);
                    }else{
                        Check(d.Extension.SelectByID2("","EDGE",qx,qy,qz,true,0,null,0),"select_edge",label);
                    }
                }
            }
            Check(((ISelectionMgr)d.SelectionManager).GetSelectedObjectCount2(-1)>0,"missing_edges",label);
        }
        void Finish(IFeature feat,D op){
            Check(feat!=null,"feature_failed",label);
            int err=feat.GetErrorCode2(out bool warning);
            Check(err==0&&!warning,"feature_failed",label+" error="+err);
            feat.Name=label;Check(feat.Name==label,"feature_rename",label);lastFeature=feat;
            d.ClearSelection2(true);
        }
        void PostFeature(D op){
            string kind=Kind(op);label=op.S("title");
            parent.C.Report("build_part.feature",new{file=Leaf(d),title=label,kind});
            if(kind=="fillet"){
                SelectEdges(op);
                d.FeatureFillet(op.N("radius")/1000,true,false,false,0);
                Finish(LastFeature(),op);return;
            }
            if(kind=="chamfer"){
                SelectEdges(op);
                // swChamferEqualDistance (16) can leave a no-op Chamfer feature
                // through IModelDoc2.FeatureChamferType in SW2024.  The
                // angle-distance form creates the actual cut consistently.
                short type=1;double distance=op.N("distance")/1000,chamferAngle=op.N("angle_deg",45)*Math.PI/180;
                d.FeatureChamferType(type,distance,chamferAngle,false,0,0,0,0);
                Finish(LastFeature(),op);return;
            }
            if(kind=="circular_pattern"){
                string seedName=op.S("seed","");
                var seedFeat=seedName!=""?((IPartDoc)d).FeatureByName(seedName) as IFeature:lastFeature;
                Check(seedFeat!=null,"missing_seed",label);
                d.ClearSelection2(true);
                Check(seedFeat.Select2(false,4),"select_seed",label);
                string axisName=op.S("axis_name","");
                if(axisName!=""){
                    Check(d.Extension.SelectByID2(axisName,"AXIS",0,0,0,true,1,null,0),"select_pattern_axis",axisName);
                }else{
                    var axisFeature=AxisFeature(op.S("axis","z"));
                    d.ClearSelection2(true);Check(seedFeat.Select2(false,4),"select_seed",label);Check(axisFeature.Select2(true,1),"select_pattern_axis",op.S("axis","z"));
                }
                double angleDeg=op.N("pattern_angle_deg",360);
                bool eqSpacing=op.ContainsKey("equal_spacing")?op.B("equal_spacing"):Math.Abs(angleDeg-360)<1e-6;
                double angle=angleDeg*Math.PI/180;
                var feat=d.FeatureManager.FeatureCircularPattern5(op.I("count"),angle,false,"",false,eqSpacing,false,false,false,false,0,0,"",false);
                Finish(feat,op);return;
            }
            if(kind=="linear_pattern"){
                string seedName=op.S("seed","");
                var seedFeat=seedName!=""?((IPartDoc)d).FeatureByName(seedName) as IFeature:lastFeature;
                Check(seedFeat!=null,"missing_seed",label);
                bool AxisNeg(IFeature af,string axKey){
                    var ra=af.GetSpecificFeature2() as IRefAxis;
                    if(ra==null)return false;
                    var pts=Numbers(ra.GetRefAxisParams());
                    if(pts.Length<6)return false;
                    int idx=axKey=="x"?0:axKey=="y"?1:2;
                    return pts[3+idx]-pts[idx]<0;
                }
                var ax1=AxisFeature(op.S("axis"));
                bool hasDir2=op.ContainsKey("axis2")||op.ContainsKey("count2");
                IFeature ax2=hasDir2?AxisFeature(op.S("axis2")):null;
                d.ClearSelection2(true);
                Check(seedFeat.Select2(false,4),"select_seed",label);
                Check(ax1.Select2(true,1),"select_dir1",label);
                if(ax2!=null)Check(ax2.Select2(true,2),"select_dir2",label);
                int n1=op.I("count"),n2=hasDir2?op.I("count2"):1;
                double sp1=op.N("spacing")/1000.0,sp2=hasDir2?op.N("spacing2")/1000.0:0.0;
                bool r1=op.B("reverse",false)^AxisNeg(ax1,op.S("axis"));
                bool r2=hasDir2&&(op.B("reverse2",false)^AxisNeg(ax2,op.S("axis2")));
                var feat=fm.FeatureLinearPattern3(n1,sp1,n2,sp2,r1,r2,"","",false,false);
                Finish(feat,op);return;
            }
            if(kind=="mirror"){
                var mPlane=Plane(op.S("plane"),op.N("offset_mm",0));
                bool mirrorBody=op.B("mirror_body",false);
                d.ClearSelection2(true);
                Check(mPlane.Select2(false,2),"select_mirror_plane",label);
                if(mirrorBody){
                    var bodies=Values(((IPartDoc)d).GetBodies2(0,false)).Cast<IBody2>().ToArray();
                    Check(bodies.Length>0,"no_body",label);
                    var sm=(ISelectionMgr)d.SelectionManager;var sd=sm.CreateSelectData();sd.Mark=256;
                    foreach(var b in bodies)Check(b.Select2(true,sd),"select_mirror_body",label);
                }else{
                    var seedNames=op.ContainsKey("seeds")?Strings(op.Arr("seeds")):new[]{lastFeature?.Name};
                    Check(seedNames.Length>0&&seedNames.All(x=>!String.IsNullOrEmpty(x)),"missing_seed",label);
                    foreach(var sn in seedNames){
                        var sf=((IPartDoc)d).FeatureByName(sn) as IFeature;
                        Check(sf!=null,"missing_seed",sn);
                        Check(sf.Select2(true,1),"select_mirror_seed",sn);
                    }
                }
                var feat=fm.InsertMirrorFeature2(mirrorBody,false,true,false,0);
                Finish(feat,op);return;
            }
            if(kind=="shell"){
                d.ClearSelection2(true);
                var openSpecs=op.Items("open_faces",true);
                if(openSpecs.Length>0){
                    var body=Values(((IPartDoc)d).GetBodies2(0,false)).Cast<IBody2>().FirstOrDefault();
                    Check(body!=null,"no_body",label);
                    var faces=Values(body.GetFaces()).Cast<IFace2>().Select(Surface.Read).Where(s=>s!=null).ToArray();
                    var identityPose=new double[]{1,0,0,0,1,0,0,0,1,0,0,0};
                    var sm=(ISelectionMgr)d.SelectionManager;var sd=sm.CreateSelectData();sd.Mark=1;
                    foreach(var os in openSpecs){
                        var hits=faces.Where(s=>s.Fits(os,identityPose,false,out _)).ToArray();
                        Check(hits.Length==1,"shell_face_match",label+" 命中 "+hits.Length);
                        Check(((IEntity)hits[0].Face).Select4(true,sd),"select_shell_face",label);
                    }
                }
                d.InsertFeatureShell(op.N("thickness")/1000.0,op.B("outward",false));
                Finish(LastFeature(),op);return;
            }
            if(kind=="counterbore"||kind=="countersink"){
                string origLabel=label;
                axis=op.S("axis");
                double fpos=op.N("face_pos"),bdep=op.N("bore_depth"),bd=op.N("bore_d");
                int dir=op.I("dir",-1);
                double loB=dir<0?fpos-bdep:fpos,hiB=dir<0?fpos:fpos+bdep;
                var ctrs=op.Arr("centers").Select(Numbers).ToArray();
                var boreCircs=ctrs.Select(c=>new[]{c[0],c[1],bd}).ToArray();
                // 1) Cut pilot/bore holes
                var boreOp=new D{{"title",origLabel+(kind=="counterbore"?"_底孔":"_孔")},{"kind","cut"},{"axis",axis},{"lo",loB},{"hi",hiB},{"circles",boreCircs}};
                Feature(boreOp);
                if(kind=="counterbore"){
                    double cdep=op.N("cbore_depth"),cd=op.N("cbore_d");
                    double loC=dir<0?fpos-cdep:fpos,hiC=dir<0?fpos:fpos+cdep;
                    var cbCircs=ctrs.Select(c=>new[]{c[0],c[1],cd}).ToArray();
                    var cbOp=new D{{"title",origLabel},{"kind","cut"},{"axis",axis},{"lo",loC},{"hi",hiC},{"circles",cbCircs}};
                    Feature(cbOp);
                }else{
                    double cd=op.N("csink_d"),ang=op.N("csink_angle_deg",90);
                    double chamferDist=(cd-bd)/2.0;
                    double chamferAngle=ang/2.0;
                    // Select top circular rim of each bore at face_pos
                    var pts=new List<object>();
                    foreach(var c in ctrs){
                        double u=c[0]+bd/2.0,v=c[1];
                        double[] pt3=axis=="z"?new[]{u,v,fpos}:axis=="y"?new[]{u,fpos,v}:new[]{fpos,u,v};
                        pts.Add(pt3);
                    }
                    var chOp=new D{{"title",origLabel},{"kind","chamfer"},{"distance",chamferDist},{"angle_deg",chamferAngle},{"edge_points",pts.ToArray()}};
                    PostFeature(chOp);
                }
                return;
            }
            if(kind=="helix_sweep"){
                axis=op.S("axis","z");
                double lo=op.N("lo",0),cd=op.N("coil_diameter"),wd=op.N("wire_diameter"),pitch=op.N("pitch"),rev=op.N("revolutions");
                bool cw=op.B("clockwise",true);
                double startRad=op.N("start_angle_deg",0)*Math.PI/180.0;
                var basis=Plane(axis,lo);
                d.ClearSelection2(true);
                Check(basis.Select2(false,0),"select_plane",label);
                sk.InsertSketch(true);
                var active=(ISketch)sk.ActiveSketch;
                var drawing=active as IFeature;
                Check(drawing!=null&&drawing.GetTypeName2()=="ProfileFeature","create_sketch",label);
                inverse=(IMathTransform)((IMathTransform)active.ModelToSketchTransform).Inverse();
                Circles(new[]{new[]{0.0,0.0,cd}});
                d.ClearSelection2(true);d.EditRebuild3();
                Check(active.GetConstrainedStatus()==3,"sketch_not_defined",label+" 螺旋基础圆未完全定义");
                sk.InsertSketch(true);
                d.ClearSelection2(true);
                Check(drawing.Select2(false,0),"select_helix_sketch",label);
                d.InsertHelix(false,cw,false,false,0,pitch*rev/1000.0,pitch/1000.0,rev,0,startRad);
                var helixFeat=LastFeature();
                Check(helixFeat!=null&&helixFeat.GetErrorCode2(out _)==0,"helix_failed",label);
                d.ClearSelection2(true);
                Check(helixFeat.Select2(false,4),"select_helix_path",label);
                var sweepFeat=fm.InsertProtrusionSwept4(false,false,0,false,false,0,0,false,0,0,0,0,true,true,true,0,true,true,wd/1000.0,0);
                Finish(sweepFeat,op);return;
            }
            if(kind=="loft"){
                axis=op.S("axis");
                var secs=op.Items("sections");
                var profileFeats=new List<IFeature>();
                for(int si=0;si<secs.Length;si++){
                    var sec=secs[si];
                    var basis=Plane(axis,sec.N("pos"));
                    d.ClearSelection2(true);
                    Check(basis.Select2(false,0),"select_plane",label+" sec="+si+" plane="+basis.Name);
                    sk.InsertSketch(true);
                    var active=sk.ActiveSketch as ISketch;
                    if(active==null){
                        d.ClearSelection2(true);
                        d.Extension.SelectByID2(basis.Name,"PLANE",0,0,0,false,0,null,0);
                        sk.InsertSketch(true);
                        active=sk.ActiveSketch as ISketch;
                    }
                    var drawing=active as IFeature;
                    Check(drawing!=null&&drawing.GetTypeName2()=="ProfileFeature","create_sketch",
                        label+" sec="+si+" plane="+basis.Name+" active="+(active!=null)+" type="+(drawing!=null?drawing.GetTypeName2():"null"));
                    inverse=(IMathTransform)((IMathTransform)active.ModelToSketchTransform).Inverse();
                    var placedIds=new List<double[]>();
                    foreach(var outline in sec.Arr("polygons",true))
                        Polygon(Values(outline).Select(Numbers).Select(row=>XY(row[0],row[1])).ToArray(),placedIds);
                    Circles(sec.Arr("circles",true).Select(Numbers));
                    Slots(sec.Items("slots",true),placedIds);
                    Contours(sec.Items("contours",true),true,placedIds);
                    d.ClearSelection2(true);d.EditRebuild3();
                    int st=active.GetConstrainedStatus();
                    Check(st==3,"sketch_not_defined",label+" 放样截面"+si+"状态 "+st);
                    sk.InsertSketch(true);
                    d.ClearSelection2(true);
                    Check(sk.ActiveSketch==null,"close_sketch",label+" sec="+si);
                    d.EditRebuild3();
                    profileFeats.Add(drawing);
                }
                d.ClearSelection2(true);
                for(int i=0;i<profileFeats.Count;i++)Check(profileFeats[i].Select2(i>0,1),"select_loft_section",label+" sec="+i);
                bool isThin=op.ContainsKey("thin_thickness");
                double thinM=isThin?op.N("thin_thickness")/1000.0:0.0;
                var loftFeat=fm.InsertProtrusionBlend(false,true,false,1.0,0,0,1.0,1.0,true,true,isThin,thinM,0,0,true,true,true);
                Finish(loftFeat,op);return;
            }
            if(kind=="pipe_sweep"){
                axis=op.S("axis","z");
                double pos=op.N("pos",0),diam=op.N("diameter");
                bool isThin=op.ContainsKey("wall_thickness");
                double wallM=isThin?op.N("wall_thickness")/1000.0:0.0;
                var basis=Plane(axis,pos);
                d.ClearSelection2(true);
                Check(basis.Select2(false,0),"select_plane",label);
                sk.InsertSketch(true);
                var active=(ISketch)sk.ActiveSketch;
                var drawing=active as IFeature;
                Check(drawing!=null&&drawing.GetTypeName2()=="ProfileFeature","create_sketch",label);
                inverse=(IMathTransform)((IMathTransform)active.ModelToSketchTransform).Inverse();
                Contours(new[]{op.Obj("path")},false);
                d.ClearSelection2(true);d.EditRebuild3();
                int st=active.GetConstrainedStatus();
                Check(st==3,"sketch_not_defined",label+" 扫描路径状态 "+st);
                sk.InsertSketch(true);
                d.ClearSelection2(true);
                Check(sk.ActiveSketch==null&&drawing.Select2(false,4),"select_sweep_path",label);
                var swFeat=fm.InsertProtrusionSwept4(false,false,0,false,false,0,0,isThin,wallM,0,0,0,true,true,true,0,true,true,diam/1000.0,0);
                Finish(swFeat,op);return;
            }
            throw new JobError("unsupported_feature",kind);
        }
        void Feature(D op){
            string kind=Kind(op);
            if(kind=="fillet"||kind=="chamfer"||kind=="circular_pattern"||kind=="linear_pattern"||kind=="mirror"||kind=="shell"||kind=="counterbore"||kind=="countersink"||kind=="helix_sweep"||kind=="loft"||kind=="pipe_sweep"){PostFeature(op);return;}
            axis=op.S("axis");label=op.S("title");
            double hi=op.N("hi"),lo=op.N("lo"),depth=(hi-lo)/1000;
            string tiltAxis=op.S("tilt_axis","");
            double tiltDeg=op.N("tilt_angle_deg",0);
            parent.C.Report("build_part.feature",new{file=Leaf(d),title=label,kind,tilt_axis=tiltAxis,tilt_angle_deg=tiltDeg});
            var basis=Plane(axis,(lo+hi)/2,tiltAxis,tiltDeg);
            d.ClearSelection2(true);
            Check(basis.Select2(false,0),"select_plane",label);
            sk.InsertSketch(true);
            var active=(ISketch)sk.ActiveSketch;
            var drawing=active as IFeature;
            Check(drawing!=null&&drawing.GetTypeName2()=="ProfileFeature","create_sketch",label);
            inverse=(IMathTransform)((IMathTransform)active.ModelToSketchTransform).Inverse();
            var placedIds=new List<double[]>();
            foreach(var outline in op.Arr("polygons",true))
                Polygon(Values(outline).Select(Numbers).Select(row=>XY(row[0],row[1])).ToArray(),placedIds);
            Circles(op.Arr("circles",true).Select(Numbers));
            Slots(op.Items("slots",true),placedIds);
            Contours(op.Items("contours",true),true,placedIds);
            if(kind=="revolve"||kind=="revolve_cut"){
                var line=op.Vec("centerline",2);
                double x0=line[0]/1000,x1=line[1]/1000;
                sk.AddToDB=true;
                var reference=(ISketchLine)sk.CreateCenterLine(x0,0,0,x1,0,0);
                sk.AddToDB=false;
                var start=(ISketchPoint)reference.GetStartPoint2();
                var end=(ISketchPoint)reference.GetEndPoint2();
                var startId=Numbers(start.GetID());
                var endId=Numbers(end.GetID());
                bool startMerged=placedIds.Any(id=>id.SequenceEqual(startId));
                bool endMerged=placedIds.Any(id=>id.SequenceEqual(endId));
                if(!startMerged)Locate(start,x0,0,true,true);
                if(!endMerged){
                    Constraint("sgHORIZONTAL2D",reference);
                    DriveLength((ISketchSegment)reference,x1-x0,(x0+x1)/2,-.009);
                }
            }
            d.ClearSelection2(true);
            d.EditRebuild3();
            int status=active.GetConstrainedStatus();
            if(status!=3){
                var pts=Values(active.GetSketchPoints2()).Cast<ISketchPoint>().Select(p=>new{id=Numbers(p.GetID()),x=Math.Round(p.X*1000,3),y=Math.Round(p.Y*1000,3),st=p.Status}).ToArray();
                var segs=Values(active.GetSketchSegments()).Cast<ISketchSegment>().Select(sg=>new{t=sg.GetType(),st=sg.Status}).ToArray();
                parent.C.Report("sketch.status_diag",new{label,status,pts,segs});
            }
            Check(status==3,"sketch_not_defined",label+" 状态 "+status);
            sk.InsertSketch(true);
            d.ClearSelection2(true);
            Check(sk.ActiveSketch==null&&drawing.Select2(false,0),"select_profile",label);
            IFeature feat;
            if(kind=="revolve")
                feat=fm.FeatureRevolve2(true,true,false,false,false,false,0,0,2*Math.PI,0,false,false,0,0,0,0,0,true,true,true);
            else if(kind=="revolve_cut"){
                d.ClearSelection2(true);
                Check(drawing.Select2(false,0),"select_profile",label);
                int code=d.FeatureRevolveCut2(2*Math.PI,false,0,0,0);
                Check(code==0,"feature_failed",label+" error="+code);
                feat=LastFeature();
            }else if(kind=="cut"||kind=="polygon_cut")
                feat=fm.FeatureCut4(true,false,false,6,0,depth,0,false,false,false,false,0,0,false,false,false,false,false,true,true,false,false,false,0,0,false,false);
            else
                feat=fm.FeatureExtrusion3(true,false,false,6,0,depth,0,false,false,false,false,0,0,false,false,false,false,true,true,true,0,0,false);
            Finish(feat,op);
        }
        public void Build(D[] operations){
            var view=d.ActiveView as IModelView;
            bool tree=fm.EnableFeatureTree,window=fm.EnableFeatureTreeWindow,graphics=view!=null&&view.EnableGraphicsUpdate;
            bool value=sw.GetUserPreferenceToggle(10),db=sk.AddToDB;
            try{
                fm.EnableFeatureTreeWindow=false;fm.EnableFeatureTree=false;
                if(view!=null)view.EnableGraphicsUpdate=false;
                if(value)sw.SetUserPreferenceToggle(10,false);
                Check(!sw.GetUserPreferenceToggle(10),"dimension_prompt","尺寸输入框未能临时关闭");
                foreach(var op in operations){
                    parent.C.CancelPoint();parent.RequireWrite(d,d.GetPathName());
                    Feature(op);
                }
            }finally{
                var failed=new List<string>();
                void Restore(string name,Action a,Func<bool> check){
                    try{a();if(!check())failed.Add(name);}catch(Exception e){failed.Add(name+" "+e.Message);}
                }
                Restore("输入尺寸值",()=>{if(sw.GetUserPreferenceToggle(10)!=value)sw.SetUserPreferenceToggle(10,value);},()=>sw.GetUserPreferenceToggle(10)==value);
                Restore("AddToDB",()=>sk.AddToDB=db,()=>sk.AddToDB==db);
                if(view!=null)Restore("graphics",()=>view.EnableGraphicsUpdate=graphics,()=>view.EnableGraphicsUpdate==graphics);
                Restore("tree",()=>fm.EnableFeatureTree=tree,()=>fm.EnableFeatureTree==tree);
                Restore("window",()=>fm.EnableFeatureTreeWindow=window,()=>fm.EnableFeatureTreeWindow==window);
                parent.C.Report("build_part.restored",new{value,db,failed});
                Check(failed.Count==0,"restore_failed",Json(failed));
            }
        }
    }
}
}
