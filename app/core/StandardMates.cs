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
    IFeature MakeStandard(IModelDoc2 doc,string name,int type,int alignment,bool locked,bool flip,double distance,
                          IFace2 left,IFace2 right,string leftId,string rightId){
        var asm=(IAssemblyDoc)doc;
        var sel=(ISelectionMgr)doc.SelectionManager;
        doc.ClearSelection2(true);
        try{
            var mark=sel.CreateSelectData();mark.Mark=1;
            Check(((IEntity)left).Select4(false,mark)&&((IEntity)right).Select4(true,mark),"face_selection",name);
            Check(sel.GetSelectedObjectCount2(-1)==2&&sel.GetSelectedObjectCount2(1)==2,"selection_count",name);
            object[] pair={sel.GetSelectedObject6(1,1),sel.GetSelectedObject6(2,1)};
            SameFace(doc,pair[0],EntityOwner(left),leftId);
            SameFace(doc,pair[1],EntityOwner(right),rightId);
            // SW 2024 accepts the verified preselection. Supplying a second EntitiesToMate array
            // for the same coincident mate returned null on the BR fixture.
            IFeature ft;
            switch(type){
                case 0:
                    var plane=(ICoincidentMateFeatureData)asm.CreateMateData(0);
                    plane.MateAlignment=alignment;ft=asm.CreateMate(plane) as IFeature;break;
                case 1:
                    var axis=(IConcentricMateFeatureData)asm.CreateMateData(1);
                    axis.MateAlignment=alignment;axis.LockRotation=locked;ft=asm.CreateMate(axis) as IFeature;break;
                case 2:
                    var perp=(IPerpendicularMateFeatureData)asm.CreateMateData(2);
                    ft=asm.CreateMate(perp) as IFeature;break;
                case 3:
                    var parallel=(IParallelMateFeatureData)asm.CreateMateData(3);
                    parallel.MateAlignment=alignment;ft=asm.CreateMate(parallel) as IFeature;break;
                case 4:
                    var tan=(ITangentMateFeatureData)asm.CreateMateData(4);
                    tan.MateAlignment=alignment;ft=asm.CreateMate(tan) as IFeature;break;
                case 5:
                    var dist=(IDistanceMateFeatureData)asm.CreateMateData(5);
                    doc.ClearSelection2(true);
                    dist.EntitiesToMate=pair.Select(x=>new DispatchWrapper(x)).ToArray();
                    dist.IsAdvancedMate=false;dist.MateAlignment=alignment;
                    dist.FlipDimension=flip;dist.Distance=distance;
                    ft=asm.CreateMate(dist) as IFeature;break;
                case 6:
                    var ang=(IAngleMateFeatureData)asm.CreateMateData(6);
                    doc.ClearSelection2(true);
                    ang.EntitiesToMate=pair.Select(x=>new DispatchWrapper(x)).ToArray();
                    ang.IsAdvancedMate=false;ang.MateAlignment=alignment;
                    ang.FlipDimension=flip;ang.Angle=distance;
                    ft=asm.CreateMate(ang) as IFeature;break;
                default:throw new JobError("unsupported_mate",name);
            }
            Check(ft!=null,"mate_failed",name+" CreateMate 未返回新特征");
            return ft;
        }finally{doc.ClearSelection2(true);}
    }
    // Restrict suspended refresh and implicit rebuilds to the placement batch. Always perform an explicit final rebuild.
    void WithDeferredUpdates(IModelDoc2 doc,Action work){
        var fm=(IFeatureManager)doc.FeatureManager;
        var asm=(IAssemblyDoc)doc;
        var view=doc.ActiveView as IModelView;
        bool tree=fm.EnableFeatureTree,window=fm.EnableFeatureTreeWindow,graphics=view!=null&&view.EnableGraphicsUpdate;
        bool deferred=asm.EnableAssemblyRebuild;
        C.Report("updates.begin",new{tree,window,graphics,deferred});
        try{
            fm.EnableFeatureTreeWindow=false;fm.EnableFeatureTree=false;
            if(view!=null)view.EnableGraphicsUpdate=false;
            asm.EnableAssemblyRebuild=true;
            work();
        }finally{
            var failed=new List<string>();
            void Restore(string label,Action set,Func<bool> verify){
                try{set();if(!verify())failed.Add(label);}
                catch(Exception e){failed.Add(label+" "+e.Message);}
            }
            Restore("rebuild",()=>asm.EnableAssemblyRebuild=deferred,()=>asm.EnableAssemblyRebuild==deferred);
            if(view!=null)Restore("graphics",()=>view.EnableGraphicsUpdate=graphics,()=>view.EnableGraphicsUpdate==graphics);
            Restore("tree",()=>fm.EnableFeatureTree=tree,()=>fm.EnableFeatureTree==tree);
            Restore("window",()=>fm.EnableFeatureTreeWindow=window,()=>fm.EnableFeatureTreeWindow==window);
            C.Report("updates.end",new{failed});
            Check(failed.Count==0,"restore_failed",Json(failed));
        }
    }
}
}
