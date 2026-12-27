using System;
using System.Collections.Generic;

namespace BoardTrace
{
    public sealed class Criteria
    {
        public string Product = "", Batch = "", Station = "";
        public DateTime? From, To;
        // The UI can explicitly select a missing dimension without reserving a magic label.
        public bool MissingProduct = false, MissingBatch = false, MissingStation = false;
    }

    public sealed class Report
    {
        public List<UnitTrace> Units = new List<UnitTrace>();
        public YieldRow Total = new YieldRow { Key = "全部" };
        public List<YieldRow> Days = new List<YieldRow>(), Batches = new List<YieldRow>(),
            Stations = new List<YieldRow>(), Products = new List<YieldRow>();
        public List<DefectRow> Defects = new List<DefectRow>();
    }

    public sealed class UnitTrace
    {
        public string Sn = "", Product = "", Batch = "", Firmware = "";
        public List<EventRecord> Events = new List<EventRecord>();
        public List<Repair> Repairs = new List<Repair>();
        public bool Tested, FirstPass, FinalPass, Retested;
        public DateTime FirstTest, LastAt;
        public int Failures;
        public List<string> Warnings = new List<string>();
    }

    public sealed class YieldRow
    {
        public string Key = "";
        public int Tested, FirstPass, FinalPass, Retested;
    }

    public sealed class DefectRow
    {
        public string Key = "";
        public int Count, Boards;
    }
}
