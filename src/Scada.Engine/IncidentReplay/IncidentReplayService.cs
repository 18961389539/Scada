using System.Collections.Concurrent;
using Scada.Core.Enums;

namespace Scada.Engine.IncidentReplay;

/// <summary>
/// 只读回放服务。
/// 结构性只读保证：本类只依赖 <see cref="IncidentSnapshotStore"/>（文件读取），
/// 不注入实时总线、命令账本、控制服务或任何 PLC 写入能力；所有输出显式携带 ReadOnly=true。
/// 回放按原始采样时间点定位，不插值、不补齐、不重采样，时间精度不高于原始采集精度。
/// </summary>
public sealed class IncidentReplayService
{
    private const int MaxCachedPackages = 8;
    private readonly IncidentSnapshotStore _store;
    private readonly IncidentOptions _options;
    private readonly ConcurrentDictionary<string, (string ManifestSha256, string SamplesSha256, IncidentPackageData Package)> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<int, IncidentSample[]>> _index = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<int, IncidentTagProfile>> _fallbackProfiles = new(StringComparer.Ordinal);

    public IncidentReplayService(IncidentSnapshotStore store, IncidentOptions options)
    {
        _store = store;
        _options = options;
    }

    /// <summary>结构性只读标记。回放永不下发控制命令，也不修改实时缓存或现场工程。</summary>
    public bool ReadOnly => true;

    public IReadOnlyList<double> SupportedSpeeds => _options.PlaybackSpeeds;

    public static bool IsSupportedSpeed(double speed) =>
        speed is 0.1 or 0.5 or 1 or 5;

    public Task<IReadOnlyList<IncidentManifest>> ListAsync(CancellationToken cancellationToken = default) =>
        _store.ListAsync(cancellationToken);

    public async Task<IncidentPackageData> LoadAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        // 每次读取都先核对磁盘指纹：缓存不能绕过样本完整性校验，篡改后的故障包必须立刻拒绝回放。
        var (manifestHash, samplesHash) = await _store.VerifyAsync(incidentId, cancellationToken);
        if (_cache.TryGetValue(incidentId, out var cached) &&
            string.Equals(cached.ManifestSha256, manifestHash, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(cached.SamplesSha256, samplesHash, StringComparison.OrdinalIgnoreCase))
            return cached.Package;

        var loaded = await _store.LoadAsync(incidentId, cancellationToken);
        if (_cache.Count >= MaxCachedPackages)
        {
            foreach (var key in _cache.Keys.Take(Math.Max(1, MaxCachedPackages / 2)))
            {
                _cache.TryRemove(key, out _);
                _index.TryRemove(key, out _);
                _fallbackProfiles.TryRemove(key, out _);
            }
        }
        _cache[incidentId] = (loaded.Manifest.ManifestSha256, loaded.Manifest.SamplesSha256, loaded);
        _index.TryRemove(incidentId, out _);
        _fallbackProfiles.TryRemove(incidentId, out _);
        return loaded;
    }

    public void Invalidate(string incidentId)
    {
        _cache.TryRemove(incidentId, out _);
        _index.TryRemove(incidentId, out _);
        _fallbackProfiles.TryRemove(incidentId, out _);
    }

    /// <summary>
    /// 按原始采样时间点还原该时刻全部测点状态。找不到原始样本时标记 Missing，绝不插值伪造。
    /// 每个测点的过期阈值、周期与可信度均取该测点自己的采样画像，不用全局中位间隔一刀切。
    /// </summary>
    public async Task<IncidentReplayFrame> FrameAtAsync(
        string incidentId, long ts, CancellationToken cancellationToken = default)
    {
        var package = await LoadAsync(incidentId, cancellationToken);
        var from = package.Manifest.WindowFromTs;
        var to = package.Manifest.WindowToTs;
        ts = Math.Clamp(ts, from, to);

        var byTag = _index.GetOrAdd(incidentId, _ => package.Samples.GroupBy(x => x.TagId)
            .ToDictionary(x => x.Key, x => x.OrderBy(s => s.Ts).ToArray()));
        var profiles = ProfilesFor(package);
        var legacyFallback = Math.Max(1, package.Manifest.Precision.ActualMedianIntervalMs
            ?? package.Manifest.Precision.NominalSampleIntervalMs ?? _options.GapIntervalFactor * 1000L) * _options.GapIntervalFactor;
        var items = new List<IncidentFrameItem>(byTag.Count);
        foreach (var (tagId, samples) in byTag.OrderBy(x => x.Key))
        {
            profiles.TryGetValue(tagId, out var profile);
            var staleThreshold = profile?.StaleAfterMs
                ?? ((profile?.ConfiguredPeriodMs ?? profile?.ActualPeriodMs) is long period && period > 0
                    ? Math.Max(1, period * _options.GapIntervalFactor)
                    : legacyFallback);
            var idx = LastAtOrBefore(samples, ts);
            if (idx < 0)
            {
                items.Add(new IncidentFrameItem(tagId, null, null, null, null, false, IncidentFrameItem.Missing,
                    ConfiguredPeriodMs: profile?.ConfiguredPeriodMs,
                    ActualPeriodMs: profile?.ActualPeriodMs,
                    StaleAfterMs: staleThreshold,
                    CredibilityScore: profile?.CredibilityScore,
                    CredibilityGrade: profile?.CredibilityGrade));
                continue;
            }
            var sample = samples[idx];
            var ageMs = Math.Max(0, ts - sample.Ts);
            var state = ageMs > staleThreshold ? IncidentFrameItem.Stale : IncidentFrameItem.Observed;
            items.Add(new IncidentFrameItem(tagId, sample.Value, sample.Text, sample.Quality,
                sample.Ts, sample.Simulated, state, sample.Source,
                ConfiguredPeriodMs: profile?.ConfiguredPeriodMs,
                ActualPeriodMs: profile?.ActualPeriodMs,
                StaleAfterMs: staleThreshold,
                AgeMs: ageMs,
                CredibilityScore: profile?.CredibilityScore,
                CredibilityGrade: profile?.CredibilityGrade));
        }
        var activeGaps = package.Manifest.Gaps.Where(g => g.FromTs <= ts && g.ToTs >= ts).ToList();
        var alarms = package.Timeline
            .Where(x => x.Ts <= ts && x.Kind is "alarm" or "alarm-ack" or "alarm-recover")
            .OrderBy(x => x.Ts).ThenBy(x => x.Kind)
            .ToList();
        return new IncidentReplayFrame(ts, true, items, activeGaps, alarms, package.Manifest.Precision)
        {
            TagProfiles = profiles.Values.OrderBy(x => x.TagId).ToList()
        };
    }

    /// <summary>按采样点逐步查看：direction=+1 下一采样时刻，-1 上一采样时刻。返回 null 表示已到边界。</summary>
    public async Task<long?> StepAsync(
        string incidentId, long currentTs, int direction, CancellationToken cancellationToken = default)
    {
        if (direction == 0) return null;
        var package = await LoadAsync(incidentId, cancellationToken);
        var points = package.Samples.Select(x => x.Ts).Distinct().Order().ToArray();
        if (points.Length == 0) return null;
        return direction > 0
            ? Array.BinarySearch(points, currentTs) is var idx && idx >= 0
                ? idx + 1 < points.Length ? points[idx + 1] : null
                : (~idx < points.Length ? points[~idx] : null)
            : Array.BinarySearch(points, currentTs) is var idx2 && idx2 >= 0
                ? idx2 - 1 >= 0 ? points[idx2 - 1] : null
                : (~idx2 - 1 >= 0 ? points[~idx2 - 1] : null);
    }

    /// <summary>多测点同步趋势：原始样本 + 明确缺口，不重采样；每个测点附带自己的采样画像。</summary>
    public async Task<IncidentTrendResult> TrendsAsync(
        string incidentId, IReadOnlyCollection<int> tagIds, CancellationToken cancellationToken = default)
    {
        var package = await LoadAsync(incidentId, cancellationToken);
        var wanted = tagIds.ToHashSet();
        var profiles = ProfilesFor(package);
        var series = package.Samples.Where(x => wanted.Contains(x.TagId))
            .GroupBy(x => x.TagId)
            .OrderBy(x => x.Key)
            .Select(x => new IncidentTrendSeries(x.Key, x.OrderBy(s => s.Ts).ToList())
            {
                Profile = profiles.GetValueOrDefault(x.Key)
            })
            .ToList();
        var gaps = package.Manifest.Gaps
            .Where(g => g.TagId is null || wanted.Contains(g.TagId.Value))
            .ToList();
        var tagProfiles = series.Select(x => x.Profile).Where(x => x is not null).Select(x => x!).ToList();
        return new IncidentTrendResult(package.Manifest.WindowFromTs, package.Manifest.WindowToTs, true,
            series, gaps, package.Manifest.Precision)
        {
            TagProfiles = tagProfiles
        };
    }

    public async Task<IReadOnlyList<IncidentTimelineEvent>> TimelineAsync(
        string incidentId, CancellationToken cancellationToken = default)
    {
        var package = await LoadAsync(incidentId, cancellationToken);
        return package.Timeline;
    }

    /// <summary>播放时钟换算：真实经过时间 × 倍速，仅用于推进播放位置，不改变原始样本时间戳。</summary>
    public static long AdvancePlayback(long currentTs, long elapsedRealMs, double speed, long fromTs, long toTs)
    {
        if (!IsSupportedSpeed(speed)) throw new ArgumentOutOfRangeException(nameof(speed), "不支持的播放倍速");
        return Math.Clamp(currentTs + (long)(Math.Max(0, elapsedRealMs) * speed), fromTs, toTs);
    }

    /// <summary>逐测点画像：优先使用故障包内冻结的画像；旧版故障包没有画像时按原始样本现算并缓存。</summary>
    private Dictionary<int, IncidentTagProfile> ProfilesFor(IncidentPackageData package)
    {
        if (package.Manifest.TagProfiles.Count > 0)
            return package.Manifest.TagProfiles.ToDictionary(x => x.TagId);
        return _fallbackProfiles.GetOrAdd(package.Manifest.Id, _ => IncidentTagMetrics.Analyze(
                package.Samples, package.Manifest.WindowFromTs, package.Manifest.WindowToTs,
                null, _options.GapIntervalFactor).Profiles
            .ToDictionary(x => x.TagId));
    }

    private static int LastAtOrBefore(IncidentSample[] samples, long ts)
    {
        var lo = 0;
        var hi = samples.Length - 1;
        var result = -1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (samples[mid].Ts <= ts)
            {
                result = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        return result;
    }
}
