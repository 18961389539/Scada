using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Services;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Assets.Queries;

public static class AssetQueries
{
    public static async Task<IResult> ListAssetsAsync(string? search, AssetStatus? status, int? areaId,
        int? deviceId, bool? enabled, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.Assets.AsNoTracking().WhereAreaAllowed(access, x => x.AreaId);
        if (status is AssetStatus value) query = query.Where(x => x.Status == value);
        if (areaId is int area) query = query.Where(x => x.AreaId == area);
        if (deviceId is int device) query = query.Where(x => x.DeviceId == device);
        if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
        var rows = await query.OrderBy(x => x.Code).Take(1000).ToListAsync(ct);
        var keyword = search?.Trim();
        if (keyword is { Length: > 0 })
            rows = rows.Where(x => $"{x.Code} {x.Name} {x.Category} {x.Model} {x.SerialNumber} {x.Location}"
                .Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        return Results.Ok(rows);
    }

    public static async Task<IResult> GetAssetMaintenanceAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var view = await AssetMaintenanceService.GetAsync(db, id, access, ct);
        return view is null ? Results.NotFound() : Results.Ok(view);
    }

    public static async Task<IResult> ListWorkOrdersAsync(string? search, WorkOrderStatus? status,
        WorkOrderType? type, WorkOrderPriority? priority, int? assetId, int? areaId, bool? overdue,
        int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.MaintenanceWorkOrders.AsNoTracking();
        if (status is WorkOrderStatus value) query = query.Where(x => x.Status == value);
        if (type is WorkOrderType valueType) query = query.Where(x => x.Type == valueType);
        if (priority is WorkOrderPriority valuePriority) query = query.Where(x => x.Priority == valuePriority);
        if (assetId is int asset) query = query.Where(x => x.AssetId == asset);
        if (areaId is int area) query = query.Where(x => x.AreaId == area);
        // 关键词、权限与逾期全部下推 SQL：先筛完再分页，逾期最久的旧工单才不会被最近 500 条截断。
        var keyword = search?.Trim();
        if (keyword is { Length: > 0 })
        {
            var lower = keyword.ToLower();
            query = query.Where(x =>
                x.Number.ToLower().Contains(lower) || x.Title.ToLower().Contains(lower) ||
                x.Assignee.ToLower().Contains(lower) || x.Reporter.ToLower().Contains(lower));
        }
        if (overdue is true)
        {
            var now = ScadaTime.NowMs();
            query = query.Where(x => x.PlannedEndTs != null && x.PlannedEndTs < now &&
                (x.Status == WorkOrderStatus.Open || x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold));
        }
        if (access.AreasWith(Permission.View) is { } areas)
        {
            var allowed = areas.ToHashSet();
            query = query.Where(x => allowed.Contains(x.AreaId));
        }
        query = overdue is true
            ? query.OrderBy(x => x.PlannedEndTs).ThenByDescending(x => x.CreatedTs)
            : query.OrderByDescending(x => x.CreatedTs);
        var rows = await query.Take(Math.Clamp(take ?? 500, 1, 1000)).ToListAsync(ct);
        return Results.Ok(rows);
    }

    public static Task<IResult> GetWorkOrderReviewAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        WorkOrderApplicationService.GetCompletionReviewAsync(http, factory, id, ct);

    public static async Task<IResult> ListWorkOrderCandidatesAsync(AlarmWorkOrderCandidateStatus? status,
        int? deviceId, string? faultCode, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        CancellationToken ct) =>
        await WorkOrderApplicationService.ListCandidatesAsync(http, factory, status, deviceId, faultCode, ct);

    public static async Task<IResult> GetWorkOrderPartsAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var order = await db.MaintenanceWorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null || !(await http.GetAccessAsync()).Has(Permission.View, order.AreaId)) return Results.NotFound();
        var rows = await db.SparePartMovements.AsNoTracking().Where(x => x.WorkOrderId == id)
            .OrderByDescending(x => x.Ts).ToListAsync(ct);
        return Results.Ok(rows);
    }

    public static async Task<IResult> ListSparePartsAsync(string? search, bool? lowStock, bool? enabled,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.SpareParts.AsNoTracking();
        if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
        var rows = await query.OrderBy(x => x.Code).ToListAsync(ct);
        if (lowStock is true) rows = rows.Where(x => x.Stock < x.MinStock).ToList();
        var keyword = search?.Trim();
        if (keyword is { Length: > 0 })
            rows = rows.Where(x => $"{x.Code} {x.Name} {x.Specification} {x.Location} {x.Supplier}"
                .Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        return Results.Ok(rows);
    }

    public static async Task<IResult> GetSparePartMovementsAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await db.SpareParts.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
        var rows = await db.SparePartMovements.AsNoTracking().Where(x => x.PartId == id)
            .OrderByDescending(x => x.Ts).Take(500).ToListAsync(ct);
        return Results.Ok(rows);
    }
}
