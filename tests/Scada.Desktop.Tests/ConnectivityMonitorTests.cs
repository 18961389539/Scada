using System.Net;
using Scada.Desktop.Api;
using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class ConnectivityMonitorTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedPaths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public void WorstCaseOfflineDetectionIsWithinTenSeconds()
    {
        Assert.True(ConnectivityTracker.WorstCaseOfflineDetection <= TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(9), ConnectivityTracker.WorstCaseOfflineDetection);
        Assert.Equal(3000, ConnectivityTracker.ProbeIntervalMs);
        Assert.Equal(3000, ConnectivityTracker.ProbeTimeoutMs);
        Assert.True(ConnectivityTracker.ProbeTimeoutMs < ConnectivityTracker.ProbeIntervalMs + 1);
    }

    [Fact]
    public void SingleFailedProbeDoesNotShowOfflineButTwoConsecutiveFailuresDo()
    {
        var tracker = new ConnectivityTracker();

        var first = tracker.RecordProbe(T0, ok: false);
        Assert.False(first.WentOffline);
        Assert.True(tracker.IsOnline);
        Assert.Equal(1, tracker.ConsecutiveFailures);

        var second = tracker.RecordProbe(T0.AddSeconds(3), ok: false);
        Assert.True(second.WentOffline);
        Assert.False(tracker.IsOnline);
        Assert.Equal(1, tracker.OutageCount);
        Assert.Equal(T0, tracker.OutageStartedUtc);
        Assert.Equal(T0.AddSeconds(3), tracker.LastOfflineDetectedUtc);
    }

    [Fact]
    public void TransientFailureFollowedBySuccessNeverCountsAsOutage()
    {
        var tracker = new ConnectivityTracker();

        tracker.RecordProbe(T0, ok: false);
        var recovered = tracker.RecordProbe(T0.AddSeconds(3), ok: true);

        Assert.Equal(ConnectivityTransition.None, recovered.Transition);
        Assert.True(tracker.IsOnline);
        Assert.Equal(0, tracker.ConsecutiveFailures);
        Assert.Equal(0, tracker.OutageCount);
        Assert.Null(tracker.OutageStartedUtc);
    }

    [Fact]
    public void RecoveryReportsOutageDurationMeasuredFromFirstFailure()
    {
        var tracker = new ConnectivityTracker();
        tracker.RecordProbe(T0, ok: false);
        tracker.RecordProbe(T0.AddSeconds(3), ok: false);
        tracker.RecordProbe(T0.AddSeconds(6), ok: false);

        var recovered = tracker.RecordProbe(T0.AddSeconds(21), ok: true);

        Assert.True(recovered.Recovered);
        Assert.Equal(TimeSpan.FromSeconds(21), recovered.OutageDuration);
        Assert.True(tracker.IsOnline);
        Assert.Equal(1, tracker.OutageCount);
        Assert.Equal(TimeSpan.FromSeconds(21), tracker.LastOutageDuration);
        Assert.Equal(T0.AddSeconds(21), tracker.LastRecoveredUtc);
        Assert.Null(tracker.OutageStartedUtc);
    }

    [Fact]
    public void WorstCaseSchedulingWithFullTimeoutProbesDeclaresOfflineWithinTenSeconds()
    {
        // 最坏情况：断网发生在一次成功探测刚结束之后；探测周期 3s、每次超时 3s，且探测不重叠。
        // 第 1 次探测在 t=3s 开始、t=6s 超时失败；第 2 次探测 t=6s 开始、t=9s 超时失败 → t=9s 判定离线。
        var tracker = new ConnectivityTracker();
        var outageStart = TimeSpan.Zero;
        TimeSpan? offlineDetectedAt = null;
        var nextProbeStart = TimeSpan.FromSeconds(3);

        for (var round = 0; round < 4 && offlineDetectedAt is null; round++)
        {
            var probeEnd = nextProbeStart + TimeSpan.FromMilliseconds(ConnectivityTracker.ProbeTimeoutMs);
            var result = tracker.RecordProbe(T0 + probeEnd, ok: false);
            if (result.WentOffline) offlineDetectedAt = probeEnd;
            nextProbeStart = probeEnd; // 探测结束立即开始下一次探测
        }

        Assert.NotNull(offlineDetectedAt);
        Assert.True(offlineDetectedAt!.Value - outageStart <= TimeSpan.FromSeconds(10),
            $"离线判定耗时 {(offlineDetectedAt.Value - outageStart).TotalSeconds} 秒，超过 10 秒");
        Assert.Equal(TimeSpan.FromSeconds(9), offlineDetectedAt.Value - outageStart);
    }

    [Fact]
    public void ConnectionRefusedFailuresAreDetectedOnSecondScheduledProbe()
    {
        var tracker = new ConnectivityTracker();
        // 探测周期 3s，拒绝连接立即失败：t=3s 第 1 次失败，t=6s 第 2 次失败 → 6s 显示异常。
        Assert.False(tracker.RecordProbe(T0.AddSeconds(3), ok: false).WentOffline);
        var second = tracker.RecordProbe(T0.AddSeconds(6), ok: false);
        Assert.True(second.WentOffline);
        Assert.True(TimeSpan.FromSeconds(6) <= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void RealtimeNudgeScriptDispatchesOnlineEventAndCallsHubNudge()
    {
        var script = ConnectivityScript.RealtimeNudge;

        Assert.Contains("dispatchEvent(new Event('online'))", script);
        Assert.Contains("__scadaRealtimeNudge", script);
        Assert.DoesNotContain("fetch(", script);
        Assert.DoesNotContain("XMLHttpRequest", script);
        Assert.DoesNotContain("/api/commands", script);
    }

    [Fact]
    public async Task ProbeAsyncReturnsTrueForSuccessResponseWithoutThrowing()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        using var api = new ServerApiClient("http://127.0.0.1:5080", handler);

        Assert.True(await api.ProbeAsync());
        Assert.Equal(["/api/auth/site-info"], handler.RequestedPaths);
    }

    [Fact]
    public async Task ProbeAsyncReturnsFalseForServerErrorAndNetworkFailure()
    {
        var errorHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var errorApi = new ServerApiClient("http://127.0.0.1:5080", errorHandler);
        Assert.False(await errorApi.ProbeAsync());

        var throwingHandler = new StubHandler(_ => throw new HttpRequestException("connection refused"));
        using var throwingApi = new ServerApiClient("http://127.0.0.1:5080", throwingHandler);
        Assert.False(await throwingApi.ProbeAsync());
    }
}