namespace Scada.Desktop.Runtime;

/// <summary>
/// 主备切换或会话重登后决定导航地址：在新服务器上恢复操作员原来的页面
/// （路径、查询参数与锚点），只有当前位置不可用（登录页、其他站点、根路径）时
/// 才回退到配置的默认目标。只生成导航地址，不携带也不重放任何控制操作。
/// </summary>
internal static class FailoverNavigation
{
    public static string Resolve(string? currentLocation, string? previousServerUrl, string newServerUrl, string defaultTargetUrl)
    {
        if (!Uri.TryCreate(currentLocation, UriKind.Absolute, out var current)) return defaultTargetUrl;
        if (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps) return defaultTargetUrl;
        if (!Uri.TryCreate(newServerUrl, UriKind.Absolute, out var nextRoot)) return defaultTargetUrl;
        if (TargetUrl.IsLoginPage(current)) return defaultTargetUrl;
        if (string.IsNullOrEmpty(current.AbsolutePath) || current.AbsolutePath == "/") return defaultTargetUrl;

        if (!string.IsNullOrWhiteSpace(previousServerUrl)
            && Uri.TryCreate(previousServerUrl, UriKind.Absolute, out var previousRoot)
            && !string.Equals(current.GetLeftPart(UriPartial.Authority), previousRoot.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            return defaultTargetUrl;
        }

        var nextOrigin = nextRoot.GetLeftPart(UriPartial.Authority);
        return nextOrigin + current.PathAndQuery + current.Fragment;
    }
}