using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Scada.Core.Observability;

public sealed record DatabaseOperationMetric(
    string Operation,
    long Successes,
    long Failures,
    double TotalDurationMs,
    double LastDurationMs)
{
    public long Total => Successes + Failures;
    public double AverageDurationMs => Total == 0 ? 0 : TotalDurationMs / Total;
}

/// <summary>
/// 数据库关键操作指标：同时写入 System.Diagnostics.Metrics（供 OTLP 导出）与进程内快照
/// （供 /metrics 的 Prometheus 文本渲染）。标签只允许固定操作名与 success/failure，
/// 不带任何测点名称、表名或 SQL，避免高基数。
/// </summary>
public static class DatabaseMetrics
{
    public const string HistoryWrite = "history.write";
    public const string HistorySpool = "history.spool";
    public const string MigrationApply = "migration.apply";
    public const string GatewayInbox = "gateway.inbox";
    public const string ControlAudit = "control.audit";

    private static readonly Meter Meter = new(ScadaTelemetry.MeterName, "1.0.0");
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>(
        "scada.db.operations", "{operation}", "数据库关键操作次数");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>(
        "scada.db.failures", "{operation}", "数据库关键操作失败次数");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        "scada.db.operation.duration", "ms", "数据库关键操作耗时");
    private static readonly ConcurrentDictionary<string, OperationState> States = new(StringComparer.Ordinal);

    public static void Record(string operation, bool success, double durationMs)
    {
        if (string.IsNullOrWhiteSpace(operation)) operation = "unknown";
        else operation = operation.Trim().ToLowerInvariant();
        if (!double.IsFinite(durationMs) || durationMs < 0) durationMs = 0;

        var tags = new KeyValuePair<string, object?>[]
        {
            new("operation", operation),
            new("result", success ? "success" : "failure"),
        };
        Operations.Add(1, tags[0], tags[1]);
        Duration.Record(durationMs, tags[0]);
        if (!success) Failures.Add(1, tags[0]);

        var state = States.GetOrAdd(operation, static _ => new OperationState());
        state.Record(success, durationMs);
    }

    public static IReadOnlyList<DatabaseOperationMetric> Snapshot() =>
        States.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => x.Value.Snapshot(x.Key))
            .ToArray();

    private sealed class OperationState
    {
        private readonly object _gate = new();
        private long _successes, _failures;
        private double _totalMs, _lastMs;

        public void Record(bool success, double durationMs)
        {
            lock (_gate)
            {
                if (success) _successes++;
                else _failures++;
                _totalMs += durationMs;
                _lastMs = durationMs;
            }
        }

        public DatabaseOperationMetric Snapshot(string operation)
        {
            lock (_gate) return new(operation, _successes, _failures, _totalMs, _lastMs);
        }
    }
}
