using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using Path=System.IO.Path;

namespace BoardTrace
{
    // Offscreen UI tests. No HWND is shown, no user input, no file pickers and no clipboard.
    public static class VisualTests
    {
        static Workspace view;
        static string run;
        static int W=1350,H=805,images;
        static readonly List<string> checks=new List<string>();
        static readonly List<string> alerts=new List<string>();
        static IEnumerable<DependencyObject> All(DependencyObject root)
        {
            yield return root;
            int n=VisualTreeHelper.GetChildrenCount(root);
            for(int i=0;i<n;i++) foreach(var e in All(VisualTreeHelper.GetChild(root,i)))yield return e;
        }
        static T Find<T>(string id) where T:FrameworkElement
        {
            var item=All(view).OfType<T>().FirstOrDefault(x=>AutomationProperties.GetAutomationId(x)==id);
            if(item==null)throw new Exception("Missing "+id+" on "+string.Join(" | ",All(view).OfType<TextBlock>().Where(t=>t.Text.Length>0).Select(t=>t.Text).Take(32)));
            return item;
        }
        static void Click(string id)
        {
            var el=Find<Button>(id);
            Check(el.IsEnabled,"Enabled "+id);
            el.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,el));
            Sync();
        }
        static void Text(string id,string value){Find<TextBox>(id).Text=value;}
        static void Check(bool ok,string note)
        {
            if(!ok)throw new Exception(note);
            checks.Add(note);
        }
        static void Sync()
        {
            var sw=Stopwatch.StartNew();
            for(int i=0;i<5||view.Working;i++)
            {
                if(sw.Elapsed.TotalSeconds>60)throw new TimeoutException("UI timeout");
                view.ScaleFor(W,H);
                view.Measure(new Size(W,H));view.Arrange(new Rect(0,0,W,H));view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                if(view.Working)Thread.Sleep(8);
            }
        }
        static void Shot(string name)
        {
            Sync();
            var bmp=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);
            bmp.Render(view);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
            using(var f=File.Create(Path.Combine(run,name+".png")))encoder.Save(f);
            images++;
            var bytes=new byte[4];bmp.CopyPixels(new Int32Rect(11,11,1,1),bytes,4,0);
            Check(bytes[3]!=0,"Nonempty "+name);
            var controls=All(view).OfType<Button>().Where(x=>x.IsEnabled&&x.Visibility==Visibility.Visible&&x.ActualHeight>0).ToList();
            foreach(var c in controls){
                var box=c.TransformToAncestor(view).TransformBounds(new Rect(c.RenderSize));
                if(box.Width<=5||box.Height<12||box.X < -2||box.Right>W+2)
                    alerts.Add(name+" / "+AutomationProperties.GetAutomationId(c)+" "+box);
            }
            Console.WriteLine("Rendered "+name+" "+W+"x"+H);
        }
        static void Page(int index,string name){Click("nav-"+index);Shot(name);}
        static void Entry(string path){view.AcceptFiles(new[]{Path.GetFullPath("examples/"+path)});Sync();}
        static void Switch(){Click("switch");Click("confirm");}
        static void ConfirmBatch(){Click("import-confirm");Click("confirm");Check(!view.DialogOpen,"Committed batch");}
        static void MakeBook(string file)
        {
            using(var input=ZipFile.OpenRead("examples/分站样表.xlsx"))
            using(var output=ZipFile.Open(file,ZipArchiveMode.Create))
                foreach(var part in input.Entries)
                {
                    using(var dest=output.CreateEntry(part.FullName).Open())
                    {
                        if(part.FullName=="xl/worksheets/sheet1.xml")
                        {
                            var empty=Encoding.UTF8.GetBytes("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData/></worksheet>");
                            dest.Write(empty,0,empty.Length);
                        }
                        else using(var src=part.Open())src.CopyTo(dest);
                    }
                }
        }
        static void Regression(LocalSession s)
        {
            string tmp=s.Home;
            string book=Path.Combine(tmp,"空白首页.xlsx");
            MakeBook(book);view.ClearImport();view.AcceptFiles(new[]{book});Sync();
            Check(view.review?.Table==null&&view.review?.Sheets.Count==2,"Empty first sheet offers sheet picker");
            Click("sheets");Find<ComboBox>("sheet-select").SelectedIndex=1;Click("confirm");
            Check(view.review.Plan.Good==24&&view.review.Table.Sheet=="测试记录","Second sheet available after empty first");
            var path=Path.Combine(tmp,"更新.csv");
            File.WriteAllText(path,"SN,Time,Result\nA1,2026-05-05 15:30:00,NG\n",new UTF8Encoding(true));
            view.ClearImport();view.AcceptFiles(new[]{path});Sync();
            Check(view.review.Plan==null,"Ambiguous test vs flash prompts mapping");
            Click("fix-format");Find<ComboBox>("map-mode").SelectedIndex=1;Click("confirm");
            Check(view.review.Plan.Good==1,"Type override");
            File.AppendAllText(path,"A2,2026-05-05 15:30:01,OK\n",new UTF8Encoding(false));
            Click("import-confirm");Click("confirm");
            Check(view.review.Receipt==null&&s.Data.Events.Count==0,"Changed source rejected without insert");
            Click("reload-file");Check(view.review.Plan.Good==2&&view.review.Mode=="TEST","Reread recognizes actual changed bytes and keeps mapping");
            File.WriteAllText(path,"SN,Kind,At,Result\nA3,TEST,2026-05-05 15:30:00,OK\n",new UTF8Encoding(true));
            Click("reload-file");Check(view.review.Plan.Good==1&&view.review.Mode=="AUTO","Changed schema remapped on reread");
            view.ClearImport();view.Go(1);Sync();
        }
        static void SimilarSerials(LocalSession s)
        {
            var records=new List<EventRecord>();
            foreach(string sn in new[]{"12","123"})
                records.Add(new EventRecord{Sn=sn,At=new DateTime(2026,12,13,9,0,0),Kind="TEST",Result="FAIL"});
            s.Db.Commit(records,"similar.csv","",0,"");s.Reload();
            foreach(string sn in new[]{"12","123"})
            {
                var e=s.BySn[sn].Events[0];s.Db.Open(e.Id,"负责人 12","模拟故障",e.At.AddSeconds(3));
            }
            s.Reload();view.RepairsFor("12");Sync();
            var list=Find<DataGrid>("job-list");
            Check(list.Items.Count==1&&list.Picked<Repair>().Sn=="12","Exact ticket link avoids 12 -> 123");
            var job=list.Picked<Repair>();
            var failed=s.ById[job.TriggerId];
            s.Db.Fix(job.Id,"QA","未接触","修理",failed.At.AddSeconds(6));
            var pass=failed.Copy();pass.At=failed.At.AddSeconds(15);pass.Product="后来才有的型号";pass.Result="PASS";
            s.Db.Commit(new List<EventRecord>{pass},"updated.csv","",0,"QA");s.Reload();
            var history=view.HistoryRows(s.BySn["12"]).ToList();
            Check(history[1][1]==""&&history.Last()[1]=="后来才有的型号","Trace export retains original empty event fields");
            view.RepairsFor("12");Sync();Click("verify-job");
            Text("job-time","2026-12-14 19:00:00");Click("confirm");
            Check(view.DialogOpen&&s.Data.Repairs.First(x=>x.Id==job.Id).Status=="FIXED","Missing station requires manual check");
            Find<CheckBox>("station-check").IsChecked=true;
            Click("confirm");Check(s.Data.Repairs.First(x=>x.Id==job.Id).Note.Contains("人工确认"),"Manual station check recorded");
            view.TraceTo("12");Sync();Check(Find<DataGrid>("trace-list").Picked<UnitTrace>().Sn=="12","SN search prefers exact match");
        }
        static void Run(LocalSession s)
        {
            view=new Workspace(s);Sync();Shot("01-overview");
            Page(1,"02-intake");
            Entry("重复与异常.csv");Shot("03-preview");
            Check(view.review.Plan.Good==1&&view.review.Plan.Clashes==1,"Mixed plans visible");
            Click("mapping");Shot("04-map");Click("confirm");
            Check(view.review.Plan.Skipped==1,"Map refresh retains provenance");
            Click("view-4");Check(Find<DataGrid>("preflight").Items.Count==2,"Two invalid rows isolated");
            Click("import-confirm");Shot("05-confirm");Click("cancel");
            Check(s.Data.Events.Count==1298&&view.review.Receipt==null,"Cancel is read-only");
            Click("sn-search");Text("trace-query","BT26-0417");Click("trace-run");
            Check(Find<DataGrid>("trace-list").Items.Count==1,"Exact SN found");
            Shot("06-sn");
            Check(Find<DataGrid>("timeline").Items.Count==5,"Three operations plus two repair steps");
            Text("trace-query","missing-case");Click("trace-run");Check(Find<DataGrid>("trace-list").Items.Count==0,"No-match list empty");
            view.TraceTo("BT26-0402");Shot("07-firmware");
            Page(3,"08-repairs");
            Click("status-2");
            Check(Find<DataGrid>("job-list").Items.Count==1,"One awaiting proof");
            Check(!All(view).OfType<Button>().Any(x=>AutomationProperties.GetAutomationId(x)=="verify-job"),"No closing action without pass");
            Shot("09-await");
            view.ClearImport();Entry("复测补录.csv");ConfirmBatch();
            Check(s.All.Total.FinalPass==405&&s.All.Total.FirstPass==363,"Retest updated only final");
            Click("nav-3");Shot("10-proof");
            Click("verify-job");Shot("11-close");
            Text("job-time","2026-12-01 00:00:00");Click("confirm");Check(view.DialogOpen&&s.Data.Repairs.Single(r=>r.Sn=="BT26-0417").Status=="FIXED","Premature closure blocked");
            Text("job-time","2026-12-14 19:00:00");Click("confirm");
            Check(!view.DialogOpen&&s.Data.Repairs.Single(r=>r.Sn=="BT26-0417").VerifyId!=0,"Closed via valid proof");
            Click("status-4");Shot("12-pending");
            Click("pending-open");Text("job-owner","测试员 A");Text("job-reason","模拟故障");Text("job-time","2026-12-14 19:01:00");Click("confirm");
            Check(s.Data.Repairs.Count==6,"New repair");
            Click("finish-job");Text("job-reason","接触不良");Text("job-action","清洁接口");Text("job-time","2026-12-14 19:02:00");Shot("13-fix");Click("confirm");
            Check(s.Data.Repairs.Last().Status=="FIXED","Recorded remedy");
            Click("redo-job");Text("job-reason","继续检查");Text("job-time","2026-12-14 19:03:00");Click("confirm");
            Check(s.Data.Repairs.Last().Status=="OPEN","Rework loop");
            Page(4,"14-yield");
            var table=Find<DataGrid>("yield-table");Check(table.Items.Count==14,"Day buckets");
            Find<DatePicker>("from-date").SelectedDate=new DateTime(2026,12,13);
            Find<DatePicker>("to-date").SelectedDate=new DateTime(2026,12,14);
            Click("filter-apply");Check(Find<DataGrid>("yield-table").Items.Count==2,"Date filter applied");
            Click("group-2");Shot("15-batches");
            Click("group-3");Check(Find<DataGrid>("yield-table").Items.Count==3,"Station dimensions");
            Click("group-4");Shot("16-defects");Click("group-5");Shot("17-list");
            Page(5,"18-storage");Click("view-batch");Shot("19-batch");Click("confirm");
            Page(6,"20-guide");
            Switch();Check(!s.Demo&&s.Data.Events.Count==0,"Fresh official workspace");Shot("21-empty");
            Regression(s);
            Entry("分站样表.xlsx");Check(view.review.Plan.Good==12,"First sheet recognized");
            Click("sheets");Find<ComboBox>("sheet-select").SelectedIndex=1;Click("confirm");
            Check(view.review.Plan.Good==24,"Second sheet loaded");
            ConfirmBatch();Check(s.Data.Events.Count==24,"Official commit");
            view.ClearImport();Entry("生产记录.csv");Check(view.review.Plan.Good==1274&&view.review.Plan.Skipped==24,"Official append");
            ConfirmBatch();Check(s.Data.Events.Count==1298,"Exactly 1298 events");
            Click("nav-0");Shot("22-production");
            W=1160;H=698;
            for(int i=0;i<7;i++)Page(i,"compact-"+i);
            W=1000;H=605;Page(0,"small");W=1536;H=904;Page(0,"large");
            W=1320;H=780;SimilarSerials(s);
            Switch();Check(s.Demo&&s.Data.Events.Count==1299&&s.Data.Repairs.Count==6,"Separate demo survives");
        }
        [STAThread] public static int Main()
        {
            try{
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                AppDomain.CurrentDomain.UnhandledException+=(s,a)=>{if(a.ExceptionObject is Exception ex)Console.Error.WriteLine("Unhandled: "+ex.GetType().Name+" "+ex.Message+" "+ex.StackTrace);};
                FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("zh-CN")));
                string id=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                run=Path.GetFullPath("qa/visual/"+id);Directory.CreateDirectory(run);
                Console.WriteLine(run);
                using(var s=new LocalSession(Path.GetFullPath("tmp/visual/"+id))){Run(s);}
                Check(app.Windows.Count==0,"No windows opened");
                Check(alerts.Count==0,"All visible actions fit the viewport: "+string.Join(" // ",alerts.Take(4)));
                var stats=new{version="1.0.0",passed=checks.Count,images=images,alerts=alerts,checks=checks};
                File.WriteAllText(Path.Combine(run,"result.json"),new JavaScriptSerializer().Serialize(stats));
                Console.WriteLine("OFFSCREEN PASS "+checks.Count+" checks "+images+" images alerts "+alerts.Count);
                foreach(string a in alerts.Take(12))Console.WriteLine(a);
                app.Shutdown();
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine("After "+checks.Count+" checks: "+e);return 1;}
        }
    }
}