using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;

namespace Scada.Server.Quality.Queries;

public static class ListQualityInspectionsQuery
{
    public static async Task<IResult> ExecuteAsync(
        string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
        int? areaId, int? deviceId, int? productId, int? processUnitId, QualityDispositionStatus? dispositionStatus,
        long? from, long? to, int? page, int? pageSize, int? limit, string? cursor, bool? includeDeleted,
        bool? dispositionOpen, bool? dispositionOverdue, bool? allTime,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        long? cursorTs = null; long? cursorId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!EndpointHelpers.TryDecodeLongCursor(cursor, out var decodedTs, out var decodedId)) return EndpointHelpers.InvalidCursor();
            cursorTs = decodedTs; cursorId = decodedId;
        }
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var filter = QualityQuery.From(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
            productId, processUnitId, from, to, includeDeleted, dispositionStatus, now, allTime == true);
        if (!filter.AllTime)
        {
            if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
            if (filter.To - filter.From > 365L * 24 * 3600_000)
                return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
        }
        var source = filter.IncludeDeleted ? runtime.QualityInspections.IgnoreQueryFilters() : runtime.QualityInspections;
        var query = QualityQuery.Apply(source.AsNoTracking(), filter);
        query = AreaVisibility.WhereAreaVisible(query, access, x => x.AreaId, Permission.View);
        if (filter.DispositionStatus is QualityDispositionStatus status)
        {
            var ids = runtime.QualityDispositions.AsNoTracking().Where(x => x.Status == status).Select(x => x.InspectionId);
            query = query.Where(x => ids.Contains(x.Id));
        }
        if (dispositionOpen == true || dispositionOverdue == true)
        {
            var openIds = runtime.QualityDispositions.AsNoTracking()
                .Where(x => x.Status != QualityDispositionStatus.Closed);
            if (dispositionOverdue == true)
                openIds = openIds.Where(x => x.DueTs != null && x.DueTs < now);
            query = query.Where(x => openIds.Any(d => d.InspectionId == x.Id));
        }
        var currentPage = Math.Clamp(page ?? 1, 1, 100000);
        var size = PageLimits.Resolve(access, pageSize ?? limit);
        var total = await query.CountAsync(ct);
        var pageQuery = query;
        if (cursorId is long afterId && cursorTs is long afterTs)
            pageQuery = pageQuery.Where(x => x.Ts < afterTs || (x.Ts == afterTs && x.Id < afterId));
        var rows = cursorId.HasValue
            ? await pageQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(size + 1).ToListAsync(ct)
            : await pageQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                .Skip((currentPage - 1) * size).Take(size + 1).ToListAsync(ct);
        var hasMore = rows.Count > size;
        var pageRows = rows.Take(size).ToList();
        var nextCursor = hasMore && pageRows.Count > 0
            ? EndpointHelpers.EncodeCursor(pageRows[^1].Ts, pageRows[^1].Id.ToString(CultureInfo.InvariantCulture))
            : null;
        EndpointHelpers.MarkCursorPage(http, hasMore, nextCursor);
        var views = await QualityMapper.ViewManyAsync(db, runtime, pageRows, ct);
        PageGovernance.Apply(http, size, views, hasMore, nextCursor, setLegacyHeaders: false);
        return Results.Ok(new QualityInspectionPageResponse(total, currentPage, size, views, nextCursor, hasMore));
    }
}
