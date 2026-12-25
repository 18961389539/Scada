using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Services;

namespace Scada.Server.Quality.Queries;

public static class GetQualitySummaryQuery
{
    public static async Task<IResult> ExecuteAsync(
        int? areaId, int? deviceId, string? product, string? batchNo, int? productId, int? processUnitId,
        long? from, long? to, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, IOptions<ScadaSettings> settings, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var filter = QualityQuery.From(null, null, batchNo, product, null, null, areaId, deviceId,
            productId, processUnitId, from, to, false, null, now);
        if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
        if (filter.To - filter.From > 365L * 24 * 3600_000)
            return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
        var query = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter);
        var allScopeQuery = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter with { AllTime = true });
        var visibleAreas = access.AreasWith(Permission.View)?.ToArray();
        if (visibleAreas is not null)
        {
            query = query.Where(x => visibleAreas.Contains(x.AreaId));
            allScopeQuery = allScopeQuery.Where(x => visibleAreas.Contains(x.AreaId));
        }
        var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
        var summary = await QualitySummaryBuilder.BuildAsync(db, runtime, query, allScopeQuery,
            filter.From, filter.To, zone, ct);
        return Results.Ok(summary);
    }
}
