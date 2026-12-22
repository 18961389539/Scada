using System.Text.Json;
using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class PageHeartbeatTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ScriptProbesPageAndReportsRouteHubAndRecoveryGuardState()
    {
        var script = PageHeartbeatScript.Build();

        Assert.Contains("__scadaHubDiagnostics", script);
        Assert.Contains("location.pathname", script);
        Assert.Contains("__scadaDesktopRecoveryGuard", script);
        Assert.Contains("JSON.stringify", script);
        Assert.Contains("serverSubscribedCount", script);
        Assert.Contains("tagSubscriptionCount", script);
        Assert.Contains("document.visibilityState", script);
    }

    [Fact]
    public void ParseReadsExecuteScriptStringLiteralAndPlainJson()
    {
        var payload = JsonSerializer.Serialize(new
        {
            ok = true,
            route = "/runtime?screen=3",
            hub = "connected",
            subs = 12,
            req = 15,
            blocked = 2,
            vis = "visible",
            t = 1700000000000L
        });
        // ExecuteScriptAsync 返回的是 JS 字符串结果的 JSON 字面量（即字符串的 JSON 编码）。
        var fromExecuteScript = JsonSerializer.Serialize(payload);

        var parsed = PageHeartbeatScript.Parse(fromExecuteScript);

        Assert.NotNull(parsed);
        Assert.True(parsed!.Ok);
        Assert.Equal("/runtime?screen=3", parsed.Route);
        Assert.Equal("connected", parsed.HubState);
        Assert.Equal(12, parsed.ServerSubscribed);
        Assert.Equal(15, parsed.Requested);
        Assert.Equal(2, parsed.BlockedSubmissions);
        Assert.Equal("visible", parsed.Visibility);
        Assert.Equal(1700000000000L, parsed.PageTimeMs);

        var plain = PageHeartbeatScript.Parse(payload);
        Assert.NotNull(plain);
        Assert.Equal("/runtime?screen=3", plain!.Route);
        Assert.Equal(12, plain.ServerSubscribed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("undefined")]
    [InlineData("\"not-json\"")]
    [InlineData("\"{\\\"ok\\\":")]
    [InlineData("123")]
    public void ParseReturnsNullForMissingOrMalformedResponses(string? raw)
    {
        Assert.Null(PageHeartbeatScript.Parse(raw));
    }

    [Fact]
    public void SingleMissedProbeIsNotYetTimedOutButTwoConsecutiveAre()
    {
        var tracker = new PageHeartbeatTracker(timeoutThreshold: 2);
        var data = new PageProbeData { Ok = true, Route = "/runtime", HubState = "connected" };

        Assert.Equal(PageHeartbeatResult.Healthy, tracker.RecordSuccess(T0, data, 15));
        Assert.Equal(T0, tracker.LastSuccessUtc);
        Assert.Equal(15, tracker.LastLatencyMs);

        Assert.Equal(PageHeartbeatResult.Missed, tracker.RecordTimeout(T0.AddSeconds(5), 4000));
        Assert.False(tracker.IsTimedOut);
        Assert.Equal(1, tracker.ConsecutiveTimeouts);

        Assert.Equal(PageHeartbeatResult.TimedOut, tracker.RecordTimeout(T0.AddSeconds(10), 4000));
        Assert.True(tracker.IsTimedOut);
        Assert.Equal(2, tracker.TotalTimeouts);

        // 超时后重新响应：标记恢复并清零连续计数，历史超时总数保留。
        Assert.Equal(PageHeartbeatResult.Restored, tracker.RecordSuccess(T0.AddSeconds(15), data, 21));
        Assert.False(tracker.IsTimedOut);
        Assert.Equal(0, tracker.ConsecutiveTimeouts);
        Assert.Equal(2, tracker.TotalTimeouts);
        Assert.Equal(T0.AddSeconds(15), tracker.LastSuccessUtc);
        Assert.Equal(21, tracker.LastLatencyMs);
    }

    [Fact]
    public void SuccessfulProbeBetweenMissesResetsTheConsecutiveCounter()
    {
        var tracker = new PageHeartbeatTracker(timeoutThreshold: 2);
        var data = new PageProbeData { Ok = true, Route = "/runtime" };

        tracker.RecordTimeout(T0, 4000);
        tracker.RecordSuccess(T0.AddSeconds(5), data, 10);
        var second = tracker.RecordTimeout(T0.AddSeconds(10), 4000);

        Assert.Equal(PageHeartbeatResult.Missed, second);
        Assert.False(tracker.IsTimedOut);
        Assert.Equal(2, tracker.TotalTimeouts);
        Assert.Equal(1, tracker.ConsecutiveTimeouts);
    }

    [Fact]
    public void ResetAfterRecoveryClearsConsecutiveStateButKeepsDiagnosticTotal()
    {
        var tracker = new PageHeartbeatTracker(timeoutThreshold: 2);
        tracker.RecordTimeout(T0, 4000);
        tracker.RecordTimeout(T0.AddSeconds(5), 4000);

        tracker.ResetAfterRecovery();

        Assert.False(tracker.IsTimedOut);
        Assert.Equal(0, tracker.ConsecutiveTimeouts);
        Assert.Equal(2, tracker.TotalTimeouts);
        Assert.Equal(PageHeartbeatResult.Missed, tracker.RecordTimeout(T0.AddSeconds(10), 4000));
    }

    [Fact]
    public void DescribeTimeoutIncludesLastSuccessPageRouteHubStateAndMissingHistory()
    {
        var tracker = new PageHeartbeatTracker();
        var empty = tracker.DescribeTimeout(TimeSpan.FromSeconds(4));
        Assert.Contains("尚无成功记录", empty);
        Assert.Contains("未知", empty);

        var data = new PageProbeData { Ok = true, Route = "/runtime?screen=3", HubState = "reconnecting" };
        tracker.RecordSuccess(T0, data, 12);
        tracker.RecordTimeout(T0.AddSeconds(5), 4000);
        tracker.RecordTimeout(T0.AddSeconds(10), 4000);

        var description = tracker.DescribeTimeout(TimeSpan.FromSeconds(4));

        Assert.Contains("连续 2 次超过 4 秒未响应", description);
        Assert.Contains("/runtime?screen=3", description);
        Assert.Contains("reconnecting", description);
        Assert.Contains(T0.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), description);
    }
}