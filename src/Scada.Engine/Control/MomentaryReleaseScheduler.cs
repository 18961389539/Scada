using Scada.Core.Models;

namespace Scada.Engine.Control;

// 点动释放调度器：
// - 不同独立设备并行释放，同一设备按设备键串行；
// - 同一测点只允许一个有效释放任务，重复请求合并到在途任务并共享结果；
// - 正常到期通道与恢复通道各自独立并发额度，互不阻塞；
// - 看门狗只负责发现并投递到期任务，慢任务不占用扫描线程；
// - 固定并发上限，大量租约排队时不会耗尽线程池。
public sealed class MomentaryReleaseScheduler
{
    public const int DefaultMaxConcurrency = 16;
    public const int DefaultMaxRecoveryConcurrency = 4;

    private readonly object _gate = new();
    private readonly LinkedList<MomentaryReleaseWorkItem> _normal = new();
    private readonly LinkedList<MomentaryReleaseWorkItem> _recovery = new();
    private readonly Dictionary<int, MomentaryReleaseWorkItem> _byTag = new();
    private readonly HashSet<int> _activeDevices = new();
    private readonly HashSet<Guid> _running = new();
    private readonly MomentaryReleaseDiagnostics _diagnostics;
    private int _runningNormal;
    private int _runningRecovery;
    private TaskCompletionSource? _idleSignal;

    public MomentaryReleaseScheduler(
        MomentaryReleaseDiagnostics? diagnostics = null,
        int maxConcurrency = DefaultMaxConcurrency,
        int maxRecoveryConcurrency = DefaultMaxRecoveryConcurrency)
    {
        if (maxConcurrency < 1) throw new ArgumentOutOfRangeException(nameof(maxConcurrency));
        if (maxRecoveryConcurrency < 1) throw new ArgumentOutOfRangeException(nameof(maxRecoveryConcurrency));
        MaxConcurrency = maxConcurrency;
        MaxRecoveryConcurrency = maxRecoveryConcurrency;
        _diagnostics = diagnostics ?? new MomentaryReleaseDiagnostics();
    }

    public int MaxConcurrency { get; }
    public int MaxRecoveryConcurrency { get; }
    public MomentaryReleaseDiagnostics Diagnostics => _diagnostics;

    /// <summary>
    /// 投递释放任务。同一测点已有排队或执行中的任务时不再新建，直接返回在途任务的结果。
    /// 返回的任务不会因执行异常而失败：异常会被转换为失败结果。
    /// </summary>
    public Task<ControlSubmissionResult> Enqueue(MomentaryReleaseWorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            if (_byTag.TryGetValue(item.TagId, out var existing))
            {
                _diagnostics.RecordCoalesced();
                return existing.Result;
            }
            item.EnqueuedTs = ScadaTime.NowMs();
            item.State = MomentaryReleaseItemState.Queued;
            _byTag[item.TagId] = item;
            (item.Lane == MomentaryReleaseLane.Recovery ? _recovery : _normal).AddLast(item);
            _diagnostics.RecordEnqueued(item.Lane);
        }
        Pump();
        return item.Result;
    }

    public MomentaryReleaseDiagnosticsSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new MomentaryReleaseDiagnosticsSnapshot(
                _normal.Count, _recovery.Count, _runningNormal, _runningRecovery,
                _byTag.Count, _activeDevices.Count, MaxConcurrency, MaxRecoveryConcurrency,
                _diagnostics.Snapshot());
        }
    }

    public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        Task signal;
        lock (_gate)
        {
            if (_running.Count == 0 && _byTag.Count == 0 && _normal.Count == 0 && _recovery.Count == 0) return true;
            _idleSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal = _idleSignal.Task;
        }
        try
        {
            await signal.WaitAsync(timeout, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void Pump()
    {
        List<MomentaryReleaseWorkItem>? starting = null;
        lock (_gate)
        {
            while (true)
            {
                var item = TakeRunnableLocked();
                if (item is null) break;
                item.State = MomentaryReleaseItemState.Running;
                item.StartedTs = ScadaTime.NowMs();
                _running.Add(item.Id);
                _activeDevices.Add(item.DeviceKey);
                if (item.Lane == MomentaryReleaseLane.Recovery) _runningRecovery++; else _runningNormal++;
                (starting ??= []).Add(item);
            }
        }
        if (starting is null) return;
        foreach (var item in starting)
        {
            var work = item;
            _ = Task.Run(() => RunAsync(work));
        }
    }

    private MomentaryReleaseWorkItem? TakeRunnableLocked()
    {
        var item = TakeFromLaneLocked(_normal, _runningNormal < MaxConcurrency);
        return item ?? TakeFromLaneLocked(_recovery, _runningRecovery < MaxRecoveryConcurrency);
    }

    private MomentaryReleaseWorkItem? TakeFromLaneLocked(LinkedList<MomentaryReleaseWorkItem> lane, bool hasCapacity)
    {
        if (!hasCapacity) return null;
        for (var node = lane.First; node is not null; node = node.Next)
        {
            if (_activeDevices.Contains(node.Value.DeviceKey)) continue;
            lane.Remove(node);
            return node.Value;
        }
        return null;
    }

    private async Task RunAsync(MomentaryReleaseWorkItem item)
    {
        _diagnostics.RecordStarted(Math.Max(0, item.StartedTs - item.EnqueuedTs), Math.Max(0, item.StartedTs - item.DueTs));
        ControlSubmissionResult result;
        try
        {
            result = await item.Run(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new ControlSubmissionResult(false, ex.Message, Outcome: GatewayCommandOutcome.Unknown);
        }
        item.CompletedTs = ScadaTime.NowMs();
        item.State = result.Success ? MomentaryReleaseItemState.Succeeded : MomentaryReleaseItemState.Failed;
        item.ResultMessage = result.Message;
        TaskCompletionSource? idle = null;
        lock (_gate)
        {
            _running.Remove(item.Id);
            _activeDevices.Remove(item.DeviceKey);
            if (item.Lane == MomentaryReleaseLane.Recovery) _runningRecovery--; else _runningNormal--;
            if (_byTag.TryGetValue(item.TagId, out var current) && ReferenceEquals(current, item)) _byTag.Remove(item.TagId);
            if (_running.Count == 0 && _byTag.Count == 0)
            {
                idle = _idleSignal;
                _idleSignal = null;
            }
        }
        _diagnostics.RecordCompleted(result.Success, result.Message);
        item.Completion.TrySetResult(result);
        idle?.TrySetResult();
        Pump();
    }
}