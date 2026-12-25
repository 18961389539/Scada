using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Services;

public sealed record TagQueryRequest(
    int? DeviceId = null,
    string? Search = null,
    int[]? Ids = null,
    int[]? DeviceIds = null,
    string? Quality = null,
    string? Sort = null,
    string? Order = null,
    int? Skip = null,
    int? Take = null,
    bool IncludeAbnormal = true,
    string? State = null);

public sealed record TagQueryResult(IReadOnlyList<Tag> Items, int Total, int Abnormal, bool Paged, int BadQuality = 0, int Stale = 0, int Missing = 0);

public sealed record TagAnomalySummaryItem(string GroupKey, string Name, int Total, int BadQuality, int Stale, int Missing, int Offline);

/// <summary>
/// 测点读模型的唯一出口：内部列表、外部 API 都走同一套权限过滤、质量筛选和分页语义。
/// 权限尽量下推到 SQL；只有质量筛选/异常排序需要逐点看实时快照。
/// </summary>
public sealed class TagQueryService(
    IDbContextFactory<ConfigDbContext> contextFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IRealtimeCache cache,
    HealthSnapshotService health)
{
    // 测点列表的轻量投影：权限/质量/排序都在这层完成，完整实体只给最终一页。
    private sealed record TagListRow(int Id, int? DeviceId, int Address, string Name, int? ScanRateMs, int CalculationIntervalMs);

    /// <summary>
    /// 实时质量/状态筛选依赖内存缓存，必须逐点判定；用固定候选上限防止百万级测点一次性进内存。
    /// </summary>
    public const int MaxCandidateRows = 20_000;

    /// <summary>可见测点的全量列表（外部 API 等不分页调用方）。</summary>
    public async Task<IReadOnlyList<Tag>> ListVisibleAsync(AccessContext access, int? take = null, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var query = await ApplyVisibilityAsync(db.Tags.AsNoTracking(), db, access, cancellationToken);
        var size = PageLimits.Resolve(access, take);
        return await query.OrderBy(tag => tag.Id).Take(size + 1).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TagAnomalySummaryItem>> AnomalySummaryAsync(
        TagQueryRequest request, string groupBy, AccessContext access, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Tags.AsNoTracking();
        if (request.DeviceId is int deviceId) query = query.Where(tag => tag.DeviceId == deviceId);
        if (request.Ids is { Length: > 0 } only) query = query.Where(tag => only.Contains(tag.Id));
        if (request.DeviceIds is { Length: > 0 } devices)
            query = query.Where(tag => tag.DeviceId != null && devices.Contains(tag.DeviceId.Value));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var keyword = request.Search.Trim();
            var namedDevices = await db.Devices.AsNoTracking().Where(device => device.Name.Contains(keyword))
                .Select(device => device.Id).ToListAsync(cancellationToken);
            query = query.Where(tag => tag.Name.Contains(keyword)
                || (tag.Description != null && tag.Description.Contains(keyword))
                || (tag.DeviceId != null && namedDevices.Contains(tag.DeviceId.Value)));
        }
        query = await ApplyVisibilityAsync(query, db, access, cancellationToken);
        var rows = await query.OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address)
            .Take(MaxCandidateRows).ToListAsync(cancellationToken);
        var deviceIds = rows.Where(tag => tag.DeviceId is int).Select(tag => tag.DeviceId!.Value).Distinct().ToList();
        var devicesById = deviceIds.Count == 0
            ? new Dictionary<int, Device>()
            : await db.Devices.AsNoTracking().Where(device => deviceIds.Contains(device.Id)).ToDictionaryAsync(device => device.Id, cancellationToken);
        var areaIds = devicesById.Values.Select(device => device.AreaId).Distinct().ToList();
        var areasById = areaIds.Count == 0
            ? new Dictionary<int, Area>()
            : await db.Areas.AsNoTracking().Where(area => areaIds.Contains(area.Id)).ToDictionaryAsync(area => area.Id, cancellationToken);
        var gatewayIds = devicesById.Values.Where(device => device.GatewayId is int).Select(device => device.GatewayId!.Value).Distinct().ToList();
        var gatewaysById = gatewayIds.Count == 0
            ? new Dictionary<int, AcquisitionGateway>()
            : await db.Gateways.AsNoTracking().Where(gateway => gatewayIds.Contains(gateway.Id)).ToDictionaryAsync(gateway => gateway.Id, cancellationToken);
        var offlineDeviceIds = health.Snapshot().Devices
            .Where(device => !device.Online || device.Error != null).Select(device => device.DeviceId).ToHashSet();
        var now = ScadaTime.NowMs();
        var groups = new Dictionary<string, TagAnomalySummaryItem>();
        foreach (var tag in rows)
        {
            var value = cache.Get(tag.Id);
            var missing = value is null;
            var badQuality = value is not null && value.Quality != TagQuality.Good;
            var device = tag.DeviceId is int currentDeviceId ? devicesById.GetValueOrDefault(currentDeviceId) : null;
            var staleAfterMs = device is not null
                ? Math.Max(TagFreshness.MinStaleMs, ScanCadence.EffectiveRate(device, tag.ScanRateMs) * 3L)
                : Math.Max(TagFreshness.MinStaleMs, Math.Max(tag.CalculationIntervalMs, 1) * 3L);
            var stale = value is not null && now - value.Ts > staleAfterMs;
            if (request.Quality is "good" && (missing || badQuality)) continue;
            if (request.Quality is "abnormal" && !(missing || badQuality)) continue;
            if (request.State is "bad" && !badQuality) continue;
            if (request.State is "stale" && !stale) continue;
            if (request.State is "missing" && !missing) continue;
            var (key, name) = groupBy switch
            {
                "area" => ($"area:{device?.AreaId ?? 0}", device is not null && areasById.TryGetValue(device.AreaId, out var area) ? area.Name : "未分配区域"),
                "gateway" => ($"gateway:{device?.GatewayId ?? 0}", device?.GatewayId is int gatewayId && gatewaysById.TryGetValue(gatewayId, out var gateway) ? gateway.Name : "中心本机"),
                _ => ($"device:{tag.DeviceId ?? 0}", device?.Name ?? "计算测点")
            };
            var item = groups.GetValueOrDefault(key) ?? new TagAnomalySummaryItem(key, name, 0, 0, 0, 0, 0);
            groups[key] = item with
            {
                Total = item.Total + 1,
                BadQuality = item.BadQuality + (badQuality ? 1 : 0),
                Stale = item.Stale + (stale ? 1 : 0),
                Missing = item.Missing + (missing ? 1 : 0),
                Offline = item.Offline + (tag.DeviceId is int id && offlineDeviceIds.Contains(id) ? 1 : 0)
            };
        }
        return groups.Values.OrderByDescending(item => item.BadQuality + item.Stale + item.Missing)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<TagQueryResult> QueryAsync(TagQueryRequest request, AccessContext access, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Tags.AsNoTracking();
        if (request.DeviceId is int deviceId) query = query.Where(tag => tag.DeviceId == deviceId);
        if (request.Ids is { Length: > 0 } only) query = query.Where(tag => only.Contains(tag.Id));
        if (request.DeviceIds is { Length: > 0 } devices)
            query = query.Where(tag => tag.DeviceId != null && devices.Contains(tag.DeviceId.Value));

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var keyword = request.Search.Trim();
            var namedDevices = await db.Devices.AsNoTracking()
                .Where(device => device.Name.Contains(keyword))
                .Select(device => device.Id)
                .ToListAsync(cancellationToken);
            query = query.Where(tag => tag.Name.Contains(keyword)
                || (tag.Description != null && tag.Description.Contains(keyword))
                || (tag.DeviceId != null && namedDevices.Contains(tag.DeviceId.Value)));
        }

        query = await ApplyVisibilityAsync(query, db, access, cancellationToken);

        // 默认按角色上限分页：普通用户 ≤100，管理员 ≤500，禁止无上限读取整张测点表。
        var pageSize = PageLimits.Resolve(access, request.Take);
        var snapshots = new Dictionary<int, TagValue?>();
        var quality = new Dictionary<int, bool>();
        TagValue? Snapshot(int tagId)
        {
            if (!snapshots.TryGetValue(tagId, out var value)) snapshots[tagId] = value = cache.Get(tagId);
            return value;
        }
        bool IsGood(int tagId)
        {
            if (!quality.TryGetValue(tagId, out var good))
                quality[tagId] = good = Snapshot(tagId) is { Quality: TagQuality.Good };
            return good;
        }
        async Task<Dictionary<int, Device>> DevicesForAsync(List<TagListRow> rows)
        {
            var deviceIds = rows.Where(row => row.DeviceId is int).Select(row => row.DeviceId!.Value).Distinct().ToList();
            return deviceIds.Count == 0
                ? new Dictionary<int, Device>()
                : await db.Devices.AsNoTracking().Where(device => deviceIds.Contains(device.Id)).ToDictionaryAsync(device => device.Id, cancellationToken);
        }
        bool IsStaleRow(TagListRow row, Dictionary<int, Device> devicesById)
        {
            var value = Snapshot(row.Id);
            if (value is null) return false;
            var device = row.DeviceId is int deviceId ? devicesById.GetValueOrDefault(deviceId) : null;
            var staleAfterMs = device is not null
                ? Math.Max(TagFreshness.MinStaleMs, ScanCadence.EffectiveRate(device, row.ScanRateMs) * 3L)
                : Math.Max(TagFreshness.MinStaleMs, Math.Max(row.CalculationIntervalMs, 1) * 3L);
            return ScadaTime.NowMs() - value.Ts > staleAfterMs;
        }
        async Task<(int Abnormal, int BadQuality, int Stale, int Missing)> CountAnomaliesAsync(List<TagListRow> rows)
        {
            var devicesById = await DevicesForAsync(rows);
            var abnormal = 0; var badQuality = 0; var stale = 0; var missing = 0;
            foreach (var row in rows)
            {
                var value = Snapshot(row.Id);
                if (value is null) { missing++; abnormal++; continue; }
                if (value.Quality != TagQuality.Good) { badQuality++; abnormal++; }
                if (IsStaleRow(row, devicesById)) stale++;
            }
            return (abnormal, badQuality, stale, missing);
        }
        var descending = request.Order is "desc" or "descending";
        var skip = Math.Max(0, request.Skip ?? 0);

        // 最常见的“无质量/状态筛选、默认/按 id 排序”路径：分页与排序下推 SQL，
        // 只有最终一页读完整实体；不需要异常汇总时连可见 id 都不取。
        if (request.Quality is null && request.State is null && request.Sort is not ("name" or "abnormal"))
        {
            int total;
            var pageAbnormal = 0; var pageBadQuality = 0; var pageStale = 0; var pageMissing = 0;
            if (request.IncludeAbnormal)
            {
                var visibleRows = await query
                    .Select(tag => new TagListRow(tag.Id, tag.DeviceId, tag.Address, tag.Name, tag.ScanRateMs, tag.CalculationIntervalMs))
                    .Take(MaxCandidateRows)
                    .ToListAsync(cancellationToken);
                total = await query.CountAsync(cancellationToken);
                var counts = await CountAnomaliesAsync(visibleRows);
                pageAbnormal = counts.Abnormal; pageBadQuality = counts.BadQuality;
                pageStale = counts.Stale; pageMissing = counts.Missing;
            }
            else
            {
                total = await query.CountAsync(cancellationToken);
            }
            IOrderedQueryable<Tag> ordered = request.Sort == "id"
                ? (descending ? query.OrderByDescending(tag => tag.Id) : query.OrderBy(tag => tag.Id))
                : query.OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address);
            var items = await ordered.Skip(skip).Take(pageSize).ToListAsync(cancellationToken);
            return new TagQueryResult(items, total, pageAbnormal, Paged: true, pageBadQuality, pageStale, pageMissing);
        }

        // 质量/状态筛选与异常排序需要逐点看实时快照：只读列表需要的列，完整实体只取最终一页。
        var candidates = await query
            .OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address)
            .Select(tag => new TagListRow(tag.Id, tag.DeviceId, tag.Address, tag.Name, tag.ScanRateMs, tag.CalculationIntervalMs))
            .Take(MaxCandidateRows)
            .ToListAsync(cancellationToken);
        var candidateCounts = request.IncludeAbnormal
            ? await CountAnomaliesAsync(candidates)
            : (Abnormal: 0, BadQuality: 0, Stale: 0, Missing: 0);
        var abnormal = candidateCounts.Abnormal;

        IEnumerable<TagListRow> scoped = candidates;
        if (request.Quality is "good") scoped = scoped.Where(row => IsGood(row.Id));
        else if (request.Quality is "abnormal") scoped = scoped.Where(row => !IsGood(row.Id));
        if (request.State is "bad") scoped = scoped.Where(row => Snapshot(row.Id) is { } value && value.Quality != TagQuality.Good);
        else if (request.State is "stale")
        {
            var devicesById = await DevicesForAsync(candidates);
            scoped = scoped.Where(row => IsStaleRow(row, devicesById));
        }
        else if (request.State is "missing") scoped = scoped.Where(row => Snapshot(row.Id) is null);

        if (request.Sort == "abnormal")
        {
            // 活报警通常远少于测点数：整表取回后在内存里建 rank，避免把上万个 tagId 拼进 IN。
            await using var operational = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var alarms = await operational.AlarmEvents.AsNoTracking()
                .Where(alarm => alarm.EndTs == null && alarm.TagId != null)
                .Select(alarm => new { TagId = alarm.TagId!.Value, alarm.Level })
                .ToListAsync(cancellationToken);
            var rank = alarms.GroupBy(alarm => alarm.TagId)
                .ToDictionary(group => group.Key, group => group.Any(alarm => alarm.Level == AlarmLevel.Critical) ? 4 : 3);
            int Rank(TagListRow row) => rank.TryGetValue(row.Id, out var alarmRank) ? alarmRank : IsGood(row.Id) ? 0 : 2;
            scoped = scoped.OrderByDescending(Rank).ThenBy(row => row.Id);
        }
        else if (request.Sort is "id" or "name")
        {
            // 排序必须在 skip/take 之前做：分页后只排当前页，会让"按名称排序"看起来只对 100 条生效。
            // 名称用 OrdinalIgnoreCase 而非 CurrentCulture：服务器与容器语言环境不同时顺序才不会漂移。
            scoped = request.Sort == "id"
                ? (descending ? scoped.OrderByDescending(row => row.Id) : scoped.OrderBy(row => row.Id))
                : (descending
                    ? scoped.OrderByDescending(row => row.Name, StringComparer.OrdinalIgnoreCase)
                    : scoped.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase));
        }

        var page = scoped.ToList();
        var pageIds = page.Skip(skip).Take(pageSize).Select(row => row.Id).ToList();
        if (pageIds.Count == 0)
            return new TagQueryResult([], page.Count, abnormal, Paged: true, candidateCounts.BadQuality, candidateCounts.Stale, candidateCounts.Missing);

        // 最终一页才读完整实体，并按排序后的 id 顺序回填。
        var pageTags = await db.Tags.AsNoTracking().Where(tag => pageIds.Contains(tag.Id)).ToListAsync(cancellationToken);
        var byId = pageTags.ToDictionary(tag => tag.Id);
        return new TagQueryResult(pageIds.Where(byId.ContainsKey).Select(tagId => byId[tagId]).ToList(), page.Count, abnormal,
            Paged: true, candidateCounts.BadQuality, candidateCounts.Stale, candidateCounts.Missing);
    }

    /// <summary>
    /// 权限过滤下推到 SQL：物理测点按设备区域，非物理测点按访问模型逐点判定。
    /// 计算测点上限只有 2000，逐点判定的 IN 列表不会碰到 SQLite 参数上限；
    /// 物理测点按设备过滤，避免把整张测点表读进内存再逐条 CanTag。
    /// </summary>
    private static async Task<IQueryable<Tag>> ApplyVisibilityAsync(IQueryable<Tag> query, ConfigDbContext db, AccessContext access, CancellationToken cancellationToken)
    {
        var allowedAreas = access.AreasWith(Permission.View);
        if (allowedAreas is null) return query;

        var allowedDeviceIds = access.Model.DeviceAreas
            .Where(pair => allowedAreas.Contains(pair.Value))
            .Select(pair => pair.Key)
            .ToArray();
        var nonPhysicalIds = await db.Tags.AsNoTracking()
            .Where(tag => tag.Kind != TagKind.Physical)
            .Select(tag => tag.Id)
            .ToListAsync(cancellationToken);
        var allowedNonPhysicalIds = nonPhysicalIds
            .Where(tagId => access.CanTag(Permission.View, tagId))
            .ToArray();
        // 没有设备的物理测点按默认区域判定；设备已删除的测点保持拒绝（访问模型里查不到区域）。
        return query.Where(tag =>
            (tag.Kind == TagKind.Physical && tag.DeviceId != null && allowedDeviceIds.Contains(tag.DeviceId.Value))
            || (tag.Kind == TagKind.Physical && tag.DeviceId == null && allowedAreas.Contains(Area.DefaultId))
            || (tag.Kind != TagKind.Physical && allowedNonPhysicalIds.Contains(tag.Id)));
    }
}
