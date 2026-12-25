using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Services;

// 控制命令查询、网关轮询报价与状态机/过期收口辅助；提交、授权和回执留在 GatewayCenterCommands.cs。
public sealed partial class GatewayCenterService
{
    public async Task<GatewayCommandStatus?> CommandStatusAsync(Guid id, int? userId, bool admin, CancellationToken ct)
    {
        // 快路径：已出结果或仍在有效期内的命令只读返回。WAL 下读不阻塞写入，
        // 不必为每 50ms 一次的等待轮询抢采集/心跳共用的全局锁、再开一个写事务。
        if (await CommandStatusFastAsync(id, userId, admin, ct) is { } fast) return fast;

        await _mutations.WaitAsync(ct);
        try
        {
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var command = await runtime.GatewayCommands.FindAsync([id], ct);
            if (command is null || !admin && command.UserId != userId) return null;
            await using var db = await OpenAsync(ct);
            var gateway = await db.Gateways.SingleAsync(x => x.Id == command.GatewayId, ct); Expire(command, gateway);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); return Status(command);
        }
        finally { _mutations.Release(); }
    }

    private async Task<GatewayCommandStatus?> CommandStatusFastAsync(Guid id, int? userId, bool admin, CancellationToken ct)
    {
        await using var runtime = await OpenRuntimeAsync(ct);
        var command = await runtime.GatewayCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (command is null || !admin && command.UserId != userId) return null;
        if (command.ResultJson is not null) return Status(command);

        await using var db = await OpenAsync(ct);
        var gateway = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.GatewayId, ct);
        // 与 Expire 的"仍然有效"判定逐项一致；不满足时交给慢路径落状态（过期/会话结束/结果未知）。
        if (gateway is not null && command.ExpiresTs > Now && gateway.Enabled && gateway.LeaseUntilTs > Now
            && gateway.SessionId == command.SessionId && gateway.ActiveStreamId == command.StreamId)
            return Status(command);
        return null;
    }

    public async Task<GatewayCommandOffers> CommandOffersAsync(GatewayCaller caller, Guid sessionId, CancellationToken ct)
    {
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.command.offer", ActivityKind.Internal);
        activity?.SetTag("scada.gateway_id", caller.Id);
        // 快路径：没有未完成命令时（网关每 250ms 轮询一次的常态）只做会话校验并直接返回，
        // 不进入与心跳/采集共用的全局锁。有待处理命令才走下面的预留/过期逻辑。
        await using (var probe = await OpenRuntimeAsync(ct))
        {
            if (!await probe.GatewayCommands.AsNoTracking().AnyAsync(x => x.GatewayId == caller.Id && x.ResultJson == null, ct))
            {
                await using var db = await OpenAsync(ct);
                await SessionAsync(db, caller, sessionId, ct);
                return new GatewayCommandOffers(Now, []);
            }
        }

        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var pending = await runtime.GatewayCommands.Where(x => x.GatewayId == caller.Id && x.ResultJson == null).OrderBy(x => x.CreatedTs).ToListAsync(ct);
            GatewayCommand? offer = null;
            var holding = false;
            foreach (var command in pending)
            {
                Expire(command, gateway);
                if (command.ResultJson is not null) continue;
                var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == command.DeviceId, ct);
                var revision = (await BuildConfigurationAsync(db, caller.Id, ct, recordRevision: false)).Revision;
                if (device is null || !Ready(gateway, device, revision) || command.Revision != revision)
                {
                    var pathChanged = device is not null && _paths.Resolve(device).GatewayId != command.GatewayId;
                    var authorized = GatewayCommandStateMachine.Parse(command.State) == GatewayCommandState.Authorized;
                    TryFinish(command, pathChanged ? GatewayCommandEvent.PathChange : GatewayCommandEvent.Expire,
                        pathChanged ? PathChangeResult(command)
                        : authorized
                            ? new(GatewayCommandOutcome.Unknown, "命令已失去在线、配置、权限或期限条件，不再授权执行")
                            : new(GatewayCommandOutcome.NotSent, "设备或配置已变化，命令未下发"),
                        pathChanged
                            ? authorized ? "gateway.command.execution_unknown" : "gateway.command.not_sent"
                            : authorized ? "gateway.command.execution_unknown" : "gateway.command.not_ready");
                    continue;
                }
                if (command.State is "Reserved" or "Authorized") { holding = true; continue; }
                if (holding || offer is not null) continue;
                var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
                if (command.Text is not null && !caps.Contains(GatewayProtocol.TextWriteCapability))
                { TryFinish(command, GatewayCommandEvent.CompleteNotSent, new(GatewayCommandOutcome.NotSent, "此网关版本尚未支持字符串写入"), "gateway.command.text_unsupported"); continue; }
                var guardRequest = new ControlExecutionRequest(
                    command.Id, string.IsNullOrWhiteSpace(command.IdempotencyKey) ? command.Id.ToString("D") : command.IdempotencyKey,
                    command.UserId == 0 ? null : command.UserId, command.UserName, command.DeviceId, command.TagId,
                    command.Value, command.Text, command.RequestedAt > 0 ? command.RequestedAt : command.CreatedTs,
                    command.ExpiresTs, command.ExpectedDeviceState, command.InterlockSnapshot, Service: command.UserId == 0);
                var guardDecision = await _controlGuard.ValidateForExecutionAsync(guardRequest, db, runtime, ct);
                if (!guardDecision.Allowed)
                {
                    TryFinish(command, GatewayCommandEvent.CompleteNotSent,
                        new(GatewayCommandOutcome.NotSent, guardDecision.Message ?? "执行前校验未通过，命令未下发"),
                        guardDecision.ResultCode);
                    continue;
                }
                var reserve = GatewayCommandStateMachine.Decide(GatewayCommandStateMachine.Parse(command.State), GatewayCommandEvent.Reserve);
                if (!reserve.Allowed) { command.ErrorCode = reserve.Reject?.Code; continue; }
                command.ExpiresTs = Now + _settings.CommandTimeoutMs;
                command.State = GatewayCommandStateMachine.ToStateString(reserve.To);
                command.CorrelationId ??= CorrelationContext.Current;
                if (command.CorrelationId is not null) activity?.SetTag("scada.correlation_id", command.CorrelationId);
                offer = Wire(command); holding = true;
                activity?.SetTag("scada.command_id", command.Id.ToString("D"));
            }
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); return new(Now, offer is null ? [] : [offer]);
        }
        finally { _mutations.Release(); }
    }

    private bool Ready(AcquisitionGateway gateway, Device device, string revision) => gateway.Enabled && gateway.SessionId is not null && gateway.LeaseUntilTs > Now
        && gateway.LastSeenTs >= Now - 10000 && gateway.AppliedRevision == revision && _paths.Resolve(device).GatewayId == gateway.Id && device.Enabled
        && _deviceHealth.TryGetValue(device.Id, out var status) && status.GatewayId == gateway.Id && status.SessionId == gateway.SessionId
        && status.ObservedRevision == revision && status.Online && Fresh(status.ReceivedTs, Now, _settings.LeaseSeconds * 1000L)
        && status.ObservedTs <= Now + 1000 && Fresh(status.LastPollTs, Now, SampleFreshness(device));
    // 排队不消耗执行时限。执行时限从预留（即将授权）起算，默认能覆盖该网关队列里其余命令的等待。
    private long QueueHoldMs() => (long)Math.Max(_settings.CommandTimeoutMs, 1) * 100 + 60_000;

    private void Expire(GatewayControlCommand command, AcquisitionGateway gateway)
    {
        if (command.ResultJson is not null) return;
        if (command.ExpiresTs > Now && gateway.Enabled && gateway.LeaseUntilTs > Now && gateway.SessionId == command.SessionId && gateway.ActiveStreamId == command.StreamId) return;
        var authorized = GatewayCommandStateMachine.Parse(command.State) == GatewayCommandState.Authorized;
        TryFinish(command, GatewayCommandEvent.Expire,
            new(authorized ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent,
                authorized ? "执行授权已发出但未收到回执，结果未知；不会自动重发" : "命令已过期或原会话已结束，未下发"),
            authorized ? "gateway.command.execution_unknown" : "gateway.command.expired_not_sent");
    }
    private bool TryFinish(GatewayControlCommand command, GatewayCommandEvent evt, GatewayCommandResult result, string? errorCode = null)
    {
        var decision = GatewayCommandStateMachine.Decide(GatewayCommandStateMachine.Parse(command.State), evt);
        if (!decision.Allowed)
        {
            command.ErrorCode = decision.Reject?.Code ?? command.ErrorCode;
            return false;
        }
        command.State = GatewayCommandStateMachine.ToStateString(decision.To);
        command.ResultJson = JsonSerializer.Serialize(result, GatewayProtocol.Json);
        command.CompletedTs = Now;
        command.ErrorCode = errorCode ?? result.Outcome switch
        {
            GatewayCommandOutcome.NotSent => "gateway.command.not_sent",
            GatewayCommandOutcome.Unknown => "gateway.command.execution_unknown",
            GatewayCommandOutcome.Failed => "gateway.command.failed",
            _ => null
        };
        command.ResultCode = command.ErrorCode;
        if (result.Outcome != GatewayCommandOutcome.NotSent) command.ExecutedAt ??= Now;
        command.CorrelationId ??= CorrelationContext.Current;
        return true;
    }
    private static GatewayCommand Wire(GatewayControlCommand command) =>
        new(command.Id, command.DeviceId, command.TagId, command.Value, command.Revision, command.CreatedTs, command.ExpiresTs, command.Text, command.CorrelationId);
    private static bool AcceptsCommand(Tag tag, double value, string? text, IReadOnlyList<string> capabilities)
    {
        if (text is null) return CommandValuePolicy.TryGetRawValue(tag, value, out _, out _);
        if (!capabilities.Contains(GatewayProtocol.TextWriteCapability) || tag.DataType != TagDataType.String || tag.TextLength <= 0) return false;
        var bytes = Encoding.UTF8.GetByteCount(text);
        return bytes > 0 && bytes <= tag.TextLength;
    }
    private static GatewayCommandStatus Status(GatewayControlCommand command) => new(command.Id, command.GatewayId, command.DeviceId, command.TagId, command.Value, command.State,
        command.CreatedTs, command.ExpiresTs, command.ResultJson is null ? null : JsonSerializer.Deserialize<GatewayCommandResult>(command.ResultJson, GatewayProtocol.Json),
        command.CompletedTs, command.ErrorCode, command.CorrelationId);
}
