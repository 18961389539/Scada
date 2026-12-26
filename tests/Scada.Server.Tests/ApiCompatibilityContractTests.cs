using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Scada.Server.Endpoints;

namespace Scada.Server.Tests;

/// <summary>
/// 内部 API 兼容策略回归：稳定错误码目录、正式兼容周期与弃用头、
/// 兼容元数据/变更日志、ETag/If-Match/If-None-Match、统一分页信封与游标。
/// </summary>
public sealed class ApiCompatibilityContractTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site = site;

    [Fact]
    public void EveryPublicErrorCodeIsCatalogedAndUsesStableSyntax()
    {
        var fields = typeof(ApiErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .ToArray();
        Assert.True(fields.Length >= 50);
        foreach (var field in fields)
        {
            var code = (string)field.GetRawConstantValue()!;
            Assert.Matches("^[a-z][a-z0-9_.]*$", code);
            Assert.True(ApiErrorCatalog.TryGet(code, out _), $"错误码 {field.Name}={code} 未登记到 ApiErrorCatalog");
        }

        Assert.True(ApiErrorCatalog.TryGet(ApiErrorCodes.ApiVersionSunset, out var sunset));
        Assert.Equal(410, sunset.Status);
        Assert.True(ApiErrorCatalog.TryGet(ApiErrorCodes.IdempotencyInProgress, out var inProgress));
        Assert.True(inProgress.Retryable);
    }

    [Fact]
    public void ApiLifecycleDefinesSupportWindowAndDeprecationHeaders()
    {
        var current = ApiLifecycle.Current;
        Assert.Equal(ApiProblem.CurrentApiVersion, current.Version);
        Assert.Equal(new DateOnly(2027, 12, 31), current.MinimumSupportUntil);
        var (found, resolution) = ApiLifecycle.Find("1", new DateOnly(2026, 12, 26));
        Assert.NotNull(found);
        Assert.Equal(ApiVersionResolution.Active, resolution);
        Assert.Equal(ApiLifecycle.MinimumNoticeDays, 180);

        var deprecated = new ApiVersionLifecycle(
            "0",
            new DateOnly(2025, 1, 1),
            new DateOnly(2026, 12, 1),
            new DateOnly(2027, 6, 1),
            "/api/system/api-compatibility");
        Assert.Equal(ApiVersionResolution.Deprecated, ApiLifecycle.Resolve(deprecated, new DateOnly(2026, 12, 26)));
        Assert.Equal(ApiVersionResolution.Sunset, ApiLifecycle.Resolve(deprecated, new DateOnly(2027, 6, 1)));

        var headers = new HeaderDictionary();
        ApiLifecycle.ApplyLifecycleHeaders(headers, deprecated);
        Assert.StartsWith("@", headers["Deprecation"].ToString());
        Assert.True(DateTimeOffset.TryParse(headers["Sunset"].ToString(), out var sunset));
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), sunset);
        Assert.Contains("rel=\"successor-version\"", headers["Link"].ToString());
    }

    [Fact]
    public void StrongEtagContractRoundTripsAndRejectsWeakOrMalformedPreconditions()
    {
        var etag = ApiCompatibility.EtagFor(7);
        Assert.Equal("\"rev-7\"", etag);
        Assert.True(ApiCompatibility.TryParseStrongIfMatch(etag, out var revision, out _));
        Assert.Equal(7, revision);
        Assert.True(ApiCompatibility.TryParseStrongIfMatch("\"7\"", out revision, out _));
        Assert.Equal(7, revision);
        Assert.False(ApiCompatibility.TryParseStrongIfMatch("W/\"rev-7\"", out _, out var weakError));
        Assert.Contains("弱 ETag", weakError);
        Assert.False(ApiCompatibility.TryParseStrongIfMatch("rev-7", out _, out _));
        Assert.False(ApiCompatibility.TryParseStrongIfMatch("\"rev-7\", \"rev-8\"", out _, out _));
        Assert.True(ApiCompatibility.MatchesIfNoneMatch("W/\"rev-7\"", etag));
        Assert.True(ApiCompatibility.MatchesIfNoneMatch("\"rev-6\", \"rev-7\"", etag));
        Assert.False(ApiCompatibility.MatchesIfNoneMatch("\"rev-6\"", etag));
    }

    [Fact]
    public async Task CompatibilityMetadataIsPublicAndMatchesTheVersionedChangelog()
    {
        using var anonymous = _site.CreateClient();
        using var response = await anonymous.GetAsync("/api/system/api-compatibility");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ApiProblem.CurrentApiVersion, response.Headers.GetValues(ApiProblem.VersionHeader).Single());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        var apiVersion = root.GetProperty("apiVersion").GetString()!;
        Assert.Equal("1", apiVersion);
        var currentVersion = root.GetProperty("supportedVersions").EnumerateArray()
            .Single(version => version.GetProperty("version").GetString() == apiVersion);
        Assert.Equal("active", currentVersion.GetProperty("status").GetString());
        Assert.Equal("2027-12-31", currentVersion.GetProperty("minimumSupportUntil").GetString());
        Assert.True(root.GetProperty("errorCodes").GetProperty("stableCodeCount").GetInt32() >= 50);
        Assert.Equal("1", root.GetProperty("errorCodes").GetProperty("catalogVersion").GetString());

        var envelope = root.GetProperty("pagination").GetProperty("envelopeFields").EnumerateArray()
            .Select(value => value.GetString()).ToArray();
        Assert.Contains("items", envelope);
        Assert.Contains("nextCursor", envelope);
        Assert.Contains("hasMore", envelope);
        Assert.Contains("X-Scada-More", root.GetProperty("pagination").GetProperty("responseHeaders").EnumerateArray()
            .Select(value => value.GetString()));

        Assert.Equal("Idempotency-Key", root.GetProperty("idempotency").GetProperty("header").GetString());
        Assert.Equal("invalid_precondition", root.GetProperty("concurrency").GetProperty("invalidPreconditionCode").GetString());
        Assert.Equal("config_revision_conflict", root.GetProperty("concurrency").GetProperty("conflictCode").GetString());
        Assert.Equal("rev-<revision>", root.GetProperty("concurrency").GetProperty("etagFormat").GetString());
        Assert.True(root.GetProperty("deprecation").GetProperty("minimumNoticeDays").GetInt32() >= 180);
        Assert.Equal("docs/api-changelog.md", root.GetProperty("changelog").GetString());
        Assert.Contains("etag-if-match", root.GetProperty("capabilities").EnumerateArray().Select(value => value.GetString()));

        var rootDir = FindRoot();
        Assert.NotNull(rootDir);
        var changelog = await File.ReadAllTextAsync(Path.Combine(rootDir!, "docs", "api-changelog.md"));
        Assert.Contains($"## Internal API v{apiVersion}", changelog);
        Assert.Contains("180", changelog);
        Assert.Contains("api_version_sunset", changelog);
    }

    [Fact]
    public async Task EtagSupportsConditionalReadsAndIfMatchConfigurationConcurrency()
    {
        using var admin = await _site.ClientAsync("admin");
        using (var initial = await admin.GetAsync($"/api/devices/{_site.DeviceA}"))
        {
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            var etag = initial.Headers.GetValues("ETag").Single();
            Assert.Matches("^\"rev-[1-9][0-9]*\"$", etag);
            using var initialBody = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
            var initialRevision = initialBody.RootElement.GetProperty("revision").GetInt64();
            Assert.Equal(ApiCompatibility.EtagFor(initialRevision), etag);

            using var conditional = new HttpRequestMessage(HttpMethod.Get, $"/api/devices/{_site.DeviceA}");
            conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var notModified = await admin.SendAsync(conditional);
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Equal(etag, notModified.Headers.GetValues("ETag").Single());
        }

        string updatedEtag;
        long updatedRevision;
        using (var request = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}")
               {
                   Content = JsonContent.Create(AuthorizationTests.Site.DeviceRequest("兼容ETag设备" + Guid.NewGuid().ToString("N")[..6], _site.AreaA))
               })
        {
            using var before = await admin.GetAsync($"/api/devices/{_site.DeviceA}");
            request.Headers.TryAddWithoutValidation("If-Match", before.Headers.GetValues("ETag").Single());
            using var updated = await admin.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            updatedEtag = updated.Headers.GetValues("ETag").Single();
            using var body = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
            updatedRevision = body.RootElement.GetProperty("revision").GetInt64();
            Assert.Equal(ApiCompatibility.EtagFor(updatedRevision), updatedEtag);
        }

        using (var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}")
               {
                   Content = JsonContent.Create(AuthorizationTests.Site.DeviceRequest("过期ETag设备" + Guid.NewGuid().ToString("N")[..6], _site.AreaA))
               })
        {
            stale.Headers.TryAddWithoutValidation("If-Match", ApiCompatibility.EtagFor(1));
            using var conflict = await admin.SendAsync(stale);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using var problem = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            Assert.Equal(ApiErrorCodes.ConfigRevisionConflict, problem.RootElement.GetProperty("code").GetString());
        }

        using (var malformed = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}")
               {
                   Content = JsonContent.Create(AuthorizationTests.Site.DeviceRequest("畸形ETag设备" + Guid.NewGuid().ToString("N")[..6], _site.AreaA))
               })
        {
            malformed.Headers.TryAddWithoutValidation("If-Match", "\"not-a-revision\"");
            using var bad = await admin.SendAsync(malformed);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var problem = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal(ApiErrorCodes.InvalidPrecondition, problem.RootElement.GetProperty("code").GetString());
        }

        using (var mixed = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}"))
        {
            var payload = JsonSerializer.SerializeToNode(
                AuthorizationTests.Site.DeviceRequest("冲突正文设备" + Guid.NewGuid().ToString("N")[..6], _site.AreaA),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
            payload["revision"] = updatedRevision + 50;
            mixed.Content = JsonContent.Create(payload);
            mixed.Headers.TryAddWithoutValidation("If-Match", updatedEtag);
            using var bad = await admin.SendAsync(mixed);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var problem = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal(ApiErrorCodes.InvalidPrecondition, problem.RootElement.GetProperty("code").GetString());
        }

        // 同一 Idempotency-Key 换用不同 If-Match 不能重放旧结果。
        var idempotencyKey = "compat-etag-" + Guid.NewGuid().ToString("N");
        var sharedBody = AuthorizationTests.Site.DeviceRequest("幂等ETag设备" + Guid.NewGuid().ToString("N")[..3], _site.AreaA);
        using (var first = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}")
               {
                   Content = JsonContent.Create(sharedBody)
               })
        {
            first.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            first.Headers.TryAddWithoutValidation("If-Match", updatedEtag);
            using var ok = await admin.SendAsync(first);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        using (var replay = new HttpRequestMessage(HttpMethod.Put, $"/api/devices/{_site.DeviceA}")
               {
                   Content = JsonContent.Create(sharedBody)
               })
        {
            replay.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            replay.Headers.TryAddWithoutValidation("If-Match", ApiCompatibility.EtagFor(updatedRevision + 1));
            using var conflict = await admin.SendAsync(replay);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using var problem = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            Assert.Equal(ApiErrorCodes.IdempotencyKeyConflict, problem.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task UnifiedPaginationEnvelopeAndCursorFormatAreStable()
    {
        using var admin = await _site.ClientAsync("admin");
        using (var legacy = await admin.GetAsync("/api/tags?take=1"))
        {
            Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
            Assert.Equal("1", legacy.Headers.GetValues("X-Scada-Page-Size").Single());
            Assert.True(legacy.Headers.Contains("X-Scada-Has-More"));
            Assert.True(legacy.Headers.Contains("X-Scada-Query-Time-Ms"));
        }

        using (var page = await admin.GetAsync("/api/quality/inspections?limit=1"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal("1", page.Headers.GetValues("X-Scada-Page-Size").Single());
            Assert.True(page.Headers.Contains("X-Scada-More"));
            Assert.True(page.Headers.Contains("X-Scada-Has-More"));
            using var body = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.TryGetProperty("items", out _));
            Assert.True(body.RootElement.TryGetProperty("nextCursor", out _));
            Assert.True(body.RootElement.TryGetProperty("hasMore", out _));
        }

        using (var invalid = await admin.GetAsync("/api/quality/inspections?cursor=not-a-cursor"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
            Assert.Equal(ApiErrorCodes.InvalidCursor, problem.RootElement.GetProperty("code").GetString());
        }
    }

    private static string? FindRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(source), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (start is null) continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        }
        return null;
    }
}
