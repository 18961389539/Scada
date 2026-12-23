using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Engine.IncidentReplay;

/// <summary>逐测点分析结果：每个测点独立的采样画像与按该测点自身周期判定出的显式缺口。</summary>
public sealed record IncidentTagAnalysis(
    IReadOnlyList<IncidentTagProfile> Profiles,
    IReadOnlyList<IncidentGap> Gaps);

/// <summary>
/// 逐测点采样分析器。
/// 现场不同测点的采集周期可相差两个数量级（气缸到位 20ms、伺服 50ms、电流 100ms、真空 200ms、温度 1000ms、能耗 5000ms）：
/// - 缺口阈值按各测点自己的配置周期（缺失配置时退回该测点实际中位间隔）计算，不能用全局间隔；
/// - 相邻采样间隔、抖动、缺口、过期状态与可信度全部按测点独立统计，避免低频测点被误标过期或高频测点中断被掩盖。
/// 所有统计只描述原始采样，不插值、不重采样、不补齐。
/// </summary>
public static class IncidentTagMetrics
{
    public const string GapInterval = "sampling-interval-gap";
    public const string GapWindowStart = "window-start-gap";
    public const string GapWindowEnd = "window-end-gap";

    public static IncidentTagAnalysis Analyze(
        IReadOnlyList<IncidentSample> samples,
        long windowFromTs,
        long windowToTs,
        IReadOnlyDictionary<int, int>? configuredPeriods = null,
        int gapFactor = 3)
    {
        var profiles = new List<IncidentTagProfile>();
        var gaps = new List<IncidentGap>();
        if (samples.Count == 0) return new IncidentTagAnalysis(profiles, gaps);

        var factor = Math.Max(1, gapFactor);
        var windowMs = Math.Max(1, windowToTs - windowFromTs);
        foreach (var group in samples.GroupBy(x => x.TagId).OrderBy(x => x.Key))
        {
            var tagId = group.Key;
            var ordered = group.OrderBy(x => x.Ts).ToList();
            var timestamps = ordered.Select(x => x.Ts).Distinct().Order().ToArray();

            var intervals = new List<long>(Math.Max(0, timestamps.Length - 1));
            for (var i = 1; i < timestamps.Length; i++)
            {
                var delta = timestamps[i] - timestamps[i - 1];
                if (delta > 0) intervals.Add(delta);
            }
            intervals.Sort();

            long? actualPeriod = intervals.Count > 0 ? intervals[intervals.Count / 2] : null;
            long? actualMin = intervals.Count > 0 ? intervals[0] : null;
            long? actualMax = intervals.Count > 0 ? intervals[^1] : null;
            long? jitter = intervals.Count > 0 ? MedianAbsoluteDeviation(intervals, actualPeriod!.Value) : null;
            double? jitterRatio = actualPeriod is long ap && ap > 0 && jitter is long j
                ? Math.Round(j / (double)ap, 4)
                : null;

            var configured = configuredPeriods is not null &&
                configuredPeriods.TryGetValue(tagId, out var configuredMs) && configuredMs > 0
                ? configuredMs
                : (int?)null;
            long? nominal = configured ?? actualPeriod;
            long? staleAfter = nominal is long n && n > 0 ? Math.Max(1, n * factor) : null;

            // 1) 按该测点自身阈值检测缺口（多测点交错时其他测点的采样不能掩盖本测点的中断）。
            var tagGaps = new List<IncidentGap>();
            if (staleAfter is long threshold)
            {
                for (var i = 1; i < timestamps.Length; i++)
                {
                    var delta = timestamps[i] - timestamps[i - 1];
                    if (delta > threshold)
                        tagGaps.Add(new IncidentGap(timestamps[i - 1], timestamps[i], GapInterval,
                            $"测点 #{tagId} 相邻原始采样间隔 {delta}ms 超过阈值 {threshold}ms（标称 {nominal}ms × {factor}）",
                            tagId));
                }
                if (timestamps[0] - windowFromTs > threshold)
                    tagGaps.Add(new IncidentGap(windowFromTs, timestamps[0], GapWindowStart,
                        $"测点 #{tagId} 在窗口起点后 {timestamps[0] - windowFromTs}ms 才有首条采样（阈值 {threshold}ms）", tagId));
                if (windowToTs - timestamps[^1] > threshold)
                    tagGaps.Add(new IncidentGap(timestamps[^1], windowToTs, GapWindowEnd,
                        $"测点 #{tagId} 在窗口结束前 {windowToTs - timestamps[^1]}ms 已无采样（阈值 {threshold}ms）", tagId));
            }
            gaps.AddRange(tagGaps);

            long gapSpan = 0;
            long missingSamples = 0;
            foreach (var gap in tagGaps)
            {
                var span = Math.Max(0, gap.ToTs - gap.FromTs);
                gapSpan += span;
                if (nominal is long nom && nom > 0 && span > 0)
                    missingSamples += Math.Max(0, (long)Math.Floor(span / (double)nom) - 1);
            }

            // 2) 窗口末尾的过期状态：只与测点自己的阈值比较。
            var lastTs = timestamps[^1];
            var lastAge = Math.Max(0, windowToTs - lastTs);
            var staleState = staleAfter is long staleThreshold
                ? (lastAge > staleThreshold ? IncidentTagProfile.Stale : IncidentTagProfile.Fresh)
                : IncidentTagProfile.Unknown;

            // 3) 数据可信度：质量码 40% + 连续性 30% + 抖动 15% + 非仿真 10% + 配置已知 5%，权重固定可解释。
            var qualityScore = 0.0;
            var simulatedCount = 0;
            foreach (var s in ordered)
            {
                qualityScore += s.Quality switch
                {
                    TagQuality.Good => 1.0,
                    TagQuality.Uncertain => 0.5,
                    TagQuality.Bad => 0.2,
                    _ => 0.0
                };
                if (s.Simulated) simulatedCount++;
            }
            qualityScore /= ordered.Count;
            var continuityScore = 1.0 - Math.Clamp(gapSpan / (double)windowMs, 0.0, 1.0);
            var jitterScore = jitterRatio is double ratio ? Math.Clamp(1.0 - ratio, 0.0, 1.0) : 1.0;
            var simulatedScore = 1.0 - simulatedCount / (double)ordered.Count;
            var configScore = configured is not null ? 1.0 : 0.85;
            var credibility = Math.Round(
                0.40 * qualityScore + 0.30 * continuityScore + 0.15 * jitterScore +
                0.10 * simulatedScore + 0.05 * configScore, 3);
            var grade = credibility >= 0.9 ? IncidentCredibilityGrades.High
                : credibility >= 0.7 ? IncidentCredibilityGrades.Medium
                : credibility >= 0.4 ? IncidentCredibilityGrades.Low
                : IncidentCredibilityGrades.Untrusted;

            var reasons = new List<string>();
            if (configured is null)
                reasons.Add(actualPeriod is null
                    ? "未获取到配置采集周期且样本不足，无法判定缺口阈值"
                    : "未获取到配置采集周期，按该测点实际中位间隔推断缺口阈值");
            if (qualityScore < 0.999)
                reasons.Add($"存在非 Good 质量样本（质量分 {qualityScore.ToString("0.00", CultureInfo.InvariantCulture)}）");
            if (tagGaps.Count > 0)
                reasons.Add($"数据缺口 {tagGaps.Count} 段，估算缺失约 {missingSamples} 点");
            if (jitterRatio is double jr && jr > 0.2)
                reasons.Add($"采集抖动 {jitter}ms，占实际周期 {(jr * 100).ToString("0", CultureInfo.InvariantCulture)}%");
            if (simulatedCount > 0)
                reasons.Add($"包含仿真样本 {simulatedCount} 条");
            if (staleState == IncidentTagProfile.Stale)
                reasons.Add("窗口结束时最后一条采样已超过该测点过期阈值");
            if (reasons.Count == 0)
                reasons.Add("采样质量良好，无明显缺口与抖动");

            profiles.Add(new IncidentTagProfile(
                tagId,
                configured,
                actualPeriod,
                actualMin,
                actualMax,
                jitter,
                jitterRatio,
                ordered.Count,
                tagGaps.Count,
                (int)Math.Min(int.MaxValue, missingSamples),
                staleAfter,
                lastTs,
                lastAge,
                staleState,
                credibility,
                grade,
                reasons));
        }
        return new IncidentTagAnalysis(profiles, gaps);
    }

    private static long MedianAbsoluteDeviation(IReadOnlyList<long> sortedIntervals, long median)
    {
        var deviations = new List<long>(sortedIntervals.Count);
        foreach (var value in sortedIntervals) deviations.Add(Math.Abs(value - median));
        deviations.Sort();
        return deviations[deviations.Count / 2];
    }
}

/// <summary>配置采集周期来源：每次捕获开始时取一份快照，冻结进故障包。</summary>
public interface IIncidentTagPeriodSource
{
    IReadOnlyDictionary<int, int> GetConfiguredPeriods();
}

/// <summary>测点采集周期目录：读取配置库的设备默认周期与测点 ScanRateMs / 计算周期，短时缓存避免频繁查库。</summary>
public sealed class IncidentTagPeriodCatalog : IIncidentTagPeriodSource
{
    private static readonly IReadOnlyDictionary<int, int> Empty = new Dictionary<int, int>();
    private readonly IDbContextFactory<ConfigDbContext>? _config;
    private readonly ILogger<IncidentTagPeriodCatalog>? _logger;
    private readonly long _cacheMs;
    private readonly object _gate = new();
    private IReadOnlyDictionary<int, int> _cached = Empty;
    private long _loadedTick = long.MinValue;

    public IncidentTagPeriodCatalog(
        IDbContextFactory<ConfigDbContext>? config = null,
        ILogger<IncidentTagPeriodCatalog>? logger = null,
        int cacheMs = 5_000)
    {
        _config = config;
        _logger = logger;
        _cacheMs = Math.Max(0, cacheMs);
    }

    public IReadOnlyDictionary<int, int> GetConfiguredPeriods()
    {
        if (_config is null) return Empty;
        lock (_gate)
        {
            var now = Environment.TickCount64;
            if (_loadedTick != long.MinValue && now - _loadedTick < _cacheMs) return _cached;
            try
            {
                _cached = Load(_config);
            }
            catch (Exception ex)
            {
                // 配置库不可用时保留上次快照；没有快照则留空，由逐测点分析退回实际中位间隔并显式说明。
                _logger?.LogWarning(ex, "读取测点采集周期配置失败，故障回放将按实际采样间隔推断缺口阈值");
            }
            _loadedTick = now;
            return _cached;
        }
    }

    internal sealed record TagPeriodConfig(int Id, TagKind Kind, int? DeviceId, int? ScanRateMs, int CalculationIntervalMs);

    internal static IReadOnlyDictionary<int, int> Load(IDbContextFactory<ConfigDbContext> factory)
    {
        using var db = factory.CreateDbContext();
        var devices = db.Devices.AsNoTracking()
            .Select(d => new { d.Id, d.PollIntervalMs })
            .ToDictionary(d => d.Id, d => d.PollIntervalMs);
        var rows = db.Tags.AsNoTracking()
            .Select(t => new { t.Id, t.Kind, t.DeviceId, t.ScanRateMs, t.CalculationIntervalMs })
            .ToList();
        var tags = rows.Select(t => new TagPeriodConfig(t.Id, t.Kind, t.DeviceId, t.ScanRateMs, t.CalculationIntervalMs));
        return ResolvePeriods(devices, tags);
    }

    internal static IReadOnlyDictionary<int, int> ResolvePeriods(
        IReadOnlyDictionary<int, int> devicePollMs, IEnumerable<TagPeriodConfig> tags)
    {
        var result = new Dictionary<int, int>();
        foreach (var tag in tags)
        {
            if (tag.Kind == TagKind.Physical)
            {
                if (tag.DeviceId is int deviceId && devicePollMs.TryGetValue(deviceId, out var poll) && poll > 0)
                    result[tag.Id] = ScanCadence.EffectiveRate(poll, tag.ScanRateMs);
            }
            else if (tag.CalculationIntervalMs > 0)
            {
                result[tag.Id] = Math.Clamp(tag.CalculationIntervalMs, ScanCadence.MinMs, ScanCadence.MaxMs);
            }
        }
        return result;
    }
}