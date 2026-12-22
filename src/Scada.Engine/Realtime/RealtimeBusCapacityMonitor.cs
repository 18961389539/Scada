using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Realtime;

/// <summary>某条实时总线通道处于警告/严重水位时的即时告警。</summary>
public sealed record RealtimeCapacityAlert(
    RealtimeLane Lane,
    RealtimeCapacityLevel Level,
    double UsageRatio,
    int Depth,
    int Capacity,
    double? EstimatedFullSeconds,
    long DetectedAtMs,
    string Message);

/// <summary>
/// 实时总线容量监测：每 500ms 读取一次分通道指标，使用率达到 80% 进入"警告"、95% 进入"严重"，
/// 状态变化时写一条日志并更新 <see cref="Alerts"/>（保证 80% 以上在 5 秒内产生预警）。
/// 同时实现 <see cref="IHealthContributor"/>：/health 与 /metrics 每次采样都按当前指标实时汇总告警，
/// 不依赖后台循环上一次 tick 的缓存，恢复后告警立即消失。
/// </summary>
public sealed class RealtimeBusCapacityMonitor : BackgroundService, IHealthContributor
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(500);
    public static readonly RealtimeLane[] MonitoredLanes = [RealtimeLane.Ui, RealtimeLane.Alarm, RealtimeLane.History];

    private readonly IRealtimeBus _bus;
    private readonly ILogger<RealtimeBusCapacityMonitor> _logger;
    private readonly Func<long> _clock;
    private readonly object _sync = new();
    private readonly RealtimeCapacityLevel[] _lastLevels = new RealtimeCapacityLevel[3];
    private volatile IReadOnlyList<RealtimeCapacityAlert> _alerts = Array.Empty<RealtimeCapacityAlert>();
    private int _evaluations;
    private long _lastEvaluationTs;

    public RealtimeBusCapacityMonitor(IRealtimeBus bus, ILogger<RealtimeBusCapacityMonitor> logger, Func<long>? clock = null)
    {
        _bus = bus;
        _logger = logger;
        _clock = clock ?? ScadaTime.NowMs;
    }

    /// <summary>最近一次评估时处于警告/严重水位的通道告警（正常/关注时为空）。</summary>
    public IReadOnlyList<RealtimeCapacityAlert> Alerts => _alerts;
    public int Evaluations => Volatile.Read(ref _evaluations);
    public long LastEvaluationTs => Interlocked.Read(ref _lastEvaluationTs);

    public IEnumerable<SystemWarning> HealthWarnings() => SnapshotWarnings(_bus);

    /// <summary>按当前总线指标生成容量警告（警告与严重两级），供 /health 与诊断包实时读取。</summary>
    public static IReadOnlyList<SystemWarning> SnapshotWarnings(IRealtimeBus bus)
    {
        var warnings = new List<SystemWarning>();
        foreach (var lane in MonitoredLanes)
        {
            var metrics = bus.LaneMetrics(lane);
            if (metrics.Capacity <= 0) continue;
            var level = metrics.CapacityLevel;
            if (level is not (RealtimeCapacityLevel.Warning or RealtimeCapacityLevel.Critical)) continue;
            warnings.Add(new SystemWarning(WarningCode(lane, level), FormatMessage(lane, metrics)));
        }
        return warnings;
    }

    public static string WarningCode(RealtimeLane lane, RealtimeCapacityLevel level) =>
        $"bus_capacity_{lane.ToString().ToLowerInvariant()}_{level.ToString().ToLowerInvariant()}";

    public static string FormatMessage(RealtimeLane lane, RealtimeLaneMetrics metrics)
    {
        var percent = metrics.UsageRatio * 100;
        var eta = metrics.EstimatedFullSeconds switch
        {
            null => "按当前速率不会继续占满",
            0 => "队列已满",
            { } seconds => $"预计约 {seconds:F1} 秒后占满"
        };
        var level = RealtimeCapacityPolicy.Describe(metrics.CapacityLevel);
        return $"{lane} 通道队列使用率 {percent:F1}%（{metrics.Depth}/{metrics.Capacity}，{level}），{eta}";
    }

    /// <summary>执行一次水位评估；返回当前处于警告/严重状态的通道数。供后台循环与测试直接调用。</summary>
    public int Evaluate()
    {
        var now = _clock();
        lock (_sync)
        {
            var alerts = new List<RealtimeCapacityAlert>();
            foreach (var lane in MonitoredLanes)
            {
                var metrics = _bus.LaneMetrics(lane);
                var level = metrics.Capacity > 0 ? metrics.CapacityLevel : RealtimeCapacityLevel.Normal;
                var index = (int)lane;
                var previous = _lastLevels[index];
                if (level is RealtimeCapacityLevel.Warning or RealtimeCapacityLevel.Critical)
                {
                    var message = FormatMessage(lane, metrics);
                    var alert = new RealtimeCapacityAlert(lane, level, metrics.UsageRatio, metrics.Depth, metrics.Capacity,
                        metrics.EstimatedFullSeconds, now, message);
                    alerts.Add(alert);
                    if (previous != level)
                        _logger.LogWarning("实时总线容量预警 [{Code}] {Message}", WarningCode(lane, level), message);
                }
                else if (previous is RealtimeCapacityLevel.Warning or RealtimeCapacityLevel.Critical)
                {
                    _logger.LogInformation("实时总线容量恢复 {Lane} 通道当前{Level}（使用率 {Percent:F1}%，{Depth}/{Capacity}）",
                        lane, RealtimeCapacityPolicy.Describe(level), metrics.UsageRatio * 100, metrics.Depth, metrics.Capacity);
                }
                _lastLevels[index] = level;
            }
            _alerts = alerts;
            Interlocked.Exchange(ref _lastEvaluationTs, now);
            Interlocked.Increment(ref _evaluations);
            return alerts.Count;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Evaluate();
        using var timer = new PeriodicTimer(CheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                Evaluate();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}