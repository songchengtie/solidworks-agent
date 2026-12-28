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
    static void AssemblyCreatePlan(D s,HashSet<string> files){
        s.Only("op file template template_sha256 config parts mates defined after scan");
        string file=Base(s.S("file")),template=s.S("template");
        Check(file.EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase),"wrong_file",file);
        Check(Path.IsPathRooted(template)&&template.EndsWith(".asmdot",StringComparison.OrdinalIgnoreCase)&&File.Exists(template),"bad_template",template);
        Check(CI.Equals(s.S("template_sha256"),FileHash(template)),"template_mismatch",template);
        s.S("config","");
        var keys=new HashSet<string>(CI);
        var parts=s.Items("parts");
        foreach(var x in parts){
            x.Only("file key config pose fixed");
            string part=Base(x.S("file"));Check(files.Contains(part)&&part.EndsWith(".sldprt",StringComparison.OrdinalIgnoreCase),"missing_file",part);
            Check(keys.Add(x.S("key")),"duplicate_key",x.S("key"));x.S("config");PoseCheck(x.Vec("pose",12));
            if(x.ContainsKey("fixed"))x.B("fixed");
        }
        Check(parts.Length>0&&parts.Length<=1000,"bad_batch","装配至少需要一个零件");
        ValidateNewAssembly(parts,s.Items("mates",true));
        if(s.ContainsKey("defined"))foreach(var key in Strings(s.Arr("defined")))Check(keys.Contains(key),"unknown_binding",key);
        if(s.ContainsKey("after")){var after=s.Obj("after");after.Only("components mates");Check(after.I("components")==parts.Length&&after.I("mates")==s.Items("mates",true).Length,"count_contract","最小装配数量与计划不符");}
        s.B("scan",false);
        files.Add(file);
    }
    // Also used by the native shortcut before it writes a .plan.json.
    public static void ValidateNewAssembly(D[] parts,D[] mates){
        var keys=new HashSet<string>(parts.Select(p=>p.S("key")),CI);
        var names=new HashSet<string>(CI);
        foreach(var m in mates)ValidateMateSpec(m,keys,names,false);
        if(parts.Length<2)return;
        Check(mates.Length>0,"assembly_mates_required","多件装配必须有实例间配合。pose 和 fixed 只能用于定位，不能代替配合。");
        Check(!parts.All(p=>p.B("fixed")),"assembly_all_fixed","不能固定全部实例。保留基准件固定，其余实例用配合定位。");
        MateCoverage.Connect(keys,mates.Select(MateCoverage.Ends));
    }
    static void PoseCheck(double[] p){
        for(int i=0;i<3;i++)for(int j=0;j<=i;j++){
            double dot=0;for(int k=0;k<3;k++)dot+=p[i*3+k]*p[j*3+k];
            Check(Math.Abs(dot-(i==j?1:0))<1e-6,"rotation","旋转矩阵的行必须是正交单位向量");
        }
        double det=p[0]*(p[4]*p[8]-p[5]*p[7])-p[1]*(p[3]*p[8]-p[5]*p[6])+p[2]*(p[3]*p[7]-p[4]*p[6]);
        Check(Math.Abs(det-1)<1e-6,"rotation","仅允许右手系旋转");
    }
    static void FaceSpec(D x,bool cyl,HashSet<string> labels){
        x.Only(cyl?"key axis center radius inner witness":"key normal witness");
        Check(labels.Contains(x.S("key")),"unknown_binding",x.S("key"));
        var u=x.Vec(cyl?"axis":"normal");
        Check(Math.Abs(u.Sum(v=>v*v)-1)<1e-6,"non_unit_axis",x.S("key"));
        var q=x.Vec("witness");
        if(cyl){
            var p=x.Vec("center");
            var d=q.Zip(p,(i,j)=>i-j).ToArray();
            double dot=d.Zip(u,(i,j)=>i*j).Sum();
            Check(x.N("radius")>0&&Math.Abs(Math.Sqrt(Math.Max(0,d.Sum(k=>k*k)-dot*dot))-x.N("radius"))<.001,
                "wrong_radius","圆柱面上的校验点不符合轴线或半径 "+x.S("key"));
            Check(x.ContainsKey("inner"),"missing_side","明确孔或轴 "+x.S("key"));x.B("inner");
        }
    }
    static void AssemblyPlan(D s,HashSet<string> files){
        s.Only("op file config redirect before set motion remove replace lost_mates lost_names bind insert mates fix float suppress unsuppress after defined");
        RequireDoc(s,files);
        Check(CI.Equals(Path.GetExtension(s.S("file")),".sldasm"),"wrong_file",s.S("file"));
        s.S("config","");
        foreach(string key in new[]{"before","after"}){
            var counts=s.Obj(key);counts.Only("components mates");
            Check(counts.I("components")>=0&&counts.I("mates")>=0,"bad_count",key);
        }
        var replaced=new HashSet<string>(CI);
        foreach(var x in s.Items("redirect",true)){
            x.Only("from to");string a=Base(x.S("from")),b=Base(x.S("to"));
            Check(replaced.Add(a)&&!CI.Equals(a,b)&&files.Contains(b)&&CI.Equals(Path.GetExtension(a),Path.GetExtension(b))
                  &&new[]{".sldprt",".sldasm"}.Contains(Path.GetExtension(b),CI)&&!CI.Equals(b,s.S("file")),"invalid_redirect",a+" → "+b);
        }
        var changes=s.Items("set",true);Changes(changes);
        if(s.ContainsKey("motion")){
            var m=s.Obj("motion");m.Only("delta except");
            m.Vec("delta");
            var overrides=new HashSet<string>(CI);
            foreach(var x in m.Items("except",true)){
                x.Only("name delta");x.Vec("delta");Check(overrides.Add(x.S("name")),"duplicate_override",x.S("name"));
            }
        }
        var labels=new HashSet<string>(CI);var components=new HashSet<string>(CI);var replacements=new HashSet<string>(CI);
        foreach(var group in new[]{"bind","remove","replace","insert"}){
            foreach(var x in s.Items(group,true)){
                x.Only(group=="insert"?"file key config pose module role installation reuse":group=="bind"?"key name file config pose module role installation":"name file config pose module role installation");
                if(group!="remove")PlacementInfo(x);
                RequireDoc(x,files);x.S("config");
                if(group=="bind"||group=="remove")Check(components.Add(x.S("name")),"duplicate_component",x.S("name"));
                // The target is normally an instance already stored in the assembly.
                // The manifest cannot inventory that file offline, so runtime
                // validation resolves the exact instance and reports unknown names.
                if(group=="replace")Check(replacements.Add(x.S("name"))&&x.S("name").Length>0,"duplicate_component",x.S("name"));
                if(group=="insert"||group=="bind")Check(labels.Add(x.S("key")),"duplicate_key",x.S("key"));
                if(group=="insert"||x.ContainsKey("pose"))PoseCheck(x.Vec("pose",12));
                Check(!CI.Equals(x.S("file"),s.S("file")),"self_reference",x.S("file"));
            }
        }
        var removedNames=new HashSet<string>(s.Items("remove",true).Select(x=>x.S("name")),CI);
        foreach(var x in s.Items("replace",true))Check(!removedNames.Contains(x.S("name")),"replace_removed",x.S("name"));
        var toFix=new HashSet<string>(Strings(s.Arr("fix",true)),CI);
        var toFloat=new HashSet<string>(Strings(s.Arr("float",true)),CI);
        var toSuppress=new HashSet<string>(Strings(s.Arr("suppress",true)),CI);
        var toUnsuppress=new HashSet<string>(Strings(s.Arr("unsuppress",true)),CI);
        Check(toFix.Count==s.Arr("fix",true).Length&&toFloat.Count==s.Arr("float",true).Length&&
              toSuppress.Count==s.Arr("suppress",true).Length&&toUnsuppress.Count==s.Arr("unsuppress",true).Length,"duplicate_component","fix/float/suppress/unsuppress 含重复项");
        Check(!toFix.Overlaps(toFloat),"state_conflict","同一组件不能同时 fix 和 float");
        Check(!toSuppress.Overlaps(toUnsuppress),"state_conflict","同一组件不能同时 suppress 和 unsuppress");
        Check(!removedNames.Overlaps(toFix)&&!removedNames.Overlaps(toFloat)&&!removedNames.Overlaps(toSuppress)&&!removedNames.Overlaps(toUnsuppress),"state_removed","已删除组件不能修改固定或压缩状态");
        var mates=s.Items("mates",true);
        var names=new HashSet<string>(CI);
        foreach(var m in mates){
            ValidateMateSpec(m,labels,names,true);
        }
        foreach(var key in Strings(s.Arr("defined",true)))Check(labels.Contains(key),"unknown_binding",key);
        if(s.ContainsKey("lost_names")){
            string[] list=Strings(s.Arr("lost_names"));
            Check(list.Distinct(CI).Count()==list.Length&&list.Length==s.I("lost_mates"),"lost_names","待移除配合名数量不同");
        }
        var pre=s.Obj("before");var post=s.Obj("after");
        Check(pre.I("components")-s.Items("remove",true).Length+s.Items("insert",true).Length==post.I("components")
           && pre.I("mates")-s.I("lost_mates",0)+mates.Length==post.I("mates") && s.I("lost_mates",0)>=0,"count_contract","数量变化与计划不符");
    }
    static void ValidateAssemblyInsert(D s){
        var after=s.Obj("after");
        if(after.I("components")<2)return;
        var added=s.Items("insert",true);
        var retained=after.I("components")-added.Length;
        // Suppressed occurrences are included in the recorded component count.
        // Where their active count is unknown, check the rebuilt configuration.
        if(s.Arr("suppress",true).Length==0&&s.Arr("unsuppress",true).Length==0)
            Check(after.I("mates")>0,"assembly_mates_required","多件装配不能以零配合验收。");
        if(added.Length==0)return;
        var keys=new HashSet<string>(added.Select(x=>x.S("key")),CI);
        var baseKeys=s.Items("bind",true).Select(x=>x.S("key")).ToArray();
        Check(retained==0||baseKeys.Length>0,"assembly_disconnected","请用 bind 指定已有组件，并通过配合连接新增实例。");
        keys.UnionWith(baseKeys);
        MateCoverage.Connect(keys,s.Items("mates",true).Select(MateCoverage.Ends),baseKeys);
    }
    static void ValidateMateSpec(D m,HashSet<string> labels,HashSet<string> names,bool strictGeometry){
        m.Only("name kind a b lock role reason distance angle_deg min_distance max_distance min_angle_deg max_angle_deg ratio_numerator ratio_denominator reverse diameter width_a width_b tab_a tab_b constraint_type percent flip plane");
        m.S("reason","");m.S("role","");
        string name=m.S("name"),k=m.S("kind");
        Check(names.Add(name)&&name.Length<=100,"duplicate_mate",name);
        Check(new[]{"concentric","coincident","distance","parallel","perpendicular","angle","tangent","gear","rack_pinion","width","symmetric","limit_distance","limit_angle"}.Contains(k),"mate_type",k);
        Check(k=="concentric"||!m.B("lock",false),"unsupported_lock",name);m.B("lock",false);
        if(k=="width"){
            string ct=m.S("constraint_type","centered");
            Check(new[]{"centered","free","dimension","percent"}.Contains(ct),"width_constraint",name);
            if(ct=="dimension")Check(m.N("distance")>=0,"width_distance",name);
            if(ct=="percent")Check(m.N("percent")>=0&&m.N("percent")<=100,"width_percent",name);
            m.B("flip",false);
            FaceSpec(m.Obj("width_a"),false,labels);FaceSpec(m.Obj("width_b"),false,labels);
            FaceSpec(m.Obj("tab_a"),false,labels);FaceSpec(m.Obj("tab_b"),false,labels);
            return;
        }
        if(k=="symmetric"){
            var sa=m.Obj("a");var sb=m.Obj("b");var pl=m.Obj("plane");
            FaceSpec(sa,false,labels);FaceSpec(sb,false,labels);
            Check(!CI.Equals(sa.S("key"),sb.S("key")),"same_component",name);
            if(pl.ContainsKey("assembly_plane")){pl.Only("assembly_plane");pl.S("assembly_plane");}
            else FaceSpec(pl,false,labels);
            return;
        }
        if(k=="distance")Check(m.N("distance")>=0,"mate_distance",name);
        if(k=="limit_distance"){
            double lo=m.N("min_distance"),hi=m.N("max_distance"),cur=m.N("distance",lo);
            Check(lo>=0&&hi>=lo&&cur>=lo-1e-6&&cur<=hi+1e-6,"limit_distance_range",name);
        }
        if(k=="angle")Check(m.N("angle_deg")>=0&&m.N("angle_deg")<=180,"mate_angle",name);
        if(k=="limit_angle"){
            double lo=m.N("min_angle_deg"),hi=m.N("max_angle_deg"),cur=m.N("angle_deg",lo);
            Check(lo>=0&&hi<=180&&hi>=lo&&cur>=lo-1e-6&&cur<=hi+1e-6,"limit_angle_range",name);
        }
        if(k=="gear"){Check(m.N("ratio_numerator")>0&&m.N("ratio_denominator")>0,"gear_ratio",name);m.B("reverse",false);}
        if(k=="rack_pinion"){Check(m.N("diameter")>0,"rack_diameter",name);m.B("reverse",false);}
        var a=m.Obj("a");var b=m.Obj("b");
        if(k=="gear"){EdgeSpec(a,labels,true);EdgeSpec(b,labels,true);}
        else if(k=="rack_pinion"){EdgeSpec(a,labels,false);FaceSpec(b,true,labels);}
        else if(k=="tangent"){
            bool aCyl=a.ContainsKey("radius"),bCyl=b.ContainsKey("radius");
            Check(aCyl||bCyl,"tangent_cylinder",name);
            FaceSpec(a,aCyl,labels);FaceSpec(b,bCyl,labels);
        }else{
            FaceSpec(a,k=="concentric",labels);FaceSpec(b,k=="concentric",labels);
        }
        Check(!CI.Equals(a.S("key"),b.S("key")),"same_component",name);
        if(!strictGeometry)return;
        if(k=="gear"||k=="rack_pinion"){
            // Native edge/face resolution is repeated immediately before CreateMate.
        }else if(k=="coincident"){
            Check(a.Vec("normal").Zip(b.Vec("normal"),(i,j)=>i*j).Sum()<-.999999,"face_direction",name);
            Check(a.Vec("witness").Zip(b.Vec("witness"),(i,j)=>Math.Abs(i-j)).Max()<.001,"contact_point",name);
        }else if(k=="parallel"){
            Check(Math.Abs(a.Vec("normal").Zip(b.Vec("normal"),(i,j)=>i*j).Sum())>.999999,"parallel_faces",name);
        }else if(k=="perpendicular"){
            Check(Math.Abs(a.Vec("normal").Zip(b.Vec("normal"),(i,j)=>i*j).Sum())<1e-6,"perpendicular_faces",name);
        }else if(k=="angle"||k=="limit_angle"){
            double dot=Math.Max(-1.0,Math.Min(1.0,a.Vec("normal").Zip(b.Vec("normal"),(i,j)=>i*j).Sum()));
            double deg=Math.Acos(dot)*180.0/Math.PI;
            double wanted=k=="angle"?m.N("angle_deg"):m.N("angle_deg",m.N("min_angle_deg"));
            if(k=="angle")Check(Math.Min(Math.Abs(deg-wanted),Math.Abs((180.0-deg)-wanted))<.01,"angle_faces",name);
            else Check(deg>=m.N("min_angle_deg")-.05&&deg<=m.N("max_angle_deg")+.05||
                       (180.0-deg)>=m.N("min_angle_deg")-.05&&(180.0-deg)<=m.N("max_angle_deg")+.05,"limit_angle_faces",name);
        }else if(k=="tangent"){
            bool aCyl=a.ContainsKey("radius"),bCyl=b.ContainsKey("radius");
            if(aCyl!=bCyl){
                var cylFace=aCyl?a:b;var planeFace=aCyl?b:a;
                Check(Math.Abs(cylFace.Vec("axis").Zip(planeFace.Vec("normal"),(i,j)=>i*j).Sum())<1e-6,"tangent_orientation",name);
            }
        }else if(k=="distance"||k=="limit_distance"){
            var normal=a.Vec("normal");var other=b.Vec("normal");
            var delta=b.Vec("witness").Zip(a.Vec("witness"),(i,j)=>i-j).ToArray();
            double dot=normal.Zip(delta,(i,j)=>i*j).Sum();
            double parallel=normal.Zip(other,(i,j)=>i*j).Sum();
            Check(Math.Abs(Math.Abs(parallel)-1)<1e-6,"distance_faces",name);
            if(k=="distance"){
                var lateral=delta.Select((v,i)=>v-dot*normal[i]).ToArray();
                Check(Math.Abs(Math.Abs(dot)-m.N("distance"))<.001&&Math.Sqrt(lateral.Sum(v=>v*v))<.001,"distance_faces",name);
            }else{
                Check(Math.Abs(dot)>=m.N("min_distance")-.005&&Math.Abs(dot)<=m.N("max_distance")+.005,"limit_distance_faces",name);
            }
        }else{
            var vec=a.Vec("axis");
            var dist=b.Vec("center").Zip(a.Vec("center"),(i,j)=>i-j).ToArray();
            double dot=vec.Zip(dist,(i,j)=>i*j).Sum();
            Check(Math.Abs(vec.Zip(b.Vec("axis"),(i,j)=>i*j).Sum())>.999999 &&
                  dist.Zip(vec,(i,j)=>Math.Abs(i-dot*j)).Max()<.001,"axis_mismatch",name);
        }
    }
    static void EdgeSpec(D x,HashSet<string> labels,bool circular){
        Check(labels.Contains(x.S("key")),"unknown_binding",x.S("key"));
        if(circular&&CI.Equals(x.S("entity",""),"face")){
            x.Only("key entity axis center radius inner witness");
            var u=x.Vec("axis");Check(Math.Abs(u.Sum(v=>v*v)-1)<1e-6,"non_unit_axis",x.S("key"));
            var q=x.Vec("witness");var p=x.Vec("center");
            var d=q.Zip(p,(i,j)=>i-j).ToArray();double dot=d.Zip(u,(i,j)=>i*j).Sum();
            Check(x.N("radius")>0&&Math.Abs(Math.Sqrt(Math.Max(0,d.Sum(k=>k*k)-dot*dot))-x.N("radius"))<.001,
                "wrong_radius","圆柱面上的校验点不符合轴线或半径 "+x.S("key"));
            Check(x.ContainsKey("inner"),"missing_side","明确孔或轴 "+x.S("key"));x.B("inner");
            return;
        }
        if(circular&&CI.Equals(x.S("entity"),"sketch_segment")){
            x.Only("key entity feature segment_id radius");
            Check(!String.IsNullOrWhiteSpace(x.S("feature")),"sketch_feature",x.S("key"));
            Check(x.Arr("segment_id").Length>0,"sketch_segment_id",x.S("key"));
            Check(x.N("radius")>0,"edge_radius",x.S("key"));
            return;
        }
        x.Only(circular?"key entity center axis radius witness":"key entity line_origin line_direction witness");
        Check(x.S("entity")=="edge","entity_type",x.S("key"));
        if(circular){
            var a=x.Vec("axis");Check(Math.Abs(a.Sum(v=>v*v)-1)<1e-6,"non_unit_axis",x.S("key"));
            Check(x.N("radius")>0,"edge_radius",x.S("key"));x.Vec("center");x.Vec("witness");
        }else{
            var a=x.Vec("line_direction");Check(Math.Abs(a.Sum(v=>v*v)-1)<1e-6,"non_unit_axis",x.S("key"));
            x.Vec("line_origin");x.Vec("witness");
        }
    }
}
}
