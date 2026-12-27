using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BoardTrace
{
    // OOXML is read in memory. Nothing is unpacked on disk or evaluated by Office.
    internal sealed class BookReader
    {
        private readonly Dictionary<string,ZipArchiveEntry> parts=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly List<KeyValuePair<string,string>> sheets=new List<KeyValuePair<string,string>>();
        private readonly List<string> strings=new List<string>();
        private readonly List<int> styles=new List<int>(); // -1 timestamp; -2 custom; -3 date only; 0 plain; positive zero-padding.
        private bool epoch1904;
        private string sharedPath="xl/sharedStrings.xml",stylesPath="xl/styles.xml";
        private const int MetadataLimit=3*1024*1024;
        private const int PartLimit=64*1024*1024;
        private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        private static readonly Regex RemoveLiterals=new Regex("\"[^\"]*\"|\\\\.|\\[[^\\]]*\\]|_.|\\*.",RegexOptions.CultureInvariant);
        private static readonly Regex EscapeToken=new Regex("_x([0-9a-fA-F]{4})_",RegexOptions.CultureInvariant);
        private static readonly Regex NumericText=new Regex("^[+-]?[0-9]+(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?$",RegexOptions.CultureInvariant);
        private static int Number(string text,string label)
        {
            if(Int32.TryParse(text,NumberStyles.None,Inv,out int n)) return n;
            throw new InvalidDataException(label+" 不是有效的非负整数。");
        }
        private static XElement Child(XElement x,string name) => x?.Elements().FirstOrDefault(y=>y.Name.LocalName==name);
        private static XmlReader OpenXml(ZipArchiveEntry part,int limit)
        {
            if(part.Length>limit) throw new InvalidDataException("工作簿部件过大，请精简后导入。");
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=limit,MaxCharactersFromEntities=1024,CloseInput=true,
                IgnoreComments=true,IgnoreProcessingInstructions=true};
            return XmlReader.Create(part.Open(),settings);
        }
        private static XElement Element(XmlReader xml)
        {
            using(var nested=xml.ReadSubtree()) return XElement.Load(nested,LoadOptions.PreserveWhitespace);
        }
        private XElement Metadata(string path)
        {
            if(!parts.TryGetValue(path,out var entry)) throw new InvalidDataException("工作簿缺少必要部件。");
            using(var input=OpenXml(entry,MetadataLimit)) return XElement.Load(input);
        }
        private static string LocalPart(string target)
        {
            string rel=Uri.UnescapeDataString(target??"");
            if(rel.StartsWith("./",StringComparison.Ordinal)) rel=rel.Substring(2);
            if(rel.StartsWith("/",StringComparison.Ordinal)) rel=rel.Substring(1);
            else if(!rel.StartsWith("xl/",StringComparison.OrdinalIgnoreCase)) rel="xl/"+rel;
            if(!rel.StartsWith("xl/",StringComparison.OrdinalIgnoreCase) || rel.IndexOfAny(new[]{'\\',':','?','#','\0'})>=0 ||
                !rel.EndsWith(".xml",StringComparison.OrdinalIgnoreCase) || rel.Split('/').Any(n=>n==""||n=="."||n==".."))
                throw new InvalidDataException("工作簿包含不支持的部件路径。");
            return rel;
        }
        private BookReader(ZipArchive archive)
        {
            if(archive.Entries.Count>4096) throw new InvalidDataException("工作簿部件过多。");
            long expanded=0;
            foreach(var part in archive.Entries)
            {
                if(part.Length>PartLimit || (expanded+=part.Length)>128L*1024*1024)
                    throw new InvalidDataException("展开的工作簿过大，请分批导入。");
                string name=part.FullName;
                if(name.EndsWith("vbaProject.bin",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("不支持带有宏的工作簿，请导出纯数据文件。");
                if(parts.ContainsKey(name)||name.StartsWith("/",StringComparison.Ordinal)||name.Contains("\\")||name.Split('/').Any(s=>s==".."))
                    throw new InvalidDataException("工作簿内部出现重复或无效的路径。");
                parts.Add(name,part);
            }
            var manifest=Metadata("xl/workbook.xml");
            var rels=Metadata("xl/_rels/workbook.xml.rels");
            var map=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var rel in rels.Elements().Where(x=>x.Name.LocalName=="Relationship"))
            {
                string type=(string)rel.Attribute("Type")??"";
                bool ws=type.EndsWith("/worksheet",StringComparison.Ordinal),style=type.EndsWith("/styles",StringComparison.Ordinal),
                     shared=type.EndsWith("/sharedStrings",StringComparison.Ordinal);
                if(!ws&&!style&&!shared) continue;
                if(String.Equals((string)rel.Attribute("TargetMode"),"External",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("不读取指向外部的工作表或共享数据。");
                string target=LocalPart((string)rel.Attribute("Target"));
                if(!parts.ContainsKey(target)) throw new InvalidDataException("工作簿中引用的部件不存在。");
                if(style) stylesPath=target;
                else if(shared) sharedPath=target;
                else
                {
                    string id=(string)rel.Attribute("Id");
                    if(String.IsNullOrEmpty(id)||map.ContainsKey(id)) throw new InvalidDataException("工作表关系标识重复或为空。");
                    map.Add(id,target);
                }
            }
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string flag=(string)Child(manifest,"workbookPr")?.Attribute("date1904");
            epoch1904=flag=="1"||String.Equals(flag,"true",StringComparison.OrdinalIgnoreCase);
            var list=Child(manifest,"sheets");
            if(list!=null) foreach(var s in list.Elements().Where(x=>x.Name.LocalName=="sheet"))
            {
                string name=(string)s.Attribute("name"),id=s.Attributes().FirstOrDefault(a=>a.Name.LocalName=="id")?.Value;
                if(String.IsNullOrWhiteSpace(name)||name.Length>128||name.Any(Char.IsControl)||!names.Add(name))
                    throw new InvalidDataException("工作表名称为空、过长或重复。");
                if(id!=null&&map.TryGetValue(id,out var target))
                    sheets.Add(new KeyValuePair<string,string>(name,target));
            }
            if(sheets.Count==0) throw new InvalidDataException("工作簿没有可导入的工作表。");
        }
        private static T Load<T>(byte[] data,Func<BookReader,T> f)
        {
            try
            {
                using(var stream=new MemoryStream(data,false))
                using(var archive=new ZipArchive(stream,ZipArchiveMode.Read,false))
                    return f(new BookReader(archive));
            }
            catch(XmlException ex){throw new InvalidDataException("工作簿 XML 无效、过大或含有禁止的 DTD。",ex);}
            catch(NotSupportedException ex){throw new InvalidDataException("工作簿加密或采用了不支持的压缩方式。",ex);}
        }
        internal static List<string> List(byte[] data) => Load(data,b=>b.sheets.Select(s=>s.Key).ToList());
        internal static void Read(byte[] data,string sheet,RawTable table)
        {
            Load(data,b=>{
                var selected=String.IsNullOrEmpty(sheet)?b.sheets[0]:b.sheets.FirstOrDefault(p=>p.Key==sheet);
                if(selected.Key==null) throw new InvalidDataException("所选工作表不存在，请重新选择。");
                table.Sheet=selected.Key;
                b.ReadStyles();
                b.ReadStrings();
                b.ReadSheet(selected.Value,table);
                return 0;
            });
        }
        private static string ReadText(XElement item)
        {
            if(item==null) return "";
            var text=new StringBuilder();
            foreach(var run in item.Elements())
            {
                if(run.Name.LocalName=="t") text.Append(run.Value);
                else if(run.Name.LocalName=="r") text.Append(Child(run,"t")?.Value);
                if(text.Length>Intake.TextLimit) throw new InvalidDataException("工作簿单元格文本过长。");
            }
            string value=EscapeToken.Replace(text.ToString(),m=>((char)Int32.Parse(m.Groups[1].Value,NumberStyles.HexNumber,Inv)).ToString());
            for(int i=0;i<value.Length;i++)
                if(Char.IsSurrogate(value[i])&&!Char.IsSurrogatePair(value,i++)) throw new InvalidDataException("工作簿含无效字符。");
            return value;
        }
        private void ReadStrings()
        {
            if(!parts.TryGetValue(sharedPath,out var part)) return;
            using(var xml=OpenXml(part,PartLimit))
            {
                while(xml.Read()) if(xml.NodeType==XmlNodeType.Element&&xml.LocalName=="si")
                {
                    if(strings.Count>=Intake.CellLimit) throw new InvalidDataException("共享字符串太多。");
                    strings.Add(ReadText(Element(xml)));
                }
            }
        }
        private static int ParseFormat(string format)
        {
            if(format.Length>1024) throw new InvalidDataException("单元格格式过长。");
            string cleaned=RemoveLiterals.Replace(format,"").Split(';')[0].ToLowerInvariant();
            if(cleaned.IndexOf('h')>=0 || cleaned.Contains(":s")) return -1;
            if(cleaned.IndexOf('y')>=0 || cleaned.IndexOf('d')>=0) return -3;
            if(format.Length>0&&format.Length<=128&&format.All(c=>c=='0')) return format.Length;
            if(cleaned=="general"||cleaned=="@") return 0;
            return -2;
        }
        private void ReadStyles()
        {
            if(!parts.ContainsKey(stylesPath)) return;
            var root=Metadata(stylesPath);
            var custom=new Dictionary<int,int>();
            var formats=Child(root,"numFmts");
            if(formats!=null) foreach(var fmt in formats.Elements().Where(x=>x.Name.LocalName=="numFmt"))
            {
                int id=Number((string)fmt.Attribute("numFmtId"),"数字格式");
                if(custom.ContainsKey(id)) throw new InvalidDataException("单元格格式编号重复。");
                custom.Add(id,ParseFormat((string)fmt.Attribute("formatCode")??""));
            }
            var xfs=Child(root,"cellXfs");
            if(xfs==null) return;
            foreach(var xf in xfs.Elements().Where(x=>x.Name.LocalName=="xf"))
            {
                int id=Number((string)xf.Attribute("numFmtId")??"0","样式");
                if(custom.TryGetValue(id,out int fmt)) styles.Add(fmt);
                else if(id>=14&&id<=17||id>=27&&id<=31||id>=34&&id<=36||id>=50&&id<=58) styles.Add(-3);
                else if(id>=18&&id<=22||id==32||id==33||id>=45&&id<=47) styles.Add(-1);
                else styles.Add(id==0||id==1||id==49?0:-2);
            }
        }
        private string ExcelDate(decimal days)
        {
            if(days<0 || days>=2958466m || !epoch1904 && (days<1 || days>=60 && days<61))
                throw new InvalidDataException("Excel 日期序号无效。");
            DateTime origin=epoch1904?new DateTime(1904,1,1):
                days<60?new DateTime(1899,12,31):new DateTime(1899,12,30);
            long ticks=(long)Math.Round(days*86400000m,0,MidpointRounding.AwayFromZero)*TimeSpan.TicksPerMillisecond;
            if(ticks>DateTime.MaxValue.Ticks-origin.Ticks) throw new InvalidDataException("Excel 日期超出范围。");
            return origin.AddTicks(ticks).ToString("yyyy-MM-dd HH:mm:ss.fff",Inv);
        }
        private string Cell(XElement cell,SourceLine line,int column)
        {
            if(Child(cell,"f")!=null) throw new InvalidDataException("包含公式，请先粘贴为值。");
            if(cell.Elements().Count(x=>x.Name.LocalName=="v"||x.Name.LocalName=="is")>1) throw new InvalidDataException("含有多个互斥的单元格值。");
            string type=(string)cell.Attribute("t")??"n";
            if(type=="inlineStr") return ReadText(Child(cell,"is"));
            string v=Child(cell,"v")?.Value??"";
            if(v.Length>Intake.TextLimit) throw new InvalidDataException("单元格过长。");
            if(type=="e") throw new InvalidDataException("含 Excel 错误值。");
            if(v.Length==0) return "";
            switch(type)
            {
                case "s":
                    int index=Number(v,"共享字符串");
                    if(index>=strings.Count) throw new InvalidDataException("找不到共享字符串。");
                    return strings[index];
                case "str": return v;
                case "d":
                    return Intake.ReadDate(v).ToString("yyyy-MM-dd HH:mm:ss.fff",Inv);
                case "b":
                    if(v=="1"||v=="0") return v=="1"?"TRUE":"FALSE";
                    throw new InvalidDataException("布尔值无效。");
                case "n": break;
                default: throw new InvalidDataException("单元格类型不支持。");
            }
            int s=Number((string)cell.Attribute("s")??"0","样式");
            if(s>=styles.Count && s!=0) throw new InvalidDataException("找不到单元格样式。");
            int fmt=styles.Count==0?0:styles[s];
            if(v.Length>64||!NumericText.IsMatch(v)||!Decimal.TryParse(v,NumberStyles.Float,Inv,out var n))
                throw new InvalidDataException("数值超出有效范围，请将长编号保存为文本。");
            string problem="";
            if(fmt==-1||fmt==-3) problem="被识别为日期，请将编号保存为文本。";
            else if(fmt==-2) problem="含有特殊数字格式，请改为文本以确认原始值。";
            else if(Math.Abs(n)>=1000000000000000m||v.IndexOfAny(new[]{'E','e'})>=0)
                problem="为超过 15 位的数值或科学计数法，可能已丢失精度，请从原始数据重新导出为文本。";
            else if(Decimal.Truncate(n)!=n||n<0) problem="含小数或负数，请确认后改为文本。";
            if(problem!="")
            {
                if(line.IdentifierIssues==null) line.IdentifierIssues=new Dictionary<int,string>();
                line.IdentifierIssues[column]=problem;
            }
            if(fmt==-1 || fmt==-3) {
                string formatted=ExcelDate(n);
                return fmt==-3&&Decimal.Truncate(n)==n?formatted.Substring(0,10):formatted;
            }
            if(fmt>0&&n>=0&&Decimal.Truncate(n)==n) return n.ToString(new string('0',fmt),Inv);
            if(fmt==0&&Decimal.Truncate(n)==n&&v.EndsWith(".0",StringComparison.Ordinal))
                return n.ToString("0",Inv);
            return v;
        }
        private static int Coordinate(string cell,int row)
        {
            int j=0,col=0;
            while(j<cell.Length&&cell[j]>='A'&&cell[j]<='Z')
            {
                col=col*26+(cell[j++]-'A'+1);
                if(col>16384) throw new InvalidDataException("工作表列坐标无效。");
            }
            if(j==0||j==cell.Length||Number(cell.Substring(j),"单元格行号")!=row) 
                throw new InvalidDataException("工作表第 "+row+" 行存在不一致的单元格坐标。");
            return col-1;
        }
        private void ReadSheet(string path,RawTable table)
        {
            int last=0,depth=-1;
            long seen=0;
            using(var xml=OpenXml(parts[path],PartLimit))
            {
                while(xml.Read())
                {
                    if(xml.NodeType==XmlNodeType.EndElement&&xml.LocalName=="sheetData"){depth=-1;continue;}
                    if(xml.NodeType!=XmlNodeType.Element) continue;
                    if(xml.LocalName=="sheetData"&&xml.Depth==1){depth=xml.Depth;continue;}
                    if(depth<0||xml.Depth!=depth+1||xml.LocalName!="row") continue;
                    string attr=xml.GetAttribute("r");
                    int row=attr==null?last+1:Number(attr,"工作表行号");
                    if(row<=last||row>1048576) throw new InvalidDataException("工作表行号无效、重复或没有按顺序排列。");
                    last=row;
                    var values=new List<string>();
                    var line=new SourceLine(row,null);
                    int previous=-1;
                    using(var rowxml=xml.ReadSubtree())
                    {
                        while(rowxml.Read())
                        {
                            if(rowxml.NodeType!=XmlNodeType.Element||rowxml.LocalName!="c"||rowxml.Depth!=1) continue;
                            if(++seen>Intake.CellLimit) throw new InvalidDataException("工作表超过 200 万个单元格。");
                            string reference=rowxml.GetAttribute("r");
                            int col=reference==null?previous+1:Coordinate(reference,row);
                            if(col<=previous) throw new InvalidDataException("工作表第 "+row+" 行存在乱序或重复列。");
                            previous=col;
                            XElement el=Element(rowxml);
                            if(Child(el,"v")==null&&Child(el,"is")==null&&Child(el,"f")==null) continue;
                            if(col>=Intake.ColumnLimit) throw new InvalidDataException("工作表列超出 256 列。");
                            while(values.Count<=col) values.Add("");
                            try {values[col]=Cell(el,line,col);}
                            catch(InvalidDataException ex) {line.SetIssue("第 "+(col+1)+" 列"+ex.Message);}
                        }
                    }
                    line.Text=values.ToArray();
                    table.Add(line,true);
                }
            }
        }
    }
}
