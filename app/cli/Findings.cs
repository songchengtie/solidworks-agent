using System;
using System.Collections.Generic;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    // Short index of observations in a trace, with enough keys for an exact detail query.
    // A successful trace is not a judgment about manufacturing, load, or design intent.
    static void Findings(D trace,Action<string,string,object,string,string> emit){
        string root=trace.S("file"),rootCfg=trace.S("config");
        var ctx=trace.Obj("context");
        if(!trace.B("rebuilt"))emit(root,root,new{config=rootCfg,reason="rebuild_failed",topic="steps"},rootCfg,null);
        foreach(var m in ctx.Items("mates")){
            string file=m.S("file"),cfg=m.S("config"),name=m.S("name");
            var ends=m.Items("entities").Select(x=>x.V("component")).ToArray();
            if(m.I("error")!=0)emit(file,name,new{config=cfg,reason=m.B("warning")?"mate_warning":"mate_error",
                code=m.I("error"),suppressed=m.V("suppressed"),ends,topic="mates"},cfg,name);
            if(m.V("suppressed") is bool suppressed&&!suppressed&&m.I("error")==0&&
              m.V("axial") is D axial&&axial.S("engagement")=="cannot_reach_selected_bore")
                emit(file,name,new{config=cfg,reason="selected_bore_out_of_reach",ends,solid_gap_mm=axial.N("solid_gap_mm"),
                    topic="mates",scope="selected_bore_only"},cfg,name);
        }
        foreach(var rec in trace.Items("records")){
            string file=rec.S("file"),cfg=rec.S("config");
            foreach(var f in rec.Items("features").Where(x=>x.I("error")!=0)){
                string name=f.S("name");
                emit(file,name,new{config=cfg,reason=f.B("warning")?"feature_warning":"feature_error",
                    code=f.I("error"),kind=f.S("kind"),suppressed=f.V("suppressed"),topic="features"},cfg,name);
            }
            foreach(var sketch in rec.Items("sketches").Where(x=>x.I("status",-1)!=3||x.I("fixed",-1)!=0)){
                string name=sketch.S("name");
                string reason=sketch.I("status",-1)!=3?"sketch_not_fully_defined":
                    sketch.I("fixed",-1)>0?"fixed_relation":"sketch_relations_unknown";
                emit(file,name,new{config=cfg,reason,status=sketch.V("status"),state=sketch.V("state"),
                    owner=(sketch.V("owner") as D)?.V("name"),fixed_relations=sketch.V("fixed"),topic="sketches"},cfg,name);
            }
            foreach(var issue in rec.Items("issues"))emit(file,issue.S("scope"),new{config=cfg,reason="unknown",
                field=issue.S("reason"),topic="issues"},cfg,issue.S("scope"));
        }
        foreach(var issue in ctx.Items("issues"))emit(root,issue.S("scope"),new{config=rootCfg,reason="unknown",
              field=issue.S("reason"),topic="issues"},rootCfg,issue.S("scope"));
    }
}
}
