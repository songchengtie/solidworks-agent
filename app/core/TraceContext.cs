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
        public int group_reused_mates=0,partial_reused_mates=0;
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
        return DescribeMateEnd(e.ReferenceComponent as IComponent2,e.ReferenceType2,e.Reference);
    }
    static D DescribeMateEnd(IComponent2 c,int refType,object entity){
        var row=new D{{"component",c?.Name2},{"file",c==null?null:Path.GetFileName(c.GetPathName())},
            {"config",c?.ReferencedConfiguration},{"ref_type",refType}};
        row["selection_type"]=EnumLabel(typeof(swSelectType_e),row.I("ref_type"),"swSel");
        if(c!=null&&!String.IsNullOrEmpty(c.ReferencedConfiguration)&&(c.GetSuppression2()==2||c.GetSuppression2()==3)){try{row["definition_pose"]=Pose(c);}catch(Exception error)when(OptionalRead(error)||error is JobError){row["pose_error"]=Err(error);}}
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
    // IsSame may return 0 for two wrappers of the same assembly plane.
    // Compare persistent references in the owning document and require the
    // mate's parent feature and the named plane to agree as well.
    static bool IsOwnerDatum(IAssemblyDoc assembly,IFeature mate,IFeature entity,string name){
        if(!CI.Equals(entity.Name,name)||!(assembly.FeatureByName(name) is IFeature plane)||
           FKey(plane)!=FKey(entity)||!Values(mate.GetParents()).OfType<IFeature>().Any(p=>FKey(p)==FKey(plane)))
            return false;
        var ext=((IModelDoc2)assembly).Extension;
        var a=ext.GetPersistReference3(entity) as byte[];
        var b=ext.GetPersistReference3(plane) as byte[];
        return a?.Length>0&&b?.Length>0&&ext.IsSamePersistentID(a,b)==(int)swObjectEquality.swObjectSame;
    }
    // In-place mates expose IMateInPlace independently of IMate2. They have
    // no IMate2.Type or Alignment. Never treat one as a measured seating face.
    D InPlaceRow(IAssemblyDoc assembly,IFeature feature,IMateInPlace mate,string file,string config){
        var inserted=mate.Component;
        if(inserted==null||mate.GetMateEntityCount()!=2)
            throw new InvalidOperationException("在位配合的组件或两端引用不完整");
        var ends=new List<D>();
        bool found=false;
        for(int i=0;i<2;i++){
            string name=mate.get_MateComponentName(i);
            int type=mate.get_MateEntityType(i);
            object entity=mate.get_MateEntity(i);
            bool plane=type==(int)swSelectType_e.swSelDATUMPLANES&&
                entity is IFeature f&&f.GetTypeName2()=="RefPlane";
            if(String.IsNullOrWhiteSpace(name)||!(plane||type==(int)swSelectType_e.swSelFACES&&entity is IFace2))
                throw new InvalidOperationException("未核实的在位配合端点 "+type);
            var c=(entity as IEntity)?.GetComponent() as IComponent2;
            if(c!=null){
                if(!CI.Equals(name,c.Name2)||String.IsNullOrEmpty(c.GetPathName())||
                   String.IsNullOrEmpty(c.ReferencedConfiguration))
                    throw new InvalidOperationException("在位配合的组件身份不符 "+name);
                if(CI.Equals(name,inserted.Name2)&&CI.Equals(c.GetPathName(),inserted.GetPathName())&&
                   c.ReferencedConfiguration==inserted.ReferencedConfiguration)found=true;
                ends.Add(DescribeMateEnd(c,type,entity));
            }else{
                // SW returns the plane name in MateComponentName for an
                // assembly datum. Verify identity before binding to its owner.
                if(!plane||!IsOwnerDatum(assembly,feature,(IFeature)entity,name))
                    throw new InvalidOperationException("未核实的在位配合装配基准 "+name);
                var end=DescribeMateEnd(null,type,entity);
                end["component"]=Path.GetFileNameWithoutExtension(file);
                end["file"]=file;end["config"]=config;
                ends.Add(end);
            }
        }
        if(!found)throw new InvalidOperationException("在位配合缺少被插入组件");
        int code=feature.GetErrorCode2(out bool warning);
        var row=new D{{"name",feature.Name},{"file",file},{"config",config},{"feature_id",feature.GetID()},
            {"kind","inplace"},{"type",(int)swMateType_e.swMateUNKNOWN},{"in_place_component",inserted.Name2},
            {"error",code},{"warning",warning},{"suppressed",Suppressed(feature)},{"entities",ends}};
        if(code!=0)row["error_name"]=EnumLabel(typeof(swFeatureError_e),code,"swFeatureError");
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
        var candidates=new List<Tuple<IFeature,object,string[]>>();
        var relevant=focus==null?null:new HashSet<string>(focus,CI);
        int reusedCount=0;
        void Measure(IFeature f,object specific){
            try{
                var m=specific as IMate2;
                var place=m==null?specific as IMateInPlace:null;
                if(reusableByName!=null&&dirtyComponents!=null&&reusableByName.TryGetValue(f.Name,out var cached)&&
                   cached.I("feature_id",-1)==f.GetID()&&cached.B("suppressed")==Suppressed(f)&&
                   (place!=null)==(cached.S("kind","")=="inplace")){
                    int code=f.GetErrorCode2(out bool warn);
                    if(code==cached.I("error",-1)&&warn==cached.B("warning")){
                        var ents=cached.Items("entities",true);
                        bool clean=ents.Length==(place!=null?place.GetMateEntityCount():m.GetMateEntityCount());
                        if(place!=null)clean&=CI.Equals(cached.S("in_place_component",""),place.Component?.Name2);
                        for(int j=0;clean&&j<ents.Length;j++){
                            string cname=ents[j].V("component") as string;
                            if(String.IsNullOrEmpty(cname)||dirtyComponents.Contains(cname)){clean=false;break;}
                            if(place!=null){
                                string expected=CI.Equals(ents[j].S("file"),file)?
                                    (ents[j].V("feature") as D)?.S("name",""):cname;
                                clean=!String.IsNullOrEmpty(expected)&&CI.Equals(expected,place.get_MateComponentName(j))&&
                                    place.get_MateEntityType(j)==ents[j].I("ref_type",-1);
                            }
                        }
                        if(clean){
                            context.mates.Add(cached);
                            context.partial_reused_mates++;
                            reusedCount++;
                            return;
                        }
                    }
                }
                if(++context.measured_mates%128==0)C.CancelPoint();
                context.mates.Add(place!=null?InPlaceRow((IAssemblyDoc)a,f,place,file,cfg):MateRow(f,m,file,cfg));
            }catch(Exception e)when(OptionalRead(e)){context.Issue(file+"/"+f.Name,"mate_read",e.Message);}
        }
        int groupCount=0;
        void Group(IFeature group,int depth){
            int n=0;
            for(var f=group.GetFirstSubFeature() as IFeature;f!=null;f=f.GetNextSubFeature() as IFeature){
                Check(++n<100000&&depth<64,"mate_limit",file);
                if(!seen.Add(FKey(f)))continue;
                try{
                    var specific=f.GetSpecificFeature2();
                    var m=specific as IMate2;
                    var place=m==null?specific as IMateInPlace:null;
                    if(m!=null||place!=null){
                        if(++context.scanned_mates%128==0)C.CancelPoint();
                        if(focus==null){Measure(f,specific);continue;}
                        int countEnds=place!=null?place.GetMateEntityCount():m.GetMateEntityCount();
                        var names=new string[countEnds];
                        for(int j=0;j<countEnds;j++)names[j]=place!=null?place.get_MateComponentName(j):
                            m.MateEntity(j)?.ReferenceComponent?.Name2;
                        if(names.Any(n=>n!=null&&focus.Contains(n)))relevant.UnionWith(names.Where(n=>n!=null));
                        candidates.Add(Tuple.Create(f,specific,names));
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
    // A changed leaf can be referenced by a mate in any parent assembly.
    // Build both local and full component names once, without rescanning
    // every instance for each subassembly or assuming unique leaf names.
    static void MarkDirtyPath(string name,HashSet<string> dirty){
        for(int start=0;start<name.Length;){
            string relative=name.Substring(start);
            dirty.Add(relative);
            for(int i=relative.IndexOf('/');i>=0;i=relative.IndexOf('/',i+1))
                dirty.Add(relative.Substring(0,i));
            int slash=name.IndexOf('/',start);
            if(slash<0)break;
            start=slash+1;
        }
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
        var groups=new HashSet<string>(CI);
        var dirtyGroups=new HashSet<string>(CI);
        if(incBase!=null&&fileHashes!=null){
            var changedFiles=new HashSet<string>(CI);
            foreach(var kv in fileHashes)if(!incBase.FileSha.TryGetValue(kv.Key,out var os)||!CI.Equals(os,kv.Value))changedFiles.Add(kv.Key);
            // A driven bore may change without a change to the owning file or
            // the instance pose. Recheck endpoints for both old and new context.
            foreach(var r in files)
                if(!r.assembly&&(r.references.Count>0||r.issues.Count>0))incBase.ContextParts.Add(r.file);
            changedFiles.UnionWith(incBase.ContextParts);
            dirtyComponents=new HashSet<string>(CI);
            foreach(var row in context.instances){
                string n=row.S("name");
                if(changedFiles.Contains(row.S("file"))||!incBase.Instances.TryGetValue(n,out var old)||
                   !CI.Equals(row.S("file"),old.S("file"))||row.S("config","")!=old.S("config","")||
                   row.I("suppression",-1)!=old.I("suppression",-1)||!SamePose(row.V("pose"),old.V("pose"))){
                    MarkDirtyPath(n,dirtyComponents);
                }
            }
            foreach(var old in incBase.Instances.Values){
                string n=old.S("name");
                if(!names.Contains(n))MarkDirtyPath(n,dirtyComponents);
            }
            string rootKey=Leaf(root)+"|"+Active(root);
            groups.Add(rootKey);
            if(dirtyComponents.Count>0||changedFiles.Count>0)dirtyGroups.Add(rootKey);
            foreach(var row in context.instances){
                string key=row.S("file")+"|"+row.S("config","");
                groups.Add(key);
                if(dirtyComponents.Contains(row.S("name")))dirtyGroups.Add(key);
            }
        }
        foreach(var a in docs.Where(IsAssembly)){
            string file=Leaf(a);
            if(step.B("mates")||affected.ContainsKey(file)){
                string mkey=file+"|"+Active(a);
                // An edited mate can retain its ID, endpoints and pose (e.g. gear ratio).
                // Never reuse a mate if its owning document changed.
                List<D> oldMates=null;
                bool sameOwner=step.B("mates")&&incBase!=null&&fileHashes!=null&&groups.Contains(mkey)&&
                    fileHashes.TryGetValue(file,out var curHash)&&incBase.FileSha.TryGetValue(file,out var baseHash)&&
                    CI.Equals(curHash,baseHash)&&incBase.MatesByAsm.TryGetValue(mkey,out oldMates);
                if(sameOwner&&!dirtyGroups.Contains(mkey)){
                    var reused=oldMates;
                    context.mates.AddRange(reused);
                    context.group_reused_mates+=reused.Count;
                    incBase.ReusedMateAssemblies++;
                    C.Report("trace.mates.reused",new{file,count=reused.Count});
                    continue;
                }
                if(incBase!=null)incBase.RereadMateAssemblies++;
                C.Report("trace.mates",file);
                Dictionary<string,D> reuseMap=null;
                if(sameOwner){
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
