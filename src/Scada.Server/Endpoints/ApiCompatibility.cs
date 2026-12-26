using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Endpoints;

/// <summary>内部 API 版本生命周期状态。</summary>
public enum ApiVersionResolution
{
    Active,
    Deprecated,
    Sunset,
    Unknown
}

/// <summary>
/// 内部 API 版本的生命周期声明。DeprecatedOn 之后的版本仍可用但必须带 Deprecation/Sunset/Link 响应头；
/// SunsetOn 当天起拒绝请求并返回 410 api_version_sunset。
/// </summary>
public sealed record ApiVersionLifecycle(
    string Version,
    DateOnly IntroducedOn,
    DateOnly? DeprecatedOn = null,
    DateOnly? SunsetOn = null,
    string? Successor = null,
    DateOnly? MinimumSupportUntil = null);

/// <summary>
/// 内部 REST API 的正式兼容策略。
/// - 稳定版本内只允许向后兼容的增量变更；破坏性变更必须提升版本；
/// - 弃用至少提前 180 天公告，并在元数据中写明 Sunset 日期；
/// - v1 的最低支持承诺到 2027-12-31。
/// </summary>
public static class ApiLifecycle
{
    public const int MinimumNoticeDays = 180;
    public static readonly DateOnly Version1IntroducedOn = new(2026, 12, 21);
    public static readonly DateOnly Version1MinimumSupportUntil = new(2027, 12, 31);

    public static readonly IReadOnlyList<ApiVersionLifecycle> Versions =
    [
        new("1", Version1IntroducedOn, MinimumSupportUntil: Version1MinimumSupportUntil)
    ];

    public static ApiVersionLifecycle Current => Versions[0];

    public static ApiVersionResolution Resolve(ApiVersionLifecycle version, DateOnly today)
    {
        if (version.SunsetOn is DateOnly sunset && today >= sunset) return ApiVersionResolution.Sunset;
        if (version.DeprecatedOn is DateOnly deprecated && today >= deprecated) return ApiVersionResolution.Deprecated;
        return ApiVersionResolution.Active;
    }

    public static (ApiVersionLifecycle? Lifecycle, ApiVersionResolution Resolution) Find(string version, DateOnly today)
    {
        var lifecycle = Versions.FirstOrDefault(x => string.Equals(x.Version, version, StringComparison.Ordinal));
        return lifecycle is null ? (null, ApiVersionResolution.Unknown) : (lifecycle, Resolve(lifecycle, today));
    }

    public static void ApplyLifecycleHeaders(IHeaderDictionary headers, ApiVersionLifecycle version)
    {
        if (version.DeprecatedOn is DateOnly deprecated)
        {
            var since = new DateTimeOffset(deprecated.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            headers["Deprecation"] = "@" + since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
        if (version.SunsetOn is DateOnly sunset)
        {
            var date = new DateTimeOffset(sunset.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            headers["Sunset"] = date.ToString("R", CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(version.Successor))
            headers["Link"] = $"<{version.Successor}>; rel=\"successor-version\"";
    }
}

/// <summary>ETag、条件请求与动态配置版本并发的统一约定。</summary>
public static class ApiCompatibility
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ETagHeader = "ETag";
    public const string IfMatchHeader = "If-Match";
    public const string IfNoneMatchHeader = "If-None-Match";
    public const string RevisionField = "revision";
    public const string EtagPrefix = "rev-";

    public static string EtagFor(long revision) =>
        $"\"{EtagPrefix}{revision.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>If-Match 必须使用强 ETag；支持统一格式 "rev-N" 以及兼容的纯数字强 ETag "N"。</summary>
    public static bool TryParseStrongIfMatch(string? raw, out long revision, out string? error)
    {
        revision = 0;
        error = null;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "If-Match 不能为空";
            return false;
        }
        if (text.Contains(',', StringComparison.Ordinal))
        {
            error = "If-Match 仅支持单个强 ETag";
            return false;
        }
        if (text.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            error = "If-Match 要求强 ETag，不能使用弱 ETag";
            return false;
        }
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            error = "If-Match 必须是带引号的强 ETag，例如 \"rev-1\"";
            return false;
        }
        var value = text[1..^1];
        if (value.StartsWith(EtagPrefix, StringComparison.OrdinalIgnoreCase)) value = value[EtagPrefix.Length..];
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out revision) || revision <= 0)
        {
            revision = 0;
            error = "If-Match ETag 无效，应为 \"rev-<正整数>\"";
            return false;
        }
        return true;
    }

    /// <summary>If-None-Match 按 RFC 使用弱比较：W/ 前缀不影响 GET/HEAD 的 304 判定。</summary>
    public static bool MatchesIfNoneMatch(string? header, string etag)
    {
        if (string.IsNullOrWhiteSpace(header)) return false;
        foreach (var raw in header.Split(','))
        {
            var value = raw.Trim();
            if (value == "*") return true;
            if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase)) value = value[2..];
            if (string.Equals(value, etag, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>从响应 DTO/实体提取配置版本（Revision 优先，其次 Version），用于统一 ETag。</summary>
    public static bool TryGetRevision(object? value, out long revision)
    {
        revision = 0;
        if (value is null || value is string || value is JsonElement || value is JsonNode) return false;
        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || type.IsArray) return false;
        var property = type.GetProperty("Revision", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
            ?? type.GetProperty("Version", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (property is null || property.GetIndexParameters().Length > 0) return false;
        object? raw;
        try { raw = property.GetValue(value); }
        catch (TargetInvocationException) { return false; }
        switch (raw)
        {
            case int i when i > 0: revision = i; return true;
            case long l when l > 0: revision = l; return true;
            case short s when s > 0: revision = s; return true;
            case byte b when b > 0: revision = b; return true;
            default: return false;
        }
    }

    public static ApiCompatibilityMetadata CurrentMetadata(DateOnly? today = null)
    {
        var date = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var versions = ApiLifecycle.Versions.Select(v =>
        {
            var resolution = ApiLifecycle.Resolve(v, date);
            var status = resolution switch
            {
                ApiVersionResolution.Active => "active",
                ApiVersionResolution.Deprecated => "deprecated",
                ApiVersionResolution.Sunset => "sunset",
                _ => "unknown"
            };
            return new ApiVersionView(v.Version, status, v.IntroducedOn, v.DeprecatedOn, v.SunsetOn,
                v.MinimumSupportUntil, v.Successor);
        }).ToArray();
        return new ApiCompatibilityMetadata(
            ApiProblem.CurrentApiVersion,
            versions,
            new ApiErrorPolicyView("1", ApiErrorCatalog.All.Count, "docs/api-errors.md",
                "lowercase snake_case or dot-separated stable code"),
            new ApiPaginationPolicyView(
                ["cursor", "limit", "pageSize", "page", "skip", "take"],
                ["items", "nextCursor", "hasMore"],
                [PageLimits.HeaderPageSize, PageLimits.HeaderHasMore, PageLimits.HeaderQueryTimeMs,
                 PageLimits.HeaderMore, PageLimits.HeaderNext],
                "cursor+limit",
                ApiErrorCodes.InvalidCursor,
                true),
            new ApiIdempotencyPolicyView(
                IdempotencyKeyHeader,
                ["CommandId", "RequestId", "X-Scada-Command-Id"],
                128,
                7,
                ["Idempotency-Replayed", "Idempotent-Replayed"],
                ApiErrorCodes.InvalidIdempotencyKey,
                ApiErrorCodes.IdempotencyKeyConflict,
                ApiErrorCodes.IdempotencyInProgress),
            new ApiConcurrencyPolicyView(
                EtagPrefix + "<revision>",
                [IfMatchHeader, IfNoneMatchHeader],
                RevisionField,
                ApiErrorCodes.ConfigRevisionConflict,
                ApiErrorCodes.InvalidPrecondition,
                true,
                true),
            new ApiDeprecationPolicyView(
                ["Deprecation", "Sunset", "Link"],
                ApiLifecycle.MinimumNoticeDays,
                "successor-version",
                "内部 API 弃用至少提前 180 天公告并写明 Sunset；到期返回 410 api_version_sunset。"),
            "docs/api-changelog.md",
            ["api-versioning", "problem-details", "stable-error-codes", "cursor-pagination",
             "idempotency-key", "etag-if-match", "deprecation-policy", "api-changelog"]);
    }
}

public sealed record ApiVersionView(
    string Version,
    string Status,
    DateOnly IntroducedOn,
    DateOnly? DeprecatedOn,
    DateOnly? SunsetOn,
    DateOnly? MinimumSupportUntil,
    string? Successor);

public sealed record ApiErrorPolicyView(string CatalogVersion, int StableCodeCount, string Documentation, string Format);

public sealed record ApiPaginationPolicyView(
    string[] QueryParameters,
    string[] EnvelopeFields,
    string[] ResponseHeaders,
    string StandardMode,
    string InvalidCursorCode,
    bool LegacyListCompatible);

public sealed record ApiIdempotencyPolicyView(
    string Header,
    string[] CompatibleAliases,
    int MaxKeyLength,
    int ReplayTtlDays,
    string[] ReplayHeaders,
    string InvalidKeyCode,
    string ConflictCode,
    string InProgressCode);

public sealed record ApiConcurrencyPolicyView(
    string EtagFormat,
    string[] RequestHeaders,
    string BodyRevisionField,
    string ConflictCode,
    string InvalidPreconditionCode,
    bool IfMatchSupported,
    bool LegacyBodyRevisionSupported);

public sealed record ApiDeprecationPolicyView(
    string[] Headers,
    int MinimumNoticeDays,
    string SuccessorLinkRel,
    string Rule);

public sealed record ApiCompatibilityMetadata(
    string ApiVersion,
    ApiVersionView[] SupportedVersions,
    ApiErrorPolicyView ErrorCodes,
    ApiPaginationPolicyView Pagination,
    ApiIdempotencyPolicyView Idempotency,
    ApiConcurrencyPolicyView Concurrency,
    ApiDeprecationPolicyView Deprecation,
    string Changelog,
    string[] Capabilities);

/// <summary>
/// 对带 revision/version 的成功响应统一附加强 ETag（"rev-N"），GET/HEAD 支持 If-None-Match → 304。
/// 列表数组保持无 ETag，避免把单个资源版本误写到集合响应。
/// </summary>
public sealed class ApiCompatibilityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var http = context.HttpContext;
        if (!http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || http.Request.Path.StartsWithSegments("/api/v1", StringComparison.OrdinalIgnoreCase))
            return result;
        if (result is IStatusCodeHttpResult { StatusCode: int status } && (status < 200 || status >= 300))
            return result;
        if (result is not IValueHttpResult { Value: not null } valueResult
            || !ApiCompatibility.TryGetRevision(valueResult.Value, out var revision))
            return result;

        var etag = ApiCompatibility.EtagFor(revision);
        http.Response.Headers[ApiCompatibility.ETagHeader] = etag;
        if ((HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            && ApiCompatibility.MatchesIfNoneMatch(http.Request.Headers.IfNoneMatch.ToString(), etag))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return result;
    }
}

/// <summary>
/// 配置写请求统一 If-Match：把 "rev-N" 强 ETag 转为请求体的 revision 字段，
/// 复用现有 ConfigRevision.TryAccept 与 DbUpdateConcurrencyException 检查。
/// 与请求体显式 revision 冲突、弱 ETag 或格式非法时返回 400 invalid_precondition。
/// </summary>
public sealed class ApiPreconditionMiddleware(RequestDelegate next)
{
    private static readonly JsonSerializerOptions WriteJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path;
        if (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/v1", StringComparison.OrdinalIgnoreCase)
            || !http.Request.Headers.TryGetValue(ApiCompatibility.IfMatchHeader, out var headerValues))
        {
            await next(http);
            return;
        }
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            || HttpMethods.IsOptions(http.Request.Method) || HttpMethods.IsTrace(http.Request.Method))
        {
            await next(http);
            return;
        }

        var raw = headerValues.ToString().Trim();
        // If-Match: * 表示只要求资源存在；存在性仍由各端点按 id 查询并返回 404。
        if (raw == "*")
        {
            await next(http);
            return;
        }
        if (!ApiCompatibility.TryParseStrongIfMatch(raw, out var expected, out var error))
        {
            await RejectAsync(http, error ?? "If-Match 无效");
            return;
        }
        if (http.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            await RejectAsync(http, "If-Match 并发校验仅支持 application/json 写请求");
            return;
        }

        http.Request.EnableBuffering();
        byte[] bodyBytes;
        var stream = http.Request.Body;
        if (!stream.CanSeek)
        {
            await RejectAsync(http, "无法读取请求体以校验 If-Match");
            return;
        }
        var position = stream.Position;
        try
        {
            stream.Position = 0;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, http.RequestAborted);
            bodyBytes = buffer.ToArray();
        }
        finally
        {
            stream.Position = stream.Length >= position ? position : 0;
        }
        if (bodyBytes.Length == 0)
        {
            await RejectAsync(http, "带 If-Match 的写请求必须提供 JSON 请求体");
            return;
        }

        JsonObject? body;
        try { body = JsonNode.Parse(bodyBytes) as JsonObject; }
        catch (JsonException) { await next(http); return; }
        if (body is null)
        {
            await next(http);
            return;
        }

        var existing = body.FirstOrDefault(pair =>
            pair.Key.Equals(ApiCompatibility.RevisionField, StringComparison.OrdinalIgnoreCase));
        var modified = false;
        if (existing.Key is not null)
        {
            if (existing.Value is null)
            {
                body[existing.Key] = expected;
                modified = true;
            }
            else if (existing.Value is JsonValue value && value.TryGetValue<long>(out var bodyRevision))
            {
                if (bodyRevision != expected)
                {
                    await RejectAsync(http,
                        $"If-Match 版本 {expected} 与请求体 revision {bodyRevision} 不一致");
                    return;
                }
            }
            else
            {
                await RejectAsync(http, "请求体 revision 必须是整数");
                return;
            }
        }
        else
        {
            body[ApiCompatibility.RevisionField] = expected;
            modified = true;
        }

        if (modified)
        {
            var rewritten = Encoding.UTF8.GetBytes(body.ToJsonString(WriteJson));
            http.Request.Body = new MemoryStream(rewritten, writable: false);
            http.Request.ContentLength = rewritten.Length;
        }
        await next(http);
    }

    private static Task RejectAsync(HttpContext http, string message) =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidPrecondition, message,
            Scada.Core.Models.ScadaErrorCategory.Business, details: new Dictionary<string, object?>
        {
            ["header"] = ApiCompatibility.IfMatchHeader,
            ["etagFormat"] = ApiCompatibility.EtagPrefix + "<revision>"
        }).ExecuteAsync(http);
}
