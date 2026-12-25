using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control.Dtos;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Control.Queries;

public static class ControlSetupQueries
{
    public static async Task<IResult> CheckAsync(ControlCheckRequest request, HttpContext http,
        ControlCommandService commands, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId)) return Results.Forbid();
        var check = await commands.CheckAndGrantAsync(request.TagId, request.Value, ControlHttp.Actor(http), ct);
        return check is null ? Results.NotFound() : Results.Ok(check);
    }

    public static async Task<IResult> CheckTextAsync(ControlTextCheckRequest request, HttpContext http,
        ControlCommandService commands, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId)) return Results.Forbid();
        var check = await commands.CheckTextAndGrantAsync(request.TagId, request.Text ?? "", ControlHttp.Actor(http), ct);
        return check is null ? Results.NotFound() : Results.Ok(check);
    }

    public static async Task<IResult> ListPointsAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            TagVisibility.WhereTagVisible(db.ControlPoints.AsNoTracking(), access, x => x.TagId, Permission.View)
                .OrderBy(x => x.TagId),
            size, ct);
        return Results.Ok(page.Items);
    }

    public static async Task<IResult> ListModesAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            TagVisibility.WhereDeviceVisible(runtime.DeviceControlStates.AsNoTracking(), access, x => x.DeviceId, Permission.View)
                .OrderBy(x => x.DeviceId),
            size, ct);
        return Results.Ok(page.Items);
    }

    public static async Task<IResult> ListLockoutsAsync(bool? all, int? before, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var query = runtime.ControlLockouts.AsNoTracking();
        if (all != true) query = query.Where(x => x.RemovedTs == null);
        if (before is int cursor) query = query.Where(x => x.Id < cursor);
        // 权限条件直接下推 SQL，先收窄再分页，避免别的区域的新挂牌把本区域更早的挤掉。
        query = TagVisibility.WhereDeviceOrTagVisible(query, access, x => x.DeviceId, x => x.TagId, Permission.View);
        var page = await PagedQuery.ExecuteAsync(http, query.OrderByDescending(x => x.Id), size, ct);
        var next = page.HasMore && page.Items.Count > 0
            ? page.Items[^1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        PageGovernance.Apply(http, size, page, setLegacyHeaders: false);
        EndpointHelpers.MarkCursorPage(http, page.HasMore, next);
        return Results.Ok(page.Items);
    }
}
