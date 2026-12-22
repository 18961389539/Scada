using Scada.Core.Models;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 把容量历史采样折算成每日/每周增长与剩余可运行天数。
/// 最近 7 天数据充足时使用线性回归斜率（抗单次抖动/昼夜波动），不足 7 天时退化到 24 小时差值或可用窗口外推，
/// 并在结果里明确标出方法与是否可靠；没有正增长时不报剩余天数，避免清理回收空间造成负增长误导。
/// </summary>
public static class CapacityForecaster
{
    public const string MethodSevenDayRegression = "7d-regression";
    public const string MethodDayDelta = "24h-delta";
    public const string MethodWarmup = "warmup";
    public const string MethodInsufficient = "insufficient";
    public const string MethodNoGrowth = "no-growth";

    public const double BytesPerGb = 1024d * 1024 * 1024;
    private const double DayMs = 86_400_000d;
    private const double SevenDayWindowDays = 7d;
    private const double ReliableSpanDays = 6.5d;
    private const double DayDeltaMinSpanDays = 0.9d;
    private const double MinSpanDays = 10d / 1440d;

    public static CapacityForecast Predict(
        IEnumerable<CapacitySample> samples,
        DateTimeOffset now,
        long diskFreeBytes,
        long diskTotalBytes,
        long reserveBytes,
        double warnDays,
        double criticalDays)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        // 不完整扫描会漏算目录，直接参与回归会制造虚假的"下降"，只使用完整样本。
        var all = samples
            .Where(x => x.ScanComplete && x.Ts > 0 && x.Ts <= nowMs)
            .OrderBy(x => x.Ts)
            .ToList();
        var complete = Deduplicate(all);
        var completeCount = complete.Count;

        // 只取最近 7 天做预测窗口；更早的样本用来判断是否有足够跨度。
        var windowStart = nowMs - (long)(SevenDayWindowDays * DayMs);
        var recent = complete.Where(x => x.Ts >= windowStart).ToList();
        if (recent.Count < 2)
        {
            // 刚启动且采样点很少时仍允许用最近两个样本做短窗外推，但会标记为不可靠。
            recent = complete.Count >= 2 ? complete.TakeLast(2).ToList() : recent;
        }

        if (recent.Count < 2)
            return Unknown(now, diskFreeBytes, diskTotalBytes, reserveBytes, warnDays, criticalDays, completeCount, 0, recent, "样本不足，等待容量采样");

        var first = recent[0];
        var last = recent[^1];
        var spanDays = (last.Ts - first.Ts) / DayMs;
        if (spanDays < MinSpanDays)
            return Unknown(now, diskFreeBytes, diskTotalBytes, reserveBytes, warnDays, criticalDays, completeCount, Math.Max(0, spanDays), recent, "采样跨度不足 10 分钟，暂不预测");

        double slope;
        string method;
        bool reliable;
        if (spanDays >= ReliableSpanDays)
        {
            slope = SlopeBytesPerDay(recent);
            method = MethodSevenDayRegression;
            reliable = true;
        }
        else if (spanDays >= DayDeltaMinSpanDays)
        {
            var reference = NearestBefore(recent, last.Ts - (long)DayMs) ?? first;
            var refSpanDays = (last.Ts - reference.Ts) / DayMs;
            slope = refSpanDays > 0 ? (last.TotalBytes - reference.TotalBytes) / refSpanDays : 0;
            method = MethodDayDelta;
            reliable = false;
        }
        else
        {
            slope = SlopeBytesPerDay(recent);
            if (double.IsNaN(slope)) slope = (last.TotalBytes - first.TotalBytes) / spanDays;
            method = MethodWarmup;
            reliable = false;
        }

        if (double.IsNaN(slope) || double.IsInfinity(slope)) slope = 0;
        var daily = Math.Max(0, slope);
        var weekly = daily * 7d;
        double? days = null;
        string severity;
        string? reason;
        if (daily <= 0)
        {
            severity = CapacitySeverity.Ok;
            reason = "no_positive_growth";
        }
        else if (diskFreeBytes <= 0 && diskTotalBytes <= 0)
        {
            severity = CapacitySeverity.Unknown;
            reason = "disk_unavailable";
        }
        else
        {
            var usable = Math.Max(0, diskFreeBytes - Math.Max(0, reserveBytes));
            days = usable / daily;
            severity = Classify(days, warnDays, criticalDays);
            reason = null;
        }
        return new CapacityForecast(now, daily, weekly, method, reliable, completeCount, spanDays,
            DateTimeOffset.FromUnixTimeMilliseconds(first.Ts),
            DateTimeOffset.FromUnixTimeMilliseconds(last.Ts),
            Math.Max(0, diskFreeBytes), Math.Max(0, diskTotalBytes), Math.Max(0, reserveBytes),
            days, severity, warnDays, criticalDays, reason);
    }

    public static string Classify(double? daysRemaining, double warnDays, double criticalDays)
    {
        if (daysRemaining is not { } days) return CapacitySeverity.Unknown;
        if (criticalDays > 0 && days <= criticalDays) return CapacitySeverity.Critical;
        if (warnDays > 0 && days <= warnDays) return CapacitySeverity.Warning;
        return CapacitySeverity.Ok;
    }

    private static CapacityForecast Unknown(DateTimeOffset now, long diskFreeBytes, long diskTotalBytes, long reserveBytes,
        double warnDays, double criticalDays, int sampleCount, double spanDays, IReadOnlyList<CapacitySample> recent, string reason)
    {
        var firstTs = recent.Count > 0 ? recent[0].Ts : 0;
        var lastTs = recent.Count > 0 ? recent[^1].Ts : 0;
        return new CapacityForecast(now, null, null, MethodInsufficient, false, sampleCount, spanDays,
            firstTs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(firstTs) : null,
            lastTs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(lastTs) : null,
            Math.Max(0, diskFreeBytes), Math.Max(0, diskTotalBytes), Math.Max(0, reserveBytes),
            null, CapacitySeverity.Unknown, warnDays, criticalDays, reason);
    }

    private static List<CapacitySample> Deduplicate(IReadOnlyList<CapacitySample> ordered)
    {
        var result = new List<CapacitySample>(ordered.Count);
        foreach (var sample in ordered)
        {
            if (result.Count > 0 && result[^1].Ts == sample.Ts) result[^1] = sample;
            else result.Add(sample);
        }
        return result;
    }

    private static CapacitySample? NearestBefore(IReadOnlyList<CapacitySample> ordered, long targetTs)
    {
        CapacitySample? best = null;
        foreach (var sample in ordered)
        {
            if (sample.Ts <= targetTs) best = sample;
            else break;
        }
        return best ?? ordered.FirstOrDefault();
    }

    // 普通最小二乘斜率（字节/天）。x 使用天，避免毫秒时间戳求平方时精度损失。
    private static double SlopeBytesPerDay(IReadOnlyList<CapacitySample> points)
    {
        if (points.Count < 2) return double.NaN;
        var t0 = points[0].Ts;
        double meanX = 0, meanY = 0;
        foreach (var p in points)
        {
            meanX += (p.Ts - t0) / DayMs;
            meanY += p.TotalBytes;
        }
        meanX /= points.Count;
        meanY /= points.Count;
        double numerator = 0, denominator = 0;
        foreach (var p in points)
        {
            var dx = (p.Ts - t0) / DayMs - meanX;
            numerator += dx * (p.TotalBytes - meanY);
            denominator += dx * dx;
        }
        return denominator <= 0 ? double.NaN : numerator / denominator;
    }
}