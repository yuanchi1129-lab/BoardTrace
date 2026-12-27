using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BoardTrace
{
    public sealed class RawTable
    {
        public string SourceFile { get; internal set; }
        public string Sheet { get; internal set; }
        public string Sha256 { get; internal set; }
        public string EncodingName { get; internal set; }
        public int HeaderRow { get; internal set; }
        public int RowCount => Rows.Count;
        public List<string> Headers { get; } = new List<string>();
        public List<string[]> Examples { get; } = new List<string[]>();
        internal readonly List<SourceLine> Rows = new List<SourceLine>();
        private long cellCount;
        private int preface;
        private bool eventExport;
        internal void Add(SourceLine line, bool sparse)
        {
            if(Headers.Count==0) eventExport=EventCsvDecoder.IsExport(line.Text,sparse);
            else if(eventExport) EventCsvDecoder.Restore(line);
            if (line.Text.All(String.IsNullOrWhiteSpace) && String.IsNullOrEmpty(line.Issue)) return;
            if (line.Text.Length > Intake.ColumnLimit || (cellCount+=line.Text.Length)>Intake.CellLimit)
                throw new InvalidDataException("列数超过 256 或数据超过 200 万个单元格，请分表导入。");
            if (Headers.Count==0)
            {
                if (!String.IsNullOrEmpty(line.Issue)) throw new InvalidDataException("表头第 "+line.Row+" 行无效。"+line.Issue);
                if (line.Text.Count(x=>!String.IsNullOrWhiteSpace(x))==1 && ++preface<=5) return;
                if (line.Text.Count(x=>!String.IsNullOrWhiteSpace(x))<2)
                    throw new InvalidDataException("未找到有效表头。第一行应为列名，最多允许前置五行单列标题。");
                if (line.Text.Any(x=>x!=null && (x.Length>256 || x.IndexOf('\0')>=0))) 
                    throw new InvalidDataException("表头包含空字符或超过 256 字。");
                HeaderRow=line.Row;
                Headers.AddRange(line.Text.Select(x=>(x??"").Trim()));
                return;
            }
            if (Rows.Count>=Intake.RowLimit) throw new InvalidDataException("超过 10 万条数据，请分批导入。");
            if (sparse)
            {
                if (line.Text.Skip(Headers.Count).Any(x=>!String.IsNullOrWhiteSpace(x)))
                    line.SetIssue("数据超出表头列范围，请核对列对齐。");
            }
            else if (line.Text.Length!=Headers.Count) 
                line.SetIssue("实际 "+line.Text.Length+" 列，表头 "+Headers.Count+" 列，请检查分隔符。");
            Rows.Add(line);
            if (Examples.Count<3)
            {
                var sample = new string[Headers.Count];
                for (int i=0;i<sample.Length;i++) sample[i]=line.Value(i);
                Examples.Add(sample);
            }
        }
    }

    internal sealed class SourceLine
    {
        internal int Row;
        internal string[] Text;
        internal string Issue;
        internal Dictionary<int,string> IdentifierIssues;
        internal SourceLine(int row, string[] text) { Row=row; Text=text; }
        internal void SetIssue(string msg) { if (String.IsNullOrEmpty(Issue)) Issue=msg; }
        internal string Value(int column) => column<0 || column>=Text.Length ? "" : (Text[column]??"").Trim();
        internal void CheckIdentifier(int column, string label)
        {
            if (column>=0 && IdentifierIssues!=null && IdentifierIssues.TryGetValue(column, out var why))
                throw new InvalidDataException(label+why);
        }
    }

    public sealed class ParsedRow
    {
        public int Row;
        public EventRecord Record;
        public string Error="";
    }

    public static class Intake
    {
        internal const int RowLimit=100000, ColumnLimit=256, CellLimit=2000000, TextLimit=32768;
        internal const int MaxSize=32*1024*1024;
        private static readonly string[] Keys={"Sn","Product","Batch","Kind","At","Station","Result","Firmware","Defect","Operator","Note"};
        private static readonly string[] Labels={"序列号","产品","批次","类型","时间","工位","结果","固件版本","不良代码","操作员","备注"};
        private static readonly Dictionary<string,string> Aliases=BuildAliases();
        private static readonly string[] TimeFormats={
            "yyyy-M-d H:m:s.FFFFFFF","yyyy-M-d H:m:s","yyyy-M-d H:m","yyyy/M/d H:m:s.FFFFFFF","yyyy/M/d H:m:s","yyyy/M/d H:m",
            "yyyy-M-d'T'H:m:s.FFFFFFF","yyyy-M-d'T'H:m:s","yyyy-M-d'T'H:m","yyyyMMddHHmmss","yyyyMMddHHmmssfff",
            "yyyy年M月d日 H:m:s","yyyy年M月d日 H:m:s.FFFFFFF","yyyy年M月d日 H:m"
        };
        private static readonly Regex NumericAlias = new Regex(@"^[+-]?(?:[0-9]+[Ee][+-]|(?:[0-9]+\.[0-9]*|\.[0-9]+)[Ee][+-]?)[0-9]+$",RegexOptions.CultureInvariant);
        private static string Canonical(string s)
        {
            return String.Concat((s??"").Where(c=>!Char.IsWhiteSpace(c) && "_-/.()（）[]:：".IndexOf(c)<0)).ToUpperInvariant();
        }
        private static Dictionary<string,string> BuildAliases()
        {
            var names=new Dictionary<string,string>(StringComparer.Ordinal);
            void Add(string key,string words)
            {
                names[Canonical(key)]=key;
                foreach(string name in words.Split('|')) names[Canonical(name)]=key;
            }
            Add("Sn","s/n|serial|serial no|serial number|serial id|board sn|board id|pcb sn|pcba sn|unit sn|barcode|条码|条形码|板号|板卡号|板卡序列号|产品序列号|序列号|主板序列号|主板SN|板卡SN|单板SN|单板条码|二维码|产品SN|板SN|SN码|单板序列号|PCBA序列号|PCB序列号|设备序列号|设备SN|整机序列号|产品条码|单板号|主板条码|板卡条码|设备条码|SN号|主板编号|Unit ID");
            Add("Product","model|model name|product model|product name|part number|part no|PN|SKU|产品|产品名称|产品型号|产品编码|料号|型号|机型|板型|项目型号|物料编码");
            Add("Batch","batch no|lot|lot no|lot id|lot number|batch number|work order|work order no|工单|工单号|批号|批次|批次号|生产批次|生产批号|生产工单");
            Add("Kind","event|event kind|event type|type|operation|process|工序|工序类型|事件|事件类型|类型|记录类型|操作类型|流程类型");
            Add("At","time|date time|timestamp|event time|end time|test time|finish time|test date time|flash time|program time|programming time|烧录时间|烧写时间|测试时间|检测时间|时间|日期时间|结束时间|完成时间|操作时间|发生时间|记录时间|时间戳|事件时间|测试日期时间|烧录日期时间|测试日期|烧录日期|检测日期|Test Date|Flash Date|Process Time|操作日期时间|Event Timestamp|Flash Timestamp|Test Timestamp");
            Add("Station","station name|station id|test station|flash station|line|machine|fixture|工位|工位号|工站|工站名|工站号|站点|测试工位|烧录工位|设备|设备号|治具|测试站|站号|机台|工序名称");
            Add("Result","status|verdict|outcome|pass fail|test result|test status|flash result|flash status|program result|programming result|结果|状态|结论|判定|测试结果|测试判定|测试状态|检测结果|烧录结果|烧录状态|烧写结果|执行结果|判定结果");
            Add("Firmware","fw|fw ver|fw version|firmware version|sw version|version|software version|firmware ver|烧录版本|固件版本|固件|程序版本|版本|软件版本|固件版本号|版本号|固件号");
            Add("Defect","defect code|error|error code|failure|failure code|reason|fail code|fail reason|failure reason|NG code|不良|不良原因|不良代码|不良码|不良项|缺陷代码|故障码|错误码|错误代码|失败原因|故障原因|异常代码|NG原因|不合格项");
            Add("Operator","operator id|user|employee|tester name|人员|操作员|操作人|工号|员工|测试人员|测试员|烧录员|检验员|操作工");
            Add("Note","notes|remark|remarks|description|comments|comment|detail|message|备注|说明|描述|附注|补充说明");
            return names;
        }
        private static bool IsBook(string path)
        {
            if(String.IsNullOrWhiteSpace(path)) throw new InvalidDataException("缺少包含扩展名的文件名。");
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".csv": case ".tsv": case ".txt": return false;
                case ".xlsx": return true;
                default: throw new InvalidDataException("仅支持 CSV、TSV、分隔文本和 .xlsx。旧版工作簿请另存为 .xlsx 或 CSV。");
            }
        }
        private static byte[] SnapshotBytes(string path)
        {
            using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(fs.Length==0 || fs.Length>MaxSize) throw new InvalidDataException("文件为空或超过 32 MiB，请检查后分批导入。");
                byte[] bytes=new byte[(int)fs.Length];
                for(int i=0;i<bytes.Length;)
                {
                    int count=fs.Read(bytes,i,bytes.Length-i);
                    if(count<=0) throw new InvalidDataException("读取不完整，请关闭修改中的文件后重试。");
                    i+=count;
                }
                return bytes;
            }
        }
        public static List<string> Sheets(string path)
        {
            return IsBook(path)?BookReader.List(SnapshotBytes(path)):new List<string>{""};
        }
        public static RawTable Read(string path,string sheet)
        {
            IsBook(path);
            return ReadSnapshot(SnapshotBytes(path),path,sheet);
        }
        public static RawTable ReadBytes(byte[] content,string fileName,string sheet)
        {
            if(content==null || content.Length==0 || content.Length>MaxSize)
                throw new InvalidDataException("文件为空或超过 32 MiB。");
            return ReadSnapshot((byte[])content.Clone(),fileName,sheet);
        }
        private static RawTable ReadSnapshot(byte[] data,string path,string sheet)
        {
            bool book=IsBook(path);
            var table=new RawTable{SourceFile=Path.GetFileName(path),Sheet="",EncodingName=book?"XLSX":""};
            using(var h=SHA256.Create()) table.Sha256=BitConverter.ToString(h.ComputeHash(data)).Replace("-","").ToLowerInvariant();
            if(book) BookReader.Read(data,sheet,table);
            else TextRows.Read(data,Path.GetExtension(path),table);
            if(table.Headers.Count<2) throw new InvalidDataException("未识别到表头。请检查列分隔符、工作表或文本编码。");
            if(table.RowCount==0) throw new InvalidDataException("只找到了表头，没有数据行。");
            return table;
        }
        public static Dictionary<string,int> Suggest(RawTable table)
        {
            if(table==null) throw new ArgumentNullException(nameof(table));
            var m=Keys.ToDictionary(x=>x,x=>-1,StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>();
            for(int j=0;j<table.Headers.Count;j++)
            {
                if(Aliases.TryGetValue(Canonical(table.Headers[j]),out string k)) m[k]=seen.Add(k)?j:-1;
            }
            return m;
        }
        private static string Hint(string header)
        {
            string h=Canonical(header);
            if(h.StartsWith("TEST",StringComparison.Ordinal)||h.StartsWith("测试",StringComparison.Ordinal)||h.StartsWith("检测",StringComparison.Ordinal)) return "TEST";
            if(h.StartsWith("FLASH",StringComparison.Ordinal)||h.StartsWith("PROGRAM",StringComparison.Ordinal)||h.StartsWith("烧录",StringComparison.Ordinal)||h.StartsWith("烧写",StringComparison.Ordinal)) return "FLASH";
            return "";
        }
        private static string ReadKind(string text)
        {
            switch(text.Trim().ToUpperInvariant())
            {
                case "TEST": case "TESTING": case "FCT": case "ICT": case "EOL": case "AOI": case "RETEST":
                case "测试": case "检测": case "复测": case "重测": case "终测": case "功能测试": case "电测": return "TEST";
                case "FLASH": case "FLASHING": case "PROGRAM": case "PROGRAMMING": case "BURN":
                case "烧录": case "烧写": case "编程": case "固件烧录": case "刷写": case "重烧": return "FLASH";
                default: throw new InvalidDataException("类型应为烧录（FLASH）或测试（TEST）。");
            }
        }
        private static string ReadResult(string text)
        {
            switch(text.Trim().ToUpperInvariant())
            {
                case "PASS": case "PASSED": case "OK": case "GOOD": case "SUCCESS": case "合格": case "良品": case "成功": case "正常": case "通过": case "测试通过": case "烧录成功": case "通过测试": case "良": return "PASS";
                case "FAIL": case "FAILED": case "NG": case "NOK": case "ERROR": case "FAILURE": case "不合格": case "不良": case "失败": case "未通过": case "不通过": case "测试未通过": case "测试失败": case "烧录失败": return "FAIL";
                default: throw new InvalidDataException("结果应为 PASS / FAIL、OK / NG、通过 / 失败等明确结论。");
            }
        }
        internal static DateTime ReadDate(string text)
        {
            if (text.Length<=32 && !text.EndsWith(".",StringComparison.Ordinal) &&
                DateTime.TryParseExact(text,TimeFormats,CultureInfo.InvariantCulture,DateTimeStyles.None,out DateTime at)
                && at.Year>=1900 && at.Ticks%TimeSpan.TicksPerMillisecond==0)
                return DateTime.SpecifyKind(at,DateTimeKind.Unspecified);
            throw new InvalidDataException("时间无效。需含本地日期和时分，精确到毫秒，如 2026-12-27 08:30:05.123。");
        }
        public static List<ParsedRow> Parse(RawTable table,Dictionary<string,int> map,string mode)
        {
            if(table==null || map==null) throw new ArgumentNullException(table==null?nameof(table):nameof(map));
            string kind=(mode??"AUTO").Trim().ToUpperInvariant();
            if(kind!="FLASH" && kind!="TEST" && kind!="AUTO") throw new InvalidDataException("不支持的导入类型。");
            int[] col=Keys.Select(k=>map.TryGetValue(k,out int j)?j:-1).ToArray();
            var used=new HashSet<int>();
            for(int i=0;i<col.Length;i++)
            {
                if(col[i]<-1||col[i]>=table.Headers.Count) throw new InvalidDataException(Labels[i]+" 映射列越界，请重新指定。");
                if(col[i]>=0&&!used.Add(col[i])) throw new InvalidDataException("第 "+(col[i]+1)+" 列被分配给多个字段，请重新映射。");
            }
            if(col[0]<0 || col[4]<0 || col[6]<0)
                throw new InvalidDataException("请映射必填列。缺少 "+String.Join("、",new[]{0,4,6}.Where(i=>col[i]<0).Select(i=>Labels[i]))+"。");
            string timeHint=Hint(table.Headers[col[4]]),resultHint=Hint(table.Headers[col[6]]);
            if(timeHint!=""&&resultHint!=""&&timeHint!=resultHint) throw new InvalidDataException("时间列与结果列的工序不同，请重新映射。");
            string hint=timeHint!=""?timeHint:resultHint;
            if(kind=="AUTO" && col[3]<0)
            {
                if(hint=="") throw new InvalidDataException("无法推断记录类型，请映射类型列，或手动选择烧录 / 测试。");
                kind=hint;
            }
            if(kind!="AUTO" && hint!="" && kind!=hint) throw new InvalidDataException("所选类型与表头不符，请核对工序。");
            var output=new List<ParsedRow>(table.RowCount);
            foreach(var row in table.Rows)
            {
                var parsed=new ParsedRow{Row=row.Row};
                output.Add(parsed);
                if(!String.IsNullOrEmpty(row.Issue)){parsed.Error=row.Issue;continue;}
                try
                {
                    string Field(int i,int max=128)
                    {
                        string value=row.Value(col[i]);
                        if(value.Length>max) throw new InvalidDataException(Labels[i]+" 超过 "+max+" 字。");
                        if(value.IndexOf('\0')>=0 || value.Any(ch=>Char.IsControl(ch)&&!(i==10&&(ch=='\n'||ch=='\r'||ch=='\t'))))
                            throw new InvalidDataException(Labels[i]+" 含有无效控制字符。");
                        return value;
                    }
                    string sn=Field(0);
                    if(sn.Length==0) throw new InvalidDataException("序列号不能为空。");
                    if(NumericAlias.IsMatch(sn)) throw new InvalidDataException("序列号疑似科学计数法，请从原始记录恢复完整编号并保存为文本。");
                    foreach(int key in IdentifierIndexes) row.CheckIdentifier(col[key],Labels[key]);
                    string actual=col[3]>=0?ReadKind(Field(3)):kind;
                    if((kind!="AUTO"&&actual!=kind)||(hint!=""&&actual!=hint))
                        throw new InvalidDataException("行类型与所选工序或表头不符。");
                    string status=ReadResult(Field(6)),fw=Field(7);
                    if(actual=="FLASH"&&status=="PASS"&&fw.Length==0) throw new InvalidDataException("烧录成功时必须提供固件版本。");
                    var record=new EventRecord{
                        Sn=sn,Product=Field(1),Batch=Field(2),Kind=actual,At=ReadDate(Field(4)),Station=Field(5),
                        Result=status,Firmware=fw,Defect=Field(8,512),Operator=Field(9),Note=Field(10,2048),
                        SourceFile=table.SourceFile,Sheet=table.Sheet,SourceRow=row.Row
                    };
                    parsed.Record=record;
                }
                catch(InvalidDataException ex){parsed.Error=ex.Message;}
            }
            return output;
        }
        private static readonly int[] IdentifierIndexes={0,1,2,5,7,8,9};
    }
}
