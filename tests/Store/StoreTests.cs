using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BoardTrace
{
    public static class StoreTests
    {
        private static readonly DateTime BaseTime=new DateTime(2026,6,16,8,0,0);
        private static readonly List<string> Lines=new List<string>();
        private static int count;
        private static void Log(string message){Lines.Add(message);Console.WriteLine(message);}
        private static void Assert(bool ok,string name)
        {
            if(!ok)throw new Exception("断言失败："+name);
            count++;
            Log("PASS "+name);
        }
        private static void Reject<T>(Action action,string name) where T:Exception
        {
            try{action();}
            catch(T){Assert(true,name);return;}
            throw new Exception("未拦截："+name);
        }
        private static EventRecord Row(string sn="00001",int minute=0,string result="PASS",string station="FT1",string kind="TEST")
            => new EventRecord{Sn=sn,Kind=kind,Result=result,At=BaseTime.AddMinutes(minute),Station=station,
                Firmware=kind=="FLASH"?"1.2.3":"",Product="产品 A",Batch="生产-1",Operator="值班员",SourceRow=minute+2,Sheet="记录"};
        private static ImportBatch Save(Ledger ledger,params EventRecord[] rows)
            =>ledger.Commit(rows.ToList(),"模板.csv","",0,"");
        private static void Basic(string root)
        {
            var path=Path.Combine(root,"存储 O'Neil-🛠.sqlite");
            var backup=Path.Combine(root,"备份.db");
            var source=Row("00012''); DROP TABLE events;--");
            source.Note="🪛 记录\r\n第二行\t单引号 '";
            var exact=source.Copy();
            exact.Id=912;
            exact.ImportId=123;
            exact.Sheet="另一个表";
            exact.SourceRow=3377;
            exact.SourceFile="另一个文件.xlsx";
            exact.At=exact.At.AddTicks(550);
            using(var db=new Ledger(path))
            {
                Assert(db.Load().Events.Count==0,"新建空库");
                var decisions=db.Preview(new List<EventRecord>{source,exact});
                Assert(decisions[0].State=="NEW" && decisions[1].State=="DUPLICATE" && decisions[0].Record==source,"同批相同内容忽略来源和记录 ID，统一毫秒精度");
                Assert(db.Load().Imports.Count==0 && db.Load().Events.Count==0,"预览不入库");
                var batch=db.Commit(new List<EventRecord>{source,exact},"记录.xlsx",new string('a',64),3,"仅合成测试");
                Assert(batch.Accepted==1 && batch.Duplicates==1 && batch.Conflicts==0 && batch.Invalid==3,"提交计数正确");
                var s=db.Load();
                var saved=s.Events.Single();
                Assert(saved.SourceFile=="记录.xlsx" && saved.Sheet==source.Sheet && saved.SourceRow==2 && saved.ImportId==batch.Id,"来源回链到文件、表、行与批次");
                Assert(saved.Sn==source.Sn && saved.Note==source.Note && saved.Operator==source.Operator,"参数化文本完整保留引号、换行和非 BMP 字符");
                Assert(saved.Id!=exact.Id && saved.At==BaseTime && source.Id==0,"不接收输入主键、不修改原对象");
                Assert(Save(db,exact).Duplicates==1,"跨批次重复跳过");
                db.Backup(backup);
                Reject<IOException>(()=>db.Backup(path),"不覆盖原库");
                Reject<IOException>(()=>db.Backup(backup),"不覆盖现有备份");
                Save(db,Row("after backup"));
            }
            using(var db=new Ledger(path))
                Assert(db.Load().Events.Count==2 && db.Load().Imports[0].Invalid==3 && db.Load().Imports[0].Sha256==new string('a',64),"断开重开库，数据与导入履历持久化");
            using(var db=new Ledger(backup))
                Assert(db.Load().Events.Count==1 && db.Load().Imports.Count==2,"独立备份快照可打开，不随源库改变");
        }
        private static void Conflicts(string root)
        {
            using(var db = new Ledger(Path.Combine(root,"conflict.sqlite")))
            {
                var a=Row("x");
                var b=a.Copy();b.Result="FAIL";
                var c=a.Copy();c.Note="改动";
                var d=Row("X"); d.Station="";
                var e=Row("x",0,"PASS","other");
                var f=Row("x",0,"PASS","FT1","FLASH");
                var g=Row("x",1);
                var rows=new List<EventRecord>{a,b,a.Copy(),c,d,e,f,g};
                var p=db.Preview(rows);
                Assert(p.Select(x=>x.Record).SequenceEqual(rows) && p.Take(4).All(x=>x.State=="CONFLICT" && x.Reason.Length>0)
                    && p.Skip(4).All(x=>x.State=="NEW"),"同键内容不一致整组隔离，保序输出，区分大小写、工位、工序和时间");
                rows.Reverse();
                Assert(db.Preview(rows).Take(4).All(x=>x.State=="NEW") && db.Preview(rows).Skip(4).All(x=>x.State=="CONFLICT"),"正反序不影响冲突裁决");
                var batch=Save(db,rows.ToArray());
                Assert(batch.Accepted==4 && batch.Conflicts==4 && db.Load().Events.Single(x=>x.Sn=="X").Station=="","冲突不写入，缺工位不臆造");
                var prior=Save(db,a);
                Assert(prior.Accepted==1,"未落库冲突组可在核实后补交");
                var q=db.Preview(new List<EventRecord>{b,a,c,g});
                Assert(q.Select(x=>x.State).SequenceEqual(new[]{"CONFLICT","DUPLICATE","CONFLICT","DUPLICATE"}),"已有记录按原件逐项比较，争议内容无法覆盖");
                var alias=Row("x",2);alias.Product="产品 B";
                var swapped=Row("x",3);swapped.Batch="生产-2";
                var unknown=Row("x",4); unknown.Product="";unknown.Batch="";
                batch=Save(db,b,c,alias,swapped,unknown);
                var loaded=db.Load().Events;
                Assert(batch.Conflicts==4 && batch.Accepted==1 && loaded.Single(x=>x.Id==5).Result=="PASS"
                    && loaded.Last().Batch=="" && loaded.Last().Product=="","跨批同序列号产品或批次冲突拦截，空字段可保留");
                var left=Row("z",2);var right=Row("z",4);right.Product="产品 C";
                var missing=Row("z",6);missing.Product="";
                var left2=Row("y",2);var right2=Row("y",5);right2.Batch="生产-3";
                batch=Save(db,left,right,missing,left2,right2);
                Assert(batch.Conflicts==4 && batch.Accepted==1 && db.Load().Events.Last().Sn=="z","不同键同板冲突按有值的列判断，空字段不污染结果");
                var bad=new List<EventRecord>{null};
                Action<Action<EventRecord>> invalid=edit=>{var r=Row("bad"+bad.Count);edit(r);bad.Add(r);};
                invalid(r=>r.Sn=" ");
                invalid(r=>r.Sn=new string('s',129));
                invalid(r=>r.Firmware="v"+new string('f',128));
                invalid(r=>r.Station=new string('n',129));
                invalid(r=>r.Batch=new string('a',129));
                invalid(r=>r.Product=new string('a',129));
                invalid(r=>r.Note=new string('a',2049));
                invalid(r=>r.Defect=new string('a',513));
                invalid(r=>r.Operator=new string('a',129));
                invalid(r=>r.Kind="FLASH");
                invalid(r=>r.Kind="flash");
                invalid(r=>r.Result="FAIL?");
                invalid(r=>r.At=DateTime.MinValue);
                invalid(r=>r.Sheet="空\0字");
                invalid(r=>r.Operator="\uD800");
                invalid(r=>r.SourceRow=-1);
                Assert(db.Preview(bad).All(x=>x.State=="CONFLICT" && x.Reason.Length>0),"底层拒绝 "+bad.Count+" 项缺失、长度越界、异常文字及枚举非法记录");
                var before=db.Load();
                batch=Save(db,bad.ToArray());
                Assert(batch.Accepted==0 && batch.Conflicts==bad.Count && db.Load().Events.Count==before.Events.Count,"无效数据只保留导入计数");
                var maxRow=Row(new string('s',128));
                maxRow.Note=new string('n',2048);maxRow.Defect=new string('d',512);
                maxRow.SourceFile="222.csv";
                Assert(Save(db,maxRow).Accepted==1 && db.Load().Events.Last().Note.Length==2048,"长度上界和独立来源文件完整保存");
                var distinct=new[]{Row("A01"),Row("\uFEFFA01"),Row("\uFFFEA01")};
                var unicode=Save(db,distinct);
                Assert(unicode.Accepted==3 && db.Load().Events.SkipWhile(x=>x.Sn!="A01").Select(x=>x.Sn).SequenceEqual(distinct.Select(x=>x.Sn)),
                    "UTF-8 绑定保留字段首位标记，不自动吞掉或反转板号字节");
                Assert(Save(db,distinct).Duplicates==3,"异形板号再次导入逐项去重，未合并为同一块板");
                int imports=db.Load().Imports.Count;
                Reject<ArgumentException>(()=>db.Commit(rows,"","",-1,""),"非法计数拒绝");
                Reject<ArgumentException>(()=>db.Commit(rows,"","",0,"内嵌\0"),"批次元数据拒绝 NUL");
                Assert(db.Load().Imports.Count==imports,"失败操作不产生伪批次");
            }
        }

        private static void RepairCases(string root)
        {
            var file=Path.Combine(root,"repairs.sqlite");
            var backup=Path.Combine(root,"jobs-backup.sqlite");
            DateTime t(int minute)=> BaseTime.AddMinutes(minute);
            using(var db=new Ledger(file))
            {
                Save(db,Row("A",0,"FAIL"), Row("A",1,"FAIL","FT2"), Row("B",1,"PASS"),
                     Row("A",2,"PASS"), Row("A",3,"PASS"), Row("A",4,"PASS","FT2"),
                     Row("A",5,"PASS","FT1","FLASH"),Row("A",6,"PASS"), Row("A",7,"FAIL"));
                Reject<InvalidOperationException>(()=>db.Open(500,"x","y",t(0)),"不存在的失败事件不可开单");
                Reject<InvalidOperationException>(()=>db.Open(3,"x","y",t(2)),"通过事件不可开单");
                Reject<InvalidOperationException>(()=>db.Open(1,"x","y",t(-1)),"开单不可早于原始失败");
                Reject<ArgumentException>(()=>db.Open(1," ","y",t(0)),"开单人必填");
                Reject<ArgumentException>(()=>db.Open(1,"x","",t(0)),"故障必填");
                long id=db.Open(1,"甲","超差",t(1));
                Reject<InvalidOperationException>(()=>db.Open(1,"甲","超差",t(2)),"失败记录不可重复开单");
                Reject<InvalidOperationException>(()=>db.Open(2,"甲","中断",t(2)),"同板不同工位不能同时有两张在修单");
                Reject<InvalidOperationException>(()=>db.Close(id,8,"乙","",t(2)),"未修不可越级关单");
                Reject<InvalidOperationException>(()=>db.Reopen(id,"甲","重复",t(2)),"未修不可重复重开");
                Reject<InvalidOperationException>(()=>db.Fix(id,"乙","缺陷","替换",t(0)),"修复记录不能早于开单时间");
                Reject<ArgumentException>(()=>db.Fix(id,"乙","","替换",t(3)),"修复原因必填");
                Reject<ArgumentException>(()=>db.Fix(id,"乙","缺陷"," ",t(3)),"处理措施必填");
                db.Fix(id,"乙","接触不良","清理",t(3));
                Reject<InvalidOperationException>(()=>db.Fix(id,"乙","缺陷","替换",t(4)),"未重开不可直接重复修复");
                Reject<InvalidOperationException>(()=>db.Close(id,3,"乙","",t(8)),"不同板的 PASS 无效");
                Reject<InvalidOperationException>(()=>db.Close(id,4,"乙","",t(8)),"早于修复的 PASS 无效");
                Reject<InvalidOperationException>(()=>db.Close(id,5,"乙","",t(8)),"与修复同毫秒的 PASS 无效");
                Reject<InvalidOperationException>(()=>db.Close(id,6,"乙","",t(8)),"不同工位的 PASS 无效");
                Reject<InvalidOperationException>(()=>db.Close(id,7,"乙","",t(8)),"不同工序的 PASS 无效");
                Reject<InvalidOperationException>(()=>db.Close(id,8,"乙","",t(8)),"最近又失败时禁止用过期 PASS 关单");
                Reject<InvalidOperationException>(()=>db.Close(id,9,"乙","",t(8)),"复测 FAIL 无效");
                Assert(db.Load().Steps.Count==2 && db.Load().Repairs.Single().Status=="FIXED","非法操作未改变状态或增添履历");
                Reject<ArgumentException>(()=>db.Reopen(id,"乙"," ",t(8)),"继续返修必须说明原因");
                db.Reopen(id,"丙","仍然超差",t(8));
                Assert(db.Load().Repairs.Single().Fixed==DateTime.MinValue && db.Load().Steps[1].Note.Contains("清理"),"重开清空本轮时间且保留历次修复记录");
                Reject<InvalidOperationException>(()=>db.Fix(id,"丁","损伤","替换",t(7)),"继续返修后不可倒填修复时间");
                db.Fix(id,"丁","损伤","替换",t(9));
                Save(db,Row("A",10),Row("B",10,"FAIL"));
                Reject<InvalidOperationException>(()=>db.Close(id,10,"丙","",t(9)),"关闭不能早于复测证据");
                long other=db.Open(11,"戊","断路",t(11));
                Assert(other!=id && db.Load().Repairs.Count==2,"不同序列号工单可并行");
                db.Close(id,10,"丙","合格",t(11));
                Reject<InvalidOperationException>(()=>db.Close(id,10,"乙","",t(11)),"不可重复关闭");
                Reject<InvalidOperationException>(()=>db.Reopen(id,"甲","另开",t(12)),"已关闭工单不可篡改");
                Reject<InvalidOperationException>(()=>db.Open(1,"甲","另开",t(12)),"已使用的失败记录不可重建");
                Reject<InvalidOperationException>(()=>db.Open(2,"甲","另开",t(10)),"防止同板工单时间重叠");
                var s=db.Load();
                var first=s.Repairs.First();
                Assert(first.Status=="CLOSED" && first.TriggerId==1 && first.VerifyId==10 && first.Sn=="A"
                    && first.Problem=="超差" && first.Note=="合格" && first.Owner=="丙" && first.Closed==t(11)
                    && first.Fixed==t(9) && first.Cause=="损伤" && first.Action=="替换","返修闭环记录可还原触发事件、状态、人员、原因、证据和时间");
                Assert(s.Steps.Where(x=>x.RepairId==id).Select(x=>x.Status).SequenceEqual(new[]{"OPEN","FIXED","OPEN","FIXED","CLOSED"}),"五步多轮返修履历完整有序");
                Reject<InvalidOperationException>(()=>db.Open(2,"甲","另一工位",t(12)),"原故障已有后续 PASS 时不允许事后误开新单");
                Save(db,Row("A",12,"FAIL","FT1"));
                var next=db.Open(12,"甲","新故障",t(12));
                Assert(next>other,"结单后新故障可再次开单");
                db.Backup(backup);
            }
            using(var copy=new Ledger(backup))
                Assert(copy.Load().Steps.Count==7 && copy.Load().Repairs.Count==3 && copy.Load().Repairs[0].VerifyId==10,"备份包含工单和证据关系");
            using(var db=new Ledger(file))
            {
                var later=db.Load().Repairs.Single(x=>x.TriggerId==12);
                db.Fix(later.Id,"乙","新缺陷","重新焊接",t(13));
                Reject<InvalidOperationException>(()=>db.Close(later.Id,10,"乙","",t(14)),"同板同工位另一工单不可复用已核销 PASS");
                Assert(db.Load().Repairs.Single(x=>x.Id==later.Id).VerifyId==0,"复用被拒工单未写入凭据");
                Save(db,Row("ZX",0,"FAIL","","FLASH"),Row("ZX",4,"PASS","","FLASH"));
                Reject<InvalidOperationException>(()=>db.Open(13,"甲","烧录失败",t(4)),"与后续 PASS 同时也不可补开历史单");
                var id=db.Open(13,"甲","烧录失败",t(1));
                db.Fix(id,"乙","连接问题","更换线束",t(2));
                db.Close(id,14,"丙","",t(4));
                Assert(db.Load().Repairs.Last().VerifyId==14,"未指定工位的烧录失败可用修复后同类 PASS 关单");
            }
        }
        private static void Integrity(string root)
        {
            string path=Path.Combine(root,"foreign.db");
            byte[] foreign=Encoding.UTF8.GetBytes(new string('A',2048));
            File.WriteAllBytes(path,foreign);
            Reject<InvalidDataException>(()=>{using(new Ledger(path)){}}, "拒绝外来文件");
            Assert(File.ReadAllBytes(path).SequenceEqual(foreign),"外来原件未改动");
            string other=Path.Combine(root,"other.sqlite");
            using(File.Create(other)){}
            using(var local=new LocalDatabase(other))local.Exec("CREATE TABLE original(id INTEGER PRIMARY KEY)");
            byte[] before=File.ReadAllBytes(other);
            Reject<InvalidDataException>(()=>{using(new Ledger(other)){}}, "拒绝其他 SQLite 数据库");
            Assert(File.ReadAllBytes(other).SequenceEqual(before),"不改写无关 SQLite 文件");

            var valid=Path.Combine(root,"supported.sqlite");
            using(var db=new Ledger(valid)){Save(db,Row());}
            var bytes=File.ReadAllBytes(valid);
            string future=Path.Combine(root,"future.sqlite");
            bytes[63]=2;
            File.WriteAllBytes(future,bytes);
            Reject<InvalidDataException>(()=>{using(new Ledger(future)){}}, "拒绝未支持的库版本");
            var truncated=Path.Combine(root,"truncated.sqlite");
            File.WriteAllBytes(truncated,File.ReadAllBytes(valid).Take(200).ToArray());
            bool rejected=false;
            try{using(new Ledger(truncated)){}}
            catch(Exception ex) when(ex is InvalidDataException || ex is InvalidOperationException){rejected=true;}
            Assert(rejected,"截断文件未当作新库");
            using(var db=new Ledger(valid))
            {
                using(var local=new LocalDatabase(valid))local.Exec("CREATE TABLE unexpected(id INTEGER PRIMARY KEY)");
                Reject<InvalidDataException>(()=>Save(db,Row("Z")),"连接期间遭到结构改写时拒绝继续提交");
            }
            Reject<InvalidDataException>(()=>{using(new Ledger(valid)){}}, "拒绝携带未知对象的库");

            string partial=Path.Combine(root,"rollback.sqlite");
            using(var db=new Ledger(partial))
            {
                Save(db,Row());
                db.LimitPagesForStoreTests();
                var data=Enumerable.Range(1,128).Select(i=>{var r=Row("ROLL"+i);r.Note=new string('x',1600);return r;}).ToArray();
                Reject<InvalidOperationException>(()=>Save(db,data),"在事务写入中途触发 SQLite 页数上限");
                Assert(db.Load().Imports.Count==1 && db.Load().Events.Count==1,"中断自动回滚后原连接仍然可读");
            }
            using(var db=new Ledger(partial))Assert(db.Load().Imports.Count==1 && db.Load().Events.Count==1,"中断重开后批次和记录均无半写");
            var disposed=new Ledger(partial);
            disposed.Dispose();disposed.Dispose();
            Reject<ObjectDisposedException>(()=>disposed.Load(),"已释放连接拒绝继续操作");
        }
        private static void Concurrent(string root)
        {
            string path=Path.Combine(root,"concurrent.sqlite");
            var create1=Task.Run(()=>{using(var l=new Ledger(path))return l.Load().Events.Count;});
            var create2=Task.Run(()=>{using(var l=new Ledger(path))return l.Load().Events.Count;});
            Task.WaitAll(create1,create2);
            Assert(create1.Result==0 && create2.Result==0 && !Directory.EnumerateFiles(root,"*.partial").Any(),"并发首建仅发布完整数据库，无残留临时库");
            using(var first=new Ledger(path))
            using(var second=new Ledger(path))
            {
                var a=Row("A");
                var b=Row("A",0,"FAIL");
                Assert(first.Preview(new List<EventRecord>{a})[0].State=="NEW","提交前预览快照");
                Save(second,b);
                Reject<InvalidOperationException>(()=>first.CommitChecked(new List<EventRecord>{a},"a","",0,"",new List<string>{"NEW"}),"预览结果改变时拒绝确认入库");
                Assert(first.Load().Imports.Count==1,"预览失效未产生新批次");
                Assert(Save(first,a).Conflicts==1 && first.Load().Events.Single().Result=="FAIL","提交时重新判断其他窗口已写入的冲突");
                var same=Row("race");
                var one=Task.Run(()=> Save(first,same));
                var two=Task.Run(()=> Save(second,same));
                Task.WaitAll(one,two);
                Assert(one.Result.Accepted+two.Result.Accepted==1 && one.Result.Duplicates+two.Result.Duplicates==1
                    && first.Load().Events.Count==2,"独立连接并发导入只写一条事件");
                var id=first.Open(1,"甲","重测",BaseTime.AddMinutes(1));
                Reject<InvalidOperationException>(()=>second.Open(1,"乙","重测",BaseTime.AddMinutes(2)),"并发重复开单拦截");
                first.Fix(id,"甲","异常","更换",BaseTime.AddMinutes(2));
                Save(first,Row("A",4));
                Save(second,Row("A",5,"FAIL"));
                Reject<InvalidOperationException>(()=>first.Close(id,3,"甲","",BaseTime.AddMinutes(6)),"跨连接迟到 FAIL 阻止使用原 PASS");
                var incoming=new List<EventRecord>{Row("AB",4),Row("AB",5),Row("Other")};
                incoming[1].Product="产品 B";
                var states=first.Preview(incoming).Select(x=>x.State).ToList();
                Assert(states.SequenceEqual(new[]{"CONFLICT","CONFLICT","NEW"}),"原批次身份冲突两行均不能提交");
                Save(second,Row("AB",1));
                Reject<InvalidOperationException>(()=>first.CommitChecked(incoming,"a","",0,"",states),"争议行因其他连接补齐身份而变为可写时需重新预览");
                Assert(!first.Load().Events.Any(x=>x.Sn=="Other"),"预览失效整批取消，不残留部分导入");
                var fresh=first.Preview(incoming).Select(x=>x.State).ToList();
                var result=first.CommitChecked(incoming,"a","",0,"",fresh);
                Assert(result.Accepted==2 && result.Conflicts==1,"重新预览确认后只写入当前有效行");
            }
        }
        private static void LargeFile(string root)
        {
            const int n=10000;
            var path=Path.Combine(root,"large.sqlite");
            var data=new List<EventRecord>(n);
            for(int i=0;i<n;i++)
            {
                var row=Row((i/2).ToString("D10"),i%2,i%21==0?"FAIL":"PASS",i%2==0?"FLASH1":"FT1",i%2==0?"FLASH":"TEST");
                row.SourceRow=i+2;
                data.Add(row);
            }
            using(var db=new Ledger(path))
            {
                var clock=Stopwatch.StartNew();
                var p=db.Preview(data);
                long preview=clock.ElapsedMilliseconds;
                Assert(p.Count==n && p.All(x=>x.State=="NEW"),"一万行预览，5000 个 SN，每板 2 道工序");
                clock.Restart();
                var b=db.Commit(data,"合成.csv","",0,"");
                long insert=clock.ElapsedMilliseconds;
                Assert(b.Accepted==n && b.Duplicates==0 && b.Conflicts==0,"一万行一次入库");
                clock.Restart();
                data.Reverse();
                var dup=db.Commit(data,"反序.csv","",0,"");
                long repeat=clock.ElapsedMilliseconds;
                Assert(dup.Duplicates==n && dup.Accepted==0 && dup.Conflicts==0,"反序复导一万行全部识别为重复");
                clock.Restart();
                var snap=db.Load();
                long read=clock.ElapsedMilliseconds;
                Assert(snap.Events.Count==n && snap.Events.Select(x=>x.Sn).Distinct().Count()==5000 && snap.Events.Last().SourceRow==n+1,"一万行持久化来源与板号无损");
                Log("TIMING records="+n+" preview_ms="+preview+" commit_ms="+insert+" repeat_ms="+repeat+" load_ms="+read+" db_bytes="+new FileInfo(path).Length);
            }
        }

        public static int Main()
        {
            string dir=Path.Combine("tmp","store","run-"+Guid.NewGuid().ToString("N").Substring(0,12));
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.Combine("qa","store"));
            var timer=Stopwatch.StartNew();
            try
            {
                Log("Synthetic run folder "+Path.GetFileName(dir));
                Log("START "+DateTimeOffset.Now.ToString("o")+" | offline synthetic data, Windows winsqlite3");
                Basic(dir);
                Conflicts(dir); RepairCases(dir); Integrity(dir); Concurrent(dir); LargeFile(dir);
                Log("RESULT PASS "+count+" assertions in "+timer.ElapsedMilliseconds+" ms | "+DateTimeOffset.Now.ToString("o"));
                File.WriteAllLines(Path.Combine("qa","store","latest.txt"),Lines,new UTF8Encoding(false));
                return 0;
            }
            catch(Exception ex)
            {
                Log("FAIL "+ex.ToString());
                File.WriteAllLines(Path.Combine("qa","store","failure-"+DateTime.Now.ToString("HHmmssfff")+".txt"),Lines,new UTF8Encoding(false));
                return 1;
            }
        }
    }
    // Test binary only. Limit only its own connection's page count to exercise SQLITE_FULL.
    public sealed partial class Ledger
    {
        internal void LimitPagesForStoreTests()
        {
            var pages=db.Number("PRAGMA page_count")+1;
            if(db.Number("PRAGMA max_page_count="+pages)!=pages)throw new Exception("Test limit unavailable");
        }
    }
}
