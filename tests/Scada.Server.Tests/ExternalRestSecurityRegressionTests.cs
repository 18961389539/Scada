using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.External.Rest;

namespace Scada.Server.Tests;

/// <summary>
/// P1-15 外部 REST 安全回归与治理能力：版本/OpenAPI、游标分页、幂等键、Webhook、
/// 异步导出、限速头、追踪号、密钥轮换、超大请求/响应、恶意参数和 JWT 开关。
/// </summary>
public sealed class ExternalRestSecurityRegressionTests : IClassFixture<ExternalRestSecurityRegressionTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("Mcp:RequestsPerMinute", "1000");
            builder.UseSetting("Mcp:AllowedCidrs:0", "*");
            builder.UseSetting("Scada:AggregationEnabled", "false");
        }
    }

    private readonly Site _site;
    public ExternalRestSecurityRegressionTests(Site site) => _site = site;

    private IDbContextFactory<ConfigDbContext> Config => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<(int Id, string Name, string Secret)> CreateKeyAsync(HttpClient admin, string prefix,
        int[]? areaIds, int rateLimit, params string[] scopes)
    {
        var name = Unique(prefix);
        using var response = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name, scopes, areaIds, rateLimitPerMinute = rateLimit
        });
        Assert.True(response.IsSuccessStatusCode, response.StatusCode + ": " + await response.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (json.RootElement.GetProperty("key").GetProperty("id").GetInt32(), name,
            json.RootElement.GetProperty("secret").GetString()!);
    }

    private HttpClient ApiKeyClient(string secret)
    {
        var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public void DeprecationMetadata_EmitsStandardSunsetAndSuccessorHeaders()
    {
        var since = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var sunset = new DateTimeOffset(2027, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var headers = new HeaderDictionary();
        new ExternalDeprecationMetadata(since, sunset, "/api/v1/tags/page", "use cursor endpoint").Apply(headers);
        Assert.Equal("@1767225600", headers["Deprecation"].ToString());
        Assert.Equal(sunset.UtcDateTime.ToString("R"), headers["Sunset"].ToString());
        Assert.Equal("</api/v1/tags/page>; rel=\"successor-version\"", headers["Link"].ToString());
        Assert.Contains("use cursor endpoint", headers["Warning"].ToString());
        Assert.Throws<ArgumentException>(() =>
            new ExternalDeprecationMetadata(since, since, "/api/v1/tags").Apply(headers));
    }

    [Fact]
    public async Task Version_Meta_Trace_And_DedicatedOpenApi_AreExposed()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "meta", [_site.AreaA], 1000, "ReadTags");
        using var client = ApiKeyClient(secret);
        var trace = Guid.NewGuid().ToString("N");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/meta");
        request.Headers.Add("X-Trace-Id", trace);
        using var response = await client.SendAsync(request);
        var meta = await Json(response);
        var actualTrace = response.Headers.GetValues("X-Trace-Id").Single();
        Assert.Equal("v1", meta.GetProperty("apiVersion").GetString());
        Assert.Equal("v1", response.Headers.GetValues("X-Api-Version").Single());
        Assert.Matches("^[0-9a-f]{32}$", actualTrace);
        Assert.Equal(actualTrace, response.Headers.GetValues("X-Correlation-Id").Single());
        Assert.Contains("cursor-pagination", meta.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("secret-rotation", meta.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()));
        Assert.True(meta.GetProperty("limits").GetProperty("maxRequestBytes").GetInt32() > 0);
        Assert.True(meta.GetProperty("deprecationPolicy").GetProperty("minimumNoticeDays").GetInt32() >= 180);

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var log = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.TargetType == "ExternalApi" && x.Action == "GET /api/v1/meta" && x.CorrelationId == actualTrace)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            Assert.NotNull(log);
        }

        using var anonymous = _site.Server.CreateClient();
        using var openApiResponse = await anonymous.GetAsync("/openapi/external-v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
        using var doc = JsonDocument.Parse(await openApiResponse.Content.ReadAsStringAsync());
        var paths = doc.RootElement.GetProperty("paths").EnumerateObject().Select(x => x.Name).ToArray();
        Assert.NotEmpty(paths);
        Assert.All(paths, path => Assert.StartsWith("/api/v1", path, StringComparison.Ordinal));
        Assert.Contains("/api/v1/meta", paths);
        Assert.Contains("/api/v1/exports", paths);
        Assert.Contains("/api/v1/webhooks", paths);
        Assert.Contains("/api/v1/tags/page", paths);
        Assert.Contains("/api/v1/alarms/page", paths);
        Assert.DoesNotContain("/api/tags", paths);
        var schemes = doc.RootElement.GetProperty("components").GetProperty("securitySchemes");
        Assert.True(schemes.TryGetProperty("ApiKey", out _));
        Assert.True(schemes.TryGetProperty("Bearer", out _));
        Assert.Contains("Deprecation", doc.RootElement.GetProperty("info").GetProperty("description").GetString());
    }

    [Fact]
    public async Task RateLimitHeaders_AreEmitted_AndThirdCallReturns429WithRetryAfter()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "rate", [_site.AreaA], 2, "ReadTags");
        using var client = ApiKeyClient(secret);
        using (var first = await client.GetAsync("/api/v1/health"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal("2", first.Headers.GetValues("X-RateLimit-Limit").Single());
            Assert.Equal("1", first.Headers.GetValues("X-RateLimit-Remaining").Single());
            Assert.True(long.Parse(first.Headers.GetValues("X-RateLimit-Reset").Single()) > DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Assert.Equal("2", first.Headers.GetValues("RateLimit-Limit").Single());
        }
        using (var second = await client.GetAsync("/api/v1/health"))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            Assert.Equal("0", second.Headers.GetValues("X-RateLimit-Remaining").Single());
        }
        using var third = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("0", third.Headers.GetValues("X-RateLimit-Remaining").Single());
        Assert.True(third.Headers.Contains("Retry-After"));
        using var problem = JsonDocument.Parse(await third.Content.ReadAsStringAsync());
        Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task CursorPagination_IsStable_AreaScoped_AndRejectsTamperingOrFilterSwitch()
    {
        var admin = await _site.ClientAsync("admin");
        var marker = "cursor-" + Guid.NewGuid().ToString("N")[..6];
        var createdTagIds = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            using var created = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, $"{marker}-{i}"));
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            createdTagIds.Add(createdBody.RootElement.GetProperty("id").GetInt32());
        }
        var (_, _, secret) = await CreateKeyAsync(admin, "cursor", [_site.AreaA], 1000, "ReadTags", "ReadAlarms");
        using var client = ApiKeyClient(secret);

        var seen = new List<int>();
        string? cursor = null;
        for (var page = 0; page < 5; page++)
        {
            var url = $"/api/v1/tags/page?limit=2&keyword={Uri.EscapeDataString(marker)}" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            using var response = await client.GetAsync(url);
            var body = await Json(response);
            foreach (var item in body.GetProperty("items").EnumerateArray())
            {
                var id = item.GetProperty("id").GetInt32();
                seen.Add(id);
                Assert.Contains(id, createdTagIds);
            }
            cursor = body.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : body.GetProperty("nextCursor").GetString();
            Assert.Equal(cursor is not null, body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(cursor is not null ? "true" : "false", response.Headers.GetValues("X-Scada-More").Single());
            if (cursor is null) break;
            Assert.Equal(cursor, response.Headers.GetValues("X-Scada-Next").Single());
        }
        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());

        using (var firstPage = await client.GetAsync($"/api/v1/tags/page?limit=2&keyword={Uri.EscapeDataString(marker)}"))
        {
            var body = await Json(firstPage);
            var firstCursor = body.GetProperty("nextCursor").GetString()!;
            using var wrongFilter = await client.GetAsync($"/api/v1/tags/page?limit=2&keyword=other&cursor={Uri.EscapeDataString(firstCursor)}");
            Assert.Equal(HttpStatusCode.BadRequest, wrongFilter.StatusCode);
            using var error = JsonDocument.Parse(await wrongFilter.Content.ReadAsStringAsync());
            Assert.Equal("invalid_cursor", error.RootElement.GetProperty("code").GetString());
        }
        using (var invalid = await client.GetAsync("/api/v1/tags/page?cursor=not-a-valid-cursor"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var error = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
            Assert.Equal("invalid_cursor", error.RootElement.GetProperty("code").GetString());
        }

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            for (var i = 0; i < 4; i++)
                runtime.AlarmEvents.Add(new AlarmEvent
                {
                    TagId = _site.TagA, DeviceId = _site.DeviceA, Level = AlarmLevel.Warning,
                    Message = marker + "-alarm", StartTs = now + i
                });
            await runtime.SaveChangesAsync();
        }
        var alarmIds = new List<int>();
        string? alarmCursor = null;
        for (var page = 0; page < 10; page++)
        {
            var url = "/api/v1/alarms/page?activeOnly=true&limit=2" + (alarmCursor is null ? "" : $"&cursor={Uri.EscapeDataString(alarmCursor)}");
            using var response = await client.GetAsync(url);
            var body = await Json(response);
            foreach (var item in body.GetProperty("items").EnumerateArray())
                alarmIds.Add(item.GetProperty("id").GetInt32());
            alarmCursor = body.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : body.GetProperty("nextCursor").GetString();
            if (alarmCursor is null) break;
        }
        Assert.Contains(_site.AlarmA, alarmIds);
        Assert.DoesNotContain(_site.AlarmB, alarmIds);
        Assert.Equal(alarmIds.Count, alarmIds.Distinct().Count());

        using var firstAlarmPage = await client.GetAsync("/api/v1/alarms/page?activeOnly=true&limit=2");
        var alarmBody = await Json(firstAlarmPage);
        if (alarmBody.GetProperty("nextCursor").ValueKind == JsonValueKind.String)
        {
            var alarmToken = alarmBody.GetProperty("nextCursor").GetString()!;
            using var switched = await client.GetAsync($"/api/v1/alarms/page?activeOnly=false&limit=2&cursor={Uri.EscapeDataString(alarmToken)}");
            Assert.Equal(HttpStatusCode.BadRequest, switched.StatusCode);
            using var error = JsonDocument.Parse(await switched.Content.ReadAsStringAsync());
            Assert.Equal("invalid_cursor", error.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task IdempotencyKey_ReplaysWebhookCreationOnce_AndRejectsDifferentPayload()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "idem", [_site.AreaA], 1000, "ReadTags", "Write");
        using var client = ApiKeyClient(secret);
        var key = "wh-" + Guid.NewGuid().ToString("N");
        var payload = new { url = "http://127.0.0.1:65530/hook", areaId = _site.AreaA, name = "idem-hook", minLevel = "Warning" };
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks")
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            using var response = await client.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(),
                Replayed: response.Headers.TryGetValues("Idempotency-Replayed", out var values) && values.Contains("true"));
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(1, responses.Count(r => !r.Replayed));
        Assert.Equal(4, responses.Count(r => r.Replayed));
        var ids = responses.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Body);
            return doc.RootElement.GetProperty("webhook").GetProperty("id").GetInt32();
        }).Distinct().ToArray();
        Assert.Single(ids);
        var listAfterCreate = await Json(await client.GetAsync("/api/v1/webhooks"));
        Assert.Equal(1, listAfterCreate.GetArrayLength());

        using var conflictRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks")
        {
            Content = JsonContent.Create(new { url = "http://127.0.0.1:65530/changed", areaId = _site.AreaA })
        };
        conflictRequest.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        using var conflict = await client.SendAsync(conflictRequest);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var problem = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        Assert.Equal("idempotency_key_conflict", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Webhooks_RejectUnsafeTargets_AreOwnerScoped_AndHideSecrets()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secretA) = await CreateKeyAsync(admin, "hook-a", [_site.AreaA], 1000, "Write");
        var (_, _, secretB) = await CreateKeyAsync(admin, "hook-b", [_site.AreaB], 1000, "Write");
        using var clientA = ApiKeyClient(secretA);
        using var clientB = ApiKeyClient(secretB);

        using (var linkLocal = await clientA.PostAsJsonAsync("/api/v1/webhooks",
                   new { url = "http://169.254.169.254/latest/meta-data", areaId = _site.AreaA }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, linkLocal.StatusCode);
            using var problem = JsonDocument.Parse(await linkLocal.Content.ReadAsStringAsync());
            Assert.Equal("invalid_webhook_url", problem.RootElement.GetProperty("code").GetString());
        }
        using (var wrongArea = await clientA.PostAsJsonAsync("/api/v1/webhooks",
                   new { url = "http://127.0.0.1:65530/hook", areaId = _site.AreaB }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongArea.StatusCode);
            using var problem = JsonDocument.Parse(await wrongArea.Content.ReadAsStringAsync());
            Assert.Equal("invalid_area", problem.RootElement.GetProperty("code").GetString());
        }

        using var createdResponse = await clientA.PostAsJsonAsync("/api/v1/webhooks",
            new { url = "http://127.0.0.1:65530/hook", areaId = _site.AreaA, name = "line-a", minLevel = "Warning" });
        var created = await Json(createdResponse);
        var id = created.GetProperty("webhook").GetProperty("id").GetInt32();
        var returnedSecret = created.GetProperty("secret").GetString()!;
        Assert.True(returnedSecret.Length >= 32);
        Assert.Equal("X-Scada-Webhook-Secret", created.GetProperty("secretHeader").GetString());

        await using (var db = await Config.CreateDbContextAsync())
        {
            var route = await db.NotificationRoutes.AsNoTracking().SingleAsync(x => x.Id == id);
            var channel = await db.NotificationChannels.AsNoTracking().SingleAsync(x => x.Id == route.ChannelId);
            Assert.Equal(NotificationChannelType.Webhook, channel.Type);
            Assert.NotNull(channel.SecretProtected);
            Assert.DoesNotContain(returnedSecret, channel.SecretProtected!);
            Assert.Equal(_site.AreaA, route.AreaId);
        }

        using (var listResponse = await clientA.GetAsync("/api/v1/webhooks"))
        {
            var listText = await listResponse.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            Assert.DoesNotContain(returnedSecret, listText);
            using var list = JsonDocument.Parse(listText);
            Assert.Equal(1, list.RootElement.GetArrayLength());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/webhooks/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/v1/webhooks/{id}")).StatusCode);
        using (var deleted = await clientA.DeleteAsync($"/api/v1/webhooks/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var listAfterDelete = await Json(await clientA.GetAsync("/api/v1/webhooks"));
        Assert.Empty(listAfterDelete.EnumerateArray());
    }

    [Fact]
    public async Task AsyncExport_QueuesRunsFormatsAndEnforcesOwnershipAndAreas()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secretA) = await CreateKeyAsync(admin, "export-a", [_site.AreaA], 1000, "ReadTags", "ReadHistory");
        var (_, _, secretB) = await CreateKeyAsync(admin, "export-b", [_site.AreaA], 1000, "ReadTags", "ReadHistory");
        using var clientA = ApiKeyClient(secretA);
        using var clientB = ApiKeyClient(secretB);
        var now = ScadaTime.NowMs();
        using var cross = await clientA.PostAsJsonAsync("/api/v1/exports",
            new { tagIds = new[] { _site.TagB }, from = now - 60_000, to = now });
        Assert.Equal(HttpStatusCode.Forbidden, cross.StatusCode);

        using var submit = await clientA.PostAsJsonAsync("/api/v1/exports",
            new { tagIds = new[] { _site.TagA }, from = now - 60_000, to = now });
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        Assert.True(submit.Headers.Contains("Location"));
        Assert.Equal("2", submit.Headers.GetValues("Retry-After").Single());
        var accepted = await Json(submit);
        var exportId = accepted.GetProperty("exportId").GetString()!;
        Assert.StartsWith("HJ-", exportId);

        JsonElement status = default;
        for (var i = 0; i < 80; i++)
        {
            using var poll = await clientA.GetAsync($"/api/v1/exports/{exportId}");
            status = await Json(poll);
            var state = status.GetProperty("status").GetString();
            if (state is "succeeded" or "failed" or "cancelled") break;
            await Task.Delay(50);
        }
        Assert.Equal("succeeded", status.GetProperty("status").GetString());
        Assert.True(status.GetProperty("resultAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/exports/{exportId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/exports/{exportId}/result")).StatusCode);

        using var jsonResult = await clientA.GetAsync($"/api/v1/exports/{exportId}/result");
        Assert.Equal(HttpStatusCode.OK, jsonResult.StatusCode);
        Assert.Equal("application/json", jsonResult.Content.Headers.ContentType?.MediaType);
        using var csvResult = await clientA.GetAsync($"/api/v1/exports/{exportId}/result?format=csv");
        Assert.Equal(HttpStatusCode.OK, csvResult.StatusCode);
        Assert.Equal("text/csv", csvResult.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("tagId,ts,value,quality,text,simulated", await csvResult.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task KeyRotation_UsesGracePeriod_ThenOldSecretExpires()
    {
        var admin = await _site.ClientAsync("admin");
        var (id, _, oldSecret) = await CreateKeyAsync(admin, "rotate", [_site.AreaA], 1000, "ReadTags");
        using var oldClient = ApiKeyClient(oldSecret);
        Assert.Equal(HttpStatusCode.OK, (await oldClient.GetAsync("/api/v1/health")).StatusCode);

        using var rotatedResponse = await admin.PostAsJsonAsync($"/api/external/keys/{id}/rotate",
            new { gracePeriodMinutes = 5 });
        var rotated = await Json(rotatedResponse);
        var newSecret = rotated.GetProperty("secret").GetString()!;
        Assert.NotEqual(oldSecret, newSecret);
        Assert.True(rotated.GetProperty("previousSecretValidUntilTs").GetInt64() > ScadaTime.NowMs());
        Assert.Equal(2, rotated.GetProperty("key").GetProperty("keyVersion").GetInt32());
        using var newClient = ApiKeyClient(newSecret);

        Assert.Equal(HttpStatusCode.OK, (await oldClient.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await newClient.GetAsync("/api/v1/health")).StatusCode);

        await using (var db = await Config.CreateDbContextAsync())
        {
            var key = await db.ExternalApiKeys.SingleAsync(x => x.Id == id);
            key.PreviousKeyExpiresTs = ScadaTime.NowMs() - 1000;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldClient.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await newClient.GetAsync("/api/v1/health")).StatusCode);
        using var oldMcp = _site.Server.CreateClient();
        oldMcp.DefaultRequestHeaders.Add("X-Api-Key", oldSecret);
        using (var denied = await McpApiTests.SendAsync(oldMcp, "tools/list"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // 宽限期 0：旧密钥立即失效。
        var (zeroId, _, zeroOld) = await CreateKeyAsync(admin, "rotate-zero", [_site.AreaA], 1000, "ReadTags");
        using var zeroOldClient = ApiKeyClient(zeroOld);
        Assert.Equal(HttpStatusCode.OK, (await zeroOldClient.GetAsync("/api/v1/health")).StatusCode);
        var zeroRotated = await Json(await admin.PostAsJsonAsync($"/api/external/keys/{zeroId}/rotate",
            new { gracePeriodMinutes = 0 }));
        using var zeroNewClient = ApiKeyClient(zeroRotated.GetProperty("secret").GetString()!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await zeroOldClient.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await zeroNewClient.GetAsync("/api/v1/health")).StatusCode);
    }

    [Fact]
    public async Task ExternalControlWriteFailure_IsStructured_AndDoesNotMarkSuccess()
    {
        var admin = await _site.ClientAsync("admin");
        using var createdResponse = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, Unique("外部不可写")));
        Assert.True(createdResponse.IsSuccessStatusCode, await createdResponse.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync());
        var tagId = created.RootElement.GetProperty("id").GetInt32();
        await using (var db = await Config.CreateDbContextAsync())
        {
            var tag = await db.Tags.SingleAsync(x => x.Id == tagId);
            tag.Writable = false;
            await db.SaveChangesAsync();
        }
        var (_, _, secret) = await CreateKeyAsync(admin, "ext-control-fail", [_site.AreaA], 1000, "ReadTags", "Write");
        using var client = ApiKeyClient(secret);
        using var response = await client.PostAsJsonAsync("/api/v1/commands",
            new { tagId, value = 99.0, confirmed = true, requestId = Guid.NewGuid() });
        var body = await Json(response);
        Assert.False(body.GetProperty("success").GetBoolean(), body.ToString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("readBack").ValueKind);
        await using var runtime = await Runtime.CreateDbContextAsync();
        var successControl = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TagId == tagId && x.Action.StartsWith("控制写入") && x.Result.StartsWith("成功"))
            .AnyAsync();
        Assert.False(successControl);
    }

    [Fact]
    public async Task MalformedRestInputs_ReturnClientErrors_NotServerErrors()
    {
        var admin = await _site.ClientAsync("admin");
        var (_, _, secret) = await CreateKeyAsync(admin, "malformed", [_site.AreaA], 1000, "ReadTags", "ReadAlarms", "Write");
        using var client = ApiKeyClient(secret);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/alarms/page?limit=999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/alarms?from=2000-01-02&to=2000-01-01")).StatusCode);
        using var badJson = await client.PostAsync("/api/v1/realtime/batch",
            new StringContent("{not-json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        using var tooManyTags = await client.PostAsJsonAsync("/api/v1/realtime/batch",
            new { tagIds = Enumerable.Range(1, 501).ToArray() });
        Assert.Equal(HttpStatusCode.BadRequest, tooManyTags.StatusCode);
        using var badCommand = await client.PostAsJsonAsync("/api/v1/commands",
            new { tagId = -1, value = 1, confirmed = true, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, badCommand.StatusCode);
        using var badCursor = await client.GetAsync("/api/v1/tags/page?cursor=" + Uri.EscapeDataString("';DROP TABLE Tags;--"));
        Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
        using var problem = JsonDocument.Parse(await badCursor.Content.ReadAsStringAsync());
        Assert.Equal("invalid_cursor", problem.RootElement.GetProperty("code").GetString());
    }
}

public sealed class ExternalRestJwtDisabledTests : IClassFixture<ExternalRestJwtDisabledTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder) =>
            builder.UseSetting("External:Rest:AllowJwt", "false");
    }

    private readonly Site _site;
    public ExternalRestJwtDisabledTests(Site site) => _site = site;

    [Fact]
    public async Task JwtIsRejected_WhenAllowJwtIsFalse_WhileApiKeyStillWorks()
    {
        using var jwt = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Unauthorized, (await jwt.GetAsync("/api/v1/health")).StatusCode);
        var admin = await _site.ClientAsync("admin");
        using var createdResponse = await admin.PostAsJsonAsync("/api/external/keys",
            new { name = "jwt-off", scopes = new[] { "ReadTags" }, areaIds = new[] { _site.AreaA }, rateLimitPerMinute = 1000 });
        Assert.True(createdResponse.IsSuccessStatusCode, await createdResponse.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync());
        using var key = _site.Server.CreateClient();
        key.DefaultRequestHeaders.Add("X-Api-Key", created.RootElement.GetProperty("secret").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync("/api/v1/health")).StatusCode);
    }
}

public sealed class ExternalRestDisabledTests : IClassFixture<ExternalRestDisabledTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder) =>
            builder.UseSetting("External:Rest:Enabled", "false");
    }

    private readonly Site _site;
    public ExternalRestDisabledTests(Site site) => _site = site;

    [Fact]
    public async Task DisabledRestRoutesAndExternalOpenApi_ReturnNotFound()
    {
        using var anonymous = _site.Server.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/v1/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/openapi/external-v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/tags")).StatusCode);
    }
}

public sealed class ExternalRestLimitsSecurityTests : IClassFixture<ExternalRestLimitsSecurityTests.Site>
{
    public sealed class Site : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("External:Rest:MaxRequestBytes", "1024");
            builder.UseSetting("External:Rest:MaxResponseBytes", "2048");
            builder.UseSetting("Scada:AggregationEnabled", "false");
        }
    }

    private readonly Site _site;
    public ExternalRestLimitsSecurityTests(Site site) => _site = site;

    [Fact]
    public async Task OversizedRequestAndResponse_Return413_WhilePagedRequestSucceeds()
    {
        var admin = await _site.ClientAsync("admin");
        using var created = await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "limits", scopes = new[] { "ReadTags" }, areaIds = new[] { _site.AreaA }, rateLimitPerMinute = 1000
        });
        Assert.True(created.IsSuccessStatusCode, created.StatusCode + ": " + await created.Content.ReadAsStringAsync());
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        using var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", createdJson.RootElement.GetProperty("secret").GetString()!);

        var large = JsonSerializer.Serialize(new { tagIds = Enumerable.Range(1, 2000).ToArray() });
        Assert.True(large.Length > 1024);
        using (var declared = new HttpRequestMessage(HttpMethod.Post, "/api/v1/realtime/batch")
        {
            Content = new StringContent(large, Encoding.UTF8, "application/json")
        })
        using (var response = await client.SendAsync(declared))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("payload_too_large", problem.RootElement.GetProperty("code").GetString());
        }
        using (var chunked = new HttpRequestMessage(HttpMethod.Post, "/api/v1/realtime/batch")
        {
            Content = new ChunkedContent(Encoding.UTF8.GetBytes(large))
        })
        using (var response = await client.SendAsync(chunked))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        for (var i = 0; i < 80; i++)
        {
            var name = $"oversized-response-{i}-" + new string('x', 40);
            using var tag = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, name));
            Assert.True(tag.IsSuccessStatusCode, await tag.Content.ReadAsStringAsync());
        }
        using (var tooLarge = await client.GetAsync("/api/v1/tags"))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
            using var problem = JsonDocument.Parse(await tooLarge.Content.ReadAsStringAsync());
            Assert.Equal("output_limit_exceeded", problem.RootElement.GetProperty("code").GetString());
        }
        using var paged = await client.GetAsync("/api/v1/tags/page?limit=2");
        Assert.Equal(HttpStatusCode.OK, paged.StatusCode);
        using var page = JsonDocument.Parse(await paged.Content.ReadAsStringAsync());
        Assert.Equal(2, page.RootElement.GetProperty("items").GetArrayLength());
    }
}
