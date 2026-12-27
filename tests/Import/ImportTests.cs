using System;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
using System.IO.Compression;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Security;

namespace BoardTrace
{
    public static class ImportTests
    {
        private static readonly List<string> log=new List<string>();
        private static int pass;
        private static readonly Encoding Plain=new UTF8Encoding(false);
        private const string When="2026-12-27 08:25:36.789";
        private static readonly DateTime Expected=new DateTime(2026,12,27,8,25,36,789);
        private static readonly string Head="序列号,产品,批次,类型,时间,工位,结果,固件版本,不良代码,操作员,备注";
        private static readonly string Basic="SN,At,Kind,Result,Firmware,Note\n";
        private static readonly string Root=Path.Combine("qa","import");
        private static void Check(bool ok,string name)
        {
            if(!ok) throw new InvalidOperationException("FAIL "+name);
            log.Add("PASS "+name);
            pass++;
        }
        private static void Invalid(Action action,string name)
        {
            try{action();}
            catch(InvalidDataException ex){Check(!String.IsNullOrWhiteSpace(ex.Message),name);return;}
            throw new InvalidOperationException("Accepted invalid sample: "+name);
        }
        private static RawTable Csv(string data,string filename="a.csv") => Intake.ReadBytes(Plain.GetBytes(data),filename,"");
        private static List<ParsedRow> Rows(RawTable table,string mode="AUTO") => Intake.Parse(table,Intake.Suggest(table),mode);
        private static ParsedRow One(string fields) => Rows(Csv(Basic+fields))[0];
        private static bool Refused(ParsedRow row) => row.Record==null&&!String.IsNullOrEmpty(row.Error);
        private static string Hash(byte[] bytes)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        private static void TextCases()
        {
            Check(One("AB-001,"+When+"0000,TEST,PASS,,x").Record?.At==Expected,"保留精确到毫秒且多余位全零的导出时间");
            Check(One("21E004,"+When+",TEST,PASS,,x").Record?.Sn=="21E004","字母 E 的有效板号保真");
            Invalid(()=>Intake.ReadBytes(new byte[]{1},null,null),"未提供文件名时返回明确错误");
            Check(Rows(Csv("设备SN,测试日期,测试结果\nDD01,"+When+",测试通过"))[0].Record?.Sn=="DD01","常见设备导出的完整日期列和明确结果");
            string text=Head+"\r\n000UX-42,控制板,B00,烧录,"+When+",A1,PASS,V1.02,,工号 01,\"首行, \"\"引号\"\"\r\n末行\"\r\n\r\nabc-SN,A,B2,测试,2026/12/27 9:30,FCT,NG,,电压偏低,甲,测试\r\n";
            var t=Csv(text,"sample.csv");
            var m=Intake.Suggest(t);
            var v=Intake.Parse(t,m,"AUTO");
            var first=v.First().Record;
            Check(m.Count==11&&m.Values.OrderBy(k=>k).SequenceEqual(Enumerable.Range(0,11)),"识别指定中文表头 11 列");
            Check(t.Examples.Count==2&&t.RowCount==2&&t.HeaderRow==1&&t.SourceFile=="sample.csv"&&t.Sheet=="","预览与文件元数据");
            Check(first!=null&&first.Sn=="000UX-42"&&first.Product=="控制板"&&first.Batch=="B00"&&first.At==Expected&&first.At.Kind==DateTimeKind.Unspecified&&first.Firmware=="V1.02","导入字段及本地毫秒精度");
            Check(first.Note=="首行, \"引号\"\r\n末行"&&first.SourceRow==2&&v[1].Row==5&&v[1].Record.SourceRow==5,"转义、嵌入逗号、跨行引号、空行和物理行");
            Check(v[1].Record.Sn=="abc-SN"&&v[1].Record.Result=="FAIL"&&v[1].Record.Defect=="电压偏低"&&v[1].Record.Operator=="甲","保留大小写与失败原因");
            Check(t.Sha256==Hash(Plain.GetBytes(text))&&t.EncodingName=="UTF-8","来源哈希绑定同一快照");
            var encodings=new[]{new UTF8Encoding(true),Encoding.Unicode,Encoding.BigEndianUnicode,Encoding.UTF32,new UTF32Encoding(true,true),Encoding.GetEncoding(54936)};
            foreach(var enc in encodings)
            {
                var bytes=enc.GetPreamble().Concat(enc.GetBytes(text)).ToArray();
                string hash=Hash(bytes);
                var table=Intake.ReadBytes(bytes,"input.csv",null);
                Array.Clear(bytes,0,bytes.Length);
                Check(table.Sha256==hash&&Rows(table)[1].Record.Defect=="电压偏低"&&String.Equals(table.EncodingName,enc.WebName,StringComparison.OrdinalIgnoreCase),"编码 "+enc.WebName);
            }
            var tabs=Csv("Serial Number\tTest_Time\tTest Result\tStation ID\tPart NO\tLot ID\tError Code\tOperator ID\tComments\r\n 0012345678901234567890 \t2026-12-27T08:25:36.789\tPASS\tFT 01\tX12\t001\t\t01\t中英文 test","file.tsv");
            var en=Rows(tabs)[0].Record;
            Check(en.Sn=="0012345678901234567890"&&en.At==Expected&&en.Kind=="TEST"&&en.Batch=="001"&&en.Product=="X12"&&en.Station=="FT 01","TSV 英文别名与长文本编号");
            Check(Rows(Csv("sep=;\n产品数据\nSN;烧录时间;烧录结果;固件版本\n00012;20261227082536789;成功;001.2"))[0].Record.Kind=="FLASH","Excel 分隔标记、题注和紧凑时间");
            Check(Rows(Csv("SN;时间;测试结果;备注\na;"+When+";OK;\"a;b\""))[0].Record.Note=="a;b","分号 CSV");
            var generic=Csv("SN,时间,结果\nX,"+When+",PASS");
            Invalid(()=>Rows(generic),"中性表头须选择类型");
            Check(Rows(generic,"TEST")[0].Record.Kind=="TEST","手动指定测试类型");
            Check(Refused(Rows(generic,"FLASH")[0]),"手动指定烧录也不可缺固件版本");
            Invalid(()=>Rows(tabs,"FLASH"),"手动类型与表头冲突");
            Invalid(()=>Rows(Csv("SN,测试时间,烧录结果\nX,"+When+",OK")),"烧录与测试列错配");
            Check(Refused(Rows(t,"TEST")[0]),"混合记录不可用手动模式覆盖真实工序");
            var duplicate=Csv("SN,序列号,测试时间,结果\nA,B,"+When+",OK");
            var map=Intake.Suggest(duplicate);
            Check(map["Sn"]==-1,"重名候选不猜列");
            Invalid(()=>Intake.Parse(duplicate,map,"AUTO"),"必填列映射缺失");
            map["Sn"]=1;
            Check(Intake.Parse(duplicate,map,"AUTO")[0].Record.Sn=="B","手工映射同义列");
            map["Product"]=1;
            Invalid(()=>Intake.Parse(duplicate,map,"AUTO"),"禁止同一列多重映射");
            map["Product"]=101;
            Invalid(()=>Intake.Parse(duplicate,map,"AUTO"),"列映射越界");
            var d=Csv("SN, ,测试时间,测试结果,备注\nY,,"+When+",合格,good\nG,"+When+",不合格,wrong");
            var mixed=Rows(d);
            Check(mixed[0].Record.Note=="good"&&mixed.Count==2&&Refused(mixed[1])&&mixed[1].Row==3,"空列不移位，列数错误仅隔离坏行");
            Invalid(()=>Csv("SN,Time\nA,\"test"),"缺少关闭引号");
            Invalid(()=>Csv("SN,Time\nA,\"a\"b"),"关闭引号后有非法字符");
            Invalid(()=>Csv("SN,Time\nA,a\"b"),"非引号字段含双引号");
            Invalid(()=>Csv("SN,Time"),"仅表头不导入");
            Invalid(()=>Csv("SN,Time\nA,k","file.xls"),"拒绝旧版 Excel");
            Invalid(()=>Csv("SN,Time\nA,k","file.xlsm"),"拒绝宏工作簿");
            Invalid(()=>Intake.ReadBytes(new byte[]{0xef,0xbb,0xbf,0xC0,0xFF},"bad.csv",null),"强制 UTF-8 非法编码拒绝");
            Invalid(()=>Csv(String.Join(",",Enumerable.Repeat("x",257))+"\nA,x"),"超列限制拒绝");
            Invalid(()=>Csv("SN,Time\nA,"+new string('a',32769)),"超长文本拒绝");
            Invalid(()=>Intake.ReadBytes(new byte[0],"empty.csv",null),"空文件拒绝");
            Check(One("1,"+When+",烧录,失败,,断开").Record.Result=="FAIL","失败烧录可留空固件");
            Check(One("1,"+When+",测试,合格,,=A1").Record.Note=="=A1","公式形状的 CSV 文字按字面读取");
            Check(One("1,"+When+",重测,不良,,ok").Record.Kind=="TEST","复测类型映射");
            Check(One("1,"+When+",烧写,OK,2.0,ok").Record.Kind=="FLASH","烧写类型映射");
            Check(One("1,"+When+",测试,NG,,ok").Record.Station=="","缺工位保持空值");
            foreach(var bad in new Dictionary<string,string>{
                {"缺序列号",","+When+",TEST,OK,,x"},{"错误日期","X,2026-02-29 13:00,TEST,OK,,x"},
                {"单独日期","X,2026-12-27,TEST,OK,,x"},{"时区不可静默换算","X,2026-12-27T08:25:36Z,TEST,OK,,x"},
                {"秒后多于三位","X,2026-12-27 08:25:36.9876,TEST,OK,,x"},{"缺类型","X,"+When+",,OK,,x"},
                {"未知类型","X,"+When+",Mystery,OK,,x"},{"未知结果","X,"+When+",TEST,PENDING,,x"},
                {"0/1 口径不明","X,"+When+",TEST,0,,x"},{"烧录成功漏版本","X,"+When+",FLASH,PASS,,x"},
                {"序列号超长",new string('a',129)+","+When+",TEST,OK,,x"},{"NUL","A\0B,"+When+",TEST,OK,,x"},
                {"科学计数法","1.200028E+18,"+When+",TEST,OK,,x"},{"备注超长","X,"+When+",TEST,OK,,"+new string('n',2049)}
            }) Check(Refused(One(bad.Value)),bad.Key);
            Check(One(new string('a',128)+","+When+",TEST,OK,,"+new string('n',2048)).Record.Note.Length==2048,"最大合法字段长度边界");
        }
        private static void EventCases()
        {
            string schema=Head+",源文件,工作表,源行,导入批号,记录号,BoardTrace_Events_V1";
            string data="'-SN009,'+Product,'Keep,测试,"+When+",A1,PASS,v1,,'Real,'=literal,raw.csv,Tab,8,2,12,";
            string file=schema+"\r\n"+data+"BT1|1|2|11";
            var table=Csv(file);
            var record=Rows(table).Single().Record;
            Check(record.Sn=="-SN009"&&record.Product=="+Product"&&record.Note=="=literal","V1 只按清单还原防护符");
            Check(record.Batch=="'Keep"&&record.Operator=="'Real","V1 未索引的真实单引号保留");
            Check(table.Examples[0][0]==record.Sn&&table.Sha256==Hash(Plain.GetBytes(file))&&record.SourceRow==2,"V1 预览和解析一致，摘要保留原始字节");
            Check(Rows(table).Single().Record.Sn=="-SN009","V1 重复预检不重复去引号");
            Check(Rows(Csv(schema+"\n"+data+"BT1")).Single().Record.Sn=="'-SN009","BT1 无索引保持原文");
            Check(Rows(Csv(schema+"\n"+"'"+data+"BT1|1")).Single().Record.Sn=="'-SN009","带双重前缀也仅移除一个");
            string all=String.Join(",",data.TrimEnd(',').Split(',').Select(s=>"'"+s));
            string keys="BT1|"+String.Join("|",Enumerable.Range(1,16));
            var every=Csv(schema+"\n"+all+","+keys);
            Check(every.Examples[0][15]=="12"&&Rows(every).Single().Record.Sn=="'-SN009","最大合法索引范围含第16列");
            Check(One("'-SN009,"+When+",TEST,PASS,,'=literal").Record.Sn=="'-SN009","普通 CSV 不处理防护符");
            Check(One("'+0007,"+When+",TEST,PASS,,BT1|1").Record.Sn=="'+0007","普通 CSV 末列碰巧为 BT1 索引不处理");
            foreach(string mark in new[]{"","BT1|","bt1"," BT1","BT1 ","BT1|0","BT1|17","BT1|-1","BT1|+1","BT1|01",
                "BT1|1|1","BT1|2|1","BT1|1|","BT1|1||2","BT1|4","BT1|12","BT1|99999999999999999999999","BT2|1"})
                Invalid(()=>Csv(file+"\n"+data+mark),"V1 无效标记整份拒绝 ["+mark+"]");
            Invalid(()=>Csv(schema+"\n"+data.TrimEnd(',')),"V1 整列标记缺失");
            Invalid(()=>Csv(schema+"\n"+data+"BT1,extra"),"V1 多余字段");
            Invalid(()=>Csv(schema+"\n"+data.Replace("'-SN009"," -SN009")+"BT1|1"),"V1 仅接受字段第一个字符为 ASCII 单引号");
            Invalid(()=>Csv(schema+"\n"+data.Replace("'-SN009","’-SN009")+"BT1|1"),"V1 拒绝其他相似引号");
            Invalid(()=>Csv(schema.Replace("序列号,产品","产品,序列号")+"\n"+data+"BT1"),"V1 表头顺序改变拒绝");
            Invalid(()=>Csv(schema.Replace("序列号"," 序列号")+"\n"+data+"BT1"),"V1 表头不做有损修正");
            Invalid(()=>Csv(schema+",附加\n"+data+"BT1,"),"V1 额外表头拒绝");
            Invalid(()=>Csv("SN,时间,测试结果,BoardTrace_Events_V1\nX,"+When+",PASS,BT1"),"V1 标记混入普通文件拒绝");
            Invalid(()=>new RawTable().Add(new SourceLine(1,schema.Split(',')),true),"工作簿不使用分隔文本转义规则");
        }
        private const string X="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string R="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string FormatCodes="<numFmts count='2'><numFmt numFmtId='164' formatCode='yyyy-mm-dd hh:mm:ss.000'/><numFmt numFmtId='165' formatCode='000000'/></numFmts>";
        private static string Text(string col,int row,string text) => "<c r='"+col+row+"' t='inlineStr'><is><t>"+SecurityElement.Escape(text)+"</t></is></c>";
        private static string Num(string col,int row,string text,int style) => "<c r='"+col+row+"' s='"+style+"'><v>"+text+"</v></c>";
        private static string Line(int n,string sn,string at,string extra="") => "<row r='"+n+"'>"+sn+at+Text("D",n,"OK")+extra+"</row>";
        private static byte[] Book(string body,bool year1904=false,string hazard="")
        {
            using(var ms=new MemoryStream())
            {
                using(var archive=new ZipArchive(ms,ZipArchiveMode.Create,true))
                {
                    void Add(string path,string text)
                    {
                        using(var output=archive.CreateEntry(path).Open()) 
                        {
                            var bytes=Plain.GetBytes(text);
                            output.Write(bytes,0,bytes.Length);
                        }
                    }
                    string dtd=hazard=="dtd"?"<!DOCTYPE workbook [<!ENTITY t 'Sample'>]>":"";
                    Add("xl/workbook.xml",dtd+"<workbook xmlns='"+X+"' xmlns:r='"+R+"'><workbookPr date1904='"+(year1904?"1":"0")+"'/>"+
                        "<sheets><sheet name='站 01' sheetId='9' r:id='rId8'/><sheet name='站 02' sheetId='10' r:id='rId9'/></sheets></workbook>");
                    string target=hazard=="target"?"../worksheets/s.xml":"/xl/worksheets/s.xml";
                    Add("xl/_rels/workbook.xml.rels","<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"+
                        "<Relationship Id='rId8' Type='"+R+"/worksheet' Target='"+target+"' "+(hazard=="external"?" TargetMode='External' ":"") +"/>"+
                        "<Relationship Id='rId9' Type='"+R+"/worksheet' Target='worksheets/second.xml'/></Relationships>");
                    Add("xl/sharedStrings.xml","<sst xmlns='"+X+"'><si><t>SN</t></si><si><r><t>00001</t></r><r><t>234567890123456789</t></r><rPh><t>忽略拼音</t></rPh></si></sst>");
                    Add("xl/styles.xml","<styleSheet xmlns='"+X+"'>"+FormatCodes+"<cellXfs><xf numFmtId='0'/><xf numFmtId='164'/><xf numFmtId='165'/><xf numFmtId='22'/><xf numFmtId='4'/><xf numFmtId='14'/></cellXfs></styleSheet>");
                    string begin="<worksheet xmlns='"+X+"'><sheetData><row r='1'>"+Text("A",1,"合成数据")+"</row>"+
                        "<row r='3'><c r='A3' t='s'><v>0</v></c>"+Text("B",3,"Test Time")+Text("C",3,"Station")+Text("D",3,"Result")+Text("E",3,"Note")+"</row>";
                    string end="</sheetData></worksheet>";
                    Add("xl/worksheets/s.xml",begin+body+end);
                    Add("xl/worksheets/second.xml",begin+Line(10,Text("A",10,"B"),Text("B",10,When))+end);
                    if(hazard=="duplicate") Add("xl/worksheets/s.xml",begin+end);
                    if(hazard=="traversal") Add("xl/../private.xml","unused");
                    if(hazard=="vba") Add("xl/vbaProject.bin","unused");
                }
                return ms.ToArray();
            }
        }
        private static RawTable ReadBook(string body,bool epoch=false) => Intake.ReadBytes(Book(body,epoch),"synthetic.xlsx",null);
        private static void Workbooks()
        {
            Check(Refused(Rows(ReadBook(Line(5,Text("A",5,"U"),Num("B",5,"49000",3),"<c r='E5'><v>1</v><v>2</v></c>"))).Single()),"同一单元格有两个互斥值时拒绝");
            Check(Refused(Rows(ReadBook(Line(3+1,Text("A",4,"B"),Num("B",4,"46383",5)))).Single()),"只含日期且没有任何时间信息的 Excel 值不自动补午夜");
            Check(Rows(ReadBook(Line(4,Text("A",4,"B"),Num("B",4,"46383",3)))).Single().Record?.At==Expected.Date,"明确日期时间格式时保留午夜值");
            string line=Line(7,"<c r='A7' t='s'><v>1</v></c>",Num("B",7,"46383.35112024305",1),Text("E",7,"甲_x000A_乙"));
            string next=Line(9,Num("A",9,"435",2),Num("B",9,"46383.35112024305",3));
            var bytes=Book(line+next);
            var table=Intake.ReadBytes(bytes,"work.xlsx",null);
            var rows=Rows(table);
            Check(table.Sheet=="站 01"&&table.HeaderRow==3&&table.RowCount==2&&table.EncodingName=="XLSX"&&table.Sha256==Hash(bytes),"工作簿封面、首个工作表、摘要");
            Check(rows[0].Record.Sn=="00001234567890123456789"&&rows[0].Record.Note=="甲\n乙","共享富文本、长编号、字符转义");
            Check(rows[0].Record.At==Expected&&rows[1].Record.At==Expected,"Excel 日期和自定义毫秒格式");
            Check(rows[1].Record.Sn=="000435"&&rows[1].Record.Station==""&&rows[1].Row==9&&rows[1].Record.SourceFile=="work.xlsx"&&rows[1].Record.Sheet=="站 01","数字零补齐、稀疏列、物理行和来源");
            var second=Intake.ReadBytes(bytes,"work.xlsx","站 02");
            Check(Rows(second).Single().Record.Sn=="B"&&second.Sheet=="站 02","按名称选择第二张工作表");
            Invalid(()=>Intake.ReadBytes(bytes,"work.xlsx","未找到"),"不自动退回首表");
            Check(Rows(ReadBook(Line(4,Text("A",4,"B"),Num("B",4,"44921.35112024305",1)),true))[0].Record.At==Expected,"Excel 1904 日期系统");
            Check(Rows(ReadBook(Line(4,Text("A",4,"B"),"<c r='B4' t='d'><v>2026-12-27T08:25:36.789</v></c>")))[0].Record.At==Expected,"Excel ISO 日期单元格");
            var body=new StringBuilder();
            body.Append(Line(4,Num("A",4,"1234567890123456",0),Text("B",4,When)));
            body.Append(Line(5,Num("A",5,"001238",4),Text("B",5,When)));
            body.Append(Line(6,Text("A",6,"A"),Num("B",6,"60.25",3)));
            body.Append(Line(7,Text("A",7,"B"),Text("B",7,When),"<c r='E7'><f>1+2</f><v>3</v></c>"));
            body.Append(Line(8,Text("A",8,"C"),Text("B",8,When),"<c r='E8' t='e'><v>#REF!</v></c>"));
            body.Append(Line(9,Text("A",9,"D"),Text("B",9,When),Text("F",9,"无表头")));
            body.Append(Line(10,Text("A",10,"E"),Text("B",10,When),"<c r='E10' t='s'><v>999</v></c>"));
            body.Append(Line(11,Text("A",11,"F"),Text("B",11,When),Text("E",11,"正确值")));
            var invalid=Rows(ReadBook(body.ToString()));
            Check(invalid.Count==8&&invalid.Take(7).All(Refused)&&invalid.Last().Record.Sn=="F","混合行仅接纳可核值，坏行后续不丢失");
            Check(invalid[0].Error.Contains("15")&&invalid[1].Error.Contains("格式"),"精度丢失和特殊格式回退");
            Check(invalid[2].Error.Contains("日期")&&invalid[3].Error.Contains("公式")&&invalid[4].Error.Contains("错误"),"Excel 虚构闰日、公式、错误单元格拒绝");
            Check(invalid[5].Error.Contains("范围")&&invalid[6].Error.Contains("共享"),"无表头数据和损坏引用");
            Invalid(()=>ReadBook(Line(4,Text("A",4,"B"),Text("B",5,When))),"XLSX 不一致的行号");
            Invalid(()=>ReadBook(Line(4,Text("A",4,"B"),Text("A",4,When))),"XLSX 重复列坐标");
            foreach(string hazard in new[]{"dtd","target","external","duplicate","traversal","vba"})
                Invalid(()=>Intake.ReadBytes(Book(line,false,hazard),"bad.xlsx",null),"安全拒绝 "+hazard);
            Invalid(()=>Intake.ReadBytes(Plain.GetBytes("not a zip"),"bad.xlsx",null),"非 ZIP 工作簿拒绝");
        }
        private static void Examples()
        {
            string source=Path.Combine("examples","生产记录.csv");
            string file=Path.Combine("examples","分站样表.xlsx");
            if(!File.Exists(source)||!File.Exists(file)){log.Add("SKIP optional examples missing");return;}
            string before=Hash(File.ReadAllBytes(source)),hash=Hash(File.ReadAllBytes(file));
            var t=Intake.Read(source,null);
            var data=Rows(t);
            Check(data.Count>0&&data.All(r=>r.Record!=null)&&data.Select(r=>r.Record.Sn).Distinct().Count()>0,"随附 CSV 可还原所有行");
            log.Add("DATA production rows="+data.Count+" unique boards="+data.Select(r=>r.Record.Sn).Distinct().Count());
            Check(Intake.Sheets(source).SequenceEqual(new[]{""}),"CSV 无工作表");
            var names=Intake.Sheets(file);
            Check(names.SequenceEqual(new[]{"烧录记录","测试记录"}),"随附分站工作簿列出两张表");
            foreach(string name in names)
            {
                var sample=Rows(Intake.Read(file,name));
                Check(sample.Count>0&&sample.All(r=>r.Record!=null&&r.Record.Kind==(name=="烧录记录"?"FLASH":"TEST")),"随附 "+name+" 工序一致");
                log.Add("DATA "+name+" records="+sample.Count);
            }
            Check(before==Hash(File.ReadAllBytes(source))&&hash==Hash(File.ReadAllBytes(file)),"样例前后哈希不变");
        }
        private static void Volume()
        {
            var rows=new StringBuilder("序列号,测试时间,测试结果,工位\n");
            for(int i=0;i<100000;i++) rows.Append(i.ToString("D9",CultureInfo.InvariantCulture)).Append(",").Append(When).Append(i%10==0?",NG,ICT\n":",PASS,ICT\n");
            var watch=Stopwatch.StartNew();
            var all=Rows(Csv(rows.ToString()));
            watch.Stop();
            Check(all.Count==100000&&all.Count(x=>x.Record.Result=="FAIL")==10000&&all.Last().Record.Sn=="000099999","十万行全量、长序列、已知不良数");
            log.Add("PERF 100000 rows decode+parse ms="+watch.ElapsedMilliseconds);
            Invalid(()=>Csv(rows.Append("extra,").Append(When).Append(",OK,ICT\n").ToString()),"100001 条拒绝分批");
        }
        public static int Main()
        {
            Directory.CreateDirectory(Root);
            log.Add("BoardTrace Intake offline tests, synthetic input. Started "+DateTimeOffset.Now.ToString("o"));
            try
            {
                TextCases();
                Workbooks();
                EventCases();
                Examples();
                Volume();
                log.Add("PASS all "+pass+" assertions. Finished "+DateTimeOffset.Now.ToString("o"));
                foreach(var msg in log.Where(x=>x.StartsWith("DATA")||x.StartsWith("PERF"))) Console.WriteLine(msg);
                Console.WriteLine(log.Last());
                return 0;
            }
            catch(Exception ex)
            {
                string message="FAIL after "+pass+": "+ex.GetType().Name+" "+ex.Message;
                log.Add(message);
                Console.WriteLine(message);
                Console.WriteLine(ex.StackTrace);
                return 1;
            }
            finally{ File.WriteAllLines(Path.Combine(Root,"checks.txt"),log,Plain); }
        }
    }
}
