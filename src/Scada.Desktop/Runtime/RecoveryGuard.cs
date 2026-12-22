using System.Text.Json;

namespace Scada.Desktop.Runtime;

/// <summary>页面自动恢复前写入 sessionStorage 的标记，前端只消费一次。</summary>
internal sealed record RecoveryMarker(DateTime AtUtc, string Reason, int Attempt, PageRecoveryStrategy Strategy)
{
    public string ToSessionJson() => JsonSerializer.Serialize(new
    {
        at = new DateTimeOffset(DateTime.SpecifyKind(AtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
        reason = DesktopStabilityLedger.Truncate(Reason, 120),
        attempt = Attempt,
        strategy = Strategy.ToString(),
        submitBlocked = true
    });
}

/// <summary>
/// 恢复期间的设备操作提交保护：
/// - 桌面端恢复流程只做重载/重建 WebView 与重新注入会话，从不调用任何控制接口；
/// - 恢复后的文档在注入脚本里安装一个短时（15 秒）守卫：没有用户手势（navigator.userActivation.isActive 为 false）
///   时拒绝自动提交到 /api/commands、/api/screens/{id}/actions、/api/control 写接口与配方下装接口；
///   用户明确点击后（userActivation.isActive 为 true）仍可正常操作；
/// - 被拦截次数写入 window.__scadaDesktopRecoveryGuard.blocked，由页面心跳带回桌面端计入诊断。
/// </summary>
internal static class RecoveryGuard
{
    public const int WindowMs = 15_000;
    public const string MarkerKey = "__scada_desktop_recovery";

    private static readonly string[] WritePatterns =
    [
        "/api/commands",
        "/api/screens/",
        "/api/control/requests/",
        "/api/control/sequences",
        "/api/control/runs/",
        "/api/control/lockouts",
        "/api/control/points",
        "/api/control/modes/",
        "/api/control/momentary",
        "/api/recipes/"
    ];

    /// <summary>C# 侧镜像规则（与注入脚本保持一致），用于单测与诊断说明。</summary>
    public static bool IsControlWrite(string? method, string? url)
    {
        var verb = (method ?? "GET").Trim().ToUpperInvariant();
        if (verb is "GET" or "HEAD" or "OPTIONS") return false;
        var path = (url ?? string.Empty).Trim();
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)) return false;
            path = uri.PathAndQuery;
        }
        if (!path.StartsWith('/')) return false;
        var query = path.IndexOfAny(['?', '#']);
        if (query >= 0) path = path[..query];

        if (path.Equals("/api/commands", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/commands/", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith("/api/screens/", StringComparison.OrdinalIgnoreCase)
            && path.Contains("/actions", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith("/api/control/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = path["/api/control/".Length..];
            if (rest.StartsWith("requests/", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("sequences", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("runs/", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("lockouts", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("points", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("modes/", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("momentary", StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (path.StartsWith("/api/recipes/", StringComparison.OrdinalIgnoreCase)
            && (path.Contains("/download", StringComparison.OrdinalIgnoreCase) || path.Contains("/downloads", StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    public static string DescribeRules() => string.Join("、", WritePatterns) + "（非 GET/HEAD/OPTIONS，且无用户手势）";

    /// <summary>追加到文档创建注入脚本末尾：仅在存在恢复标记时启用，普通加载不产生任何行为。</summary>
    public static string BuildInlineScript()
    {
        return
            "try{var __rgRaw=sessionStorage.getItem(\"__scada_desktop_recovery\");"
            + "if(__rgRaw){var __rgMarker=null;try{__rgMarker=JSON.parse(__rgRaw);}catch(e){__rgMarker={};}"
            + "var __rgUntil=(__rgMarker&&typeof __rgMarker.at===\"number\"?__rgMarker.at:Date.now())+" + WindowMs + ";"
            + "var __rgState={blocked:0,until:__rgUntil};window.__scadaDesktopRecoveryGuard=__rgState;"
            + "var __rgWrite=/^\\/api\\/(commands(\\/|$|\\?)|screens\\/\\d+\\/actions(\\/|$|\\?)|control\\/(requests\\/|sequences(\\/|$|\\?)|runs\\/|lockouts|points(\\/|$|\\?)|modes\\/|momentary)|recipes\\/[^?]*\\/downloads?(\\/|$|\\?))/i;"
            + "var __rgBlocked=function(url,method){if(Date.now()>=__rgUntil)return false;"
            + "method=String(method||\"GET\").toUpperCase();if(method===\"GET\"||method===\"HEAD\"||method===\"OPTIONS\")return false;"
            + "var path=String(url||\"\").replace(/^https?:\\/\\/[^/]+/i,\"\");if(!__rgWrite.test(path))return false;"
            + "var ua=null;try{ua=navigator.userActivation||null;}catch(e){}"
            + "if(ua&&typeof ua.isActive===\"boolean\"&&ua.isActive)return false;return true;};"
            + "var __rgFetch=window.fetch;if(typeof __rgFetch===\"function\"){window.fetch=function(input,init){"
            + "var url=typeof input===\"string\"?input:(input&&input.url)||\"\";"
            + "var method=(init&&init.method)||(input&&input.method)||\"GET\";"
            + "if(__rgBlocked(url,method)){__rgState.blocked++;return Promise.reject(new TypeError(\"desktop recovery guard: control submission blocked\"));}"
            + "return __rgFetch.apply(this,arguments);};}"
            + "var __rgProto=window.XMLHttpRequest&&window.XMLHttpRequest.prototype;"
            + "if(__rgProto&&__rgProto.open&&__rgProto.send){var __rgOpen=__rgProto.open,__rgSend=__rgProto.send;"
            + "__rgProto.open=function(method,url){try{this.__scadaRecoveryGuard={method:method,url:url};}catch(e){}return __rgOpen.apply(this,arguments);};"
            + "__rgProto.send=function(){var g=null;try{g=this.__scadaRecoveryGuard;}catch(e){}"
            + "if(g&&__rgBlocked(g.url,g.method)){__rgState.blocked++;throw new DOMException(\"desktop recovery guard: control submission blocked\",\"SecurityError\");}"
            + "return __rgSend.apply(this,arguments);};}"
            + "}}catch(e){}";
    }
}