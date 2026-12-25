using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Assets.Dtos;

namespace Scada.Server.Services;

// 保养计划应用服务：计划维护、重复派工保护（IMMEDIATE 事务内检查未结工单）与完工推进。
public static class MaintenancePlanApplicationService
{
    public static async Task<IResult> CreateAsync(
        HttpContext http, ConfigDbContext db, int assetId,
        MaintenancePlanRequest request, CancellationToken ct)
    {
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetId, ct);
        if (asset is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"新增保养计划：{request.Title}") is { } denied)
            return denied;
        var title = request.Title?.Trim() ?? "";
        if (title.Length == 0) return EndpointHelpers.BadRequest("保养计划名称不能为空");
        if (request.IntervalDays <= 0 || request.IntervalDays > 3650)
            return EndpointHelpers.BadRequest("保养周期须在 1 到 3650 天之间");
        var now = ScadaTime.NowMs();
        var plan = new MaintenancePlan
        {
            AssetId = assetId, Title = title, IntervalDays = request.IntervalDays,
            Owner = request.Owner?.Trim() ?? "",
            NextDueTs = request.NextDueTs ?? now + (long)request.IntervalDays * 86_400_000L,
            Enabled = request.Enabled, CreatedTs = now, UpdatedTs = now,
            UpdatedBy = http.User.GetUserName()
        };
        db.MaintenancePlans.Add(plan);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/maintenance-plans/{plan.Id}", plan);
    }

    public static async Task<IResult> UpdateAsync(
        HttpContext http, ConfigDbContext db, int id,
        MaintenancePlanRequest request, CancellationToken ct)
    {
        await using var write = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (plan is null) return Results.NotFound();
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
        if (asset is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"修改保养计划 #{id}") is { } denied)
            return denied;
        if (AssetWriteGuards.IsStale(plan.Revision, plan.UpdatedTs,
                request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
            return AssetWriteGuards.Conflict();
        var title = request.Title?.Trim() ?? "";
        if (title.Length == 0) return EndpointHelpers.BadRequest("保养计划名称不能为空");
        if (request.IntervalDays <= 0 || request.IntervalDays > 3650)
            return EndpointHelpers.BadRequest("保养周期须在 1 到 3650 天之间");
        plan.Title = title; plan.IntervalDays = request.IntervalDays; plan.Owner = request.Owner?.Trim() ?? "";
        plan.NextDueTs = request.NextDueTs; plan.Enabled = request.Enabled;
        plan.UpdatedTs = ScadaTime.NowMs(); plan.UpdatedBy = http.User.GetUserName();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AssetWriteGuards.Conflict();
        }
        await write.CommitAsync(ct);
        return Results.Ok(plan);
    }

    public static async Task<IResult> DeleteAsync(
        HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        await using var write = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (plan is null) return Results.NotFound();
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
        if (asset is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"删除保养计划 #{id}") is { } denied)
            return denied;
        db.MaintenancePlans.Remove(plan);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AssetWriteGuards.Conflict();
        }
        await write.CommitAsync(ct);
        return Results.NoContent();
    }

    // 重复保养派工：同计划已有未结工单时返回原单；写锁保证并发派工也只建一单。
    public static async Task<IResult> DispatchAsync(
        HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        await using var write = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (plan is null || !plan.Enabled) return Results.NotFound();
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
        if (asset is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Control, $"保养派工：{plan.Title}") is { } denied)
            return denied;

        var existing = await db.MaintenanceWorkOrders.AsNoTracking()
            .Where(x => x.PlanId == id && (x.Status == WorkOrderStatus.Open ||
                        x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold))
            .OrderByDescending(x => x.CreatedTs).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            await write.CommitAsync(ct);
            return Results.Ok(new GeneratedWorkOrder(existing.Id, true));
        }

        var now = ScadaTime.NowMs();
        var order = new MaintenanceWorkOrder
        {
            Number = AssetValidation.NewWorkOrderNumber(now), Title = plan.Title,
            AssetId = asset.Id, DeviceId = asset.DeviceId, AreaId = asset.AreaId,
            Type = WorkOrderType.Preventive, Priority = WorkOrderPriority.Normal,
            Description = $"保养计划自动生成（日历周期 {plan.IntervalDays} 天）",
            Assignee = plan.Owner, Reporter = http.User.GetUserName(),
            PlannedStartTs = null, PlannedEndTs = plan.NextDueTs, PlanId = plan.Id,
            Status = WorkOrderStatus.Open, CreatedTs = now, UpdatedTs = now,
            UpdatedBy = http.User.GetUserName()
        };
        var error = AssetValidation.WorkOrder(order);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        db.MaintenanceWorkOrders.Add(order);
        await db.SaveChangesAsync(ct);
        await write.CommitAsync(ct);
        return Results.Ok(new GeneratedWorkOrder(order.Id, false));
    }

    public static async Task AdvanceAsync(ConfigDbContext db, int planId, long now, CancellationToken ct)
    {
        var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == planId, ct);
        if (plan is null) return;
        plan.LastCompletedTs = now;
        plan.NextDueTs = now + (long)Math.Max(1, plan.IntervalDays) * 86_400_000L;
        plan.UpdatedTs = now;
    }
}
