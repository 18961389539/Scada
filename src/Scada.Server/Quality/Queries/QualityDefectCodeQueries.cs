using Microsoft.EntityFrameworkCore;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Quality.Mappers;

namespace Scada.Server.Quality.Queries;

public static class QualityDefectCodeQueries
{
    public static async Task<IResult> ListAsync(bool? enabled, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var size = PageLimits.Resolve(await http.GetAccessAsync(), take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.QualityDefectCodes.AsNoTracking();
        if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
        var page = await PagedQuery.ExecuteAsync(http, query.OrderBy(x => x.Code).ThenBy(x => x.Id), size, ct);
        return Results.Ok(page.Items.Select(QualityMapper.View).ToList());
    }
}
