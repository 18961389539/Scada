using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Engine.Control;

/// <summary>控制审计补偿积压查询结果。</summary>
public sealed record ControlAuditBacklog(int PendingCount, long OldestPendingTs, int CorruptCount, string Directory)
{
    public bool HasBacklog => PendingCount > 0;
}

/// <summary>
/// 控制操作审计服务：设备写入前把控制意图持久化到本地补偿队列（再尝试写运行库），
/// 写入结束后记录实际结果；运行库写入失败时保留在 <see cref="ControlAuditOutbox"/>，
/// 由 <see cref="ControlAuditRecoveryService"/> 在运行库恢复后按“命令编号 + 事件阶段”幂等补写。
/// 补偿链路只写 OperationLog，绝不调用采集/控制通道重新执行设备动作。
/// </summary>
public sealed class ControlAuditService
{
    public const string UnknownResultText = "结果未知：服务在执行控制期间异常退出，未记录执行结果；请核对现场状态，勿自动重发";
    public const int InlineCommandTimeoutSeconds = 2;
    public const int DrainBatchSize = 200;
    private const int MaxResultActionLength = 200;

    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly ControlAuditOutbox _outbox;
    private readonly ILogger<ControlAuditService> _logger;
    private readonly SemaphoreSlim _deliverGate = new(1, 1);

    public ControlAuditService(IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlAuditOutbox outbox, ILogger<ControlAuditService>? logger = null)
    {
        _runtimeFactory = runtimeFactory;
        _outbox = outbox;
        _logger = logger ?? NullLogger<ControlAuditService>.Instance;
    }

    public ControlAuditOutbox Outbox => _outbox;

    public string RunId => _outbox.RunId;

    /// <summary>
    /// 设备写入前持久化控制意图。返回 true 表示意图已落盘（本地补偿队列或运行库至少一处成功）；
    /// 返回 false 表示两处都失败，<paramref name="required"/> 为 true 的高风险操作必须拒绝下发。
    /// </summary>
    public async Task<bool> RecordIntentAsync(OperationLog intentLog, bool required, CancellationToken ct = default)
    {
        // 运行库健康时直接落运行库（同步 FULL 持久化）；运行库不可写才落本地补偿队列，
        // 两条路径都保证设备写入前意图已经持久化。
        if (await TryWriteDirectAsync(intentLog, CancellationToken.None).ConfigureAwait(false)) return true;

        try
        {
            await _outbox.EnqueueAsync(intentLog, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "控制审计意图无法写入持久化补偿队列：CommandId={CommandId}, TagId={TagId}", intentLog.CommandId, intentLog.TagId);
        }

        if (required)
            _logger.LogError("控制审计意图无法持久化，按高风险操作策略拒绝下发：CommandId={CommandId}, TagId={TagId}, Action={Action}",
                intentLog.CommandId, intentLog.TagId, intentLog.Action);
        return false;
    }

    /// <summary>记录控制结果；审计持久化失败不影响已经完成的设备动作，记录留在补偿队列等待补写。</summary>
    public async Task<bool> RecordResultAsync(OperationLog resultLog, CancellationToken ct = default)
    {
        if (await TryWriteDirectAsync(resultLog, CancellationToken.None).ConfigureAwait(false)) return true;

        try
        {
            await _outbox.EnqueueAsync(resultLog, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "控制审计结果无法写入持久化补偿队列：CommandId={CommandId}, Action={Action}", resultLog.CommandId, resultLog.Action);
        }

        _logger.LogError("控制审计结果未能持久化：CommandId={CommandId}, Action={Action}", resultLog.CommandId, resultLog.Action);
        return false;
    }

    /// <summary>查询当前待补偿数量与最早积压时间（Unix 毫秒，0 表示无积压）。</summary>
    public async Task<ControlAuditBacklog> GetBacklogAsync(CancellationToken ct = default)
    {
        var status = await _outbox.GetStatusAsync(ct).ConfigureAwait(false);
        return new ControlAuditBacklog(status.PendingCount, status.OldestPendingTs, status.CorruptCount, status.Directory);
    }

    /// <summary>
    /// 一轮恢复：先把异常退出遗留、结果缺失的意图补成 Unknown 结果，再把全部待补偿记录幂等补写进运行库。
    /// 只写审计表，不触发任何设备动作。返回本轮成功补写的条数。
    /// </summary>
    public async Task<int> RecoverPendingAsync(CancellationToken ct = default)
    {
        try
        {
            await SynthesizeUnknownFromOutboxAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "控制审计补偿对账（本地队列）失败，将在下个周期重试");
        }

        try
        {
            await SynthesizeUnknownFromDatabaseAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "控制审计补偿对账（运行库）失败，将在下个周期重试");
        }

        var total = 0;
        for (var round = 0; round < 20; round++)
        {
            var delivered = await DrainPendingAsync(DrainBatchSize, ct).ConfigureAwait(false);
            total += delivered;
            if (delivered < DrainBatchSize) break;
        }
        return total;
    }

    /// <summary>把待补偿队列中的记录批量幂等补写入运行库（唯一键：CommandId + EventPhase）。</summary>
    public async Task<int> DrainPendingAsync(int max = DrainBatchSize, CancellationToken ct = default)
    {
        var initial = await _outbox.ListPendingAsync(max, ct).ConfigureAwait(false);
        if (initial.Count == 0) return 0;

        await _deliverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 持锁后重新读取，避免与内联投递或另一轮补偿重复写入。
            var items = await _outbox.ListPendingAsync(max, ct).ConfigureAwait(false);
            if (items.Count == 0) return 0;

            try
            {
                await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                runtime.Database.SetCommandTimeout(InlineCommandTimeoutSeconds);
                var commandIds = items.Select(x => x.Entry.CommandId).Distinct().ToList();
                var existing = await runtime.OperationLogs.AsNoTracking()
                    .Where(x => x.CommandId != null && commandIds.Contains(x.CommandId) && x.EventPhase != null)
                    .Select(x => new { x.CommandId, x.EventPhase })
                    .ToListAsync(ct).ConfigureAwait(false);
                var present = existing.Select(x => (x.CommandId!, x.EventPhase!)).ToHashSet();

                var missing = new List<ControlAuditOutboxItem>();
                var delivered = 0;
                foreach (var item in items)
                {
                    if (present.Contains((item.Entry.CommandId, item.Entry.Phase)))
                    {
                        await _outbox.RemoveAsync(item, ct).ConfigureAwait(false);
                        delivered++;
                    }
                    else
                    {
                        missing.Add(item);
                    }
                }
                if (missing.Count == 0) return delivered;

                foreach (var item in missing)
                {
                    item.Entry.Log.Id = 0;
                    runtime.OperationLogs.Add(item.Entry.Log);
                }

                try
                {
                    await runtime.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                catch (DbUpdateException ex)
                {
                    // 唯一索引冲突说明已被内联投递或并发路径写入：逐条核对后清掉已存在项，其余保留重试。
                    runtime.ChangeTracker.Clear();
                    var nowExisting = await runtime.OperationLogs.AsNoTracking()
                        .Where(x => x.CommandId != null && commandIds.Contains(x.CommandId) && x.EventPhase != null)
                        .Select(x => new { x.CommandId, x.EventPhase })
                        .ToListAsync(ct).ConfigureAwait(false);
                    var nowSet = nowExisting.Select(x => (x.CommandId!, x.EventPhase!)).ToHashSet();
                    foreach (var item in missing)
                    {
                        if (nowSet.Contains((item.Entry.CommandId, item.Entry.Phase)))
                        {
                            await _outbox.RemoveAsync(item, ct).ConfigureAwait(false);
                            delivered++;
                        }
                        else
                        {
                            await _outbox.MarkFailedAsync(item, ex.GetBaseException().Message, ct).ConfigureAwait(false);
                        }
                    }
                    _logger.LogWarning(ex, "控制审计补偿批量入库发生唯一键冲突，已按命令编号+阶段幂等去重");
                    return delivered;
                }

                foreach (var item in missing)
                {
                    await _outbox.RemoveAsync(item, ct).ConfigureAwait(false);
                    delivered++;
                }
                return delivered;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "控制审计补偿入库失败，保留待补偿记录等待运行库恢复：Count={Count}", items.Count);
                foreach (var item in items)
                    await _outbox.MarkFailedAsync(item, ex.GetBaseException().Message, CancellationToken.None).ConfigureAwait(false);
                return 0;
            }
        }
        finally
        {
            _deliverGate.Release();
        }
    }

    /// <summary>由意图审计记录构造 Unknown 结果记录（不重发设备动作）。</summary>
    public static OperationLog BuildUnknownResult(OperationLog intent, string recoveryRunId)
    {
        var action = ResolveResultAction(intent);
        return new OperationLog
        {
            UserId = intent.UserId,
            UserName = intent.UserName,
            Ts = ScadaTime.NowMs(),
            Action = Clip(action, MaxResultActionLength),
            TagId = intent.TagId,
            OldValue = intent.OldValue,
            NewValue = intent.NewValue,
            Result = UnknownResultText,
            TargetType = intent.TargetType,
            TargetId = intent.TargetId,
            Details = BuildUnknownDetails(intent.Details, recoveryRunId),
            Source = intent.Source,
            Reason = intent.Reason,
            CommandId = intent.CommandId,
            CorrelationId = intent.CorrelationId ?? CorrelationContext.Current,
            EventPhase = ControlAuditPhases.Result,
            SourceId = null
        };
    }

    private async Task<bool> TryWriteDirectAsync(OperationLog log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(log.CommandId) || string.IsNullOrWhiteSpace(log.EventPhase)) return false;
        await _deliverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            runtime.Database.SetCommandTimeout(InlineCommandTimeoutSeconds);
            log.Id = 0;
            runtime.OperationLogs.Add(log);
            var started = Stopwatch.GetTimestamp();
            try
            {
                await runtime.SaveChangesAsync(ct).ConfigureAwait(false);
                DatabaseMetrics.Record(DatabaseMetrics.ControlAudit, true, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return true;
            }
            catch (DbUpdateException)
            {
                DatabaseMetrics.Record(DatabaseMetrics.ControlAudit, false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                // 唯一索引（CommandId + EventPhase）冲突：记录已存在即按幂等成功处理。
                runtime.ChangeTracker.Clear();
                return await ExistsAsync(runtime, log.CommandId, log.EventPhase, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                DatabaseMetrics.Record(DatabaseMetrics.ControlAudit, false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "控制审计记录直接入库失败：CommandId={CommandId}, Phase={Phase}", log.CommandId, log.EventPhase);
            return false;
        }
        finally
        {
            _deliverGate.Release();
        }
    }

    private static async Task<bool> ExistsAsync(RuntimeDbContext runtime, string? commandId, string? phase, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(commandId) || string.IsNullOrWhiteSpace(phase)) return false;
        return await runtime.OperationLogs.AsNoTracking()
            .AnyAsync(x => x.CommandId == commandId && x.EventPhase == phase, ct).ConfigureAwait(false);
    }

    // 上一次进程异常退出时留在本地队列里的 Intent：如果结果阶段缺失，补一条 Unknown 结果，等待运行库恢复后一起补写。
    private async Task SynthesizeUnknownFromOutboxAsync(CancellationToken ct)
    {
        var pending = await _outbox.ListPendingAsync(ct: ct).ConfigureAwait(false);
        if (pending.Count == 0) return;
        var resultCommandIds = pending
            .Where(x => x.Entry.Phase == ControlAuditPhases.Result)
            .Select(x => x.Entry.CommandId)
            .ToHashSet(StringComparer.Ordinal);
        var orphanIntents = pending
            .Where(x => x.Entry.Phase == ControlAuditPhases.Intent
                        && !string.Equals(x.Entry.RunId, _outbox.RunId, StringComparison.Ordinal)
                        && !resultCommandIds.Contains(x.Entry.CommandId))
            .ToList();
        if (orphanIntents.Count == 0) return;

        var existingResults = await TryQueryResultCommandIdsAsync(orphanIntents.Select(x => x.Entry.CommandId).ToList(), ct).ConfigureAwait(false);
        foreach (var item in orphanIntents)
        {
            if (existingResults is not null && existingResults.Contains(item.Entry.CommandId)) continue;
            var unknown = BuildUnknownResult(item.Entry.Log, _outbox.RunId);
            try
            {
                await _outbox.EnqueueAsync(unknown, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "无法为遗留控制意图生成 Unknown 补偿记录：CommandId={CommandId}", item.Entry.CommandId);
                await TryWriteDirectAsync(unknown, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    // 运行库里已有 Intent 但没有 Result 的历史记录（服务在设备写入期间退出）：按其它进程/上次启动的意图补 Unknown。
    private async Task SynthesizeUnknownFromDatabaseAsync(CancellationToken ct)
    {
        try
        {
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            runtime.Database.SetCommandTimeout(InlineCommandTimeoutSeconds);
            var runMarker = $"\"runId\":\"{_outbox.RunId}\"";
            var intents = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.EventPhase == ControlAuditPhases.Intent && x.CommandId != null)
                .Where(x => x.Details == null || !x.Details.Contains(runMarker))
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            if (intents.Count == 0) return;

            var commandIds = intents.Select(x => x.CommandId!).Distinct().ToList();
            var withResult = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.EventPhase == ControlAuditPhases.Result && x.CommandId != null && commandIds.Contains(x.CommandId))
                .Select(x => x.CommandId!)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false);
            var hasResult = withResult.ToHashSet(StringComparer.Ordinal);
            foreach (var intent in intents)
            {
                if (hasResult.Contains(intent.CommandId!)) continue;
                var unknown = BuildUnknownResult(intent, _outbox.RunId);
                try
                {
                    await _outbox.EnqueueAsync(unknown, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "无法为运行库孤儿控制意图生成 Unknown 补偿记录：CommandId={CommandId}", intent.CommandId);
                    await TryWriteDirectAsync(unknown, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "运行库暂不可用，控制审计孤儿意图对账留待下个周期");
        }
    }

    private async Task<HashSet<string>?> TryQueryResultCommandIdsAsync(List<string> commandIds, CancellationToken ct)
    {
        if (commandIds.Count == 0) return new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            runtime.Database.SetCommandTimeout(InlineCommandTimeoutSeconds);
            var ids = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.EventPhase == ControlAuditPhases.Result && x.CommandId != null && commandIds.Contains(x.CommandId))
                .Select(x => x.CommandId!)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false);
            return ids.ToHashSet(StringComparer.Ordinal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "查询控制审计结果阶段失败，按结果缺失处理（投递时仍会按幂等键核对）");
            return null;
        }
    }

    private static string ResolveResultAction(OperationLog intent)
    {
        if (!string.IsNullOrWhiteSpace(intent.Details))
        {
            try
            {
                using var document = JsonDocument.Parse(intent.Details);
                if (document.RootElement.TryGetProperty("resultAction", out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } action)
                    return action;
            }
            catch (JsonException) { /* 旧格式或损坏详情退回按动作名推导 */ }
        }
        var raw = intent.Action ?? string.Empty;
        var space = raw.IndexOf(' ');
        var prefix = space > 0 ? raw[..space] : raw;
        var suffix = space > 0 ? raw[(space + 1)..] : string.Empty;
        if (prefix == "控制意图") return string.IsNullOrEmpty(suffix) ? "控制写入" : "控制写入 " + suffix;
        if (prefix.EndsWith("意图", StringComparison.Ordinal))
        {
            var resultPrefix = prefix[..^2];
            return string.IsNullOrEmpty(suffix) ? resultPrefix : resultPrefix + " " + suffix;
        }
        return string.IsNullOrEmpty(suffix) ? "控制结果" : "控制结果 " + suffix;
    }

    private static string BuildUnknownDetails(string? intentDetails, string recoveryRunId)
    {
        JsonObject details;
        try
        {
            details = string.IsNullOrWhiteSpace(intentDetails)
                ? new JsonObject()
                : JsonNode.Parse(intentDetails) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            details = new JsonObject();
        }
        details["eventPhase"] = ControlAuditPhases.Result;
        details["outcome"] = nameof(GatewayCommandOutcome.Unknown);
        details["resultCode"] = "control.command.reconcile_unknown";
        details["recoveredUnknown"] = true;
        details["recoveryRunId"] = recoveryRunId;
        return details.ToJsonString(AuditJson);
    }

    private static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max];
    }
}
