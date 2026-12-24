using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class AssetConcurrencyApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public AssetConcurrencyApiTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<ConfigDbContext> Factory() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..6];

    private async Task<int> CreateAsset(HttpClient cfg, string code)
    {
        var created = await Json(await cfg.PostAsJsonAsync("/api/assets", new
        {
            code, name = "并发测试资产-" + code, category = "泵", model = "M-100", manufacturer = "测试厂商",
            serialNumber = "SN-" + code, location = "A区", areaId = _site.AreaA, deviceId = (int?)null, status = "InService",
            commissionedTs = (long?)null, warrantyUntilTs = (long?)null, description = "", enabled = true
        }));
        return created.GetProperty("id").GetInt32();
    }

    private static async Task<int> CreatePart(HttpClient cfg, string code, double stock)
    {
        var created = await Json(await cfg.PostAsJsonAsync("/api/spare-parts", new
        {
            code, name = "并发备件-" + code, specification = "10mm", unit = "件", stock, minStock = 1,
            location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true
        }));
        return created.GetProperty("id").GetInt32();
    }

    private static async Task<int> CreateStartedOrder(HttpClient op, int assetId, string title)
    {
        var order = await Json(await op.PostAsJsonAsync("/api/work-orders", new
        {
            title, assetId, deviceId = (int?)null, areaId = (int?)null, type = "Corrective", priority = "High",
            description = "并发测试工单", assignee = "opA", reporter = "opA",
            plannedStartTs = (long?)null, plannedEndTs = (long?)null
        }));
        var id = order.GetProperty("id").GetInt32();
        await Json(await op.PostAsJsonAsync($"/api/work-orders/{id}/status", new { status = "InProgress" }));
        return id;
    }

    private static HttpRequestMessage PartRequest(int orderId, string payload, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/work-orders/{orderId}/parts")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return request;
    }

    [Fact]
    public async Task SameIdempotencyKeySubmittedHundredTimesDeductsStockOnce()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("CON-"));
        var partId = await CreatePart(cfgA, Unique("SP-"), 5);
        var orderId = await CreateStartedOrder(opA, assetId, "幂等领料一百次");
        var key = "idem-" + Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new { partId, quantity = 1.0, note = "幂等领料" });

        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = PartRequest(orderId, payload, key);
            using var response = await opA.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(),
                Replayed: response.Headers.TryGetValues("Idempotency-Replayed", out var values) && values.Contains("true"));
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = responses.Select(r => JsonDocument.Parse(r.Body).RootElement.Clone()).ToList();
        Assert.Equal(1, bodies.Count(x => !x.GetProperty("reused").GetBoolean()));
        Assert.Equal(99, bodies.Count(x => x.GetProperty("reused").GetBoolean()));
        Assert.Equal(99, responses.Count(r => r.Replayed));
        Assert.All(bodies, x => Assert.Equal(4.0, x.GetProperty("stock").GetDouble()));

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(4.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        Assert.Equal(1, await db.SparePartMovements.CountAsync(x => x.PartId == partId));
    }

    [Fact]
    public async Task SameRequestNoSubmittedHundredTimesDeductsStockOnce()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("CON-"));
        var partId = await CreatePart(cfgA, Unique("SP-"), 5);
        var orderId = await CreateStartedOrder(opA, assetId, "流水号幂等领料");
        var requestNo = "req-" + Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new { partId, quantity = 1.0, note = "流水号幂等", requestNo });

        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            using var request = PartRequest(orderId, payload);
            using var response = await opA.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = responses.Select(r => JsonDocument.Parse(r.Body).RootElement.Clone()).ToList();
        Assert.Equal(1, bodies.Count(x => !x.GetProperty("reused").GetBoolean()));
        Assert.Equal(99, bodies.Count(x => x.GetProperty("reused").GetBoolean()));

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(4.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        Assert.Equal(1, await db.SparePartMovements.CountAsync(x => x.PartId == partId));
    }

    [Fact]
    public async Task IdempotencyKeyReusedWithDifferentPayloadReturnsConflict()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("CON-"));
        var partId = await CreatePart(cfgA, Unique("SP-"), 5);
        var orderId = await CreateStartedOrder(opA, assetId, "幂等键冲突");
        var key = "idem-" + Guid.NewGuid().ToString("N");

        using (var first = PartRequest(orderId, JsonSerializer.Serialize(new { partId, quantity = 1.0 }), key))
        using (var response = await opA.SendAsync(first))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using (var second = PartRequest(orderId, JsonSerializer.Serialize(new { partId, quantity = 2.0 }), key))
        using (var response = await opA.SendAsync(second))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(4.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        Assert.Equal(1, await db.SparePartMovements.CountAsync(x => x.PartId == partId));
    }

    [Fact]
    public async Task StaleRevisionReturnsConflictForAssetWorkOrderAndSparePart()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var code = Unique("REV-");
        var assetId = await CreateAsset(cfgA, code);

        object AssetUpdate(long? revision) => new
        {
            code, name = "修订资产", category = "泵", model = "M-100", manufacturer = "测试厂商",
            serialNumber = "SN-" + code, location = "A区", areaId = _site.AreaA, deviceId = (int?)null,
            status = "InService", commissionedTs = (long?)null, warrantyUntilTs = (long?)null,
            description = "", enabled = true, revision
        };

        var first = await Json(await cfgA.PutAsJsonAsync($"/api/assets/{assetId}", AssetUpdate(1)));
        Assert.Equal(2, first.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await cfgA.PutAsJsonAsync($"/api/assets/{assetId}", AssetUpdate(1))).StatusCode);
        var second = await Json(await cfgA.PutAsJsonAsync($"/api/assets/{assetId}", AssetUpdate(2)));
        Assert.Equal(3, second.GetProperty("revision").GetInt64());

        var order = await Json(await opA.PostAsJsonAsync("/api/work-orders", new
        {
            title = "修订工单", assetId, deviceId = (int?)null, areaId = (int?)null, type = "Corrective", priority = "High",
            description = "", assignee = "opA", reporter = "opA", plannedStartTs = (long?)null, plannedEndTs = (long?)null
        }));
        var orderId = order.GetProperty("id").GetInt32();
        Assert.Equal(1, order.GetProperty("revision").GetInt64());
        object OrderUpdate(long? revision) => new
        {
            title = "修订工单-改", assetId, deviceId = (int?)null, areaId = (int?)null, type = "Corrective", priority = "High",
            description = "", assignee = "opA", reporter = "opA", plannedStartTs = (long?)null, plannedEndTs = (long?)null,
            revision
        };
        var updatedOrder = await Json(await cfgA.PutAsJsonAsync($"/api/work-orders/{orderId}", OrderUpdate(1)));
        Assert.Equal(2, updatedOrder.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await cfgA.PutAsJsonAsync($"/api/work-orders/{orderId}", OrderUpdate(1))).StatusCode);

        var partCode = Unique("SP-");
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", new
        {
            code = partCode, name = "修订备件", specification = "10mm", unit = "件", stock = 5.0, minStock = 1.0,
            location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true
        }));
        var partId = part.GetProperty("id").GetInt32();
        object PartUpdate(long? revision, double stock) => new
        {
            code = partCode, name = "修订备件", specification = "10mm", unit = "件", stock, minStock = 1.0,
            location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true,
            stockReason = "库存调整", revision
        };
        var adjusted = await Json(await cfgA.PutAsJsonAsync($"/api/spare-parts/{partId}", PartUpdate(1, 4.0)));
        Assert.Equal(2, adjusted.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await cfgA.PutAsJsonAsync($"/api/spare-parts/{partId}", PartUpdate(1, 3.0))).StatusCode);
    }

    [Fact]
    public async Task IdempotencyRecordSurvivesRestartAndDoesNotDeductTwice()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("CON-"));
        var partId = await CreatePart(cfgA, Unique("SP-"), 5);
        var orderId = await CreateStartedOrder(opA, assetId, "重启幂等");
        var key = "idem-restart-" + Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new { partId, quantity = 2.0, note = "重启前领用" });

        using (var first = PartRequest(orderId, payload, key))
        using (var response = await opA.SendAsync(first))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await _site.RestartAsync();
        opA = await _site.ClientAsync("opA");

        using (var replay = PartRequest(orderId, payload, key))
        using (var response = await opA.SendAsync(replay))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.TryGetValues("Idempotency-Replayed", out var values) && values.Contains("true"));
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("reused").GetBoolean());
            Assert.Equal(3.0, body.GetProperty("stock").GetDouble());
        }

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(3.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        Assert.Equal(1, await db.SparePartMovements.CountAsync(x => x.PartId == partId));
    }

    [Fact]
    public async Task StockChangesAreWrittenToAuditLog()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var partId = await CreatePart(cfgA, Unique("SP-"), 5);

        using (var response = await opA.PostAsJsonAsync($"/api/spare-parts/{partId}/movements", new
        {
            type = "Out", quantity = 1.0, note = "测试出库", workOrderId = (int?)null,
            requestNo = "audit-" + Guid.NewGuid().ToString("N")
        }))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var found = false;
        for (var attempt = 0; attempt < 40 && !found; attempt++)
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync();
            found = await runtime.OperationLogs.AsNoTracking().AnyAsync(x =>
                x.TargetType == "SparePart" && x.TargetId == partId.ToString() && x.Action.Contains("备件出入库"));
            if (!found) await Task.Delay(25);
        }
        Assert.True(found, "库存变化必须写入审计日志");
    }
}