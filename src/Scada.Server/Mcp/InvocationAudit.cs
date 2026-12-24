using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Scada.Server.Mcp;

/// <summary>
/// AI 与 MCP 调用的统一审计信封。每次调用（含被拒绝的调用、预览、确认、资源与提示读取）
/// 都记录同一组字段，落库在 OperationLog.Details，供 /api/audit/replay 按 TraceId 聚合回放。
/// 只保存摘要，不保存参数与返回的业务原文，避免把敏感数据复制进审计库。
/// </summary>
public sealed record InvocationAudit(
    long Ts,
    string TraceId,
    string Caller,
    string ApiKeyOrSession,
    string SiteScope,
    string AreaScope,
    string Tool,
    string Tier,
    string InputDigest,
    string OutputDigest,
    bool FieldChanged,
    string Outcome,
    string? Authorization = null,
    string? ExecutionIdentity = null,
    string? CallerKind = null,
    int? CallerKeyId = null,
    string? CallerAddress = null,
    string? PreviewId = null,
    string? CommandId = null,
    string? CallerName = null)
{
    public const string GovernanceVersion = "tier-v1";
    public const int MaxDetailsChars = 4096;
    public const string TraceItemKey = "scada.mcp.traceId";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "confirmtoken", "previewid", "apikey", "x-api-key", "secret", "password", "token",
        "authorization", "cookie", "connectionstring", "privatekey", "signingkey"
    };

    /// <summary>稳定摘要：脱敏 + 键排序 + SHA-256 前 16 位，不保留任何明文参数或返回值。</summary>
    public static string Digest(object? value)
    {
        if (value is null) return "empty";
        string canonical;
        try
        {
            canonical = Canonicalize(JsonSerializer.SerializeToNode(value, Json));
        }
        catch (Exception)
        {
            canonical = "{\"unserializable\":true}";
        }
        var bytes = Encoding.UTF8.GetBytes(canonical);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        return $"sha256:{hash}|bytes={bytes.Length}";
    }

    private static string Canonicalize(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(node, sb);
        return sb.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder sb)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject obj:
                sb.Append('{');
                var first = true;
                foreach (var (key, value) in obj.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(JsonSerializer.Serialize(key, Json)).Append(':');
                    if (SensitiveKeys.Contains(key)) sb.Append("\"<redacted>\"");
                    else Write(value, sb);
                }
                sb.Append('}');
                break;
            case JsonArray arr:
                sb.Append('[');
                for (var i = 0; i < arr.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(arr[i], sb);
                }
                sb.Append(']');
                break;
            default:
                sb.Append(node.ToJsonString(Json));
                break;
        }
    }

    /// <summary>格式化为 OperationLog.Details；保留既有键名，追加治理字段。</summary>
    public string ToDetailsJson()
    {
        var businessId = CommandId ?? PreviewId;
        var payload = new Dictionary<string, object?>
        {
            // 既有字段（审计页与历史查询兼容）
            ["externalCaller"] = Caller,
            ["callerKind"] = CallerKind,
            ["callerName"] = CallerName ?? Caller,
            ["callerKeyId"] = CallerKeyId,
            ["callerAddress"] = CallerAddress,
            ["executionIdentity"] = ExecutionIdentity,
            ["authorization"] = Authorization,
            ["businessId"] = businessId,
            ["requestId"] = TraceId,
            ["previewId"] = PreviewId,
            ["result"] = Outcome,
            ["tool"] = Tool,
            // 治理信封九项
            ["governanceVersion"] = GovernanceVersion,
            ["traceId"] = TraceId,
            ["caller"] = Caller,
            ["apiKeyOrSession"] = ApiKeyOrSession,
            ["siteScope"] = SiteScope,
            ["areaScope"] = AreaScope,
            ["toolName"] = Tool,
            ["tier"] = Tier,
            ["inputDigest"] = InputDigest,
            ["outputDigest"] = OutputDigest,
            ["fieldChanged"] = FieldChanged,
            ["outcome"] = Outcome
        };
        var text = JsonSerializer.Serialize(payload, Json);
        return text.Length > MaxDetailsChars ? text[..MaxDetailsChars] : text;
    }

    /// <summary>从 OperationLog.Details 还原治理信封；旧记录无信封时返回 null。</summary>
    public static InvocationAudit? Parse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        try
        {
            using var doc = JsonDocument.Parse(details);
            if (!doc.RootElement.TryGetProperty("governanceVersion", out _)) return null;
            return new InvocationAudit(
                Ts: 0,
                TraceId: Str(doc.RootElement, "traceId") ?? "",
                Caller: Str(doc.RootElement, "caller") ?? "",
                ApiKeyOrSession: Str(doc.RootElement, "apiKeyOrSession") ?? "",
                SiteScope: Str(doc.RootElement, "siteScope") ?? "",
                AreaScope: Str(doc.RootElement, "areaScope") ?? "",
                Tool: Str(doc.RootElement, "toolName") ?? Str(doc.RootElement, "tool") ?? "",
                Tier: Str(doc.RootElement, "tier") ?? "",
                InputDigest: Str(doc.RootElement, "inputDigest") ?? "",
                OutputDigest: Str(doc.RootElement, "outputDigest") ?? "",
                FieldChanged: doc.RootElement.TryGetProperty("fieldChanged", out var fc) && fc.ValueKind == JsonValueKind.True,
                Outcome: Str(doc.RootElement, "outcome") ?? Str(doc.RootElement, "result") ?? "",
                Authorization: Str(doc.RootElement, "authorization"),
                ExecutionIdentity: Str(doc.RootElement, "executionIdentity"),
                CallerKind: Str(doc.RootElement, "callerKind"),
                CallerKeyId: doc.RootElement.TryGetProperty("callerKeyId", out var kid) && kid.ValueKind == JsonValueKind.Number ? kid.GetInt32() : null,
                CallerAddress: Str(doc.RootElement, "callerAddress"),
                PreviewId: Str(doc.RootElement, "previewId"),
                CommandId: Str(doc.RootElement, "businessId"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>区域范围三态：null=全部区域、空数组=无授权、非空=指定区域集合。</summary>
    public static string DescribeAreaScope(IEnumerable<int>? areaIds)
    {
        if (areaIds is null) return "all";
        var ids = areaIds.Distinct().OrderBy(x => x).ToArray();
        return ids.Length == 0 ? "none" : string.Join(",", ids);
    }

    /// <summary>TraceId 从请求上下文/请求头继承或新生成，保证同一次调用链可串联。</summary>
    public static string ResolveTraceId(HttpContext http)
    {
        if (http.Items.TryGetValue(TraceItemKey, out var item) && item is string existing && existing.Length > 0)
            return existing;
        if (http.Request.Headers.TryGetValue(McpSiteScope.TraceHeaderName, out var values))
        {
            foreach (var value in values)
            {
                var text = value?.Trim();
                if (!string.IsNullOrEmpty(text) && text.Length <= 128 && text.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
                    return text;
            }
        }
        return Guid.NewGuid().ToString("N");
    }
}
