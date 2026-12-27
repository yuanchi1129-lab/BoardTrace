using System;
using System.Collections.Generic;

namespace BoardTrace
{
    // Timestamps are shift-local wall time, millisecond precision, no implicit timezone.
    public sealed class EventRecord
    {
        public long Id, ImportId;
        public string Sn="", Product="", Batch="", Kind="", Station="", Result="", Firmware="", Defect="", Operator="", Note="";
        public DateTime At;
        public string SourceFile="", Sheet="";
        public int SourceRow;
        public EventRecord Copy() => (EventRecord)MemberwiseClone();
    }
    public sealed class ImportBatch
    {
        public long Id;
        public string Source="", Sha256="", Note="";
        public int Accepted, Duplicates, Conflicts, Invalid;
        public DateTime Created;
    }
    public sealed class Repair
    {
        public long Id, TriggerId, VerifyId;
        public string Sn="", Status="", Owner="", Problem="", Cause="", Action="", Note="";
        public DateTime Opened, Fixed, Closed;
    }
    public sealed class RepairStep
    {
        public long Id, RepairId;
        public string Status="", Owner="", Note="";
        public DateTime At;
    }
    public sealed class Snapshot
    {
        public List<EventRecord> Events=new List<EventRecord>();
        public List<ImportBatch> Imports=new List<ImportBatch>();
        public List<Repair> Repairs=new List<Repair>();
        public List<RepairStep> Steps=new List<RepairStep>();
    }
}