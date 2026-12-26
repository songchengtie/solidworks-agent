using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Batch {
    // A resolved or lightweight open can replace a missing size with the last
    // active configuration without warning. Large Design Review can still see
    // the saved name. Its component IDs can all be -1, so do not join by ID.
    sealed class SavedOccurrence {
        internal string file,selection,configuration;
    }
    sealed class SavedView {
        internal bool opened;
        internal string active,problem;
        internal int error,warning,nonFiles;
        internal readonly List<SavedOccurrence> rows=new List<SavedOccurrence>();
    }
    static bool LibraryReference(D link){
        string path=link.S("stored_path","").Replace('\\','/');
        return path.IndexOf("/browser/",StringComparison.OrdinalIgnoreCase)>=0||
            path.IndexOf("/CopiedParts/",StringComparison.OrdinalIgnoreCase)>=0;
    }
    SavedView ReadSavedView(string file,string config){
        Guard();
        Check(Sw.GetDocumentCount()==0,"not_empty","读取已保存配置前要求空白实例");
        UseAssemblyCopy();
        var view=new SavedView();
        try{LoadSavedView(C.FileOf(file),config,view);}
        finally{if(Sw.GetDocumentCount()>0)Close();}
        C.Report("configuration.view",new{file,view.opened,view.active,view.error,view.warning,view.problem,rows=view.rows.Count});
        return view;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    void LoadSavedView(string path,string config,SavedView view){
        int flags=(int)(swOpenDocOptions_e.swOpenDocOptions_Silent|swOpenDocOptions_e.swOpenDocOptions_ReadOnly|
            swOpenDocOptions_e.swOpenDocOptions_ViewOnly);
        uint input=InputTime();
        var doc=Sw.OpenDoc6(path,2,flags,config,ref view.error,ref view.warning) as IModelDoc2;
        ReclaimControl(input,"configuration.view");
        view.opened=doc!=null;
        CheckDocs();
        if(doc==null||view.error!=0){view.problem="view_open_failed";return;}
        Check(Same(doc.GetPathName(),path),"wrong_document",doc.GetPathName());
        if(!doc.IsOpenedViewOnly()||Sw.GetDocumentCount()!=1){view.problem="not_view_only";return;}
        view.active=Active(doc);
        if(config!=""&&!CI.Equals(view.active,config)){view.problem="view_wrong_config";return;}
        var asm=(IAssemblyDoc)doc;
        try{
            foreach(IComponent2 item in Values(asm.GetComponents(false))){
                string name=Path.GetFileName(item.GetPathName());
                if(String.IsNullOrWhiteSpace(name)){view.nonFiles++;continue;}
                view.rows.Add(new SavedOccurrence{file=name,selection=item.GetSelectByIDString(),
                    configuration=item.ReferencedConfiguration});
            }
            if(view.rows.Count==0)view.problem="no_saved_components";
        }catch(COMException){view.problem="unreadable_components";}
    }
    static string RequestedConfig(SavedOccurrence[] rows,string selection){
        var matches=rows.Where(r=>!String.IsNullOrEmpty(selection)&&CI.Equals(r.selection,selection)).ToArray();
        // A file-level answer is only safe when all its occurrences agree.
        var names=(matches.Length==0?rows:matches).Select(r=>r.configuration).Distinct(CI).ToArray();
        return names.Length==1?names[0]:null;
    }
    SavedOccurrence[] SavedRequests(SavedView view,string path){
        string name=Path.GetFileName(path);
        var direct=view.rows.Where(r=>CI.Equals(r.file,name)).ToArray();
        if(direct.Length>0)return direct;
        // A renamed supplier copy is evidence only when the original file
        // named in the saved view is also present and byte-identical.
        var referenced=new HashSet<string>(referencesAtOpen.Select(l=>l.S("name")),CI);
        string scope=Path.GetDirectoryName(referencesCheckedPath);
        string digest=FileHash(path);
        var matches=new List<SavedOccurrence[]>();
        foreach(var group in view.rows.Where(r=>!referenced.Contains(r.file)).GroupBy(r=>r.file,CI)){
            var files=C.MatchingPaths(group.Key,scope);
            if(files.Length==1&&CI.Equals(FileHash(files[0]),digest))matches.Add(group.ToArray());
        }
        if(matches.Count!=1)return Array.Empty<SavedOccurrence>();
        C.Report("toolbox.alias",new{file=name,saved=matches[0][0].file,same_sha256=true});
        return matches[0];
    }
    object ReviewSavedView(string file,List<D> links,List<D> issues,out bool opened){
        var view=ReadSavedView(file,"");
        opened=view.opened;
        string scope=Path.GetDirectoryName(C.FileOf(file));
        var entries=new List<object>();
        bool review=view.problem!=null||view.warning!=0;
        // The review display can retain an older name after a reference was
        // redirected. Never assume that the two names identify the same part.
        var names=new HashSet<string>(links.Select(l=>l.S("name")),CI);
        var embedded=new HashSet<string>(links.Where(l=>l.B("embedded_candidate")).Select(l=>l.S("name")),CI);
        var library=links.Where(LibraryReference).Select(l=>l.S("name")).Distinct(CI).ToArray();
        var missingViews=library.Except(view.rows.Select(r=>r.file),CI).ToArray();
        if(missingViews.Length!=0)review=true;
        foreach(var group in view.rows.GroupBy(r=>r.file,CI).OrderBy(g=>g.Key,CI)){
            C.CancelPoint();
            string name=group.Key;
            string found=C.FindInScope(name,"",scope,out bool ambiguous);
            var required=group.Select(r=>r.configuration).Where(x=>!String.IsNullOrWhiteSpace(x))
                .Distinct(CI).OrderBy(x=>x,CI).ToArray();
            string status="available";
            string[] known=Array.Empty<string>();
            if(embedded.Contains(name))status="embedded_candidate";
            else if(!names.Contains(name))status="name_review";
            else if(ambiguous)status="ambiguous";
            else if(found==null)status="not_in_batch";
            else if(required.Length==0||group.Any(r=>String.IsNullOrWhiteSpace(r.configuration)))status="unknown";
            else {
                try{known=Strings(Sw.GetConfigurationNames(found));}
                catch(COMException){status="unknown";}
                if(known.Length==0)status="unknown";
            }
            var missing=status=="available"?required.Except(known,CI).ToArray():Array.Empty<string>();
            if(missing.Length!=0){
                status="missing_configuration";
                issues.Add(new D{{"file",file},{"name",name},{"code",status},{"missing",missing}});
            }
            review|=status!="available";
            entries.Add(new{file=name,instances=group.Count(),required,status,missing,library=library.Contains(name,CI)});
        }
        return new{view.opened,view.active,view.problem,view.error,view.warning,review,unmatched_library=missingViews,
            non_file_rows=view.nonFiles,instances=view.rows.Count,entries};
    }
}
}
