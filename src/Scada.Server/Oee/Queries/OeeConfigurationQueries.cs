using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Oee.Dtos;
using Scada.Server.Oee.Mappers;
using Scada.Server.Oee.Validators;

namespace Scada.Server.Oee.Queries;

public static class OeeConfigurationQueries
{
    public static async Task<IResult> ListLinesAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeCollectorService collector, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await f.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisible(db.ProductionLines.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Name).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(x => OeeMapper.LineView(x, collector.GetFreezeReason(x.Id))));
    }

    public static async Task<IResult> ListProductsAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await f.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisibleOrGlobal(db.ProductionProducts.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Name).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(OeeMapper.ProductView));
    }

    public static async Task<IResult> ListShiftsAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await f.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisible(db.ProductionShifts.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.AreaId).ThenBy(x => x.StartMinute).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(OeeMapper.ShiftView));
    }

    public static async Task<IResult> ListReasonsAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await f.CreateDbContextAsync(ct);
        var page = await PagedQuery.ExecuteAsync(http,
            AreaVisibility.WhereAreaVisibleOrGlobal(db.DowntimeReasons.AsNoTracking(), access, x => x.AreaId, Permission.View)
                .OrderBy(x => x.Code).ThenBy(x => x.Id),
            size, ct);
        return Results.Ok(page.Items.Select(OeeMapper.ReasonView));
    }

    public static async Task<IResult> ListDowntimesAsync(long? from, long? to, int? lineId, bool? confirmed,
        bool? ongoing, bool? unassigned, int? take, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        var now = ScadaTime.NowMs();
        var toMs = to ?? now; var fromMs = from ?? toMs - OeeService.DayMs;
        if (OeeRules.ValidateDowntimeQuery(fromMs, toMs) is { } rangeError) return EndpointHelpers.BadRequest(rangeError);
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var visibleLineIds = await AreaVisibility.VisibleIds(db.ProductionLines.AsNoTracking(), access,
            x => x.AreaId, x => x.Id, Permission.View).ToArrayAsync(ct);
        var q = runtime.DowntimeEvents.AsNoTracking()
            .Where(x => visibleLineIds.Contains(x.LineId) && x.StartTs < toMs && (x.EndTs == null || x.EndTs > fromMs));
        if (lineId is int l) q = q.Where(x => x.LineId == l);
        if (confirmed is bool c) q = q.Where(x => x.Confirmed == c);
        // 待办视图：进行中 / 未归类，让操作员不必先拉全量再肉眼筛查。
        if (ongoing is bool g) q = g ? q.Where(x => x.EndTs == null) : q.Where(x => x.EndTs != null);
        if (unassigned is bool u) q = u ? q.Where(x => x.ReasonId == null || x.ReasonId <= 0) : q.Where(x => x.ReasonId != null && x.ReasonId > 0);
        var page = await PagedQuery.ExecuteAsync(http,
            q.OrderByDescending(x => x.StartTs).ThenByDescending(x => x.Id), size, ct);
        var rowLineIds = page.Items.Select(x => x.LineId).Distinct().ToArray();
        var names = rowLineIds.Length == 0 ? new Dictionary<int, string?>()
            : await db.ProductionLines.AsNoTracking().Where(x => rowLineIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => (string?)x.Name, ct);
        return Results.Ok(page.Items.Select(e => OeeMapper.DowntimeView(e, names.GetValueOrDefault(e.LineId))));
    }

    public static async Task<IResult> ListCounterEventsAsync(long? from, long? to, int? lineId, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        var now = ScadaTime.NowMs();
        var toMs = to ?? now; var fromMs = from ?? toMs - OeeService.DayMs;
        if (OeeRules.ValidateDowntimeQuery(fromMs, toMs) is { } rangeError) return EndpointHelpers.BadRequest(rangeError);
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var visibleLineIds = await AreaVisibility.VisibleIds(db.ProductionLines.AsNoTracking(), access,
            x => x.AreaId, x => x.Id, Permission.View).ToArrayAsync(ct);
        var q = runtime.OeeCounterEvents.AsNoTracking().Where(x => visibleLineIds.Contains(x.LineId) && x.Ts >= fromMs && x.Ts < toMs);
        if (lineId is int l) q = q.Where(x => x.LineId == l);
        var page = await PagedQuery.ExecuteAsync(http,
            q.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id), size, ct);
        var rowLineIds = page.Items.Select(x => x.LineId).Distinct().ToArray();
        var names = rowLineIds.Length == 0 ? new Dictionary<int, string?>()
            : await db.ProductionLines.AsNoTracking().Where(x => rowLineIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => (string?)x.Name, ct);
        return Results.Ok(page.Items.Select(x => OeeMapper.CounterEventViewOf(x, names.GetValueOrDefault(x.LineId))));
    }

    public static async Task<IResult> ListCorrectionsAsync(long? from, long? to, int? lineId, int? take, string? status, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        var now = ScadaTime.NowMs();
        var toMs = to ?? now; var fromMs = from ?? toMs - OeeService.DayMs;
        if (OeeRules.ValidateDowntimeQuery(fromMs, toMs) is { } rangeError) return EndpointHelpers.BadRequest(rangeError);
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var visibleLineIds = await AreaVisibility.VisibleIds(db.ProductionLines.AsNoTracking(), access,
            x => x.AreaId, x => x.Id, Permission.View).ToArrayAsync(ct);
        var q = runtime.ProductionCountCorrections.AsNoTracking()
            .Where(x => visibleLineIds.Contains(x.LineId) && x.PeriodFrom < toMs && x.PeriodTo > fromMs);
        if (lineId is int l) q = q.Where(x => x.LineId == l);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        var page = await PagedQuery.ExecuteAsync(http,
            q.OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id), size, ct);
        var rowLineIds = page.Items.Select(x => x.LineId).Distinct().ToArray();
        var names = rowLineIds.Length == 0 ? new Dictionary<int, string?>()
            : await db.ProductionLines.AsNoTracking().Where(x => rowLineIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => (string?)x.Name, ct);
        return Results.Ok(page.Items.Select(x => OeeMapper.CountCorrectionViewOf(x, names.GetValueOrDefault(x.LineId))));
    }
}
