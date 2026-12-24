using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Server.Mcp;

/// <summary>
/// MCP 站点边界：本端点只服务本机所属站点，绝不跨站点读取数据。
/// 站点标识优先取 Mcp:SiteId，未配置时回退 Scada:SiteName（单站点部署配置中的站点名）。
/// 请求可显式携带 X-Scada-Site 声明期望站点；参数中的 siteId/site 若指向其他站点一律拒绝。
/// </summary>
public static class McpSiteScope
{
    public const string HeaderName = "X-Scada-Site";
    public const string TraceHeaderName = "X-Trace-Id";
    public const string ItemKey = "scada.mcp.siteScope";

    public static string Resolve(HttpContext http) =>
        http.Items.TryGetValue(ItemKey, out var item) && item is string site
            ? site
            : Resolve(http.RequestServices);

    public static string Resolve(McpOptions options, ScadaSettings settings)
    {
        var configured = options.SiteId?.Trim();
        if (!string.IsNullOrEmpty(configured)) return configured[..Math.Min(configured.Length, 120)];
        var fallback = settings.SiteName?.Trim();
        return string.IsNullOrEmpty(fallback) ? "SCADA" : fallback[..Math.Min(fallback.Length, 120)];
    }

    public static string Resolve(IServiceProvider services)
    {
        var options = services.GetService<IOptions<McpOptions>>()?.Value ?? new McpOptions();
        var settings = services.GetService<IOptions<ScadaSettings>>()?.Value ?? new ScadaSettings();
        return Resolve(options, settings);
    }

    /// <summary>声明的站点与本机站点不一致时拒绝，且在任何工具执行之前发生。</summary>
    public static bool IsHeaderAllowed(IHeaderDictionary headers, string siteId)
    {
        if (!headers.TryGetValue(HeaderName, out var values)) return true;
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!string.Equals(value.Trim(), siteId, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    public static void AssertArgumentsAllowed(JsonObject? args, string siteId)
    {
        if (args is null) return;
        foreach (var key in new[] { "siteId", "site" })
        {
            if (!args.TryGetPropertyValue(key, out var node) || node is null) continue;
            var value = node is JsonValue v && v.TryGetValue<string>(out var text) ? text : node.ToJsonString();
            if (!string.Equals(value.Trim(), siteId, StringComparison.Ordinal))
                throw new McpToolException(McpErrorCodes.Forbidden,
                    $"Cross-site MCP data access is denied: requested site '{value}' is not this site '{siteId}'.");
        }
    }
}
