using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Recipes.Mappers;

namespace Scada.Server.Recipes.Queries;

public static class RecipeDownloadQueries
{
    public static async Task<IResult> ListDownloadsAsync(int? recipeId, int? before, bool? attentionOnly, int? take,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var query = runtime.RecipeDownloads.AsNoTracking();
        if (recipeId is int r) query = query.Where(x => x.RecipeId == r);
        query = AreaVisibility.WhereAreaVisible(query, access, x => x.AreaId, Permission.View);
        if (attentionOnly == true)
            query = query.Where(x => x.VerifyResolvedTs == null && (x.Status == RecipeDownloadStatus.PartiallyApplied
                || (x.Status == RecipeDownloadStatus.Failed || x.Status == RecipeDownloadStatus.Aborted) && x.Written > 0));
        if (before is int cursor) query = query.Where(x => x.Id < cursor);
        var page = await PagedQuery.ExecuteAsync(http, query.OrderByDescending(x => x.Id), size, ct);
        var next = page.HasMore && page.Items.Count > 0
            ? page.Items[^1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        PageGovernance.Apply(http, size, page, setLegacyHeaders: false);
        EndpointHelpers.MarkCursorPage(http, page.HasMore, next);
        return Results.Ok(page.Items.Select(x => RecipeMapper.DownloadView(x)));
    }

    public static async Task<IResult> GetDownloadAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var d = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !(await http.GetAccessAsync()).Has(Permission.View, d.AreaId)) return Results.NotFound();
        var history = await runtime.RecipeDownloadVerifications.AsNoTracking()
            .Where(x => x.RecipeDownloadId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
        return Results.Ok(RecipeMapper.DownloadView(d, history));
    }
}
