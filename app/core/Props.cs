using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void PropsPlan(D s,HashSet<string> files){
        s.Only("op file config prop_config set delete");
        RequireDoc(s,files);
        s.S("config","");
        s.S("prop_config","");
        var seen=new HashSet<string>(CI);
        foreach(var x in s.Items("set",true)){
            x.Only("name value type");
            string name=x.S("name");
            Check(seen.Add(name),"duplicate_prop",name);
            x.S("value","");
            int t=x.I("type",30);
            Check(new[]{3,5,11,30,64}.Contains(t),"bad_prop_type",name+" type="+t);
        }
        foreach(var name in Strings(s.Arr("delete",true))){
            Check(!String.IsNullOrWhiteSpace(name),"bad_prop_name","属性名不能为空");
            Check(seen.Add(name),"prop_conflict",name+" 不能重复或同时 set 和 delete");
        }
    }
}
public sealed partial class Batch {
    static Dictionary<string,D> ReadCustomProps(IModelDoc2 doc,string propConfig){
        var mgr=(ICustomPropertyManager)doc.Extension.CustomPropertyManager[propConfig];
        Check(mgr!=null,"prop_manager","无法取得自定义属性管理器 "+propConfig);
        var result=new Dictionary<string,D>(CI);
        foreach(var name in Strings(mgr.GetNames())){
            string raw="",resolved="";bool wasResolved=false,link=false;
            int code=mgr.Get6(name,false,out raw,out resolved,out wasResolved,out link);
            int kind=mgr.GetType2(name);
            result[name]=new D{{"name",name},{"value",raw??""},{"resolved",resolved??""},{"type",kind},{"code",code}};
        }
        return result;
    }
    object Props(D s){
        string file=s.S("file"),propCfg=s.S("prop_config","");
        var sets=s.Items("set",true);
        var deletes=Strings(s.Arr("delete",true));
        bool write=sets.Length>0||deletes.Length>0;
        var doc=Open(s,write);
        var before=ReadCustomProps(doc,propCfg);
        if(write){
            RequireWrite(doc,C.FileOf(file));
            var mgr=(ICustomPropertyManager)doc.Extension.CustomPropertyManager[propCfg];
            Check(mgr!=null,"prop_manager",propCfg);
            foreach(var x in sets){
                string name=x.S("name"),val=x.S("value","");
                int kind=x.I("type",30);
                int rc=mgr.Add3(name,kind,val,1); // swCustomPropertyDeleteAndAdd
                Check(rc==0,"prop_set_failed",name+" Add3="+rc);
            }
            foreach(var name in deletes){
                if(before.ContainsKey(name)){
                    int rc=mgr.Delete2(name);
                    Check(rc==0,"prop_delete_failed",name+" Delete2="+rc);
                }
            }
            Check(doc.ForceRebuild3(false),"rebuild_failed",file);
            var after=ReadCustomProps(doc,propCfg);
            foreach(var x in sets){
                string name=x.S("name"),val=x.S("value","");
                Check(after.TryGetValue(name,out var row)&&row.S("value","")==val,"prop_mismatch",name);
            }
            foreach(var name in deletes)Check(!after.ContainsKey(name),"prop_not_deleted",name);
            SaveModel(doc,s);
            string tag="props-"+(C.Index+1);
            C.Save(tag,new{file,config=Active(doc),prop_config=propCfg,before,after,saved=true});
            return new{file,config=Active(doc),prop_config=propCfg,count=after.Count,set=sets.Length,deleted=deletes.Length,saved=true,report=tag+".json"};
        }
        string rtag="props-"+(C.Index+1);
        C.SaveArtifact(rtag,new{file,config=Active(doc),prop_config=propCfg,props=before,saved=false});
        return new{file,config=Active(doc),prop_config=propCfg,count=before.Count,saved=false,report=rtag+".json"};
    }
    object ColdProps(IModelDoc2 doc,D s,D saved,string hash){
        string file=s.S("file"),propCfg=s.S("prop_config","");
        var actual=ReadCustomProps(doc,propCfg);
        var expected=saved.Obj("after");
        Check(actual.Count==expected.Count,"prop_count_changed",file);
        var verified=new D();
        foreach(var x in s.Items("set",true)){
            string name=x.S("name"),val=x.S("value","");
            Check(actual.TryGetValue(name,out var row)&&row.S("value","")==val,"prop_verify_mismatch",name);
            verified[name]=row;
        }
        foreach(var name in Strings(s.Arr("delete",true)))
            Check(!actual.ContainsKey(name),"prop_verify_exists",name);
        var stats=new{file,hash,config=Active(doc),prop_config=propCfg,count=actual.Count,verified_props=verified};
        C.Save("checked-"+(C.Index+1),stats);
        return stats;
    }
}
}
