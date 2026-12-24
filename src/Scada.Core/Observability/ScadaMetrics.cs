using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Scada.Core.Observability;

/// <summary>
/// 运行链路的通用 OTel 指标。只使用固定状态/通道/网关编号标签，绝不携带测点名称或原始地址。
/// </summary>
public static class ScadaMetrics
{
    private static readonly Meter Meter = new(ScadaTelemetry.MeterName, "1.0.0");
    private static readonly Counter<long> AlarmQueueRejectedCounter = Meter.CreateCounter<long>(
        "scada.alarm.queue.rejected", "{sample}", "报警队列拒收的采样数");
    private static readonly Counter<long> HistoryWriteFailuresCounter = Meter.CreateCounter<long>(
        "scada.history.write.failures", "{batch}", "历史写入失败批次数");
    private static readonly ConcurrentDictionary<int, (long Batches, long Bytes)> GatewayBacklog = new();
    private static readonly ObservableGauge<long> GatewayBacklogBatches = Meter.CreateObservableGauge(
        "scada.gateway.backlog.batches",
        static () => GatewayBacklog.Select(x => new Measurement<long>(Math.Max(0, x.Value.Batches),
            new KeyValuePair<string, object?>("gateway_id", x.Key))),
        "batch", "网关待上传积压批次数（心跳观测）");
    private static readonly ObservableGauge<long> GatewayBacklogBytes = Meter.CreateObservableGauge(
        "scada.gateway.backlog.bytes",
        static () => GatewayBacklog.Select(x => new Measurement<long>(Math.Max(0, x.Value.Bytes),
            new KeyValuePair<string, object?>("gateway_id", x.Key))),
        "By", "网关待上传积压字节数（心跳观测）");

    public static void AlarmQueueRejected(long count = 1)
    {
        if (count > 0) AlarmQueueRejectedCounter.Add(count);
    }

    public static void HistoryWriteFailed(long count = 1)
    {
        if (count > 0) HistoryWriteFailuresCounter.Add(count);
    }

    public static void RecordGatewayBacklog(int gatewayId, long batches, long bytes) =>
        GatewayBacklog[gatewayId] = (Math.Max(0, batches), Math.Max(0, bytes));
}
