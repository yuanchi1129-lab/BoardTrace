using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static BoardTrace.AnalysisTests;

namespace BoardTrace
{
    // Independent LINQ reference. Assign first-at-station and latest-at-station outcomes
    // via Min / Max order in partitioned sequences, then group serial numbers into cohorts.
    internal static class RandomReference
    {
        private sealed class Sample
        {
            public string Sn, Product, Batch;
            public EventRecord[] History, Tests, First, Last;
            public bool Tested => Tests.Length > 0;
            public bool Retested => Tests.Length > First.Length;
            public bool Pristine => Tested && First.All(t => t.Result == "PASS");
            public bool Good => Tested && Last.All(t => t.Result == "PASS");

            public Sample(EventRecord[] history, EventRecord[] tests)
            {
                Sn = history[0].Sn;
                Product = history.Select(e => e.Product).FirstOrDefault(p => p.Length > 0) ?? "";
                Batch = history.Select(e => e.Batch).FirstOrDefault(p => p.Length > 0) ?? "";
                History = history;
                Tests = tests;
                var bySite = Tests.GroupBy(t => t.Station).ToArray();
                First = bySite.Select(g => g.First()).ToArray();
                Last = bySite.Select(g => g.Last()).ToArray();
            }
        }

        private static void CompareGroup(YieldRow row,IEnumerable<Sample> members)
        {
            var m=members.ToArray();
            Yield(row,m.Length,m.Count(x=>x.Pristine),m.Count(x=>x.Good),m.Count(x=>x.Retested),"reference "+row.Key);
        }

        private static void CompareTable(List<YieldRow> table,Sample[] members,Func<Sample,string> key)
        {
            var map=members.GroupBy(key).ToDictionary(g=>g.Key);
            Check(table.Count==map.Count,"group count");
            foreach(var row in table) CompareGroup(row,map[row.Key]);
        }

        private static void Compare(Snapshot data,Criteria f)
        {
            var actual=Analytics.Calculate(data,f);
            var units=data.Events.GroupBy(x=>x.Sn).Select(g=>
            {
                var all=g.OrderBy(r=>r.At).ToArray();
                var t=all.Where(e=>e.Kind=="TEST" && (f.MissingStation?e.Station=="":f.Station=="" || e.Station==f.Station)).ToArray();
                return new Sample(all,t);
            })
            .Where(x=>(f.Product=="" || x.Product==f.Product) && (f.Batch=="" || x.Batch==f.Batch))
            .Where(x=>x.Tested
                ? (!f.From.HasValue || x.Tests[0].At.Date>=f.From.Value.Date) && (!f.To.HasValue || x.Tests[0].At.Date<=f.To.Value.Date)
                : !f.From.HasValue && !f.To.HasValue && !f.MissingStation && f.Station=="")
            .ToDictionary(x=>x.Sn);
            Check(actual.Units.Count==units.Count,"serial cohort");
            foreach(var u in actual.Units)
            {
                var a=units[u.Sn];
                Check(u.Tested==a.Tested && u.FirstPass==a.Pristine && u.FinalPass==a.Good &&
                    u.Retested==a.Retested && u.Failures==a.Tests.Count(x=>x.Result=="FAIL") &&
                    u.Product==a.Product && u.Batch==a.Batch && u.FirstTest==(a.Tested?a.Tests[0].At:default) &&
                    u.Events.SequenceEqual(a.History), "case "+u.Sn);
            }
            var m=units.Values.Where(x=>x.Tested).ToArray();
            CompareGroup(actual.Total,m);
            CompareTable(actual.Days,m,x=>x.Tests[0].At.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            CompareTable(actual.Products,m,x=>x.Product);
            CompareTable(actual.Batches,m,x=>x.Batch);
            var perSite=m.SelectMany(x=>x.Tests.GroupBy(z=>z.Station).Select(g=>new Sample(x.History,g.ToArray()))).ToArray();
            CompareTable(actual.Stations,perSite,x=>x.Tests.First().Station);
            var fails=m.SelectMany(x=>x.Tests).Where(t=>t.Result=="FAIL").GroupBy(t=>t.Defect).ToDictionary(g=>g.Key);
            Check(actual.Defects.Count==fails.Count, "defect groups");
            foreach(var row in actual.Defects)
                Check(fails[row.Key].Count()==row.Count && fails[row.Key].Select(t=>t.Sn).Distinct().Count()==row.Boards,
                    "distinct failures "+row.Key);
        }

        public static void Run()
        {
            var rng=new Random(792662);
            var data=new Snapshot();
            var sites=new[]{"A","x","X",""};
            for(int i=0;i<300;i++)
            {
                string sn="000"+i, p=i%17==0?"":"P"+i%3,b=i%11==0?"":"B"+i%5;
                int min=rng.Next(4200);
                data.Events.Add(Log(sn,min,"F",true,"","v1","FLASH",p,b));
                int count=rng.Next(11);
                for(int step=1;step<=count;step++)
                {
                    min+=rng.Next(1,901);
                    data.Events.Add(Log(sn,min,sites[rng.Next(4)],rng.Next(4)!=0,"E"+rng.Next(6)));
                }
            }
            data.Events=data.Events.OrderBy(e=>rng.Next()).ToList();
            var day=new DateTime(2026,12,24);
            int before=data.Events.Count;
            Compare(data,new Criteria());
            for(int i=1;i<=80;i++)
            {
                var f=new Criteria{Product=i%3==1?"P"+rng.Next(3):"",Batch=i%5==3?"B"+rng.Next(5):"",
                    Station=i%3==0?sites[rng.Next(3)]:"",MissingStation=i%7==1};
                if(i%2==0) f.From=day.AddDays(rng.Next(0,4));
                if(i%4!=1) f.To=day.AddDays(rng.Next(3,6));
                Compare(data,f);
            }
            Note("Independent grouped reference, seed 792662, " + before + " mixed events, 300 serials, 81 cohort/filter combinations passed");
        }
    }
}
