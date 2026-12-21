using Scada.Desktop.Api;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

internal enum AcquireAction
{
    Success,
    Retry,
    Stop
}

internal readonly record struct AcquireStep(
    AcquireAction Action,
    string? FatalMessage,
    string? OverlayTitle,
    string? OverlayDetail,
    TimeSpan? Delay,
    bool LogRetryLimit,
    string? Suggestion = null);

internal enum ReloginAction
{
    Success,
    Retry,
    Fatal
}

internal readonly record struct ReloginStep(ReloginAction Action, string? FatalMessage, string OverlayTitle, string OverlayDetail, string? Suggestion = null);

/// <summary>主窗口的自动登录、会话过期重登和主备切换门槛。不创建 WebView，也不弹窗。</summary>
internal static class ClientSessionRecovery
{
    public static AcquireStep ClassifyAcquire(LoginResult result, int attempt, int maxNetworkAttempts)
    {
        switch (result.Status)
        {
            case LoginStatus.Success:
                return new(AcquireAction.Success, null, null, null, null, false);
            case LoginStatus.MustChangePassword:
                return new(AcquireAction.Stop, result.Message, null, null, null, false);
            case LoginStatus.InvalidCredentials:
                return new(AcquireAction.Stop, DesktopLaunchError.InvalidCredentialsMessage(result.Message), null, null, null, false);
            case LoginStatus.RateLimited:
                var wait = result.RetryAfter is { } retry && retry > TimeSpan.Zero ? retry : TimeSpan.FromMinutes(1);
                var seconds = Math.Max(1, (int)wait.TotalSeconds);
                return new AcquireStep(AcquireAction.Stop, null, "登录暂时受限", $"{result.Message}\n{seconds} 秒内不会重复尝试，请稍后在托盘中重新启动。", wait, false,
                    $"等待 {seconds} 秒后在托盘菜单选择“重新启动画面”；不要反复重启，以免延长登录限流。");
            case LoginStatus.Network:
            case LoginStatus.Server:
                if (maxNetworkAttempts > 0 && attempt >= maxNetworkAttempts)
                    return new AcquireStep(AcquireAction.Stop, null, null, null, null, true);
                return new AcquireStep(AcquireAction.Retry, null, "正在连接服务器…",
                    $"{result.Message}\n处理建议：{DesktopRemediation.NetworkAdvice}\n第 {attempt} 次重试，15 秒后继续。",
                    TimeSpan.FromSeconds(15), false, DesktopRemediation.NetworkAdvice);
            default:
                return new(AcquireAction.Stop, result.Message, null, null, null, false);
        }
    }

    public static ReloginStep ClassifyRelogin(LoginResult result, int attempts) => result.Status switch
    {
        LoginStatus.Success => new(ReloginAction.Success, null, string.Empty, string.Empty),
        LoginStatus.Network or LoginStatus.Server => new(ReloginAction.Retry, null, "重新登录失败",
            $"{result.Message}\n处理建议：{DesktopRemediation.NetworkAdvice}\n10 秒后重试（第 {attempts} 次）。", DesktopRemediation.NetworkAdvice),
        _ => new(ReloginAction.Fatal, DesktopLaunchError.InvalidCredentialsMessage(result.Message), string.Empty, string.Empty)
    };

    public static TimeSpan ReloginSpacing(DateTime utcNow, DateTime lastAttemptUtc)
    {
        var since = utcNow - lastAttemptUtc;
        var gap = TimeSpan.FromSeconds(10);
        return since >= gap ? TimeSpan.Zero : gap - since;
    }

    public static bool CanBeginFailover(bool switching, bool reloginInProgress, bool shuttingDown, bool hasPasswordCipher) =>
        !switching && !reloginInProgress && !shuttingDown && hasPasswordCipher;
}
