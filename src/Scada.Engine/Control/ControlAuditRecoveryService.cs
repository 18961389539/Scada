using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Scada.Engine.Control;

/// <summary>
/// 控制审计补偿后台服务：启动时立即扫描一次，之后每 5 秒轮询待补偿队列，
/// 运行库恢复后自动补写（远小于 60 秒验收窗口）。依赖只有 <see cref="ControlAuditService"/>，
/// 不持有采集/控制通道，结构上保证补偿期间不会重新执行任何设备动作。
/// </summary>
public sealed class ControlAuditRecoveryService : BackgroundService
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    private readonly ControlAuditService _audit;
    private readonly ILogger<ControlAuditRecoveryService> _logger;
    private readonly TimeSpan _interval;
    private long _lastRunTs;
    private int _lastDelivered;

    public ControlAuditRecoveryService(ControlAuditService audit, ILogger<ControlAuditRecoveryService>? logger = null, TimeSpan? interval = null)
    {
        _audit = audit;
        _logger = logger ?? NullLogger<ControlAuditRecoveryService>.Instance;
        _interval = interval is { TotalMilliseconds: > 0 } value ? value : DefaultInterval;
    }

    public long LastRunTs => Interlocked.Read(ref _lastRunTs);

    public int LastDelivered => Volatile.Read(ref _lastDelivered);

    /// <summary>执行一轮对账与补写（测试与运维手动触发入口）。</summary>
    public async Task<int> RecoverOnceAsync(CancellationToken ct = default)
    {
        var delivered = await _audit.RecoverPendingAsync(ct).ConfigureAwait(false);
        Interlocked.Exchange(ref _lastDelivered, delivered);
        Interlocked.Exchange(ref _lastRunTs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (delivered > 0)
            _logger.LogInformation("控制审计补偿完成：本轮补写 {Delivered} 条", delivered);
        return delivered;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunSafelyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await RunSafelyAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常停止。
        }
    }

    private async Task RunSafelyAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "控制审计补偿轮询异常，将在下个周期重试");
        }
    }
}