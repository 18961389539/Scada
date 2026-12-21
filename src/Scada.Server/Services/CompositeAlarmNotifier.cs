using Scada.Core.Entities;
using Scada.Core.Interfaces;

namespace Scada.Server.Services;

// 一个报警要同时走站内推送、旧版 webhook 唤醒、通知分发唤醒与声光联动；各通道互相隔离，
// 任一通道异常、变慢或取消都不能阻塞其余通道，更不能打断采集。
// 持久化通知事件已在报警事务中提交，分发器只把这里的调用当作尽快处理的唤醒信号。
public sealed class CompositeAlarmNotifier : IAlarmNotifier
{
    private readonly IReadOnlyList<IAlarmNotifier> _notifiers;
    private readonly ILogger<CompositeAlarmNotifier> _logger;

    public CompositeAlarmNotifier(IEnumerable<IAlarmNotifier> notifiers, ILogger<CompositeAlarmNotifier> logger)
    {
        _notifiers = notifiers.ToList();
        _logger = logger;
    }

    public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default) =>
        Task.WhenAll(_notifiers.Select(notifier => PublishOneAsync(notifier, alarm, action, cancellationToken)));

    private async Task PublishOneAsync(IAlarmNotifier notifier, AlarmEvent alarm, string action, CancellationToken cancellationToken)
    {
        try
        {
            await notifier.PublishAlarmAsync(alarm, action, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 宿主停止时其他通道可能已取消；持久化事件仍在库中，重启后由分发器恢复。
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "报警通知通道 {Notifier} 发送失败，其余通道继续", notifier.GetType().Name);
        }
    }
}
