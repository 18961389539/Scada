using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.IncidentReplay;

/// <summary>一次故障捕获的原始数据（前段 + 后段），由录制器在窗口结束后冻结产出。</summary>
public sealed record IncidentCaptureData(
    IncidentTrigger Trigger,
    long WindowFromTs,
    long WindowToTs,
    IReadOnlyList<IncidentSample> Samples,
    IReadOnlyList<IncidentGap> Gaps,
    IncidentPrecision Precision);

/// <summary>进行中的捕获会话。线程安全由录制器锁保护，外部只读 <see cref="Trigger"/> 与窗口。</summary>
public sealed class IncidentCapture
{
    internal IncidentCapture(IncidentTrigger trigger, long windowFromTs, long windowToTs)
    {
        Trigger = trigger;
        WindowFromTs = windowFromTs;
        WindowToTs = windowToTs;
    }

    public IncidentTrigger Trigger { get; }
    public long WindowFromTs { get; }
    public long WindowToTs { get; }
    internal List<IncidentSample> PreSamples { get; } = [];
    internal List<IncidentSample> PostSamples { get; } = [];
    internal List<IncidentGap> Gaps { get; } = [];
    public bool Sealed { get; internal set; }
}

/// <summary>
/// 故障行车记录仪：常驻环形缓冲保存故障前 60 秒原始采样，触发后继续录 120 秒。
/// - 只消费 <see cref="IRealtimeBus.SubscribeHistory"/> 的只读通道，不持有任何写控制依赖。
/// - 环形缓冲淘汰、相邻样本间隔异常、样本超限均写入显式 <see cref="IncidentGap"/>，永不插值或补齐。
/// - 时间戳直接沿用 <see cref="TagValue.Ts"/>（原始采样时间），不生成更高精度的时间网格。
/// </summary>
public sealed class IncidentRecorder : BackgroundService
{
    private readonly IRealtimeBus _bus;
    private readonly IncidentOptions _options;
    private readonly Func<long> _clock;
    private readonly ILogger<IncidentRecorder>? _logger;
    private readonly object _gate = new();
    private readonly IncidentSample?[] _ring;
    private readonly List<IncidentCapture> _active = [];
    private int _head;
    private int _count;
    private long _lastBusRejected;
    private long _ringEvictions;

    public IncidentRecorder(IRealtimeBus bus, IOptions<IncidentOptions> options, ILogger<IncidentRecorder>? logger = null)
        : this(bus, options, logger, ScadaTime.NowMs)
    {
    }

    internal IncidentRecorder(IRealtimeBus bus, IOptions<IncidentOptions> options, ILogger<IncidentRecorder>? logger, Func<long> clock)
    {
        _bus = bus;
        _options = options.Value;
        _logger = logger;
        _clock = clock;
        _ring = new IncidentSample?[Math.Max(16, _options.MaxSamples)];
    }

    public int BufferedSamples { get { lock (_gate) return _count; } }
    public int ActiveCaptures { get { lock (_gate) return _active.Count; } }
    public long RingEvictions => Interlocked.Read(ref _ringEvictions);

    /// <summary>写入一条原始采样。真实路径由总线消费循环调用，测试可直接注入。</summary>
    public void Publish(TagValue value)
    {
        var sample = new IncidentSample(value.Ts, value.TagId, value.Value, value.Quality,
            value.Text, value.Simulated, value.Source, value.SourceTs);
        Publish(sample);
    }

    internal void Publish(IncidentSample sample)
    {
        lock (_gate)
        {
            Append(sample);
            foreach (var capture in _active)
            {
                if (capture.Sealed) continue;
                if (sample.Ts >= capture.WindowFromTs && sample.Ts <= capture.Trigger.TriggerTs)
                    // 触发瞬间之前（含迟到到达）的样本补进前段，保证前 60 秒窗口完整。
                    capture.PreSamples.Add(sample);
                else if (sample.Ts > capture.Trigger.TriggerTs && sample.Ts <= capture.WindowToTs)
                    capture.PostSamples.Add(sample);
            }
        }
    }

    /// <summary>开始一次捕获：冻结触发前 N 秒环形缓冲，并持续接收触发后 M 秒样本。</summary>
    public IncidentCapture BeginCapture(IncidentTrigger trigger)
    {
        var preMs = Math.Max(1, _options.PreRollSeconds) * 1000L;
        var postMs = Math.Max(1, _options.PostRollSeconds) * 1000L;
        var from = trigger.TriggerTs - preMs;
        var to = trigger.TriggerTs + postMs;
        lock (_gate)
        {
            var capture = new IncidentCapture(trigger, from, to);
            // _head 始终指向最旧样本；未回绕与已回绕两种状态均按 (_head + i) % capacity 顺序遍历。
            for (var i = 0; i < _count; i++)
            {
                var sample = _ring[(_head + i) % _ring.Length];
                if (sample is not null && sample.Ts >= from && sample.Ts <= trigger.TriggerTs)
                    capture.PreSamples.Add(sample);
            }
            if (capture.PreSamples.Count == 0)
                capture.Gaps.Add(new IncidentGap(from, trigger.TriggerTs, "pre-roll-no-samples", "触发前窗口内没有原始采样，可能是刚启动或采集中断"));
            _active.Add(capture);
            return capture;
        }
    }

    /// <summary>到期封存捕获并返回原始样本、缺口与真实精度。可重复调用，返回同一份冻结结果。</summary>
    public IncidentCaptureData? SealCapture(IncidentCapture capture)
    {
        lock (_gate)
        {
            if (capture.Sealed) return null;
            capture.Sealed = true;
            _active.Remove(capture);
        }
        var samples = MergeSamples(capture.PreSamples, capture.PostSamples);
        var gaps = MergeGaps(capture.Gaps, DetectIntervalGaps(samples, capture.WindowFromTs, capture.WindowToTs));
        return new IncidentCaptureData(capture.Trigger, capture.WindowFromTs, capture.WindowToTs,
            samples, gaps, IncidentPrecisionCalculator.Compute(samples, _options.GapIntervalFactor));
    }

    /// <summary>推进时钟：裁剪过旧缓冲、观测总线拒收缺口并封存已到期的捕获。由后台循环与测试调用。</summary>
    public IReadOnlyList<IncidentCaptureData> Advance(long now)
    {
        var sealedResults = new List<IncidentCaptureData>();
        lock (_gate)
        {
            var keepFrom = now - Math.Max(1, _options.PreRollSeconds) * 1000L - 5_000L;
            var pruned = 0;
            long? firstPrunedTs = null;
            long? lastPrunedTs = null;
            while (_count > 0)
            {
                var oldest = _ring[_head];
                if (oldest is null || oldest.Ts >= keepFrom) break;
                firstPrunedTs ??= oldest.Ts;
                lastPrunedTs = oldest.Ts;
                _ring[_head] = null;
                _head = (_head + 1) % _ring.Length;
                _count--;
                pruned++;
            }
            if (pruned > 0)
            {
                Interlocked.Add(ref _ringEvictions, pruned);
                foreach (var capture in _active)
                    if (!capture.Sealed && firstPrunedTs is long from && lastPrunedTs is long to)
                        capture.Gaps.Add(new IncidentGap(from, to, "ring-buffer-eviction",
                            $"环形缓冲淘汰 {pruned} 条超出故障前窗口的旧样本"));
            }
            // 总线历史通道拒收是明确的采集缺口，登记到所有进行中的捕获，不猜测丢失条数。
            var rejected = _bus.HistoryRejected + _bus.HistoryGapRejected;
            if (rejected > _lastBusRejected)
            {
                var delta = rejected - _lastBusRejected;
                foreach (var capture in _active)
                    if (!capture.Sealed)
                        capture.Gaps.Add(new IncidentGap(now - 1000, now, "bus-history-rejected",
                            $"实时总线历史通道新增拒收 {delta} 条，原始采样可能缺失"));
            }
            _lastBusRejected = rejected;

            foreach (var capture in _active.ToArray())
            {
                if (capture.Sealed || now < capture.WindowToTs) continue;
                capture.Sealed = true;
                _active.Remove(capture);
                var samples = MergeSamples(capture.PreSamples, capture.PostSamples);
                var gaps = MergeGaps(capture.Gaps, DetectIntervalGaps(samples, capture.WindowFromTs, capture.WindowToTs, _options.GapIntervalFactor));
                sealedResults.Add(new IncidentCaptureData(capture.Trigger, capture.WindowFromTs, capture.WindowToTs,
                    samples, gaps, IncidentPrecisionCalculator.Compute(samples, _options.GapIntervalFactor)));
            }
        }
        return sealedResults;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = _bus.SubscribeHistory();
        _lastBusRejected = _bus.HistoryRejected + _bus.HistoryGapRejected;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        var pump = Task.Run(async () =>
        {
            try
            {
                while (await reader.WaitToReadAsync(stoppingToken))
                {
                    while (reader.TryRead(out var value)) Publish(value);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }, stoppingToken);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var sealedCaptures = Advance(_clock());
                foreach (var capture in sealedCaptures)
                {
                    _logger?.LogInformation("故障捕获窗口结束：{Kind} {From}–{To}，样本 {Count} 条，缺口 {Gaps} 段",
                        capture.Trigger.Kind, capture.WindowFromTs, capture.WindowToTs, capture.Samples.Count, capture.Gaps.Count);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            try { await pump; } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    private void Append(IncidentSample sample)
    {
        if (_count == _ring.Length)
        {
            _ring[_head] = sample;
            _head = (_head + 1) % _ring.Length;
            Interlocked.Increment(ref _ringEvictions);
            foreach (var capture in _active)
                if (!capture.Sealed)
                    capture.Gaps.Add(new IncidentGap(sample.Ts, sample.Ts, "ring-buffer-capacity",
                        "环形缓冲达到条数上限，最旧样本被覆盖"));
            return;
        }
        _ring[(_head + _count) % _ring.Length] = sample;
        _count++;
    }

    private static List<IncidentSample> MergeSamples(List<IncidentSample> pre, List<IncidentSample> post)
    {
        var all = new List<IncidentSample>(pre.Count + post.Count);
        all.AddRange(pre);
        all.AddRange(post);
        all.Sort(static (a, b) =>
        {
            var c = a.Ts.CompareTo(b.Ts);
            return c != 0 ? c : a.TagId.CompareTo(b.TagId);
        });
        return all;
    }

    internal static IReadOnlyList<IncidentGap> DetectIntervalGaps(
        IReadOnlyList<IncidentSample> samples, long windowFromTs, long windowToTs, int gapFactor = 3)
    {
        if (samples.Count == 0) return [];
        var nominal = IncidentPrecisionCalculator.Compute(samples, gapFactor).NominalSampleIntervalMs;
        if (nominal is null || nominal <= 0) return [];
        var threshold = Math.Max(1, nominal.Value * Math.Max(1, gapFactor));
        // 按全部样本时间点检测：多测点交错时任意相邻采样超过阈值都作为明确缺口，绝不补中间点。
        var gaps = new List<IncidentGap>();
        for (var i = 1; i < samples.Count; i++)
        {
            var delta = samples[i].Ts - samples[i - 1].Ts;
            if (delta > threshold)
                gaps.Add(new IncidentGap(samples[i - 1].Ts, samples[i].Ts, "sampling-interval-gap",
                    $"相邻原始采样间隔 {delta}ms 超过标称间隔 {nominal}ms 的 {gapFactor} 倍"));
        }
        if (samples[0].Ts - windowFromTs > threshold)
            gaps.Add(new IncidentGap(windowFromTs, samples[0].Ts, "window-start-gap", "窗口起点之后才有首条采样"));
        if (windowToTs - samples[^1].Ts > threshold)
            gaps.Add(new IncidentGap(samples[^1].Ts, windowToTs, "window-end-gap", "窗口结束前最后一条采样之后无数据"));
        return gaps;
    }

    private static IReadOnlyList<IncidentGap> MergeGaps(
        IReadOnlyList<IncidentGap> explicitGaps, IReadOnlyList<IncidentGap> detectedGaps)
    {
        var all = explicitGaps.Concat(detectedGaps)
            .OrderBy(x => x.FromTs).ThenBy(x => x.ToTs)
            .ToList();
        var merged = new List<IncidentGap>();
        foreach (var gap in all)
        {
            if (merged.Count > 0 && gap.FromTs <= merged[^1].ToTs + 1 &&
                string.Equals(gap.Reason, merged[^1].Reason, StringComparison.Ordinal))
            {
                var prev = merged[^1];
                merged[^1] = prev with { ToTs = Math.Max(prev.ToTs, gap.ToTs) };
            }
            else merged.Add(gap);
        }
        return merged;
    }
}

/// <summary>按原始采样计算真实精度。中位数按相邻时间点统计，只描述实际采集间隔，不虚构统一时间网格。</summary>
public static class IncidentPrecisionCalculator
{
    public static IncidentPrecision Compute(IReadOnlyList<IncidentSample> samples, int gapFactor = 3)
    {
        if (samples.Count < 2) return new IncidentPrecision();
        var ordered = samples.Select(x => x.Ts).Distinct().Order().ToArray();
        if (ordered.Length < 2) return new IncidentPrecision();
        var deltas = new List<long>(ordered.Length - 1);
        for (var i = 1; i < ordered.Length; i++)
        {
            var d = ordered[i] - ordered[i - 1];
            if (d > 0 && d < Math.Max(1, gapFactor) * 1000L) deltas.Add(d);
        }
        if (deltas.Count == 0) return new IncidentPrecision();
        deltas.Sort();
        var min = deltas[0];
        var max = deltas[^1];
        var median = deltas[deltas.Count / 2];
        return new IncidentPrecision(median, min, max, median,
            "original-sample-timestamp", false,
            "时间戳全部来自原始采样；索引单位为原始采样时刻，缺失区间明确标记，不插值、不重采样、不补齐。");
    }
}
