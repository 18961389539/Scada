using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;

namespace Scada.Data;

/// <summary>
/// 跨节点授权版本监听：每 200ms 读一次单行版本号，发现新版本即失效本地缓存并预重建。
/// SQLite WAL 下并发读不阻塞写入，也不需要 Redis 等额外中间件；
/// Redis Pub/Sub、SignalR 管理消息、网关广播可由 <see cref="IAuthorizationChangePublisher"/> 并行接入。
/// </summary>
public sealed class AuthorizationModelVersionWatcher(
    AccessModelProvider provider,
    IAuthorizationVersionSource versionSource,
    ILogger<AuthorizationModelVersionWatcher> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await SweepOnceAsync(stoppingToken);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await SweepOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<bool> SweepOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var snapshot = await versionSource.ReadAsync(cancellationToken);
            return await provider.ApplyExternalVersionAsync(snapshot, null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "授权模型版本检查失败，清除本地缓存并按 fail-closed 处理");
            provider.Invalidate("version-watch-error");
            return false;
        }
    }
}
