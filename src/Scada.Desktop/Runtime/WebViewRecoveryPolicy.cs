using Microsoft.Web.WebView2.Core;

namespace Scada.Desktop.Runtime;

internal enum PageRecoveryStrategy
{
    /// <summary>无需恢复（仅记录或等待下一次观测）。</summary>
    None,
    /// <summary>优先恢复页面：重载当前页面（保留会话与路由）。</summary>
    Reload,
    /// <summary>重载不能恢复时重建 WebView2 控件与核，再导航回原页面。</summary>
    RecreateWebView,
    /// <summary>多次恢复失败：进入降级状态并给出明确提示，冷却期后自动重试。</summary>
    Degrade,
    /// <summary>处于降级冷却期，暂不重复恢复。</summary>
    WaitForCooldown
}

internal enum ProcessFailureClass
{
    /// <summary>主框架渲染进程退出/无响应或子框架渲染进程退出：页面本身故障，需要恢复页面。</summary>
    Page,
    /// <summary>浏览器进程退出：整个 WebView2 不可用，必须重建控件。</summary>
    Browser,
    /// <summary>GPU/Utility/SandboxHelper 等辅助进程退出：WebView2 通常会自动拉起，先记录并对连续异常升级恢复。</summary>
    Soft
}

internal readonly record struct PageRecoveryDecision(PageRecoveryStrategy Strategy, int Attempt, string Reason);

internal static class ProcessFailureClassifier
{
    public static ProcessFailureClass Classify(CoreWebView2ProcessFailedKind kind) => kind switch
    {
        CoreWebView2ProcessFailedKind.BrowserProcessExited => ProcessFailureClass.Browser,
        CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            or CoreWebView2ProcessFailedKind.FrameRenderProcessExited => ProcessFailureClass.Page,
        _ => ProcessFailureClass.Soft
    };
}

/// <summary>
/// 页面/WebView2 异常恢复策略（纯逻辑）：
/// - 首次异常优先重载页面，保留操作员所在画面；
/// - 同一窗口期内再次异常则重建 WebView2；窗口期内累计 3 次恢复尝试后仍异常，进入降级并提示；
/// - 降级冷却期（默认 5 分钟）后自动开启新一轮恢复（直接从重建 WebView 开始）；
/// - GPU/Utility 等辅助进程偶发退出只记录，窗口期内连续 3 次才升级为页面恢复。
/// </summary>
internal sealed class PageRecoveryPolicy
{
    public const int DefaultMaxAttempts = 3;
    public const int DefaultSoftFailureThreshold = 3;

    private readonly int _maxAttempts;
    private readonly TimeSpan _attemptWindow;
    private readonly TimeSpan _degradeCooldown;
    private readonly int _softFailureThreshold;
    private readonly TimeSpan _softFailureWindow;
    private readonly List<DateTime> _attempts = [];
    private readonly List<DateTime> _softFailures = [];

    public PageRecoveryPolicy(
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? attemptWindow = null,
        TimeSpan? degradeCooldown = null,
        int softFailureThreshold = DefaultSoftFailureThreshold,
        TimeSpan? softFailureWindow = null)
    {
        _maxAttempts = Math.Max(1, maxAttempts);
        _attemptWindow = attemptWindow ?? TimeSpan.FromMinutes(10);
        _degradeCooldown = degradeCooldown ?? TimeSpan.FromMinutes(5);
        _softFailureThreshold = Math.Max(1, softFailureThreshold);
        _softFailureWindow = softFailureWindow ?? TimeSpan.FromMinutes(5);
    }

    public int MaxAttempts => _maxAttempts;
    public TimeSpan AttemptWindow => _attemptWindow;
    public TimeSpan DegradeCooldown => _degradeCooldown;
    public bool IsDegraded { get; private set; }
    public DateTime? DegradedAtUtc { get; private set; }
    public DateTime? DegradedUntilUtc => IsDegraded && DegradedAtUtc is { } at ? at + _degradeCooldown : null;

    public int AttemptsInWindow(DateTime utcNow)
    {
        PurgeAttempts(utcNow);
        return _attempts.Count;
    }

    /// <summary>决定本次页面/进程异常如何恢复。</summary>
    public PageRecoveryDecision Decide(DateTime utcNow, string reason, bool browserProcessLost)
    {
        if (IsDegraded)
        {
            if (DegradedAtUtc is { } degradedAt && utcNow - degradedAt >= _degradeCooldown)
            {
                StartNewCycle(utcNow);
                return new(PageRecoveryStrategy.RecreateWebView, 1, reason);
            }
            return new(PageRecoveryStrategy.WaitForCooldown, _attempts.Count, reason);
        }

        PurgeAttempts(utcNow);
        if (_attempts.Count >= _maxAttempts)
        {
            IsDegraded = true;
            DegradedAtUtc = utcNow;
            return new(PageRecoveryStrategy.Degrade, _attempts.Count, reason);
        }

        _attempts.Add(utcNow);
        var attempt = _attempts.Count;
        // 首次异常优先重载页面；浏览器进程已退出或重载后仍异常时重建 WebView。
        var strategy = browserProcessLost || attempt > 1
            ? PageRecoveryStrategy.RecreateWebView
            : PageRecoveryStrategy.Reload;
        return new(strategy, attempt, reason);
    }

    /// <summary>降级冷却期到点后由定时器调用：开启新一轮恢复；未到点返回 WaitForCooldown/None。</summary>
    public PageRecoveryDecision TryRetryAfterCooldown(DateTime utcNow, string reason)
    {
        if (!IsDegraded) return new(PageRecoveryStrategy.None, AttemptsInWindow(utcNow), reason);
        if (DegradedAtUtc is { } degradedAt && utcNow - degradedAt < _degradeCooldown)
            return new(PageRecoveryStrategy.WaitForCooldown, _attempts.Count, reason);
        StartNewCycle(utcNow);
        return new(PageRecoveryStrategy.RecreateWebView, 1, reason);
    }

    /// <summary>GPU/Utility/SandboxHelper 等辅助进程退出：偶发只记录，窗口期内连续达到阈值才升级为页面恢复。</summary>
    public PageRecoveryDecision DecideSoftFailure(DateTime utcNow, string reason)
    {
        _softFailures.Add(utcNow);
        _softFailures.RemoveAll(time => utcNow - time > _softFailureWindow);
        if (_softFailures.Count < _softFailureThreshold)
            return new(PageRecoveryStrategy.None, AttemptsInWindow(utcNow), reason);
        _softFailures.Clear();
        return Decide(utcNow, reason, browserProcessLost: false);
    }

    /// <summary>页面恢复确认成功：清空窗口计数并退出降级；返回是否确实处于恢复/降级流程中。</summary>
    public bool RecordSuccess(DateTime utcNow)
    {
        var wasRecovering = _attempts.Count > 0 || IsDegraded;
        _attempts.Clear();
        _softFailures.Clear();
        IsDegraded = false;
        DegradedAtUtc = null;
        return wasRecovering;
    }

    public void Reset()
    {
        _attempts.Clear();
        _softFailures.Clear();
        IsDegraded = false;
        DegradedAtUtc = null;
    }

    private void StartNewCycle(DateTime utcNow)
    {
        _attempts.Clear();
        _softFailures.Clear();
        IsDegraded = false;
        DegradedAtUtc = null;
        _attempts.Add(utcNow);
    }

    private void PurgeAttempts(DateTime utcNow) => _attempts.RemoveAll(time => utcNow - time > _attemptWindow);
}