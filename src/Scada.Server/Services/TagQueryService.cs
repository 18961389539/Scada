using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Security;
using Scada.Data;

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
    bool IncludeAbnormal = true);

public sealed record TagQueryResult(IReadOnlyList<Tag> Items, int Total, int Abnormal, bool Paged);

/// <summary>
/// 测点读模型的唯一出口：内部列表、外部 API 都走同一套权限过滤、质量筛选和分页语义。
/// 权限尽量下推到 SQL；只有质量筛选/异常排序需要逐点看实时快照。
/// </summary>
public sealed class TagQueryService(
    IDbContextFactory<ConfigDbContext> contextFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IRealtimeCache cache)
{
    // 测点列表的轻量投影：权限/质量/排序都在这层完成，完整实体只给最终一页。
    private sealed record TagListRow(int Id, int? DeviceId, int Address, string Name);

    /// <summary>可见测点的全量列表（外部 API 等不分页调用方）。</summary>
    public async Task<IReadOnlyList<Tag>> ListVisibleAsync(AccessContext access, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var query = await ApplyVisibilityAsync(db.Tags.AsNoTracking(), db, access, cancellationToken);
        return await query.OrderBy(tag => tag.Id).ToListAsync(cancellationToken);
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

        // 不传 take 时保持原行为：一次返回调用方可见的全部测点，供导出与引用检查使用。
        if (request.Take is not int pageSize || pageSize <= 0)
        {
            var all = await query.OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address).ToListAsync(cancellationToken);
            return new TagQueryResult(all, all.Count, 0, Paged: false);
        }

        pageSize = Math.Clamp(pageSize, 1, 500);
        var quality = new Dictionary<int, bool>();
        bool IsGood(int tagId)
        {
            if (!quality.TryGetValue(tagId, out var good))
                quality[tagId] = good = cache.Get(tagId) is { Quality: TagQuality.Good };
            return good;
        }
        var descending = request.Order is "desc" or "descending";
        var skip = Math.Max(0, request.Skip ?? 0);

        // 最常见的“无质量筛选、默认/按 id 排序”路径：分页与排序下推 SQL，
        // 只有最终一页读完整实体；不需要异常汇总时连可见 id 都不取。
        if (request.Quality is null && request.Sort is not ("name" or "abnormal"))
        {
            int total;
            var pageAbnormal = 0;
            if (request.IncludeAbnormal)
            {
                var visibleIds = await query.Select(tag => tag.Id).ToListAsync(cancellationToken);
                total = visibleIds.Count;
                pageAbnormal = visibleIds.Count(tagId => !IsGood(tagId));
            }
            else
            {
                total = await query.CountAsync(cancellationToken);
            }
            IOrderedQueryable<Tag> ordered = request.Sort == "id"
                ? (descending ? query.OrderByDescending(tag => tag.Id) : query.OrderBy(tag => tag.Id))
                : query.OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address);
            var items = await ordered.Skip(skip).Take(pageSize).ToListAsync(cancellationToken);
            return new TagQueryResult(items, total, pageAbnormal, Paged: true);
        }

        // 质量筛选与异常排序需要逐点看实时快照：只读列表需要的列，完整实体只取最终一页。
        var candidates = await query
            .OrderBy(tag => tag.DeviceId).ThenBy(tag => tag.Address)
            .Select(tag => new TagListRow(tag.Id, tag.DeviceId, tag.Address, tag.Name))
            .ToListAsync(cancellationToken);
        var abnormal = request.IncludeAbnormal ? candidates.Count(row => !IsGood(row.Id)) : 0;

        IEnumerable<TagListRow> scoped = candidates;
        if (request.Quality is "good") scoped = scoped.Where(row => IsGood(row.Id));
        else if (request.Quality is "abnormal") scoped = scoped.Where(row => !IsGood(row.Id));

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
        if (pageIds.Count == 0) return new TagQueryResult([], page.Count, abnormal, Paged: true);

        // 最终一页才读完整实体，并按排序后的 id 顺序回填。
        var pageTags = await db.Tags.AsNoTracking().Where(tag => pageIds.Contains(tag.Id)).ToListAsync(cancellationToken);
        var byId = pageTags.ToDictionary(tag => tag.Id);
        return new TagQueryResult(pageIds.Where(byId.ContainsKey).Select(tagId => byId[tagId]).ToList(), page.Count, abnormal, Paged: true);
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
