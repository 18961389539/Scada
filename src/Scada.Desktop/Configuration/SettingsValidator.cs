namespace Scada.Desktop.Configuration;

internal static class SettingsValidator
{
    public static readonly string[] TargetKinds = ["screen", "layout", "playlist", "workstation", "workspace"];

    /// <summary>
    /// 规范化服务器地址：允许省略 scheme，但只接受 http/https 根地址，防止误填到子路径后
    /// 前端 history 路由和 /api 请求全部落到错误位置。
    /// </summary>
    public static bool TryNormalizeServerUrl(string? raw, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        var text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            error = "请填写服务器地址";
            return false;
        }
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri is null)
        {
            error = "服务器地址格式不正确，例如 http://192.168.1.10:5080";
            return false;
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "服务器地址只支持 http 或 https";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "服务器地址不能包含用户名或密码";
            return false;
        }
        if (uri.AbsolutePath is not ("" or "/"))
        {
            error = "服务器地址只能是根路径，例如 http://192.168.1.10:5080";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "服务器地址不能包含查询参数或锚点";
            return false;
        }
        normalized = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    /// <summary>运行前校验。会顺手把服务器地址和目标类型规范化，避免大小写/尾斜杠差异。</summary>
    public static string? Validate(DesktopSettings settings, bool requirePassword)
    {
        if (settings.Version > 1) return "配置文件版本高于当前客户端版本，请升级客户端";
        if (!TryNormalizeServerUrl(settings.ServerUrl, out var url, out var error)) return error;
        settings.ServerUrl = url;

        settings.Target.Kind = (settings.Target.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (!TargetKinds.Contains(settings.Target.Kind)) return "请选择要显示的组态画面、运行布局、播放列表或工作台";

        switch (settings.Target.Kind)
        {
            case "screen" when settings.Target.ScreenId is not > 0:
                return "请选择已发布的组态画面";
            case "layout" when settings.Target.LayoutId is not > 0:
                return "请选择已发布的运行布局";
            case "playlist" when settings.Target.PlaylistId is not > 0:
                return "请选择已保存的 Kiosk 播放列表";
            case "workstation" when settings.Target.WorkstationId is not > 0:
                return "请选择工作站";
        }

        if (requirePassword && settings.SavePassword && string.IsNullOrWhiteSpace(settings.PasswordCipher))
        {
            return "请填写密码，或取消“保存密码”后由操作员手动登录";
        }
        var local = settings.LocalServer ?? new LocalServerSupervisionSettings();
        if (local.Enabled)
        {
            if (local.Port is < 1 or > 65535 && string.IsNullOrWhiteSpace(local.HealthUrl)) return "本地服务端端口须为 1～65535";
            if (!string.IsNullOrWhiteSpace(local.HealthUrl)
                && (!Uri.TryCreate(local.HealthUrl, UriKind.Absolute, out var health)
                    || health.Scheme is not ("http" or "https"))) return "本地服务端健康检查地址必须为 http 或 https";
            if (local.Managed)
            {
                if (string.IsNullOrWhiteSpace(local.ExecutablePath) || !Path.IsPathFullyQualified(local.ExecutablePath))
                    return "启用本地托管服务端时必须填写服务端程序绝对路径";
                if (!string.IsNullOrWhiteSpace(local.WorkingDirectory) && !Path.IsPathFullyQualified(local.WorkingDirectory))
                    return "本地服务端工作目录必须为绝对路径";
                if (local.StartupGraceMs is < 1000 or > 300_000) return "本地服务端启动宽限须为 1～300 秒";
            }
        }
        return null;
    }
}
