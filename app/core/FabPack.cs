using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void FabPackPlan(D s,HashSet<string> files){
        s.Only("op file config out_dir drawing_template drawing_template_sha256 generate_drawings strip_dxf_watermark bom_csv rebuild include_patterns exclude_patterns max_parts font");
        RequireDoc(s,files);
        Check(s.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase),"fab_require_assembly","fab_pack 需要装配根文档");
        s.S("config","");
        string rb=s.S("rebuild","auto");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        s.B("strip_dxf_watermark",true);
        s.B("bom_csv",true);
        s.S("font","仿宋");
        if(s.ContainsKey("max_parts"))Check(s.I("max_parts")>=1&&s.I("max_parts")<=5000,"bad_max_parts","max_parts 1..5000");
        if(s.ContainsKey("out_dir")){
            string od=s.S("out_dir");
            Check(Path.IsPathRooted(od),"bad_out_dir","out_dir 必须为绝对路径");
        }
        bool genDrw=s.B("generate_drawings",false);
        string dtpl=s.S("drawing_template","");
        if(genDrw){
            Check(!String.IsNullOrEmpty(dtpl)&&Path.IsPathRooted(dtpl)&&dtpl.EndsWith(".drwdot",StringComparison.OrdinalIgnoreCase)&&File.Exists(dtpl),
                "bad_template","generate_drawings=true 需要有效的 GB .drwdot 绝对路径");
            if(s.ContainsKey("drawing_template_sha256"))Check(CI.Equals(s.S("drawing_template_sha256"),FileHash(dtpl)),"template_mismatch",dtpl);
        }
        foreach(string key in new[]{"include_patterns","exclude_patterns"})
            foreach(string pattern in Strings(s.Arr(key,true)))
                Check(!String.IsNullOrWhiteSpace(pattern),"bad_exclusion",key+" 不能含空白匹配项");
    }
}
public sealed partial class Batch {
    static string ClassifyFabCategory(string fileName,string material,out string[] formats,out bool makeDrawing,out string reason){
        string f=fileName??"",m=material??"";
        bool Has(string text,params string[] keys)=>keys.Any(k=>text.IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0);
        if(Has(f,"外购","标件","螺钉","螺丝","螺母","垫圈","垫片","轴承","电机","电调","舵机","电池","插座","包络","销","螺栓","卡簧","联轴器","同步带","弹簧","线束","插头","PCB")){
            formats=Array.Empty<string>();makeDrawing=false;reason="外购/标准件（仅入BOM）";return "外购标件";
        }
        if(Has(f,"碳板","碳纤","CFRP")||Has(m,"碳纤","碳板","CFRP")){
            formats=new[]{"dxf"};makeDrawing=false;reason="碳板按 1:1 去水印 DXF 切割";return "碳板";
        }
        if(Has(f,"玻纤","FR4","电木","亚克力")||Has(m,"玻纤","FR4","亚克力")){
            formats=new[]{"dxf"};makeDrawing=false;reason="玻纤/板件按 1:1 去水印 DXF 切割";return "玻纤板";
        }
        if(Has(f,"打印","3DP")||Has(m,"PLA","PETG","TPU","ABS","PA","打印","尼龙","树脂")){
            formats=new[]{"stl"};makeDrawing=false;reason="3D 打印件按 STL 切片";return "打印件";
        }
        if(Has(f,"钢件","齿圈","齿轮","轴")||Has(m,"45钢","45 钢","钢","不锈钢","304","40Cr","轴承钢")){
            formats=new[]{"step","dxf"};makeDrawing=true;reason="钢件按 STEP + 工程图（含去水印 DXF 备选）";return "钢件";
        }
        if(Has(f,"铝件","CNC")||Has(m,"6061","7075","铝")){
            formats=new[]{"step"};makeDrawing=true;reason="CNC 铝件按 STEP + GB 工程图 PDF";return "铝件";
        }
        formats=new[]{"step"};makeDrawing=false;reason="未显式归类非标件（默认输出 STEP）";return "其他非标";
    }
    static string CsvEscape(string s){
        if(s==null)return "";
        if(s.IndexOfAny(new[]{',','"','\n','\r'})>=0)return "\""+s.Replace("\"","\"\"")+"\"";
        return s;
    }
    object FabPack(D s){
        string file=s.S("file");
        StoredReferences(file);
        string exportRoot=Path.Combine(C.OutputDir,"fab_pack");
        Directory.CreateDirectory(exportRoot);
        string copyRoot=s.S("out_dir","");
        if(copyRoot!=""){
            string fullCopy=Path.GetFullPath(copyRoot);
            Check(!fullCopy.StartsWith(C.Work,StringComparison.OrdinalIgnoreCase),"bad_out_dir","out_dir 不能位于工作目录内");
            Directory.CreateDirectory(fullCopy);
        }
        var doc=OpenReadCached(s,out bool wasRebuilt);
        Check(doc.IsOpenedReadOnly(),"not_readonly",file);
        bool rebuilt=EnsureRebuild(doc,s.S("rebuild","auto"),wasRebuilt);
        if(rebuilt&&s.S("rebuild","auto")=="full")cachedReadRebuilt=true;
        CheckDocs();

        bool genDrw=s.B("generate_drawings",false);
        string dtpl=s.S("drawing_template","");
        bool stripDxf=s.B("strip_dxf_watermark",true);
        string font=s.S("font","仿宋");
        int maxParts=s.I("max_parts",5000);
        var incPats=Strings(s.Arr("include_patterns",true));
        var excPats=Strings(s.Arr("exclude_patterns",true));

        var bom=ReadBom(doc);
        var asm=(IAssemblyDoc)doc;
        // Map unique resolved parts (file|cfg -> IModelDoc2)
        var docMap=new Dictionary<string,IModelDoc2>(CI);
        foreach(IComponent2 c in Values(asm.GetComponents(false))){
            if(c.GetSuppression2()==0)continue;
            var md=c.GetModelDoc2() as IModelDoc2;
            if(md==null||IsAssembly(md))continue;
            string key=Path.GetFileName(c.GetPathName())+"|"+c.ReferencedConfiguration;
            if(!docMap.ContainsKey(key))docMap[key]=md;
        }

        var items=bom.Items("items",true);
        var manifestRows=new List<D>();
        var categoryCounts=new Dictionary<string,int>(CI);
        int processed=0,exportedFiles=0,drawingsCreated=0,errors=0,limited=0;
        var partNames=Plan.PartStems(items);
        for(int itemIndex=0;itemIndex<items.Length;itemIndex++){
            var item=items[itemIndex];
            C.CancelPoint();
            string pf=item.S("file"),pcfg=item.S("config",""),mat=item.S("material","");
            string cat=ClassifyFabCategory(pf,mat,out var fmts,out bool wantDrw,out string reason);
            categoryCounts[cat]=(categoryCounts.TryGetValue(cat,out int prev)?prev:0)+1;
            bool selected=true;
            if(incPats.Length>0&&!incPats.Any(p=>pf.IndexOf(p,StringComparison.OrdinalIgnoreCase)>=0))selected=false;
            if(excPats.Length>0&&excPats.Any(p=>pf.IndexOf(p,StringComparison.OrdinalIgnoreCase)>=0))selected=false;
            var row=new D{
                {"file",pf},{"config",pcfg},{"count",item.I("count")},{"material",mat},
                {"each_kg",item.N("each_kg")},{"total_kg",item.N("total_kg")},{"volume_mm3",item.N("volume_mm3")},
                {"category",cat},{"reason",reason},{"selected",selected},{"exports",new List<D>()}
            };
            manifestRows.Add(row);
            if(!selected||fmts.Length==0&&!(genDrw&&wantDrw))continue;
            if(processed>=maxParts){row["skipped_limit"]=true;limited++;continue;}
            Check(docMap.TryGetValue(pf+"|"+pcfg,out var pdoc),"missing_component",pf+" "+pcfg);
            bool pdocAlive=false;
            try{pdocAlive=!String.IsNullOrEmpty(pdoc.GetPathName());}catch{pdocAlive=false;}
            if(!pdocAlive){
                string pFull=C.FileOf(pf);
                pdoc=Values(Sw.GetDocuments()).Cast<IModelDoc2>().FirstOrDefault(x=>!String.IsNullOrEmpty(x.GetPathName())&&Same(x.GetPathName(),pFull));
                if(pdoc==null){
                    int pe=0,pw=0;
                    uint input=InputTime();
                    pdoc=Sw.OpenDoc6(pFull,1,3,pcfg,ref pe,ref pw) as IModelDoc2;
                    ReclaimControl(input,"fab_pack.open_part");
                    Check(pdoc!=null&&pe==0&&Same(pdoc.GetPathName(),pFull),"open_failed",pf+" err="+pe);
                }
            }
            processed++;

            string catExportDir=Path.Combine(exportRoot,"加工文件",cat);
            Directory.CreateDirectory(catExportDir);
            string catCopyDir=copyRoot==""?"":Path.Combine(copyRoot,"加工文件",cat);
            string pStem=partNames[itemIndex];
            row["output_stem"]=pStem;
            var outList=(List<D>)row["exports"];
            WithPartConfiguration(pdoc,pcfg,()=>{
                foreach(var fmt in fmts){
                    C.Report("fab_pack.export",new{file=pf,config=pcfg,category=cat,format=fmt});
                    string ext=fmt=="step"?".STEP":fmt=="stl"?".STL":".DXF";
                    try{
                        outList.Add(ExportSingleFile(pdoc,pStem,ext,catExportDir,catCopyDir,stripDxf));
                        exportedFiles++;
                    }catch(Exception ex)when(!(ex is JobError stop&&stop.Code=="cancelled")){
                        errors++;
                        outList.Add(new D{{"format",fmt},{"error",Err(ex)}});
                    }
                }
                if(genDrw&&wantDrw){
                    C.Report("fab_pack.drawing",new{file=pf,category=cat});
                    string drwExportDir=Path.Combine(exportRoot,"工程图");
                    Directory.CreateDirectory(drwExportDir);
                    var drwSpec=new D{
                        {"template",dtpl},{"sheet_scale","auto"},{"first_angle",true},
                        {"font",font},{"auto_dimensions",true},{"strip_dxf_watermark",stripDxf},
                        {"formats",new object[]{"slddrw","pdf"}}
                    };
                    try{
                        var drwRes=GenerateDrawingForDoc(pdoc,pf,drwSpec,drwExportDir,copyRoot==""?"":Path.Combine(copyRoot,"工程图"));
                        drawingsCreated++;
                        var drwFiles=(List<D>)drwRes["files"];
                        foreach(var df in drwFiles){
                            outList.Add(df);
                            exportedFiles++;
                            // Also mirror PDF into 加工文件/<cat>/ per team standard
                            if(CI.Equals(df.S("format",""),"pdf")){
                                string srcPdf=df.S("job_path");
                                string catPdf=Path.Combine(catExportDir,Base(pStem+".PDF"));
                                File.Copy(srcPdf,catPdf,true);
                                if(!String.IsNullOrEmpty(catCopyDir)){
                                    Directory.CreateDirectory(catCopyDir);
                                    File.Copy(srcPdf,Path.Combine(catCopyDir,Base(pStem+".PDF")),true);
                                }
                            }
                        }
                        row["drawing"]=new D{{"scale",drwRes["scale"]},{"views",((List<D>)drwRes["views"]).Count},{"auto_dimensions",drwRes["auto_dimensions"]}};
                    }catch(Exception ex)when(!(ex is JobError stop&&stop.Code=="cancelled")){
                        errors++;
                        row["drawing_error"]=Err(ex);
                    }
                }
            });
        }

        // Write BOM CSV (UTF-8 with BOM for Excel compatibility)
        string csvPath=null,csvOutPath=null;
        if(s.B("bom_csv",true)){
            var sb=new StringBuilder();
            sb.AppendLine("序号,文件名,配置,数量,类别,材料,单重(g),总重(g),加工依据,导出文件数");
            for(int i=0;i<manifestRows.Count;i++){
                var r=manifestRows[i];
                sb.AppendLine(String.Join(",",
                    (i+1).ToString(),
                    CsvEscape(r.S("file")),
                    CsvEscape(r.S("config","")),
                    r.I("count").ToString(),
                    CsvEscape(r.S("category")),
                    CsvEscape(r.S("material","")),
                    (r.N("each_kg")*1000.0).ToString("F2",System.Globalization.CultureInfo.InvariantCulture),
                    (r.N("total_kg")*1000.0).ToString("F2",System.Globalization.CultureInfo.InvariantCulture),
                    CsvEscape(r.S("reason")),
                    ((List<D>)r["exports"]).Count(x=>!x.ContainsKey("error")).ToString()));
            }
            var utf8Bom=new UTF8Encoding(true);
            csvPath=Path.Combine(exportRoot,"加工BOM汇总.csv");
            File.WriteAllText(csvPath,sb.ToString(),utf8Bom);
            if(copyRoot!=""){
                csvOutPath=Path.Combine(copyRoot,"加工BOM汇总.csv");
                File.WriteAllText(csvOutPath,sb.ToString(),utf8Bom);
            }
        }
        var summaryObj=new D{
            {"file",file},{"config",Active(doc)},{"rebuilt",rebuilt},{"saved",false},
            {"out_dir",copyRoot},{"unique_parts",items.Length},{"processed_parts",processed},
            {"exported_files",exportedFiles},{"drawings_created",drawingsCreated},
            {"complete",errors==0&&limited==0},{"errors",errors},{"skipped_limit",limited},
            {"categories",categoryCounts},{"total_kg",bom.N("total_kg")},
            {"bom_csv",csvOutPath??csvPath},{"items",manifestRows}
        };
        if(copyRoot!="")Write(Path.Combine(copyRoot,"fab_manifest.json"),summaryObj);
        CheckDocs();
        string tag="fab-pack-"+(C.Index+1);
        C.SaveArtifact(tag,summaryObj);
        Check(errors==0,"incomplete_fab_pack","加工包有 "+errors+" 项导出失败，见 "+tag+".json");
        return new{file,config=Active(doc),rebuilt,saved=false,unique_parts=items.Length,processed_parts=processed,
            complete=limited==0,skipped_limit=limited,
            exported_files=exportedFiles,drawings_created=drawingsCreated,categories=categoryCounts,
            total_kg=bom.N("total_kg"),report=tag+".json"};
    }
}
}
