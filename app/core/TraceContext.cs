using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    sealed class TraceContext {
        public readonly List<D> instances=new List<D>(),mates=new List<D>(),impact=new List<D>(),
             issues=new List<D>(),patterns=new List<D>();
        public int scanned_mates=0,measured_mates=0;
        public void Issue(string scope,string reason,string detail){
            issues.Add(new D{{"scope",scope},{"reason",reason},{"detail",detail}});
        }
    }
    static double[] GlobalPoint(double[] local,double[] pose,bool vector=false){
        var q=new double[3];
        for(int i=0;i<3;i++){
            q[i]=vector?0:pose[9+i];
            for(int j=0;j<3;j++)q[i]+=pose[3*j+i]*local[j];
        }
        return q;
    }
    static D MateEnd(IMateEntity2 e){
        var c=e.ReferenceComponent as IComponent2;
        var row=new D{{"component",c?.Name2},{"file",c==null?null:Path.GetFileName(c.GetPathName())},
            {"config",c?.ReferencedConfiguration},{"ref_type",e.ReferenceType2}};
        row["selection_type"]=EnumLabel(typeof(swSelectType_e),row.I("ref_type"),"swSel");
        object entity=e.Reference;if(c!=null&&!String.IsNullOrEmpty(c.ReferencedConfiguration)&&(c.GetSuppression2()==2||c.GetSuppression2()==3)){try{row["definition_pose"]=Pose(c);}catch(Exception error)when(OptionalRead(error)||error is JobError){row["pose_error"]=Err(error);}}
        if(entity is IFace2 f){
            row["entity"]="face";
            var face=Surface.Read(f);
            if(face!=null&&c!=null){
                var pose=Pose(c);
                row["surface"]=face.Cylinder?"cylinder":"plane";
                row["point_mm"]=GlobalPoint(face.Point,pose);row["axis"]=GlobalPoint(face.Axis,pose,true);
                if(face.Cylinder){
                    row["diameter_mm"]=face.Radius*2;row["inner"]=face.Inner;
                    var rims=Rims(face);
                    if(rims!=null)row["rims_mm"]=rims.Select(x=>GlobalPoint(x,pose)).ToArray();
                }
                row["feature"]=FeatureRef(f.GetFeature() as IFeature);
            }
        }else if(entity is ISketchSegment segment){
            row["entity"]="sketch_segment";
            row["segment_type"]=segment.GetType();
            row["segment_id"]=Numbers(segment.GetID());
            var sk=segment.GetSketch();
            row["feature"]=FeatureRef(sk as IFeature);
            if(segment is ISketchArc arc){
                row["curve"]="sketch_circle_or_arc";
                row["diameter_mm"]=arc.GetRadius()*2000;
            }
        }else if(entity is IRefAxis refAxis){
            row["entity"]="reference_axis";
            var points=Numbers(refAxis.GetRefAxisParams());
            if(c!=null&&points.Length==6){
                var pose=Pose(c);
                var a=GlobalPoint(Times(points.Take(3).ToArray(),1000),pose);
                var b=GlobalPoint(Times(points.Skip(3).ToArray(),1000),pose);
                var v=Sub(b,a);var length=Length(v);
                if(length>1e-8){row["point_mm"]=a;row["axis"]=Times(v,1/length);}
            }
        }else if(entity is IFeature refFeature){row["entity"]="feature";row["feature"]=FeatureRef(refFeature);}
        else if(entity is IEdge edge){
            row["entity"]="edge";
            var curve=edge.GetCurve() as ICurve;
            if(c!=null&&curve!=null&&curve.IsCircle()){
                var cp=Numbers(curve.CircleParams);
                if(cp.Length>=7){
                    var pose=Pose(c);
                    row["curve"]="circle";row["diameter_mm"]=cp[6]*2000;
                    row["point_mm"]=GlobalPoint(Times(cp.Take(3).ToArray(),1000),pose);
                    row["axis"]=GlobalPoint(cp.Skip(3).Take(3).ToArray(),pose,true);
                }
            }
        }else row["entity"]=entity is IVertex?"vertex":entity==null?"unknown":"other";
        return row;
    }
    static D MateRow(IFeature f,IMate2 mate,string file,string config){
        int code=f.GetErrorCode2(out bool warn),type=mate.Type;
        var row=new D{{"name",f.Name},{"file",file},{"config",config},{"feature_id",f.GetID()},{"type",type},
            {"kind",EnumLabel(typeof(swMateType_e),type,"swMate").ToLowerInvariant()},
            {"error",code},{"warning",warn},{"suppressed",Suppressed(f)},{"alignment",mate.Alignment}};
        if(code!=0)row["error_name"]=EnumLabel(typeof(swFeatureError_e),code,"swFeatureError");
        var entities=new List<D>();
        for(int j=0;j<mate.GetMateEntityCount();j++){
            var m=mate.MateEntity(j) as IMateEntity2;
            entities.Add(m==null?new D{{"entity","unknown"}}:MateEnd(m));
        }
        row["entities"]=entities;
        if(type==1&&entities.Count==2&&entities.All(x=>x.V("rims_mm") is double[][])&&entities[0].B("inner")!=entities[1].B("inner")){
            int i=entities[0].B("inner")?1:0;
            var bore=entities[1-i];var shaft=entities[i];
            var u=Numbers(bore["axis"]);
            if(Math.Abs(Dot(u,Numbers(shaft["axis"])))>.9999999){
                var h=((double[][])bore["rims_mm"]).Select(p=>Dot(p,u)).ToArray();
                var a=((double[][])shaft["rims_mm"]).Select(p=>Dot(p,u)).ToArray();
                double overlap=Math.Min(h.Max(),a.Max())-Math.Max(h.Min(),a.Min());
                var axial=new D{{"shaft",shaft["component"]},{"bore",bore["component"]},
                    {"axis_offset_mm",LineGap(Numbers(shaft["point_mm"]),Numbers(bore["point_mm"]),u)},
                    {"signed_cylinder_overlap_mm",overlap},{"engagement","unknown"}};
                if(overlap<=0){
                    var bolt=mate.MateEntity(i).ReferenceComponent;
                    var pose=Pose(bolt);
                    var bodies=Values(bolt.GetBodies2(0)).Cast<IBody2>().ToArray();
                    double Extreme(double sign){
                        var dir=Times(Local(u,pose,true),sign);
                        return bodies.Max(body=>{
                            if(!body.GetExtremePoint(dir[0],dir[1],dir[2],out double x,out double y,out double z))
                                throw new InvalidOperationException("轴向极值不可用");
                            return sign*Dot(GlobalPoint(Times(new[]{x,y,z},1000),pose),u);
                        });
                    }
                    if(bodies.Length>0){
                        double lo=-Extreme(-1),hi=Extreme(1);
                        double gap=Math.Max(0,Math.Max(lo-h.Max(),h.Min()-hi));
                        axial["shaft_solid_interval_mm"]=new[]{lo,hi};
                        axial["bore_interval_mm"]=new[]{h.Min(),h.Max()};
                        axial["solid_gap_mm"]=gap;
                        if(gap>AxisTolerance)axial["engagement"]="cannot_reach_selected_bore";
                    }
                }
                row["axial"]=axial;
            }
        }
        if(type==1&&f.GetDefinition() is IConcentricMateFeatureData concentric)row["lock_rotation"]=concentric.LockRotation;
        if(type==5&&f.GetDefinition() is IDistanceMateFeatureData distance){
            row["distance_mm"]=distance.Distance*1000;row["limit"]=distance.IsAdvancedMate;
        }
        if(type==10&&f.GetDefinition() is IGearMateFeatureData gear){
            row["numerator"]=gear.GearRatioNumerator;row["denominator"]=gear.GearRatioDenominator;row["reverse"]=gear.Reverse;
        }
        return row;
    }
    void ReadMateGroup(IModelDoc2 a,TraceContext context,HashSet<string> focus,
                       Dictionary<string,D> reusableByName=null,HashSet<string> dirtyComponents=null){
        string file=Leaf(a),cfg=Active(a);
        var seen=new HashSet<string>(CI);
        // In a targeted trace, first read endpoint names only. Geometry is needed
        // for the target and its direct neighbours (including both mates of a bolt).
        var candidates=new List<Tuple<IFeature,IMate2,string[]>>();
        var relevant=focus==null?null:new HashSet<string>(focus,CI);
        int reusedCount=0;
        void Measure(IFeature f,IMate2 m){
            try{
                if(reusableByName!=null&&dirtyComponents!=null&&reusableByName.TryGetValue(f.Name,out var cached)&&
                   cached.I("feature_id",-1)==f.GetID()&&cached.B("suppressed")==Suppressed(f)){
                    int code=f.GetErrorCode2(out bool warn);
                    if(code==cached.I("error",-1)&&warn==cached.B("warning")){
                        var ents=cached.Items("entities",true);
                        bool clean=ents.Length==m.GetMateEntityCount();
                        for(int j=0;clean&&j<ents.Length;j++){
                            string cname=ents[j].V("component") as string;
                            if(cname!=null&&dirtyComponents.Contains(cname))clean=false;
                        }
                        if(clean){
                            context.mates.Add(cached);
                            reusedCount++;
                            return;
                        }
                    }
                }
                if(++context.measured_mates%128==0)C.CancelPoint();
                context.mates.Add(MateRow(f,m,file,cfg));
            }catch(Exception e)when(OptionalRead(e)){context.Issue(file+"/"+f.Name,"mate_read",e.Message);}
        }
        int groupCount=0;
        void Group(IFeature group,int depth){
            int n=0;
            for(var f=group.GetFirstSubFeature() as IFeature;f!=null;f=f.GetNextSubFeature() as IFeature){
                Check(++n<100000&&depth<64,"mate_limit",file);
                if(!seen.Add(FKey(f)))continue;
                try{
                    if(f.GetSpecificFeature2() is IMate2 m){
                        if(++context.scanned_mates%128==0)C.CancelPoint();
                        if(focus==null){Measure(f,m);continue;}
                        int countEnds=m.GetMateEntityCount();
                        var names=new string[countEnds];
                        for(int j=0;j<countEnds;j++)names[j]=m.MateEntity(j)?.ReferenceComponent?.Name2;
                        if(names.Any(n=>n!=null&&focus.Contains(n)))relevant.UnionWith(names.Where(n=>n!=null));
                        candidates.Add(Tuple.Create(f,m,names));
                    }
                    else if(f.GetTypeName2().EndsWith("Folder",StringComparison.Ordinal))Group(f,depth+1);
                    else context.Issue(file+"/"+f.Name,"mate_unavailable",f.GetTypeName2());
                }catch(Exception e)when(OptionalRead(e)){
                    context.Issue(file+"/"+f.Name,"mate_read",e.Message);
                }
            }
        }
        int count=0;
        for(var f=a.FirstFeature() as IFeature;f!=null;f=f.GetNextFeature() as IFeature){
            Check(++count<100000,"tree_limit",file);
            if(f.GetTypeName2()=="MateGroup"){groupCount++;Group(f,0);}
        }
        foreach(var entry in candidates)if(entry.Item3.Length==0||entry.Item3.Any(n=>n==null||relevant.Contains(n)))
            Measure(entry.Item1,entry.Item2);
        if(groupCount==0)context.Issue(file,"mate_group","未找到配合组");
        if(reusedCount>0)C.Report("trace.mates.partial_reused",new{file,reused=reusedCount});
    }
    static bool SamePose(object a,object b){
        if(a==null&&b==null)return true;
        if(a==null||b==null)return false;
        var va=Numbers(a);var vb=Numbers(b);
        if(va.Length!=vb.Length)return false;
        for(int i=0;i<va.Length;i++)if(Math.Abs(va[i]-vb[i])>1e-6)return false;
        return true;
    }
    static bool CanReuseAssemblyMates(IModelDoc2 asmDoc,IModelDoc2 root,IncrementalBase incBase,
                                      Dictionary<string,string> fileHashes,List<D> instances){
        if(incBase==null)return false;
        string file=Leaf(asmDoc),cfg=Active(asmDoc),key=file+"|"+cfg;
        if(!incBase.MatesByAsm.ContainsKey(key))return false;
        if(!fileHashes.TryGetValue(file,out var curSha)||!incBase.FileSha.TryGetValue(file,out var oldSha)||!CI.Equals(curSha,oldSha))return false;
        bool isRoot=Same(asmDoc.GetPathName(),root.GetPathName());
        var changedFiles=new HashSet<string>(CI);
        foreach(var kv in fileHashes)if(!incBase.FileSha.TryGetValue(kv.Key,out var os)||!CI.Equals(os,kv.Value))changedFiles.Add(kv.Key);
        if(isRoot){
            if(changedFiles.Count>0)return false;
            if(instances.Count!=incBase.Instances.Count)return false;
            foreach(var row in instances){
                if(!incBase.Instances.TryGetValue(row.S("name"),out var old))return false;
                if(!CI.Equals(row.S("file"),old.S("file"))||row.S("config","")!=old.S("config","")||
                   row.I("suppression",-1)!=old.I("suppression",-1)||!SamePose(row.V("pose"),old.V("pose")))return false;
            }
            return true;
        }
        // For a subassembly, check every instance whose parent matches this subassembly file (and its direct children).
        var subInstNames=new HashSet<string>(instances.Where(r=>CI.Equals(r.S("file"),file)&&r.S("config","")==cfg).Select(r=>r.S("name")),CI);
        if(subInstNames.Count==0)return false;
        foreach(var row in instances){
            string parent=row.V("parent") as string;
            if(parent==null||!subInstNames.Contains(parent))continue;
            if(changedFiles.Contains(row.S("file")))return false;
            if(!incBase.Instances.TryGetValue(row.S("name"),out var old))return false;
            if(!CI.Equals(row.S("file"),old.S("file"))||row.S("config","")!=old.S("config","")||
               row.I("suppression",-1)!=old.I("suppression",-1)||!SamePose(row.V("pose"),old.V("pose")))return false;
        }
        foreach(var old in incBase.Instances.Values){
            string parent=old.V("parent") as string;
            if(parent!=null&&subInstNames.Contains(parent)&&!instances.Any(r=>CI.Equals(r.S("name"),old.S("name"))))return false;
        }
        return true;
    }
    void ReadContext(IModelDoc2 root,IModelDoc2[] docs,D step,List<TraceFile> files,TraceContext context,
                     IncrementalBase incBase=null,Dictionary<string,string> fileHashes=null){
        var names=new HashSet<string>(CI);
        foreach(IComponent2 c in Values(((IAssemblyDoc)root).GetComponents(false))){
            string name=c.Name2;
            Check(names.Add(name),"ambiguous_component",name);
            int status=c.GetSuppression2();
            string cfg=c.ReferencedConfiguration,path=c.GetPathName();
            var row=new D{{"name",name},{"file",Path.GetFileName(path)},{"config",cfg},
                {"suppression",status},{"parent",c.GetParent()?.Name2},{"virtual",c.IsVirtual}};
            context.instances.Add(row);
            if(context.instances.Count%128==0)C.CancelPoint();
            if(status!=2&&status!=3){
                context.Issue(name,"unresolved_component",status.ToString());continue;
            }
            var d=c.GetModelDoc2() as IModelDoc2;
            if(d==null){context.Issue(name,"missing_model",path);continue;}
            if(c.IsVirtual){
                string owner=TraceOwner(d,docs);
                Check(owner!=null,"unverified_virtual",name);
                row["embedded_in"]=owner;row["file"]=TraceName(d);
            }else Check(!String.IsNullOrEmpty(path)&&UnderDir(path,C.Work)&&
                     Same(d.GetPathName(),path)&&File.Exists(path),"external_component",name+" "+path);
            row["fixed_position"]=c.IsFixed();
            row["pattern_instance"]=c.IsPatternInstance();
            row["mirrored"]=c.IsMirrored();
            row["pose"]=Pose(c);
            row["constraint_status"]=c.GetConstrainedStatus();ReadSpace(c,row,IsAssembly(d));
        }
        context.instances.Sort((a,b)=>CI.Compare(a.S("name"),b.S("name")));
        var targets=step.Items("targets",true).Where(x=>x.B("impact")).ToArray();
        var affected=ImpactedAssemblies(root,targets,context);
        HashSet<string> dirtyComponents=null;
        if(incBase!=null&&fileHashes!=null){
            var changedFiles=new HashSet<string>(CI);
            foreach(var kv in fileHashes)if(!incBase.FileSha.TryGetValue(kv.Key,out var os)||!CI.Equals(os,kv.Value))changedFiles.Add(kv.Key);
            dirtyComponents=new HashSet<string>(CI);
            foreach(var row in context.instances){
                string n=row.S("name");
                if(changedFiles.Contains(row.S("file"))||!incBase.Instances.TryGetValue(n,out var old)||
                   !CI.Equals(row.S("file"),old.S("file"))||row.S("config","")!=old.S("config","")||
                   row.I("suppression",-1)!=old.I("suppression",-1)||!SamePose(row.V("pose"),old.V("pose"))){
                    dirtyComponents.Add(n);
                    // Also mark short leaf name for subassembly-local MateEntity component names
                    int slash=n.LastIndexOf('/');
                    if(slash>=0)dirtyComponents.Add(n.Substring(slash+1));
                }
            }
            foreach(var old in incBase.Instances.Values){
                string n=old.S("name");
                if(!names.Contains(n)){
                    dirtyComponents.Add(n);
                    int slash=n.LastIndexOf('/');
                    if(slash>=0)dirtyComponents.Add(n.Substring(slash+1));
                }
            }
        }
        foreach(var a in docs.Where(IsAssembly)){
            string file=Leaf(a);
            if(step.B("mates")||affected.ContainsKey(file)){
                if(step.B("mates")&&incBase!=null&&fileHashes!=null&&CanReuseAssemblyMates(a,root,incBase,fileHashes,context.instances)){
                    var reused=incBase.MatesByAsm[file+"|"+Active(a)];
                    context.mates.AddRange(reused);
                    incBase.ReusedMateAssemblies++;
                    C.Report("trace.mates.reused",new{file,count=reused.Count});
                    continue;
                }
                if(incBase!=null)incBase.RereadMateAssemblies++;
                C.Report("trace.mates",file);
                Dictionary<string,D> reuseMap=null;
                string mkey=file+"|"+Active(a);
                if(step.B("mates")&&incBase!=null&&incBase.MatesByAsm.TryGetValue(mkey,out var oldMates)){
                    reuseMap=new Dictionary<string,D>(CI);
                    foreach(var om in oldMates)if(!reuseMap.ContainsKey(om.S("name")))reuseMap[om.S("name")]=om;
                }
                ReadMateGroup(a,context,step.B("mates")?null:affected[file],reuseMap,dirtyComponents);
            }
        }
        if(targets.Length>0)ReadImpact(root,docs,targets,files,context,step.B("mates"));
    }
}
}
