using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Models;

namespace Scada.Data.Auditing;

/// <summary>隔离记录修复重放的结果。</summary>
public enum AuditDeadLetterReplayOutcome
{
    /// <summary>载荷有效，已写入（或确认已存在）对应的操作日志，并标记隔离记录已处理。</summary>
    Replayed,
    NotFound,
    AlreadyResolved,
    /// <summary>提供的修复载荷仍无法反序列化，隔离记录保留未处理状态。</summary>
    InvalidPayload
}

public sealed record AuditDeadLetterReplayResult(AuditDeadLetterReplayOutcome Outcome, string? Error = null);

/// <summary>
/// 审计隔离区的运维入口：列出未处理的损坏记录、修复载荷后重放。
/// 隔离记录包含原始审计载荷，只供系统管理/维护通道使用，不接入普通操作日志查询（/api/logs 只读 OperationLog）。
///
/// 重放幂等：继续用原发件箱行号 <see cref="AuditDeadLetter.SourceId"/> 作为 OperationLog.SourceId。
/// 运行库已有同 SourceId 的日志时不再写入；写日志成功但标记已处理前进程退出，再次重放也只标记处理、不重复写日志。
/// </summary>
public sealed class AuditDeadLetterService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    AuditOutboxHealthState health,
    ILogger<AuditDeadLetterService> logger)
{
    private const int MaxListTake = 200;

    /// <summary>列出隔离记录（默认只列未处理），按隔离时间倒序。</summary>
    public async Task<IReadOnlyList<AuditDeadLetter>> ListAsync(bool includeResolved, int take, CancellationToken cancellationToken)
    {
        await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
        var query = config.Set<AuditDeadLetter>().AsNoTracking();
        if (!includeResolved) query = query.Where(x => !x.Resolved);
        return await query
            .OrderByDescending(x => x.FailedTs).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, MaxListTake))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// 修复并重放一条隔离记录。<paramref name="correctedPayload"/> 为空时尝试重放原始载荷；
    /// 修复后的载荷必须能反序列化为 OperationLog。
    /// </summary>
    public async Task<AuditDeadLetterReplayResult> ReplayAsync(long id, string? correctedPayload, CancellationToken cancellationToken)
    {
        await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
        var letter = await config.Set<AuditDeadLetter>().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (letter is null) return new(AuditDeadLetterReplayOutcome.NotFound);
        if (letter.Resolved) return new(AuditDeadLetterReplayOutcome.AlreadyResolved);

        var payload = correctedPayload ?? letter.Payload;
        if (!AuditOutboxDrainer.TryDeserialize(payload, out var log, out var error))
        {
            // 修复后的载荷仍无法解析：只记一次重放尝试，保留原始载荷与失败原因，继续告警。
            letter.RetryCount++;
            await config.SaveChangesAsync(cancellationToken);
            return new(AuditDeadLetterReplayOutcome.InvalidPayload, error);
        }

        // 与发件箱投递共用同一个幂等键：同一源发件箱行最多生成一条有效日志。
        log.SourceId = letter.SourceId;
        await DeliverOnceAsync(log, cancellationToken);

        // 运行库已确认存在该 SourceId 的日志后才标记已处理；两步之间崩溃时再次重放只会补标记。
        letter.Resolved = true;
        letter.ResolvedTs = ScadaTime.NowMs();
        letter.RetryCount++;
        await config.SaveChangesAsync(cancellationToken);
        await RefreshHealthAsync(cancellationToken);
        logger.LogInformation("审计隔离记录已修复重放：隔离编号 {DeadLetterId}，源发件箱行 {SourceId}", id, letter.SourceId);
        return new(AuditDeadLetterReplayOutcome.Replayed);
    }

    private async Task DeliverOnceAsync(OperationLog log, CancellationToken cancellationToken)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        if (await runtime.OperationLogs.AsNoTracking().AnyAsync(x => x.SourceId == log.SourceId, cancellationToken)) return;
        runtime.OperationLogs.Add(log);
        try
        {
            await runtime.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // 并发重放或唯一索引兜底：另一个请求已写入同一 SourceId 时按已投递处理，否则原样抛出。
            runtime.Entry(log).State = EntityState.Detached;
            if (!await runtime.OperationLogs.AsNoTracking().AnyAsync(x => x.SourceId == log.SourceId, cancellationToken)) throw;
        }
    }

    private async Task RefreshHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
            var stats = await config.Set<AuditDeadLetter>().AsNoTracking()
                .Where(x => !x.Resolved)
                .GroupBy(_ => 1)
                .Select(g => new { Count = g.Count(), Oldest = g.Min(x => x.FailedTs) })
                .FirstOrDefaultAsync(cancellationToken);
            health.RecordDeadLetters(stats?.Count ?? 0, stats?.Oldest ?? 0);
        }
        catch (Exception ex)
        {
            // 统计刷新失败不影响已经完成的重放；后台投递器下一轮还会刷新。
            logger.LogDebug(ex, "刷新审计隔离区统计失败");
        }
    }
}