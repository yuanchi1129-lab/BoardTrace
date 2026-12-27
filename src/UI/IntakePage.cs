using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static BoardTrace.Ui;

namespace BoardTrace
{
    internal sealed partial class Workspace
    {
        internal sealed class ImportReview
        {
            public string Path,Mode="AUTO",Problem="",FailedSheet="";
            public RawTable Table;
            public Dictionary<string,int> Map;
            public List<string> Sheets;
            public LoadPlan Plan;
            public ImportBatch Receipt;
            public int View;
            public void VerifySource()
            {
                EnsureLocal(Path);
                using(var file=new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var h=System.Security.Cryptography.SHA256.Create())
                {
                    if(file.Length>32*1024*1024 || BitConverter.ToString(h.ComputeHash(file)).Replace("-","").ToLowerInvariant()!=Table.Sha256)
                        throw new InvalidOperationException("来源文件在预览后已改变，本次未写入。请点击“重读文件”后重新确认。");
                }
            }
            public void Preview(LocalSession s)
            {
                Plan=null;Problem="";
                try{Plan=LoadPlan.Create(s.Db,Table,Map,Mode);}
                catch(InvalidDataException e){Problem=e.Message;}
            }
        }
        internal ImportReview review;
        readonly Queue<string> importQueue=new Queue<string>();
        static readonly string[] fields={"Sn","At","Kind","Result","Product","Batch","Station","Firmware","Defect","Operator","Note"};
        static readonly string[] labels={"序列号","时间","类型","结果","产品","批次","工位","固件版本","不良代码","操作员","备注"};
        static readonly string[] modes={"AUTO","TEST","FLASH"};
        internal void ClearImport(){review=null;importQueue.Clear();}
        void ChooseFiles()
        {
            if(waiting||DialogOpen)return;
            Guard(()=>{
                var picker=new OpenFileDialog{Title="选择本地烧录或测试记录",Multiselect=true,CheckFileExists=true,
                    Filter="生产记录 (*.csv;*.tsv;*.xlsx;*.txt)|*.csv;*.tsv;*.xlsx;*.txt|Excel 工作簿 (*.xlsx)|*.xlsx|分隔文本 (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt"};
                if(picker.ShowDialog(Window.GetWindow(this))==true)AcceptFiles(picker.FileNames);
            });
        }
        public void AcceptFiles(string[] files)
        {
            if(waiting||DialogOpen||files==null||files.Length==0)return;
            Guard(()=>{
                foreach(string path in files)
                {
                    EnsureLocal(path);
                    if(!new[]{".csv",".tsv",".xlsx",".txt"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("请选择 CSV、TSV、XLSX 或分隔文本 TXT 文件。每个文件将单独预检。");
                }
                void Start()
                {
                    ClearImport();foreach(var name in files.Distinct(StringComparer.OrdinalIgnoreCase))importQueue.Enqueue(name);
                    NextFile();
                }
                if(review!=null&&review.Receipt==null||importQueue.Count!=0)
                    Ask("替换当前导入队列",T("未提交的预览与队列会被清空，已经提交的记录保持不变。",14,Dim,false,true),"重新选择",Start,470);
                else Start();
            });
        }
        void NextFile()
        {
            review=null;
            Go(1);
            if(importQueue.Count==0)return;
            LoadFile(importQueue.Dequeue(),"");
        }
        internal static ImportReview ReadReview(LocalSession s,string path,string sheet)
        {
            EnsureLocal(path);
            var sheets=Intake.Sheets(path);
            if(string.IsNullOrEmpty(sheet))sheet=sheets.FirstOrDefault()??"";
            RawTable table;
            try{table=Intake.Read(path,sheet);}
            catch(InvalidDataException error) when(sheets.Count>1)
            {
                return new ImportReview{Path=path,Sheets=sheets,FailedSheet=sheet,Problem=error.Message};
            }
            var rev=new ImportReview{Path=path,Sheets=sheets,Table=table,Map=Intake.Suggest(table)};
            rev.Preview(s);return rev;
        }
        void LoadFile(string path,string sheet)
        {
            BackgroundWork("正在识别表头、核对每条记录…",()=>ReadReview(S,path,sheet),result=>{review=result;Go(1);});
        }
        void SheetMenu()
        {
            var before=review;
            var select=Pick(before.Sheets,Math.Max(0,before.Sheets.IndexOf(before.Table?.Sheet??before.FailedSheet))).Id("sheet-select");
            Ask("选择工作表",V(Field("工作表",select),T("每张工作表单独校验。切换时会重新读取当前文件。",13,Dim,false,true).Gap(0,14)),"预览此表",()=>LoadFile(before.Path,(string)select.SelectedItem),460);
        }
        internal void ChangeMap()
        {
            var before=review;
            var mode=Pick(new[]{"自动判断","测试（含复测）","烧录"},Array.IndexOf(modes,before.Mode)).Id("map-mode");
            var grid=Box("a a a a","* 14 * 14 *");
            grid.Put(Field("记录类型",mode).Gap(0,0,0,12));
            var controls=new Dictionary<string,ComboBox>();
            var names=new List<string>{"未映射"};
            for(int j=0;j<before.Table.Headers.Count;j++){
                int col=j;
                string preview=before.Table.Examples.Where(x=>x.Length>col).Select(x=>x[col]).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x))??"";
                preview=preview.Replace("\r"," ").Replace("\n"," ");
                names.Add((col+1)+" · "+Show(before.Table.Headers[col],"无列名")+(preview==""?"":"  /  "+preview.Substring(0,Math.Min(22,preview.Length))));
            }
            for(int i=0;i<fields.Length;i++)
            {
                string key=fields[i];
                int ix=before.Map.TryGetValue(key,out var existing)?existing+1:0;
                var select=Pick(names,ix).Id("map-"+key);
                controls[key]=select;
                grid.Put(Field(labels[i]+(new[]{0,1,3}.Contains(i)?"  *":""),select).Gap(0,0,0,12),(i+1)/3,(i+1)%3*2);
            }
            var body=V(T("每列只能用一次。未映射列不写入。若没有类型列，请选择测试或烧录。烧录成功须填写固件版本。",13,Dim,false,true).Gap(0,0,0,14),grid);
            var wb=before.Table;
            body.Put(T("预览  ·  前三条记录",13,Ink,true).Gap(0,3,0,8));
            var sample=Table(wb.Headers.Select((h,i)=>(Show(h,"第 "+(i+1)+" 列"),138d)).ToArray()).HeightAs(144);
            sample.RowHeight=30;sample.Fill(wb.Examples.Select(r=>new LineItem(null,r)));
            body.Put(sample);
            Ask("匹配文件列",body,"重新预检",()=>{
                var map=controls.ToDictionary(pair=>pair.Key,pair=>pair.Value.SelectedIndex-1);
                var updated=new ImportReview{Path=before.Path,Table=wb,Sheets=before.Sheets,Map=map,Mode=modes[mode.SelectedIndex]};
                BackgroundWork("正在按新映射预检…",()=>{updated.Preview(S);return updated;},result=>{review=result;Go(1);});
            },835);
        }
        internal void ConfirmImport()
        {
            var snapshot=review;
            var p=snapshot.Plan;
            var target=S.Label;
            if(snapshot.Receipt!=null||p==null||p.Good<1)return;
            var content=V(T(snapshot.Table.SourceFile+(snapshot.Table.Sheet==""?"":"  /  "+snapshot.Table.Sheet),14,Ink,true,true),
                T("将写入 "+Fmt(p.Good)+" 条新记录。跳过 "+Fmt(p.Skipped)+" 条重复、"+Fmt(p.Clashes)+" 条冲突和 "+Fmt(p.Bad)+" 条异常。",14,Dim,false,true).Gap(0,14),
                Banner(S.Demo?"你正在使用演示库。若这是生产数据，请取消，切换到正式库后重新导入。":"按当前预览追加记录，不会改写已入库的事件。请核对工位、时间和序列号。",S.Demo).Gap(0,14));
            Ask("确认写入"+target,content,"写入 "+Fmt(p.Good)+" 条",()=>{
                if(snapshot!=review || snapshot.Receipt!=null)throw new InvalidOperationException("预览已变化，请重新核对。");
                BackgroundWork("正在事务内复核并写入…",()=>{
                    snapshot.VerifySource();
                    var receipt=p.Commit(S.Db);
                    snapshot.Receipt=receipt;
                    S.Reload();
                    return receipt;
                },receipt=>{
                    scoped=null;Go(1);
                    Notify("导入批号 #"+receipt.Id+"   ·   已向"+target+"写入 "+Fmt(receipt.Accepted)+" 条记录。");
                });
            },520);
        }
        Grid ImportPage()
        {
            if(review==null)return ImportLanding();
            var snap=review;var raw=snap.Table;var p=snap.Plan;bool done=snap.Receipt!=null;
            if(raw==null)
            {
                var fallback=Box("a 14 *");
                var flow=H(Act("选择其他表",SheetMenu,"soft").Id("sheets"),Act(importQueue.Count==0?"结束预览":"跳过此份",NextFile,"link").Gap(8));
                fallback.Put(PanelCard(Bar(Path.GetFileName(snap.Path),flow,"当前工作表  ·  "+snap.FailedSheet)));
                fallback.Put(PanelCard(Blank("该工作表无法导入",snap.Problem,Act("选择其他工作表",SheetMenu,"primary"))),2);
                return fallback;
            }
            var root=Box("a 13 *");
            var top=Box("a a","* a");
            string workbook=raw.SourceFile+(string.IsNullOrEmpty(raw.Sheet)?"":"    /    "+raw.Sheet);
            top.Put(T(workbook,16,Ink,true).Tip(workbook));
            top.Put(T(Fmt(raw.RowCount)+" 条   ·   "+raw.Headers.Count+" 列   ·   表头在第 "+raw.HeaderRow+" 行   ·   "+raw.EncodingName,12,Dim).Gap(0,5),1);
            var commands=H();
            if(snap.Sheets.Count>1)commands.Put(Act("切换工作表",SheetMenu).Gap(0,0,9).Id("sheets"));
            if(!done)commands.Put(Act("匹配列名",ChangeMap).Gap(0,0,9).Id("mapping"));
            if(importQueue.Any())commands.Put(Act((done?"下一份":"跳过此份")+" ("+importQueue.Count+")",NextFile,"soft").Id("next-file"));
            else commands.Put(Act("结束预览",()=>{ClearImport();Go(1);},"link"));
            top.Put(commands,0,1,2);
            root.Put(PanelCard(top,16));
            if(p==null)
            {
                root.Put(PanelCard(Blank("请先检查列名和记录类型",snap.Problem,Act("匹配列名",ChangeMap,"primary").Id("fix-format"))),2);
                return root;
            }
            var body=Box("a a * a");
            var check=Box("a","* a");
            var tags=H();
            string[] views={"全部","可导入","重复","冲突","异常"};
            int[] counts={p.Lines.Count,p.Good,p.Skipped,p.Clashes,p.Bad};
            for(int i=0;i<counts.Length;i++)
            {
                int item=i;
                var b=Act((i==1&&done?"已写入":views[i])+"  "+Fmt(counts[i]),()=>{snap.View=item;Go(1);},snap.View==i?"soft":"normal").Id("view-"+i);
                b.Padding=new Thickness(11,6,11,6);tags.Put(b.Gap(0,0,7));
            }
            check.Put(tags);check.Put(Act("导出预检单",()=>SaveCsv("导入预检",CsvOut.Plan(p)),"link","download"),0,1);body.Put(check);
            var desc=T("文件快照   "+raw.Sha256.Substring(0,12)+"…     ·     "+(snap.Mode=="AUTO"?"自动识别工序":snap.Mode=="TEST"?"按测试导入":"按烧录导入")+"     ·     "+(done?"已完成写入，以下保留写入前的校验状态。":"点击分类查看记录，双击一行查看明细。"),12.2,Muted,true).Gap(0,12,0,11);
            body.Put(desc.Tip(raw.Sha256),1);
            var grid=Table(("源行",68),("预检",76),("序列号",-1.2),("类型",63),("时间",165),("工位",89),("结果",76),("固件",86),("说明",-1.55)).Id("preflight");
            string state=new[]{"","NEW","DUPLICATE","CONFLICT","INVALID"}[snap.View];
            var listed=p.Lines.Where(l=>state==""||l.State==state);
            grid.Fill(listed.Select(l=>{
                var r=l.Record;
                return new LineItem(l,l.Row.ToString(),done&&l.State=="NEW"?"已写入":CsvOut.State(l.State),Show(r?.Sn??l.OriginalSn),r==null?"—":Kind(r),r==null?"—":DateLabel(r.At),Show(r?.Station),r==null?"—":Outcome(r.Result),Show(r?.Firmware),Show(l.Reason,Show(r?.Defect,"校验通过")));
            }));
            grid.MouseDoubleClick+=(s,e)=>{
                var line=grid.Picked<PlanLine>();if(line==null)return;
                var r=line.Record;
                var box=V(T("第 "+line.Row+" 行   ·   "+CsvOut.State(line.State),14,Ink,true),T(Show(line.Reason,"校验通过"),13,Dim,false,true).Gap(0,8));
                if(r!=null)box.Put(T(r.Sn+"   /   "+Show(r.Product)+"   /   "+Show(r.Batch)+"\n"+EventBrief(r)+"\n固件   "+Show(r.Firmware)+"     操作员   "+Show(r.Operator)+"\n不良   "+Show(r.Defect)+"\n备注   "+Show(r.Note),13,Ink,false,true).Gap(0,14));
                Ask("预检明细",box,"知道了",()=>{});
            };
            if(grid.Items.Count==0)body.Put(Blank("该分类暂无数据",p.Lines.Count==0?"当前文件只有表头，请添加记录后再试。":"请切换到其他分类。"),2);
            else body.Put(grid,2);
            var bottom=Box("a","* a");
            var label=done?"导入批号 #"+snap.Receipt.Id+"    ·    "+S.Label+"已新增 "+Fmt(snap.Receipt.Accepted)+" 条":
                "只写入校验通过的新记录。重复、冲突和异常行保留在预检单中。";
            bottom.Put(T(label,12.5,done?Teal:Dim,done,true).Gap(0,0,10));
            if(!done)
            {
                var accept=Act("确认导入 "+Fmt(p.Good)+" 条",ConfirmImport,"primary","check").Id("import-confirm");accept.IsEnabled=p.Good>0;
                bottom.Put(H(Act("重读文件",()=>LoadAgain(snap),"link").Id("reload-file").Gap(0,0,10),accept),0,1);
            }
            else bottom.Put(H(Act("查看导入批次",()=>Go(5)).Gap(0,0,10),Act("查看全部板号",()=>TraceTo(""),"primary")),0,1);
            body.Put(bottom.Gap(0,12),3);
            root.Put(PanelCard(body,17),2);return root;
        }
        void LoadAgain(ImportReview snap)
        {
            BackgroundWork("重新读取文件与工作表…",()=>{
                var result=ReadReview(S,snap.Path,snap.Table.Sheet);
                if(result.Table!=null&&result.Table.Headers.SequenceEqual(snap.Table.Headers,StringComparer.Ordinal)){
                    result.Map=new Dictionary<string,int>(snap.Map);result.Mode=snap.Mode;result.Preview(S);
                }
                return result;
            },result=>{
                review=result;Go(1);
                if(result.Table!=null && !result.Table.Headers.SequenceEqual(snap.Table.Headers,StringComparer.Ordinal))
                    Notify("表头已变化，已重新匹配字段。请核对列名后确认。",true);
            });
        }
        Grid ImportLanding()
        {
            var g=Box("1.03* 14 *");
            var intro=V(PanelCard(Symbol("upload",B(Teal),26),13,Mint,"Transparent",13),
                T("拖放烧录或测试记录到此处",19,Ink,true).Gap(0,12),
                T("CSV、TSV、TXT 或 XLSX   ·   每次只预检一张表，支持多文件排队",13,Dim,false,true).Gap(0,8),
                H(Act("选择本地文件",ChooseFiles,"primary","upload").Id("choose-files"),importQueue.Any()?Act("下一份 ("+importQueue.Count+")",NextFile,"soft").Gap(10):null).Gap(0,19));
            foreach(FrameworkElement x in intro.Children)x.HorizontalAlignment=HorizontalAlignment.Center;
            intro.HorizontalAlignment=HorizontalAlignment.Center;intro.VerticalAlignment=VerticalAlignment.Center;
            g.Put(PanelCard(Scroll(intro),18,White,"#C8DED9"));
            var cards=Box("*","* 14 *");
            var guide=V(T("文件要求",16,Ink,true),T("一行对应一次事件。序列号按文本保存，时间精确到毫秒。烧录成功时需要固件版本。",13,Dim,false,true).Gap(0,13),
                T("必需字段",12,Muted,true).Gap(0,18),H(Pill("序列号").Gap(0,0,8),Pill("时间").Gap(0,0,8),Pill("结果").Gap(0,0,8),Pill("类型或指定工序")).Gap(0,8),
                Act("保存空白 CSV 模板",()=>SaveCsv("空白模板",new[]{new[]{"序列号","产品","批次","类型","时间","工位","结果","固件版本","不良代码","操作员","备注"}}),"normal","download").Gap(0,18));
            var now=S.Data.Imports.OrderByDescending(i=>i.Id).Take(4).ToList();
            var history=V(Bar("最近导入",Act("查看全部",()=>Go(5),"link")));
            if(now.Count==0)history.Put(T("暂时没有导入批次。",13,Muted).Gap(0,13));
            foreach(var b in now)
            {
                var row=Box("a","* a");
                row.Put(T(b.Source,13,Ink,true).Tip(b.Source));row.Put(T("新增 "+Fmt(b.Accepted),13,Teal,true),0,1);
                history.Put(row.Gap(0,12));history.Put(T(DateLabel(b.Created)+"    ·    跳过 "+Fmt(b.Invalid+b.Conflicts+b.Duplicates)+" 条",12,Muted).Gap(0,3));
            }
            cards.Put(PanelCard(Scroll(guide),19));cards.Put(PanelCard(Scroll(history),19),0,2);g.Put(cards,2);
            return g;
        }
    }
}