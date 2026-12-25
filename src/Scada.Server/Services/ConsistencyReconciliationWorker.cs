using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Server.Services;

/// <summary>后台只读对账：周期执行一致性检查并把最新结果写入 ConsistencyChecks 表；不自动修复。</summary>
public sealed class ConsistencyReconciliationWorker(
    ConsistencyService consistency,
    IDbContextFactory<Scada.Data.RuntimeDbContext> factory,
    WorkerHealthRegistry workers,
    IOptions<Scada.Core.Options.ScadaSettings> settings,
    ILogger<ConsistencyReconciliationWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await workers.RunTickAsync(nameof(ConsistencyReconciliationWorker),
                    ct => SweepAsync(ct), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var results = await consistency.CheckAllAsync(cancellationToken);
        var now = ScadaTime.NowMs();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var changed = 0;
        foreach (var result in results)
        {
            var record = await db.ConsistencyChecks.FirstOrDefaultAsync(
                x => x.CheckKind == result.Kind, cancellationToken);
            var status = result.Healthy ? "ok" : "issue";
            if (record is not null && record.Status == status && record.Detail == result.Detail) continue;
            if (record is null)
            {
                db.ConsistencyChecks.Add(new Scada.Core.Entities.ConsistencyCheckRecord
                {
                    CheckKind = result.Kind, Scope = result.Scope, Status = status,
                    Detail = result.Detail, CorrelationId = CorrelationContext.Current ?? "reconciler",
                    DetectedTs = now
                });
            }
            else
            {
                record.Scope = result.Scope;
                record.Status = status;
                record.Detail = result.Detail;
                record.DetectedTs = now;
            }
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(cancellationToken);
        if (changed > 0) logger.LogWarning("跨库对账发现 {Count} 项状态变化", changed);
        return changed;
    }
}
