using System.Diagnostics;

namespace Scada.Tests;

/// <summary>
/// B0-5 性能基线测量方法（与 tests/fixtures/delivery/seed.json 的 performance 约定一致）：
/// 短任务预热 3 次后测 30 次，P95 取耗时升序第 29 项（零基下标 28）；长任务独立演练 3 次，取最慢值。
/// 统计口径固定在共享代码里，避免各批次自写一套造成数字不可比。
/// </summary>
public static class DeliveryBaseline
{
    public const int ShortWarmupRuns = 3;
    public const int ShortMeasuredRuns = 30;
    public const int LongTaskRuns = 3;

    /// <summary>P95：耗时升序排列后取第 ceil(n*0.95) 项（1 基）。30 个样本即第 29 项。</summary>
    public static long P95(IReadOnlyList<long> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        if (durations.Count == 0) throw new ArgumentException("至少需要一次耗时采样", nameof(durations));
        var sorted = durations.OrderBy(value => value).ToArray();
        var index = (int)Math.Ceiling(sorted.Length * 0.95) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    public static long Worst(IReadOnlyList<long> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        if (durations.Count == 0) throw new ArgumentException("至少需要一次耗时采样", nameof(durations));
        return durations.Max();
    }

    public static long MeasureShortTaskP95(Action action, int warmupRuns = ShortWarmupRuns, int measuredRuns = ShortMeasuredRuns)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (warmupRuns < 0) throw new ArgumentOutOfRangeException(nameof(warmupRuns));
        if (measuredRuns <= 0) throw new ArgumentOutOfRangeException(nameof(measuredRuns));
        for (var i = 0; i < warmupRuns; i++) action();
        var samples = new long[measuredRuns];
        for (var i = 0; i < measuredRuns; i++)
        {
            var started = Stopwatch.GetTimestamp();
            action();
            samples[i] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        return P95(samples);
    }

    public static long MeasureLongTaskWorst(Action action, int runs = LongTaskRuns)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (runs <= 0) throw new ArgumentOutOfRangeException(nameof(runs));
        var samples = new long[runs];
        for (var i = 0; i < runs; i++)
        {
            var started = Stopwatch.GetTimestamp();
            action();
            samples[i] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        return Worst(samples);
    }
}
