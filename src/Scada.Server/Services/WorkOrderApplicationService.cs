using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Assets.Dtos;

namespace Scada.Server.Services;

// 工单流转应用服务：状态变更、完工回顾、报警转工单候选（按设备+故障码合并）与候选转正式工单。
public static class WorkOrderApplicationService
{
    public static async Task<IResult> ChangeStatusAsync(
        HttpContext http, ConfigDbContext db, int id,
        WorkOrderStatusRequest request, CancellationToken ct)
    {
        await using var write = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var order = await db.MaintenanceWorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, order.AreaId, Permission.Control, $"更新维护工单状态 #{id}") is { } denied)
            return denied;
        if (AssetWriteGuards.IsStale(order.Revision, order.UpdatedTs,
                request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
            return AssetWriteGuards.Conflict();
        if (!Enum.IsDefined(request.Status)) return EndpointHelpers.BadRequest("工单状态无效");
        if (order.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
            return EndpointHelpers.BadRequest("已完成或已取消的工单不能变更状态");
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
        try
        {
            using (AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"维护工单状态：{order.Number} → {order.Status}", "MaintenanceWorkOrder", order.Id, before, order);
                await db.SaveChangesAsync(ct);
                if (request.Status == WorkOrderStatus.Completed)
                {
                    if (request.RestoreStatus is AssetStatus restore && restore != AssetStatus.Retired)
                        await ApplyAssetRestoreStatusAsync(db, order.AssetId, restore, now, ct);
                    if (order.PlanId is int planId)
                        await MaintenancePlanApplicationService.AdvanceAsync(db, planId, now, ct);
                }
                else
                {
                    await SyncAssetStatusAsync(db, order.AssetId, ct);
                }
                await db.SaveChangesAsync(ct);
            }
            await write.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AssetWriteGuards.Conflict();
        }
        return Results.Ok(order);
    }

    public static async Task<IResult> GetCompletionReviewAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, int id, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var order = await db.MaintenanceWorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null || !access.Has(Permission.View, order.AreaId)) return Results.NotFound();
        if (order.Status is not (WorkOrderStatus.Completed or WorkOrderStatus.Cancelled))
            return EndpointHelpers.BadRequest("仅已完成或已取消的工单可查看完工回顾");

        var movements = await db.SparePartMovements.AsNoTracking()
            .Where(x => x.WorkOrderId == id).OrderByDescending(x => x.Ts).ToListAsync(ct);
        var partIds = movements.Select(x => x.PartId).Distinct().ToArray();
        var parts = await db.SpareParts.AsNoTracking().Where(x => partIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var consumables = movements.Select(m =>
        {
            parts.TryGetValue(m.PartId, out var part);
            return new WorkOrderConsumableView(m.Ts, m.PartId, part?.Code ?? "", part?.Name ?? $"#{m.PartId}",
                part?.Specification ?? "", part?.Unit ?? "", m.Quantity, m.Operator, m.Note, m.RequestNo);
        }).ToList();

        var completedTs = order.CompletedTs;
        var priorQuery = db.MaintenanceWorkOrders.AsNoTracking()
            .Where(x => x.Id != order.Id && x.Status == WorkOrderStatus.Completed && x.CompletedTs != null);
        if (order.AssetId is int assetId)
            priorQuery = priorQuery.Where(x => x.AssetId == assetId);
        else if (order.DeviceId is int deviceId)
            priorQuery = priorQuery.Where(x => x.DeviceId == deviceId);
        else
            priorQuery = priorQuery.Where(x => false);
        if (completedTs is long currentCompleted)
            priorQuery = priorQuery.Where(x => x.CompletedTs < currentCompleted ||
                (x.CompletedTs == currentCompleted && x.Id < order.Id));
        if (!string.IsNullOrWhiteSpace(order.FaultCode))
            priorQuery = priorQuery.Where(x => x.FaultCode == order.FaultCode);
        else
            priorQuery = priorQuery.Where(x => x.Type == order.Type);
        var prior = await priorQuery.OrderByDescending(x => x.CompletedTs).Take(20).ToListAsync(ct);
        var previous = prior.Select(x => new WorkOrderRecurrenceView(
            x.Id, x.Number, x.Title, x.FaultCode, x.Resolution, x.DowntimeMinutes, x.CompletedTs,
            x.CompletedTs is long prev && completedTs is long curr
                ? Math.Max(0, (int)Math.Floor((curr - prev) / 86_400_000d))
                : null)).ToList();

        int? elapsed = order.StartedTs is long started && completedTs is long completed && completed >= started
            ? (int)Math.Round((completed - started) / 60_000d, MidpointRounding.AwayFromZero)
            : null;
        var reason = string.IsNullOrWhiteSpace(order.Resolution) ? order.Description : order.Resolution;
        return Results.Ok(new WorkOrderCompletionReviewView(
            order.Id, order.Number, order.Title, order.AssetId, order.DeviceId, order.AreaId,
            order.Type, order.Status, order.Priority, order.FaultCode, order.Description,
            order.StartedTs, order.CompletedTs, order.DowntimeMinutes, elapsed,
            reason, order.Resolution, order.Assignee, order.Reporter,
            consumables, previous.Count > 0, previous.Count, previous));
    }

    public static async Task<IResult> CreateCandidatesFromAlarmsAsync(
        HttpContext http, ConfigDbContext db,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, AlarmWorkOrderCandidateRequest request,
        CancellationToken ct)
    {
        var ids = (request.AlarmEventIds ?? []).Concat(request.AlarmEventId is int single ? [single] : [])
            .Distinct().OrderBy(x => x).ToList();
        if (ids.Count == 0) return EndpointHelpers.BadRequest("至少选择一个报警事件");
        if (ids.Count > 100) return EndpointHelpers.BadRequest("单次最多合并 100 个报警事件");
        if (request.FaultCode is { Length: > 64 }) return EndpointHelpers.BadRequest("故障码过长（最多 64 个字符）");
        if (request.Title is { Length: > 200 }) return EndpointHelpers.BadRequest("候选标题过长（最多 200 个字符）");
        if (request.Description is { Length: > 2000 }) return EndpointHelpers.BadRequest("候选描述过长（最多 2000 个字符）");

        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var alarms = await runtime.AlarmEvents.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
        if (alarms.Count != ids.Count) return EndpointHelpers.BadRequest("存在无效的报警事件编号");

        var ruleIds = alarms.Where(x => x.RuleId != null).Select(x => x.RuleId!.Value).Distinct().ToArray();
        var rules = await db.AlarmRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var deviceIds = alarms.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        var devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        Asset? requestedAsset = null;
        if (request.AssetId is int requestedAssetId)
        {
            requestedAsset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestedAssetId, ct);
            if (requestedAsset is null) return EndpointHelpers.BadRequest("关联设备资产不存在");
        }

        var explicitFaultCode = request.FaultCode?.Trim();
        var groups = alarms.GroupBy(alarm =>
        {
            var rule = alarm.RuleId is int ruleId ? rules.GetValueOrDefault(ruleId) : null;
            var code = !string.IsNullOrWhiteSpace(explicitFaultCode)
                ? explicitFaultCode
                : !string.IsNullOrWhiteSpace(rule?.Key)
                    ? rule!.Key.Trim()
                    : alarm.RuleId is int rid ? $"RULE-{rid}" : "UNCLASSIFIED";
            return (alarm.DeviceId, FaultCode: code);
        }).ToList();

        await using var tx = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var views = new List<AlarmWorkOrderCandidateView>();
        var created = 0;
        var merged = 0;
        var now = ScadaTime.NowMs();
        var user = http.User.GetUserName();
        foreach (var group in groups)
        {
            devices.TryGetValue(group.Key.DeviceId ?? 0, out var device);
            var areaId = requestedAsset?.AreaId ?? device?.AreaId ?? Area.DefaultId;
            if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Control, $"报警转工单候选：{group.Key.FaultCode}") is { } denied)
                return denied;
            var groupAlarms = group.OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToList();
            var groupIds = groupAlarms.Select(x => x.Id).Distinct().OrderBy(x => x).ToList();
            var firstTs = groupAlarms.Min(x => x.StartTs);
            var lastTs = groupAlarms.Max(x => x.StartTs);
            var maxLevel = groupAlarms.Max(x => x.Level);
            var latestMessage = groupAlarms[^1].Message ?? "";
            var mappedPriority = request.Priority ?? maxLevel switch
            {
                AlarmLevel.Critical => WorkOrderPriority.High,
                AlarmLevel.Warning => WorkOrderPriority.Normal,
                _ => WorkOrderPriority.Low
            };
            var candidate = await db.AlarmWorkOrderCandidates.FirstOrDefaultAsync(x =>
                x.DeviceId == group.Key.DeviceId && x.FaultCode == group.Key.FaultCode &&
                x.Status == AlarmWorkOrderCandidateStatus.Pending, ct);
            JsonElement? before = candidate is null ? null : EndpointHelpers.JsonCopy(candidate);
            if (candidate is null)
            {
                var title = request.Title?.Trim();
                if (string.IsNullOrEmpty(title))
                    title = string.IsNullOrWhiteSpace(latestMessage)
                        ? $"报警转工单：{group.Key.FaultCode}"
                        : $"{group.Key.FaultCode} · {latestMessage}";
                if (title.Length > 200) title = title[..200];
                var description = request.Description?.Trim();
                if (string.IsNullOrEmpty(description))
                    description = $"故障码 {group.Key.FaultCode}；合并报警 {groupIds.Count} 次；最近报警：{latestMessage}";
                if (description.Length > 2000) description = description[..2000];
                candidate = new AlarmWorkOrderCandidate
                {
                    DeviceId = group.Key.DeviceId, AssetId = requestedAsset?.Id, AreaId = areaId,
                    FaultCode = group.Key.FaultCode, Title = title, Description = description,
                    Message = latestMessage.Length > 500 ? latestMessage[..500] : latestMessage,
                    Priority = mappedPriority, AlarmCount = groupIds.Count,
                    AlarmEventIdsJson = JsonSerializer.Serialize(groupIds),
                    FirstAlarmTs = firstTs, LastAlarmTs = lastTs, MaxAlarmLevel = maxLevel,
                    Status = AlarmWorkOrderCandidateStatus.Pending,
                    CreatedTs = now, UpdatedTs = now, UpdatedBy = user
                };
                db.AlarmWorkOrderCandidates.Add(candidate);
                created++;
            }
            else
            {
                var existingIds = ParseAlarmIds(candidate.AlarmEventIdsJson);
                var union = existingIds.Concat(groupIds).Distinct().OrderBy(x => x).ToList();
                candidate.AlarmEventIdsJson = JsonSerializer.Serialize(union);
                candidate.AlarmCount = union.Count;
                candidate.FirstAlarmTs = candidate.FirstAlarmTs == 0 ? firstTs : Math.Min(candidate.FirstAlarmTs, firstTs);
                candidate.LastAlarmTs = Math.Max(candidate.LastAlarmTs, lastTs);
                candidate.MaxAlarmLevel = (AlarmLevel)Math.Max((int)candidate.MaxAlarmLevel, (int)maxLevel);
                if (!string.IsNullOrWhiteSpace(latestMessage))
                    candidate.Message = latestMessage.Length > 500 ? latestMessage[..500] : latestMessage;
                if (request.Priority is WorkOrderPriority explicitPriority)
                    candidate.Priority = explicitPriority;
                else
                    candidate.Priority = (WorkOrderPriority)Math.Max((int)candidate.Priority, (int)mappedPriority);
                if (!string.IsNullOrWhiteSpace(request.Title))
                    candidate.Title = request.Title.Trim().Length > 200 ? request.Title.Trim()[..200] : request.Title.Trim();
                if (!string.IsNullOrWhiteSpace(request.Description))
                    candidate.Description = request.Description.Trim().Length > 2000 ? request.Description.Trim()[..2000] : request.Description.Trim();
                if (candidate.AssetId is null && requestedAsset is not null) candidate.AssetId = requestedAsset.Id;
                candidate.UpdatedTs = now; candidate.UpdatedBy = user;
                merged++;
            }
            await db.SaveChangesAsync(ct);
            using (AuditContext.Suppress())
            {
                Audit.Enqueue(db, http, $"报警工单候选合并：{candidate.FaultCode}（报警 {candidate.AlarmCount} 次）",
                    "AlarmWorkOrderCandidate", candidate.Id, before, candidate);
                await db.SaveChangesAsync(ct);
            }
            views.Add(CandidateView(candidate));
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new AlarmWorkOrderCandidateBatchResult(views, created, merged));
    }

    public static async Task<IResult> ListCandidatesAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        AlarmWorkOrderCandidateStatus? status, int? deviceId, string? faultCode, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.AlarmWorkOrderCandidates.AsNoTracking();
        if (status is AlarmWorkOrderCandidateStatus value) query = query.Where(x => x.Status == value);
        if (deviceId is int device) query = query.Where(x => x.DeviceId == device);
        if (!string.IsNullOrWhiteSpace(faultCode))
        {
            var code = faultCode.Trim();
            query = query.Where(x => x.FaultCode == code);
        }
        if (access.AreasWith(Permission.View) is { } areas)
        {
            var allowed = areas.ToHashSet();
            query = query.Where(x => allowed.Contains(x.AreaId));
        }
        var rows = await query.OrderByDescending(x => x.UpdatedTs).ThenByDescending(x => x.Id).Take(200).ToListAsync(ct);
        return Results.Ok(rows.Select(CandidateView).ToList());
    }

    public static async Task<IResult> ConvertCandidateAsync(
        HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        await using var tx = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var candidate = await db.AlarmWorkOrderCandidates.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (candidate is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, candidate.AreaId, Permission.Control, $"报警候选转工单 #{id}") is { } denied)
            return denied;
        if (candidate.Status == AlarmWorkOrderCandidateStatus.Converted && candidate.WorkOrderId is int convertedId)
        {
            await tx.CommitAsync(ct);
            return Results.Ok(new AlarmWorkOrderCandidateConvertResult(candidate.Id, convertedId, true));
        }
        if (candidate.Status == AlarmWorkOrderCandidateStatus.Dismissed)
            return EndpointHelpers.BadRequest("已忽略的报警候选不能转工单");
        Asset? asset = null;
        if (candidate.AssetId is int assetId)
            asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assetId, ct);
        if (asset is null && candidate.DeviceId is int deviceId)
            asset = await db.Assets.AsNoTracking().Where(x => x.DeviceId == deviceId).OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var now = ScadaTime.NowMs();
        var user = http.User.GetUserName();
        var order = new MaintenanceWorkOrder
        {
            Number = AssetValidation.NewWorkOrderNumber(now), Title = candidate.Title,
            AssetId = asset?.Id ?? candidate.AssetId, DeviceId = candidate.DeviceId ?? asset?.DeviceId,
            AreaId = candidate.AreaId, Type = WorkOrderType.Corrective, Priority = candidate.Priority,
            Status = WorkOrderStatus.Open, Description = candidate.Description, FaultCode = candidate.FaultCode,
            Assignee = "", Reporter = "报警候选",
            CreatedTs = now, UpdatedTs = now, UpdatedBy = user
        };
        var error = AssetValidation.WorkOrder(order);
        if (error is not null) return EndpointHelpers.BadRequest(error);
        db.MaintenanceWorkOrders.Add(order);
        await db.SaveChangesAsync(ct);
        candidate.Status = AlarmWorkOrderCandidateStatus.Converted;
        candidate.WorkOrderId = order.Id;
        candidate.UpdatedTs = now; candidate.UpdatedBy = user;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new AlarmWorkOrderCandidateConvertResult(candidate.Id, order.Id, false));
    }

    public static async Task<IResult> DismissCandidateAsync(
        HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        await using var tx = await InventoryApplicationService.BeginWriteScopeAsync(db, ct);
        var candidate = await db.AlarmWorkOrderCandidates.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (candidate is null) return Results.NotFound();
        if (await EndpointHelpers.RequireAreaAsync(http, candidate.AreaId, Permission.Control, $"忽略报警候选 #{id}") is { } denied)
            return denied;
        if (candidate.Status == AlarmWorkOrderCandidateStatus.Converted)
            return EndpointHelpers.BadRequest("已转工单的报警候选不能忽略");
        candidate.Status = AlarmWorkOrderCandidateStatus.Dismissed;
        candidate.UpdatedTs = ScadaTime.NowMs(); candidate.UpdatedBy = http.User.GetUserName();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
        await tx.CommitAsync(ct);
        return Results.Ok(CandidateView(candidate));
    }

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

    private static List<int> ParseAlarmIds(string json)
    {
        try { return JsonSerializer.Deserialize<List<int>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static AlarmWorkOrderCandidateView CandidateView(AlarmWorkOrderCandidate x) => new(
        x.Id, x.DeviceId, x.AssetId, x.AreaId, x.FaultCode, x.Title, x.Description, x.Message,
        x.Priority, x.AlarmCount, ParseAlarmIds(x.AlarmEventIdsJson), x.FirstAlarmTs, x.LastAlarmTs,
        x.MaxAlarmLevel, x.Status, x.WorkOrderId, x.CreatedTs, x.UpdatedTs);
}
