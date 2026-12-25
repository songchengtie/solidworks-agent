using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Batch {
    static bool HasParent(object data,D parent){
        return data!=null&&Values(data).Cast<D>().Any(q=>q.I("id")==parent.I("id")&&CI.Equals(q.S("name"),parent.S("name")));
    }
    static D PatternParameters(IFeature f){
        var values=new D();
        var def=f.GetDefinition();
        object items;int count;
        if(def is ILocalLinearPatternFeatureData linear){
            values["d1"]=linear.D1TotalInstances;
            values["spacing_mm"]=linear.D1Spacing*1000;
            values["reverse"]=linear.D1ReverseDirection;
            values["d2"]=linear.D2TotalInstances;
            values["spacing2_mm"]=linear.D2Spacing*1000;
            values["seed_only"]=linear.D2PatternSeedOnly;
            values["skipped_count"]=linear.GetSkippedItemCount();
            count=linear.GetSeedComponentCount();items=linear.SeedComponentArray;
        }else if(def is ILocalCircularPatternFeatureData circular){
            values["d1"]=circular.TotalInstances;
            values["angle_deg"]=circular.Spacing*180/Math.PI;
            values["reverse"]=circular.ReverseDirection;
            values["equal_spacing"]=circular.EqualSpacing;
            values["second_direction"]=circular.Direction2;
            values["skipped_count"]=circular.GetSkippedItemCount();
            count=circular.GetSeedComponentCount();items=circular.SeedComponentArray;
        }else return null;
        values["seed_count"]=count;
        object[] seeds=Values(items);
        // SW returns feature objects, including a previous pattern when patterns are nested.
        // Do not treat a pattern used as a seed as one additional physical component.
        var names=seeds.Select(x=>x is IFeature feature?feature.Name:(x as IComponent2)?.Name2).ToArray();
        if(count>0&&names.Length==count&&names.All(x=>!String.IsNullOrEmpty(x))){
            values["seeds"]=names;
            values["seed_kinds"]=seeds.Select(x=>(x as IFeature)?.GetTypeName2()??"component").ToArray();
        }
        return values;
    }
    static void TracePatterns(IModelDoc2 d,TraceFile r){
        foreach(var f in r.features){
            string kind=f.S("kind"),name=f.S("name");
            if(!kind.Contains("Pattern")&&kind!="MirrorCompFeat"&&kind!="MirrorSolid")continue;
            if(kind=="ReferencePattern")continue;
            bool component=r.assembly&&(kind.StartsWith("Local",StringComparison.Ordinal)||kind=="MirrorCompFeat"||kind=="DerivedLPattern");
            var dims=r.dimensions.Where(x=>CI.Equals((x.V("owner") as D)?.S("name"),name))
                .Select(x=>new{name=x.S("name"),unit=x.S("unit"),value=x.V("value"),mode=x.S("mode")}).ToArray();
            var data=new D{{"name",name},{"kind",kind},{"id",f.I("id")},{"suppressed",f.V("suppressed")},
                {"level",component?"component":"feature"},{"dimensions",dims},{"parents",f.V("parents")}};
            r.patterns.Add(data);
            if(!component)continue;
            // A downstream mirror can add children to GetChildren. Require the component
            // to occur immediately under this feature and to name it as a native parent.
            var refs=r.features.Where(x=>ComponentNode(x.S("kind"))&&HasParent(x.V("subfeature_of"),f)).ToArray();
            var children=refs.Where(x=>HasParent(x.V("parents"),f)).Select(x=>x.S("name")).OrderBy(x=>x,CI).ToArray();
            data["members"]=children;
            data["by_parent"]=refs.SelectMany(x=>Values(x.V("parents")).Cast<D>())
                .Where(x=>HasParent(f.V("parents"),x)).GroupBy(x=>x.S("name"),CI)
                .Select(g=>new{seed=g.Key,members=g.Count()}).ToArray();
            data["direct_members"]=children.Length;
            data["downstream_count"]=f.V("children")==null?(int?)null:Values(f["children"]).Length;
            if(children.Length!=refs.Length)r.Issue(name,"pattern_members","树节点和父引用不一致");
            if(kind!="LocalLPattern"&&kind!="LocalCirPattern")continue;
            Observe(r,name,"pattern_definition",()=>{
                var feature=((IAssemblyDoc)d).FeatureByName(name) as IFeature;
                if(feature==null||feature.GetID()!=f.I("id"))throw new InvalidOperationException("阵列特征身份不一致");
                var parameters=PatternParameters(feature);
                data["parameters"]=parameters;
                if(parameters==null||!parameters.ContainsKey("seeds"))
                    r.Issue(name,"pattern_seeds","未能确认种子，不从名称推断");
            });
        }
    }
}
}
