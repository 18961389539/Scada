using Microsoft.EntityFrameworkCore;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;

namespace Scada.Server.Quality.Queries;

public static class QualityQueries
{
    public static async Task<IResult> ListRevisionsAsync(int id, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var inspection = await runtime.QualityInspections.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inspection is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.View, $"查看质量检验修订 #{id}") is { } denied)
            return denied;
        var rows = await runtime.QualityInspectionRevisions.AsNoTracking()
            .Where(x => x.InspectionId == id).OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).ToListAsync(ct);
        return Results.Ok(rows.Select(QualityMapper.View).ToList());
    }
}
