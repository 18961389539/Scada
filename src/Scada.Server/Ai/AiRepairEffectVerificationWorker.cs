using Microsoft.Extensions.Options;

namespace Scada.Server.Ai;

/// <summary>
/// 维修后效果验证后台任务：定期查询观察窗口已到期的 scheduled 验证记录，用只读诊断重跑并落验证结论。
/// 只调用 AiDiagnosisCaseService.VerifyRepairAsync（内部仅执行只读诊断并写验证记录），不会发起任何控制
/// 请求或网关命令；单条验证失败只记日志，不影响后续轮询。
/// </summary>
public sealed class AiRepairEffectVerificationWorker(
    AiDiagnosisCaseService cases,
    IOptions<AiOptions> options,
    ILogger<AiRepairEffectVerificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollSeconds = Math.Clamp(options.Value.RepairVerifyPollSeconds, 1, 300);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, pollSeconds)), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var due = cases.ListDueRepairVerifications(Scada.Core.Models.ScadaTime.NowMs());
                    foreach (var caseId in due)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        await cases.VerifyRepairAsync(caseId, stoppingToken, dueOnly: true);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "AI 诊断维修效果自动验证轮询失败");
                }
                try { await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        catch (OperationCanceledException) { /* 宿主正常停止 */ }
    }
}