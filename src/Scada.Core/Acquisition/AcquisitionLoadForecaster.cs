using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Core.Acquisition;

/// <summary>
/// 采集负载预测的纯计算内核：输入设备的有效采集路径、测点档位、驱动能力、读块数量与最近实测通信耗时，
/// 估算每档/整机/共享通道的预计通信占用率与建议周期。采集器诊断与站点预测服务共用同一口径，
/// 避免“面板算一套、调度器算另一套”。
/// </summary>
public static class AcquisitionLoadForecaster
{
    private static readonly int[] IntervalLadder = [100, 200, 500, 1000, 2000, 5000];

    public static AcquisitionLoadForecast Forecast(
        Device device,
        IReadOnlyList<Tag> tags,
        DeviceAcquisitionRoute? route,
        DriverCapabilities capabilities,
        ScadaSettings settings,
        Func<Device, IReadOnlyList<Tag>, int>? blockCountProvider = null,
        IReadOnlyList<CollectorScanLaneStats>? measuredLanes = null)
    {
        var physical = tags.Where(x => x.Kind == TagKind.Physical).ToList();
        var warn = Math.Max(1, settings.CollectorLoadWarnPercent);
        var saturated = Math.Max(warn, settings.CollectorLoadSaturatedPercent);
        var blockEstimate = Math.Max(0.1, settings.CollectorLoadBlockEstimateMs);
        var overhead = Math.Max(0, settings.CollectorLoadPollOverheadMs);
        var measured = (measuredLanes ?? [])
            .GroupBy(x => x.TargetIntervalMs)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Successes).First());

        var lanes = BuildLanes(device, physical);
        var laneForecasts = new List<AcquisitionLoadLaneForecast>(lanes.Count);
        var recommendations = new List<string>();
        double pollsPerSecond = 0, transactionsPerSecond = 0, busyMsPerSecond = 0, maxPollMs = 0, maxMeasuredP95 = 0;

        foreach (var (intervalMs, laneTags) in lanes)
        {
            var blocks = capabilities.SupportsBatchRead && blockCountProvider is not null
                ? Math.Max(1, blockCountProvider(device, laneTags))
                : Math.Max(1, laneTags.Count);
            var fallbackMs = overhead + blocks * blockEstimate;
            measured.TryGetValue(intervalMs, out var stats);
            var hasMeasured = stats is { Successes: > 0, CommAvgMs: > 0 };
            var pollMs = hasMeasured ? stats!.CommAvgMs : fallbackMs;
            var polls = 1000.0 / Math.Max(1, intervalMs);
            var loadPercent = pollMs / Math.Max(1, intervalMs) * 100.0;
            var recommended = RecommendInterval(intervalMs, pollMs, warn);
            var level = AcquisitionLevelPolicy.Classify(intervalMs);
            laneForecasts.Add(new AcquisitionLoadLaneForecast(
                intervalMs, level, laneTags.Count, blocks, polls, pollMs, loadPercent, recommended));

            pollsPerSecond += polls;
            transactionsPerSecond += polls * blocks;
            busyMsPerSecond += polls * pollMs;
            maxPollMs = Math.Max(maxPollMs, pollMs);
            if (hasMeasured) maxMeasuredP95 = Math.Max(maxMeasuredP95, stats!.CommP95Ms);
            if (loadPercent >= warn)
                recommendations.Add($"{level}（{intervalMs}ms，{laneTags.Count} 点）预计占用 {loadPercent:0}%，建议放宽至 {recommended}ms 或拆分到独立通道");
        }

        var utilization = busyMsPerSecond / 1000.0 * 100.0;
        var grade = utilization >= saturated ? AcquisitionLoadGrade.Saturated
            : utilization >= warn ? AcquisitionLoadGrade.Warning
            : AcquisitionLoadGrade.Normal;
        if (route?.GatewayId is int gatewayId)
            recommendations.Add($"设备由网关 #{gatewayId} 采集，本机负载预测仅供参考，不计入本机共享通道负载");
        else if (grade == AcquisitionLoadGrade.Saturated)
            recommendations.Add("设备预计通信占用已饱和：优先降低 L3～L5 档位频率，或把高周期测点拆分到独立通道/设备");
        else if (!capabilities.SupportsBatchRead && physical.Count > 1)
            recommendations.Add("该协议不支持批量读取，测点逐点读取；测点较多时请优先合并到支持批量读取的协议或放宽周期");

        return new AcquisitionLoadForecast(
            device.Id,
            device.Name,
            device.Protocol.ToString(),
            route?.ChannelId,
            route?.GatewayId,
            capabilities.SupportsBatchRead,
            AcquisitionLevelPolicy.ForDevice(device, physical),
            pollsPerSecond,
            transactionsPerSecond,
            maxPollMs,
            utilization,
            grade,
            maxMeasuredP95,
            laneForecasts,
            recommendations);
    }

    /// <summary>在建议周期阶梯上选一个不超过预警占用率的最小周期（100/200/500/1000/2000/5000ms，超过 5s 后翻倍）。</summary>
    public static int RecommendInterval(int targetIntervalMs, double estimatedPollMs, double warnPercent)
    {
        var target = Math.Max(1, targetIntervalMs);
        var warn = Math.Max(1, warnPercent) / 100.0;
        if (estimatedPollMs <= target * warn) return target;
        var needed = estimatedPollMs / warn;
        long candidate = target;
        while (candidate < needed && candidate < 3_600_000)
            candidate = NextStep(candidate);
        return (int)Math.Min(candidate, 3_600_000);
    }

    private static long NextStep(long current)
    {
        foreach (var step in IntervalLadder)
            if (current < step) return step;
        return current >= 3_600_000 ? current : current * 2;
    }

    /// <summary>共享通道负载：同总线设备的预计占用相加（同一时刻只能有一个事务）；网关采集的设备不占本机总线。</summary>
    public static ChannelLoadForecast ForecastChannel(int channelId, IEnumerable<AcquisitionLoadForecast> memberForecasts, ScadaSettings settings)
    {
        var members = memberForecasts.Where(x => x.ChannelId == channelId && x.GatewayId is null).OrderBy(x => x.DeviceId).ToList();
        var warn = Math.Max(1, settings.CollectorLoadWarnPercent);
        var saturated = Math.Max(warn, settings.CollectorLoadSaturatedPercent);
        var utilization = members.Sum(x => x.UtilizationPercent);
        var grade = utilization >= saturated ? AcquisitionLoadGrade.Saturated
            : utilization >= warn ? AcquisitionLoadGrade.Warning
            : AcquisitionLoadGrade.Normal;
        return new ChannelLoadForecast(
            channelId,
            members.Count,
            members.Sum(x => x.TransactionsPerSecond),
            utilization,
            grade,
            members.Where(x => x.Grade == AcquisitionLoadGrade.Saturated).Select(x => x.DeviceId).ToList());
    }

    private static List<(int IntervalMs, List<Tag> Tags)> BuildLanes(Device device, List<Tag> physical)
    {
        if (physical.Count == 0) return [(ScanCadence.Effective(device), [])];
        return physical.GroupBy(tag => ScanCadence.Effective(device, tag))
            .OrderBy(group => group.Key)
            .Select(group => (group.Key, group.ToList()))
            .ToList();
    }
}