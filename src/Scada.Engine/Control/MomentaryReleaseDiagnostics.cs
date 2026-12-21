using Scada.Core.Models;

namespace Scada.Engine.Control;

// 点动释放调度指标：队列/并发快照、累计计数与最近窗口内的调度延迟分位数。
public sealed record MomentaryReleaseMetrics(
    long Enqueued,
    long EnqueuedRecovery,
    long Coalesced,
    long Started,
    long Succeeded,
    long Failed,
    int LatencySamples,
    double ScheduleDelayP50Ms,
    double ScheduleDelayP95Ms,
    double ScheduleDelayP99Ms,
    double LastScheduleDelayMs,
    double MaxScheduleDelayMs,
    double DueToStartP99Ms,
    double MaxDueToStartMs,
    long LastCompletedTs,
    string? LastResultMessage);

public sealed record MomentaryReleaseDiagnosticsSnapshot(
    int QueuedNormal,
    int QueuedRecovery,
    int RunningNormal,
    int RunningRecovery,
    int PendingTags,
    int ActiveDevices,
    int MaxConcurrency,
    int MaxRecoveryConcurrency,
    MomentaryReleaseMetrics Metrics);

public sealed class MomentaryReleaseDiagnostics
{
    private const int WindowSize = 1024;
    private readonly object _gate = new();
    private readonly double[] _scheduleDelays = new double[WindowSize];
    private readonly double[] _dueToStarts = new double[WindowSize];
    private int _next;
    private int _samples;
    private long _enqueued;
    private long _enqueuedRecovery;
    private long _coalesced;
    private long _started;
    private long _succeeded;
    private long _failed;
    private long _lastCompletedTs;
    private double _lastScheduleDelayMs;
    private double _maxScheduleDelayMs;
    private double _maxDueToStartMs;
    private string? _lastResultMessage;

    public void RecordEnqueued(MomentaryReleaseLane lane)
    {
        lock (_gate)
        {
            _enqueued++;
            if (lane == MomentaryReleaseLane.Recovery) _enqueuedRecovery++;
        }
    }

    public void RecordCoalesced()
    {
        lock (_gate) _coalesced++;
    }

    public void RecordStarted(double scheduleDelayMs, double dueToStartMs)
    {
        if (!double.IsFinite(scheduleDelayMs) || scheduleDelayMs < 0) scheduleDelayMs = 0;
        if (!double.IsFinite(dueToStartMs) || dueToStartMs < 0) dueToStartMs = 0;
        lock (_gate)
        {
            _started++;
            _lastScheduleDelayMs = scheduleDelayMs;
            if (scheduleDelayMs > _maxScheduleDelayMs) _maxScheduleDelayMs = scheduleDelayMs;
            if (dueToStartMs > _maxDueToStartMs) _maxDueToStartMs = dueToStartMs;
            _scheduleDelays[_next] = scheduleDelayMs;
            _dueToStarts[_next] = dueToStartMs;
            _next = (_next + 1) % WindowSize;
            if (_samples < WindowSize) _samples++;
        }
    }

    public void RecordCompleted(bool success, string? message)
    {
        lock (_gate)
        {
            if (success) _succeeded++; else _failed++;
            _lastCompletedTs = ScadaTime.NowMs();
            _lastResultMessage = message;
        }
    }

    public MomentaryReleaseMetrics Snapshot()
    {
        lock (_gate)
        {
            var n = _samples;
            double[] schedule = n == 0 ? [] : _scheduleDelays.AsSpan(0, n).ToArray();
            double[] due = n == 0 ? [] : _dueToStarts.AsSpan(0, n).ToArray();
            if (n > 0)
            {
                Array.Sort(schedule);
                Array.Sort(due);
            }
            return new MomentaryReleaseMetrics(
                _enqueued, _enqueuedRecovery, _coalesced, _started, _succeeded, _failed, n,
                Percentile(schedule, 50), Percentile(schedule, 95), Percentile(schedule, 99),
                _lastScheduleDelayMs, _maxScheduleDelayMs, Percentile(due, 99), _maxDueToStartMs,
                _lastCompletedTs, _lastResultMessage);
        }
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0) return 0;
        var rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
        return Math.Round(sorted[Math.Clamp(rank, 0, sorted.Length - 1)], 3);
    }
}