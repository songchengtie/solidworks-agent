using System;
using System.Collections.Generic;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
static partial class Program {
    static void PatternRows(string topic,D v,D step,Action<string,object,string,string> emit){
        string config=v.S("config"),linear=step.S("linear"),mirror=step.S("mirror");
        var source=v.Obj("recipe");
        var recipe=v.V("actual") as D??source;
        var frame=v.V("rebuilt") as D??v.Obj("baseline");
        if(topic=="patterns"){
            emit(linear,new{name=linear,config,kind="LocalLPattern",level="component",source_id=source.I("linear_id"),
                id=recipe.I("linear_id"),action=v.S("action"),axis=recipe.S("axis_kind"),parameters=recipe["parameters"],
                source_members=source["row"],members=recipe["row"]},config,linear);
            emit(mirror,new{name=mirror,config,kind="MirrorCompFeat",level="component",source_id=source.I("mirror_id"),
                id=recipe.I("mirror_id"),action=v.S("action"),plane=recipe.S("plane_kind"),inputs=recipe["inputs"],
                orientations=recipe["orientations"],source_members=source["mirror_members"],members=recipe["mirror_members"]},config,mirror);
        }
        if(topic=="probes")emit(linear,v.Obj("test").Obj("summary"),config,linear);
        if(topic=="fits")foreach(var fit in frame.Items("fits"))emit(fit.S("shaft"),new{config,fit},config,null);
    }
    // Compare a measured cylinder before a reversible part trial with a full bore in
    // assembly context. Never bind by the order of the dimensions, holes or occurrences.
    static bool SameCylinder(double[] row,double[] center,double[] axis,double diameter){
        int index=(int)row[0];
        if(index<0||index>2||Math.Abs(axis[index])<.9999999||Math.Abs(diameter-row[3])>.00001)return false;
        var values=center.Where((x,j)=>j!=index).ToArray();
        return Math.Abs(values[0]-row[1])<=.00001&&Math.Abs(values[1]-row[2])<=.00001;
    }
    static int JoinControls(D[] steps,int n,D trace,Func<string,string> read){
        var bores=trace.Obj("context").Items("impact").Where(b=>b.S("kind")=="bore").ToArray();
        var bindings=bores.ToDictionary(b=>b,b=>new List<D>());
        if(trace.B("rebuilt"))foreach(var item in steps.Where(x=>x.I("step")<n&&x.S("op")=="part"&&
                x.Obj("result").I("trials")>0&&!x.Obj("result").B("saved"))){
            string file=item.S("file");
            if(!bores.Any(b=>CI.Equals(b.S("file"),file)))continue;
            var trial=Parse(read(ReportName("part",item.I("step"))));
            var initial=trial.Obj("initial");string cfg=initial.S("config");
            var rec=trace.Items("records").SingleOrDefault(r=>CI.Equals(r.S("file"),file)&&r.S("config")==cfg&&r.V("owner")==null);
            if(rec==null||rec.V("config_rebuilt") is bool ok&&!ok||trial.B("commit")||
              !CI.Equals(trial.V("source_sha256") as string,rec.S("sha256")))continue;
            var candidates=bores.Where(b=>CI.Equals(b.S("file"),file)&&b.S("config")==cfg).ToArray();
            var prior=initial.Arr("cylinders").Select(Numbers).ToArray();
            foreach(var run in trial.Items("runs")){
                var x=run.Obj("trial");var change=Parse(Json(ControlChange(cfg,run)));
                if(!run.B("restored")||change.S("effect")=="unknown")continue;
                var before=Numbers(change.Arr("removed")[0]);
                string name=x.S("name");
                var dimensions=rec.Items("dimensions").Where(d=>CI.Equals(name,d.S("name"))).ToArray();
                if(dimensions.Length!=1)continue;
                var dim=dimensions[0];
                if(dim.V("value")==null||!(dim.V("driving") is bool driven&&driven)||dim.S("unit")!=change.S("unit")||
                   Math.Abs(dim.N("value")-x.N("from"))>.00001)continue;
                foreach(var group in candidates.GroupBy(b=>b.S("name"),CI)){
                    bool Matches(double[] cylinder,D b)=>SameCylinder(cylinder,b.Vec("local_center_mm"),b.Vec("local_axis"),b.N("diameter_mm"));
                    var unique=group.Where(b=>Matches(before,b)).ToArray();
                    if(unique.Length!=1)continue;
                    var bore=unique[0];
                    if(prior.Count(c=>Matches(c,bore))!=1)continue;
                    bindings[bore].Add(new D{{"step",item.I("step")},{"name",name},{"effect",change.S("effect")},
                        {"from",x.N("from")},{"to",x.N("to")},{"unit",change.S("unit")},{"change_mm",change["change_mm"]},
                        {"evidence","same_file_config_measured_cylinder"},{"assembly_motion","unknown"}});
                }
            }
        }
        foreach(var pair in bindings){
            pair.Key["controls"]=pair.Value.ToArray();
            pair.Key["control_evidence"]=pair.Value.Count==0?"unknown":"measured_part_trial";
        }
        return bindings.Sum(pair=>pair.Value.Count);
    }
}
}
