using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Auditing;

namespace Scada.Server.Services;

public sealed record ConsistencyCheckResult(string Kind, string Scope, bool Healthy, string Detail, int Affected);
public sealed record ConsistencyRepairResult(string Kind, bool Repaired, string Detail, string CorrelationId);

/// <summary>
/// 跨库一致性检查与幂等修复：覆盖配置库→运行库审计发件箱、网关 Outbox 序号连续性、
/// 控制命令孤立记录。检查只读；修复写审计且按 (kind, correlationId) 幂等，重复执行不产生重复数据。
/// </summary>
public sealed class ConsistencyService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    AuditOutboxDrainer outboxDrainer,
    WorkerHealthRegistry workers,
    ILogger<ConsistencyService> logger)
{
    public const string AuditOutboxStale = "AuditOutboxStale";
    public const string GatewayInboxSequenceGap = "GatewayInboxSequenceGap";
    public const string ControlCommandOrphan = "ControlCommandOrphan";
    public static readonly string[] KnownKinds = [AuditOutboxStale, GatewayInboxSequenceGap, ControlCommandOrphan];

    private static readonly TimeSpan OutboxStaleAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ControlOrphanAfter = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<ConsistencyCheckResult>> CheckAllAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ConsistencyCheckResult>();
        foreach (var kind in KnownKinds)
            results.Add(await CheckAsync(kind, cancellationToken));
        return results;
    }

    public async Task<ConsistencyCheckResult> CheckAsync(string kind, CancellationToken cancellationToken = default)
    {
        try
        {
            return kind switch
            {
                AuditOutboxStale => await CheckOutboxAsync(cancellationToken),
                GatewayInboxSequenceGap => await CheckGatewaySequenceAsync(cancellationToken),
                ControlCommandOrphan => await CheckOrphanCommandsAsync(cancellationToken),
                _ => new ConsistencyCheckResult(kind, "unknown", false, "未知检查类型", 0)
            };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "一致性检查 {Kind} 失败", kind);
            return new ConsistencyCheckResult(kind, "error", false, ex.Message, 0);
        }
    }

    public async Task<ConsistencyRepairResult> RepairAsync(string kind, string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        var id = CorrelationContext.Normalize(correlationId) ?? CorrelationContext.Current ?? CorrelationContext.NewId();
        var check = await CheckAsync(kind, cancellationToken);
        if (check.Healthy)
            return new ConsistencyRepairResult(kind, true, "无需修复：检查已一致", id);

        string detail;
        bool repaired;
        switch (kind)
        {
            case AuditOutboxStale:
                var drained = await outboxDrainer.DrainAsync(AuditOutboxDrainer.BatchSize, 10, cancellationToken);
                var after = await CheckAsync(kind, cancellationToken);
                repaired = after.Healthy;
                detail = $"补投 {drained} 条审计发件箱记录；{after.Detail}";
                break;
            case ControlCommandOrphan:
                await using (var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken))
                {
                    var cutoff = ScadaTime.NowMs() - (long)ControlOrphanAfter.TotalMilliseconds;
                    var orphans = await runtime.LocalControlCommands
                        .Where(x => x.State == "Pending" && x.CreatedTs < cutoff)
                        .ToListAsync(cancellationToken);
                    foreach (var command in orphans)
                    {
                        command.State = "Failed";
                        command.ErrorCode = "orphan_timeout";
                        command.CompletedTs = ScadaTime.NowMs();
                    }
                    if (orphans.Count > 0) await runtime.SaveChangesAsync(cancellationToken);
                    detail = $"收敛 {orphans.Count} 条超时未确认命令（不重复下发）";
                }
                repaired = (await CheckAsync(kind, cancellationToken)).Healthy;
                break;
            case GatewayInboxSequenceGap:
                // 序号缺口不能凭空补造数据：只记录可查询的对账结论，由网关按序号重传。
                repaired = false;
                detail = $"已记录网关序号缺口等待网关重传，未写入任何替代数据：{check.Detail}";
                break;
            default:
                return new ConsistencyRepairResult(kind, false, "未知检查类型，未执行修复", id);
        }

        await RecordAndAuditAsync(kind, check, repaired, detail, id, cancellationToken);
        return new ConsistencyRepairResult(kind, repaired, detail, id);
    }

    private async Task<ConsistencyCheckResult> CheckOutboxAsync(CancellationToken cancellationToken)
    {
        await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
        var cutoff = ScadaTime.NowMs() - (long)OutboxStaleAfter.TotalMilliseconds;
        var stale = await config.AuditOutbox.AsNoTracking()
            .CountAsync(x => x.CreatedTs < cutoff && x.Attempts > 0, cancellationToken);
        return new ConsistencyCheckResult(AuditOutboxStale, "config→runtime", stale == 0,
            stale == 0 ? "审计发件箱无超时积压" : $"审计发件箱有 {stale} 条超过 5 分钟未投递", stale);
    }

    private async Task<ConsistencyCheckResult> CheckGatewaySequenceAsync(CancellationToken cancellationToken)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var rows = await runtime.GatewayInbox.AsNoTracking()
            .Where(x => x.DeadLetteredTs == null)
            .Select(x => new { x.GatewayId, x.StreamId, x.Sequence })
            .ToListAsync(cancellationToken);
        var last = new Dictionary<(int, Guid), long>();
        var gaps = 0;
        foreach (var row in rows.OrderBy(x => x.GatewayId).ThenBy(x => x.StreamId).ThenBy(x => x.Sequence))
        {
            var key = (row.GatewayId, row.StreamId);
            if (last.TryGetValue(key, out var previous) && row.Sequence != previous + 1) gaps++;
            last[key] = row.Sequence;
        }
        return new ConsistencyCheckResult(GatewayInboxSequenceGap, "gateway→center", gaps == 0,
            gaps == 0 ? "网关收件序号连续" : $"检测到 {gaps} 处网关 Outbox 序号缺口", gaps);
    }

    private async Task<ConsistencyCheckResult> CheckOrphanCommandsAsync(CancellationToken cancellationToken)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var cutoff = ScadaTime.NowMs() - (long)ControlOrphanAfter.TotalMilliseconds;
        var count = await runtime.LocalControlCommands.AsNoTracking()
            .CountAsync(x => x.State == "Pending" && x.CreatedTs < cutoff, cancellationToken);
        return new ConsistencyCheckResult(ControlCommandOrphan, "control→audit", count == 0,
            count == 0 ? "无超时未确认控制命令" : $"检测到 {count} 条超过 10 分钟仍 Pending 的控制命令", count);
    }

    private async Task RecordAndAuditAsync(string kind, ConsistencyCheckResult check, bool repaired, string detail,
        string correlationId, CancellationToken cancellationToken)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var now = ScadaTime.NowMs();
        var record = await runtime.ConsistencyChecks.FirstOrDefaultAsync(x => x.CheckKind == kind, cancellationToken);
        if (record is null)
        {
            runtime.ConsistencyChecks.Add(new ConsistencyCheckRecord
            {
                CheckKind = kind, Scope = check.Scope, Status = repaired ? "repaired" : "issue",
                Detail = detail, CorrelationId = correlationId, DetectedTs = now,
                RepairedTs = repaired ? now : null, RepairCount = 1
            });
        }
        else
        {
            record.Status = repaired ? "repaired" : "issue";
            record.Detail = detail;
            record.CorrelationId = correlationId;
            record.DetectedTs = now;
            if (repaired) record.RepairedTs = now;
            record.RepairCount++;
        }
        // CommandId + EventPhase 唯一索引保证同一 CorrelationId 的修复审计只落一行。
        var auditKey = $"consistency-repair:{correlationId}:{kind}";
        var exists = await runtime.OperationLogs.AsNoTracking()
            .AnyAsync(x => x.CommandId == auditKey && x.EventPhase == "repaired", cancellationToken);
        if (!exists)
        {
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = "system", Ts = now, Action = "跨库一致性修复", Result = repaired ? "成功" : "已记录待重传",
                TargetType = "ConsistencyCheck", TargetId = kind, Details = detail,
                Source = "consistency-reconciler", CommandId = auditKey, EventPhase = "repaired",
                CorrelationId = correlationId
            });
        }
        await runtime.SaveChangesAsync(cancellationToken);
        workers.RecordSuccess(nameof(ConsistencyReconciliationWorker));
    }
}
