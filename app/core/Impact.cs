using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    const double AxisTolerance=.002;
    // A full cylinder with two circular rims has a measurable axial extent. Reject arcs,
    // fillets and openings with interruptions. Infinite coaxial lines are insufficient.
    static double[][] Rims(Surface s){
        var rims=new List<double[]>();
        foreach(IEdge edge in Values(s.Face.GetEdges())){
            var curve=edge.GetCurve() as ICurve;
            if(curve==null||!curve.IsCircle())continue;
            var p=Numbers(curve.CircleParams);
            if(p.Length<7||Math.Abs(p[6]*1000-s.Radius)>.0001||Math.Abs(Dot(p.Skip(3).Take(3).ToArray(),s.Axis))<.9999999)continue;
            var center=Times(p.Take(3).ToArray(),1000);
            if(!rims.Any(x=>Length(Sub(x,center))<1e-6))rims.Add(center);
        }
        if(rims.Count!=2)return null;
        double length=Length(Sub(rims[0],rims[1]));
        if(length<.00001||Math.Abs(s.Face.GetArea()*1e6-2*Math.PI*s.Radius*length)>.0001)return null;
        return rims.OrderBy(p=>Dot(p,s.Axis)).ToArray();
    }
    static Dictionary<string,HashSet<string>> ImpactedAssemblies(IModelDoc2 root,D[] targets,TraceContext context){
        var files=new Dictionary<string,HashSet<string>>(CI);
        if(targets.Length==0)return files;
        string assembly=Leaf(root);
        void Focus(string file,string local){
            if(!files.TryGetValue(file,out var names))files[file]=names=new HashSet<string>(CI);
            names.Add(local);
        }
        var map=context.instances.ToDictionary(x=>x.S("name"),CI);
        foreach(var c in context.instances.Where(x=>targets.Any(t=>CI.Equals(t.S("file"),x.V("file") as string)
                &&(t.S("config","")==""||t.S("config")==x.S("config"))))){
            string path=c.S("name");
            Focus(assembly,path);
            string parent=c.V("parent") as string;
            int n=0;
            while(!String.IsNullOrEmpty(parent)){
                Check(++n<128&&map.ContainsKey(parent),"unknown_parent",parent);
                Check(path.StartsWith(parent+"/",StringComparison.OrdinalIgnoreCase),"unknown_parent",parent);
                Focus(map[parent].S("file"),path.Substring(parent.Length+1));
                parent=map[parent].V("parent") as string;
            }
        }
        return files;
    }
    static IEnumerable<D> Ends(D m)=>((List<D>)m["entities"]);
    static bool Involves(D m,string name)=>Ends(m).Any(x=>CI.Equals(x.V("component") as string,name));
    static bool ActiveMate(D m)=>m.I("error")==0&&!m.B("warning")&&m.V("suppressed") is bool b&&!b;
    static string Other(D m,string name){
        var ends=Ends(m).ToArray();
        if(ends.Length!=2||!Involves(m,name))return null;
        return ends.FirstOrDefault(x=>!CI.Equals(x.V("component") as string,name))?.V("component") as string;
    }
    static double LineGap(double[] a,double[] b,double[] axis){
        var delta=Sub(a,b);
        return Length(Sub(delta,Times(axis,Dot(delta,axis))));
    }
    static bool OnAxis(D e,double[] center,double[] axis){
        return (e.V("surface") as string)=="cylinder"&&Math.Abs(Dot(Numbers(e["axis"]),axis))>.9999999&&
            LineGap(Numbers(e["point_mm"]),center,axis)<=AxisTolerance;
    }
    static D Seat(D m){
        if(m.I("type")!=0||!ActiveMate(m))return null;
        var ends=Ends(m).ToArray();
        if(ends.Length!=2||ends.Any(x=>(x.V("surface") as string)!="plane"))return null;
        var a=Numbers(ends[0]["axis"]);var b=Numbers(ends[1]["axis"]);
        if(Dot(a,b)>-.9999999)return null;
        double gap=Math.Abs(Dot(Sub(Numbers(ends[0]["point_mm"]),Numbers(ends[1]["point_mm"])),a));
        return new D{{"mate",m.S("name")},{"gap_mm",gap},{"opposed",true},{"within_tolerance",gap<=AxisTolerance}};
    }
    // Only express a possible load path as geometry. A shaft can be concentric to a plate
    // without having a single mate to the pad, and changing the pad need not move that shaft.
    static List<D> ShaftLinks(string target,string[] neighbors,List<D> mates,double[][] rims,
                              double[] axis,double diameter,HashSet<D> selected){
        var hits=new List<D>();
        foreach(string carrier in neighbors){
            foreach(var m in mates.Where(x=>x.I("type")==1&&ActiveMate(x)&&Involves(x,carrier))){
                string other=Other(m,carrier);
                if(other==null||CI.Equals(other,target))continue;
                var ends=Ends(m).ToArray();
                if(!ends.All(x=>OnAxis(x,rims[0],axis)))continue;
                var hole=ends.Single(x=>CI.Equals(x.S("component"),carrier));
                var shaft=ends.Single(x=>CI.Equals(x.S("component"),other));
                if(!hole.B("inner")||shaft.B("inner"))continue;
                double? overlap=null;
                if(shaft.V("rims_mm") is double[][] extent){
                    var h=rims.Select(v=>Dot(v,axis)).OrderBy(v=>v).ToArray();
                    var t=extent.Select(v=>Dot(v,axis)).OrderBy(v=>v).ToArray();
                    overlap=Math.Min(h[1],t[1])-Math.Max(h[0],t[0]);
                    if(overlap<=AxisTolerance)continue;
                }
                var seatRows=mates.Where(x=>Involves(x,carrier)&&Involves(x,other)&&x.I("type")==0).ToArray();
                var seats=seatRows.Select(Seat).Where(x=>x!=null).ToArray();
                selected.Add(m);foreach(var row in seatRows)selected.Add(row);
                hits.Add(new D{{"component",other},{"file",shaft.V("file")},{"config",shaft.V("config")},
                    {"via",carrier},{"mate",m.S("name")},{"diameter_mm",shaft.N("diameter_mm")},
                    {"carrier_bore_mm",hole.N("diameter_mm")},{"radial_clearance_mm",(diameter-shaft.N("diameter_mm"))/2},
                    {"axis_offset_mm",LineGap(Numbers(shaft["point_mm"]),rims[0],axis)},
                    {"axial_overlap_mm",overlap},{"seats",seats},{"direct_to_target",CI.Equals(target,carrier)},
                    {"evidence",overlap.HasValue?"mate_and_cylinder_overlap":"axis_only"},
                    {"automatic_follow","unknown"},{"mechanical_evidence","unverified"}});
            }
        }
        return hits;
    }
    void ReadImpact(IModelDoc2 root,IModelDoc2[] docs,D[] targets,List<TraceFile> files,TraceContext ctx,bool full){
        var map=ctx.instances.ToDictionary(x=>x.S("name"),CI);
        var groups=ctx.mates.ToLookup(x=>x.S("file"),CI);
        var selected=new HashSet<D>();
        var assemblies=docs.Where(IsAssembly).ToDictionary(Leaf,CI);
        var rootComponents=Values(((IAssemblyDoc)root).GetComponents(false)).Cast<IComponent2>().ToDictionary(c=>c.Name2,CI);
        foreach(var t in targets){
            string file=t.S("file"),cfg=t.S("config","");
            var uses=ctx.instances.Where(x=>CI.Equals(x.V("file") as string,file)&&(cfg==""||x.S("config")==cfg)).ToArray();
            Check(uses.Length>0,"no_usage",file);
            foreach(var row in uses){
                C.CancelPoint();
                var path=row.S("name");string parent=row.V("parent") as string;
                string host=String.IsNullOrEmpty(parent)?Leaf(root):map[parent].S("file");
                string local=String.IsNullOrEmpty(parent)?path:path.Substring(parent.Length+1);
                var record=files.Single(x=>CI.Equals(x.file,file)&&x.config==row.S("config"));
                var ancestors=new List<string>{host};
                var above=new List<D>();
                string owner=parent;
                while(!String.IsNullOrEmpty(owner)){
                    string next=map[owner].V("parent") as string;
                    string upper=String.IsNullOrEmpty(next)?Leaf(root):map[next].S("file");
                    string relative=String.IsNullOrEmpty(next)?path:path.Substring(next.Length+1);
                    ancestors.Add(upper);
                    foreach(var mate in groups[upper].Where(m=>Involves(m,relative))){
                        above.Add(new D{{"file",upper},{"mate",mate.S("name")}});
                        selected.Add(mate);
                    }
                    owner=next;
                }
                var mates=groups[host].ToList();
                var direct=mates.Where(x=>Involves(x,local)).ToArray();
                foreach(var m in direct)selected.Add(m);
                var neighbors=direct.Where(ActiveMate).Select(x=>Other(x,local)).Where(x=>x!=null)
                    .Concat(new[]{local}).Distinct(CI).ToArray();
                var usage=new D{{"name",path},{"file",file},{"config",row["config"]},{"assembly",host},
                    {"chain",ancestors},{"kind","usage"},{"direct_mates",direct.Select(x=>x.S("name")).ToArray()},
                    {"ancestor_mates",above},{"relation",direct.Length>0?"mate_reference":"unknown"},
                    {"mechanical_evidence","unverified"}};
                ctx.impact.Add(usage);
                if(!row.ContainsKey("pose")||!assemblies.TryGetValue(host,out var ownerDoc)||
                    (!String.IsNullOrEmpty(parent)&&Active(ownerDoc)!=map[parent].S("config"))){
                    ctx.Issue(path,"unknown_assembly","父装配未按所需配置解析");continue;
                }
                var c=(IComponent2)((IAssemblyDoc)ownerDoc).GetComponentByName(local);
                if(c==null||!CI.Equals(Path.GetFileName(c.GetPathName()),file)||c.ReferencedConfiguration!=record.config){
                    ctx.Issue(path,"instance_identity","父装配实例或配置不一致");continue;
                }
                var pose=Pose(c);
                var rootPose=Pose(rootComponents[path]);
                var wanted=new HashSet<string>(record.features.Select(x=>x.S("name")),CI);
                int found=0;
                foreach(IBody2 b in Values(c.GetBodies2(0)))foreach(IFace2 face in Values(b.GetFaces())){
                    var surf=Surface.Read(face);
                    if(surf==null||!surf.Cylinder||!surf.Inner)continue;
                    var f=face.GetFeature() as IFeature;
                    if(f==null||(record.requested.Length>0&&!wanted.Contains(f.Name)))continue;
                    var span=Rims(surf);if(span==null)continue;
                    var endpoints=span.Select(x=>GlobalPoint(x,pose)).ToArray();
                    var axis=GlobalPoint(surf.Axis,pose,true);
                    var aligned=direct.Where(m=>m.I("type")==1&&ActiveMate(m)&&Ends(m).Any(e=>
                        CI.Equals(e.V("component") as string,local)&&OnAxis(e,endpoints[0],axis)&&
                        Math.Abs(e.N("diameter_mm")-2*surf.Radius)<.0001&&CI.Equals((e.V("feature") as D)?.V("name") as string,f.Name)))
                        .Select(m=>m.S("name")).ToArray();
                    var shafts=ShaftLinks(local,neighbors,mates,endpoints,axis,2*surf.Radius,selected);
                    var center=Times(span[0].Zip(span[1],(a,bv)=>a+bv).ToArray(),.5);
                    var cut=record.features.SingleOrDefault(q=>q.I("id")==f.GetID()&&CI.Equals(q.S("name"),f.Name));
                    var sketches=Values(cut?.V("parents")).Cast<D>().Where(x=>IsSketch(x.S("kind")))
                        .Select(x=>x.S("name")).ToArray();
                    ctx.impact.Add(new D{{"name",path},{"file",file},{"config",record.config},{"assembly",host},
                        {"kind","bore"},{"feature",f.Name},{"parent_sketches",sketches},{"local_center_mm",center},{"local_axis",surf.Axis},
                        {"center_mm",GlobalPoint(center,pose)},{"axis",axis},{"diameter_mm",surf.Radius*2},
                        {"root_center_mm",GlobalPoint(center,rootPose)},{"root_axis",GlobalPoint(surf.Axis,rootPose,true)},
                        {"length_mm",Length(Sub(span[1],span[0]))},{"concentric_mates",aligned},
                        {"shafts",shafts},{"relation",shafts.Count==1&&shafts[0].V("axial_overlap_mm")!=null?"geometry_candidate":
                            shafts.Count>1?"ambiguous":"unknown"},{"mechanical_evidence","unverified"}});
                    found++;
                }
                usage["measured_bores"]=found;
                if(found==0)ctx.Issue(path,"no_full_cylinder","指定范围未测到完整内圆柱，孔与紧固件关联未知");
            }
        }
        if(!full)ctx.mates.RemoveAll(x=>!selected.Contains(x));
    }
}
}
