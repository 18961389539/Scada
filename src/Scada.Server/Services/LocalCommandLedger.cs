using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Interfaces;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Services;

/// <summary>
/// 本机控制的持久命令号。数值与文本命令共用同一账本：保存载荷类型与内容标识，相同编号只执行一次；
/// 未下发可以再次执行；已经送出或结果未知的编号不会再写。旧记录没有载荷类型时按数值解释。
/// 启动或超时后把滞留的 Running 标为 Unknown，同一命令号只回放该结果。
/// </summary>
public sealed class LocalCommandLedger(
    IDbContextFactory<RuntimeDbContext> contexts,
    ControlExecutionGuard? guard = null,
    ControlCommandStore? commands = null)
{
    public const long StaleRunningMs = 300_000;
    public const string UnknownMessage = "服务在命令执行期间重启或超时，执行结果未知；不会自动重发，请核对现场状态后再用新命令号下发";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<CommandExecutionResult> ExecuteAsync(ICollectorControl local, int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken ct) =>
        ExecuteCoreAsync(local, deviceId, tag, context, CommandPayloadTypes.Number, value, null, ct);

    public Task<CommandExecutionResult> ExecuteTextAsync(ICollectorControl local, int deviceId, Tag tag, string text, CollectorCommandContext context, CancellationToken ct) =>
        ExecuteCoreAsync(local, deviceId, tag, context, CommandPayloadTypes.Text, 0, text, ct);

    private async Task<CommandExecutionResult> ExecuteCoreAsync(ICollectorControl local, int deviceId, Tag tag, CollectorCommandContext context,
        string payloadType, double value, string? text, CancellationToken ct)
    {
        var id = context.RequestId is { } request && request != Guid.Empty ? request : Guid.NewGuid();
        var correlationId = CorrelationContext.Normalize(CorrelationContext.Current ?? context.RequestId?.ToString()) ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        var claim = await TryClaimAsync(id, deviceId, tag.Id, payloadType, value, text, context, correlationId, ct);
        if (claim.Result is { } existing) return existing with { CommandId = existing.CommandId ?? id };
        CommandExecutionResult result;
        try
        {
            var guardRequest = BuildGuardRequest(id, deviceId, tag.Id, payloadType, value, text, context);
            ControlGuardDecision? decision = null;
            if (guard is not null && !context.Priority)
            {
                try
                {
                    decision = await guard.ValidateForExecutionAsync(guardRequest, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    decision = ControlGuardDecision.Deny(ControlResultCodes.ValidationUnavailable,
                        "执行前校验服务不可用，命令未下发：" + ex.Message);
                }
                if (!decision.Allowed)
                {
                    result = new(false, decision.Message ?? "执行前校验未通过",
                        Outcome: GatewayCommandOutcome.NotSent, CommandId: id,
                        ErrorCode: decision.ResultCode ?? ControlResultCodes.ValidationUnavailable,
                        CorrelationId: correlationId);
                    await CompleteAsync(id, claim.Attempt, result, CancellationToken.None);
                    return result;
                }
            }
            var expected = string.IsNullOrWhiteSpace(context.ExpectedDeviceState)
                ? decision?.DeviceStateDescriptor
                : context.ExpectedDeviceState;
            var snapshot = context.InterlockSnapshot ?? decision?.InterlockSnapshot;
            var finalRequest = guardRequest with { ExpectedDeviceState = expected, InterlockSnapshot = snapshot };
            Func<CancellationToken, ValueTask<ControlGuardDecision>>? final =
                guard is not null && !context.Priority
                    ? token => new ValueTask<ControlGuardDecision>(guard.ValidateForExecutionAsync(finalRequest, token))
                    : context.FinalValidation;
            var identified = context with
            {
                RequestId = id,
                ExpireAt = context.ExpireAt ?? (guardRequest.ExpireAt > 0 ? guardRequest.ExpireAt : null),
                ExpectedDeviceState = expected,
                InterlockSnapshot = snapshot,
                FinalValidation = final
            };
            result = payloadType == CommandPayloadTypes.Text
                ? Normalize(await local.WriteTextIdentifiedAsync(deviceId, tag, text!, identified, ct), id)
                : Normalize(await local.WriteIdentifiedAsync(deviceId, tag, value, identified, ct), id);
        }
        catch (OperationCanceledException)
        {
            result = new(false, "命令超时或请求已取消，执行结果未知，请检查设备反馈；不会自动重发", Outcome: GatewayCommandOutcome.Unknown, CommandId: id,
                ErrorCode: "control.command.timeout", CorrelationId: correlationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = Normalize(new(false, ex.Message, Outcome: GatewayCommandOutcome.Unknown, ErrorCode: "control.command.execution_exception"), id);
        }
        await CompleteAsync(id, claim.Attempt, result, CancellationToken.None);
        return result;
    }

    private static ControlExecutionRequest BuildGuardRequest(Guid id, int deviceId, int tagId, string payloadType,
        double value, string? text, CollectorCommandContext context) => new(
        id,
        string.IsNullOrWhiteSpace(context.IdempotencyKey) ? id.ToString("D") : context.IdempotencyKey,
        context.UserId,
        context.UserName,
        deviceId,
        tagId,
        value,
        CommandPayloadTypes.Normalize(payloadType) == CommandPayloadTypes.Text ? text : null,
        ScadaTime.NowMs(),
        context.ExpireAt ?? 0,
        context.ExpectedDeviceState,
        context.InterlockSnapshot,
        context.Service,
        SkipBusyCheck: context.Priority);

    /// <summary>
    /// 把滞留的 Running 且尚无结果的命令标为 Unknown。maxAge 为 0 时收口全部滞留（启动）；否则只收口超过该时长的记录。
    /// </summary>
    public async Task<int> ReconcileStaleAsync(TimeSpan maxAge, CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var cutoff = maxAge <= TimeSpan.Zero ? now + 1 : now - (long)maxAge.TotalMilliseconds;
        var rows = await db.LocalControlCommands
            .Where(x => (x.State == "Running" || x.State == "Pending") && (x.ResultJson == null || x.ResultJson == "") && x.CreatedTs <= cutoff)
            .ToListAsync(ct);
        var json = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.Unknown, UnknownMessage, null), Json);
        var updated = 0;
        foreach (var row in rows)
        {
            var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), LocalControlEvent.Reconcile);
            if (!decision.Allowed || decision.To != LocalControlState.Unknown) continue;
            var count = await db.LocalControlCommands
                .Where(x => x.Id == row.Id && x.Attempt == row.Attempt && x.State == row.State && (x.ResultJson == null || x.ResultJson == ""))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.ResultJson, json)
                    .SetProperty(x => x.State, ControlCommandStateMachine.ToStateString(decision.To))
                    .SetProperty(x => x.ErrorCode, "control.command.reconcile_unknown")
                    .SetProperty(x => x.ResultCode, "control.command.reconcile_unknown")
                    .SetProperty(x => x.CompletedTs, now), ct);
            updated += count;
        }
        if (commands is not null)
            await commands.ReconcileStaleAsync(maxAge, ct);
        return updated;
    }

    private async Task<(CommandExecutionResult? Result, int Attempt)> TryClaimAsync(Guid id, int deviceId, int tagId, string payloadType, double value, string? text,
        CollectorCommandContext context, string correlationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!string.IsNullOrWhiteSpace(context.IdempotencyKey))
        {
            var key = context.IdempotencyKey.Trim();
            var byKey = await db.LocalControlCommands.AsNoTracking().FirstOrDefaultAsync(x =>
                x.IdempotencyKey == key && x.UserId == context.UserId
                && (context.UserId != null || x.UserName == context.UserName), ct);
            if (byKey is not null && byKey.Id != id)
                return (ClassifyByKey(byKey, deviceId, tagId, payloadType, value, text, context, correlationId), 0);
        }
        var row = await db.LocalControlCommands.FindAsync([id], ct);
        if (row is null)
        {
            row = new LocalControlCommand
            {
                Id = id, DeviceId = deviceId, TagId = tagId, Value = value,
                IdempotencyKey = string.IsNullOrWhiteSpace(context.IdempotencyKey) ? null : context.IdempotencyKey.Trim(),
                PayloadType = payloadType, Text = payloadType == CommandPayloadTypes.Text ? text : null,
                ContentHash = CommandPayloadIdentity.Hash(payloadType, value, text),
                UserId = context.UserId, UserName = context.UserName ?? "",
                ExpectedDeviceState = context.ExpectedDeviceState,
                InterlockSnapshot = context.InterlockSnapshot,
                ExpireAt = context.ExpireAt,
                State = ControlCommandStateMachine.ToStateString(LocalControlState.Running),
                Attempt = 1, CreatedTs = ScadaTime.NowMs(), CorrelationId = correlationId
            };
            db.LocalControlCommands.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
                return (null, row.Attempt);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                row = await db.LocalControlCommands.FindAsync([id], ct);
                if (row is null && !string.IsNullOrWhiteSpace(context.IdempotencyKey))
                {
                    var key = context.IdempotencyKey.Trim();
                    var byKey = await db.LocalControlCommands.AsNoTracking().FirstOrDefaultAsync(x =>
                        x.IdempotencyKey == key && x.UserId == context.UserId
                        && (context.UserId != null || x.UserName == context.UserName), ct);
                    if (byKey is not null)
                        return (ClassifyByKey(byKey, deviceId, tagId, payloadType, value, text, context, correlationId), 0);
                }
                if (row is null) throw new InvalidOperationException("命令记录在冲突后消失");
            }
        }
        if (!SameSubmission(row, deviceId, tagId, payloadType, value, text, context))
            return (new(false, "相同命令 ID 的账户或内容不一致，未新增下发", Outcome: GatewayCommandOutcome.NotSent, CommandId: id,
                ErrorCode: "control.command.payload_conflict", CorrelationId: correlationId), 0);

        if (row.State == "Running" && string.IsNullOrWhiteSpace(row.ResultJson) && IsStale(row, ScadaTime.NowMs()))
            await MarkUnknownAsync(db, row, "control.command.timeout", ct);

        var state = ControlCommandStateMachine.Parse(row.State);
        var stored = Stored(row);
        if (stored is { } completed && state == LocalControlState.Completed)
        {
            if (completed.Outcome != GatewayCommandOutcome.NotSent)
            {
                var replay = ControlCommandStateMachine.Decide(state, LocalControlEvent.Replay, lastOutcomeNotSent: false);
                if (replay.Allowed) return (ToResult(completed, id, row.ErrorCode, row.CorrelationId ?? correlationId), 0);
            }
            else
            {
                var retry = ControlCommandStateMachine.Decide(state, LocalControlEvent.RetryNotSent, lastOutcomeNotSent: true);
                if (retry.Allowed)
                {
                    var nextAttempt = row.Attempt + 1;
                    var restarted = await db.LocalControlCommands
                        .Where(x => x.Id == id && x.State == row.State && x.Attempt == row.Attempt)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(x => x.State, ControlCommandStateMachine.ToStateString(LocalControlState.Running))
                            .SetProperty(x => x.Attempt, nextAttempt)
                            .SetProperty(x => x.ResultJson, (string?)null)
                            .SetProperty(x => x.ErrorCode, (string?)null)
                            .SetProperty(x => x.CompletedTs, (long?)null)
                            .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? correlationId), ct);
                    if (restarted == 1) return (null, nextAttempt);
                    db.ChangeTracker.Clear();
                    row = await db.LocalControlCommands.FindAsync([id], ct) ?? throw new InvalidOperationException("命令记录在冲突后消失");
                }
            }
        }
        if (row.State == "Unknown")
        {
            var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), LocalControlEvent.Replay);
            return (new(false, UnknownMessage, Outcome: GatewayCommandOutcome.Unknown, CommandId: id,
                ErrorCode: decision.Reject?.Code ?? row.ErrorCode ?? "control.command.result_unknown",
                CorrelationId: row.CorrelationId ?? correlationId), 0);
        }
        if (row.State == "Running")
        {
            var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), LocalControlEvent.Replay);
            return (new(false, "命令已受理且尚未结束，不会再次下发", Outcome: GatewayCommandOutcome.Unknown, CommandId: id,
                ErrorCode: decision.Reject?.Code ?? "control.command.in_progress",
                CorrelationId: row.CorrelationId ?? correlationId), 0);
        }
        if (row.State == "Pending")
        {
            var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), LocalControlEvent.Claim);
            if (decision.Allowed)
            {
                var nextAttempt = row.Attempt + 1;
                var claimed = await db.LocalControlCommands
                    .Where(x => x.Id == id && x.State == row.State && x.Attempt == row.Attempt)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(x => x.State, ControlCommandStateMachine.ToStateString(decision.To))
                        .SetProperty(x => x.Attempt, nextAttempt)
                        .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? correlationId), ct);
                if (claimed == 1) return (null, nextAttempt);
            }
        }

        return (new(false, UnknownMessage, Outcome: GatewayCommandOutcome.Unknown, CommandId: id,
            ErrorCode: row.ErrorCode ?? "control.command.result_unknown", CorrelationId: row.CorrelationId ?? correlationId), 0);
    }

    private static bool SameSubmission(LocalControlCommand row, int deviceId, int tagId, string payloadType, double value, string? text, CollectorCommandContext context)
    {
        if (row.UserId != context.UserId || row.DeviceId != deviceId || row.TagId != tagId) return false;
        // 系统账号（UserId 为空）没有账户编号，用来源名区分不同自动化调用。
        if (row.UserId is null && !string.Equals(row.UserName ?? "", context.UserName ?? "", StringComparison.Ordinal)) return false;
        var storedType = CommandPayloadTypes.Normalize(row.PayloadType);
        if (storedType != payloadType) return false;
        var expected = CommandPayloadIdentity.Hash(payloadType, value, text);
        if (!string.IsNullOrEmpty(row.ContentHash)) return string.Equals(row.ContentHash, expected, StringComparison.Ordinal);
        // 旧记录没有内容标识，按数值比较；迁移后旧记录类型为空，同样落到数值分支。
        return payloadType == CommandPayloadTypes.Text
            ? string.Equals(row.Text, text, StringComparison.Ordinal)
            : row.Value == value;
    }

    private static CommandExecutionResult ClassifyByKey(LocalControlCommand existing, int deviceId, int tagId,
        string payloadType, double value, string? text, CollectorCommandContext context, string correlationId)
    {
        if (!SameSubmission(existing, deviceId, tagId, payloadType, value, text, context))
            return new(false, "相同幂等键的账户、测点、设备或内容不一致，未再次下发", Outcome: GatewayCommandOutcome.NotSent,
                CommandId: existing.Id, ErrorCode: ControlResultCodes.PayloadConflict, CorrelationId: correlationId);
        var stored = Stored(existing);
        if (stored is { } completed && existing.State == "Completed")
            return ToResult(completed, existing.Id, existing.ErrorCode ?? existing.ResultCode, existing.CorrelationId ?? correlationId);
        if (existing.State is "Running" or "Pending")
            return new(false, "相同幂等键的命令正在执行，未重复下发", Outcome: GatewayCommandOutcome.Unknown,
                CommandId: existing.Id, ErrorCode: ControlResultCodes.CommandInProgress, CorrelationId: existing.CorrelationId ?? correlationId);
        return new(false, UnknownMessage, Outcome: GatewayCommandOutcome.Unknown, CommandId: existing.Id,
            ErrorCode: existing.ErrorCode ?? ControlResultCodes.CommandResultUnknown,
            CorrelationId: existing.CorrelationId ?? correlationId);
    }

    private static bool IsStale(LocalControlCommand row, long now) =>
        row.CreatedTs <= now - StaleRunningMs;

    private static async Task MarkUnknownAsync(RuntimeDbContext db, LocalControlCommand row, string errorCode, CancellationToken ct)
    {
        var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), LocalControlEvent.Timeout);
        if (!decision.Allowed) return;
        var json = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.Unknown, UnknownMessage, null), Json);
        var now = ScadaTime.NowMs();
        var updated = await db.LocalControlCommands
            .Where(x => x.Id == row.Id && x.Attempt == row.Attempt && x.State == row.State && (x.ResultJson == null || x.ResultJson == ""))
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.ResultJson, json)
                .SetProperty(x => x.State, ControlCommandStateMachine.ToStateString(decision.To))
                .SetProperty(x => x.ErrorCode, errorCode)
                    .SetProperty(x => x.ResultCode, errorCode)
                .SetProperty(x => x.CompletedTs, now), ct);
        db.ChangeTracker.Clear();
        if (updated == 1) row.State = ControlCommandStateMachine.ToStateString(decision.To);
    }

    private async Task CompleteAsync(Guid id, int attempt, CommandExecutionResult result, CancellationToken ct)
    {
        if (attempt <= 0) return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LocalControlCommands.FindAsync([id], ct);
        if (row is null || row.Attempt != attempt) return;
        var outcome = result.Outcome ?? GatewayCommandOutcome.Failed;
        var evt = outcome == GatewayCommandOutcome.Unknown ? LocalControlEvent.Timeout : LocalControlEvent.Complete;
        var decision = ControlCommandStateMachine.Decide(ControlCommandStateMachine.Parse(row.State), evt);
        if (!decision.Allowed) return;
        var json = JsonSerializer.Serialize(new GatewayCommandResult(outcome, result.Message, result.ReadBack, result.ReadBackText), Json);
        var errorCode = result.ErrorCode ?? outcome switch
        {
            GatewayCommandOutcome.Unknown => "control.command.result_unknown",
            GatewayCommandOutcome.NotSent => "control.command.not_sent",
            GatewayCommandOutcome.Failed => "control.command.failed",
            _ => null
        };
        var now = ScadaTime.NowMs();
        await db.LocalControlCommands
            .Where(x => x.Id == id && x.Attempt == attempt && x.State == row.State && (x.ResultJson == null || x.ResultJson == ""))
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.ResultJson, json)
                .SetProperty(x => x.State, ControlCommandStateMachine.ToStateString(decision.To))
                .SetProperty(x => x.ErrorCode, errorCode)
                .SetProperty(x => x.ResultCode, errorCode)
                .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? result.CorrelationId)
                .SetProperty(x => x.ExecutedAt, x => outcome == GatewayCommandOutcome.NotSent ? x.ExecutedAt : (x.ExecutedAt ?? now))
                .SetProperty(x => x.CompletedTs, now), ct);
    }

    private static GatewayCommandResult? Stored(LocalControlCommand row) =>
        string.IsNullOrWhiteSpace(row.ResultJson) ? null : JsonSerializer.Deserialize<GatewayCommandResult>(row.ResultJson, Json);

    private static CommandExecutionResult ToResult(GatewayCommandResult stored, Guid id, string? errorCode, string? correlationId) =>
        new(stored.Outcome == GatewayCommandOutcome.Confirmed, stored.Message, stored.ReadBack, stored.Outcome, id, stored.ReadBackText,
            errorCode ?? (stored.Outcome == GatewayCommandOutcome.Confirmed ? null : "control.command.failed"),
            correlationId);

    internal static CommandExecutionResult Normalize(CommandExecutionResult result, Guid id) =>
        CommandResults.Normalize(result, id) with
        {
            CorrelationId = result.CorrelationId ?? CorrelationContext.Current
        };
}

/// <summary>
/// 启动时收口上次进程遗留的 Running 命令，并定期把超时仍无结果的记录标为 Unknown。
/// 启动收口在宿主开始受理请求前同步完成，重启后按原编号查询不会看到滞留的 Running。
/// </summary>
public sealed class LocalCommandLedgerReconciler(LocalCommandLedger ledger, ILogger<LocalCommandLedgerReconciler> logger, INodeRole? role = null) : BackgroundService
{
    private readonly INodeRole _role = role ?? new StandaloneNodeRole();
    private long _reconciledGeneration = long.MinValue;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_role.IsActive)
        {
            try
            {
                var recovered = await ledger.ReconcileStaleAsync(TimeSpan.Zero, cancellationToken);
                if (recovered > 0)
                    logger.LogWarning("已将 {Count} 条滞留本机控制命令标为结果未知，不会自动重发", recovered);
                _reconciledGeneration = _role.Generation;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "启动收口滞留本机控制命令失败");
            }
        }
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var lastStale = Environment.TickCount64;
        do
        {
            try
            {
                if (_role.IsActive)
                {
                    if (_reconciledGeneration != _role.Generation)
                    {
                        var recovered = await ledger.ReconcileStaleAsync(TimeSpan.Zero, stoppingToken);
                        if (recovered > 0)
                            logger.LogWarning("已将 {Count} 条滞留本机控制命令标为结果未知，不会自动重发", recovered);
                        _reconciledGeneration = _role.Generation;
                        lastStale = Environment.TickCount64;
                    }
                    else if (Environment.TickCount64 - lastStale >= 30_000)
                    {
                        var stale = await ledger.ReconcileStaleAsync(TimeSpan.FromMilliseconds(LocalCommandLedger.StaleRunningMs), stoppingToken);
                        if (stale > 0)
                            logger.LogWarning("已将 {Count} 条超时仍无结果的本机控制命令标为结果未知，不会自动重发", stale);
                        lastStale = Environment.TickCount64;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "收口滞留本机控制命令失败");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
