using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Control;

/// <summary>
/// 统一 ControlCommand 账本：入口先按 (操作者范围, 幂等键) 占位；同键同内容重放首次结果，同键不同内容冲突，
/// 执行中再次提交返回 in_progress。执行前把设备写入 ExecutionSlot（唯一索引）确保同设备单飞；
/// 结果落库后清空槽位。任何拒绝都保留稳定结果码。
/// </summary>
public sealed class ControlCommandStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IDbContextFactory<RuntimeDbContext> _runtime;
    private readonly TimeProvider _clock;

    public ControlCommandStore(IDbContextFactory<RuntimeDbContext> runtime, TimeProvider? clock = null)
    {
        _runtime = runtime;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ControlCommandReservation> BeginAsync(ControlCommandDraft draft, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await using var db = await _runtime.CreateDbContextAsync(ct);
            var byId = await db.ControlCommands.SingleOrDefaultAsync(x => x.Id == draft.CommandId, ct);
            var byKey = byId is null
                ? await db.ControlCommands.SingleOrDefaultAsync(x =>
                    x.IdempotencyScope == draft.IdempotencyScope && x.IdempotencyKey == draft.IdempotencyKey, ct)
                : null;
            var existing = byId ?? byKey;
            ControlCommandReservation? classification = null;
            if (existing is not null)
            {
                if (byId is not null && IsRetryableWithoutExecution(existing))
                {
                    if (!SameSubmission(existing, draft))
                        return new ControlCommandReservation(false, false, existing.Id,
                            ResultCode: ControlResultCodes.PayloadConflict,
                            Message: "相同命令号或幂等键的账户或内容不一致，未再次下发",
                            Result: new GatewayCommandResult(GatewayCommandOutcome.NotSent, "相同命令号或幂等键的账户或内容不一致，未再次下发"),
                            CorrelationId: existing.CorrelationId);
                    existing.Status = ControlCommandStatus.Pending;
                    existing.ResultCode = null;
                    existing.ResultMessage = null;
                    existing.ResultJson = null;
                    existing.CompletedAt = null;
                    existing.RequestedAt = draft.RequestedAt;
                    existing.ExpireAt = draft.ExpireAt;
                    existing.ExpectedDeviceState = draft.ExpectedDeviceState;
                    existing.InterlockSnapshot = draft.InterlockSnapshot;
                    existing.CorrelationId = draft.CorrelationId;
                    await db.SaveChangesAsync(ct);
                    return new ControlCommandReservation(true, false, existing.Id, Command: existing, CorrelationId: existing.CorrelationId);
                }
                classification = await ClassifyAsync(db, existing, draft, ct);
                if (!classification.Proceed) return classification;
                if (byKey is not null)
                    return new ControlCommandReservation(false, false, existing.Id, Command: existing,
                        ResultCode: ControlResultCodes.CommandInProgress,
                        Message: "相同幂等键的命令正在处理中，未重复下发", CorrelationId: existing.CorrelationId);
                if (existing.Status == ControlCommandStatus.Pending) return classification;
            }

            if (existing is null)
            {
                var row = new ControlCommand
                {
                    Id = draft.CommandId,
                    IdempotencyKey = draft.IdempotencyKey,
                    IdempotencyScope = draft.IdempotencyScope,
                    UserId = draft.UserId,
                    UserName = draft.UserName,
                    DeviceId = draft.DeviceId,
                    TagId = draft.TagId,
                    PayloadType = CommandPayloadTypes.Normalize(draft.PayloadType),
                    RequestedValue = draft.Value,
                    RequestedText = draft.Text,
                    RequestedAt = draft.RequestedAt,
                    ExpireAt = draft.ExpireAt,
                    ExpectedDeviceState = draft.ExpectedDeviceState,
                    InterlockSnapshot = draft.InterlockSnapshot,
                    Status = ControlCommandStatus.Pending,
                    CorrelationId = draft.CorrelationId
                };
                db.ControlCommands.Add(row);
                try
                {
                    await db.SaveChangesAsync(ct);
                    return new ControlCommandReservation(true, false, row.Id, Command: row, CorrelationId: row.CorrelationId);
                }
                catch (Exception ex) when (ex is DbUpdateException or SqliteException)
                {
                    db.ChangeTracker.Clear();
                    if (!IsConstraint(ex))
                        return new ControlCommandReservation(true, false, row.Id, Command: null, CorrelationId: row.CorrelationId);
                    continue;
                }
            }

            return classification! with { Proceed = true, Command = existing };
        }
        return new ControlCommandReservation(false, false, draft.CommandId,
            ResultCode: ControlResultCodes.CommandInProgress, Message: "同幂等键命令正在并发处理，未重复下发");
    }

    public async Task<ControlCommandReservation> TryBeginExecutionAsync(Guid id, int deviceId, long executedAt, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var row = await db.ControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return new ControlCommandReservation(true, false, id);
        if (row.Status != ControlCommandStatus.Pending) return await ClassifyTerminalAsync(db, row, ct);
        row.Status = ControlCommandStatus.Executing;
        row.ExecutedAt = executedAt;
        row.ExecutionSlot = deviceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        db.Attach(row);
        db.Entry(row).Property(x => x.Status).IsModified = true;
        db.Entry(row).Property(x => x.ExecutedAt).IsModified = true;
        db.Entry(row).Property(x => x.ExecutionSlot).IsModified = true;
        try
        {
            await db.SaveChangesAsync(ct);
            return new ControlCommandReservation(true, false, id, Command: row);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqliteException)
        {
            db.ChangeTracker.Clear();
            if (!IsConstraint(ex))
                return new ControlCommandReservation(true, false, id, Command: null);
            var now = await db.ControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (now is not null && now.Status != ControlCommandStatus.Pending)
                return await ClassifyTerminalAsync(db, now, ct);
            return new ControlCommandReservation(false, false, id,
                ResultCode: ControlResultCodes.DeviceBusy, Message: $"设备 #{deviceId} 正在执行其他控制命令");
        }
    }

    public async Task RejectAsync(Guid id, string resultCode, string message, bool expired = false, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var row = await db.ControlCommands.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.Status != ControlCommandStatus.Pending) return;
        row.Status = expired ? ControlCommandStatus.Expired : ControlCommandStatus.Rejected;
        row.ResultCode = resultCode;
        row.ResultMessage = Clip(message, 1000);
        row.ResultJson = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.NotSent, message), Json);
        row.CompletedAt = Now;
        row.ExecutionSlot = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task AbandonPendingAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        await db.ControlCommands
            .Where(x => x.Id == id && x.Status == ControlCommandStatus.Pending && x.ExecutedAt == null)
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>已经占用执行槽但尚未写入设备（例如执行审计失败）时撤销执行：不留下可被误认为已动作的 ExecutedAt。</summary>
    public async Task AbortBeforeWriteAsync(Guid id, string resultCode, string message, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var row = await db.ControlCommands.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.Status != ControlCommandStatus.Executing) return;
        row.Status = ControlCommandStatus.Failed;
        row.ResultCode = resultCode;
        row.ResultMessage = Clip(message, 1000);
        row.ResultJson = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.NotSent, message), Json);
        row.ExecutedAt = null;
        row.CompletedAt = Now;
        row.ExecutionSlot = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task FinishAsync(Guid id, CommandExecutionResult result, long? executedAt = null, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var row = await db.ControlCommands.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return;
        var outcome = result.Outcome ?? (result.Success ? GatewayCommandOutcome.Confirmed : GatewayCommandOutcome.Failed);
        row.Status = outcome switch
        {
            GatewayCommandOutcome.Confirmed => ControlCommandStatus.Completed,
            GatewayCommandOutcome.Unknown => ControlCommandStatus.Unknown,
            _ => ControlCommandStatus.Failed
        };
        row.ResultCode = result.ErrorCode;
        row.ResultMessage = Clip(result.Message, 1000);
        row.ResultJson = JsonSerializer.Serialize(new GatewayCommandResult(outcome, result.Message, result.ReadBack, result.ReadBackText), Json);
        row.CompletedAt = Now;
        row.ExecutedAt ??= executedAt;
        row.CorrelationId ??= result.CorrelationId;
        row.ExecutionSlot = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> ReconcileStaleAsync(TimeSpan maxAge, CancellationToken ct = default)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct);
        var now = Now;
        var cutoff = maxAge <= TimeSpan.Zero ? now + 1 : now - (long)maxAge.TotalMilliseconds;
        var rows = await db.ControlCommands
            .Where(x => (x.Status == ControlCommandStatus.Executing
                    || (x.Status == ControlCommandStatus.Pending && x.ExpireAt > 0 && x.ExpireAt < now))
                && x.RequestedAt <= cutoff)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.Status = ControlCommandStatus.Unknown;
            row.ResultCode = "control.command.reconcile_unknown";
            row.ResultMessage = "服务在命令执行期间重启或超时，结果未知；不会自动重发";
            row.ResultJson = JsonSerializer.Serialize(
                new GatewayCommandResult(GatewayCommandOutcome.Unknown, row.ResultMessage), Json);
            row.CompletedAt = now;
            row.ExecutionSlot = null;
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private async Task<ControlCommandReservation> ClassifyAsync(
        RuntimeDbContext db, ControlCommand existing, ControlCommandDraft draft, CancellationToken ct)
    {
        if (!SameSubmission(existing, draft))
            return new ControlCommandReservation(false, false, existing.Id,
                ResultCode: ControlResultCodes.PayloadConflict,
                Message: "相同命令号或幂等键的账户或内容不一致，未再次下发",
                Result: new GatewayCommandResult(GatewayCommandOutcome.NotSent, "相同命令号或幂等键的账户或内容不一致，未再次下发"),
                CorrelationId: existing.CorrelationId);
        var terminal = await ClassifyTerminalAsync(db, existing, ct);
        return terminal;
    }

    private static Task<ControlCommandReservation> ClassifyTerminalAsync(
        RuntimeDbContext db, ControlCommand row, CancellationToken ct)
    {
        switch (row.Status)
        {
            case ControlCommandStatus.Pending:
                return Task.FromResult(new ControlCommandReservation(true, false, row.Id, Command: row, CorrelationId: row.CorrelationId));
            case ControlCommandStatus.Executing:
                return Task.FromResult(new ControlCommandReservation(false, false, row.Id, Command: row,
                    ResultCode: ControlResultCodes.CommandInProgress,
                    Message: "命令已受理且尚未结束，不会再次下发", CorrelationId: row.CorrelationId));
            default:
                var result = DeserializeResult(row);
                return Task.FromResult(new ControlCommandReservation(false, true, row.Id, Command: row,
                    Result: result, ResultCode: row.ResultCode, Message: row.ResultMessage, CorrelationId: row.CorrelationId));
        }
    }

    private static bool SameSubmission(ControlCommand row, ControlCommandDraft draft)
    {
        if (row.IdempotencyScope != draft.IdempotencyScope || row.UserId != draft.UserId) return false;
        if (row.UserId is null && !string.Equals(row.UserName, draft.UserName, StringComparison.Ordinal)) return false;
        if (row.DeviceId != draft.DeviceId || row.TagId != draft.TagId) return false;
        if (CommandPayloadTypes.Normalize(row.PayloadType) != CommandPayloadTypes.Normalize(draft.PayloadType)) return false;
        return CommandPayloadTypes.Normalize(draft.PayloadType) == CommandPayloadTypes.Text
            ? string.Equals(row.RequestedText, draft.Text, StringComparison.Ordinal)
            : row.RequestedValue == draft.Value;
    }

    private static bool HasExecutableResult(ControlCommand row) =>
        row.Status == ControlCommandStatus.Completed || row.Status == ControlCommandStatus.Unknown
        || row.ExecutedAt is not null;

    private static bool IsRetryableWithoutExecution(ControlCommand row) =>
        row.Status is ControlCommandStatus.Rejected or ControlCommandStatus.Expired or ControlCommandStatus.Failed
        && row.ExecutedAt is null && !HasExecutableResult(row);

    private static GatewayCommandResult? DeserializeResult(ControlCommand row)
    {
        if (string.IsNullOrWhiteSpace(row.ResultJson)) return null;
        try { return JsonSerializer.Deserialize<GatewayCommandResult>(row.ResultJson, Json); }
        catch (JsonException) { return new GatewayCommandResult(GatewayCommandOutcome.Unknown, row.ResultMessage ?? "结果未知"); }
    }

    private static string Clip(string? text, int max) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= max ? text : text[..max];

    private static bool IsConstraint(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException sqlite)
                return sqlite.SqliteErrorCode == 19;
        }
        return exception is DbUpdateException && exception.InnerException is not SqliteException;
    }
}
