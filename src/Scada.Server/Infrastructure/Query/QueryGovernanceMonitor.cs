using System.Diagnostics;
using System.Diagnostics.Metrics;
using Scada.Core.Observability;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Infrastructure.Query;

public sealed record QueryGovernanceSnapshot(
    long GovernedRequests,
    long OversizedResponses,
    long SlowResponses,
    long TotalResponseBytes,
    long MaxResponseBytes,
    double LastQueryTimeMs,
    long ExportJobsQueued,
    long ExportJobsCompleted,
    long ExportJobsFailed);

/// <summary>
/// 查询体积与导出任务的进程级监控：既进 Serilog 告警，也进 OTel Meter 与 /metrics Prometheus 文本，
/// 便于对"任何接口响应超过设定大小"配置告警规则。
/// </summary>
public sealed class QueryGovernanceMonitor
{
    private static readonly Meter Meter = new(ScadaTelemetry.MeterName, "1.0.0");
    private static readonly Counter<long> OversizedCounter = Meter.CreateCounter<long>("scada.query.oversized_responses");
    private static readonly Histogram<long> ResponseBytesHistogram = Meter.CreateHistogram<long>("scada.query.response_bytes");
    private static readonly Histogram<double> DurationHistogram = Meter.CreateHistogram<double>("scada.query.duration_ms");

    private long _governedRequests;
    private long _oversizedResponses;
    private long _slowResponses;
    private long _totalResponseBytes;
    private long _maxResponseBytes;
    private double _lastQueryTimeMs;
    private long _exportJobsQueued;
    private long _exportJobsCompleted;
    private long _exportJobsFailed;

    public void RecordRequest(string route, long bytes, double elapsedMs, int limitBytes, int slowThresholdMs,
        ILogger logger)
    {
        Interlocked.Increment(ref _governedRequests);
        Interlocked.Add(ref _totalResponseBytes, bytes);
        long max;
        do
        {
            max = Interlocked.Read(ref _maxResponseBytes);
            if (bytes <= max) break;
        } while (Interlocked.CompareExchange(ref _maxResponseBytes, bytes, max) != max);
        Volatile.Write(ref _lastQueryTimeMs, elapsedMs);
        DurationHistogram.Record(elapsedMs, new KeyValuePair<string, object?>("route", route));
        ResponseBytesHistogram.Record(bytes, new KeyValuePair<string, object?>("route", route));

        if (bytes > limitBytes)
        {
            Interlocked.Increment(ref _oversizedResponses);
            OversizedCounter.Add(1, new KeyValuePair<string, object?>("route", route));
            logger.LogWarning("查询响应超限告警：{Route} 响应 {Bytes} 字节，超过阈值 {Limit} 字节，耗时 {ElapsedMs} ms",
                route, bytes, limitBytes, PageLimits.FormatMs(elapsedMs));
        }
        if (elapsedMs >= slowThresholdMs)
        {
            Interlocked.Increment(ref _slowResponses);
            logger.LogWarning("慢查询告警：{Route} 耗时 {ElapsedMs} ms，响应 {Bytes} 字节",
                route, PageLimits.FormatMs(elapsedMs), bytes);
        }
    }

    public void ExportQueued() => Interlocked.Increment(ref _exportJobsQueued);
    public void ExportCompleted() => Interlocked.Increment(ref _exportJobsCompleted);
    public void ExportFailed() => Interlocked.Increment(ref _exportJobsFailed);

    public QueryGovernanceSnapshot Snapshot() => new(
        Interlocked.Read(ref _governedRequests),
        Interlocked.Read(ref _oversizedResponses),
        Interlocked.Read(ref _slowResponses),
        Interlocked.Read(ref _totalResponseBytes),
        Interlocked.Read(ref _maxResponseBytes),
        Volatile.Read(ref _lastQueryTimeMs),
        Interlocked.Read(ref _exportJobsQueued),
        Interlocked.Read(ref _exportJobsCompleted),
        Interlocked.Read(ref _exportJobsFailed));
}
