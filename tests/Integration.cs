using System;
using System.IO;
using System.Text;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
namespace BoardTrace
{
    public static class IntegrationTests
    {
        static readonly List<string> passes=new List<string>();
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception("Failed: "+reason);
            passes.Add(reason);
        }
        static void MustFail(Action action,string reason)
        {
            try{action();}catch(Exception e)when(e is ArgumentException||e is IOException||e is InvalidDataException||e is InvalidOperationException){Check(true,reason);return;}
            throw new Exception("Expected rejection: "+reason);
        }
        static string Key(YieldRow row)=>string.Join(",",row.Tested,row.FirstPass,row.FinalPass,row.Retested);
        static LoadPlan Plan(Ledger db,string name,string sheet="")
        {
            var table=Intake.Read("examples/"+name,sheet);
            return LoadPlan.Create(db,table,Intake.Suggest(table),"AUTO");
        }
        static void Oracle(Report actual)
        {
            var src=File.ReadAllText("tests/sample-oracle.json");
            var oracle=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(src);
            Check(oracle["sn"].ToString()==actual.Units.Count.ToString(),"Distinct boards");
            Check(actual.Defects.Sum(x=>x.Count).ToString()==oracle["testFails"].ToString(),"Failure occurrences");
            void Compare(List<YieldRow> rows,string name)
            {
                var expected=(Dictionary<string,object>)oracle[name];
                Check(rows.Count==expected.Count,name+" keys");
                foreach(var x in rows)Check(Key(x)==string.Join(",",((System.Collections.IEnumerable)expected[x.Key]).Cast<object>()),name+" "+x.Key);
            }
            Compare(actual.Days,"day");Compare(actual.Batches,"batch");Compare(actual.Stations,"station");Compare(actual.Products,"product");
        }
        static void EdgeChecks(string folder)
        {
            string temp=Path.Combine(folder,"case-store");
            string production=Path.Combine(temp,"production.db");
            string marker=Path.Combine(temp,"selected.txt");
            using(var session=new LocalSession(temp))
            {
                MustFail(()=>session.BackupTo(production),"Internal database backup path reserved");
                MustFail(()=>session.BackupTo(Path.Combine(temp,"DEMO.db")),"Backup checks ignore path case");
                Check(!File.Exists(production),"Production path not touched");
                string path=Path.Combine(folder,"restore-demo.db");
                session.BackupTo(path);
                File.Copy(path,production);
                MustFail(()=>session.Switch(false),"A demo backup cannot silently become production");
                Check(session.Demo&&session.Data.Events.Count==1298,"Original session unchanged");
                File.Move(production,Path.Combine(folder,"copy-of-demo.db"));
                session.Switch(false);
                var records=new List<EventRecord>();
                foreach(var sn in new[]{"-SN009","+0007","@L190","'literal","000020001032103021030130","0012","12","=3+5","21E004","a","A"})
                    records.Add(new EventRecord{Sn=sn,Kind="TEST",Result="FAIL",At=new DateTime(2026,12,15,10,12,9,313),Station="A,1",Operator="林",Note="=原文\n第二行",Defect="+1",Batch="B01",Firmware="v0.8"});
                var p=Path.Combine(folder,"导出的事件.csv");
                CsvOut.Save(p,CsvOut.Events(records));
                var raw=Intake.Read(p,"");
                var again=Intake.Parse(raw,Intake.Suggest(raw),"AUTO");
                Check(again.Count==records.Count&&again.All(x=>x.Record!=null),"Reimport formula-protected event records");
                for(int i=0;i<again.Count;i++)
                {
                    var x=again[i].Record;
                    Check(x.Sn==records[i].Sn&&x.Note==records[i].Note&&x.Defect=="+1"&&x.Station=="A,1"&&x.At==records[i].At,"Lossless field mapping "+i);
                }
                session.Db.Commit(records,"sample.csv","",0,"QA");
                var againPlan=LoadPlan.Create(session.Db,raw,Intake.Suggest(raw),"AUTO");
                Check(againPlan.Good==0&&againPlan.Skipped==records.Count,"Roundtrip creates no phantom SN");
            }
            File.WriteAllText(marker,"");
            using(var db=new LocalSession(temp)) Check(!db.Demo&&db.Data.Events.Count==11,"Broken marker still opens existing production");
            string hidden=Path.Combine(folder,"externally-relocated.db");
            File.Move(production,hidden);
            MustFail(()=>{using(var db=new LocalSession(temp)){}}, "Missing active production is not auto-replaced");
            Check(!File.Exists(production),"No accidental replacement");
            File.Move(hidden,production);
        }
        static int Main()
        {
            try
            {
                string id=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                string home=Path.GetFullPath("tmp/integration/"+id+"-中文 路径");
                Directory.CreateDirectory(home);
                using(var s=new LocalSession(home))
                {
                    Check(s.Demo,"First start sandbox");
                    Check(Key(s.All.Total)=="418,363,404,41","Demo total "+Key(s.All.Total));
                    Check(s.Data.Events.Count==1298 && s.Data.Imports.Count==1,"Demo records loaded once");
                    Check(s.Data.Repairs.Count==5 && s.Data.Repairs.Count(x=>x.Status=="CLOSED")==2,"Sample repair states");
                    Check(s.BySn["BT26-0402"].Warnings.Any(x=>x.Contains("固件")),"Firmware disagreement visible");
                    Check(s.BySn["BT26-0403"].Warnings.Any(x=>x.Contains("未测")),"Reflash after test warning");
                    Check(!s.BySn["BT26-0420"].Tested && !s.BySn["BT26-0418"].Tested,"Flashing only excluded");
                    Check(s.BySn["BT26-0405"].Warnings.Any(x=>x.Contains("缺少烧录")),"Missing flash remains visible");
                    Oracle(s.All);
                    var jobs=s.Data.Repairs.Single(x=>x.Sn=="BT26-0417");
                    Check(s.Verification(jobs)==null,"Cannot verify missing retest");
                    var dup=Plan(s.Db,"生产记录.csv");
                    Check(dup.Skipped==1298&&dup.Good==0,"No duplicate insert");
                    MustFail(()=>dup.Commit(s.Db),"No zero-value commits from UI");
                    var more=Plan(s.Db,"复测补录.csv");
                    var mixed=Plan(s.Db,"重复与异常.csv");
                    Check(mixed.Good==1&&mixed.Skipped==1&&mixed.Clashes==1&&mixed.Bad==2,"Mixed preview");
                    CsvOut.Save(Path.Combine(home,"问题回执.csv"),CsvOut.Plan(mixed));
                    var audited=s.Data.Events.First();
                    Check(audited.SourceRow==2&&audited.SourceFile=="生产记录.csv","Source line integrity");
                    var receipt=more.Commit(s.Db);
                    Check(receipt.Accepted==1&&receipt.Sha256.Length==64,"Single file import receipt");
                    s.Reload();
                    var proof=s.Verification(jobs);
                    Check(proof!=null&&proof.At>jobs.Fixed&&proof.Sn==jobs.Sn,"Correct retest suggested");
                    s.Db.Close(jobs.Id,proof.Id,"工号 12","结论有效",proof.At.AddMinutes(1));s.Reload();
                    Check(Key(s.All.Total)=="418,363,405,42","Late retest");
                    Check(s.Data.Steps.Count(x=>x.RepairId==jobs.Id)==3,"Opening, repair and closing retained");
                    var selected=s.BySn["BT26-0417"];
                    CsvOut.Save(Path.Combine(home,"trace.csv"),CsvOut.Events(selected.Events));
                    CsvOut.Save(Path.Combine(home,"boards.csv"),CsvOut.Boards(s.All.Units));
                    CsvOut.Save(Path.Combine(home,"repairs.csv"),CsvOut.Repairs(s.Data,s.Data.Repairs));
                    CsvOut.Save(Path.Combine(home,"yield.csv"),CsvOut.Analysis(s.All,"全部"));
                    Check(Intake.Read(Path.Combine(home,"trace.csv"),"").RowCount==selected.Events.Count,"Trace export roundtrip");
                    Check(Intake.Read(Path.Combine(home,"boards.csv"),"").RowCount==420,"SN export roundtrip");
                    Check(Intake.Read(Path.Combine(home,"repairs.csv"),"").RowCount==s.Data.Steps.Count,"Repair history export, multiline causes");
                    Check(Intake.Read(Path.Combine(home,"yield.csv"),"").RowCount==1+s.All.Days.Count+s.All.Products.Count+s.All.Stations.Count+s.All.Batches.Count+s.All.Defects.Count,"Analysis export");
                    MustFail(()=>CsvOut.Save(Path.Combine(home,"trace.csv"),CsvOut.Events(selected.Events)),"Save cannot overwrite");
                    foreach(var input in new[]{"=1+2","-3+4"," @formula","\t=1"," +1","\u3000＝1","\n=123"})Check(CsvOut.Cell(input).StartsWith("\"'",StringComparison.Ordinal),"CSV formula guard "+passes.Count);
                    var backup=Path.Combine(home,"backup.db");
                    s.Db.Backup(backup);
                    using(var b=new Ledger(backup))Check(Key(Analytics.Calculate(b.Load(),new Criteria()).Total)=="418,363,405,42","Backup is usable");
                    s.Switch(false);
                    Check(!s.Demo&&s.Data.Events.Count==0&&s.Data.Imports.Count==0&&s.Data.Repairs.Count==0,"Clean official database");
                    MustFail(()=>mixed.Commit(s.Db),"Preview cannot switch databases");
                    var first=Plan(s.Db,"分站样表.xlsx","测试记录").Commit(s.Db);
                    var second=Plan(s.Db,"分站样表.xlsx","烧录记录").Commit(s.Db);
                    Check(first.Accepted==24&&second.Accepted==12,"Both XLSX worksheets selected");
                    var rest=Plan(s.Db,"生产记录.csv").Commit(s.Db);s.Reload();
                    Check(rest.Accepted==1262&&rest.Duplicates==36,"XLSX then CSV de-duplication");
                    Check(Key(s.All.Total)=="418,363,404,41","Order independence");
                    var add=Plan(s.Db,"重复与异常.csv").Commit(s.Db);s.Reload();
                    Check(add.Accepted==1&&add.Invalid==2&&add.Conflicts==1&&add.Duplicates==1,"Partial receipt");
                    Check(s.BySn.ContainsKey("00000112"),"Leading zeros kept");
                    var broken=s.BySn["00000112"].Events.Single();
                    var open=s.Db.Open(broken.Id,"工程师","复核",broken.At.AddSeconds(1));
                    s.Db.Fix(open,"工程师","未就位","重新装配",broken.At.AddSeconds(2));
                    s.Db.Reopen(open,"工程师","补查",broken.At.AddSeconds(3));
                    s.Db.Fix(open,"技术员","端子","更换",broken.At.AddSeconds(4));
                    s.Reload();Check(s.Data.Steps.Count==4&&s.Data.Repairs.Single().Cause=="端子","Multi-cycle repair logged");
                    var sample=Encoding.UTF8.GetBytes("Sn,Kind,At,Station,Result\n00000112,TEST,2026-12-15 07:00:06,FCT-03,PASS\n");
                    var t=Intake.ReadBytes(sample,"复测.csv","");
                    var m=new Dictionary<string,int>{{"Sn",0},{"Kind",1},{"At",2},{"Station",3},{"Result",4}};
                    var attempt=LoadPlan.Create(s.Db,t,m,"AUTO");
                    Check(attempt.Good==1,"Manual mapping");
                    using(var parallel=new Ledger(s.CurrentFile)){var p2=LoadPlan.Create(parallel,t,m,"AUTO");p2.Commit(parallel);}
                    MustFail(()=>attempt.Commit(s.Db),"Concurrent change cancels stale preview");
                    s.Reload();s.Db.Close(open,s.Verification(s.Data.Repairs.Single()).Id,"质检","完成",broken.At.AddSeconds(7));
                }
                using(var reopened=new LocalSession(home))
                {
                    Check(!reopened.Demo&&reopened.Data.Events.Count==1300&&reopened.Data.Repairs.Single().Status=="CLOSED","Restart persistence");
                    reopened.Switch(true);
                    Check(reopened.Data.Repairs.Count==5&&reopened.Data.Events.Count==1299,"Demo separate after reopen");
                }
                EdgeChecks(home);
                var result=new {passed=passes.Count,version="1.0.0",run=id,tests=passes};
                var json=new JavaScriptSerializer().Serialize(result);
                Directory.CreateDirectory("qa/integration");
                File.WriteAllText("qa/integration/check-"+id+".json",json,new UTF8Encoding(false));
                Console.WriteLine("Integration PASS "+passes.Count+" checks "+id);
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine("After "+passes.Count+" checks: "+e);return 1;}
        }
    }
}