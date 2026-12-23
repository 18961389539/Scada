using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.ActionTiming;

/// <summary>
/// 动作时序后台服务：通过严格 FIFO 租约消费实时总线，不合并中间值、不写 PLC。
/// 配置热加载、超时巡检与异常快照刷新在同一处驱动。
/// 读循环内只做样本判定；丢包计数、延迟/分配速率与快照刷新按 DiagnosticsIntervalMs 低频汇总，
/// 订阅计数直接读租约自身，不在高频路径上重建和排序订阅列表。
/// </summary>
public sealed class ActionTimingService(
    IRealtimeBus bus,
    ActionTimingRecorder recorder,
    ActionTimingConfigStore store,
    ActionTimingOptions options,
    ILogger<ActionTimingService> logger) : BackgroundService
{
    public const string SubscriptionName = "action-timing";

    private ActionTimingSnapshot _snapshot = new(0, true, [], [], [], [], 0);
    private IRealtimeSubscription? _subscription;
    private int _running;
    private long _lastDropped;
    private long _samplesProcessed;
    private long _observeTicksTotal;
    private long _observeTicksMax;
    private long _allocatedBytes;
    private long _lastAllocatedBytesTotal;
    private long _lastAllocationStamp;
    private long _allocationBytesPerSecond;
    private long _peakAllocationBytesPerSecond;
    private long _lastAnalyzeTicks;
    private long _maxAnalyzeTicks;

    public ActionTimingSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>运行诊断快照：只读原子计数，不访问订阅列表，可供 /metrics 与诊断包抓取。</summary>
    public ActionTimingDiagnostics Diagnostics()
    {
        var subscription = _subscription;
        var frequency = (double)Stopwatch.Frequency;
        var processed = Interlocked.Read(ref _samplesProcessed);
        var observeTicks = Interlocked.Read(ref _observeTicksTotal);
        return new ActionTimingDiagnostics(
            Running: Volatile.Read(ref _running) != 0,
            SubscriptionName: SubscriptionName,
            SubscriptionBacklog: subscription?.Backlog ?? 0,
            SubscriptionCapacity: subscription?.Capacity ?? 0,
            SubscriptionDropped: subscription?.Dropped ?? 0,
            ReportedBusDrops: recorder.DroppedBusSamples,
            SamplesProcessed: processed,
            SamplesFiltered: recorder.FilteredSamples,
            AverageObserveMs: processed > 0 ? observeTicks / frequency * 1000.0 / processed : 0,
            MaxObserveMs: Interlocked.Read(ref _observeTicksMax) / frequency * 1000.0,
            AllocationBytesPerSecond: Interlocked.Read(ref _allocationBytesPerSecond),
            PeakAllocationBytesPerSecond: Interlocked.Read(ref _peakAllocationBytesPerSecond),
            LastAnalyzeMs: Interlocked.Read(ref _lastAnalyzeTicks) / frequency * 1000.0,
            MaxAnalyzeMs: Interlocked.Read(ref _maxAnalyzeTicks) / frequency * 1000.0,
            DefinitionCount: recorder.DefinitionCount,
            TrackedTagCount: recorder.TrackedTagCount);
    }

    public void Reload()
    {
        var definitions = store.Load();
        recorder.LoadDefinitions(definitions);
        logger.LogInformation("动作时序分析已加载 {Count} 个动作定义", definitions.Count);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Reload();
        using var lease = bus.Subscribe(SubscriptionName, out var reader);
        // 租约自身就是最准确的计数来源：Dropped 是一次原子读，不再逐样本遍历/构造/排序订阅列表。
        _subscription = lease as IRealtimeSubscription;
        _lastAllocationStamp = Stopwatch.GetTimestamp();
        Volatile.Write(ref _running, 1);
        try
        {
            var readLoop = Task.Run(async () =>
            {
                try
                {
                    await foreach (var value in reader.ReadAllAsync(stoppingToken))
                    {
                        var started = Stopwatch.GetTimestamp();
                        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                        recorder.Observe(value);
                        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                        var elapsed = Stopwatch.GetTimestamp() - started;
                        Interlocked.Add(ref _allocatedBytes, Math.Max(0, allocated));
                        Interlocked.Add(ref _observeTicksTotal, elapsed);
                        UpdateMax(ref _observeTicksMax, elapsed);
                        Interlocked.Increment(ref _samplesProcessed);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            }, stoppingToken);

            var scanMs = Math.Max(50, options.TimeoutScanMs);
            var diagnosticsMs = Math.Max(scanMs, options.DiagnosticsIntervalMs);
            var timerLoop = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(scanMs));
                var nextDiagnosticsTs = 0L;
                try
                {
                    while (await timer.WaitForNextTickAsync(stoppingToken))
                    {
                        var now = ScadaTime.NowMs();
                        if (store.HasChanged()) Reload();
                        // 超时巡检仍按 TimeoutScanMs 推进，保证动作超时判定的及时性。
                        recorder.ScanTimeouts(now);
                        if (now < nextDiagnosticsTs) continue;
                        nextDiagnosticsTs = now + diagnosticsMs;
                        RefreshDiagnostics(now);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            }, stoppingToken);

            await Task.WhenAll(readLoop, timerLoop);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            _subscription = null;
        }
    }

    private void RefreshDiagnostics(long now)
    {
        ReportSubscriptionDrops();
        SampleAllocationRate();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var snapshot = recorder.Analyze(now);
        var elapsed = Stopwatch.GetTimestamp() - started;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Interlocked.Add(ref _allocatedBytes, Math.Max(0, allocated));
        Interlocked.Exchange(ref _lastAnalyzeTicks, elapsed);
        UpdateMax(ref _maxAnalyzeTicks, elapsed);
        Volatile.Write(ref _snapshot, snapshot);
    }

    // 每个诊断周期只查一次订阅计数：直接读租约自身的 Dropped；
    // 只有测试替身未实现 IRealtimeSubscription 时才退回总线订阅列表。
    private void ReportSubscriptionDrops()
    {
        var dropped = _subscription is { } subscription
            ? subscription.Dropped
            : ReadDroppedFromBusList();
        if (dropped <= _lastDropped) return;
        var delta = dropped - _lastDropped;
        _lastDropped = dropped;
        recorder.ReportBusDrop(delta);
        logger.LogWarning("动作时序订阅被拒收 {Delta} 条采样（累计 {Total}）", delta, dropped);
    }

    private long ReadDroppedFromBusList()
    {
        var subscriptions = bus.Subscriptions;
        for (var i = 0; i < subscriptions.Count; i++)
            if (subscriptions[i].Name == SubscriptionName) return subscriptions[i].Dropped;
        return 0;
    }

    // 统计动作时序读循环与快照分析产生的分配：按诊断周期把累计字节差换算成字节/秒。
    private void SampleAllocationRate()
    {
        var stamp = Stopwatch.GetTimestamp();
        var allocatedTotal = Interlocked.Read(ref _allocatedBytes);
        var elapsed = (stamp - _lastAllocationStamp) / (double)Stopwatch.Frequency;
        _lastAllocationStamp = stamp;
        if (elapsed <= 0) return;
        var delta = Math.Max(0, allocatedTotal - _lastAllocatedBytesTotal);
        _lastAllocatedBytesTotal = allocatedTotal;
        var rate = (long)(delta / elapsed);
        Interlocked.Exchange(ref _allocationBytesPerSecond, rate);
        UpdateMax(ref _peakAllocationBytesPerSecond, rate);
    }

    private static void UpdateMax(ref long target, long value)
    {
        long current;
        while (value > (current = Interlocked.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }
}
