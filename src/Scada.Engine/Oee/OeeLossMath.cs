using System.Globalization;
using System.Text.RegularExpressions;

namespace Scada.Engine.Oee;

// OEE 设备损失分析纯计算：把已确认停机事件（经重叠归一化）拆到设备/工站/班次/本地日/时间段，
// 叠加速度损失，给出微停统计、瓶颈工站、每日产能损失排名与改善前后对比。
// 不访问数据库；数据装载、设备映射与服务层比较见 OeeLossService。
public static partial class OeeLossMath
{
    private const long DayMs = OeeMath.DayMs;

    [GeneratedRegex(@"(?:station|工站|工位|工段)\s*[:=：]\s*([^\s,，;；|/]+)", RegexOptions.IgnoreCase)]
    private static partial Regex StationMarkerRegex();

    [GeneratedRegex(@"([\u4e00-\u9fa5A-Za-z0-9#\-]{1,12}?(?:工位|工站|工段))")]
    private static partial Regex StationNameRegex();

    // 根据停机状态与原因代码/名称推断基础损失类型；顺序很重要：
    // 先判断缺料/堵料/换型/等待/降速等具体原因，再回退到通用故障关键字，避免「缺料报警」被误判为故障。
    public static OeeLossKind ClassifyBase(OeeInterval iv)
    {
        if (iv.Kind == OeeStateKind.Fault) return OeeLossKind.Fault;
        if (iv.Kind == OeeStateKind.Setup) return OeeLossKind.Changeover;
        if (iv.Kind is not (OeeStateKind.Stopped or OeeStateKind.PlannedDown)) return OeeLossKind.Other;
        var text = $"{iv.ReasonCode} {iv.ReasonName} {iv.Note}".ToLowerInvariant();
        if (HasAny(text, "微停", "microstop", "micro stop", "micro-stop")) return OeeLossKind.MicroStop;
        if (HasAny(text, "降速", "减速", "速度损失", "speed loss", "slow", "slowdown")) return OeeLossKind.SpeedLoss;
        if (HasAny(text, "缺料", "断料", "待料", "等料", "等待上料", "待上料", "上料不及时", "无料", "缺瓶", "缺盒", "缺件", "缺盖", "供料不足", "缺货", "starve", "starving", "shortage", "out of material", "no material")) return OeeLossKind.Starved;
        if (HasAny(text, "堵料", "堵包", "堵瓶", "堵盖", "卡料", "阻塞", "满料", "积压", "排料不畅", "block", "blocked", "jam", "congest", "backup")) return OeeLossKind.Blocked;
        if (HasAny(text, "换型", "换线", "换模", "换刀", "换产", "首件", "调机", "切换产品", "setup", "changeover", "change-over", "model change")) return OeeLossKind.Changeover;
        if (HasAny(text, "等待", "待机", "待命", "空转", "闲置", "wait", "waiting", "idle", "standby")) return OeeLossKind.Waiting;
        if (HasAny(text, "故障", "报警", "异常", "损坏", "失效", "维修", "检修", "fault", "error", "alarm", "breakdown", "fail", "failure")) return OeeLossKind.Fault;
        return OeeLossKind.Other;
    }

    // 微停按整段停机时长判定：非计划、非换型、非降速且不超过阈值的停机计入微停，同时保留其基础类型（SourceKind）。
    public static OeeLossKind ClassifyLoss(OeeInterval iv, long durationMs, int microStopMaxSec,
        out OeeLossKind sourceKind, out bool isMicroStop)
    {
        sourceKind = ClassifyBase(iv);
        isMicroStop = false;
        if (sourceKind == OeeLossKind.MicroStop) { isMicroStop = true; return OeeLossKind.MicroStop; }
        if (sourceKind is OeeLossKind.Changeover or OeeLossKind.SpeedLoss) return sourceKind;
        if (durationMs > 0 && durationMs <= Math.Max(1, microStopMaxSec) * 1000L)
        {
            isMicroStop = true;
            return OeeLossKind.MicroStop;
        }
        return sourceKind;
    }

    // 工站归属：优先读备注中的显式标记（工站=压装 / station:PRESS），其次从原因名称/代码提取「压装工位」等，
    // 再退到备注文本中的工位词；找不到时归到产线（整线），并显式标记未分站。
    public static (string Station, bool Attributed) ResolveStation(OeeInterval iv, string lineName)
    {
        if (!string.IsNullOrWhiteSpace(iv.Note))
        {
            var m = StationMarkerRegex().Match(iv.Note);
            if (m.Success) return (m.Groups[1].Value.Trim(), true);
        }
        foreach (var text in new[] { iv.ReasonName, iv.ReasonCode })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var m = StationNameRegex().Match(text);
            if (m.Success) return (m.Groups[1].Value.Trim(), true);
        }
        if (!string.IsNullOrWhiteSpace(iv.Note))
        {
            var m = StationNameRegex().Match(iv.Note);
            if (m.Success) return (m.Groups[1].Value.Trim(), true);
        }
        return (lineName, false);
    }

    private static bool HasAny(string text, params string[] keys)
    {
        foreach (var k in keys)
            if (text.Contains(k, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private sealed class Agg
    {
        public long PlannedMs, RunMs, DownMs, PlannedDownMs, FaultMs, SetupMs, ExcludedMs;
        public double Good, Reject, Scrap, Target, IdealSeconds, IdealW, IdealT;

        public void Add(OeeBreakdownRow r)
        {
            PlannedMs += r.PlannedMs; RunMs += r.RunMs; DownMs += r.DownMs; PlannedDownMs += r.PlannedDownMs;
            FaultMs += r.FaultMs; SetupMs += r.SetupMs; ExcludedMs += r.ExcludedMs;
            Good += r.Good; Reject += r.Reject; Scrap += r.Scrap; Target += r.Target; IdealSeconds += r.IdealSeconds;
            if (r.IdealCycleSec is > 0 && r.RunMs > 0) { IdealW += r.IdealCycleSec.Value * r.RunMs; IdealT += r.RunMs; }
        }

        public (double? Availability, double? Performance, double? PerformanceRaw, double? Quality, double? Oee,
            double? IdealCycleSec, bool PerformanceOver100, bool PerformanceClamped) Metrics(OeeThresholds th)
        {
            var total = Good + Reject + Scrap;
            var ideal = IdealT > 0 ? IdealW / IdealT : 0;
            var avail = PlannedMs > 0 ? RunMs / (double)PlannedMs : (double?)null;
            double? perf = null, perfRaw = null;
            var over = false;
            var clamped = false;
            if (RunMs > 0 && IdealSeconds > 0 && total > 0)
            {
                perfRaw = IdealSeconds / (RunMs / 1000.0);
                perf = perfRaw;
                if (perf > 1)
                {
                    over = true;
                    if (th.ClampPerformance) { perf = 1; clamped = true; }
                }
            }
            else if (RunMs > 0 && total == 0) perf = 0;
            var quality = total > 0 ? Good / total : (double?)null;
            double? oee = avail is double a && perf is double p && quality is double q ? a * p * q : null;
            return (avail, perf, perfRaw, quality, oee, ideal > 0 ? ideal : null, over, clamped);
        }
    }

    private sealed class LineCalc
    {
        public required OeeLossLineInput Input { get; init; }
        public List<OeeInterval> Normalized { get; set; } = [];
        public List<(long Start, long End, bool InShift, int? ShiftId, string? ShiftName)> Planned { get; set; } = [];
        public OeeBreakdownRow Bucket { get; set; } = null!;
        public double IdealCycleSec { get; set; }
        public long OutsideMs { get; set; }
        public long LossMs { get; set; }
        public double LostUnits { get; set; }
        public long SpeedLossMs { get; set; }
        public double SpeedLostUnits { get; set; }
        public List<OeeLossSegment> Segments { get; } = [];
        public Dictionary<string, OeeBreakdownRow> DayBuckets { get; } = [];
        public Dictionary<(int? ShiftId, string? ShiftName), Agg> ShiftAggs { get; } = [];
        public List<OeeBreakdownRow> TimeBucketRows { get; } = [];
    }

    private static double Pct(long part, long total) => total > 0 ? Math.Round(part * 100.0 / total, 2) : 0;
    private static double Pct(double part, double total) => total > 0 ? Math.Round(part * 100.0 / total, 2) : 0;

    public static OeeLossReport Analyze(long from, long to, long asOf, IReadOnlyList<OeeLossLineInput> lines,
        IReadOnlyList<OeeLossDayWindow> days, IReadOnlyList<OeeLossTimeWindow> timeWindows, string timeBucketGranularity,
        OeeThresholds? thresholds = null, IReadOnlyDictionary<long, OeeLossTraceEvent>? traceEvents = null)
    {
        var th = thresholds ?? new OeeThresholds();
        var gaps = new List<OeeDataGap>();
        var calcs = new List<LineCalc>();

        foreach (var line in lines)
        {
            var lc = new LineCalc { Input = line };
            lc.Normalized = OeeMath.ResolveOverlaps(from, to, line.Intervals);
            lc.Planned = OeeMath.PlannedSegments(from, to, line.Shifts);
            lc.Bucket = OeeMath.ComputeBucket(from, to, line.LineName, lc.Normalized, line.Counts, lc.Planned, th, line.LineId, line.LineName);
            lc.IdealCycleSec = lc.Bucket.IdealCycleSec ?? (line.DefaultIdealCycleSec > 0 ? line.DefaultIdealCycleSec : 0);
            lc.OutsideMs = lc.Planned.Where(p => !p.InShift).Sum(p => Math.Max(0, Math.Min(p.End, to) - Math.Max(p.Start, from)));

            foreach (var iv in lc.Normalized)
            {
                if (iv.Kind is not (OeeStateKind.Fault or OeeStateKind.Setup or OeeStateKind.Stopped)) continue;
                if (iv.IsPlanned) continue;
                var durationMs = iv.EndTs - iv.StartTs;
                if (durationMs <= 0) continue;
                var lossKind = ClassifyLoss(iv, durationMs, th.MicroStopMaxSec, out var sourceKind, out var isMicro);
                var (station, stationAttributed) = ResolveStation(iv, line.LineName);
                IReadOnlyList<long> eventIds = iv.EventIds is { Count: > 0 } ? iv.EventIds : iv.EventId is long eid ? [eid] : [];
                foreach (var p in lc.Planned.Where(p => p.InShift))
                {
                    var a = Math.Max(iv.StartTs, p.Start);
                    var b = Math.Min(iv.EndTs, p.End);
                    if (b <= a) continue;
                    foreach (var day in days)
                    {
                        var da = Math.Max(a, day.StartTs);
                        var db = Math.Min(b, day.EndTs);
                        if (db <= da) continue;
                        var segMs = db - da;
                        var units = lc.IdealCycleSec > 0 ? segMs / 1000.0 / lc.IdealCycleSec : 0;
                        lc.Segments.Add(new OeeLossSegment(da, db, segMs, lossKind, sourceKind,
                            line.LineId, line.LineName, line.DeviceId, line.DeviceName ?? line.LineName, station, stationAttributed,
                            p.ShiftId, p.ShiftName, day.Label, iv.ReasonId, iv.ReasonCode, iv.ReasonName, iv.Kind.ToString(), iv.IsPlanned, isMicro,
                            iv.EventId, eventIds, iv.Source, iv.Note, iv.RawCode, Math.Round(units, 6), lc.IdealCycleSec));
                    }
                }
            }
            lc.LossMs = lc.Segments.Sum(s => s.DurationMs);
            lc.LostUnits = lc.Segments.Sum(s => s.EstimatedLostUnits);

            // 速度损失：运行时间超出 Σ(产量×理想节拍) 的部分折算为等效停机时间与少产数量。
            if (lc.Bucket.RunMs > 0 && lc.Bucket.IdealSeconds > 0 && lc.Bucket.Total > 0)
            {
                var actualSec = lc.Bucket.RunMs / 1000.0;
                if (actualSec > lc.Bucket.IdealSeconds + 1e-9)
                {
                    var ms = (long)Math.Round(lc.Bucket.RunMs - lc.Bucket.IdealSeconds * 1000.0, MidpointRounding.AwayFromZero);
                    if (ms > 0)
                    {
                        lc.SpeedLossMs = ms;
                        lc.SpeedLostUnits = Math.Round(lc.Bucket.Total * (actualSec / lc.Bucket.IdealSeconds - 1.0), 6);
                    }
                }
            }

            foreach (var day in days)
            {
                var a = Math.Max(day.StartTs, from);
                var b = Math.Min(day.EndTs, to);
                if (b <= a) continue;
                lc.DayBuckets[day.Label] = OeeMath.ComputeBucket(a, b, day.Label, lc.Normalized, line.Counts,
                    OeeMath.PlannedSegments(a, b, line.Shifts), th, line.LineId, line.LineName);
            }
            foreach (var s in line.Shifts)
            {
                var a = Math.Max(s.StartTs, from);
                var b = Math.Min(s.EndTs, to);
                if (b <= a) continue;
                var row = OeeMath.ComputeBucket(a, b, s.ShiftName, lc.Normalized, line.Counts, lc.Planned, th,
                    line.LineId, line.LineName, shiftId: s.ShiftId, shiftName: s.ShiftName);
                var key = (s.ShiftId, s.ShiftName);
                if (!lc.ShiftAggs.TryGetValue(key, out var shiftAgg)) { shiftAgg = new Agg(); lc.ShiftAggs[key] = shiftAgg; }
                shiftAgg.Add(row);
            }
            foreach (var w in timeWindows)
            {
                var row = OeeMath.ComputeBucket(w.StartTs, w.EndTs, w.Label, lc.Normalized, line.Counts,
                    OeeMath.PlannedSegments(w.StartTs, w.EndTs, line.Shifts), th, line.LineId, line.LineName);
                lc.TimeBucketRows.Add(row);
            }

            if (lc.Planned.All(p => !p.InShift) && (line.Counts.Count > 0 || lc.Normalized.Any(i => i.Kind != OeeStateKind.Running)))
                gaps.Add(new OeeDataGap(line.LineId, line.LineName, "loss", from, to, "no_shift_configured"));
            if (lc.Segments.Any(s => !s.StationAttributed))
                gaps.Add(new OeeDataGap(line.LineId, line.LineName, "station", from, to, "station_unattributed"));
            if (lc.LossMs > 0 && lc.IdealCycleSec <= 0)
                gaps.Add(new OeeDataGap(line.LineId, line.LineName, "lostUnits", from, to, "missing_ideal_cycle"));
            calcs.Add(lc);
        }

        var downtimeSegments = calcs.SelectMany(c => c.Segments).OrderBy(s => s.From).ThenBy(s => s.LineId).ToList();
        var speedSegments = calcs.Where(c => c.SpeedLossMs > 0)
            .Select(c => new OeeLossSegment(from, to, c.SpeedLossMs, OeeLossKind.SpeedLoss, OeeLossKind.SpeedLoss,
                c.Input.LineId, c.Input.LineName, c.Input.DeviceId, c.Input.DeviceName ?? c.Input.LineName,
                c.Input.LineName, false, null, null, null, null, null, null, null, false, false,
                null, [], null, null, null, Math.Round(c.SpeedLostUnits, 6), c.IdealCycleSec))
            .ToList();
        var allSegments = downtimeSegments.Concat(speedSegments).ToList();

        var totalDownMs = downtimeSegments.Sum(s => s.DurationMs);
        var totalDownUnits = downtimeSegments.Sum(s => s.EstimatedLostUnits);
        var totalSpeedMs = speedSegments.Sum(s => s.DurationMs);
        var totalSpeedUnits = speedSegments.Sum(s => s.EstimatedLostUnits);
        var totalLossMs = totalDownMs + totalSpeedMs;
        var totalUnits = totalDownUnits + totalSpeedUnits;

        var breakdown = BuildBreakdown(allSegments, totalLossMs, totalUnits);
        var byKind = breakdown.GroupBy(r => r.LossKind).Select(g =>
        {
            var ms = g.Sum(r => r.DurationMs);
            var units = Math.Round(g.Sum(r => r.EstimatedLostUnits), 2);
            return new OeeLossKindRow(g.Key, ms, Math.Round(ms / 60000.0, 2), units, Pct(ms, totalLossMs), Pct(units, totalUnits),
                g.Sum(r => r.Count), g.OrderBy(r => r.Rank).ToList());
        }).OrderByDescending(x => x.EstimatedLostUnits).ThenByDescending(x => x.DurationMs).ThenBy(x => x.LossKind).ToList();
        var top3 = breakdown.Take(3).ToList();

        var microSegs = downtimeSegments.Where(s => s.IsMicroStop).ToList();
        var microMs = microSegs.Sum(s => s.DurationMs);
        var microUnits = Math.Round(microSegs.Sum(s => s.EstimatedLostUnits), 2);
        var micro = new OeeLossMicroStopSummary(th.MicroStopMaxSec * 1000, microSegs.Count, microMs,
            microSegs.Count > 0 ? Math.Round(microMs / (double)microSegs.Count, 1) : 0,
            microSegs.Count > 0 ? microSegs.Max(s => s.DurationMs) : 0, microUnits, Pct(microMs, totalLossMs),
            breakdown.Where(r => r.LossKind == OeeLossKind.MicroStop).OrderBy(r => r.Rank).ToList(),
            microSegs.OrderByDescending(s => s.From).ThenByDescending(s => s.DurationMs).Take(10).ToList());

        var lineById = calcs.ToDictionary(c => c.Input.LineId);
        var stations = BuildStations(allSegments, lineById, totalLossMs, totalUnits);
        var bottlenecks = stations.Take(Math.Min(5, stations.Count)).ToList();
        var devices = BuildDevices(allSegments, calcs, th, totalLossMs, totalUnits);

        var daily = BuildDaily(calcs, days, downtimeSegments, th, totalLossMs, totalUnits);
        var byShift = BuildShifts(calcs, downtimeSegments, totalLossMs, totalUnits);
        var timeBuckets = BuildTimeBuckets(calcs, timeWindows, downtimeSegments, totalLossMs);

        var agg = new Agg();
        long outsideMs = 0;
        foreach (var lc in calcs) { agg.Add(lc.Bucket); outsideMs += lc.OutsideMs; }
        var m = agg.Metrics(th);
        var metrics = new OeeLossMetrics(from, to, agg.PlannedMs, agg.RunMs, agg.DownMs, agg.PlannedDownMs, agg.FaultMs, agg.SetupMs,
            agg.ExcludedMs, outsideMs, agg.Good, agg.Reject, agg.Scrap, agg.Good + agg.Reject + agg.Scrap,
            m.Availability, m.Performance, m.PerformanceRaw, m.Quality, m.Oee, m.IdealCycleSec, agg.IdealSeconds, agg.Target,
            m.PerformanceOver100, m.PerformanceClamped, totalLossMs, totalDownMs, Math.Round(totalUnits, 2), totalSpeedMs,
            Math.Round(totalSpeedUnits, 2), microSegs.Count, microMs, Pct(totalLossMs, agg.PlannedMs));

        var referenced = downtimeSegments.SelectMany(s => s.EventIds).ToHashSet();
        var sourceEvents = traceEvents is null
            ? new List<OeeLossTraceEvent>()
            : referenced.Where(traceEvents.ContainsKey).Select(id => traceEvents[id]).OrderBy(e => e.StartTs).ThenBy(e => e.Id).ToList();

        var lineSummaries = calcs.Select(c =>
        {
            var b = c.Bucket;
            return new OeeLossLineSummary(c.Input.LineId, c.Input.LineName, c.Input.AreaId, c.Input.DeviceId,
                c.Input.DeviceName ?? c.Input.LineName, c.Input.ProductId, b.PlannedMs, b.RunMs, b.DownMs,
                b.Good, b.Reject, b.Scrap, b.Good + b.Reject + b.Scrap, b.Oee, c.IdealCycleSec,
                c.LossMs, Math.Round(c.LostUnits, 6), c.SpeedLossMs, Math.Round(c.SpeedLostUnits, 6),
                Math.Round(c.LostUnits + c.SpeedLostUnits, 6));
        }).ToList();

        return new OeeLossReport(from, to, asOf, metrics, th, byKind, breakdown, top3, micro, stations, bottlenecks, devices,
            byShift, daily, timeBuckets, timeBucketGranularity, downtimeSegments, sourceEvents, gaps, null, from, false)
        {
            SpeedSegments = speedSegments,
            Lines = lineSummaries
        };
    }

    private static List<OeeLossBreakdownRow> BuildBreakdown(IEnumerable<OeeLossSegment> segments, long totalLossMs, double totalUnits)
    {
        var groups = new Dictionary<string, List<OeeLossSegment>>(StringComparer.Ordinal);
        foreach (var s in segments)
        {
            var key = s.LossKind == OeeLossKind.SpeedLoss
                ? "SpeedLoss"
                : $"{s.LossKind}:{s.ReasonId?.ToString(CultureInfo.InvariantCulture) ?? s.ReasonCode ?? s.ReasonName ?? "-"}";
            if (!groups.TryGetValue(key, out var list)) { list = []; groups[key] = list; }
            list.Add(s);
        }
        var rows = groups.Select(kv =>
        {
            var list = kv.Value;
            var first = list[0];
            var ms = list.Sum(x => x.DurationMs);
            var units = Math.Round(list.Sum(x => x.EstimatedLostUnits), 2);
            var sourceKinds = list.Select(x => x.SourceKind).Distinct().ToList();
            return new OeeLossBreakdownRow(0, kv.Key, first.LossKind, first.ReasonId, first.ReasonCode, first.ReasonName,
                ms, Math.Round(ms / 60000.0, 2), units, Pct(ms, totalLossMs), Pct(units, totalUnits), list.Count,
                first.LossKind == OeeLossKind.MicroStop || list.Any(x => x.IsMicroStop),
                list.Select(x => x.Station).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList(),
                list.Select(x => x.LineId).Distinct().OrderBy(x => x).ToList(),
                list.SelectMany(x => x.EventIds).Distinct().OrderBy(x => x).ToList(),
                sourceKinds.Count == 1 ? sourceKinds[0] : null);
        }).OrderByDescending(r => r.EstimatedLostUnits).ThenByDescending(r => r.DurationMs).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
        return rows.Select((r, i) => r with { Rank = i + 1 }).ToList();
    }

    private static List<OeeLossStationRow> BuildStations(IReadOnlyList<OeeLossSegment> segments, IReadOnlyDictionary<int, LineCalc> lineById,
        long totalLossMs, double totalUnits)
    {
        var rows = segments.GroupBy(s => (s.LineId, s.Station)).Select(g =>
        {
            var list = g.ToList();
            var first = list[0];
            var ms = list.Sum(x => x.DurationMs);
            var units = Math.Round(list.Sum(x => x.EstimatedLostUnits), 2);
            var micro = list.Where(x => x.IsMicroStop).ToList();
            var top = list.GroupBy(x => x.LossKind).OrderByDescending(x => x.Sum(y => y.DurationMs)).ThenBy(x => x.Key).First();
            // 原因名：同一工站内按时长排第一的停机原因。
            var reasonTop = list.Where(x => x.LossKind != OeeLossKind.SpeedLoss)
                .GroupBy(x => x.ReasonId?.ToString(CultureInfo.InvariantCulture) ?? x.ReasonCode ?? x.ReasonName ?? x.LossKind.ToString())
                .OrderByDescending(x => x.Sum(y => y.DurationMs)).ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault();
            var lineOee = lineById.TryGetValue(first.LineId, out var lc) ? lc.Bucket.Oee : null;
            var topReasonRow = reasonTop?.First();
            return new OeeLossStationRow(0, first.Station, first.LineId, first.LineName, first.DeviceId, first.DeviceName,
                ms, Math.Round(ms / 60000.0, 2), units, Pct(ms, totalLossMs), Pct(units, totalUnits),
                list.Count(x => x.LossKind != OeeLossKind.SpeedLoss), micro.Count, micro.Sum(x => x.DurationMs),
                list.Any(x => x.StationAttributed), top.Key, topReasonRow?.ReasonName ?? topReasonRow?.ReasonCode,
                reasonTop?.Sum(y => y.DurationMs) ?? 0, lineOee, false, "estimated_lost_units");
        }).OrderByDescending(r => r.EstimatedLostUnits).ThenByDescending(r => r.DurationMs).ThenBy(r => r.LineId).ThenBy(r => r.Station, StringComparer.Ordinal).ToList();
        return rows.Select((r, i) => r with { Rank = i + 1, IsBottleneck = i == 0 }).ToList();
    }

    private static List<OeeLossDeviceRow> BuildDevices(IReadOnlyList<OeeLossSegment> segments, IReadOnlyList<LineCalc> calcs, OeeThresholds th,
        long totalLossMs, double totalUnits)
    {
        var rows = segments.GroupBy(s => s.DeviceId is int id ? $"d:{id}" : $"n:{s.DeviceName}").Select(g =>
        {
            var list = g.ToList();
            var first = list[0];
            var lineIds = list.Select(x => x.LineId).Distinct().OrderBy(x => x).ToList();
            var lineNames = calcs.Where(c => lineIds.Contains(c.Input.LineId)).Select(c => c.Input.LineName).Distinct().ToList();
            var ms = list.Sum(x => x.DurationMs);
            var units = Math.Round(list.Sum(x => x.EstimatedLostUnits), 2);
            var micro = list.Where(x => x.IsMicroStop).ToList();
            var top = list.GroupBy(x => x.LossKind).OrderByDescending(x => x.Sum(y => y.DurationMs)).ThenBy(x => x.Key).First();
            var agg = new Agg();
            foreach (var lc in calcs.Where(c => lineIds.Contains(c.Input.LineId))) agg.Add(lc.Bucket);
            var m = agg.Metrics(th);
            return new OeeLossDeviceRow(0, first.DeviceId, first.DeviceName ?? first.LineName, lineIds, lineNames,
                ms, Math.Round(ms / 60000.0, 2), units, Pct(ms, totalLossMs), Pct(units, totalUnits),
                micro.Count, micro.Sum(x => x.DurationMs), top.Key, m.Oee, agg.PlannedMs, agg.RunMs, agg.DownMs, agg.Good, agg.Good + agg.Reject + agg.Scrap);
        }).OrderByDescending(r => r.EstimatedLostUnits).ThenByDescending(r => r.DurationMs).ThenBy(r => r.DeviceName, StringComparer.Ordinal).ToList();
        return rows.Select((r, i) => r with { Rank = i + 1 }).ToList();
    }

    private static OeeLossSegment SpeedSegment(long from, long to, long ms, double units, string? day) =>
        new(from, to, ms, OeeLossKind.SpeedLoss, OeeLossKind.SpeedLoss, 0, "", null, null, "", false,
            null, null, day, null, null, null, null, false, false, null, [], null, null, null, units, 0);

    private static List<(long Ms, double Units)> AllocateSpeed(long totalMs, double totalUnits, IReadOnlyList<long> weights)
    {
        var result = new List<(long Ms, double Units)>();
        for (var i = 0; i < weights.Count; i++) result.Add((0L, 0d));
        if (weights.Count == 0) return result;
        long weightSum = weights.Sum();
        if (weightSum <= 0) { result[0] = (totalMs, totalUnits); return result; }
        long assignedMs = 0;
        double assignedUnits = 0;
        var last = -1;
        for (var i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            last = i;
            var share = weights[i] / (double)weightSum;
            var ms = (long)Math.Round(totalMs * share, MidpointRounding.AwayFromZero);
            var units = totalUnits * share;
            result[i] = (ms, units);
            assignedMs += ms;
            assignedUnits += units;
        }
        if (last >= 0) result[last] = (result[last].Ms + (totalMs - assignedMs), result[last].Units + (totalUnits - assignedUnits));
        return result;
    }

    private static List<OeeLossDailyBucket> BuildDaily(IReadOnlyList<LineCalc> calcs, IReadOnlyList<OeeLossDayWindow> days,
        IReadOnlyList<OeeLossSegment> downtimeSegments, OeeThresholds th, long totalLossMs, double totalUnits)
    {
        var speedByDay = new Dictionary<string, (long Ms, double Units)>();
        foreach (var lc in calcs)
        {
            if (lc.SpeedLossMs <= 0) continue;
            var weights = days.Select(d => lc.DayBuckets.TryGetValue(d.Label, out var r) ? r.RunMs : 0L).ToList();
            var alloc = AllocateSpeed(lc.SpeedLossMs, lc.SpeedLostUnits, weights);
            for (var i = 0; i < days.Count; i++)
            {
                if (alloc[i].Ms <= 0 && alloc[i].Units <= 0) continue;
                var cur = speedByDay.GetValueOrDefault(days[i].Label);
                speedByDay[days[i].Label] = (cur.Ms + alloc[i].Ms, cur.Units + alloc[i].Units);
            }
        }
        var result = new List<OeeLossDailyBucket>();
        foreach (var day in days.OrderBy(d => d.StartTs))
        {
            var segs = downtimeSegments.Where(s => s.Day == day.Label).ToList();
            var temp = new List<OeeLossSegment>(segs);
            var sp = speedByDay.GetValueOrDefault(day.Label);
            if (sp.Ms > 0 || sp.Units > 0)
                temp.Add(SpeedSegment(day.StartTs, day.EndTs, sp.Ms, sp.Units, day.Label));
            var dayMs = temp.Sum(s => s.DurationMs);
            var dayUnits = temp.Sum(s => s.EstimatedLostUnits);
            var breakdown = BuildBreakdown(temp, dayMs, dayUnits);
            var ranking = breakdown.Select(r => new OeeLossDailyRankRow(r.Rank, r.LossKind, r.ReasonId, r.ReasonCode, r.ReasonName,
                r.DurationMs, r.Minutes, r.EstimatedLostUnits, r.Percent, r.LostUnitsPercent)).ToList();
            var agg = new Agg();
            foreach (var lc in calcs)
                if (lc.DayBuckets.TryGetValue(day.Label, out var row)) agg.Add(row);
            var m = agg.Metrics(th);
            result.Add(new OeeLossDailyBucket(day.Label, day.StartTs, day.EndTs, dayMs, Math.Round(dayUnits, 2), m.Oee,
                ranking.Count > 0 ? ranking[0].LossKind : null, ranking));
        }
        // 只保留范围内出现损失或参与排名计算的自然日；全 0 的日子也保留，便于看出跨天趋势。
        return result;
    }

    private static List<OeeLossShiftRow> BuildShifts(IReadOnlyList<LineCalc> calcs, IReadOnlyList<OeeLossSegment> downtimeSegments,
        long totalLossMs, double totalUnits)
    {
        var byKey = new Dictionary<(int? ShiftId, string? ShiftName), List<OeeLossSegment>>();
        foreach (var seg in downtimeSegments)
        {
            var key = (seg.ShiftId, seg.ShiftName);
            if (!byKey.TryGetValue(key, out var list)) { list = []; byKey[key] = list; }
            list.Add(seg);
        }
        var speedByShift = new Dictionary<(int? ShiftId, string? ShiftName), (long Ms, double Units)>();
        foreach (var lc in calcs)
        {
            if (lc.SpeedLossMs <= 0) continue;
            var keys = lc.ShiftAggs.Keys.ToList();
            var weights = keys.Select(k => lc.ShiftAggs[k].RunMs).ToList();
            var alloc = AllocateSpeed(lc.SpeedLossMs, lc.SpeedLostUnits, weights);
            for (var i = 0; i < keys.Count; i++)
            {
                if (alloc[i].Ms <= 0 && alloc[i].Units <= 0) continue;
                var cur = speedByShift.GetValueOrDefault(keys[i]);
                speedByShift[keys[i]] = (cur.Ms + alloc[i].Ms, cur.Units + alloc[i].Units);
            }
            }
        var allKeys = byKey.Keys.Concat(speedByShift.Keys).Distinct().ToList();
        var rows = new List<OeeLossShiftRow>();
        foreach (var key in allKeys)
        {
            var segs = byKey.GetValueOrDefault(key) ?? [];
            var sp = speedByShift.GetValueOrDefault(key);
            var ms = segs.Sum(s => s.DurationMs) + sp.Ms;
            var units = segs.Sum(s => s.EstimatedLostUnits) + sp.Units;
            if (ms <= 0 && units <= 0) continue;
            var slices = segs.GroupBy(s => s.LossKind).Select(g => (Kind: g.Key, Ms: g.Sum(x => x.DurationMs), Units: g.Sum(x => x.EstimatedLostUnits), Count: g.Count())).ToList();
            if (sp.Ms > 0 || sp.Units > 0) slices.Add((OeeLossKind.SpeedLoss, sp.Ms, sp.Units, 1));
            var byKind = slices.Select(s => new OeeLossKindSlice(s.Kind, s.Ms, Math.Round(s.Units, 2), Pct(s.Ms, ms), s.Count))
                .OrderByDescending(x => x.DurationMs).ThenBy(x => x.LossKind).ToList();
            var micro = segs.Where(s => s.IsMicroStop).ToList();
            rows.Add(new OeeLossShiftRow(key.ShiftId, key.ShiftName ?? "", ms, Math.Round(units, 2), Pct(ms, totalLossMs), Pct(units, totalUnits),
                micro.Count, micro.Sum(s => s.DurationMs), byKind));
        }
        return rows.OrderBy(r => r.ShiftId ?? int.MaxValue).ThenBy(r => r.ShiftName, StringComparer.Ordinal).ToList();
    }

    private static List<OeeLossTimeBucketRow> BuildTimeBuckets(IReadOnlyList<LineCalc> calcs, IReadOnlyList<OeeLossTimeWindow> windows,
        IReadOnlyList<OeeLossSegment> downtimeSegments, long totalLossMs)
    {
        var speedByWindow = new List<(long Ms, double Units)>[windows.Count];
        for (var i = 0; i < windows.Count; i++) speedByWindow[i] = [];
        foreach (var lc in calcs)
        {
            if (lc.SpeedLossMs <= 0) continue;
            var weights = Enumerable.Range(0, windows.Count)
                .Select(i => i < lc.TimeBucketRows.Count ? lc.TimeBucketRows[i].RunMs : 0L).ToList();
            var alloc = AllocateSpeed(lc.SpeedLossMs, lc.SpeedLostUnits, weights);
            for (var i = 0; i < windows.Count; i++) speedByWindow[i].Add(alloc[i]);
        }
        var result = new List<OeeLossTimeBucketRow>(windows.Count);
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            long ms = 0;
            double units = 0;
            var microCount = 0;
            var kindMap = new Dictionary<OeeLossKind, (long Ms, double Units, int Count)>();
            void AddKind(OeeLossKind kind, long addMs, double addUnits, int addCount)
            {
                var cur = kindMap.GetValueOrDefault(kind);
                kindMap[kind] = (cur.Ms + addMs, cur.Units + addUnits, cur.Count + addCount);
            }
            foreach (var seg in downtimeSegments)
            {
                var a = Math.Max(seg.From, w.StartTs);
                var b = Math.Min(seg.To, w.EndTs);
                if (b <= a) continue;
                var ov = b - a;
                var ovUnits = seg.DurationMs > 0 ? seg.EstimatedLostUnits * ov / seg.DurationMs : 0;
                ms += ov; units += ovUnits;
                if (seg.IsMicroStop) microCount++;
                AddKind(seg.LossKind, ov, ovUnits, 1);
            }
            foreach (var sp in speedByWindow[i])
            {
                ms += sp.Ms; units += sp.Units;
                if (sp.Ms > 0) AddKind(OeeLossKind.SpeedLoss, sp.Ms, sp.Units, 1);
            }
            var slices = kindMap.Select(kv => new OeeLossKindSlice(kv.Key, kv.Value.Ms, Math.Round(kv.Value.Units, 2), Pct(kv.Value.Ms, ms), kv.Value.Count))
                .OrderByDescending(x => x.DurationMs).ThenBy(x => x.LossKind).ToList();
            result.Add(new OeeLossTimeBucketRow(w.StartTs, w.EndTs, w.Label, ms, Math.Round(units, 2), Pct(ms, totalLossMs),
                microCount, slices.Count > 0 ? slices[0].LossKind : null, slices));
        }
        return result;
    }

    public static OeeLossComparison Compare(OeeLossReport baseline, OeeLossReport current)
    {
        static OeeLossPeriodSummary Summary(OeeLossReport r)
        {
            var m = r.Metrics;
            var hours = (r.To - r.From) / 3600000.0;
            var days = Math.Max(hours / 24.0, 1e-9);
            return new OeeLossPeriodSummary(r.From, r.To, Math.Round(hours, 2), m.LossMs, m.EstimatedLostUnits,
                Math.Round(m.EstimatedLostUnits / days, 2), m.Oee, m.MicroStopCount, m.MicroStopMs, m.SpeedLossMs, m.SpeedLostUnits,
                m.PlannedMs, m.RunMs, m.Total);
        }
        var b = Summary(baseline);
        var c = Summary(current);
        var lossDelta = c.LossMs - b.LossMs;
        var unitsDelta = Math.Round(c.LostUnits - b.LostUnits, 2);
        double? Change(double baseVal, double curVal) => baseVal > 0 ? Math.Round((curVal - baseVal) * 100.0 / baseVal, 2)
            : Math.Abs(curVal) < 1e-9 ? 0 : null;

        List<OeeLossComparisonRow> BuildRows(IReadOnlyList<OeeLossBreakdownRow> bl, IReadOnlyList<OeeLossBreakdownRow> cl)
        {
            var bMap = bl.ToDictionary(x => x.Key, StringComparer.Ordinal);
            var cMap = cl.ToDictionary(x => x.Key, StringComparer.Ordinal);
            var keys = bMap.Keys.Concat(cMap.Keys).Distinct().ToList();
            return keys.Select(key =>
            {
                bMap.TryGetValue(key, out var br);
                cMap.TryGetValue(key, out var cr);
                var rep = cr ?? br!;
                var bMs = br?.DurationMs ?? 0;
                var cMs = cr?.DurationMs ?? 0;
                var bUnits = br?.EstimatedLostUnits ?? 0;
                var cUnits = cr?.EstimatedLostUnits ?? 0;
                var dMs = cMs - bMs;
                var dUnits = Math.Round(cUnits - bUnits, 2);
                var improved = dUnits < 0 || (Math.Abs(dUnits) < 1e-9 && dMs < 0);
                var status = bUnits <= 0 && cUnits > 0 ? "new"
                    : cUnits <= 0 && bUnits > 0 ? "removed"
                    : dUnits < 0 || (Math.Abs(dUnits) < 1e-9 && dMs < 0) ? "improved"
                    : dUnits > 0 || Math.Abs(dUnits) < 1e-9 && dMs > 0 ? "worsened" : "unchanged";
                double? changePct = bUnits > 0 ? Math.Round((cUnits - bUnits) * 100.0 / bUnits, 2)
                    : cUnits > 0 ? null
                    : bMs > 0 ? Math.Round(dMs * 100.0 / bMs, 2) : 0;
                return new OeeLossComparisonRow(key, rep.LossKind, rep.ReasonId, rep.ReasonCode, rep.ReasonName,
                    bMs, cMs, dMs, Math.Round(bUnits, 2), Math.Round(cUnits, 2), dUnits, changePct, status, improved);
            }).OrderByDescending(r => Math.Abs(r.DeltaLostUnits)).ThenByDescending(r => r.CurrentLostUnits).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
        }

        var rows = BuildRows(baseline.Breakdown, current.Breakdown);
        var byKind = BuildRows(
            baseline.ByKind.Select(k => new OeeLossBreakdownRow(0, k.LossKind.ToString(), k.LossKind, null, null, null, k.DurationMs, k.Minutes, k.EstimatedLostUnits, k.Percent, k.LostUnitsPercent, k.Count, k.LossKind == OeeLossKind.MicroStop, [], [], [])).ToList(),
            current.ByKind.Select(k => new OeeLossBreakdownRow(0, k.LossKind.ToString(), k.LossKind, null, null, null, k.DurationMs, k.Minutes, k.EstimatedLostUnits, k.Percent, k.LostUnitsPercent, k.Count, k.LossKind == OeeLossKind.MicroStop, [], [], [])).ToList());
        var perDayChange = b.LostUnitsPerDay > 0 ? Math.Round((c.LostUnitsPerDay - b.LostUnitsPerDay) * 100.0 / b.LostUnitsPerDay, 2)
            : Math.Abs(c.LostUnitsPerDay) < 1e-9 ? 0 : (double?)null;
        var oeeDelta = b.Oee is double bo && c.Oee is double co ? Math.Round(co - bo, 6) : (double?)null;
        var improvedAll = c.LostUnits < b.LostUnits - 1e-9
            || (Math.Abs(c.LostUnits - b.LostUnits) <= 1e-9 && oeeDelta is > 0);
        return new OeeLossComparison(b, c, lossDelta, unitsDelta, Change(b.LostUnits, c.LostUnits), perDayChange,
            c.MicroStopCount - b.MicroStopCount, c.MicroStopMs - b.MicroStopMs, oeeDelta, improvedAll, rows, byKind);
    }
}