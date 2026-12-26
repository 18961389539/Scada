using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Data;
using Scada.Core.Models;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

// 资产/工单/备件/保养计划写操作的统一并发与幂等入口。
// 1) 请求带 Idempotency-Key 时，幂等记录与业务写入共用同一个 ConfigDbContext 与 IMMEDIATE 事务：
//    业务提交就一定有记录，事务中断则两者一起回滚；重启或重试时直接重放首次响应。
// 2) 同进程内按 (作用域, Key) 使用信号量单飞，100 次并发重复请求只会有一次进入业务逻辑。
public static class IdempotentWrite
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const int PendingStatusCode = 0;
    public const int MaxKeyLength = 128;
    private static readonly string[] KeyHeaders = ["Idempotency-Key", "CommandId", "RequestId", "X-Scada-Command-Id"];
    private static readonly string[] BodyKeyProperties = ["idempotencyKey", "commandId"];
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions ReplayJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed record ResolvedKey(string Key, string Source, string? AuditCommandId);

    /// <summary>从统一幂等头读取键：Idempotency-Key 优先，兼容 CommandId / RequestId / X-Scada-Command-Id。</summary>
    public static bool TryReadHeaderKey(HttpContext http, out string key, out string headerName)
    {
        foreach (var name in KeyHeaders)
        {
            if (http.Request.Headers.TryGetValue(name, out var values))
            {
                key = values.ToString().Trim();
                headerName = name;
                return true;
            }
        }
        key = "";
        headerName = "";
        return false;
    }

    public static string BuildScope(HttpContext http) =>
        $"{http.User.GetUserId() ?? 0}:{http.Request.Method}:{http.Request.Path}";

    /// <summary>
    /// 解析当前写请求的幂等键：请求头优先（Idempotency-Key / CommandId / RequestId / X-Scada-Command-Id），
    /// 无头时可回落到 JSON 顶层的 idempotencyKey / commandId。返回 null 表示调用方未要求幂等。
    /// </summary>
    public static async Task<ResolvedKey?> ResolveHttpKeyAsync(HttpContext http, CancellationToken ct)
    {
        if (TryReadHeaderKey(http, out var headerKey, out var headerName))
            return new ResolvedKey(headerKey, "header:" + headerName, ResolveAuditFromExplicitHeaders(http, headerKey, headerName));

        if (!IsJsonRequest(http)) return null;
        var body = await ReadBodyBytesAsync(http, ct);
        if (body.Length is 0 or > 256 * 1024) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var name in BodyKeyProperties)
            {
                if (!TryJsonText(doc.RootElement, name, out var raw) || raw is null) continue;
                var key = raw.Trim();
                var audit = name.Equals("commandId", StringComparison.OrdinalIgnoreCase) && key.Length > 0
                    ? (Guid.TryParse(key, out var g) && g != Guid.Empty ? g.ToString() : key)
                    : null;
                return new ResolvedKey(key, "body:" + name, audit);
            }
        }
        catch (JsonException)
        {
            // 非 JSON 或损坏请求体交给端点返回 400，这里不当作幂等键。
        }
        return null;
    }

    /// <summary>
    /// 解析控制类请求的 CommandId：请求体 requestId/commandId 优先，其次请求头/幂等键；
    /// 非 GUID 的键按（用户、方法、路径、键）确定性地派生为稳定 GUID，保证重试与多实例落在同一命令号上。
    /// </summary>
    public static Guid? ResolveCommandId(HttpContext http, Guid? bodyRequestId = null, string? bodyCommandId = null)
    {
        if (bodyRequestId is Guid requestId && requestId != Guid.Empty) return requestId;
        if (!string.IsNullOrWhiteSpace(bodyCommandId))
        {
            var raw = bodyCommandId.Trim();
            if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty) return parsed;
            return DeriveCommandId(http, raw);
        }
        foreach (var name in new[] { "CommandId", "RequestId", "Idempotency-Key", "X-Scada-Command-Id" })
        {
            if (!http.Request.Headers.TryGetValue(name, out var values)) continue;
            var raw = values.ToString().Trim();
            if (raw.Length == 0) continue;
            if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty) return parsed;
            return DeriveCommandId(http, raw);
        }
        return null;
    }

    public static Guid? ResolveCommandId(HttpContext http, Guid? bodyRequestId, Guid? bodyCommandId) =>
        ResolveCommandId(http, bodyRequestId, bodyCommandId?.ToString());

    public static Guid DeriveCommandId(HttpContext http, string key) => DeriveGuid(BuildScope(http), key);

    private static Guid DeriveGuid(string scope, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"scada-command-v1\n{scope}\n{key}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static string? ResolveAuditFromExplicitHeaders(HttpContext http, string key, string headerName)
    {
        if (!string.IsNullOrWhiteSpace(AuditContext.CurrentCommandId)) return null;
        if ((headerName is "CommandId" or "RequestId" or "X-Scada-Command-Id") && key.Length > 0)
            return Guid.TryParse(key, out var g) && g != Guid.Empty ? g.ToString() : key;
        if (key.Length == 0) return null;
        return Guid.TryParse(key, out var parsed) && parsed != Guid.Empty
            ? parsed.ToString()
            : DeriveCommandId(http, key).ToString();
    }

    /// <summary>为审计上下文解析 CommandId（保留请求显式提供的原始 CommandId）。</summary>
    public static async Task<string?> ResolveAuditCommandIdAsync(HttpContext http, string key, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(AuditContext.CurrentCommandId)) return null;
        if (IsJsonRequest(http))
        {
            var body = await ReadBodyBytesAsync(http, ct);
            if (body.Length is > 0 and <= 256 * 1024)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var name in new[] { "commandId", "requestId" })
                        {
                            if (!TryJsonText(doc.RootElement, name, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;
                            raw = raw.Trim();
                            return Guid.TryParse(raw, out var g) && g != Guid.Empty ? g.ToString() : raw;
                        }
                    }
                }
                catch (JsonException) { }
            }
        }
        foreach (var name in new[] { "CommandId", "RequestId", "X-Scada-Command-Id" })
        {
            if (!http.Request.Headers.TryGetValue(name, out var values)) continue;
            var raw = values.ToString().Trim();
            if (raw.Length == 0) continue;
            return Guid.TryParse(raw, out var g) && g != Guid.Empty ? g.ToString() : raw;
        }
        if (key.Length == 0) return null;
        return Guid.TryParse(key, out var parsed) && parsed != Guid.Empty
            ? parsed.ToString()
            : DeriveCommandId(http, key).ToString();
    }

    public static async Task<IResult> ExecuteAsync(
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, string operation,
        Func<ConfigDbContext, CancellationToken, Task<IResult>> action, CancellationToken ct)
    {
        var hasHeader = TryReadHeaderKey(http, out var key, out _);
        if (hasHeader && key.Length == 0) return ApiProblem.BadRequest("Idempotency-Key 不能为空");
        if (key.Length > MaxKeyLength) return ApiProblem.BadRequest("Idempotency-Key 过长（最多 128 个字符）");

        if (key.Length == 0)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            return await action(db, ct);
        }

        var scope = BuildScope(http);
        var requestHash = await FingerprintAsync(http, ct);
        var gateKey = scope + "|" + key;
        var gate = Gates.GetOrAdd(gateKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
            if (existing is not null) return Replay(existing, requestHash);

            await using var tx = await InventoryApplicationService.BeginWriteAsync(db, ct);
            // 另一实例可能在我们等写锁期间完成了同一幂等键：拿到写锁后必须重新读一次。
            existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Scope == scope && x.Key == key, ct);
            if (existing is not null)
            {
                await tx.RollbackAsync(ct);
                return Replay(existing, requestHash);
            }

            var result = await action(db, ct);
            var captured = await CaptureAsync(result, http, ct);
            if (captured.StatusCode is >= 200 and < 300)
            {
                var now = ScadaTime.NowMs();
                db.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    Scope = scope, Key = key, RequestHash = requestHash,
                    StatusCode = captured.StatusCode, ContentType = captured.ContentType ?? "",
                    Location = captured.Location, Body = captured.Body,
                    CreatedTs = now, ExpiresTs = now + 7L * 86_400_000L
                });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                // 失败响应不缓存：同一幂等键在条件满足后可以重新执行。
                await tx.RollbackAsync(ct);
            }
            return new CapturedResult(captured, replayed: false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static IResult Replay(IdempotencyRecord record, string requestHash)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.Ordinal))
            return ApiProblem.Conflict("Idempotency-Key 已用于不同的请求", code: "idempotency_key_conflict");
        var body = record.Body ?? "";
        if (body.Length > 0 && !string.IsNullOrWhiteSpace(record.ContentType)
            && record.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject obj && obj["reused"] is JsonValue reused
                    && reused.TryGetValue<bool>(out var wasReused) && !wasReused)
                {
                    obj["reused"] = true;
                    body = obj.ToJsonString(ReplayJson);
                }
            }
            catch (JsonException)
            {
                // 保存的是非 JSON 结果：原样重放。
            }
        }
        return new CapturedResult(new CapturedResponse(
            record.StatusCode, string.IsNullOrEmpty(record.ContentType) ? null : record.ContentType,
            record.Location, body), replayed: true);
    }

    internal static async Task<string> FingerprintAsync(HttpContext http, CancellationToken ct)
    {
        string body;
        if (http.Request.HasFormContentType && !IsJsonRequest(http))
        {
            try
            {
                Rewind(http);
                var form = await http.Request.ReadFormAsync(ct);
                var canonical = new StringBuilder();
                foreach (var field in form.OrderBy(x => x.Key, StringComparer.Ordinal))
                    foreach (var value in field.Value)
                        canonical.Append("field:").Append(field.Key).Append('=').Append(value).Append('\n');
                foreach (var file in form.Files.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.FileName, StringComparer.Ordinal))
                {
                    await using var stream = file.OpenReadStream();
                    var hash = Convert.ToHexString(SHA256.HashData(await ReadAllAsync(stream, ct)));
                    canonical.Append("file:").Append(file.Name).Append(':').Append(file.FileName).Append(':')
                        .Append(file.Length).Append(':').Append(hash).Append('\n');
                }
                body = canonical.ToString();
                Rewind(http);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                body = Encoding.UTF8.GetString(await ReadBodyBytesAsync(http, ct));
            }
        }
        else
        {
            body = Encoding.UTF8.GetString(await ReadBodyBytesAsync(http, ct));
        }
        // If-Match 属于请求前置条件；同一幂等键换用不同版本时不能重放旧结果。
        var ifMatch = http.Request.Headers[ApiCompatibility.IfMatchHeader].ToString().Trim();
        var precondition = ifMatch.Length == 0 ? "" : $"if-match:{ifMatch}\n";
        var raw = $"{http.Request.Method}\n{http.Request.Path}{http.Request.QueryString}\n{precondition}{body}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    internal static async Task<byte[]> ReadBodyBytesAsync(HttpContext http, CancellationToken ct)
    {
        http.Request.EnableBuffering();
        var stream = http.Request.Body;
        if (stream is not { CanSeek: true }) return [];
        var position = stream.Position;
        try
        {
            stream.Position = 0;
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, ct);
            return memory.ToArray();
        }
        finally
        {
            stream.Position = stream.Length >= position ? position : 0;
        }
    }

    private static void Rewind(HttpContext http)
    {
        if (http.Request.Body is { CanSeek: true } stream) stream.Position = 0;
    }

    private static bool IsJsonRequest(HttpContext http) =>
        http.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;

    private static bool TryJsonText(JsonElement root, string name, out string? value)
    {
        value = null;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.String) value = property.Value.GetString();
            else if (property.Value.ValueKind == JsonValueKind.Null) value = null;
            return true;
        }
        return false;
    }

    private static async Task<CapturedResponse> CaptureAsync(IResult result, HttpContext source, CancellationToken ct)
    {
        var capture = new DefaultHttpContext
        {
            RequestServices = source.RequestServices,
            User = source.User,
            RequestAborted = ct
        };
        var buffer = new MemoryStream();
        capture.Response.Body = buffer;
        await result.ExecuteAsync(capture);
        buffer.Position = 0;
        var body = buffer.Length == 0 ? "" : await new StreamReader(buffer, Encoding.UTF8, leaveOpen: true).ReadToEndAsync(ct);
        var location = capture.Response.Headers.Location.ToString();
        return new CapturedResponse(
            capture.Response.StatusCode,
            string.IsNullOrEmpty(capture.Response.ContentType) ? null : capture.Response.ContentType,
            string.IsNullOrEmpty(location) ? null : location,
            body);
    }

    private sealed record CapturedResponse(int StatusCode, string? ContentType, string? Location, string Body);

    private sealed class CapturedResult(CapturedResponse response, bool replayed) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = response.StatusCode;
            if (!string.IsNullOrEmpty(response.ContentType)) httpContext.Response.ContentType = response.ContentType;
            if (!string.IsNullOrEmpty(response.Location)) httpContext.Response.Headers.Location = response.Location;
            if (replayed) httpContext.Response.Headers["Idempotency-Replayed"] = "true";
            if (response.Body.Length > 0)
                await httpContext.Response.WriteAsync(response.Body, httpContext.RequestAborted);
        }
    }
}

public static class AssetWriteGuards
{
    public const string ConflictMessage = "记录已被他人修改，请刷新后重试";

    public static bool IsStale(long revision, long updatedTs, long? revision1, long? revision2, long? version, long? version2, long? expectedUpdatedTs)
    {
        if (Matches(revision, revision1) || Matches(revision, revision2) || Matches(revision, version) || Matches(revision, version2))
            return true;
        return expectedUpdatedTs is long ts && ts != 0 && ts != updatedTs;
    }

    private static bool Matches(long current, long? expected) => expected is long value && value != 0 && value != current;

    public static IResult Conflict() => ApiProblem.Conflict(ConflictMessage);

    public static IResult Conflict(string message) => ApiProblem.Conflict(message);
}
