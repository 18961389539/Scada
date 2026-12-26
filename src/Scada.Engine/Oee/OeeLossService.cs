using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Reports;

namespace Scada.Engine.Oee;

// OEE 设备损失分析服务：按与 OeeService.AnalyzeAsync 相同的口径装载产线、班次、事件、产量修正与预聚合，
// 交给 OeeLossMath 纯计算；可选 compareFrom/compareTo 计算改善前后对比。
public sealed class OeeLossService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IOptions<ScadaSettings> options,
    OeeService oee)
{
    private const long DayMs = OeeMath.DayMs;
    private readonly ScadaSettings _settings = options.Value;

    public async Task<OeeLossReport> AnalyzeAsync(long from, long to, IReadOnlyList<int> lineIds, int? productId, int? shiftId,
        long now, OeeThresholds th, CancellationToken ct, long? compareFrom = null, long? compareTo = null)
    {
        if (to <= from) throw new ArgumentException("结束时间须晚于开始时间");
        var report = await AnalyzeCoreAsync(from, to, lineIds, productId, shiftId, now, th, ct);
        if (compareFrom is long cf && compareTo is long cto)
        {
            if (cf < 0 || cto <= cf || cto - cf > 366 * DayMs)
                throw new ArgumentException("对比区间须有效且不超过 366 天");
            var baseline = await AnalyzeCoreAsync(cf, cto, lineIds, productId, shiftId, now, th, ct);
            report = report with { Comparison = OeeLossMath.Compare(baseline, report) };
        }
        return report;
    }

    private async Task<OeeLossReport> AnalyzeCoreAsync(long from, long to, IReadOnlyList<int> lineIds, int? productId, int? shiftId,
        long now, OeeThresholds th, CancellationToken ct)
    {
        var hourly = to - from <= 2 * DayMs;
        var granularity = hourly ? "hour" : "day";
        var zone = oee.Zone;
        var labels = ReportCultures.Display(_settings.ReportLocale);
        string DayLabel(long ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).ToString("yyyy-MM-dd", labels);
        string HourLabel(long ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).ToString("MM-dd HH:mm", labels);

        var dayWindows = new List<OeeLossDayWindow>();
        for (var d = oee.DayStart(from); d < to; d = oee.NextDay(d))
        {
            var a = Math.Max(d, from);
            var b = Math.Min(oee.NextDay(d), to);
            if (b <= a) continue;
            dayWindows.Add(new OeeLossDayWindow(a, b, DayLabel(d)));
        }
        var timeWindows = new List<OeeLossTimeWindow>();
        if (hourly)
        {
            for (var h = oee.FloorHour(from); h < to; h += OeeMath.HourMs)
            {
                var a = Math.Max(h, from);
                var b = Math.Min(h + OeeMath.HourMs, to);
                if (b <= a) continue;
                timeWindows.Add(new OeeLossTimeWindow(a, b, HourLabel(h)));
            }
        }
        else
        {
            timeWindows.AddRange(dayWindows.Select(d => new OeeLossTimeWindow(d.StartTs, d.EndTs, d.Label)));
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var lines = await db.ProductionLines.AsNoTracking().Where(x => lineIds.Contains(x.Id)).ToListAsync(ct);
        if (lines.Count == 0)
            return OeeLossMath.Analyze(from, to, now, [], dayWindows, timeWindows, granularity, th) with { DetailFrom = from, UsedRollups = false };

        var areaIds = lines.Select(l => l.AreaId).Distinct().ToList();
        var shifts = await db.ProductionShifts.AsNoTracking().Where(x => x.Enabled && areaIds.Contains(x.AreaId)).ToListAsync(ct);
        if (shiftId is int sid) shifts = shifts.Where(s => s.Id == sid).ToList();
        var shiftsByArea = shifts.GroupBy(s => s.AreaId).ToDictionary(g => g.Key, g => g.ToList());

        // 设备解析：产线通过所引用测点（状态优先，其次三个计数测点）挂到唯一设备；没有则归到产线本身。
        var tagIds = lines.SelectMany(l => new[] { l.StateTagId, l.GoodCountTagId, l.RejectCountTagId, l.TotalCountTagId })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var tags = tagIds.Count == 0
            ? new Dictionary<int, Tag>()
            : await db.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var deviceIds = tags.Values.Where(t => t.DeviceId.HasValue).Select(t => t.DeviceId!.Value).Distinct().ToList();
        var devices = deviceIds.Count == 0
            ? new Dictionary<int, Device>()
            : await db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        (int? DeviceId, string? DeviceName) ResolveDevice(ProductionLine line)
        {
            foreach (var tid in new[] { line.StateTagId, line.GoodCountTagId, line.RejectCountTagId, line.TotalCountTagId })
            {
                if (tid is int id && tags.TryGetValue(id, out var tag) && tag.DeviceId is int did && devices.TryGetValue(did, out var dev))
                    return (did, string.IsNullOrWhiteSpace(dev.Name) ? line.Name : dev.Name);
            }
            return (null, line.Name);
        }

        var reasons = await db.DowntimeReasons.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var events = await runtime.DowntimeEvents.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .ToListAsync(ct);
        var anomalies = await runtime.OeeExcludedIntervals.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.StartTs < to && (x.EndTs == null || x.EndTs > from))
            .ToListAsync(ct);
        var products = await db.ProductionProducts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var corrections = await runtime.ProductionCountCorrections.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.PeriodFrom < to && x.PeriodTo > from
                && (x.Status == CorrectionApprovalStatuses.Approved || x.Status == ""))
            .ToListAsync(ct);
        if (productId is int pid) corrections = corrections.Where(c => c.ProductId == pid).ToList();

        var rawMax = Math.Max(1, _settings.OeeAnalyticsRawMaxDays) * DayMs;
        var detailFrom = to - from <= rawMax ? from : Math.Max(from, to - rawMax);
        var usedRollups = detailFrom > from;
        var rollupsByLine = new Dictionary<int, List<OeeRollup>>();
        if (usedRollups)
        {
            await using var rollupDb = await runtimeFactory.CreateDbContextAsync(ct);
            var rollups = await rollupDb.OeeRollups.AsNoTracking()
                .Where(x => lineIds.Contains(x.LineId) && x.Granularity == OeeRollup.Hour && x.BucketTs >= from && x.BucketTs < detailFrom)
                .ToListAsync(ct);
            if (productId is int filterPid) rollups = rollups.Where(x => x.ProductId == filterPid).ToList();
            rollupsByLine = rollups.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.ToList());
        }

        var lineNames = lines.ToDictionary(x => x.Id, x => x.Name);
        var inputs = new List<OeeLossLineInput>();
        foreach (var line in lines)
        {
            var windows = oee.ExpandShifts(shiftsByArea.GetValueOrDefault(line.AreaId) ?? [], from, to);
            var lineEvents = events.Where(e => e.LineId == line.Id).ToList();
            var lineAnomalies = anomalies.Where(a => a.LineId == line.Id).ToList();
            var intervals = OeeService.BuildIntervals(from, to, lineEvents, reasons, lineAnomalies, line.StateMapStrict);
            var lineCorrections = corrections.Where(c => c.LineId == line.Id).ToList();
            var counts = new List<OeeCountSlice>();
            foreach (var c in lineCorrections)
            {
                var ideal = line.ProductId is int p0 && products.TryGetValue(c.ProductId ?? p0, out var prod)
                    ? OeeMath.EffectiveIdealCycleSec(prod.RatedUnitsPerHour, prod.IdealCycleSec)
                    : OeeMath.EffectiveIdealCycleSec(line.RatedUnitsPerHour, line.IdealCycleSec);
                if (c.ProductId is int cp && products.TryGetValue(cp, out var p1))
                    ideal = OeeMath.EffectiveIdealCycleSec(p1.RatedUnitsPerHour, p1.IdealCycleSec);
                var target = line.TargetUnitsPerHour ?? 0;
                counts.Add(new OeeCountSlice(c.PeriodFrom, c.PeriodTo, c.GoodDelta, c.RejectDelta, c.ScrapDelta, ideal, target, c.ProductId,
                    c.ProductId is int id && products.TryGetValue(id, out var pn) ? pn.Name : null));
            }
            foreach (var r in rollupsByLine.GetValueOrDefault(line.Id) ?? [])
                counts.Add(new OeeCountSlice(r.BucketTs, r.BucketTs + OeeMath.HourMs, r.GoodCount, r.RejectCount, r.ScrapCount,
                    r.IdealCycleSec, r.TargetCount > 0 ? r.TargetCount : 0, r.ProductId));
            var (deviceId, deviceName) = ResolveDevice(line);
            inputs.Add(new OeeLossLineInput(line.Id, line.Name, line.AreaId, deviceId, deviceName, intervals, counts, windows,
                OeeMath.EffectiveIdealCycleSec(line.RatedUnitsPerHour, line.IdealCycleSec), line.ProductId));
        }

        var trace = new Dictionary<long, OeeLossTraceEvent>();
        foreach (var e in events)
        {
            reasons.TryGetValue(e.ReasonId ?? -1, out var r);
            var end = e.EndTs ?? to;
            trace[e.Id] = new OeeLossTraceEvent(e.Id, e.LineId, lineNames.GetValueOrDefault(e.LineId), e.StartTs, e.EndTs,
                e.State.ToString(), e.Source, e.ReasonId, r?.Code, r?.Name ?? e.State.ToString(), r?.IsPlanned == true,
                e.RawCode, e.Note, e.Confirmed, e.CreatedBy, Math.Max(0, end - e.StartTs));
        }

        return OeeLossMath.Analyze(from, to, now, inputs, dayWindows, timeWindows, granularity, th, trace)
            with { DetailFrom = detailFrom, UsedRollups = usedRollups };
    }
}
