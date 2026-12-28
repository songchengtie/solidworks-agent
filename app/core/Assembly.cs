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
public sealed partial class Batch {
    void ActivateAssembly(IModelDoc2 doc){
        var active=Sw.ActiveDoc as IModelDoc2;
        if(active!=null&&Same(active.GetPathName(),doc.GetPathName()))return;
        int error=0;
        var activated=Sw.ActivateDoc3(doc.GetTitle(),true,0,ref error) as IModelDoc2;
        Check(activated!=null&&error==0&&Same(activated.GetPathName(),doc.GetPathName()),"activate_document",doc.GetPathName());
    }
    sealed class ComponentState {
        public string file,config;
        public double[] pose;
        public bool fixed_position;
        public int suppression=2;
        public static ComponentState Read(IComponent2 c){
            int sup=c.GetSuppression2();
            return new ComponentState{file=Path.GetFileName(c.GetPathName()),
                config=c.ReferencedConfiguration,pose=sup==0?null:Pose(c),fixed_position=c.IsFixed(),suppression=sup};
        }
        public void Compare(IComponent2 c,string label){
            int sup=c.GetSuppression2();
            Check(CI.Equals(file,Path.GetFileName(c.GetPathName()))&&config==c.ReferencedConfiguration&&fixed_position==c.IsFixed()&&suppression==sup,"component_changed",label+" 引用、配置、压缩或固定状态变化");
            if(sup!=0&&pose!=null)ComparePose(Pose(c),pose,label);
        }
    }
    static void ComparePose(double[] a,double[] b,string name){
        for(int i=0;i<12;i++)Near(a[i],b[i],i<9?.00001:.002,name+" 变换["+i+"]");
    }
    static IComponent2 Member(Dictionary<string,IComponent2> all,string name){
        Check(all.TryGetValue(name,out var c),"unknown_component",name);
        return c;
    }
    static void MatchComponent(IComponent2 c,D x,double[] actualPose=null){
        string name=c.Name2;
        Check(CI.Equals(Path.GetFileName(c.GetPathName()),x.S("file"))&&x.S("config")==c.ReferencedConfiguration,
            "component_identity",name+" 文件或配置不匹配");
        if(x.ContainsKey("pose"))ComparePose(actualPose??Pose(c),x.Vec("pose",12),name);
    }
    static void SelectComponents(IModelDoc2 doc,List<IComponent2> list){
        doc.ClearSelection2(true);
        var sel=(ISelectionMgr)doc.SelectionManager;
        for(int i=0;i<list.Count;i++){
            var c=list[i];
            Check(c.Select4(i!=0,null,false),"component_selection",c.Name2);
            var picked=sel.GetSelectedObject6(i+1,-1) as IComponent2;
            Check(picked!=null&&picked.Name2==c.Name2&&picked.GetID()==c.GetID(),"selected_other",c.Name2);
        }
        Check(sel.GetSelectedObjectCount2(-1)==list.Count,"selection_count","选中数量不匹配");
    }
    void Redirect(D s){
        var changes=s.Items("redirect",true);if(changes.Length==0)return;
        string path=C.FileOf(s.S("file"));
        Check(Sw.GetDocumentCount()==0,"busy","引用重定向须在打开前进行");
        string[] Refs(){
            var refs=Strings(Sw.GetDocumentDependencies2(path,false,false,false));
            Check(refs.Length>0&&refs.Length%2==0,"invalid_dependencies",path);
            return refs.Where((r,i)=>i%2!=0).ToArray();
        }
        var old=Refs();var expected=(string[])old.Clone();
        foreach(var x in changes){
            C.CancelPoint();Guard();
            var matches=Enumerable.Range(0,old.Length).Where(i=>CI.Equals(Path.GetFileName(old[i]),x.S("from"))).ToArray();
            Check(matches.Length==1,"ambiguous_redirect",x.S("from")+" 匹配 "+matches.Length);
            int idx=matches[0];string target=C.FileOf(x.S("to"));
            Check(File.Exists(target)&&!old.Any(z=>CI.Equals(Path.GetFileName(z),Path.GetFileName(target))),"redirect_collision",target);
            C.Report("assembly.redirect",x);
            Check(Sw.ReplaceReferencedDocument(path,old[idx],target),"redirect_failed",old[idx]+" → "+target);
            expected[idx]=target;
        }
        var current=Refs();
        C.Save("redirect-"+(C.Index+1),new{old,current});
        Check(expected.OrderBy(q=>q,CI).SequenceEqual(current.OrderBy(q=>q,CI),CI),"redirect_mismatch","引用替换后读回不同");
    }
    // AddComponents3 inserts the active document configuration. Configure each
    // new occurrence separately, then reacquire it after the assembly rebuild.
    List<IComponent2> BindInserted(IModelDoc2 doc,D[] items,string[] paths,List<IComponent2> inserted){
        Check(inserted.Count==items.Length,"insert_count","插入 "+inserted.Count+"/"+items.Length);
        var names=new string[items.Length];
        var changes=new List<int>();
        for(int i=0;i<items.Length;i++){
            var c=inserted[i];
            names[i]=c.Name2;
            Check(Same(c.GetPathName(),paths[i]),"component_identity",names[i]+" 引用了其它文件");
            if(c.ReferencedConfiguration!=items[i].S("config"))changes.Add(i);
        }
        if(changes.Count==0)return inserted;
        var asm=(IAssemblyDoc)doc;
        foreach(int i in changes){
            C.CancelPoint();
            string cfg=items[i].S("config");
            var c=asm.GetComponentByName(names[i]) as IComponent2;
            Check(c!=null&&Same(c.GetPathName(),paths[i]),"component_identity",names[i]);
            var part=c.GetModelDoc2() as IModelDoc2;
            Check(part!=null&&Strings(part.GetConfigurationNames()).Contains(cfg),"wrong_config",names[i]+" "+cfg);
            C.Report("insert.configuration",new{name=names[i],previous=c.ReferencedConfiguration,requested=cfg});
            c.ReferencedConfiguration=cfg;
        }
        Check(doc.EditRebuild3(),"rebuild_failed","切换实例配置后重建失败");
        var fresh=Components(doc,true,true);
        return names.Select(name=>Member(fresh,name)).ToList();
    }
    void Insert(IModelDoc2 doc,D[] items,Dictionary<string,string> keys,Dictionary<string,ComponentState> expected){
        if(items.Length==0)return;
        var asm=(IAssemblyDoc)doc;
        var files=items.Select(x=>C.FileOf(x.S("file"))).ToArray();
        UseAssemblyCopy();
        // AddComponents3 accepts full paths and transforms. Check the exact instance and pose after the call.
        C.Report("insert.batch",new{files=files.Distinct(CI).Count(),instances=items.Length});
        RequireWrite(doc,doc.GetPathName());
        for(int offset=0;offset<items.Length;offset+=60){
            C.CancelPoint();Guard();
            var range=items.Skip(offset).Take(60).ToArray();
            string[] paths=files.Skip(offset).Take(range.Length).ToArray();
            var matrices=range.SelectMany(x=>x.Vec("pose",12).Select((v,i)=>i<9?v:v/1000).Concat(new[]{1.0,0,0,0})).ToArray();
            var cs=Values(asm.AddComponents3(paths,matrices,Enumerable.Repeat("",paths.Length).ToArray())).Cast<IComponent2>().ToList();
            cs=BindInserted(doc,range,paths,cs);
            CheckDocs(asm);
            for(int i=0;i<range.Length;i++){
                var c=cs[i];var x=range[i];
                MatchComponent(c,x);
                string name=c.Name2;
                Check(!expected.ContainsKey(name),"insert_collision",name);
                keys.Add(x.S("key"),name);
                expected.Add(name,new ComponentState{file=x.S("file"),config=x.S("config"),pose=x.Vec("pose",12),fixed_position=false});
            }
            var fixedOnes=cs.Where(x=>x.IsFixed()).ToList();
            if(fixedOnes.Count>0){
                try{SelectComponents(doc,fixedOnes);asm.UnfixComponent();}
                finally{doc.ClearSelection2(true);}
            }
            foreach(var c in cs)expected[c.Name2].Compare(c,c.Name2);
        }
    }
    static IDimension MateDim(Tree tree,string name){
        Check(tree.Mates.TryGetValue(name,out var ft),"unknown_mate",name);
        var dd=ft.GetFirstDisplayDimension() as IDisplayDimension;
        Check(dd!=null&&ft.GetNextDisplayDimension(dd)==null,"mate_dimension",name+" 需要唯一可识别尺寸");
        return dd.GetDimension2(0);
    }
    static void ReadBack(Tree t,D[] changes){
        foreach(var x in changes){
            var d=MateDim(t,x.S("name"));
            Check(d.DrivenState==2,"not_driving",x.S("name"));
            Near(Value(d,x.S("unit","mm")),x.N("to"),.00001,x.S("name"));
        }
    }
    static void CountAssembly(D counts,Dictionary<string,IComponent2> all,Tree t,string phase){
        Near(all.Count,counts.I("components"),0,phase+" 实例数");
        Near(t.Mates.Count,counts.I("mates"),0,phase+" 配合数");
        t.RequireClean(phase);
    }
    static void Poses(Dictionary<string,IComponent2> all,Dictionary<string,ComponentState> expected){
        Near(all.Count,expected.Count,0,"实例总数");
        foreach(var k in expected)k.Value.Compare(Member(all,k.Key),k.Key);
    }
    void ReplaceComponents(IModelDoc2 doc,D[] replacements,Dictionary<string,ComponentState> expected,Dictionary<string,IComponent2> all,HashSet<string> mateNames){
        if(replacements.Length==0)return;
        var asm=(IAssemblyDoc)doc;
        foreach(var x in replacements){
            C.CancelPoint();var old=Member(all,x.S("name"));
            if(x.ContainsKey("pose"))ComparePose(Pose(old),x.Vec("pose",12),old.Name2);
            var oldPose=Pose(old);var oldFixed=old.IsFixed();var oldName=old.Name2;
            string path=C.FileOf(x.S("file"));int err=0,warn=0;
            var opened=Sw.OpenDoc6(path,1,3,x.S("config"),ref err,ref warn) as IModelDoc2;
            Check(opened!=null&&err==0&&(warn&~34)==0,"replace_open_failed",path);
            try{
                C.Report("replace.start",new{instance=old.Name2,file=path,config=x.S("config")});
                doc.ClearSelection2(true);Check(old.Select4(false,null,false),"replace_selection",old.Name2);
                Check(asm.ReplaceComponents2(path,x.S("config"),false,0,true),"replace_failed",old.Name2+" → "+path);
            }finally{doc.ClearSelection2(true);}
            Check(doc.ForceRebuild3(false),"rebuild_failed",doc.GetPathName()+" 替换后");
            all=Components(doc);
            var candidates=all.Values.Where(c=>CI.Equals(Path.GetFileName(c.GetPathName()),x.S("file"))&&
                c.ReferencedConfiguration==x.S("config")&&c.IsFixed()==oldFixed&&
                Pose(c).Zip(oldPose,(a,b)=>Math.Abs(a-b)).Select((d,i)=>d< (i<9?.00001:.002)).All(v=>v)).ToArray();
            Check(candidates.Length==1,"replace_identity",oldName+" 替换后候选 "+candidates.Length);
            var current=candidates[0];
            MatchComponent(current,x);
            expected.Remove(oldName);
            Check(!expected.ContainsKey(current.Name2),"replace_collision",current.Name2);
            expected[current.Name2]=ComponentState.Read(current);
            ActivateAssembly(doc);
            var after=Walk(doc,false,true);Check(new HashSet<string>(after.Mates.Keys,CI).SetEquals(mateNames),"replace_mates","替换后配合集合变化 "+x.S("name"));
            C.Report("replace.done",new{from_instance=oldName,instance=current.Name2,file=x.S("file"),config=x.S("config"),pose=Pose(current)});
        }
    }
    object AssemblyCreate(D s){
        string file=s.S("file"),template=s.S("template");
        Check(Sw.GetDocumentCount()==0,"not_empty","新建装配前要求会话为空");
        var parts=s.Items("parts");
        UseAssemblyCopy();
        var openedPaths=new Dictionary<string,string[]>(CI);
        foreach(var x in parts){
            string path=C.FileOf(x.S("file"));
            if(openedPaths.TryGetValue(path,out var known)){
                Check(known.Contains(x.S("config")),"wrong_config",x.S("file")+" "+x.S("config"));
                continue;
            }
            int err=0,warn=0;
            C.Report("assembly_create.open_part",new{file=x.S("file"),path});
            uint pInput=InputTime();
            var part=Sw.OpenDoc6(path,1,3,x.S("config"),ref err,ref warn) as IModelDoc2;
            ReclaimControl(pInput,"assembly_create.open_part");
            Check(part!=null&&err==0&&(warn&~(34|128))==0,"open_failed",path+" error="+err+" warn="+warn);
            Check(Same(part.GetPathName(),path),"wrong_document",path);
            known=Strings(part.GetConfigurationNames());
            Check(known.Contains(x.S("config")),"wrong_config",x.S("file")+" "+x.S("config"));
            openedPaths.Add(path,known);
        }
        C.CancelPoint();Guard();
        uint newInput=InputTime();
        var doc=Sw.NewDocument(template,0,0,0) as IModelDoc2;
        ReclaimControl(newInput,"assembly_create.new");
        Check(doc!=null&&doc is IAssemblyDoc,"new_assembly",template);
        string target=C.FileOf(file);Check(!File.Exists(target),"output_conflict",target);
        int saveErr=doc.SaveAs3(target,0,1);Check(saveErr==0&&Same(doc.GetPathName(),target),"initial_save",target);
        var asm=(IAssemblyDoc)doc;var keys=new Dictionary<string,string>(CI);var expected=new Dictionary<string,ComponentState>(CI);
        var paths=parts.Select(x=>C.FileOf(x.S("file"))).ToArray();
        var matrices=parts.SelectMany(x=>x.Vec("pose",12).Select((v,i)=>i<9?v:v/1000).Concat(new[]{1.0,0,0,0})).ToArray();
        C.Report("assembly_create.insert",new{instances=parts.Length});
        var comps=Values(asm.AddComponents3(paths,matrices,Enumerable.Repeat("",paths.Length).ToArray())).Cast<IComponent2>().ToList();
        comps=BindInserted(doc,parts,paths,comps);
        CheckDocs(asm);
        for(int i=0;i<comps.Count;i++){
            var c=comps[i];var x=parts[i];string name=c.Name2;keys.Add(x.S("key"),name);
            if(x.ContainsKey("fixed")){
                bool wantFixed=x.B("fixed");
                if(wantFixed&&!c.IsFixed()){
                    try{SelectComponents(doc,new List<IComponent2>{c});asm.FixComponent();}
                    finally{doc.ClearSelection2(true);}
                }else if(!wantFixed&&c.IsFixed()){
                    try{SelectComponents(doc,new List<IComponent2>{c});asm.UnfixComponent();}
                    finally{doc.ClearSelection2(true);}
                }
                Check(c.IsFixed()==wantFixed,"fix_state_failed",name+" 固定状态设置失败");
            }
            var actualPose=Pose(c);
            C.Report("assembly_create.component",new{name,expected_pose=x.Vec("pose",12),actual_pose=actualPose,fixed_position=c.IsFixed()});
            expected.Add(name,new ComponentState{file=x.S("file"),config=x.S("config"),pose=x.Vec("pose",12),fixed_position=c.IsFixed(),suppression=c.GetSuppression2()});
            MatchComponent(c,new D{{"file",x.S("file")},{"config",x.S("config")},{"pose",x.Vec("pose",12)}},actualPose);
        }
        doc.ForceRebuild3(false);var links=new List<Link>();var cache=new SurfaceIndex();var ids=new HashSet<int>();
        var compByName=comps.ToDictionary(c=>c.Name2,CI);
        IComponent2 CompOf(string k)=>Member(compByName,keys[k]);
        foreach(var m in s.Items("mates",true)){
            string mk=m.S("kind");
            C.CancelPoint();
            C.Report("mate.create",new{file,name=m.S("name"),kind=mk});
            if(mk=="width"||mk=="symmetric"){
                links.Add(CreateAdvancedMate(doc,m,CompOf,cache,ids));
            }else{
                IComponent2 a=CompOf(m.Obj("a").S("key"));
                IComponent2 b=CompOf(m.Obj("b").S("key"));
                links.Add(CreateMate(doc,m,a,b,cache,ids));
            }
        }
        cache=null;Check(doc.ForceRebuild3(false),"rebuild_failed",file);var tree=Walk(doc);tree.RequireClean("最小装配");
        var names=tree.Mates.Keys.OrderBy(x=>x,CI).ToArray();
        if(s.ContainsKey("after")){var after=s.Obj("after");CountAssembly(after,Components(doc),tree,"最小装配结果");}
        Poses(Components(doc),expected);var reuse=VerifyAssembly(doc,s,expected,keys,names,links);SaveModel(doc,s);
        C.Save("assembly-create-"+(C.Index+1),new{file,config=Active(doc),expected,keys,names,links,reuse,template,scan_requested=s.B("scan",false)});
        return new{file,components=expected.Count,mates=links.Count,saved=true,scan=s.B("scan",false)?"requested":"not_requested",report="assembly-create-"+(C.Index+1)+".json"};
    }
    object[] VerifyAssembly(IModelDoc2 doc,D s,Dictionary<string,ComponentState> expected,Dictionary<string,string> keys,
                        IEnumerable<string> names,IEnumerable<Link> links){
        C.CancelPoint();CheckDocs();
        Check(doc.ForceRebuild3(false),"rebuild_failed",Leaf(doc));
        bool allowSup=expected.Values.Any(v=>v.suppression==0);
        var all=Components(doc,true,allowSup);var tree=Walk(doc);
        var afterSpec=s.ContainsKey("after")?s.Obj("after"):new D{{"components",expected.Count},{"mates",names.Count()}};
        CountAssembly(afterSpec,all,tree,"装配结果");Poses(all,expected);
        ReadBack(tree,s.Items("set",true));
        Check(new HashSet<string>(names,CI).SetEquals(tree.Mates.Keys),"mate_set","配合名集合不符合预期");
        foreach(var link in links)ValidateMate(doc,tree.Mates[link.Name],link,false);
        VerifyMateCoverage(s,expected,keys,tree,links);
        foreach(var key in Strings(s.Arr("defined",true))){
            var c=Member(all,keys[key]);
            if(s.S("op")=="assembly_create"&&c.IsFixed())continue;
            Check(!c.IsFixed()&&c.GetConstrainedStatus()==3,"not_constrained",key+" 未完全约束或被固定");
        }
        return VerifyReuse(doc,s,keys,all);
    }
    object Assembly(D s){
        string file=s.S("file");var t=Stopwatch.StartNew();var timings=new D();
        long lap=0;
        void Mark(string phase){
            long elapsed=t.ElapsedMilliseconds;timings[phase]=elapsed-lap;lap=elapsed;
            C.Report("assembly."+phase,new{file,ms=timings[phase]});C.CancelPoint();Guard();
        }
        Redirect(s);Mark("redirected");
        var doc=Open(s,true);
        RequireWrite(doc,C.FileOf(file));Mark("opened");
        Check(doc.GetConfigurationCount()==1||s.S("config","")!="","explicit_config","多配置装配请明确 config");
        Check(doc.ForceRebuild3(false),"rebuild_failed",file);
        bool allowSup=s.Arr("suppress",true).Length>0||s.Arr("unsuppress",true).Length>0;
        var all=Components(doc,true,allowSup);
        var tree=Walk(doc);
        CountAssembly(s.Obj("before"),all,tree,"修改前");
        var expected=all.ToDictionary(k=>k.Key,k=>ComponentState.Read(k.Value),CI);
        var keys=new Dictionary<string,string>(CI);
        foreach(var x in s.Items("bind",true)){
            MatchComponent(Member(all,x.S("name")),x);
            keys.Add(x.S("key"),x.S("name"));
        }
        var remove=s.Items("remove",true);
        foreach(var x in remove)MatchComponent(Member(all,x.S("name")),x);
        var before=new HashSet<string>(tree.Mates.Keys,CI);
        var matePlan=s.Items("mates",true);
        foreach(var m in matePlan)Check(!before.Contains(m.S("name")),"mate_collision",m.S("name"));
        var changes=s.Items("set",true);
        int moved=0;
        if(s.ContainsKey("motion")){
            var motion=s.Obj("motion");
            var exceptions=motion.Items("except",true).ToDictionary(x=>x.S("name"),x=>x.Vec("delta"),CI);
            foreach(var key in exceptions.Keys)Member(all,key);
            foreach(var item in expected){
                if(!exceptions.TryGetValue(item.Key,out var delta))delta=motion.Vec("delta");
                if(Length(delta)>.00001){
                    var current=Pose(Member(all,item.Key));var target=(double[])current.Clone();
                    for(int i=0;i<3;i++)target[i+9]+=delta[i];
                    Check(SolveTurn(doc,item.Key,target),"move_failed",item.Key);
                    item.Value.pose=target;moved++;
                }
            }
        }
        Mark("baseline");
        foreach(var x in changes)SetDim(MateDim(tree,x.S("name")),x);
        if(changes.Length>0){
            Check(doc.ForceRebuild3(false),"rebuild_failed",file+" 调整后");
            all=Components(doc);tree=Walk(doc,false,true);
            CountAssembly(s.Obj("before"),all,tree,"调整后");
            ReadBack(tree,changes);Poses(all,expected);
            Check(before.SetEquals(tree.Mates.Keys),"unexpected_mates","调整定位后配合集合变化");
        }
        Mark("moved");
        if(remove.Length>0){
            RequireWrite(doc,C.FileOf(file));
            try{
                SelectComponents(doc,remove.Select(x=>Member(all,x.S("name"))).ToList());
                Check(doc.Extension.DeleteSelection2(0),"delete_failed","无法删除目标组件");
            }finally{doc.ClearSelection2(true);}
            Check(doc.ForceRebuild3(false),"rebuild_failed",file+" 删除后");
            foreach(var x in remove)expected.Remove(x.S("name"));
            tree=Walk(doc,false,true);tree.RequireClean("删除后");
            all=Components(doc);
            Poses(all,expected);
        }
        var lost=before.Except(tree.Mates.Keys,CI).ToArray();
        Check(lost.Length==s.I("lost_mates",0)&&tree.Mates.Keys.All(before.Contains),"mate_deletion","删除配合与预期不符 "+Json(lost));
        if(s.ContainsKey("lost_names"))Check(new HashSet<string>(lost,CI).SetEquals(Strings(s.Arr("lost_names"))),"wrong_deleted_mates",Json(lost));
        var desired=new HashSet<string>(tree.Mates.Keys,CI);
        var ids=new HashSet<int>(tree.Mates.Values.Select(x=>x.GetID()));
        Mark("removed");
        var replacements=s.Items("replace",true);
        ReplaceComponents(doc,replacements,expected,all,new HashSet<string>(tree.Mates.Keys,CI));
        all=Components(doc);Poses(all,expected);
        Mark("replaced");
        var additions=s.Items("insert",true);
        Insert(doc,additions,keys,expected);
        all=Components(doc,true,allowSup);
        Poses(all,expected);
        Mark("inserted");
        var asmDoc=(IAssemblyDoc)doc;
        var fixList=Strings(s.Arr("fix",true)).Select(n=>Member(all,n)).ToList();
        var floatList=Strings(s.Arr("float",true)).Select(n=>Member(all,n)).ToList();
        var supList=Strings(s.Arr("suppress",true)).Select(n=>Member(all,n)).ToList();
        var unsupList=Strings(s.Arr("unsuppress",true)).Select(n=>Member(all,n)).ToList();
        if(fixList.Count>0||floatList.Count>0||supList.Count>0||unsupList.Count>0){
            RequireWrite(doc,C.FileOf(file));
            if(unsupList.Count>0){
                foreach(var c in unsupList)Check(c.SetSuppression2(2)==2,"unsuppress_failed",c.Name2);
                Check(doc.ForceRebuild3(false),"rebuild_failed",file+" 解压后");
                all=Components(doc,true,allowSup);
                foreach(var c in unsupList){var cur=Member(all,c.Name2);Check(cur.GetSuppression2()==2||cur.GetSuppression2()==3,"unsuppress_failed",cur.Name2);expected[cur.Name2]=ComponentState.Read(cur);}
            }
            if(fixList.Count>0){
                try{SelectComponents(doc,fixList.Select(c=>Member(all,c.Name2)).ToList());asmDoc.FixComponent();}
                finally{doc.ClearSelection2(true);}
                foreach(var c in fixList){var cur=Member(all,c.Name2);Check(cur.IsFixed(),"fix_failed",cur.Name2);expected[cur.Name2].fixed_position=true;}
            }
            if(floatList.Count>0){
                try{SelectComponents(doc,floatList.Select(c=>Member(all,c.Name2)).ToList());asmDoc.UnfixComponent();}
                finally{doc.ClearSelection2(true);}
                foreach(var c in floatList){var cur=Member(all,c.Name2);Check(!cur.IsFixed(),"float_failed",cur.Name2);expected[cur.Name2].fixed_position=false;}
            }
            if(supList.Count>0){
                foreach(var c in supList){var cur=Member(all,c.Name2);Check(cur.SetSuppression2(0)==2,"suppress_failed",cur.Name2);}
                Check(doc.ForceRebuild3(false),"rebuild_failed",file+" 压缩后");
                all=Components(doc,true,true);
                foreach(var c in supList){var cur=Member(all,c.Name2);Check(cur.GetSuppression2()==0,"suppress_failed",cur.Name2);expected[cur.Name2]=ComponentState.Read(cur);}
            }
            Mark("states");
        }
        var links=new List<Link>();var cache=new SurfaceIndex();
        IComponent2 Bound(D x)=>Member(all,keys[x.S("key")]);
        RequireWrite(doc,C.FileOf(file));
        WithDeferredUpdates(doc,()=>{
        foreach(var m in matePlan){
            C.CancelPoint();
            string name=m.S("name"),mk=m.S("kind");C.Report("mate.create",new{file,name});
            if(mk=="width"||mk=="symmetric"){
                links.Add(CreateAdvancedMate(doc,m,k=>Member(all,keys[k]),cache,ids));
            }else{
                var a=Bound(m.Obj("a"));var b=Bound(m.Obj("b"));
                Check(a.Name2!=b.Name2,"same_component",name);
                links.Add(CreateMate(doc,m,a,b,cache,ids));
            }
            desired.Add(name);
        }
        doc.ClearSelection2(true);
        });
        cache=null;tree=null;all=null;
        Mark("mated");
        var names=desired.OrderBy(n=>n,CI).ToArray();
        var reuse=VerifyAssembly(doc,s,expected,keys,names,links);
        Mark("verified");
        string report="assembly-"+(C.Index+1);
        var placements=Placements(s.Items("bind",true).Concat(additions),"key",keys,expected,
            new HashSet<string>(Strings(s.Arr("defined",true)),CI));
        var interfaces=links.Select(MateEvidence).ToArray();
        C.Save(report,new{file,config=Active(doc),expected,keys,lost,names,links,moved,timings,placements,interfaces,reuse,mechanical_audit="pending"});
        ActivateAssembly(doc);SaveModel(doc,s);Mark("saved");
        return new{file,moved,stationary=s.Obj("before").I("components")-moved,removed=remove.Length,inserted=additions.Length,
            lost_mates=lost.Length,added_mates=links.Count,reused=reuse.Length,components=expected.Count,mates=names.Length,timings,saved=true,
            reopen="independent_session",report=report+".json"};
    }
}
}
