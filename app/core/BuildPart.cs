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
    static void CheckCircles(object[] circs,string file,string title){
        var parsed=new List<double[]>();
        foreach(var a in circs){
            var v=Numbers(a);Check(v.Length==3&&v[2]>0,"bad_circle",file);
            parsed.Add(v);
        }
        for(int i=0;i<parsed.Count;i++){
            double r1=parsed[i][2]*0.5;
            for(int j=i+1;j<parsed.Count;j++){
                double r2=parsed[j][2]*0.5;
                double dx=parsed[i][0]-parsed[j][0],dy=parsed[i][1]-parsed[j][1];
                double dist=Math.Sqrt(dx*dx+dy*dy);
                bool intersecting=dist<r1+r2-1e-6&&dist>Math.Abs(r1-r2)+1e-6;
                bool duplicate=dist<=1e-6&&Math.Abs(r1-r2)<=1e-6;
                Check(!intersecting&&!duplicate,"overlapping_circles",
                    file+" "+title+" 草图内两圆相交或重合（请拆分为两步特征或改用 contours）");
            }
        }
    }
    // Build a verified reference-derived part or a new part from a checked template.
    static void BuildPlan(D s,HashSet<string> files,SortedDictionary<string,string> inputs){
        s.Only("op file config reference reference_sha256 origin template template_sha256 database material features copy expect trials");
        string reference=s.S("reference","");
        if(!String.IsNullOrWhiteSpace(reference))reference=Base(reference);
        string file=Base(s.S("file"));
        bool hasReference=!String.IsNullOrWhiteSpace(reference);
        if(hasReference)Check(inputs.ContainsKey(reference)&&CI.Equals(inputs[reference],s.S("reference_sha256")),"wrong_reference",reference);
        Check(file.EndsWith(".sldprt",StringComparison.OrdinalIgnoreCase)&&(!hasReference||reference.EndsWith(".sldprt",StringComparison.OrdinalIgnoreCase))&&
            Cad(file)&&!files.Contains(file),"output_conflict",file);
        s.S("config");s.S("database");s.S("material");s.S("origin");
        var expected=s.Obj("expect");
        Shape(expected);
        var trials=s.Items("trials",true);
        Changes(trials,true);
        if(hasReference){
            Check(trials.Length>0&&new[]{"bodies","box","volume","sketches","dimensions","cylinders","kg"}.All(expected.ContainsKey),
                "need_reference_checks","请给出来源测量和改参对照");}
        var features=s.Items("features");
        if(s.B("copy")){Check(hasReference,"copy_requires_reference",file);Check(features.Length==0,"copy_must_match",file);}
        else{
            string template=s.S("template");
            Check(Path.IsPathRooted(template)&&template.EndsWith(".prtdot",StringComparison.OrdinalIgnoreCase)&&File.Exists(template)
                &&CI.Equals(s.S("template_sha256"),FileHash(template)),"template_mismatch",template);
            var profileCount=features.Sum(f=>{
                string kind=f.S("kind",f.B("revolve",false)?(f.B("cut",false)?"revolve_cut":"revolve"):(f.B("cut",false)?"cut":"boss"));
                if(kind=="counterbore")return 2;
                if(kind=="loft")return f.Items("sections").Length;
                if(kind=="boss"||kind=="cut"||kind=="revolve"||kind=="revolve_cut"||kind=="polygon_cut"||kind=="countersink"||kind=="helix_sweep"||kind=="pipe_sweep")return 1;
                return 0;
            });
            Check(features.Length>0&&features.Length<=200&&profileCount==expected.I("sketches"),"feature_count",file);
            var names=new HashSet<string>(CI);
            foreach(var f in features){
                f.Only("axis lo hi pos polygons circles slots contours title cut revolve centerline kind radius distance angle_deg edges edge_points all_edges face_edges count pattern_angle_deg equal_spacing axis_name seed tilt_axis tilt_angle_deg spacing reverse axis2 count2 spacing2 reverse2 plane offset_mm seeds mirror_body thickness outward open_faces face_pos dir centers bore_d bore_depth cbore_d cbore_depth csink_d csink_angle_deg coil_diameter wire_diameter pitch revolutions clockwise start_angle_deg sections thin_thickness diameter wall_thickness path");
                string kind=f.S("kind",f.B("revolve",false)?(f.B("cut",false)?"revolve_cut":"revolve"):(f.B("cut",false)?"cut":"boss"));
                Check(new[]{"boss","cut","polygon_cut","revolve","revolve_cut","fillet","chamfer","circular_pattern","linear_pattern","mirror","shell","counterbore","countersink","helix_sweep","loft","pipe_sweep"}.Contains(kind)&&names.Add(f.S("title")),"feature_fields",file);
                if(kind=="fillet"||kind=="chamfer"){
                    Check(f.N(kind=="fillet"?"radius":"distance")>0,"feature_size",file);
                    var fe=f.Items("face_edges",true);
                    foreach(var spec in fe){
                        spec.Only("normal witness");
                        var n=spec.Vec("normal");Check(Math.Abs(n.Sum(v=>v*v)-1)<1e-6,"non_unit_normal",file);
                        spec.Vec("witness");
                    }
                    Check(f.B("all_edges",false)||f.Arr("edge_points",true).Length>0||fe.Length>0,"missing_edges",file);
                    continue;
                }
                if(kind=="loft"){
                    Check(new[]{"x","y","z"}.Contains(f.S("axis")),"loft_axis",file);
                    if(f.ContainsKey("thin_thickness"))Check(f.N("thin_thickness")>0,"loft_thin",file);
                    var secs=f.Items("sections");
                    Check(secs.Length>=2&&secs.Length<=50,"loft_sections",file);
                    foreach(var sec in secs){
                        sec.Only("pos polygons circles slots contours");
                        sec.N("pos");
                        var scircs=sec.Arr("circles",true);
                        CheckCircles(scircs,file,f.S("title"));
                        Check(sec.Arr("polygons",true).Length+scircs.Length+sec.Items("slots",true).Length+sec.Items("contours",true).Length>0,"no_profile",file);
                    }
                    continue;
                }
                if(kind=="pipe_sweep"){
                    Check(new[]{"x","y","z"}.Contains(f.S("axis","z")),"sweep_axis",file);
                    f.N("pos",0);
                    double diam=f.N("diameter");Check(diam>0,"sweep_diameter",file);
                    if(f.ContainsKey("wall_thickness")){double wt=f.N("wall_thickness");Check(wt>0&&wt<diam/2.0,"sweep_wall",file);}
                    var pathObj=f.Obj("path");
                    pathObj.Only("start segments");
                    pathObj.Vec("start",2);
                    var segs=pathObj.Items("segments");
                    Check(segs.Length>=1,"sweep_path",file);
                    foreach(var seg in segs){
                        string stype=seg.S("type");
                        Check(stype=="line"||stype=="arc","bad_contour_segment",file);
                        if(stype=="line"){seg.Only("type to");seg.Vec("to",2);}
                        else{seg.Only("type to center ccw");seg.Vec("to",2);seg.Vec("center",2);seg.B("ccw",true);}
                    }
                    continue;
                }
                if(kind=="circular_pattern"){
                    Check(f.I("count")>=2&&f.I("count")<=1000&&f.N("pattern_angle_deg",360)>0,"pattern_fields",file);
                    Check(f.S("axis_name","")!=""||new[]{"x","y","z"}.Contains(f.S("axis","z")),"pattern_axis",file);
                    continue;
                }
                if(kind=="linear_pattern"){
                    Check(new[]{"x","y","z"}.Contains(f.S("axis"))&&f.I("count")>=2&&f.I("count")<=1000&&f.N("spacing")>0,"linear_pattern_fields",file);
                    f.B("reverse",false);
                    if(f.ContainsKey("axis2")||f.ContainsKey("count2")){
                        Check(new[]{"x","y","z"}.Contains(f.S("axis2"))&&f.S("axis2")!=f.S("axis")&&f.I("count2")>=2&&f.I("count2")<=1000&&f.N("spacing2")>0,"linear_pattern_dir2",file);
                        f.B("reverse2",false);
                    }
                    continue;
                }
                if(kind=="mirror"){
                    Check(new[]{"x","y","z"}.Contains(f.S("plane")),"mirror_plane",file);
                    f.N("offset_mm",0);f.B("mirror_body",false);
                    if(f.ContainsKey("seeds"))Strings(f.Arr("seeds"));
                    continue;
                }
                if(kind=="shell"){
                    Check(f.N("thickness")>0,"shell_thickness",file);f.B("outward",false);
                    foreach(var of in f.Items("open_faces",true)){
                        of.Only("normal witness");
                        var n=of.Vec("normal");Check(Math.Abs(n.Sum(v=>v*v)-1)<1e-6,"non_unit_normal",file);
                        of.Vec("witness");
                    }
                    continue;
                }
                if(kind=="counterbore"||kind=="countersink"){
                    Check(new[]{"x","y","z"}.Contains(f.S("axis")),"hole_axis",file);
                    f.N("face_pos");
                    int dir=f.I("dir",-1);Check(dir==1||dir==-1,"hole_dir",file);
                    var ctrs=f.Arr("centers").Select(Numbers).ToArray();
                    Check(ctrs.Length>0&&ctrs.All(pt=>pt.Length==2),"hole_centers",file);
                    double bd=f.N("bore_d"),bdep=f.N("bore_depth");
                    Check(bd>0&&bdep>0,"hole_size",file);
                    if(kind=="counterbore"){
                        double cd=f.N("cbore_d"),cdep=f.N("cbore_depth");
                        Check(cd>bd&&cdep>0&&cdep<bdep,"cbore_size",file);
                    }else{
                        double cd=f.N("csink_d"),ang=f.N("csink_angle_deg",90);
                        Check(cd>bd&&ang>10&&ang<175,"csink_size",file);
                    }
                    continue;
                }
                if(kind=="helix_sweep"){
                    Check(new[]{"x","y","z"}.Contains(f.S("axis","z")),"helix_axis",file);
                    f.N("lo",0);f.B("clockwise",true);f.N("start_angle_deg",0);
                    double cd=f.N("coil_diameter"),wd=f.N("wire_diameter"),pitch=f.N("pitch"),rev=f.N("revolutions");
                    Check(cd>wd&&wd>0&&pitch>wd&&rev>0&&rev<=500,"helix_params",file);
                    continue;
                }
                Check(new[]{"x","y","z"}.Contains(f.S("axis")),"feature_fields",file);
                if(f.ContainsKey("tilt_axis")||f.ContainsKey("tilt_angle_deg")){
                    string ta=f.S("tilt_axis");
                    double deg=f.N("tilt_angle_deg");
                    Check(new[]{"x","y","z"}.Contains(ta)&&ta!=f.S("axis")&&Math.Abs(deg)>1e-4&&Math.Abs(deg)<180,"bad_tilt",file);
                }
                Check(f.N("hi")>f.N("lo")&&Math.Max(Math.Abs(f.N("lo")),Math.Abs(f.N("hi")))<1e6,"feature_depth",file);
                bool revolve=kind=="revolve"||kind=="revolve_cut";
                if(revolve){
                    var line=f.Vec("centerline",2);
                    Check(line[1]>line[0]&&f.S("axis")=="z"&&f.N("lo")+f.N("hi")==0,"bad_revolve",file);
                }else Check(!f.ContainsKey("centerline"),"unneeded_centerline",file);
                var polys=f.Arr("polygons",true);
                var circs=f.Arr("circles",true);
                var slots=f.Items("slots",true);
                var contours=f.Items("contours",true);
                Check(polys.Length+circs.Length+slots.Length+contours.Length>0,"no_profile",file);
                foreach(var polygon in polys){
                    var pts=Values(polygon).Select(Numbers).ToArray();
                    Check(pts.Length>=3&&pts.Length<=1000&&pts.All(pt=>pt.Length==2)&&
                        !pts.Where((pt,i)=>pt.SequenceEqual(pts[(i+1)%pts.Length])).Any(),"bad_profile",file);
                }
                CheckCircles(circs,file,f.S("title"));
                foreach(var sl in slots){
                    string skind=sl.S("kind","straight");
                    Check(skind=="straight"||skind=="arc","bad_slot",file);
                    if(skind=="straight"){
                        sl.Only("kind p1 p2 width");
                        var p1=sl.Vec("p1",2);var p2=sl.Vec("p2",2);
                        double dx=p2[0]-p1[0],dy=p2[1]-p1[1];
                        Check(sl.N("width")>0&&Math.Sqrt(dx*dx+dy*dy)>1e-4,"bad_slot",file);
                    }else{
                        sl.Only("kind center radius start_deg end_deg width");
                        sl.Vec("center",2);
                        double rad=sl.N("radius"),w=sl.N("width"),a1=sl.N("start_deg"),a2=sl.N("end_deg");
                        Check(w>0&&rad>w/2+1e-3&&a2>a1&&a2-a1<350,"bad_arc_slot",file);
                    }
                }
                foreach(var ct in contours){
                    ct.Only("start segments");
                    ct.Vec("start",2);
                    var segs=ct.Items("segments");
                    Check(segs.Length>=2,"bad_contour",file);
                    foreach(var seg in segs){
                        string stype=seg.S("type");
                        Check(stype=="line"||stype=="arc","bad_contour_segment",file);
                        if(stype=="line"){seg.Only("type to");seg.Vec("to",2);}
                        else{seg.Only("type to center ccw");seg.Vec("to",2);seg.Vec("center",2);seg.B("ccw",true);}
                    }
                }
            }
            string firstKind=features[0].S("kind",features[0].B("revolve",false)?(features[0].B("cut",false)?"revolve_cut":"revolve"):(features[0].B("cut",false)?"cut":"boss"));
            Check(firstKind=="boss"||firstKind=="revolve"||firstKind=="helix_sweep"||firstKind=="loft"||firstKind=="pipe_sweep","cut_without_body",file);
        }
        files.Add(file);
    }
}
public sealed partial class Batch {
    static void RequireMaterial(IModelDoc2 doc,D s){
        string db="";
        string name=((IPartDoc)doc).GetMaterialPropertyName2(s.S("config"),out db);
        Check(name==s.S("material")&&CI.Equals(Path.GetFileNameWithoutExtension(db),s.S("database")),
            "material_mismatch",s.S("file")+" 实际 "+db+" / "+name);
    }
    // SW 32.5 sets UserControl and Visible during NewDocument even for an invisible document.
    // Never clear a preexisting takeover flag. Only reclaim immediately after that synchronous call,
    // with no interactive input, no other docs and the untouched blank as the sole returned document.
    void CheckBlank(IModelDoc2 doc,string cfg,uint input){
        Check(Sw.GetProcessID()==C.Pid&&doc is IPartDoc&&Sw.GetDocumentCount()==1&&String.IsNullOrEmpty(doc.GetPathName())
            &&!doc.GetSaveFlag()&&doc.GetConfigurationCount()==1&&Active(doc)==cfg,"bad_template","预期唯一的未编辑空白零件");
        var sole=(IModelDoc2)Values(Sw.GetDocuments()).Single();
        Check(sole.GetTitle()==doc.GetTitle()&&String.IsNullOrEmpty(sole.GetPathName())&&!sole.GetSaveFlag()
            &&Values(((IPartDoc)doc).GetBodies2(0,false)).Length==0,"blank_changed","空白模板已有内容或活动文件切换");
        var active=Sw.ActiveDoc as IModelDoc2;
        Check(active!=null&&active.GetTitle()==doc.GetTitle()&&!active.GetSaveFlag()&&String.IsNullOrEmpty(active.GetPathName()),
            "inactive_blank","自动化新建零件未激活");
        bool flag=Sw.UserControl;
        bool pristine=InputTime()==input;
        var frame=(IFrame)Sw.Frame();
        IntPtr handle=new IntPtr(frame.GetHWndx64());
        bool hidden=handle!=IntPtr.Zero&&frame.KeepInvisible&&!Sw.Visible&&!IsWindowVisible(handle);
        bool bgFrame=AllowFrame&&!IsSwForeground(C.Pid);
        C.Report("build_part.created",new{visible=Sw.Visible,control=flag,active=true,docs=1,input_unchanged=pristine,hidden,bg_frame=bgFrame});
        if(flag){
            Check(((pristine&&InputTime()==input)||(hidden&&!IsWindowVisible(handle)&&!Sw.Visible)||bgFrame)&&Sw.GetProcessID()==C.Pid&&!doc.GetSaveFlag()&&Sw.GetDocumentCount()==1,
                "taken_over","创建空白件期间有交互，未更改控制权");
            Sw.UserControl=false;
        }
        Guard();
    }
    object BuildPart(D s){
        C.CancelPoint();Guard();
        string target=C.FileOf(s.S("file"));
        string source=String.IsNullOrWhiteSpace(s.S("reference",""))?null:C.FileOf(s.S("reference"));
        PartState baseline=null;
        if(source!=null){
            Check(!File.Exists(target)&&CI.Equals(FileHash(source),s.S("reference_sha256")),"invalid_reference",source);
            var refDoc=Open(new D{{"file",s.S("reference")},{"config",s.S("config")}},false);
            Check(refDoc.GetConfigurationCount()==1,"multiconfig_reference",source);
            baseline=Snapshot(refDoc);baseline.Expect(s.Obj("expect"));RequireMaterial(refDoc,s);
            C.Report("build_part.reference",new{reference=s.S("reference"),origin=s.S("origin"),baseline.sketches,baseline.dimensions});
            refDoc=null;Close();C.CancelPoint();Guard();
        }else C.Report("build_part.source_free",new{origin=s.S("origin","drawing")});
        Check(Sw.GetDocumentCount()==0&&!File.Exists(target),"output_conflict",target);
        IModelDoc2 doc;
        if(s.B("copy")){
            File.Copy(source,target,false);
            File.SetAttributes(target,FileAttributes.Normal);
            doc=Open(s,true);
        }else{
            string template=s.S("template");
            Check(CI.Equals(FileHash(template),s.S("template_sha256")),"template_mismatch",template);
            C.Report("build_part.new",new{template,output=s.S("file")});
            Guard();
            Check(!Sw.UserControl&&Sw.GetDocumentCount()==0,"taken_over","新建前要求空白自动化会话");
            uint input=InputTime();
            doc=Sw.NewDocument(template,0,0,0) as IModelDoc2;
            CheckBlank(doc,s.S("config"),input);
            Check(!File.Exists(target),"output_conflict",target);
            int result=doc.SaveAs3(target,0,1);
            Check(result==0&&Same(doc.GetPathName(),target),"initial_save",target+" SaveAs3="+result);
            RequireWrite(doc,target);
            var builder=new Profiles(this,doc);
            builder.Build(s.Items("features"));
            RequireWrite(doc,target);
            ((IPartDoc)doc).SetMaterialPropertyName2(s.S("config"),s.S("database"),s.S("material"));
        }
        RequireMaterial(doc,s);
        C.Report("build_part.generated",s.S("file"));
        return Part(s,doc,baseline);
    }
}
}
