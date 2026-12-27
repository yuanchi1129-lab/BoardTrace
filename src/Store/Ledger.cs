using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BoardTrace
{
    // All reads use one consistent snapshot, writes acquire a reservation before making decisions.
    public sealed partial class Ledger : IDisposable
    {
        private const int ApplicationId = 0x42545243; // BTRC
        private const int Version = 1;
        private readonly object sync = new object();
        private readonly LocalDatabase db;
        private bool disposed;
        private static readonly string[] Schema = {
            "CREATE TABLE batches(id INTEGER PRIMARY KEY,source TEXT NOT NULL,sha256 TEXT NOT NULL,note TEXT NOT NULL,accepted INTEGER NOT NULL,duplicates INTEGER NOT NULL,conflicts INTEGER NOT NULL,invalid INTEGER NOT NULL,created INTEGER NOT NULL)",
            "CREATE TABLE events(id INTEGER PRIMARY KEY,import_id INTEGER NOT NULL REFERENCES batches(id),sn TEXT NOT NULL,product TEXT NOT NULL,batch TEXT NOT NULL,kind TEXT NOT NULL CHECK(kind IN ('FLASH','TEST')),station TEXT NOT NULL,result TEXT NOT NULL CHECK(result IN ('PASS','FAIL')),firmware TEXT NOT NULL,defect TEXT NOT NULL,actor TEXT NOT NULL,note TEXT NOT NULL,at INTEGER NOT NULL,source TEXT NOT NULL,sheet TEXT NOT NULL,source_row INTEGER NOT NULL,UNIQUE(sn,kind,station,at))",
            "CREATE TABLE repairs(id INTEGER PRIMARY KEY,trigger_id INTEGER NOT NULL UNIQUE REFERENCES events(id),verify_id INTEGER UNIQUE REFERENCES events(id),sn TEXT NOT NULL,status TEXT NOT NULL CHECK(status IN ('OPEN','FIXED','CLOSED')),owner TEXT NOT NULL,problem TEXT NOT NULL,cause TEXT NOT NULL,remedy TEXT NOT NULL,note TEXT NOT NULL,opened INTEGER NOT NULL,fixed INTEGER NOT NULL,closed INTEGER NOT NULL,CHECK((status='CLOSED')=(verify_id IS NOT NULL)))",
            "CREATE UNIQUE INDEX active_sn ON repairs(sn) WHERE status!='CLOSED'",
            "CREATE TABLE steps(id INTEGER PRIMARY KEY,repair_id INTEGER NOT NULL REFERENCES repairs(id),status TEXT NOT NULL,owner TEXT NOT NULL,note TEXT NOT NULL,at INTEGER NOT NULL)",
            "CREATE INDEX step_by_repair ON steps(repair_id,id)",
            "CREATE INDEX event_by_batch ON events(import_id)"
        };

        private static string LocalPath(string path)
        {
            if(string.IsNullOrWhiteSpace(path) || path.IndexOf('\0')>=0)throw new ArgumentException("请选择本地数据库文件");
            string full=Path.GetFullPath(path);
            var root=Path.GetPathRoot(full);
            if(root.Length!=3 || root[1]!=':' || full.IndexOf(':',2)>=0 || new DriveInfo(root).DriveType==DriveType.Network)
                throw new ArgumentException("仅支持本地磁盘上的普通数据库文件");
            if(File.Exists(full) && (File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)
                throw new ArgumentException("不允许将链接文件作为数据库");
            return full;
        }
        private static void Reserve(string file)
        {
            using (new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        }
        private static int HeaderInt(byte[] data,int i)
            => (data[i]<<24) | (data[i+1]<<16) | (data[i+2]<<8) | data[i+3];

        private static void CheckHeader(string path)
        {
            var header = new byte[72];
            using(var f = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if(f.Read(header,0,header.Length)!=header.Length || Encoding.ASCII.GetString(header,0,16)!="SQLite format 3\0" ||
                   HeaderInt(header,68)!=ApplicationId)
                    throw new InvalidDataException("所选文件不是已初始化的 BoardTrace 数据库，原件未修改");
                if(HeaderInt(header,60)!=Version)throw new InvalidDataException("此数据库版本与当前程序不兼容");
            }
        }
        private static void ValidateSchema(LocalDatabase connection)
        {
            if(connection.Number("PRAGMA application_id")!=ApplicationId || connection.Number("PRAGMA user_version")!=Version)
                throw new InvalidDataException("数据库类型或版本不匹配");
            var expected=new HashSet<string>(Schema,StringComparer.Ordinal);
            using(var q=connection.Prepare("SELECT sql FROM sqlite_master WHERE sql IS NOT NULL"))
                while(q.Next())
                    if(!expected.Remove(q.Text(0)))throw new InvalidDataException("库含未知结构，请使用未修改的 BoardTrace 数据库");
            if(expected.Count!=0)throw new InvalidDataException("数据库缺少必要表或索引，请使用完好的备份");
        }
        private static void CheckDatabase(LocalDatabase connection)
        {
            ValidateSchema(connection);
            using(var q=connection.Prepare("PRAGMA quick_check(1)"))
                if(!q.Next() || q.Text(0)!="ok" || q.Next())throw new InvalidDataException("数据库完整性检查未通过");
            using(var q=connection.Prepare("PRAGMA foreign_key_check"))
                if(q.Next())throw new InvalidDataException("数据库追溯关系不完整");
        }

        private static string StagingPath(string file)
            => Path.Combine(Path.GetDirectoryName(file),".bt-"+Guid.NewGuid().ToString("N")+".partial");

        private static void CreateNew(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp=StagingPath(file);
            Reserve(temp);
            try
            {
                using(var initial=new LocalDatabase(temp))
                {
                    initial.Exec("BEGIN IMMEDIATE");
                    initial.Exec("PRAGMA application_id=0x42545243");
                    initial.Exec("PRAGMA user_version=1");
                    foreach(string sql in Schema)initial.Exec(sql);
                    CheckDatabase(initial);
                    initial.Exec("COMMIT");
                }
                CheckHeader(temp);
                // Publish a complete database or leave a concurrently created file untouched.
                try { File.Move(temp,file); }
                catch(IOException) when(File.Exists(file)) { }
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }

        public Ledger(string path)
        {
            string file=LocalPath(path);
            if(!File.Exists(file))CreateNew(file);
            CheckHeader(file);
            db=new LocalDatabase(file);
            try
            {
                db.Exec("BEGIN");
                CheckDatabase(db);
                db.Exec("COMMIT");
            }
            catch {db.Dispose(); throw;}
        }

        public void Dispose()
        {
            lock(sync)
            {
                if(disposed)return;
                db.Dispose();
                disposed=true;
            }
        }

        private T Transaction<T>(bool write,Func<T> work)
        {
            lock(sync)
            {
                if(disposed)throw new ObjectDisposedException(nameof(Ledger));
                db.Exec(write ? "BEGIN IMMEDIATE":"BEGIN");
                try
                {
                    ValidateSchema(db);
                    var result=work();
                    db.Exec("COMMIT");
                    return result;
                }
                catch
                {
                    // SQLITE_FULL and certain I/O errors may already have rolled back this transaction.
                    try { if(db.InTransaction) db.Exec("ROLLBACK"); }
                    catch { Dispose(); }
                    throw;
                }
            }
        }
        public void Backup(string newPath)
        {
            string file=LocalPath(newPath);
            if(File.Exists(file)||Directory.Exists(file))throw new IOException("备份目标已存在，请选用新文件名");
            string temp=StagingPath(file);
            Reserve(temp);
            try
            {
                Transaction(false,()=>
                {
                    using(var target=new LocalDatabase(temp))
                    {
                        db.BackupInto(target);
                        CheckDatabase(target);
                    }
                    return true;
                });
                CheckHeader(temp);
                File.Move(temp,file); // same directory; never replaces the chosen destination
            }
            finally
            {
                if(File.Exists(temp)) File.Delete(temp);
            }
        }

        private const string EventQuery="SELECT id,import_id,sn,product,batch,kind,station,result,firmware,defect,actor,note,at,source,sheet,source_row FROM events";
        private const string RepairQuery="SELECT id,trigger_id,COALESCE(verify_id,0),sn,status,owner,problem,cause,remedy,note,opened,fixed,closed FROM repairs";
        private static EventRecord ReadEvent(LocalDatabase.Query q) => new EventRecord {
            Id=q.Long(0),ImportId=q.Long(1),Sn=q.Text(2),Product=q.Text(3),Batch=q.Text(4),Kind=q.Text(5),
            Station=q.Text(6),Result=q.Text(7),Firmware=q.Text(8),Defect=q.Text(9),Operator=q.Text(10),Note=q.Text(11),
            At=q.Time(12),SourceFile=q.Text(13),Sheet=q.Text(14),SourceRow=q.Int(15)
        };
        private static Repair ReadRepair(LocalDatabase.Query q) => new Repair {
            Id=q.Long(0),TriggerId=q.Long(1),VerifyId=q.Long(2),Sn=q.Text(3),Status=q.Text(4),Owner=q.Text(5),
            Problem=q.Text(6),Cause=q.Text(7),Action=q.Text(8),Note=q.Text(9),Opened=q.Time(10),Fixed=q.Time(11),Closed=q.Time(12)
        };
        public Snapshot Load() => Transaction(false,()=>
        {
            var snapshot=new Snapshot();
            using(var q=db.Prepare("SELECT id,source,sha256,note,accepted,duplicates,conflicts,invalid,created FROM batches ORDER BY id"))
                while(q.Next())snapshot.Imports.Add(new ImportBatch {
                    Id=q.Long(0),Source=q.Text(1),Sha256=q.Text(2),Note=q.Text(3),Accepted=q.Int(4),Duplicates=q.Int(5),
                    Conflicts=q.Int(6),Invalid=q.Int(7),Created=q.Time(8)
                });
            using(var q=db.Prepare(EventQuery+" ORDER BY id"))
                while(q.Next())snapshot.Events.Add(ReadEvent(q));
            using(var q=db.Prepare(RepairQuery+" ORDER BY id"))
                while(q.Next())snapshot.Repairs.Add(ReadRepair(q));
            using(var q=db.Prepare("SELECT id,repair_id,status,owner,note,at FROM steps ORDER BY id"))
                while(q.Next())snapshot.Steps.Add(new RepairStep {
                    Id=q.Long(0),RepairId=q.Long(1),Status=q.Text(2),Owner=q.Text(3),Note=q.Text(4),At=q.Time(5)
                });
            return snapshot;
        });

        private static DateTime Millis(DateTime value)
            => new DateTime(value.Ticks - value.Ticks%TimeSpan.TicksPerMillisecond,DateTimeKind.Unspecified);

        private static string Field(string value,string name,int max,bool required=false)
        {
            value=value??"";
            if(required && string.IsNullOrWhiteSpace(value)) throw new ArgumentException(name+"不能为空");
            if(value.Length>max)throw new ArgumentException(name+"超出 "+max+" 字符");
            if(value.IndexOf('\0')>=0)throw new ArgumentException(name+"不能包含空字符");
            for(int i=0;i<value.Length;i++)
            {
                if(!char.IsSurrogate(value[i]))continue;
                if(!char.IsSurrogatePair(value,i))throw new ArgumentException(name+"含有无效文本");
                i++;
            }
            return value;
        }
    }
}
