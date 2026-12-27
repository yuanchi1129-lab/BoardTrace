using System;
using System.Collections.Generic;

namespace BoardTrace
{
    public sealed class Decision
    {
        public EventRecord Record;
        public string State="", Reason="";
        internal EventRecord Value;
        internal void Set(string state,string reason){ State=state; Reason=reason; }
    }

    public sealed partial class Ledger
    {
        private static EventRecord Validate(EventRecord row)
        {
            if(row==null) throw new ArgumentException("缺少记录");
            var r=row.Copy();
            r.Sn=Field(r.Sn,"序列号",128,true);
            r.Product=Field(r.Product,"产品",128);
            r.Batch=Field(r.Batch,"批次",128);
            r.Station=Field(r.Station,"工位",128);
            r.Operator=Field(r.Operator,"操作员",128);
            r.Firmware=Field(r.Firmware,"固件",128,r.Kind=="FLASH" && r.Result=="PASS");
            r.Defect=Field(r.Defect,"缺陷",512);
            r.Note=Field(r.Note,"备注",2048);
            r.SourceFile=Field(r.SourceFile,"来源文件",2048);
            r.Sheet=Field(r.Sheet,"来源工作表",256);
            if(r.SourceRow<0) throw new ArgumentException("来源行号无效");
            if(r.Kind!="FLASH" && r.Kind!="TEST") throw new ArgumentException("工序应为烧录或测试");
            if(r.Result!="PASS" && r.Result!="FAIL") throw new ArgumentException("结果应为通过或失败");
            r.At=Millis(r.At);
            if(r.At==DateTime.MinValue)throw new ArgumentException("缺少记录时间");
            return r;
        }
        private static Tuple<string,string,long> Key(EventRecord r)=>Tuple.Create(r.Kind,r.Station,r.At.Ticks);
        // Same serial, process, station and millisecond are established by the caller.
        // Deliberately ignore the import, row id and source coordinates.
        private static bool SameData(EventRecord a,EventRecord b)
            => a.Product==b.Product && a.Batch==b.Batch && a.Result==b.Result && a.Firmware==b.Firmware &&
               a.Defect==b.Defect && a.Operator==b.Operator && a.Note==b.Note;

        private sealed class Group
        {
            internal readonly List<Decision> Rows=new List<Decision>();
            internal bool Different;
        }
        private static void CompareSerial(List<Decision> serial,LocalDatabase.Query query)
        {
            var existing=new Dictionary<Tuple<string,string,long>,EventRecord>();
            string product="",batch="";
            query.Bind(serial[0].Value.Sn);
            while(query.Next())
            {
                var r=ReadEvent(query);
                existing.Add(Key(r),r);
                if(r.Product.Length>0)product=r.Product;
                if(r.Batch.Length>0)batch=r.Batch;
            }
            var pending=new Dictionary<Tuple<string,string,long>,Group>();
            foreach(var d in serial)
            {
                EventRecord r=d.Value;
                var key=Key(r);
                if(existing.TryGetValue(key,out var known))
                {
                    if(SameData(known,r)) d.Set("DUPLICATE","与库中记录 #"+known.Id+" 相同");
                    else d.Set("CONFLICT","与库中记录 #"+known.Id+" 同键但内容不同");
                    continue;
                }
                if(!pending.TryGetValue(key,out var group)) pending.Add(key,group=new Group());
                else if(!SameData(group.Rows[0].Value,r))group.Different=true;
                group.Rows.Add(d);
            }
            // Gather all evidence first: file order never decides a disagreement.
            var products=new HashSet<string>(StringComparer.Ordinal);
            var batches=new HashSet<string>(StringComparer.Ordinal);
            foreach(var group in pending.Values)
            {
                var r=group.Rows[0].Value;
                string error="";
                if(group.Different) error="本批同一序列号、工序、工位和时间出现不同内容";
                else if(product.Length>0 && r.Product.Length>0 && product!=r.Product)error="产品与库中同序列号记录不符";
                else if(batch.Length>0 && r.Batch.Length>0 && batch!=r.Batch)error="批次与库中同序列号记录不符";
                if(error.Length>0)
                {
                    foreach(var d in group.Rows)d.Set("CONFLICT",error);
                    continue;
                }
                if(r.Product.Length>0) products.Add(r.Product);
                if(r.Batch.Length>0) batches.Add(r.Batch);
            }
            foreach(var group in pending.Values)
            {
                if(group.Rows[0].State.Length>0)continue;
                var r=group.Rows[0].Value;
                if((products.Count>1 && r.Product.Length>0) || (batches.Count>1 && r.Batch.Length>0))
                {
                    foreach(var d in group.Rows)d.Set("CONFLICT","本批同一序列号对应多个产品或生产批次");
                    continue;
                }
                group.Rows[0].Set("NEW","");
                for(int i=1;i<group.Rows.Count;i++)group.Rows[i].Set("DUPLICATE","本批已有相同记录（来源行 "+r.SourceRow+"）");
            }
        }
        private List<Decision> Decide(List<EventRecord> rows)
        {
            if(rows==null)throw new ArgumentNullException(nameof(rows));
            var decisions=new List<Decision>(rows.Count);
            var bySn=new Dictionary<string,List<Decision>>(StringComparer.Ordinal);
            foreach(var row in rows)
            {
                var d=new Decision{Record=row};
                decisions.Add(d);
                try{d.Value=Validate(row);}
                catch(ArgumentException ex){d.Set("CONFLICT",ex.Message);continue;}
                if(!bySn.TryGetValue(d.Value.Sn,out var group))bySn.Add(d.Value.Sn,group=new List<Decision>());
                group.Add(d);
            }
            using(var query=db.Prepare(EventQuery+" WHERE sn=?"))
                foreach(var serial in bySn.Values) CompareSerial(serial,query);
            return decisions;
        }
        public List<Decision> Preview(List<EventRecord> rows)=>Transaction(false,()=>Decide(rows));

        public ImportBatch Commit(List<EventRecord> rows,string source,string sha256,int invalid,string note)
            => CommitCore(rows,source,sha256,invalid,note,null);

        public ImportBatch CommitChecked(List<EventRecord> rows,string source,string sha256,int invalid,string note,List<string> expected)
            => CommitCore(rows,source,sha256,invalid,note,expected??throw new ArgumentNullException(nameof(expected)));

        private ImportBatch CommitCore(List<EventRecord> rows,string source,string sha256,int invalid,string note,List<string> expected)
        {
            if(invalid<0)throw new ArgumentOutOfRangeException(nameof(invalid));
            return Transaction(true,()=>
            {
                var batch=new ImportBatch { Source=Field(source,"来源",2048),Sha256=Field(sha256,"文件摘要",128),
                    Note=Field(note,"导入备注",2048),Invalid=invalid,Created=Millis(DateTime.Now) };
                var decisions=Decide(rows);
                if(expected!=null)
                {
                    if(expected.Count!=decisions.Count)throw new InvalidOperationException("预览行数已变更，请重新预览");
                    for(int i=0;i<decisions.Count;i++)
                        if(decisions[i].State!=expected[i])
                            throw new InvalidOperationException("库内记录已变化，本次未写入。请重新预览再确认");
                }
                foreach(var d in decisions)
                    switch(d.State)
                    {
                        case "NEW": batch.Accepted++;break;
                        case "DUPLICATE": batch.Duplicates++;break;
                        case "CONFLICT": batch.Conflicts++;break;
                        default: throw new InvalidOperationException("缺少导入判断");
                    }
                db.Exec("INSERT INTO batches(source,sha256,note,accepted,duplicates,conflicts,invalid,created) VALUES(?,?,?,?,?,?,?,?)",
                    batch.Source,batch.Sha256,batch.Note,batch.Accepted,batch.Duplicates,batch.Conflicts,batch.Invalid,batch.Created.Ticks);
                batch.Id=db.InsertedId;
                using(var insert=db.Prepare("INSERT INTO events(import_id,sn,product,batch,kind,station,result,firmware,defect,actor,note,at,source,sheet,source_row) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)"))
                    foreach(var d in decisions)
                    {
                        if(d.State!="NEW")continue;
                        var r=d.Value;
                        insert.Execute(batch.Id,r.Sn,r.Product,r.Batch,r.Kind,r.Station,r.Result,r.Firmware,r.Defect,
                            r.Operator,r.Note,r.At.Ticks,r.SourceFile.Length==0 ? batch.Source : r.SourceFile,r.Sheet,r.SourceRow);
                    }
                return batch;
            });
        }
    }
}
