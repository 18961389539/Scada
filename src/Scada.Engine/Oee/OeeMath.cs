using System.Globalization;

namespace Scada.Engine.Oee;

// OEE 纯计算：输入时间切片（状态区间、产量、班次/计划），输出 A/P/Q/OEE、MTBF/MTTR、停机帕累托等。
// 不访问数据库，便于用构造序列单测；查询、区域过滤、预聚合由 OeeService / OeeRollupService 负责。

public enum OeeStateKind { Running, Stopped, Fault, Setup, PlannedDown, OutsideShift, Unknown }

// EventId/Source/Note/EventIds 记录区间来源的原始停机事件，供损失分析追溯到原始事件；
// 重叠区间经 ResolveOverlaps 归一化后，EventIds 保留全部贡献事件，PrimaryEventId 是赢得该段时间的事件。
public sealed record OeeInterval(long StartTs, long EndTs, OeeStateKind Kind, int? ReasonId = null, string? ReasonCode = null, string? ReasonName = null, bool IsPlanned = false, string? RawCode = null,
    long? EventId = null, string? Source = null, string? Note = null, IReadOnlyList<long>? EventIds = null);
public sealed record OeeCountSlice(long StartTs, long EndTs, double Good, double Reject, double Scrap, double IdealCycleSec, double TargetPerHour, int? ProductId = null, string? ProductName = null);
public sealed record OeeShiftWindow(long StartTs, long EndTs, int ShiftId, string ShiftName);

// IsOther：前 N 项之外的原因合并成的一行，保证占比合计 100%。
public sealed record OeeDowntimeItem(int? ReasonId, string Code, string Name, string Category, bool IsPlanned, long Ms, double Hours, int Count, double Percent, double CumulativePercent, bool IsOther = false);
public sealed record OeeFaultItem(long StartTs, long EndTs, long Ms, int? ReasonId, string? ReasonName);

// 数据不完整：把「哪条线、哪个指标、哪段时间、为什么不可信」显式交回界面，
// 避免用户在指标旁边看到数字却没意识到它是估算或漏计。
public sealed record OeeDataGap(int? LineId, string? LineName, string Metric, long From, long To, string Reason);

public sealed record OeeBreakdownRow(
    long From, long To, string Label, int? LineId, string? LineName, int? ProductId, string? ProductName, int? ShiftId, string? ShiftName,
    long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs,
    double Good, double Reject, double Scrap, double Total,
    double? Availability, double? Performance, double? Quality, double? Oee,
    double? IdealCycleSec, double Target, double? MtbfHours, double? MttrHours, int FaultCount,
    bool PerformanceOver100,
    // PerformanceRaw：封顶前的原始表现率，便于「封顶 100% 但实际 118%」这类情况同屏解释。
    // IdealSeconds：Σ(产量 × 各自理想节拍)，性能率的分子；产品换型时不能用一个平均节拍乘总产量。
    // RunTimeUnattributed：该行所在产线同班生产了多个产品，运行时间无法按产品拆分，OEE 仅供参考。
    // ExcludedMs：未映射状态/断线等被排除的时长，已从计划时间分母中扣除。
    double? PerformanceRaw = null, double IdealSeconds = 0, bool RunTimeUnattributed = false, long ExcludedMs = 0);

public sealed record OeeKpiResult(
    long From, long To, long AsOf, double Hours,
    long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs, long OutsideMs,
    double Good, double Reject, double Scrap, double Total,
    double? Availability, double? Performance, double? Quality, double? Oee,
    double? IdealCycleSec, double Target, double? ProductionVsTargetPercent,
    double? ScrapRate,
    double? MtbfHours, double? MttrHours, int FaultCount,
    bool PerformanceOver100, bool PerformanceClamped,
    IReadOnlyList<OeeDowntimeItem> DowntimePareto,
    IReadOnlyList<OeeFaultItem> Faults,
    IReadOnlyList<OeeBreakdownRow> ByShift,
    IReadOnlyList<OeeBreakdownRow> ByProduct,
    IReadOnlyList<OeeBreakdownRow> ByDay,
    double IdealSeconds = 0, double? PerformanceRaw = null,
    // DowntimePareto：默认只列影响 OEE 的损失（不含计划停机）；DowntimeParetoAll 是含计划停机的完整排行。
    IReadOnlyList<OeeDowntimeItem>? DowntimeParetoAll = null,
    IReadOnlyList<OeeDataGap>? DataGaps = null,
    // ExcludedMs：未映射状态/断线等被排除的时长，不计入可用率分母。
    long ExcludedMs = 0);

public sealed class OeeThresholds
{
    // 性能 >100% 时一律标 PerformanceOver100；ClampPerformance=true 另外把值封顶 1.0 并标 PerformanceClamped（两个标志可同时为真）。
    public bool ClampPerformance { get; set; } = true;
    public double TargetAvailability { get; set; } = 0.90;
    public double TargetPerformance { get; set; } = 0.95;
    public double TargetQuality { get; set; } = 0.99;
    public double TargetOee { get; set; } = 0.85;
    public int TopN { get; set; } = 10;
    // 微停判定阈值：不超过该时长的非计划、非换型停机计为微停（默认 2 分钟）。
    public int MicroStopMaxSec { get; set; } = 120;

    public OeeThresholds Clone() => (OeeThresholds)MemberwiseClone();

    public string? Validate()
    {
        if (TargetAvailability is < 0 or > 1 || TargetPerformance is < 0 or > 1 || TargetQuality is < 0 or > 1 || TargetOee is < 0 or > 1)
            return "OEE 目标须为 0～1";
        if (TopN is < 1 or > 100) return "Top N 须为 1～100";
        if (MicroStopMaxSec is < 1 or > 3600) return "微停阈值须为 1～3600 秒";
        return null;
    }
}

public static class OeeMath
{
    public const long MinuteMs = 60_000L, HourMs = 3_600_000L, DayMs = 86_400_000L;

    public static double IdealCycleFromRate(double unitsPerHour) => unitsPerHour > 0 ? 3600.0 / unitsPerHour : 0;

    public static double EffectiveIdealCycleSec(double? ratedUnitsPerHour, double idealCycleSec) =>
        ratedUnitsPerHour is > 0 ? IdealCycleFromRate(ratedUnitsPerHour.Value) : Math.Max(0, idealCycleSec);

    // 半开区间 [from,to) 上按班次窗口计算计划生产时间；班次外记为 Outside。
    public static List<(long Start, long End, bool InShift, int? ShiftId, string? ShiftName)> PlannedSegments(
        long from, long to, IReadOnlyList<OeeShiftWindow> shifts)
    {
        var cuts = new SortedSet<long> { from, to };
        foreach (var s in shifts) { if (s.StartTs > from && s.StartTs < to) cuts.Add(s.StartTs); if (s.EndTs > from && s.EndTs < to) cuts.Add(s.EndTs); }
        var list = cuts.ToList();
        var result = new List<(long, long, bool, int?, string?)>();
        for (var i = 0; i < list.Count - 1; i++)
        {
            var a = list[i]; var b = list[i + 1];
            var hit = shifts.FirstOrDefault(s => s.StartTs <= a && s.EndTs > a);
            result.Add((a, b, hit is not null, hit?.ShiftId, hit?.ShiftName));
        }
        return result;
    }

    // 将状态区间裁剪到 [from,to)；不做班次叠加，也不改写 Kind（计划停机由 OeeService 生成区间时标记）。
    public static List<OeeInterval> ClipIntervals(IReadOnlyList<OeeInterval> intervals, long from, long to)
    {
        var result = new List<OeeInterval>();
        foreach (var x in intervals.OrderBy(i => i.StartTs))
        {
            var a = Math.Max(x.StartTs, from); var b = Math.Min(x.EndTs, to);
            if (b > a) result.Add(x with { StartTs = a, EndTs = b });
        }
        return result;
    }

    // 状态优先级：排除/未知 > 计划停机 > 故障 > 换型 > 停机 > 运行。
    private static int KindPriority(OeeStateKind kind) => kind switch
    {
        OeeStateKind.Unknown => 100,
        OeeStateKind.PlannedDown => 80,
        OeeStateKind.Fault => 70,
        OeeStateKind.Setup => 60,
        OeeStateKind.Stopped => 50,
        OeeStateKind.Running => 0,
        _ => -1
    };

    // 重叠停机归一化：按所有边界切段，每段由优先级最高（同级取更早开始、更长、再按事件号）的区间胜出，
    // 相邻同来源段合并并汇总 EventIds。用于保证重叠停机不重复累计，同时保留原始事件追溯链。
    public static List<OeeInterval> ResolveOverlaps(long from, long to, IEnumerable<OeeInterval> intervals)
    {
        var clipped = ClipIntervals(intervals as IReadOnlyList<OeeInterval> ?? intervals.ToList(), from, to);
        if (clipped.Count == 0) return [];
        var points = new SortedSet<long> { from, to };
        foreach (var iv in clipped) { points.Add(iv.StartTs); points.Add(iv.EndTs); }
        var cuts = points.ToList();
        var sorted = clipped.OrderBy(i => i.StartTs).ThenBy(i => i.EndTs).ThenBy(i => i.EventId ?? long.MaxValue).ToList();
        var active = new List<OeeInterval>();
        var result = new List<OeeInterval>();
        var next = 0;
        for (var i = 0; i < cuts.Count - 1; i++)
        {
            var a = cuts[i]; var b = cuts[i + 1];
            if (b <= a) continue;
            while (next < sorted.Count && sorted[next].StartTs <= a) active.Add(sorted[next++]);
            active.RemoveAll(iv => iv.EndTs <= a);
            if (active.Count == 0) continue;
            OeeInterval? winner = null;
            var winPrio = int.MinValue;
            foreach (var iv in active)
            {
                var p = KindPriority(iv.Kind);
                if (winner is null || p > winPrio || (p == winPrio && BetterInterval(iv, winner)))
                {
                    winner = iv; winPrio = p;
                }
            }
            if (winner is null) continue;
            var ids = active.Where(iv => iv.EventId is not null).SelectMany(iv => iv.EventIds is { Count: > 0 } ? iv.EventIds : [iv.EventId!.Value])
                .Distinct().OrderBy(x => x).ToList();
            IReadOnlyList<long>? eventIds = ids.Count > 0 ? ids : null;
            if (result.Count > 0)
            {
                var last = result[^1];
                if (last.EndTs == a && SameAttribution(last, winner))
                {
                    var mergedIds = (last.EventIds ?? []).Concat(eventIds ?? []).Distinct().OrderBy(x => x).ToList();
                    result[^1] = last with { EndTs = b, EventIds = mergedIds.Count > 0 ? mergedIds : null };
                    continue;
                }
            }
            result.Add(winner with { StartTs = a, EndTs = b, EventIds = eventIds });
        }
        return result;
    }

    private static bool BetterInterval(OeeInterval x, OeeInterval y)
    {
        if (x.StartTs != y.StartTs) return x.StartTs < y.StartTs;
        if (x.EndTs != y.EndTs) return x.EndTs > y.EndTs;
        var xe = x.EventId ?? long.MaxValue; var ye = y.EventId ?? long.MaxValue;
        if (xe != ye) return xe < ye;
        return (x.ReasonId ?? int.MaxValue) < (y.ReasonId ?? int.MaxValue);
    }

    private static bool SameAttribution(OeeInterval x, OeeInterval y) =>
        x.Kind == y.Kind && x.ReasonId == y.ReasonId && x.ReasonCode == y.ReasonCode && x.ReasonName == y.ReasonName
        && x.IsPlanned == y.IsPlanned && x.RawCode == y.RawCode && x.EventId == y.EventId && x.Source == y.Source && x.Note == y.Note;

    // 班次窗口内覆盖的毫秒数。planned 已是互不重叠的分区，只累加 InShift 段。
    private static long InShiftCoverage(long from, long to, IReadOnlyList<(long Start, long End, bool InShift, int? ShiftId, string? ShiftName)> planned)
    {
        long covered = 0;
        foreach (var p in planned)
        {
            if (!p.InShift) continue;
            var a = Math.Max(from, p.Start); var b = Math.Min(to, p.End);
            if (b > a) covered += b - a;
        }
        return covered;
    }

    // 产量切片有多少落在班次窗口之外（这些产量不计入 A/P/Q）。用于提示「班次外产量」，避免产量与运行时间对不上账。
    public static double CountsOutsideShift(
        IReadOnlyList<OeeCountSlice> counts, long from, long to,
        IReadOnlyList<(long Start, long End, bool InShift, int? ShiftId, string? ShiftName)> planned)
    {
        double outside = 0;
        foreach (var c in counts)
        {
            var qty = c.Good + c.Reject + c.Scrap;
            if (qty <= 0) continue;
            var cFrom = Math.Max(c.StartTs, from); var cTo = Math.Min(c.EndTs, to);
            if (cTo <= cFrom) { outside += qty; continue; }
            var span = (double)Math.Max(1, c.EndTs - c.StartTs);
            var covered = InShiftCoverage(cFrom, cTo, planned);
            if (covered < span) outside += qty * (1 - covered / span);
        }
        return outside;
    }

    public static OeeBreakdownRow ComputeBucket(
        long from, long to, string label,
        IReadOnlyList<OeeInterval> intervals, IReadOnlyList<OeeCountSlice> counts,
        IReadOnlyList<(long Start, long End, bool InShift, int? ShiftId, string? ShiftName)> planned,
        OeeThresholds th,
        int? lineId = null, string? lineName = null, int? productId = null, string? productName = null,
        int? shiftId = null, string? shiftName = null, bool runTimeUnattributed = false)
    {
        long plannedMs = 0, runMs = 0, downMs = 0, plannedDownMs = 0, faultMs = 0, setupMs = 0, excludedMs = 0;
        var faults = new List<OeeFaultItem>();
        var inShift = planned.Where(p => p.InShift).ToList();

        // 计划时间：班次内时长 − 计划停机（与班次重叠部分）。
        foreach (var p in inShift)
            plannedMs += Math.Max(0, Math.Min(p.End, to) - Math.Max(p.Start, from));

        foreach (var iv in ClipIntervals(intervals, from, to))
        {
            // 只统计落在班次内的时间（班次外不计入 A/P 的运行/停机）。
            foreach (var p in inShift)
            {
                var a = Math.Max(iv.StartTs, Math.Max(p.Start, from));
                var b = Math.Min(iv.EndTs, Math.Min(p.End, to));
                if (b <= a) continue;
                var ms = b - a;
                switch (iv.Kind)
                {
                    case OeeStateKind.Running: runMs += ms; break;
                    case OeeStateKind.PlannedDown: plannedDownMs += ms; break;
                    case OeeStateKind.Fault:
                        faultMs += ms; downMs += ms;
                        faults.Add(new OeeFaultItem(a, b, ms, iv.ReasonId, iv.ReasonName));
                        break;
                    case OeeStateKind.Setup: setupMs += ms; downMs += ms; break;
                    case OeeStateKind.Stopped: downMs += ms; break;
                    case OeeStateKind.Unknown: excludedMs += ms; break;
                }
            }
        }
        // 未知/断线时长从计划时间分母中扣除（排除时长），不混入停机也不混入运行。
        plannedMs = Math.Max(0, plannedMs - plannedDownMs - excludedMs);

        double good = 0, reject = 0, scrap = 0, idealSeconds = 0, idealWeighted = 0, idealWeight = 0, target = 0;
        // 产量与运行时间、目标产量取同一个窗口：切片只按落在班次内的比例计入，班次外的产量不算（另有数据完整性提示）。
        foreach (var c in counts)
        {
            var cFrom = Math.Max(c.StartTs, from); var cTo = Math.Min(c.EndTs, to);
            if (cTo <= cFrom) continue;
            var span = (double)Math.Max(1, c.EndTs - c.StartTs);
            var covered = InShiftCoverage(cFrom, cTo, planned);
            if (covered <= 0) continue;
            var frac = covered / span;
            good += c.Good * frac; reject += c.Reject * frac; scrap += c.Scrap * frac;
            var qty = c.Good + c.Reject + c.Scrap;
            if (c.IdealCycleSec > 0)
            {
                // 性能分子按「各产品产量 × 各自理想节拍」累加，而不是先平均节拍再乘总产量。
                idealSeconds += c.IdealCycleSec * qty * frac;
                idealWeighted += c.IdealCycleSec * covered; idealWeight += covered;
            }
            if (c.TargetPerHour > 0) target += c.TargetPerHour * (covered / (double)HourMs);
        }
        var total = good + reject + scrap;
        var ideal = idealWeight > 0 ? idealWeighted / idealWeight : 0;

        var avail = plannedMs > 0 ? runMs / (double)plannedMs : (double?)null;
        double? perf = null, perfRaw = null; var over = false; var clamped = false;
        if (runMs > 0 && idealSeconds > 0 && total > 0)
        {
            perfRaw = idealSeconds / (runMs / 1000.0);
            perf = perfRaw;
            if (perf > 1)
            {
                over = true;
                if (th.ClampPerformance) { perf = 1; clamped = true; }
            }
        }
        else if (runMs > 0 && total == 0) perf = 0;
        var quality = total > 0 ? good / total : (double?)null;
        double? oee = avail is double a0 && perf is double p0 && quality is double q0 ? a0 * p0 * q0 : null;

        double? mtbf = null, mttr = null;
        if (faults.Count > 0)
        {
            var faultSum = faults.Sum(f => f.Ms);
            mttr = faultSum / (double)faults.Count / HourMs;
            // MTBF = 运行时间 / 故障次数（运行时间含故障之间的运行）。
            if (runMs > 0) mtbf = runMs / (double)faults.Count / HourMs;
        }

        return new OeeBreakdownRow(from, to, label, lineId, lineName, productId, productName, shiftId, shiftName,
            plannedMs, runMs, downMs, plannedDownMs, faultMs, setupMs,
            good, reject, scrap, total, avail, perf, quality, oee, ideal > 0 ? ideal : null, target,
            mtbf, mttr, faults.Count, over || clamped, perfRaw, idealSeconds, runTimeUnattributed, excludedMs);
    }

    // 按时长降序取前 topN，其余合并为一行「其他」；占比与累计占比按全部原因的总时长计算。
    public static List<OeeDowntimeItem> Pareto(IEnumerable<OeeDowntimeItem> items, int topN)
    {
        var sorted = items.OrderByDescending(x => x.Ms).ToList();
        var total = sorted.Sum(x => x.Ms);
        double Pct(long ms) => total > 0 ? Math.Round(ms * 100.0 / total, 2) : 0;
        var result = new List<OeeDowntimeItem>();
        long cumulative = 0;
        foreach (var x in sorted.Take(topN))
        {
            cumulative += x.Ms;
            result.Add(x with { Percent = Pct(x.Ms), CumulativePercent = Pct(cumulative) });
        }
        var rest = sorted.Skip(topN).ToList();
        if (rest.Count > 0)
        {
            var ms = rest.Sum(x => x.Ms);
            result.Add(new OeeDowntimeItem(null, "", "其他", "", false, ms, ms / (double)HourMs, rest.Sum(x => x.Count), Pct(ms), total > 0 ? 100 : 0, IsOther: true));
        }
        return result;
    }

    public static OeeKpiResult Analyze(
        long from, long to, long asOf,
        IReadOnlyList<OeeInterval> intervals,
        IReadOnlyList<OeeCountSlice> counts,
        IReadOnlyList<OeeShiftWindow> shifts,
        OeeThresholds? thresholds = null,
        int? lineId = null, string? lineName = null,
        Func<long, string>? dayLabel = null,
        bool fullPareto = false)
    {
        var th = thresholds ?? new OeeThresholds();
        // 入口归一化重叠区间：即使调用方直接传入原始重叠停机，也不会重复累计。
        intervals = ResolveOverlaps(from, to, intervals);
        var planned = PlannedSegments(from, to, shifts);
        var overall = ComputeBucket(from, to, "total", intervals, counts, planned, th, lineId, lineName);

        // 停机帕累托：按原因汇总班次内停机（不含计划停机的计划部分已单独）。
        var downGroups = new Dictionary<string, (int? Id, string Code, string Name, string Cat, bool Planned, long Ms, int Count)>();
        foreach (var iv in ClipIntervals(intervals, from, to))
        {
            if (iv.Kind is OeeStateKind.Running or OeeStateKind.OutsideShift) continue;
            foreach (var p in planned.Where(p => p.InShift))
            {
                var a = Math.Max(iv.StartTs, Math.Max(p.Start, from));
                var b = Math.Min(iv.EndTs, Math.Min(p.End, to));
                if (b <= a) continue;
                var key = iv.ReasonId?.ToString(CultureInfo.InvariantCulture) ?? iv.ReasonCode ?? iv.Kind.ToString();
                var cat = iv.Kind == OeeStateKind.PlannedDown || iv.IsPlanned ? "availability"
                    : iv.Kind == OeeStateKind.Setup ? "performance" : "availability";
                if (iv.Kind == OeeStateKind.PlannedDown) cat = "availability";
                if (!downGroups.TryGetValue(key, out var g))
                    g = (iv.ReasonId, iv.ReasonCode ?? key, iv.ReasonName ?? iv.Kind.ToString(), cat, iv.IsPlanned || iv.Kind == OeeStateKind.PlannedDown, 0, 0);
                g.Ms += b - a; g.Count++;
                downGroups[key] = g;
            }
        }
        // 排行分两份：DowntimePareto 默认只列「影响 OEE」的损失（不含计划停机，用户可据此直接定位改善点）；
        // DowntimeParetoAll 是含计划停机的完整排行，供「查看全部停机」切换，避免默认视图里计划停机挤掉真实损失。
        var allItems = downGroups.Values
            .Select(x => new OeeDowntimeItem(x.Id, x.Code, x.Name, x.Cat, x.Planned, x.Ms, x.Ms / (double)HourMs, x.Count, 0, 0))
            .ToList();
        var topN = fullPareto ? int.MaxValue : th.TopN;
        var pareto = Pareto(allItems.Where(x => !x.IsPlanned), topN);
        var paretoAll = Pareto(allItems, topN);

        var faults = new List<OeeFaultItem>();
        foreach (var iv in ClipIntervals(intervals, from, to).Where(i => i.Kind == OeeStateKind.Fault))
            foreach (var p in planned.Where(p => p.InShift))
            {
                var a = Math.Max(iv.StartTs, Math.Max(p.Start, from));
                var b = Math.Min(iv.EndTs, Math.Min(p.End, to));
                if (b > a) faults.Add(new OeeFaultItem(a, b, b - a, iv.ReasonId, iv.ReasonName));
            }

        // 按班次分解
        var byShift = shifts
            .Select(s => ComputeBucket(Math.Max(s.StartTs, from), Math.Min(s.EndTs, to), s.ShiftName, intervals, counts, planned, th, lineId, lineName, shiftId: s.ShiftId, shiftName: s.ShiftName))
            .Where(r => r.To > r.From)
            .ToList();

        // 按产品分解（有产量切片的产品）
        var productIds = counts.Where(c => c.ProductId is not null).Select(c => c.ProductId!.Value).Distinct().ToList();
        // 同一批 interval（即同一条产线）在同班生产了多个产品时，运行时间无法按产品拆分，
        // 每个产品行都会拿到整段运行时间，此时 A/P/OEE 只能作为参考，需显式标记而不静默呈现。
        var runTimeUnattributed = productIds.Count > 1;
        var byProduct = productIds.Select(pid =>
        {
            var name = counts.FirstOrDefault(c => c.ProductId == pid)?.ProductName ?? $"#{pid}";
            var pc = counts.Where(c => c.ProductId == pid).ToList();
            return ComputeBucket(from, to, name, intervals, pc, planned, th, lineId, lineName, productId: pid, productName: name, runTimeUnattributed: runTimeUnattributed);
        }).ToList();

        // 按本地日分解
        var byDay = new List<OeeBreakdownRow>();
        if (dayLabel is not null)
        {
            var cursor = from;
            while (cursor < to)
            {
                // 仅按 from 起每 24h 粗切，不做时区对齐；此分支目前无调用方（OeeService 传 null 后用自己的
                // 时区日行覆盖 ByDay），保留给只提供 dayLabel 的旧调用方式。
                var next = Math.Min(to, cursor + DayMs);
                byDay.Add(ComputeBucket(cursor, next, dayLabel(cursor), intervals, counts, planned, th, lineId, lineName));
                cursor = next;
            }
        }

        long outsideMs = planned.Where(p => !p.InShift).Sum(p => Math.Max(0, Math.Min(p.End, to) - Math.Max(p.Start, from)));
        var perfOver = overall.PerformanceOver100;
        var clamped = th.ClampPerformance && perfOver;

        // 数据完整性清单：把「产量落在班次外」「没有可用排班」这类会让指标失真但又不至于无数据的情况显式交回界面。
        var dataGaps = new List<OeeDataGap>();
        var outsideQty = CountsOutsideShift(counts, from, to, planned);
        if (outsideQty >= 0.5)
            dataGaps.Add(new OeeDataGap(lineId, lineName, "total", from, to, "counts_outside_shift"));
        if (planned.All(p => !p.InShift) && (counts.Count > 0 || intervals.Any(i => i.Kind != OeeStateKind.Running)))
            dataGaps.Add(new OeeDataGap(lineId, lineName, "planned", from, to, "no_shift_configured"));

        return new OeeKpiResult(from, to, asOf, (to - from) / (double)HourMs,
            overall.PlannedMs, overall.RunMs, overall.DownMs, overall.PlannedDownMs, overall.FaultMs, overall.SetupMs, outsideMs,
            overall.Good, overall.Reject, overall.Scrap, overall.Total,
            overall.Availability, overall.Performance, overall.Quality, overall.Oee,
            overall.IdealCycleSec, overall.Target,
            overall.Target > 0 ? overall.Total / overall.Target * 100 : null,
            overall.Total > 0 ? (overall.Reject + overall.Scrap) / overall.Total : null,
            overall.MtbfHours, overall.MttrHours, overall.FaultCount,
            perfOver, clamped, pareto, faults, byShift, byProduct, byDay,
            overall.IdealSeconds, overall.PerformanceRaw, paretoAll, dataGaps, overall.ExcludedMs);
    }

    // 从分钟/小时预聚合行直接汇总 KPI（长区间快速路径）。
    public static OeeBreakdownRow FromRollups(
        long from, long to, string label, IEnumerable<(long PlannedMs, long RunMs, long DownMs, long PlannedDownMs, long FaultMs, long SetupMs, double Good, double Reject, double Scrap, double IdealCycleSec, double TargetCount)> rows,
        OeeThresholds th, int? lineId = null, string? lineName = null, int? productId = null, string? productName = null,
        IReadOnlyList<int?>? faultCounts = null, long excludedMs = 0)
    {
        long planned = 0, run = 0, down = 0, pdown = 0, fault = 0, setup = 0;
        double good = 0, reject = 0, scrap = 0, idealW = 0, idealT = 0, idealSeconds = 0, target = 0;
        foreach (var r in rows)
        {
            planned += r.PlannedMs; run += r.RunMs; down += r.DownMs; pdown += r.PlannedDownMs; fault += r.FaultMs; setup += r.SetupMs;
            good += r.Good; reject += r.Reject; scrap += r.Scrap; target += r.TargetCount;
            var qty = r.Good + r.Reject + r.Scrap;
            if (r.IdealCycleSec > 0)
            {
                // idealW/idealT 只用于展示「加权平均理想节拍」；性能分子必须用 Σ(产量 × 各自节拍)，
                // 否则产品换型时会被"平均节拍 × 总产量"放大或缩小。
                if (r.RunMs > 0) { idealW += r.IdealCycleSec * r.RunMs; idealT += r.RunMs; }
                idealSeconds += r.IdealCycleSec * qty;
            }
        }
        var total = good + reject + scrap;
        var ideal = idealT > 0 ? idealW / idealT : 0;
        var avail = planned > 0 ? run / (double)planned : (double?)null;
        double? perf = null, perfRaw = null; var over = false; var clamped = false;
        if (run > 0 && idealSeconds > 0 && total > 0)
        {
            perfRaw = idealSeconds / (run / 1000.0);
            perf = perfRaw;
            if (perf > 1) { over = true; if (th.ClampPerformance) { perf = 1; clamped = true; } }
        }
        else if (run > 0 && total == 0) perf = 0;
        var quality = total > 0 ? good / total : (double?)null;
        double? oee = avail is double a && perf is double p && quality is double q ? a * p * q : null;
        // 没有次数时不把运行小时除以 1。次数齐全时 MTBF = 运行 / 次数，MTTR = 故障时长 / 次数。
        int? known = faultCounts is not null && faultCounts.All(c => c is not null) ? faultCounts.Sum(c => c!.Value) : null;
        double? mtbf = known is > 0 && run > 0 ? run / (double)known.Value / HourMs : null;
        double? mttr = known is > 0 ? fault / (double)known.Value / HourMs : null;
        return new OeeBreakdownRow(from, to, label, lineId, lineName, productId, productName, null, null,
            planned, run, down, pdown, fault, setup, good, reject, scrap, total, avail, perf, quality, oee,
            ideal > 0 ? ideal : null, target, mtbf, mttr, known ?? 0, over || clamped, perfRaw, idealSeconds, false, excludedMs);
    }
}
