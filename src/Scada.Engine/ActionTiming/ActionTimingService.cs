using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;
using Scada.Engine.Realtime;

namespace Scada.Engine.ActionTiming;

/// <summary>
/// 动作时序后台服务：通过严格 FIFO 租约消费实时总线，不合并中间值、不写 PLC。
/// 配置热加载、超时巡检与异常快照刷新在同一处驱动。
/// </summary>
public sealed class ActionTimingService(
    RealtimeBus bus,
    ActionTimingRecorder recorder,
    ActionTimingConfigStore store,
    ActionTimingOptions options,
    ILogger<ActionTimingService> logger) : BackgroundService
{
    private ActionTimingSnapshot _snapshot = new(0, true, [], [], [], [], 0);
    private long _lastDropped;

    public ActionTimingSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public void Reload()
    {
        var definitions = store.Load();
        recorder.LoadDefinitions(definitions);
        logger.LogInformation("动作时序分析已加载 {Count} 个动作定义", definitions.Count);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Reload();
        using var lease = bus.Subscribe("action-timing", out var reader);
        var readLoop = Task.Run(async () =>
        {
            try
            {
                await foreach (var value in reader.ReadAllAsync(stoppingToken))
                {
                    recorder.Observe(value);
                    var dropped = bus.Subscriptions.FirstOrDefault(x => x.Name == "action-timing")?.Dropped ?? 0;
                    if (dropped > _lastDropped)
                    {
                        recorder.ReportBusDrop(dropped - _lastDropped);
                        _lastDropped = dropped;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }, stoppingToken);

        var timerLoop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(50, options.TimeoutScanMs)));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    var now = ScadaTime.NowMs();
                    if (store.HasChanged()) Reload();
                    recorder.ScanTimeouts(now);
                    Volatile.Write(ref _snapshot, recorder.Analyze(now));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }, stoppingToken);

        await Task.WhenAll(readLoop, timerLoop);
    }
}
