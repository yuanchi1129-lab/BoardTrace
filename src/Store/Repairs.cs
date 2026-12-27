using System;

namespace BoardTrace
{
    public sealed partial class Ledger
    {
        private EventRecord Event(long id)
        {
            using(var q=db.Prepare(EventQuery+" WHERE id=?"))
            {
                q.Bind(id);
                if(!q.Next())throw new InvalidOperationException("未找到所选烧录或测试记录，请刷新后重试");
                return ReadEvent(q);
            }
        }
        private Repair AtStage(long id,string state,DateTime when)
        {
            using(var q=db.Prepare(RepairQuery+" WHERE id=?"))
            {
                q.Bind(id);
                if(!q.Next())throw new InvalidOperationException("未找到工单，请刷新后重试");
                var r=ReadRepair(q);
                if(r.Status!=state) throw new InvalidOperationException("工单状态已变更或不支持此操作，请刷新后核对");
                long last=db.Number("SELECT at FROM steps WHERE repair_id=? ORDER BY id DESC LIMIT 1",id);
                if(when.Ticks<last)throw new InvalidOperationException("操作时间早于上一步，请核对时间");
                return r;
            }
        }
        private void Step(long id,string status,string owner,string note,DateTime when)
        {
            db.Exec("INSERT INTO steps(repair_id,status,owner,note,at) VALUES(?,?,?,?,?)",id,status,owner,note,when.Ticks);
        }

        public long Open(long triggerId,string owner,string problem,DateTime when)
        {
            owner=Field(owner,"负责人",128,true).Trim();
            problem=Field(problem,"故障描述",2048,true).Trim();
            when=Millis(when);
            return Transaction(true,()=>
            {
                var trigger=Event(triggerId);
                if(trigger.Result!="FAIL")throw new InvalidOperationException("只能从失败记录建立返修工单");
                if(when<trigger.At)throw new InvalidOperationException("开单时间不能早于失败记录");
                if(db.Number("SELECT COUNT(*) FROM repairs WHERE trigger_id=?",triggerId)!=0)
                    throw new InvalidOperationException("该失败记录已有工单，请勿重复开单");
                if(db.Number("SELECT COUNT(*) FROM repairs WHERE sn=? AND status!='CLOSED'",trigger.Sn)!=0)
                    throw new InvalidOperationException("该序列号已有未关闭工单，请先完成在修工单");
                if(db.Number("SELECT COUNT(*) FROM repairs WHERE sn=? AND closed>?",trigger.Sn,when.Ticks)!=0)
                    throw new InvalidOperationException("开单时间早于此板上一工单关闭时间");
                if(db.Number("SELECT COUNT(*) FROM events WHERE sn=? AND kind=? AND station=? AND at>? AND at<=? AND result='PASS'",
                    trigger.Sn,trigger.Kind,trigger.Station,trigger.At.Ticks,when.Ticks)!=0)
                    throw new InvalidOperationException("该工位在拟开单前已通过复测。补录历史工单时，请按实际开单时间填写");
                db.Exec("INSERT INTO repairs(trigger_id,sn,status,owner,problem,cause,remedy,note,opened,fixed,closed) VALUES(?,?,'OPEN',?,?,'','','',?,0,0)",
                    trigger.Id,trigger.Sn,owner,problem,when.Ticks);
                long id=db.InsertedId;
                Step(id,"OPEN",owner,problem,when);
                return id;
            });
        }

        public void Fix(long repairId,string owner,string cause,string action,DateTime when)
        {
            owner=Field(owner,"负责人",128,true).Trim();
            cause=Field(cause,"故障原因",2048,true).Trim();
            action=Field(action,"处理措施",2048,true).Trim();
            when=Millis(when);
            Transaction(true,()=>
            {
                AtStage(repairId,"OPEN",when);
                db.Exec("UPDATE repairs SET status='FIXED',owner=?,cause=?,remedy=?,note='',fixed=? WHERE id=?",
                    owner,cause,action,when.Ticks,repairId);
                Step(repairId,"FIXED",owner,"原因："+cause+"\n措施："+action,when);
                return true;
            });
        }

        public void Reopen(long repairId,string owner,string note,DateTime when)
        {
            owner=Field(owner,"负责人",128,true).Trim();
            note=Field(note,"继续返修原因",2048,true).Trim();
            when=Millis(when);
            Transaction(true,()=>
            {
                AtStage(repairId,"FIXED",when);
                db.Exec("UPDATE repairs SET status='OPEN',owner=?,cause='',remedy='',note=?,fixed=0 WHERE id=?",owner,note,repairId);
                Step(repairId,"OPEN",owner,"继续返修："+note,when);
                return true;
            });
        }

        public void Close(long repairId,long verifyId,string owner,string note,DateTime when)
        {
            owner=Field(owner,"负责人",128,true).Trim();
            note=Field(note,"关闭备注",2048).Trim();
            when=Millis(when);
            Transaction(true,()=>
            {
                var job=AtStage(repairId,"FIXED",when);
                var fail=Event(job.TriggerId);
                var pass=Event(verifyId);
                if(pass.Sn!=job.Sn || pass.Kind!=fail.Kind || pass.Station!=fail.Station)
                    throw new InvalidOperationException("复测记录应与故障的序列号、工序和工位完全一致");
                if(db.Number("SELECT COUNT(*) FROM repairs WHERE verify_id=?",verifyId)!=0)
                    throw new InvalidOperationException("此条通过记录已作为其他工单的关闭凭据，请勿重复使用");
                if(pass.At<=job.Fixed || pass.At>when)
                    throw new InvalidOperationException("复测时间须晚于本轮修复时间，且不晚于关闭时间");
                if(pass.Result!="PASS")throw new InvalidOperationException("复测未通过，无法关闭工单");
                long latest=db.Number("SELECT id FROM events WHERE sn=? AND kind=? AND station=? ORDER BY at DESC LIMIT 1",job.Sn,fail.Kind,fail.Station);
                if(latest!=verifyId)throw new InvalidOperationException("请选择该工位最新通过记录。如果末次失败，请继续返修");
                db.Exec("UPDATE repairs SET status='CLOSED',owner=?,note=?,verify_id=?,closed=? WHERE id=?",
                    owner,note,verifyId,when.Ticks,repairId);
                Step(repairId,"CLOSED",owner,"复测通过 #"+verifyId+(note.Length>0?"\n"+note:""),when);
                return true;
            });
        }
    }
}
