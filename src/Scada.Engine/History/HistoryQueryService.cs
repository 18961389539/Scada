using System.Diagnostics;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

public sealed record HistoryReconcileBucket(
    int TagId, long From, long To,
    int RawCount, int RawBadCount, int RawSimulatedCount, double? RawAvg, double? RawMin, double? RawMax,
    int? AggregateCount, int? AggregateBadCount, int? AggregateSimulatedCount, double? AggregateAvg, double? AggregateMin, double? AggregateMax,
    bool Matched, string? Issue);

public sealed record HistoryReconcileReport(
    long From, long To, string Resolution, int Checked, int Mismatches,
    IReadOnlyList<HistoryReconcileBucket> Buckets, string Note);

public sealed record HistoryQueryResult(
    HistoryResolution Resolution,
    IReadOnlyList<HistorySeries> Series,
    bool Downsampled = false,
    int PointLimit = 0,
    IReadOnlyList<HistoryGap>? Gaps = null,
    IReadOnlyList<HistoryHoldEvidence>? Holds = null);

/// <summary>历史原始记录表的单行（按 TagId、Ts 升序的键集分页输出）。</summary>
public sealed record HistoryRawRow(int TagId, long Ts, double Value, TagQuality Quality, string? Text, bool Simulated);

/// <summary>原始记录游标分页结果：只装配当前页（最多 limit 行），hasMore 表示还有下一页。</summary>
public sealed record HistoryRawRowPage(IReadOnlyList<HistoryRawRow> Items, bool HasMore, int Limit);

public sealed class HistoryQueryException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class HistoryQueryService : IDisposable
{
    private static readonly TimeSpan RawLimit = TimeSpan.FromHours(6);
    private static readonly TimeSpan FiveMinuteLimit = TimeSpan.FromDays(7);

    private readonly IHistoryStore _store;
    private readonly SemaphoreSlim _slots;
    private readonly ScadaSettings _settings;
    private readonly HistoryLossLog? _loss;
    private readonly IDbContextFactory<ConfigDbContext>? _config;
    private readonly IDbContextFactory<RuntimeDbContext>? _runtime;
    private long _rejected;
    private long _timedOut;
    private long _readLimited;
    private long _completedQueries, _durationSumBits, _maxDurationBits;

    public HistoryQueryService(IHistoryStore store, IOptions<ScadaSettings>? settings = null, HistoryLossLog? loss = null,
        IDbContextFactory<ConfigDbContext>? config = null, IDbContextFactory<RuntimeDbContext>? runtime = null)
    {
        _store = store;
        _settings = settings?.Value ?? new ScadaSettings();
        _loss = loss;
        _config = config;
        _runtime = runtime;
        MaxConcurrent = Math.Clamp(_settings.HistoryQueryMaxConcurrent, 1, 64);
        _slots = new SemaphoreSlim(MaxConcurrent, MaxConcurrent);
    }

    public int MaxConcurrent { get; }
    /// <summary>单次历史查询允许扫描的最大源采样点数（原始数据分块导出沿用同一安全上限）。</summary>
    public int QueryMaxReadPoints => Math.Max(1, _settings.HistoryQueryMaxReadPoints);
    public int ActiveQueries => MaxConcurrent - _slots.CurrentCount;
    public long RejectedQueries => Interlocked.Read(ref _rejected);
    public long TimedOutQueries => Interlocked.Read(ref _timedOut);
    public long ReadLimitedQueries => Interlocked.Read(ref _readLimited);
    public long CompletedQueries => Interlocked.Read(ref _completedQueries);
    public double AverageDurationMs => CompletedQueries == 0 ? 0 : BitConverter.Int64BitsToDouble(Interlocked.Read(ref _durationSumBits)) / CompletedQueries;
    public double MaxDurationMs => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _maxDurationBits));

    public Task<HistoryQueryResult> QueryAsync(
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        CancellationToken cancellationToken = default,
        int maxPoints = 0,
        int pixelWidth = 0,
        HistoryResolution? resolution = null)
        => ExecuteAsync(token => QueryCoreAsync(tagIds, from, to, token, maxPoints, pixelWidth, resolution), cancellationToken);

    /// <summary>
    /// 默认流式查询接口（P1-6）：返回 <see cref="IAsyncEnumerable{HistorySeries}"/>，
    /// 按 (TagId,Ts) 顺序边读边按标签分组/按像素宽度或点数预算抽稀，遇到下一个标签立即产出当前序列；
    /// 复用并发槽、读取点数上限、请求超时与调用方取消令牌，取消/提前释放枚举器会立即取消底层数据库读取。
    /// resolution 为空时按时间跨度自动选择原始/5 分钟/小时；显式指定时严格按指定聚合级别读取。
    /// </summary>
    public IAsyncEnumerable<HistorySeries> StreamSeriesAsync(
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        HistoryResolution? resolution = null,
        int maxPoints = 0,
        int pixelWidth = 0,
        int maxReadPoints = 0,
        int? timeoutSeconds = null,
        CancellationToken cancellationToken = default)
        => StreamSeriesCoreAsync(tagIds, from, to, resolution, maxPoints, pixelWidth, maxReadPoints, timeoutSeconds, cancellationToken);

    private async IAsyncEnumerable<HistorySeries> StreamSeriesCoreAsync(
        IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution? resolution, int maxPoints, int pixelWidth, int maxReadPoints, int? timeoutSeconds,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        ValidateResolution(resolution);
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _slots.WaitAsync(0, cancellationToken))
        {
            Interlocked.Increment(ref _rejected);
            throw new HistoryQueryException("history_query_busy", "历史查询繁忙，请稍后重试");
        }
        var started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds ?? _settings.HistoryQueryTimeoutSeconds, 1, 300)));
        try
        {
            var ids = tagIds.Distinct().ToArray();
            if (ids.Length == 0) yield break;
            var span = TimeSpan.FromMilliseconds(Math.Max(to - from, 0));
            var effective = resolution ?? (span <= RawLimit ? HistoryResolution.Raw
                : span <= FiveMinuteLimit ? HistoryResolution.FiveMinute : HistoryResolution.Hour);
            var budget = HistoryDownsampler.ResolvePointBudget(ids.Length, maxPoints, pixelWidth);
            var readLimit = maxReadPoints > 0 ? maxReadPoints : QueryMaxReadPoints;
            HistoryQueryContext context;
            {
                try { context = await LoadContextAsync(ids, from, to, timeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _timedOut);
                    throw new HistoryQueryException("history_query_timeout", "历史查询超时，请减少测点或调整查询区间");
                }
            }
            var digitalTags = effective == HistoryResolution.Raw && context.Archive is not null
                ? context.Archive.Values.Where(x => x.DataType == TagDataType.Bool).Select(x => x.TagId).ToHashSet()
                : null;
            IAsyncEnumerable<HistoryValue> values;
            if (effective == HistoryResolution.Raw)
            {
                var raw = _store is IHistoryStreamReader reader
                    ? reader.ReadAsync(ids, from, to, HistoryResolution.Raw, timeout.Token)
                    : FallbackRawStreamAsync(_store.QueryRawAsync, ids, from, to, timeout.Token);
                values = ReadLimitedAsync(raw, readLimit, timeout.Token);
            }
            else if (_store is IHistoryAggregateStreamReader aggregateReader)
            {
                var simulated = new List<AggregatePoint>();
                var rows = ReadLimitedAggregatesAsync(aggregateReader.ReadAggregatePointsAsync(ids, from, to, effective, timeout.Token),
                    readLimit, simulated, timeout.Token);
                values = ToHistoryValuesAsync(rows, timeout.Token);
            }
            else
            {
                var fallback = effective == HistoryResolution.FiveMinute
                    ? _store.QueryAggregate5MinAsync(ids, from, to, timeout.Token)
                    : _store.QueryAggregateHourAsync(ids, from, to, timeout.Token);
                values = ReadLimitedAsync(FallbackRawStreamAsync((_, _, _, _) => fallback, ids, from, to, timeout.Token), readLimit, timeout.Token);
            }
            await using var enumerator = HistoryDownsampler
                .GroupAndDownsampleAsync(values, ids, from, to, budget, digitalTags, timeout.Token)
                .GetAsyncEnumerator(timeout.Token);
            while (true)
            {
                bool hasNext;
                try { hasNext = await enumerator.MoveNextAsync(); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _timedOut);
                    throw new HistoryQueryException("history_query_timeout", "历史查询超时，请减少测点或调整查询区间");
                }
                if (!hasNext) break;
                yield return enumerator.Current;
            }
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Interlocked.Increment(ref _completedQueries);
            AddDouble(ref _durationSumBits, elapsed);
            MaxDouble(ref _maxDurationBits, elapsed);
            _slots.Release();
        }
    }

    private static void ValidateResolution(HistoryResolution? resolution)
    {
        if (resolution is { } value && value is not (HistoryResolution.Raw or HistoryResolution.FiveMinute or HistoryResolution.Hour))
            throw new HistoryQueryException("history_query_invalid_resolution", "不支持的聚合级别，仅支持 Raw / FiveMinute / Hour");
    }

    private static async IAsyncEnumerable<HistoryValue> FallbackRawStreamAsync(
        Func<IReadOnlyCollection<int>, long, long, CancellationToken, Task<IReadOnlyList<HistorySeries>>> load,
        IReadOnlyCollection<int> tagIds, long from, long to, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var seriesList = await load(tagIds, from, to, cancellationToken);
        foreach (var series in seriesList.OrderBy(x => x.TagId))
            foreach (var point in series.Points.OrderBy(x => x.Ts))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new HistoryValue(series.TagId, point.Ts, point.Value, point.Quality, point.Text, point.Simulated);
            }
    }

    public Task<IReadOnlyList<HistorySeries>> QueryRawExactAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default)
        => ExecuteAsync(token => QueryRawExactCoreAsync(tagIds, from, to, token), cancellationToken);

    /// <summary>原始数据局部核查：按原始分辨率读取，并附带缺口标注（不经过自动降采样/聚合）。</summary>
    /// <param name="maxReadPoints">可选覆盖精确读取上限（原始数据导出分块时使用）；0 表示沿用 HistoryAnalysisMaxPoints。</param>
    public Task<HistoryQueryResult> QueryRawExactResultAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default, int maxReadPoints = 0)
        => ExecuteAsync(async token =>
        {
            var limit = maxReadPoints > 0 ? maxReadPoints : Math.Max(1, _settings.HistoryAnalysisMaxPoints);
            var series = await QueryRawExactCoreAsync(tagIds, from, to, token, limit);
            return await FinalizeAsync(new HistoryQueryResult(HistoryResolution.Raw, series), tagIds, from, to, token);
        }, cancellationToken);

    /// <summary>
    /// 大表原始记录统一游标分页：按 (TagId, Ts) 稳定升序，用上一页最后一行的 (TagId, Ts) 作为键集游标。
    /// 流式读取并在装配到 limit+1 行后立即停止，不把整段历史装入内存；同一游标不会被新写入/删除漂移。
    /// 传入 afterTagId 时只从该测点 afterTs 之后继续（或从下一个测点开始），每页扫描量与页大小成正比。
    /// </summary>
    public Task<HistoryRawRowPage> QueryRawRowsPageAsync(
        IReadOnlyCollection<int> tagIds, long from, long to,
        int? afterTagId, long afterTs, int limit, CancellationToken cancellationToken = default)
        => ExecuteAsync(async token =>
        {
            if (limit is < 1 or > 5000)
                throw new HistoryQueryException("history_query_invalid_limit", "原始记录分页大小须为 1–5000");
            var ids = tagIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();
            if (ids.Length == 0 || to < from)
                return new HistoryRawRowPage([], false, limit);
            if (afterTagId is < 0 || afterTs < 0)
                throw new HistoryQueryException("invalid_cursor", "分页游标无效，请从第一页重新查询");
            var items = new List<HistoryRawRow>(limit + 1);
            var cursorTag = afterTagId ?? 0;
            if (cursorTag > 0 && ids.Contains(cursorTag))
            {
                // 同一测点内时间戳严格递增：只读该测点游标之后的部分，避免重扫前面的行。
                if (afterTs < long.MaxValue)
                    await AppendRawRowsAsync(ReadRawSubsetAsync([cursorTag], afterTs + 1, to, token), items, limit, token);
            }
            if (items.Count <= limit)
            {
                var remaining = cursorTag > 0 ? ids.Where(id => id > cursorTag).ToArray() : ids;
                await AppendRawRowsAsync(ReadRawSubsetAsync(remaining, from, to, token), items, limit, token);
            }
            var hasMore = items.Count > limit;
            var page = hasMore ? items.GetRange(0, limit) : items;
            return new HistoryRawRowPage(page, hasMore, limit);
        }, cancellationToken);

    private static async Task AppendRawRowsAsync(
        IAsyncEnumerable<HistoryValue> source, List<HistoryRawRow> target, int limit, CancellationToken token)
    {
        await foreach (var value in source.WithCancellation(token))
        {
            token.ThrowIfCancellationRequested();
            target.Add(new HistoryRawRow(value.TagId, value.Ts, value.Value, value.Quality, value.Text, value.Simulated));
            if (target.Count > limit) return;
        }
    }

    private async IAsyncEnumerable<HistoryValue> ReadRawSubsetAsync(
        int[] tagIds, long from, long to, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Length == 0 || from > to) yield break;
        var stream = _store is IHistoryStreamReader reader
            ? reader.ReadAsync(tagIds, from, to, HistoryResolution.Raw, cancellationToken)
            : FallbackRawStreamAsync(_store.QueryRawAsync, tagIds, from, to, cancellationToken);
        await foreach (var value in stream.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return value;
        }
    }

    private async Task<IReadOnlyList<HistorySeries>> QueryRawExactCoreAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken token, int? readLimit = null)
    {
        var limit = readLimit ?? Math.Max(1, _settings.HistoryAnalysisMaxPoints);
        if (_store is IHistoryStreamReader reader)
            return await CollectAsync(ReadLimitedAsync(reader.ReadAsync(tagIds, from, to, HistoryResolution.Raw, token), limit, token), token);
        var series = await _store.QueryRawAsync(tagIds, from, to, token);
        if (series.Sum(x => (long)x.Points.Count) > limit) throw ReadLimitExceeded();
        return series;
    }

    private async Task<HistoryQueryResult> QueryCoreAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken, int maxPoints, int pixelWidth = 0,
        HistoryResolution? requestedResolution = null)
    {
        ValidateResolution(requestedResolution);
        var span = TimeSpan.FromMilliseconds(Math.Max(to - from, 0));
        // 多分辨率：按时间跨度选择最细且可承受的数据源（≤6h 原始采样、≤7d 5 分钟聚合、更长小时聚合）；
        // 调用方显式指定 resolution 时优先按指定聚合级别读取（P1-6）。
        // 返回点数由时间跨度和绘图区像素宽度共同决定，单曲线默认不超过 5000 点。
        var resolution = requestedResolution ?? (span <= RawLimit ? HistoryResolution.Raw
            : span <= FiveMinuteLimit ? HistoryResolution.FiveMinute : HistoryResolution.Hour);
        var distinctCount = tagIds.Distinct().Count();
        var budget = HistoryDownsampler.ResolvePointBudget(distinctCount, maxPoints, pixelWidth);
        // 原始分辨率下先加载归档语义，数字量按状态变化点抽稀；上下文读取失败时按模拟量处理，不阻断查询。
        var context = await LoadContextAsync(tagIds, from, to, cancellationToken);
        var digitalTags = resolution == HistoryResolution.Raw && context.Archive is not null
            ? context.Archive.Values.Where(x => x.DataType == TagDataType.Bool).Select(x => x.TagId).ToHashSet()
            : null;
        if (_store is IHistoryAggregateStreamReader aggregateReader &&
            resolution is HistoryResolution.FiveMinute or HistoryResolution.Hour)
        {
            var simulated = new List<AggregatePoint>();
            var rows = ReadLimitedAggregatesAsync(
                aggregateReader.ReadAggregatePointsAsync(tagIds, from, to, resolution, cancellationToken),
                Math.Max(1, _settings.HistoryQueryMaxReadPoints), simulated, cancellationToken);
            if (budget <= 0)
            {
                var series = await CollectAsync(ToHistoryValuesAsync(rows, cancellationToken), cancellationToken);
                return await FinalizeAsync(new HistoryQueryResult(resolution, series), tagIds, from, to, cancellationToken, simulated, context);
            }
            var (streamed, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(
                ToHistoryValuesAsync(rows, cancellationToken), tagIds, from, to, budget, cancellationToken);
            return await FinalizeAsync(new HistoryQueryResult(resolution, streamed, downsampled, budget),
                tagIds, from, to, cancellationToken, simulated, context);
        }
        if (_store is IHistoryStreamReader reader)
        {
            var values = ReadLimitedAsync(reader.ReadAsync(tagIds, from, to, resolution, cancellationToken),
                Math.Max(1, _settings.HistoryQueryMaxReadPoints), cancellationToken);
            if (budget <= 0)
                return await FinalizeAsync(new HistoryQueryResult(resolution, await CollectAsync(values, cancellationToken)), tagIds, from, to, cancellationToken, null, context);
            var (series, downsampled) = await HistoryDownsampler.ApplyStreamingAsync(
                values, tagIds, from, to, budget, cancellationToken, digitalTags);
            return await FinalizeAsync(new HistoryQueryResult(resolution, series, downsampled, budget), tagIds, from, to, cancellationToken, null, context);
        }
        if (span <= RawLimit)
            return await FinalizeAsync(Limit(HistoryResolution.Raw, await _store.QueryRawAsync(tagIds, from, to, cancellationToken), budget, digitalTags), tagIds, from, to, cancellationToken, null, context);
        if (span <= FiveMinuteLimit)
            return await FinalizeAsync(Limit(HistoryResolution.FiveMinute, await _store.QueryAggregate5MinAsync(tagIds, from, to, cancellationToken), budget), tagIds, from, to, cancellationToken, null, context);
        return await FinalizeAsync(Limit(HistoryResolution.Hour, await _store.QueryAggregateHourAsync(tagIds, from, to, cancellationToken), budget), tagIds, from, to, cancellationToken, null, context);
    }

    /// <summary>
    /// 原始与小时汇总对账：按同一工厂时区小时边界 [h, h+1h) 逐桶比较原始聚合与已落库小时汇总，
    /// 计数、坏质量/仿真计数与有效样本的均/最小/最大必须一致，否则标出差异。
    /// </summary>
    public Task<HistoryReconcileReport> ReconcileHourlyAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken = default)
        => ExecuteAsync(async token =>
        {
            if (tagIds.Count == 0 || to < from)
                return new HistoryReconcileReport(from, to, nameof(HistoryResolution.Hour), 0, 0, [], "没有可对账的测点或时间范围无效");
            var zone = ResolveZone(_settings.ShiftTimeZone);
            var alignedFrom = ZoneTime.FloorHour(from, zone);
            var alignedTo = ZoneTime.FloorHour(to, zone);
            if (alignedTo < to || alignedTo == alignedFrom && to > from) alignedTo += 3_600_000L;
            var ids = tagIds.Distinct().ToArray();
            var buckets = new List<HistoryReconcileBucket>();
            for (var hour = alignedFrom; hour < alignedTo; hour += 3_600_000L)
            {
                token.ThrowIfCancellationRequested();
                var hourEnd = hour + 3_600_000L;
                var rawRows = (await _store.QueryRawAggregatesAsync(hour, hourEnd, token))
                    .Where(x => ids.Contains(x.TagId)).ToDictionary(x => x.TagId);
                var aggregateRows = (await _store.QueryAggregatePointsAsync(ids, hour, hourEnd, HistoryResolution.Hour, token))
                    .Where(x => x.Ts == hour).ToDictionary(x => x.TagId);
                foreach (var tagId in ids)
                {
                    rawRows.TryGetValue(tagId, out var raw);
                    aggregateRows.TryGetValue(tagId, out var aggregate);
                    if (raw is null && aggregate is null) continue;
                    var rawCount = raw?.Count ?? 0;
                    var rawBad = raw?.BadCount ?? 0;
                    var rawSim = raw?.SimulatedCount ?? 0;
                    var issues = new List<string>();
                    if (aggregate is null)
                    {
                        if (rawCount > 0 || rawBad > 0 || rawSim > 0) issues.Add("缺少小时汇总");
                    }
                    else
                    {
                        if ((aggregate.Count, aggregate.BadCount, aggregate.SimulatedCount) != (rawCount, rawBad, rawSim))
                            issues.Add($"计数不一致（原始 {rawCount}/{rawBad}/{rawSim}，汇总 {aggregate.Count}/{aggregate.BadCount}/{aggregate.SimulatedCount}）");
                        if (rawCount > 0 && aggregate.Count > 0)
                        {
                            var rawAvg = raw?.Avg ?? 0;
                            var rawMin = raw?.Min ?? 0;
                            var rawMax = raw?.Max ?? 0;
                            if (Math.Abs(rawAvg - aggregate.Avg) > 1e-6 || Math.Abs(rawMin - aggregate.Min) > 1e-6 || Math.Abs(rawMax - aggregate.Max) > 1e-6)
                                issues.Add($"统计值不一致（原始 {rawAvg:0.####}/{rawMin:0.####}/{rawMax:0.####}，汇总 {aggregate.Avg:0.####}/{aggregate.Min:0.####}/{aggregate.Max:0.####}）");
                        }
                    }
                    buckets.Add(new HistoryReconcileBucket(tagId, hour, hourEnd,
                        rawCount, rawBad, rawSim, raw?.Avg, raw?.Min, raw?.Max,
                        aggregate?.Count, aggregate?.BadCount, aggregate?.SimulatedCount, aggregate?.Avg, aggregate?.Min, aggregate?.Max,
                        issues.Count == 0, issues.Count == 0 ? null : string.Join("；", issues)));
                }
            }
            var mismatches = buckets.Count(x => !x.Matched);
            return new HistoryReconcileReport(alignedFrom, alignedTo, nameof(HistoryResolution.Hour), buckets.Count, mismatches, buckets,
                mismatches == 0
                    ? "原始与小时汇总在相同小时边界上逐桶一致"
                    : "存在不一致的小时桶，请检查聚合任务是否已处理对应窗口或重建聚合");
        }, cancellationToken);

    private static TimeZoneInfo ResolveZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Utc; }
    }

    public Task<IReadOnlyList<HistoryValue>> SnapshotAsync(
        IReadOnlyCollection<int> tagIds, long ts, CancellationToken cancellationToken = default)
        => ExecuteAsync(async token => _store is IHistoryStreamReader reader
            ? await reader.LastBeforeAsync(tagIds, ts, token)
            : Array.Empty<HistoryValue>(), cancellationToken);

    private async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _slots.WaitAsync(0, cancellationToken))
        {
            Interlocked.Increment(ref _rejected);
            throw new HistoryQueryException("history_query_busy", "历史查询繁忙，请稍后重试");
        }
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.HistoryQueryTimeoutSeconds, 1, 300)));
            try { return await query(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                Interlocked.Increment(ref _timedOut);
                throw new HistoryQueryException("history_query_timeout", "历史查询超时，请减少测点或调整查询区间");
            }
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Interlocked.Increment(ref _completedQueries);
            AddDouble(ref _durationSumBits, elapsed);
            MaxDouble(ref _maxDurationBits, elapsed);
            _slots.Release();
        }
    }

    private static void AddDouble(ref long bits, double value)
    {
        while (true)
        {
            var current = Interlocked.Read(ref bits);
            var next = BitConverter.DoubleToInt64Bits(BitConverter.Int64BitsToDouble(current) + value);
            if (Interlocked.CompareExchange(ref bits, next, current) == current) return;
        }
    }

    private static void MaxDouble(ref long bits, double value)
    {
        while (true)
        {
            var current = Interlocked.Read(ref bits);
            if (BitConverter.Int64BitsToDouble(current) >= value) return;
            var next = BitConverter.DoubleToInt64Bits(value);
            if (Interlocked.CompareExchange(ref bits, next, current) == current) return;
        }
    }

    private async IAsyncEnumerable<HistoryValue> ReadLimitedAsync(IAsyncEnumerable<HistoryValue> values, int limit,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = 0;
        await foreach (var value in values.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > limit) throw ReadLimitExceeded();
            yield return value;
        }
    }

    private async IAsyncEnumerable<AggregatePoint> ReadLimitedAggregatesAsync(
        IAsyncEnumerable<AggregatePoint> rows, int limit, List<AggregatePoint> simulated,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = 0;
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > limit) throw ReadLimitExceeded();
            if (row.SimulatedCount > 0) simulated.Add(row);
            yield return row;
        }
    }

    private static async IAsyncEnumerable<HistoryValue> ToHistoryValuesAsync(
        IAsyncEnumerable<AggregatePoint> rows,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            if (row.Count <= 0) continue;
            yield return new HistoryValue(row.TagId, row.Ts, row.Avg,
                row.BadCount > 0 ? TagQuality.Uncertain : TagQuality.Good);
        }
    }

    private HistoryQueryException ReadLimitExceeded()
    {
        Interlocked.Increment(ref _readLimited);
        return new HistoryQueryException("history_query_read_limit", "历史数据超过安全读取上限，请减少测点或调整查询区间");
    }

    private static async Task<IReadOnlyList<HistorySeries>> CollectAsync(IAsyncEnumerable<HistoryValue> values, CancellationToken cancellationToken)
    {
        var series = new Dictionary<int, HistorySeries>();
        await foreach (var value in values.WithCancellation(cancellationToken))
        {
            if (!series.TryGetValue(value.TagId, out var item)) series[value.TagId] = item = new HistorySeries { TagId = value.TagId };
            item.Points.Add(new HistoryPoint(value.Ts, value.Value, value.Quality, value.Text, value.Simulated));
        }
        return series.Values.OrderBy(x => x.TagId).ToArray();
    }

    public void Dispose() => _slots.Dispose();

    private async Task<HistoryQueryResult> FinalizeAsync(
        HistoryQueryResult result, IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken,
        IReadOnlyList<AggregatePoint>? aggregates = null, HistoryQueryContext? context = null)
    {
        if (result.Resolution is HistoryResolution.FiveMinute or HistoryResolution.Hour && aggregates is null)
            aggregates = await _store.QueryAggregatePointsAsync(tagIds, from, to, result.Resolution, cancellationToken);
        context ??= await LoadContextAsync(tagIds, from, to, cancellationToken);
        return WithGaps(EnsureSimulatedSeries(result, aggregates), tagIds, from, to, aggregates, context);
    }

    private sealed record HistoryQueryContext(
        IReadOnlyDictionary<int, HistoryArchiveSemantics>? Archive,
        IReadOnlyList<HistoryOfflineWindow>? Offline);

    // 读取归档语义、设备离线窗口与区间前最后一次采样：用于把“仅变化归档的恒定保持”和“中途失联”分开。
    // 上下文库不可用时退回旧的按点间距启发式，不阻断历史查询。
    private async Task<HistoryQueryContext> LoadContextAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken)
    {
        if ((_config is null && _runtime is null) || tagIds.Count == 0)
            return new HistoryQueryContext(null, null);
        try
        {
            var ids = tagIds.ToArray();
            Dictionary<int, HistoryArchiveSemantics>? archive = null;
            List<HistoryOfflineWindow>? offline = null;
            if (_config is not null)
            {
                await using var db = await _config.CreateDbContextAsync(cancellationToken);
                var tags = await db.Tags.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, x.ArchiveMode, x.DataType, x.ArchivePeriodSec, x.DeviceId }).ToListAsync(cancellationToken);
                var deviceIds = tags.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
                var deviceNames = deviceIds.Length == 0
                    ? new Dictionary<int, string>()
                    : await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
                archive = new Dictionary<int, HistoryArchiveSemantics>();
                foreach (var tag in tags)
                    archive[tag.Id] = new HistoryArchiveSemantics(tag.Id, tag.ArchiveMode, tag.DataType, tag.ArchivePeriodSec, tag.DeviceId,
                        tag.DeviceId is int deviceId && deviceNames.TryGetValue(deviceId, out var name) ? name : null);
            }
            if (_runtime is not null)
            {
                await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
                var rows = await db.AlarmEvents.AsNoTracking()
                    .Where(x => x.DeviceId != null && x.TagId == null && x.Category == AlarmCategory.Diagnostic
                        && x.Message.StartsWith("设备离线：") && x.StartTs <= to && (x.EndTs == null || x.EndTs >= from))
                    .Select(x => new { DeviceId = x.DeviceId!.Value, x.StartTs, x.EndTs, x.Message }).ToListAsync(cancellationToken);
                offline = rows.Select(x => new HistoryOfflineWindow(x.DeviceId, x.StartTs, x.EndTs ?? to,
                    x.Message.Length > 120 ? x.Message[..120] : x.Message)).ToList();
            }
            if (archive is not null && _store is IHistoryStreamReader reader)
            {
                var priorIds = archive.Values.Where(x => x.HoldUntilChange).Select(x => x.TagId).ToArray();
                if (priorIds.Length > 0)
                {
                    var prior = await reader.LastBeforeAsync(priorIds, from - 1, cancellationToken);
                    foreach (var row in prior)
                        if (archive.TryGetValue(row.TagId, out var semantics))
                            archive[row.TagId] = semantics with
                            {
                                PriorSample = new HistoryPoint(row.Ts, row.Value, row.Quality, row.Text, row.Simulated)
                            };
                }
            }
            return new HistoryQueryContext(archive, offline);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HistoryQueryContext(null, null);
        }
    }

    private static HistoryQueryResult EnsureSimulatedSeries(HistoryQueryResult result, IReadOnlyList<AggregatePoint>? aggregates)
    {
        if (aggregates is null) return result;
        var series = result.Series.ToList();
        var present = series.Select(x => x.TagId).ToHashSet();
        foreach (var tagId in aggregates.Where(x => x.SimulatedCount > 0).Select(x => x.TagId).Distinct())
        {
            if (present.Add(tagId))
                series.Add(new HistorySeries { TagId = tagId });
        }
        return result with { Series = series.OrderBy(x => x.TagId).ToList() };
    }

    private HistoryQueryResult WithGaps(HistoryQueryResult result, IReadOnlyCollection<int> tagIds, long from, long to,
        IReadOnlyList<AggregatePoint>? aggregates, HistoryQueryContext context)
    {
        var loss = _loss?.Overlapping(from, to);
        var simulated = aggregates is null
            ? Array.Empty<HistoryGap>()
            : HistoryGapFinder.FromSimulatedAggregates(aggregates, from, to, result.Resolution);
        var simulatedTags = simulated.Select(x => x.TagId).ToHashSet();
        var seriesForMissing = result.Series.Where(s => s.Points.Count > 0 || !simulatedTags.Contains(s.TagId)).ToList();
        if (context.Archive is not null)
        {
            var present = seriesForMissing.Select(s => s.TagId).ToHashSet();
            foreach (var tagId in tagIds)
                if (!present.Contains(tagId) && !simulatedTags.Contains(tagId) && context.Archive.ContainsKey(tagId))
                    seriesForMissing.Add(new HistorySeries { TagId = tagId });
        }
        var analysis = HistoryGapFinder.Analyze(seriesForMissing, from, to, result.Resolution, loss, context.Archive, context.Offline);
        return result with { Gaps = HistoryGapFinder.Merge(analysis.Gaps.Concat(simulated)), Holds = analysis.Holds };
    }


    private static HistoryQueryResult Limit(HistoryResolution resolution, IReadOnlyList<HistorySeries> series, int maxPoints,
        IReadOnlySet<int>? digitalTagIds = null)
    {
        if (maxPoints <= 0)
        {
            return new HistoryQueryResult(resolution, series);
        }

        var (limited, downsampled) = HistoryDownsampler.Apply(series, maxPoints, digitalTagIds);
        return new HistoryQueryResult(resolution, limited, downsampled, maxPoints);
    }
}
