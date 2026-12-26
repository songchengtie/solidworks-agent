using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    static string EnumLabel(Type type,int code,string prefix){
        string value=Enum.GetName(type,code);
        return value!=null&&value.StartsWith(prefix,StringComparison.Ordinal)?value.Substring(prefix.Length):value??"unknown";
    }
    static bool OptionalRead(Exception e)=>e is COMException||e is InvalidCastException||e is ArgumentException||
        e is InvalidOperationException||e is NotSupportedException;
    static void Observe(TraceFile r,string context,string field,Action read){
        try{read();}
        catch(Exception e)when(OptionalRead(e)){r.Issue(context,field,e.Message);}
    }
    static D FeatureRef(IFeature f)=>f==null?null:new D{{"name",f.Name},{"kind",f.GetTypeName2()},{"id",f.GetID()}};
    static string FKey(IFeature f)=>f.GetID()+"|"+f.GetTypeName2()+"|"+f.Name;
    static bool IsSketch(string type)=>type=="ProfileFeature"||type=="3DProfileFeature";
    static bool ComponentNode(string type)=>type=="Reference"||type=="ReferencePattern"||type=="ComponentReference";
    static object[] RelationRefs(IFeature f,bool parents){
        int count=parents?f.IGetParentCount():f.IGetChildCount();
        object[] items=Values(parents?f.GetParents():f.GetChildren());
        if(items.Length!=count||items.Any(x=>!(x is IFeature)))
            throw new InvalidOperationException("引用数量不一致 "+items.Length+"/"+count);
        var refs=items.Cast<IFeature>().Select(FeatureRef);
        // GetChildren enumerates dependencies, not the UI feature order. Its
        // order can change between identical opens. Keep duplicate edges.
        if(!parents&&items.Length>1)refs=refs.OrderBy(x=>(int)x["id"])
            .ThenBy(x=>(string)x["kind"],StringComparer.Ordinal)
            .ThenBy(x=>(string)x["name"],StringComparer.Ordinal);
        return refs.Cast<object>().ToArray();
    }
    static bool? Suppressed(IFeature f){
        var values=Values(f.IsSuppressed2(1,null));
        if(values.Length==1&&values[0] is bool b)return b;
        return null;
    }
    // Only local paths have a portable identity. Keep the complete relative
    // path, and never coerce an outside reference to a matching leaf name.
    internal static object ReferencePath(object value,string work){
        if(!(value is string path)||String.IsNullOrEmpty(path))return value;
        try{
            if(!Path.IsPathRooted(path)||!UnderDir(path,work))return path;
            var root=Path.GetFullPath(work).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            return Path.GetFullPath(path).Substring(root.Length+1).Replace('\\','/');
        }catch(Exception e)when(e is ArgumentException||e is NotSupportedException||e is PathTooLongException){
            return path;
        }
    }
    void FeatureExternal(TraceFile r,IFeature f,D row){
        int n=f.ListExternalFileReferencesCount();
        if(n<0)throw new InvalidOperationException("无法确认特征外部引用数");
        if(n==0){row["external_count"]=0;return;}
        f.ListExternalFileReferences2(out object models,out object components,out object names,out object types,
            out object states,out object entities,out object owners,out int opt,out string cfg);
        var cols=new[]{models,components,names,types,states,entities,owners}.Select(Values).ToArray();
        if(cols.Any(x=>x.Length!=n))throw new InvalidOperationException("外部引用字段不完整 "+n);
        for(int i=0;i<n;i++){
            int st=Convert.ToInt32(cols[4][i]);
            r.references.Add(new D{{"name",f.Name},{"scope","feature"},{"model",ReferencePath(cols[0][i],C.Work)},
              {"component",ReferencePath(cols[1][i],C.Work)},{"feature",cols[2][i]},{"data_type",cols[3][i]},{"status",st},
              {"state",EnumLabel(typeof(swExternalReferenceStatus_e),st,"swExternalReference")},
              {"entity",cols[5][i]},{"owner",cols[6][i]},{"config_option",opt},{"referenced_config",cfg}});
        }
        row["external_count"]=n;
    }
    static void TraceSketch(TraceFile r,IFeature f,D row){
        string name=f.Name;
        var data=new D{{"name",name},{"kind",row["kind"]},{"owner",row.V("owner")},
            {"suppressed",row.V("suppressed")},{"id",row["id"]}};
        r.sketches.Add(data);
        var sk=f.GetSpecificFeature2() as ISketch;
        if(sk==null)throw new InvalidOperationException("没有草图对象");
        int status=sk.GetConstrainedStatus();
        data["status"]=status;
        data["state"]=EnumLabel(typeof(swConstrainedStatus_e),status,"sw");
        data["fully_defined"]=status==3;
        var mgr=sk.RelationManager;
        if(mgr==null)throw new InvalidOperationException("关系管理器不可用");
        int count=mgr.GetRelationsCount(0);
        var relations=Values(mgr.GetRelations(0));
        if(count!=relations.Length||relations.Any(x=>!(x is ISketchRelation)))
            throw new InvalidOperationException("草图关系读取不完整 "+relations.Length+"/"+count);
        var types=relations.Cast<ISketchRelation>().Select(x=>x.GetRelationType()).ToArray();
        data["fixed"]=types.Count(x=>x==17);
        data["relations"]=types.GroupBy(x=>x).OrderBy(x=>x.Key).Select(g=>new{type=g.Key,
            kind=EnumLabel(typeof(swConstraintType_e),g.Key,"swConstraintType_"),count=g.Count()}).ToArray();
        data["relation_count"]=types.Length;
    }
    internal static bool ConfirmTurns(double raw,double turns,double height,double pitch,int definedBy,bool variable){
        if(variable||definedBy<0||definedBy>2||!(raw>0&&turns>0&&height>0&&pitch>0)||
           Double.IsInfinity(raw)||Double.IsInfinity(turns)||
           Double.IsInfinity(height*1000)||Double.IsInfinity(pitch*1000))return false;
        return Math.Abs(raw-turns)<=1e-9*Math.Max(1,raw)&&
               Math.Abs(height/pitch-turns)<=1e-8*Math.Max(1,turns);
    }
    static void ReadTurns(IFeature feature,D dim,double raw){
        if(dim.I("param_type")!=-1||dim.I("display_type")!=(int)swDimensionType_e.swScalarDimension||
           !(dim.V("owner") is D owner)||owner.S("kind")!="Helix"||owner.I("id")!=feature.GetID())return;
        if(!(feature.GetDefinition() is IHelixFeatureData helix))return;
        int mode=helix.DefinedBy;
        bool variable=helix.VariablePitch;
        if(variable)return;
        double turns=helix.Revolution,height=helix.Height,pitch=helix.Pitch;
        if(!ConfirmTurns(raw,turns,height,pitch,mode,variable))return;
        dim["unit"]="rev";
        dim["value"]=Math.Round(raw,9);
        dim["helix"]=new{turns,height_mm=height*1000,pitch_mm=pitch*1000,
            defined_by=EnumLabel(typeof(swHelixDefinedBy_e),mode,"swHelixDefinedBy"),
            derived=mode==(int)swHelixDefinedBy_e.swHelixDefinedByHeightAndPitch};
    }
    static void DisplayDimensions(TraceFile r,IFeature f,D row,Dictionary<string,D> seen){
        var keys=new HashSet<string>(CI);
        int n=0;
        for(var dd=f.GetFirstDisplayDimension() as IDisplayDimension;dd!=null;dd=f.GetNextDisplayDimension(dd) as IDisplayDimension){
            Check(++n<=10000,"dimension_limit",f.Name);
            IDimension d=dd.GetDimension2(0);
            if(d==null){r.Issue(f.Name,"null_dimension","显示尺寸无法取得模型尺寸");continue;}
            string name=DimKey(d),full=d.FullName;
            if(String.IsNullOrEmpty(name)||String.IsNullOrEmpty(full)){r.Issue(f.Name,"unnamed_dimension","缺少尺寸全名");continue;}
            keys.Add(name);
            if(!seen.TryGetValue(full,out var dim)){
                int type=d.GetType(),state=d.DrivenState;
                string unit=type==0?"mm":type==1?"deg":type==2?"count":"unknown";
                double raw=d.SystemValue;
                if(Double.IsNaN(raw)||Double.IsInfinity(raw))throw new InvalidOperationException("尺寸值无效 "+name);
                dim=new D{{"name",name},{"full_name",full},{"param_type",type},{"display_type",dd.Type2},
                    {"driven_state",state},{"mode",state==2?"driving":state==1?"driven":"unknown"},
                    {"driving",state==1||state==2?(bool?)(state==2):null},{"system_value",raw},
                    {"value",unit=="unknown"?(double?)null:Math.Round(raw*Scale(unit),9)},{"unit",unit},
                    {"shown_by",new List<string>()}};
                Observe(r,name,"dimension_owner",()=>dim["owner"]=FeatureRef(d.GetFeatureOwner()));
                Observe(r,name,"dimension_read_only",()=>dim["read_only"]=d.ReadOnly);
                Observe(r,name,"linked",()=>dim["linked"]=dd.IsLinked);
                if(unit=="unknown"){
                    Observe(r,name,"helix_definition",()=>ReadTurns(f,dim,raw));
                    if(dim.S("unit")=="unknown")r.Issue(name,"unknown_unit","原始数值保留，未换算");
                }
                seen[full]=dim;r.dimensions.Add(dim);
            }
            var displays=(List<string>)dim["shown_by"];
            if(!displays.Contains(f.Name,CI))displays.Add(f.Name);
        }
        row["displayed_dimensions"]=keys.OrderBy(x=>x,CI).ToArray();
    }
    void ReadFeatures(IModelDoc2 d,TraceFile r,bool display){
        var seen=new Dictionary<string,D>(StringComparer.Ordinal);
        var dims=new Dictionary<string,D>(CI);
        void Add(IFeature f,IFeature parent,int depth){
            Check(depth<128&&++r.traversed<200000,"tree_limit",r.file);
            if(r.traversed%128==0)C.CancelPoint();
            string key=FKey(f),name=f.Name,kind=f.GetTypeName2();
            if(seen.TryGetValue(key,out var existing)){
                if(parent!=null)((List<D>)existing["subfeature_of"]).Add(FeatureRef(parent));
                return;
            }
            var row=FeatureRef(f);
            if(kind=="ICE")row["native_kind"]=f.GetTypeName();
            var parents=new List<D>();if(parent!=null)parents.Add(FeatureRef(parent));
            row["subfeature_of"]=parents;seen[key]=row;r.features.Add(row);
            int code=f.GetErrorCode2(out bool warning);
            row["error"]=code;row["warning"]=warning;
            if(code!=0)row["error_name"]=EnumLabel(typeof(swFeatureError_e),code,"swFeatureError");
            Observe(r,name,"suppression",()=>row["suppressed"]=Suppressed(f));
            Observe(r,name,"owner",()=>row["owner"]=FeatureRef(f.GetOwnerFeature()));
            if(kind=="AmbientLight"||kind=="DirectionLight"||kind=="SpotLight"||kind=="PointLight")
                row["dependency_scope"]="not_probed_light";
            else{
                Observe(r,name,"parents",()=>row["parents"]=RelationRefs(f,true));
                Observe(r,name,"children",()=>row["children"]=RelationRefs(f,false));
            }
            Observe(r,name,"external_refs",()=>FeatureExternal(r,f,row));
            if(IsSketch(kind))Observe(r,name,"sketch",()=>TraceSketch(r,f,row));
            Observe(r,name,"dimensions",()=>DisplayDimensions(r,f,row,dims));
            if(r.assembly&&(ComponentNode(kind)||kind=="MateGroup"||kind=="MateInPlace"))return;
            int siblings=0;
            for(var sub=f.GetFirstSubFeature() as IFeature;sub!=null;sub=sub.GetNextSubFeature() as IFeature){
                Check(++siblings<100000,"tree_limit",name);
                Add(sub,f,depth+1);
            }
        }
        if(r.requested.Length==0){
            for(var f=d.FirstFeature() as IFeature;f!=null;f=f.GetNextFeature() as IFeature)
                Add(f,null,0);
        }else foreach(var name in r.requested){
            var f=(r.assembly?((IAssemblyDoc)d).FeatureByName(name):((IPartDoc)d).FeatureByName(name)) as IFeature;
            Check(f!=null&&CI.Equals(f.Name,name),"unknown_feature",r.file+" / "+name);
            Add(f,null,0);
            var owner=f.GetOwnerFeature() as IFeature;
            if(IsSketch(f.GetTypeName2())&&owner!=null)Add(owner,null,0);
        }
        // A tree item is a UI location, not a dependency. GetParents/GetChildren are independent.
        if(display)Observe(r,r.file,"display_tree",()=>DisplayTree(d,r,seen));
        TracePatterns(d,r);
    }
    void DisplayTree(IModelDoc2 d,TraceFile r,Dictionary<string,D> features){
        var tree=d.FeatureManager.GetFeatureTreeRootItem2(1);
        if(tree==null)throw new InvalidOperationException("图形树未加载");
        int visited=0,matched=0;
        void Visit(ITreeControlItem first,string[] path){
            for(var n=first;n!=null;n=n.GetNext()){
                Check(++visited<200000&&path.Length<128,"display_limit",r.file);
                if(visited%256==0)C.CancelPoint();
                if(n.ObjectType==2)continue; // never descend into another document
                string[] here=path.Concat(new[]{n.Text}).ToArray();
                if(n.ObjectType==1&&n.Object is IFeature f&&features.TryGetValue(FKey(f),out var row)){
                    if(!row.ContainsKey("display_paths"))row["display_paths"]=new List<string[]>();
                    ((List<string[]>)row["display_paths"]).Add(here);matched++;
                }
                Visit(n.GetFirstChild(),here);
            }
        }
        Visit(tree.GetFirstChild(),Array.Empty<string>());
        if(matched==0)r.Issue(r.file,"display_unavailable","没有可匹配的界面节点");
    }
}
}
