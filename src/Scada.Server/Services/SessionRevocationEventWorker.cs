using Microsoft.EntityFrameworkCore;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Services;

/// <summary>
/// 跨节点撤销消费：每 2 秒读取 RuntimeDb 中的撤销事件，并断开本节点命中的 SignalR 连接。
/// 事件消费幂等；节点重启从 0 号事件重放近期记录，不依赖本地游标文件。
/// </summary>
public sealed class SessionRevocationEventWorker(
    ISessionEventBus eventBus,
    SessionRegistry sessions,
    IDbContextFactory<RuntimeDbContext> factory,
    ILogger<SessionRevocationEventWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private long _lastId;
    private int _tick;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var aborted = await SweepAsync(stoppingToken);
                    if (aborted > 0) logger.LogInformation("跨节点撤销：断开 {Count} 个本地实时连接", aborted);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "跨节点撤销事件读取失败，下个周期重试");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        var notices = await eventBus.ReadAfterAsync(_lastId, cancellationToken);
        var aborted = 0;
        foreach (var notice in notices)
        {
            if (notice.Kind == "user" && int.TryParse(notice.Target, out var userId))
                aborted += sessions.RevokeUser(userId);
            else if (notice.Kind == "session")
                aborted += sessions.RevokeSession(notice.Target);
            _lastId = Math.Max(_lastId, notice.Id);
        }
        if (++_tick % 30 == 0)
        {
            var cutoff = Scada.Core.Models.ScadaTime.NowMs() - (long)TimeSpan.FromHours(1).TotalMilliseconds;
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await db.AuthSessionRevocationEvents.Where(x => x.CreatedTs < cutoff).ExecuteDeleteAsync(cancellationToken);
        }
        return aborted;
    }
}
