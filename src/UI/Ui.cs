using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BoardTrace
{
    internal sealed class LineItem
    {
        public object Value {get;}
        public string[] Cells {get;}
        public LineItem(object value,params string[] cells){Value=value;Cells=cells;}
    }
    internal sealed class CompareCells:IComparer
    {
        readonly int index,dir;
        public CompareCells(int idx,bool descending){index=idx;dir=descending?-1:1;}
        public int Compare(object x,object y)
        {
            var a=((LineItem)x).Cells[index]??"";var b=((LineItem)y).Cells[index]??"";
            if(double.TryParse(a.TrimEnd('%'),NumberStyles.Number,CultureInfo.InvariantCulture,out var n)&&
               double.TryParse(b.TrimEnd('%'),NumberStyles.Number,CultureInfo.InvariantCulture,out var m))return dir*n.CompareTo(m);
            return dir*StringComparer.CurrentCulture.Compare(a,b);
        }
    }
    internal static class Ui
    {
        public const string Ink="#172F42",Muted="#667D8E",Dim="#526779",Teal="#007F73",Mint="#E0F5F0",Danger="#C14C39",PaleRed="#FEF0EC",Blue="#396FCE",PaleBlue="#EAF1FD",Amber="#AB6916",PaleAmber="#FFF3DF",Paper="#F3F6F9",Line="#E1E8EE",Navy="#102638",White="#FFFFFF";
        static readonly Dictionary<string,SolidColorBrush> brushes=new Dictionary<string,SolidColorBrush>();
        public static SolidColorBrush B(string color)
        {
            if(!brushes.TryGetValue(color,out var result))
            {
                result=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));result.Freeze();brushes.Add(color,result);
            }
            return result;
        }
        public static string Show(string s,string empty="—")=>string.IsNullOrWhiteSpace(s)?empty:s;
        public static string Fmt(int n)=>n.ToString("N0",CultureInfo.InvariantCulture);
        public static string Pct(int good,int count)=>count==0?"—":(100d*good/count).ToString("0.0",CultureInfo.InvariantCulture)+"%";
        public static string Clock(DateTime d)=>d==default?"—":d.ToString("MM-dd HH:mm",CultureInfo.InvariantCulture);
        public static string DateLabel(DateTime d)=>d==default?"—":d.ToString(d.Millisecond>0?"yyyy-MM-dd HH:mm:ss.fff":"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
        public static string Kind(EventRecord e)=>CsvOut.Type(e.Kind);
        public static string Ticket(long id)=>"RW-"+id.ToString("0000",CultureInfo.InvariantCulture);
        public static string ResultLabel(UnitTrace u)=>!u.Tested?"未测试":u.FinalPass?"通过":"未通过";
        public static string Outcome(string r)=>r=="PASS"?"通过":"未通过";
        public static T Put<T>(this Panel panel,T e,int row=0,int col=0,int rows=1,int cols=1) where T:UIElement
        {
            Grid.SetRow(e,row); Grid.SetColumn(e,col);
            if(rows>1)Grid.SetRowSpan(e,rows);
            if(cols>1)Grid.SetColumnSpan(e,cols);
            panel.Children.Add(e);return e;
        }
        public static T Gap<T>(this T e,double l=0,double t=0,double r=0,double b=0) where T:FrameworkElement
        {e.Margin=new Thickness(l,t,r,b);return e;}
        public static T WidthAs<T>(this T e,double w) where T:FrameworkElement {e.Width=w;return e;}
        public static T HeightAs<T>(this T e,double h) where T:FrameworkElement {e.Height=h;return e;}
        public static T AlignRight<T>(this T e) where T:FrameworkElement {e.HorizontalAlignment=HorizontalAlignment.Right;return e;}
        public static T Tip<T>(this T e,string text)where T:FrameworkElement
        {
            e.ToolTip=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxWidth=540};ToolTipService.SetShowDuration(e,20000);return e;
        }
        public static T Id<T>(this T e,string text)where T:FrameworkElement
        {AutomationProperties.SetAutomationId(e,text);return e;}
        static GridLength Unit(string x)=>x=="a"?GridLength.Auto:x.EndsWith("*",StringComparison.Ordinal)?
            new GridLength(x.Length==1?1:double.Parse(x.Substring(0,x.Length-1),CultureInfo.InvariantCulture),GridUnitType.Star):
            new GridLength(double.Parse(x,CultureInfo.InvariantCulture));
        public static Grid Box(string rows="*",string cols="*")
        {
            var g=new Grid();
            foreach(var val in rows.Split(' '))g.RowDefinitions.Add(new RowDefinition{Height=Unit(val)});
            foreach(var val in cols.Split(' '))g.ColumnDefinitions.Add(new ColumnDefinition{Width=Unit(val)});
            return g;
        }
        public static TextBlock T(string text,double size=13,string color=Ink,bool bold=false,bool wrap=false)
        {
            var t=new TextBlock{Text=text??"",FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                VerticalAlignment=VerticalAlignment.Center, TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,
                TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis};
            return t;
        }
        public static TextBlock Number(string s,double size=29,string color=Ink)
        {
            var t=T(s,size,color,true);t.FontFamily=new FontFamily("Segoe UI Semibold, Microsoft YaHei UI");return t;
        }
        public static StackPanel H(params UIElement[] items)
        {
            var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            foreach(var item in items)if(item!=null)p.Children.Add(item);return p;
        }
        public static StackPanel V(params UIElement[] items)
        {
            var p=new StackPanel{Orientation=Orientation.Vertical};
            foreach(var item in items)if(item!=null)p.Children.Add(item);return p;
        }
        public static ScrollViewer Scroll(UIElement content, bool horizontal=false)
            =>new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=horizontal?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalFirst};
        public static Border PanelCard(UIElement e,double pad=18,string bg=White,string border=Line,double radius=12)
            =>new Border{Background=B(bg),BorderBrush=B(border),BorderThickness=new Thickness(border=="Transparent"?0:1),
                CornerRadius=new CornerRadius(radius),Padding=new Thickness(pad),Child=e};
        public static Border Pill(string s,string color=Teal,string bg=Mint)
        {
            var p=PanelCard(T(s,12,color,true),0,bg,"Transparent",5);
            p.Padding=new Thickness(8,4,8,4);p.VerticalAlignment=VerticalAlignment.Center;p.HorizontalAlignment=HorizontalAlignment.Left;return p;
        }
        public static Button Act(string text,Action run,string style="normal",string glyph=null)
        {
            var b=new Button{Content=text,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(b,text);
            if(style=="primary"||style=="dark"||style=="red")
            {
                b.Background=B(style=="primary"?Teal:style=="dark"?Navy:Danger);b.Foreground=B(White);b.BorderBrush=b.Background;
            }
            if(style=="link"||style=="soft")
            {
                b.Background=B(style=="link"?"Transparent":Mint);b.BorderBrush=b.Background;b.Foreground=B(Teal);
                if(style=="link")b.Padding=new Thickness(4,4,4,4);
            }
            if(glyph!=null)b.Content=H(Symbol(glyph,B(style=="primary"||style=="dark"?White:style=="link"||style=="soft"?Teal:Ink),15).Gap(0,0,8),new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center});
            if(run!=null)b.Click+=(s,e)=>run();
            return b;
        }
        public static TextBox Input(string s="",int max=128,string label="")
        {
            var t=new TextBox{Text=s??"",MaxLength=max,VerticalContentAlignment=VerticalAlignment.Center};
            if(!string.IsNullOrEmpty(label)){AutomationProperties.SetName(t,label);t.Tip(label);}return t;
        }
        public static ComboBox Pick(IEnumerable<string> options,int index=0)
        {
            var arr=options.ToArray();
            var cb=new ComboBox{ItemsSource=arr,SelectedIndex=arr.Length>index?index:-1,MaxDropDownHeight=340,VerticalAlignment=VerticalAlignment.Center};
            cb.PreviewMouseWheel+=(s,e)=>{if(!cb.IsDropDownOpen)e.Handled=true;};
            return cb;
        }
        public static StackPanel Field(string name,FrameworkElement e)
        {
            AutomationProperties.SetName(e,name);return V(T(name,12,Dim,true).Gap(0,0,0,6),e);
        }
        public static Grid Bar(string title,UIElement actions=null,string sub="")
        {
            var row=Box("a","* a");
            var txt=V(T(title,16.5,Ink,true),sub==""?null:T(sub,12.2,Muted,false,true).Gap(0,5));
            txt.VerticalAlignment=VerticalAlignment.Center;row.Put(txt);
            if(actions!=null)row.Put(actions.GapIfPossible(),0,1);
            return row;
        }
        static UIElement GapIfPossible(this UIElement e){if(e is FrameworkElement f)f.Margin=new Thickness(10,0,0,0);return e;}
        public static Grid Blank(string title,string sub,Button go=null)
        {
            var root=Box();var body=V(Symbol("box",B("#89A4B4"),31).Gap(0,0,0,12),T(title,16,Dim,true),T(sub,12,Muted,false,true).Gap(0,8),go?.Gap(0,14));
            foreach(FrameworkElement item in body.Children){item.HorizontalAlignment=HorizontalAlignment.Center;if(item is TextBlock txt)txt.TextAlignment=TextAlignment.Center;}
            body.VerticalAlignment=VerticalAlignment.Center;body.HorizontalAlignment=HorizontalAlignment.Center;body.MaxWidth=460;
            root.Put(body.Gap(12,15,12,15));return root;
        }
        public static FrameworkElement Symbol(string code,SolidColorBrush color,double size=19)
        {
            string path;
            switch(code)
            {
                case "home":path="M3,3 L10,3 10,10 3,10Z M14,3 L21,3 21,10 14,10Z M3,14 L10,14 10,21 3,21Z M14,14 L21,14 21,21 14,21Z";break;
                case "upload":path="M12,16 L12,3 M6,9 L12,3 18,9 M3,15 L3,20 21,20 21,15";break;
                case "download":path="M12,3 L12,16 M6,10 L12,16 18,10 M3,16 L3,21 21,21 21,16";break;
                case "trace":path="M7,3 L3,3 3,8 M17,3 L21,3 21,8 M3,16 L3,21 7,21 M17,21 L21,21 21,16 M7,8 L7,16 M10,8 L10,16 M14,8 L14,16 M17,8 L17,16";break;
                case "repair":path="M14,3 C11,4 10,7 11,10 L3,18 6,21 14,13 C19,15 23,10 21,6 L17,10 14,7 18,3Z";break;
                case "yield":path="M3,4 L3,21 22,21 M7,16 L7,11 M13,16 L13,4 M19,16 L19,8";break;
                case "data":path="M3,6 C3,1 21,1 21,6 C21,11 3,11 3,6 M3,6 L3,18 C3,23 21,23 21,18 L21,6 M3,12 C3,17 21,17 21,12";break;
                case "switch":path="M3,8 L20,8 15,3 M21,16 L4,16 9,21";break;
                case "box":path="M3,7 L12,2 21,7 12,12Z M3,7 L3,17 12,22 21,17 21,7 M12,12 L12,22 M8,5 L16,9";break;
                case "check":path="M3,12 L9,18 21,5";break;
                case "trend":path="M2,18 L9,11 13,15 22,5 M15,5 L22,5 22,12";break;
                case "plus":path="M12,4 L12,20 M4,12 L20,12";break;
                case "search":path="M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21";break;
                case "book":path="M12,6 Q7,2 2,4 L2,18 Q7,16 12,20 Q17,16 22,18 L22,4 Q17,2 12,6 V20";break;
                case "brand":path="M5,4 L5,20 15,20 20,15 M5,11 L13,11 20,4 M4,4 A1,1 0 1 1 6,4 A1,1 0 1 1 4,4 M19,4 A1,1 0 1 1 21,4 A1,1 0 1 1 19,4 M19,15 A1,1 0 1 1 21,15 A1,1 0 1 1 19,15";break;
                default:path="M5,12 L19,12 M12,5 L19,12 12,19";break;
            }
            var g=new Grid{Width=24,Height=24};
            g.Put(new Path{Data=Geometry.Parse(path),Stroke=color,StrokeThickness=code=="brand"?2.8:1.9,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round});
            return new Viewbox{Child=g,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center};
        }
        public static DataGrid Table(params (string title,double width)[] columns)
        {
            var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HeadersVisibility=DataGridHeadersVisibility.Column};
            VirtualizingPanel.SetVirtualizationMode(grid,VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(grid,true);
            int i=0;
            foreach(var col in columns)
            {
                var style=new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.NoWrap));
                var binding=new Binding("Cells["+i.ToString(CultureInfo.InvariantCulture)+"]"){Mode=BindingMode.OneWay};
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,binding));
                if(col.title=="结果"||col.title=="状态"||col.title=="预检"||col.title=="末测"||col.title=="首次"||col.title=="结论")
                {
                    foreach(var s in new[]{"通过","已关闭","可导入","未通过","异常","冲突","待复测","待返修","待关单","复测失败","未测试","待核对","重复"})
                    {
                        var trigger=new DataTrigger{Binding=binding,Value=s};
                        string color=s=="通过"||s=="已关闭"||s=="待关单"||s=="可导入"?Teal:s=="未通过"||s=="复测失败"||s=="异常"||s=="冲突"?Danger:s=="待复测"?Blue:s=="重复"||s=="未测试"?Muted:Amber;
                        trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty,B(color)));trigger.Setters.Add(new Setter(TextBlock.FontWeightProperty,FontWeights.SemiBold));
                        style.Triggers.Add(trigger);
                    }
                }
                var c=new DataGridTextColumn{Header=col.title,Binding=binding,ElementStyle=style,MinWidth=col.width<0?88:Math.Min(50,col.width),
                     Width=col.width>0?new DataGridLength(col.width):new DataGridLength(-col.width,DataGridLengthUnitType.Star),CanUserSort=true,SortMemberPath="Cells["+i+"]"};
                grid.Columns.Add(c);i++;
            }
            grid.Sorting+=(s,e)=>{
                var view=CollectionViewSource.GetDefaultView(grid.ItemsSource) as ListCollectionView;
                if(view==null)return;
                e.Handled=true;bool down=e.Column.SortDirection==System.ComponentModel.ListSortDirection.Ascending;
                foreach(var c in grid.Columns)c.SortDirection=null;
                e.Column.SortDirection=down?System.ComponentModel.ListSortDirection.Descending:System.ComponentModel.ListSortDirection.Ascending;
                view.CustomSort=new CompareCells(grid.Columns.IndexOf(e.Column),down);
            };
            return grid;
        }
        public static T Picked<T>(this DataGrid grid)where T:class=>(grid.SelectedItem as LineItem)?.Value as T;
        public static void Fill(this DataGrid grid,IEnumerable<LineItem> rows,bool first=false)
        {
            grid.ItemsSource=rows as List<LineItem>??rows.ToList();
            foreach(var c in grid.Columns)c.SortDirection=null;
            if(first&&grid.Items.Count!=0)grid.SelectedIndex=0;
        }
    }
}