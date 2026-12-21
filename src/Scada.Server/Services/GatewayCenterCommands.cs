using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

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
        if (id == Guid.Empty || owner is null || !double.IsFinite(value) || text is { Length: 0 or > 4000 })
            return new(false, "命令标识、操作账户或数值无效", Outcome: GatewayCommandOutcome.NotSent);
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct);
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var existing = await runtime.GatewayCommands.FindAsync([id], ct);
            if (existing is not null)
            {
                if (existing.UserId != owner || existing.DeviceId != deviceId || existing.TagId != tagId || existing.Value != value || existing.Text != text
                    || owner == 0 && existing.UserName != actor.UserName)
                    return new(false, "相同命令 ID 的账户或内容不一致，未新增下发", Outcome: GatewayCommandOutcome.NotSent);
                await runtimeTx.CommitAsync(ct);
            }
            else
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == deviceId, ct);
                var tag = await db.Tags.SingleOrDefaultAsync(x => x.Id == tagId && x.DeviceId == deviceId, ct);
                if (device is null || _paths.Resolve(device).GatewayId is not int gatewayId || tag is null || !actor.Service && !await AccessModelProvider.UserHasAsync(db, owner.Value, Scada.Core.Security.Permission.Control, device.AreaId, ct))
                    return new(false, "设备、测点或操作账户无效，命令未下发", Outcome: GatewayCommandOutcome.NotSent);
                var gateway = await db.Gateways.SingleAsync(x => x.Id == gatewayId, ct);
                var revision = (await BuildConfigurationAsync(db, gatewayId, ct, recordRevision: false)).Revision;
                var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
                var textOk = AcceptsCommand(tag, value, text, caps);
                var command = new GatewayControlCommand { Id = id, GatewayId = gatewayId, StreamId = gateway.ActiveStreamId ?? Guid.Empty,
                    SessionId = gateway.SessionId ?? Guid.Empty, DeviceId = deviceId, TagId = tagId, Value = value, Text = text, Revision = revision,
                    CreatedTs = Now, ExpiresTs = Now + QueueHoldMs(), UserId = owner.Value, UserName = actor.UserName };
                runtime.GatewayCommands.Add(command);
                if (!Ready(gateway, device, revision) || !tag.Writable || !textOk)
                    Finish(command, new(GatewayCommandOutcome.NotSent, text is not null && !caps.Contains(GatewayProtocol.TextWriteCapability)
                        ? "此网关版本尚未支持字符串写入" : "网关或设备未在线确认当前配置，命令未下发"));
                else if (await runtime.GatewayCommands.CountAsync(x => x.GatewayId == gatewayId && x.ResultJson == null, ct) >= 100)
                    Finish(command, new(GatewayCommandOutcome.NotSent, "此网关待处理命令已达到限额，命令未下发"));
                Audit(runtime, owner.Value, actor.UserName, text is null
                    ? $"受理远程命令 {id:D}：测点 #{tagId}，值 {value:R}"
                    : $"受理远程命令 {id:D}：测点 #{tagId}，文本", id.ToString("D"));
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            }
        }
        finally { _mutations.Release(); }
        try
        {
            while (true)
            {
                var status = await CommandStatusAsync(id, owner, false, ct);
                if (status?.Result is { } result) return new(result.Outcome == GatewayCommandOutcome.Confirmed, result.Message, result.ReadBack, result.Outcome, id, result.ReadBackText);
                await Task.Delay(50, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelCommandAsync(id, owner.Value);
            var status = await CommandStatusAsync(id, owner, false, CancellationToken.None);
            var result = status!.Result!; return new(result.Outcome == GatewayCommandOutcome.Confirmed, result.Message, result.ReadBack, result.Outcome, id, result.ReadBackText);
        }
    }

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
                    Finish(command, device is not null && _paths.Resolve(device).GatewayId != command.GatewayId
                        ? PathChangeResult(command)
                        : command.State == "Authorized"
                            ? new(GatewayCommandOutcome.Unknown, "命令已失去在线、配置、权限或期限条件，不再授权执行")
                            : new(GatewayCommandOutcome.NotSent, "设备或配置已变化，命令未下发"));
                    continue;
                }
                if (command.State is "Reserved" or "Authorized") { holding = true; continue; }
                if (holding || offer is not null) continue;
                var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
                if (command.Text is not null && !caps.Contains(GatewayProtocol.TextWriteCapability))
                { Finish(command, new(GatewayCommandOutcome.NotSent, "此网关版本尚未支持字符串写入")); continue; }
                command.ExpiresTs = Now + _settings.CommandTimeoutMs;
                command.State = "Reserved"; offer = Wire(command); holding = true;
            }
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); return new(Now, offer is null ? [] : [offer]);
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayCommandGrant> AuthorizeCommandAsync(GatewayCaller caller, Guid sessionId, Guid id, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var command = await runtime.GatewayCommands.SingleOrDefaultAsync(x => x.Id == id && x.GatewayId == caller.Id, ct)
                ?? throw new GatewayRequestException(404, "命令不存在");
            Expire(command, gateway);
            var device = await db.Devices.Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == command.DeviceId, ct);
            var tag = await db.Tags.SingleOrDefaultAsync(x => x.Id == command.TagId && x.DeviceId == command.DeviceId, ct);
            var revision = (await BuildConfigurationAsync(db, caller.Id, ct, recordRevision: false)).Revision;
            var caps = JsonSerializer.Deserialize<string[]>(gateway.CapabilitiesJson, GatewayProtocol.Json) ?? [];
            if (command.ResultJson is not null || command.State is not ("Reserved" or "Authorized") || command.SessionId != sessionId
                || device is null || !Ready(gateway, device, revision) || revision != command.Revision || tag?.Writable != true
                || !AcceptsCommand(tag, command.Value, command.Text, caps)
                || command.UserId != 0 && !await AccessModelProvider.UserHasAsync(db, command.UserId, Scada.Core.Security.Permission.Control, device.AreaId, ct))
            {
                if (command.ResultJson is null) Finish(command, new(command.State == "Authorized" ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent, "命令已失去在线、配置、权限或期限条件，不再授权执行"));
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); throw new GatewayRequestException(409, "命令不可执行", "command_not_executable");
            }
            if (command.State == "Reserved")
            {
                var token = NewToken(); command.ExecutionTokenHash = TokenHash(token); command.ProtectedExecutionToken = _credentials.Protect(token); command.State = "Authorized";
            }
            var grant = new GatewayCommandGrant(id, sessionId, revision, _credentials.Unprotect(command.ProtectedExecutionToken!), Now, command.ExpiresTs);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); return grant;
        }
        finally { _mutations.Release(); }
    }

    public async Task<GatewayCommandReceiptAcknowledgement> ReceiveCommandResultAsync(GatewayCaller caller, Guid sessionId, GatewayCommandReceipt receipt, CancellationToken ct)
    {
        if (receipt.CommandId == Guid.Empty || receipt.StreamId == Guid.Empty || receipt.Result is null || !Enum.IsDefined(receipt.Result.Outcome)
            || string.IsNullOrWhiteSpace(receipt.Result.Message) || receipt.Result.Message.Length > 2000 || receipt.ExecutionToken?.Length > 256
            || receipt.Result.ReadBack is double value && !double.IsFinite(value)
            || receipt.Result.ReadBackText is { Length: > 4000 }) throw new GatewayRequestException(400, "命令回执无效");
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var gateway = await SessionAsync(db, caller, sessionId, ct);
            var command = await runtime.GatewayCommands.SingleOrDefaultAsync(x => x.Id == receipt.CommandId && x.GatewayId == caller.Id, ct)
                ?? throw new GatewayRequestException(404, "命令不存在");
            if (receipt.Result.Outcome == GatewayCommandOutcome.Confirmed
                && (command.Text is null ? receipt.Result.ReadBack is null : string.IsNullOrEmpty(receipt.Result.ReadBackText)))
                throw new GatewayRequestException(400, "命令回执无效");
            if (command.StreamId != receipt.StreamId || gateway.ActiveStreamId != receipt.StreamId) throw new GatewayRequestException(403, "回执不属于当前安装数据流");
            if (receipt.Result.Outcome != GatewayCommandOutcome.NotSent && (command.ExecutionTokenHash is null || receipt.ExecutionToken is null
                || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(command.ExecutionTokenHash), Convert.FromHexString(TokenHash(receipt.ExecutionToken)))))
                throw new GatewayRequestException(403, "命令执行授权无效");
            var hash = TokenHash(JsonSerializer.Serialize(receipt, GatewayProtocol.Json));
            if (command.ReceiptHash is not null)
            {
                if (command.ReceiptHash != hash) throw new GatewayRequestException(409, "已确认命令回执不能改写");
                await runtimeTx.CommitAsync(ct);
            }
            else
            {
                Finish(command, receipt.Result); command.ReceiptHash = hash;
                var auditResult = $"{receipt.Result.Outcome}：{receipt.Result.Message}";
                runtime.OperationLogs.Add(new() { UserId = command.UserId, UserName = command.UserName, Ts = Now, Action = $"远程命令回执 {command.Id:D}", TagId = command.TagId,
                    NewValue = command.Value.ToString("R"), Result = auditResult[..Math.Min(500, auditResult.Length)], CommandId = command.Id.ToString("D") });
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
            if (command.ResultJson is null) Finish(command, new(command.State == "Authorized" ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent,
                command.State == "Authorized" ? "请求已取消，执行结果未知；请查询命令回执，不会自动重发" : "请求在执行授权前取消，命令未下发"));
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
                    Finish(command, PathChangeResult(command));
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
        Finish(command, new(command.State == "Authorized" ? GatewayCommandOutcome.Unknown : GatewayCommandOutcome.NotSent,
            command.State == "Authorized" ? "执行授权已发出但未收到回执，结果未知；不会自动重发" : "命令已过期或原会话已结束，未下发"));
    }
    private void Finish(GatewayControlCommand command, GatewayCommandResult result)
    { command.State = result.Outcome == GatewayCommandOutcome.Unknown ? "Unknown" : "Completed"; command.ResultJson = JsonSerializer.Serialize(result, GatewayProtocol.Json); command.CompletedTs = Now; }
    private static GatewayCommand Wire(GatewayControlCommand command) =>
        new(command.Id, command.DeviceId, command.TagId, command.Value, command.Revision, command.CreatedTs, command.ExpiresTs, command.Text);
    private static bool AcceptsCommand(Tag tag, double value, string? text, IReadOnlyList<string> capabilities)
    {
        if (text is null) return CommandValuePolicy.TryGetRawValue(tag, value, out _, out _);
        if (!capabilities.Contains(GatewayProtocol.TextWriteCapability) || tag.DataType != TagDataType.String || tag.TextLength <= 0) return false;
        var bytes = Encoding.UTF8.GetByteCount(text);
        return bytes > 0 && bytes <= tag.TextLength;
    }
    private static GatewayCommandStatus Status(GatewayControlCommand command) => new(command.Id, command.GatewayId, command.DeviceId, command.TagId, command.Value, command.State,
        command.CreatedTs, command.ExpiresTs, command.ResultJson is null ? null : JsonSerializer.Deserialize<GatewayCommandResult>(command.ResultJson, GatewayProtocol.Json), command.CompletedTs);
}
