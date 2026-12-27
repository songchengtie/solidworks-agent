using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using D=System.Collections.Generic.Dictionary<string,object>;
using static SwJob.Util;

namespace SwJob {
public sealed partial class Batch {
    // Explicit coordinates opt out of the sheet format anchor unless requested otherwise.
    internal static bool UseBomAnchor(D spec)=>spec.B("use_anchor",
        !spec.ContainsKey("x_mm")&&!spec.ContainsKey("y_mm"));

    // Corner 4 is bottom right. A corner beyond the right or bottom edge
    // can still be part of a visible table, so always measure those cases.
    internal static bool BomDefinitelyOutside(D spec,double heightMm)=>!UseBomAnchor(spec)&&
        (spec.N("x_mm",410)<=0||spec.N("y_mm",62)>=heightMm);

    internal static double[] TableOutline(double[] xy,double width,double height,int corner){
        if(xy==null||xy.Length<2||!(width>0&&height>0)||corner<1||corner>4)return null;
        double x=xy[0],y=xy[1];
        if(corner==2||corner==4)x-=width;
        if(corner==1||corner==2)y-=height;
        return new[]{x,y,x+width,y+height};
    }
    internal static D BalloonSummary(string[] items,string[] balloons,int unread,int expected){
        var unique=new HashSet<string>(items,StringComparer.Ordinal);
        var observed=new HashSet<string>(balloons,StringComparer.Ordinal);
        bool valid=items.Length>0&&unread==0&&unique.Count==items.Length&&balloons.Length==expected&&
                   !items.Any(string.IsNullOrWhiteSpace)&&!balloons.Any(string.IsNullOrWhiteSpace);
        var extra=observed.Except(unique).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        var missing=items.Where(x=>!observed.Contains(x)).ToArray();
        bool verified=valid&&extra.Length==0;
        // Item numbers only. A matching label does not prove where its leader terminates.
        return new D{{"state",!verified?"review":missing.Length==0?"all_numbers_seen":"missing_numbers"},
            {"item_numbers",items},{"balloon_numbers",balloons},{"matched_count",unique.Count(observed.Contains)},
            {"missing_numbers",verified?missing:null},{"unexpected_numbers",extra},{"unread",unread}};
    }

    D ReadBalloonNumbers(IBomTableAnnotation bill,IView view,string config,int expected){
        var tab=(ITableAnnotation)bill;
        var items=new List<string>();var labels=new List<string>();
        int unread=0;
        try{
            int heads=tab.GetHeaderCount(),style=tab.GetHeaderStyle(),rows=tab.RowCount;
            int start=style==(int)swTableHeaderPosition_e.swTableHeader_Top?heads:0;
            int end=style==(int)swTableHeaderPosition_e.swTableHeader_Bottom?rows-heads:rows;
            if(rows!=tab.TotalRowCount||end-start!=rows-heads)
                return new D{{"state","review"},{"reason","row_scope"}};
            for(int row=start;row<end;row++){
                C.CancelPoint();
                int count=bill.GetComponentsCount2(row,config,out string number,out _);
                if(count<=0||string.IsNullOrWhiteSpace(number)){unread++;continue;}
                items.Add(number.Trim());
            }
            foreach(object obj in Values(view.GetNotes())){
                if(!(obj is INote note)){unread++;continue;}
                if(!note.IsBomBalloon())continue;
                // INote uses swDetailingNoteTextContent_e. Its item-number value is
                // different from the one on BalloonOptions and must not accept custom labels.
                if(note.GetBomBalloonTextStyle(true)!=(int)swDetailingNoteTextContent_e.swDetailingNoteTextItemNumber){
                    unread++;continue;
                }
                string text=note.GetBomBalloonText(true);
                if(string.IsNullOrWhiteSpace(text)){unread++;continue;}
                labels.Add(text.Trim());
            }
            return BalloonSummary(items.ToArray(),labels.ToArray(),unread,expected);
        }catch(Exception e)when(OptionalRead(e)){
            return new D{{"state","review"},{"reason","read_failed"},{"error",Err(e)}};
        }
    }

    void VerifyTableBounds(D report,IBomTableAnnotation bill,D spec,double sheetWmm,double sheetHmm){
        report.Remove("outline_mm");report.Remove("location_review");
        var tab=(ITableAnnotation)bill;
        var annotation=tab.GetAnnotation() as IAnnotation;
        Check(annotation!=null,"drawing_bom_unverified","未取得明细栏标注");
        var pos=Times(Numbers(annotation.GetPosition()).Take(2).ToArray(),1000);
        double x=spec.N("x_mm",410),y=spec.N("y_mm",62);
        bool prefer=UseBomAnchor(spec),anchored=tab.Anchored;
        int rows=tab.RowCount,cols=tab.ColumnCount,corner=tab.AnchorType;
        Check(rows>0&&cols>0&&pos.Length==2,"drawing_bom_unverified","未取得明细栏行列或位置");
        Check(!anchored||prefer,"drawing_bom_anchor","要求坐标放置，明细栏却吸附到图纸锚点");
        Check(anchored||(Math.Abs(pos[0]-x)<=0.02&&Math.Abs(pos[1]-y)<=0.02),
            "drawing_bom_position","明细栏实际位置与请求不一致");
        report["rows"]=rows;report["columns"]=cols;report["use_anchor"]=prefer;
        report["anchored"]=anchored;report["anchor_type"]=corner;
        report["requested_mm"]=new[]{x,y};report["position_mm"]=pos;
        int index=0,blocks=0,first=0,last=0;
        int split=tab.GetSplitInformation(ref index,ref blocks,ref first,ref last);
        if(split==0&&blocks<=1&&rows==tab.TotalRowCount&&cols==tab.TotalColumnCount){
            double w=1000*Enumerable.Range(0,cols).Sum(tab.GetColumnWidth);
            double h=1000*Enumerable.Range(0,rows).Sum(tab.GetRowHeight);
            var box=TableOutline(pos,w,h,corner);
            string where=SheetLocation(box,sheetWmm,sheetHmm);
            Check(where!="unknown","drawing_bom_unverified","未取得明细栏范围");
            Check(where!="outside","drawing_bom_outside_sheet","明细栏完全在图纸之外");
            report["outline_mm"]=box;report["sheet_location"]=where;
        }else{
            report["sheet_location"]="unknown";report["location_review"]="split_or_hidden";
        }
    }

    void VerifyDrawingTable(D report,IBomTableAnnotation bill,IView view,D spec,string cfg,
                            double sheetWmm,double sheetHmm,List<D> views){
        // A graphics retry can rebuild the sheet. Recheck the final state at export.
        VerifyTableBounds(report,bill,spec,sheetWmm,sheetHmm);
        if(report.TryGetValue("outline_mm",out object bounds)){
            var box=(double[])bounds;
            report["overlapping_view_boxes"]=views.Where(v=>{
                var viewBox=Numbers(v["outline_mm"]);
                return box[2]>viewBox[0]&&box[3]>viewBox[1]&&box[0]<viewBox[2]&&box[1]<viewBox[3];
            }).Select(v=>v.S("name")).ToArray();
        }
        if(!spec.B("auto_balloons",true)){
            report["number_coverage"]=new D{{"state","not_requested"}};
        }else if(!report.ContainsKey("balloon_error")){
            report["number_coverage"]=ReadBalloonNumbers(bill,view,spec.B("top_only",true)?cfg:"",report.I("balloons"));
        }else report["number_coverage"]=new D{{"state","review"},{"reason","generation_failed"}};
    }
}
}
