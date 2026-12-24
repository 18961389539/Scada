using Microsoft.Web.WebView2.Core;

namespace Scada.Desktop.Runtime;

internal enum WebViewRuntimeState
{
    Healthy,
    Missing,
    Broken,
    UnsupportedVersion
}

internal enum WebViewRepairAction
{
    InstallPerUser,
    RepairRuntime,
    ReinstallRuntime,
    ResetUserDataFolder,
    ExportDiagnostics
}

/// <summary>WebView2 运行环境探测结果：诊断清单、启动覆盖层和托盘提示共用。</summary>
internal sealed record WebViewRuntimeInfo(bool Available, string? Version, string? Error, string? BrowserExecutableFolder)
{
    public WebViewRuntimeState State { get; init; } = Available ? WebViewRuntimeState.Healthy : WebViewRuntimeState.Missing;
    public bool Usable => Available && State == WebViewRuntimeState.Healthy;
    public string Advice => State switch
    {
        WebViewRuntimeState.Healthy => string.Empty,
        WebViewRuntimeState.Missing => DesktopRemediation.WebViewMissingAdvice,
        WebViewRuntimeState.UnsupportedVersion => DesktopRemediation.WebViewUnsupportedAdvice,
        _ => DesktopRemediation.WebViewBrokenAdvice
    };
}

internal static class WebViewRuntimeCheck
{
    public const string DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    /// <summary>支持的最低 Evergreen Runtime 基线；低于该版本不进入页面，先给出可执行升级提示。</summary>
    public static readonly Version MinimumSupportedVersion = new(109, 0, 1518, 78);

    /// <summary>
    /// 探测 Evergreen Runtime。区分“未安装”（标准用户可按用户范围安装）与
    /// “已安装但无法加载/固定版本目录失效”（需要修复），并把原始错误留给诊断清单。
    /// </summary>
    public static WebViewRuntimeInfo Probe()
    {
        var folder = Environment.GetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER");
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (string.IsNullOrWhiteSpace(version))
                return Classify(null, "WebView2 Runtime 返回空版本号", folder);
            return Classify(version.Trim(), null, folder);
        }
        catch (Exception exception)
        {
            var message = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message.Trim();
            if (!string.IsNullOrWhiteSpace(folder)) message = $"WEBVIEW2_BROWSER_EXECUTABLE_FOLDER={folder}；{message}";
            return Classify(null, message, folder);
        }
    }

    public static bool TryGetVersion(out string version)
    {
        var info = Probe();
        version = info.Version ?? string.Empty;
        return info.Usable;
    }

    public static string MissingMessage(WebViewRuntimeInfo info)
    {
        var detail = string.IsNullOrWhiteSpace(info.Error) ? string.Empty : $"\n诊断信息：{info.Error}";
        var title = info.State switch
        {
            WebViewRuntimeState.UnsupportedVersion => $"当前 Microsoft Edge WebView2 Runtime 版本过低（需要不低于 {MinimumSupportedVersion}），无法显示组态画面。",
            WebViewRuntimeState.Broken => "Microsoft Edge WebView2 Runtime 已安装但无法正常加载，无法显示组态画面。",
            _ => "本机未安装或无法加载 Microsoft Edge WebView2 Runtime，无法显示组态画面。"
        };
        return $"{title}\n{info.Advice}\n离线修复包或官方下载地址：{DownloadUrl}{detail}";
    }

    /// <summary>纯判定入口：供探测、诊断和测试共用，避免把版本过低误报成未安装。</summary>
    public static WebViewRuntimeInfo Classify(string? version, string? error, string? folder = null)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            var missing = error is not null && (error.Contains("0x80070002", StringComparison.OrdinalIgnoreCase)
                || error.Contains("not found", StringComparison.OrdinalIgnoreCase)
                || error.Contains("未安装", StringComparison.OrdinalIgnoreCase)
                || error.Contains("找不到", StringComparison.OrdinalIgnoreCase));
            return new WebViewRuntimeInfo(false, null, error, folder)
            {
                State = missing ? WebViewRuntimeState.Missing : WebViewRuntimeState.Broken
            };
        }
        if (!Version.TryParse(version.Trim(), out var parsed))
            return new WebViewRuntimeInfo(false, version.Trim(), error ?? "WebView2 Runtime 版本号格式无效", folder)
            {
                State = WebViewRuntimeState.Broken
            };
        var supported = parsed >= MinimumSupportedVersion;
        return new WebViewRuntimeInfo(true, version.Trim(), supported ? error : $"版本 {version.Trim()} 低于最低要求 {MinimumSupportedVersion}", folder)
        {
            State = supported ? WebViewRuntimeState.Healthy : WebViewRuntimeState.UnsupportedVersion
        };
    }

    /// <summary>把探测结果转换为现场可直接执行的动作，不要求用户理解 Runtime 内部错误码。</summary>
    public static IReadOnlyList<WebViewRepairAction> RepairActions(WebViewRuntimeInfo info) => info.State switch
    {
        WebViewRuntimeState.Missing => [WebViewRepairAction.InstallPerUser, WebViewRepairAction.ExportDiagnostics],
        WebViewRuntimeState.Broken => [WebViewRepairAction.RepairRuntime, WebViewRepairAction.ReinstallRuntime, WebViewRepairAction.ResetUserDataFolder, WebViewRepairAction.ExportDiagnostics],
        WebViewRuntimeState.UnsupportedVersion => [WebViewRepairAction.ReinstallRuntime, WebViewRepairAction.ExportDiagnostics],
        _ => []
    };
}
