using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Mcp;
using Scada.Server.Middleware;

namespace Scada.Server.External.Rest;

public static class ExternalRestProtocol
{
    public const string Version = "v1";
    public const string VersionHeader = "X-Api-Version";
    public const string TraceHeader = "X-Trace-Id";
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";
    public const string ResetHeader = "X-RateLimit-Reset";
    public const string MoreHeader = "X-Scada-More";
    public const string NextHeader = "X-Scada-Next";
}

internal static class ExternalRestJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}

/// <summary>
/// 外部 REST 入口护栏：在认证/授权/模型绑定之前统一写入版本与请求追踪头，并按
/// External:Rest:MaxRequestBytes 拒绝超大请求体（含未声明 Content-Length 的分块请求）。
/// </summary>
public static class ExternalRestGuardExtensions
{
    public static void UseScadaExternalRestGuard(this WebApplication app, ExternalRestOptions options)
    {
        if (!options.Enabled) return;
        var maxBytes = Math.Clamp(options.MaxRequestBytes, 1024, 16 * 1024 * 1024);
        app.Use(async (http, next) =>
        {
            if (!http.Request.Path.StartsWithSegments("/api/v1", StringComparison.OrdinalIgnoreCase))
            {
                await next(http);
                return;
            }

            // 与全局 TraceIdMiddleware 对齐：使用同一个 32 位十六进制 W3C TraceId，
            // 日志、ProblemDetails.traceId、X-Trace-Id 与审计 CorrelationId 全链路一致。
            var traceId = RequestTrace.Resolve(http);
            http.Response.Headers[ExternalRestProtocol.VersionHeader] = ExternalRestProtocol.Version;
            http.Response.Headers[ApiProblem.VersionHeader] = ApiProblem.CurrentApiVersion;
            http.Response.Headers[ExternalRestProtocol.TraceHeader] = traceId;
            http.Response.Headers[CorrelationContext.HeaderName] = traceId;

            var hasBody = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
                && !HttpMethods.IsOptions(http.Request.Method) && !HttpMethods.IsTrace(http.Request.Method);
            if (!hasBody)
            {
                await next(http);
                return;
            }

            if (http.Request.ContentLength is long declared)
            {
                if (declared > maxBytes)
                {
                    await RejectAsync(http, maxBytes);
                    return;
                }
                await next(http);
                return;
            }

            var buffer = ArrayPool<byte>.Shared.Rent(maxBytes + 1);
            var original = http.Request.Body;
            try
            {
                var count = await original.ReadAtLeastAsync(buffer.AsMemory(0, maxBytes + 1),
                    maxBytes + 1, throwOnEndOfStream: false, http.RequestAborted);
                if (count > maxBytes)
                {
                    await RejectAsync(http, maxBytes);
                    return;
                }
                using var body = new MemoryStream(buffer, 0, count, writable: false);
                http.Request.Body = body;
                await next(http);
            }
            finally
            {
                http.Request.Body = original;
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        });
    }

    private static Task RejectAsync(HttpContext http, int maxBytes) =>
        ApiProblem.Create(
            StatusCodes.Status413PayloadTooLarge,
            "payload_too_large",
            $"外部 REST 请求体超过上限 {maxBytes} 字节。",
            ScadaErrorCategory.Business,
            extra: [("maxRequestBytes", maxBytes)]).ExecuteAsync(http);
}

public sealed record ExternalDeprecationMetadata(DateTimeOffset Since, DateTimeOffset Sunset, string Successor, string? Note = null)
{
    public void Apply(IHeaderDictionary headers)
    {
        if (Sunset <= Since) throw new ArgumentException("Sunset must be later than Since.");
        headers["Deprecation"] = "@" + Since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        headers["Sunset"] = Sunset.UtcDateTime.ToString("R", CultureInfo.InvariantCulture);
        headers["Link"] = $"<{Successor}>; rel=\"successor-version\"";
        if (!string.IsNullOrWhiteSpace(Note)) headers["Warning"] = $"299 - \"{Note.Replace("\"", "'", StringComparison.Ordinal)}\"";
    }
}

/// <summary>弃用策略：端点声明 Sunset 与继任地址后，所有响应自带 Deprecation/Sunset/Link 头。</summary>
public sealed class ExternalDeprecationFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var metadata = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ExternalDeprecationMetadata>();
        metadata?.Apply(context.HttpContext.Response.Headers);
        return await next(context);
    }
}

public static class ExternalDeprecationExtensions
{
    public static TBuilder WithExternalDeprecation<TBuilder>(this TBuilder builder, DateTimeOffset since, DateTimeOffset sunset,
        string successor, string? note = null) where TBuilder : IEndpointConventionBuilder
    {
        if (sunset <= since) throw new ArgumentException("Sunset must be later than Since.", nameof(sunset));
        return builder.WithMetadata(new ExternalDeprecationMetadata(since, sunset, successor, note));
    }
}

/// <summary>按调用方输出限速响应头；API Key 使用密钥自身额度，JWT 使用每用户 60 秒窗口。</summary>
public sealed class ExternalRateLimitFilter(
    ExternalApiKeyService keys,
    IOptionsMonitor<ExternalIntegrationOptions> options) : IEndpointFilter
{
    private static readonly ConcurrentDictionary<string, WindowBucket> JwtBuckets = new(StringComparer.Ordinal);

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        int limit;
        int remaining;
        long resetTs;
        bool allowed;
        int retryAfter;

        if (http.Items.TryGetValue("scada.external.rateKey", out var obj) && obj is ExternalApiKey key)
        {
            limit = Math.Max(1, key.RateLimitPerMinute);
            allowed = keys.TryAcquire(key, out retryAfter, out remaining, out resetTs);
        }
        else
        {
            limit = Math.Clamp(options.CurrentValue.Rest.DefaultRateLimitPerMinute, 1, 100_000);
            var address = http.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
            var partition = $"{http.User.GetUserId()?.ToString(CultureInfo.InvariantCulture) ?? http.User.GetUserName()}:{address}";
            allowed = JwtBuckets.GetOrAdd(partition, _ => new WindowBucket()).TryAcquire(limit, out retryAfter, out remaining, out resetTs);
        }

        WriteRateHeaders(http.Response.Headers, limit, remaining, resetTs);
        if (!allowed)
        {
            http.Response.Headers.RetryAfter = Math.Max(1, retryAfter).ToString(CultureInfo.InvariantCulture);
            WriteRateHeaders(http.Response.Headers, limit, 0, resetTs);
            return ApiProblem.FromStatus(429, "请求过于频繁");
        }
        return await next(context);
    }

    private static void WriteRateHeaders(IHeaderDictionary headers, int limit, int remaining, long resetTs)
    {
        var limitText = limit.ToString(CultureInfo.InvariantCulture);
        var remainingText = Math.Max(0, remaining).ToString(CultureInfo.InvariantCulture);
        var resetText = resetTs.ToString(CultureInfo.InvariantCulture);
        headers[ExternalRestProtocol.LimitHeader] = limitText;
        headers[ExternalRestProtocol.RemainingHeader] = remainingText;
        headers[ExternalRestProtocol.ResetHeader] = resetText;
        headers["RateLimit-Limit"] = limitText;
        headers["RateLimit-Remaining"] = remainingText;
        headers["RateLimit-Reset"] = resetText;
    }

    private sealed class WindowBucket
    {
        private readonly Queue<long> _hits = new();
        private readonly object _gate = new();

        public bool TryAcquire(int limitPerMinute, out int retryAfterSec, out int remaining, out long resetTs)
        {
            lock (_gate)
            {
                var now = ScadaTime.NowMs();
                var window = now - 60_000;
                while (_hits.Count > 0 && _hits.Peek() < window) _hits.Dequeue();
                if (_hits.Count >= limitPerMinute)
                {
                    retryAfterSec = Math.Max(1, (int)Math.Ceiling((_hits.Peek() + 60_000 - now) / 1000.0));
                    remaining = 0;
                    resetTs = (_hits.Peek() + 60_000 + 999) / 1000;
                    return false;
                }
                _hits.Enqueue(now);
                retryAfterSec = 0;
                remaining = Math.Max(0, limitPerMinute - _hits.Count);
                resetTs = (now + 60_000 + 999) / 1000;
                return true;
            }
        }
    }
}

/// <summary>响应超过 External:Rest:MaxResponseBytes 时在写出前替换为 413 ProblemDetails。</summary>
public sealed class ExternalResponseLimitFilter(IOptionsMonitor<ExternalIntegrationOptions> options) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        if (status is < 200 or >= 300 || result is not IValueHttpResult { Value: not null } valueResult) return result;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(valueResult.Value, valueResult.Value.GetType(), ExternalRestJson.Options);
        var limit = Math.Max(1024, options.CurrentValue.Rest.MaxResponseBytes);
        if (bytes.Length <= limit) return result;
        return ApiProblem.Create(
            StatusCodes.Status413PayloadTooLarge,
            "output_limit_exceeded",
            $"外部 REST 响应大小 {bytes.Length} 字节超过上限 {limit} 字节，请缩小查询范围或使用分页/异步导出。",
            ScadaErrorCategory.Business,
            extra: [("bytes", bytes.Length), ("maxResponseBytes", limit)]);
    }
}

/// <summary>不透明 keyset 游标：绑定用途与筛选条件指纹，篡改或换筛选复用都按 invalid_cursor 拒绝。</summary>
public static class ExternalCursor
{
    public static string Fingerprint(params object?[] parts)
    {
        var text = string.Join("|", parts.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? ""));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }

    public static string Encode(string purpose, long first, long second, string fingerprint)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new CursorPayload(1, purpose, first, second, fingerprint));
        return Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? cursor, string purpose, string fingerprint, out long first, out long second)
    {
        first = 0;
        second = 0;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 1024) return false;
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var payload = JsonSerializer.Deserialize<CursorPayload>(Convert.FromBase64String(base64));
            if (payload is not { V: 1 } || payload.P != purpose || payload.F != fingerprint) return false;
            first = payload.A;
            second = payload.B;
            return true;
        }
        catch (FormatException) { return false; }
        catch (JsonException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private sealed record CursorPayload(int V, string P, long A, long B, string F);
}

/// <summary>每次外部调用写一条审计，记录请求追踪号；审计写失败只计数告警，不影响业务响应。</summary>
public sealed class ExternalAuditFilter(IDbContextFactory<RuntimeDbContext> runtimeFactory) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        object? result;
        try
        {
            result = await next(context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RecordAsync(http, "失败：异常", null);
            throw;
        }
        var status = http.Response.StatusCode;
        if (result is IStatusCodeHttpResult scr) status = scr.StatusCode ?? status;
        var outcome = status is >= 200 and < 400 ? "成功" :
            status == 413 ? "拒绝：请求或响应过大" :
            status == 429 ? "拒绝：限流" :
            status == 401 ? "拒绝：未认证" :
            status == 403 ? "拒绝：权限不足" : $"HTTP {status}";
        await RecordAsync(http, outcome, status);
        return result;
    }

    private async Task RecordAsync(HttpContext http, string outcome, int? status)
    {
        try
        {
            var traceId = RequestTrace.TraceId ?? RequestTrace.Resolve(http);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(CancellationToken.None);
            var key = http.GetExternalKey();
            var address = http.Connection.RemoteIpAddress is { } ip
                ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString()
                : "unknown";
            var caller = key is not null ? $"apikey:{key.Name}#{key.Id}"
                : http.User.Identity?.IsAuthenticated == true ? $"user:{http.User.GetUserName()}"
                : $"anonymous:{address}";
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(),
                UserName = key is not null ? $"apikey:{key.Name}" : http.User.GetUserName(),
                Ts = ScadaTime.NowMs(),
                Action = $"{http.Request.Method} {http.Request.Path}",
                TargetType = "ExternalApi",
                TargetId = key?.Id.ToString(CultureInfo.InvariantCulture) ?? http.User.GetUserId()?.ToString(CultureInfo.InvariantCulture),
                Details = JsonSerializer.Serialize(new
                {
                    key = key?.Name,
                    keyId = key?.Id,
                    prefix = key?.KeyPrefix,
                    traceId,
                    status,
                    query = AuditQuery.Scrub(http.Request.QueryString.Value)
                }, ExternalRestJson.Options),
                Result = outcome,
                Source = caller,
                CorrelationId = traceId
            });
            await runtime.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) { AuditFailures.Report(http.RequestServices, "external-rest", ex); }
    }
}
