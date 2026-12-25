using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Scada.Server.Services;

public sealed partial class GatewayCenterService
{
    public Task<CommandExecutionResult> ExecuteCommandAsync(int deviceId, int tagId, double value, CollectorCommandContext actor, CancellationToken ct) =>
        ExecuteCoreAsync(deviceId, tagId, value, actor, null, ct);

    public Task<CommandExecutionResult> ExecuteTextCommandAsync(int deviceId, int tagId, string text, CollectorCommandContext actor, CancellationToken ct) =>
        ExecuteCoreAsync(deviceId, tagId, 0, actor, text, ct);

    private async Task<CommandExecutionResult> ExecuteCoreAsync(int deviceId, int tagId, double value, CollectorCommandContext actor, string? text, CancellationToken ct)
    {
        var id = actor.RequestId ?? Guid.NewGuid();
        var owner = actor.Service ? 0 : actor.UserId;
        var requestedAt = Now;
        var idempotencyKey = string.IsNullOrWhiteSpace(actor.IdempotencyKey) ? id.ToString("D") : actor.IdempotencyKey.Trim();
        var expiresAt = actor.ExpireAt is long requestedExpiry && requestedExpiry > 0
            ? Math.Min(requestedExpiry, requestedAt + QueueHoldMs())
            : requestedAt + QueueHoldMs();
        var correlationId = CorrelationContext.Current ?? (actor.RequestId is not null ? id.ToString("D") : CorrelationContext.NewId());
        using var correlationScope = CorrelationContext.With(correlationId);
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.command.dispatch", ActivityKind.Internal);
        activity?.SetTag("scada.command_id", id.ToString("D"));
        activity?.SetTag("scada.device_id", deviceId);
        activity?.SetTag("scada.tag_id", tagId);
        activity?.SetTag("scada.correlation_id", correlationId);
        if (id == Guid.Empty || owner is null || !double.IsFinite(value) || text is { Length: 0 or > 4000 }
            || idempotencyKey.Length > 128)
            return new(false, "命令标识、操作账户或数值无效", Outcome: GatewayCommandOutcome.NotSent,
                ErrorCode: "gateway.command.invalid_request", CorrelationId: correlationId);
        if (expiresAt <= requestedAt)
            return new(false, "命令已过期，未下发", Outcome: GatewayCommandOutcome.NotSent,
                ErrorCode: ControlResultCodes.CommandExpired, CorrelationId: correlationId);
        await _mutations.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await using var db = await OpenAsync(ct);
                    await using var runtime = await OpenRuntimeAsync(ct);
                    // IMMEDIATE 占位：两个服务实例并发提交同一命令编号时，只有一个能写入，另一个等待后读到已有记录。
                    await using var runtimeTx = SqliteTx.BeginImmediate(runtime);
                    await runtime.Database.UseTransactionAsync(runtimeTx, ct);
                    var existing = await runtime.GatewayCommands.FindAsync([id], ct);
                    if (existing is not null)
                    {
                        if (existing.UserId != owner || existing.DeviceId != deviceId || existing.TagId != tagId || existing.Value != value || existing.Text != text
                            || owner == 0 && existing.UserName != actor.UserName)
                            return new(false, "相同命令 ID 的账户或内容不一致，未新增下发", Outcome: GatewayCommandOutcome.NotSent,
                                ErrorCode: "gateway.command.payload_conflict", CorrelationId: correlationId);
                        await runtimeTx.CommitAsync(ct);
                    }
                    else
                    {
                        var byKey = await runtime.GatewayCommands.AsNoTracking().SingleOrDefaultAsync(x =>
                            x.UserId == owner.Value && x.IdempotencyKey == idempotencyKey && x.Id != id, ct);
                        if (byKey is not null)
                        {
                            var same = byKey.DeviceId == deviceId && byKey.TagId == tagId && byKey.Value == value
                                && byKey.Text == text && (owner != 0 || byKey.UserName == actor.UserName);
                            await runtimeTx.CommitAsync(ct);
                            if (!same)
                                return new(false, "相同幂等键的账户或内容不一致，未再次下发",
                                    Outcome: GatewayCommandOutcome.NotSent, CommandId: byKey.Id,
                                    ErrorCode: ControlResultCodes.PayloadConflict, CorrelationId: correlationId);
                            if (byKey.ResultJson is not null)
                            {
                                var stored = JsonSerializer.Deserialize<GatewayCommandResult>(byKey.ResultJson, GatewayProtocol.Json);
                                return new(stored?.Outcome == GatewayCommandOutcome.Confirmed, stored?.Message ?? "回放首次结果",
                                    stored?.ReadBack, stored?.Outcome, byKey.Id, stored?.ReadBackText,
                                    byKey.ErrorCode ?? byKey.ResultCode, byKey.CorrelationId ?? correlationId);
                            }
                            return new(false, "相同幂等键的命令正在执行，未重复下发", Outcome: GatewayCommandOutcome.Unknown,
                                CommandId: byKey.Id, ErrorCode: ControlResultCodes.CommandInProgress,
                                CorrelationId: byKey.CorrelationId ?? correlationId);
                        }
                        await using var tx = await db.Database.BeginTransactionAsync(ct);
                        var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == deviceId, ct);
                        var tag = await db.Tags.SingleOrDefaultAsync(x => x.Id == tagId && x.DeviceId == deviceId, ct);
                        if (device is null || _paths.Resolve(device).GatewayId is not int gatewayId || tag is null || !actor.Service && !await AccessModelProvider.UserHasAsync(db, owner.Value, Scada.Core.Security.Permission.Control, device.AreaId, ct))
                            return new(false, "设备、测点或操作账户无效，命令未下发", Outcome: GatewayCommandOutcome.NotSent,
                                ErrorCode: "gateway.command.invalid_request", CorrelationId: correlationId);
                        var gateway = await db.Gateways.SingleAsync(x => x.Id == gatewayId, ct);
                        var revision = (await BuildConfigurationAsync(db, gatewayId, ct, recordRevision: false)).Revision;
                        var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
                        var textOk = AcceptsCommand(tag, value, text, caps);
                        string? expectedState = string.IsNullOrWhiteSpace(actor.ExpectedDeviceState) ? null : actor.ExpectedDeviceState.Trim();
                        string? interlockSnapshot = actor.InterlockSnapshot;
                        try
                        {
                            var captured = await _controlGuard.CaptureContextAsync(deviceId, tagId, db, runtime, ct);
                            expectedState ??= captured.DeviceState;
                            interlockSnapshot ??= captured.InterlockSnapshot;
                        }
                        catch { /* 捕获失败不阻断提交；真正的最终执行校验仍会强制检查现场状态 */ }
                        var command = new GatewayControlCommand { Id = id, GatewayId = gatewayId, StreamId = gateway.ActiveStreamId ?? Guid.Empty,
                            SessionId = gateway.SessionId ?? Guid.Empty, DeviceId = deviceId, TagId = tagId, Value = value, Text = text, Revision = revision,
                            CreatedTs = requestedAt, RequestedAt = requestedAt, ExpiresTs = expiresAt,
                            UserId = owner.Value, UserName = actor.UserName, IdempotencyKey = idempotencyKey,
                            ExpectedDeviceState = expectedState, InterlockSnapshot = interlockSnapshot,
                            State = GatewayCommandStateMachine.ToStateString(GatewayCommandState.Queued), CorrelationId = correlationId };
                        runtime.GatewayCommands.Add(command);
                        if (!Ready(gateway, device, revision) || !tag.Writable || !textOk)
                        {
                            var unsupported = text is not null && !caps.Contains(GatewayProtocol.TextWriteCapability);
                            TryFinish(command, GatewayCommandEvent.CompleteNotSent,
                                new(GatewayCommandOutcome.NotSent, unsupported ? "此网关版本尚未支持字符串写入" : "网关或设备未在线确认当前配置，命令未下发"),
                                unsupported ? "gateway.command.text_unsupported" : "gateway.command.not_ready");
                        }
                        else if (await runtime.GatewayCommands.CountAsync(x => x.GatewayId == gatewayId && x.ResultJson == null, ct) >= 100)
                            TryFinish(command, GatewayCommandEvent.CompleteNotSent,
                                new(GatewayCommandOutcome.NotSent, "此网关待处理命令已达到限额，命令未下发"), "gateway.command.queue_full");
                        Audit(runtime, owner.Value, actor.UserName, text is null
                            ? $"受理远程命令 {id:D}：测点 #{tagId}，值 {value:R}"
                            : $"受理远程命令 {id:D}：测点 #{tagId}，文本", id.ToString("D"));
                        await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                    }
                    break;
                }
                catch (DbUpdateException) when (attempt < 4)
                {
                    await Task.Delay(25 * (attempt + 1), ct);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < 20)
                {
                    await Task.Delay(25 * Math.Min(attempt + 1, 8), ct);
                }
            }
        }
        finally { _mutations.Release(); }
        try
        {
            while (true)
            {
                var status = await CommandStatusAsync(id, owner, false, ct);
                if (status?.Result is { } result)
                {
                    activity?.SetStatus(result.Outcome == GatewayCommandOutcome.Confirmed ? ActivityStatusCode.Ok : ActivityStatusCode.Error, result.Message);
                    return new(result.Outcome == GatewayCommandOutcome.Confirmed, result.Message, result.ReadBack, result.Outcome, id, result.ReadBackText,
                        status.ErrorCode, status.CorrelationId ?? correlationId);
                }
                await Task.Delay(50, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelCommandAsync(id, owner.Value);
            var status = await CommandStatusAsync(id, owner, false, CancellationToken.None);
            var result = status!.Result!;
            activity?.SetStatus(ActivityStatusCode.Error, result.Message);
            return new(result.Outcome == GatewayCommandOutcome.Confirmed, result.Message, result.ReadBack, result.Outcome, id, result.ReadBackText,
                status.ErrorCode, status.CorrelationId ?? correlationId);
        }
    }

    public async Task<GatewayCommandGrant> AuthorizeCommandAsync(GatewayCaller caller, Guid sessionId, Guid id, CancellationToken ct)
    {
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.command.authorize", ActivityKind.Internal);
        activity?.SetTag("scada.gateway_id", caller.Id);
        activity?.SetTag("scada.command_id", id.ToString("D"));
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var command = await runtime.GatewayCommands.SingleOrDefaultAsync(x => x.Id == id && x.GatewayId == caller.Id, ct)
                ?? throw new GatewayRequestException(404, "命令不存在", "gateway.command.not_found");
            Expire(command, gateway);
            var state = GatewayCommandStateMachine.Parse(command.State);
            if (state is not (GatewayCommandState.Reserved or GatewayCommandState.Authorized))
            {
                var stateDecision = GatewayCommandStateMachine.Decide(state, GatewayCommandEvent.Authorize);
                var code = stateDecision.Reject?.Code ?? (state == GatewayCommandState.Queued ? "gateway.command.not_reserved" : "command_not_executable");
                await runtime.SaveChangesAsync(ct);
                await runtimeTx.CommitAsync(ct);
                throw new GatewayRequestException(409, "命令不可执行", code);
            }
            var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == command.DeviceId, ct);
            var tag = await db.Tags.SingleOrDefaultAsync(x => x.Id == command.TagId && x.DeviceId == command.DeviceId, ct);
            var revision = (await BuildConfigurationAsync(db, caller.Id, ct, recordRevision: false)).Revision;
            var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
            var basicAllowed = command.ResultJson is null && command.SessionId == sessionId
                && device is not null && Ready(gateway, device, revision) && revision == command.Revision
                && tag?.Writable == true && AcceptsCommand(tag, command.Value, command.Text, caps)
                && (command.UserId == 0 || await AccessModelProvider.UserHasAsync(db, command.UserId, Scada.Core.Security.Permission.Control, device.AreaId, ct));
            ControlGuardDecision? guardDecision = null;
            if (basicAllowed)
            {
                var request = new ControlExecutionRequest(
                    command.Id, string.IsNullOrWhiteSpace(command.IdempotencyKey) ? command.Id.ToString("D") : command.IdempotencyKey,
                    command.UserId == 0 ? null : command.UserId, command.UserName, command.DeviceId, command.TagId,
                    command.Value, command.Text, command.RequestedAt > 0 ? command.RequestedAt : command.CreatedTs,
                    command.ExpiresTs, command.ExpectedDeviceState, command.InterlockSnapshot, Service: command.UserId == 0);
                guardDecision = await _controlGuard.ValidateForExecutionAsync(request, db, runtime, ct);
            }
            if (!basicAllowed || guardDecision is { Allowed: false })
            {
                if (command.ResultJson is null)
                {
                    var authorized = state == GatewayCommandState.Authorized;
                    var outcome = authorized ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent;
                    var message = guardDecision is { Allowed: false }
                        ? guardDecision.Message ?? "最终执行校验未通过，不再授权执行"
                        : "命令已失去在线、配置、权限或期限条件，不再授权执行";
                    var code = guardDecision is { Allowed: false }
                        ? guardDecision.ResultCode
                        : authorized ? "gateway.command.execution_unknown" : "gateway.command.not_ready";
                    TryFinish(command, authorized ? GatewayCommandEvent.Expire : GatewayCommandEvent.CompleteNotSent,
                        new(outcome, message), code);
                }
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); throw new GatewayRequestException(409, "命令不可执行", "command_not_executable");
            }
            var authorizeEvent = state == GatewayCommandState.Authorized ? GatewayCommandEvent.DuplicateAuthorize : GatewayCommandEvent.Authorize;
            var decision = GatewayCommandStateMachine.Decide(state, authorizeEvent);
            if (!decision.Allowed) throw new GatewayRequestException(409, "命令不可执行", decision.Reject?.Code ?? "command_not_executable");
            if (state == GatewayCommandState.Reserved)
            {
                var token = NewToken(); command.ExecutionTokenHash = TokenHash(token); command.ProtectedExecutionToken = _credentials.Protect(token);
            }
            command.State = GatewayCommandStateMachine.ToStateString(decision.To);
            command.ExecutedAt ??= Now;
            command.CorrelationId ??= CorrelationContext.Current;
            if (command.CorrelationId is not null) activity?.SetTag("scada.correlation_id", command.CorrelationId);
            var grant = new GatewayCommandGrant(id, sessionId, revision, _credentials.Unprotect(command.ProtectedExecutionToken!), Now, command.ExpiresTs);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); return grant;
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayCommandReceiptAcknowledgement> ReceiveCommandResultAsync(GatewayCaller caller, Guid sessionId, GatewayCommandReceipt receipt, CancellationToken ct)
    {
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.command.receipt", ActivityKind.Internal);
        activity?.SetTag("scada.gateway_id", caller.Id);
        activity?.SetTag("scada.command_id", receipt.CommandId.ToString("D"));
        if (receipt.CommandId == Guid.Empty || receipt.StreamId == Guid.Empty || receipt.Result is null || !Enum.IsDefined(receipt.Result.Outcome)
            || string.IsNullOrWhiteSpace(receipt.Result.Message) || receipt.Result.Message.Length > 2000 || receipt.ExecutionToken?.Length > 256
            || receipt.Result.ReadBack is double value && !double.IsFinite(value)
            || receipt.Result.ReadBackText is { Length: > 4000 }) throw new GatewayRequestException(400, "命令回执无效", "gateway.receipt.invalid");
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var command = await runtime.GatewayCommands.SingleOrDefaultAsync(x => x.Id == receipt.CommandId && x.GatewayId == caller.Id, ct)
                ?? throw new GatewayRequestException(404, "命令不存在", "gateway.command.not_found");
            if (receipt.Result.Outcome == GatewayCommandOutcome.Confirmed
                && (command.Text is null ? receipt.Result.ReadBack is null : string.IsNullOrEmpty(receipt.Result.ReadBackText)))
                throw new GatewayRequestException(400, "命令回执无效", "gateway.receipt.invalid");
            if (command.StreamId != receipt.StreamId || gateway.ActiveStreamId != receipt.StreamId)
                throw new GatewayRequestException(403, "回执不属于当前安装数据流", "gateway.receipt.stream_mismatch");
            if (receipt.Result.Outcome != GatewayCommandOutcome.NotSent && (command.ExecutionTokenHash is null || receipt.ExecutionToken is null
                || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(command.ExecutionTokenHash), Convert.FromHexString(TokenHash(receipt.ExecutionToken)))))
                throw new GatewayRequestException(403, "命令执行授权无效", "gateway.receipt.token_invalid");
            var hash = TokenHash(JsonSerializer.Serialize(receipt, GatewayProtocol.Json));
            if (command.ReceiptHash is not null)
            {
                if (command.ReceiptHash != hash) throw new GatewayRequestException(409, "已确认命令回执不能改写", "gateway.receipt.conflict");
                await runtimeTx.CommitAsync(ct);
            }
            else
            {
                var currentState = GatewayCommandStateMachine.Parse(command.State);
                if (currentState == GatewayCommandState.Completed)
                    throw new GatewayRequestException(409, "已确认命令回执不能改写", "gateway.receipt.conflict");
                if (currentState == GatewayCommandState.Unknown && receipt.Result.Outcome == GatewayCommandOutcome.Unknown)
                {
                    var previous = command.ResultJson is null ? null : JsonSerializer.Deserialize<GatewayCommandResult>(command.ResultJson, GatewayProtocol.Json);
                    if (previous?.Outcome == GatewayCommandOutcome.Unknown && previous.Message == receipt.Result.Message)
                    {
                        await runtimeTx.CommitAsync(ct);
                        return new(command.Id);
                    }
                }
                var evt = receipt.Result.Outcome switch
                {
                    GatewayCommandOutcome.Confirmed => GatewayCommandEvent.CompleteConfirmed,
                    GatewayCommandOutcome.Failed => GatewayCommandEvent.CompleteFailed,
                    GatewayCommandOutcome.NotSent => GatewayCommandEvent.CompleteNotSent,
                    _ => GatewayCommandEvent.ReceiptUnknown
                };
                if (!TryFinish(command, evt, receipt.Result))
                    throw new GatewayRequestException(409, "已确认命令回执不能改写", command.ErrorCode ?? "gateway.receipt.conflict");
                if (receipt.Result.Outcome != GatewayCommandOutcome.Unknown) command.ReceiptHash = hash;
                command.CorrelationId ??= CorrelationContext.Current;
                if (command.CorrelationId is not null) activity?.SetTag("scada.correlation_id", command.CorrelationId);
                var auditResult = $"{receipt.Result.Outcome}：{receipt.Result.Message}";
                runtime.OperationLogs.Add(new() { UserId = command.UserId, UserName = command.UserName, Ts = Now, Action = $"远程命令回执 {command.Id:D}", TagId = command.TagId,
                    NewValue = command.Value.ToString("R"), Result = auditResult[..Math.Min(500, auditResult.Length)], CommandId = command.Id.ToString("D"),
                    CorrelationId = command.CorrelationId, TargetType = "GatewayControlCommand", TargetId = command.Id.ToString("D") });
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            }
            return new(command.Id);
        }
        finally { _mutations.Release(); }
    }

    private async Task CancelCommandAsync(Guid id, int userId)
    {
        await _mutations.WaitAsync();
        try
        {
            await using var runtime = await OpenRuntimeAsync(CancellationToken.None); await using var tx = await runtime.Database.BeginTransactionAsync();
            var command = await runtime.GatewayCommands.SingleAsync(x => x.Id == id && x.UserId == userId);
            if (command.ResultJson is null)
            {
                var authorized = GatewayCommandStateMachine.Parse(command.State) == GatewayCommandState.Authorized;
                TryFinish(command, GatewayCommandEvent.Cancel,
                    new(authorized ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent,
                        authorized ? "请求已取消，执行结果未知；请查询命令回执，不会自动重发" : "请求在执行授权前取消，命令未下发"),
                    authorized ? "gateway.command.execution_unknown" : "gateway.command.not_sent");
            }
            await runtime.SaveChangesAsync(); await tx.CommitAsync();
        }
        finally { _mutations.Release(); }
    }
    internal async Task SettleCommandsAfterPathChangeAsync(int deviceId, CancellationToken ct = default)
    {
        try
        {
            await _mutations.WaitAsync(ct);
            try
            {
                await using var runtime = await OpenRuntimeAsync(ct);
                await using var tx = await runtime.Database.BeginTransactionAsync(ct);
                var pending = await runtime.GatewayCommands.Where(x => x.DeviceId == deviceId && x.ResultJson == null).ToListAsync(ct);
                foreach (var command in pending)
                {
                    var authorized = GatewayCommandStateMachine.Parse(command.State) == GatewayCommandState.Authorized;
                    TryFinish(command, GatewayCommandEvent.PathChange, PathChangeResult(command),
                        authorized ? "gateway.command.execution_unknown" : "gateway.command.not_sent");
                }
                await runtime.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            }
            finally { _mutations.Release(); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "采集路径切换后收口设备 {DeviceId} 的未完成命令失败", deviceId);
        }
    }

    private static GatewayCommandResult PathChangeResult(GatewayControlCommand command) =>
        command.State == "Authorized"
            ? new(GatewayCommandOutcome.Unknown, "采集路径已变更，执行授权已发出但结果未知；不会自动重发")
            : new(GatewayCommandOutcome.NotSent, "采集路径已变更，命令未下发");
}
