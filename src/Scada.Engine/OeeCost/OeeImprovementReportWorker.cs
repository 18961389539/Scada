using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.OeeCost;

// 月度设备改善报告自动生成：启动后延迟检查一次，此后每小时检查一次；
// 发现上一自然月的报告尚未生成且该月有损失数据时自动生成（已存在则跳过，无数据不写空报告）。备机不运行。
public sealed class OeeImprovementReportWorker(IServiceProvider services, ILogger<OeeImprovementReportWorker> logger) : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (services.GetService<INodeRole>() is not { IsActive: false })
                {
                    var service = services.GetRequiredService<OeeLossCostService>();
                    var created = await service.EnsureMonthlyAsync(ScadaTime.NowMs(), stoppingToken);
                    if (created is not null)
                        logger.LogInformation("已自动生成 {Month} 设备改善报告（估算损失 {Amount} {Currency}）",
                            created.Month, created.Summary.EstimatedLossAmount?.ToString("0.00"), created.Currency);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "月度设备改善报告自动生成失败"); }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}