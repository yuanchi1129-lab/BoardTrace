using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace CheckRelease
{
    using BoardTrace;
    // Deliberately compiled as an external consumer of the shipped executable.
    internal static class Audit
    {
        static string folder=AppDomain.CurrentDomain.BaseDirectory;
        static readonly List<string> ok=new List<string>();
        static readonly Dictionary<string,long> timing=new Dictionary<string,long>();
        static void Check(bool pass,string what)
        {
            if(!pass)throw new Exception("Failed: "+what);
            ok.Add(what);
        }
        static string FileHash(string file)
        {
            using(var h=SHA256.Create())using(var f=File.OpenRead(file))return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").ToLowerInvariant();
        }
        static IEnumerable<DependencyObject> Desc(DependencyObject parent)
        {
            yield return parent;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var child in Desc(VisualTreeHelper.GetChild(parent,i)))yield return child;
        }
        static void Smoke(Assembly library)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            using(var s=new LocalSession(Path.Combine(folder,"isolated-sample")))
            {
                Check(s.Demo&&s.Data.Events.Count==1298&&s.All.Units.Count==420,"Embedded demo data");
                var page=(FrameworkElement)Activator.CreateInstance(library.GetType("BoardTrace.Workspace",true),new object[]{s});
                for(int i=0;i<7;i++)
                {
                    void Layout(){page.Measure(new Size(1280,754));page.Arrange(new Rect(0,0,1280,754));page.UpdateLayout();}
                    Layout();
                    var btn=Desc(page).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="nav-"+i);
                    btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,btn));Layout();
                    string title=new[]{"生产概览","导入记录","单板追溯","返修管理","良率分析","数据管理","使用指南"}[i];
                    Check(Desc(page).OfType<TextBlock>().Any(t=>t.Text==title&&t.FontSize>=21),"Actual WPF view "+i);
                }
            }
            Check(app.Windows.Count==0,"No visible window");
            app.Shutdown();
        }
        static void Generate(string file)
        {
            using(var writer=new StreamWriter(file,false,new UTF8Encoding(true)))
            {
                writer.WriteLine("SN,Product,Batch,Kind,At,Station,Result,Firmware,Defect,Operator,Note");
                for(int i=0;i<40000;i++)
                {
                    string fields="B"+i.ToString("000000")+",MX,LOT"+(i%5);
                    writer.WriteLine(fields+",FLASH,2026-11-01 10:00:00.001,V01,PASS,v2.0,,OP1,Start");
                    if(i%2==0)
                    {
                        writer.WriteLine(fields+",TEST,2026-11-02 11:01:00.000,F01,"+(i%10==0?"FAIL,v2.0,J02":"PASS,v2.0,")+",OP2,Retest");
                        writer.WriteLine(fields+",TEST,2026-11-01 10:01:00.123,F01,FAIL,v2.0,E01,OP2,First");
                    }
                    else writer.WriteLine(fields+",TEST,2026-11-01 10:01:00.123,F01,PASS,v2.0,,OP2,First");
                }
            }
        }
        static void Import(string file,string database)
        {
            using(var db=new Ledger(database))
            {
                var sw=Stopwatch.StartNew();
                var raw=Intake.Read(file,"");
                var plan=LoadPlan.Create(db,raw,Intake.Suggest(raw),"AUTO");
                timing["parse_and_preview_ms"]=sw.ElapsedMilliseconds;sw.Restart();
                Check(plan.Lines.Count==100000&&plan.Good==100000&&plan.Bad+plan.Clashes+plan.Skipped==0,"100k valid lines");
                var receipt=plan.Commit(db);
                timing["transaction_ms"]=sw.ElapsedMilliseconds;
                Check(receipt.Accepted==100000&&receipt.Sha256==FileHash(file),"100k committed with correct SHA");
            }
        }
        static void Readback(string database)
        {
            var sw=Stopwatch.StartNew();
            using(var db=new Ledger(database))
            {
                var s=db.Load();
                timing["reopen_read_ms"]=sw.ElapsedMilliseconds;
                sw.Restart();
                var r=Analytics.Calculate(s,new Criteria{From=new DateTime(2026,11,1),To=new DateTime(2026,11,1)});
                timing["analytics_ms"]=sw.ElapsedMilliseconds;
                Check(s.Events.Count==100000&&s.Imports.Count==1,"Reopen 100k");
                Check(r.Total.Tested==40000&&r.Total.FirstPass==20000&&r.Total.FinalPass==36000&&r.Total.Retested==20000,"First 50%, final 90%, 20k retested");
                Check(r.Defects.Sum(x=>x.Count)==24000&&r.Defects.Count==2&&r.Batches.Count==5&&r.Days.Count==1,"Cohort and defect conservation");
                var sn=r.Units.Single(x=>x.Sn=="B000002");
                Check(sn.Events[1].Result=="FAIL"&&sn.Events[2].Result=="PASS"&&sn.Events[1].SourceRow>sn.Events[2].SourceRow,"Serial provenance after unordered replay");
                var export=Path.Combine(folder,"roundtrip.csv");
                sw.Restart();CsvOut.Save(export,CsvOut.Events(s.Events));timing["csv_export_ms"]=sw.ElapsedMilliseconds;
            }
        }
        static void Reimport(string database)
        {
            using(var db=new Ledger(database))
            {
                var sw=Stopwatch.StartNew();
                var rt=Intake.Read(Path.Combine(folder,"roundtrip.csv"),"");
                var again=LoadPlan.Create(db,rt,Intake.Suggest(rt),"AUTO");
                timing["reimport_preview_ms"]=sw.ElapsedMilliseconds;
                Check(again.Good+again.Clashes+again.Bad==0&&again.Skipped==100000,"100k export -> import unchanged");
            }
        }
        [STAThread] static int Main()
        {
            try
            {
                string asm=typeof(Ledger).Assembly.Location;
                var hash=FileHash(asm);
                Check(Path.GetFileName(asm)=="BoardTrace.exe","Actual release assembly");
                Smoke(typeof(Ledger).Assembly);
                Console.WriteLine("Embedded application and 7 pages OK");
                string file=Path.Combine(folder,"stress.csv"),db=Path.Combine(folder,"stress.db");
                Generate(file);Import(file,db);Readback(db);Reimport(db);
                var peak=Process.GetCurrentProcess().PeakWorkingSet64/1048576;
                var report=new{exe=hash,passed=ok.Count,checks=ok,synthetic=true,rows=100000,boards=40000,first=20000,final=36000,retests=20000,peakProcessMiB=peak,timing=timing};
                string json=new JavaScriptSerializer().Serialize(report);
                Directory.CreateDirectory("qa/audit");
                File.WriteAllText("qa/audit/package-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".json",json,new UTF8Encoding(false));
                Console.WriteLine(json);
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
