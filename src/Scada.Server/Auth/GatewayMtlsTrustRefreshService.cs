using Microsoft.Extensions.Hosting;

namespace Scada.Server.Auth;

/// <summary>定时热加载网关 mTLS 信任库与独立吊销列表，便于不重启中心完成吊销/轮换。</summary>
public sealed class GatewayMtlsTrustRefreshService(GatewayMtlsTrustStore trust) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        trust.Refresh();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                trust.Refresh();
        }
        catch (OperationCanceledException) { }
    }
}
