using System;
using System.Collections.Generic;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    static bool TraceCovers(string topic,D result){
        var flags=result.Obj("scopes");
        if(topic=="impact")return flags.B("impact");
        if(topic=="mates")return flags.B("full_mates")||flags.B("impact");
        if(topic=="instances")return result.S("file").EndsWith(".sldasm",StringComparison.OrdinalIgnoreCase);
        return new[]{"files","features","sketches","dimensions","external","references","issues","patterns","findings"}.Contains(topic);
    }
    static void TraceRows(string topic,D v,Action<string,string,object,string,string> emit){
        string root=v.S("file"),cfg=v.S("config");
        var context=v.Obj("context");
        if(topic=="findings"){Findings(v,emit);return;}
        if(topic=="references"){
            foreach(var row in v.Items("stored"))emit(row.S("file"),row.S("name"),row,null,null);
            return;
        }
        if(topic=="files"){
            foreach(var row in v.Items("files"))emit(row.S("file"),row.S("file"),row,row.S("config"),null);
            return;
        }
        if(new[]{"instances","mates","impact"}.Contains(topic)){
            foreach(var row in context.Items(topic)){
                string name=row.S("name"),file=row.V("file") as string??root;
                emit(file,name,row,row.V("config") as string,topic=="mates"?name:row.V("feature") as string);
            }
            return;
        }
        if(topic=="issues")foreach(var row in context.Items("issues"))emit(root,row.S("scope"),row,cfg,null);
        foreach(var rec in v.Items("records")){
            string file=rec.S("file"),config=rec.S("config");
            foreach(var item in rec.Items(topic=="external"?"references":topic)){
                var row=new D(item){{"config",config}};
                string label=item.S(topic=="issues"?"scope":"name");
                string feature=topic=="dimensions"?(item.V("owner") as D)?.V("name") as string:label;
                emit(file,label,row,config,feature);
            }
        }
    }
    static object ControlChange(string config,D run){
        var x=run.Obj("trial");var delta=run.Obj("delta");
        var removed=delta.Arr("removed").Select(Numbers).ToArray();
        var added=delta.Arr("added").Select(Numbers).ToArray();
        string effect="unknown";double? motion=null;
        if(removed.Length==1&&added.Length==1&&removed[0].Length==4&&added[0].Length==4&&removed[0][0]==added[0][0]){
            var a=removed[0];var b=added[0];
            int axis=(int)a[0];
            var indices=Enumerable.Range(1,3).Where(k=>Math.Abs(a[k]-b[k])>.00001).ToArray();
            if(indices.Length==1&&axis>=0&&axis<3){
                int k=indices[0];
                effect=k==3?"diameter":"center_"+"xyz".Remove(axis,1)[k-1];
                motion=Math.Round(b[k]-a[k],7);
            }
        }
        return new{config,from=x.N("from"),to=x.N("to"),unit=x.S("unit","mm"),restored=run.B("restored"),
            effect,change_mm=motion,removed,added,box_delta=delta.Arr("box_delta"),volume_delta=delta.N("volume_delta"),
            unrelated_dimensions=delta.I("unrelated_dimensions"),evidence="measured_trial"};
    }
}
}
