using System.Net;
using System.Net.Sockets;
using Scada.Desktop.Api;
using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Tests;

public sealed class ClientSessionRecoveryTests
{
    [Fact]
    public void NetworkRetriesThenStopsAtTheAttemptLimitWithoutAFatalDialog()
    {
        var first = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.Network, "连接被拒绝"), 1, 3);
        Assert.Equal(AcquireAction.Retry, first.Action);
        Assert.Equal(TimeSpan.FromSeconds(15), first.Delay);
        Assert.Contains("第 1 次", first.OverlayDetail);

        var last = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.Server, "服务不可用"), 3, 3);
        Assert.Equal(AcquireAction.Stop, last.Action);
        Assert.True(last.LogRetryLimit);
        Assert.Null(last.FatalMessage);
        Assert.Null(last.OverlayTitle);
    }

    [Fact]
    public void RateLimitWaitsThenStopsAndMustChangeIsFatalImmediately()
    {
        var limited = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.RateLimited, "稍后再试", TimeSpan.Zero), 1, 0);
        Assert.Equal(AcquireAction.Stop, limited.Action);
        Assert.Equal(TimeSpan.FromMinutes(1), limited.Delay);
        Assert.Equal("登录暂时受限", limited.OverlayTitle);
        Assert.Null(limited.FatalMessage);

        var given = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.RateLimited, "稍后再试", TimeSpan.FromSeconds(20)), 1, 0);
        Assert.Equal(TimeSpan.FromSeconds(20), given.Delay);

        var mustChange = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.MustChangePassword, "请先修改密码"), 1, 3);
        Assert.Equal(AcquireAction.Stop, mustChange.Action);
        Assert.Equal("请先修改密码", mustChange.FatalMessage);
        Assert.Null(mustChange.Delay);

        var invalid = ClientSessionRecovery.ClassifyAcquire(Result(LoginStatus.InvalidCredentials, "用户名或密码错误"), 1, 0);
        Assert.Contains("请重新输入密码", invalid.FatalMessage);
        Assert.Equal(DesktopLaunchError.InvalidCredentialsMessage("用户名或密码错误"), invalid.FatalMessage);
    }

    [Fact]
    public void ReloginRetriesTransportFailuresAndTreatsOtherStatusesAsFatal()
    {
        var retry = ClientSessionRecovery.ClassifyRelogin(Result(LoginStatus.Server, "超时"), 2);
        Assert.Equal(ReloginAction.Retry, retry.Action);
        Assert.Equal("重新登录失败", retry.OverlayTitle);
        Assert.Contains("第 2 次", retry.OverlayDetail);

        var invalid = ClientSessionRecovery.ClassifyRelogin(Result(LoginStatus.InvalidCredentials, "用户名或密码错误"), 1);
        Assert.Equal(ReloginAction.Fatal, invalid.Action);
        Assert.Equal(DesktopLaunchError.InvalidCredentialsMessage("用户名或密码错误"), invalid.FatalMessage);

        var limited = ClientSessionRecovery.ClassifyRelogin(Result(LoginStatus.RateLimited, "稍后再试"), 1);
        Assert.Equal(ReloginAction.Fatal, limited.Action);

        var success = ClientSessionRecovery.ClassifyRelogin(Result(LoginStatus.Success, "ok"), 1);
        Assert.Equal(ReloginAction.Success, success.Action);
        Assert.Null(success.FatalMessage);
    }

    [Fact]
    public async Task OfflineStartupKeepsRetryingWithActionableAdviceInsteadOfAFatalDialog()
    {
        using var client = new ServerApiClient("http://127.0.0.1:5080", new OfflineHandler());
        var result = await client.LoginAsync("kiosk01", "secret");

        Assert.Equal(LoginStatus.Network, result.Status);
        var step = ClientSessionRecovery.ClassifyAcquire(result, 1, 0);
        Assert.Equal(AcquireAction.Retry, step.Action);
        Assert.Null(step.FatalMessage);
        Assert.Equal("正在连接服务器…", step.OverlayTitle);
        Assert.Equal(TimeSpan.FromSeconds(15), step.Delay);
        Assert.Contains("处理建议", step.OverlayDetail);
        Assert.Contains("第 1 次重试", step.OverlayDetail);
        Assert.Contains("自动重试", step.Suggestion);
        Assert.Contains("服务器", step.Suggestion);

        var relogin = ClientSessionRecovery.ClassifyRelogin(result, 2);
        Assert.Equal(ReloginAction.Retry, relogin.Action);
        Assert.Contains("处理建议", relogin.OverlayDetail);
        Assert.Contains("10 秒后重试", relogin.OverlayDetail);
        Assert.NotNull(relogin.Suggestion);
    }

    [Fact]
    public void ReloginSpacingAndFailoverGate()
    {
        var now = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        Assert.Equal(TimeSpan.Zero, ClientSessionRecovery.ReloginSpacing(now, DateTime.MinValue));
        Assert.Equal(TimeSpan.Zero, ClientSessionRecovery.ReloginSpacing(now, now.AddSeconds(-10)));
        Assert.Equal(TimeSpan.FromSeconds(7), ClientSessionRecovery.ReloginSpacing(now, now.AddSeconds(-3)));

        Assert.True(ClientSessionRecovery.CanBeginFailover(false, false, false, true));
        Assert.False(ClientSessionRecovery.CanBeginFailover(true, false, false, true));
        Assert.False(ClientSessionRecovery.CanBeginFailover(false, true, false, true));
        Assert.False(ClientSessionRecovery.CanBeginFailover(false, false, true, true));
        Assert.False(ClientSessionRecovery.CanBeginFailover(false, false, false, false));
    }

    private static LoginResult Result(LoginStatus status, string message, TimeSpan? retryAfter = null) =>
        new(status, status == LoginStatus.Success ? new SessionData("token", "2099-01-01T00:00:00Z", "{}", "zh-CN", false) : null, message, retryAfter);

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(
                new HttpRequestException("connection refused", new SocketException((int)SocketError.ConnectionRefused)));
    }
}
