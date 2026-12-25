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

public sealed partial class Plan {
    static void PlacementInfo(D x){
        string tag=x.S("installation","unknown");
        Check(new[]{"unknown","placeholder","pending_fastener","moving","reference"}.Contains(tag),
            "installation_claim","不能凭输入清单判定已安装 "+tag);
        x.S("module","");x.S("role","");
    }
}
public sealed partial class Batch {
    // This index is evidence for a later mechanical audit. SW constraints never imply physical attachment.
    static object Placements(IEnumerable<D> source,string idField,Dictionary<string,string> keys,
                            Dictionary<string,ComponentState> expected,HashSet<string> checkedConstraints){
        return source.Select(x=>{
            string key=x.S(idField),name=keys[key];var c=expected[name];
            return new{key,instance=name,c.file,c.config,c.pose,c.fixed_position,
                module=x.S("module",""),role=x.S("role",""),intent=x.S("installation","unknown"),
                sw_fully_constrained_verified=checkedConstraints.Contains(key),mechanical_evidence="unverified"};
        }).ToArray();
    }
    static object MateEvidence(Link v){
        var s=v.Spec;string kind=s.S("kind");
        double? radial=null;
        double? ratioNumerator=kind=="gear"?s.N("ratio_numerator"):(double?)null;
        double? ratioDenominator=kind=="gear"?s.N("ratio_denominator"):(double?)null;
        double? pitchDiameter=kind=="rack_pinion"?s.N("diameter"):(double?)null;
        if(kind=="concentric"){
            var a=s.Obj("a");var b=s.Obj("b");
            if(a.B("inner")!=b.B("inner"))radial=(a.B("inner")?1:-1)*(a.N("radius")-b.N("radius"));
        }
        return new{mate=v.Name,kind,role=s.S("role",""),reason=s.S("reason",""),first=v.Left,second=v.Right,
            nominal_distance_mm=kind=="coincident"?(double?)0:kind=="distance"?(double?)s.N("distance"):kind=="limit_distance"?(double?)s.N("distance",s.N("min_distance")):null,
            min_distance_mm=kind=="limit_distance"?(double?)s.N("min_distance"):null,
            max_distance_mm=kind=="limit_distance"?(double?)s.N("max_distance"):null,
            nominal_angle_deg=kind=="angle"?(double?)s.N("angle_deg"):kind=="limit_angle"?(double?)s.N("angle_deg",s.N("min_angle_deg")):null,
            min_angle_deg=kind=="limit_angle"?(double?)s.N("min_angle_deg"):null,
            max_angle_deg=kind=="limit_angle"?(double?)s.N("max_angle_deg"):null,
            nominal_radial_clearance_mm=radial,
            gear_ratio_numerator=ratioNumerator,gear_ratio_denominator=ratioDenominator,
            rack_pinion_diameter_mm=pitchDiameter,face_pair_checked=kind!="gear"&&kind!="rack_pinion",
            entity_pair_checked=true,proof="links",mechanical_evidence="unverified"};
    }
    static object ExistingMateEvidence(Recipe r){
        return new{mate=r.name,kind=r.type,role="原装配配合复建",reason="沿用原模型，未核实机械用途",
            first=r.a.component,second=r.b.component,nominal_distance_mm=r.type==0?(double?)0:r.type==5?r.distance*1000:(double?)null,
            face_pair_checked=true,proof="recipes",mechanical_evidence="unverified"};
    }
}
}
