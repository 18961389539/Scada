using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Control.Mappers;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Control.Queries;

public static class ControlSequenceQueries
{
    public static async Task<IResult> ListSequencesAsync(int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisible(db.ControlSequences.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Name).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(ControlMapper.SequenceView));
    }

    public static async Task<IResult> ListRunsAsync(int? sequenceId, int? before, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var query = runtime.ControlSequenceRuns.AsNoTracking();
        if (sequenceId is int s) query = query.Where(x => x.SequenceId == s);
        query = AreaVisibility.WhereAreaVisible(query, access, x => x.AreaId, Permission.View);
        if (before is int cursor) query = query.Where(x => x.Id < cursor);
        var page = await PagedQuery.ExecuteAsync(http, query.OrderByDescending(x => x.Id), size, ct);
        var next = page.HasMore && page.Items.Count > 0
            ? page.Items[^1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        PageGovernance.Apply(http, size, page, setLegacyHeaders: false);
        EndpointHelpers.MarkCursorPage(http, page.HasMore, next);
        return Results.Ok(page.Items.Select(row => ControlMapper.RunView(row)));
    }

    public static async Task<IResult> GetRunAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return run is null || !(await http.GetAccessAsync()).Has(Permission.View, run.AreaId)
            ? Results.NotFound()
            : Results.Ok(ControlMapper.RunView(run, includeDefinition: true, includePasses: true));
    }
}
