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
public sealed partial class Plan {
    internal static void Changes(D[] edits,bool trial=false){
        var names=new HashSet<string>(CI);
        foreach(var x in edits){
            x.Only(trial?"name from to unit expect":"name from to unit");
            string n=x.S("name");
            Check(n.Length<220&&n.IndexOfAny(new[]{'\n','\r','\0'})<0,"bad_name",n);
            Check(trial||names.Add(n),"duplicate_dimension",n);
            Check(new[]{"mm","deg","count"}.Contains(x.S("unit","mm")),"bad_unit",n);
            Check(x.N("from")!=x.N("to"),"no_change",n);
            if(x.ContainsKey("expect"))Shape(x.Obj("expect"),true);
        }
    }
    internal static void Shape(D a,bool delta=false){
        a.Only(delta?"box_delta volume_delta removed added":"box volume bodies sketches dimensions cylinders kg");
        foreach(string key in a.Keys){
            if(key=="box"||key=="box_delta"){a.Vec(key,6);continue;}
            if(key=="cylinders"||key=="removed"||key=="added"){
                foreach(var row in a.Arr(key)){
                    var vector=Values(row);Check(vector.Length==4&&vector.All(v=>Num(v,key)>-1e12),"invalid_cylinders",key);
                }
                continue;
            }
            if(key=="bodies"||key=="sketches"||key=="dimensions")Check(a.I(key)>=0,"bad_count",key);
            else a.N(key);
        }
    }
    static void PartPlan(D s,HashSet<string> files){
        s.Only("op file config database material expect trials set after");
        RequireDoc(s,files);
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldprt"),"wrong_file",s.S("file"));
        s.S("config","");
        bool hasDb=s.ContainsKey("database"),hasMat=s.ContainsKey("material");
        Check(hasDb==hasMat,"material_fields","database 和 material 必须同时提供");
        if(hasMat){s.S("database");s.S("material");}
        Changes(s.Items("trials",true),true);Changes(s.Items("set",true));
        if(s.ContainsKey("expect"))Shape(s.Obj("expect"));
        if(s.ContainsKey("after"))Shape(s.Obj("after"));
        Check(!s.ContainsKey("after")||s.Items("set",true).Length>0||hasMat,"bad_after","after 需要 set 或 material");
    }
}
public sealed partial class Batch {
    static void Near(double a,double b,double tol,string what){
        Check(Math.Abs(a-b)<=tol,"value_mismatch",what+" 期望 "+b.ToString("G12")+"，实际 "+a.ToString("G12")+"，容差 "+tol);
    }
    static void Near(double[] a,double[] b,double t,string what){
        Check(a.Length==b.Length,"vector_length",what);
        for(int j=0;j<a.Length;j++)Near(a[j],b[j],t,what+"["+j+"]");
    }
    static double Scale(string unit)=>unit=="mm"?1000:unit=="deg"?180/Math.PI:1;
    static double Value(IDimension d,string unit)=>d.SystemValue*Scale(unit);
    static void SetDim(IDimension d,D change,bool restore=false){
        string name=change.S("name"),unit=change.S("unit","mm");
        Check(d!=null&&d.DrivenState==2&&!d.ReadOnly,"not_driving","找不到可写驱动尺寸 "+name);
        int type=d.GetType();
        Check(type==(unit=="mm"?0:unit=="deg"?1:2),"unit_mismatch",name+" 类型 "+type+" 不能用 "+unit);
        double target=change.N(restore?"from":"to");
        if(!restore)Near(Value(d,unit),change.N("from"),0.00001,name+" 原值");
        int code=d.SetSystemValue3(target/Scale(unit),1,null);
        Check(code==0,"dimension_failed",name+" SetSystemValue3="+code);
    }
    static double[][] Sorted(IEnumerable<double[]> rows)=>rows.OrderBy(a=>a[0]).ThenBy(a=>a[1]).ThenBy(a=>a[2]).ThenBy(a=>a[3]).ToArray();
    static void MatchRows(IEnumerable<double[]> actual,IEnumerable<double[]> expected,string label){
        var x=Sorted(actual);var y=Sorted(expected);
        Check(x.Length==y.Length,"cylinder_count",label+" 实际 "+x.Length+"，期望 "+y.Length);
        for(int i=0;i<x.Length;i++)Near(x[i],y[i],0.00002,label+" 第 "+(i+1)+" 行");
    }
    sealed class PartState {
        public int bodies,sketches,dimensions;
        public double[] box;
        public double volume,kg;
        public double[][] cylinders;
        public string config;
        public List<D> sketch_data;
        public Dictionary<string,double[]> dims;
        public Dictionary<string,string> units;
        public void Expect(D e){
            foreach(var k in e.Keys)switch(k){
                case "bodies":Near(bodies,e.I(k),0,k);break;
                case "sketches":Near(sketches,e.I(k),0,k);break;
                case "dimensions":Near(dimensions,e.I(k),0,k);break;
                case "volume":Near(volume,e.N(k),0.0001,k);break;
                case "kg":Near(kg,e.N(k),0.000001,k);break;
                case "box":Near(box,e.Vec(k,6),0.00002,k);break;
                case "cylinders":MatchRows(cylinders,e.Arr(k).Select(Numbers),k);break;
                default:throw new JobError("bad_expect",k);
            }
        }
        public void Unrelated(PartState b,IEnumerable<string> edited){
            var skip=new HashSet<string>(edited,CI);
            Check(config==b.config&&Json(sketch_data)==Json(b.sketch_data)&&bodies==b.bodies&&dimensions==b.dimensions,"topology_changed","配置、草图、实体数或尺寸数改变");
            foreach(var kv in dims){
                Check(b.dims.TryGetValue(kv.Key,out var v),"dimension_missing",kv.Key);
                Check(units[kv.Key]==b.units[kv.Key],"dimension_type",kv.Key+" 尺寸类型改变");
                if(skip.Contains(kv.Key))Near(v[0],2,0,kv.Key+" 未驱动");
                else Near(v,kv.Value,0.000001,kv.Key+" 发生非目标变化");
            }
        }
        public void SameAs(PartState b){
            Unrelated(b,Array.Empty<string>());
            Near(b.box,box,0.00001,"外形");
            Near(b.volume,volume,0.0001,"体积");
            Near(b.kg,kg,0.000001,"质量");
            MatchRows(b.cylinders,cylinders,"圆柱面");
        }
    }
    PartState Snapshot(IModelDoc2 doc){
        Check(doc.ForceRebuild3(false),"rebuild_failed",Leaf(doc));
        var features=Walk(doc,true);
        features.RequireClean(Leaf(doc));
        var bodies=Values(((IPartDoc)doc).GetBodies2(0,false)).Cast<IBody2>().ToArray();
        Check(bodies.Length>0,"no_body",Leaf(doc));
        var bounds=new double[6];
        var axes=new List<double[]>();
        foreach(int j in Enumerable.Range(0,6)){
            double sign=j<3?-1:1;
            var a=new double[3];a[j%3]=sign;
            bounds[j]=sign*bodies.Max(b=>{
                Check(b.GetExtremePoint(a[0],a[1],a[2],out double x,out double y,out double z),"no_extreme",Leaf(doc));
                return sign*new[]{x,y,z}[j%3]*1000;
            });
        }
        foreach(var b in bodies)foreach(IFace2 f in Values(b.GetFaces())){
            var surface=(ISurface)f.GetSurface();
            if(!surface.IsCylinder())continue;
            var p=Numbers(surface.CylinderParams);
            int j=Enumerable.Range(0,3).OrderByDescending(k=>Math.Abs(p[k+3])).First();
            if(Math.Abs(p[j+3])>.99999){
                var yz=Enumerable.Range(0,3).Where(k=>k!=j).Select(k=>Math.Round(p[k]*1000,5)).ToArray();
                axes.Add(new[]{(double)j,yz[0],yz[1],Math.Round(p[6]*2000,5)});
            }else{
                double len=Math.Sqrt(p[3]*p[3]+p[4]*p[4]+p[5]*p[5]);
                double ax=p[3]/len,ay=p[4]/len,az=p[5]/len;
                double sign=(Math.Abs(ax)>1e-6?ax:(Math.Abs(ay)>1e-6?ay:az))<0?-1:1;
                axes.Add(new[]{-1.0,Math.Round(sign*ax*100+sign*ay,5),Math.Round(sign*az,5),Math.Round(p[6]*2000,5)});
            }
        }
        var m=(IMassProperty2)doc.Extension.CreateMassProperty2();
        Check(m!=null&&m.Volume>0,"mass_property",Leaf(doc));
        var units=features.Dims.ToDictionary(k=>k.Key,k=>{
            int kind=k.Value.GetType();
            return kind==1?"deg":kind==2?"count":kind==0?"mm":"unknown";
        },CI);
        return new PartState{units=units,config=Active(doc),bodies=bodies.Length,box=bounds,volume=m.Volume*1e9,kg=m.Mass,
            sketches=features.Sketches.Count,sketch_data=features.Sketches,cylinders=Sorted(axes),
            dimensions=features.Dims.Count,dims=features.Dims.ToDictionary(k=>k.Key,k=>new[]{(double)k.Value.DrivenState,
                Math.Round(k.Value.SystemValue*Scale(units[k.Key]),7)},CI)};
    }
    static IDimension Lookup(IModelDoc2 d,string name){
        var dim=d.Parameter(name) as IDimension;
        Check(dim!=null&&CI.Equals(DimKey(dim),name),"unknown_dimension",Leaf(d)+" "+name);
        return dim;
    }
    static void AssertDimension(IModelDoc2 d,D change,bool restore=false){
        var x=Lookup(d,change.S("name"));
        Near(Value(x,change.S("unit","mm")),change.N(restore?"from":"to"),0.00001,change.S("name"));
    }
    static object Compare(PartState a,PartState b,D x){
        string name=x.S("name");
        a.Unrelated(b,new[]{name});
        var added=b.cylinders.ToList();
        var removed=new List<double[]>();
        foreach(var row in a.cylinders){
            int i=added.FindIndex(v=>v.SequenceEqual(row));
            if(i<0)removed.Add(row);else added.RemoveAt(i);
        }
        var delta=b.box.Zip(a.box,(m,n)=>m-n).ToArray();
        double dv=b.volume-a.volume;
        Check(delta.Any(v=>Math.Abs(v)>1e-5)||Math.Abs(dv)>0.0001||added.Count+removed.Count>0,"no_geometry_change",name+" 未测到外形、圆柱或体积变化");
        if(x.ContainsKey("expect")){
            var e=x.Obj("expect");
            if(e.ContainsKey("box_delta"))Near(delta,e.Vec("box_delta",6),0.00002,name+" 外形变化");
            if(e.ContainsKey("volume_delta"))Near(dv,e.N("volume_delta"),0.0001,name+" 体积变化");
            if(e.ContainsKey("removed"))MatchRows(removed,e.Arr("removed").Select(Numbers),name+" 修改前圆柱面");
            if(e.ContainsKey("added"))MatchRows(added,e.Arr("added").Select(Numbers),name+" 修改后圆柱面");
        }
        return new{name,removed,added,volume_delta=dv,box_delta=delta,unrelated_dimensions=a.dimensions-1};
    }
    void RequireWrite(IModelDoc2 d,string path){
        CheckDocs();
        Check(Same(d.GetPathName(),path)&&!d.IsOpenedReadOnly(),"read_only",path);
        var active=Sw.ActiveDoc as IModelDoc2;
        Check(active!=null&&Same(active.GetPathName(),path),"inactive_document",path);
    }
    void SaveModel(IModelDoc2 d,D s){
        C.CancelPoint();
        string path=C.FileOf(s.S("file"));
        RequireWrite(d,path);
        int err=0,warn=0;
        C.Report("save.start",s.S("file"));
        bool saved=d.Save3(1,ref err,ref warn);
        C.Report("save.return",new{file=Leaf(d),saved,err,warn});
        Check(saved&&err==0&&warn==0&&Same(d.GetPathName(),path),"save_failed",path+" Save3="+saved+" err="+err+" warn="+warn);
    }
    object Part(D s,IModelDoc2 prepared=null,PartState reference=null){
        var edits=s.Items("set",true);
        bool setMat=prepared==null&&s.ContainsKey("material")&&!String.IsNullOrWhiteSpace(s.S("material",""));
        bool commit=edits.Length>0||setMat;
        string file=s.S("file");
        IModelDoc2 doc=prepared??Open(s,commit);
        string source_sha256=prepared==null?FileHash(C.FileOf(file)):null;
        Check(doc.GetConfigurationCount()==1||s.S("config","")!="","explicit_config","多配置零件请明确 config");
        C.Report("part.baseline",file);
        var initial=Snapshot(doc);
        if(s.ContainsKey("expect"))initial.Expect(s.Obj("expect"));
        if(reference!=null)reference.SameAs(initial);
        var runs=new List<object>();
        foreach(var x in s.Items("trials",true)){
            C.CancelPoint();Guard();
            var n=x.S("name");
            C.Report("part.trial",new{file,dimension=n,from=x.N("from"),to=x.N("to")});
            Check(initial.dims.ContainsKey(n),"unknown_dimension",n);
            var original=Lookup(doc,n);
            Near(Value(original,x.S("unit","mm")),x.N("from"),0.00001,n);
            PartState changed;
            try{
                SetDim(original,x);
                changed=Snapshot(doc);
                AssertDimension(doc,x);
            }finally{
                Guard();
                var now=Lookup(doc,n);
                if(Math.Abs(Value(now,x.S("unit","mm"))-x.N("from"))>1e-7){
                    SetDim(now,x,true);
                }
                var restored=Snapshot(doc);
                initial.SameAs(restored);AssertDimension(doc,x,true);
                C.Report("part.restored",new{file,dimension=n});
            }
            var delta=Compare(initial,changed,x);
            runs.Add(new{trial=x,delta,changed,restored=true});
        }
        PartState final=initial;
        if(commit){
            C.CancelPoint();RequireWrite(doc,C.FileOf(file));
            foreach(var x in edits)SetDim(Lookup(doc,x.S("name")),x);
            if(setMat){
                ((IPartDoc)doc).SetMaterialPropertyName2(s.S("config",""),s.S("database"),s.S("material"));
                RequireMaterial(doc,s);
            }
            final=Snapshot(doc);
            initial.Unrelated(final,edits.Select(x=>x.S("name")));
            foreach(var x in edits)AssertDimension(doc,x);
            if(s.ContainsKey("after"))final.Expect(s.Obj("after"));
            SaveModel(doc,s);
            doc=null;Close();C.Report("part.reopen",file);
            doc=Open(s,false);
            if(setMat)RequireMaterial(doc,s);
            final.SameAs(Snapshot(doc));
            foreach(var x in edits)AssertDimension(doc,x);
        }
        if(prepared!=null){
            RequireMaterial(doc,s);
            SaveModel(doc,s);commit=true;
        }
        string path=s.S("op")+"-"+(C.Index+1);
        C.SaveArtifact(path,new{file,source_sha256,initial,runs,edits,final,commit,reference=s.V("reference"),reference_sha256=s.V("reference_sha256")});
        return new{file,final.sketches,final.bodies,final.volume,final.dimensions,trials=runs.Count,saved=commit,reopen=commit?"independent_session":"not_requested",report=path+".json"};
    }
}
}
