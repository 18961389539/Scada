using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record AssetRequest(
    string Code, string Name, string? Category, string? Model, string? Manufacturer, string? SerialNumber,
    string? Location, int? AreaId, int? DeviceId, AssetStatus Status, long? CommissionedTs, long? WarrantyUntilTs,
    string? Description, bool Enabled = true, string? StatusReason = null);

public sealed record WorkOrderRequest(
    string Title, int? AssetId, int? DeviceId, int? AreaId, WorkOrderType Type, WorkOrderPriority Priority,
    string? Description, string? Assignee, string? Reporter, long? PlannedStartTs, long? PlannedEndTs,
    int? PlanId = null);

// RestoreStatus 只由「完工」显式传入：不传就保持当前资产状态，绝不由工单状态推断设备已恢复。
public sealed record WorkOrderStatusRequest(
    WorkOrderStatus Status, string? Resolution, int? DowntimeMinutes, string? Note, AssetStatus? RestoreStatus = null);

public sealed record WorkOrderPartRequest(int PartId, double Quantity, string? Note);

public sealed record MaintenancePlanRequest(
    string Title, int IntervalDays, string? Owner, long? NextDueTs, bool Enabled = true);

public sealed record AssetPartUsage(
    long Ts, int PartId, string PartCode, string PartName, string Unit,
    double Quantity, string? OrderNumber, string Operator, string Note);

public sealed record AssetMaintenanceView(
    List<MaintenanceWorkOrder> OpenOrders,
    List<MaintenanceWorkOrder> RecentOrders,
    List<AssetPartUsage> PartUsages,
    List<MaintenancePlan> Plans);

public sealed record GeneratedWorkOrder(int OrderId, bool Reused);

public sealed record SparePartRequest(
    string Code, string Name, string? Specification, string? Unit, double Stock, double MinStock,
    string? Location, string? Supplier, double? UnitPrice, string? Description, bool Enabled = true,
    string? StockReason = null);

public sealed record SparePartMovementRequest(SparePartMovementType Type, double Quantity, string? Note, int? WorkOrderId);

public static class AssetEndpoints
{
    public static void MapAssetEndpoints(this IEndpointRouteBuilder app)
    {
        MapAssets(app);
        MapWorkOrders(app);
        MapSpareParts(app);
        MapMaintenancePlans(app);
    }

    private static void MapAssets(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assets").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (
            string? search, AssetStatus? status, int? areaId, int? deviceId, bool? enabled,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.Assets.AsNoTracking();
            if (status is AssetStatus value) query = query.Where(x => x.Status == value);
            if (areaId is int area) query = query.Where(x => x.AreaId == area);
            if (deviceId is int device) query = query.Where(x => x.DeviceId == device);
            if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
            var rows = await query.OrderBy(x => x.Code).Take(1000).ToListAsync(ct);
            var keyword = search?.Trim();
            if (keyword is { Length: > 0 })
                rows = rows.Where(x => $"{x.Code} {x.Name} {x.Category} {x.Model} {x.SerialNumber} {x.Location}".Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(rows.Where(x => access.Has(Permission.View, x.AreaId)).ToList());
        }).Produces<List<Asset>>();

        group.MapPost("", async (
            AssetRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var areaId = request.AreaId ?? Area.DefaultId;
            if (request.DeviceId is int deviceId)
            {
                var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, ct);
                if (device is null) return EndpointHelpers.BadRequest("关联采集设备不存在");
                if (request.AreaId is null) areaId = device.AreaId;
            }
            if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"创建设备资产：{request.Name}") is { } denied) return denied;
            var retiring = request.Status == AssetStatus.Retired;
            var retireReason = request.StatusReason?.Trim();
            if (retiring && string.IsNullOrEmpty(retireReason)) return EndpointHelpers.BadRequest("资产报废必须填写原因");
            var asset = new Asset
            {
                Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "", Category = request.Category?.Trim() ?? "",
                Model = request.Model?.Trim() ?? "", Manufacturer = request.Manufacturer?.Trim() ?? "", SerialNumber = request.SerialNumber?.Trim() ?? "",
                Location = request.Location?.Trim() ?? "", AreaId = areaId, DeviceId = request.DeviceId, Status = request.Status,
                CommissionedTs = request.CommissionedTs, WarrantyUntilTs = request.WarrantyUntilTs,
                Description = request.Description?.Trim() ?? "", Enabled = request.Enabled,
                CreatedTs = ScadaTime.NowMs(), UpdatedTs = ScadaTime.NowMs(), UpdatedBy = http.User.GetUserName()
            };
            var error = AssetValidation.Asset(asset);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.Assets.AnyAsync(x => x.Code == asset.Code, ct)) return EndpointHelpers.BadRequest("资产编号已存在");
            db.Assets.Add(asset);
            if (retiring)
                Audit.Enqueue(db, http, $"资产报废：{asset.Code}（{retireReason}）", "Asset", null, null, asset, lateTargetId: () => asset.Id);
            // 报废已有专门文案：抑制自动那条，否则一次创建会落「创建资产」+「资产报废」两行。
            try { using (retiring ? AuditContext.Suppress() : null) await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("资产编号已存在"); }
            return Results.Created($"/api/assets/{asset.Id}", asset);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<Asset>(StatusCodes.Status201Created);

        group.MapPut("/{id:int}", async (
            int id, AssetRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"修改设备资产 #{id}") is { } denied) return denied;
            var retiring = request.Status == AssetStatus.Retired && asset.Status != AssetStatus.Retired;
            var retireReason = request.StatusReason?.Trim();
            if (retiring && string.IsNullOrEmpty(retireReason)) return EndpointHelpers.BadRequest("资产报废必须填写原因");
            var before = EndpointHelpers.JsonCopy(asset);
            var areaId = request.AreaId ?? asset.AreaId;
            if (areaId != asset.AreaId && await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"移动设备资产 #{id}") is { } deniedArea) return deniedArea;
            if (request.DeviceId is int deviceId)
            {
                var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, ct);
                if (device is null) return EndpointHelpers.BadRequest("关联采集设备不存在");
                if (request.AreaId is null) areaId = device.AreaId;
            }
            asset.Code = request.Code?.Trim() ?? ""; asset.Name = request.Name?.Trim() ?? ""; asset.Category = request.Category?.Trim() ?? "";
            asset.Model = request.Model?.Trim() ?? ""; asset.Manufacturer = request.Manufacturer?.Trim() ?? ""; asset.SerialNumber = request.SerialNumber?.Trim() ?? "";
            asset.Location = request.Location?.Trim() ?? ""; asset.AreaId = areaId; asset.DeviceId = request.DeviceId; asset.Status = request.Status;
            asset.CommissionedTs = request.CommissionedTs; asset.WarrantyUntilTs = request.WarrantyUntilTs;
            asset.Description = request.Description?.Trim() ?? ""; asset.Enabled = request.Enabled;
            asset.UpdatedTs = ScadaTime.NowMs(); asset.UpdatedBy = http.User.GetUserName();
            var error = AssetValidation.Asset(asset);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.Assets.AnyAsync(x => x.Id != id && x.Code == asset.Code, ct)) return EndpointHelpers.BadRequest("资产编号已存在");
            if (retiring)
                Audit.Enqueue(db, http, $"资产报废：{asset.Code}（{retireReason}）", "Asset", asset.Id, before, asset);
            try
            {
                // 同创建：报废时用专门文案，抑制泛化的「修改资产」。
                using (retiring ? AuditContext.Suppress() : null) await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("资产编号已存在"); }
            return Results.Ok(asset);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<Asset>();

        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"删除设备资产 #{id}") is { } denied) return denied;
            if (await db.MaintenanceWorkOrders.AnyAsync(x => x.AssetId == id && (x.Status == WorkOrderStatus.Open || x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold), ct))
                return EndpointHelpers.BadRequest("该资产仍有未关闭的维护工单，请先完成或取消工单");
            db.Assets.Remove(asset);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        // 资产只读详情：一次取回未结工单、最近维修、备件领用和保养计划，避免前端逐单 N+1 请求。
        group.MapGet("/{id:int}/maintenance", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (asset is null || !access.Has(Permission.View, asset.AreaId)) return Results.NotFound();

            var orders = await db.MaintenanceWorkOrders.AsNoTracking()
                .Where(x => x.AssetId == id).ToListAsync(ct);
            var open = orders.Where(x => x.Status is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold)
                .OrderBy(x => x.PlannedEndTs ?? long.MaxValue).Take(20).ToList();
            var recent = orders.Where(x => x.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
                .OrderByDescending(x => x.CompletedTs ?? x.UpdatedTs).Take(20).ToList();

            var orderIds = orders.Select(x => x.Id).ToHashSet();
            var movements = await db.SparePartMovements.AsNoTracking()
                .Where(x => x.WorkOrderId != null && orderIds.Contains(x.WorkOrderId.Value))
                .OrderByDescending(x => x.Ts).Take(20).ToListAsync(ct);
            var partIds = movements.Select(x => x.PartId).ToHashSet();
            var partMap = await db.SpareParts.AsNoTracking().Where(x => partIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var orderMap = orders.ToDictionary(x => x.Id);
            var usages = movements.Select(m =>
            {
                partMap.TryGetValue(m.PartId, out var part);
                var number = m.WorkOrderId is int oid && orderMap.TryGetValue(oid, out var order) ? order.Number : null;
                return new AssetPartUsage(m.Ts, m.PartId, part?.Code ?? "", part?.Name ?? $"#{m.PartId}",
                    part?.Unit ?? "", m.Quantity, number, m.Operator, m.Note);
            }).ToList();

            var plans = await db.MaintenancePlans.AsNoTracking()
                .Where(x => x.AssetId == id && x.Enabled)
                .OrderBy(x => x.NextDueTs ?? long.MaxValue).ToListAsync(ct);
            return Results.Ok(new AssetMaintenanceView(open, recent, usages, plans));
        }).Produces<AssetMaintenanceView>();
    }

    private static void MapWorkOrders(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/work-orders").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (
            string? search, WorkOrderStatus? status, WorkOrderType? type, WorkOrderPriority? priority,
            int? assetId, int? areaId, bool? overdue, int? take,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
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
        }).Produces<List<MaintenanceWorkOrder>>();

        group.MapPost("", async (
            WorkOrderRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var resolved = await ResolveWorkOrderAreaAsync(db, request.AreaId, request.AssetId, request.DeviceId, ct);
            if (resolved.Error is not null) return EndpointHelpers.BadRequest(resolved.Error);
            var areaId = resolved.AreaId;
            if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Control, $"创建维护工单：{request.Title}") is { } denied) return denied;
            var now = ScadaTime.NowMs();
            var order = new MaintenanceWorkOrder
            {
                Number = AssetValidation.NewWorkOrderNumber(now), Title = request.Title?.Trim() ?? "",
                AssetId = request.AssetId, DeviceId = request.DeviceId, AreaId = areaId, Type = request.Type, Priority = request.Priority,
                Status = WorkOrderStatus.Open, Description = request.Description?.Trim() ?? "", Assignee = request.Assignee?.Trim() ?? "",
                Reporter = request.Reporter?.Trim() ?? "", PlannedStartTs = request.PlannedStartTs, PlannedEndTs = request.PlannedEndTs,
                PlanId = request.PlanId, CreatedTs = now, UpdatedTs = now, UpdatedBy = http.User.GetUserName()
            };
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            db.MaintenanceWorkOrders.Add(order);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/work-orders/{order.Id}", order);
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<MaintenanceWorkOrder>(StatusCodes.Status201Created);

        group.MapPut("/{id:int}", async (
            int id, WorkOrderRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Configure, $"修改维护工单 #{id}") is { } denied) return denied;
            if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled) return EndpointHelpers.BadRequest("已完成或已取消的工单不能修改");
            var resolved = await ResolveWorkOrderAreaAsync(db, request.AreaId, request.AssetId, request.DeviceId, ct);
            if (resolved.Error is not null) return EndpointHelpers.BadRequest(resolved.Error);
            if (resolved.AreaId != order.AreaId && await EndpointHelpers.RequireAreaAsync(http, resolved.AreaId, Permission.Configure, $"移动维护工单 #{id}") is { } deniedMove) return deniedMove;
            var before = EndpointHelpers.JsonCopy(order);
            order.Title = request.Title?.Trim() ?? ""; order.AssetId = request.AssetId; order.DeviceId = request.DeviceId; order.AreaId = resolved.AreaId;
            order.Type = request.Type; order.Priority = request.Priority; order.Description = request.Description?.Trim() ?? "";
            order.Assignee = request.Assignee?.Trim() ?? ""; order.Reporter = request.Reporter?.Trim() ?? "";
            order.PlannedStartTs = request.PlannedStartTs; order.PlannedEndTs = request.PlannedEndTs;
            order.PlanId = request.PlanId;
            order.UpdatedTs = ScadaTime.NowMs(); order.UpdatedBy = http.User.GetUserName();
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            await db.SaveChangesAsync(ct);
            return Results.Ok(order);
        }).RequireAuthorization(AccessPolicies.Configure).RequireControlSession().Produces<MaintenanceWorkOrder>();

        group.MapPost("/{id:int}/status", async (
            int id, WorkOrderStatusRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Control, $"更新维护工单状态 #{id}") is { } denied) return denied;
            if (!Enum.IsDefined(request.Status)) return EndpointHelpers.BadRequest("工单状态无效");
            if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled) return EndpointHelpers.BadRequest("已完成或已取消的工单不能变更状态");
            var before = EndpointHelpers.JsonCopy(order);
            var now = ScadaTime.NowMs();
            if (request.Status == WorkOrderStatus.InProgress && order.StartedTs is null) order.StartedTs = now;
            if (request.Status == WorkOrderStatus.Completed)
            {
                var resolution = request.Resolution?.Trim();
                if (string.IsNullOrEmpty(resolution)) return EndpointHelpers.BadRequest("完成工单必须填写处理结果");
                order.Resolution = resolution;
                order.CompletedTs = now;
            }
            else if (request.Status == WorkOrderStatus.Cancelled)
            {
                var reason = request.Resolution?.Trim();
                if (string.IsNullOrEmpty(reason)) reason = request.Note?.Trim();
                if (string.IsNullOrEmpty(reason)) return EndpointHelpers.BadRequest("取消工单必须填写原因");
                order.Resolution = reason;
                order.CompletedTs = now;
            }
            else if (request.Status == WorkOrderStatus.OnHold)
            {
                var reason = request.Resolution?.Trim();
                if (string.IsNullOrEmpty(reason)) reason = request.Note?.Trim();
                if (string.IsNullOrEmpty(reason)) return EndpointHelpers.BadRequest("挂起工单必须填写原因");
                order.Resolution = reason;
            }
            if (request.DowntimeMinutes is int downtime) order.DowntimeMinutes = downtime;
            order.Status = request.Status; order.UpdatedTs = now; order.UpdatedBy = http.User.GetUserName();
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            // 业务事件已有专门文案；抑制拦截器，避免同一改动及其连带的资产状态同步各落一行。
            using (Scada.Core.Security.AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"维护工单状态：{order.Number} → {order.Status}", "MaintenanceWorkOrder", order.Id, before, order);
                await db.SaveChangesAsync(ct);
                if (request.Status == WorkOrderStatus.Completed)
                {
                    // 完工只按操作员明确选择改资产状态；未选择就保留现状（挂起后没修好仍是维护中）。
                    if (request.RestoreStatus is AssetStatus restore && restore != AssetStatus.Retired)
                        await ApplyAssetRestoreStatusAsync(db, order.AssetId, restore, now, ct);
                    if (order.PlanId is int planId) await AdvancePlanAsync(db, planId, now, ct);
                }
                else
                {
                    // 开始/恢复：仅在确有进行中工单时置维护中；挂起、取消都不再自动复役。
                    await SyncAssetStatusAsync(db, order.AssetId, ct);
                }
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(order);
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<MaintenanceWorkOrder>();

        group.MapPost("/{id:int}/parts", async (
            int id, WorkOrderPartRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!double.IsFinite(request.Quantity) || request.Quantity <= 0) return EndpointHelpers.BadRequest("领用数量须大于 0");
            await using var db = await factory.CreateDbContextAsync(ct);
            // 库存是读改写热点：IMMEDIATE 事务先拿写锁，避免两个请求基于同一旧库存各扣一次。
            await using var tx = await BeginWriteAsync(db, ct);
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Control, $"工单领用备件 #{id}") is { } denied) return denied;
            if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled) return EndpointHelpers.BadRequest("已完成或已取消的工单不能领用备件");
            var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == request.PartId, ct);
            if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
            if (part.Stock < request.Quantity) return EndpointHelpers.BadRequest($"备件库存不足，当前库存 {part.Stock:0.###} {part.Unit}".TrimEnd());
            var now = ScadaTime.NowMs();
            part.Stock -= request.Quantity; part.UpdatedTs = now;
            db.SparePartMovements.Add(new SparePartMovement
            {
                PartId = part.Id, Type = SparePartMovementType.Out, Quantity = request.Quantity, BalanceAfter = part.Stock,
                WorkOrderId = order.Id, Operator = http.User.GetUserName(), Note = request.Note?.Trim() ?? "", Ts = now
            });
            // 业务事件已有专门文案；抑制拦截器，避免库存改动再落一行泛化的“修改备件”。
            using (Scada.Core.Security.AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"工单领用备件：{order.Number} / {part.Name} × {request.Quantity:0.###}",
                    "SparePartMovement", part.Id, new { stock = part.Stock + request.Quantity }, new { stock = part.Stock, orderId = order.Id });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new { partId = part.Id, stock = part.Stock, balanceAfter = part.Stock });
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapGet("/{id:int}/parts", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var order = await db.MaintenanceWorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (order is null || !(await http.GetAccessAsync()).Has(Permission.View, order.AreaId)) return Results.NotFound();
            var rows = await db.SparePartMovements.AsNoTracking().Where(x => x.WorkOrderId == id).OrderByDescending(x => x.Ts).ToListAsync(ct);
            return Results.Ok(rows);
        }).Produces<List<SparePartMovement>>();

        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (order is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Configure, $"删除维护工单 #{id}") is { } denied) return denied;
            if (order.Status is not (WorkOrderStatus.Open or WorkOrderStatus.Cancelled)) return EndpointHelpers.BadRequest("只有未开始或已取消的工单可以删除");
            db.MaintenanceWorkOrders.Remove(order);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
    }

    private static void MapSpareParts(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spare-parts").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        group.MapGet("", async (
            string? search, bool? lowStock, bool? enabled, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.SpareParts.AsNoTracking();
            if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
            var rows = await query.OrderBy(x => x.Code).ToListAsync(ct);
            if (lowStock is true) rows = rows.Where(x => x.Stock < x.MinStock).ToList();
            var keyword = search?.Trim();
            if (keyword is { Length: > 0 })
                rows = rows.Where(x => $"{x.Code} {x.Name} {x.Specification} {x.Location} {x.Supplier}".Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(rows);
        }).Produces<List<SparePart>>();

        group.MapPost("", async (
            SparePartRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var part = new SparePart
            {
                Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "", Specification = request.Specification?.Trim() ?? "",
                Unit = request.Unit?.Trim() ?? "", Stock = request.Stock, MinStock = request.MinStock, Location = request.Location?.Trim() ?? "",
                Supplier = request.Supplier?.Trim() ?? "", UnitPrice = request.UnitPrice, Description = request.Description?.Trim() ?? "",
                Enabled = request.Enabled, CreatedTs = now, UpdatedTs = now
            };
            var error = AssetValidation.SparePart(part);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.SpareParts.AnyAsync(x => x.Code == part.Code, ct)) return EndpointHelpers.BadRequest("备件编号已存在");
            db.SpareParts.Add(part);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("备件编号已存在"); }
            return Results.Created($"/api/spare-parts/{part.Id}", part);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<SparePart>(StatusCodes.Status201Created);

        group.MapPut("/{id:int}", async (
            int id, SparePartRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            Microsoft.Data.Sqlite.SqliteTransaction? tx = null;
            try
            {
                var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (part is null) return Results.NotFound();
                var beforeStock = part.Stock;
                var stockChanged = beforeStock != request.Stock;
                var reason = request.StockReason?.Trim() ?? "";
                if (stockChanged)
                {
                    var movementError = AssetValidation.Movement(SparePartMovementType.Adjust, request.Stock, reason);
                    if (movementError is not null) return EndpointHelpers.BadRequest(movementError);
                    if (reason.Length == 0) return EndpointHelpers.BadRequest("调整库存须填写原因");
                    tx = await BeginWriteAsync(db, ct);
                    part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, ct);
                    if (part is null) return Results.NotFound();
                    beforeStock = part.Stock;
                    stockChanged = beforeStock != request.Stock;
                }
                part.Code = request.Code?.Trim() ?? ""; part.Name = request.Name?.Trim() ?? ""; part.Specification = request.Specification?.Trim() ?? "";
                part.Unit = request.Unit?.Trim() ?? ""; part.Stock = request.Stock; part.MinStock = request.MinStock; part.Location = request.Location?.Trim() ?? "";
                part.Supplier = request.Supplier?.Trim() ?? ""; part.UnitPrice = request.UnitPrice; part.Description = request.Description?.Trim() ?? "";
                part.Enabled = request.Enabled; part.UpdatedTs = ScadaTime.NowMs();
                var error = AssetValidation.SparePart(part);
                if (error is not null) return EndpointHelpers.BadRequest(error);
                if (await db.SpareParts.AnyAsync(x => x.Id != id && x.Code == part.Code, ct)) return EndpointHelpers.BadRequest("备件编号已存在");
                if (stockChanged)
                {
                    db.SparePartMovements.Add(new SparePartMovement
                    {
                        PartId = part.Id, Type = SparePartMovementType.Adjust, Quantity = part.Stock, BalanceAfter = part.Stock,
                        Operator = http.User.GetUserName(), Note = reason, Ts = part.UpdatedTs
                    });
                }
                try
                {
                    if (stockChanged)
                    {
                        using var suppress = Scada.Core.Security.AuditContext.Suppress();
                        Audit.Enqueue(db, http, $"备件库存调整：{part.Name}", "SparePart", part.Id, new { stock = beforeStock }, new { stock = part.Stock, reason });
                        await db.SaveChangesAsync(ct);
                    }
                    else await db.SaveChangesAsync(ct);
                    if (tx is not null) await tx.CommitAsync(ct);
                }
                catch (DbUpdateException) { return EndpointHelpers.BadRequest("备件编号已存在"); }
                return Results.Ok(part);
            }
            finally
            {
                if (tx is not null) await tx.DisposeAsync();
            }
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<SparePart>();

        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (part is null) return Results.NotFound();
            if (await db.SparePartMovements.AnyAsync(x => x.PartId == id, ct)) return EndpointHelpers.BadRequest("备件已有出入库流水，请停用而不是删除");
            db.SpareParts.Remove(part);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/{id:int}/movements", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.SpareParts.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var rows = await db.SparePartMovements.AsNoTracking().Where(x => x.PartId == id).OrderByDescending(x => x.Ts).Take(500).ToListAsync(ct);
            return Results.Ok(rows);
        }).Produces<List<SparePartMovement>>();

        group.MapPost("/{id:int}/movements", async (
            int id, SparePartMovementRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var note = request.Note?.Trim() ?? "";
            var error = AssetValidation.Movement(request.Type, request.Quantity, note);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            // 与工单领用共用同一条串行化路径：先拿写锁再读库存。
            await using var tx = await BeginWriteAsync(db, ct);
            var part = await db.SpareParts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (part is null || !part.Enabled) return EndpointHelpers.BadRequest("备件不存在或已停用");
            if (request.WorkOrderId is int orderId && !await db.MaintenanceWorkOrders.AnyAsync(x => x.Id == orderId, ct))
                return EndpointHelpers.BadRequest("关联维护工单不存在");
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
                WorkOrderId = request.WorkOrderId, Operator = http.User.GetUserName(), Note = note, Ts = part.UpdatedTs
            });
            // 业务事件已有专门文案；抑制拦截器，避免库存改动再落一行泛化的“修改备件”。
            using (Scada.Core.Security.AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"备件出入库：{part.Name} {request.Type}", "SparePart", part.Id, new { stock = before }, new { stock = part.Stock, request.Quantity });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(part);
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<SparePart>();
    }

    private static void MapMaintenancePlans(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/maintenance-plans").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        // 创建入口挂在资产下：资产存在与区域权限一次校验，责任人/周期由计划自带。
        group.MapPost("/for-asset/{assetId:int}", async (
            int assetId, MaintenancePlanRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetId, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"新增保养计划：{request.Title}") is { } denied) return denied;
            var title = request.Title?.Trim() ?? "";
            if (title.Length == 0) return EndpointHelpers.BadRequest("保养计划名称不能为空");
            if (request.IntervalDays <= 0 || request.IntervalDays > 3650) return EndpointHelpers.BadRequest("保养周期须在 1 到 3650 天之间");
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
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<MaintenancePlan>(StatusCodes.Status201Created);

        group.MapPut("/{id:int}", async (
            int id, MaintenancePlanRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (plan is null) return Results.NotFound();
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"修改保养计划 #{id}") is { } denied) return denied;
            var title = request.Title?.Trim() ?? "";
            if (title.Length == 0) return EndpointHelpers.BadRequest("保养计划名称不能为空");
            if (request.IntervalDays <= 0 || request.IntervalDays > 3650) return EndpointHelpers.BadRequest("保养周期须在 1 到 3650 天之间");
            plan.Title = title; plan.IntervalDays = request.IntervalDays; plan.Owner = request.Owner?.Trim() ?? "";
            plan.NextDueTs = request.NextDueTs; plan.Enabled = request.Enabled;
            plan.UpdatedTs = ScadaTime.NowMs(); plan.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            return Results.Ok(plan);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<MaintenancePlan>();

        group.MapDelete("/{id:int}", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (plan is null) return Results.NotFound();
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"删除保养计划 #{id}") is { } denied) return denied;
            db.MaintenancePlans.Remove(plan);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        // 重复保养派工：同计划已有未结工单时返回原单，不重复建单。
        group.MapPost("/{id:int}/order", async (
            int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var plan = await db.MaintenancePlans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (plan is null || !plan.Enabled) return Results.NotFound();
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == plan.AssetId, ct);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Control, $"保养派工：{plan.Title}") is { } denied) return denied;

            var existing = await db.MaintenanceWorkOrders.AsNoTracking()
                .Where(x => x.PlanId == id && (x.Status == WorkOrderStatus.Open ||
                            x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold))
                .OrderByDescending(x => x.CreatedTs).FirstOrDefaultAsync(ct);
            if (existing is not null) return Results.Ok(new GeneratedWorkOrder(existing.Id, true));

            var now = ScadaTime.NowMs();
            var order = new MaintenanceWorkOrder
            {
                Number = AssetValidation.NewWorkOrderNumber(now), Title = plan.Title,
                AssetId = asset.Id, DeviceId = asset.DeviceId, AreaId = asset.AreaId,
                Type = WorkOrderType.Preventive, Priority = WorkOrderPriority.Normal,
                Description = $"保养计划自动生成（日历周期 {plan.IntervalDays} 天）",
                Assignee = plan.Owner, Reporter = http.User.GetUserName(),
                // 到期才派工是常态：开始时间留空，否则「结束早于开始」会挡掉逾期保养单。
                PlannedStartTs = null, PlannedEndTs = plan.NextDueTs, PlanId = plan.Id,
                Status = WorkOrderStatus.Open, CreatedTs = now, UpdatedTs = now,
                UpdatedBy = http.User.GetUserName()
            };
            var error = AssetValidation.WorkOrder(order);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            db.MaintenanceWorkOrders.Add(order);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new GeneratedWorkOrder(order.Id, false));
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession().Produces<GeneratedWorkOrder>();
    }

    private static async Task<Microsoft.Data.Sqlite.SqliteTransaction> BeginWriteAsync(ConfigDbContext db, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        // BEGIN IMMEDIATE：确定要写，锁必须在事务开头拿到（见 SqliteTx 的说明）。
        var transaction = SqliteTx.BeginImmediate(db);
        await db.Database.UseTransactionAsync(transaction, ct);
        return transaction;
    }

    private static async Task<(int AreaId, string? Error)> ResolveWorkOrderAreaAsync(
        ConfigDbContext db, int? areaId, int? assetId, int? deviceId, CancellationToken ct)
    {
        if (deviceId is int id)
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (device is null) return (0, "关联采集设备不存在");
            return (areaId ?? device.AreaId, null);
        }
        if (assetId is int assetKey)
        {
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetKey, ct);
            if (asset is null) return (0, "关联设备资产不存在");
            return (areaId ?? asset.AreaId, null);
        }
        return (areaId ?? Area.DefaultId, null);
    }

    // 只做「有进行中工单 → 维护中」的单向同步；恢复投用必须由完工人明确选择。
    // 挂起、取消、查不到工单都不会让设备自动复役。
    private static async Task SyncAssetStatusAsync(ConfigDbContext db, int? assetId, CancellationToken ct)
    {
        if (assetId is not int id) return;
        var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (asset is null || asset.Status == AssetStatus.Retired || asset.Status == AssetStatus.Maintenance) return;
        var active = await db.MaintenanceWorkOrders.AnyAsync(x => x.AssetId == id && x.Status == WorkOrderStatus.InProgress, ct);
        if (!active) return;
        asset.Status = AssetStatus.Maintenance;
        asset.UpdatedTs = ScadaTime.NowMs();
    }

    private static async Task ApplyAssetRestoreStatusAsync(
        ConfigDbContext db, int? assetId, AssetStatus status, long now, CancellationToken ct)
    {
        if (assetId is not int id) return;
        var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (asset is null || asset.Status == AssetStatus.Retired) return;
        asset.Status = status;
        asset.UpdatedTs = now;
    }

    private static async Task AdvancePlanAsync(ConfigDbContext db, int planId, long now, CancellationToken ct)
    {
        var plan = await db.MaintenancePlans.FirstOrDefaultAsync(x => x.Id == planId, ct);
        if (plan is null) return;
        plan.LastCompletedTs = now;
        plan.NextDueTs = now + (long)Math.Max(1, plan.IntervalDays) * 86_400_000L;
        plan.UpdatedTs = now;
    }
}
