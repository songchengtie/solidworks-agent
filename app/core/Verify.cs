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
    public static bool Writes(D s){
        switch(s.S("op")){
            case "part":return s.Items("set",true).Length>0||!String.IsNullOrWhiteSpace(s.S("material",""));
            case "props":return s.Items("set",true).Length>0||s.Arr("delete",true).Length>0;
            case "pattern":return s.S("action")=="replay";
            case "reassemble":case "assembly":case "assembly_create":case "build_part":return true;
            default:return false;
        }
    }
}
public sealed partial class Batch {
    object ColdRead(D s){
        string op=s.S("op"),file=s.S("file");
        string reportName=op=="assembly_create"?"assembly-create":op;
        string report=Path.Combine(Path.GetDirectoryName(C.Dir),reportName+"-"+(C.Index+1)+".json");
        var saved=Read(report);
        Check(CI.Equals(saved.S("file"),file),"verification_file",file);
        string path=C.FileOf(file);string hash=FileHash(path);
        C.Report("verify.open",new{file,sha256=hash});
        var doc=OpenReadCached(s,out _);
        Check(doc.IsOpenedReadOnly(),"not_readonly","复开须只读 "+file);
        if(op=="pattern")return ColdPattern(doc,s,saved,hash);
        if(op=="props")return ColdProps(doc,s,saved,hash);
        if(op=="part"||op=="build_part"){
            if(op=="build_part"||!String.IsNullOrWhiteSpace(s.S("material","")))RequireMaterial(doc,s);
            PartState data=Serializer().ConvertToType<PartState>(saved["final"]);
            var actual=Snapshot(doc);
            cachedReadRebuilt=true;
            data.SameAs(actual);
            foreach(var x in s.Items("set",true))AssertDimension(doc,x);
            C.Save("checked-"+(C.Index+1),new{file,actual,hash});
            return new{file,hash,actual.volume,actual.sketches,actual.bodies,actual.dimensions};
        }
        if(op=="reassemble"){
            var expected=saved.Obj("expected").ToDictionary(k=>k.Key,k=>Serializer().ConvertToType<ComponentState>(k.Value),CI);
            var mapping=saved.Obj("mapping").ToDictionary(k=>k.Key,k=>(string)k.Value,CI);
            var names=Strings(saved.Arr("names"));
            var recipes=saved.Items("recipes").Select(row=>Serializer().ConvertToType<Recipe>(row)).ToArray();
            Check(recipes.Length==s.Arr("mates").Length,"verification_mismatch",file);
            var stats=CheckReassembly(doc,s,expected,mapping,names,recipes);
            cachedReadRebuilt=true;
            C.Save("checked-"+(C.Index+1),new{file,hash,stats});return stats;
        }
        if(op=="assembly"||op=="assembly_create"){
            var expected=saved.Obj("expected").ToDictionary(k=>k.Key,k=>Serializer().ConvertToType<ComponentState>(k.Value),CI);
            var keys=saved.Obj("keys").ToDictionary(k=>k.Key,k=>(string)k.Value,CI);
            var names=Strings(saved.Arr("names"));
            var links=saved.Items("links").Select(obj=>new Link{Name=obj.S("Name"),Left=obj.S("Left"),Right=obj.S("Right"),
                LeftId=obj.S("LeftId"),RightId=obj.S("RightId"),
                ExtraComponents=obj.ContainsKey("ExtraComponents")&&obj.V("ExtraComponents")!=null?Strings(obj.Arr("ExtraComponents")):null,
                ExtraIds=obj.ContainsKey("ExtraIds")&&obj.V("ExtraIds")!=null?Strings(obj.Arr("ExtraIds")):null,
                Alignment=obj.I("Alignment"),FeatureId=obj.I("FeatureId"),Spec=obj.Obj("Spec")}).ToArray();
            Check(links.Length==s.Items("mates",true).Length&&saved.S("config")==Active(doc),"verification_mismatch",file);
            var reuse=VerifyAssembly(doc,s,expected,keys,names,links);
            cachedReadRebuilt=true;
            Check(reuse.Length==saved.Arr("reuse",true).Length,"verification_mismatch",file+" 标准件数量变化");
            var stats=new{file,hash,config=Active(doc),components=expected.Count,mates=names.Length,new_links=links.Length,reused=reuse.Length};
            C.Save("checked-"+(C.Index+1),stats);
            return stats;
        }
        throw new JobError("unknown_write",op);
    }
}
}
