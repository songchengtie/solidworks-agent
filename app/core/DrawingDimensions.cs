using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Plan {
    static void DrawingDimensionsPlan(D[] marks,HashSet<string> views){
        Check(marks.Length!=0,"empty_dimensions","dimensions 不能为空");
        foreach(var d in marks){
            d.Only("view axis targets at_mm value_mm scale tolerance_mm prefix suffix");
            string name=d.S("view"),axis=d.S("axis");
            Check(views.Contains(name),"unknown_dimension_view",name);
            Check(axis=="h"||axis=="v"||axis=="d","bad_dimension_axis",axis);
            bool dia=axis=="d";
            var targets=d.Items("targets");
            Check(targets.Length==(dia?1:2),"bad_dimension_targets",name);
            foreach(var p in targets){
                p.Only("xy_mm diameter_mm");
                p.Vec("xy_mm",2);
                if(dia||p.ContainsKey("diameter_mm"))
                    Check(p.N("diameter_mm")>0,"bad_dimension_diameter",name);
            }
            var at=d.Vec("at_mm",2);
            double scale=d.N("scale"),nominal=d.N("value_mm");
            Check(scale>0&&nominal>0,"bad_dimension_size",name);
            var first=targets[0].Vec("xy_mm",2);
            int i=axis=="h"?0:1;
            double expected=dia?targets[0].N("diameter_mm"):Math.Abs(targets[1].Vec("xy_mm",2)[i]-first[i]);
            Check(Math.Abs(expected-nominal)<1e-7,"bad_dimension_value",name+" 尺寸与目标不符");
            if(dia){
                double dx=at[0]/scale-first[0],dy=at[1]/scale-first[1];
                Check(Math.Sqrt(dx*dx+dy*dy)>nominal/2,"bad_diameter_leader",name);
            }
            if(d.ContainsKey("tolerance_mm")){
                var limits=d.Vec("tolerance_mm",2);
                Check(limits[0]<limits[1]&&nominal+limits[0]>0,"bad_dimension_tolerance",name);
                foreach(double n in limits)DimensionDigits(n);
            }
            DimensionDigits(nominal);
            if(d.ContainsKey("prefix"))
                Check(dia&&System.Text.RegularExpressions.Regex.IsMatch(d.S("prefix"),@"\A([1-9][0-9]*×)?<MOD-DIAM>\z"),"bad_dimension_prefix",name);
            string suffix=d.S("suffix","");
            Check((dia||suffix=="")&&suffix.IndexOfAny(new[]{'<','>','\r','\n'})<0,"bad_dimension_suffix",name);
        }
    }
    internal static int DimensionDigits(double n){
        for(int i=0;i<=6;i++)if(Math.Abs(n-Math.Round(n,i))<1e-9)return i;
        throw new JobError("bad_dimension_precision","尺寸或偏差精度超过六位小数");
    }
}
public sealed partial class Batch {
    // Physical edge verification matters for repeated pitches and concentric rims.
    static void PickDimensionEdge(IModelDoc2 doc,IView view,D mark,D point,int index,double cx,double cy){
        var xy=point.Vec("xy_mm",2);
        double scale=mark.N("scale"),x=cx+xy[0]*scale*.001,y=cy+xy[1]*scale*.001;
        double tx=x,ty=y;
        bool circle=point.ContainsKey("diameter_mm");
        if(circle){
            var at=mark.Vec("at_mm",2);
            double dx=.6,dy=.8;
            if(mark.S("axis")=="d"){dx=at[0]-xy[0]*scale;dy=at[1]-xy[1]*scale;}
            double k=point.N("diameter_mm")*.0005*scale/Math.Sqrt(dx*dx+dy*dy);
            tx+=dx*k;ty+=dy*k;
        }
        string key=mark.S("view")+" "+mark.S("axis")+" "+xy[0]+","+xy[1];
        doc.ViewZoomTo2(tx-.006,ty-.006,0,tx+.006,ty+.006,0);
        Check(doc.Extension.SelectByID2("","EDGE",tx,ty,0,index>1,0,null,0),"drawing_edge_missing",key);
        var sel=(ISelectionMgr)doc.SelectionManager;
        // SW may include a drawing view ahead of its selected edge.
        int last=sel.GetSelectedObjectCount2(-1);
        var owner=sel.GetSelectedObjectsDrawingView2(last,-1);
        var edge=sel.GetSelectedObject6(last,-1) as IEdge;
        // Some display modes return no owner. The rebuilt dimension must still
        // be found by its full name on this exact view before export.
        Check((owner==null||owner.Name==view.Name)&&edge!=null,"drawing_edge_owner",
              key+" selected="+String.Join(",",Enumerable.Range(1,last).Select(i=>sel.GetSelectedObjectType3(i,-1)))+" view="+owner?.Name+" expected="+view.Name+" sheet="+tx*1000+","+ty*1000);
        var curve=edge.GetCurve() as ICurve;
        Check(curve!=null&&(circle?curve.IsCircle():curve.IsLine()),"drawing_edge_type",key);
        var m=Numbers(view.ModelToViewTransform.ArrayData);
        var span=edge.GetCurveParams3();
        Check(m.Length>=13&&span!=null,"drawing_edge_geometry",key);
        double Project(double[] p,int i)=>m[9+i]+m[12]*(m[i]*p[0]+m[i+3]*p[1]+m[i+6]*p[2]);
        const double eps=.000001; // 0.001 mm on paper
        if(circle){
            var p=Numbers(curve.CircleParams);
            Check(p.Length>=7&&Math.Abs(span.UMaxValue-span.UMinValue-2*Math.PI)<1e-6&&
                  Math.Abs(m[2]*p[3]+m[5]*p[4]+m[8]*p[5])>.999999,"drawing_full_circle_required",key);
            Check(Math.Abs(Project(p,0)-x)<eps&&Math.Abs(Project(p,1)-y)<eps&&Math.Abs(2000*p[6]-point.N("diameter_mm"))<1e-7,
                  "drawing_circle_mismatch",key);
        }else{
            var a=Numbers(span.StartPoint);var b=Numbers(span.EndPoint);
            Check(a.Length>=3&&b.Length>=3,"drawing_edge_geometry",key);
            int axis=mark.S("axis")=="h"?0:1;
            double anchor=axis==0?x:y,along=axis==0?y:x;
            double u=Project(a,1-axis),v=Project(b,1-axis);
            Check(Math.Abs(Project(a,axis)-anchor)<eps&&Math.Abs(Project(b,axis)-anchor)<eps&&
                  Math.Abs(v-u)>eps&&along>=Math.Min(u,v)-eps&&along<=Math.Max(u,v)+eps,"drawing_line_mismatch",key);
        }
    }
    static int ToleranceType(double[] limits)=>limits==null?0:limits[0]==-limits[1]?4:2;
    static double[] Deviations(D mark)=>mark.ContainsKey("tolerance_mm")?mark.Vec("tolerance_mm",2):null;
    List<Tuple<D,string>> PlaceDrawingDimensions(IModelDoc2 doc,IDrawingDoc drw,Dictionary<string,IView> views,D[] marks,double w,double h){
        var result=new List<Tuple<D,string>>();
        if(marks.Length==0)return result;
        var centers=new Dictionary<string,double[]>(CI);
        foreach(var name in marks.Select(d=>d.S("view")).Distinct(CI)){
            var b=Numbers(views[name].GetOutline());
            Check(b.Length>=4,"drawing_outline",name);
            centers[name]=new[]{(b[0]+b[2])/2,(b[1]+b[3])/2};
        }
        try{
            foreach(var d in marks){
                C.CancelPoint();
                string name=d.S("view"),axis=d.S("axis");
                C.Report("drawing_sheet.dimension",new{view=name,axis,index=result.Count+1});
                var view=views[name];
                Check(SameScale(Numbers(view.ScaleRatio),new[]{d.N("scale"),1.0}),"drawing_dimension_scale",name);
                double cx=centers[name][0],cy=centers[name][1];
                var at=d.Vec("at_mm",2);
                double x=cx+at[0]*.001,y=cy+at[1]*.001;
                Check(x>0&&x<w&&y>0&&y<h,"drawing_dimension_outside_sheet",name);
                doc.ClearSelection2(true);
                int index=0;
                foreach(var p in d.Items("targets"))PickDimensionEdge(doc,view,d,p,++index,cx,cy);
                var dd=(axis=="h"?doc.AddHorizontalDimension2(x,y,0):axis=="v"?doc.AddVerticalDimension2(x,y,0):
                        doc.AddDiameterDimension2(x,y,0)) as IDisplayDimension;
                Check(dd!=null,"drawing_dimension_failed",name+" "+axis);
                var md=(IDimension)dd.GetDimension2(0);
                Check(Math.Abs(Math.Abs(md.SystemValue)*1000-d.N("value_mm"))<1e-7,"drawing_dimension_value",name);
                if(d.ContainsKey("prefix"))dd.SetText(1,d.S("prefix"));
                if(d.S("suffix","")!="")dd.SetText(2,d.S("suffix"));
                var limits=Deviations(d);
                var tol=(IDimensionTolerance)md.Tolerance;
                tol.Type=ToleranceType(limits);
                int precision=2;
                if(limits!=null){
                    tol.SetValues(limits[0]*.001,limits[1]*.001);
                    precision=Math.Max(precision,limits.Max(Plan.DimensionDigits));
                }
                dd.SetPrecision3(Plan.DimensionDigits(d.N("value_mm")),2,precision,2);
                var ann=(IAnnotation)dd.GetAnnotation();
                var font=(ITextFormat)ann.GetTextFormat(0);
                font.CharHeight=axis=="d"?.004:.0035;
                ann.SetTextFormat(0,false,font);
                if(axis!="d")dd.ArrowSide=0; // Inside arrows at each shared extension line.
                result.Add(Tuple.Create(d,md.FullName));
            }
        }finally{
            doc.ClearSelection2(true);
            drw.ActivateView("");
            doc.ViewZoomtofit2();
        }
        return result;
    }

    static List<D> VerifyDrawingDimensions(Dictionary<string,IView> views,List<Tuple<D,string>> placed,double w,double h){
        var records=new List<D>();
        foreach(var group in placed.GroupBy(t=>t.Item1.S("view"),CI)){
            var found=new Dictionary<string,IDisplayDimension>(CI);
            var v=views[group.Key];
            for(var dd=v.GetFirstDisplayDimension5() as IDisplayDimension;dd!=null;dd=dd.GetNext5() as IDisplayDimension)
                found.Add(((IDimension)dd.GetDimension2(0)).FullName,dd);
            Check(found.Count==group.Count(),"drawing_dimension_count",group.Key);
            foreach(var item in group){
                var d=item.Item1;string key=item.Item2;
                Check(found.TryGetValue(key,out var dd),"drawing_dimension_missing",key);
                var ann=(IAnnotation)dd.GetAnnotation();
                Check(!ann.IsDangling()&&!dd.GetOverride(),"drawing_dimension_detached",key);
                var md=(IDimension)dd.GetDimension2(0);
                double actual=Math.Abs(md.SystemValue)*1000;
                Check(Math.Abs(actual-d.N("value_mm"))<1e-7,"drawing_dimension_value",key);
                Check(dd.GetPrimaryPrecision2()==Plan.DimensionDigits(d.N("value_mm")),"drawing_dimension_precision",key);
                var pos=Numbers(ann.GetPosition());
                Check(pos.Length>=2&&pos[0]>=0&&pos[0]<=w&&pos[1]>=0&&pos[1]<=h,"drawing_dimension_position",key);
                var tol=(IDimensionTolerance)md.Tolerance;
                var limits=Deviations(d);
                Check(tol.Type==ToleranceType(limits),"drawing_tolerance_type",key);
                double lo=0,hi=0;
                if(limits!=null){
                    Check(dd.GetPrimaryTolPrecision2()>=limits.Max(Plan.DimensionDigits),"drawing_tolerance_precision",key);
                    tol.GetMinValue2(out lo);tol.GetMaxValue2(out hi);
                    lo=tol.Type==4?-hi*1000:lo*1000;hi*=1000;
                    Check(Math.Abs(lo-limits[0])<1e-7&&Math.Abs(hi-limits[1])<1e-7,"drawing_tolerance_value",key);
                }
                string prefix=dd.GetText(1)??"",suffix=dd.GetText(2)??"";
                Check((!d.ContainsKey("prefix")||prefix==d.S("prefix"))&&suffix==d.S("suffix",""),"drawing_dimension_text",key+" "+prefix+suffix);
                Check(d.S("axis")=="d"||dd.ArrowSide==0,"drawing_dimension_arrows",key);
                records.Add(new D{{"view",group.Key},{"name",key},{"axis",d.S("axis")},{"value_mm",actual},
                    {"sheet_mm",Times(pos.Take(2).ToArray(),1000)},{"prefix",prefix},{"suffix",suffix},
                    {"tolerance_mm",limits==null?null:new[]{lo,hi}},{"tolerance_type",tol.Type},{"arrow_side",dd.ArrowSide},{"dangling",false}});
            }
        }
        return records;
    }
}
}
