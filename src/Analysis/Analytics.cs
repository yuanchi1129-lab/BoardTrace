using System;
using System.Collections.Generic;
using System.Globalization;

namespace BoardTrace
{
    /// <summary>
    /// Builds an SN-based cohort. Input is a normalized, deduplicated ledger snapshot.
    /// Sorting takes place on new lists. The original event and repair objects are read only.
    /// </summary>
    public static class Analytics
    {
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;

        private sealed class Visit
        {
            public EventRecord First, Last;
            public int Count;
            public bool InitialOK => First.Result == "PASS";
            public bool LatestOK => Last.Result == "PASS";
        }

        public static Report Calculate(Snapshot data, Criteria filter = null)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var f = filter ?? new Criteria();
            var firstDay = f.From?.Date;
            var lastDay = f.To?.Date;
            if (firstDay > lastDay) throw new ArgumentException("首测开始日不能晚于结束日。", nameof(filter));

            var units = new Dictionary<string, UnitTrace>(Ordinal);
            foreach (var e in data.Events)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.Sn) || e.At == default ||
                    (e.Kind != "TEST" && e.Kind != "FLASH") || (e.Result != "PASS" && e.Result != "FAIL"))
                    throw new ArgumentException("存在未规范化的记录，请先核对导入预览。", nameof(data));
                if (!units.TryGetValue(e.Sn, out var board))
                    units.Add(e.Sn, board = new UnitTrace { Sn = e.Sn });
                if (!string.IsNullOrEmpty(e.Product)) board.Product = Meta(board.Product, e.Product, "产品");
                if (!string.IsNullOrEmpty(e.Batch)) board.Batch = Meta(board.Batch, e.Batch, "批次");
                board.Events.Add(e);
            }

            foreach (var repair in data.Repairs)
                if (units.TryGetValue(repair.Sn, out var board)) board.Repairs.Add(repair);

            var report = new Report();
            var days = new Dictionary<string, YieldRow>(Ordinal);
            var batches = new Dictionary<string, YieldRow>(Ordinal);
            var products = new Dictionary<string, YieldRow>(Ordinal);
            var stations = new Dictionary<string, YieldRow>(Ordinal);
            var defects = new Dictionary<string, DefectRow>(Ordinal);
            bool needTest = firstDay.HasValue || lastDay.HasValue || f.MissingStation || !string.IsNullOrEmpty(f.Station);

            foreach (var board in units.Values)
            {
                if (!Matches(board.Product, f.Product, f.MissingProduct) ||
                    !Matches(board.Batch, f.Batch, f.MissingBatch)) continue;

                var events = board.Events;
                events.Sort(CompareEvent);
                board.LastAt = events[events.Count - 1].At;
                board.Repairs.Sort((a, b) => a.Opened == b.Opened ? a.Id.CompareTo(b.Id) : a.Opened.CompareTo(b.Opened));
                var visits = new Dictionary<string, Visit>(Ordinal);
                EventRecord lastFlash = null, installed = null;
                bool severalVersions = false, mixedResults = false;
                for (int i = 0; i < events.Count; i++)
                {
                    var e = events[i];
                    string station = e.Station ?? "";
                    if (i > 0)
                    {
                        var prev = events[i - 1];
                        if (e.At == prev.At && e.Kind == prev.Kind && station == (prev.Station ?? ""))
                            throw new ArgumentException("同板同工位同时间存在重复事件，请先完成去重和冲突核对。", nameof(data));
                    }
                    if (e.Kind == "FLASH")
                    {
                        if (lastFlash == null || e.At > lastFlash.At) mixedResults = false;
                        else if (lastFlash.Result != e.Result) mixedResults = true;
                        lastFlash = e;
                        if (e.Result == "PASS")
                        {
                            if (installed == null || e.At > installed.At) severalVersions = false;
                            else if (installed.Firmware != e.Firmware) severalVersions = true;
                            installed = e;
                        }
                        continue;
                    }

                    if (!visits.TryGetValue(station, out var visit))
                        visits.Add(station, visit = new Visit { First = e });
                    visit.Count++;
                    visit.Last = e;
                    if (!Matches(station, f.Station, f.MissingStation)) continue;
                    if (!board.Tested) board.FirstTest = e.At;
                    board.Tested = true;
                }

                if (!board.Tested && needTest) continue;
                if (board.Tested && (board.FirstTest.Date < firstDay || board.FirstTest.Date > lastDay)) continue;

                // Risk hints and trace always describe the whole board, even on a station-filtered report.
                board.Firmware = severalVersions ? "" : installed?.Firmware ?? "";
                AddWarnings(board, visits, lastFlash, installed, severalVersions, mixedResults);
                report.Units.Add(board);
                if (!board.Tested) continue;

                board.FirstPass = board.FinalPass = true;
                foreach (var pair in visits)
                {
                    if (!Matches(pair.Key, f.Station, f.MissingStation)) continue;
                    var v = pair.Value;
                    board.FirstPass &= v.InitialOK;
                    board.FinalPass &= v.LatestOK;
                    board.Retested |= v.Count > 1;
                    Add(Get(stations, pair.Key), v.InitialOK, v.LatestOK, v.Count > 1);
                }
                Add(report.Total, board.FirstPass, board.FinalPass, board.Retested);
                Add(Get(days, board.FirstTest.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    board.FirstPass, board.FinalPass, board.Retested);
                Add(Get(batches, board.Batch), board.FirstPass, board.FinalPass, board.Retested);
                Add(Get(products, board.Product), board.FirstPass, board.FinalPass, board.Retested);

                HashSet<string> found = null;
                foreach (var e in events)
                {
                    if (e.Kind != "TEST" || e.Result != "FAIL" || !Matches(e.Station ?? "", f.Station, f.MissingStation))
                        continue;
                    board.Failures++;
                    string reason = e.Defect ?? "";
                    if (!defects.TryGetValue(reason, out var row))
                        defects.Add(reason, row = new DefectRow { Key = reason });
                    row.Count++;
                    if ((found ??= new HashSet<string>(Ordinal)).Add(reason)) row.Boards++;
                }
            }

            report.Days = Ordered(days);
            report.Batches = Ordered(batches);
            report.Products = Ordered(products);
            report.Stations = Ordered(stations);
            report.Defects.AddRange(defects.Values);
            report.Defects.Sort((a, b) => a.Count == b.Count ? CompareKey(a.Key, b.Key) : b.Count.CompareTo(a.Count));
            report.Units.Sort((a, b) => a.LastAt == b.LastAt ? Ordinal.Compare(a.Sn, b.Sn) : b.LastAt.CompareTo(a.LastAt));
            return report;
        }

        private static void AddWarnings(UnitTrace u, Dictionary<string, Visit> visits, EventRecord flash,
            EventRecord success, bool severalVersions, bool mixedResults)
        {
            if (flash == null) u.Warnings.Add("缺少烧录记录");
            else if (mixedResults) u.Warnings.Add("同刻烧录结果冲突");
            else if (flash.Result == "FAIL") u.Warnings.Add("末次烧录失败");
            if (severalVersions) u.Warnings.Add("同刻烧录版本不一致");
            if (visits.ContainsKey("")) u.Warnings.Add("测试工位缺失");

            int testedAfter = 0;
            bool sameTime = false, mismatch = false, failed = false;
            foreach (var v in visits.Values)
            {
                failed |= !v.LatestOK;
                if (flash == null) continue;
                if (v.Last.At == flash.At) sameTime = true;
                if (v.Last.At <= flash.At) continue;
                testedAfter++;
                if (success != null && success.At == flash.At && !mixedResults &&
                    u.Firmware.Length > 0 && !string.IsNullOrEmpty(v.Last.Firmware) && u.Firmware != v.Last.Firmware)
                    mismatch = true;
            }
            if (flash != null && flash.Result == "PASS" && !mixedResults)
            {
                if (sameTime) u.Warnings.Add("烧录与测试同刻，先后待核");
                if (testedAfter == 0 && !sameTime) u.Warnings.Add("烧录后未测试");
                if (testedAfter > 0 && testedAfter < visits.Count) u.Warnings.Add("部分工位在末次烧录后未测");
                if (mismatch) u.Warnings.Add("末测固件与烧录不一致");
            }
            if (failed) u.Warnings.Add("末测有失败记录");
            foreach (var r in u.Repairs)
            {
                if (r.Status == "OPEN") u.Warnings.Add("待返修");
                if (r.Status == "FIXED") u.Warnings.Add(VerificationHint(u, r));
            }
        }

        private static string VerificationHint(UnitTrace u, Repair repair)
        {
            // The ledger admits at most one active work order per SN. Older, different
            // station and different kind events never qualify to verify this repair.
            var failure = u.Events.Find(e => e.Id == repair.TriggerId);
            if (failure == null || failure.Result != "FAIL" || repair.Fixed == default)
                return "维修记录待核对";
            var latest = u.Events.FindLast(e => e.Kind == failure.Kind && e.Station == failure.Station);
            if (latest == null || latest.At <= repair.Fixed) return "修复后待复测";
            return latest.Result == "PASS" ? "复测通过，待关单" : "复测失败，待处理";
        }

        private static bool Matches(string value, string requested, bool missing) =>
            missing ? value.Length == 0 : string.IsNullOrEmpty(requested) || value == requested;

        private static string Meta(string current, string actual, string field)
        {
            if (current.Length > 0 && current != actual)
                throw new ArgumentException("同一序列号对应多个" + field + "，请先处理冲突。");
            return actual;
        }

        private static int CompareEvent(EventRecord a, EventRecord b)
        {
            int c = a.At.CompareTo(b.At);
            if (c == 0) c = Ordinal.Compare(a.Kind, b.Kind);
            if (c == 0) c = Ordinal.Compare(a.Station ?? "", b.Station ?? "");
            return c == 0 ? a.Id.CompareTo(b.Id) : c;
        }

        private static YieldRow Get(Dictionary<string, YieldRow> groups, string key)
        {
            if (!groups.TryGetValue(key, out var row)) groups.Add(key, row = new YieldRow { Key = key });
            return row;
        }

        private static void Add(YieldRow row, bool initial, bool final, bool retested)
        {
            row.Tested++;
            if (initial) row.FirstPass++;
            if (final) row.FinalPass++;
            if (retested) row.Retested++;
        }

        private static int CompareKey(string a, string b)
        {
            if ((a.Length == 0) != (b.Length == 0)) return a.Length == 0 ? 1 : -1;
            return Ordinal.Compare(a, b);
        }

        private static List<YieldRow> Ordered(Dictionary<string, YieldRow> groups)
        {
            var result = new List<YieldRow>(groups.Values);
            result.Sort((a, b) => CompareKey(a.Key, b.Key));
            return result;
        }
    }
}
