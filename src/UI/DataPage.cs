using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static BoardTrace.Ui;

namespace BoardTrace
{
    internal sealed partial class Workspace
    {
        void Backup()
        {
            Guard(()=>{
                string dest=PickSave("本地备份","BoardTrace 备份|*.db","db");
                if(dest==null)return;
                BackgroundWork("正在创建一致性备份…",()=>{ S.BackupTo(dest);return dest; },
                    result=>Notify("已创建资料库备份  ·  "+result));
            });
        }
        Grid StoragePage()
        {
            var root=Box("a 14 *");
            var top=Box("a a a");
            top.Put(Bar(S.Label+"   /   "+Fmt(S.Data.Events.Count)+" 条原始记录",H(Act("刷新",()=>Guard(()=>{S.Reload();scoped=null;Go(5);}),"normal").Gap(0,0,8),
                Act("备份数据库",Backup,"primary","data").Id("backup")),"本机保存  ·  "+S.CurrentFile));
            top.Put(T("备份包含全部板号、原始事件和维修明细。请存放到受控位置。导出 CSV 时，序列号等标识列请按文本打开。",12.5,Muted,false,true).Gap(0,12,0,15),1);
            var exports=H(Act("全部事件",()=>SaveCsv("全部事件",CsvOut.Events(S.Data.Events)),"normal","download"),
                Act("板号汇总",()=>SaveCsv("板号汇总",CsvOut.Boards(S.All.Units)),"normal","download").Gap(8),
                Act("返修履历",()=>SaveCsv("返修履历",CsvOut.Repairs(S.Data,S.Data.Repairs)),"normal","download").Gap(8),
                Act("全库良率",()=>SaveCsv("全库良率",CsvOut.Analysis(S.All,"全库")),"normal","download").Gap(8),
                Act("导入清单",()=>SaveCsv("批次清单",BatchRows()),"normal","download").Gap(8));
            top.Put(exports,2);root.Put(PanelCard(top));
            var main=Box("a * a");
            var list=Table(("批号",70),("来源文件",-2),("导入时间",174),("新增",-1),("重复",-1),("冲突",-1),("异常",-1)).Id("batches");
            var selected=Holder();
            void ViewBatch()
            {
                var batch=list.Picked<ImportBatch>();if(batch==null)return;
                var group=S.Data.Events.Where(x=>x.ImportId==batch.Id).ToList();
                var rows=V(T(batch.Source,15,Ink,true,true),T("SHA-256  "+Show(batch.Sha256),12,Dim,false,true).Gap(0,8),
                    T(Show(batch.Note,"未提供列信息"),12,Muted,false,true).Gap(0,7));
                var table=Table(("源行",72),("序列号",-1.1),("时间",169),("工序",78),("工位",-1),("结果",82),("固件",-1));
                table.Height=285;table.Fill(group.Select(x=>new LineItem(x,x.SourceRow.ToString(),x.Sn,DateLabel(x.At),Kind(x),Show(x.Station),Outcome(x.Result),Show(x.Firmware))));
                rows.Put(table.Gap(0,14));rows.Put(T("双击一条记录可查看对应单板履历。",12,Muted).Gap(0,8));
                table.MouseDoubleClick+=(s,e)=>{if(table.Picked<EventRecord>() is EventRecord ev)TraceTo(ev.Sn,false,ev.Id);};
                Ask("导入批号 #"+batch.Id,rows,"知道了",()=>{},870);
            }
            var view=Act("查看入库记录",ViewBatch,"soft").Id("view-batch");
            var csv=Act("导出此批",()=>{var x=list.Picked<ImportBatch>();if(x!=null)SaveCsv("批号"+x.Id,CsvOut.Events(S.Data.Events.Where(e=>e.ImportId==x.Id)));},"normal","download");
            view.IsEnabled=csv.IsEnabled=false;
            list.SelectionChanged+=(s,e)=>{
                var x=list.Picked<ImportBatch>();view.IsEnabled=csv.IsEnabled=x!=null;
                selected.Content=x==null?null:V(T("文件 SHA-256    "+Show(x.Sha256),12,Dim,false,true).Gap(0,9),T("列映射   "+Show(x.Note),12,Muted,false,true).Gap(0,5));
            };
            list.Fill(S.Data.Imports.OrderByDescending(x=>x.Id).Select(x=>new LineItem(x,"#"+x.Id,x.Source,DateLabel(x.Created),Fmt(x.Accepted),Fmt(x.Duplicates),Fmt(x.Conflicts),Fmt(x.Invalid))),true);
            list.MouseDoubleClick+=(s,e)=>ViewBatch();
            main.Put(Bar("导入批次",H(view.Gap(0,0,8),csv)).Gap(0,0,0,12));
            if(S.Data.Imports.Count!=0)main.Put(list,1);
            else main.Put(Blank("还没有入库记录","确认导入后可在此查看来源行及文件指纹。",Act("选择文件",ChooseFiles,"primary")),1);
            main.Put(selected,2);
            root.Put(PanelCard(main),2);
            return root;
        }
        IEnumerable<string[]> BatchRows()
        {
            yield return new[]{"批号","来源文件","导入时间","新增","重复","冲突","异常","SHA256","工作表和列映射"};
            foreach(var b in S.Data.Imports)
                yield return new[]{b.Id.ToString(),b.Source,CsvOut.Time(b.Created),b.Accepted.ToString(),b.Duplicates.ToString(),b.Conflicts.ToString(),b.Invalid.ToString(),b.Sha256,b.Note};
        }
        Grid GuidePage()
        {
            var root=Box("*","* 15 249");
            var guide=V();
            foreach(string line in Assets.Text("guide").Replace("\r","").Split('\n'))
            {
                if(line.Length==0)continue;
                if(line.StartsWith("# ",StringComparison.Ordinal))guide.Put(T(line.Substring(2),17,Ink,true,true).Gap(0,guide.Children.Count==0?0:17,0,6));
                else guide.Put(T(line,13.5,Dim,false,true).Gap(0,3,0,6));
            }
            root.Put(PanelCard(Scroll(guide.Gap(0,0,16,0)),22));
            var demo=V(T("三步体验",16,Ink,true),T("在演示库查询 BT26-0417。该板已有一张待复测的返修单。",13,Dim,false,true).Gap(0,13),
               Act("1   查看该板号",()=>TraceTo("BT26-0417"),"soft").Gap(0,14),
               T("导入 examples 文件夹中的“复测补录.csv”。确认写入前请核对资料库。",13,Dim,false,true).Gap(0,16),
               Act("2   选择复测文件",ChooseFiles,"soft").Gap(0,13),
               T("返回返修管理，核对补录的通过记录后关单。",13,Dim,false,true).Gap(0,16),
               Act("3   核对工单",()=>RepairsFor("BT26-0417"),"soft").Gap(0,13));
            if(!S.Demo)demo=V(T("当前为正式库",16,Ink,true),T("使用左下角开关可进入演示库练习，正式数据仍留在本机。",13,Dim,false,true).Gap(0,12));
            var shortcuts=V(T("键盘操作",15,Ink,true),T("Ctrl + O     选择导入文件\nCtrl + F      搜索单板\nF5               刷新资料库\nEsc             关闭对话框",13,Dim,false,true).Gap(0,10));
            var right=Box("* 14 a");
            right.Put(PanelCard(Scroll(demo)));right.Put(PanelCard(shortcuts),2);root.Put(right,0,2);
            return root;
        }
    }
}