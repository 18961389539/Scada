using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

internal sealed class DiagnosticsClient
{
    public string? AppVersion { get; set; }
    public string? ClientId { get; set; }
    public string? UserName { get; set; }
    public bool HasSavedPassword { get; set; }
    public string? MachineName { get; set; }
    public string? WindowsUser { get; set; }
    public bool IsElevated { get; set; }
    public bool IsStandardUser { get; set; }
    public string? OsVersion { get; set; }
    public string? ProcessPath { get; set; }
    public string? ConfigScope { get; set; }
    public string? TargetKind { get; set; }
    public int? TargetId { get; set; }
    public string? TargetName { get; set; }
    public string? InstallVersion { get; set; }
    public string? InstallScope { get; set; }
    public string? InstallRoot { get; set; }
}

internal sealed class DiagnosticsWebView
{
    public bool Available { get; set; }
    public bool Usable { get; set; }
    public string State { get; set; } = "unknown";
    public List<string> RepairActions { get; set; } = [];
    public string? Version { get; set; }
    public string? Error { get; set; }
    public string? BrowserExecutableFolder { get; set; }
    public string DownloadUrl { get; set; } = WebViewRuntimeCheck.DownloadUrl;
}

internal sealed class DiagnosticsServer
{
    public string? ConfiguredUrl { get; set; }
    public string? EffectiveUrl { get; set; }
    public string? SiteName { get; set; }
    public string? HaNode { get; set; }
    public string? HaRole { get; set; }
    public string? RoleLabel { get; set; }
    public string? ManagedState { get; set; }
    public int? ManagedPid { get; set; }
    public int? ManagedPort { get; set; }
    public string? ManagedError { get; set; }
    public int? PortOwnerPid { get; set; }
    public string? PortOwner { get; set; }
}

internal sealed class DiagnosticsHeartbeat
{
    public int? IntervalSeconds { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public bool? Ok { get; set; }
    public string? Error { get; set; }
    public DesktopPolicySnapshot? Policy { get; set; }
    public List<HeartbeatRecord> Recent { get; set; } = [];
}

internal sealed class DiagnosticsFailure
{
    public string? Code { get; set; }
    public string? Reason { get; set; }
    public string? Advice { get; set; }
}

/// <summary>
/// 现场可导出的诊断清单：客户端、WebView2、站点、当前角色、最近心跳和失败原因。
/// 只包含排障所需的非机密信息，不写密码、密码密文、令牌或会话内容。
/// </summary>
internal sealed class DesktopDiagnosticsManifest
{
    public int Format { get; set; } = 1;
    public DateTime GeneratedAtUtc { get; set; }
    public DiagnosticsClient Client { get; set; } = new();
    public DiagnosticsWebView WebView2 { get; set; } = new();
    public DiagnosticsServer Server { get; set; } = new();
    public DiagnosticsHeartbeat Heartbeat { get; set; } = new();
    public DiagnosticsFailure Failure { get; set; } = new();
    /// <summary>长时间运行稳定性统计（恢复/降级、页面心跳、网络中断、画面切换）；旧版本快照没有该字段。</summary>
    public StabilitySnapshot? Stability { get; set; }
    /// <summary>最近资源采样（客户端内存/句柄、GPU 进程）与内存趋势判断。</summary>
    public ResourceMetricsSnapshot? Resources { get; set; }
    public List<string> Advice { get; set; } = [];
}

internal sealed class DesktopDiagnosticsEnvironment
{
    public string MachineName { get; set; } = Environment.MachineName;
    public string WindowsUser { get; set; } = Environment.UserName;
    public bool IsElevated { get; set; }
    public string OsVersion { get; set; } = RuntimeInformation.OSDescription;
    public string ProcessPath { get; set; } = Environment.ProcessPath ?? string.Empty;

    public static DesktopDiagnosticsEnvironment Capture()
    {
        var elevated = false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            // 取不到身份时按标准用户处理，只影响诊断展示。
        }
        return new DesktopDiagnosticsEnvironment
        {
            MachineName = Environment.MachineName,
            WindowsUser = Environment.UserName,
            IsElevated = elevated,
            OsVersion = RuntimeInformation.OSDescription,
            ProcessPath = Environment.ProcessPath ?? string.Empty
        };
    }
}

internal static class DesktopDiagnostics
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static DesktopDiagnosticsManifest Capture(
        DesktopPaths paths,
        DesktopSettings? settings,
        string? loadError = null,
        WebViewRuntimeInfo? webView = null,
        DesktopDiagnosticsEnvironment? environment = null,
        DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var status = DesktopRuntimeStatusStore.Load(paths.RuntimeStatusFile);
        var info = webView ?? WebViewRuntimeCheck.Probe();
        var env = environment ?? DesktopDiagnosticsEnvironment.Capture();
        var install = InstallManifestStore.Load(paths.UserInstallManifestFile) ?? InstallManifestStore.Load(paths.InstallManifestFile);

        var manifest = new DesktopDiagnosticsManifest
        {
            GeneratedAtUtc = now,
            Client = new DiagnosticsClient
            {
                AppVersion = AppVersion.Current,
                ClientId = settings?.ClientId,
                UserName = settings?.UserName,
                HasSavedPassword = !string.IsNullOrWhiteSpace(settings?.PasswordCipher),
                MachineName = env.MachineName,
                WindowsUser = env.WindowsUser,
                IsElevated = env.IsElevated,
                IsStandardUser = !env.IsElevated,
                OsVersion = env.OsVersion,
                ProcessPath = env.ProcessPath,
                ConfigScope = settings?.ConfigScope,
                TargetKind = settings?.Target.Kind,
                TargetId = TargetIdOf(settings),
                TargetName = settings?.Target.TargetName,
                InstallVersion = install?.Version,
                InstallScope = install?.Scope,
                InstallRoot = install?.InstallRoot
            },
            WebView2 = new DiagnosticsWebView
            {
                Available = info.Available,
                Usable = info.Usable,
                State = info.State.ToString(),
                RepairActions = WebViewRuntimeCheck.RepairActions(info).Select(x => x.ToString()).ToList(),
                Version = info.Version,
                Error = info.Error,
                BrowserExecutableFolder = info.BrowserExecutableFolder
            },
            Server = new DiagnosticsServer
            {
                ConfiguredUrl = settings?.ServerUrl,
                EffectiveUrl = status.EffectiveServerUrl ?? settings?.ServerUrl,
                SiteName = status.SiteName,
                HaNode = status.HaNode,
                HaRole = status.HaRole,
                RoleLabel = RoleLabel(status.HaRole),
                ManagedState = status.ManagedServerState,
                ManagedPid = status.ManagedServerPid,
                ManagedPort = status.ManagedServerPort,
                ManagedError = status.ManagedServerError,
                PortOwnerPid = status.ManagedServerPortOwnerPid,
                PortOwner = status.ManagedServerPortOwner
            },
            Heartbeat = new DiagnosticsHeartbeat
            {
                IntervalSeconds = status.HeartbeatIntervalSeconds,
                LastAttemptUtc = status.LastHeartbeatUtc,
                LastSuccessUtc = status.LastHeartbeatSuccessUtc,
                Ok = status.LastHeartbeatOk,
                Error = status.LastHeartbeatError,
                Policy = status.Policy,
                Recent = status.RecentHeartbeats.ToList()
            },
            Stability = status.Stability,
            Resources = status.Resources
        };

        var failureCode = status.FailureCode;
        var failureReason = status.FailureReason;
        if (string.IsNullOrWhiteSpace(failureCode) && string.IsNullOrWhiteSpace(failureReason))
        {
            if (!info.Usable)
            {
                failureCode = info.State == WebViewRuntimeState.UnsupportedVersion ? FailureCodes.WebViewUnsupported
                    : info.State == WebViewRuntimeState.Broken ? FailureCodes.WebViewInitFailed : FailureCodes.WebViewMissing;
                failureReason = info.Error ?? "未检测到可用的 WebView2 Runtime";
            }
            else if (settings is null)
            {
                failureCode = FailureCodes.ConfigInvalid;
                failureReason = loadError ?? "桌面客户端配置缺失或无效";
            }
            else if (!string.IsNullOrWhiteSpace(loadError))
            {
                failureCode = FailureCodes.ConfigInvalid;
                failureReason = loadError;
            }
            else if (DesktopLaunchError.Read(paths) is { } launchError)
            {
                failureCode = DesktopLaunchError.IsInvalidCredentials(launchError) || DesktopLaunchError.IsMustChangePassword(launchError)
                    ? FailureCodes.AuthFailed
                    : FailureCodes.ConfigInvalid;
                failureReason = launchError;
            }
        }
        var mappedAdvice = DesktopRemediation.Advise(failureCode);
        manifest.Failure = new DiagnosticsFailure
        {
            Code = string.IsNullOrWhiteSpace(failureCode) ? null : failureCode,
            Reason = string.IsNullOrWhiteSpace(failureReason) ? null : failureReason,
            Advice = mappedAdvice.Length > 0 ? mappedAdvice : null
        };

        var advice = new List<string>();
        void AddUnique(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !advice.Contains(text, StringComparer.Ordinal)) advice.Add(text);
        }
        AddUnique(manifest.Failure.Advice);
        if (!info.Usable) AddUnique(info.Advice + "\n下载地址：" + WebViewRuntimeCheck.DownloadUrl);
        if (!string.IsNullOrWhiteSpace(status.LastHeartbeatError)) AddUnique(DesktopRemediation.HeartbeatFailedAdvice);
        if (status.Stability?.IsDegraded == true) AddUnique(DesktopRemediation.PageRecoveryFailedAdvice);
        if (status.Policy?.UpdateRequired == true || status.Policy?.UpdateAvailable == true) AddUnique(DesktopRemediation.VersionBlockedAdvice);
        manifest.Advice = advice;
        return manifest;
    }

    /// <summary>按默认命名写到目录并返回完整路径。</summary>
    public static string Export(DesktopDiagnosticsManifest manifest, string directory, DateTime? utcNow = null)
    {
        Directory.CreateDirectory(directory);
        var generated = utcNow ?? (manifest.GeneratedAtUtc == default ? DateTime.UtcNow : manifest.GeneratedAtUtc);
        var stamp = generated.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(directory, $"desktop-diagnostics-{stamp}.json");
        for (var i = 1; File.Exists(path); i++)
            path = Path.Combine(directory, $"desktop-diagnostics-{stamp}-{i}.json");
        ExportToFile(manifest, path);
        return path;
    }

    public static void ExportToFile(DesktopDiagnosticsManifest manifest, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, Json), new UTF8Encoding(false));
    }

    public static string FormatSummary(DesktopDiagnosticsManifest manifest)
    {
        var lines = new List<string>
        {
            $"客户端：{manifest.Client.AppVersion ?? "未知"}（账号 {manifest.Client.UserName ?? "-"}，{manifest.Client.WindowsUser}@{manifest.Client.MachineName}，{(manifest.Client.IsStandardUser ? "标准用户" : "管理员")}）",
            $"WebView2：{(manifest.WebView2.Usable ? manifest.WebView2.Version ?? "可用" : $"不可用（{manifest.WebView2.State}：{manifest.WebView2.Error ?? "未安装"}）")}" +
                (manifest.WebView2.RepairActions.Count > 0 ? "；建议动作 " + string.Join("/", manifest.WebView2.RepairActions) : string.Empty),
            $"站点：{manifest.Server.SiteName ?? "未知"}，当前 {manifest.Server.EffectiveUrl ?? "-"}，角色 {(string.IsNullOrWhiteSpace(manifest.Server.RoleLabel) ? "未知" : manifest.Server.RoleLabel)}（节点 {manifest.Server.HaNode ?? "-"}）",
            $"最近心跳：{FormatTime(manifest.Heartbeat.LastAttemptUtc)}，{(manifest.Heartbeat.Ok switch { true => "成功", false => "失败", null => "尚无记录" })}{(string.IsNullOrWhiteSpace(manifest.Heartbeat.Error) ? string.Empty : "（" + manifest.Heartbeat.Error + "）")}",
            $"失败原因：{(string.IsNullOrWhiteSpace(manifest.Failure.Reason) ? "无" : manifest.Failure.Reason)}"
        };
        if (!string.IsNullOrWhiteSpace(manifest.Failure.Advice)) lines.Add("处理建议：" + manifest.Failure.Advice);
        if (!string.IsNullOrWhiteSpace(manifest.Server.ManagedState))
            lines.Add($"本地托管服务端：{manifest.Server.ManagedState}，PID {manifest.Server.ManagedPid?.ToString() ?? "-"}，端口 {manifest.Server.ManagedPort?.ToString() ?? "-"}" +
                (string.IsNullOrWhiteSpace(manifest.Server.ManagedError) ? string.Empty : "，错误：" + manifest.Server.ManagedError) +
                (manifest.Server.PortOwnerPid is int ownerPid ? $"，端口占用 PID {ownerPid}（{manifest.Server.PortOwner ?? "身份未知"}）" : string.Empty));
        if (manifest.Stability is { } stability) lines.Add(FormatStability(stability));
        if (manifest.Resources?.Latest is { } latest) lines.Add(FormatResources(manifest.Resources, latest));
        return string.Join("\n", lines);
    }

    private static string FormatStability(StabilitySnapshot stability)
    {
        var uptime = TimeSpan.FromSeconds(Math.Max(0, stability.UptimeSeconds));
        var state = stability.IsDegraded ? "已降级（暂停自动恢复，冷却后重试）" : "正常";
        return $"稳定性：已运行 {(int)uptime.TotalHours} 小时 {uptime.Minutes} 分，未处理异常 {stability.UnhandledExceptionCount} 次，"
            + $"WebView2 进程异常 {stability.PageProcessFailures} 次（渲染 {stability.RendererFailures}、GPU {stability.GpuProcessFailures}、浏览器 {stability.BrowserProcessFailures}、辅助 {stability.SoftProcessFailures}），"
            + $"页面恢复 成功 {stability.RecoverySucceeded}/尝试 {stability.RecoveryAttempts}（当前 {state}，降级 {stability.DegradedCount} 次），"
            + $"页面心跳超时 {stability.PageHeartbeatTimeouts} 次，画面切换 {stability.PageSwitches} 次，"
            + $"网络中断 {stability.NetworkOutages} 次（当前{(stability.IsNetworkOnline ? "在线" : "离线")}{(stability.LastNetworkOutageSeconds is { } seconds ? "，最近中断 " + seconds + " 秒" : string.Empty)}），"
            + $"恢复期间拦截自动控制提交 {stability.RecoveryBlockedSubmissions} 次";
    }

    private static string FormatResources(ResourceMetricsSnapshot resources, ResourceSample latest)
    {
        var trend = resources.TrendMessage ?? "趋势评估中";
        return $"资源：客户端工作集 {Megabytes(latest.ClientWorkingSetBytes)}、私有 {Megabytes(latest.ClientPrivateBytes)}、句柄 {latest.ClientHandleCount}、线程 {latest.ClientThreadCount}；"
            + $"WebView2 进程 {latest.WebViewProcessCount} 个（渲染 {latest.RendererProcessCount}、GPU {latest.GpuProcessCount} 个 / {Megabytes(latest.GpuWorkingSetBytes)} / 句柄 {latest.GpuHandleCount}）；{trend}";
    }

    private static string Megabytes(long bytes) => (bytes / 1024d / 1024d).ToString("0.0") + " MB";

    private static string FormatTime(DateTime? utc) =>
        utc is { } value ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "无";

    private static int? TargetIdOf(DesktopSettings? settings) => settings?.Target.Kind switch
    {
        "screen" => settings.Target.ScreenId,
        "layout" => settings.Target.LayoutId,
        "playlist" => settings.Target.PlaylistId,
        "workstation" => settings.Target.WorkstationId,
        _ => null
    };

    private static string? RoleLabel(string? role) => (role ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "primary" => "主机（Primary）",
        "standby" => "备机（Standby）",
        "standalone" => "单机（Standalone）",
        "" => null,
        _ => role
    };
}
