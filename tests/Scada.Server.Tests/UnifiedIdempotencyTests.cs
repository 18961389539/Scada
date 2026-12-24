using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Mcp;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// 统一写操作幂等：Idempotency-Key 在控制、配方发布、批量导入等写端点复用同一持久化记录，
/// 同键 100 次只产生一次业务结果，同键不同请求体返回 409，失败请求不缓存，控制审计记录原始 CommandId。
/// </summary>
public sealed class UnifiedIdempotencyTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site = site;

    private static string U() => Guid.NewGuid().ToString("N")[..6];

    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private IDbContextFactory<ConfigDbContext> Config => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.StatusCode == HttpStatusCode.NoContent ? default : await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static HttpRequestMessage Post(string path, object? body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return request;
    }

    private static HttpRequestMessage PostRaw(string path, string? body, string? idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return request;
    }

    private async Task<int> TagAsync(HttpClient admin, string name, bool writable = true)
    {
        var created = await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, name + U(), _site.NextTagAddress())));
        var id = created.GetProperty("id").GetInt32();
        if (!writable)
        {
            await using var db = await Config.CreateDbContextAsync();
            var row = await db.Tags.SingleAsync(x => x.Id == id);
            row.Writable = false;
            await db.SaveChangesAsync();
        }
        return id;
    }

    [Fact]
    public async Task ControlCommandWithIdempotencyKeyReplaysHundredTimesAndAuditsOriginalCommandId()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "幂等控制");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 0, TagQuality.Good, ScadaTime.NowMs()));
        var key = Guid.NewGuid().ToString("D");
        var body = new { tagId = tag, value = 7.0, confirmed = true };

        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = Post("/api/commands", body, key);
            using var response = await op.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(),
                Replayed: response.Headers.TryGetValues("Idempotency-Replayed", out var values) && values.Contains("true"));
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = responses.Select(r => JsonDocument.Parse(r.Body).RootElement.Clone()).ToList();
        Assert.All(bodies, x =>
        {
            Assert.True(x.GetProperty("success").GetBoolean(), x.ToString());
            Assert.Equal(Guid.Parse(key), x.GetProperty("commandId").GetGuid());
        });
        Assert.Equal(1, responses.Count(r => !r.Replayed));
        Assert.Equal(99, responses.Count(r => r.Replayed));
        Assert.Equal(1, Collector.Count(tag));

        // 请求体 commandId 别名（无请求头）同样走统一幂等，并作为原始 CommandId 写入审计。
        var aliasTag = await TagAsync(admin, "命令号别名");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(aliasTag, 0, TagQuality.Good, ScadaTime.NowMs()));
        var aliasId = Guid.NewGuid();
        var aliasBody = new { tagId = aliasTag, value = 3.0, confirmed = true, commandId = aliasId };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = Post("/api/commands", aliasBody);
            using var response = await op.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bodyJson = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(bodyJson.GetProperty("success").GetBoolean(), bodyJson.ToString());
            Assert.Equal(aliasId, bodyJson.GetProperty("commandId").GetGuid());
        }
        Assert.Equal(1, Collector.Count(aliasTag));
        await using (var runtime = await Runtime.CreateDbContextAsync())
            Assert.True(await runtime.OperationLogs.AsNoTracking()
                .AnyAsync(x => x.TagId == aliasTag && x.CommandId == aliasId.ToString()));

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var audits = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.TagId == tag && x.Action.StartsWith("控制写入")).ToListAsync();
            var audit = Assert.Single(audits);
            Assert.Equal(key, audit.CommandId);
        }

        using (var conflict = Post("/api/commands", new { tagId = tag, value = 8.0, confirmed = true }, key))
        using (var response = await op.SendAsync(conflict))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("idempotency_key_conflict", problem.RootElement.GetProperty("code").GetString());
        }
        Assert.Equal(1, Collector.Count(tag));
    }

    [Fact]
    public async Task FailedRequestsAreNotCachedAndSameKeyCanRetryAfterConditionChanges()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");

        // 1) HTTP 400 失败不占用幂等键：同键修正请求体后可正常创建区域。
        var areaKey = "area-" + Guid.NewGuid().ToString("N");
        var areaName = "幂等区域" + U();
        using (var bad = Post("/api/areas", new { name = "" }, areaKey))
        using (var response = await admin.SendAsync(bad))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var good = Post("/api/areas", new { name = areaName }, areaKey))
        using (var response = await admin.SendAsync(good))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(areaName, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString());
        }

        // 2) 控制业务拒绝（200 success=false）同样不缓存：解除限幅后同键重试可以成功下发。
        var tag = await TagAsync(admin, "失败不缓存");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 0, TagQuality.Good, ScadaTime.NowMs()));
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", new
        {
            requireConfirm = false, requireFreshReference = false, dualApproval = false, approvalTimeoutSec = 300,
            permitExpression = (string?)null, permitMessage = (string?)null, limitMin = 0.0, limitMax = 10.0,
            maxStep = (double?)null, feedbackExpression = (string?)null, feedbackTimeoutMs = 10000
        }));
        var key = "control-" + Guid.NewGuid().ToString("N");
        var body = new { tagId = tag, value = 20.0, confirmed = true };
        JsonElement refusal;
        using (var request = Post("/api/commands", body, key))
        using (var response = await op.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            refusal = await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.False(refusal.GetProperty("success").GetBoolean());
        Assert.Equal(0, Collector.Count(tag));

        await Ok(await admin.DeleteAsync($"/api/control/points/{tag}"));
        JsonElement accepted;
        using (var request = Post("/api/commands", body, key))
        using (var response = await op.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            accepted = await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.True(accepted.GetProperty("success").GetBoolean(), accepted.ToString());
        Assert.Equal(1, Collector.Count(tag));
    }

    [Fact]
    public async Task RecipePublishReplaysHundredTimesRejectsDifferentBodyAndPersistsReplayRecord()
    {
        var admin = await _site.ClientAsync("admin");
        var tag = await TagAsync(admin, "配方温度");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 1, TagQuality.Good, ScadaTime.NowMs()));
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "幂等模板" + U(), areaId = _site.AreaA, description = (string?)null, dualApproval = false,
            parameters = new[] { new { key = "temp", name = "温度", tagId = tag, unit = "℃", min = 0.0, max = 200.0 } }
        }));
        var templateId = template.GetProperty("id").GetInt32();
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId, name = "幂等配方" + U(), description = (string?)null,
            values = new[] { new { key = "temp", value = 50.0 } }, note = "初版"
        }));
        var recipeId = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        var key = "publish-" + Guid.NewGuid().ToString("N");

        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = Post($"/api/recipes/{recipeId}/versions/1/publish", null, key);
            using var response = await admin.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.All(responses, r =>
        {
            using var doc = JsonDocument.Parse(r.Body);
            Assert.Equal(1, doc.RootElement.GetProperty("publishedVersion").GetInt32());
            Assert.Equal("Published", doc.RootElement.GetProperty("versionStatus").GetString());
        });

        using (var conflict = PostRaw($"/api/recipes/{recipeId}/versions/1/publish", "{\"different\":true}", key))
        using (var response = await admin.SendAsync(conflict))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var db = await Config.CreateDbContextAsync();
        Assert.Equal(1, await db.RecipeVersions.CountAsync(x => x.RecipeId == recipeId && x.Status == RecipeVersionStatus.Published));
        var record = await db.IdempotencyRecords.AsNoTracking()
            .SingleAsync(x => x.Key == key && x.Scope.EndsWith($":POST:/api/recipes/{recipeId}/versions/1/publish"));
        Assert.Equal(200, record.StatusCode);
        Assert.Contains("\"publishedVersion\":1", record.Body);
    }

    [Fact]
    public async Task BatchTagImportWritesOnceRejectsConflict()
    {
        var admin = await _site.ClientAsync("admin");
        var names = new[] { "批量幂等-" + U(), "批量幂等-" + U() };
        var address = _site.NextTagAddress();
        var body = new
        {
            deviceId = _site.DeviceA,
            tags = names.Select((name, i) => new
            {
                name, area = "HoldingRegister", address = address + i * 4, dataType = "Float",
                scale = 1.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
            }).ToArray()
        };
        var key = "batch-" + Guid.NewGuid().ToString("N");
        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = Post("/api/tags/batch", body, key);
            using var response = await admin.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.All(responses, r => Assert.Equal(2, JsonDocument.Parse(r.Body).RootElement.GetProperty("created").GetInt32()));

        using (var conflict = Post("/api/tags/batch", new { deviceId = _site.DeviceA, tags = Array.Empty<object>() }, key))
        using (var response = await admin.SendAsync(conflict))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using (var db = await Config.CreateDbContextAsync())
            Assert.Equal(2, await db.Tags.CountAsync(x => names.Contains(x.Name)));
    }

    [Fact]
    public async Task MultipartImportWithDifferentBoundariesReplaysFirstResult()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "Excel导入-" + U();
        Device device;
        await using (var lookup = await Config.CreateDbContextAsync())
            device = await lookup.Devices.AsNoTracking().SingleAsync(x => x.Id == _site.DeviceA);
        var tag = new Tag
        {
            DeviceId = _site.DeviceA, Name = name, Area = TagArea.HoldingRegister, Address = _site.NextTagAddress(),
            DataType = TagDataType.Float, Scale = 1.0, Offset = 0.0, Writable = true, ArchiveMode = ArchiveMode.None
        };
        var bytes = new TagExcelService().Export([device], [tag]);
        var key = "import-" + Guid.NewGuid().ToString("N");

        async Task<(HttpStatusCode Status, string Body)> SendAsync()
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            form.Add(file, "file", "tags.xlsx");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tags/import") { Content = form };
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            using var response = await admin.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var first = await SendAsync();
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var second = await SendAsync();
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(first.Body, second.Body);
        using var body = JsonDocument.Parse(first.Body);
        Assert.Equal(1, body.RootElement.GetProperty("created").GetInt32());

        await using var db = await Config.CreateDbContextAsync();
        Assert.Equal(1, await db.Tags.CountAsync(x => x.Name == name));
    }

    [Fact]
    public async Task ProjectSnapshotWithIdempotencyKeyReplaysAndRejectsConflict()
    {
        var admin = await _site.ClientAsync("admin");
        var note = "工程幂等快照-" + U();
        var key = "project-" + Guid.NewGuid().ToString("N");
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var request = Post("/api/project/versions", new { note, reason = "幂等验证" }, key);
            using var response = await admin.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var ids = responses.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("id").GetInt32()).Distinct().ToList();
        Assert.Single(ids);

        using (var conflict = Post("/api/project/versions", new { note = note + "-改", reason = "幂等验证" }, key))
        using (var response = await admin.SendAsync(conflict))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var db = await Config.CreateDbContextAsync();
        Assert.Equal(1, await db.ConfigVersions.CountAsync(x => x.Note == note));
    }

    [Fact]
    public async Task JogReleaseWithIdempotencyKeyReleasesOnceAndReplaysFirstResponse()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var tag = await TagAsync(admin, "点动释放");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 0, TagQuality.Good, ScadaTime.NowMs()));
        var screenName = "点动画面" + U();
        var screen = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = screenName }));
        var screenId = screen.GetProperty("id").GetInt32();
        var document = new
        {
            schemaVersion = 1, width = 800, height = 600, background = "#101b2d",
            nodes = new object[]
            {
                new
                {
                    id = "jog1", type = "jog", x = 10, y = 10, width = 120, height = 48,
                    releaseValue = 0.0, maxHoldMs = 5000, pulseMs = 500,
                    action = new { type = "command", tagId = tag, value = 1.0 }
                }
            }
        };
        var saved = await Ok(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name = screenName, document, revision = 1 }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision = saved.GetProperty("revision").GetInt32() }));
        var publishedRevision = published.GetProperty("publishedRevision").GetInt32();

        var pressId = Guid.NewGuid();
        JsonElement pressed;
        using (var press = Post($"/api/screens/{screenId}/actions/jog1",
            new { publishedRevision, requestId = pressId, confirmed = true, phase = "press" }))
        using (var response = await op.SendAsync(press))
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            pressed = await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.True(pressed.GetProperty("success").GetBoolean(), pressed.ToString());
        Assert.Equal(1, Collector.Count(tag));

        var releaseKey = "jog-release-" + Guid.NewGuid().ToString("N");
        var releaseBody = new { publishedRevision, requestId = pressId, confirmed = true, phase = "release" };
        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = Post($"/api/screens/{screenId}/actions/jog1", releaseBody, releaseKey);
            using var response = await op.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(responses.Select(r => r.Body).Distinct());
        var released = JsonDocument.Parse(responses[0].Body).RootElement;
        Assert.True(released.GetProperty("success").GetBoolean(), released.ToString());
        Assert.Equal("Released", released.GetProperty("status").GetString());
        Assert.Equal(1, Collector.Writes.Count(x => x.TagId == tag && x.Value == 0));

        using (var conflict = Post($"/api/screens/{screenId}/actions/jog1",
            new { publishedRevision, requestId = Guid.NewGuid(), confirmed = true, phase = "release" }, releaseKey))
        using (var response = await op.SendAsync(conflict))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var runtime = await Runtime.CreateDbContextAsync();
        Assert.True(await runtime.OperationLogs.AsNoTracking()
            .AnyAsync(x => x.TagId == tag && x.CommandId == pressId.ToString()));
    }

    [Fact]
    public async Task ExternalRestGatewayCommandAcceptsIdempotencyKeyWithoutBodyRequestId()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await Ok(await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "idem-" + U(), scopes = new[] { "Write" }, areaIds = new[] { _site.AreaA },
            rateLimitPerMinute = 1000, notes = "统一幂等"
        }));
        var secret = created.GetProperty("secret").GetString()!;
        using var ext = _site.Server.CreateClient();
        ext.DefaultRequestHeaders.Add("X-Api-Key", secret);
        var tag = await TagAsync(admin, "外部命令幂等");
        _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tag, 0, TagQuality.Good, ScadaTime.NowMs()));
        var key = "gateway-cmd-" + Guid.NewGuid().ToString("N");
        var body = new { tagId = tag, value = 5.0, confirmed = true };

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var request = Post("/api/v1/commands", body, key);
            using var response = await ext.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = responses.Select(r => JsonDocument.Parse(r.Body).RootElement.Clone()).ToList();
        Assert.All(bodies, b => Assert.True(b.GetProperty("success").GetBoolean(), b.ToString()));
        Assert.Single(bodies.Select(b => b.GetProperty("commandId").GetGuid()).Distinct());
        Assert.Equal(1, Collector.Count(tag));

        using (var conflict = Post("/api/v1/commands", new { tagId = tag, value = 6.0, confirmed = true }, key))
        using (var response = await ext.SendAsync(conflict))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, Collector.Count(tag));
    }
}

/// <summary>重启后仍能重放首次结果：幂等记录持久化在配置库，不依赖进程内缓存。</summary>
public sealed class UnifiedIdempotencyRestartTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site = site;

    private static HttpRequestMessage Post(object body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/tags") { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return request;
    }

    [Fact]
    public async Task CompletedWriteIsReplayedAfterRestartAndRejectsDifferentBody()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "重启幂等-" + Guid.NewGuid().ToString("N")[..8];
        var body = _site.TagBody(_site.DeviceA, name, _site.NextTagAddress());
        var key = "restart-" + Guid.NewGuid().ToString("N");

        using var firstRequest = Post(body, key);
        using var firstResponse = await admin.SendAsync(firstRequest);
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        var firstBody = await firstResponse.Content.ReadAsStringAsync();
        var tagId = JsonDocument.Parse(firstBody).RootElement.GetProperty("id").GetInt32();

        await _site.RestartAsync();
        admin = await _site.ClientAsync("admin");

        using var replayRequest = Post(body, key);
        using var replayResponse = await admin.SendAsync(replayRequest);
        Assert.Equal(HttpStatusCode.Created, replayResponse.StatusCode);
        Assert.True(replayResponse.Headers.TryGetValues("Idempotency-Replayed", out var values) && values.Contains("true"));
        Assert.Equal(firstBody, await replayResponse.Content.ReadAsStringAsync());

        using var conflict = Post(_site.TagBody(_site.DeviceA, name + "-改", _site.NextTagAddress()), key);
        using var conflictResponse = await admin.SendAsync(conflict);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Tags.CountAsync(x => x.Name == name));
        Assert.Equal(tagId, (await db.Tags.AsNoTracking().SingleAsync(x => x.Name == name)).Id);
    }
}

/// <summary>两个服务实例共享同一份数据库时，同一幂等键并发请求只写入一次，另一实例等待后重放结果。</summary>
public sealed class UnifiedIdempotencyMultiInstanceTests
{
    private static WebApplicationFactory<Program> CreateFactory(string root) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
            b.UseSetting("Scada:RuntimeDbPath", Path.Combine(root, "runtime.db"));
            b.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
            b.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
            b.UseSetting("Scada:DiagnosticsRoot", Path.Combine(root, "diag"));
            b.UseSetting("Scada:ReportsRoot", Path.Combine(root, "reports"));
            b.UseSetting("Scada:ReportSchedulerEnabled", "false");
            b.UseSetting("Scada:SeedDemoData", "false");
            b.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            b.UseSetting("Scada:FullBackupIntervalHours", "0");
            b.UseSetting("Scada:ReadRequestTimeoutSeconds", "120");
            b.UseSetting("Jwt:Key", "multi-instance-idempotency-signing-key-0123456789");
        });

    [Fact]
    public async Task TwoInstancesWithSameKeyWriteOnceAndBothReceiveFirstResult()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-idem-multi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factoryA = CreateFactory(root);
        WebApplicationFactory<Program>? factoryB = null;
        try
        {
            await TestDatabaseTemplate.CopyToAsync(root);
            _ = factoryA.Server;
            factoryB = CreateFactory(root);
            _ = factoryB.Server;

            var adminA = factoryA.CreateClient();
            var adminB = factoryB.CreateClient();
            async Task AuthorizeAsync(HttpClient client)
            {
                using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }
            await AuthorizeAsync(adminA);
            await AuthorizeAsync(adminB);

            var area = await adminA.PostAsJsonAsync("/api/areas", new { name = "多实例区域" + Guid.NewGuid().ToString("N")[..6] });
            var areaId = (await area.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
            var device = await adminA.PostAsJsonAsync("/api/devices", new
            {
                name = "多实例设备", protocol = "ModbusTcp", host = "127.0.0.1", port = 1502, stationNumber = 1,
                byteOrder = "ABCD", pollIntervalMs = 1000, timeoutMs = 500, enabled = false, areaId
            });
            var deviceId = (await device.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

            var names = new[] { "多实例点-" + Guid.NewGuid().ToString("N")[..6] };
            var payload = new
            {
                deviceId,
                tags = names.Select((name, i) => new
                {
                    name, area = "HoldingRegister", address = 1000 + i * 4, dataType = "Float",
                    scale = 1.0, offset = 0.0, writable = true, archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
                }).ToArray()
            };
            var key = "multi-" + Guid.NewGuid().ToString("N");

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client)
            {
                var json = JsonSerializer.Serialize(payload);
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tags/batch")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                await gate.Task;
                using var response = await client.SendAsync(request);
                return (response.StatusCode, await response.Content.ReadAsStringAsync());
            }

            var first = SendAsync(adminA);
            var second = SendAsync(adminB);
            gate.SetResult();
            var results = await Task.WhenAll(first, second);

            Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
            Assert.Equal(results[0].Body, results[1].Body);
            using var body = JsonDocument.Parse(results[0].Body);
            Assert.Equal(1, body.RootElement.GetProperty("created").GetInt32());

            var factory = factoryA.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(1, await db.Tags.CountAsync(x => x.Name == names[0]));
            var record = await db.IdempotencyRecords.AsNoTracking().SingleAsync(x => x.Key == key);
            Assert.Equal(200, record.StatusCode);

            var jobKey = "multi-diag-" + Guid.NewGuid().ToString("N");
            async Task<(HttpStatusCode Status, string Body)> SubmitJobAsync(HttpClient client)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/diagnosis/jobs")
                {
                    Content = JsonContent.Create(new { kind = "downtime" })
                };
                request.Headers.TryAddWithoutValidation("Idempotency-Key", jobKey);
                using var response = await client.SendAsync(request);
                return (response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            var jobResults = await Task.WhenAll(SubmitJobAsync(adminA), SubmitJobAsync(adminB));
            Assert.All(jobResults, r => Assert.Equal(HttpStatusCode.Accepted, r.Status));
            var jobIds = jobResults.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("jobId").GetString()).Distinct().ToList();
            Assert.Single(jobIds);
            Assert.Single(Directory.GetFiles(Path.Combine(root, "ai-diagnosis", "jobs"), jobIds[0] + ".json"));
        }
        finally
        {
            await factoryA.DisposeAsync();
            if (factoryB is not null) await factoryB.DisposeAsync();
            await TestSqlite.TryDeleteDirectoryAsync(root);
        }
    }
}

/// <summary>MCP 写工具 requestId：参数指纹落库，重启后同键不同参数必须拒绝而不能重放旧结果。</summary>
public sealed class McpIdempotencyFingerprintTests
{
    [Fact]
    public async Task FingerprintIsPersistedAcrossRestartAndRejectsDifferentArguments()
    {
        await using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var requestId = Guid.NewGuid();
        var runs = 0;

        var beforeRestart = new McpIdempotency(factory);
        var first = await beforeRestart.RunAsync("create_area", requestId, "fingerprint-A", default, () =>
        {
            Interlocked.Increment(ref runs);
            return Task.FromResult("area-1");
        });
        Assert.Equal("area-1", first);
        Assert.Equal(1, runs);

        var afterRestart = new McpIdempotency(factory);
        var replay = await afterRestart.RunAsync("create_area", requestId, "fingerprint-A", default, () =>
        {
            Interlocked.Increment(ref runs);
            return Task.FromResult("should-not-run");
        });
        Assert.Equal("area-1", replay);
        Assert.Equal(1, runs);

        var error = await Assert.ThrowsAsync<McpToolException>(() =>
            afterRestart.RunAsync("create_area", requestId, "fingerprint-B", default, () =>
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult("other");
            }));
        Assert.Equal(McpErrorCodes.InvalidArgument, error.Code);
        Assert.Equal(1, runs);
    }
}
