namespace Scada.Desktop.Runtime;

internal enum ConnectivityTransition
{
    None,
    WentOffline,
    Recovered
}

internal readonly record struct ConnectivityProbeResult(
    ConnectivityTransition Transition,
    TimeSpan? OutageDuration,
    int ConsecutiveFailures,
    bool IsOnline)
{
    public bool WentOffline => Transition == ConnectivityTransition.WentOffline;
    public bool Recovered => Transition == ConnectivityTransition.Recovered;
}

/// <summary>
/// 网络连通性跟踪（纯逻辑）。每 3 秒用 3 秒超时探测一次服务端，连续 2 次失败判定离线；
/// 最坏情况（探测刚好错过一个周期 + 连续两次超时）为 3 + 2×3 = 9 秒，满足断网 10 秒内显示连接异常。
/// 恢复只需 1 次探测成功，记录中断时长供提示与诊断。
/// </summary>
internal sealed class ConnectivityTracker
{
    public const int ProbeIntervalMs = 3_000;
    public const int ProbeTimeoutMs = 3_000;
    public const int FailureThreshold = 2;
    public const int MaxOfflineDetectionMs = 10_000;

    /// <summary>最坏情况下从网络中断到界面显示连接异常的时长：3s 周期等待 + 连续 2 次 3s 超时 = 9s。</summary>
    public static readonly TimeSpan WorstCaseOfflineDetection =
        TimeSpan.FromMilliseconds(ProbeIntervalMs + FailureThreshold * ProbeTimeoutMs);

    private readonly int _failureThreshold;
    private DateTime? _firstFailureUtc;

    public ConnectivityTracker(int failureThreshold = FailureThreshold)
    {
        _failureThreshold = Math.Max(1, failureThreshold);
        IsOnline = true;
    }

    public bool IsOnline { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public DateTime? LastProbeUtc { get; private set; }
    public DateTime? LastSuccessUtc { get; private set; }
    public DateTime? OutageStartedUtc { get; private set; }
    public DateTime? LastOfflineDetectedUtc { get; private set; }
    public DateTime? LastRecoveredUtc { get; private set; }
    public int OutageCount { get; private set; }
    public TimeSpan? LastOutageDuration { get; private set; }

    public ConnectivityProbeResult RecordProbe(DateTime utcNow, bool ok)
    {
        LastProbeUtc = utcNow;
        if (ok)
        {
            ConsecutiveFailures = 0;
            _firstFailureUtc = null;
            LastSuccessUtc = utcNow;
            if (!IsOnline)
            {
                var started = OutageStartedUtc ?? utcNow;
                var duration = utcNow - started;
                if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
                IsOnline = true;
                OutageStartedUtc = null;
                LastOutageDuration = duration;
                LastRecoveredUtc = utcNow;
                return new ConnectivityProbeResult(ConnectivityTransition.Recovered, duration, 0, true);
            }
            return new ConnectivityProbeResult(ConnectivityTransition.None, null, 0, true);
        }

        ConsecutiveFailures++;
        _firstFailureUtc ??= utcNow;
        if (IsOnline && ConsecutiveFailures >= _failureThreshold)
        {
            IsOnline = false;
            OutageStartedUtc = _firstFailureUtc;
            LastOfflineDetectedUtc = utcNow;
            OutageCount++;
            return new ConnectivityProbeResult(ConnectivityTransition.WentOffline, null, ConsecutiveFailures, false);
        }
        return new ConnectivityProbeResult(ConnectivityTransition.None, null, ConsecutiveFailures, IsOnline);
    }

    /// <summary>新连接（如启动、切换主机）建立成功时显式置为在线，不触发 Recovered 事件。</summary>
    public void MarkOnline(DateTime utcNow)
    {
        IsOnline = true;
        ConsecutiveFailures = 0;
        _firstFailureUtc = null;
        OutageStartedUtc = null;
        LastSuccessUtc = utcNow;
    }
}

/// <summary>网络恢复后注入页面的脚本：派发 online 事件并通知实时单例立即重建/恢复连接与订阅。</summary>
internal static class ConnectivityScript
{
    public const string RealtimeNudge =
        "(function(){try{window.dispatchEvent(new Event('online'));"
        + "if(typeof window.__scadaRealtimeNudge==='function')window.__scadaRealtimeNudge();}catch(e){}})();";
}