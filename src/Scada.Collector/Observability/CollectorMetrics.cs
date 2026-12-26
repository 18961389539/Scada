
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Observability;

public sealed record CollectorLatencyPercentiles(string Protocol, int Samples, double P50Ms, double P95Ms, double P99Ms);
public sealed record CollectorProtocolReliability(string Protocol, long Polls, long PollFailures, double ReadFailureRate,
    long LostPoints, long Commands, long CommandFailures, long WriteDurationCount, double WriteDurationAvgMs,
    long PollTimeouts = 0);

/// <summary>
/// 采集侧指标。诊断 DTO 只服务人看的面板，趋势与告警需要可聚合的时间序列：
/// 这里把采集耗时、失败分类、命令结果和总线等待暴露成 Meter，未挂监听器时几乎没有开销。
/// </summary>
public static class CollectorMetrics
{
    private const int LatencyWindowSize = 2048;
    private static readonly object LatencyGate = new();
    private static readonly Dictionary<ProtocolType, Queue<double>> ProtocolLatencies = new();
    private static readonly Queue<double> AllLatencies = new();
    private static readonly Meter Meter = new("Scada.Collector", "1.0");
    private static readonly Counter<long> Polls = Meter.CreateCounter<long>("scada.collector.polls", "{poll}", "采集轮次");
    private static readonly Counter<long> DegradedPolls = Meter.CreateCounter<long>("scada.collector.polls.degraded", "{poll}", "连接正常但存在坏点的采集轮次");
    private static readonly Histogram<double> PollDuration = Meter.CreateHistogram<double>("scada.collector.poll.duration", "ms", "单档采集耗时（含驱动往返）");
    private static readonly Counter<long> PollFailures = Meter.CreateCounter<long>("scada.collector.poll.failures", "{poll}", "采集失败轮次（按错误类别）");
    private static readonly Histogram<double> BusWait = Meter.CreateHistogram<double>("scada.collector.bus.wait", "ms", "共享总线排队等待");
    private static readonly Histogram<double> StageDuration = Meter.CreateHistogram<double>("scada.collector.stage.duration", "ms", "采集各阶段耗时（排队/传输/解码/回读）");
    private static readonly Counter<long> Commands = Meter.CreateCounter<long>("scada.collector.commands", "{command}", "写命令结果");
    private static readonly Counter<long> Lost = Meter.CreateCounter<long>("scada.collector.points.lost", "{point}", "采集失败未获得有效样本的测点数");
    private static readonly Histogram<double> WriteDuration = Meter.CreateHistogram<double>("scada.collector.write.duration", "ms", "设备写入及回读耗时");
    private static readonly ConcurrentDictionary<ProtocolType, ReliabilityState> Reliability = new();
    private static readonly ObservableGauge<double> PollLatencyP50 = Meter.CreateObservableGauge(
        "scada.collector.latency.p50", () => LatencyMeasurements(static x => x.P50Ms), "ms", "采集延迟 P50（按协议，滑动窗口）");
    private static readonly ObservableGauge<double> PollLatencyP95 = Meter.CreateObservableGauge(
        "scada.collector.latency.p95", () => LatencyMeasurements(static x => x.P95Ms), "ms", "采集延迟 P95（按协议，滑动窗口）");
    private static readonly ObservableGauge<double> PollLatencyP99 = Meter.CreateObservableGauge(
        "scada.collector.latency.p99", () => LatencyMeasurements(static x => x.P99Ms), "ms", "采集延迟 P99（按协议，滑动窗口）");

    private static IEnumerable<Measurement<double>> LatencyMeasurements(Func<CollectorLatencyPercentiles, double> selector) =>
        Snapshot().Select(x => new Measurement<double>(selector(x), new KeyValuePair<string, object?>("protocol", x.Protocol)));

    public static void Polled(ProtocolType protocol, double durationMs, int badPoints)
    {
        var tag = new KeyValuePair<string, object?>("protocol", protocol.ToString());
        Polls.Add(1, tag);
        PollDuration.Record(durationMs, tag);
        Reliability.GetOrAdd(protocol, static _ => new()).Polls();
        if (double.IsFinite(durationMs) && durationMs >= 0) RecordLatency(protocol, durationMs);
        if (badPoints > 0) DegradedPolls.Add(1, tag);
    }

    public static void PollFailed(ProtocolType protocol, CollectorErrorKind kind)
    {
        Reliability.GetOrAdd(protocol, static _ => new()).Failures(kind == CollectorErrorKind.Timeout);
        PollFailures.Add(1,
            new KeyValuePair<string, object?>("protocol", protocol.ToString()),
            new KeyValuePair<string, object?>("kind", kind.ToString()));
    }

    public static void BusQueued(ProtocolType protocol, double waitMs) =>
        BusWait.Record(waitMs, new KeyValuePair<string, object?>("protocol", protocol.ToString()));

    public static void Staged(ProtocolType protocol, string stage, double durationMs) =>
        StageDuration.Record(durationMs,
            new KeyValuePair<string, object?>("protocol", protocol.ToString()),
            new KeyValuePair<string, object?>("stage", stage));

    public static void Commanded(ProtocolType protocol, string outcome, double durationMs = 0)
    {
        if (!double.IsFinite(durationMs) || durationMs < 0) durationMs = 0;
        Reliability.GetOrAdd(protocol, static _ => new()).Command(outcome == nameof(GatewayCommandOutcome.Confirmed), durationMs);
        if (durationMs > 0)
            WriteDuration.Record(durationMs, new KeyValuePair<string, object?>("protocol", protocol.ToString()),
                new KeyValuePair<string, object?>("outcome", outcome));
        Commands.Add(1,
            new KeyValuePair<string, object?>("protocol", protocol.ToString()),
            new KeyValuePair<string, object?>("outcome", outcome));
    }

    public static void PointsLost(ProtocolType protocol, int count = 1)
    {
        if (count <= 0) return;
        Reliability.GetOrAdd(protocol, static _ => new()).Lost(count);
        Lost.Add(count, new KeyValuePair<string, object?>("protocol", protocol.ToString()));
    }

    public static IReadOnlyList<CollectorProtocolReliability> SnapshotReliability() =>
        Enum.GetValues<ProtocolType>().Select(protocol =>
        {
            var s = Reliability.TryGetValue(protocol, out var found) ? found.Snapshot() : ReliabilitySnapshot.Empty;
            var attempts = s.Polls + s.Failures;
            return new CollectorProtocolReliability(protocol.ToString(), s.Polls, s.Failures,
                attempts == 0 ? 0 : s.Failures / (double)attempts, s.LostPoints, s.Commands, s.CommandFailures,
                s.WriteDurationCount, s.WriteDurationCount == 0 ? 0 : s.WriteDurationSumMs / s.WriteDurationCount,
                s.Timeouts);
        }).ToArray();

    public static IReadOnlyList<CollectorLatencyPercentiles> Snapshot()
    {
        lock (LatencyGate)
        {
            var result = new List<CollectorLatencyPercentiles>(Enum.GetValues<ProtocolType>().Length + 1)
            {
                Percentiles("all", AllLatencies)
            };
            foreach (var protocol in Enum.GetValues<ProtocolType>())
            {
                if (ProtocolLatencies.TryGetValue(protocol, out var samples) && samples.Count > 0)
                    result.Add(Percentiles(protocol.ToString(), samples));
                else
                    result.Add(new(protocol.ToString(), 0, 0, 0, 0));
            }
            return result;
        }
    }

    private static void RecordLatency(ProtocolType protocol, double durationMs)
    {
        lock (LatencyGate)
        {
            if (!ProtocolLatencies.TryGetValue(protocol, out var samples))
                ProtocolLatencies[protocol] = samples = new();
            EnqueueBounded(samples, durationMs);
            EnqueueBounded(AllLatencies, durationMs);
        }
    }

    private static void EnqueueBounded(Queue<double> samples, double value)
    {
        samples.Enqueue(value);
        while (samples.Count > LatencyWindowSize) samples.Dequeue();
    }

    private static CollectorLatencyPercentiles Percentiles(string protocol, Queue<double> samples)
    {
        if (samples.Count == 0) return new(protocol, 0, 0, 0, 0);
        var sorted = samples.ToArray();
        Array.Sort(sorted);
        return new(protocol, sorted.Length, Quantile(sorted, 0.50), Quantile(sorted, 0.95), Quantile(sorted, 0.99));
    }

    private static double Quantile(double[] sorted, double percentile) =>
        sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * percentile) - 1, 0, sorted.Length - 1)];

    private sealed class ReliabilityState
    {
        private long _polls, _failures, _timeouts, _lost, _commands, _commandFailures, _writeCount, _writeSumBits;
        public void Polls() => Interlocked.Increment(ref _polls);
        public void Failures(bool timeout = false)
        {
            Interlocked.Increment(ref _failures);
            if (timeout) Interlocked.Increment(ref _timeouts);
        }
        public void Lost(int count) { if (count > 0) Interlocked.Add(ref _lost, count); }
        public void Command(bool success, double durationMs)
        {
            Interlocked.Increment(ref _commands);
            if (!success) Interlocked.Increment(ref _commandFailures);
            if (durationMs <= 0) return;
            Interlocked.Increment(ref _writeCount);
            while (true)
            {
                var current = Interlocked.Read(ref _writeSumBits);
                var next = BitConverter.DoubleToInt64Bits(BitConverter.Int64BitsToDouble(current) + durationMs);
                if (Interlocked.CompareExchange(ref _writeSumBits, next, current) == current) break;
            }
        }
        public ReliabilitySnapshot Snapshot() => new(Interlocked.Read(ref _polls), Interlocked.Read(ref _failures),
            Interlocked.Read(ref _lost), Interlocked.Read(ref _commands), Interlocked.Read(ref _commandFailures),
            Interlocked.Read(ref _writeCount), BitConverter.Int64BitsToDouble(Interlocked.Read(ref _writeSumBits)),
            Interlocked.Read(ref _timeouts));
    }

    private sealed record ReliabilitySnapshot(long Polls, long Failures, long LostPoints, long Commands,
        long CommandFailures, long WriteDurationCount, double WriteDurationSumMs, long Timeouts = 0)
    {
        public static readonly ReliabilitySnapshot Empty = new(0, 0, 0, 0, 0, 0, 0, 0);
    }
}
