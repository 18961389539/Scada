using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scada.Core.Scripting;

/// <summary>
/// 脚本执行审计摘要：对规范化 JSON 做 SHA-256，只保存定长摘要与序列化字节数，不把输入/输出原文复制进审计表。
/// 键按 Ordinal 排序，保证同一组业务值在不同进程、不同运行库版本下得到同一摘要。
/// </summary>
public static class ScriptAuditDigest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string HashText(string? text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string DigestInputs(CSharpScriptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Digest(new
        {
            inputs = request.Inputs,
            writableTags = request.WritableTags?.Order().ToArray(),
            now = request.Now,
            deltaSeconds = request.DeltaSeconds,
            names = request.Names,
            history = request.History,
            alarms = request.Alarms,
            argument = request.Argument,
            readTags = request.Inputs?.Keys.Order().ToArray(),
            historyTags = request.History?.Keys.Order().ToArray()
        });
    }

    public static string DigestOutputs(CSharpScriptReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return Digest(new
        {
            success = reply.Success,
            outputs = reply.Outputs,
            writes = reply.Writes,
            logs = reply.Logs,
            trace = reply.Trace,
            serialUses = reply.SerialUses,
            errorDetail = reply.ErrorDetail
        });
    }

    public static string EmptyOutputs { get; } = Digest(new
    {
        success = false,
        outputs = new Dictionary<string, double>(),
        writes = new Dictionary<int, double>(),
        logs = Array.Empty<string>(),
        trace = Array.Empty<string>(),
        serialUses = Array.Empty<ScriptSerialUse>(),
        errorDetail = (ScriptError?)null
    });

    public static string Digest(object? value)
    {
        if (value is null) return "sha256:empty|bytes=0";
        string canonical;
        try { canonical = Canonicalize(JsonSerializer.SerializeToNode(value, Json)); }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            canonical = "{\"unserializable\":true}";
        }
        var bytes = Encoding.UTF8.GetBytes(canonical);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        return $"sha256:{hash}|bytes={bytes.Length}";
    }

    private static string Canonicalize(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(node, builder);
        return builder.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder builder)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var (key, value) in obj.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.Append(JsonSerializer.Serialize(key, Json)).Append(':');
                    Write(value, builder);
                }
                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) builder.Append(',');
                    Write(array[i], builder);
                }
                builder.Append(']');
                break;
            default:
                builder.Append(node.ToJsonString(Json));
                break;
        }
    }
}
