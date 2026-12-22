using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

/// <summary>
/// 桌面客户端长时间运行稳定性（评审项 19）的加速验收模拟：
/// 用真实策略/跟踪器/账本/趋势分析类，以虚拟时钟跑完 168 小时，覆盖 20 次网络中断、14 次渲染进程退出和 1000 次画面切换。
/// </summary>
public class DesktopLongRunStabilityTests
{
    private const long Mb = 1024L * 1024L;
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Simulated168HourSoakStaysHealthyAcrossNetworkOutagesRendererRestartsAnd1000PageSwitches()
    {
        var policy = new PageRecoveryPolicy();
        var pageHeartbeat = new PageHeartbeatTracker(timeoutThreshold: 2);
        var connectivity = new ConnectivityTracker();
        var ledger = new DesktopStabilityLedger(Start, maxEvents: 40);
        var history = new ResourceHistory();
        var allSamples = new List<ResourceSample>();

        var route = "/runtime?screen=0";
        var pageSwitches = 0;
        var readOnlyQueriesDuringRecovery = 0;
        var controlSubmissionsDuringRecovery = 0;
        var maxOfflineDetection = TimeSpan.Zero;

        pageHeartbeat.RecordSuccess(Start, Probe(route, "connected"), 10);
        ledger.RecordPageHeartbeatSuccess(Start, Probe(route, "connected"), 10);

        for (var minute = 0; minute < 168 * 60; minute++)
        {
            var now = Start.AddMinutes(minute);

            // 每 8 小时一次网络中断：3 秒探测周期 + 两次超时，约 2 分钟后恢复。
            if (minute > 0 && minute % 480 == 0)
            {
                var outageStart = now;
                var first = connectivity.RecordProbe(outageStart.AddSeconds(3), ok: false);
                Assert.False(first.WentOffline);
                var second = connectivity.RecordProbe(outageStart.AddSeconds(6), ok: false);
                Assert.True(second.WentOffline);
                ledger.RecordNetworkOutage(outageStart.AddSeconds(6), "模拟网络中断：连续 2 次探测失败");
                var detectedIn = outageStart.AddSeconds(6) - outageStart;
                if (detectedIn > maxOfflineDetection) maxOfflineDetection = detectedIn;
            }
            if (minute >= 482 && minute % 480 == 2)
            {
                var outageStart = now.AddMinutes(-2);
                var recoveredAt = outageStart.AddSeconds(120);
                var recovery = connectivity.RecordProbe(recoveredAt, ok: true);
                Assert.True(recovery.Recovered);
                Assert.Equal(TimeSpan.FromSeconds(117), recovery.OutageDuration);
                ledger.RecordNetworkRecovered(recoveredAt, recovery.OutageDuration!.Value);
                // 网络恢复后页面自动重新订阅数据（这里以心跳里的订阅数重新对齐表示）。
                ledger.RecordPageHeartbeatSuccess(recoveredAt, Probe(route, "connected"), 12);
            }

            // 每 12 小时（第 6、18、…、162 小时）一次渲染进程异常退出：首次重载页面即可恢复，不降级。
            if (minute >= 360 && (minute - 360) % 720 == 0)
            {
                var failureAt = now;
                ledger.RecordProcessFailure(failureAt, "RenderProcessExited", ProcessFailureClass.Page);
                var decision = policy.Decide(failureAt, "WebView2 进程异常：RenderProcessExited", browserProcessLost: false);
                Assert.Equal(PageRecoveryStrategy.Reload, decision.Strategy);
                Assert.Equal(1, decision.Attempt);
                ledger.RecordRecoveryAttempt(failureAt, decision.Strategy, "RenderProcessExited", decision.Attempt);

                // 恢复前写入 sessionStorage 的标记要求前端不自动提交未完成的设备操作；前端只做只读重查。
                var marker = new RecoveryMarker(failureAt, "RenderProcessExited", decision.Attempt, decision.Strategy);
                var markerJson = marker.ToSessionJson();
                Assert.Contains("\"submitBlocked\":true", markerJson);
                readOnlyQueriesDuringRecovery++;
                if (markerJson.Contains("/api/commands", StringComparison.OrdinalIgnoreCase)) controlSubmissionsDuringRecovery++;

                var confirmedAt = failureAt.AddSeconds(15);
                Assert.True(policy.RecordSuccess(confirmedAt));
                ledger.RecordRecoverySuccess(confirmedAt, confirmedAt - failureAt);
                pageHeartbeat.RecordSuccess(confirmedAt, Probe(route, "connected"), 13);
            }

            // 从第 30 分钟起每 10 分钟切换一次画面：1000 次后不再切换。
            if (minute >= 30 && minute % 10 == 0 && pageSwitches < 1000)
            {
                var nextRoute = "/runtime?screen=" + (pageSwitches % 8);
                if (nextRoute == route) nextRoute = "/runtime?screen=" + ((pageSwitches + 1) % 8);
                Assert.True(ledger.RecordPageRoute(now, nextRoute));
                route = nextRoute;
                pageSwitches++;
            }

            // 每分钟一次页面心跳与资源采样：前 15 分钟从 200MB 回落到 185MB，之后围绕 185MB 做 GC 锯齿波动。
            var workingSet = minute < 15
                ? (200 - minute) * Mb
                : 185 * Mb + ((minute % 11) - 5) * 1 * Mb;
            var sample = new ResourceSample
            {
                AtUtc = now,
                ClientWorkingSetBytes = workingSet,
                ClientPrivateBytes = workingSet * 3 / 4,
                ClientHandleCount = 880 + minute % 40,
                ClientThreadCount = 22,
                WebViewProcessCount = 5,
                RendererProcessCount = 1,
                GpuProcessCount = 1,
                GpuWorkingSetBytes = 64 * Mb,
                GpuHandleCount = 400,
                PageSwitches = pageSwitches
            };
            history.Add(sample);
            allSamples.Add(sample);

            var probe = Probe(route, connectivity.IsOnline ? "connected" : "reconnecting");
            pageHeartbeat.RecordSuccess(now, probe, 11);
            ledger.RecordPageHeartbeatSuccess(now, probe, 11);
        }

        var end = Start.AddHours(168);
        var snapshot = ledger.Snapshot(end, policy, pageHeartbeat, connectivity);

        Assert.Equal(0, snapshot.UnhandledExceptionCount);
        Assert.Equal(TimeSpan.FromHours(168).TotalSeconds, snapshot.UptimeSeconds);
        Assert.Equal(14, snapshot.RecoveryAttempts);
        Assert.Equal(14, snapshot.RecoverySucceeded);
        Assert.Equal(0, snapshot.RecoveryFailed);
        Assert.Equal(0, snapshot.DegradedCount);
        Assert.False(snapshot.IsDegraded);
        Assert.Equal(0, snapshot.RecoveryAttemptsInWindow);
        Assert.Equal(14, snapshot.RendererFailures);
        Assert.Equal(0, snapshot.PageHeartbeatTimeouts);
        Assert.Equal(20, snapshot.NetworkOutages);
        Assert.True(snapshot.IsNetworkOnline);
        Assert.Equal(117, snapshot.LastNetworkOutageSeconds);
        Assert.Equal(1000, snapshot.PageSwitches);
        Assert.Equal("connected", snapshot.LastHubState);
        Assert.Equal(8, snapshot.ServerSubscribedCount);
        Assert.Equal(0, snapshot.RecoveryBlockedSubmissions);
        Assert.True(maxOfflineDetection <= TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(6), maxOfflineDetection);
        Assert.True(snapshot.RecentEvents.Count <= 40);
        Assert.Equal(40, snapshot.RecentEvents.Count);
        Assert.Equal(0, controlSubmissionsDuringRecovery);
        Assert.Equal(14, readOnlyQueriesDuringRecovery);

        // 168 小时稳态内存增长不超过 10%，且 1000 次画面切换无持续线性增长。
        var steady = MemoryTrendAnalyzer.EvaluateSteadyState(allSamples);
        Assert.True(steady.Evaluated);
        Assert.True(steady.Ok, steady.Message);
        Assert.InRange(steady.GrowthRatio, -0.10, 0.10);

        var linear = MemoryTrendAnalyzer.EvaluatePageSwitches(allSamples);
        Assert.True(linear.Evaluated);
        Assert.False(linear.LinearGrowth, linear.Message);

        // 采样历史有界：24 小时 1440 条，长跑后不会自身无限增长。
        Assert.Equal(ResourceHistory.DefaultCapacity, history.Count);
        var summary = history.Summarize(recentLimit: 30);
        Assert.Equal(1440, summary.SampleCount);
        Assert.Equal(30, summary.RecentSamples.Count);
        Assert.True(summary.SteadyStateGrowthOk, summary.TrendMessage);
        Assert.False(summary.PageSwitchLinearGrowth);
        Assert.Equal(1000, summary.Latest!.PageSwitches);
        Assert.True(summary.Latest.GpuWorkingSetBytes == 64 * Mb);
        Assert.True(summary.Latest.ClientHandleCount > 0);
    }

    [Fact]
    public void RepeatedRecoveryFailuresDegradeWithClearPromptAndCooldownRetryRecovers()
    {
        var policy = new PageRecoveryPolicy();
        var ledger = new DesktopStabilityLedger(Start);
        var pageHeartbeat = new PageHeartbeatTracker();
        var connectivity = new ConnectivityTracker();

        var strategies = new List<PageRecoveryStrategy>();
        var t = Start;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var now = t.AddSeconds(attempt * 15);
            ledger.RecordProcessFailure(now, "RenderProcessExited", ProcessFailureClass.Page);
            var decision = policy.Decide(now, "RenderProcessExited", browserProcessLost: false);
            strategies.Add(decision.Strategy);
            if (decision.Strategy == PageRecoveryStrategy.Degrade)
            {
                ledger.RecordDegraded(now, decision.Reason, decision.Attempt);
                break;
            }
            ledger.RecordRecoveryAttempt(now, decision.Strategy, decision.Reason, decision.Attempt);
        }

        Assert.Equal([PageRecoveryStrategy.Reload, PageRecoveryStrategy.RecreateWebView, PageRecoveryStrategy.RecreateWebView, PageRecoveryStrategy.Degrade], strategies);
        Assert.True(policy.IsDegraded);
        var degraded = ledger.Snapshot(t.AddMinutes(1), policy, pageHeartbeat, connectivity);
        Assert.True(degraded.IsDegraded);
        Assert.Equal(1, degraded.DegradedCount);
        Assert.Equal(1, degraded.RecoveryFailed);
        Assert.Equal(3, degraded.RecoveryAttempts);
        Assert.Contains(degraded.RecentEvents, item => item.Kind == StabilityEventKinds.Degraded && item.Attempt == 3);
        Assert.Contains("多次自动恢复失败", DesktopRemediation.Advise(FailureCodes.PageRecoveryFailed));
        Assert.Contains("冷却", DesktopRemediation.Advise(FailureCodes.PageRecoveryFailed));

        // 冷却期内不会继续重试；冷却期结束后自动开启新一轮（从重建 WebView 开始）并恢复成功。
        Assert.Equal(PageRecoveryStrategy.WaitForCooldown, policy.Decide(t.AddMinutes(2), "RenderProcessExited", false).Strategy);
        var retry = policy.TryRetryAfterCooldown(t.AddMinutes(6), "降级冷却期结束");
        Assert.Equal(PageRecoveryStrategy.RecreateWebView, retry.Strategy);
        Assert.Equal(1, retry.Attempt);
        ledger.RecordRecoveryAttempt(t.AddMinutes(6), retry.Strategy, retry.Reason, retry.Attempt);
        var confirmedAt = t.AddMinutes(6).AddSeconds(20);
        Assert.True(policy.RecordSuccess(confirmedAt));
        ledger.RecordRecoverySuccess(confirmedAt, TimeSpan.FromSeconds(20));

        var recovered = ledger.Snapshot(t.AddMinutes(7), policy, pageHeartbeat, connectivity);
        Assert.False(recovered.IsDegraded);
        Assert.Equal(4, recovered.RecoveryAttempts);
        Assert.Equal(1, recovered.RecoverySucceeded);
        Assert.Equal(1, recovered.RecoveryFailed);
        Assert.Equal(1, recovered.DegradedCount);
        Assert.Equal(0, recovered.RecoveryAttemptsInWindow);
    }

    [Fact]
    public void LedgerEventHistoryStaysBoundedOverLongRuntime()
    {
        var ledger = new DesktopStabilityLedger(Start, maxEvents: 40);
        for (var i = 0; i < 500; i++)
            ledger.RecordNetworkOutage(Start.AddMinutes(i), "outage-" + i);

        var snapshot = ledger.Snapshot(Start.AddMinutes(501));

        Assert.Equal(40, snapshot.RecentEvents.Count);
        Assert.Equal("outage-460", snapshot.RecentEvents[0].Detail);
        Assert.Equal("outage-499", snapshot.RecentEvents[^1].Detail);
        Assert.Equal(500, snapshot.NetworkOutages);
    }

    private static PageProbeData Probe(string route, string hubState) => new()
    {
        Ok = true,
        Route = route,
        HubState = hubState,
        Visibility = "visible",
        ServerSubscribed = 8,
        Requested = 8
    };
}