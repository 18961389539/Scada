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
        if (local is null && gatewayRow is null && approval is null) return null;

        var admin = access.HasGlobal(Permission.Configure);
        if (!admin && !CanSee(access, local, gatewayRow, approval)) return null;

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
                result, approvalInfo, feedback, manual, manual ? ManualCheckMessage : null);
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
                result, approvalInfo, feedback, manual, manual ? ManualCheckMessage : null);
        }

        var request = approval!;
        var requestType = request.Text is not null ? CommandPayloadTypes.Text : CommandPayloadTypes.Number;
        return new CommandTrackingStatus(
            request.Id, "Approval", requestType, null, null, request.TagId,
            requestType == CommandPayloadTypes.Text ? null : request.Value,
            requestType == CommandPayloadTypes.Text ? request.Text : null,
            EffectiveApprovalStatus(request, now), request.RequestedTs, request.ExpiresTs, request.DecidedTs,
            null, approvalInfo, feedback, false, null);
    }

    private static bool CanSee(AccessContext access, LocalControlCommand? local, GatewayControlCommand? gateway, ControlRequest? approval)
    {
        if (access.UserId is not int userId) return false;
        var owners = new List<int>();
        if (local?.UserId is int localUser) owners.Add(localUser);
        if (gateway is { UserId: not 0 }) owners.Add(gateway.UserId);
        if (approval is not null)
        {
            owners.Add(approval.RequestedByUserId);
            if (approval.DecidedByUserId is int decidedBy) owners.Add(decidedBy);
        }
        if (!owners.Contains(userId)) return false;
        var tagId = local?.TagId ?? gateway?.TagId ?? approval?.TagId;
        if (tagId is int tag && !access.CanTag(Permission.View, tag) && !access.CanTag(Permission.Control, tag)) return false;
        return true;
    }

    private static CommandApprovalInfo ApprovalInfo(ControlRequest request, long now) =>
        new(request.Id, request.Kind, EffectiveApprovalStatus(request, now), request.TagId, request.Value, request.Text,
            request.RequestedBy, request.RequestedByUserId, request.RequestedTs, request.ExpiresTs,
            request.DecidedBy, request.DecidedByUserId, request.DecidedTs, request.Comment, request.ResultMessage);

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

    private static GatewayCommandStatus FallbackStatus(GatewayControlCommand row)
    {
        GatewayCommandResult? result = null;
        if (!string.IsNullOrWhiteSpace(row.ResultJson))
        {
            try { result = JsonSerializer.Deserialize<GatewayCommandResult>(row.ResultJson, GatewayProtocol.Json); }
            catch (JsonException) { result = null; }
        }
        return new(row.Id, row.GatewayId, row.DeviceId, row.TagId, row.Value, row.State, row.CreatedTs, row.ExpiresTs, result, row.CompletedTs);
    }
}
