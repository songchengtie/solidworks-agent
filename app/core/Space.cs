using System;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Batch {
    // All solids, including hidden ones. GetBodies3 can include assembly-cut bodies.
    // The component Transform2 returned in the root assembly is already global.
    static double[] SolidExtent(IBody2 b,double[] pose){
        var box=new double[6];
        for(int k=0;k<6;k++){
            int i=k%3,sign=k<3?-1:1;
            if(!b.GetExtremePoint(sign*pose[i],sign*pose[i+3],sign*pose[i+6],out double x,out double y,out double z))
                throw new InvalidOperationException("GetExtremePoint "+k);
            box[k]=pose[9+i]+1000*(pose[i]*x+pose[3+i]*y+pose[6+i]*z);
            if(!FiniteExtent(box[k])||(k>2&&box[k]<box[i]))throw new InvalidOperationException("Invalid solid extent");
        }
        return box;
    }
    static bool FiniteExtent(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
    // Near an edge, different poses can select different local extrema. Every candidate
    // must still be an actual point on this body. Compare its ORIGINAL axis coordinate.
    // Never mix points from the two solvers or compare inflated boxes.
    static void RefineAxis(IBody2 b,double[] pose,double[] box,int k){
        int i=k%3,j=(i+1)%3,l=(i+2)%3,sign=k<3?-1:1;
        foreach(double shift in new[]{1e-8,1e-6,1e-4,1e-3})
        foreach(int di in new[]{-1,0,1})
        foreach(int dj in new[]{-1,0,1}){
            if(di==0&&dj==0)continue;
            double Direction(int r)=>sign*pose[3*r+i]+shift*(di*pose[3*r+j]+dj*pose[3*r+l]);
            if(b.GetExtremePoint(Direction(0),Direction(1),Direction(2),out double x,out double y,out double z)){
                double candidate=pose[9+i]+1000*(pose[i]*x+pose[3+i]*y+pose[6+i]*z);
                if(FiniteExtent(candidate)&&sign*candidate>sign*box[k])box[k]=candidate;
            }
        }
    }
    // A directional search may settle on the wrong adjoining rim. Evaluate
    // additional supports on each body independently. Never take a point on
    // an extended circle or torus without checking the actual trimmed entity.
    static D RefineRoundSupport(IBody2 body,double[] pose,double[] box,int k){
        int i=k%3,sign=k<3?-1:1;
        var direction=new[]{sign*pose[i],sign*pose[i+3],sign*pose[i+6]};
        double before=box[k],best=before;
        int tested=0,matched=0;
        double[] point=null;
        string source=null;
        void Test(string kind,double[] p,Func<double,double,double,object> closest){
            bool torus=kind=="torus";
            int count=torus?8:7;
            if(p.Length<count||!p.Take(count).All(FiniteExtent)||p[6]<=0)return;
            if(torus&&(p[7]<=0||p[6]<=p[7]))return; // regular ring tori only
            var axis=p.Skip(3).Take(3).ToArray();
            double norm=Dot(axis,axis);
            if(norm<1e-12)return;
            var radial=Sub(direction,Times(axis,Dot(direction,axis)/norm));
            double length=Length(radial);
            if(length<1e-12)return;
            var target=Sub(p.Take(3).ToArray(),Times(radial,-p[6]/length));
            if(torus)target=Sub(target,Times(direction,-p[7]/Length(direction)));
            tested++;
            var xyz=Numbers(closest(target[0],target[1],target[2])).Take(3).ToArray();
            if(xyz.Length!=3||!xyz.All(FiniteExtent)||Length(Sub(xyz,target))>1e-8)return;
            matched++;
            double value=pose[9+i]+sign*1000*Dot(direction,xyz);
            if(!FiniteExtent(value))return;
            if(sign*(value-best)>0){best=value;source=kind;point=Times(xyz,1000);}
            else if(point==null&&Math.Abs(value-best)<1e-8){source=kind;point=Times(xyz,1000);}
        }
        foreach(IEdge edge in Values(body.GetEdges())){
            var curve=edge.GetCurve() as ICurve;
            if(curve!=null&&curve.IsCircle())Test("circle",Numbers(curve.CircleParams),edge.GetClosestPointOn);
        }
        foreach(IFace2 face in Values(body.GetFaces())){
            var surface=face.GetSurface() as ISurface;
            if(surface!=null&&surface.IsTorus())Test("torus",Numbers(surface.TorusParams),face.GetClosestPointOn);
        }
        box[k]=best;
        return new D{{"index",k},{"tested",tested},{"matched",matched},{"before_mm",before},
                     {"after_mm",best},{"source",source},{"point_mm",point}};
    }
    static void ReadSpace(IComponent2 c,D row,bool assembly){
        var data=new D{{"assembly",assembly}};
        row["space"]=data;
        void Read(string key,Action action){
            try{action();}
            catch(Exception e)when(OptionalRead(e)){data[key+"_error"]=Err(e);}
        }
        Read("hidden",()=>data["hidden"]=c.IsHidden(false));
        Read("envelope",()=>data["envelope"]=c.IsEnvelope());
        Read("component_id",()=>data["component_id"]=c.GetID());
        if(assembly){
            Read("solving",()=>data["solving"]=c.Solving);
            return;
        }
        Read("coarse",()=>{
            var a=Numbers(c.GetBox(false,false));
            if(a.Length==6 && a.All(FiniteExtent))data["sw_box_mm"]=Times(a,1000);
        });
        Read("solid",()=>{
            var pose=(double[])row["pose"];
            var bodies=Values(c.GetBodies3(0,out object info)).Cast<IBody2>().ToArray();
            data["solids"]=bodies.Length;
            data["body_info"]=Values(info);
            if(bodies.Length==0)throw new InvalidOperationException("No solid bodies");
            double[] bounds=null,checkBox=null;
            var different=new System.Collections.Generic.List<D>();
            double worst=0,mm3=0;
            int verified=0,volumes=0;
            foreach(var b in bodies){
                if(b==null)throw new InvalidOperationException("Missing solid");
                var a=SolidExtent(b,pose);
                Read("volume",()=>{
                    var v=Numbers(b.GetMassProperties(1));
                    if(v.Length<4 || !(v[3]>0) || !FiniteExtent(v[3]))throw new InvalidOperationException("No volume");
                    mm3+=v[3]*1e9;
                    volumes++;
                });
                // Independent placement path through the native solid kernel, on a transient copy only.
                Read("check",()=>{
                    var tmp=b.Copy() as IBody2;
                    if(tmp==null||!tmp.IsTemporaryBody()||!tmp.ApplyTransform(c.Transform2))
                        throw new InvalidOperationException("Cannot place body copy");
                    var identity=new double[]{1,0,0,0,1,0,0,0,1,0,0,0};
                    var placed=SolidExtent(tmp,identity);
                    var before=(double[])a.Clone();
                    var copyBefore=(double[])placed.Clone();
                    double raw=Enumerable.Range(0,6).Max(k=>Math.Abs(placed[k]-a[k]));
                    var supports=new System.Collections.Generic.List<D>();
                    for(int k=0;k<6;k++)if(Math.Abs(placed[k]-a[k])>1e-4){
                        RefineAxis(b,pose,a,k);
                        RefineAxis(tmp,identity,placed,k);
                        if(Math.Abs(placed[k]-a[k])>1e-4){
                            try{
                                var localBox=(double[])a.Clone();
                                var copyBox=(double[])placed.Clone();
                                var local=RefineRoundSupport(b,pose,localBox,k);
                                var copy=RefineRoundSupport(tmp,identity,copyBox,k);
                                supports.Add(new D{{"axes",local},{"copy",copy}});
                                a[k]=localBox[k];
                                placed[k]=copyBox[k];
                            }
                            catch(Exception e)when(OptionalRead(e)){
                                supports.Add(new D{{"index",k},{"error",Err(e)}});
                            }
                        }
                    }
                    if(checkBox==null)checkBox=(double[])placed.Clone();
                    else for(int k=0;k<6;k++)checkBox[k]=k<3?Math.Min(checkBox[k],placed[k]):Math.Max(checkBox[k],placed[k]);
                    double delta=Enumerable.Range(0,6).Max(k=>Math.Abs(placed[k]-a[k]));
                    if(raw>1e-4)
                        different.Add(new D{{"body_index",verified},{"initial_delta_mm",raw},{"initial_axes_mm",before},
                                          {"initial_copy_mm",copyBefore},{"max_mm",delta},{"via_axes_mm",a},{"via_copy_mm",placed},{"round_support",supports}});
                    worst=Math.Max(worst,delta);
                    verified++;
                });
                if(bounds==null)bounds=(double[])a.Clone();
                else for(int k=0;k<6;k++)bounds[k]=k<3?Math.Min(bounds[k],a[k]):Math.Max(bounds[k],a[k]);
            }
            data["box_mm"]=bounds;
            if(volumes==bodies.Length)data["sum_solid_volume_mm3"]=mm3;
            data["checked_solids"]=verified;
            if(verified>0)data["max_body_delta_mm"]=worst;
            if(different.Count>0)data["body_disagreements"]=different;
            if(verified==bodies.Length){
                data["copy_box_mm"]=checkBox;
                data["max_delta_mm"]=Enumerable.Range(0,6).Max(k=>Math.Abs(checkBox[k]-bounds[k]));
            }
        });
    }
}
}
