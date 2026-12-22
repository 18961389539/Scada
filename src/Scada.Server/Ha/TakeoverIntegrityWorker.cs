using Scada.Core.Models;

namespace Scada.Server.Ha;

/// <summary>
/// 接管后自动执行完整性核对任务的后台循环。
/// 接管置主时 <see cref="HaCoordinator"/> 已在业务写入前记录基线并创建 pending 任务；
/// 这里在接管稳定一小段时间后（给运行库收口/租约切换留一拍）执行核对并生成差异报告。
/// 单次核对很轻（只读聚合查询 + 少量历史文件 tail 摘要），由独立的 <see cref="TakeoverIntegrityService"/> 串行执行。
/// </summary>
public sealed class TakeoverIntegrityWorker : BackgroundService
{
    /// <summary>接管后等待多久再执行首次核对，避免与运行库收口（Running → Unknown）和首拍任务竞争。</summary>
    public const int SettleMs = 1500;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly TakeoverIntegrityService _service;
    private readonly ILogger<TakeoverIntegrityWorker> _logger;

    public TakeoverIntegrityWorker(TakeoverIntegrityService service, ILogger<TakeoverIntegrityWorker> logger)
    {
        _service = service;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    var pending = _service.PendingReports;
                    if (pending.Count == 0) continue;
                    var age = ScadaTime.NowMs() - pending[^1].CreatedTs;
                    if (age >= 0 && age < SettleMs)
                        await Task.Delay((int)(SettleMs - age), stoppingToken).ConfigureAwait(false);
                    await _service.RunPendingAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "接管完整性核对后台任务失败，将在下一拍重试");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常停止。
        }
    }
}