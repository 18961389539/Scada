using Microsoft.EntityFrameworkCore;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Oee.Validators;

namespace Scada.Server.Oee.Services;

public sealed record OeeFilter(long From, long To, IReadOnlyList<int> LineIds, string? BadRequest = null, bool NotFound = false);
public sealed record OeeTagCheck(string? BadRequest = null, IReadOnlyList<int>? DeniedTagIds = null)
{
    public bool Forbidden => DeniedTagIds is { Count: > 0 };
}

/// <summary>OEE 查询筛选与引用测点校验；不依赖 HTTP，可供导出、MCP 和后台任务复用。</summary>
public static class OeeQueryService
{
    public static async Task<OeeFilter> FilterAsync(AccessContext access, IDbContextFactory<ConfigDbContext> factory,
        string? from, string? to, int? areaId, int? lineId, long now, CancellationToken ct)
    {
        var toMs = EndpointHelpers.ParseTime(to, now);
        var fromMs = EndpointHelpers.ParseTime(from, toMs - OeeService.DayMs);
        if (toMs <= fromMs) return new(0, 0, [], "结束时间须晚于开始时间");
        if (toMs - fromMs > OeeRules.MaxRangeMs) return new(0, 0, [], "统计区间不能超过 366 天");
        if (areaId is int requestedArea && !access.Has(Permission.View, requestedArea)) return new(0, 0, [], NotFound: true);
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = AreaVisibility.WhereAreaVisible(db.ProductionLines.AsNoTracking(), access, x => x.AreaId, Permission.View);
        if (areaId is int a) query = query.Where(x => x.AreaId == a);
        if (lineId is int l) query = query.Where(x => x.Id == l);
        var visible = await query.Select(x => x.Id).ToListAsync(ct);
        if (lineId is int lid && !visible.Contains(lid)) return new(0, 0, [], NotFound: true);
        return new(fromMs, toMs, visible);
    }

    public static async Task<OeeTagCheck> CheckTagReferencesAsync(AccessContext access, ConfigDbContext db,
        IEnumerable<int?> tagIds, CancellationToken ct)
    {
        var ids = tagIds.Where(x => x is int).Select(x => x!.Value).Distinct().ToArray();
        if (ids.Length == 0) return new();
        var existing = await db.Tags.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.DataType }).ToListAsync(ct);
        var unknown = ids.Except(existing.Select(x => x.Id)).ToArray();
        if (unknown.Length > 0) return new($"引用测点不存在：{string.Join(",", unknown)}");
        var text = existing.Where(x => x.DataType == TagDataType.String).Select(x => x.Id).ToArray();
        if (text.Length > 0) return new($"字符串测点不能用于 OEE：{string.Join(",", text)}");
        var denied = ids.Where(id => !access.CanTag(Permission.Configure, id)).ToArray();
        return new(null, denied.Length == 0 ? [] : denied);
    }
}
