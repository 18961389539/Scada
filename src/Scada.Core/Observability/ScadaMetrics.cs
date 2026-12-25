using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Scada.Core.Models;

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
    private static readonly Counter<long> ControlRequests = Meter.CreateCounter<long>("scada.control.requests", "{request}", "控制请求数（按结果）");
    private static readonly Counter<long> ControlInterlocks = Meter.CreateCounter<long>("scada.control.interlock.failures", "{request}", "联锁/许可/挂牌等安全条件拒绝数");
    private static readonly Counter<long> ControlTimeouts = Meter.CreateCounter<long>("scada.control.device.timeouts", "{request}", "控制设备/反馈超时数");
    private static readonly Counter<long> ControlDuplicates = Meter.CreateCounter<long>("scada.control.duplicate.commands", "{request}", "重复控制命令数");
    private static readonly Histogram<double> ControlResponse = Meter.CreateHistogram<double>("scada.control.response.duration", "ms", "控制请求平均响应时间");
    private static readonly Counter<long> SignalRInbound = Meter.CreateCounter<long>("scada.signalr.messages.in", "{message}", "SignalR 入站消息");
    private static readonly Counter<long> SignalROutbound = Meter.CreateCounter<long>("scada.signalr.messages.out", "{message}", "SignalR 出站消息");
    private static long _controlRequests, _controlSucceeded, _controlFailed, _controlRejected, _controlDuplicate, _controlInterlock, _controlTimeouts;
    private static long _controlDurationBits, _signalrIn, _signalrOut;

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

    /// <summary>控制结果归类计数：成功、失败、拒绝、重复、联锁失败、设备超时与响应耗时；不记录测点名或口令。</summary>
    public static void RecordControl(bool success, GatewayCommandOutcome? outcome, bool pending, bool hasRefusals,
        string? errorCode, string? message, double durationMs)
    {
        if (!double.IsFinite(durationMs) || durationMs < 0) durationMs = 0;
        Interlocked.Increment(ref _controlRequests);
        AddDouble(ref _controlDurationBits, durationMs);
        ControlResponse.Record(durationMs);
        if (success) Interlocked.Increment(ref _controlSucceeded);
        else if (pending) { }
        else if (outcome == GatewayCommandOutcome.NotSent) Interlocked.Increment(ref _controlRejected);
        else Interlocked.Increment(ref _controlFailed);
        var duplicate = errorCode is "control.approval_duplicate" or "control.command.payload_conflict" or "control.momentary.command_id_used";
        if (duplicate) { Interlocked.Increment(ref _controlDuplicate); ControlDuplicates.Add(1); }
        var interlock = errorCode is not null && (errorCode.StartsWith("permit.", StringComparison.Ordinal)
            || errorCode.StartsWith("lockout.", StringComparison.Ordinal) || errorCode.StartsWith("reference.", StringComparison.Ordinal)
            || errorCode.StartsWith("quality.", StringComparison.Ordinal) || errorCode == "device.local");
        if (interlock) { Interlocked.Increment(ref _controlInterlock); ControlInterlocks.Add(1); }
        if (!success && message is not null && (message.Contains("超时", StringComparison.Ordinal) || message.Contains("timeout", StringComparison.OrdinalIgnoreCase)))
        { Interlocked.Increment(ref _controlTimeouts); ControlTimeouts.Add(1); }
        ControlRequests.Add(1, new KeyValuePair<string, object?>("outcome",
            success ? "success" : pending ? "pending" : outcome == GatewayCommandOutcome.NotSent ? "rejected" : "failed"));
    }

    public static ControlMetricsSnapshot SnapshotControl()
    {
        var requests = Interlocked.Read(ref _controlRequests);
        var totalMs = ReadDouble(ref _controlDurationBits);
        return new(requests, Interlocked.Read(ref _controlSucceeded), Interlocked.Read(ref _controlFailed),
            Interlocked.Read(ref _controlRejected), Interlocked.Read(ref _controlDuplicate),
            Interlocked.Read(ref _controlInterlock), Interlocked.Read(ref _controlTimeouts), totalMs,
            requests == 0 ? 0 : totalMs / requests, requests == 0 ? 0 : Interlocked.Read(ref _controlSucceeded) / (double)requests);
    }

    public static void SignalRMessage(bool inbound, long count = 1)
    {
        if (count <= 0) return;
        if (inbound) { Interlocked.Add(ref _signalrIn, count); SignalRInbound.Add(count); }
        else { Interlocked.Add(ref _signalrOut, count); SignalROutbound.Add(count); }
    }

    public static (long Inbound, long Outbound) SnapshotSignalR() =>
        (Interlocked.Read(ref _signalrIn), Interlocked.Read(ref _signalrOut));

    private static void AddDouble(ref long bits, double value)
    {
        while (true)
        {
            var current = Interlocked.Read(ref bits);
            var next = BitConverter.DoubleToInt64Bits(BitConverter.Int64BitsToDouble(current) + value);
            if (Interlocked.CompareExchange(ref bits, next, current) == current) return;
        }
    }

    private static double ReadDouble(ref long bits) => BitConverter.Int64BitsToDouble(Interlocked.Read(ref bits));
}

public sealed record ControlMetricsSnapshot(long Requests, long Succeeded, long Failed, long Rejected,
    long DuplicateCommands, long InterlockFailures, long DeviceTimeouts, double TotalResponseMs,
    double AverageResponseMs, double SuccessRate);
