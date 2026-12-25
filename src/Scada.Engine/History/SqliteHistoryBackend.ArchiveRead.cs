using Microsoft.EntityFrameworkCore;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

public partial class SqliteHistoryBackend
{
    // 归档感知的原始读取：在线月库优先，归档包只读补全；两者都按 (TagId, Ts) 去重，不写任何在线库。

    private static HistoryDbContext OpenReadOnlyHistory(string path) =>
        new(new DbContextOptionsBuilder<HistoryDbContext>()
            .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False")
            .Options);

    private (long From, long To) MonthBounds(int year, int month)
    {
        var localStart = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var localEnd = localStart.AddMonths(1);
        var start = new DateTimeOffset(localStart, Zone.GetUtcOffset(localStart)).ToUnixTimeMilliseconds();
        var end = new DateTimeOffset(localEnd, Zone.GetUtcOffset(localEnd)).ToUnixTimeMilliseconds() - 1;
        return (start, end);
    }

    private bool HasArchivesCovering(long from, long to) => _archive.FindArchiveIdsCovering(from, to).Count > 0;

    private async IAsyncEnumerable<HistoryValue> ReadRawShardStreamAsync(int year, int month, IReadOnlyCollection<int>? tagIds,
        long from, long to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var db = _factory.CreateRaw(year, month);
        var query = db.HistoryValues.AsNoTracking().Where(x => x.Ts >= from && x.Ts <= to);
        if (tagIds is { Count: > 0 }) query = query.Where(x => tagIds.Contains(x.TagId));
        var rows = query
            .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
            .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated));
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
            yield return row;
    }

    private async IAsyncEnumerable<HistoryValue> ReadArchiveRawStreamAsync(string archiveId, IReadOnlyCollection<int>? tagIds,
        long from, long to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var path = await _archive.ResolveReadablePathAsync(archiveId, cancellationToken);
        if (path is null) yield break;
        await using var db = OpenReadOnlyHistory(path);
        var query = db.HistoryValues.AsNoTracking().Where(x => x.Ts >= from && x.Ts <= to);
        if (tagIds is { Count: > 0 }) query = query.Where(x => tagIds.Contains(x.TagId));
        var rows = query
            .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
            .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated));
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
            yield return row;
    }

    /// <summary>全测点原始流（在线月库 + 归档包，在线优先去重），供聚合计算源窗口等需要全量测点的统一路径使用。</summary>
    private async IAsyncEnumerable<HistoryValue> ReadAllRawStreamAsync(long from, long to,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var sources = new List<IAsyncEnumerable<HistoryValue>>();
        foreach (var (year, month) in MonthsBetween(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(_factory.GetRawPath(year, month))) continue;
            sources.Add(ReadRawShardStreamAsync(year, month, null, from, to, cancellationToken));
        }
        if (HasArchivesCovering(from, to))
            foreach (var archiveId in _archive.FindArchiveIdsCovering(from, to))
                sources.Add(ReadArchiveRawStreamAsync(archiveId, null, from, to, cancellationToken));
        if (sources.Count == 0) yield break;
        if (sources.Count == 1)
        {
            await foreach (var row in sources[0].WithCancellation(cancellationToken)) yield return row;
            yield break;
        }
        await foreach (var row in HistoryStreamMerger.MergeAsync(sources, x => (x.TagId, x.Ts), cancellationToken).WithCancellation(cancellationToken))
            yield return row;
    }

    private async IAsyncEnumerable<AggregatePoint> ReadAggregateShardStreamAsync(int year, HistoryResolution resolution,
        IReadOnlyCollection<int> tagIds, long from, long to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var db = _factory.CreateAggregate(year);
        var rows = resolution == HistoryResolution.FiveMinute
            ? db.Agg5Min.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                .AsAsyncEnumerable()
            : db.AggHour.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                .AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(cancellationToken))
            yield return row;
    }

    private async Task<List<HistoryValue>> ReadRawRowsFromArchivesAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken)
    {
        var merged = new Dictionary<(int TagId, long Ts), HistoryValue>();
        foreach (var archiveId in _archive.FindArchiveIdsCovering(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = await _archive.ResolveReadablePathAsync(archiveId, cancellationToken);
            if (path is null) continue;
            await using var db = OpenReadOnlyHistory(path);
            var rows = await db.HistoryValues.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated))
                .ToListAsync(cancellationToken);
            foreach (var row in rows) merged.TryAdd((row.TagId, row.Ts), row);
        }
        return merged.Values.OrderBy(x => x.TagId).ThenBy(x => x.Ts).ToList();
    }

    /// <summary>合并在线月库与归档包，返回 [from, to] 内的原始样本（按测点、时间排序）；在线数据优先。</summary>
    private async Task<List<HistoryValue>> QueryRawRowsIncludingArchiveAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken)
    {
        var merged = new Dictionary<(int TagId, long Ts), HistoryValue>();
        foreach (var (year, month) in MonthsBetween(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(_factory.GetRawPath(year, month))) continue;
            await using var db = _factory.CreateRaw(year, month);
            var rows = await db.HistoryValues.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated))
                .ToListAsync(cancellationToken);
            foreach (var row in rows) merged[(row.TagId, row.Ts)] = row;
        }
        foreach (var row in await ReadRawRowsFromArchivesAsync(tagIds, from, to, cancellationToken))
            merged.TryAdd((row.TagId, row.Ts), row);
        return merged.Values.OrderBy(x => x.TagId).ThenBy(x => x.Ts).ToList();
    }
}
