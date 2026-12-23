using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Oee;

namespace Scada.Engine.OeeCost;

// 生产损失经济分析服务：在 OeeLossService 的损失报告之上叠加单位贡献利润/报废成本与损失归属规则，
// 并编排经营洞察（今日最大损失原因、本月主要停机设备、最有价值改善项目）、改善项目收益评估、
// 维修后产能恢复与月度设备改善报告的生成与持久化。只读分析，不写现场、不改控制链路。
public sealed class OeeLossCostService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    OeeService oee,
    OeeLossService loss,
    OeeLossCostStore store,
    IOptions<ScadaSettings> options)
{
    private const long HourMs = OeeMath.HourMs;
    private const long DayMs = OeeMath.DayMs;
    private const long MaxRangeMs = 366 * DayMs;
    private const string ReportDirName = "oee-improvement-reports";
    private readonly ScadaSettings _settings = options.Value;

    private static readonly JsonSerializerOptions ReportJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public OeeLossCostStore Store => store;
    public string ReportsDir => Path.Combine(Path.GetDirectoryName(_settings.ConfigDbPath) ?? "data", ReportDirName);

    public async Task<OeeLossCostReport> AnalyzeAsync(long from, long to, IReadOnlyList<int> lineIds, int? productId, int? shiftId,
        long now, CancellationToken ct, long? compareFrom = null, long? compareTo = null)
    {
        if (to <= from) throw new ArgumentException("结束时间须晚于开始时间");
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var config = store.GetConfig();
        var lossReport = await loss.AnalyzeAsync(from, to, lineIds, productId, shiftId, now, th, ct);
        var report = OeeLossCostMath.Build(lossReport, config);
        if (compareFrom is long cf && compareTo is long cto)
        {
            if (cf < 0 || cto <= cf || cto - cf > MaxRangeMs)
                throw new ArgumentException("对比区间须有效且不超过 366 天");
            var baselineLoss = await loss.AnalyzeAsync(cf, cto, lineIds, productId, shiftId, now, th, ct);
            var baseline = OeeLossCostMath.Build(baselineLoss, config);
            report = report with { Comparison = OeeLossCostMath.Compare(baseline, report) };
        }
        return report;
    }

    public async Task<OeeLossCostInsights> InsightsAsync(long now, IReadOnlyList<int> lineIds, CancellationToken ct)
    {
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var config = store.GetConfig();
        var zone = oee.Zone;
        var dayStart = oee.DayStart(now);
        var todayTo = Math.Max(now, dayStart + 1);
        var todayLoss = await loss.AnalyzeAsync(dayStart, todayTo, lineIds, null, null, now, th, ct);
        var today = OeeLossCostMath.Build(todayLoss, config);
        var monthStart = MonthStart(now);
        var monthTo = Math.Max(now, monthStart + 1);
        var monthLoss = await loss.AnalyzeAsync(monthStart, monthTo, lineIds, null, null, now, th, ct);
        var month = OeeLossCostMath.Build(monthLoss, config);

        OeeLossCostTopCause? topCause = null;
        var top = today.Reasons.FirstOrDefault();
        if (top is not null && (top.EstimatedLostUnits > 0 || top.DurationMs > 0))
        {
            var day = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(dayStart), zone)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            topCause = new OeeLossCostTopCause(day, top.Category, top.ReasonId, top.ReasonCode, top.ReasonName,
                top.DurationMs, top.Minutes, top.EstimatedLostUnits, top.EstimatedLossAmount, top.PercentOfAmount, top.UncostedUnits);
        }

        var evaluations = await EvaluateProjectsAsync(store.GetProjects().Where(p => lineIds.Contains(p.LineId)).ToList(), now, ct);
        return new OeeLossCostInsights(now, config.Currency, topCause, month.Devices.Take(5).ToList(),
            OeeLossCostMath.PickMostValuable(evaluations), today.Summary, month.Summary);
    }

    public async Task<IReadOnlyList<OeeImprovementEvaluation>> EvaluateProjectsAsync(IReadOnlyList<OeeImprovementProject> projects,
        long now, CancellationToken ct)
    {
        var result = new List<OeeImprovementEvaluation>(projects.Count);
        foreach (var project in projects) result.Add(await EvaluateProjectAsync(project, now, ct));
        return result;
    }

    public async Task<OeeImprovementEvaluation> EvaluateProjectAsync(OeeImprovementProject project, long now, CancellationToken ct)
    {
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var config = store.GetConfig();
        var baselineLoss = await loss.AnalyzeAsync(project.BaselineFrom, project.BaselineTo, [project.LineId], null, null, now, th, ct);
        var baseline = OeeLossCostMath.Build(baselineLoss, config);
        var afterLoss = await loss.AnalyzeAsync(project.AfterFrom, project.AfterTo, [project.LineId], null, null, now, th, ct);
        var after = OeeLossCostMath.Build(afterLoss, config);
        return OeeLossCostMath.Evaluate(project, baseline.Summary, after.Summary);
    }

    // 维修后产能恢复：扫描时间窗内已结束的故障停机，比较修复前基准与修复后逐小时产能。
    public async Task<IReadOnlyList<OeeRepairRecoveryRow>> RepairRecoveryAsync(long now, int days, int? lineId,
        IReadOnlyList<int> visibleLineIds, double threshold, CancellationToken ct)
    {
        var span = Math.Clamp(days, 1, 366);
        var from = now - span * DayMs;
        var lineIds = (lineId is int lid ? visibleLineIds.Where(id => id == lid) : visibleLineIds).Distinct().ToList();
        return await RepairRecoveryCoreAsync(from, now, lineIds, threshold, ct);
    }

    private async Task<IReadOnlyList<OeeRepairRecoveryRow>> RepairRecoveryCoreAsync(long from, long to,
        IReadOnlyList<int> lineIds, double threshold, CancellationToken ct)
    {
        if (lineIds.Count == 0) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var lines = await db.ProductionLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToListAsync(ct);
        var foundIds = lines.Select(l => l.Id).ToList();
        if (foundIds.Count == 0) return [];
        var reasons = await db.DowntimeReasons.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var events = await runtime.DowntimeEvents.AsNoTracking()
            .Where(e => foundIds.Contains(e.LineId) && e.State == LineState.Fault && e.EndTs != null &&
                        e.EndTs > from && e.EndTs <= to && e.StartTs < e.EndTs)
            .ToListAsync(ct);
        if (events.Count == 0) return [];

        var deviceMap = await ResolveDevicesAsync(db, lines, ct);
        var lineById = lines.ToDictionary(l => l.Id);
        var anchors = new List<OeeRepairAnchor>();
        foreach (var e in events)
        {
            reasons.TryGetValue(e.ReasonId ?? -1, out var reason);
            if (reason?.IsPlanned == true) continue;
            var line = lineById[e.LineId];
            var device = deviceMap.GetValueOrDefault(line.Id);
            anchors.Add(new OeeRepairAnchor(e.Id, e.LineId, line.Name, device.DeviceId, device.DeviceName,
                reason?.Name ?? e.State.ToString(), e.StartTs, e.EndTs!.Value));
        }
        if (anchors.Count == 0) return [];

        var dataFrom = anchors.Min(a => a.FaultStartTs) - (OeeRepairRecoveryMath.DefaultBaselineHours + 1) * HourMs;
        var dataTo = anchors.Max(a => a.RepairEndTs) + (OeeRepairRecoveryMath.DefaultPostHours + 1) * HourMs;
        var buckets = await LoadCapacityBucketsAsync(runtime, foundIds, dataFrom, dataTo, oee.FloorHour, ct);
        return OeeRepairRecoveryMath.Analyze(anchors, buckets, OeeRepairRecoveryMath.DefaultBaselineHours,
            OeeRepairRecoveryMath.DefaultPostHours, threshold);
    }

    private static async Task<List<OeeCapacityBucket>> LoadCapacityBucketsAsync(RuntimeDbContext runtime,
        IReadOnlyList<int> lineIds, long from, long to, Func<long, long> floorHour, CancellationToken ct)
    {
        var rollups = await runtime.OeeRollups.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && (x.Granularity == OeeRollup.Minute || x.Granularity == OeeRollup.Hour) &&
                        x.BucketTs >= from && x.BucketTs < to)
            .Select(x => new { x.LineId, x.Granularity, x.BucketTs, x.GoodCount, x.RunMs })
            .ToListAsync(ct);
        var map = new Dictionary<(int LineId, long Hour), (double Good, double RunMs, bool HasRun)>();
        foreach (var r in rollups.Where(x => x.Granularity == OeeRollup.Minute))
        {
            var key = (r.LineId, floorHour(r.BucketTs));
            var cur = map.GetValueOrDefault(key);
            map[key] = (cur.Good + r.GoodCount, cur.RunMs + r.RunMs, true);
        }
        foreach (var r in rollups.Where(x => x.Granularity == OeeRollup.Hour))
        {
            var key = (r.LineId, r.BucketTs);
            if (map.ContainsKey(key)) continue; // 同一小时已有分钟桶，优先用更细粒度
            map[key] = (r.GoodCount, r.RunMs, true);
        }
        // 人工产量修正按重叠时长比例摊入小时桶；只有修正、没有预聚合的时段标记为无运行时长（降级为件/小时口径）。
        var corrections = await runtime.ProductionCountCorrections.AsNoTracking()
            .Where(x => lineIds.Contains(x.LineId) && x.PeriodFrom < to && x.PeriodTo > from)
            .ToListAsync(ct);
        foreach (var c in corrections)
        {
            var duration = c.PeriodTo - c.PeriodFrom;
            if (duration <= 0 || c.GoodDelta == 0) continue;
            var cursor = Math.Max(c.PeriodFrom, from);
            var end = Math.Min(c.PeriodTo, to);
            while (cursor < end)
            {
                var hour = floorHour(cursor);
                var next = Math.Min(end, hour + HourMs);
                if (next <= cursor) break;
                var share = (next - cursor) / (double)duration;
                var key = (c.LineId, hour);
                var cur = map.GetValueOrDefault(key);
                map[key] = (cur.Good + c.GoodDelta * share, cur.RunMs, cur.HasRun);
                cursor = next;
            }
        }
        return map.Select(kv => new OeeCapacityBucket(kv.Key.LineId, kv.Key.Hour, kv.Value.Good, kv.Value.RunMs, kv.Value.HasRun)).ToList();
    }

    private static async Task<Dictionary<int, (int? DeviceId, string? DeviceName)>> ResolveDevicesAsync(ConfigDbContext db,
        List<ProductionLine> lines, CancellationToken ct)
    {
        var tagIds = lines.SelectMany(l => new[] { l.StateTagId, l.GoodCountTagId, l.RejectCountTagId, l.TotalCountTagId })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var tags = tagIds.Count == 0
            ? new Dictionary<int, Tag>()
            : await db.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var deviceIds = tags.Values.Where(t => t.DeviceId.HasValue).Select(t => t.DeviceId!.Value).Distinct().ToList();
        var devices = deviceIds.Count == 0
            ? new Dictionary<int, Device>()
            : await db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var result = new Dictionary<int, (int? DeviceId, string? DeviceName)>();
        foreach (var line in lines)
        {
            (int? DeviceId, string? DeviceName) resolved = (null, line.Name);
            foreach (var tid in new[] { line.StateTagId, line.GoodCountTagId, line.RejectCountTagId, line.TotalCountTagId })
            {
                if (tid is int id && tags.TryGetValue(id, out var tag) && tag.DeviceId is int did && devices.TryGetValue(did, out var dev))
                {
                    resolved = (did, string.IsNullOrWhiteSpace(dev.Name) ? line.Name : dev.Name);
                    break;
                }
            }
            result[line.Id] = resolved;
        }
        return result;
    }

    // ---- 月度设备改善报告 ----

    public long MonthStart(long ts)
    {
        var zone = oee.Zone;
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone);
        return ToMs(new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified), zone);
    }

    private static long ToMs(DateTime local, TimeZoneInfo zone) =>
        new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero)
            .ToUnixTimeMilliseconds();

    public bool TryParseMonth(string? month, out long from, out long to)
    {
        from = to = 0;
        if (string.IsNullOrWhiteSpace(month)) return false;
        var text = month.Trim();
        if (!DateTime.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        var zone = oee.Zone;
        from = ToMs(new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Unspecified), zone);
        to = ToMs(new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(1), zone);
        return to > from;
    }

    public string PreviousMonth(long now)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(now), oee.Zone);
        return new DateTime(local.Year, local.Month, 1).AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    public string CurrentMonth(long now)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(now), oee.Zone);
        return new DateTime(local.Year, local.Month, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    public async Task<OeeImprovementReportRecord> GenerateMonthlyAsync(string month, IReadOnlyList<int>? scopeLineIds, long now, CancellationToken ct)
    {
        var record = await BuildMonthlyRecordAsync(month, scopeLineIds, now, ct);
        WriteReport(record);
        return record;
    }

    public async Task<OeeImprovementReportRecord> BuildMonthlyRecordAsync(string month, IReadOnlyList<int>? scopeLineIds, long now,
        CancellationToken ct)
    {
        if (!TryParseMonth(month, out var from, out var monthEnd)) throw new ArgumentException("月份格式须为 YYYY-MM");
        if (from > now) throw new ArgumentException("不能生成未来月份的报告");
        var to = Math.Min(monthEnd, now);
        if (to <= from) throw new ArgumentException("统计区间无效");

        var lineIds = scopeLineIds?.Distinct().ToList() ?? await AllLineIdsAsync(ct);
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var config = store.GetConfig();
        var lossReport = await loss.AnalyzeAsync(from, to, lineIds, null, null, now, th, ct);
        var cost = OeeLossCostMath.Build(lossReport, config);
        var projects = store.GetProjects().Where(p => lineIds.Contains(p.LineId)).ToList();
        var evaluations = await EvaluateProjectsAsync(projects, now, ct);
        var mostValuable = OeeLossCostMath.PickMostValuable(evaluations);
        var recoveries = await RepairRecoveryCoreAsync(from, to, lineIds, OeeRepairRecoveryMath.DefaultThreshold, ct);
        var recommendations = OeeImprovementReportWriter.Recommendations(cost, evaluations, mostValuable, recoveries);

        var record = new OeeImprovementReportRecord(month, from, to, now, cost.Currency, lineIds, cost.Summary, cost.Rows,
            cost.Reasons.Take(10).ToList(), cost.Devices.Take(5).ToList(), evaluations, mostValuable, recoveries,
            recommendations, cost.Gaps, "");
        return record with { Markdown = OeeImprovementReportWriter.BuildMarkdown(record, oee.Zone) };
    }

    private async Task<List<int>> AllLineIdsAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.ProductionLines.AsNoTracking().Select(l => l.Id).ToListAsync(ct);
    }

    // 自动生成：每月首次运行时补生成上一自然月的报告；上月无任何损失数据时不写空报告。
    public async Task<OeeImprovementReportRecord?> EnsureMonthlyAsync(long now, CancellationToken ct)
    {
        var month = PreviousMonth(now);
        if (File.Exists(Path.Combine(ReportsDir, month + ".json"))) return null;
        var lineIds = await AllLineIdsAsync(ct);
        if (lineIds.Count == 0) return null;
        var record = await BuildMonthlyRecordAsync(month, lineIds, now, ct);
        if (record.Summary.DurationMs <= 0 && record.Summary.EstimatedLostUnits <= 0) return null;
        WriteReport(record);
        return record;
    }

    private void WriteReport(OeeImprovementReportRecord record)
    {
        Directory.CreateDirectory(ReportsDir);
        var jsonPath = Path.Combine(ReportsDir, record.Month + ".json");
        var mdPath = Path.Combine(ReportsDir, record.Month + ".md");
        WriteAtomic(jsonPath, JsonSerializer.Serialize(record, ReportJson));
        WriteAtomic(mdPath, record.Markdown);
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, true);
    }

    public OeeImprovementReportRecord? ReadReport(string month)
    {
        if (!IsMonthName(month)) return null;
        var path = Path.Combine(ReportsDir, month + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<OeeImprovementReportRecord>(File.ReadAllText(path), ReportJson);
        }
        catch (JsonException) { return null; }
    }

    public IReadOnlyList<OeeImprovementReportInfo> ListReports()
    {
        if (!Directory.Exists(ReportsDir)) return [];
        var list = new List<OeeImprovementReportInfo>();
        foreach (var file in Directory.EnumerateFiles(ReportsDir, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<OeeImprovementReportRecord>(File.ReadAllText(file), ReportJson);
                if (record is null || !IsMonthName(record.Month)) continue;
                list.Add(new OeeImprovementReportInfo(record.Month, record.From, record.To, record.GeneratedTs, record.Currency,
                    record.LineIds ?? [], record.Summary?.EstimatedLossAmount, record.Summary?.EstimatedLostUnits ?? 0,
                    record.Summary?.DurationMs ?? 0));
            }
            catch (JsonException) { /* 跳过损坏文件 */ }
            catch (IOException) { /* 跳过读取失败文件 */ }
        }
        return list.OrderByDescending(x => x.Month, StringComparer.Ordinal).ToList();
    }

    private static bool IsMonthName(string? month) =>
        !string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}