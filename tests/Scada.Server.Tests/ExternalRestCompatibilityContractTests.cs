using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Scada.Server.Tests;

/// <summary>
/// P1-23 外部 REST 兼容性契约：专用 OpenAPI 的路径/方法/安全方案/DTO 字段必须与
/// 运行时 v1 响应、版本头、追踪头、ProblemDetails 错误体和游标分页信封保持一致。
/// </summary>
public sealed class ExternalRestCompatibilityContractTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public ExternalRestCompatibilityContractTests(AuthorizationTests.Site site) => _site = site;

    private static readonly Dictionary<string, string[]> ExpectedOperations = new(StringComparer.Ordinal)
    {
        ["/api/v1/meta"] = ["get"],
        ["/api/v1/health"] = ["get"],
        ["/api/v1/tags"] = ["get"],
        ["/api/v1/tags/page"] = ["get"],
        ["/api/v1/tags/{id}"] = ["get"],
        ["/api/v1/realtime"] = ["get"],
        ["/api/v1/realtime/batch"] = ["post"],
        ["/api/v1/history"] = ["get"],
        ["/api/v1/alarms"] = ["get"],
        ["/api/v1/alarms/page"] = ["get"],
        ["/api/v1/commands"] = ["post"],
        ["/api/v1/exports"] = ["post"],
        ["/api/v1/exports/{id}"] = ["get"],
        ["/api/v1/exports/{id}/result"] = ["get"],
        ["/api/v1/exports/{id}/cancel"] = ["post"],
        ["/api/v1/webhooks"] = ["get", "post"],
        ["/api/v1/webhooks/{id}"] = ["delete", "get"],
        ["/api/v1/webhooks/{id}/test"] = ["post"]
    };

    private static readonly Dictionary<string, string[]> ExpectedSchemaProperties = new(StringComparer.Ordinal)
    {
        ["ExternalHealthView"] = ["active", "status", "utc"],
        ["ExternalTagView"] = ["address", "area", "dataType", "description", "deviceId", "id", "kind", "name", "unit", "writable"],
        ["ExternalValueView"] = ["error", "quality", "simulated", "sourceTs", "stale", "tagId", "text", "ts", "value"],
        ["ExternalHistoryView"] = ["downsampled", "pointLimit", "resolution", "series"],
        ["ExternalCommandView"] =
        [
            "approvalId", "category", "commandId", "correlationId", "details", "error", "errorCode", "message",
            "outcome", "pending", "readBack", "refusals", "retryable", "success", "traceId"
        ],
        ["ExternalExportView"] =
        [
            "completedAt", "createdAt", "errorCode", "estimatedSourceRows", "exportId", "failureReason", "from",
            "progress", "resolution", "resultAvailable", "resultBytes", "resultRows", "resultUrl", "startedAt",
            "status", "statusUrl", "tagIds", "to", "traceId"
        ],
        ["ExternalWebhookView"] =
        [
            "areaId", "enabled", "headerName", "id", "minLevel", "name", "onRaise", "onRecover",
            "supportsIdempotency", "timeoutMs", "url"
        ],
        ["ExternalCursorPageOfExternalTagView"] = ["hasMore", "items", "nextCursor"],
        ["ExternalCursorPageOfObject"] = ["hasMore", "items", "nextCursor"],
        ["ExternalMetaView"] =
        [
            "apiVersion", "capabilities", "deprecated", "deprecationPolicy", "headers", "limits", "openApiUrl",
            "rateLimit", "sdk", "serverTime", "supportedVersions"
        ]
    };

    [Fact]
    public async Task DedicatedOpenApiExposesOnlyV1AndPinsSecurityAndDtoCompatibility()
    {
        using var anonymous = _site.Server.CreateClient();
        using var response = await anonymous.GetAsync("/openapi/external-v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal("Scada External REST API", root.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal("1.0.0", root.GetProperty("info").GetProperty("version").GetString());
        Assert.Equal("/", root.GetProperty("servers")[0].GetProperty("url").GetString());
        var infoDescription = root.GetProperty("info").GetProperty("description").GetString()!;
        Assert.Contains("X-Trace-Id", infoDescription);
        Assert.Contains("Idempotency-Key", infoDescription);
        Assert.Contains("Deprecation", infoDescription);

        var paths = root.GetProperty("paths").EnumerateObject().ToDictionary(path => path.Name, path => path.Value);
        Assert.Equal(
            ExpectedOperations.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            paths.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray());
        foreach (var (path, expectedMethods) in ExpectedOperations)
        {
            Assert.StartsWith("/api/v1", path, StringComparison.Ordinal);
            var actualMethods = paths[path].EnumerateObject()
                .Select(property => property.Name.ToLowerInvariant())
                .Where(method => method is "get" or "post" or "put" or "delete" or "patch")
                .OrderBy(method => method, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expectedMethods, actualMethods);
        }
        Assert.DoesNotContain("/api/tags", paths.Keys);

        var schemes = root.GetProperty("components").GetProperty("securitySchemes");
        Assert.Equal("apiKey", schemes.GetProperty("ApiKey").GetProperty("type").GetString());
        Assert.Equal("X-Api-Key", schemes.GetProperty("ApiKey").GetProperty("name").GetString());
        Assert.Equal("header", schemes.GetProperty("ApiKey").GetProperty("in").GetString());
        Assert.Equal("http", schemes.GetProperty("Bearer").GetProperty("type").GetString());
        Assert.Equal("bearer", schemes.GetProperty("Bearer").GetProperty("scheme").GetString());
        var topSecurity = root.GetProperty("security").EnumerateArray()
            .SelectMany(item => item.EnumerateObject().Select(entry => entry.Name))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "ApiKey", "Bearer" }, topSecurity);

        foreach (var (schemaName, expectedProperties) in ExpectedSchemaProperties)
        {
            var properties = root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName)
                .GetProperty("properties").EnumerateObject().Select(property => property.Name)
                .OrderBy(property => property, StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedProperties, properties);
        }
    }

    [Fact]
    public async Task RuntimeV1ResponsesAndErrorsMatchTheCompatibilityEnvelope()
    {
        using var anonymous = _site.Server.CreateClient();
        using (var unauthorized = await anonymous.GetAsync("/api/v1/health"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            Assert.Equal("v1", unauthorized.Headers.GetValues("X-Api-Version").Single());
            Assert.Equal("1", unauthorized.Headers.GetValues("X-Scada-Api-Version").Single());
            var trace = unauthorized.Headers.GetValues("X-Trace-Id").Single();
            Assert.Matches("^[0-9a-f]{32}$", trace);
            Assert.Equal(trace, unauthorized.Headers.GetValues("X-Correlation-Id").Single());
            Assert.Equal("application/problem+json", unauthorized.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await unauthorized.Content.ReadAsStringAsync());
            AssertProblem(problem.RootElement, 401, "unauthorized", trace);
        }

        var admin = await _site.ClientAsync("admin");
        var created = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "compat-" + Guid.NewGuid().ToString("N")[..8],
            scopes = new[] { "ReadTags", "ReadHistory", "ReadAlarms", "Write" },
            areaIds = new[] { _site.AreaA },
            rateLimitPerMinute = 1000
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var keyId = createdJson.RootElement.GetProperty("key").GetProperty("id").GetInt32();
        var secret = createdJson.RootElement.GetProperty("secret").GetString()!;
        try
        {
            using var client = _site.Server.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", secret);
            var cache = _site.Services.GetRequiredService<IRealtimeCache>();
            var now = ScadaTime.NowMs();
            cache.Set(new TagValue(_site.TagA, 12.5, TagQuality.Good, now));
            cache.Set(new TagValue(_site.TagB, 99, TagQuality.Good, now));

            using (var healthResponse = await client.GetAsync("/api/v1/health"))
            {
                Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
                Assert.Equal("v1", healthResponse.Headers.GetValues("X-Api-Version").Single());
                Assert.Equal("1", healthResponse.Headers.GetValues("X-Scada-Api-Version").Single());
                var trace = healthResponse.Headers.GetValues("X-Trace-Id").Single();
                Assert.Equal(trace, healthResponse.Headers.GetValues("X-Correlation-Id").Single());
                using var health = JsonDocument.Parse(await healthResponse.Content.ReadAsStringAsync());
                Assert.Equal(ExpectedSchemaProperties["ExternalHealthView"], PropertyNames(health.RootElement));
                Assert.Equal("ok", health.RootElement.GetProperty("status").GetString());
            }

            using (var metaResponse = await client.GetAsync("/api/v1/meta"))
            {
                Assert.Equal(HttpStatusCode.OK, metaResponse.StatusCode);
                using var meta = JsonDocument.Parse(await metaResponse.Content.ReadAsStringAsync());
                Assert.Equal(ExpectedSchemaProperties["ExternalMetaView"], PropertyNames(meta.RootElement));
                Assert.Equal("v1", meta.RootElement.GetProperty("apiVersion").GetString());
                Assert.False(meta.RootElement.GetProperty("deprecated").GetBoolean());
                Assert.Contains("cursor-pagination", meta.RootElement.GetProperty("capabilities")
                    .EnumerateArray().Select(value => value.GetString()));
            }

            using (var tagResponse = await client.GetAsync($"/api/v1/tags/{_site.TagA}"))
            {
                Assert.Equal(HttpStatusCode.OK, tagResponse.StatusCode);
                using var tag = JsonDocument.Parse(await tagResponse.Content.ReadAsStringAsync());
                Assert.Equal(ExpectedSchemaProperties["ExternalTagView"], PropertyNames(tag.RootElement));
                Assert.Equal(_site.TagA, tag.RootElement.GetProperty("id").GetInt32());
                Assert.Equal("HoldingRegister", tag.RootElement.GetProperty("area").GetString());
            }

            using (var realtimeResponse = await client.GetAsync($"/api/v1/realtime?tagIds={_site.TagA},{_site.TagB}"))
            {
                Assert.Equal(HttpStatusCode.OK, realtimeResponse.StatusCode);
                using var realtime = JsonDocument.Parse(await realtimeResponse.Content.ReadAsStringAsync());
                var row = Assert.Single(realtime.RootElement.EnumerateArray());
                Assert.Equal(_site.TagA, row.GetProperty("tagId").GetInt32());
                Assert.Equal(ExpectedSchemaProperties["ExternalValueView"], PropertyNames(row));
                Assert.Equal("Good", row.GetProperty("quality").GetString());
                Assert.False(row.GetProperty("simulated").GetBoolean());
                Assert.False(row.GetProperty("stale").GetBoolean());
            }

            using (var pageResponse = await client.GetAsync("/api/v1/tags/page?limit=1"))
            {
                Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
                Assert.True(pageResponse.Headers.TryGetValues("X-Scada-More", out var more));
                Assert.Contains(more!, value => value is "true" or "false");
                using var page = JsonDocument.Parse(await pageResponse.Content.ReadAsStringAsync());
                Assert.Equal(ExpectedSchemaProperties["ExternalCursorPageOfExternalTagView"], PropertyNames(page.RootElement));
                var item = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal(ExpectedSchemaProperties["ExternalTagView"], PropertyNames(item));
            }

            using (var wrongArea = await client.GetAsync($"/api/v1/tags/{_site.TagB}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, wrongArea.StatusCode);
                Assert.Equal("application/problem+json", wrongArea.Content.Headers.ContentType?.MediaType);
                using var problem = JsonDocument.Parse(await wrongArea.Content.ReadAsStringAsync());
                var trace = wrongArea.Headers.GetValues("X-Trace-Id").Single();
                AssertProblem(problem.RootElement, 404, "not_found", trace);
            }

            using (var invalid = await client.GetAsync("/api/v1/tags/page?limit=999"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
                using var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
                var trace = invalid.Headers.GetValues("X-Trace-Id").Single();
                AssertProblem(problem.RootElement, 400, "invalid_limit", trace);
            }
        }
        finally
        {
            await admin.PostAsJsonAsync($"/api/external/keys/{keyId}/revoke", new { });
        }
    }

    private static string[] PropertyNames(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
            ? value.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray()
            : value.EnumerateArray().First().EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();

    private static void AssertProblem(JsonElement problem, int status, string code, string traceId)
    {
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal(traceId, problem.GetProperty("traceId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("details").ValueKind);
        Assert.False(problem.GetProperty("retryable").GetBoolean());
    }
}
