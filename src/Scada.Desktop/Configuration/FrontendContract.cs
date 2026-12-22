namespace Scada.Desktop.Configuration;

/// <summary>
/// 桌面客户端与 Web 前端之间的会话契约。键名来自 web/src/api/http.ts 与 hmiLayouts.ts；
/// 集中在这里，前端若调整存储方式只需改一处并补集成冒烟。
/// </summary>
internal static class FrontendContract
{
    public const string TokenKey = "scada_token";
    public const string UserKey = "scada_user";
    public const string ExpiresKey = "scada_token_expires";
    public const string WorkstationKey = "scada_workstation";
    public const string WorkstationIdKey = "scada_workstation_id";
    public const string MonitorOnlyKey = "scada_monitor_only";
    public const string LocaleKey = "scada_locale";
    public const string DesktopBootKey = "__scada_desktop_boot";

    /// <summary>主备切换后由桌面端在文档创建前写入 sessionStorage，前端据此从服务器重新查询待处理控制。</summary>
    public const string FailoverKey = "__scada_desktop_failover";

    /// <summary>页面自动恢复（重载/重建 WebView）前由桌面端写入 sessionStorage；前端只读重查待处理控制并提示不会自动提交。</summary>
    public const string RecoveryKey = "__scada_desktop_recovery";
}
