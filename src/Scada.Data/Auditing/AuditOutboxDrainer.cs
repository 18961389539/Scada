using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Models;

namespace Scada.Data.Auditing;

/// <summary>
/// 把配置库里的审计发件箱搬到运行库。三条约束：
/// 1. 只搬运、不阻塞业务：内联尝试给短超时，搬不动就留在发件箱等后台重试；
/// 2. 重复投递不会写出重复审计：OperationLog.SourceId 上有唯一索引，投递前先查已存在的 SourceId；
/// 3. 永远不抛：调用方是拦截器，审计失败不能回滚已提交的业务写入。
/// </summary>
    // SemaphoreSlim 只有用到 AvailableWaitHandle 才分配内核句柄；本类只用 WaitAsync/Release，
    // 没有需要释放的非托管资源，CA1001 在这里是误报。
    [SuppressMessage("Microsoft.Usage", "CA1001:Types that own disposable fields should be disposable", Justification = "SemaphoreSlim 仅使用 WaitAsync/Release，不分配等待句柄")]
public sealed class AuditOutboxDrainer(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    AuditOutboxHealthState health,
    ILogger<AuditOutboxDrainer> logger)
{
    public const int BatchSize = 200;
    // 内联尝试的命令超时：运行库被报警写入占住时，配置保存最多等这么久，剩下的交给后台。
    public const int InlineTimeoutSeconds = 2;
    private const int MaxBackoffSeconds = 3600;

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 内联尝试：拿不到闸（已有 drain 在跑）就直接让后台接手。
    /// 只把行投到运行库，**绝不写配置库**——删发件箱行、写退避都要拿配置库写锁，
    /// 而调用方此刻常常还开着自己的事务（端点 BeginTransactionAsync 尚未 Commit），
    /// 另开一条连接去写会一直等到命令超时，把配置保存拖成 30 秒的 HTTP 超时。
    /// </summary>
    public async Task<bool> TryDrainAsync(int maxRows, int commandTimeoutSeconds, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken)) return false;
        try
        {
            return await DeliverOnlyAsync(maxRows, commandTimeoutSeconds, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> DeliverOnlyAsync(int maxRows, int commandTimeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
            if (commandTimeoutSeconds > 0) config.Database.SetCommandTimeout(commandTimeoutSeconds);
            var rows = await config.Set<AuditOutboxEntry>().AsNoTracking()
                .Where(x => x.NextAttemptTs <= ScadaTime.NowMs())
                .OrderBy(x => x.Id).Take(maxRows)
                .ToListAsync(cancellationToken);
            await RefreshHealthAsync(config, cancellationToken);
            if (rows.Count == 0) { health.RecordSuccess(ScadaTime.NowMs()); return true; }
            var batch = Read(rows);
            if (batch.Logs.Count > 0) await DeliverAsync(batch.Logs, commandTimeoutSeconds, cancellationToken);
            // 行留着：后台 DrainAsync 会按 SourceId 查重后安全删掉有效行、把损坏行移入隔离区，
            // 不会写出重复审计，也不会因为一条坏载荷把整批原始记录删掉。
            health.RecordSuccess(ScadaTime.NowMs());
            return true;
        }
        catch (Exception ex)
        {
            // 运行库被锁是常态（报警风暴），内联失败只影响时效；后台会带退避重试。
            // 这里连退避都不写：写退避同样要抢配置库写锁。
            health.RecordFailure(ScadaTime.NowMs(), ex.Message);
            // 运行库写不进去时配置库通常还能读：把“最老积压了多久”刷新出来给健康告警和指标。
            await TryRefreshBacklogAsync();
            logger.LogDebug(ex, "审计内联投递未完成，等待后台补投");
            return false;
        }
    }

    /// <summary>后台调用：允许排队等待闸，投递成功后才删行。</summary>
    public async Task<bool> DrainAsync(int maxRows, int commandTimeoutSeconds, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await DrainCoreAsync(maxRows, commandTimeoutSeconds, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> DrainCoreAsync(int maxRows, int commandTimeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
            if (commandTimeoutSeconds > 0) config.Database.SetCommandTimeout(commandTimeoutSeconds);
            var now = ScadaTime.NowMs();
            var rows = await config.Set<AuditOutboxEntry>()
                .Where(x => x.NextAttemptTs <= now)
                .OrderBy(x => x.Id)
                .Take(maxRows)
                .ToListAsync(cancellationToken);
            await RefreshHealthAsync(config, cancellationToken);
            if (rows.Count == 0) { health.RecordSuccess(ScadaTime.NowMs()); return true; }

            var batch = Read(rows);
            if (batch.Logs.Count > 0) await DeliverAsync(batch.Logs, commandTimeoutSeconds, cancellationToken);

            // 有效记录已写入运行库（已存在同 SourceId 的视为已投递）；损坏记录与删除原发件箱行
            // 必须在同一个配置库事务里提交：隔离区写入失败时 SaveChanges 整体回滚，
            // 原始发件箱行一条不删，下一轮重试（有效记录靠 SourceId 查重不会写出重复审计）。
            var failedTs = ScadaTime.NowMs();
            foreach (var corrupt in batch.Corrupt)
            {
                config.Set<AuditDeadLetter>().Add(new AuditDeadLetter
                {
                    SourceId = corrupt.Row.Id,
                    Payload = corrupt.Row.Payload,
                    ErrorMessage = Truncate(string.IsNullOrWhiteSpace(corrupt.Error) ? "审计载荷反序列化失败" : corrupt.Error, 500),
                    FailedTs = failedTs,
                    RetryCount = 0,
                    Resolved = false
                });
            }
            config.Set<AuditOutboxEntry>().RemoveRange(rows);
            await config.SaveChangesAsync(cancellationToken);
            await RefreshHealthAsync(config, cancellationToken);
            health.RecordSuccess(ScadaTime.NowMs());
            return true;
        }
        catch (Exception ex)
        {
            health.RecordFailure(ScadaTime.NowMs(), ex.Message);
            await TryRefreshBacklogAsync();
            logger.LogWarning(ex, "审计发件箱投递失败，已留待重试");
            await BackoffAsync(maxRows, ex, cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// 统计发件箱里所有尚未投递的行（包括处于退避等待中的）：最老一条的写入时间与总条数。
    /// 不做过滤是为了让“最老积压时间”反映真实等待时长，而不是本轮可投递批次的最小值。
    /// </summary>
    private async Task RefreshBacklogAsync(ConfigDbContext config, CancellationToken cancellationToken)
    {
        var backlog = await config.Set<AuditOutboxEntry>().AsNoTracking()
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(x => x.CreatedTs) })
            .FirstOrDefaultAsync(cancellationToken);
        health.RecordBacklog(backlog?.Oldest ?? 0, backlog?.Count ?? 0);
    }

    /// <summary>刷新健康快照：发件箱积压水位 + 隔离区未处理损坏记录数。只读，不参与投递事务。</summary>
    private async Task RefreshHealthAsync(ConfigDbContext config, CancellationToken cancellationToken)
    {
        await RefreshBacklogAsync(config, cancellationToken);
        var deadLetters = await config.Set<AuditDeadLetter>().AsNoTracking()
            .Where(x => !x.Resolved)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(x => x.FailedTs) })
            .FirstOrDefaultAsync(cancellationToken);
        health.RecordDeadLetters(deadLetters?.Count ?? 0, deadLetters?.Oldest ?? 0);
    }

    /// <summary>失败路径的尽力刷新：配置库都读不到时保留上一次快照，不让统计反过来影响投递。</summary>
    private async Task TryRefreshBacklogAsync()
    {
        try
        {
            await using var config = await configFactory.CreateDbContextAsync(CancellationToken.None);
            config.Database.SetCommandTimeout(InlineTimeoutSeconds);
            await RefreshHealthAsync(config, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "刷新审计发件箱积压水位失败");
        }
    }

    private async Task DeliverAsync(List<OperationLog> logs, int commandTimeoutSeconds, CancellationToken cancellationToken)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        if (commandTimeoutSeconds > 0) runtime.Database.SetCommandTimeout(commandTimeoutSeconds);

        // 崩溃后重试时这些行可能已经写过：先按 SourceId 查重，避免重复审计。
        var ids = logs.Where(x => x.SourceId is not null).Select(x => x.SourceId!.Value).ToArray();
        var seen = ids.Length == 0
            ? []
            : await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.SourceId != null && ids.Contains(x.SourceId.Value))
                .Select(x => x.SourceId!.Value)
                .ToListAsync(cancellationToken);
        var delivered = seen.Count == 0 ? logs : logs.Where(x => x.SourceId is null || !seen.Contains(x.SourceId.Value)).ToList();
        if (delivered.Count == 0) return;

        runtime.OperationLogs.AddRange(delivered);
        await runtime.SaveChangesAsync(cancellationToken);
    }

    private async Task BackoffAsync(int maxRows, Exception error, CancellationToken cancellationToken)
    {
        try
        {
            await using var config = await configFactory.CreateDbContextAsync(cancellationToken);
            config.Database.SetCommandTimeout(5);
            var now = ScadaTime.NowMs();
            var rows = await config.Set<AuditOutboxEntry>()
                .Where(x => x.NextAttemptTs <= now)
                .OrderBy(x => x.Id)
                .Take(maxRows)
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                row.Attempts++;
                var delay = Math.Min(MaxBackoffSeconds, 5 * (1 << Math.Min(row.Attempts, 10)));
                row.NextAttemptTs = now + delay * 1000L;
                row.LastError = Truncate(error.Message, 500);
            }
            if (rows.Count > 0) await config.SaveChangesAsync(cancellationToken);
        }
        catch (Exception backoffError)
        {
            // 连退避都写不进去（配置库被锁），下一轮后台任务会再试；这里只记录。
            logger.LogDebug(backoffError, "审计发件箱退避写入失败");
        }
    }

    private sealed record CorruptRow(AuditOutboxEntry Row, string? Error);

    private sealed record ParsedBatch(List<OperationLog> Logs, List<CorruptRow> Corrupt);

    private static ParsedBatch Read(IEnumerable<AuditOutboxEntry> rows)
    {
        var logs = new List<OperationLog>();
        var corrupt = new List<CorruptRow>();
        foreach (var row in rows)
        {
            if (!TryDeserialize(row.Payload, out var log, out var error))
            {
                // 解析失败的行不能悄悄跳过：收集起来交给 DrainCoreAsync 移入隔离区。
                corrupt.Add(new CorruptRow(row, error));
                continue;
            }
            // 幂等键就在这里赋值：发件箱行号在写入时还不知道（自增主键），
            // 但在投递时是稳定的，重复投递会被 OperationLog.SourceId 上的唯一索引挡住。
            log.SourceId = row.Id;
            logs.Add(log);
        }
        return new ParsedBatch(logs, corrupt);
    }

    /// <summary>
    /// 把发件箱载荷解析成审计日志。解析失败不抛异常，由调用方决定是隔离（后台投递器）
    /// 还是跳过留给后台（内联/直接投递路径，不能写配置库）。
    /// </summary>
    internal static bool TryDeserialize(string? payload, [NotNullWhen(true)] out OperationLog? log, [NotNullWhen(false)] out string? error)
    {
        log = null;
        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "审计载荷为空";
            return false;
        }
        try
        {
            log = JsonSerializer.Deserialize<OperationLog>(payload, PayloadJson);
            if (log is not null)
            {
                // 载荷里的主键与来源编号不可信：日志主键由运行库生成，幂等键由调用方按发件箱行号/隔离源行号赋值。
                log.Id = 0;
                log.SourceId = 0;
                error = null;
                return true;
            }
            error = "审计载荷反序列化结果为空";
            return false;
        }
        catch (JsonException ex)
        {
            log = null;
            error = string.IsNullOrWhiteSpace(ex.Message) ? "审计载荷 JSON 解析失败" : ex.Message;
            return false;
        }
        catch (NotSupportedException ex)
        {
            log = null;
            error = string.IsNullOrWhiteSpace(ex.Message) ? "审计载荷类型不受支持" : ex.Message;
            return false;
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
