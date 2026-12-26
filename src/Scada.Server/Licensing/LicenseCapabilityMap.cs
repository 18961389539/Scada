using Microsoft.AspNetCore.Http;
using Scada.Core.Licensing;
using Scada.Server.Auth;

namespace Scada.Server.Licensing;

/// <summary>
/// 把请求归到五类许可能力（监视 / 报警 / 导出 / 维护 / 写控制）之一。
/// 受限状态下由 <see cref="LicenseGateMiddleware"/> 按 <see cref="LicensePolicy"/> 与
/// <c>Scada:License:AllowedWhenBlocked</c> 判定：默认五类全部拒绝，合同放行的能力按这里的分组放行。
/// 登录、授权、本地化与健康检查是恢复入口，任何状态都放行（返回 null）。
/// </summary>
public static class LicenseCapabilityMap
{
    /// <summary>恢复入口：任何许可状态都必须可达，否则管理员无法登录或激活。</summary>
    private static readonly string[] AlwaysAllowedPrefixes =
    [
        "/api/auth",
        "/api/license",
        "/api/localization",
        "/api/system/build-info",
        "/api/system/api-compatibility",
        "/health",
        "/api/health"
    ];

    /// <summary>报警能力的路由前缀：报警查看/确认、报警规则与分析、声光、通知与值班。</summary>
    private static readonly string[] AlarmPrefixes =
    [
        "/api/alarms",
        "/api/alarm-rules",
        "/api/alarm-analytics",
        "/api/alarm-shelves",
        "/api/annunciators",
        "/api/notification-outbox",
        "/api/notification-channels",
        "/api/notification-routes",
        "/api/duty-shifts"
    ];

    /// <summary>写控制能力的路由前缀（未带 FieldControl 元数据的控制/命令入口）。</summary>
    private static readonly string[] WriteControlPrefixes =
    [
        "/api/commands",
        "/api/control",
        "/api/gateway-agent/commands"
    ];

    /// <summary>
    /// 维护能力的路由前缀：系统维护、日志、账号与权限、组态、主数据与外设配置。
    /// 这些前缀下的 GET 也归维护，不计入合同可选放行的"监视"。
    /// </summary>
    private static readonly string[] MaintenancePrefixes =
    [
        "/api/maintenance",
        "/api/logs",
        "/api/users",
        "/api/roles",
        "/api/areas",
        "/api/access",
        "/api/project",
        "/api/gateways",
        "/api/desktop",
        "/api/devices",
        "/api/channels",
        "/api/tags",
        "/api/protocols",
        "/api/serial-profiles",
        "/api/object-templates",
        "/api/industry-packs",
        "/api/recipes",
        "/api/calculated-tags",
        "/api/calc-jobs",
        "/api/external",
        "/api/ha"
    ];

    public static bool IsGuarded(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs");

    public static bool IsAlwaysAllowed(PathString path) =>
        AlwaysAllowedPrefixes.Any(prefix => path.StartsWithSegments(prefix));

    /// <summary>返回请求所属的许可能力；null 表示恢复入口或非受控路径（不需要按能力判定）。</summary>
    public static LicenseCapability? Classify(HttpContext context) =>
        Classify(context.Request.Path, context.GetEndpoint(), context.Request.Method);

    /// <summary>按路径、端点写入分类与 HTTP 方法归类（无 HttpContext 的单测入口）。</summary>
    public static LicenseCapability? Classify(PathString path, Endpoint? endpoint = null, string? method = null)
    {
        if (!IsGuarded(path) || IsAlwaysAllowed(path)) return null;

        var lower = (path.Value ?? "").ToLowerInvariant();
        if (path.StartsWithSegments("/hubs")) return LicenseCapability.Monitoring;

        if (HasSegment(lower, "export") || HasSegment(lower, "download")) return LicenseCapability.Export;
        // 维护备份文件下载属于导出；备份列表、目标与安全摘要（GET /api/maintenance/backups/runs 等）仍归维护。
        if ((method is null || HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
            && lower.StartsWith("/api/maintenance/backups/", StringComparison.Ordinal))
        {
            var rest = lower["/api/maintenance/backups/".Length..];
            if (!rest.Contains('/') && rest is not ("runs" or "targets" or "security"))
                return LicenseCapability.Export;
        }

        var kind = endpoint?.Metadata.GetMetadata<EndpointWriteClassification>()?.Kind;
        if (kind == EndpointWriteKind.FieldControl) return LicenseCapability.WriteControl;
        if (WriteControlPrefixes.Any(prefix => StartsWith(lower, prefix))) return LicenseCapability.WriteControl;

        if (AlarmPrefixes.Any(prefix => StartsWith(lower, prefix))) return LicenseCapability.Alarms;
        if (MaintenancePrefixes.Any(prefix => StartsWith(lower, prefix))) return LicenseCapability.Maintenance;

        // 对外 REST（/api/v1）：读接口归监视，写命令已在上方的 FieldControl 分支归写控制。
        if (StartsWith(lower, "/api/v1")) return LicenseCapability.Monitoring;
        // 网关代理的数据面上行与取配置归监视；命令通道已在 WriteControlPrefixes 中归写控制。
        if (StartsWith(lower, "/api/gateway-agent")) return LicenseCapability.Monitoring;

        if (kind is EndpointWriteKind.Configuration or EndpointWriteKind.ReadOnlyQuery) return LicenseCapability.Maintenance;

        return LicenseCapability.Monitoring;
    }

    private static bool HasSegment(string lowerPath, string segment) =>
        lowerPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(part => part == segment);

    private static bool StartsWith(string lowerPath, string prefix) =>
        lowerPath == prefix || lowerPath.StartsWith(prefix + "/", StringComparison.Ordinal);
}
