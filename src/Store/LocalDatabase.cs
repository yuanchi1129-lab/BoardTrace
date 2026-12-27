using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BoardTrace
{
    // Only Windows' in-box SQLite, no DLL search in the database or current directory.
    internal static class WinSql
    {
        private const string Lib = "winsqlite3.dll";
        private const CallingConvention C = CallingConvention.Cdecl;
        private const DllImportSearchPath SystemOnly = DllImportSearchPath.System32;
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_get_autocommit(IntPtr db);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr stmt, IntPtr tail);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_bind_parameter_count(IntPtr stmt);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_bind_int64(IntPtr stmt, int position, long value);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_bind_text(IntPtr stmt, int position, byte[] text, int length, IntPtr destructor);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern long sqlite3_column_int64(IntPtr stmt, int column);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_column_bytes(IntPtr stmt, int column);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern long sqlite3_last_insert_rowid(IntPtr db);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern IntPtr sqlite3_backup_init(IntPtr dest, byte[] destName, IntPtr db, byte[] sourceName);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_backup_step(IntPtr backup, int pages);
        [DllImport(Lib, CallingConvention=C), DefaultDllImportSearchPaths(SystemOnly)] internal static extern int sqlite3_backup_finish(IntPtr backup);
    }

    internal sealed class LocalDatabase : IDisposable
    {
        private IntPtr handle;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] EmptyText = new byte[1];
        internal static void Check(int rc)
        {
            if (rc==0) return;
            string message;
            switch (rc & 255)
            {
                case 5: case 6: message="库正被其他操作占用，请稍后重试"; break;
                case 8: message="数据库为只读，请将副本放到可写的本地目录"; break;
                case 10: case 13: message="数据库读写失败，请检查磁盘空间和权限"; break;
                case 11: case 26: message="文件损坏或格式不受支持，请使用完好备份"; break;
                case 14: message="无法打开数据库，请检查文件路径和权限"; break;
                case 19: message="数据约束冲突，已取消操作"; break;
                default: message="本地数据库操作失败"; break;
            }
            throw new InvalidOperationException(message+"（SQLite "+rc+"）");
        }
        internal LocalDatabase(string file)
        {
            try
            {
                // The caller has already validated or exclusively reserved this file.
                Check(WinSql.sqlite3_open_v2(Utf8.GetBytes(file+"\0"),out handle,2|0x10000,IntPtr.Zero));
                Check(WinSql.sqlite3_busy_timeout(handle,3500));
                Exec("PRAGMA trusted_schema=OFF");
                Exec("PRAGMA temp_store=MEMORY");
                Exec("PRAGMA foreign_keys=ON");
                Exec("PRAGMA synchronous=FULL");
                if (Number("PRAGMA foreign_keys")!=1) throw new InvalidOperationException("系统数据库不支持外键保护");
            }
            catch { Dispose(); throw; }
        }
        ~LocalDatabase() { Release(); }
        private void Release()
        {
            if(handle!=IntPtr.Zero) {WinSql.sqlite3_close_v2(handle); handle=IntPtr.Zero;}
        }
        public void Dispose(){Release();GC.SuppressFinalize(this);}
        internal bool InTransaction => WinSql.sqlite3_get_autocommit(handle)==0;
        internal long InsertedId => WinSql.sqlite3_last_insert_rowid(handle);

        internal sealed class Query : IDisposable
        {
            private IntPtr stmt;
            private readonly int count;
            internal Query(IntPtr handle,string sql)
            {
                Check(WinSql.sqlite3_prepare_v2(handle,Utf8.GetBytes(sql+"\0"),-1,out stmt,IntPtr.Zero));
                count=WinSql.sqlite3_bind_parameter_count(stmt);
            }
            public void Dispose()
            {
                if(stmt!=IntPtr.Zero) {WinSql.sqlite3_finalize(stmt);stmt=IntPtr.Zero;}
            }
            internal void Bind(params object[] args)
            {
                if(count!=args.Length)throw new ArgumentException("数据库参数数量不匹配");
                Check(WinSql.sqlite3_reset(stmt));
                for(int i=0;i<args.Length;++i)
                {
                    object a=args[i];
                    if(a is string s)
                    {
                        // bind_text16 consumes leading BOMs, which can silently merge distinct serials.
                        // Use explicit UTF-8 bytes and a non-null pointer even for the empty string.
                        byte[] data=s.Length==0 ? EmptyText : Utf8.GetBytes(s);
                        Check(WinSql.sqlite3_bind_text(stmt,i+1,data,s.Length==0 ? 0 : data.Length,new IntPtr(-1)));
                    }
                    else if(a is long n) Check(WinSql.sqlite3_bind_int64(stmt,i+1,n));
                    else if(a is int v) Check(WinSql.sqlite3_bind_int64(stmt,i+1,v));
                    else throw new ArgumentException("数据库参数类型不受支持");
                }
            }
            internal bool Next()
            {
                int rc=WinSql.sqlite3_step(stmt);
                if(rc==100) return true;
                if(rc==101) return false;
                Check(rc);
                throw new InvalidOperationException();
            }
            internal void Execute(params object[] args)
            {
                Bind(args);
                while(Next()){}
            }
            internal string Text(int col)
            {
                var value=WinSql.sqlite3_column_text(stmt,col);
                if(value==IntPtr.Zero)throw new InvalidDataException("数据库文本无效");
                int length=WinSql.sqlite3_column_bytes(stmt,col);
                if(length==0)return "";
                var bytes=new byte[length];
                Marshal.Copy(value,bytes,0,length);
                return Utf8.GetString(bytes);
            }
            internal long Long(int col)=>WinSql.sqlite3_column_int64(stmt,col);
            internal int Int(int col)=>checked((int)Long(col));
            internal DateTime Time(int col)=>new DateTime(Long(col),DateTimeKind.Unspecified);
        }

        internal Query Prepare(string sql)
        {
            if(handle==IntPtr.Zero)throw new ObjectDisposedException(nameof(LocalDatabase));
            return new Query(handle,sql);
        }
        internal void Exec(string sql,params object[] args)
        {
            using(var q=Prepare(sql))q.Execute(args);
        }
        internal long Number(string sql,params object[] args)
        {
            using(var q=Prepare(sql))
            {
                q.Bind(args);
                if(!q.Next()) throw new InvalidDataException("数据库记录不存在");
                return q.Long(0);
            }
        }
        internal void BackupInto(LocalDatabase destination)
        {
            var main=Utf8.GetBytes("main\0");
            var backup=WinSql.sqlite3_backup_init(destination.handle,main,handle,main);
            if(backup==IntPtr.Zero)throw new IOException("无法创建备份");
            int code;
            try {code=WinSql.sqlite3_backup_step(backup,-1);}
            finally{Check(WinSql.sqlite3_backup_finish(backup));}
            if(code!=101){Check(code);throw new IOException("备份未完成");}
        }
    }
}
