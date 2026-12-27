using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using static BoardTrace.Ui;
[assembly: AssemblyTitle("BoardTrace")]
[assembly: AssemblyCompany("BoardTrace")]
[assembly: AssemblyProduct("BoardTrace · 生产追溯工作台")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace BoardTrace
{
    internal static class Program
    {
        [STAThread] public static int Main()
        {
            var app=new Application();
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("zh-CN")));
            try
            {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
                using(var session=new LocalSession(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BoardTrace-data")))
                {
                    var sheet=new Workspace(session);
                    var bounds=SystemParameters.WorkArea;
                    var shell=new Window {Title="BoardTrace   ·   电路板生产追溯",Background=B(Paper),
                        Width=Math.Min(bounds.Width,1380),Height=Math.Min(bounds.Height,870),MinWidth=Math.Min(bounds.Width,930),MinHeight=Math.Min(bounds.Height,610),
                        WindowStartupLocation=WindowStartupLocation.CenterScreen,UseLayoutRounding=true,Content=sheet};
                    if(bounds.Width<=1366||bounds.Height<=810)shell.WindowState=WindowState.Maximized;
                    shell.Closing+=(s,e)=>{if(sheet.Working)e.Cancel=true;};
                    shell.PreviewKeyDown+=(s,e)=>sheet.Shortcut(e);
                    shell.AllowDrop=true;
                    shell.PreviewDragOver+=(s,e)=>{e.Effects=!sheet.Working&&!sheet.DialogOpen&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
                    shell.PreviewDrop+=(s,e)=>{if(!sheet.Working&&!sheet.DialogOpen&&e.Data.GetData(DataFormats.FileDrop) is string[] files)sheet.AcceptFiles(files);e.Handled=true;};
                    app.DispatcherUnhandledException+=(s,e)=>{
                        if(e.Exception is IOException||e.Exception is UnauthorizedAccessException||e.Exception is InvalidDataException||e.Exception is ArgumentException)
                        {sheet.Failure(e.Exception);e.Handled=true;}
                    };
                    return app.Run(shell);
                }
            }
            catch(Exception ex)
            {
                MessageBox.Show("无法正常运行。请完整解压至本地可写目录，保留原数据库后再检查。\n\n"+ex.GetBaseException().Message,"BoardTrace",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }
    }
    internal sealed partial class Workspace:Grid
    {
        internal readonly LocalSession S;
        readonly Grid stage=Box("*","190 *"), area=Box("83 a *");
        readonly ContentControl dashboard=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        readonly ContentControl alert=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,Visibility=Visibility.Collapsed};
        readonly ContentControl modal=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,Visibility=Visibility.Collapsed};
        readonly string[] pageNames={"生产概览","导入记录","单板追溯","返修管理","良率分析","数据管理","使用指南"};
        readonly string[] pageIcons={"home","upload","trace","repair","yield","data","book"};
        readonly string[] pageSubs={"烧录、测试与返修的全库汇总","导入离线文件，校验后写入当前资料库","按序列号查看烧录版本、测试记录和返修经过","跟进失败记录，凭原工位的复测结果关单","按首测日期分组，追踪后续复测结果","核对来源批次、导出明细与备份资料库","离线工作流、统计口径和常见问题"};
        int page;
        bool waiting;
        Button dialogSubmit;
        Action cancelModal;
        IInputElement previousFocus;
        public bool Working=>waiting;
        public bool DialogOpen=>modal.Visibility==Visibility.Visible;
        public Workspace(LocalSession session)
        {
            S=session;
            Resources=(ResourceDictionary)XamlReader.Parse(Assets.Text("theme"));
            TextElement.SetFontFamily(this,new FontFamily("Microsoft YaHei UI, Segoe UI"));
            TextElement.SetFontSize(this,13);
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            UseLayoutRounding=true;SnapsToDevicePixels=true;
            Background=B(Paper);this.Put(stage);this.Put(modal);
            area.Put(alert.Gap(24,0,24,10),1);area.Put(dashboard.Gap(24,0,24,21),2);
            SizeChanged+=(s,e)=>ScaleFor(e.NewSize.Width,e.NewSize.Height);
            Go(0);
        }
        internal void ScaleFor(double w,double h)
        {
            double k=Math.Min(1,Math.Min(w/1160,h/698));
            if(k<=0)return;
            if(Math.Abs(stage.LayoutTransform.Value.M11-k)>.001)stage.LayoutTransform=new ScaleTransform(k,k);
            if(Math.Abs(modal.LayoutTransform.Value.M11-k)>.001)modal.LayoutTransform=stage.LayoutTransform;
        }
        public void Shortcut(KeyEventArgs e)
        {
            if(waiting)return;
            if(DialogOpen){if(e.Key==Key.Escape){Dismiss();e.Handled=true;}return;}
            if(e.Key==Key.F1){Go(6);e.Handled=true;}
            if(e.Key==Key.F5){Guard(()=>{S.Reload();scoped=null;Go(page);});e.Handled=true;}
            if(Keyboard.Modifiers==ModifierKeys.Control)
            {
                if(e.Key==Key.O){ChooseFiles();e.Handled=true;}
                if(e.Key==Key.F){TraceTo("",true);e.Handled=true;}
            }
        }
        public void Failure(Exception ex)=>Notify(ex.GetBaseException().Message,true);
        internal void Guard(Action work){try{work();}catch(Exception ex){Failure(ex);}}
        internal void Notify(string text,bool danger=false)
        {
            alert.Visibility=Visibility.Visible;
            var row=Box("a","* a");
            row.Put(T(text,12.5,danger?Danger:Teal,true,true).Gap(8,4,8,4));
            row.Put(Act("关闭",()=>alert.Visibility=Visibility.Collapsed,"link"),0,1);
            alert.Content=PanelCard(row,3,danger?PaleRed:Mint,"Transparent",7);
        }
        internal void Go(int target)
        {
            if(waiting)return;
            if(DialogOpen)Dismiss();
            alert.Visibility=Visibility.Collapsed;alert.Content=null;page=target;
            stage.Children.Clear();stage.Put(Nav());stage.Put(area,0,1);
            while(area.Children.Count>2)area.Children.RemoveAt(2);
            area.Put(Header().Gap(24,0,24,0));
            dashboard.Content=target==0?HomePage():target==1?ImportPage():target==2?TracePage():target==3?RepairPage():target==4?YieldPage():target==5?StoragePage():GuidePage();
        }
        Grid Header()
        {
            var h=Box("*","* a");
            var text=V(T(pageNames[page],23,Ink,true),T(pageSubs[page],12,Muted).Gap(0,4));
            text.VerticalAlignment=VerticalAlignment.Center;h.Put(text);
            var status=Pill(S.Demo?"演示库  ·  合成数据":"正式库  ·  本地数据",S.Demo?Amber:Teal,S.Demo?PaleAmber:Mint);
            var actions=H(status.Gap(0,0,14),Act("查询 SN",()=>TraceTo("",true),"normal","search").Tip("Ctrl + F").Id("sn-search").Gap(0,0,10),Act("导入文件",ChooseFiles,"primary","upload").Tip("Ctrl + O · CSV / TSV / XLSX").Id("file-open"));
            h.Put(actions,0,1);return h;
        }
        Border Nav()
        {
            var bar=Box("94 a * a");
            var logo=PanelCard(Symbol("brand",B(White),24),7,Teal,"Transparent",10);
            var wordmark=V(Number("BoardTrace",20,White),T("电路板追溯",11,"#9BB2C3").Gap(0,2));
            wordmark.VerticalAlignment=VerticalAlignment.Center;
            bar.Put(H(logo.Gap(0,0,10),wordmark).Gap(19,0));
            var nav=V();
            for(int i=0;i<pageNames.Length;i++)
            {
                if(i==0||i==5)nav.Put(T(i==0?"工作台":"系统",11.3,"#8BA9BE",true).Gap(14,i==0?5:22,0,9));
                int idx=i;
                bool active=i==page;
                string tone=active?"#6AE2C9":"#CBDCE7";
                var link=Act(pageNames[i],()=>Guard(()=>Go(idx))).Id("nav-"+i);
                link.Background=B(active?"#18424B":"Transparent");link.BorderBrush=B("Transparent");
                link.Height=43;link.HorizontalContentAlignment=HorizontalAlignment.Stretch;link.Padding=new Thickness(13,1,8,1);
                var content=Box("*","30 * a");
                content.Put(Symbol(pageIcons[i],B(tone),18).Gap(0,0,12));
                content.Put(T(pageNames[i],14,tone,active),0,1);
                if(i==3)
                {
                    var n=S.Data.Repairs.Count(r=>r.Status!="CLOSED");
                    if(n>0)content.Put(Pill(n.ToString(),active?Mint:"#A7C1D4",active?"#206055":"#243E50"),0,2);
                }
                link.Content=content;nav.Put(link.Gap(0,0,0,4));
            }
            bar.Put(nav.Gap(13,0,13),1);
            var toggle=Act(S.Demo?"切换到正式库":"切换到演示库",AskSwitch).Id("switch");
            toggle.Foreground=B("#E7F8F4");toggle.Background=B("#1B3B4D");toggle.BorderBrush=B("#305366");
            toggle.Content=H(Symbol("switch",B("#82DACE"),15).Gap(0,0,9),T(S.Demo?"切换到正式库":"切换到演示库",12.7,"#E7F8F4"));
            var foot=V(toggle, H(T("●",10,"#4ED1B6").Gap(0,0,7),T("离线运行",11,"#A4BDCB"),T("v1.0.0",11,"#A4BDCB").Gap(30,0)).Gap(5,16,0,0));
            bar.Put(foot.Gap(17,0,17,20),3);
            return PanelCard(bar,0,Navy,"Transparent",0);
        }
        void AskSwitch()
        {
            bool toDemo=!S.Demo;
            Ask(toDemo?"切换到演示库":"切换到正式库",
                V(T(toDemo?"演示库仅用于合成数据练习。正式记录将留在独立的生产数据库中。":"正式库只保存你自己导入的记录。演示数据和演示返修单会留在演示库。",14,Ink,false,true),T("切换后清除未提交的预览和筛选条件。",12.5,Muted,false,true).Gap(0,12)),
                "确认切换",()=>{S.Switch(toDemo);ClearWorkspace();Go(0);},480);
        }
        void ClearWorkspace(){ClearImport();ResetTrace();ResetRepair();ResetMetrics();}
        internal void Dismiss()
        {
            if(waiting)return;
            modal.Content=null;modal.Visibility=Visibility.Collapsed;stage.IsEnabled=true;
            var previous=previousFocus;previousFocus=null;dialogSubmit=null;
            if(previous is UIElement el&&el.IsVisible)el.Focus();
            var action=cancelModal;cancelModal=null;action?.Invoke();
        }
        void Overlay(UIElement content)
        {
            if(!DialogOpen)previousFocus=Keyboard.FocusedElement;
            stage.IsEnabled=false;
            var frame=new Border{Background=B("#73102537"),Child=content};
            KeyboardNavigation.SetTabNavigation(frame,KeyboardNavigationMode.Cycle);
            modal.Content=frame;modal.Visibility=Visibility.Visible;
        }
        internal void Ask(string title,UIElement body,string accept,Action action,double width=540,Action onCancel=null)
        {
            cancelModal=onCancel;
            var error=T("",13,Danger,true,true).Gap(0,8);
            var wrap=Box("a * a a");
            wrap.Put(T(title,19,Ink,true).Gap(0,0,0,17));wrap.Put(Scroll(body),1);wrap.Put(error,2);
            var cancel=Act("取消",Dismiss).Id("cancel");
            dialogSubmit=Act(accept,()=>{
                try
                {
                    action();
                    if(!waiting && DialogOpen){cancelModal=null;Dismiss();}
                }
                catch(Exception ex){error.Text=ex.GetBaseException().Message;}
            },"primary").Id("confirm");
            wrap.Put(H(cancel.Gap(0,0,9),dialogSubmit).AlignRight().Gap(0,10),3);
            var sheet=PanelCard(wrap,24).WidthAs(width);
            sheet.VerticalAlignment=VerticalAlignment.Center;sheet.HorizontalAlignment=HorizontalAlignment.Center;sheet.MaxHeight=650;
            Overlay(sheet);cancel.Focus();
        }
        internal async void BackgroundWork<TVal>(string caption,Func<TVal> run,Action<TVal> done)
        {
            if(waiting)return;
            if(DialogOpen){cancelModal=null;Dismiss();}
            waiting=true;
            var p=PanelCard(V(T(caption,16,Ink,true),new ProgressBar{IsIndeterminate=true,Height=4,Foreground=B(Teal)}.Gap(0,18)),24).WidthAs(350);
            p.VerticalAlignment=VerticalAlignment.Center;p.HorizontalAlignment=HorizontalAlignment.Center;Overlay(p);
            try
            {
                TVal result=await Task.Run(run);
                waiting=false;Dismiss();done(result);
            }
            catch(Exception ex){waiting=false;Dismiss();Failure(ex);}
        }
        internal void SaveCsv(string name,IEnumerable<string[]> rows)
        {
            Guard(()=>{
                string path=PickSave(name,"CSV 文件|*.csv","csv");
                if(path==null)return;
                BackgroundWork("正在保存明细…",()=>{CsvOut.Save(path,rows);return path;},x=>Notify("导出成功  ·  "+x));
            });
        }
        string PickSave(string name,string filter,string suffix)
        {
            var dlg=new SaveFileDialog {Filter=filter,DefaultExt="."+suffix,AddExtension=true,OverwritePrompt=false,
                FileName="BoardTrace-"+name+(S.Demo?"-演示":"")+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+suffix};
            if(dlg.ShowDialog(Window.GetWindow(this))!=true)return null;
            if(File.Exists(dlg.FileName))throw new IOException("同名文件已存在。请另选一个文件名，原文件将保留。");
            if(!dlg.FileName.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase))throw new IOException("文件扩展名应为 ."+suffix);
            EnsureLocal(dlg.FileName);return dlg.FileName;
        }
        static void EnsureLocal(string path)
        {
            var full=Path.GetFullPath(path);
            string drive=Path.GetPathRoot(full);
            if(drive.Length!=3||full.IndexOf(':',2)>=0||new DriveInfo(drive).DriveType==DriveType.Network)
                throw new IOException("请使用本地磁盘上的文件。");
        }
    }
}