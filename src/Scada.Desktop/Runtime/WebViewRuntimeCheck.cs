using Microsoft.Web.WebView2.Core;

namespace Scada.Desktop.Runtime;

/// <summary>WebView2 运行环境探测结果：诊断清单、启动覆盖层和托盘提示共用。</summary>
internal sealed record WebViewRuntimeInfo(bool Available, string? Version, string? Error, string? BrowserExecutableFolder)
{
    public string Advice => Available ? string.Empty : DesktopRemediation.WebViewBrokenAdvice;
}

internal static class WebViewRuntimeCheck
{
    public const string DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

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
                return new WebViewRuntimeInfo(false, null, "WebView2 Runtime 返回空版本号", folder);
            return new WebViewRuntimeInfo(true, version.Trim(), null, folder);
        }
        catch (Exception exception)
        {
            var message = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message.Trim();
            if (!string.IsNullOrWhiteSpace(folder)) message = $"WEBVIEW2_BROWSER_EXECUTABLE_FOLDER={folder}；{message}";
            return new WebViewRuntimeInfo(false, null, message, folder);
        }
    }

    public static bool TryGetVersion(out string version)
    {
        var info = Probe();
        version = info.Version ?? string.Empty;
        return info.Available;
    }

    public static string MissingMessage(WebViewRuntimeInfo info)
    {
        var detail = string.IsNullOrWhiteSpace(info.Error) ? string.Empty : $"\n诊断信息：{info.Error}";
        return $"本机未安装或无法加载 Microsoft Edge WebView2 Runtime，无法显示组态画面。\n{DesktopRemediation.WebViewMissingAdvice}\n下载地址：{DownloadUrl}{detail}";
    }
}