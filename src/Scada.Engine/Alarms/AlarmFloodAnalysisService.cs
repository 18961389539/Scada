using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Alarms;

public sealed record AlarmFloodAnalysisQuery(
    long From, long To, int? DeviceId, string? GroupId, int WindowMinutes, bool IncludeSimulated,
    AlarmSampleFilter? Filter = null);

/// <summary>
/// 报警洪水分析的数据入口：只读运行库报警事件与配置库的设备依赖/维修知识/历史工单，
/// 再交给 <see cref="AlarmFloodAnalyzer"/> 做纯计算。整个过程不修改原始报警记录（不自动确认、不删除、不隐藏）。
/// </summary>
public sealed class AlarmFloodAnalysisService(
    IDbContextFactory<RuntimeDbContext> runtimeDb,
    IDbContextFactory<ConfigDbContext> configDb,
    IOptions<ScadaSettings> options,
    AlarmAnalyticsService analytics)
{
    public async Task<AlarmFloodAnalysisResult> AnalyzeAsync(AlarmFloodAnalysisQuery query, CancellationToken ct = default)
    {
        var settings = options.Value;
        var from = query.From;
        var to = query.To > query.From ? query.To : query.From + 1;
        var windowMinutes = Math.Clamp(query.WindowMinutes <= 0 ? 10 : query.WindowMinutes, 1, 120);
        var thresholds = (await analytics.GetThresholdsAsync(ct)).Thresholds;
        var maxRows = Math.Clamp(settings.AlarmAnalyticsMaxRows, 1000, 20_000);

        await using var runtime = await runtimeDb.CreateDbContextAsync(ct);
        var eventsQuery = runtime.AlarmEvents.AsNoTracking()
            .Where(x => x.StartTs >= from && x.StartTs < to);
        if (!query.IncludeSimulated) eventsQuery = eventsQuery.Where(x => !x.Simulated);
        if (query.Filter is not null) eventsQuery = query.Filter.Apply(eventsQuery);
        var rows = await eventsQuery
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
            .Take(maxRows + 1)
            .ToListAsync(ct);
        var truncated = rows.Count > maxRows;
        if (truncated) rows.RemoveAt(rows.Count - 1);

        await using var config = await configDb.CreateDbContextAsync(ct);

        var deviceRows = await config.Devices.AsNoTracking()
            .Select(d => new AlarmFloodDevice(d.Id, d.Name, d.AreaId))
            .ToListAsync(ct);
        var devices = deviceRows.ToDictionary(d => d.Id);

        var ruleIds = rows.Where(x => x.RuleId is not null).Select(x => x.RuleId!.Value).Distinct().ToList();
        var rules = new Dictionary<int, AlarmFloodRuleInfo>();
        if (ruleIds.Count > 0)
        {
            var ruleRows = await config.AlarmRules.AsNoTracking()
                .Where(x => ruleIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Message, x.MessageEn, x.Level, x.Category, x.Cause, x.Action })
                .ToListAsync(ct);
            foreach (var r in ruleRows)
            {
                rules[r.Id] = new AlarmFloodRuleInfo(
                    r.Id, r.Message ?? $"#{r.Id}", r.Message ?? "", r.MessageEn,
                    r.Level, r.Category, r.Cause ?? "", r.Action ?? "");
            }
        }

        var tagIds = rows.Where(x => x.DeviceId is null && x.TagId is not null)
            .Select(x => x.TagId!.Value).Distinct().ToList();
        var tagDeviceIds = new Dictionary<int, int>();
        if (tagIds.Count > 0)
        {
            var tagRows = await config.Tags.AsNoTracking()
                .Where(x => tagIds.Contains(x.Id))
                .Select(x => new { x.Id, x.DeviceId })
                .ToListAsync(ct);
            foreach (var t in tagRows)
                if (t.DeviceId is int deviceId) tagDeviceIds[t.Id] = deviceId;
        }

        var dependencyRows = await config.DeviceDependencies.AsNoTracking()
            .OrderBy(x => x.Id)
            .Select(x => new AlarmFloodDependency(x.Id, x.UpstreamDeviceId, x.DownstreamDeviceId, x.Relation, x.Note, x.Enabled))
            .ToListAsync(ct);

        var knowledgeRows = await config.MaintenanceKnowledge.AsNoTracking()
            .Where(x => x.Enabled)
            .OrderBy(x => x.Id)
            .Select(x => new AlarmFloodKnowledge(x.Id, x.DeviceId, x.RuleId, x.Keywords, x.Title, x.Cause, x.Action, x.Reference))
            .ToListAsync(ct);

        var deviceIds = rows.Where(x => x.DeviceId is not null).Select(x => x.DeviceId!.Value)
            .Concat(tagDeviceIds.Values)
            .Distinct().ToList();
        var workOrders = new List<AlarmFloodWorkOrder>();
        if (deviceIds.Count > 0)
        {
            workOrders = await config.MaintenanceWorkOrders.AsNoTracking()
                .Where(x => x.Status == WorkOrderStatus.Completed && x.DeviceId != null
                            && deviceIds.Contains(x.DeviceId.Value) && x.Resolution != "")
                .OrderByDescending(x => x.CompletedTs).ThenByDescending(x => x.Id)
                .Take(500)
                .Select(x => new AlarmFloodWorkOrder(x.Id, x.Number, x.DeviceId, x.FaultCode, x.Title, x.Resolution, x.CompletedTs))
                .ToListAsync(ct);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var oeeDowntime = new Dictionary<long, long>();
        var alarmIds = rows.Select(x => x.Id).ToList();
        if (alarmIds.Count > 0)
        {
            var linked = await runtime.DowntimeEvents.AsNoTracking()
                .Where(x => x.Confirmed && x.AlarmEventId != null && alarmIds.Contains(x.AlarmEventId.Value))
                .Select(x => new { AlarmEventId = x.AlarmEventId!.Value, x.StartTs, x.EndTs })
                .ToListAsync(ct);
            foreach (var d in linked)
            {
                var ms = Math.Max(0, (d.EndTs ?? now) - d.StartTs);
                oeeDowntime[d.AlarmEventId] = oeeDowntime.GetValueOrDefault(d.AlarmEventId) + ms;
            }
        }

        var input = new AlarmFloodAnalyzerInput(
            rows, dependencyRows, devices, rules, knowledgeRows, workOrders, tagDeviceIds, oeeDowntime,
            from, to, now, windowMinutes, settings.AlarmFloodThreshold,
            thresholds.ChatterCount, thresholds.ChatterWindowSec,
            query.DeviceId, query.GroupId, truncated);
        return AlarmFloodAnalyzer.Analyze(input);
    }
}