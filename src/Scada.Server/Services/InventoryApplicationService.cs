using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

// 库存流水应用服务：所有会改动库存的入口都在 IMMEDIATE 事务内串行执行，
// 领料/出入库业务流水号用于响应丢失后的幂等重放。
public static class InventoryApplicationService
{
    public static async Task<SqliteTransaction> BeginWriteAsync(ConfigDbContext db, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var transaction = SqliteTx.BeginImmediate(db);
        await db.Database.UseTransactionAsync(transaction, ct);
        return transaction;
    }

    public static async Task<IResult> IssueToWorkOrderAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, int orderId,
        WorkOrderPartRequest request, CancellationToken ct)
    {
        if (!double.IsFinite(request.Quantity) || request.Quantity <= 0)
            return EndpointHelpers.BadRequest("领用数量须大于 0");
        var requestNo = (request.RequestNo ?? request.BizNo)?.Trim() ?? "";
        if (requestNo.Length > 100) return EndpointHelpers.BadRequest("业务流水号过长（最多 100 个字符）");
        var note = request.Note?.Trim() ?? "";
        if (note.Length > 500) return EndpointHelpers.BadRequest("备注过长（最多 500 个字符）");

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await BeginWriteAsync(db, ct);
        var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == orderId, ct);
        if (order is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Control, $"工单领用备件 #{orderId}") is { } denied)
            return denied;
        if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
            return EndpointHelpers.BadRequest("已完成或已取消的工单不能领用备件");

        if (requestNo.Length > 0)
        {
            var replay = await db.SparePartMovements.AsNoTracking()
                .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
            if (replay is not null)
            {
                if (replay.WorkOrderId != order.Id || replay.PartId != request.PartId ||
                    replay.Type != SparePartMovementType.Out || Math.Abs(replay.Quantity - request.Quantity) > 1e-9)
                    return EndpointHelpers.BadRequest("业务流水号已用于其他领料请求");
                await tx.CommitAsync(ct);
                return Results.Ok(new WorkOrderPartIssueResult(
                    replay.PartId, replay.BalanceAfter, replay.BalanceAfter, requestNo, replay.Id, true));
            }
        }

        var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == request.PartId, ct);
        if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
        if (part.Stock < request.Quantity)
            return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {part.Stock:0.###} {part.Unit}".TrimEnd());

        var now = ScadaTime.NowMs();
        var beforeStock = part.Stock;
        part.Stock -= request.Quantity;
        part.UpdatedTs = now;
        var movement = new SparePartMovement
        {
            PartId = part.Id, Type = SparePartMovementType.Out, Quantity = request.Quantity, BalanceAfter = part.Stock,
            WorkOrderId = order.Id, RequestNo = requestNo.Length == 0 ? null : requestNo,
            Operator = http.User.GetUserName(), Note = note, Ts = now
        };
        db.SparePartMovements.Add(movement);
        try
        {
            using (AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"工单领用备件：{order.Number} / {part.Name} × {request.Quantity:0.###}",
                    "SparePartMovement", part.Id, new { stock = beforeStock },
                    new { stock = part.Stock, orderId = order.Id, requestNo });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            if (requestNo.Length > 0)
            {
                await using var verify = await factory.CreateDbContextAsync(ct);
                var replay = await verify.SparePartMovements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
                if (replay is not null && replay.WorkOrderId == order.Id && replay.PartId == request.PartId &&
                    replay.Type == SparePartMovementType.Out && Math.Abs(replay.Quantity - request.Quantity) <= 1e-9)
                    return Results.Ok(new WorkOrderPartIssueResult(
                        replay.PartId, replay.BalanceAfter, replay.BalanceAfter, requestNo, replay.Id, true));
            }
            return EndpointHelpers.BadRequest("业务流水号已存在或库存写入冲突");
        }
        return Results.Ok(new WorkOrderPartIssueResult(part.Id, part.Stock, part.Stock, requestNo, movement.Id, false));
    }

    public static async Task<IResult> MoveAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, int partId,
        SparePartMovementRequest request, CancellationToken ct)
    {
        var note = request.Note?.Trim() ?? "";
        var error = AssetValidation.Movement(request.Type, request.Quantity, note);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        var requestNo = request.RequestNo?.Trim() ?? "";
        if (requestNo.Length > 100) return EndpointHelpers.BadRequest("业务流水号过长（最多 100 个字符）");

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await BeginWriteAsync(db, ct);
        var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == partId, ct);
        if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
        if (request.WorkOrderId is int orderId && !await db.MaintenanceWorkOrders.AnyAsync(x => x.Id == orderId, ct))
            return EndpointHelpers.BadRequest("关联维护工单不存在");
        if (requestNo.Length > 0)
        {
            var replay = await db.SparePartMovements.AsNoTracking()
                .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
            if (replay is not null)
            {
                if (replay.PartId != part.Id || replay.Type != request.Type ||
                    Math.Abs(replay.Quantity - request.Quantity) > 1e-9 || replay.WorkOrderId != request.WorkOrderId)
                    return EndpointHelpers.BadRequest("业务流水号已用于其他出入库请求");
                await tx.CommitAsync(ct);
                return Results.Ok(part);
            }
        }
        if (request.Type == SparePartMovementType.Out && part.Stock < request.Quantity)
            return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {part.Stock:0.###} {part.Unit}".TrimEnd());
        var before = part.Stock;
        part.Stock = request.Type switch
        {
            SparePartMovementType.In => part.Stock + request.Quantity,
            SparePartMovementType.Out => part.Stock - request.Quantity,
            _ => request.Quantity
        };
        part.UpdatedTs = ScadaTime.NowMs();
        db.SparePartMovements.Add(new SparePartMovement
        {
            PartId = part.Id, Type = request.Type, Quantity = request.Quantity, BalanceAfter = part.Stock,
            WorkOrderId = request.WorkOrderId, RequestNo = requestNo.Length == 0 ? null : requestNo,
            Operator = http.User.GetUserName(), Note = note, Ts = part.UpdatedTs
        });
        using (AuditContext.Suppress())
        {
            Audit.Enqueue(db, http, $"备件出入库：{part.Name} {request.Type}", "SparePart", part.Id,
                new { stock = before }, new { stock = part.Stock, request.Quantity, requestNo });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(part);
    }
}
