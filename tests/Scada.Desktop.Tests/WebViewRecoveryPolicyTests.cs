using Microsoft.Web.WebView2.Core;
using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class WebViewRecoveryPolicyTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessExited, "Page")]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessUnresponsive, "Page")]
    [InlineData(CoreWebView2ProcessFailedKind.FrameRenderProcessExited, "Page")]
    [InlineData(CoreWebView2ProcessFailedKind.BrowserProcessExited, "Browser")]
    [InlineData(CoreWebView2ProcessFailedKind.GpuProcessExited, "Soft")]
    [InlineData(CoreWebView2ProcessFailedKind.UtilityProcessExited, "Soft")]
    [InlineData(CoreWebView2ProcessFailedKind.SandboxHelperProcessExited, "Soft")]
    public void ClassifyMapsWebView2ProcessFailedKinds(CoreWebView2ProcessFailedKind kind, string expected)
    {
        Assert.Equal(expected, ProcessFailureClassifier.Classify(kind).ToString());
    }

    [Fact]
    public void FirstPageFailureReloadsThenEscalatesToRecreateAndDegradesAfterThreeAttempts()
    {
        var policy = new PageRecoveryPolicy();

        var first = policy.Decide(T0, "RenderProcessExited", browserProcessLost: false);
        Assert.Equal(PageRecoveryStrategy.Reload, first.Strategy);
        Assert.Equal(1, first.Attempt);

        var second = policy.Decide(T0.AddSeconds(20), "RenderProcessExited", browserProcessLost: false);
        Assert.Equal(PageRecoveryStrategy.RecreateWebView, second.Strategy);
        Assert.Equal(2, second.Attempt);

        var third = policy.Decide(T0.AddSeconds(40), "RenderProcessUnresponsive", browserProcessLost: false);
        Assert.Equal(PageRecoveryStrategy.RecreateWebView, third.Strategy);
        Assert.Equal(3, third.Attempt);

        var fourth = policy.Decide(T0.AddSeconds(60), "RenderProcessExited", browserProcessLost: false);
        Assert.Equal(PageRecoveryStrategy.Degrade, fourth.Strategy);
        Assert.True(policy.IsDegraded);
        Assert.Equal(T0.AddSeconds(60), policy.DegradedAtUtc);
        Assert.Equal(T0.AddSeconds(60).AddMinutes(5), policy.DegradedUntilUtc);
    }

    [Fact]
    public void BrowserProcessLossSkipsReloadAndRecreatesWebViewDirectly()
    {
        var policy = new PageRecoveryPolicy();
        var decision = policy.Decide(T0, "BrowserProcessExited", browserProcessLost: true);

        Assert.Equal(PageRecoveryStrategy.RecreateWebView, decision.Strategy);
        Assert.Equal(1, decision.Attempt);
    }

    [Fact]
    public void DegradedStateWaitsForCooldownAndThenStartsFreshCycleWithRecreate()
    {
        var policy = new PageRecoveryPolicy();
        for (var i = 0; i < 3; i++) policy.Decide(T0.AddSeconds(i * 10), "RenderProcessExited", false);
        Assert.Equal(PageRecoveryStrategy.Degrade, policy.Decide(T0.AddSeconds(40), "RenderProcessExited", false).Strategy);

        // 降级期间再次收到异常事件：不重复恢复。
        var whileCooling = policy.Decide(T0.AddMinutes(1), "RenderProcessExited", false);
        Assert.Equal(PageRecoveryStrategy.WaitForCooldown, whileCooling.Strategy);
        Assert.Equal(PageRecoveryStrategy.WaitForCooldown, policy.TryRetryAfterCooldown(T0.AddMinutes(4), "cooldown").Strategy);

        var retry = policy.TryRetryAfterCooldown(T0.AddMinutes(5).AddSeconds(40), "降级冷却期结束");
        Assert.Equal(PageRecoveryStrategy.RecreateWebView, retry.Strategy);
        Assert.Equal(1, retry.Attempt);
        Assert.False(policy.IsDegraded);
        Assert.Equal(1, policy.AttemptsInWindow(T0.AddMinutes(6)));

        var retryWhenHealthy = policy.TryRetryAfterCooldown(T0.AddMinutes(7), "cooldown");
        Assert.Equal(PageRecoveryStrategy.None, retryWhenHealthy.Strategy);
    }

    [Fact]
    public void DecideDuringDegradedStateAfterCooldownStartsNewCycleAutomatically()
    {
        var policy = new PageRecoveryPolicy(maxAttempts: 2, degradeCooldown: TimeSpan.FromMinutes(1));
        policy.Decide(T0, "RenderProcessExited", false);
        policy.Decide(T0.AddSeconds(5), "RenderProcessExited", false);
        Assert.Equal(PageRecoveryStrategy.Degrade, policy.Decide(T0.AddSeconds(10), "RenderProcessExited", false).Strategy);
        Assert.True(policy.IsDegraded);

        var decision = policy.Decide(T0.AddSeconds(75), "RenderProcessExited", false);

        Assert.Equal(PageRecoveryStrategy.RecreateWebView, decision.Strategy);
        Assert.Equal(1, decision.Attempt);
        Assert.False(policy.IsDegraded);
    }

    [Fact]
    public void AttemptsOutsideTheWindowAreForgottenSoTransientFailuresDoNotDegrade()
    {
        var policy = new PageRecoveryPolicy(maxAttempts: 3, attemptWindow: TimeSpan.FromMinutes(10));

        var first = policy.Decide(T0, "timeout-1", false);
        var later = policy.Decide(T0.AddMinutes(11), "timeout-2", false);

        Assert.Equal(PageRecoveryStrategy.Reload, first.Strategy);
        Assert.Equal(PageRecoveryStrategy.Reload, later.Strategy);
        Assert.Equal(1, later.Attempt);
        Assert.False(policy.IsDegraded);
    }

    [Fact]
    public void RecordSuccessClearsAttemptsAndDegradedStateAndReportsWhetherRecoveryWasActive()
    {
        var policy = new PageRecoveryPolicy();
        Assert.False(policy.RecordSuccess(T0));

        policy.Decide(T0, "RenderProcessExited", false);
        Assert.True(policy.RecordSuccess(T0.AddSeconds(15)));
        Assert.Equal(0, policy.AttemptsInWindow(T0.AddSeconds(15)));
        Assert.False(policy.IsDegraded);

        for (var i = 0; i < 4; i++) policy.Decide(T0.AddMinutes(i), "RenderProcessExited", false);
        Assert.True(policy.IsDegraded);
        Assert.True(policy.RecordSuccess(T0.AddMinutes(10)));
        Assert.False(policy.IsDegraded);
        Assert.Null(policy.DegradedUntilUtc);
    }

    [Fact]
    public void SoftProcessFailuresAreOnlyRecordedUntilThresholdThenEscalateToPageRecovery()
    {
        var policy = new PageRecoveryPolicy(softFailureThreshold: 3, softFailureWindow: TimeSpan.FromMinutes(5));

        Assert.Equal(PageRecoveryStrategy.None, policy.DecideSoftFailure(T0, "GpuProcessExited").Strategy);
        Assert.Equal(PageRecoveryStrategy.None, policy.DecideSoftFailure(T0.AddSeconds(30), "GpuProcessExited").Strategy);
        Assert.Equal(0, policy.AttemptsInWindow(T0.AddSeconds(30)));

        var escalated = policy.DecideSoftFailure(T0.AddSeconds(60), "GpuProcessExited");
        Assert.Equal(PageRecoveryStrategy.Reload, escalated.Strategy);
        Assert.Equal(1, escalated.Attempt);
    }

    [Fact]
    public void SoftFailuresOutsideTheWindowDoNotAccumulate()
    {
        var policy = new PageRecoveryPolicy(softFailureThreshold: 3, softFailureWindow: TimeSpan.FromMinutes(5));

        policy.DecideSoftFailure(T0, "GpuProcessExited");
        policy.DecideSoftFailure(T0.AddMinutes(6), "GpuProcessExited");
        var third = policy.DecideSoftFailure(T0.AddMinutes(12), "GpuProcessExited");

        Assert.Equal(PageRecoveryStrategy.None, third.Strategy);
        Assert.Equal(0, policy.AttemptsInWindow(T0.AddMinutes(12)));
    }

    [Fact]
    public void RecoveryMarkerCarriesTimestampAttemptStrategyAndSubmitBlockFlag()
    {
        var marker = new RecoveryMarker(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new string('x', 300), 2, PageRecoveryStrategy.RecreateWebView);

        var json = marker.ToSessionJson();

        Assert.Contains("\"at\":1767225600000", json);
        Assert.Contains("\"attempt\":2", json);
        Assert.Contains("\"strategy\":\"RecreateWebView\"", json);
        Assert.Contains("\"submitBlocked\":true", json);
        Assert.True(json.Length < 260, "原因字段应被截断，避免 sessionStorage 标记过大");
    }
}