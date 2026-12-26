using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static readonly string[] ExportFormats={"step","stl","dxf","pdf","mass","bom"};
    static void ExportPlan(D s,HashSet<string> files){
        s.Only("op file config out_dir formats views parts rebuild strip_dxf_watermark");
        RequireDoc(s,files);
        s.S("config","");
        string rb=s.S("rebuild","auto");Check(rb=="full"||rb=="auto"||rb=="none","bad_rebuild",rb);
        s.B("strip_dxf_watermark",true);
        if(s.ContainsKey("out_dir")){
            string outDir=s.S("out_dir");
            Check(Path.IsPathRooted(outDir),"bad_out_dir","out_dir 必须为绝对路径");
        }
        var formats=Strings(s.Arr("formats",true));
        foreach(var fmt in formats)Check(ExportFormats.Contains(fmt,CI),"bad_format",fmt);
        Check(formats.Distinct(CI).Count()==formats.Length,"duplicate_format","导出格式重复");
        var views=s.Items("views",true);
        var viewNames=new HashSet<string>(CI);
        foreach(var v in views){
            v.Only("name view hide section edges");
            Check(viewNames.Add(v.S("name")),"duplicate_view",v.S("name"));
            Base(v.S("name")+".png");
            v.S("view","iso");
            foreach(string name in Strings(v.Arr("hide",true)))
                Check(!String.IsNullOrWhiteSpace(name),"bad_exclusion","隐藏项不能为空白");
            if(v.ContainsKey("edges"))v.B("edges");
            if(v.ContainsKey("section")){
                var sec=v.Obj("section");
                sec.Only("plane offset_mm reverse graphics_only cap");
                sec.S("plane");sec.N("offset_mm",0);sec.B("reverse",false);sec.B("graphics_only",false);sec.B("cap",true);
            }
        }
        var partItems=s.Items("parts",true);
        bool isAsm=s.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase);
        Check(partItems.Length==0||isAsm,"parts_require_assembly","parts 仅支持装配根文档");
        Check(!formats.Contains("bom",CI)||isAsm,"bom_require_assembly","bom 仅支持装配根文档");
        var partKeys=new HashSet<string>(CI);
        foreach(var p in partItems){
            p.Only("file config formats");
            RequireDoc(p,files);p.S("config","");
            Check(CI.Equals(Path.GetExtension(p.S("file")),".sldprt"),"expected_part",p.S("file"));
            Check(partKeys.Add(RelPath(p.S("file"))+"|"+p.S("config","")),"duplicate_export_part","请合并同一零件配置的导出格式");
            var pfmts=Strings(p.Arr("formats"));
            Check(pfmts.Length>0,"empty_formats",p.S("file"));
            foreach(var fmt in pfmts)Check(new[]{"step","stl","dxf","mass"}.Contains(fmt,CI),"bad_format",fmt);
            Check(pfmts.Distinct(CI).Count()==pfmts.Length,"duplicate_format",p.S("file"));
        }
        Check(formats.Length>0||views.Length>0||partItems.Length>0,"empty_export","export 至少需要 formats、views 或 parts 之一");
    }
    // Keep existing filenames for unambiguous parts. Allocate the remaining
    // stems in a stable order without interpreting a configuration as a path.
    internal static string[] PartStems(D[] parts,string rootStem=""){
        var names=parts.Select(p=>Path.GetFileNameWithoutExtension(p.S("file"))).ToArray();
        var used=new HashSet<string>(names,CI){rootStem};
        foreach(var group in Enumerable.Range(0,parts.Length).GroupBy(i=>names[i],CI)){
            if(group.Count()==1&&!CI.Equals(group.Key,rootStem))continue;
            int number=0;
            foreach(int i in group.OrderBy(j=>parts[j].S("file"),CI).ThenBy(j=>parts[j].S("config",""),CI)){
                string stem;
                do{stem=names[i]+"__part"+(++number).ToString("D2");}while(!used.Add(stem));
                names[i]=stem;
            }
        }
        return names;
    }
    void ReserveExports(D step,HashSet<string> outputs){
        var op=step.S("op");
        string dir=step.S("out_dir","");
        if(dir!=""){
            dir=Path.GetFullPath(dir);
            Check(!UnderDir(Path.Combine(dir,"output"),Path.Combine(Home,"jobs")),
                  "private_output","out_dir 不能指向任务证据目录");
        }
        void Reserve(string name,bool artifact=true){
            if(artifact)Check(outputs.Add("exports/"+name),"duplicate_export","任务内导出名称重复 "+name);
            if(dir=="")return;
            string path=Path.Combine(dir,name);
            Check(!Cad(name)||!UnderDir(path,Source),"source_output","CAD 导出目录必须位于输入目录之外 "+name);
            Check(outputs.Add(path),"duplicate_export","外部导出名称重复 "+name);
        }
        if(op=="fab_pack"){
            Check(outputs.Add("fab_pack/"),"duplicate_export","同一任务只能有一份加工包");
            if(dir!=""){
                foreach(var sub in new[]{"加工文件","工程图"}){
                    string target=Path.Combine(dir,sub);
                    Check(!UnderDir(Path.Combine(target,"output"),Source)&&!UnderDir(Source,target),
                          "source_output","加工包的 CAD 输出不能与输入目录重叠");
                }
            }
            return;
        }
        string root=Path.GetFileNameWithoutExtension(step.S("file"));
        if(op=="drawing_sheet"){
            foreach(var fmt in step.ContainsKey("formats")?Strings(step.Arr("formats")):new[]{"slddrw","pdf"})
                Reserve(root+"."+fmt);
            return;
        }
        foreach(var format in Strings(step.Arr("formats",true))){
            string fmt=format.ToLowerInvariant();
            if(fmt=="mass"||fmt=="bom")Reserve(root+"_"+fmt+".json",false);
            else Reserve(root+"."+fmt);
        }
        foreach(var view in step.Items("views",true))Reserve(view.S("name")+".png");
        var parts=step.Items("parts",true);
        var names=PartStems(parts,root);
        for(int i=0;i<parts.Length;i++)
            foreach(var fmt in Strings(parts[i].Arr("formats")))if(!CI.Equals(fmt,"mass"))Reserve(names[i]+"."+fmt);
    }
}
public sealed partial class Batch {
    static D ReadMassProps(IModelDoc2 doc){
        var mp=(IMassProperty2)doc.Extension.CreateMassProperty2();
        Check(mp!=null,"mass_property","无法创建质量属性对象");
        mp.UseSystemUnits=true;
        Check(mp.Recalculate(),"mass_property","质量属性重新计算失败 "+doc.GetTitle());
        var com=Numbers(mp.CenterOfMass);
        var pm=Numbers(mp.PrincipalMomentsOfInertia);
        var moiCom=Numbers(mp.GetMomentOfInertia(1)); // swMassPropertyMomentAboutCenterOfMass
        var res=new D{
            {"mass_kg",mp.Mass},
            {"volume_mm3",mp.Volume*1e9},
            {"surface_area_mm2",mp.SurfaceArea*1e6},
            {"density_kg_m3",mp.Density},
            {"center_of_mass_mm",com.Length>=3?Times(com.Take(3).ToArray(),1000):Array.Empty<double>()},
            {"principal_moments_kgm2",pm},
            {"moments_at_com_kgm2",moiCom},
        };
        if(doc is IPartDoc pd){
            var box=Numbers(pd.GetPartBox(true));
            if(box.Length>=6)res["box_mm"]=Times(box.Take(6).ToArray(),1000);
            string db="";string mat=pd.GetMaterialPropertyName2(Active(doc),out db);
            res["material"]=mat??"";res["database"]=db??"";
        }else if(doc is IAssemblyDoc asm){
            var box=Numbers(asm.GetBox(0));
            if(box.Length>=6)res["box_mm"]=Times(box.Take(6).ToArray(),1000);
        }
        return res;
    }
    // Several occurrences can share one document while referencing different
    // configurations. Mass properties and geometry follow the active one.
    static void WithPartConfiguration(IModelDoc2 doc,string requested,Action read){
        Check(doc is IPartDoc,"expected_part",doc.GetTitle());
        string before=Active(doc),cfg=String.IsNullOrEmpty(requested)?before:requested;
        try{
            if(before!=cfg){
                Check(Strings(doc.GetConfigurationNames()).Contains(cfg)&&doc.ShowConfiguration2(cfg)&&Active(doc)==cfg,
                      "wrong_config",doc.GetTitle()+" "+cfg);
                Check(doc.ForceRebuild3(false),"rebuild_failed",doc.GetTitle()+" "+cfg);
            }
            Check(Active(doc)==cfg,"wrong_config",doc.GetTitle()+" "+cfg);
            read();
            Check(Active(doc)==cfg,"config_changed",doc.GetTitle()+" "+cfg);
        }finally{
            if(Active(doc)!=before)
                Check(doc.ShowConfiguration2(before)&&doc.ForceRebuild3(false)&&Active(doc)==before,
                      "config_restore",doc.GetTitle()+" "+before);
        }
    }
    static D ReadBom(IModelDoc2 doc){
        var asm=(IAssemblyDoc)doc;
        var groups=new Dictionary<string,D>(CI);
        int instances=0;
        var documents=new Dictionary<string,IModelDoc2>(CI);
        foreach(IComponent2 c in Values(asm.GetComponents(false))){
            if(c.GetSuppression2()==0)continue;
            var md=c.GetModelDoc2() as IModelDoc2;
            Check(md!=null,"unresolved_component",c.Name2+" 无法确认 BOM 文档");
            if(IsAssembly(md))continue;
            instances++;
            string f=Path.GetFileName(c.GetPathName());
            string cfg=c.ReferencedConfiguration;
            Check(!String.IsNullOrWhiteSpace(cfg),"wrong_config",c.Name2+" 未读到引用配置");
            string key=f+"|"+cfg;
            if(groups.TryGetValue(key,out var existing)){
                Check(CI.Equals(documents[key].GetPathName(),md.GetPathName()),"ambiguous_component",key);
                existing["count"]=existing.I("count")+1;
                continue;
            }
            groups[key]=new D{{"file",f},{"config",cfg},{"count",1}};
            documents[key]=md;
        }
        double totalKg=0;
        var items=new List<D>();
        foreach(var pair in groups){
            var row=pair.Value;
            var md=documents[pair.Key];
            string cfg=row.S("config");
            WithPartConfiguration(md,cfg,()=>{
                var pd=(IPartDoc)md;
                string db="";string mat=pd.GetMaterialPropertyName2(cfg,out db);
                row["material"]=mat??"";row["database"]=db??"";
                var mp=(IMassProperty2)md.Extension.CreateMassProperty2();
                Check(mp!=null,"mass_property",pair.Key);
                mp.UseSystemUnits=true;
                Check(mp.Recalculate(),"mass_property",pair.Key+" 质量属性重新计算失败");
                row["each_kg"]=mp.Mass;row["volume_mm3"]=mp.Volume*1e9;row["density_kg_m3"]=mp.Density;
                var box=Numbers(pd.GetPartBox(true));
                if(box.Length>=6)row["box_mm"]=Times(box.Take(6).ToArray(),1000);
            });
            double subtotal=row.N("each_kg")*row.I("count");
            row["total_kg"]=subtotal;
            totalKg+=subtotal;
            items.Add(row);
        }
        items=items.OrderByDescending(r=>r.N("total_kg")).ThenBy(r=>r.S("file"),CI).ToList();
        return new D{{"unique_parts",items.Count},{"part_instances",instances},{"total_kg",totalKg},{"items",items}};
    }
    static int StripDxfTextEntities(string path){
        var enc=System.Text.Encoding.GetEncoding("iso-8859-1");
        var lines=File.ReadAllText(path,enc).Split('\n');
        var kept=new List<string>(lines.Length);
        int i=0,removed=0;
        string sec=null;
        while(i<lines.Length-1){
            string c=lines[i].Trim(),v=lines[i+1].Trim();
            if(c=="2"&&(v=="HEADER"||v=="CLASSES"||v=="TABLES"||v=="BLOCKS"||v=="ENTITIES"||v=="OBJECTS"))sec=v;
            if(sec=="ENTITIES"&&c=="0"&&(v=="MTEXT"||v=="TEXT")){
                i+=2;removed++;
                while(i<lines.Length-1&&lines[i].Trim()!="0")i+=2;
                continue;
            }
            kept.Add(lines[i]);kept.Add(lines[i+1]);i+=2;
        }
        while(i<lines.Length)kept.Add(lines[i++]);
        if(removed>0)File.WriteAllText(path,String.Join("\n",kept),enc);
        return removed;
    }
    static bool SelectLargestPlanarFace(IPartDoc pd,IModelDoc2 doc){
        IFace2 best=null;double bestArea=0;
        foreach(IBody2 b in Values(pd.GetBodies2(0,true))){
            foreach(IFace2 f in Values(b.GetFaces())){
                var surf=f.GetSurface() as ISurface;
                if(surf==null||!surf.IsPlane())continue;
                double area=f.GetArea();
                if(area>bestArea){bestArea=area;best=f;}
            }
        }
        if(best==null)return false;
        doc.ClearSelection2(true);
        return ((IEntity)best).Select4(false,null);
    }
    D ExportSingleFile(IModelDoc2 doc,string stem,string ext,string exportDir,string copyDir,bool stripDxfWatermark=true){
        string targetName=Base(stem+ext);
        string tmp=Path.Combine(Path.GetTempPath(),"swjob-exp-"+Guid.NewGuid().ToString("N")+ext);
        int err=0,warn=0,strippedText=0;
        try{
            var active=Sw.ActiveDoc as IModelDoc2;
            if(active==null||!Same(active.GetPathName(),doc.GetPathName())){
                int actErr=0;
                uint actInput=InputTime();
                var activated=Sw.ActivateDoc3(doc.GetTitle(),true,0,ref actErr) as IModelDoc2;
                ReclaimControl(actInput,"export.activate");
                Check(activated!=null&&actErr==0,"activate_document",doc.GetTitle());
            }
            bool ok;
            bool restoreStl=CI.Equals(ext,".stl")&&doc is IAssemblyDoc;
            bool oldOneFile=false,oldShowInfo=false;
            if(restoreStl){
                oldOneFile=Sw.GetUserPreferenceToggle(72); // swSTLComponentsIntoOneFile
                oldShowInfo=Sw.GetUserPreferenceToggle(70); // swSTLShowInfoOnSave
                if(!oldOneFile)Sw.SetUserPreferenceToggle(72,true);
                if(oldShowInfo)Sw.SetUserPreferenceToggle(70,false);
            }
            try{
                if(CI.Equals(ext,".dxf")&&doc is IPartDoc pd){
                    ok=pd.ExportToDWG2(tmp,doc.GetPathName(),1,true,null,false,false,1,null);
                    if((!ok||!File.Exists(tmp)||new FileInfo(tmp).Length==0)&&SelectLargestPlanarFace(pd,doc)){
                        ok=pd.ExportToDWG2(tmp,doc.GetPathName(),2,true,null,false,false,0,null);
                        doc.ClearSelection2(true);
                    }
                    if(!ok||!File.Exists(tmp)||new FileInfo(tmp).Length==0){
                        ok=doc.Extension.SaveAs3(tmp,0,2,null,null,ref err,ref warn);
                    }
                }else{
                    ok=doc.Extension.SaveAs3(tmp,0,2,null,null,ref err,ref warn);
                }
            }finally{
                if(restoreStl){
                    if(Sw.GetUserPreferenceToggle(72)!=oldOneFile)Sw.SetUserPreferenceToggle(72,oldOneFile);
                    if(Sw.GetUserPreferenceToggle(70)!=oldShowInfo)Sw.SetUserPreferenceToggle(70,oldShowInfo);
                }
            }
            Check(ok&&File.Exists(tmp)&&new FileInfo(tmp).Length>0,"export_failed",targetName+" ok="+ok+" err="+err+" warn="+warn);
            if(CI.Equals(ext,".dxf")&&stripDxfWatermark)strippedText=StripDxfTextEntities(tmp);
            string jobFile=Path.Combine(exportDir,targetName);
            Check(!File.Exists(jobFile),"duplicate_export",targetName);
            File.Move(tmp,jobFile);
            string digest=FileHash(jobFile);
            long size=new FileInfo(jobFile).Length;
            string copied=null;
            if(!String.IsNullOrEmpty(copyDir)){
                Directory.CreateDirectory(copyDir);
                copied=Path.Combine(copyDir,targetName);
                File.Copy(jobFile,copied,true);
            }
            var row=new D{{"file",targetName},{"format",ext.TrimStart('.').ToLowerInvariant()},{"bytes",size},{"sha256",digest},{"job_path",jobFile},{"out_path",copied},{"errors",err},{"warnings",warn}};
            if(CI.Equals(ext,".dxf")){row["strip_dxf_watermark"]=stripDxfWatermark;row["stripped_text_entities"]=strippedText;}
            return row;
        }finally{
            if(File.Exists(tmp))try{File.Delete(tmp);}catch{}
        }
    }
    static string MapNamedView(string key){
        switch(key.ToLowerInvariant()){
            case "iso":return "*等轴测";
            case "front":return "*前视";
            case "back":return "*后视";
            case "left":return "*左视";
            case "right":return "*右视";
            case "top":return "*上视";
            case "bottom":return "*下视";
            case "dimetric":return "*上下二等角轴测";
            case "trimetric":return "*正三轴测";
            default:return key;
        }
    }
    static void ReadPngSize(string path,out int w,out int h){
        w=0;h=0;
        try{
            var hdr=new byte[24];
            using(var fs=File.OpenRead(path)){if(fs.Read(hdr,0,24)<24)return;}
            if(hdr[0]!=0x89||hdr[1]!=0x50||hdr[2]!=0x4E||hdr[3]!=0x47)return;
            w=(hdr[16]<<24)|(hdr[17]<<16)|(hdr[18]<<8)|hdr[19];
            h=(hdr[20]<<24)|(hdr[21]<<16)|(hdr[22]<<8)|hdr[23];
        }catch{}
    }
    D ExportViewPng(IModelDoc2 doc,D v,string exportDir,string copyDir){
        string name=v.S("name"),viewKey=MapNamedView(v.S("view","iso"));
        var hidden=new List<IComponent2>();
        bool sectioned=false;
        var mvm=(IModelViewManager)doc.ModelViewManager;
        try{
            PositionBackgroundFrame();
            doc.Visible=true;
            var active=Sw.ActiveDoc as IModelDoc2;
            if(active==null||!Same(active.GetPathName(),doc.GetPathName())){
                int actErr=0;
                uint actInput=InputTime();
                Sw.ActivateDoc3(doc.GetTitle(),true,0,ref actErr);
                ReclaimControl(actInput,"export.view_activate");
            }
            if(doc is IAssemblyDoc asm&&v.ContainsKey("hide")){
                var pats=Strings(v.Arr("hide"));
                foreach(IComponent2 c in Values(asm.GetComponents(false))){
                    if(c.GetSuppression2()==0||c.Visible==0)continue;
                    if(pats.Any(p=>c.Name2.IndexOf(p,StringComparison.OrdinalIgnoreCase)>=0)){
                        c.Visible=0;hidden.Add(c);
                    }
                }
            }
            if(v.ContainsKey("section")){
                var sec=v.Obj("section");
                string planeName=sec.S("plane");
                IFeature pf=doc is IAssemblyDoc a?(a.FeatureByName(planeName) as IFeature):(((IPartDoc)doc).FeatureByName(planeName) as IFeature);
                Check(pf!=null,"unknown_plane",planeName);
                var data=mvm.CreateSectionViewData();
                data.FirstPlane=pf;
                data.FirstOffset=sec.N("offset_mm",0)/1000.0;
                data.FirstReverseDirection=sec.B("reverse",false);
                data.ShowSectionCap=sec.B("cap",true);
                data.GraphicsOnlySection=sec.B("graphics_only",false);
                sectioned=mvm.CreateSectionView(data);
                Check(sectioned,"section_failed",name+" / "+planeName);
            }
            var mv=doc.ActiveView as IModelView;
            if(mv!=null){
                try{mv.FrameState=1;}catch{} // swWindowMaximized inside 1280x800 background frame
                try{mv.EnableGraphicsUpdate=true;}catch{}
            }
            doc.ViewDisplayShaded();
            if(v.B("edges",true)&&mv!=null)mv.DisplayMode=5;
            doc.ShowNamedView2(viewKey,-1);
            doc.ViewZoomtofit2();
            doc.GraphicsRedraw2();
            System.Windows.Forms.Application.DoEvents();
            System.Threading.Thread.Sleep(250);
            doc.GraphicsRedraw2();
            System.Windows.Forms.Application.DoEvents();
            var row=ExportSingleFile(doc,name,".png",exportDir,copyDir);
            ReadPngSize(row.S("job_path"),out int pw,out int ph);
            row["width"]=pw;row["height"]=ph;
            return row;
        }finally{
            if(sectioned)try{mvm.RemoveSectionView();}catch{}
            foreach(var c in hidden)try{c.Visible=1;}catch{}
        }
    }
    // Export success does not imply that every native occurrence became a
    // STEP solid. Preserve visibility and mixed geometry as review evidence.
    // BOM mass belongs to the standalone configuration. Assembly operations
    // can make occurrences of a single configuration physically different.
    static D InstalledVolume(D row,IBody2[] bodies){
        var item=new D{{"instance",row["instance"]},{"file",row["file"]},{"config",row["config"]},
                       {"volume_mm3",null}};
        if(bodies.Length==0)return item;
        try{
            double sum=0;
            foreach(var body in bodies){
                var v=Numbers(body.GetMassProperties(1));
                if(v.Length<4||!(v[3]>0)||!FiniteExtent(v[3]))return item;
                sum+=v[3]*1e9;
            }
            if(FiniteExtent(sum))item["volume_mm3"]=sum;
        }catch(Exception e)when(OptionalRead(e)){item["error"]=Err(e);}
        return item;
    }
    D StepInputScope(IAssemblyDoc assembly,bool compareParts){
        var installed=compareParts?new List<D>():null;
        int inspected=0,solids=0,sheets=0,hidden=0,suppressed=0,unread=0;
        var review=new List<D>();
        object[] components;
        try{components=Values(assembly.GetComponents(false));}
        catch(Exception e)when(OptionalRead(e)){
            unread++;review.Add(new D{{"error",Err(e)}});components=Array.Empty<object>();
        }
        int index=0;
        foreach(IComponent2 component in components){
            if(index++%32==0)C.CancelPoint();
            var row=new D();
            try{
                row["instance"]=component.Name2;
                if(component.GetSuppression2()==0){suppressed++;continue;}
                var model=component.GetModelDoc2();
                if(model is IAssemblyDoc)continue;
                if(!(model is IPartDoc))throw new InvalidOperationException("Part not resolved");
                row["file"]=Path.GetFileName(component.GetPathName());
                row["config"]=component.ReferencedConfiguration;
                bool invisible=component.IsHidden(false);
                row["hidden"]=invisible;
                var bodies=Values(component.GetBodies3(0,out object _)).Cast<IBody2>().ToArray();
                var surfaces=Values(component.GetBodies3(1,out object _)).Cast<IBody2>().ToArray();
                int visible=bodies.Count(b=>b.Visible);
                int visibleSheets=surfaces.Count(b=>b.Visible);
                if(compareParts)installed.Add(InstalledVolume(row,bodies));
                solids+=bodies.Length;sheets+=surfaces.Length;inspected++;
                if(invisible)hidden++;
                if(invisible||bodies.Length==0||visible!=bodies.Length||surfaces.Length>0){
                    row["solids"]=bodies.Length;row["sheets"]=surfaces.Length;
                    row["visible_solids"]=visible;row["visible_sheets"]=visibleSheets;
                    review.Add(row);
                }
            }catch(Exception e)when(OptionalRead(e)){
                unread++;row["error"]=Err(e);review.Add(row);
            }
        }
        return new D{{"inspected_parts",inspected},{"solid_bodies",solids},{"sheet_bodies",sheets},
                     {"hidden_parts",hidden},{"suppressed",suppressed},{"unread",unread},{"review",review},{"installed",installed}};
    }
    object Export(D s){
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
        var viewItems=s.Items("views",true);
        bool enteredFrame=false;
        try{
            if(viewItems.Length>0){
                enteredFrame=EnterGraphicsFrame("export_views");
                if(cachedReadDoc!=null){
                    bool hasView=false;
                    try{hasView=cachedReadDoc.ActiveView!=null;}catch{hasView=false;}
                    if(!hasView){Close();}
                }
            }
            var doc=OpenReadCached(s,out bool wasRebuilt);
            Check(doc.IsOpenedReadOnly(),"not_readonly",file);
            bool rebuilt=EnsureRebuild(doc,s.S("rebuild","auto"),wasRebuilt);
            if(rebuilt&&s.S("rebuild","auto")=="full")cachedReadRebuilt=true;
            CheckDocs();
            var formats=Strings(s.Arr("formats",true));
            bool stripDxf=s.B("strip_dxf_watermark",true);
            var stem=Path.GetFileNameWithoutExtension(file);
            var exported=new List<D>();
            D mass=null,bom=null;
            foreach(var fmt in formats){
                C.CancelPoint();
                string low=fmt.ToLowerInvariant();
                if(low=="mass"){mass=ReadMassProps(doc);continue;}
                if(low=="bom"){bom=ReadBom(doc);continue;}
                string ext=low=="step"?".STEP":low=="stl"?".STL":low=="dxf"?".DXF":".PDF";
                C.Report("export.file",new{file,format=low});
                var scope=low=="step"&&doc is IAssemblyDoc root?StepInputScope(root,formats.Contains("bom",CI)):null;
                var item=ExportSingleFile(doc,stem,ext,exportDir,copyDir,stripDxf);
                if(scope!=null)item["step_input"]=scope;
                exported.Add(item);
            }
            foreach(var v in viewItems){
                C.CancelPoint();
                C.Report("export.view",new{file,name=v.S("name")});
                exported.Add(ExportViewPng(doc,v,exportDir,copyDir));
            }
            var partReports=new List<D>();
            var partSpecs=s.Items("parts",true);
            if(partSpecs.Length>0){
                var loaded=Values(Sw.GetDocuments()).Cast<IModelDoc2>().ToList();
                var partNames=Plan.PartStems(partSpecs,stem);
                for(int partIndex=0;partIndex<partSpecs.Length;partIndex++){
                    var ps=partSpecs[partIndex];
                    C.CancelPoint();
                    string pf=RelPath(ps.S("file"));
                    string pcfg=ps.S("config","");
                    string pFull=C.FileOf(pf);
                    var pdoc=loaded.FirstOrDefault(d=>!String.IsNullOrEmpty(d.GetPathName())&&Same(d.GetPathName(),pFull));
                    if(pdoc==null){
                        int err=0,warn=0;
                        uint pInput=InputTime();
                        pdoc=Sw.OpenDoc6(pFull,1,3,pcfg,ref err,ref warn) as IModelDoc2;
                        ReclaimControl(pInput,"export.open_part");
                        Check(pdoc!=null&&err==0,"open_failed",pf+" err="+err);
                        loaded.Add(pdoc);
                    }
                    Check(Same(pdoc.GetPathName(),pFull),"wrong_document",pf);
                    WithPartConfiguration(pdoc,pcfg,()=>{
                        var pExports=new List<D>();
                        D pMass=null;
                        string pStem=partNames[partIndex];
                        foreach(var fmt in Strings(ps.Arr("formats"))){
                            string low=fmt.ToLowerInvariant();
                            if(low=="mass"){pMass=ReadMassProps(pdoc);continue;}
                            string ext=low=="step"?".STEP":low=="stl"?".STL":".DXF";
                            C.Report("export.part",new{file=pf,config=Active(pdoc),format=low});
                            pExports.Add(ExportSingleFile(pdoc,pStem,ext,exportDir,copyDir,stripDxf));
                        }
                        partReports.Add(new D{{"file",pf},{"config",Active(pdoc)},{"output_stem",pStem},{"mass",pMass},{"files",pExports}});
                    });
                }
            }
            if(copyDir!=""){
                Directory.CreateDirectory(copyDir);
                if(mass!=null)Write(Path.Combine(copyDir,Base(stem+"_mass.json")),mass);
                if(bom!=null)Write(Path.Combine(copyDir,Base(stem+"_bom.json")),bom);
            }
            CheckDocs();
            string tag="export-"+(C.Index+1);
            C.SaveArtifact(tag,new{file,config=Active(doc),rebuilt,saved=false,out_dir=copyDir,mass,bom,files=exported,parts=partReports});
            return new{file,config=Active(doc),rebuilt,saved=false,exported=exported.Count,parts=partReports.Count,has_mass=mass!=null,has_bom=bom!=null,report=tag+".json"};
        }finally{
            if(enteredFrame)ExitGraphicsFrame();
        }
    }
}
}
