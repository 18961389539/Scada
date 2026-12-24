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