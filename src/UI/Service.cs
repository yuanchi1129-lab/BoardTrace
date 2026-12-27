using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace BoardTrace
{
    public static class Assets
    {
        public static byte[] Read(string key)
        {
            using (var stream=typeof(Assets).Assembly.GetManifestResourceStream("BoardTrace."+key))
            using (var memory=new MemoryStream())
            {
                if(stream==null)throw new FileNotFoundException("缺少内置资源 "+key);
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }
        public static string Text(string key)=>Encoding.UTF8.GetString(Read(key)).TrimStart('\uFEFF');
    }
    public sealed class PlanLine
    {
        public int Row;
        public EventRecord Record;
        public string State, Reason, OriginalSn;
    }
    public sealed class LoadPlan
    {
        public RawTable Table;
        public string Mode;
        public List<PlanLine> Lines=new List<PlanLine>();
        public List<EventRecord> Valid=new List<EventRecord>();
        public int Good, Skipped, Clashes, Bad;
        public string Labels;
        internal Ledger Origin;
        public static LoadPlan Create(Ledger db,RawTable table,Dictionary<string,int> map,string mode)
        {
            var plan=new LoadPlan{Table=table,Mode=mode,Origin=db};
            var parsed=Intake.Parse(table,map,mode);
            foreach(var r in parsed)if(r.Record!=null)plan.Valid.Add(r.Record);
            var decisions=db.Preview(plan.Valid);
            int cursor=0;
            foreach(var r in parsed)
            {
                var line=new PlanLine{Row=r.Row,Record=r.Record};
                if(map.TryGetValue("Sn",out int col)&&col>=0)
                    line.OriginalSn=table.Rows[plan.Lines.Count].Value(col);
                if(r.Record==null){line.State="INVALID";line.Reason=r.Error;plan.Bad++;}
                else
                {
                    var d=decisions[cursor++];
                    line.State=d.State;line.Reason=d.Reason;
                    if(line.State=="NEW")plan.Good++;
                    else if(line.State=="CONFLICT")plan.Clashes++;
                    else if(line.State=="DUPLICATE")plan.Skipped++;
                    else throw new InvalidDataException("未知预览状态。");
                }
                plan.Lines.Add(line);
            }
            plan.Labels=string.Join(", ",map.Where(k=>k.Value>=0).OrderBy(k=>k.Value).Select(k=>k.Key+"="+(k.Value+1)));
            return plan;
        }
        public ImportBatch Commit(Ledger db,bool demoSeed=false)
        {
            if(!ReferenceEquals(db,Origin))throw new InvalidOperationException("当前资料库已切换，请重新预览。");
            if(Good==0)throw new InvalidOperationException("没有可写入的新记录。");
            return db.CommitChecked(Valid,Table.SourceFile,Table.Sha256,Bad,
                (demoSeed?LocalSession.DemoTag:"")+(string.IsNullOrEmpty(Table.Sheet)?"":Table.Sheet+" · ")+Mode+" · "+Labels,Lines.Where(x=>x.Record!=null).Select(x=>x.State).ToList());
        }
    }
    public sealed class LocalSession : IDisposable
    {
        internal const string DemoTag="BoardTrace/Demo/1  ";
        public string Home {get;}
        public string CurrentFile{get;private set;}
        public bool Demo{get;private set;}
        public Ledger Db{get;private set;}
        public Snapshot Data{get;private set;}
        public Report All{get;private set;}
        public Dictionary<string,UnitTrace> BySn{get;private set;}
        public Dictionary<long,EventRecord> ById{get;private set;}
        public string Label => Demo?"演示库":"正式库";
        public LocalSession(string home)
        {
            Home=Path.GetFullPath(home);
            Directory.CreateDirectory(Home);
            string marker=Path.Combine(Home,"selected.txt");
            string previous=File.Exists(marker)?File.ReadAllText(marker,Encoding.UTF8).Trim():"";
            bool productionExists=File.Exists(Path.Combine(Home,"production.db"));
            if(previous=="production"&&!productionExists)
                throw new InvalidDataException("找不到上次使用的 production.db。请核对程序目录和本地备份，未新建空库。");
            Switch(previous=="demo"||!productionExists);
        }
        public void Switch(bool demo)
        {
            string filename=Path.Combine(Home,demo?"demo.db":"production.db");
            if(filename==CurrentFile){Reload();return;}
            Ledger replacement=null;
            try
            {
                if(demo&&!File.Exists(filename))
                {
                    string pending=Path.Combine(Home,"new-demo-"+Guid.NewGuid().ToString("N")+".tmp");
                    try
                    {
                        using(var initial=new Ledger(pending))Seed(initial);
                        try{File.Move(pending,filename);}catch(IOException)when(File.Exists(filename)){}
                    }
                    finally{if(File.Exists(pending)) File.Delete(pending);}
                }
                replacement=new Ledger(filename);
                Snapshot data=replacement.Load();
                bool marked=data.Imports.FirstOrDefault()?.Note.StartsWith(DemoTag,StringComparison.Ordinal)==true;
                if(marked!=demo)throw new InvalidDataException("资料库与用途不符，请核对 demo.db 和 production.db。没有更改该库。");
                var report=Analytics.Calculate(data,new Criteria());
                string setting=Path.Combine(Home,"selected.txt");
                string marker=Path.Combine(Home,"selected-"+Guid.NewGuid().ToString("N")+".tmp");
                try{
                    File.WriteAllText(marker,demo?"demo":"production",new UTF8Encoding(false));
                    if(File.Exists(setting))File.Replace(marker,setting,null);
                    else File.Move(marker,setting);
                }finally{if(File.Exists(marker))File.Delete(marker);}
                var old=Db;
                Db=replacement;replacement=null;Demo=demo;CurrentFile=filename;
                Index(data,report);
                old?.Dispose();
            }
            finally { replacement?.Dispose(); }
        }
        void Index(Snapshot data, Report report)
        {
            Data=data;All=report;
            BySn=report.Units.ToDictionary(u=>u.Sn,StringComparer.Ordinal);
            ById=data.Events.ToDictionary(e=>e.Id);
        }
        public void Reload()
        {
            Snapshot data=Db.Load();
            Index(data,Analytics.Calculate(data,new Criteria()));
        }
        static void Seed(Ledger db)
        {
            var table=Intake.ReadBytes(Assets.Read("demo.csv"),"生产记录.csv","");
            var plan=LoadPlan.Create(db,table,Intake.Suggest(table),"AUTO");
            if(plan.Bad!=0||plan.Good!=1298)throw new InvalidDataException("内置示例完整性检查失败。"+plan.Lines.FirstOrDefault(x=>x.State!="NEW")?.Reason);
            var result=plan.Commit(db,true);
            if(result.Accepted!=1298)throw new InvalidOperationException("演示库未完整生成。");
            var set=db.Load().Events;
            foreach(int i in new[]{408,416,417,415,419})
            {
                string sn="BT26-"+i.ToString("0000",CultureInfo.InvariantCulture);
                EventRecord fail=set.Single(x=>x.Sn==sn&&x.Kind=="TEST"&&x.Result=="FAIL");
                long id=db.Open(fail.Id,"工号 08",fail.Defect+"，请检查对应工站记录。",fail.At.AddMinutes(3));
                if(i==415 || i==419)continue;
                db.Fix(id,"工号 08",i==416?"接插件定位偏差":"线束接触不良",i==416?"重新装配并检查定位":"重接线束，申请原工位复测",fail.At.AddMinutes(16));
                if(i==417)continue;
                var ok=set.Single(x=>x.Sn==sn && x.Station==fail.Station && x.At>fail.At && x.Result=="PASS");
                db.Close(id,ok.Id,"工号 12","原工位复测通过",ok.At.AddMinutes(2));
            }
        }
        public EventRecord Verification(Repair repair)
        {
            if(repair==null||repair.Status!="FIXED")return null;
            var trigger=ById[repair.TriggerId];
            var last=BySn[repair.Sn].Events.LastOrDefault(e=>e.Kind==trigger.Kind&&e.Station==trigger.Station&&e.At>repair.Fixed);
            return last?.Result=="PASS" ? last : null;
        }
        public void BackupTo(string dest)
        {
            string folder=Home.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(Path.GetFullPath(dest).StartsWith(folder,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择 BoardTrace-data 以外的位置来保存备份，以免混淆演示库与正式库。");
            Db.Backup(dest);
        }
        public void Dispose(){Db?.Dispose();}
    }
    public static class CsvOut
    {
        // Prevent formula evaluation in spreadsheet readers. Import identifier columns as text.
        public static bool NeedsEscape(string text)
        {
            text=text??"";
            string start=text.TrimStart(' ','\t','\r','\n','\uFEFF','\u200b','\u00a0','\u3000');
            return start.Length!=0 && ("=+-@＝＋－＠".IndexOf(start[0])>=0 || char.IsControl(text[0]));
        }
        public static string Cell(string text)
        {
            text=text??"";
            if(NeedsEscape(text))text="'"+text;
            return "\""+text.Replace("\"","\"\"")+"\"";
        }
        public static void Save(string path,IEnumerable<string[]> rows)
        {
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file,new UTF8Encoding(true)))
                foreach(var row in rows)writer.WriteLine(string.Join(",",row.Select(Cell)));
        }
        public static string Time(DateTime t)=>t==default?"":t.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture);
        public static string Type(string kind)=>kind=="TEST"?"测试":"烧录";
        public static string State(string value)=>value=="OPEN"?"待返修":value=="FIXED"?"待复测":value=="CLOSED"?"已关闭":value=="NEW"?"可导入":value=="CONFLICT"?"冲突":value=="DUPLICATE"?"重复":"异常";
        public static string Ratio(int a,int b)=> b==0?"—":(a*100.0/b).ToString("0.00",CultureInfo.InvariantCulture)+"%";
        public static IEnumerable<string[]> Plan(LoadPlan plan)
        {
            yield return new[]{"源文件","工作表","源行","预检","原因","序列号","类型","工位","时间","结果","固件版本","不良代码","产品","批次","操作员","备注","原文件 SHA256"};
            foreach(var l in plan.Lines)
            {
                var r=l.Record;
                yield return new[]{plan.Table.SourceFile,plan.Table.Sheet,l.Row.ToString(),State(l.State),l.Reason,r?.Sn??l.OriginalSn,r==null?"":Type(r.Kind),r?.Station,r==null?"":Time(r.At),r?.Result,r?.Firmware,r?.Defect,r?.Product,r?.Batch,r?.Operator,r?.Note,plan.Table.Sha256};
            }
        }
        public static IEnumerable<string[]> Events(IEnumerable<EventRecord> events)
        {
            yield return new[]{"序列号","产品","批次","类型","时间","工位","结果","固件版本","不良代码","操作员","备注","源文件","工作表","源行","导入批号","记录号","BoardTrace_Events_V1"};
            foreach(var e in events)
            {
                var row=new[]{e.Sn,e.Product,e.Batch,Type(e.Kind),Time(e.At),e.Station,e.Result,e.Firmware,e.Defect,e.Operator,e.Note,e.SourceFile,e.Sheet,e.SourceRow.ToString(),e.ImportId.ToString(),e.Id.ToString(),""};
                row[16]="BT1"+string.Concat(Enumerable.Range(0,16).Where(i=>NeedsEscape(row[i])).Select(i=>"|"+(i+1).ToString(CultureInfo.InvariantCulture)));
                yield return row;
            }
        }
        public static IEnumerable<string[]> Repairs(Snapshot s, IEnumerable<Repair> repairs)
        {
            var steps=s.Steps.ToLookup(x=>x.RepairId);
            yield return new[]{"返修单","序列号","触发记录","当前状态","问题","原因","措施","复测记录","操作节点","操作时间","经办人","操作说明"};
            foreach(var r in repairs)foreach(var step in steps[r.Id].OrderBy(x=>x.Id))
                yield return new[]{r.Id.ToString(),r.Sn,r.TriggerId.ToString(),State(r.Status),r.Problem,r.Cause,r.Action,r.VerifyId==0?"":r.VerifyId.ToString(),State(step.Status),Time(step.At),step.Owner,step.Note};
        }
        public static IEnumerable<string[]> Analysis(Report r,string desc)
        {
            yield return new[]{"筛选条件","维度","分组","受测板数","首次通过","直通率","最终通过","最终良率","复测板数","失败次数","涉及板数"};
            var groups=new Dictionary<string,IEnumerable<YieldRow>>{{"合计",new[]{r.Total}},{"首测日期",r.Days},{"工位",r.Stations},{"产品",r.Products},{"批次",r.Batches}};
            foreach(var g in groups)foreach(var v in g.Value)
                yield return new[]{desc,g.Key,v.Key,v.Tested.ToString(),v.FirstPass.ToString(),Ratio(v.FirstPass,v.Tested),v.FinalPass.ToString(),Ratio(v.FinalPass,v.Tested),v.Retested.ToString(),"",""};
            foreach(var v in r.Defects) yield return new[]{desc,"测试不良",v.Key,"","","","","","",v.Count.ToString(),v.Boards.ToString()};
        }
        public static IEnumerable<string[]> Boards(IEnumerable<UnitTrace> units,string scope="全库")
        {
            yield return new[]{"序列号","产品","批次","最新成功烧录版本","首测时间","首次结果","最终结果","复测","测试失败次数","整板待核提示","最近事件","统计范围"};
            foreach(var u in units)yield return new[]{u.Sn,u.Product,u.Batch,u.Firmware,Time(u.FirstTest),u.Tested?(u.FirstPass?"PASS":"FAIL"):"",u.Tested?(u.FinalPass?"PASS":"FAIL"):"",u.Retested?"是":"否",u.Failures.ToString(),string.Join("；",u.Warnings),Time(u.LastAt),scope};
        }
    }
}