using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

internal static class StabilityEventKinds
{
    public const string ProcessFailure = "process_failure";
    public const string RecoveryAttempt = "recovery_attempt";
    public const string RecoverySucceeded = "recovery_succeeded";
    public const string Degraded = "degraded";
    public const string PageHeartbeatTimeout = "page_heartbeat_timeout";
    public const string NetworkOutage = "network_outage";
    public const string NetworkRecovered = "network_recovered";
    public const string UnhandledException = "unhandled_exception";
    public const string PageSwitchMilestone = "page_switch_milestone";
}

internal sealed class StabilityEventRecord
{
    public DateTime AtUtc { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public int? Attempt { get; set; }
    public string? Strategy { get; set; }
}

/// <summary>写入运行状态快照的长稳运行统计：恢复/降级、页面心跳、网络中断、资源采样、页面切换计数。</summary>
internal sealed class StabilitySnapshot
{
    public DateTime? StartedUtc { get; set; }
    public long UptimeSeconds { get; set; }
    public int UnhandledExceptionCount { get; set; }
    public int PageProcessFailures { get; set; }
    public int RendererFailures { get; set; }
    public int GpuProcessFailures { get; set; }
    public int BrowserProcessFailures { get; set; }
    public int SoftProcessFailures { get; set; }
    public int RecoveryAttempts { get; set; }
    public int RecoverySucceeded { get; set; }
    public int RecoveryFailed { get; set; }
    public int DegradedCount { get; set; }
    public bool IsDegraded { get; set; }
    public DateTime? LastRecoveryAttemptUtc { get; set; }
    public DateTime? LastRecoverySuccessUtc { get; set; }
    public string? LastRecoveryReason { get; set; }
    public string? LastRecoveryStrategy { get; set; }
    public long? LastRecoveryDurationMs { get; set; }
    public int RecoveryAttemptsInWindow { get; set; }
    public int PageHeartbeatTimeouts { get; set; }
    public DateTime? LastPageHeartbeatUtc { get; set; }
    public long? LastPageHeartbeatLatencyMs { get; set; }
    public string? LastPageRoute { get; set; }
    public string? LastHubState { get; set; }
    public int? ServerSubscribedCount { get; set; }
    public int? RequestedSubscriptionCount { get; set; }
    public int RecoveryBlockedSubmissions { get; set; }
    public int PageSwitches { get; set; }
    public int NetworkOutages { get; set; }
    public bool IsNetworkOnline { get; set; } = true;
    public DateTime? LastNetworkOutageUtc { get; set; }
    public DateTime? LastNetworkRecoveredUtc { get; set; }
    public long? LastNetworkOutageSeconds { get; set; }
    public List<StabilityEventRecord> RecentEvents { get; set; } = [];
}

/// <summary>画面进程内的长稳账本：所有计数与事件列表有界，避免长时间运行后自身占用增长。</summary>
internal sealed class DesktopStabilityLedger
{
    public const int DefaultMaxEvents = 40;
    private readonly object _gate = new();
    private readonly int _maxEvents;
    private readonly List<StabilityEventRecord> _events = [];
    private int _unhandledExceptionCount;
    private int _pageProcessFailures;
    private int _rendererFailures;
    private int _gpuProcessFailures;
    private int _browserProcessFailures;
    private int _softProcessFailures;
    private int _recoveryAttempts;
    private int _recoverySucceeded;
    private int _recoveryFailed;
    private int _degradedCount;
    private bool _isDegraded;
    private DateTime? _lastRecoveryAttemptUtc;
    private DateTime? _lastRecoverySuccessUtc;
    private string? _lastRecoveryReason;
    private string? _lastRecoveryStrategy;
    private long? _lastRecoveryDurationMs;
    private int _pageHeartbeatTimeouts;
    private DateTime? _lastPageHeartbeatUtc;
    private long? _lastPageHeartbeatLatencyMs;
    private string? _lastPageRoute;
    private string? _lastHubState;
    private int? _serverSubscribed;
    private int? _requestedSubscriptions;
    private int _recoveryBlockedSubmissions;
    private int _pageSwitches;
    private int _networkOutages;
    private bool _networkOnline = true;
    private DateTime? _lastNetworkOutageUtc;
    private DateTime? _lastNetworkRecoveredUtc;
    private long? _lastNetworkOutageSeconds;

    public DesktopStabilityLedger(DateTime startedUtc, int maxEvents = DefaultMaxEvents)
    {
        StartedUtc = startedUtc;
        _maxEvents = Math.Max(4, maxEvents);
    }

    public DateTime StartedUtc { get; }
    public int PageSwitches { get { lock (_gate) return _pageSwitches; } }

    public void RecordProcessFailure(DateTime utcNow, string kind, ProcessFailureClass failureClass)
    {
        lock (_gate)
        {
            switch (failureClass)
            {
                case ProcessFailureClass.Browser:
                    _browserProcessFailures++;
                    _pageProcessFailures++;
                    break;
                case ProcessFailureClass.Page:
                    _pageProcessFailures++;
                    if (kind.Contains("Render", StringComparison.OrdinalIgnoreCase)) _rendererFailures++;
                    break;
                default:
                    _softProcessFailures++;
                    if (kind.Contains("Gpu", StringComparison.OrdinalIgnoreCase)) _gpuProcessFailures++;
                    break;
            }
            AddEvent(utcNow, StabilityEventKinds.ProcessFailure, $"{kind}（{failureClass}）");
        }
    }

    public void RecordRecoveryAttempt(DateTime utcNow, PageRecoveryStrategy strategy, string reason, int attempt)
    {
        lock (_gate)
        {
            _recoveryAttempts++;
            _lastRecoveryAttemptUtc = utcNow;
            _lastRecoveryReason = reason;
            _lastRecoveryStrategy = strategy.ToString();
            AddEvent(utcNow, StabilityEventKinds.RecoveryAttempt, reason, attempt, strategy.ToString());
        }
    }

    public void RecordRecoverySuccess(DateTime utcNow, TimeSpan duration)
    {
        lock (_gate)
        {
            _recoverySucceeded++;
            _lastRecoverySuccessUtc = utcNow;
            _lastRecoveryDurationMs = (long)Math.Max(0, duration.TotalMilliseconds);
            _isDegraded = false;
            AddEvent(utcNow, StabilityEventKinds.RecoverySucceeded, $"恢复耗时 {_lastRecoveryDurationMs} ms");
        }
    }

    public void RecordDegraded(DateTime utcNow, string reason, int attempts)
    {
        lock (_gate)
        {
            _degradedCount++;
            _recoveryFailed++;
            _isDegraded = true;
            AddEvent(utcNow, StabilityEventKinds.Degraded, reason, attempts);
        }
    }

    public void RecordPageHeartbeatSuccess(DateTime utcNow, PageProbeData data, long latencyMs)
    {
        lock (_gate)
        {
            _lastPageHeartbeatUtc = utcNow;
            _lastPageHeartbeatLatencyMs = Math.Max(0, latencyMs);
            if (!string.IsNullOrWhiteSpace(data.Route)) _lastPageRoute = data.Route;
            _lastHubState = data.HubState;
            _serverSubscribed = data.ServerSubscribed;
            _requestedSubscriptions = data.Requested;
            _recoveryBlockedSubmissions = Math.Max(_recoveryBlockedSubmissions, data.BlockedSubmissions);
        }
    }

    /// <summary>记录页面路由；路由变化记为一次画面切换。返回是否发生切换。</summary>
    public bool RecordPageRoute(DateTime utcNow, string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return false;
        lock (_gate)
        {
            if (string.Equals(_lastPageRoute, route, StringComparison.Ordinal)) return false;
            _lastPageRoute = route;
            _pageSwitches++;
            if (_pageSwitches is 100 or 500 or 1000 || _pageSwitches % 1000 == 0)
                AddEvent(utcNow, StabilityEventKinds.PageSwitchMilestone, $"累计切换画面 {_pageSwitches} 次");
            return true;
        }
    }

    public void RecordPageHeartbeatTimeout(DateTime utcNow, string detail)
    {
        lock (_gate)
        {
            _pageHeartbeatTimeouts++;
            AddEvent(utcNow, StabilityEventKinds.PageHeartbeatTimeout, detail);
        }
    }

    public void RecordNetworkOutage(DateTime utcNow, string detail)
    {
        lock (_gate)
        {
            _networkOutages++;
            _networkOnline = false;
            _lastNetworkOutageUtc = utcNow;
            AddEvent(utcNow, StabilityEventKinds.NetworkOutage, detail);
        }
    }

    public void RecordNetworkRecovered(DateTime utcNow, TimeSpan duration)
    {
        lock (_gate)
        {
            _networkOnline = true;
            _lastNetworkRecoveredUtc = utcNow;
            _lastNetworkOutageSeconds = (long)Math.Round(Math.Max(0, duration.TotalSeconds));
            AddEvent(utcNow, StabilityEventKinds.NetworkRecovered, $"中断 {_lastNetworkOutageSeconds} 秒后恢复");
        }
    }

    public void MarkNetworkOnline()
    {
        lock (_gate) _networkOnline = true;
    }

    public void RecordUnhandledException(DateTime utcNow, string detail)
    {
        lock (_gate)
        {
            _unhandledExceptionCount++;
            AddEvent(utcNow, StabilityEventKinds.UnhandledException, detail);
        }
    }

    public StabilitySnapshot Snapshot(
        DateTime utcNow,
        PageRecoveryPolicy? policy = null,
        PageHeartbeatTracker? pageHeartbeat = null,
        ConnectivityTracker? connectivity = null)
    {
        lock (_gate)
        {
            var snapshot = new StabilitySnapshot
            {
                StartedUtc = StartedUtc,
                UptimeSeconds = (long)Math.Max(0, (utcNow - StartedUtc).TotalSeconds),
                UnhandledExceptionCount = _unhandledExceptionCount,
                PageProcessFailures = _pageProcessFailures,
                RendererFailures = _rendererFailures,
                GpuProcessFailures = _gpuProcessFailures,
                BrowserProcessFailures = _browserProcessFailures,
                SoftProcessFailures = _softProcessFailures,
                RecoveryAttempts = _recoveryAttempts,
                RecoverySucceeded = _recoverySucceeded,
                RecoveryFailed = _recoveryFailed,
                DegradedCount = _degradedCount,
                IsDegraded = policy?.IsDegraded ?? _isDegraded,
                LastRecoveryAttemptUtc = _lastRecoveryAttemptUtc,
                LastRecoverySuccessUtc = _lastRecoverySuccessUtc,
                LastRecoveryReason = _lastRecoveryReason,
                LastRecoveryStrategy = _lastRecoveryStrategy,
                LastRecoveryDurationMs = _lastRecoveryDurationMs,
                RecoveryAttemptsInWindow = policy?.AttemptsInWindow(utcNow) ?? 0,
                PageHeartbeatTimeouts = _pageHeartbeatTimeouts,
                LastPageHeartbeatUtc = pageHeartbeat?.LastSuccessUtc ?? _lastPageHeartbeatUtc,
                LastPageHeartbeatLatencyMs = pageHeartbeat?.LastLatencyMs ?? _lastPageHeartbeatLatencyMs,
                LastPageRoute = _lastPageRoute,
                LastHubState = pageHeartbeat?.LastData?.HubState ?? _lastHubState,
                ServerSubscribedCount = pageHeartbeat?.LastData?.ServerSubscribed ?? _serverSubscribed,
                RequestedSubscriptionCount = pageHeartbeat?.LastData?.Requested ?? _requestedSubscriptions,
                RecoveryBlockedSubmissions = Math.Max(_recoveryBlockedSubmissions, pageHeartbeat?.LastData?.BlockedSubmissions ?? 0),
                PageSwitches = _pageSwitches,
                NetworkOutages = _networkOutages,
                IsNetworkOnline = connectivity?.IsOnline ?? _networkOnline,
                LastNetworkOutageUtc = _lastNetworkOutageUtc,
                LastNetworkRecoveredUtc = _lastNetworkRecoveredUtc,
                LastNetworkOutageSeconds = _lastNetworkOutageSeconds,
                RecentEvents = _events.ToList()
            };
            if (connectivity?.LastOutageDuration is { } duration && _lastNetworkRecoveredUtc is not null)
                snapshot.LastNetworkOutageSeconds = (long)Math.Round(duration.TotalSeconds);
            return snapshot;
        }
    }

    private void AddEvent(DateTime utcNow, string kind, string? detail, int? attempt = null, string? strategy = null)
    {
        _events.Add(new StabilityEventRecord { AtUtc = utcNow, Kind = kind, Detail = detail, Attempt = attempt, Strategy = strategy });
        if (_events.Count > _maxEvents) _events.RemoveRange(0, _events.Count - _maxEvents);
    }

    /// <summary>未处理异常发生在崩溃退出路径上：直接累加到运行状态快照（不依赖 ClientForm 实例）。</summary>
    public static void RecordUnhandledException(DesktopPaths paths, string detail, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        DesktopRuntimeStatusStore.Update(paths.RuntimeStatusFile, status =>
        {
            var snapshot = status.Stability ?? new StabilitySnapshot { StartedUtc = now };
            snapshot.UnhandledExceptionCount++;
            snapshot.RecentEvents ??= [];
            snapshot.RecentEvents.Add(new StabilityEventRecord { AtUtc = now, Kind = StabilityEventKinds.UnhandledException, Detail = Truncate(detail, 300) });
            if (snapshot.RecentEvents.Count > DefaultMaxEvents)
                snapshot.RecentEvents.RemoveRange(0, snapshot.RecentEvents.Count - DefaultMaxEvents);
            status.Stability = snapshot;
        }, now);
    }

    internal static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) || value.Length <= max ? value ?? string.Empty : value[..max] + "…";
}