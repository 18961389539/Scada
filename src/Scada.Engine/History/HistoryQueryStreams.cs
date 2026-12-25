using System.Runtime.CompilerServices;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>
/// P1-6 历史查询流式优先辅助：上层调用方通过这里读取原始采样，优先走 IHistoryStreamReader 的
/// IAsyncEnumerable 流；只有不提供流接口的旧后端/测试替身才退化为 QueryRawAsync 后逐点枚举。
/// </summary>
public static class HistoryQueryStreams
{
    public const string ReadLimitCode = "history_query_read_limit";
    public const string TimeoutCode = "history_query_timeout";

    public static async IAsyncEnumerable<HistoryValue> StreamRawAsync(this IHistoryStore store, IReadOnlyCollection<int> tagIds,
        long from, long to, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        if (store is IHistoryStreamReader reader)
        {
            await foreach (var row in reader.ReadAsync(tagIds, from, to, HistoryResolution.Raw, cancellationToken).WithCancellation(cancellationToken))
                yield return row;
            yield break;
        }
        var seriesList = await store.QueryRawAsync(tagIds, from, to, cancellationToken);
        foreach (var series in seriesList.OrderBy(x => x.TagId))
            foreach (var point in series.Points.OrderBy(x => x.Ts))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new HistoryValue(series.TagId, point.Ts, point.Value, point.Quality, point.Text, point.Simulated);
            }
    }

    /// <summary>把按 (TagId,Ts) 有序的原始流按标签分组，边读边产出完整序列（不跨标签缓存）。</summary>
    public static async IAsyncEnumerable<HistorySeries> GroupSeriesAsync(this IAsyncEnumerable<HistoryValue> rows,
        IReadOnlyCollection<int>? tagIds = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var allowed = tagIds is { Count: > 0 } ? tagIds.ToHashSet() : null;
        var currentTag = 0;
        List<HistoryPoint>? points = null;
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (allowed is not null && !allowed.Contains(row.TagId)) continue;
            if (points is not null && row.TagId != currentTag)
            {
                yield return new HistorySeries { TagId = currentTag, Points = points };
                points = null;
            }
            if (points is null)
            {
                currentTag = row.TagId;
                points = new List<HistoryPoint>();
            }
            points.Add(new HistoryPoint(row.Ts, row.Value, row.Quality, row.Text, row.Simulated));
        }
        if (points is not null) yield return new HistorySeries { TagId = currentTag, Points = points };
    }

    /// <summary>
    /// 兼容返回列表的精确读取（重放/报表兼容接口）：底层仍走流式读取并边读边分组，
    /// 同时施加源点数上限与请求超时；超限/超时分别抛出历史查询稳定错误码。
    /// </summary>
    public static async Task<IReadOnlyList<HistorySeries>> ReadRawSeriesBoundedAsync(this IHistoryStore store,
        IReadOnlyCollection<int> tagIds, long from, long to, int maxReadPoints, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (tagIds.Count == 0 || to < from) return [];
        var limit = Math.Max(1, maxReadPoints);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(30));
        var result = new List<HistorySeries>();
        var currentTag = 0;
        List<HistoryPoint>? points = null;
        long count = 0;
        try
        {
            await foreach (var row in store.StreamRawAsync(tagIds, from, to, deadline.Token).WithCancellation(deadline.Token))
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (++count > limit)
                    throw new HistoryQueryException(ReadLimitCode, $"历史数据超过安全读取上限（{limit} 点），请缩小查询区间或改用流式接口");
                if (points is not null && row.TagId != currentTag)
                {
                    result.Add(new HistorySeries { TagId = currentTag, Points = points });
                    points = null;
                }
                if (points is null)
                {
                    currentTag = row.TagId;
                    points = new List<HistoryPoint>();
                }
                points.Add(new HistoryPoint(row.Ts, row.Value, row.Quality, row.Text, row.Simulated));
            }
            if (points is not null) result.Add(new HistorySeries { TagId = currentTag, Points = points });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new HistoryQueryException(TimeoutCode, "历史查询超时，请减少测点或调整查询区间");
        }
        return result.OrderBy(x => x.TagId).ToList();
    }
}

/// <summary>底层 QueryRawAsync 兼容物化接口的有界流式收集器：超过源点数上限或超时返回稳定错误码。</summary>
internal static class HistorySeriesCollector
{
    public static async Task<IReadOnlyList<HistorySeries>> CollectRawBoundedAsync(
        Func<CancellationToken, IAsyncEnumerable<HistoryValue>> create, int maxReadPoints, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var limit = Math.Max(1, maxReadPoints);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 300)));
        var result = new Dictionary<int, HistorySeries>();
        long count = 0;
        try
        {
            await foreach (var row in create(deadline.Token).WithCancellation(deadline.Token))
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (++count > limit)
                    throw new HistoryQueryException(HistoryQueryStreams.ReadLimitCode, $"历史数据超过安全读取上限（{limit} 点），请缩小查询区间或改用流式接口");
                if (!result.TryGetValue(row.TagId, out var series))
                    result[row.TagId] = series = new HistorySeries { TagId = row.TagId };
                series.Points.Add(new HistoryPoint(row.Ts, row.Value, row.Quality, row.Text, row.Simulated));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new HistoryQueryException(HistoryQueryStreams.TimeoutCode, "历史查询超时，请减少测点或调整查询区间");
        }
        return result.Values.OrderBy(x => x.TagId).ToList();
    }
}
