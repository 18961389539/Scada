using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Calculations;
using Scada.Engine.History;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace Scada.Engine.Reports;

public sealed record ReportPoint(long Ts, double Avg, double Min, double Max, int Count);

public sealed class ReportSeries
{
    public int TagId { get; init; }
    public List<ReportPoint> Points { get; init; } = new();

    /// <summary>
    /// 无有效样本时的可确认原因：<c>simulated</c>（仅仿真写入）、<c>badQuality</c>（仅坏质量样本）、
    /// <c>empty</c>（无任何样本，不推断停机）；有数据时为 null。
    /// </summary>
    public string? NoDataReason { get; init; }
}

public sealed record ReportResult(string Type, long From, long To, IReadOnlyList<ReportSeries> Series)
{
    /// <summary>本次请求的测点数（含无有效样本的占位项）。</summary>
    public int Selected => Series.Count;

    /// <summary>其中有有效样本的测点数。</summary>
    public int WithData => Series.Count(x => x.NoDataReason is null);
}

public sealed class ReportService
{
    private readonly IHistoryStore _store;
    private readonly IOptions<ScadaSettings>? _options;

    public ReportService(IHistoryStore store, IOptions<ScadaSettings>? options = null)
    {
        _store = store;
        _options = options;
    }

    private bool ExplicitZone => !string.IsNullOrWhiteSpace(_options?.Value.ShiftTimeZone);

    // 月报按工厂时区（ShiftTimeZone）切天，与报表中心、OEE、报警统计一致
    public TimeZoneInfo Zone => CalcJobEngine.ResolveZone(_options?.Value.ShiftTimeZone);

    // 小时聚合（含尚未生成聚合的最近小时，用原始数据补算）。
    public async Task<IReadOnlyList<AggregatePoint>> HourlyAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default)
    {
        var rows = (await _store.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken)).ToList();
        rows.AddRange(await BuildRecentPartialHoursAsync(tagIds, from, to, rows, cancellationToken));
        return rows;
    }

    /// <summary>兼容返回列表的原始序列查询：内部走流式读取并按点数上限/超时保护（P1-6）。</summary>
    public Task<IReadOnlyList<HistorySeries>> RawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default)
    {
        var settings = _options?.Value ?? new ScadaSettings();
        return _store.ReadRawSeriesBoundedAsync(tagIds, from, to, settings.HistoryQueryMaxReadPoints,
            TimeSpan.FromSeconds(Math.Clamp(settings.HistoryQueryTimeoutSeconds, 1, 300)), cancellationToken);
    }

    /// <summary>流式原始序列（按标签分组边读边产出），报表构建等上层调用方默认使用。</summary>
    public async IAsyncEnumerable<HistorySeries> RawStreamAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var series in _store.StreamRawAsync(tagIds, from, to, cancellationToken)
                           .GroupSeriesAsync(tagIds, cancellationToken).WithCancellation(cancellationToken))
            yield return series;
    }

    /// <summary>小时聚合最近一次写入时间（UTC 毫秒）；未落库或旧后端返回 null。</summary>
    public Task<long?> LatestAggregateUpdatedTsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default) =>
        _store.GetAggregateUpdatedTsAsync(tagIds, from, to, HistoryResolution.Hour, cancellationToken);

    public async Task<ReportResult> BuildAsync(
        string type,
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        CancellationToken cancellationToken = default)
    {
        var rows = (await _store.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken)).ToList();
        rows.AddRange(await BuildRecentPartialHoursAsync(tagIds, from, to, rows, cancellationToken));
        return BuildResult(type, tagIds, from, to, rows, includeMissing: false);
    }

    /// <summary>
    /// 与 <see cref="BuildAsync"/> 相同，但为请求中无有效样本的测点保留占位系列（含可确认的缺数原因），
    /// 供报表页面明确列出“已选 N 个、有有效数据 M 个”。
    /// </summary>
    public async Task<ReportResult> BuildWithPlaceholdersAsync(
        string type,
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        CancellationToken cancellationToken = default)
    {
        var rows = (await _store.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken)).ToList();
        rows.AddRange(await BuildRecentPartialHoursAsync(tagIds, from, to, rows, cancellationToken));
        return BuildResult(type, tagIds, from, to, rows, includeMissing: true);
    }

    public async Task<ReportResult> BuildStoredAsync(string type, IReadOnlyCollection<int> tagIds,
        long from, long to, CancellationToken cancellationToken = default) =>
        BuildResult(type, tagIds, from, to, await _store.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken), includeMissing: false);

    private ReportResult BuildResult(string type, IReadOnlyCollection<int> tagIds, long from, long to, IReadOnlyList<AggregatePoint> rows, bool includeMissing)
    {
        var byTag = rows.GroupBy(x => x.TagId).ToDictionary(g => g.Key, g => (IReadOnlyList<AggregatePoint>)g.ToList());
        var series = new List<ReportSeries>();
        foreach (var tagId in tagIds.Distinct().OrderBy(x => x))
        {
            var hasRows = byTag.TryGetValue(tagId, out var tagRows);
            if (!includeMissing && !hasRows) continue;
            var points = hasRows ? BuildPoints(type, tagRows!) : new List<ReportPoint>();
            series.Add(new ReportSeries
            {
                TagId = tagId,
                Points = points,
                NoDataReason = points.Count > 0 ? null : NoDataReason(hasRows ? tagRows! : Array.Empty<AggregatePoint>())
            });
        }

        return new ReportResult(type, from, to, series);
    }

    // 有行但全是零样本时，尽量给出可确认原因；无法确认时统一为 empty（无有效样本，不推断停机）。
    private static string NoDataReason(IReadOnlyList<AggregatePoint> rows)
    {
        if (rows.Any(x => x.SimulatedCount > 0)) return "simulated";
        if (rows.Any(x => x.BadCount > 0)) return "badQuality";
        return "empty";
    }

    /// <summary>
    /// 当前小时尚未生成聚合记录，用原始数据补算最近两小时，保证当天报表有数据。
    /// </summary>
    private async Task<IReadOnlyList<AggregatePoint>> BuildRecentPartialHoursAsync(
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        IReadOnlyCollection<AggregatePoint> existing,
        CancellationToken cancellationToken)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var windowEnd = Math.Min(to, nowMs);
        var fallbackFrom = Math.Max(from, AlignToHour(windowEnd) - 3600_000L);
        if (fallbackFrom >= windowEnd)
        {
            return Array.Empty<AggregatePoint>();
        }

        var covered = existing.Select(x => (x.TagId, x.Ts)).ToHashSet();
        // 边读边按 (TagId, 小时桶) 累计，不先构造整段原始序列（P1-6）。
        var accumulators = new Dictionary<(int TagId, long Hour), HourlyAccumulator>();
        await foreach (var row in _store.StreamRawAsync(tagIds, fallbackFrom, windowEnd, cancellationToken).WithCancellation(cancellationToken))
        {
            var hour = AlignToHour(row.Ts);
            if (covered.Contains((row.TagId, hour))) continue;
            if (!accumulators.TryGetValue((row.TagId, hour), out var accumulator))
                accumulators[(row.TagId, hour)] = accumulator = new HourlyAccumulator();
            if (row.Quality == TagQuality.Good && !row.Simulated && double.IsFinite(row.Value))
            {
                accumulator.Count++;
                accumulator.Sum += row.Value;
                if (row.Value < accumulator.Min) accumulator.Min = row.Value;
                if (row.Value > accumulator.Max) accumulator.Max = row.Value;
            }
            if (row.Simulated) accumulator.SimulatedCount++;
        }
        return accumulators.Where(x => x.Value.Count > 0 || x.Value.SimulatedCount > 0)
            .OrderBy(x => x.Key.TagId).ThenBy(x => x.Key.Hour)
            .Select(x => new AggregatePoint(x.Key.TagId, x.Key.Hour,
                x.Value.Count == 0 ? 0 : x.Value.Sum / x.Value.Count,
                x.Value.Count == 0 ? 0 : x.Value.Min,
                x.Value.Count == 0 ? 0 : x.Value.Max,
                (int)x.Value.Count, (int)x.Value.SimulatedCount))
            .ToList();
    }

    private sealed class HourlyAccumulator
    {
        public long Count, SimulatedCount;
        public double Sum, Min = double.PositiveInfinity, Max = double.NegativeInfinity;
    }

    // 未配置工厂时区时仍按 UTC 整点，与历史库里已有的小时键一致。
    // 配置之后按该时区的本地整点，和聚合触发器使用的基准偏移是同一网格。
    private long AlignToHour(long ts) => ZoneTime.FloorHour(ts, ExplicitZone ? Zone : TimeZoneInfo.Utc);

    private List<ReportPoint> BuildPoints(string type, IEnumerable<AggregatePoint> rows)
    {
        // Count==0 的窗口（含仅仿真占位 0）不作为数值点输出。
        var live = rows.Where(x => x.Count > 0);
        if (!string.Equals(type, "monthly", StringComparison.OrdinalIgnoreCase))
        {
            return live
                .OrderBy(x => x.Ts)
                .Select(x => new ReportPoint(x.Ts, x.Avg, x.Min, x.Max, x.Count))
                .ToList();
        }

        return live
            .GroupBy(x => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(x.Ts), Zone).Date)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var count = g.Sum(x => x.Count);
                var avg = count == 0 ? 0 : g.Sum(x => x.Avg * x.Count) / count;
                var ts = ReportPeriods.ToUtc(g.Key, Zone);
                return new ReportPoint(ts, avg, g.Min(x => x.Min), g.Max(x => x.Max), count);
            })
            .ToList();
    }
}
