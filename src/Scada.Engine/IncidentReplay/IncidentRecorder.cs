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
    IncidentPrecision Precision,
    string CaptureId = "")
{
    /// <summary>逐测点采样画像（配置周期/实际周期/最大间隔/抖动/缺口/过期状态/可信度）。</summary>
    public IReadOnlyList<IncidentTagProfile> TagProfiles { get; init; } = [];
    /// <summary>冷却窗口内被并入本次捕获的其他触发，作为合并记录随故障包保留。</summary>
    public IReadOnlyList<IncidentTrigger> MergedTriggers { get; init; } = [];
}

/// <summary>进行中的捕获会话。线程安全由录制器锁保护，外部只读 <see cref="Trigger"/> 与窗口。</summary>
public sealed class IncidentCapture
{
    internal IncidentCapture(IncidentTrigger trigger, long windowFromTs, long windowToTs, string? captureId = null)
    {
        CaptureId = string.IsNullOrWhiteSpace(captureId) ? NewCaptureId(trigger.TriggerTs) : captureId;
        Trigger = trigger;
        WindowFromTs = windowFromTs;
        WindowToTs = windowToTs;
    }

    public string CaptureId { get; }
    public IncidentTrigger Trigger { get; }
    public long WindowFromTs { get; }
    public long WindowToTs { get; }
    internal List<IncidentSample> PreSamples { get; } = [];
    internal List<IncidentSample> PostSamples { get; } = [];
    internal List<IncidentGap> Gaps { get; } = [];
    internal List<IncidentTrigger> MergedTriggers { get; } = [];
    internal IReadOnlyDictionary<int, int> ConfiguredPeriods { get; set; } = new Dictionary<int, int>();
    /// <summary>在冷却窗口内被并入本次捕获的其他触发（只读视图，由录制器锁保护写入）。</summary>
    public IReadOnlyList<IncidentTrigger> Merged => MergedTriggers;
    public bool Sealed { get; internal set; }

    public static string NewCaptureId(long triggerTs) => $"cap-{triggerTs}-{Guid.NewGuid():N}";
}

/// <summary>
/// 故障行车记录仪：常驻环形缓冲保存故障前 60 秒原始采样，触发后继续录 120 秒。
/// - 只消费 <see cref="IRealtimeBus.SubscribeHistory"/> 的只读通道，不持有任何写控制依赖。
/// - 只负责采样与缓冲维护（裁剪、缺口登记），不封存也不保存故障包；封存与保存唯一由
///   <see cref="IncidentTriggerService"/> 负责，避免两个后台循环竞争同一捕获导致故障包丢失。
/// - 环形缓冲淘汰、相邻样本间隔异常、样本超限均写入显式 <see cref="IncidentGap"/>，永不插值或补齐。
/// - 每个测点独立按自己的配置采集周期（缺失时退回实际中位间隔）判定缺口、过期与可信度，不用全局间隔一刀切。
/// - 时间戳直接沿用 <see cref="TagValue.Ts"/>（原始采样时间），不生成更高精度的时间网格。
/// </summary>
public sealed class IncidentRecorder : BackgroundService
{
    private readonly IRealtimeBus _bus;
    private readonly IncidentOptions _options;
    private readonly Func<long> _clock;
    private readonly ILogger<IncidentRecorder>? _logger;
    private readonly IIncidentTagPeriodSource? _periodSource;
    private readonly IReadOnlyDictionary<int, int>? _fixedPeriods;
    private readonly object _gate = new();
    private readonly IncidentSample?[] _ring;
    private readonly List<IncidentCapture> _active = [];
    private int _head;
    private int _count;
    private long _lastBusRejected;
    private long _ringEvictions;

    public IncidentRecorder(IRealtimeBus bus, IOptions<IncidentOptions> options, ILogger<IncidentRecorder>? logger = null,
        IIncidentTagPeriodSource? periodSource = null)
        : this(bus, options, logger, ScadaTime.NowMs, periodSource)
    {
    }

    internal IncidentRecorder(IRealtimeBus bus, IOptions<IncidentOptions> options, ILogger<IncidentRecorder>? logger, Func<long> clock,
        IIncidentTagPeriodSource? periodSource = null, IReadOnlyDictionary<int, int>? configuredPeriods = null)
    {
        _bus = bus;
        _options = options.Value;
        _logger = logger;
        _clock = clock;
        _periodSource = periodSource;
        _fixedPeriods = configuredPeriods;
        _ring = new IncidentSample?[Math.Max(16, _options.MaxSamples)];
    }

    public int BufferedSamples { get { lock (_gate) return _count; } }
    public int ActiveCaptures { get { lock (_gate) return _active.Count; } }
    public long RingEvictions => Interlocked.Read(ref _ringEvictions);

    /// <summary>当前进行中的捕获快照（只读副本），供诊断与测试核对合并记录。</summary>
    public IReadOnlyList<IncidentCapture> SnapshotActiveCaptures()
    {
        lock (_gate) return _active.ToArray();
    }

    /// <summary>把冷却窗口内被合并的触发写入进行中的捕获，保留合并记录。</summary>
    public bool AddMergedTrigger(IncidentCapture capture, IncidentTrigger trigger)
    {
        lock (_gate)
        {
            if (capture.Sealed) return false;
            capture.MergedTriggers.Add(trigger);
            return true;
        }
    }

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
        // 在触发瞬间冻结各测点的配置采集周期快照，与工程版本口径一致，后续改配置不影响已开始的捕获。
        var configuredPeriods = SnapshotConfiguredPeriods();
        lock (_gate)
        {
            var capture = new IncidentCapture(trigger, from, to) { ConfiguredPeriods = configuredPeriods };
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
        return BuildSealedData(capture);
    }

    /// <summary>
    /// 只做缓冲维护：裁剪过旧样本、登记总线拒收缺口。录制器自己的后台循环只调用本方法，
    /// 不封存任何捕获；封存是 <see cref="IncidentTriggerService"/> 的唯一职责。
    /// </summary>
    public void Maintain(long now)
    {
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
        }
    }

    /// <summary>
    /// 封存所有到期捕获并返回冻结的原始数据。唯一调用方是 <see cref="IncidentTriggerService"/>；
    /// 录制器后台循环不得调用，避免抢先把捕获移出活动列表导致另一服务拿不到待保存数据。
    /// </summary>
    public IReadOnlyList<IncidentCaptureData> SealDue(long now)
    {
        var sealedResults = new List<IncidentCaptureData>();
        lock (_gate)
        {
            foreach (var capture in _active.ToArray())
            {
                if (capture.Sealed || now < capture.WindowToTs) continue;
                capture.Sealed = true;
                _active.Remove(capture);
                sealedResults.Add(BuildSealedDataLocked(capture));
            }
        }
        return sealedResults;
    }

    /// <summary>兼容入口：维护缓冲并封存到期捕获。后台循环不再使用；仅测试或显式调用。</summary>
    public IReadOnlyList<IncidentCaptureData> Advance(long now)
    {
        Maintain(now);
        return SealDue(now);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = _bus.SubscribeHistory();
        _lastBusRejected = _bus.HistoryRejected + _bus.HistoryGapRejected;
        var maintenanceMs = Math.Max(20, _options.RecorderMaintenanceMs);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(maintenanceMs));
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
                // 录制器只维护缓冲与缺口，绝不封存或丢弃捕获；封存和保存由 IncidentTriggerService 独占。
                Maintain(_clock());
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            try { await pump; } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    private IncidentCaptureData BuildSealedData(IncidentCapture capture)
    {
        lock (_gate)
        {
            // 冻结时仍在锁内复制，避免与 Publish 的并发写入交错。
            return BuildSealedDataLocked(capture);
        }
    }

    private IncidentCaptureData BuildSealedDataLocked(IncidentCapture capture)
    {
        var samples = MergeSamples(capture.PreSamples, capture.PostSamples);
        // 逐测点独立统计周期、抖动、缺口与可信度；缺口阈值取各测点自己的配置周期（缺失时退回实际中位间隔）。
        var analysis = IncidentTagMetrics.Analyze(
            samples, capture.WindowFromTs, capture.WindowToTs, capture.ConfiguredPeriods, _options.GapIntervalFactor);
        var gaps = MergeGaps(capture.Gaps, analysis.Gaps);
        return new IncidentCaptureData(capture.Trigger, capture.WindowFromTs, capture.WindowToTs,
            samples, gaps, IncidentPrecisionCalculator.Compute(samples, _options.GapIntervalFactor), capture.CaptureId)
        {
            TagProfiles = analysis.Profiles,
            MergedTriggers = [.. capture.MergedTriggers]
        };
    }

    private IReadOnlyDictionary<int, int> SnapshotConfiguredPeriods()
    {
        if (_fixedPeriods is not null) return new Dictionary<int, int>(_fixedPeriods);
        if (_periodSource is null) return new Dictionary<int, int>();
        try
        {
            return new Dictionary<int, int>(_periodSource.GetConfiguredPeriods());
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "读取测点配置采集周期失败，本次捕获按各测点实际中位间隔推断缺口阈值");
            return new Dictionary<int, int>();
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
        IReadOnlyList<IncidentSample> samples, long windowFromTs, long windowToTs,
        IReadOnlyDictionary<int, int>? configuredPeriods = null, int gapFactor = 3)
        => IncidentTagMetrics.Analyze(samples, windowFromTs, windowToTs, configuredPeriods, gapFactor).Gaps;

    private static IReadOnlyList<IncidentGap> MergeGaps(
        IReadOnlyList<IncidentGap> explicitGaps, IReadOnlyList<IncidentGap> detectedGaps)
    {
        var all = explicitGaps.Concat(detectedGaps)
            .OrderBy(x => x.FromTs).ThenBy(x => x.ToTs)
            .ToList();
        var merged = new List<IncidentGap>();
        foreach (var gap in all)
        {
            // 只有同一测点（或同为全局缺口）且原因相同、时间相邻的缺口才合并，绝不把不同测点的缺口混在一起。
            if (merged.Count > 0 && gap.FromTs <= merged[^1].ToTs + 1 &&
                string.Equals(gap.Reason, merged[^1].Reason, StringComparison.Ordinal) &&
                gap.TagId == merged[^1].TagId)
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
        var allDeltas = new List<long>(ordered.Length - 1);
        for (var i = 1; i < ordered.Length; i++)
        {
            var d = ordered[i] - ordered[i - 1];
            if (d > 0) allDeltas.Add(d);
        }
        if (allDeltas.Count == 0) return new IncidentPrecision();
        allDeltas.Sort();
        // 以中位间隔为基准过滤明显缺口离群值；不再用固定 1000ms 上限，否则纯 5000ms 慢测点会被误判为无精度。
        var roughMedian = allDeltas[allDeltas.Count / 2];
        var cap = Math.Max(1000L, roughMedian * 2) * Math.Max(1, gapFactor);
        var deltas = allDeltas.Where(d => d <= cap).ToList();
        if (deltas.Count == 0) return new IncidentPrecision();
        var min = deltas[0];
        var max = deltas[^1];
        var median = deltas[deltas.Count / 2];
        return new IncidentPrecision(median, min, max, median,
            "original-sample-timestamp", false,
            "时间戳全部来自原始采样；全局精度仅描述合并时间轴，逐测点的配置/实际周期、抖动、缺口、过期状态与可信度见 TagProfiles；缺失区间明确标记，不插值、不重采样、不补齐。");
    }
}
