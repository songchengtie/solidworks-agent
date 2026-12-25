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
        s.Only("op file config template template_sha256 sheet_scale first_angle font views auto_dimensions bom notes formats out_dir rebuild strip_dxf_watermark");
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
        s.B("strip_dxf_watermark",true);
        if(s.ContainsKey("out_dir")){
            string od=s.S("out_dir");
            Check(Path.IsPathRooted(od),"bad_out_dir","out_dir 必须为绝对路径");
        }
        var formats=s.ContainsKey("formats")?Strings(s.Arr("formats")):new[]{"slddrw","pdf"};
        Check(formats.Length>0,"empty_formats","formats 不能为空");
        foreach(var fmt in formats)Check(SheetFormats.Contains(fmt,CI),"bad_format",fmt);
        bool isAsm=s.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase);
        var viewNames=new HashSet<string>(CI);
        foreach(var v in s.Items("views",true)){
            v.Only("name kind view parent x_mm y_mm scale p1_mm p2_mm label exclude_parts display_mode");
            Check(viewNames.Add(v.S("name")),"duplicate_view",v.S("name"));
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
                v.Vec("p1_mm",2);v.Vec("p2_mm",2);v.S("label","A");
                if(v.ContainsKey("exclude_parts"))Strings(v.Arr("exclude_parts"));
            }
        }
        if(s.ContainsKey("bom")){
            Check(isAsm,"bom_require_assembly","明细栏仅支持装配工程图");
            var b=s.Obj("bom");
            b.Only("enabled view x_mm y_mm top_only template auto_balloons");
            b.B("enabled",true);b.S("view","");b.N("x_mm",410);b.N("y_mm",62);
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
            var protectedPaths=new List<string>();
            foreach(IModelDoc2 md in Values(Sw.GetDocuments())){
                string mp=md.GetPathName();
                if(!String.IsNullOrEmpty(mp)&&UnderDir(mp,C.Work)&&File.Exists(mp)){
                    var attr=File.GetAttributes(mp);
                    if((attr&FileAttributes.ReadOnly)==0){
                        File.SetAttributes(mp,attr|FileAttributes.ReadOnly);
                        protectedPaths.Add(mp);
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
                foreach(var mp in protectedPaths)try{File.SetAttributes(mp,FileAttributes.Normal);}catch{}
            }
            Check(ok&&File.Exists(tmp)&&new FileInfo(tmp).Length>0,"drawing_export_failed",targetName+" ok="+ok+" err="+err+" warn="+warn);
            if(CI.Equals(ext,".dxf")&&stripDxf)stripped=StripDxfTextEntities(tmp);
            string jobFile=Path.Combine(exportDir,targetName);
            File.Copy(tmp,jobFile,true);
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
    static void CountViewEdges(IView vw,out int edgeCount,out int polyEdges,out int visEdges){
        polyEdges=0;visEdges=0;
        try{
            object polyData=null;
            var edgesObj=vw.GetPolylines7(1,out polyData);
            polyEdges=Values(edgesObj).Length;
            if(polyEdges==0){
                int pts=Values(polyData).Length;
                if(pts>=6)polyEdges=pts/6;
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
        bool autoDims=spec.ContainsKey("auto_dimensions")?spec.B("auto_dimensions"):!isAsm;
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
            var spMid=Numbers(sheet.GetProperties2());
            if(spMid.Length>=7){
                sheet.SetProperties2((int)spMid[0],(int)spMid[1],sc[0],sc[1],firstAngle,spMid[5],spMid[6],true);
            }
            sheet.SetScale(sc[0],sc[1],true,true);
            foreach(var vo in viewOrder){
                var vw=vo.Item3;var vs=vo.Item5;string vkind=vo.Item2;
                if(vs.ContainsKey("scale")){
                    var sv=vs.Vec("scale",2);
                    try{vw.UseSheetScale=0;}catch{}
                    vw.ScaleRatio=new[]{sv[0],sv[1]};
                }else if(vkind=="model"&&CI.Equals(vs.S("view",""),"iso")){
                    try{vw.UseSheetScale=0;}catch{}
                    vw.ScaleRatio=new[]{sc[0]*0.75,sc[1]};
                }else{
                    try{vw.UseSheetScale=1;}catch{}
                    var vr=Numbers(vw.ScaleRatio);
                    if(vr.Length<2||Math.Abs(vr[0]/Math.Max(1e-9,vr[1])-sc[0]/sc[1])>1e-4){
                        vw.ScaleRatio=new[]{sc[0],sc[1]};
                    }
                }
            }
            drwDoc.ForceRebuild3(false);
            var spAfter=Numbers(sheet.GetProperties2());
            double[] sheetScaleActual=spAfter.Length>=4?new[]{spAfter[2],spAfter[3]}:sc;
            int insertedDims=0;
            if(autoDims){
                try{
                    // swImportModelItemsFromEntireModel=0, swInsertDimensionsMarkedForDrawing=32776
                    var annObj=drw.InsertModelAnnotations3(0,32776,true,true,false,false);
                    insertedDims=Values(annObj).Length;
                }catch{}
            }

            D bomReport=null;
            if(isAsm&&spec.ContainsKey("bom")){
                var bSpec=spec.Obj("bom");
                if(bSpec.B("enabled",true)){
                    string bViewKey=bSpec.S("view","");
                    IView bView=bViewKey!=""&&createdViews.ContainsKey(bViewKey)?createdViews[bViewKey]:createdViews.Values.First();
                    string bTpl=bSpec.S("template","");
                    if(String.IsNullOrEmpty(bTpl))bTpl=DefaultBomTemplate();
                    Check(!String.IsNullOrEmpty(bTpl)&&File.Exists(bTpl),"missing_bom_template","找不到标准明细栏模板 bom-standard.sldbomtbt");
                    var bomAnn=bView.InsertBomTable4(true,bSpec.N("x_mm",410)/1000.0,bSpec.N("y_mm",62)/1000.0,4,bSpec.B("top_only",true)?1:2,cfg,bTpl,false,1,false) as IBomTableAnnotation;
                    Check(bomAnn!=null,"bom_table_failed","无法插入明细栏");
                    var tbl=(ITableAnnotation)bomAnn;
                    try{
                        if(tbl.ColumnCount>=3){bomAnn.SetColumnCustomProperty(2,"材料");tbl.SetColumnTitle(2,"材料");}
                    }catch{}
                    int balloonCount=0;
                    if(bSpec.B("auto_balloons",true)){
                        try{
                            drwDoc.ForceRebuild3(false);
                            drwDoc.ClearSelection2(true);
                            drwDoc.Extension.SelectByID2(bView.Name,"DRAWINGVIEW",0,0,0,false,0,null,0);
                            var opts=drw.CreateAutoBalloonOptions();
                            opts.Layout=1;opts.ReverseDirection=false;opts.IgnoreMultiple=true;
                            var bRes=drw.AutoBalloon5(opts);
                            balloonCount=Values(bRes).Length;
                        }catch{}
                    }
                    bomReport=new D{{"rows",tbl.RowCount},{"columns",tbl.ColumnCount},{"balloons",balloonCount}};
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

            if(!drw.GetEditSheet())drw.EditSheet();
            drwDoc.ForceRebuild3(false);
            drwDoc.ViewZoomtofit2();
            drwDoc.GraphicsRedraw2();

            // Verify every view has projected HLR/visible edges; if any view has 0 edges in hidden mode,
            // fall back to a non-activating background graphics frame and force high-quality HLR update.
            bool anyEmpty=false;
            foreach(var vo in viewOrder){
                CountViewEdges(vo.Item3,out int ec,out _,out _);
                if(ec<=0){anyEmpty=true;break;}
            }
            if(anyEmpty){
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
                CountViewEdges(vw,out int edgeCount,out int polyEdges,out int visEdges);
                var outline=Numbers(vw.GetOutline());
                bool faceted=false;int actualMode=-1;int useSheet=-1;bool vVis=true;int vSup=-1;
                try{faceted=vw.GetFacettedHlrDisplay();}catch{}
                try{actualMode=vw.GetDisplayMode2();}catch{}
                try{useSheet=vw.UseSheetScale;}catch{}
                try{vVis=vw.GetVisible();}catch{}
                try{vSup=vw.SuppressState;}catch{}
                viewReports.Add(new D{{"name",vname},{"sw_name",vw.Name},{"kind",vkind},
                    {"scale",Numbers(vw.ScaleRatio)},{"use_sheet_scale",useSheet},
                    {"display_mode",actualMode},{"faceted",faceted},{"visible",vVis},{"suppress",vSup},
                    {"edge_count",edgeCount},{"polyline_edges",polyEdges},{"visible_edges",visEdges},
                    {"outline_mm",outline.Length>=4?Times(outline.Take(4).ToArray(),1000):Array.Empty<double>()}});
                Check(edgeCount>0,"empty_drawing_view",vname+" 工程图视图投影边线数为 0");
            }
            spAfter=Numbers(sheet.GetProperties2());
            if(spAfter.Length>=4)sheetScaleActual=new[]{spAfter[2],spAfter[3]};

            var exported=new List<D>();
            foreach(var fmt in formats){
                string low=fmt.ToLowerInvariant();
                string ext=low=="slddrw"?".SLDDRW":low=="pdf"?".PDF":low=="dwg"?".DWG":".DXF";
                C.Report("drawing_sheet.export",new{file=srcFile,format=low});
                exported.Add(ExportDrawingFile(drwDoc,stem,ext,exportDir,copyDir,stripDxf));
            }
            return new D{
                {"file",srcFile},{"config",cfg},{"sheet_mm",new[]{Math.Round(sheetWmm,1),Math.Round(sheetHmm,1)}},
                {"scale",sc},{"sheet_scale_actual",sheetScaleActual},{"first_angle",firstAngle},{"font",font},
                {"views",viewReports},{"auto_dimensions",insertedDims},{"bom",bomReport},{"notes",noteCount},
                {"files",exported}
            };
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
