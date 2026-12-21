using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class AssetApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public AssetApiTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<ConfigDbContext> Factory() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..6];

    private static object AssetBody(string code, int areaId) => new
    {
        code, name = "测试资产-" + code, category = "泵", model = "M-100", manufacturer = "测试厂商",
        serialNumber = "SN-" + code, location = "A区", areaId, deviceId = (int?)null, status = "InService",
        commissionedTs = (long?)null, warrantyUntilTs = (long?)null, description = "", enabled = true
    };

    private static async Task<int> CreateAsset(HttpClient client, string code, int areaId)
    {
        var created = await Json(await client.PostAsJsonAsync("/api/assets", AssetBody(code, areaId)));
        return created.GetProperty("id").GetInt32();
    }

    private static object WorkOrderBody(string title, int? areaId, int? assetId, long? plannedEndTs = null) => new
    {
        title, assetId, deviceId = (int?)null, areaId, type = "Corrective", priority = "High",
        description = "测试工单", assignee = "opA", reporter = "opA",
        plannedStartTs = (long?)null, plannedEndTs
    };

    private static object PartBody(string code, double stock, double minStock) => new
    {
        code, name = "备件-" + code, specification = "10mm", unit = "件", stock, minStock,
        location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true
    };

    [Fact]
    public async Task AssetAndWorkOrderPermissionsFollowArea()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var admin = await _site.ClientAsync("admin");

        // 资产主数据需要区域内 Configure；Control 不能替代。
        var codeA = Unique("AST-A-");
        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/assets", AssetBody(codeA, _site.AreaA))).StatusCode);
        var assetA = await CreateAsset(cfgA, codeA, _site.AreaA);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PostAsJsonAsync("/api/assets", AssetBody(Unique("AST-B-"), _site.AreaB))).StatusCode);
        var codeB = Unique("AST-B-");
        var assetB = await CreateAsset(admin, codeB, _site.AreaB);

        var listOp = await Json(await opA.GetAsync("/api/assets"));
        Assert.Contains(listOp.EnumerateArray(), x => x.GetProperty("id").GetInt32() == assetA);
        Assert.DoesNotContain(listOp.EnumerateArray(), x => x.GetProperty("id").GetInt32() == assetB);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PutAsJsonAsync($"/api/assets/{assetB}", AssetBody(codeB, _site.AreaB))).StatusCode);

        // 工单创建需要区域内 Control；Configure 单独不能建单。
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("配置员不能建单", null, assetA))).StatusCode);
        var orderA = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("A区维修", null, assetA)));
        var orderAId = orderA.GetProperty("id").GetInt32();
        Assert.Equal(_site.AreaA, orderA.GetProperty("areaId").GetInt32());
        Assert.StartsWith("WO-", orderA.GetProperty("number").GetString());
        Assert.Equal("Open", orderA.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("越权B区", _site.AreaB, null))).StatusCode);
        var orderB = await Json(await admin.PostAsJsonAsync("/api/work-orders", WorkOrderBody("B区维修", _site.AreaB, null)));
        var orderBId = orderB.GetProperty("id").GetInt32();

        var opOrders = await Json(await opA.GetAsync("/api/work-orders"));
        Assert.Contains(opOrders.EnumerateArray(), x => x.GetProperty("id").GetInt32() == orderAId);
        Assert.DoesNotContain(opOrders.EnumerateArray(), x => x.GetProperty("id").GetInt32() == orderBId);
        var cfgOrders = await Json(await cfgA.GetAsync("/api/work-orders"));
        Assert.DoesNotContain(cfgOrders.EnumerateArray(), x => x.GetProperty("id").GetInt32() == orderBId);
    }

    [Fact]
    public async Task WorkOrderLifecycleIssuesPartsAndSyncsAssetStatus()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetCode = Unique("AST-");
        var assetId = await CreateAsset(cfgA, assetCode, _site.AreaA);

        var partCode = Unique("SP-");
        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/spare-parts", PartBody(partCode, 10, 2))).StatusCode);
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(partCode, 10, 2)));
        var partId = part.GetProperty("id").GetInt32();

        var order = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("更换密封", null, assetId)));
        var orderId = order.GetProperty("id").GetInt32();

        var started = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "InProgress" }));
        Assert.Equal("InProgress", started.GetProperty("status").GetString());
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.Maintenance, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);

        var issued = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/parts", new { partId, quantity = 2.0, note = "更换密封" }));
        Assert.Equal(8.0, issued.GetProperty("stock").GetDouble());
        var movements = await Json(await opA.GetAsync($"/api/work-orders/{orderId}/parts"));
        var single = Assert.Single(movements.EnumerateArray().ToArray());
        Assert.Equal("Out", single.GetProperty("type").GetString());
        Assert.Equal(2.0, single.GetProperty("quantity").GetDouble());
        Assert.Equal(8.0, single.GetProperty("balanceAfter").GetDouble());

        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/parts", new { partId, quantity = 9.0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "Completed" })).StatusCode);
        var completed = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new
        {
            status = "Completed", resolution = "已更换密封并试运行", downtimeMinutes = 35, restoreStatus = "InService"
        }));
        Assert.Equal("Completed", completed.GetProperty("status").GetString());
        Assert.Equal(35, completed.GetProperty("downtimeMinutes").GetInt32());
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.InService, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);

        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/parts", new { partId, quantity = 1.0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PutAsJsonAsync($"/api/work-orders/{orderId}", WorkOrderBody("完成后修改", null, assetId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.DeleteAsync($"/api/work-orders/{orderId}")).StatusCode);

        var cancellable = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("待取消", null, assetId)));
        var cancellableId = cancellable.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/work-orders/{cancellableId}/status", new { status = "Cancelled" })).StatusCode);
        var cancelled = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{cancellableId}/status", new { status = "Cancelled", resolution = "计划变更，不再施工" }));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal("计划变更，不再施工", cancelled.GetProperty("resolution").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await cfgA.DeleteAsync($"/api/work-orders/{cancellableId}")).StatusCode);

        // 库存流水：入库、盘点调整和出库数量校验；有流水的备件不能删除。
        var inbound = await Json(await opA.PostAsJsonAsync($"/api/spare-parts/{partId}/movements", new { type = "In", quantity = 3.0, note = "采购入库" }));
        Assert.Equal(11.0, inbound.GetProperty("stock").GetDouble());
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/spare-parts/{partId}/movements", new { type = "Out", quantity = 20.0 })).StatusCode);
        var adjusted = await Json(await opA.PostAsJsonAsync($"/api/spare-parts/{partId}/movements", new { type = "Adjust", quantity = 4.0, note = "月度盘点" }));
        Assert.Equal(4.0, adjusted.GetProperty("stock").GetDouble());
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/spare-parts/{partId}/movements", new { type = "In", quantity = 0.0 })).StatusCode);
        var history = await Json(await opA.GetAsync($"/api/spare-parts/{partId}/movements"));
        Assert.Equal(3, history.GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.DeleteAsync($"/api/spare-parts/{partId}")).StatusCode);

        var removable = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-NEW-"), 1, 0)));
        var removableId = removable.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.NoContent, (await cfgA.DeleteAsync($"/api/spare-parts/{removableId}")).StatusCode);
    }

    [Fact]
    public async Task SparePartPutRequiresReasonAndWritesAdjustmentWhenStockChanges()
    {
        var cfgA = await _site.ClientAsync("cfgA");
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-ADJ-"), 10, 2)));
        var partId = part.GetProperty("id").GetInt32();
        var body = PartBody(part.GetProperty("code").GetString()!, 7, 2);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PutAsJsonAsync($"/api/spare-parts/{partId}", body)).StatusCode);
        var updated = await Json(await cfgA.PutAsJsonAsync($"/api/spare-parts/{partId}", new
        {
            code = part.GetProperty("code").GetString(), name = part.GetProperty("name").GetString(),
            specification = "10mm", unit = "件", stock = 7.0, minStock = 2.0,
            location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true,
            stockReason = "月度盘点纠错"
        }));
        Assert.Equal(7.0, updated.GetProperty("stock").GetDouble());
        var history = await Json(await cfgA.GetAsync($"/api/spare-parts/{partId}/movements"));
        var adjust = Assert.Single(history.EnumerateArray().ToArray());
        Assert.Equal("Adjust", adjust.GetProperty("type").GetString());
        Assert.Equal(7.0, adjust.GetProperty("quantity").GetDouble());
        Assert.Equal(7.0, adjust.GetProperty("balanceAfter").GetDouble());
        Assert.Equal("月度盘点纠错", adjust.GetProperty("note").GetString());
        var renamed = await Json(await cfgA.PutAsJsonAsync($"/api/spare-parts/{partId}", new
        {
            code = part.GetProperty("code").GetString(), name = "仅改名称",
            specification = "10mm", unit = "件", stock = 7.0, minStock = 2.0,
            location = "备件库", supplier = "测试供应商", unitPrice = 12.5, description = "", enabled = true
        }));
        Assert.Equal("仅改名称", renamed.GetProperty("name").GetString());
        Assert.Equal(7.0, renamed.GetProperty("stock").GetDouble());
        var after = await Json(await cfgA.GetAsync($"/api/spare-parts/{partId}/movements"));
        Assert.Equal(1, after.GetArrayLength());
    }


    [Fact]
    public async Task WorkOrderHoldAndAssetRetirementRequireReason()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var code = Unique("AST-R-");
        var assetId = await CreateAsset(cfgA, code, _site.AreaA);
        var order = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("待挂起", null, assetId)));
        var orderId = order.GetProperty("id").GetInt32();
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "InProgress" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "OnHold" })).StatusCode);
        var held = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "OnHold", resolution = "等待备件到货" }));
        Assert.Equal("OnHold", held.GetProperty("status").GetString());
        Assert.Equal("等待备件到货", held.GetProperty("resolution").GetString());
        var resumed = await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "InProgress" }));
        Assert.Equal("InProgress", resumed.GetProperty("status").GetString());

        async Task<HttpResponseMessage> Put(string status, string? reason)
        {
            return await cfgA.PutAsJsonAsync($"/api/assets/{assetId}", new
            {
                code,
                name = "测试资产-" + code,
                category = "泵",
                model = "M-100",
                manufacturer = "测试厂商",
                serialNumber = "SN-" + code,
                location = "A区",
                areaId = _site.AreaA,
                deviceId = (int?)null,
                status,
                commissionedTs = (long?)null,
                warrantyUntilTs = (long?)null,
                description = "",
                enabled = true,
                statusReason = reason
            });
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Put("Retired", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put("Retired", "  ")).StatusCode);
        var retired = await Json(await Put("Retired", "设备到寿，安排报废"));
        Assert.Equal("Retired", retired.GetProperty("status").GetString());
        // already retired: further edits do not require a reason
        Assert.True((await Put("Retired", null)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task CreatingRetiredAssetRequiresReasonAndWritesAudit()
    {
        var cfgA = await _site.ClientAsync("cfgA");
        object Body(string code, string? reason) => new
        {
            code,
            name = "测试资产-" + code,
            category = "泵",
            model = "M-100",
            manufacturer = "测试厂商",
            serialNumber = "SN-" + code,
            location = "A区",
            areaId = _site.AreaA,
            deviceId = (int?)null,
            status = "Retired",
            commissionedTs = (long?)null,
            warrantyUntilTs = (long?)null,
            description = "",
            enabled = true,
            statusReason = reason
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PostAsJsonAsync("/api/assets", Body(Unique("AST-CR-"), null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PostAsJsonAsync("/api/assets", Body(Unique("AST-CR-"), "  "))).StatusCode);
        var code = Unique("AST-CR-");
        var created = await Json(await cfgA.PostAsJsonAsync("/api/assets", Body(code, "新建即报废，归档处理")));
        Assert.Equal("Retired", created.GetProperty("status").GetString());
        var id = created.GetProperty("id").GetInt32();
        await using var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
        var logs = await runtime.OperationLogs.AsNoTracking().Where(x => x.TargetType == "Asset" && x.TargetId == id.ToString()).ToListAsync();
        // 报废是业务事件：只留专门文案，不能再有自动的「创建资产」凑成两行。
        Assert.Single(logs);
        Assert.Contains(logs, x => x.Action.Contains("资产报废") && x.Action.Contains("新建即报废，归档处理"));
    }

    [Fact]
    public async Task HoldAndUnspecifiedCompletionDoNotRestoreAsset()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("AST-H-"), _site.AreaA);

        var order = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("等待备件", null, assetId)));
        var orderId = order.GetProperty("id").GetInt32();
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new { status = "InProgress" }));
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.Maintenance, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);

        // 挂起（等备件）不代表设备修好了：不得自动复役。
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status",
            new { status = "OnHold", resolution = "等待备件到货" }));
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.Maintenance, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);

        // 完工未显式选择目标状态，同样保留现状。
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status",
            new { status = "Completed", resolution = "备件到货后完成" }));
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.Maintenance, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);

        // 明确选择「恢复备用」才复役。
        var second = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("恢复备用", null, assetId)));
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{second.GetProperty("id").GetInt32()}/status",
            new { status = "Completed", resolution = "检修完成", restoreStatus = "Standby" }));
        await using (var db = await Factory().CreateDbContextAsync())
            Assert.Equal(AssetStatus.Standby, (await db.Assets.AsNoTracking().SingleAsync(x => x.Id == assetId)).Status);
    }

    [Fact]
    public async Task OverdueFilterRunsBeforePagingAndSortsByAge()
    {
        var opA = await _site.ClientAsync("opA");
        var admin = await _site.ClientAsync("admin");
        var assetId = await CreateAsset(admin, Unique("AST-O-"), _site.AreaA);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var day = 86_400_000L;
        var oldest = await Json(await admin.PostAsJsonAsync("/api/work-orders",
            WorkOrderBody("最旧的逾期工单", null, assetId, now - 3 * day)));
        await admin.PostAsJsonAsync("/api/work-orders",
            WorkOrderBody("较新的逾期工单", null, assetId, now - day));
        await admin.PostAsJsonAsync("/api/work-orders",
            WorkOrderBody("未到期工单", null, assetId, now + day));
        var closed = await Json(await admin.PostAsJsonAsync("/api/work-orders",
            WorkOrderBody("已完成的历史逾期工单", null, assetId, now - 10 * day)));
        await admin.PostAsJsonAsync($"/api/work-orders/{closed.GetProperty("id").GetInt32()}/status",
            new { status = "Completed", resolution = "历史完成" });

        // 先筛逾期再取一条：拿到的必须是超期最久的旧单，而不是最近创建的。
        var rows = await Json(await opA.GetAsync("/api/work-orders?overdue=true&take=1"));
        Assert.Equal(oldest.GetProperty("id").GetInt32(),
            Assert.Single(rows.EnumerateArray()).GetProperty("id").GetInt32());

        // 关键词与逾期共同下推，旧单同样不会被最近 500 条截断。
        var searched = await Json(await opA.GetAsync("/api/work-orders?overdue=true&take=1&search=" + Uri.EscapeDataString("最旧的")));
        Assert.Equal(oldest.GetProperty("id").GetInt32(),
            Assert.Single(searched.EnumerateArray()).GetProperty("id").GetInt32());

        var noClosed = await Json(await opA.GetAsync("/api/work-orders?overdue=true&search=" + Uri.EscapeDataString("历史逾期")));
        Assert.Empty(noClosed.EnumerateArray());
    }

    [Fact]
    public async Task SamePartRequestNoSubmittedConcurrentlyDeductsStockOnlyOnce()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("AST-C-"), _site.AreaA);
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-C-"), 10, 1)));
        var partId = part.GetProperty("id").GetInt32();
        var order = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("并发领料", null, assetId)));
        var orderId = order.GetProperty("id").GetInt32();
        var requestNo = Unique("REQ-");

        var tasks = Enumerable.Range(0, 2).Select(_ => opA.PostAsJsonAsync($"/api/work-orders/{orderId}/parts",
            new { partId, quantity = 2.0, note = "并发重复提交", requestNo })).ToArray();
        var responses = await Task.WhenAll(tasks);
        foreach (var response in responses)
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.All(bodies, body => Assert.Equal(8.0, body.GetProperty("stock").GetDouble()));
        Assert.All(bodies, body => Assert.Equal(requestNo, body.GetProperty("requestNo").GetString()));
        Assert.Single(bodies, body => body.GetProperty("reused").GetBoolean());
        Assert.Single(bodies, body => !body.GetProperty("reused").GetBoolean());

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(8.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        var movements = await db.SparePartMovements.AsNoTracking().Where(x => x.WorkOrderId == orderId && x.RequestNo == requestNo).ToListAsync();
        Assert.Single(movements);
        Assert.Equal(2.0, movements[0].Quantity);
        Assert.Equal(8.0, movements[0].BalanceAfter);
    }

    [Fact]
    public async Task TwoWorkOrdersCompetingForLastStockOnlyOneSucceeds()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("AST-L-"), _site.AreaA);
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-L-"), 1, 0)));
        var partId = part.GetProperty("id").GetInt32();
        var orderA = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("争用库存A", null, assetId)));
        var orderB = await Json(await opA.PostAsJsonAsync("/api/work-orders", WorkOrderBody("争用库存B", null, assetId)));
        var orderAId = orderA.GetProperty("id").GetInt32();
        var orderBId = orderB.GetProperty("id").GetInt32();

        var tasks = new[]
        {
            opA.PostAsJsonAsync($"/api/work-orders/{orderAId}/parts", new { partId, quantity = 1.0, note = "最后一件A", requestNo = Unique("REQ-A-") }),
            opA.PostAsJsonAsync($"/api/work-orders/{orderBId}/parts", new { partId, quantity = 1.0, note = "最后一件B", requestNo = Unique("REQ-B-") })
        };
        var responses = await Task.WhenAll(tasks);
        Assert.Equal(1, responses.Count(response => response.IsSuccessStatusCode));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.BadRequest));

        await using var db = await Factory().CreateDbContextAsync();
        Assert.Equal(0.0, (await db.SpareParts.AsNoTracking().SingleAsync(x => x.Id == partId)).Stock);
        var movements = await db.SparePartMovements.AsNoTracking()
            .Where(x => x.PartId == partId && (x.WorkOrderId == orderAId || x.WorkOrderId == orderBId)).ToListAsync();
        var single = Assert.Single(movements);
        Assert.Equal(1.0, single.Quantity);
        Assert.Equal(0.0, single.BalanceAfter);
    }

    [Fact]
    public async Task AlarmCandidatesMergeByDeviceAndFaultCodeAndConvertOnce()
    {
        var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int alarmA1, alarmA2, alarmB;
        await using (var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            var a1 = new AlarmEvent { DeviceId = _site.DeviceA, Level = AlarmLevel.Warning, StartTs = now - 2000, Message = "泵振动高 1" };
            var a2 = new AlarmEvent { DeviceId = _site.DeviceA, Level = AlarmLevel.Critical, StartTs = now - 1000, Message = "泵振动高 2" };
            var b1 = new AlarmEvent { DeviceId = _site.DeviceB, Level = AlarmLevel.Warning, StartTs = now, Message = "另一台泵振动高" };
            runtime.AlarmEvents.AddRange(a1, a2, b1);
            await runtime.SaveChangesAsync();
            alarmA1 = a1.Id; alarmA2 = a2.Id; alarmB = b1.Id;
        }

        var first = await Json(await admin.PostAsJsonAsync("/api/work-orders/candidates", new
        {
            alarmEventIds = new[] { alarmA1 }, faultCode = "PUMP-VIB", title = "泵振动异常"
        }));
        Assert.Equal(1, first.GetProperty("created").GetInt32());
        Assert.Equal(0, first.GetProperty("merged").GetInt32());
        var candidate = Assert.Single(first.GetProperty("items").EnumerateArray());
        var candidateId = candidate.GetProperty("id").GetInt32();
        Assert.Equal(1, candidate.GetProperty("alarmCount").GetInt32());

        var second = await Json(await admin.PostAsJsonAsync("/api/work-orders/candidates/from-alarms", new
        {
            alarmEventIds = new[] { alarmA2 }, faultCode = "PUMP-VIB"
        }));
        Assert.Equal(0, second.GetProperty("created").GetInt32());
        Assert.Equal(1, second.GetProperty("merged").GetInt32());
        var merged = Assert.Single(second.GetProperty("items").EnumerateArray());
        Assert.Equal(candidateId, merged.GetProperty("id").GetInt32());
        Assert.Equal(2, merged.GetProperty("alarmCount").GetInt32());
        Assert.Equal("High", merged.GetProperty("priority").GetString());
        Assert.Equal(2, merged.GetProperty("alarmEventIds").GetArrayLength());

        var otherDevice = await Json(await admin.PostAsJsonAsync("/api/work-orders/candidates", new
        {
            alarmEventIds = new[] { alarmB }, faultCode = "PUMP-VIB"
        }));
        var otherCandidate = Assert.Single(otherDevice.GetProperty("items").EnumerateArray());
        Assert.NotEqual(candidateId, otherCandidate.GetProperty("id").GetInt32());
        Assert.Equal(_site.DeviceB, otherCandidate.GetProperty("deviceId").GetInt32());

        var listed = await Json(await admin.GetAsync(
            $"/api/work-orders/candidates?status=Pending&deviceId={_site.DeviceA}&faultCode=PUMP-VIB"));
        Assert.Single(listed.EnumerateArray());

        var converted = await Json(await admin.PostAsJsonAsync($"/api/work-orders/candidates/{candidateId}/convert", new { }));
        Assert.False(converted.GetProperty("reused").GetBoolean());
        var orderId = converted.GetProperty("orderId").GetInt32();
        var convertedAgain = await Json(await admin.PostAsJsonAsync($"/api/work-orders/candidates/{candidateId}/convert", new { }));
        Assert.True(convertedAgain.GetProperty("reused").GetBoolean());
        Assert.Equal(orderId, convertedAgain.GetProperty("orderId").GetInt32());
        await using var db = await Factory().CreateDbContextAsync();
        var order = await db.MaintenanceWorkOrders.AsNoTracking().SingleAsync(x => x.Id == orderId);
        Assert.Equal("Corrective", order.Type.ToString());
        Assert.Equal("PUMP-VIB", order.FaultCode);
        Assert.Equal("报警候选", order.Reporter);
    }

    [Fact]
    public async Task CompletionReviewShowsDowntimeReasonConsumablesAndRecurrence()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("AST-RV-"), _site.AreaA);
        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-RV-"), 10, 1)));
        var partId = part.GetProperty("id").GetInt32();
        var partCode = part.GetProperty("code").GetString()!;

        object OrderBody(string title) => new
        {
            title, assetId, deviceId = (int?)null, areaId = (int?)null, type = "Corrective", priority = "High",
            description = "密封渗漏", assignee = "opA", reporter = "opA",
            plannedStartTs = (long?)null, plannedEndTs = (long?)null, faultCode = "SEAL-LEAK"
        };

        var order1 = await Json(await opA.PostAsJsonAsync("/api/work-orders", OrderBody("更换密封 1")));
        var order1Id = order1.GetProperty("id").GetInt32();
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{order1Id}/status", new { status = "InProgress" }));
        var reqNo = Unique("REQ-RV-");
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{order1Id}/parts",
            new { partId, quantity = 2.0, note = "更换密封圈", requestNo = reqNo }));
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{order1Id}/status", new
        {
            status = "Completed", resolution = "已更换密封圈并试压", downtimeMinutes = 40, restoreStatus = "InService"
        }));
        var review1 = await Json(await opA.GetAsync($"/api/work-orders/{order1Id}/review"));
        Assert.Equal(40, review1.GetProperty("downtimeMinutes").GetInt32());
        Assert.Equal("已更换密封圈并试压", review1.GetProperty("reason").GetString());
        Assert.Equal("SEAL-LEAK", review1.GetProperty("faultCode").GetString());
        var consumable = Assert.Single(review1.GetProperty("consumables").EnumerateArray());
        Assert.Equal(partCode, consumable.GetProperty("partCode").GetString());
        Assert.Equal(2.0, consumable.GetProperty("quantity").GetDouble());
        Assert.Equal(reqNo, consumable.GetProperty("requestNo").GetString());
        Assert.False(review1.GetProperty("isRecurrence").GetBoolean());
        Assert.Equal(0, review1.GetProperty("recurrenceCount").GetInt32());

        var order2 = await Json(await opA.PostAsJsonAsync("/api/work-orders", OrderBody("更换密封 2")));
        var order2Id = order2.GetProperty("id").GetInt32();
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{order2Id}/status", new { status = "InProgress" }));
        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{order2Id}/status", new
        {
            status = "Completed", resolution = "再次更换密封圈", downtimeMinutes = 25, restoreStatus = "InService"
        }));
        var review2 = await Json(await opA.GetAsync($"/api/work-orders/{order2Id}/review"));
        Assert.True(review2.GetProperty("isRecurrence").GetBoolean());
        Assert.Equal(1, review2.GetProperty("recurrenceCount").GetInt32());
        var previous = Assert.Single(review2.GetProperty("previousOrders").EnumerateArray());
        Assert.Equal(order1Id, previous.GetProperty("workOrderId").GetInt32());
        Assert.Equal(40, previous.GetProperty("downtimeMinutes").GetInt32());
        Assert.Equal("已更换密封圈并试压", previous.GetProperty("resolution").GetString());
        Assert.Equal("SEAL-LEAK", previous.GetProperty("faultCode").GetString());
    }

    [Fact]
    public async Task AssetDetailAndMaintenancePlanReuseWork()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var assetId = await CreateAsset(cfgA, Unique("AST-P-"), _site.AreaA);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var plan = await Json(await cfgA.PostAsJsonAsync($"/api/maintenance-plans/for-asset/{assetId}", new
        {
            // 已到期的计划也要能派工并显示为逾期工单。
            title = "月度保养", intervalDays = 30, owner = "opA", nextDueTs = now - 86_400_000L, enabled = true
        }));
        var planId = plan.GetProperty("id").GetInt32();
        var generated = await Json(await opA.PostAsJsonAsync($"/api/maintenance-plans/{planId}/order", new { }));
        Assert.False(generated.GetProperty("reused").GetBoolean());
        var orderId = generated.GetProperty("orderId").GetInt32();
        var reused = await Json(await opA.PostAsJsonAsync($"/api/maintenance-plans/{planId}/order", new { }));
        Assert.True(reused.GetProperty("reused").GetBoolean());
        Assert.Equal(orderId, reused.GetProperty("orderId").GetInt32());

        var part = await Json(await cfgA.PostAsJsonAsync("/api/spare-parts", PartBody(Unique("SP-P-"), 10, 1)));
        await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/parts",
            new { partId = part.GetProperty("id").GetInt32(), quantity = 1.0 });

        var detail = await Json(await opA.GetAsync($"/api/assets/{assetId}/maintenance"));
        Assert.Contains(detail.GetProperty("openOrders").EnumerateArray(), x => x.GetProperty("id").GetInt32() == orderId);
        Assert.Single(detail.GetProperty("partUsages").EnumerateArray());
        Assert.Contains(detail.GetProperty("plans").EnumerateArray(), x => x.GetProperty("id").GetInt32() == planId);

        await Json(await opA.PostAsJsonAsync($"/api/work-orders/{orderId}/status", new
        {
            status = "Completed", resolution = "保养完成", restoreStatus = "InService"
        }));
        await using var db = await Factory().CreateDbContextAsync();
        var updated = await db.MaintenancePlans.AsNoTracking().SingleAsync(x => x.Id == planId);
        Assert.NotNull(updated.LastCompletedTs);
        Assert.True(updated.NextDueTs > now + 29 * 86_400_000L);
    }
}
