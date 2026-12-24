using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

/// <summary>诊断清单里的失败分类；同时用来映射现场可执行的处理建议。</summary>
internal static class FailureCodes
{
    public const string WebViewMissing = "webview_missing";
    public const string WebViewUnsupported = "webview_unsupported";
    public const string WebViewInitFailed = "webview_init_failed";
    public const string WebViewProcessFailed = "webview_process_failed";
    public const string PageHeartbeatTimeout = "page_heartbeat_timeout";
    public const string PageRecoveryFailed = "page_recovery_failed";
    public const string Offline = "offline";
    public const string HeartbeatFailed = "heartbeat_failed";
    public const string HaFailoverFailed = "ha_failover_failed";
    public const string NavigationFailed = "navigation_failed";
    public const string VersionBlocked = "version_blocked";
    public const string LicenseBlocked = "license_blocked";
    public const string AuthFailed = "auth_failed";
    public const string ConfigInvalid = "config_invalid";
    public const string StartupFailed = "startup_failed";
}

/// <summary>
/// 失败原因 → 现场处理建议。诊断清单、启动覆盖层和托盘提示共用同一份文案，
/// 避免同一个故障在不同位置给出互相矛盾的说法。
/// </summary>
internal static class DesktopRemediation
{
    public const string NetworkAdvice = "检查本机网线/Wi-Fi、服务器地址与端口，确认服务端已启动（主备部署时确认主机在线）；恢复后客户端会自动重试并返回原画面。";
    public const string WebViewMissingAdvice = "请安装 Microsoft Edge WebView2 Runtime（标准用户选择“每用户安装”即可，无需管理员权限），安装后在托盘菜单重新启动画面。";
    public const string WebViewBrokenAdvice = "在 Windows“设置→应用”中修复 Microsoft Edge WebView2 Runtime，或重新安装后再从托盘菜单重新启动画面；仍失败请在托盘菜单导出诊断清单。";
    public const string WebViewUnsupportedAdvice = "当前 WebView2 Runtime 版本低于最低支持基线，请使用本机离线修复包升级（无需先卸载），升级后从托盘菜单重新启动画面；仍失败请导出诊断清单。";
    public const string FailoverAdvice = "确认主机已提升为 Primary 且本机可访问主机地址；客户端按 30/60 秒退避重试，连续失败暂停 10 分钟后自动恢复，也可在托盘菜单重新启动画面。";
    public const string VersionBlockedAdvice = "当前客户端版本低于服务端最低要求，请按提示打开下载页面安装新版本；旧版本仍可启动，升级脚本校验失败时会保留上一可启动版本。";
    public const string LicenseBlockedAdvice = "网页接口已暂停，采集仍继续。请在授权页安装有效许可证后重新打开画面。";
    public const string AuthFailedAdvice = "在托盘菜单打开“设置”，重新输入账号密码；连续失败可能触发登录限流，请按提示稍后重试。";
    public const string ConfigInvalidAdvice = "在托盘菜单打开“设置”，检查服务器地址、显示目标与显示配置后保存。";
    public const string NavigationFailedAdvice = "检查服务器是否已启动、地址和端口是否正确；客户端 10 秒后自动重载，也可在托盘菜单选择“重新加载画面”。";
    public const string HeartbeatFailedAdvice = "心跳暂时失败不影响已打开的画面；若同时无法刷新数据，请按断网处理：检查网络和服务器状态，恢复后客户端会自动继续心跳。";
    public const string PageHeartbeatTimeoutAdvice = "画面心跳连续无响应，客户端已优先自动重载或重建页面；页面恢复后不会自动提交未完成的设备操作，请核对现场后重新操作。若反复超时，请检查终端内存/CPU 与 WebView2 Runtime 版本，并在托盘导出故障诊断包。";
    public const string PageRecoveryFailedAdvice = "画面多次自动恢复失败，已暂停自动恢复并将在冷却期结束后自动重试。请检查服务器与网络状态；也可在托盘选择“重新加载画面”或重启客户端，仍失败请在托盘导出故障诊断包。";

    public static string Advise(string? failureCode) => (failureCode ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        FailureCodes.WebViewMissing => $"{WebViewMissingAdvice}\n下载地址：{WebViewRuntimeCheck.DownloadUrl}",
        FailureCodes.WebViewUnsupported => $"{WebViewUnsupportedAdvice}\n下载地址：{WebViewRuntimeCheck.DownloadUrl}",
        FailureCodes.WebViewInitFailed or FailureCodes.WebViewProcessFailed => WebViewBrokenAdvice,
        FailureCodes.PageHeartbeatTimeout => PageHeartbeatTimeoutAdvice,
        FailureCodes.PageRecoveryFailed => PageRecoveryFailedAdvice,
        FailureCodes.Offline or FailureCodes.HeartbeatFailed => NetworkAdvice,
        FailureCodes.HaFailoverFailed => FailoverAdvice,
        FailureCodes.NavigationFailed => NavigationFailedAdvice,
        FailureCodes.VersionBlocked => VersionBlockedAdvice,
        FailureCodes.LicenseBlocked => LicenseBlockedAdvice,
        FailureCodes.AuthFailed => AuthFailedAdvice,
        FailureCodes.ConfigInvalid => ConfigInvalidAdvice,
        FailureCodes.StartupFailed => "查看日志目录中的最新桌面日志；修复后可在托盘菜单重新启动画面，仍失败请导出诊断清单。",
        _ => string.Empty
    };
}

internal sealed class HeartbeatRecord
{
    public DateTime AtUtc { get; set; }
    public bool Ok { get; set; }
    public string? HaRole { get; set; }
    public string? Error { get; set; }
}

internal sealed class FailoverRecord
{
    public DateTime AtUtc { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
}

internal sealed class DesktopPolicySnapshot
{
    public string? MinimumVersion { get; set; }
    public string? LatestVersion { get; set; }
    public bool UpdateRequired { get; set; }
    public bool UpdateAvailable { get; set; }
}

/// <summary>
/// 画面进程写到本机数据目录的运行状态快照。守护进程托盘「导出诊断清单」和
/// --export-diagnostics 读取它，因此只保存诊断所需字段，不保存密码、令牌或会话内容。
/// </summary>
internal sealed class DesktopRuntimeStatus
{
    public string? WebView2Version { get; set; }
    public string? EffectiveServerUrl { get; set; }
    public string? SiteName { get; set; }
    public string? HaNode { get; set; }
    public string? HaRole { get; set; }
    public int? HeartbeatIntervalSeconds { get; set; }
    public DateTime? LastHeartbeatUtc { get; set; }
    public DateTime? LastHeartbeatSuccessUtc { get; set; }
    public bool? LastHeartbeatOk { get; set; }
    public string? LastHeartbeatError { get; set; }
    public DesktopPolicySnapshot? Policy { get; set; }
    public List<HeartbeatRecord> RecentHeartbeats { get; set; } = [];
    public FailoverRecord? LastFailover { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureReason { get; set; }
    /// <summary>长时间运行稳定性账本：恢复/降级、页面心跳、网络中断、画面切换统计。</summary>
    public StabilitySnapshot? Stability { get; set; }
    /// <summary>最近资源采样（客户端内存/句柄、GPU 进程）与内存趋势判断。</summary>
    public ResourceMetricsSnapshot? Resources { get; set; }
    /// <summary>本地托管服务端状态：仅 desktop 自己拉起的进程可出现 PID。</summary>
    public string? ManagedServerState { get; set; }
    public int? ManagedServerPid { get; set; }
    public int? ManagedServerPort { get; set; }
    public string? ManagedServerError { get; set; }
    public int? ManagedServerPortOwnerPid { get; set; }
    public string? ManagedServerPortOwner { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

internal static class DesktopRuntimeStatusStore
{
    /// <summary>后台托管服务监督器发出现场提示的轻量出口；由守护进程托盘接管，测试或退出时为空。</summary>
    public static Action<string, ToolTipIcon>? BalloonSink { get; set; }
    public static void RequestBalloon(string text, ToolTipIcon icon) => BalloonSink?.Invoke(text, icon);

    private const int MaxRecentHeartbeats = 5;
    private const string MutexName = @"Local\Scada.Desktop.RuntimeStatus";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static DesktopRuntimeStatus Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new DesktopRuntimeStatus();
            var status = JsonSerializer.Deserialize<DesktopRuntimeStatus>(File.ReadAllText(path), Json);
            if (status is null) return new DesktopRuntimeStatus();
            status.RecentHeartbeats ??= [];
            return status;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new DesktopRuntimeStatus();
        }
    }

    public static void Save(string path, DesktopRuntimeStatus status)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(status, Json);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, json);
            if (File.Exists(path)) File.Replace(temp, path, null, ignoreMetadataErrors: true);
            else File.Move(temp, path);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理失败不影响主流程 */ }
        }
    }

    /// <summary>读改写；多个画面进程（多屏）可能同时更新，用会话内互斥体串行化，失败只记日志不打断画面。</summary>
    public static void Update(string path, Action<DesktopRuntimeStatus> mutate, DateTime? utcNow = null)
    {
        Mutex? mutex = null;
        var acquired = false;
        try
        {
            try { mutex = new Mutex(false, MutexName); acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException) { /* 退化为无锁更新 */ }
            var status = Load(path);
            mutate(status);
            status.UpdatedUtc = utcNow ?? DateTime.UtcNow;
            Save(path, status);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLogger.Warn("写入运行状态失败：" + exception.Message);
        }
        finally
        {
            if (acquired) { try { mutex?.ReleaseMutex(); } catch { /* 进程退出阶段忽略 */ } }
            mutex?.Dispose();
        }
    }

    public static void AppendHeartbeat(DesktopRuntimeStatus status, DateTime atUtc, bool ok, string? haRole, string? error)
    {
        status.LastHeartbeatUtc = atUtc;
        status.LastHeartbeatOk = ok;
        if (ok)
        {
            status.LastHeartbeatSuccessUtc = atUtc;
            status.LastHeartbeatError = null;
        }
        else
        {
            status.LastHeartbeatError = error;
        }
        status.RecentHeartbeats ??= [];
        status.RecentHeartbeats.Add(new HeartbeatRecord { AtUtc = atUtc, Ok = ok, HaRole = haRole, Error = error });
        if (status.RecentHeartbeats.Count > MaxRecentHeartbeats)
            status.RecentHeartbeats.RemoveRange(0, status.RecentHeartbeats.Count - MaxRecentHeartbeats);
    }
}
