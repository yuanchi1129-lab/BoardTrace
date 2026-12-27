using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using BoardTrace;

// Independent readback of the *built* import and database assembly. No UI or analytics calls.
internal static class CrossCheck
{
    static readonly List<string> Evidence = new List<string>();
    static readonly string Work = AppDomain.CurrentDomain.BaseDirectory;
    static int checks;
    static string Digest(string file)
    {
        using(var h=SHA256.Create()) using(var stream=File.OpenRead(file))
            return BitConverter.ToString(h.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
    }
    static void Assert(bool value,string name)
    {
        ++checks;
        if(!value)throw new InvalidOperationException(name);
    }
    static void Block(Action call,string name)
    {
        string reason="";
        try{call();}
        catch(InvalidOperationException e){reason=e.Message;}
        Assert(reason.Length>0,"not blocked: "+name);
        Note("Blocked "+name+" ("+reason+")");
    }
    static void Note(string line){Console.WriteLine(line); Evidence.Add(line);}

    static List<EventRecord> Parse(RawTable table, int invalid=0)
    {
        var parsed=Intake.Parse(table,Intake.Suggest(table),"AUTO");
        var bad=parsed.Where(p=>p.Record==null).ToList();
        Assert(parsed.Count==table.RowCount,"no missing rows");
        Assert(bad.Count==invalid && parsed.All(p=>(p.Record==null)==(p.Error.Length>0)),
            "invalid row count in "+table.SourceFile+" got "+bad.Count+" errors "+string.Join("|",bad.Select(p=>p.Row+" "+p.Error).Take(4)));
        if(invalid>0) Note("Quarantined: "+string.Join("; ",bad.Select(p=>p.Row+" "+p.Error)));
        return parsed.Where(p=>p.Record!=null).Select(p=>p.Record).ToList();
    }
    static void Import(Ledger db,RawTable table,int fresh,int repeated=0,int conflict=0,int rejected=0)
    {
        var rows=Parse(table,rejected);
        var before=db.Load();
        var decision=db.Preview(rows);
        Assert(decision.Count==rows.Count && rows.Count==fresh+repeated+conflict,"decision cardinality");
        Assert(decision.Count(x=>x.State=="NEW")==fresh && decision.Count(x=>x.State=="DUPLICATE")==repeated &&
            decision.Count(x=>x.State=="CONFLICT")==conflict,"counts preview "+table.SourceFile);
        Assert(decision.Where(x=>x.State!="NEW").All(x=>x.Reason.Length>0),"reason for rejected records");
        var preview=db.Load();
        Assert(before.Events.Count==preview.Events.Count && before.Imports.Count==preview.Imports.Count,"preview read-only");
        var receipt=db.Commit(rows,table.SourceFile,table.Sha256,rejected,table.Sheet);
        Assert(receipt.Accepted==fresh && receipt.Duplicates==repeated && receipt.Conflicts==conflict &&
            receipt.Invalid==rejected,"committed counts");
        var after=db.Load();
        Assert(after.Events.Count==before.Events.Count+fresh && after.Imports.Count==before.Imports.Count+1,"batch size");
        Assert(after.Imports.Single(x=>x.Id==receipt.Id).Sha256==table.Sha256,"persisted file hash");
        var saved=after.Events.Where(x=>x.ImportId==receipt.Id).OrderBy(x=>x.SourceRow).ToArray();
        var accepted=decision.Where(x=>x.State=="NEW").Select(x=>x.Record).OrderBy(x=>x.SourceRow).ToArray();
        Assert(saved.Length==fresh,"rows by receipt");
        for(int i=0;i<fresh;i++)
        {
            var a=accepted[i]; var b=saved[i];
            Assert(a.Sn==b.Sn && a.At==b.At && a.Product==b.Product && a.Batch==b.Batch &&
                a.Result==b.Result && a.Station==b.Station && a.Kind==b.Kind && a.Operator==b.Operator &&
                a.Defect==b.Defect && a.Note==b.Note && a.Firmware==b.Firmware && a.SourceFile==b.SourceFile &&
                b.SourceFile==table.SourceFile && b.Sheet==table.Sheet && a.SourceRow==b.SourceRow &&
                b.SourceRow>table.HeaderRow,"SQL exact readback row "+a.SourceRow);
        }
        Note(table.SourceFile+" "+table.Sheet+" new/duplicate/conflict/invalid = "+
            fresh+"/"+repeated+"/"+conflict+"/"+rejected+"; total="+after.Events.Count);
    }

    static void WorkOrder(RawTable baseline,RawTable flash,RawTable test,RawTable anomaly,RawTable supplemental)
    {
        var path=Path.Combine(Work,"main.sqlite");
        var backup=Path.Combine(Work,"backup.sqlite");
        long job,original,confirmation;
        using(var db=new Ledger(path))
        {
            Import(db,baseline,1298);
            Import(db,baseline,0,1298);
            Import(db,flash,0,12);
            Import(db,test,0,24);
            Import(db,anomaly,1,1,1,2);
            var read=db.Load();
            Assert(read.Events.Single(e=>e.Sn=="BT26-0001"&&e.Kind=="FLASH").Firmware=="v1.8.3","conflict did not overwrite");
            Assert(read.Events.Single(e=>e.Sn=="00000112").Note=="含逗号, 需复核","zero padding, quoted comma");
            Assert(!read.Events.Any(e=>e.Sn=="PENDING-1" || e.Sn==""),"invalid rows excluded");
            var sn=read.Events.Where(e=>e.Sn=="BT26-0417").ToList();
            original=sn.Single(e=>e.Result=="FAIL"&&e.Defect=="通信超时"&&e.Station=="FCT-01").Id;
            var start=new DateTime(2026,12,14,13,30,0);
            var invalid=sn.Single(e=>e.Station=="ICT-01").Id;
            Block(()=>db.Open(invalid,"甲","合格无需返修",start),"open from pass");
            job=db.Open(original,"甲","通信异常",start);
            Block(()=>db.Open(original,"甲","重复",start),"duplicate ticket");
            db.Fix(job,"乙","插接松动","复位接插件",start.AddMinutes(10));
            Block(()=>db.Close(job,invalid,"乙","旧工位",start.AddMinutes(12)),"wrong station");
            db.Reopen(job,"乙","复检前需重调",start.AddMinutes(16));
            db.Fix(job,"甲","插接变形","更换接插件",start.AddMinutes(22));
            Import(db,supplemental,1);
            Import(db,supplemental,0,1);
            var verify=db.Load().Events.Single(e=>e.Sn=="BT26-0417"&&e.Station=="FCT-01"&&e.Result=="PASS");
            confirmation=verify.Id;
            Block(()=>db.Close(job,confirmation,"乙","早于复测",verify.At.AddMilliseconds(-1)),"premature closure");
            db.Close(job,confirmation,"乙","回读正常",verify.At);
            Block(()=>db.Close(job,confirmation,"乙","重复",verify.At),"duplicate closure");
            db.Backup(backup);
        }
        foreach(var file in new[]{path,backup})
        using(var db=new Ledger(file))
        {
            var s=db.Load();
            Assert(s.Events.Count==1300 && s.Imports.Count==7 && s.Repairs.Count==1,"reopened counts");
            var work=s.Repairs.Single();
            Assert(work.Id==job && work.TriggerId==original && work.VerifyId==confirmation &&
                work.Status=="CLOSED" && work.Cause=="插接变形" && work.Action=="更换接插件","repair verification links");
            Assert(string.Join(",",s.Steps.OrderBy(x=>x.Id).Select(x=>x.Status))=="OPEN,FIXED,OPEN,FIXED,CLOSED",
                "state audit");
            Assert(s.Steps.Any(x=>x.Note=="原因：插接松动\n措施：复位接插件") && s.Steps.Any(x=>x.Note=="继续返修：复检前需重调"),
                "past repair reason preserved");
            Note(Path.GetFileName(file)+" reopened: 1300 events, 7 receipts, 1 verified repair, 5 steps; trigger "+
                original+" -> verify "+confirmation);
        }
    }
    static void Additional(RawTable baseline,RawTable flash,RawTable test,RawTable anomaly)
    {
        using(var db=new Ledger(Path.Combine(Work,"reversed.sqlite")))
        {
            Import(db,test,24);
            Import(db,flash,12);
            Import(db,baseline,1262,36);
            var s=db.Load();
            Assert(s.Events.Count==1298 && s.Events.Select(e=>e.Sn).Distinct().Count()==420,"reverse order counts");
            Assert(s.Events.Single(e=>e.Sn=="BT26-0001"&&e.Kind=="FLASH").Sheet=="烧录记录","first provenance retained");
        }
        var path=Path.Combine(Work,"independent.sqlite");
        using(var db=new Ledger(path))
        {
            Import(db,anomaly,1,0,2,2);
            Assert(!db.Load().Events.Any(e=>e.Sn=="BT26-0001"),"two conflicting new rows held");
            var input="序列号,工位,时间,结果,类型,备注\r\n"+
                "000Aa,S1,2026-12-10 10:11:12.123,NG,测试,\"含逗号,有换行\r\n“复测”\"\r\n"+
                "000Aa,S1,2026-12-10 10:11:12.124,PASS,测试,同秒不同毫秒\r\n"+
                "000aa,S1,2026-12-10 10:11:12.123,OK,测试,大小写\r\n";
            var raw=Intake.ReadBytes(Encoding.UTF8.GetBytes(input),"multi.csv","");
            var items=Parse(raw);
            Assert(items.Count==3 && items[0].SourceRow==2 && items[1].SourceRow==4 && items[2].SourceRow==5,
                "multiline start row locations: "+string.Join(",",items.Select(i=>i.SourceRow)));
            Assert(items[0].Note.Contains("\n") && items[1].At.Subtract(items[0].At).TotalMilliseconds==1,
                "multiline and millisecond fidelity");
            Assert(db.Preview(items).All(x=>x.State=="NEW"),"original preview");
            using(var second=new Ledger(path)) Import(second,raw,3);
            var changed=db.Commit(items,raw.SourceFile,raw.Sha256,0,"stale preview");
            Assert(changed.Accepted==0 && changed.Duplicates==3,"atomic re-evaluation after concurrent change");
            var s=db.Load();
            Assert(s.Events.Count(e=>e.Sn=="000Aa")==2 && s.Events.Count(e=>e.Sn=="000aa")==1,"case-sensitive");
            Note("Atomic stale preview, multiline row provenance, leading zeros, case, 1 ms separation passed");
        }
    }

    static void VerifyLatestProof()
    {
        // A failed re-test and a new fix must invalidate older evidence even when
        // the stale PASS has a matching station and a timestamp after the first fix.
        using(var db=new Ledger(Path.Combine(Work,"second-fix.sqlite")))
        {
            var rows="序列号,工位,时间,结果,类型,固件版本,备注\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.001,NG,测试,,开路\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.010,OK,测试,,旧通过\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.015,NG,测试,,复测不稳定\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.016,OK,烧录,v1,不同工序\r\n"+
                "000000000000000008,F,2026-12-07 10:00:00.017,OK,测试,,不同板\r\n";
            var input=Intake.ReadBytes(Encoding.UTF8.GetBytes(rows),"repair-rounds.csv","");
            Import(db,input,5);
            var s=db.Load().Events.OrderBy(e=>e.At).ToArray();
            Assert(s[0].Sn=="000000000000000007" && s[4].Sn=="000000000000000008","long text identifier fidelity");
            var t=new DateTime(2026,12,7,10,0,0);
            var job=db.Open(s[0].Id,"技术员","复测",t.AddMilliseconds(2));
            db.Fix(job,"技术员","接触不良","重插",t.AddMilliseconds(8));
            Block(()=>db.Close(job,s[1].Id,"技术员","过期通过",t.AddMilliseconds(20)),"stale pass after newer failure");
            Block(()=>db.Close(job,s[3].Id,"技术员","错误工序",t.AddMilliseconds(20)),"wrong kind");
            Block(()=>db.Close(job,s[4].Id,"技术员","错误板号",t.AddMilliseconds(20)),"wrong board");
            db.Reopen(job,"技术员","重新修复",t.AddMilliseconds(21));
            db.Fix(job,"技术员","焊点异常","重焊",t.AddMilliseconds(22));
            var old=Intake.ReadBytes(Encoding.UTF8.GetBytes("序列号,工位,时间,结果,类型\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.022,OK,测试\r\n"),"same-time.csv","");
            Import(db,old,1);
            var same=db.Load().Events.Single(e=>e.At==t.AddMilliseconds(22));
            Block(()=>db.Close(job,same.Id,"技术员","修复同刻",t.AddMilliseconds(24)),"pass at exact fix time");
            var fresh=Intake.ReadBytes(Encoding.UTF8.GetBytes("序列号,工位,时间,结果,类型\r\n"+
                "000000000000000007,F,2026-12-07 10:00:00.023,OK,测试\r\n"),"new-check.csv","");
            Import(db,fresh,1);
            var ok=db.Load().Events.Single(e=>e.At==t.AddMilliseconds(23));
            db.Close(job,ok.Id,"技术员","新结果",t.AddMilliseconds(24));
            var closed=db.Load();
            Assert(closed.Steps.Count==5 && closed.Repairs.Single().VerifyId==ok.Id,"qualified proof 1 ms after fix");
            Note("After second repair only same-SN, same-kind, same-station latest PASS strictly after fix could close");
        }
    }
    static int Main(string[] args)
    {
        DateTimeOffset start=DateTimeOffset.Now;
        var files=new Dictionary<string,string>();
        bool passed=false;
        try
        {
            RawTable Input(string file,string sheet="")
            {
                var path=Path.Combine(args[0],file);
                var table=Intake.Read(path,sheet);
                files[file]=Digest(path);
                Assert(table.Sha256==files[file] && table.SourceFile==file && table.Sheet==sheet,"input receipt");
                return table;
            }
            const string book="分站样表.xlsx";
            Assert(Intake.Sheets(Path.Combine(args[0],book)).SequenceEqual(new[]{"烧录记录","测试记录"}),"sheet names");
            var flash=Input(book,"烧录记录"); var test=Input(book,"测试记录");
            var baseline=Input("生产记录.csv"); var extra=Input("复测补录.csv"); var anomaly=Input("重复与异常.csv");
            WorkOrder(baseline,flash,test,anomaly,extra);
            Additional(baseline,flash,test,anomaly);
            VerifyLatestProof();
            Assert(files.All(p=>Digest(Path.Combine(args[0],p.Key))==p.Value),"unchanged examples");
            passed=true;
        }
        catch(Exception ex){Note("FAILED "+ex.GetType().Name+" "+ex.Message);}
        var finish=DateTimeOffset.Now;
        string dll=typeof(Ledger).Assembly.Location;
        var payload=new {pass=passed, checks, source="synthetic", module="Intake and Ledger integration", library=Path.GetFileName(dll),
            librarySha256=Digest(dll), examples=files, started=start.ToString("o"), ended=finish.ToString("o"), evidence=Evidence};
        var target="cross-"+finish.ToString("yyyyMMdd-HHmmss-fff")+".json";
        File.WriteAllText(Path.Combine(args[1],target),new JavaScriptSerializer().Serialize(payload),new UTF8Encoding(false));
        Console.WriteLine("QA "+target+" assertions="+checks+" pass="+passed);
        return passed?0:1;
    }
}
