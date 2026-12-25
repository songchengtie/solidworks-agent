using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Plan {
    static void ShapePlan(D s,HashSet<string> known){
        s.Only("op file config rebuild"); RequireDoc(s,known);
        string rb=s.S("rebuild","full");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldasm")&&!String.IsNullOrWhiteSpace(s.S("config")),
            "bad_scope","Assembly and configuration required");
    }
}

public sealed partial class Batch {
    // Read each occurrence, including assembly cuts. Deduplicate only after reading its actual faces.
    static string ZipShape(byte[] raw){
        using(var result=new MemoryStream()){
            using(var gz=new GZipStream(result,CompressionLevel.Fastest,true))gz.Write(raw,0,raw.Length);
            return Convert.ToBase64String(result.ToArray());
        }
    }

    static void AddTriangles(IFace2 face,MemoryStream output){
        var t=face.GetTessTriangles(true) as float[];
        if(t==null||t.Length==0||t.Length%9!=0)throw new InvalidOperationException("Missing tessellation");
        if(output.Length+t.Length*4L>128L*1024*1024)throw new JobError("mesh_size","Part mesh > 128 MiB");
        foreach(float z in t)if(float.IsNaN(z)||float.IsInfinity(z))throw new InvalidOperationException("Nonfinite mesh");
        var buf=new byte[4*t.Length];
        Buffer.BlockCopy(t,0,buf,0,buf.Length);
        output.Write(buf,0,buf.Length);
    }

    D ShapePart(IComponent2 c,Dictionary<string,string> blobs,ref long total){
        var bodies=Values(c.GetBodies3(0,out object info)).Cast<IBody2>().ToArray();
        var result=new D{{"name",c.Name2},{"bodies",bodies.Length}};
        var cylinders=new List<object>();
        int all=0,notMeshed=0,notRead=0,otherCylinders=0;
        using(var mesh=new MemoryStream()){
            for(int k=0;k<bodies.Length;k++){
                var faces=Values(bodies[k].GetFaces());
                if(faces.Length==0)throw new InvalidOperationException("No faces");
                foreach(IFace2 f in faces){
                    if(++all%1024==0)C.CancelPoint();
                    try{ AddTriangles(f,mesh); }
                    catch(Exception e)when(OptionalRead(e)){
                        if(notMeshed++==0)result["mesh_error"]=Err(e);
                    }
                    try{
                        var face=Surface.Read(f);
                        if(face==null||!face.Cylinder)continue;
                        var rims=Rims(face);
                        if(rims==null){otherCylinders++;continue;}
                        var center=rims[0];
                        var vec=Sub(rims[1],rims[0]);
                        if(!(face.Radius>0)||!FiniteExtent(face.Radius)||!center.All(FiniteExtent)||
                           !rims[1].All(FiniteExtent)||!face.Axis.All(FiniteExtent)||!(Length(vec)>1e-5)||
                           LineGap(center,face.Point,face.Axis)>1e-4||LineGap(rims[1],face.Point,face.Axis)>1e-4)
                            throw new InvalidOperationException("Cylinder axis/rim mismatch");
                        cylinders.Add(new{body=k,face=all,inner=face.Inner,d=2*face.Radius,start=rims[0],end=rims[1]});
                    }catch(Exception e)when(OptionalRead(e)){
                        if(notRead++==0)result["surface_error"]=Err(e);
                    }
                }
            }
            result["faces"]=all;result["missing_mesh_faces"]=notMeshed;result["unread_faces"]=notRead;
            result["other_cylinders"]=otherCylinders;result["cylinders"]=cylinders;
            if(mesh.Length>0){
                var data=mesh.ToArray();string key=Sha(data);
                result["triangles"]=data.Length/36;result["mesh"]=key;
                if(!blobs.ContainsKey(key)){
                    string value=ZipShape(data);total+=value.Length;
                    Check(total<128L*1024*1024,"mesh_budget","Compressed geometry >128 MiB base64");
                    blobs[key]=value;
                }
            }
        }
        return result;
    }

    object Shape(D s){
        string file=s.S("file");
        StoredReferences(file);
        var doc=OpenReadCached(s,out bool wasRebuilt);
        Check(doc.IsOpenedReadOnly(),"not_readonly",file);
        bool rebuilt=EnsureRebuild(doc,s.S("rebuild","full"),wasRebuilt);
        if(rebuilt&&s.S("rebuild","full")=="full")cachedReadRebuilt=true;
        CheckDocs();
        Check(rebuilt,"rebuild","Cannot attach shapes to a failed rebuild");
        var assembly=(IAssemblyDoc)doc;
        var before=ReadPositions(assembly);
        var blobs=new Dictionary<string,string>();
        var parts=new List<D>();
        long bytes=0;
        C.Report("shape.read",file);
        foreach(IComponent2 c in Values(assembly.GetComponents(false)).Cast<IComponent2>().OrderBy(t=>t.Name2,CI)){
            int state=c.GetSuppression2();
            if((state!=2&&state!=3)||!(c.GetModelDoc2() is IPartDoc))continue;
            if(parts.Count%32==0){
                C.CancelPoint();
                C.Report("shape.parts",new{count=parts.Count,meshes=blobs.Count,bytes});
            }
            try{parts.Add(ShapePart(c,blobs,ref bytes));}
            catch(Exception e)when(OptionalRead(e)){parts.Add(new D{{"name",c.Name2},{"error",Err(e)}});}
        }
        CheckDocs();
        C.Report("shape.verify",parts.Count);
        Check(Json(before)==Json(ReadPositions(assembly)),"pose_changed","Geometry read changed placement");
        Check(parts.Count>0,"no_parts","No resolved parts");
        string tag="shape-"+(C.Index+1);
        C.SaveArtifact(tag,new{file,config=Active(doc),rebuilt,saved=false,components=before,parts,blobs,
            format="f32le-triangles-m-local-gzip",cylinder_units="mm-local"});
        return new{file,config=Active(doc),rebuilt,saved=false,parts=parts.Count,unique_meshes=blobs.Count,
                   bytes,report=tag+".json",cad_release="not_assessed"};
    }
}
}
