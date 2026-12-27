using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static BoardTrace.Ui;

namespace BoardTrace
{
    internal sealed partial class Workspace
    {
        string traceQuery="",traceSelection="";
        int traceScope;
        bool focusTrace;
        long traceEvent;
        internal void ResetTrace(){traceQuery=traceSelection="";traceScope=0;focusTrace=false;traceEvent=0;}
        internal void TraceTo(string sn,bool focus=false,long evt=0)
        {
            ResetTrace();traceSelection=sn;traceQuery=sn;focusTrace=focus;traceEvent=evt;Go(2);
        }
        static bool Has(string value,string query)=>value!=null&&value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        static bool Matches(UnitTrace u,string q)=>q.Length==0||Has(u.Sn,q)||Has(u.Product,q)||Has(u.Batch,q)||Has(u.Firmware,q)||
            u.Events.Any(e=>Has(e.Station,q)||Has(e.Operator,q)||Has(e.Defect,q)||Has(e.Firmware,q)||Has(e.SourceFile,q));
        static List<UnitTrace> SearchUnits(Report report,string q,int scope)
        {
            return report.Units.Where(u=>
                (scope==0||scope==1&&u.Warnings.Count>0||scope==2&&u.Tested&&!u.FinalPass||
                scope==3&&!u.Tested||scope==4&&u.Retested||scope==5&&u.Repairs.Any(Active)||
                scope==6&&u.Events.Any(e=>e.Kind=="FLASH"&&e.Result=="FAIL"))&&Matches(u,q))
                .OrderBy(u=>q==""?2:u.Sn==q?0:Has(u.Sn,q)?1:2).ToList();
        }
        static ContentControl Holder()=>new ContentControl{VerticalContentAlignment=VerticalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        Grid TracePage()
        {
            var layout=Box("a 13 *","325 14 *");
            var strip=Box("a","* 10 152 10 a");
            var input=Input(traceQuery,256,"输入序列号、产品、批次、固件、工位或不良代码").Id("trace-query");
            var scope=Pick(new[]{"全部电路板","有待核提示","末测未通过","未测试","有复测","有在修工单","曾烧录失败"},traceScope).Id("trace-filter");
            var box=Box("a","a *");
            box.Put(T("搜索",12.5,Dim,true).Gap(0,0,10));box.Put(input,0,1);
            string hint="序列号 / 产品 / 批次 / 固件 / 工位 / 不良代码";
            var guide=T(hint,12.8,"#8297A8");guide.IsHitTestVisible=false;guide.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Hidden;
            input.TextChanged+=(s,e)=>guide.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Hidden;
            box.Put(guide.Gap(11,0,8),0,1);
            strip.Put(box);strip.Put(scope,0,2);
            var list=Box("a * a");
            var heading=T("电路板",15,Ink,true);
            list.Put(heading.Gap(0,0,0,12));
            var boardList=Table(("序列号",-1.25),("固件",-1),("末测",74)).Id("trace-list");
            boardList.RowHeight=43;
            var detail=layout.Put(Holder(),2,2);
            var matched=new List<UnitTrace>();
            void Display(UnitTrace unit)
            {
                if(unit==null){detail.Content=PanelCard(Blank("未找到匹配的板号","检查序列号或清空筛选条件。"));return;}
                traceSelection=unit.Sn;
                detail.Content=TraceCard(unit,traceEvent);traceEvent=0;
            }
            bool refreshing=false;
            void Search(bool initial=false)
            {
                traceQuery=input.Text.Trim();traceScope=Math.Max(0,scope.SelectedIndex);
                matched=SearchUnits(S.All,traceQuery,traceScope);
                heading.Text="电路板  ·  "+Fmt(matched.Count);
                refreshing=true;
                boardList.Fill(matched.Select(u=>new LineItem(u,u.Sn,Show(u.Firmware),ResultLabel(u))));
                int select=initial?matched.FindIndex(x=>x.Sn==traceSelection):-1;
                if(matched.Count>0)boardList.SelectedIndex=Math.Max(0,select);
                refreshing=false;
                Display(boardList.Picked<UnitTrace>());
                if(boardList.SelectedItem!=null)boardList.ScrollIntoView(boardList.SelectedItem);
            }
            boardList.SelectionChanged+=(s,e)=>{if(!refreshing)Display(boardList.Picked<UnitTrace>());};
            list.Put(boardList,1);
            list.Put(T("选择左侧板号查看完整履历",11.8,Muted).Gap(0,10),2);
            layout.Put(PanelCard(list,13),2);
            input.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){Search();e.Handled=true;}};
            scope.SelectionChanged+=(s,e)=>Search();
            var export=Act("导出列表",()=>SaveCsv("筛选板号",CsvOut.Boards(matched)),"normal","download");
            strip.Put(H(Act("查询",()=>Search(),"primary","search").Id("trace-run"),Act("清空",()=>TraceTo("",true),"link").Gap(10,0,12),export),0,4);
            layout.Put(PanelCard(strip,12),0,0,1,3);
            Search(true);
            if(focusTrace){focusTrace=false;input.Loaded+=(s,e)=>{input.Focus();input.SelectAll();};}
            return layout;
        }
        static Border Banner(string value,bool warn)
        {
            var b=PanelCard(T(value,12.3,warn?Amber:Teal,false,true),9,warn?PaleAmber:Mint,"Transparent",6);return b;
        }
        static string SourceText(EventRecord e)=>e.SourceFile+(string.IsNullOrEmpty(e.Sheet)?"":" / "+e.Sheet)+"  ·  第 "+e.SourceRow+" 行  ·  批号 #"+e.ImportId;
        static string EventBrief(EventRecord e)=>Kind(e)+"  ·  "+Show(e.Station,"工位未填")+"  ·  "+DateLabel(e.At)+"  ·  "+Outcome(e.Result);
        static string StepText(RepairStep x)=>x.Status=="CLOSED"?"关单":x.Status=="FIXED"?"完成维修":x.Note.StartsWith("继续返修",StringComparison.Ordinal)?"再次返修":"返修开单";
        static string StepSummary(RepairStep step)=>Ticket(step.RepairId)+"  ·  "+step.Note.Replace("\r","").Replace('\n',' ');
        Border TraceCard(UnitTrace unit,long choose)
        {
            var body=Box("a a a a * a");
            var history=unit.Events;
            var active=unit.Repairs.FirstOrDefault(Active);
            var info=Box("a","* a");
            var headline=V(Number(unit.Sn,22).Tip(unit.Sn),T(Show(unit.Product,"产品未填")+"   /   "+Show(unit.Batch,"批次未填")+"   /   固件 "+Show(unit.Firmware),13,Dim).Gap(0,4));
            info.Put(headline);
            info.Put(Act("导出履历",()=>SaveCsv("单板履历",HistoryRows(unit)),"normal","download").Id("trace-export"),0,1);
            body.Put(info);
            string first=unit.Tested?(unit.FirstPass?"通过":"未通过"):"未测试";
            var tags=H(Pill("首次 "+first,unit.FirstPass?Teal:Dim,unit.FirstPass?Mint:Paper).Gap(0,0,8),
                Pill("末测 "+ResultLabel(unit),!unit.Tested?Dim:unit.FinalPass?Teal:Danger,!unit.Tested?Paper:unit.FinalPass?Mint:PaleRed).Gap(0,0,8),
                Pill(history.Count(e=>e.Kind=="FLASH")+" 次烧录  /  "+history.Count(e=>e.Kind=="TEST")+" 次测试",Blue,PaleBlue));
            body.Put(tags.Gap(0,13,0,10),1);
            if(unit.Warnings.Any())body.Put(Banner(TraceWarnings(unit),true).Gap(0,0,0,6),2);
            string label=unit.Repairs.Count==0?"无返修单":"查看返修单 ("+unit.Repairs.Count+")";
            var jobs=Act(label,()=>RepairsFor(unit.Sn),"link");jobs.IsEnabled=unit.Repairs.Count>0;
            body.Put(Bar("事件履历",jobs).Gap(0,2,0,6),3);
            var lines=new List<(DateTime at,long id,LineItem row)>();
            foreach(var e in history)
                lines.Add((e.At,e.Id,new LineItem(e,DateLabel(e.At),Kind(e),Show(e.Station),Outcome(e.Result),Show(e.Defect,Show(e.Firmware)))));
            var rids=new HashSet<long>(unit.Repairs.Select(x=>x.Id));
            foreach(var step in S.Data.Steps.Where(x=>rids.Contains(x.RepairId)))
                lines.Add((step.At,long.MaxValue/2+step.Id,new LineItem(step,DateLabel(step.At),StepText(step),Show(step.Owner),CsvOut.State(step.Status),StepSummary(step))));
            var sorted=lines.OrderByDescending(x=>x.at).ThenByDescending(x=>x.id).Select(x=>x.row).ToList();
            var grid=Table(("时间",169),("类别",89),("工位 / 经办",-1),("状态",78),("记录",-1.1)).Id("timeline");
            grid.RowHeight=36;grid.Fill(sorted);
            var foot=body.Put(Holder().Gap(0,10),5);
            void ShowLine()
            {
                var e=grid.Picked<EventRecord>();var step=grid.Picked<RepairStep>();
                if(e==null && step==null){foot.Content=null;return;}
                var more=Box("a a","* a");
                if(e!=null)
                {
                    var linked=unit.Repairs.FirstOrDefault(x=>x.TriggerId==e.Id||x.VerifyId==e.Id);
                    more.Put(T("记录 #"+e.Id+"  ·  "+Show(e.Operator,"未填操作员")+"  ·  "+Show(e.Firmware,"无版本")+"  ·  "+Show(e.Defect,"无不良代码"),12.7,Ink,true).Tip(EventBrief(e)+"\n"+e.Note));
                    var sub=T(SourceText(e),12.1,Muted).Gap(0,6);
                    more.Put(sub.Tip(SourceText(e)+"\n"+e.Note),1);
                    var ops=H(Act("详情",()=>EventInfo(e),"link").Gap(0,0,9));
                    if(linked!=null)ops.Put(Act(Ticket(linked.Id),()=>RepairsFor(unit.Sn,linked.Id),"soft"));
                    else if(active!=null)ops.Put(Act("在修工单",()=>RepairsFor(unit.Sn,active.Id),"soft"));
                    else if(e.Result=="FAIL")ops.Put(Act("开返修单",()=>RepairForm(null,e,"OPEN"),"primary","plus").Id("create-repair"));
                    more.Put(ops,0,1,2);
                }
                else
                {
                    more.Put(T(Ticket(step.RepairId)+"   ·   "+StepText(step)+"   ·   "+Show(step.Owner),13,Ink,true));
                    more.Put(T(step.Note.Replace("\r","").Replace('\n',' '),12.2,Dim).Tip(step.Note).Gap(0,6),1);
                    more.Put(Act("查看返修单",()=>RepairsFor(unit.Sn,step.RepairId),"soft"),0,1,2);
                }
                foot.Content=PanelCard(more,12,"#F5F8FA","Transparent",8);
            }
            grid.SelectionChanged+=(s,e)=>ShowLine();
            grid.MouseDoubleClick+=(s,e)=>{if(grid.Picked<EventRecord>() is EventRecord evt)EventInfo(evt);};
            body.Put(grid,4);
            int pos=choose==0?0:sorted.FindIndex(x=>x.Value is EventRecord ev&&ev.Id==choose);
            grid.SelectedIndex=Math.Max(0,pos);
            if(pos>0)grid.ScrollIntoView(grid.SelectedItem);
            return PanelCard(body,16);
        }
        internal IEnumerable<string[]> HistoryRows(UnitTrace u)
        {
            yield return new[]{"序列号","产品","批次","时间","类别","工位","结果或状态","固件版本","不良代码","经办人","备注","源文件","工作表","源行","导入批号","记录号","返修单","触发记录","复测记录"};
            var rows=new List<(DateTime at,string[] cells)>();
            foreach(var e in u.Events)
                rows.Add((e.At,new[]{e.Sn,e.Product,e.Batch,CsvOut.Time(e.At),Kind(e),e.Station,e.Result,e.Firmware,e.Defect,e.Operator,e.Note,e.SourceFile,e.Sheet,e.SourceRow.ToString(),e.ImportId.ToString(),e.Id.ToString(),"","",""}));
            var jobs=u.Repairs.ToDictionary(x=>x.Id);
            foreach(var st in S.Data.Steps.Where(x=>jobs.ContainsKey(x.RepairId)))
            {
                var r=jobs[st.RepairId];
                rows.Add((st.At,new[]{u.Sn,u.Product,u.Batch,CsvOut.Time(st.At),StepText(st),"",CsvOut.State(st.Status),"","",st.Owner,st.Note,"","","","","",Ticket(r.Id),r.TriggerId.ToString(),r.VerifyId==0?"":r.VerifyId.ToString()}));
            }
            foreach(var row in rows.OrderBy(z=>z.at))yield return row.cells;
        }
        void EventInfo(EventRecord e)
        {
            var batch=S.Data.Imports.First(b=>b.Id==e.ImportId);
            var content=V(T(e.Sn,18,Ink,true,true),T(EventBrief(e),13,Dim,false,true).Gap(0,8),
                T("产品  "+Show(e.Product)+"     批次  "+Show(e.Batch),13,Ink,false,true).Gap(0,16),
                T("操作员  "+Show(e.Operator)+"     固件  "+Show(e.Firmware),13,Ink,false,true).Gap(0,7),
                T("不良代码  "+Show(e.Defect)+"\n备注  "+Show(e.Note),13,Ink,false,true).Gap(0,8),
                T("来源  "+SourceText(e),13,Ink,true,true).Gap(0,18),
                T("导入时间  "+DateLabel(batch.Created),12,Muted,false,true).Gap(0,7),
                T("SHA-256  "+Show(batch.Sha256),12,Dim,false,true).Gap(0,7),T("列映射  "+Show(batch.Note),12,Muted,false,true).Gap(0,7));
            Ask("原始记录 #"+e.Id,content,"知道了",()=>{},590);
        }
    }
}