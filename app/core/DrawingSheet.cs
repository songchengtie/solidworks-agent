using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static readonly string[] SheetFormats={"slddrw","pdf","dwg","dxf"};
    static void DrawingSheetPlan(D s,HashSet<string> files){
        s.Only("op file config template template_sha256 sheet_scale first_angle font views auto_dimensions dimensions bom notes formats out_dir rebuild strip_dxf_watermark count_visible_edges");
        RequireDoc(s,files);
        s.S("config","");
        string rb=s.S("rebuild","auto");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        string tpl=s.S("template");
        Check(Path.IsPathRooted(tpl)&&tpl.EndsWith(".drwdot",StringComparison.OrdinalIgnoreCase)&&File.Exists(tpl),"bad_template",tpl);
        if(s.ContainsKey("template_sha256"))Check(CI.Equals(s.S("template_sha256"),FileHash(tpl)),"template_mismatch",tpl);
        if(s.ContainsKey("sheet_scale")){
            var sc=s.V("sheet_scale");
            if(sc is string str)Check(str=="auto","bad_scale",str);
            else {var v=s.Vec("sheet_scale",2);Check(v[0]>0&&v[1]>0,"bad_scale","scale 必须为正");}
        }
        s.B("first_angle",true);
        s.S("font","仿宋");
        if(s.ContainsKey("auto_dimensions"))s.B("auto_dimensions");
        s.B("count_visible_edges",false);
        s.B("strip_dxf_watermark",true);
        if(s.ContainsKey("out_dir")){
            string od=s.S("out_dir");
            Check(Path.IsPathRooted(od),"bad_out_dir","out_dir 必须为绝对路径");
        }
        var formats=s.ContainsKey("formats")?Strings(s.Arr("formats")):new[]{"slddrw","pdf"};
        Check(formats.Length>0,"empty_formats","formats 不能为空");
        foreach(var fmt in formats)Check(SheetFormats.Contains(fmt,CI),"bad_format",fmt);
        Check(formats.Distinct(CI).Count()==formats.Length,"duplicate_format","工程图导出格式重复");
        bool isAsm=s.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase);
        var viewNames=new HashSet<string>(CI);
        foreach(var v in s.Items("views",true)){
            v.Only("name kind view parent x_mm y_mm scale p1_mm p2_mm label exclude_parts display_mode");
            string viewName=v.S("name");
            Check(!String.IsNullOrWhiteSpace(viewName),"bad_view_name","视图名称不能为空白");
            Check(!viewNames.Contains(viewName),"duplicate_view",viewName);
            string kind=v.S("kind","model");
            Check(new[]{"model","projected","section"}.Contains(kind),"bad_view_kind",kind);
            v.N("x_mm");v.N("y_mm");
            if(v.ContainsKey("scale")){var sv=v.Vec("scale",2);Check(sv[0]>0&&sv[1]>0,"bad_scale",v.S("name"));}
            if(v.ContainsKey("display_mode")){
                string dm=v.S("display_mode").ToLowerInvariant();
                Check(new[]{"hlr","hlv","wireframe","shaded","shaded_edges"}.Contains(dm),"bad_display_mode",dm);
            }
            if(kind=="model")v.S("view","front");
            else if(kind=="projected"){Check(viewNames.Contains(v.S("parent")),"unknown_parent_view",v.S("parent"));}
            else{
                Check(viewNames.Contains(v.S("parent")),"unknown_parent_view",v.S("parent"));
                var p1=v.Vec("p1_mm",2);var p2=v.Vec("p2_mm",2);v.S("label","A");
                Check(!p1.SequenceEqual(p2),"zero_section_line",viewName+" 剖切线两点重合");
                foreach(var pattern in Strings(v.Arr("exclude_parts",true)))
                    Check(!String.IsNullOrWhiteSpace(pattern),"bad_exclusion",viewName+" 排除项不能为空白");
            }
            // Only previously created views may be parents.
            viewNames.Add(viewName);
        }
        if(viewNames.Count==0)viewNames.UnionWith(new[]{"主视","俯视","左视","轴测"});
        if(s.ContainsKey("dimensions")){
            Check(!isAsm&&!s.B("auto_dimensions"),"bad_drawing_dimensions","显式尺寸仅支持零件，不能同时导入模型尺寸");
            DrawingDimensionsPlan(s.Items("dimensions"),viewNames);
        }
        if(s.ContainsKey("bom")){
            Check(isAsm,"bom_require_assembly","明细栏仅支持装配工程图");
            var b=s.Obj("bom");
            b.Only("enabled view x_mm y_mm top_only template auto_balloons use_anchor");
            b.B("use_anchor",true);
            string bomView=b.S("view","");
            Check(!b.B("enabled",true)||bomView==""||viewNames.Contains(bomView),"unknown_bom_view",bomView);
            b.N("x_mm",410);b.N("y_mm",62);
            b.B("top_only",true);b.B("auto_balloons",true);
            if(b.ContainsKey("template")){
                string bt=b.S("template");
                Check(Path.IsPathRooted(bt)&&File.Exists(bt),"bad_bom_template",bt);
            }
        }
        foreach(var n in s.Items("notes",true)){
            n.Only("text x_mm y_mm");n.S("text");n.N("x_mm");n.N("y_mm");
        }
    }
}
public sealed partial class Batch {
    static string DefaultBomTemplate(){
        string swDir=Path.GetDirectoryName(SwExe());
        string cn=Path.Combine(swDir,"lang","chinese-simplified","bom-standard.sldbomtbt");
        if(File.Exists(cn))return cn;
        string en=Path.Combine(swDir,"lang","english","bom-standard.sldbomtbt");
        return File.Exists(en)?en:"";
    }
    static double[] ChooseAutoScale(IModelDoc2 srcDoc,double sheetWmm,double sheetHmm){
        double[] box=null;
        if(srcDoc is IPartDoc pd)box=Numbers(pd.GetPartBox(true));
        else if(srcDoc is IAssemblyDoc asm)box=Numbers(asm.GetBox(0));
        if(box==null||box.Length<6)return new[]{1.0,1.0};
        double spanX=Math.Abs(box[3]-box[0])*1000,spanY=Math.Abs(box[4]-box[1])*1000,spanZ=Math.Abs(box[5]-box[2])*1000;
        double maxSpan=Math.Max(1.0,Math.Max(spanX,Math.Max(spanY,spanZ)));
        double target=Math.Min(sheetWmm*0.30,sheetHmm*0.36);
        double ideal=target/maxSpan;
        double[][] standard={
            new[]{5.0,1.0},new[]{4.0,1.0},new[]{2.0,1.0},new[]{1.0,1.0},
            new[]{1.0,2.0},new[]{1.0,2.5},new[]{1.0,4.0},new[]{1.0,5.0},
            new[]{1.0,10.0},new[]{1.0,20.0},new[]{1.0,50.0}
        };
        foreach(var sc in standard)if(sc[0]/sc[1]<=ideal*1.08)return sc;
        return new[]{1.0,50.0};
    }
    static void ApplyDrawingFont(IModelDoc2 drwDoc,IDrawingDoc drw,string fontName){
        if(String.IsNullOrWhiteSpace(fontName))return;
        var ext=drwDoc.Extension;
        int[] keys={0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,23,24,25,26,46};
        foreach(int k in keys){
            try{
                var tf=ext.GetUserPreferenceTextFormat(k,0) as TextFormat;
                if(tf!=null){tf.TypeFaceName=fontName;ext.SetUserPreferenceTextFormat(k,0,tf);}
            }catch{}
        }
        try{
            var sheetView=drw.GetFirstView() as IView;
            for(var note=sheetView?.GetFirstNote() as INote;note!=null;note=note.GetNext() as INote){
                var ann=note.GetAnnotation() as IAnnotation;
                var tf=ann?.GetTextFormat(0) as TextFormat;
                if(tf!=null){tf.TypeFaceName=fontName;ann.SetTextFormat(0,false,tf);}
            }
        }catch{}
    }
    D ExportDrawingFile(IModelDoc2 drwDoc,string stem,string ext,string exportDir,string copyDir,bool stripDxf){
        string targetName=Base(stem+ext);
        string tmp=Path.Combine(Path.GetTempPath(),"swjob-drw-"+Guid.NewGuid().ToString("N")+ext);
        int err=0,warn=0,stripped=0;
        try{
            var active=Sw.ActiveDoc as IModelDoc2;
            string curPath=drwDoc.GetPathName()??"",actPath=active?.GetPathName()??"";
            if(active==null||active.GetTitle()!=drwDoc.GetTitle()||(curPath!=""&&actPath!=""&&!Same(actPath,curPath))){
                int actErr=0;
                uint actInput=InputTime();
                Sw.ActivateDoc3(drwDoc.GetTitle(),true,0,ref actErr);
                ReclaimControl(actInput,"drawing_sheet.activate");
            }
            bool ok;
            var protectedPaths=new Dictionary<string,FileAttributes>(CI);
            foreach(IModelDoc2 md in Values(Sw.GetDocuments())){
                string mp=md.GetPathName();
                if(!String.IsNullOrEmpty(mp)&&UnderDir(mp,C.Work)&&File.Exists(mp)){
                    var attr=File.GetAttributes(mp);
                    if((attr&FileAttributes.ReadOnly)==0){
                        File.SetAttributes(mp,attr|FileAttributes.ReadOnly);
                        protectedPaths[mp]=attr;
                    }
                }
            }
            try{
                if(CI.Equals(ext,".slddrw")){
                    ok=drwDoc.Extension.SaveAs3(tmp,0,3,null,null,ref err,ref warn); // swSaveAsOptions_Silent | Copy
                }else{
                    ok=drwDoc.Extension.SaveAs3(tmp,0,2,null,null,ref err,ref warn);
                }
            }finally{
                foreach(var item in protectedPaths)File.SetAttributes(item.Key,item.Value);
            }
            Check(ok&&File.Exists(tmp)&&new FileInfo(tmp).Length>0,"drawing_export_failed",targetName+" ok="+ok+" err="+err+" warn="+warn);
            if(CI.Equals(ext,".dxf")&&stripDxf)stripped=StripDxfTextEntities(tmp);
            string jobFile=Path.Combine(exportDir,targetName);
            Check(!File.Exists(jobFile),"duplicate_export",targetName);
            File.Copy(tmp,jobFile,false);
            string digest=FileHash(jobFile);
            long size=new FileInfo(jobFile).Length;
            string copied=null;
            if(!String.IsNullOrEmpty(copyDir)){
                Directory.CreateDirectory(copyDir);
                copied=Path.Combine(copyDir,targetName);
                File.Copy(jobFile,copied,true);
            }
            var row=new D{{"file",targetName},{"format",ext.TrimStart('.').ToLowerInvariant()},{"bytes",size},{"sha256",digest},{"job_path",jobFile},{"out_path",copied},{"errors",err},{"warnings",warn}};
            if(CI.Equals(ext,".dxf")){row["strip_dxf_watermark"]=stripDxf;row["stripped_text_entities"]=stripped;}
            return row;
        }finally{
            if(File.Exists(tmp))try{File.Delete(tmp);}catch{}
        }
    }
    static int MapDrawingDisplayMode(string key){
        switch((key??"hlr").ToLowerInvariant()){
            case "wireframe":return 0;
            case "hlv":return 1;
            case "shaded":return 3;
            case "shaded_edges":return 7;
            default:return 2; // swHIDDEN (HLR)
        }
    }
    internal static string SheetLocation(double[] box,double w,double h){
        if(!(w>0&&h>0)||box==null||box.Length<4||box.Any(x=>double.IsInfinity(x)||double.IsNaN(x))||
           !(box[0]<box[2]&&box[1]<box[3]))return "unknown";
        if(box[2]<=0||box[3]<=0||box[0]>=w||box[1]>=h)return "outside";
        return box[0]<0||box[1]<0||box[2]>w||box[3]>h?"partial":"inside";
    }
    internal static bool SameScale(double[] actual,double[] expected){
        if(actual==null||actual.Length<2||!(actual[0]>0&&actual[1]>0))return false;
        double ratio=actual[0]/actual[1],want=expected[0]/expected[1];
        return want>0&&Math.Abs(ratio/want-1)<=1e-6;
    }
    static double[] CustomViewScale(D spec,double[] scale){
        if(spec.ContainsKey("scale"))return spec.Vec("scale",2);
        if(spec.S("kind","model")=="model"&&CI.Equals(spec.S("view",""),"iso"))return new[]{scale[0]*0.75,scale[1]};
        return null;
    }
    static void CountViewEdges(IView vw,bool countVisible,out int edgeCount,out int polyEdges,out int visEdges){
        polyEdges=0;visEdges=0;
        try{
            object polyData=null;
            var edgesObj=vw.GetPolylines7(1,out polyData);
            // Raw coordinates are variable-length records, not six values per
            // edge. Require returned polyline entries and actual drawing data.
            if(polyData is Array data&&data.Length>0)polyEdges=Values(edgesObj).Length;
            if(polyEdges>0&&!countVisible){
                edgeCount=polyEdges;
                visEdges=-1; // No expensive per-component visibility pass.
                return;
            }
        }catch{}
        try{
            var comps=Values(vw.GetVisibleComponents());
            if(comps.Length>0){
                foreach(IComponent2 c in comps){
                    try{visEdges+=Math.Max(0,vw.GetVisibleEntityCount2((Component2)c,1));}catch{}
                    try{visEdges+=Math.Max(0,vw.GetVisibleEntityCount2((Component2)c,4));}catch{}
                }
            }else{
                try{visEdges+=Math.Max(0,vw.GetVisibleEntityCount2(null,1));}catch{}
                try{visEdges+=Math.Max(0,vw.GetVisibleEntityCount2(null,4));}catch{}
            }
        }catch{}
        edgeCount=Math.Max(polyEdges,visEdges);
    }
    D GenerateDrawingForDoc(IModelDoc2 srcDoc,string srcFile,D spec,string exportDir,string copyDir){
        string tpl=spec.S("template");
        bool firstAngle=spec.B("first_angle",true);
        string font=spec.S("font","仿宋");
        bool isAsm=srcDoc is IAssemblyDoc;
        bool autoDims=spec.ContainsKey("auto_dimensions")?spec.B("auto_dimensions"):!isAsm&&!spec.ContainsKey("dimensions");
        bool stripDxf=spec.B("strip_dxf_watermark",true);
        var formats=spec.ContainsKey("formats")?Strings(spec.Arr("formats")):new[]{"slddrw","pdf"};
        string srcPath=srcDoc.GetPathName();
        string cfg=Active(srcDoc);
        string stem=Path.GetFileNameWithoutExtension(srcFile);

        bool oldVal=Sw.GetUserPreferenceToggle(10);
        IModelDoc2 drwDoc=null;
        bool enteredFrame=false;
        try{
            if(oldVal)Sw.SetUserPreferenceToggle(10,false);
            uint newInput=InputTime();
            drwDoc=Sw.NewDocument(tpl,0,0,0) as IModelDoc2;
            ReclaimControl(newInput,"drawing_sheet.new");
            Check(drwDoc!=null&&drwDoc is IDrawingDoc,"new_drawing","无法从模板新建工程图 "+tpl);
            var drw=(IDrawingDoc)drwDoc;
            // Some GB templates (notably SW2024 gb_a1.drwdot) are saved in Edit Sheet Format mode
            // (GetEditSheet()==false), which hides all drawing views and balloons in PDF/DWG exports.
            if(!drw.GetEditSheet())drw.EditSheet();
            var sheet=drw.GetCurrentSheet() as ISheet;
            Check(sheet!=null,"no_sheet","工程图无活动图纸");
            double sheetW=0,sheetH=0;
            sheet.GetSize(ref sheetW,ref sheetH);
            double sheetWmm=sheetW*1000.0,sheetHmm=sheetH*1000.0;
            Check(sheetW>0&&sheetH>0,"bad_sheet_size",srcFile);
            C.Report("drawing_sheet.setup",new{file=srcFile,sheetWmm,sheetHmm});
            if(spec.ContainsKey("bom")&&spec.Obj("bom").B("enabled",true))
                Check(!BomDefinitelyOutside(spec.Obj("bom"),sheetHmm),"drawing_bom_outside_sheet",
                    "明细栏从指定的右下角向左上展开，完全在图纸之外");

            double[] sc;
            if(!spec.ContainsKey("sheet_scale")||(spec.V("sheet_scale") is string sStr&&sStr=="auto")){
                sc=ChooseAutoScale(srcDoc,sheetWmm,sheetHmm);
            }else{
                sc=spec.Vec("sheet_scale",2);
            }
            var sp=Numbers(sheet.GetProperties2());
            if(sp.Length>=7){
                sheet.SetProperties2((int)sp[0],(int)sp[1],sc[0],sc[1],firstAngle,sp[5],sp[6],true);
            }
            sheet.SetScale(sc[0],sc[1],true,true);
            drwDoc.EditRebuild3();
            ApplyDrawingFont(drwDoc,drw,font);

            var viewSpecs=spec.Items("views",true);
            if(viewSpecs.Length==0){
                // Default GB first-angle 3 views + iso positioned cleanly inside sheet margins
                double xLeft=sheetWmm*0.30,xRight=sheetWmm*0.64,yTop=sheetHmm*0.66,yBot=sheetHmm*0.30;
                viewSpecs=new[]{
                    new D{{"name","主视"},{"kind","model"},{"view","front"},{"x_mm",xLeft},{"y_mm",yTop}},
                    new D{{"name","俯视"},{"kind","projected"},{"parent","主视"},{"x_mm",xLeft},{"y_mm",yBot}},
                    new D{{"name","左视"},{"kind","projected"},{"parent","主视"},{"x_mm",xRight},{"y_mm",yTop}},
                    new D{{"name","轴测"},{"kind","model"},{"view","iso"},{"x_mm",xRight},{"y_mm",yBot}},
                };
            }

            var createdViews=new Dictionary<string,IView>(CI);
            var viewOrder=new List<Tuple<string,string,IView,int,D>>();
            foreach(var vs in viewSpecs){
                C.CancelPoint();
                string vname=vs.S("name"),vkind=vs.S("kind","model");
                C.Report("drawing_sheet.view",new{file=srcFile,vname,vkind});
                double vx=vs.N("x_mm")/1000.0,vy=vs.N("y_mm")/1000.0;
                IView vw=null;
                if(vkind=="model"){
                    string mview=MapNamedView(vs.S("view","front"));
                    vw=drw.CreateDrawViewFromModelView3(srcPath,mview,vx,vy,0) as IView;
                    Check(vw!=null,"create_view_failed",vname+" ("+mview+")");
                    if(!String.IsNullOrEmpty(cfg))try{vw.ReferencedConfiguration=cfg;}catch{}
                }else if(vkind=="projected"){
                    var parentV=createdViews[vs.S("parent")];
                    drwDoc.ClearSelection2(true);
                    Check(drwDoc.Extension.SelectByID2(parentV.Name,"DRAWINGVIEW",0,0,0,false,0,null,0),"select_parent_view",vs.S("parent"));
                    vw=drw.CreateUnfoldedViewAt3(vx,vy,0,false) as IView;
                    Check(vw!=null,"create_projected_view_failed",vname);
                }else if(vkind=="section"){
                    var parentV=createdViews[vs.S("parent")];
                    Check(drw.ActivateView(parentV.Name),"activate_parent_view",vs.S("parent"));
                    var sk=(ISketchManager)drwDoc.SketchManager;
                    var p1=vs.Vec("p1_mm",2);var p2=vs.Vec("p2_mm",2);
                    var seg=sk.CreateLine(p1[0]/1000.0,p1[1]/1000.0,0,p2[0]/1000.0,p2[1]/1000.0,0) as ISketchSegment;
                    Check(seg!=null,"section_line_failed",vname);
                    var excl=new List<object>();
                    var exclPats=Strings(vs.Arr("exclude_parts",true));
                    if(exclPats.Length>0){
                        foreach(IComponent2 c in Values(parentV.GetVisibleComponents())){
                            string bn=Path.GetFileName(c.GetPathName());
                            if(exclPats.Any(pat=>bn.IndexOf(pat,StringComparison.OrdinalIgnoreCase)>=0))excl.Add(new DispatchWrapper(c));
                        }
                    }
                    drwDoc.ClearSelection2(true);
                    Check(seg.Select4(false,null),"select_section_line",vname);
                    vw=drw.CreateSectionViewAt5(vx,vy,0,vs.S("label","A"),0,excl.Count>0?excl.ToArray():null,0) as IView;
                    Check(vw!=null,"create_section_view_failed",vname);
                }
                int dmode=MapDrawingDisplayMode(vs.S("display_mode","hlr"));
                try{vw.SetDisplayMode4(false,dmode,false,true,true);}catch{}
                createdViews[vname]=vw;
                viewOrder.Add(Tuple.Create(vname,vkind,vw,dmode,vs));
            }

            // Re-apply sheet scale AFTER view creation: CreateDrawViewFromModelView3 triggers SW
            // auto-scaling on the first view, which otherwise overwrites sheet_scale and title block "$PRP:SW-Sheet Scale".
            C.Report("drawing_sheet.scale",new{file=srcFile,scale=sc});
            var spMid=Numbers(sheet.GetProperties2());
            if(spMid.Length>=7){
                sheet.SetProperties2((int)spMid[0],(int)spMid[1],sc[0],sc[1],firstAngle,spMid[5],spMid[6],true);
            }
            sheet.SetScale(sc[0],sc[1],true,true);
            foreach(var vo in viewOrder){
                var vw=vo.Item3;var vs=vo.Item5;
                var sv=CustomViewScale(vs,sc);
                if(sv!=null){
                    try{vw.UseSheetScale=0;}catch{}
                    vw.ScaleRatio=new[]{sv[0],sv[1]};
                }else{
                    try{vw.UseSheetScale=1;}catch{}
                    var vr=Numbers(vw.ScaleRatio);
                    if(!SameScale(vr,sc)){
                        vw.ScaleRatio=new[]{sc[0],sc[1]};
                    }
                }
            }
            C.Report("drawing_sheet.rebuild",new{file=srcFile});
            drwDoc.ForceRebuild3(false);
            int insertedDims=0;
            var marks=spec.Items("dimensions",true);
            var placed=PlaceDrawingDimensions(drwDoc,drw,createdViews,marks,sheetW,sheetH);
            if(autoDims){
                try{
                    // swImportModelItemsFromEntireModel=0, swInsertDimensionsMarkedForDrawing=32776
                    var annObj=drw.InsertModelAnnotations3(0,32776,true,true,false,false);
                    insertedDims=Values(annObj).Length;
                }catch{}
            }

            D bomReport=null;
            IBomTableAnnotation bill=null;
            IView billView=null;
            if(isAsm&&spec.ContainsKey("bom")){
                var bSpec=spec.Obj("bom");
                if(bSpec.B("enabled",true)){
                    string bViewKey=bSpec.S("view","");
                    if(bViewKey=="")bViewKey=viewOrder[0].Item1;
                    C.Report("drawing_sheet.bom",new{file=srcFile,view=bViewKey});
                    IView bView=createdViews[bViewKey];
                    string bTpl=bSpec.S("template","");
                    if(String.IsNullOrEmpty(bTpl))bTpl=DefaultBomTemplate();
                    Check(!String.IsNullOrEmpty(bTpl)&&File.Exists(bTpl),"missing_bom_template","找不到标准明细栏模板 bom-standard.sldbomtbt");
                    var bomAnn=bView.InsertBomTable4(UseBomAnchor(bSpec),bSpec.N("x_mm",410)/1000.0,bSpec.N("y_mm",62)/1000.0,4,bSpec.B("top_only",true)?1:2,cfg,bTpl,false,1,false) as IBomTableAnnotation;
                    Check(bomAnn!=null,"bom_table_failed","无法插入明细栏");
                    bill=bomAnn;billView=bView;
                    bomReport=new D{{"view",bViewKey}};
                    var tbl=(ITableAnnotation)bomAnn;
                    try{
                        if(tbl.ColumnCount>=3){bomAnn.SetColumnCustomProperty(2,"材料");tbl.SetColumnTitle(2,"材料");}
                    }catch{}
                    bomReport["balloons"]=0;
                    if(bSpec.B("auto_balloons",true)){
                        try{
                            drwDoc.ForceRebuild3(false);
                            drwDoc.ClearSelection2(true);
                            if(!drwDoc.Extension.SelectByID2(bView.Name,"DRAWINGVIEW",0,0,0,false,0,null,0))
                                throw new InvalidOperationException("未选中明细栏气泡所在视图");
                            var opts=drw.CreateAutoBalloonOptions();
                            opts.Layout=1;opts.ReverseDirection=false;opts.IgnoreMultiple=true;
                            var bRes=drw.AutoBalloon5(opts);
                            bomReport["balloons"]=Values(bRes).Length;
                        }catch(Exception e)when(OptionalRead(e)){
                            bomReport["balloon_error"]=Err(e);bomReport["balloons"]=null;
                        }
                    }
                }
            }

            int noteCount=0;
            foreach(var n in spec.Items("notes",true)){
                drwDoc.ClearSelection2(true);
                var note=drwDoc.InsertNote(n.S("text")) as INote;
                if(note!=null){
                    var ann=note.GetAnnotation() as IAnnotation;
                    ann?.SetPosition2(n.N("x_mm")/1000.0,n.N("y_mm")/1000.0,0);
                    noteCount++;
                }
            }

            C.Report("drawing_sheet.final_rebuild",new{file=srcFile});
            if(!drw.GetEditSheet())drw.EditSheet();
            drwDoc.ForceRebuild3(false);
            if(bomReport!=null){
                C.Report("drawing_sheet.table_bounds",new{file=srcFile});
                VerifyTableBounds(bomReport,bill,spec.Obj("bom"),sheetWmm,sheetHmm);
            }
            drwDoc.ViewZoomtofit2();
            drwDoc.GraphicsRedraw2();

            // Verify every view has projected HLR/visible edges; if any view has 0 edges in hidden mode,
            // fall back to a non-activating background graphics frame and force high-quality HLR update.
            var counts=new Dictionary<string,Tuple<int,int,int>>(CI);
            bool countVisible=spec.B("count_visible_edges",false);
            void MeasureView(string name,IView view){
                C.CancelPoint();
                C.Report("drawing_sheet.edges",new{file=srcFile,view=name});
                CountViewEdges(view,countVisible,out int edges,out int poly,out int visible);
                counts[name]=Tuple.Create(edges,poly,visible);
            }
            bool anyEmpty=false;
            foreach(var vo in viewOrder){
                MeasureView(vo.Item1,vo.Item3);
                if(counts[vo.Item1].Item1<=0){anyEmpty=true;break;}
            }
            if(anyEmpty){
                counts.Clear(); // Graphics retry rebuilds every view.
                C.Report("drawing_sheet.retry_graphics_frame",new{file=srcFile});
                enteredFrame=EnterGraphicsFrame("drawing_sheet_empty_view");
                int actErr=0;
                uint actInput=InputTime();
                drwDoc.Visible=true;
                Sw.ActivateDoc3(drwDoc.GetTitle(),true,0,ref actErr);
                ReclaimControl(actInput,"drawing_sheet.retry_activate");
                var mv=drwDoc.ActiveView as IModelView;
                if(mv!=null){try{mv.FrameState=1;mv.EnableGraphicsUpdate=true;}catch{}}
                foreach(var vo in viewOrder){
                    var vw=vo.Item3;
                    try{if(!vw.IsModelLoaded())vw.LoadModel();}catch{}
                    try{vw.SetDisplayMode4(false,vo.Item4,false,true,true);}catch{}
                    try{vw.UpdateViewDisplayGeometry();}catch{}
                }
                drw.ForceRebuild();
                drwDoc.ForceRebuild3(false);
                drwDoc.ViewZoomtofit2();
                drwDoc.GraphicsRedraw2();
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(200);
                drwDoc.GraphicsRedraw2();
                System.Windows.Forms.Application.DoEvents();
            }

            var viewReports=new List<D>();
            foreach(var vo in viewOrder){
                string vname=vo.Item1,vkind=vo.Item2;var vw=vo.Item3;
                if(!counts.ContainsKey(vname))MeasureView(vname,vw);
                var measured=counts[vname];
                int edgeCount=measured.Item1,polyEdges=measured.Item2,visEdges=measured.Item3;
                var outline=Numbers(vw.GetOutline());
                string location=SheetLocation(outline,sheetW,sheetH);
                Check(edgeCount>0,"empty_drawing_view",vname+" 工程图视图投影边线数为 0");
                Check(location!="unknown","unverified_drawing_outline",vname+" 无法核实工程图视图范围");
                Check(location!="outside","drawing_view_outside_sheet",vname+" 完全位于图纸外，检查视图位置与比例");
                var actualScale=Numbers(vw.ScaleRatio);
                var expectedScale=CustomViewScale(vo.Item5,sc)??sc;
                Check(SameScale(actualScale,expectedScale),"drawing_view_scale",vname+" 视图比例与请求不一致");
                string referenced=vw.ReferencedConfiguration;
                Check(CI.Equals(cfg,referenced),"drawing_view_config",vname+" 引用配置 "+referenced+"，期望 "+cfg);
                bool faceted=false;int actualMode=-1;int useSheet=-1;bool? vVis=null;int vSup=-1;
                try{faceted=vw.GetFacettedHlrDisplay();}catch{}
                try{actualMode=vw.GetDisplayMode2();}catch{}
                try{useSheet=vw.UseSheetScale;}catch{}
                try{vVis=vw.GetVisible();}catch{}
                try{vSup=vw.SuppressState;}catch{}
                Check(vVis!=false,"hidden_drawing_view",vname+" 视图已隐藏");
                if(vo.Item5.ContainsKey("display_mode"))
                    Check(actualMode==vo.Item4,"drawing_view_display",vname+" 显示模式与请求不一致");
                viewReports.Add(new D{{"name",vname},{"sw_name",vw.Name},{"kind",vkind},
                    {"scale",actualScale},{"use_sheet_scale",useSheet},{"config",referenced},{"sheet_location",location},
                    {"display_mode",actualMode},{"faceted",faceted},{"visible",vVis},{"suppress",vSup},
                    {"edge_count",edgeCount},{"polyline_edges",polyEdges},{"visible_edges",visEdges<0?(object)null:visEdges},
                    {"visible_edges_checked",visEdges>=0},
                    {"outline_mm",Times(outline.Take(4).ToArray(),1000)}});
            }
            if(bomReport!=null)
                VerifyDrawingTable(bomReport,bill,billView,spec.Obj("bom"),cfg,sheetWmm,sheetHmm,viewReports);
            var spAfter=Numbers(sheet.GetProperties2());
            Check(spAfter.Length>=5,"unverified_sheet_properties",srcFile);
            var sheetScaleActual=new[]{spAfter[2],spAfter[3]};
            Check(SameScale(sheetScaleActual,sc),"drawing_sheet_scale","图纸比例与请求不一致");
            Check((spAfter[4]!=0)==firstAngle,"drawing_sheet_projection","投影法与请求不一致");

            var checkedDimensions=VerifyDrawingDimensions(createdViews,placed,sheetW,sheetH);
            var exported=new List<D>();
            foreach(var fmt in formats){
                string low=fmt.ToLowerInvariant();
                string ext=low=="slddrw"?".SLDDRW":low=="pdf"?".PDF":low=="dwg"?".DWG":".DXF";
                C.Report("drawing_sheet.export",new{file=srcFile,format=low});
                exported.Add(ExportDrawingFile(drwDoc,stem,ext,exportDir,copyDir,stripDxf));
            }
            var report=new D{
                {"file",srcFile},{"config",cfg},{"sheet_mm",new[]{Math.Round(sheetWmm,1),Math.Round(sheetHmm,1)}},
                {"scale",sc},{"sheet_scale_actual",sheetScaleActual},{"first_angle",firstAngle},{"font",font},
                {"partial_views",viewReports.Where(v=>v.S("sheet_location")=="partial").Select(v=>v.S("name")).ToArray()},
                {"views",viewReports},{"auto_dimensions",insertedDims},{"bom",bomReport},{"notes",noteCount},
                {"files",exported}
            };
            if(marks.Length>0)report["dimensions"]=checkedDimensions;
            return report;
        }finally{
            if(drwDoc!=null){
                try{string t=drwDoc.GetTitle();drwDoc=null;Sw.CloseDoc(t);}catch{}
            }
            if(enteredFrame)ExitGraphicsFrame();
            if(Sw.GetUserPreferenceToggle(10)!=oldVal)try{Sw.SetUserPreferenceToggle(10,oldVal);}catch{}
        }
    }
    object DrawingSheet(D s){
        string file=s.S("file");
        bool isAsm=file.EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase);
        if(isAsm)StoredReferences(file);
        string exportDir=Path.Combine(C.OutputDir,"exports");
        Directory.CreateDirectory(exportDir);
        string copyDir=s.S("out_dir","");
        if(copyDir!=""){
            string fullCopy=Path.GetFullPath(copyDir);
            Check(!fullCopy.StartsWith(C.Work,StringComparison.OrdinalIgnoreCase),"bad_out_dir","out_dir 不能位于工作目录内");
        }
        var doc=OpenReadCached(s,out bool wasRebuilt);
        Check(doc.IsOpenedReadOnly(),"not_readonly",file);
        bool rebuilt=EnsureRebuild(doc,s.S("rebuild","auto"),wasRebuilt);
        if(rebuilt&&s.S("rebuild","auto")=="full")cachedReadRebuilt=true;
        CheckDocs();
        var result=GenerateDrawingForDoc(doc,file,s,exportDir,copyDir);
        CheckDocs();
        string tag="drawing-sheet-"+(C.Index+1);
        C.SaveArtifact(tag,result);
        return new{file,config=result.S("config"),rebuilt,saved=false,views=((List<D>)result["views"]).Count,
            exported=((List<D>)result["files"]).Count,auto_dimensions=result.I("auto_dimensions"),report=tag+".json"};
    }
}
}
