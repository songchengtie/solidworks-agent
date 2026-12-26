using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;
namespace SwJob {
public sealed partial class Plan {
    static void StockPlan(D item,SortedDictionary<string,string> files){
        item.Only("file config revision origin sha256 head diameter_mm length_mm head_diameter_mm head_height_mm key_mm nut grip_mm nut_height_mm nut_af_mm");
        string file=Base(item.S("file"));
        Check(file.EndsWith(".sldprt",StringComparison.OrdinalIgnoreCase)&&files.TryGetValue(file,out var sha)&&
              CI.Equals(item.S("sha256"),sha),"stock_hash",file+" 版本摘要与输入不一致");
        item.S("config");item.S("origin");item.S("revision");
        Check(item.S("head")=="socket_cap","stock_head","当前验过的是带直圆柱头的内六角参考件");
        Check(item.N("diameter_mm")>0&&item.N("length_mm")>0&&item.N("head_diameter_mm")>item.N("diameter_mm")&&
              item.N("head_height_mm")>0&&item.N("key_mm")>0&&item.N("key_mm")<item.N("head_diameter_mm"),"stock_spec",file);
        Check(item.ContainsKey("nut"),"stock_nut","须明确有无螺母");
        if(item.B("nut")){
            Check(item.N("grip_mm")>0&&item.N("nut_height_mm")>0&&
                  item.N("grip_mm")+item.N("nut_height_mm")<item.N("length_mm")&&item.N("nut_af_mm")>item.N("diameter_mm"),"stock_grip",file);
        }else Check(!new[]{"grip_mm","nut_height_mm","nut_af_mm"}.Any(item.ContainsKey),"stock_grip","单螺钉不能携带组合件尺寸");
    }
    static void CatalogPlan(D step,SortedDictionary<string,string> files){
        step.Only("op items");
        var items=step.Items("items");
        var ids=new HashSet<string>(CI);
        Check(items.Length>0&&items.Length<=1000,"stock_count","标准件数量应为 1 到 1000");
        foreach(var x in items){
            StockPlan(x,files);
            Check(ids.Add(x.S("file")+"|"+x.S("config")),"duplicate_stock",x.S("file"));
        }
    }
    static void ReusePlan(D step,SortedDictionary<string,string> files){
        foreach(var x in step.Items("insert",true).Where(y=>y.ContainsKey("reuse"))){
            var entry=x.Obj("reuse");StockPlan(entry,files);
            Check(CI.Equals(x.S("file"),entry.S("file"))&&x.S("config")==entry.S("config"),"stock_identity",x.S("key"));
        }
    }
}
public sealed partial class Batch {
    // Deliberately narrow geometry contract: the project's +X socket-cap screw, optionally
    // with a single integral representation of a hex nut. No guess about pitch or grade.
    static double HexSize(IEnumerable<Surface> sides,string label){
        var faces=sides.ToArray();
        Check(faces.Length==6,"stock_hex",label+" 六角面数量 "+faces.Length);
        double d=Math.Abs(Dot(faces[0].Axis,faces[0].Point));
        foreach(var p in faces){
            Near(Math.Abs(Dot(p.Axis,p.Point)),d,.0001,label+" 对边");
            var cos=faces.Select(q=>Dot(p.Axis,q.Axis)).OrderBy(x=>x).ToArray();
            Near(cos,new[]{-1.0,-.5,-.5,.5,.5,1},.00001,label+" 六角方向");
        }
        return 2*d;
    }
    static D StockGeometry(IEnumerable<IBody2> bodies,D entry){
        string file=entry.S("file");bool nut=entry.B("nut");
        var list=bodies.ToArray();
        Check(list.Length==1,"stock_bodies",file);
        var faces=Values(list[0].GetFaces()).Cast<IFace2>().Select(Surface.Read).ToArray();
        Check(faces.All(x=>x!=null),"stock_profile","不支持带曲面、修饰实体或倒角的头型 "+file);
        var cylinders=faces.Where(x=>x.Cylinder).OrderByDescending(x=>x.Radius).ToArray();
        Check(cylinders.Length==(nut?3:2)&&cylinders.All(x=>!x.Inner&&Math.Abs(x.Axis[0])>.9999999&&
            Math.Abs(x.Point[1])<.0001&&Math.Abs(x.Point[2])<.0001),"stock_axis",file);
        double[] Interval(Surface face){
            var ends=Rims(face);
            Check(ends!=null,"stock_cylinder",file+" 轴段不完整");
            return ends.Select(x=>x[0]).OrderBy(x=>x).ToArray();
        }
        var head=Interval(cylinders[0]);
        var rod=cylinders.Skip(1).Select(Interval).OrderBy(x=>x[0]).ToArray();
        double diameter=cylinders[1].Radius*2,headDiameter=cylinders[0].Radius*2;
        double length=rod.Last()[1];
        Near(head[1],0,.0001,file+" 头下平面");
        Near(rod[0][0],0,.0001,file+" 光杆起点");
        Near(diameter,entry.N("diameter_mm"),.0001,file+" 杆径");
        Near(headDiameter,entry.N("head_diameter_mm"),.0001,file+" 头径");
        Near(-head[0],entry.N("head_height_mm"),.0001,file+" 头高");
        Near(length,entry.N("length_mm"),.0001,file+" 长度");
        var sides=faces.Where(x=>!x.Cylinder&&Math.Abs(x.Axis[0])<.00001).ToArray();
        var inner=sides.Where(x=>Dot(x.Axis,x.Point)<0);
        var outer=sides.Where(x=>Dot(x.Axis,x.Point)>0).ToArray();
        double key=HexSize(inner,file+" 内六角");
        Near(key,entry.N("key_mm"),.0001,file+" 内六角");
        var result=new D{{"file",file},{"config",entry.S("config")},{"head","socket_cap"},{"diameter_mm",diameter},
            {"length_mm",length},{"head_diameter_mm",headDiameter},{"head_height_mm",-head[0]},{"key_mm",key},{"nut",nut},
            {"rod_mm",rod},{"axis","+X"},{"thread_pitch","unverified"},{"grade","unverified"}};
        if(nut){
            Near(cylinders[2].Radius*2,diameter,.0001,file+" 螺母后杆径");
            double grip=rod[0][1],height=rod[1][0]-grip,af=HexSize(outer,file+" 螺母");
            Near(grip,entry.N("grip_mm"),.0001,file+" 夹厚");
            Near(height,entry.N("nut_height_mm"),.0001,file+" 螺母厚度");
            Near(af,entry.N("nut_af_mm"),.0001,file+" 螺母对边");
            result["grip_mm"]=grip;result["nut_height_mm"]=height;result["nut_af_mm"]=af;
        }else Check(outer.Length==0,"stock_nut",file+" 检出外六角");
        return result;
    }
    object Stock(D s){
        var results=new List<object>();
        foreach(var entry in s.Items("items")){
            C.CancelPoint();Guard();
            string file=entry.S("file");
            Check(CI.Equals(FileHash(C.FileOf(file)),entry.S("sha256")),"stock_hash",file);
            StoredReferences(file);
            var doc=Open(entry,false);
            Check(doc.IsOpenedReadOnly()&&doc.ForceRebuild3(false),"stock_read",file);
            Check(doc.Extension.ListExternalFileReferencesCount()==0,"stock_external",file);
            var tree=Walk(doc,true);
            tree.RequireClean(file);
            var measured=StockGeometry(Values(((IPartDoc)doc).GetBodies2(0,false)).Cast<IBody2>(),entry);
            results.Add(new{entry,measured,sketches=tree.Sketches,dimensions=tree.Dims.Count,config=Active(doc)});
            doc=null;tree=null;Close();
        }
        string tag="stock-"+(C.Index+1);
        C.SaveArtifact(tag,new{items=results});
        return new{stock=results.Count,report=tag+".json",verified="sha256_config_geometry",procurement="unverified"};
    }
    object[] VerifyReuse(IModelDoc2 doc,D step,Dictionary<string,string> keys,Dictionary<string,IComponent2> components){
        var checks=new List<object>();
        foreach(var group in step.Items("insert",true).Where(x=>x.ContainsKey("reuse")).GroupBy(x=>Json(x.Obj("reuse")))){
            var entry=group.First().Obj("reuse");
            string file=entry.S("file"),config=entry.S("config");
            Check(CI.Equals(FileHash(C.FileOf(file)),entry.S("sha256")),"stock_hash",file);
            bool checkedDocument=false;
            foreach(var x in group){
                string name=keys[x.S("key")];
                var c=Member(components,name);
                Check(CI.Equals(c.GetPathName(),C.FileOf(file))&&c.ReferencedConfiguration==config&&!c.IsVirtual,
                    "stock_identity",name);
                if(!checkedDocument){
                    var part=c.GetModelDoc2() as IModelDoc2;
                    Check(part!=null&&Same(part.GetPathName(),C.FileOf(file))&&Active(part)==config&&
                        part.Extension.ListExternalFileReferencesCount()==0,"stock_document",name+" 引用或活动配置未核实");
                    Walk(part).RequireClean(file);
                    checkedDocument=true;
                }
                var geometry=StockGeometry(Values(c.GetBodies2(0)).Cast<IBody2>(),entry);
                checks.Add(new{instance=name,entry,geometry,assembly=Leaf(doc),mechanical_evidence="unverified"});
            }
        }
        return checks.ToArray();
    }
}
}
