using Microsoft.Extensions.Hosting;

namespace Scada.Gateway.Hosting;

/// <summary>定时检查网关客户端证书热轮换与到期预警。</summary>
public sealed class GatewayCertificateMonitorService(GatewayClientCertificateSource certificates) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        certificates.Refresh();
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                certificates.Refresh();
        }
        catch (OperationCanceledException) { }
    }
}
