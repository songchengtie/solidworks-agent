using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Plan {
    static void LocalPairsPlan(D s,HashSet<string> known){
        s.Only("op file config pairs");RequireDoc(s,known);
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldasm")&&!String.IsNullOrWhiteSpace(s.S("config")),
            "bad_scope","Assembly and configuration required");
        var pairs=s.Items("pairs");
        Check(pairs.Length>0&&pairs.Length<=48,"pair_limit","1..48");
        foreach(var pair in pairs){
            pair.Only("a b");
            string a=pair.S("a"),b=pair.S("b");
            Check(!String.IsNullOrWhiteSpace(a)&&!String.IsNullOrWhiteSpace(b)&&!CI.Equals(a,b),
                "invalid_pair","Two distinct instance paths required");
        }
    }
}
public sealed partial class Batch {
    static IBody2[] WorldSolids(IComponent2 c){
        var bodies=Values(c.GetBodies3(0,out object info)).Cast<IBody2>().ToArray();
        if(bodies.Length==0)throw new InvalidOperationException("No solid bodies");
        return bodies.Select(body=>{
            var tmp=body.Copy() as IBody2;
            if(tmp==null||!tmp.IsTemporaryBody()||!tmp.ApplyTransform(c.Transform2))
                throw new InvalidOperationException("Unverified placement");
            return tmp;
        }).ToArray();
    }
    static double[] Intersections(object obj){
        return Values(obj).Cast<IBody2>().Select(body=>{
            if(body==null)throw new InvalidOperationException("Missing intersection");
            var p=Numbers(body.GetMassProperties(1));
            if(p.Length<4||!FiniteExtent(p[3])||!(p[3]>0))throw new InvalidOperationException("Invalid volume");
            return p[3]*1e9;
        }).ToArray();
    }
    static D[] ReadPositions(IAssemblyDoc a){
        var rows=new List<D>();
        foreach(IComponent2 c in Values(a.GetComponents(false))){
            int status=c.GetSuppression2();
            var r=new D{{"name",c.Name2},{"suppression",status},{"file",Path.GetFileName(c.GetPathName())},
                {"config",c.ReferencedConfiguration}};
            if(status==2||status==3)r["pose"]=Pose(c);
            rows.Add(r);
        }
        return rows.OrderBy(r=>r.S("name"),CI).ToArray();
    }
    object LocalPairs(D s){
        string file=s.S("file");
        StoredReferences(file);
        var doc=Open(s,false);
        Check(doc.IsOpenedReadOnly(),"not_readonly",file);
        bool rebuilt=doc.ForceRebuild3(false);
        CheckDocs();
        C.Report("pairs.parts",file);
        var assy=(IAssemblyDoc)doc;
        var before=ReadPositions(assy);
        var components=Values(assy.GetComponents(false)).Cast<IComponent2>().ToDictionary(c=>c.Name2,CI);
        IComponent2 SelectPart(string key){
            Check(components.TryGetValue(key,out var c)&&c.Name2==key,"missing_instance",key);
            var state=c.GetSuppression2();
            Check((state==2||state==3)&&c.GetModelDoc2() is IPartDoc,"not_resolved_part",key);
            return c;
        }
        var rows=new List<D>();
        foreach(var pair in s.Items("pairs")){
            C.CancelPoint();
            var a=SelectPart(pair.S("a"));var b=SelectPart(pair.S("b"));
            var r=new D{{"a",a.Name2},{"b",b.Name2}};
            C.Report("pairs.distance",pair);
            try{
                double d=doc.ClosestDistance(a,b,out object p,out object q);
                if(FiniteExtent(d)){
                    r["distance_mm"]=d*1000;
                    var first=Numbers(p);var second=Numbers(q);
                    if(first.Length==3&&second.Length==3&&first.All(FiniteExtent)&&second.All(FiniteExtent)){
                        r["point_a_mm"]=Times(first,1000);
                        r["point_b_mm"]=Times(second,1000);
                    }
                }
            }catch(Exception ex)when(OptionalRead(ex)){r["distance_error"]=Err(ex);}
            C.Report("pairs.intersection",pair);
            try{
                var aa=WorldSolids(a);var bb=WorldSolids(b);
                r["body_counts"]=new[]{aa.Length,bb.Length};
                if((long)aa.Length*bb.Length>256)throw new InvalidOperationException("More than 256 body pairs");
                var modeler=(IModeler)Sw.GetModeler();
                var checks=new List<D>();
                foreach(IBody2 first in aa)foreach(IBody2 second in bb){
                    var report=new D();
                    bool hit=modeler.CheckInterferenceBetweenTwoBodies(first,second,false,out object fa,out object fb,out object bodies);
                    report["hit"]=hit;
                    report["intersection_mm3"]=Intersections(bodies);
                    // The intersection operation consumes operands. Use new temporary solids each time.
                    var left=(IBody2)first.Copy();var right=(IBody2)second.Copy();
                    if(!left.IsTemporaryBody()||!right.IsTemporaryBody())
                        throw new InvalidOperationException("Boolean operation requires copies");
                    var cut=left.Operations2(15901,right,out int code);
                    report["boolean_status"]=code;
                    report["boolean_mm3"]=Intersections(cut);
                    checks.Add(report);
                }
                r["checks"]=checks;
            }catch(Exception ex)when(OptionalRead(ex)){r["pair_error"]=Err(ex);}
            rows.Add(r);
        }
        CheckDocs();
        C.Report("pairs.verify",rows.Count);
        Check(Json(before)==Json(ReadPositions(assy)),"pose_changed","Components changed");
        string tag="pairs-"+(C.Index+1);
        C.SaveArtifact(tag,new{file,config=Active(doc),rebuilt,components=before,rows,coincidence=false,saved=false});
        return new{file,config=Active(doc),rebuilt,pairs=rows.Count,saved=false,report=tag+".json",cad_release="not_assessed"};
    }
}
}
