using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Validators;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Assets.Commands;

public static class WorkOrderCommands
{
    public static Task<IResult> CreateAsync(WorkOrderRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-create", async (db, token) =>
        {
            var resolved = await AssetRules.ResolveWorkOrderAreaAsync(db, request.AreaId, request.AssetId, request.DeviceId, token);
            if (resolved.Error is not null) return EndpointHelpers.BadRequest(resolved.Error);
            var areaId = resolved.AreaId;
            if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Control, $"创建维护工单：{request.Title}") is { } denied) return denied;
            var now = ScadaTime.NowMs();
            var order = new MaintenanceWorkOrder
            {
                Number = AssetValidation.NewWorkOrderNumber(now), Title = request.Title?.Trim() ?? "",
                AssetId = request.AssetId, DeviceId = request.DeviceId, AreaId = areaId, Type = request.Type, Priority = request.Priority,
                Status = WorkOrderStatus.Open, Description = request.Description?.Trim() ?? "", Assignee = request.Assignee?.Trim() ?? "",
                Reporter = request.Reporter?.Trim() ?? "", FaultCode = request.FaultCode?.Trim() ?? "",
                PlannedStartTs = request.PlannedStartTs, PlannedEndTs = request.PlannedEndTs,
                PlanId = request.PlanId, CreatedTs = now, UpdatedTs = now, UpdatedBy = http.User.GetUserName()
            };
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            db.MaintenanceWorkOrders.Add(order);
            await db.SaveChangesAsync(token);
            return Results.Created($"/api/work-orders/{order.Id}", order);
        }, ct);

    public static Task<IResult> UpdateAsync(int id, WorkOrderRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-update", async (db, token) =>
        {
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, token);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Configure, $"修改维护工单 #{id}") is { } denied) return denied;
            if (AssetWriteGuards.IsStale(order.Revision, order.UpdatedTs,
                    request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                return AssetWriteGuards.Conflict();
            if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
                return EndpointHelpers.BadRequest("已完成或已取消的工单不能修改");
            var resolved = await AssetRules.ResolveWorkOrderAreaAsync(db, request.AreaId, request.AssetId, request.DeviceId, token);
            if (resolved.Error is not null) return EndpointHelpers.BadRequest(resolved.Error);
            if (resolved.AreaId != order.AreaId &&
                await EndpointHelpers.RequireAreaAsync(http, resolved.AreaId, Permission.Configure, $"移动维护工单 #{id}") is { } deniedMove)
                return deniedMove;
            order.Title = request.Title?.Trim() ?? ""; order.AssetId = request.AssetId; order.DeviceId = request.DeviceId; order.AreaId = resolved.AreaId;
            order.Type = request.Type; order.Priority = request.Priority; order.Description = request.Description?.Trim() ?? "";
            order.FaultCode = request.FaultCode?.Trim() ?? "";
            order.Assignee = request.Assignee?.Trim() ?? ""; order.Reporter = request.Reporter?.Trim() ?? "";
            order.PlannedStartTs = request.PlannedStartTs; order.PlannedEndTs = request.PlannedEndTs;
            order.PlanId = request.PlanId;
            order.UpdatedTs = ScadaTime.NowMs(); order.UpdatedBy = http.User.GetUserName();
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            return Results.Ok(order);
        }, ct);

    public static Task<IResult> ChangeStatusAsync(int id, WorkOrderStatusRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-status",
            (db, token) => WorkOrderApplicationService.ChangeStatusAsync(http, db, id, request, token), ct);

    public static Task<IResult> IssuePartAsync(int id, WorkOrderPartRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-parts",
            (db, token) => InventoryApplicationService.IssueToWorkOrderAsync(http, db, id, request, token), ct);

    public static Task<IResult> CreateCandidatesAsync(AlarmWorkOrderCandidateRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-candidates",
            (db, token) => WorkOrderApplicationService.CreateCandidatesFromAlarmsAsync(http, db, runtimeFactory, request, token), ct);

    public static Task<IResult> ConvertCandidateAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-candidate-convert",
            (db, token) => WorkOrderApplicationService.ConvertCandidateAsync(http, db, id, token), ct);

    public static Task<IResult> DismissCandidateAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-candidate-dismiss",
            (db, token) => WorkOrderApplicationService.DismissCandidateAsync(http, db, id, token), ct);

    public static Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "work-order-delete", async (db, token) =>
        {
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, token);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Configure, $"删除维护工单 #{id}") is { } denied) return denied;
            if (order.Status is not (WorkOrderStatus.Open or WorkOrderStatus.Cancelled))
                return EndpointHelpers.BadRequest("只有未开始或已取消的工单可以删除");
            db.MaintenanceWorkOrders.Remove(order);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            return Results.NoContent();
        }, ct);
}
