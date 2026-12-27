using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace BoardTrace
{
    // All cases are synthetic. No machine, station, or production database is opened.
    internal static class AnalysisTests
    {
        private static readonly DateTime D = new DateTime(2026, 12, 24);
        private static readonly List<string> Evidence = new List<string>();
        private static int checks;
        private static long id;

        public static int Main()
        {
            DateTimeOffset start = DateTimeOffset.Now;
            try
            {
                HandSample();
                Boundaries();
                Risks();
                Recovery();
                RandomReference.Run();
                Scale();
                Note("All checks passed");
                WriteLog(true, start);
                return 0;
            }
            catch (Exception ex)
            {
                Note("FAILED: " + ex);
                WriteLog(false, start);
                return 1;
            }
        }

        private static void WriteLog(bool pass, DateTimeOffset start)
        {
            var dir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\qa\analysis"));
            Directory.CreateDirectory(dir);
            var end = DateTimeOffset.Now;
            var result = new { module = "BoardTrace.Analytics", data = "synthetic", pass, checks,
                started = start.ToString("o"), finished = end.ToString("o"), evidence = Evidence };
            var name = "result-" + end.ToString("yyyyMMdd-HHmmss-fff") + "-" + Process.GetCurrentProcess().Id + ".json";
            File.WriteAllText(Path.Combine(dir, name), new JavaScriptSerializer().Serialize(result), new UTF8Encoding(false));
            Console.WriteLine("QA " + name);
        }

        internal static void Note(string message)
        {
            var line = "[" + checks + "] " + message;
            Evidence.Add(line);
            Console.WriteLine(line);
        }

        internal static void Check(bool value, string name)
        {
            checks++;
            if (!value) throw new InvalidOperationException(name);
        }

        private static void Reject(Action call, string name)
        {
            try { call(); }
            catch (ArgumentException) { Check(true, name); return; }
            throw new InvalidOperationException("Must reject: " + name);
        }

        internal static EventRecord Log(string sn, int minute, string station = "A", bool ok = true,
            string defect = "", string fw = "", string kind = "TEST", string product = "", string batch = "")
        {
            return new EventRecord { Sn = sn, At = D.AddMinutes(minute), Station = station, Kind = kind,
                Result = ok ? "PASS" : "FAIL", Firmware = fw, Defect = defect, Id = ++id, Product = product,
                Batch = batch, SourceFile = "synthetic.csv", SourceRow = checked((int) id + 1) };
        }

        private static EventRecord Flash(string sn, int minute, string fw, bool ok = true,
            string product = "", string batch = "", string station = "P")
            => Log(sn, minute, station, ok, ok ? "" : "烧录失败", fw, "FLASH", product, batch);

        internal static void Yield(YieldRow row, int tested, int first, int last, int retested, string label)
        {
            Check(row.Tested == tested && row.FirstPass == first && row.FinalPass == last && row.Retested == retested,
                label + " expected " + string.Join("/", tested, first, last, retested) +
                " got " + string.Join("/", row.Tested, row.FirstPass, row.FinalPass, row.Retested));
        }

        private static void HandSample()
        {
            var d = new Snapshot();
            d.Events.AddRange(new[] {
                Flash("0001",0,"v1",true,"P1","B1"),Log("0001",5,"A",false,"开路"),Log("0001",6,"A",false,"开路"),
                Log("0001",7,"B"),Log("0001",1441),
                Flash("0002",0,"v1",true,"P1","B1"),Log("0002",10),Log("0002",10,"B"),Log("0002",1502,"B",false,"开路"),
                Log("0003",1441,product:"P2",batch:"B2"),Flash("0004",0,"v1",false,"P2","B2"),
                Flash("0005",1,"v1",true,"P2","B3"),Log("0005",1442,"B",false),Flash("0005",1443,"v2"),
                Flash("0006",2,"v1",true,"P1","B2")
            });
            d.Repairs.AddRange(new[] {
                new Repair{Id=2,Sn="0001",Status="CLOSED",Opened=D.AddMinutes(8)},
                new Repair{Id=1,Sn="0001",Status="CLOSED",Opened=D.AddMinutes(5)},
                new Repair{Id=3,Sn="0002",Status="OPEN",Opened=D.AddMinutes(1504)},
                new Repair{Id=4,Sn="0005",Status="FIXED",Opened=D.AddMinutes(1443),
                    TriggerId=d.Events.Single(e=>e.Sn=="0005" && e.Kind=="TEST").Id, Fixed=D.AddMinutes(1444)}
            });
            d.Events.Reverse();
            var src = new JavaScriptSerializer().Serialize(d);
            var r = Analytics.Calculate(d);
            Yield(r.Total,4,2,2,2,"totals");
            Check(r.Units.Count == 6, "keep flash-only");
            var u=r.Units.Single(x=>x.Sn=="0001");
            Check(u.Tested && !u.FirstPass && u.FinalPass && u.Retested && u.Failures == 2 && u.Warnings.Count==0, "A");
            Check(u.Events.Count==5 && u.FirstTest==D.AddMinutes(5) && u.LastAt==D.AddMinutes(1441) &&
                u.Events[0].SourceFile=="synthetic.csv" && u.Events[0].SourceRow>0, "A chronology and provenance");
            Check(u.Repairs.Select(x=>x.Id).SequenceEqual(new long[]{1,2}),"repair chronology");
            Check(r.Units.First().Sn=="0002" && r.Units[0].Warnings.Contains("待返修"),"most recent board and repair");
            Check(r.Units.Single(x=>x.Sn=="0003").Warnings.Contains("缺少烧录记录"),"missing FLASH");
            Check(r.Units.Single(x=>x.Sn=="0004").Warnings.Contains("末次烧录失败"),"flash fail");
            Check(r.Units.Single(x=>x.Sn=="0005").Firmware=="v2" &&
                r.Units.Single(x=>x.Sn=="0005").Warnings.Any(t=>t.Contains("待复测")),"latest firmware and pending repair");
            Check(r.Units.Single(x=>x.Sn=="0006").Warnings.Contains("烧录后未测试"),"no test");
            Check(src==new JavaScriptSerializer().Serialize(d), "snapshot not mutated");
            Check(r.Defects.Count==2 && r.Defects[0].Key=="开路" && r.Defects[0].Count==3 &&
                r.Defects[0].Boards==2 && r.Defects[1].Key=="" && r.Defects[1].Count==1, "defects: occurrences vs boards");
            Check(r.Days.Select(x=>x.Key).SequenceEqual(new[]{"2026-12-24","2026-12-25"}),"local day labels");
            Yield(r.Days[0],2,1,1,2,"first day");
            Yield(r.Days[1],2,1,1,0,"second day");
            Yield(r.Stations.Single(x=>x.Key=="A"),3,2,3,1,"station A");
            Yield(r.Stations.Single(x=>x.Key=="B"),3,2,1,1,"station B");
            Yield(r.Products.Single(x=>x.Key=="P1"),2,1,1,2,"product P1");
            Yield(r.Batches.Single(x=>x.Key=="B2"),1,1,1,0,"batch B2");
            var byA = Analytics.Calculate(d,new Criteria { Station="A" });
            Yield(byA.Total,3,2,3,1,"scope A");
            Check(byA.Units.Count==3 && byA.Stations.Count==1 && byA.Defects[0].Count==2 &&
                byA.Defects[0].Boards==1,"A excludes unrelated flash and TEST");
            var v=byA.Units.Single(x=>x.Sn=="0002");
            Check(v.FirstPass && v.FinalPass && !v.Retested && v.Events.Count==4 && v.Failures==0 &&
                v.Warnings.Contains("末测有失败记录"),"scope A and whole-board risk");
            var day=Analytics.Calculate(d,new Criteria{From=D,To=D});
            Yield(day.Total,2,1,1,2,"next day included in initial cohort");
            Check(day.Units.Count==2 && day.Days.Count==1 && day.Defects[0].Count==3,"carry-over failures");
            var p2=Analytics.Calculate(d,new Criteria{Product="P2",Batch="B2"});
            Yield(p2.Total,1,1,1,0,"product + batch");
            Check(p2.Units.Count==2,"untested kept for product only");
            Yield(Analytics.Calculate(d,new Criteria{Batch="B1",Station="B",Product="P1",From=D,To=D}).Total,
                2,2,1,1,"combined scope");
            Note("Hand example: 6 boards, 4 tested, 2 first-pass, 2 final-pass, 2 retested; stations A=2/3 -> 3/3, B=2/3 -> 1/3; 3 open-circuit occurrences across 2 boards");
        }

        private static void Boundaries()
        {
            var d=new Snapshot();
            var empty=Analytics.Calculate(d);
            Yield(empty.Total,0,0,0,0,"zero denominator");
            Check(empty.Units.Count+empty.Defects.Count+empty.Days.Count==0,"empty groups");
            d.Events.Add(Flash("only",1,"1"));
            Yield(Analytics.Calculate(d).Total,0,0,0,0,"no tests");
            Check(Analytics.Calculate(d,new Criteria{From=D}).Units.Count==0,"no implicit date for untested");
            d.Events.Clear();
            d.Events.AddRange(new[]{Log("0a",1440,""),Log("0A",1440,"A"),Log("a",1439,"A"),
                Log("0a",1438,"X",false,"E"),Log("a",1442,"A",false,"E")});
            d.Events[2].At=D.AddDays(1).AddMilliseconds(-1);
            var r=Analytics.Calculate(d,new Criteria { From=D,To=D });
            Yield(r.Total,2,1,0,1,"inclusive final millisecond; cross-date later failure");
            Check(Analytics.Calculate(d).Units.Count==3,"case-sensitive SN with zeros");
            var next=Analytics.Calculate(d,new Criteria {From=D.AddDays(1),To=D.AddDays(1)});
            Yield(next.Total,1,1,1,0,"don't count across days twice");
            Yield(Analytics.Calculate(d,new Criteria{MissingStation=true,From=D.AddDays(1)}).Total,
                1,1,1,0,"first at blank station differs from first global");
            Check(Analytics.Calculate(d,new Criteria{MissingProduct=true,MissingBatch=true}).Units.Count==3,"blank groups");
            Check(Analytics.Calculate(d,new Criteria{To=DateTime.MaxValue}).Units.Count==3,"no overflow on max day");
            Check(Analytics.Calculate(d,new Criteria{Station="absent"}).Units.Count==0,"unknown station");
            Reject(()=>Analytics.Calculate(d,new Criteria { From=D.AddDays(1),To=D }),"invalid dates");
            Reject(()=>Analytics.Calculate(null),"null source");
            Reject(()=>Analytics.Calculate(new Snapshot{Events={Log("S",1,kind:"NOTE")}}),"unknown kind");
            Reject(()=>Analytics.Calculate(new Snapshot{Events={Log("",1)}}),"blank SN");
            Reject(()=>Analytics.Calculate(new Snapshot{Events={Log("S",1),Log("S",1)}}),"repeated key");
            Reject(()=>Analytics.Calculate(new Snapshot{Events={Log("S",1,batch:"a"),Log("S",2,batch:"b")}}),"mixed identity");
            Note("Date boundaries, zero denominator, missing dimensions, source validation and case sensitivity passed");
        }

        private static void Risks()
        {
            UnitTrace Unit(params EventRecord[] e) => Analytics.Calculate(new Snapshot{ Events=e.ToList() }).Units.Single();
            var u=Unit(Flash("S",1,"1"),Log("S",2),Flash("S",3,"2"));
            Check(u.FirstPass && u.FinalPass && u.Firmware=="2" && u.Warnings.Contains("烧录后未测试"),"historical pass plus reflash");
            u=Unit(Flash("S",1,"1"),Log("S",2),Flash("S",3,"2",false));
            Check(u.Firmware=="1" && u.Warnings.Contains("末次烧录失败"),"failed flash does not replace successful version");
            u=Unit(Flash("S",1,"1"),Log("S",2,fw:"2"));
            Check(u.Warnings.Contains("末测固件与烧录不一致"),"version discrepancy");
            u=Unit(Flash("S",1,"1"),Log("S",2,fw:"1"),Flash("S",3,"2"),Log("S",4,fw:"2"));
            Check(u.Warnings.Count==0,"valid update");
            u=Unit(Flash("S",1,"1"),Log("S",2),Flash("S",3,"2"),Log("S",4,"B"));
            Check(!u.Retested && u.Warnings.Any(w=>w.Contains("部分工位")),"station route gap with distinct test steps");
            u=Unit(Flash("S",1,"1"),Log("S",1));
            Check(u.Warnings.Any(w=>w.Contains("同刻")),"unknown order");
            u=Unit(Flash("S",1,"1"),Flash("S",1,"2",station:"P2"));
            Check(u.Firmware=="" && u.Warnings.Contains("同刻烧录版本不一致"),"ambiguous latest successful FLASH");
            u=Unit(Flash("S",1,"1"),Flash("S",1,"2",false,station:"P2"));
            Check(u.Warnings.Contains("同刻烧录结果冲突"),"mixed simultaneous result");
            var failed=Log("S",1,"A",false,"bad");
            var data=new Snapshot{Events={failed,Log("S",3,"A"),Log("S",4,"B"),Flash("S",5,"v1",station:"A")},
                Repairs={new Repair{Id=10,TriggerId=failed.Id,Status="FIXED",Sn="S",Opened=D.AddMinutes(2),Fixed=D.AddMinutes(3)}}};
            bool Has(string s)=>Analytics.Calculate(data).Units.Single().Warnings.Contains(s);
            Check(Has("修复后待复测"),"same instant and wrong kind/station never verify a FIXED repair");
            data.Events.Add(Log("S",6,"A"));
            Check(Has("复测通过，待关单"),"actual verification pending close");
            data.Events.Add(Log("S",7,"A",false));
            Check(Has("复测失败，待处理"),"most recent failure precludes confirming an older pass");
            data.Events.Add(Log("S",9,"A"));
            data.Repairs[0].Fixed=D.AddMinutes(9);
            Check(Has("修复后待复测"),"only events strictly after current fix");
            Note("Firmware changes, same-time ambiguity, unresolved tests, repair verification and partial station coverage passed");
        }

        private static void Recovery()
        {
            var d=new Snapshot();
            for(int n=0;n<100;n++)
            {
                var sn=n.ToString("D3");
                d.Events.Add(Flash(sn,0,"v1"));
                d.Events.Add(Log(sn,1,ok:n>=10));
                if(n<10)d.Events.Add(Log(sn,1442));
            }
            Yield(Analytics.Calculate(d,new Criteria{From=D,To=D}).Total,100,90,100,10,"retest recovery");
            Yield(Analytics.Calculate(d,new Criteria{From=D.AddDays(1)}).Total,0,0,0,0,"retest isn't a new board");
            Note("100 SN, 90 first-pass and 10 repaired next day: first-pass 90%, final-pass 100%, 0 new boards next day");
        }

        private static void Scale()
        {
            const int n=20000;
            var data=new Snapshot();
            for(int i=1;i<=n;i++)
            {
                string sn=i.ToString("D8",CultureInfo.InvariantCulture);
                data.Events.Add(Flash(sn,0,"v3",true,"P"+i%4,"L"+i%27));
                data.Events.Add(Log(sn,1,"A",i%5!=0,"A_error"));
                data.Events.Add(Log(sn,2,"B",i%7!=0,"B_error"));
                data.Events.Add(Log(sn,1441,"A"));
                data.Events.Add(Log(sn,1442,"B",i%11!=0,"B_error"));
            }
            data.Events.Reverse();
            var sw=Stopwatch.StartNew();
            var r=Analytics.Calculate(data,new Criteria{To=D});
            sw.Stop();
            Yield(r.Total,n,n-n/5-n/7+n/35,n-n/11,n,"large inclusion-exclusion");
            Yield(r.Stations.Single(t=>t.Key=="A"),n,n-n/5,n,n,"large A");
            Yield(r.Stations.Single(t=>t.Key=="B"),n,n-n/7,n-n/11,n,"large B");
            var defect=r.Defects.Single(x=>x.Key=="B_error");
            Check(defect.Count==n/7+n/11 && defect.Boards==n/7+n/11-n/77,"large reason sets");
            Check(r.Products.Count==4 && r.Batches.Count==27 && r.Units.Count==n && r.Days.Count==1,"large group cardinality");
            Note("100000 events / 20000 boards: first " + r.Total.FirstPass + ", final " + r.Total.FinalPass +
                ", retest " + r.Total.Retested + ", in-memory calculation " + sw.ElapsedMilliseconds + " ms (no I/O)");
        }
    }
}
