using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>
/// 命令追踪统一查询：按同一命令编号汇总本机命令账本、网关命令表、双人复核记录与最终操作反馈。
/// 权限保留原规则：管理员可查；其他用户必须是命令操作者/复核人且对目标测点仍有查看或控制权限。
/// 本机与网关结果未知时返回明确提示，转人工核对现场状态，不自动重发。
/// </summary>
public sealed class CommandTrackingService(IDbContextFactory<RuntimeDbContext> runtimeFactory, GatewayCenterService gateways)
{
    public const string ManualCheckMessage = "结果未知，请人工核对现场状态后再决定是否重新下发；系统不会自动重发";
    private static readonly JsonSerializerOptions LocalJson = new(JsonSerializerDefaults.Web);

    public async Task<CommandTrackingStatus?> GetAsync(Guid id, AccessContext access, CancellationToken ct = default)
    {
        if (id == Guid.Empty) return null;
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var local = await runtime.LocalControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        var gatewayRow = await runtime.GatewayCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        var approval = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        var central = await runtime.ControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (local is null && gatewayRow is null && approval is null && central is null) return null;

        var admin = access.HasGlobal(Permission.Configure);
        if (!admin && !CanSee(access, local, gatewayRow, approval, central)) return null;

        GatewayCommandStatus? gateway = null;
        if (gatewayRow is not null)
            gateway = await gateways.CommandStatusAsync(id, admin ? null : gatewayRow.UserId, admin, ct) ?? FallbackStatus(gatewayRow);

        var now = ScadaTime.NowMs();
        var key = id.ToString("D");
        var feedback = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.CommandId == key || (x.TargetType == "LocalControlCommand" && x.TargetId == key))
            .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
            .Take(10)
            .Select(x => new CommandFeedbackEntry(x.Ts, x.UserName, x.Action, x.Result))
            .ToListAsync(ct);
        var approvalInfo = approval is null ? null : ApprovalInfo(approval, now);

        if (gateway is not null)
        {
            var payloadType = !string.IsNullOrEmpty(gatewayRow?.Text) ? CommandPayloadTypes.Text : CommandPayloadTypes.Number;
            var result = gateway.Result;
            var manual = result?.Outcome == GatewayCommandOutcome.Unknown
                || (result is null && string.Equals(gateway.State, "Unknown", StringComparison.OrdinalIgnoreCase));
            return new CommandTrackingStatus(
                gateway.Id, "Gateway", payloadType, gateway.GatewayId, gateway.DeviceId, gateway.TagId,
                payloadType == CommandPayloadTypes.Text ? null : gateway.Value,
                payloadType == CommandPayloadTypes.Text ? gatewayRow?.Text : null,
                gateway.State, gateway.CreatedTs, gateway.ExpiresTs, gateway.CompletedTs,
                result, approvalInfo, feedback, manual, manual ? ManualCheckMessage : null,
                gateway.ErrorCode, gateway.CorrelationId,
                gatewayRow?.ResultCode ?? central?.ResultCode ?? gateway.ErrorCode, gatewayRow?.ExecutedAt ?? central?.ExecutedAt);
        }

        if (local is not null)
        {
            var payloadType = CommandPayloadTypes.Normalize(local.PayloadType);
            var result = DeserializeLocal(local.ResultJson);
            var manual = result?.Outcome == GatewayCommandOutcome.Unknown
                || (result is null && string.Equals(local.State, "Unknown", StringComparison.OrdinalIgnoreCase));
            return new CommandTrackingStatus(
                local.Id, "Local", payloadType, null, local.DeviceId, local.TagId,
                payloadType == CommandPayloadTypes.Text ? null : local.Value,
                payloadType == CommandPayloadTypes.Text ? local.Text : null,
                local.State, local.CreatedTs, null, local.CompletedTs,
                result, approvalInfo, feedback, manual, manual ? ManualCheckMessage : null,
                local.ErrorCode, local.CorrelationId,
                local.ResultCode ?? central?.ResultCode ?? local.ErrorCode, local.ExecutedAt ?? central?.ExecutedAt);
        }

        if (approval is not null)
        {
            var request = approval;
            var requestType = request.Text is not null ? CommandPayloadTypes.Text : CommandPayloadTypes.Number;
            return new CommandTrackingStatus(
                request.Id, "Approval", requestType, null, null, request.TagId,
                requestType == CommandPayloadTypes.Text ? null : request.Value,
                requestType == CommandPayloadTypes.Text ? request.Text : null,
                EffectiveApprovalStatus(request, now), request.RequestedTs, request.ExpiresTs, request.DecidedTs,
                null, approvalInfo, feedback, false, null, request.ErrorCode, request.CorrelationId,
                request.ErrorCode, request.DecidedTs);
        }

        var row = central!;
        var centralType = CommandPayloadTypes.Normalize(row.PayloadType);
        var centralResult = DeserializeCentral(row.ResultJson);
        var centralManual = centralResult?.Outcome == GatewayCommandOutcome.Unknown
            || row.Status == Scada.Core.Entities.ControlCommandStatus.Unknown;
        return new CommandTrackingStatus(
            row.Id, "Control", centralType, null, row.DeviceId, row.TagId,
            centralType == CommandPayloadTypes.Text ? null : row.RequestedValue,
            centralType == CommandPayloadTypes.Text ? row.RequestedText : null,
            row.Status.ToString(), row.RequestedAt, row.ExpireAt, row.CompletedAt,
            centralResult, null, feedback, centralManual, centralManual ? ManualCheckMessage : null,
            row.ResultCode, row.CorrelationId, row.ResultCode, row.ExecutedAt);
    }

    public async Task<CommandTraceStatus?> TraceAsync(string correlationId, AccessContext access, CancellationToken ct = default)
    {
        var key = correlationId?.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > CorrelationContext.MaxLength) return null;
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var locals = await runtime.LocalControlCommands.AsNoTracking().Where(x => x.CorrelationId == key).OrderBy(x => x.CreatedTs).ToListAsync(ct);
        var gateways = await runtime.GatewayCommands.AsNoTracking().Where(x => x.CorrelationId == key).OrderBy(x => x.CreatedTs).ToListAsync(ct);
        var centrals = await runtime.ControlCommands.AsNoTracking().Where(x => x.CorrelationId == key).OrderBy(x => x.RequestedAt).ToListAsync(ct);
        var approvals = await runtime.ControlRequests.AsNoTracking().Where(x => x.CorrelationId == key).OrderBy(x => x.RequestedTs).ToListAsync(ct);
        var runs = await runtime.ControlSequenceRuns.AsNoTracking().Where(x => x.CorrelationId == key).OrderBy(x => x.StartedTs).ToListAsync(ct);

        var admin = access.HasGlobal(Permission.Configure);
        var userId = access.UserId;
        bool CanTag(int? tagId) => admin || (tagId is int id && (access.CanTag(Permission.View, id) || access.CanTag(Permission.Control, id)));
        bool CanArea(int areaId) => admin || access.Has(Permission.View, areaId) || access.Has(Permission.Control, areaId);

        var visibleLocals = admin ? locals
            : locals.Where(x => userId is int uid && x.UserId == uid && CanTag(x.TagId)).ToList();
        var visibleGateways = admin ? gateways
            : gateways.Where(x => userId is int uid && x.UserId == uid && CanTag(x.TagId)).ToList();
        var visibleApprovals = admin ? approvals
            : approvals.Where(x => userId is int uid && (x.RequestedByUserId == uid || x.DecidedByUserId == uid) && CanTag(x.TagId)).ToList();
        var visibleCentrals = admin ? centrals
            : centrals.Where(x => userId is int uid && x.UserId == uid && CanTag(x.TagId)).ToList();
        var visibleRuns = admin ? runs
            : runs.Where(x => userId is int uid && x.StartedByUserId == uid && CanArea(x.AreaId)).ToList();

        var allowedIds = visibleLocals.Select(x => x.Id.ToString("D"))
            .Concat(visibleGateways.Select(x => x.Id.ToString("D")))
            .Concat(visibleApprovals.Select(x => x.Id.ToString("D")))
            .Concat(visibleCentrals.Select(x => x.Id.ToString("D")))
            .ToHashSet(StringComparer.Ordinal);
        var logs = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.CorrelationId == key)
            .OrderBy(x => x.Ts).ThenBy(x => x.Id)
            .Take(500)
            .ToListAsync(ct);
        var visibleLogs = admin ? logs : logs.Where(x =>
            (userId is int uid && x.UserId == uid)
            || (x.CommandId is not null && allowedIds.Contains(x.CommandId))
            || (x.TargetId is not null && allowedIds.Contains(x.TargetId))).ToList();
        if (!admin && visibleLocals.Count == 0 && visibleGateways.Count == 0 && visibleApprovals.Count == 0 && visibleCentrals.Count == 0
            && visibleRuns.Count == 0 && visibleLogs.Count == 0)
            return null;
        var activities = await runtime.AlarmActivities.AsNoTracking()
            .Where(x => x.CorrelationId == key)
            .OrderBy(x => x.Ts).ThenBy(x => x.Id)
            .Take(200)
            .ToListAsync(ct);
        var names = visibleLocals.Select(x => x.UserName)
            .Concat(visibleGateways.Select(x => x.UserName))
            .Concat(visibleApprovals.Select(x => x.RequestedBy))
            .Concat(visibleApprovals.Where(x => x.DecidedBy is not null).Select(x => x.DecidedBy!))
            .Concat(visibleCentrals.Select(x => x.UserName))
            .Concat(visibleRuns.Select(x => x.StartedBy))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        var visibleActivities = admin ? activities
            : activities.Where(x => string.IsNullOrWhiteSpace(x.User) || names.Contains(x.User)).ToList();

        var commands = visibleLocals.Select(x => new CommandTraceCommand(
                x.Id, "Local", null, x.DeviceId, x.TagId,
                CommandPayloadTypes.Normalize(x.PayloadType) == CommandPayloadTypes.Text ? null : x.Value,
                CommandPayloadTypes.Normalize(x.PayloadType) == CommandPayloadTypes.Text ? x.Text : null,
                x.State, DeserializeLocal(x.ResultJson), x.ErrorCode, x.CorrelationId, x.CreatedTs, x.CompletedTs,
                x.ResultCode ?? x.ErrorCode, x.ExecutedAt))
            .Concat(visibleGateways.Select(x => new CommandTraceCommand(
                x.Id, "Gateway", x.GatewayId, x.DeviceId, x.TagId, x.Text is null ? x.Value : null, x.Text,
                x.State, DeserializeGateway(x.ResultJson), x.ErrorCode, x.CorrelationId, x.CreatedTs, x.CompletedTs,
                x.ResultCode ?? x.ErrorCode, x.ExecutedAt)))
            .Concat(visibleCentrals
                .Where(c => !visibleLocals.Any(l => l.Id == c.Id) && !visibleGateways.Any(g => g.Id == c.Id))
                .Select(x => new CommandTraceCommand(
                    x.Id, "Control", null, x.DeviceId, x.TagId,
                    CommandPayloadTypes.Normalize(x.PayloadType) == CommandPayloadTypes.Text ? null : x.RequestedValue,
                    CommandPayloadTypes.Normalize(x.PayloadType) == CommandPayloadTypes.Text ? x.RequestedText : null,
                    x.Status.ToString(), DeserializeCentral(x.ResultJson), x.ResultCode, x.CorrelationId,
                    x.RequestedAt, x.CompletedAt, x.ResultCode, x.ExecutedAt)))
            .OrderBy(x => x.CreatedTs)
            .ToList();
        var traceApprovals = visibleApprovals.Select(x => new CommandTraceApproval(
            x.Id, x.Kind, EffectiveApprovalStatus(x, ScadaTime.NowMs()), x.TagId, x.SequenceId, x.RunId,
            x.RequestedBy, x.RequestedByUserId, x.DecidedBy, x.DecidedByUserId, x.ResultMessage,
            x.ErrorCode, x.CorrelationId, x.RequestedTs, x.DecidedTs)).ToList();
        var traceRuns = visibleRuns.Select(x => new CommandTraceSequenceRun(
            x.Id, x.SequenceId, x.SequenceName, x.AreaId, x.Status.ToString(), x.Message, x.ErrorCode,
            x.CorrelationId, x.StartedTs, x.EndedTs)).ToList();
        var traceLogs = visibleLogs.Select(x => new CommandTraceAudit(
            x.Id, x.Ts, x.UserId, x.UserName, x.Action, x.Result, x.CommandId, x.EventPhase,
            x.TargetType, x.TargetId, x.CorrelationId)).ToList();
        var traceActivities = visibleActivities.Select(x => new CommandTraceAlarmActivity(
            x.Id, x.Ts, x.AlarmEventId, x.User, x.Action, x.Note, x.CorrelationId)).ToList();
        var manual = commands.Any(x => x.Result?.Outcome == GatewayCommandOutcome.Unknown
            || x.Result is null && string.Equals(x.State, "Unknown", StringComparison.OrdinalIgnoreCase));
        return new CommandTraceStatus(key, commands, traceApprovals, traceRuns, traceLogs, traceActivities,
            manual, manual ? ManualCheckMessage : null);
    }

    private static bool CanSee(AccessContext access, LocalControlCommand? local, GatewayControlCommand? gateway, ControlRequest? approval,
        Scada.Core.Entities.ControlCommand? central = null)
    {
        if (access.UserId is not int userId) return false;
        var owners = new List<int>();
        if (local?.UserId is int localUser) owners.Add(localUser);
        if (gateway is { UserId: not 0 }) owners.Add(gateway.UserId);
        if (central?.UserId is int centralUser) owners.Add(centralUser);
        if (approval is not null)
        {
            owners.Add(approval.RequestedByUserId);
            if (approval.DecidedByUserId is int decidedBy) owners.Add(decidedBy);
        }
        if (!owners.Contains(userId)) return false;
        var tagId = local?.TagId ?? gateway?.TagId ?? approval?.TagId ?? central?.TagId;
        if (tagId is int tag && !access.CanTag(Permission.View, tag) && !access.CanTag(Permission.Control, tag)) return false;
        return true;
    }

    private static CommandApprovalInfo ApprovalInfo(ControlRequest request, long now) =>
        new(request.Id, request.Kind, EffectiveApprovalStatus(request, now), request.TagId, request.Value, request.Text,
            request.RequestedBy, request.RequestedByUserId, request.RequestedTs, request.ExpiresTs,
            request.DecidedBy, request.DecidedByUserId, request.DecidedTs, request.Comment, request.ResultMessage,
            request.ErrorCode, request.CorrelationId);

    private static string EffectiveApprovalStatus(ControlRequest request, long now) =>
        request.Status == ControlRequestStatus.Pending && request.ExpiresTs < now
            ? nameof(ControlRequestStatus.Expired)
            : request.Status.ToString();

    private static GatewayCommandResult? DeserializeLocal(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GatewayCommandResult>(json, LocalJson); }
        catch (JsonException) { return null; }
    }

    private static GatewayCommandResult? DeserializeGateway(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GatewayCommandResult>(json, GatewayProtocol.Json); }
        catch (JsonException) { return null; }
    }

    private static GatewayCommandResult? DeserializeCentral(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GatewayCommandResult>(json, LocalJson); }
        catch (JsonException) { return null; }
    }

    private static GatewayCommandStatus FallbackStatus(GatewayControlCommand row)
    {
        GatewayCommandResult? result = null;
        if (!string.IsNullOrWhiteSpace(row.ResultJson))
        {
            try { result = JsonSerializer.Deserialize<GatewayCommandResult>(row.ResultJson, GatewayProtocol.Json); }
            catch (JsonException) { result = null; }
        }
        return new(row.Id, row.GatewayId, row.DeviceId, row.TagId, row.Value, row.State, row.CreatedTs, row.ExpiresTs, result, row.CompletedTs,
            row.ErrorCode, row.CorrelationId);
    }
}
