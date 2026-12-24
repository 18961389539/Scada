using System.Globalization;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;

namespace Scada.Engine.History;

/// <summary>
/// 历史查询计划器：把一次查询拆成在线分片 / 归档包读取源。计划里的每个源都是只读的
/// （在线分片只读打开，归档包解压到私有只读缓存），执行走独立并发槽与超时预算，
/// 不触碰实时采集线程和在线写入连接，因此不会阻塞实时采集。
/// </summary>
public sealed class SqliteHistoryQueryPlanner : IHistoryQueryPlanner
{
    private readonly IHistoryDbFactory _factory;
    private readonly ScadaSettings _settings;
    private readonly IHistoryArchive _archive;

    public SqliteHistoryQueryPlanner(IHistoryDbFactory factory, IOptions<ScadaSettings> settings, IHistoryArchive archive)
    {
        _factory = factory;
        _settings = settings.Value;
        _archive = archive;
    }

    private TimeZoneInfo Zone => HistoryCalendar.Resolve(_settings.ShiftTimeZone);

    public HistoryQueryPlan Plan(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, DateTimeOffset now)
    {
        var sources = new List<HistoryQuerySource>();
        if (tagIds.Count > 0 && to >= from)
        {
            if (resolution == HistoryResolution.Raw)
            {
                var archiveIds = _archive.FindArchiveIdsCovering(from, to);
                foreach (var (year, month) in HistoryCalendar.MonthsOverlapping(from, to, Zone))
                {
                    var (monthFrom, monthTo) = MonthBounds(year, month);
                    var name = $"raw_{year:0000}{month:00}";
                    var active = _factory.GetRawPath(year, month);
                    var hasActive = File.Exists(active);
                    if (hasActive)
                    {
                        sources.Add(new HistoryQuerySource(HistoryQuerySourceKind.ActiveShard, HistoryTier.History, resolution, name,
                            active, Math.Max(from, monthFrom), Math.Min(to, monthTo), false, true));
                    }
                    var before = sources.Count;
                    foreach (var id in archiveIds)
                    {
                        if (!ArchiveOverlaps(id, from, to, out var aFrom, out var aTo, out var aName)) continue;
                        if (!id.StartsWith(name, StringComparison.Ordinal)) continue;
                        sources.Add(new HistoryQuerySource(HistoryQuerySourceKind.ArchivePackage, HistoryTier.Archive, resolution, id,
                            Path.Combine(_archive.ArchiveRoot, "packages", id + SqliteHistoryArchive.PackageSuffix),
                            Math.Max(from, aFrom), Math.Min(to, aTo), true, true));
                    }
                    if (!hasActive && sources.Count == before)
                    {
                        sources.Add(new HistoryQuerySource(HistoryQuerySourceKind.Unavailable, HistoryTier.History, resolution, name,
                            active, Math.Max(from, monthFrom), Math.Min(to, monthTo), false, true));
                    }
                    else if (!hasActive && archiveIds.Count == 0)
                    {
                        sources.Add(new HistoryQuerySource(HistoryQuerySourceKind.Unavailable, HistoryTier.History, resolution, name,
                            active, Math.Max(from, monthFrom), Math.Min(to, monthTo), false, true));
                    }
                }
            }
            else
            {
                var firstYear = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, from)).UtcDateTime.Year;
                var lastYear = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, to)).UtcDateTime.Year;
                for (var year = firstYear; year <= lastYear; year++)
                {
                    var path = _factory.GetAggregatePath(year);
                    var exists = File.Exists(path);
                    sources.Add(new HistoryQuerySource(exists ? HistoryQuerySourceKind.ActiveShard : HistoryQuerySourceKind.Unavailable,
                        HistoryTier.History, resolution, $"agg_{year:0000}", path, from, to, false, true));
                }
            }
        }

        var activeCount = sources.Count(x => x.Kind == HistoryQuerySourceKind.ActiveShard);
        var archiveCount = sources.Count(x => x.Kind == HistoryQuerySourceKind.ArchivePackage);
        var unavailable = sources.Count(x => x.Kind == HistoryQuerySourceKind.Unavailable);
        return new HistoryQueryPlan(
            now,
            tagIds.OrderBy(x => x).ToArray(),
            from,
            to,
            resolution,
            sources,
            activeCount,
            archiveCount,
            unavailable,
            archiveCount > 0,
            BlocksRealtimeAcquisition: false,
            _settings.HistoryQueryMaxConcurrent,
            _settings.HistoryQueryTimeoutSeconds,
            "只读连接 + 归档只读缓存 + 独立并发槽/超时预算；不获取写锁、不触碰实时总线与采集线程");
    }

    private (long From, long To) MonthBounds(int year, int month)
    {
        var localStart = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var localEnd = localStart.AddMonths(1);
        var start = new DateTimeOffset(localStart, Zone.GetUtcOffset(localStart)).ToUnixTimeMilliseconds();
        var end = new DateTimeOffset(localEnd, Zone.GetUtcOffset(localEnd)).ToUnixTimeMilliseconds() - 1;
        return (start, end);
    }

    private bool ArchiveOverlaps(string archiveId, long from, long to, out long aFrom, out long aTo, out string name)
    {
        name = string.Empty;
        aFrom = 0;
        aTo = 0;
        var digits = archiveId.AsSpan(4);
        if (digits.Length == 6 && int.TryParse(digits[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            && int.TryParse(digits[4..], NumberStyles.None, CultureInfo.InvariantCulture, out var month) && month is >= 1 and <= 12)
        {
            (aFrom, aTo) = MonthBounds(year, month);
            name = $"raw_{year:0000}{month:00}";
        }
        else if (digits.Length == 8
                 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var yyyyMMdd))
        {
            var date = DateTime.ParseExact(yyyyMMdd.ToString(CultureInfo.InvariantCulture), "yyyyMMdd", CultureInfo.InvariantCulture);
            aFrom = new DateTimeOffset(date, TimeSpan.Zero).ToUnixTimeMilliseconds();
            aTo = aFrom + 86_400_000L - 1;
            name = "raw_" + yyyyMMdd.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            return false;
        }
        return aTo >= from && aFrom <= to;
    }
}