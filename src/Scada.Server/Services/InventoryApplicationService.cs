using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Assets.Dtos;

namespace Scada.Server.Services;

// 库存流水应用服务：所有会改动库存的入口都在 IMMEDIATE 事务内串行执行，
// 库存扣减/入库/盘点使用带条件的数据库 UPDATE（WHERE Stock >= qty 或旧 Revision），
// 领料/出入库业务流水号用于响应丢失后的幂等重放。
public static class InventoryApplicationService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RequestGates = new(StringComparer.Ordinal);

    public static async Task<SqliteTransaction> BeginWriteAsync(ConfigDbContext db, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        // SQLite 写锁冲突时在驱动 busy_timeout 之外再退避重试几次，避免高并发重复请求被瞬时锁冲突放大成 500。
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var transaction = SqliteTx.BeginImmediate(db);
                await db.Database.UseTransactionAsync(transaction, ct);
                return transaction;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < 60)
            {
                await Task.Delay(Random.Shared.Next(10, 40), ct);
            }
        }
    }

    /// <summary>
    /// 写事务作用域：调用方（如 IdempotentWrite）已开启事务时复用，不提交也不释放；
    /// 否则自行开启 IMMEDIATE 事务并在 CommitAsync 时提交。
    /// </summary>
    public static async Task<WriteScope> BeginWriteScopeAsync(ConfigDbContext db, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return new WriteScope(null, owns: false);
        return new WriteScope(await BeginWriteAsync(db, ct), owns: true);
    }

    public sealed class WriteScope(SqliteTransaction? transaction, bool owns) : IAsyncDisposable
    {
        public bool Owns { get; } = owns;
        public SqliteTransaction? Transaction { get; } = transaction;

        public async Task CommitAsync(CancellationToken ct)
        {
            if (Owns && Transaction is not null) await Transaction.CommitAsync(ct);
        }

        public async Task RollbackAsync(CancellationToken ct)
        {
            if (Owns && Transaction?.Connection is not null) await Transaction.RollbackAsync(ct);
        }

        public ValueTask DisposeAsync() => Owns && Transaction is not null ? Transaction.DisposeAsync() : ValueTask.CompletedTask;
    }

    public static async Task<IResult> IssueToWorkOrderAsync(
        HttpContext http, ConfigDbContext db, int orderId,
        WorkOrderPartRequest request, CancellationToken ct)
    {
        if (!double.IsFinite(request.Quantity) || request.Quantity <= 0)
            return EndpointHelpers.BadRequest("领用数量须大于 0");
        var idempotencyKey = http.Request.Headers["Idempotency-Key"].ToString().Trim();
        var requestNo = (request.RequestNo ?? request.BizNo)?.Trim() ?? "";
        if (requestNo.Length == 0 && idempotencyKey.Length is > 0 and <= 100) requestNo = idempotencyKey;
        if (requestNo.Length > 100) return EndpointHelpers.BadRequest("业务流水号过长（最多 100 个字符）");
        var note = request.Note?.Trim() ?? "";
        if (note.Length > 500) return EndpointHelpers.BadRequest("备注过长（最多 500 个字符）");

        var gate = requestNo.Length > 0
            ? RequestGates.GetOrAdd("issue:" + requestNo, _ => new SemaphoreSlim(1, 1))
            : null;
        if (gate is not null) await gate.WaitAsync(ct);
        try
        {
            // 快速重放路径：同进程高并发重复提交在等写锁之前就拿到首次结果。
            if (requestNo.Length > 0)
            {
                var replay = await db.SparePartMovements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
                if (replay is not null) return ReplayIssue(replay, orderId, request.PartId, request.Quantity, requestNo);
            }

            await using var write = await BeginWriteScopeAsync(db, ct);
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == orderId, ct);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Control, $"工单领用备件 #{orderId}") is { } denied)
                return denied;
            if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
                return EndpointHelpers.BadRequest("已完成或已取消的工单不能领用备件");

            if (requestNo.Length > 0)
            {
                // 进入写锁后再次检查：另一实例可能刚刚提交了同一个业务流水号。
                var replay = await db.SparePartMovements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
                if (replay is not null)
                {
                    await write.CommitAsync(ct);
                    return ReplayIssue(replay, orderId, request.PartId, request.Quantity, requestNo);
                }
            }

            var part = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.PartId, ct);
            if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
            if (AssetWriteGuards.IsStale(part.Revision, part.UpdatedTs,
                    request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                return AssetWriteGuards.Conflict();
            if (part.Stock < request.Quantity)
                return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {part.Stock:0.###} {part.Unit}".TrimEnd());

            var now = ScadaTime.NowMs();
            var beforeStock = part.Stock;
            // 带条件的数据库更新：只有库存仍然足够且未被并发改动时才扣减。
            var expectedRevision = request.Revision is > 0 ? request.Revision
                : request.ExpectedRevision is > 0 ? request.ExpectedRevision
                : request.Version is > 0 ? request.Version
                : request.ExpectedVersion is > 0 ? request.ExpectedVersion : part.Revision;
            var affected = await db.SpareParts
                .Where(x => x.Id == request.PartId && x.Enabled && x.Stock >= request.Quantity && x.Revision == expectedRevision)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Stock, x => x.Stock - request.Quantity)
                    .SetProperty(x => x.Revision, x => x.Revision + 1)
                    .SetProperty(x => x.UpdatedTs, now), ct);
            if (affected == 0)
            {
                var fresh = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.PartId, ct);
                if (fresh is null || !fresh.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
                if (fresh.Stock < request.Quantity)
                    return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {fresh.Stock:0.###} {fresh.Unit}".TrimEnd());
                return AssetWriteGuards.Conflict("库存并发冲突，请重试");
            }
            var stockAfter = await db.SpareParts.AsNoTracking()
                .Where(x => x.Id == request.PartId).Select(x => x.Stock).SingleAsync(ct);
            var movement = new SparePartMovement
            {
                PartId = part.Id, Type = SparePartMovementType.Out, Quantity = request.Quantity, BalanceAfter = stockAfter,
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
                        new { stock = stockAfter, orderId = order.Id, requestNo });
                    await db.SaveChangesAsync(ct);
                }
                await write.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                return EndpointHelpers.BadRequest("业务流水号已存在或库存写入冲突");
            }
            return Results.Ok(new WorkOrderPartIssueResult(part.Id, stockAfter, stockAfter, requestNo, movement.Id, false));
        }
        finally
        {
            gate?.Release();
        }
    }

    private static IResult ReplayIssue(SparePartMovement replay, int orderId, int partId, double quantity, string requestNo)
    {
        if (replay.WorkOrderId != orderId || replay.PartId != partId ||
            replay.Type != SparePartMovementType.Out || Math.Abs(replay.Quantity - quantity) > 1e-9)
            return EndpointHelpers.BadRequest("业务流水号已用于其他领料请求");
        return Results.Ok(new WorkOrderPartIssueResult(
            replay.PartId, replay.BalanceAfter, replay.BalanceAfter, requestNo, replay.Id, true));
    }

    public static async Task<IResult> MoveAsync(
        HttpContext http, ConfigDbContext db, int partId,
        SparePartMovementRequest request, CancellationToken ct)
    {
        var note = request.Note?.Trim() ?? "";
        var error = AssetValidation.Movement(request.Type, request.Quantity, note);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        var idempotencyKey = http.Request.Headers["Idempotency-Key"].ToString().Trim();
        var requestNo = request.RequestNo?.Trim() ?? "";
        if (requestNo.Length == 0 && idempotencyKey.Length is > 0 and <= 100) requestNo = idempotencyKey;
        if (requestNo.Length > 100) return EndpointHelpers.BadRequest("业务流水号过长（最多 100 个字符）");

        var gate = requestNo.Length > 0
            ? RequestGates.GetOrAdd("move:" + requestNo, _ => new SemaphoreSlim(1, 1))
            : null;
        if (gate is not null) await gate.WaitAsync(ct);
        try
        {
            var part = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partId, ct);
            if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
            if (request.WorkOrderId is int orderId && !await db.MaintenanceWorkOrders.AnyAsync(x => x.Id == orderId, ct))
                return EndpointHelpers.BadRequest("关联维护工单不存在");
            if (requestNo.Length > 0)
            {
                var replay = await db.SparePartMovements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
                if (replay is not null) return ReplayMovement(replay, part, request, requestNo);
            }

            await using var write = await BeginWriteScopeAsync(db, ct);
            part = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partId, ct);
            if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
            if (request.WorkOrderId is int checkOrderId && !await db.MaintenanceWorkOrders.AnyAsync(x => x.Id == checkOrderId, ct))
                return EndpointHelpers.BadRequest("关联维护工单不存在");
            if (requestNo.Length > 0)
            {
                var replay = await db.SparePartMovements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);
                if (replay is not null)
                {
                    await write.CommitAsync(ct);
                    return ReplayMovement(replay, part, request, requestNo);
                }
            }
            if (AssetWriteGuards.IsStale(part.Revision, part.UpdatedTs,
                    request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                return AssetWriteGuards.Conflict();
            if (request.Type == SparePartMovementType.Out && part.Stock < request.Quantity)
                return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {part.Stock:0.###} {part.Unit}".TrimEnd());

            var now = ScadaTime.NowMs();
            var before = part.Stock;
            int affected;
            if (request.Type == SparePartMovementType.Out)
            {
                // 带条件的数据库更新：库存不足或版本变化时影响 0 行。
                affected = await db.SpareParts
                    .Where(x => x.Id == partId && x.Enabled && x.Stock >= request.Quantity && x.Revision == part.Revision)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Stock, x => x.Stock - request.Quantity)
                        .SetProperty(x => x.Revision, x => x.Revision + 1)
                        .SetProperty(x => x.UpdatedTs, now), ct);
            }
            else if (request.Type == SparePartMovementType.In)
            {
                affected = await db.SpareParts
                    .Where(x => x.Id == partId && x.Enabled && x.Revision == part.Revision)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Stock, x => x.Stock + request.Quantity)
                        .SetProperty(x => x.Revision, x => x.Revision + 1)
                        .SetProperty(x => x.UpdatedTs, now), ct);
            }
            else
            {
                affected = await db.SpareParts
                    .Where(x => x.Id == partId && x.Enabled && x.Revision == part.Revision)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Stock, request.Quantity)
                        .SetProperty(x => x.Revision, x => x.Revision + 1)
                        .SetProperty(x => x.UpdatedTs, now), ct);
            }
            if (affected == 0)
            {
                var fresh = await db.SpareParts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partId, ct);
                if (fresh is null || !fresh.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
                if (request.Type == SparePartMovementType.Out && fresh.Stock < request.Quantity)
                    return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {fresh.Stock:0.###} {fresh.Unit}".TrimEnd());
                return AssetWriteGuards.Conflict("库存并发冲突，请重试");
            }
            var updated = await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId, ct);
            db.SparePartMovements.Add(new SparePartMovement
            {
                PartId = updated.Id, Type = request.Type, Quantity = request.Quantity, BalanceAfter = updated.Stock,
                WorkOrderId = request.WorkOrderId, RequestNo = requestNo.Length == 0 ? null : requestNo,
                Operator = http.User.GetUserName(), Note = note, Ts = now
            });
            try
            {
                using (AuditContext.Suppress())
                {
                    Audit.Enqueue(db, http, $"备件出入库：{updated.Name} {request.Type}", "SparePart", updated.Id,
                        new { stock = before }, new { stock = updated.Stock, request.Quantity, requestNo });
                    await db.SaveChangesAsync(ct);
                }
                await write.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                return EndpointHelpers.BadRequest("业务流水号已存在或库存写入冲突");
            }
            return Results.Ok(updated);
        }
        finally
        {
            gate?.Release();
        }
    }

    private static IResult ReplayMovement(SparePartMovement replay, SparePart part, SparePartMovementRequest request, string requestNo)
    {
        if (replay.PartId != part.Id || replay.Type != request.Type ||
            Math.Abs(replay.Quantity - request.Quantity) > 1e-9 || replay.WorkOrderId != request.WorkOrderId)
            return EndpointHelpers.BadRequest("业务流水号已用于其他出入库请求");
        return Results.Ok(part);
    }
}
