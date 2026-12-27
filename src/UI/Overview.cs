using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static BoardTrace.Ui;

namespace BoardTrace
{
    internal sealed class YieldPlot:FrameworkElement
    {
        readonly List<YieldRow> data;
        const double L=44,R=12,Top=9,Bottom=28;
        int hover=-1;
        public YieldPlot(List<YieldRow> series)
        {
            data=series.Skip(Math.Max(0,series.Count-14)).ToList();
            MouseLeave+=(s,e)=>{hover=-1;InvalidateVisual();};
            MouseMove+=(s,e)=>{
                if(data.Count==0)return;
                var pt=e.GetPosition(this);
                double w=Math.Max(1,ActualWidth-L-R);
                int i=Math.Max(0,Math.Min(data.Count-1,(int)Math.Round((pt.X-L)*(data.Count-1)/w)));
                if(hover==i)return;
                hover=i;InvalidateVisual();
            };
        }
        internal static void Label(DrawingContext ctx,string text,double x,double y,string tone=Muted,double size=11.5, bool right=false,bool heavy=false)
        {
            var font=new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"),FontStyles.Normal,heavy?FontWeights.SemiBold:FontWeights.Normal,FontStretches.Normal);
            var ft=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,font,size,B(tone),1.0);
            ctx.DrawText(ft,new Point(right?x-ft.Width:x,y-ft.Height/2));
        }
        protected override void OnRender(DrawingContext d)
        {
            double w=ActualWidth-L-R,h=ActualHeight-Top-Bottom;
            if(w<=60||h<25)return;
            d.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            if(data.Count==0){Label(d,"暂无可分析的测试记录",L+w*.25,Top+h/2);return;}
            double minimum=data.Min(x=>(double)Math.Min(x.FirstPass,x.FinalPass)*100/x.Tested);
            double step=minimum>=80?5:minimum>=60?10:minimum>=20?20:25;
            double start=100-4*step;
            double X(int i)=>L+(data.Count==1?.50:(double)i/(data.Count-1))*w;
            double Y(double y)=>Top+h*(100-y)/(100-start);
            for(int i=0;i<5;i++){
                double p=start+step*i;double y=Y(p);
                d.DrawLine(new Pen(B("#E7EDF1"),1),new Point(L,y),new Point(L+w,y));
                Label(d,p+"%",L-9,y,Muted,11,true);
            }
            int skip=Math.Max(1,(int)Math.Ceiling(data.Count*43/(w+24)));
            for(int i=0;i<data.Count;i++)if(i%skip==0||i==data.Count-1){
                if(i!=data.Count-1&&data.Count-i-1<skip&&i!=0)continue;
                string caption=data[i].Key.Substring(5).Replace('-','/');
                Label(d,caption,X(i)-15,Top+h+16,Muted,11);
            }
            void Series(bool last)
            {
                string color=last?Teal:Blue;
                var line=new StreamGeometry();var area=new StreamGeometry();
                var points=data.Select((v,i)=>new Point(X(i),Y(100d*(last?v.FinalPass:v.FirstPass)/v.Tested))).ToList();
                using(var c=line.Open()){c.BeginFigure(points[0],false,false);c.PolyLineTo(points.Skip(1).ToList(),true,false);}
                if(last)
                {
                    using(var c=area.Open()){c.BeginFigure(new Point(X(0),Top+h),true,true);c.PolyLineTo(points,true,false);c.LineTo(new Point(X(data.Count-1),Top+h),false,false);}
                    var paint=new LinearGradientBrush(Color.FromArgb(39,21,164,139),Color.FromArgb(1,21,164,139),90);
                    d.DrawGeometry(paint,null,area);
                }
                d.DrawGeometry(null,new Pen(B(color),2.1){LineJoin=PenLineJoin.Round},line);
                for(int i=0;i<data.Count;i++)
                {
                    double radius=i==hover?4:2.6;
                    d.DrawEllipse(B(White),new Pen(B(color),1.8),points[i],radius,radius);
                }
            }
            Series(true);Series(false);
            if(hover<0||hover>=data.Count)return;
            var row=data[hover];double x=X(hover);
            d.DrawLine(new Pen(B("#608396A4"),1),new Point(x,Top),new Point(x,Top+h));
            double pos=Math.Max(2,Math.Min(x+10>ActualWidth-163?x-164:x+10,ActualWidth-157));
            d.DrawRoundedRectangle(B("#F5143042"),null,new Rect(pos,5,155,83),7,7);
            Label(d,row.Key+"   ·   "+row.Tested+" 块",pos+12,21,White,12,false,true);
            Label(d,"直通率     "+CsvOut.Ratio(row.FirstPass,row.Tested),pos+12,46,"#BEDCFF",12);
            Label(d,"最终良率  "+CsvOut.Ratio(row.FinalPass,row.Tested),pos+12,68,"#9DECD9",12);
        }
    }
    internal sealed partial class Workspace
    {
        Border Kpi(string name,string value,string desc,string icon,string tone,string pale)
        {
            var p=Box("a * a","* a");
            p.Put(T(name,13,Dim,true));p.Put(PanelCard(Symbol(icon,B(tone),16),6,pale,"Transparent",7),0,1);
            p.Put(Number(value,28),1,0,1,2);
            p.Put(T(desc,12,Muted).Tip(desc),2,0,1,2);
            var card=PanelCard(p,0);card.Padding=new Thickness(17,11,15,13);
            return card;
        }
        Grid Kpis(Report report,bool home)
        {
            var grid=Box("*","* 13 * 13 * 13 *");
            var t=report.Total;
            grid.Put(Kpi("受测板数",Fmt(t.Tested),home?"全部 "+Fmt(report.Units.Count)+" 块  /  未测 "+Fmt(report.Units.Count-t.Tested):"按序列号去重","box",Blue,PaleBlue));
            grid.Put(Kpi("直通率",Pct(t.FirstPass,t.Tested),Fmt(t.FirstPass)+" 块首次通过","trend",Blue,PaleBlue),0,2);
            grid.Put(Kpi("最终良率",Pct(t.FinalPass,t.Tested),Fmt(t.FinalPass)+" 块最终通过","check",Teal,Mint),0,4);
            int a=S.Data.Repairs.Count(r=>r.Status=="OPEN"), b=S.Data.Repairs.Count(r=>r.Status=="FIXED");
            grid.Put(home?Kpi("在修工单",Fmt(a+b),a+" 待返修  /  "+b+" 待复核","repair",Amber,PaleAmber):
                Kpi("复测板数",Fmt(t.Retested),Fmt(t.Tested-t.FinalPass)+" 块末测未通过","trace",Amber,PaleAmber),0,6);
            return grid;
        }
        static FrameworkElement Legend(string name,string color)=>H(new Ellipse{Width=8,Height=8,Fill=B(color),VerticalAlignment=VerticalAlignment.Center}.Gap(0,0,6),T(name,12,Dim));
        Border TrendCard(Report report)
        {
            var g=Box("a *");
            var legend=H(Legend("直通率",Blue).Gap(0,0,14),Legend("最终良率",Teal));
            g.Put(Bar("良率趋势",legend,"最近 14 个首测日  ·  按板号统计"));
            g.Put(new YieldPlot(report.Days).Gap(0,12),1);
            return PanelCard(g,17);
        }
        Border DefectsCard(Report report)
        {
            var root=Box("a *");
            int sum=report.Defects.Sum(d=>d.Count);
            root.Put(Bar("测试不良分布",Pill(Fmt(sum)+" 次",Danger,PaleRed),report.Defects.Count>5?"前 5 类  ·  共 "+report.Defects.Count+" 类，按失败次数排序":"按失败记录次数排序"));
            if(sum==0)root.Put(Blank("暂无不良记录","测试失败后按不良代码汇总"),1);
            else
            {
                var list=Box("* * * * *");
                int idx=0;int high=report.Defects.Max(x=>x.Count);
                foreach(var d in report.Defects.Take(5))
                {
                    var row=Box("*","100 * 44");
                    row.Put(T(Show(d.Key,"未填代码"),12.7,Dim).Tip(Show(d.Key,"未填代码")+" · "+d.Boards+" 块板").Gap(0,0,8));
                    var bar=Box("*",d.Count+"* "+(high-d.Count)+"*");
                    bar.Put(PanelCard(null,0,idx==0?"#0B9284":"#77C9BB","Transparent",4));
                    var track=PanelCard(bar,0,"#ECF3F4","Transparent",4).HeightAs(8);track.VerticalAlignment=VerticalAlignment.Center;
                    row.Put(track,0,1);row.Put(T(d.Count.ToString(),13,Ink,true).AlignRight(),0,2);list.Put(row,idx++);
                }
                root.Put(list.Gap(0,8),1);
            }
            return PanelCard(root,17);
        }
        internal static string TraceWarnings(UnitTrace u)=>u.Warnings.Count==0?"无":string.Join("  ·  ",u.Warnings);
        internal static bool Active(Repair r)=>r.Status!="CLOSED";
        static EventRecord LastFailure(UnitTrace u)=>u.Events.LastOrDefault(e=>e.Result=="FAIL");
        Grid HomePage()
        {
            var report=S.All;
            var layout=Box("118 14 1.08* 14 *","1.75* 14 *");
            layout.Put(Kpis(report,true),0,0,1,3);
            if(report.Units.Count==0)
            {
                var empty=Blank("开始建立生产履历","把第一份烧录或测试文件拖到窗口中。支持 CSV、TSV 和 XLSX，预览确认后才会保存。",Act("选择文件",ChooseFiles,"primary","upload"));
                layout.Put(PanelCard(empty),2,0,3,3);return layout;
            }
            layout.Put(TrendCard(report),2);
            layout.Put(DefectsCard(report),2,2);
            var bottom=Box("a *");
            var candidates=report.Units.Where(u=>u.Warnings.Count!=0).ToList();
            bottom.Put(Bar("待核对的电路板",Act("全部 "+candidates.Count+" 块  →",()=>{ResetTrace();traceScope=1;Go(2);},"link").Id("all-warnings")).Gap(0,0,0,9));
            if(candidates.Count==0)bottom.Put(Blank("暂无待核对记录","当前数据未触发预设的追溯提醒"),1);
            else
            {
                var table=Table(("序列号",-1.1),("产品",-1),("批次",104),("固件",89),("末测",80),("待核对原因",-2.1),("最近事件",112),("追溯",66)).Id("home-table");
                table.Fill(candidates.Take(50).Select(u=>new LineItem(u,u.Sn,Show(u.Product),Show(u.Batch),Show(u.Firmware),ResultLabel(u),TraceWarnings(u),Clock(u.LastAt),"查看  ›")));
                table.Cursor=Cursors.Hand;
                table.PreviewMouseLeftButtonUp+=(s,e)=>{if(ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) is DataGridRow row && row.Item is LineItem item)TraceTo(((UnitTrace)item.Value).Sn);};
                table.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter&&table.Picked<UnitTrace>() is UnitTrace u){TraceTo(u.Sn);e.Handled=true;}};
                bottom.Put(table,1);
            }
            var card=PanelCard(bottom,0);card.Padding=new Thickness(17,10,17,10);
            layout.Put(card,4,0,1,3);
            return layout;
        }
        Criteria crit=new Criteria();
        int groupIndex;
        Report scoped;
        internal void ResetMetrics(){crit=new Criteria();groupIndex=0;scoped=null;}
        static ComboBox Dimension(IEnumerable<string> raw,string label,string current,bool missing)
        {
            var keys=raw.Select(x=>x??"").Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToList();
            int idx=missing?keys.IndexOf("")+1:current.Length==0?0:keys.IndexOf(current)+1;
            var box=Pick(new[]{"全部"+label}.Concat(keys.Select(x=>x.Length==0?"（未填写）":x)),idx);
            box.Tag=keys;return box;
        }
        static string DimensionValue(ComboBox selector,out bool missing)
        {
            string key=selector.SelectedIndex>0?((List<string>)selector.Tag)[selector.SelectedIndex-1]:"";
            missing=selector.SelectedIndex>0&&key=="";return key;
        }
        internal static string ScopeText(Criteria c)
        {
            string Field(string x,bool missing)=>missing?"未填":Show(x,"全部");
            return "产品 "+Field(c.Product,c.MissingProduct)+"   ·   批次 "+Field(c.Batch,c.MissingBatch)+"   ·   工位 "+Field(c.Station,c.MissingStation)+"   ·   首测 "+(c.From?.ToString("yyyy-MM-dd")??"不限")+" 至 "+(c.To?.ToString("yyyy-MM-dd")??"不限");
        }
        Grid YieldPage()
        {
            var result=scoped??Analytics.Calculate(S.Data,crit);
            var layout=Box("a 13 115 13 *");
            var filters=Box("a","1.2* 10 * 10 * 10 137 9 137 12 a");
            var products=Dimension(S.All.Units.Select(u=>u.Product),"产品",crit.Product,crit.MissingProduct).Id("product-filter");
            var batches=Dimension(S.All.Units.Select(u=>u.Batch),"批次",crit.Batch,crit.MissingBatch).Id("batch-filter");
            var stations=Dimension(S.All.Stations.Select(x=>x.Key),"工位",crit.Station,crit.MissingStation).Id("station-filter");
            var from=new DatePicker{SelectedDate=crit.From,FirstDayOfWeek=DayOfWeek.Monday}.Id("from-date");
            var to=new DatePicker{SelectedDate=crit.To,FirstDayOfWeek=DayOfWeek.Monday}.Id("to-date");
            filters.Put(Field("产品",products));filters.Put(Field("批次",batches),0,2);filters.Put(Field("测试工位",stations),0,4);
            filters.Put(Field("首测开始日",from),0,6);filters.Put(Field("首测结束日",to),0,8);
            void Apply()
            {
                var c=new Criteria{From=from.SelectedDate,To=to.SelectedDate};
                if(c.From>c.To)throw new ArgumentException("开始日不能晚于结束日。");
                c.Product=DimensionValue(products,out c.MissingProduct);c.Batch=DimensionValue(batches,out c.MissingBatch);
                c.Station=DimensionValue(stations,out c.MissingStation);
                BackgroundWork("按板号重算良率…",()=>Analytics.Calculate(S.Data,c),r=>{crit=c;scoped=r;Go(4);});
            }
            filters.Put(H(Act("应用",()=>Guard(Apply),"primary").Id("filter-apply"),Act("重置",()=>{ResetMetrics();Go(4);},"link").Gap(8)).Gap(0,20),0,10);
            layout.Put(PanelCard(filters,14));layout.Put(Kpis(result,false),2);
            var view=Box("a a * a");
            var groups=H();
            string[] labels={"按日期","按产品","按批次","按工位","不良代码","单板明细"};
            for(int i=0;i<labels.Length;i++){
                int ix=i;var btn=Act(labels[i],()=>{groupIndex=ix;scoped=result;Go(4);},groupIndex==i?"soft":"normal").Id("group-"+i);
                btn.Padding=new Thickness(12,6,12,6);groups.Put(btn.Gap(0,0,7));
            }
            var line=Box("a","* a");
            line.Put(groups);
            var export=Act(groupIndex==5?"导出本组板号":"导出分析报告",()=>SaveCsv("良率分析",groupIndex==5?CsvOut.Boards(result.Units.Where(u=>u.Tested),ScopeText(crit)):CsvOut.Analysis(result,ScopeText(crit))),"normal","download");
            line.Put(export,0,1);view.Put(line);
            view.Put(T(ScopeText(crit),12,Muted).Tip(ScopeText(crit)).Gap(0,12,0,12),1);
            if(result.Total.Tested==0)view.Put(Blank("该条件下没有测试记录","仅有烧录记录的电路板不计入受测板数。"),2);
            else if(groupIndex==5)
            {
                var detail=Table(("序列号",-1.1),("产品",-1),("批次",116),("首次",87),("末测",87),("复测",74),("首测时间",164),("整板待核",-1.3));
                detail.Fill(result.Units.Where(u=>u.Tested).Select(u=>new LineItem(u,u.Sn,Show(u.Product),Show(u.Batch),u.FirstPass?"通过":"未通过",ResultLabel(u),u.Retested?"是":"否",DateLabel(u.FirstTest),TraceWarnings(u))));
                detail.MouseDoubleClick+=(s,e)=>{if(detail.Picked<UnitTrace>() is UnitTrace u)TraceTo(u.Sn);};
                view.Put(detail,2);
            }
            else if(groupIndex==4)
            {
                var issues=Table(("不良代码",-1.5),("失败次数",-1),("涉及板数",-1),("失败次数占比",-1));
                int total=result.Defects.Sum(d=>d.Count);
                issues.Fill(result.Defects.Select(d=>new LineItem(d,Show(d.Key,"未填代码"),Fmt(d.Count),Fmt(d.Boards),CsvOut.Ratio(d.Count,total))));
                if(total==0)view.Put(Blank("没有测试失败","所选记录中没有不良项"),2);
                else view.Put(issues,2);
            }
            else
            {
                var list=new[]{result.Days,result.Products,result.Batches,result.Stations}[groupIndex];
                var table=Table((new[]{"首测日期","产品","批次","测试工位"}[groupIndex],-1.5),("受测板数",-1),("首次通过",-1),("直通率",-1),("最终通过",-1),("最终良率",-1),("复测板数",-1),("末测未过",-1)).Id("yield-table");
                table.Fill(list.Select(v=>new LineItem(v,Show(v.Key,"未填写"),Fmt(v.Tested),Fmt(v.FirstPass),CsvOut.Ratio(v.FirstPass,v.Tested),Fmt(v.FinalPass),CsvOut.Ratio(v.FinalPass,v.Tested),Fmt(v.Retested),Fmt(v.Tested-v.FinalPass))));
                view.Put(table,2);
            }
            view.Put(T(groupIndex==3?"按当前板号分工位，各工位板数不能直接相加。单独筛选工位时按本站首测日重算。":"按首测日期归组，计入后续复测。未限定工位时每个已测工位均须通过。单板追溯和提醒始终显示整板记录。",12,Muted,false,true).Gap(0,11),3);
            layout.Put(PanelCard(view,17),4);
            return layout;
        }
    }
}