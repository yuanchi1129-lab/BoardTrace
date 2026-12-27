using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static BoardTrace.Ui;

namespace BoardTrace
{
    internal sealed partial class Workspace
    {
        int repairTab;
        long selectedRepair;
        bool exactRepairSn;
        string repairQuery="";
        internal void ResetRepair(){repairTab=0;selectedRepair=0;repairQuery="";exactRepairSn=false;}
        internal void RepairsFor(string sn,long id=0)
        {
            ResetRepair();repairQuery=sn;exactRepairSn=true;selectedRepair=id;Go(3);
        }
        internal static List<EventRecord> Unassigned(Report report)
        {
            var items=new List<EventRecord>();
            foreach(var u in report.Units)
            {
                if(u.Repairs.Any(Active))continue;
                var used=new HashSet<long>(u.Repairs.Select(r=>r.TriggerId));
                foreach(var g in u.Events.GroupBy(x=>new{x.Station,x.Kind}))
                {
                    var last=g.Last();
                    if(last.Result=="FAIL"&&!used.Contains(last.Id))items.Add(last);
                }
            }
            return items.OrderByDescending(x=>x.At).ThenByDescending(x=>x.Id).ToList();
        }
        Grid RepairPage()
        {
            var body=Box("a 13 *","1.16* 14 *");
            var bar=Box("a","* 230 9 a");
            string[] labels={"全部","待返修","待复核","已关闭","待建单"};
            var statuses=new[]{"","OPEN","FIXED","CLOSED",""};
            var items=Unassigned(S.All);
            var buttons=H();
            for(int n=0;n<labels.Length;n++)
            {
                int i=n;
                int count=n==0?S.Data.Repairs.Count:n==4?items.Count:S.Data.Repairs.Count(x=>x.Status==statuses[i]);
                var select=Act(labels[i]+"  "+count,()=>{repairTab=i;selectedRepair=0;Go(3);},repairTab==i?"soft":"normal").Gap(0,0,7).Id("status-"+i);
                select.Padding=new Thickness(11,6,11,6);buttons.Put(select);
            }
            var search=Input(repairQuery,220,"按序列号、工单号、负责人或问题查询").Id("job-search");
            var query=Box("a","a *");query.Put(Symbol("search",B(Muted),16).Gap(0,0,9));query.Put(search,0,1);
            var tip=T("板号 / 工单号 / 负责人",12.5,Muted).Gap(11);tip.IsHitTestVisible=false;
            tip.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;query.Put(tip,0,1);
            search.TextChanged+=(s,e)=>tip.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;
            void Find(){exactRepairSn=false;repairQuery=search.Text.Trim();selectedRepair=0;Go(3);}
            search.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Find();}};
            bar.Put(buttons);bar.Put(query,0,1);bar.Put(H(Act("查询",Find,"primary"),Act("清空",()=>{exactRepairSn=false;repairQuery="";selectedRepair=0;Go(3);},"link").Gap(8)),0,3);
            body.Put(PanelCard(bar,12),0,0,1,3);
            var list=Box("a * a");
            var detail=body.Put(Holder(),2,2);
            string q=repairQuery;
            if(repairTab==4)
            {
                var failures=items.Where(e=>exactRepairSn?e.Sn==q:Has(e.Sn,q)||Has(e.Station,q)||Has(e.Defect,q)||Has(e.Operator,q)).ToList();
                list.Put(Bar("可建立工单的失败记录",Act("导出",()=>SaveCsv("待建单",CsvOut.Events(failures)),"link","download")).Gap(0,0,0,8));
                var grid=Table(("序列号",-1.2),("类别",66),("工位",-1),("不良代码",-1),("发生时间",109)).Id("pending-list");
                grid.SelectionChanged+=(s,e)=>{
                    if(!(grid.SelectedItem is LineItem item))return;
                    var failure=(EventRecord)item.Value;
                    var actions=H(Act("开返修单",()=>RepairForm(null,failure,"OPEN"),"primary","plus").Id("pending-open"),
                        Act("查看单板",()=>TraceTo(failure.Sn,false,failure.Id)).Gap(8));
                    var facts=V(T("失败记录 #"+failure.Id,14,Muted,true),Number(failure.Sn,23).Gap(0,10),T(EventBrief(failure),13,Ink,true,true).Gap(0,10),
                        Banner("不良代码   "+Show(failure.Defect,"未填写"),true).Gap(0,14),T("操作员   "+Show(failure.Operator)+"    固件   "+Show(failure.Firmware),13,Dim,false,true).Gap(0,14),
                        T("备注   "+Show(failure.Note),13,Ink,false,true).Gap(0,8),T(SourceText(failure),12.5,Muted,false,true).Gap(0,10),actions.Gap(0,23));
                    detail.Content=PanelCard(Scroll(facts));
                };
                grid.Fill(failures.Select(x=>new LineItem(x,x.Sn,Kind(x),Show(x.Station),Show(x.Defect),Clock(x.At))),true);
                list.Put(grid,1);
                list.Put(T("仅列同工位末次失败且该板没有在修工单的记录。",12,Muted,false,true).Gap(0,10),2);
                if(failures.Count==0)detail.Content=PanelCard(Blank("没有待建单记录","可从单板履历的失败记录补录历史工单。"));
            }
            else
            {
                var jobs=S.Data.Repairs.Where(r=>(repairTab==0||r.Status==statuses[repairTab])&&
                    (exactRepairSn?r.Sn==q:Has(r.Sn,q)||Has(Ticket(r.Id),q)||Has(r.Owner,q)||Has(r.Problem,q)||Has(r.Cause,q)||Has(r.Action,q)))
                    .OrderBy(r=>Active(r)?0:1).ThenByDescending(r=>r.Id).ToList();
                list.Put(Bar("返修工单  ·  "+jobs.Count,Act("导出记录",()=>SaveCsv("返修历史",CsvOut.Repairs(S.Data,jobs)),"link","download")).Gap(0,0,0,8));
                var table=Table(("工单号",92),("序列号",-1.2),("状态",81),("负责人",82),("问题描述",-1.3)).Id("job-list");
                table.SelectionChanged+=(s,e)=>{var r=table.Picked<Repair>();if(r==null)return;selectedRepair=r.Id;detail.Content=JobCard(r);};
                table.Fill(jobs.Select(r=>new LineItem(r,Ticket(r.Id),r.Sn,JobStatus(r),r.Owner,r.Problem)));
                int selected=jobs.FindIndex(x=>x.Id==selectedRepair);
                if(jobs.Count>0){table.SelectedIndex=Math.Max(0,selected);table.ScrollIntoView(table.SelectedItem);}
                else detail.Content=PanelCard(Blank("没有匹配的工单","从待建单列表选择一条失败记录。",Act("查看待建单",()=>{ResetRepair();repairTab=4;Go(3);},"soft")));
                list.Put(table,1);list.Put(T("同一板号同时只允许一张在修工单。",12,Muted).Gap(0,10),2);
            }
            body.Put(PanelCard(list,14),2);
            return body;
        }
        internal string JobStatus(Repair r)
        {
            if(r.Status!="FIXED")return CsvOut.State(r.Status);
            if(S.Verification(r)!=null)return "待关单";
            var e=S.ById[r.TriggerId];
            return S.BySn[r.Sn].Events.Any(x=>x.Kind==e.Kind&&x.Station==e.Station&&x.At>r.Fixed)?"复测失败":"待复测";
        }
        Border JobCard(Repair r)
        {
            var grid=Box("a * a");
            var trigger=S.ById[r.TriggerId];
            var heading=Box("a","* a");
            heading.Put(V(T(Ticket(r.Id)+"  /  "+JobStatus(r),13,Active(r)?Amber:Teal,true),Number(r.Sn,21).Gap(0,3)));
            heading.Put(Act("单板追溯",()=>TraceTo(r.Sn,false,r.TriggerId),"link","trace"),0,1);
            grid.Put(heading.Gap(0,0,0,12));
            var details=V(T("触发记录  #"+trigger.Id,12,Muted,true),T(EventBrief(trigger),13,Ink,false,true).Gap(0,5),
                T(Show(r.Problem),13.5,Ink,true,true).Gap(0,7));
            var action=H();
            if(r.Status=="FIXED")
            {
                var proof=S.Verification(r);
                if(proof==null)
                {
                    details.Put(Banner("缺少有效复测。请导入晚于本轮修复时间的同板、同工位、同工序复测记录。末次失败可继续返修。",true).Gap(0,12));
                    action.Put(Act("导入复测",ChooseFiles,"primary","upload").Id("load-retest"));
                }
                else
                {
                    details.Put(Banner("可核销复测 #"+proof.Id+"\n"+EventBrief(proof),false).Gap(0,12));
                    action.Put(Act("核验并关单",()=>RepairForm(r,proof,"CLOSED"),"primary","check").Id("verify-job"));
                }
                action.Put(Act("继续返修",()=>RepairForm(r,null,"REOPEN")).Gap(8).Id("redo-job"));
            }
            else if(r.Status=="OPEN")action.Put(Act("登记维修结果",()=>RepairForm(r,null,"FIXED"),"primary","repair").Id("finish-job"));
            else if(r.VerifyId!=0)
            {
                var proof=S.ById[r.VerifyId];
                details.Put(Banner("关单依据  #"+proof.Id+"\n"+EventBrief(proof),false).Gap(0,12));
                action.Put(Act("查看复测原始记录",()=>EventInfo(proof),"soft").Id("job-proof"));
            }
            details.Put(T("工单履历",14.5,Ink,true).Gap(0,18,0,10));
            foreach(var step in S.Data.Steps.Where(x=>x.RepairId==r.Id).OrderByDescending(x=>x.Id))
            {
                var g=Box("a a","16 *");
                g.Put(T("●",10,step.Status=="CLOSED"?Teal:step.Status=="OPEN"?Amber:Blue));
                g.Put(T(StepText(step)+"   ·   "+step.Owner,13,Ink,true,true),0,1);
                g.Put(V(T(DateLabel(step.At),11.8,Muted),T(Show(step.Note),12.7,Dim,false,true).Gap(0,4)).Gap(0,3,0,14),1,1);
                details.Put(g);
            }
            grid.Put(Scroll(details),1);grid.Put(action.Gap(0,14),2);return PanelCard(grid,17);
        }
        static DateTime ManualTime(string value)
        {
            if(!DateTime.TryParseExact(value.Trim(),new[]{"yyyy-MM-dd HH:mm:ss","yyyy-MM-dd HH:mm:ss.FFF","yyyy-MM-dd HH:mm"},CultureInfo.InvariantCulture,DateTimeStyles.None,out DateTime when))
                throw new ArgumentException("请按 yyyy-MM-dd HH:mm:ss 填写本地时间，可带毫秒。");
            if(when>DateTime.Now.AddSeconds(1))throw new ArgumentException("操作时间不能晚于当前电脑时间。");
            return when;
        }
        internal void RepairForm(Repair job,EventRecord evidence,string command)
        {
            bool open=command=="OPEN",fix=command=="FIXED",close=command=="CLOSED";
            var trigger=open?evidence:S.ById[job.TriggerId];
            var name=Input(job?.Owner??"",128).Id("job-owner");
            var date=Input(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture),23).Id("job-time");
            var meta=Box("a","1* 12 1.4*");
            meta.Put(Field("经办人  *",name));meta.Put(Field("操作时间  ·  可补录到毫秒",date),0,2);
            TextBox Note(string val,string id)
            {
                var e=Input(val,2048).Id(id);e.AcceptsReturn=true;e.TextWrapping=TextWrapping.Wrap;e.VerticalContentAlignment=VerticalAlignment.Top;
                e.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;e.Height=75;return e;
            }
            var main=Note(open?trigger.Defect:"","job-reason");
            var remedy=Note("","job-action");
            string title=open?"新建返修单":fix?"登记维修结果":close?"复核通过并关闭工单":"转回返修";
            var body=V(T(trigger.Sn+"   ·   "+(open?"故障记录 #"+trigger.Id:Ticket(job.Id)),15,Ink,true,true),
                T(EventBrief(trigger),13,Dim,false,true).Gap(0,6),
                meta.Gap(0,16),Field(open?"故障描述  *":fix?"故障原因  *":close?"关单备注（选填）":"继续返修原因  *",main).Gap(0,14));
            if(fix)body.Put(Field("处理措施  *",remedy).Gap(0,12));
            string rule=open?"一张工单对应一条失败记录。已有后续通过时，请按实际开单时间补录。":
                fix?"完成维修后进入待复测，复测时间须严格晚于本次维修时间。":
                close?"复测依据 #"+evidence.Id+"   "+EventBrief(evidence)+"\n关单保留全部维修和复测记录。":
                "此前的原因与措施保留在履历中。再次维修后需重新复测。";
            body.Put(Banner(rule,false).Gap(0,14));
            var stationCheck=new CheckBox{Content="我已从原始记录确认故障和复测来自同一工位",Margin=new Thickness(0,10,0,0)}.Id("station-check");
            bool missingStation=close&&string.IsNullOrWhiteSpace(trigger.Station);
            if(missingStation){body.Put(Banner("两条记录都缺少工位名称，无法自动核实实际工位。",true).Gap(0,8));body.Put(stationCheck);}
            Ask(title,body,open?"创建工单":fix?"提交并待复测":close?"确认关单":"继续返修",()=>{
                if(missingStation&&stationCheck.IsChecked!=true)throw new ArgumentException("请先核对工位。无法确认时不要关单。");
                var when=ManualTime(date.Text);
                string person=name.Text.Trim(),why=main.Text.Trim();
                long id=job?.Id??0;
                if(open)id=S.Db.Open(trigger.Id,person,why,when);
                else if(fix)S.Db.Fix(id,person,why,remedy.Text.Trim(),when);
                else if(close)S.Db.Close(id,evidence.Id,person,missingStation?"[工位缺失，已人工确认] "+why:why,when);
                else S.Db.Reopen(id,person,why,when);
                S.Reload();scoped=null;selectedRepair=id;repairQuery="";exactRepairSn=false;repairTab=0;Go(3);
                Notify(Ticket(id)+" 已保存  ·  "+CsvOut.State(S.Data.Repairs.Single(x=>x.Id==id).Status));
            },550);
        }
    }
}