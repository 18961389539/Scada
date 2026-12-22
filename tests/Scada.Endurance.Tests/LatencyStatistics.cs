using System.Globalization;

namespace Scada.Endurance.Tests;

/// <summary>
/// 耐力测试延迟指标分类。指标口径按“测量范围”拆开，避免把总线订阅延迟误报成页面延迟：
/// 采集延迟 = 驱动读取开始 → 采集完成；总线延迟 = 总线发布 → 订阅端消费；
/// 推送延迟 = 服务端推送发送 → 浏览器收到；渲染延迟 = 浏览器收到 → 页面 DOM 更新；
/// 端到端延迟 = 采集完成时间戳 → 页面 DOM 显示。
/// </summary>
public enum EnduranceLatencyMetric
{
    Acquisition,
    Bus,
    Push,
    Render,
    EndToEnd,
    Alarm
}

public static class EnduranceLatencyCatalog
{
    public static IReadOnlyList<EnduranceLatencyMetric> ReportOrder { get; } =
    [
        EnduranceLatencyMetric.Acquisition,
        EnduranceLatencyMetric.Bus,
        EnduranceLatencyMetric.Push,
        EnduranceLatencyMetric.Render,
        EnduranceLatencyMetric.EndToEnd,
        EnduranceLatencyMetric.Alarm
    ];

    public static string Name(EnduranceLatencyMetric metric) => metric switch
    {
        EnduranceLatencyMetric.Acquisition => "采集延迟",
        EnduranceLatencyMetric.Bus => "总线延迟",
        EnduranceLatencyMetric.Push => "推送延迟",
        EnduranceLatencyMetric.Render => "渲染延迟",
        EnduranceLatencyMetric.EndToEnd => "端到端延迟",
        EnduranceLatencyMetric.Alarm => "报警触发延迟",
        _ => metric.ToString()
    };

    public static string Scope(EnduranceLatencyMetric metric) => metric switch
    {
        EnduranceLatencyMetric.Acquisition => "驱动读取开始 → 采集完成（样本时间戳）",
        EnduranceLatencyMetric.Bus => "RealtimeBus 发布 → UI 订阅端消费（不含 SignalR/浏览器）",
        EnduranceLatencyMetric.Push => "服务端 SignalR 推送发送 → 浏览器 SignalR 收到",
        EnduranceLatencyMetric.Render => "浏览器 SignalR 收到 → 页面 DOM 更新",
        EnduranceLatencyMetric.EndToEnd => "采集完成时间戳 → 页面 DOM 显示",
        EnduranceLatencyMetric.Alarm => "报警产生时间戳 → 总线订阅端收到",
        _ => ""
    };

    public static double? TargetP95Ms(EnduranceLatencyMetric metric) => metric switch
    {
        EnduranceLatencyMetric.Bus => 50,
        EnduranceLatencyMetric.Push => 200,
        EnduranceLatencyMetric.Render => 100,
        EnduranceLatencyMetric.EndToEnd => 500,
        _ => null
    };

    public static string TargetText(EnduranceLatencyMetric metric) => metric switch
    {
        EnduranceLatencyMetric.Acquisition => "按协议制定（记录）",
        EnduranceLatencyMetric.Bus => "P95 < 50 ms",
        EnduranceLatencyMetric.Push => "P95 < 200 ms",
        EnduranceLatencyMetric.Render => "P95 < 100 ms",
        EnduranceLatencyMetric.EndToEnd => "P95 < 500 ms",
        EnduranceLatencyMetric.Alarm => "仅记录",
        _ => ""
    };
}

/// <summary>
/// 单个延迟序列的统计摘要：P50/P95/P99 与最大值，同时保留原始样本总数与实际参与统计的样本数。
/// 对蓄水池抽样，SampledSamples 为蓄水池容量（≤ 原始总样本数）；对固定桶直方图，SampledSamples 等于窗口内总数。
/// </summary>
public sealed record LatencySummary(
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    long TotalSamples,
    long SampledSamples)
{
    public static LatencySummary Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public bool HasSamples => TotalSamples > 0;
}

/// <summary>按小时汇总的延迟趋势（小时序号从跟踪器起点 0 开始，StartSeconds/EndSeconds 为相对秒数）。</summary>
public sealed record LatencyHourBucket(
    int HourIndex,
    double StartSeconds,
    double EndSeconds,
    long TotalSamples,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs);

/// <summary>某延迟指标的完整快照：全周期、最近 5 分钟与每小时趋势。</summary>
public sealed record LatencySnapshot(
    LatencySummary Full,
    LatencySummary Last5Minutes,
    IReadOnlyList<LatencyHourBucket> Hourly)
{
    public static LatencySnapshot Empty { get; } = new(LatencySummary.Empty, LatencySummary.Empty, []);
}

/// <summary>
/// 标准蓄水池抽样（Algorithm R）：每个样本以 capacity / n 的概率进入容量为 capacity 的蓄水池，
/// 当 n ≥ capacity 时蓄水池中的样本是全量数据的一致的均匀随机样本（不再像“随机槽位替换”那样指数级遗忘早期样本）。
/// 同时精确记录原始样本总数与最大值；容量固定，内存不随运行时长增长。
/// </summary>
public sealed class ReservoirSampler
{
    private readonly double[] _buffer;
    private readonly Random _random;
    private int _sampled;
    private long _total;
    private double _max;

    public ReservoirSampler(int capacity, int seed = 20261222)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity), "蓄水池容量必须为正");
        _buffer = new double[capacity];
        _random = new Random(seed);
    }

    public int Capacity => _buffer.Length;

    public long TotalSamples => _total;

    public int SampledSamples => _sampled;

    public double MaxMs => _total == 0 ? 0 : _max;

    public void Add(double value)
    {
        if (!double.IsFinite(value) || value < 0) return;
        _total++;
        if (_sampled < _buffer.Length)
        {
            _buffer[_sampled++] = value;
        }
        else
        {
            // Algorithm R：第 n 个样本（1 起）以 capacity/n 的概率替换蓄水池中的随机一项。
            var slot = _random.NextInt64(_total);
            if (slot < _buffer.Length) _buffer[(int)slot] = value;
        }
        if (_total == 1 || value > _max) _max = value;
    }

    public LatencySummary Snapshot()
    {
        if (_total == 0) return LatencySummary.Empty;
        var copy = new double[_sampled];
        Array.Copy(_buffer, copy, _sampled);
        Array.Sort(copy);
        return new LatencySummary(
            NearestRank(copy, 0.50),
            NearestRank(copy, 0.95),
            NearestRank(copy, 0.99),
            _max,
            _total,
            _sampled);
    }

    /// <summary>近邻秩（nearest-rank）百分位：第 ceil(p × n) 个有序样本。</summary>
    public static double NearestRank(double[] sorted, double percentile)
    {
        if (sorted.Length == 0) return 0;
        var rank = (int)Math.Ceiling(percentile * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}

/// <summary>
/// 固定内存的对数线性直方图（相对桶宽 1%）：任意非负毫秒值按 1.01 倍步长分桶，桶内以桶上界估算，
/// 因此 P50/P95/P99 的相对量化误差不超过 1%（满足 P95 相对误差 ≤5% 的要求）。
/// 固定 3600 个 int 桶（约 14 KB），可覆盖 0.001ms～约 3.4×10^12ms；合并窗口只需逐桶求和。
/// </summary>
public sealed class FixedBucketHistogram
{
    public const double BaseValueMs = 0.001;
    public const double GrowthFactor = 1.01;
    public const int BucketCount = 3600;
    private static readonly double LogFactor = Math.Log(GrowthFactor);
    private readonly int[] _counts = new int[BucketCount];
    private long _count;
    private double _max;

    public long Count => _count;

    public double MaxMs => _count == 0 ? 0 : _max;

    public void Add(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
        _counts[IndexOf(milliseconds)]++;
        _count++;
        if (_count == 1 || milliseconds > _max) _max = milliseconds;
    }

    public void Reset()
    {
        Array.Clear(_counts);
        _count = 0;
        _max = 0;
    }

    public void MergeFrom(FixedBucketHistogram other)
    {
        for (var i = 0; i < BucketCount; i++) _counts[i] += other._counts[i];
        _count += other._count;
        if (other._count > 0 && (other._max > _max || _count == other._count)) _max = other._max;
    }

    public double Percentile(double percentile)
    {
        if (_count == 0) return 0;
        var rank = (long)Math.Ceiling(percentile * _count);
        if (rank < 1) rank = 1;
        long cumulative = 0;
        for (var i = 0; i < BucketCount; i++)
        {
            cumulative += _counts[i];
            if (cumulative >= rank) return UpperBound(i);
        }
        return _max;
    }

    public static int IndexOf(double milliseconds)
    {
        if (!(milliseconds > BaseValueMs)) return 0;
        var index = 1 + (int)Math.Floor(Math.Log(milliseconds / BaseValueMs) / LogFactor);
        return Math.Clamp(index, 0, BucketCount - 1);
    }

    public static double UpperBound(int index) => BaseValueMs * Math.Pow(GrowthFactor, index);
}

/// <summary>
/// 单个延迟指标的固定内存收集器：
/// - 全周期：Algorithm R 蓄水池（默认 20 万条）+ 精确最大值 + 原始总数/实际抽样数；
/// - 最近 5 分钟：30 个 10 秒固定桶（每桶一个固定内存直方图），窗口统计按桶并集精确合并；
/// - 每小时趋势：按小时分桶的固定内存直方图，最多保留 MaxHourlyBuckets 个小时（默认 200，覆盖 168h 档位）。
/// 所有存储都与运行时长解耦，长时间运行不会无限增长。
/// </summary>
public sealed class LatencyTracker
{
    public const int DefaultFullCapacity = 200_000;
    public const int DefaultMaxHourlyBuckets = 200;
    public const int RollingBucketSeconds = 10;
    public const int RollingBucketCount = 30;
    public const long RollingWindowMs = RollingBucketSeconds * 1000L * RollingBucketCount;
    public const long RollingBucketMs = RollingBucketSeconds * 1000L;
    public const long HourBucketMs = 3_600_000L;

    private sealed class RollingSlot
    {
        public long SlotIndex = -1;
        public readonly FixedBucketHistogram Histogram = new();
        public long Count;
        public double Max;
    }

    private sealed class HourBucket
    {
        public long HourIndex;
        public readonly FixedBucketHistogram Histogram = new();
        public long Count;
        public double Max;
    }

    private readonly object _gate = new();
    private readonly ReservoirSampler _full;
    private readonly RollingSlot[] _rolling;
    private readonly SortedDictionary<long, HourBucket> _hourly = new();
    private readonly int _maxHourlyBuckets;

    public LatencyTracker(int fullCapacity = DefaultFullCapacity, int maxHourlyBuckets = DefaultMaxHourlyBuckets, int seed = 20261222)
    {
        if (maxHourlyBuckets < 1) throw new ArgumentOutOfRangeException(nameof(maxHourlyBuckets), "每小时趋势桶上限必须为正");
        _full = new ReservoirSampler(fullCapacity, seed);
        _maxHourlyBuckets = maxHourlyBuckets;
        _rolling = new RollingSlot[RollingBucketCount];
        for (var i = 0; i < _rolling.Length; i++) _rolling[i] = new RollingSlot();
    }

    public int FullCapacity => _full.Capacity;

    public int MaxHourlyBuckets => _maxHourlyBuckets;

    public long TotalSamples
    {
        get { lock (_gate) return _full.TotalSamples; }
    }

    /// <summary>记录一个毫秒延迟；nowMs 为相对跟踪器起点的单调时钟毫秒（用于 5 分钟滚动窗口与小时分桶）。</summary>
    public void Record(double milliseconds, long nowMs)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
        if (nowMs < 0) nowMs = 0;
        lock (_gate)
        {
            _full.Add(milliseconds);

            var slotIndex = nowMs / RollingBucketMs;
            var slot = _rolling[(int)(slotIndex % RollingBucketCount)];
            if (slot.SlotIndex != slotIndex || slot.Histogram.Count > int.MaxValue - 1)
            {
                slot.SlotIndex = slotIndex;
                slot.Histogram.Reset();
                slot.Count = 0;
                slot.Max = 0;
            }
            slot.Histogram.Add(milliseconds);
            slot.Count++;
            if (milliseconds > slot.Max) slot.Max = milliseconds;

            var hourIndex = nowMs / HourBucketMs;
            if (!_hourly.TryGetValue(hourIndex, out var bucket))
            {
                bucket = new HourBucket { HourIndex = hourIndex };
                _hourly[hourIndex] = bucket;
                while (_hourly.Count > _maxHourlyBuckets)
                {
                    var oldest = _hourly.Keys.First();
                    _hourly.Remove(oldest);
                }
            }
            bucket.Histogram.Add(milliseconds);
            bucket.Count++;
            if (milliseconds > bucket.Max) bucket.Max = milliseconds;
        }
    }

    public LatencySnapshot Snapshot(long nowMs)
    {
        if (nowMs < 0) nowMs = 0;
        lock (_gate)
        {
            var full = _full.Snapshot();

            var windowHistogram = new FixedBucketHistogram();
            long windowCount = 0;
            double windowMax = 0;
            var minSlot = (nowMs - RollingWindowMs) / RollingBucketMs;
            var maxSlot = nowMs / RollingBucketMs;
            foreach (var slot in _rolling)
            {
                if (slot.Count == 0 || slot.SlotIndex < minSlot || slot.SlotIndex > maxSlot) continue;
                windowHistogram.MergeFrom(slot.Histogram);
                windowCount += slot.Count;
                if (slot.Max > windowMax) windowMax = slot.Max;
            }
            var last5 = windowCount == 0
                ? LatencySummary.Empty
                : new LatencySummary(
                    windowHistogram.Percentile(0.50),
                    windowHistogram.Percentile(0.95),
                    windowHistogram.Percentile(0.99),
                    windowMax,
                    windowCount,
                    windowCount);

            var hourly = new List<LatencyHourBucket>(_hourly.Count);
            foreach (var bucket in _hourly.Values)
            {
                hourly.Add(new LatencyHourBucket(
                    (int)bucket.HourIndex,
                    bucket.HourIndex * 3600d,
                    (bucket.HourIndex + 1) * 3600d,
                    bucket.Count,
                    bucket.Histogram.Percentile(0.50),
                    bucket.Histogram.Percentile(0.95),
                    bucket.Histogram.Percentile(0.99),
                    bucket.Max));
            }

            return new LatencySnapshot(full, last5, hourly);
        }
    }

    public static string FormatSummary(LatencySummary summary) =>
        summary.HasSamples
            ? string.Create(CultureInfo.InvariantCulture, $"P50 {summary.P50Ms:F1} / P95 {summary.P95Ms:F1} / P99 {summary.P99Ms:F1} / 最大 {summary.MaxMs:F1} ms（样本 {summary.TotalSamples}/{summary.SampledSamples}）")
            : "无样本";
}