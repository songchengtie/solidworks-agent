using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
// Check occurrence connectivity, not rigidity. Intended rotations/slides are valid.
static class MateCoverage {
    internal static IEnumerable<string> Ends(D mate){
        string kind=mate.S("kind");
        if(kind=="width"){
            foreach(string field in new[]{"width_a","width_b","tab_a","tab_b"})
                yield return mate.Obj(field).S("key");
        }else{
            yield return mate.Obj("a").S("key");
            yield return mate.Obj("b").S("key");
            if(kind=="symmetric"&&!mate.Obj("plane").ContainsKey("assembly_plane"))
                yield return mate.Obj("plane").S("key");
        }
    }

    // For edits, retain the existing assembly as the starting set. Unrelated
    // subassemblies and patterns do not need to be mated a second time.
    internal static void Connect(HashSet<string> keys,IEnumerable<IEnumerable<string>> groups,
                                 IEnumerable<string> retained=null){
        var graph=keys.ToDictionary(k=>k,k=>new List<string>(),CI);
        foreach(var ends in groups){
            string first=null;
            foreach(string key in ends.Distinct(CI)){
                Check(keys.Contains(key),"unknown_binding",key);
                if(first==null){first=key;continue;}
                graph[first].Add(key);
                graph[key].Add(first);
            }
        }
        var seen=new HashSet<string>(retained??Enumerable.Empty<string>(),CI);
        if(seen.Count==0&&keys.Count>0)seen.Add(keys.First());
        var queue=new Queue<string>(seen);
        while(queue.Count!=0){
            foreach(var next in graph[queue.Dequeue()])
                if(seen.Add(next))queue.Enqueue(next);
        }
        if(seen.Count!=keys.Count)
            throw new JobError("assembly_disconnected","配合未连通，待连接实例 "+string.Join(", ",keys.Except(seen,CI).Take(8)));
    }
}

public sealed partial class Batch {
    // Poses() has compared suppression, IsFixed and identity with the rebuilt
    // assembly. Read the actual active mate endpoints both before save and on reopen.
    void VerifyMateCoverage(D s,Dictionary<string,ComponentState> expected,Dictionary<string,string> keys,
                            Tree tree,IEnumerable<Link> links){
        var active=new HashSet<string>(expected.Where(kv=>kv.Value.suppression!=0).Select(kv=>kv.Key),CI);
        if(active.Count<2)return;
        Check(active.Any(k=>!expected[k].fixed_position),"assembly_all_fixed","装配中的全部活动实例均被固定。");
        bool create=s.S("op")=="assembly_create";
        var inserted=new HashSet<string>(s.Items("insert",true).Select(item=>keys[item.S("key")]),CI);
        var retained=create?null:active.Except(inserted,CI).ToArray();
        var groups=new List<string[]>();
        foreach(var link in links){
            var feature=tree.Mates[link.Name];
            Check(Suppressed(feature)==false,"inactive_mate",link.Name+" 配合被压缩或无法确认启用状态");
            var mate=(IMate2)feature.GetSpecificFeature2();
            var owners=new HashSet<string>(CI);
            for(int i=0;i<mate.GetMateEntityCount();i++){
                string name=mate.MateEntity(i)?.ReferenceComponent?.Name2;
                if(name!=null&&active.Contains(name))owners.Add(name);
            }
            var wanted=MateCoverage.Ends(link.Spec).Select(k=>keys[k]);
            Check(owners.Count>=2&&owners.SetEquals(wanted),"wrong_mate_pair",link.Name+" 实际参与配合的实例与计划不符");
            groups.Add(owners.ToArray());
        }
        if(create||inserted.Count>0)MateCoverage.Connect(active,groups,retained);
        if(groups.Count==0){
            // Existing assemblies may have patterns and mates to assembly planes.
            Check(!create&&tree.Mates.Values.Any(f=>Suppressed(f)==false&&f.GetSpecificFeature2() is IMate2),
                  "assembly_mates_required","没有可核实的活动配合。");
        }
        C.Report("assembly.mate_coverage",new{active=active.Count,fixed_count=active.Count(k=>expected[k].fixed_position),
            verified_links=groups.Count,scope=create?"new_assembly":"edit",cold_reopen=C.Verify});
    }
}
}
