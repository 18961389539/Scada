using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

public sealed class ProductionBatchTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public ProductionBatchTests(ControlTests.ControlSite site) => _site = site;
    private ControlTests.FakeCollector Collector => _site.Services.GetRequiredService<ControlTests.FakeCollector>();
    private void Set(int tagId, double value) => _site.Services.GetRequiredService<IRealtimeCache>().Set(new TagValue(tagId, value, TagQuality.Good, ScadaTime.NowMs()));
    private static string U() => Guid.NewGuid().ToString("N")[..5];
    private IDbContextFactory<RuntimeDbContext> Runtime => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> TagAsync(HttpClient admin, string name)
    {
        var payload = new
        {
            deviceId = _site.DeviceA,
            name = name + U(),
            area = "HoldingRegister",
            address = Random.Shared.Next(2000, 30000) * 2,
            dataType = "Float",
            scale = 1.0,
            offset = 0.0,
            writable = true,
            archiveMode = "None",
            deadband = 0.0,
            archivePeriodSec = 600
        };
        return (await Ok(await admin.PostAsJsonAsync("/api/tags", payload))).GetProperty("id").GetInt32();
    }

    private async Task<(int Recipe, int Unit, int[] Tags)> SetupRecipeAsync(HttpClient admin)
    {
        var tags = new[] { await TagAsync(admin, "批温"), await TagAsync(admin, "批压") };
        foreach (var t in tags) Set(t, 1);
        var unit = await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name = "单元" + U(), areaId = _site.AreaA, description = "过程单元", equipmentModules = new[] { "模块A" } }));
        var unitId = unit.GetProperty("id").GetInt32();
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "批次模板" + U(),
            areaId = _site.AreaA,
            unitId,
            dualApproval = false,
            parameters = new object[]
            {
                new { key = "temp", name = "温度", tagId = tags[0], unit = "℃", min = 0, max = 200 },
                new { key = "press", name = "压力", tagId = tags[1], unit = "kPa", min = 0, max = 100 }
            }
        }));
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = template.GetProperty("id").GetInt32(),
            name = "批产品" + U(),
            values = new[] { new { key = "temp", value = 80 }, new { key = "press", value = 20 } },
            note = "初版"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));
        return (rid, unitId, tags);
    }

    private async Task<int> SetupSequenceAsync(HttpClient admin, int tagId, double value = 5, bool dualApproval = false)
    {
        var seq = await Ok(await admin.PostAsJsonAsync("/api/control/sequences", new
        {
            name = "批次顺控" + U(),
            areaId = _site.AreaA,
            dualApproval,
            steps = new[] { new { name = "写入", tagId, value, timeoutMs = 2000, delayMs = 0 } }
        }));
        return seq.GetProperty("id").GetInt32();
    }

    private static async Task<HttpResponseMessage> StartBatchAsync(HttpClient client, string number, int recipeId, int version, int? sequenceId, int unitId, bool confirmed = true, bool monitorOnly = false)
    {
        string? challenge = null;
        var check = await client.PostAsJsonAsync("/api/production-batches/check", new { recipeId, version, sequenceId, unitId });
        if (check.IsSuccessStatusCode)
            challenge = (await check.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmationChallenge").GetString();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/production-batches")
        {
            Content = JsonContent.Create(new { batchNumber = number, recipeId, version, sequenceId, unitId, confirmed, challenge })
        };
        if (monitorOnly) req.Headers.Add("X-Scada-Monitor-Only", "1");
        return await client.SendAsync(req);
    }

    private async Task<JsonElement> WaitBatchAsync(HttpClient c, int id)
    {
        await _site.Services.GetRequiredService<ProductionBatchService>().WaitAsync(id);
        return await Ok(await c.GetAsync($"/api/production-batches/{id}"));
    }

    [Fact]
    public async Task StartBatchDownloadsRecipeAndCompletesWithQueryableRecord()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        var (rid, unitId, tags) = await SetupRecipeAsync(admin);
        var number = "BN-" + U();
        var missingRecipe = await op.PostAsJsonAsync("/api/production-batches", new { batchNumber = number, recipeId = 0, version = 0, confirmed = true });
        Assert.Equal(HttpStatusCode.BadRequest, missingRecipe.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await StartBatchAsync(cfg, number, rid, 0, null, unitId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await StartBatchAsync(op, number + "m", rid, 0, null, unitId, monitorOnly: true)).StatusCode);

        var started = await Ok(await StartBatchAsync(op, number, rid, 0, null, unitId));
        var id = started.GetProperty("id").GetInt32();
        var detail = await WaitBatchAsync(op, id);
        var batch = detail.GetProperty("batch");
        Assert.Equal("Completed", batch.GetProperty("status").GetString());
        Assert.Equal(number, batch.GetProperty("batchNumber").GetString());
        var results = detail.GetProperty("download").GetProperty("results");
        Assert.Equal(2, results.GetArrayLength());
        Assert.All(results.EnumerateArray(), r =>
        {
            Assert.Equal("done", r.GetProperty("status").GetString());
            Assert.Equal(r.GetProperty("target").GetDouble(), r.GetProperty("readBack").GetDouble());
        });
        Assert.True(detail.GetProperty("audits").GetArrayLength() > 0);
        Assert.Null(detail.GetProperty("sequenceRun").ValueKind == JsonValueKind.Null ? (int?)null : 0);

        var list = await Ok(await op.GetAsync($"/api/production-batches?batchNumber={number}"));
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("id").GetInt32() == id);
        Assert.All(tags, t => Assert.True(Collector.Count(t) > 0));
    }

    [Fact]
    public async Task RecipeDownloadFailureFailsBatchAndDoesNotStartSequence()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, tags) = await SetupRecipeAsync(admin);
        var seqId = await SetupSequenceAsync(admin, tags[0]);
        lock (Collector.Writes) Collector.Fail.Add(tags[0]);
        try
        {
            var number = "BN-fail-" + U();
            var started = await Ok(await StartBatchAsync(op, number, rid, 0, seqId, unitId));
            var detail = await WaitBatchAsync(op, started.GetProperty("id").GetInt32());
            Assert.Equal("Failed", detail.GetProperty("batch").GetProperty("status").GetString());
            Assert.Contains("未启动顺控", detail.GetProperty("batch").GetProperty("message").GetString());
            Assert.True(detail.GetProperty("sequenceRun").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);
            Assert.Null(detail.GetProperty("batch").GetProperty("controlSequenceRunId").ValueKind == JsonValueKind.Null ? (int?)null : detail.GetProperty("batch").GetProperty("controlSequenceRunId").GetInt32());
            await using var runtime = await Runtime.CreateDbContextAsync();
            Assert.False(await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == seqId));
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(tags[0]); }
    }

    [Fact]
    public async Task StartBatchMayRunSequenceAndAbortPendingDownload()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, tags) = await SetupRecipeAsync(admin);
        var seqId = await SetupSequenceAsync(admin, tags[0], 9);
        var number = "BN-seq-" + U();
        var started = await Ok(await StartBatchAsync(op, number, rid, 0, seqId, unitId));
        var detail = await WaitBatchAsync(op, started.GetProperty("id").GetInt32());
        Assert.Equal("Completed", detail.GetProperty("batch").GetProperty("status").GetString());
        Assert.Equal("Completed", detail.GetProperty("download").GetProperty("status").GetString());
        var steps = detail.GetProperty("sequenceRun").GetProperty("steps");
        Assert.True(steps.GetArrayLength() >= 1);
        Assert.Equal("done", steps[0].GetProperty("status").GetString());

        // 双人复核下发未批准时中止批次：不能自动开顺控，下发应被驳回。
        var dual = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "复核模板" + U(), areaId = _site.AreaA, unitId, dualApproval = true,
            parameters = new object[] { new { key = "temp", name = "温度", tagId = tags[0], unit = "℃", min = 0, max = 200 } }
        }));
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = dual.GetProperty("id").GetInt32(), name = "待复核" + U(),
            values = new[] { new { key = "temp", value = 70.0 } }
        }));
        var pendingNumber = "BN-abort-" + U();
        var pendingRecipeId = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{pendingRecipeId}/versions/1/publish", new { }));
        var pending = await Ok(await StartBatchAsync(op, pendingNumber, pendingRecipeId, 0, seqId, unitId));
        Assert.Equal("Starting", pending.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Accepted, (await op.PostAsync($"/api/production-batches/{pending.GetProperty("id").GetInt32()}/abort", null)).StatusCode);
        var aborted = await Ok(await op.GetAsync($"/api/production-batches/{pending.GetProperty("id").GetInt32()}"));
        Assert.Equal("Aborted", aborted.GetProperty("batch").GetProperty("status").GetString());
        var download = aborted.GetProperty("download");
        if (download.ValueKind != JsonValueKind.Null)
            Assert.NotEqual("Completed", download.GetProperty("status").GetString());
    }

    [Fact]
    public async Task TakeoverMarksOrphanBatchNeedsConfirmationWithoutStartingSequence()
    {
        var admin = await _site.ClientAsync("admin");
        var (rid, unitId, tags) = await SetupRecipeAsync(admin);
        var seqId = await SetupSequenceAsync(admin, tags[0]);
        var number = "BN-orphan-" + U();
        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            runtime.ProductionBatches.Add(new ProductionBatch
            {
                BatchNumber = number, AreaId = _site.AreaA, RecipeId = rid, RecipeName = "孤儿", RecipeVersion = 1,
                SequenceId = seqId, SequenceName = "未跑", Status = ProductionBatchStatus.Starting,
                StartedTs = ScadaTime.NowMs(), StartedBy = "admin"
            });
            await runtime.SaveChangesAsync();
        }
        await _site.Services.GetRequiredService<ProductionBatchService>().ReconcileOrphanBatchesAsync(true, CancellationToken.None);
        var list = await Ok(await admin.GetAsync($"/api/production-batches?batchNumber={number}"));
        var row = list.EnumerateArray().Single(x => x.GetProperty("batchNumber").GetString() == number);
        Assert.Equal("NeedsConfirmation", row.GetProperty("status").GetString());
        Assert.Contains("不会自动续跑", row.GetProperty("message").GetString());
        Assert.True(row.GetProperty("controlSequenceRunId").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);
        await using var check = await Runtime.CreateDbContextAsync();
        Assert.False(await check.ControlSequenceRuns.AnyAsync(x => x.SequenceId == seqId));
    }

    [Fact]
    public async Task UnitOccupancyRejectsSecondStartingBatch()
    {
        var admin = await _site.ClientAsync("admin");
        var (rid, unitId, tags) = await SetupRecipeAsync(admin);
        var dual = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "占用模板" + U(), areaId = _site.AreaA, unitId, dualApproval = true,
            parameters = new object[] { new { key = "temp", name = "温度", tagId = tags[0], unit = "℃", min = 0, max = 200 } }
        }));
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId = dual.GetProperty("id").GetInt32(), name = "占用配方" + U(),
            values = new[] { new { key = "temp", value = 70.0 } }
        }));
        var firstRecipeId = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{firstRecipeId}/versions/1/publish", new { }));
        var first = await Ok(await StartBatchAsync(admin, "BN-occ-" + U(), firstRecipeId, 0, null, unitId));
        Assert.Equal("Starting", first.GetProperty("status").GetString());
        Assert.Equal(unitId, first.GetProperty("unitId").GetInt32());
        var second = await StartBatchAsync(admin, "BN-occ2-" + U(), recipe.GetProperty("recipe").GetProperty("id").GetInt32(), 0, null, unitId);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("进行中的批次", await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeleteUnitRejectedWhenNeedsConfirmationBatchExists()
    {
        var admin = await _site.ClientAsync("admin");
        var unit = await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name = "待删单元" + U(), areaId = _site.AreaA }));
        var unitId = unit.GetProperty("id").GetInt32();
        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            runtime.ProductionBatches.Add(new ProductionBatch
            {
                BatchNumber = "BN-del-" + U(),
                AreaId = _site.AreaA,
                UnitId = unitId,
                UnitName = unit.GetProperty("name").GetString()!,
                RecipeId = 0,
                RecipeName = "占位",
                Status = ProductionBatchStatus.NeedsConfirmation,
                StartedTs = ScadaTime.NowMs(),
                StartedBy = "admin",
                Message = "服务重启，批次结果未知，不会自动续跑；请核对现场后重新开批"
            });
            await runtime.SaveChangesAsync();
        }
        var blocked = await admin.DeleteAsync($"/api/process-units/{unitId}");
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        Assert.Contains("在途或待确认批次", await blocked.Content.ReadAsStringAsync());

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var row = await runtime.ProductionBatches.SingleAsync(x => x.UnitId == unitId);
            row.Status = ProductionBatchStatus.Completed;
            row.EndedTs = ScadaTime.NowMs();
            await runtime.SaveChangesAsync();
        }
        var deleted = await admin.DeleteAsync($"/api/process-units/{unitId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task UniqueIndexRejectsSecondInFlightBatchOnSameUnit()
    {
        var admin = await _site.ClientAsync("admin");
        var unit = await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name = "占用单元" + U(), areaId = _site.AreaA }));
        var unitId = unit.GetProperty("id").GetInt32();
        await using var runtime = await Runtime.CreateDbContextAsync();
        runtime.ProductionBatches.Add(new ProductionBatch
        {
            BatchNumber = "BN-ux1-" + U(),
            AreaId = _site.AreaA,
            UnitId = unitId,
            UnitName = unit.GetProperty("name").GetString()!,
            RecipeId = 0,
            RecipeName = "占位",
            Status = ProductionBatchStatus.Starting,
            StartedTs = ScadaTime.NowMs(),
            StartedBy = "admin"
        });
        await runtime.SaveChangesAsync();
        runtime.ProductionBatches.Add(new ProductionBatch
        {
            BatchNumber = "BN-ux2-" + U(),
            AreaId = _site.AreaA,
            UnitId = unitId,
            UnitName = unit.GetProperty("name").GetString()!,
            RecipeId = 0,
            RecipeName = "占位",
            Status = ProductionBatchStatus.Running,
            StartedTs = ScadaTime.NowMs(),
            StartedBy = "admin"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => runtime.SaveChangesAsync());
    }

    [Fact]
    public async Task BatchListFiltersByRecipeVersionAndDetailIncludesDownloadReceipt()
    {
        var admin = await _site.ClientAsync("admin");
        var (rid, unitId, _) = await SetupRecipeAsync(admin);
        var started = await Ok(await StartBatchAsync(admin, "BN-query-" + U(), rid, 0, null, unitId));
        var id = started.GetProperty("id").GetInt32();
        var detail = await WaitBatchAsync(admin, id);
        Assert.Equal("Completed", detail.GetProperty("batch").GetProperty("status").GetString());
        var download = detail.GetProperty("download");
        Assert.Equal("Completed", download.GetProperty("status").GetString());
        Assert.Equal(2, download.GetProperty("doneCount").GetInt32());
        Assert.False(download.GetProperty("needsFieldCheck").GetBoolean());
        var list = await Ok(await admin.GetAsync($"/api/production-batches?recipeId={rid}&recipeVersion=1"));
        Assert.Contains(list.EnumerateArray(), row => row.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task BatchStartFreezesVersionsAndRestoresOldRecipeWhileNewVersionPublished()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (_, unitId, tags) = await SetupRecipeAsync(admin);
        var template = await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new
        {
            name = "冻结模板" + U(), areaId = _site.AreaA, unitId, dualApproval = true,
            parameters = new object[]
            {
                new { key = "temp", name = "温度", tagId = tags[0], unit = "℃", min = 0, max = 200 },
                new { key = "press", name = "压力", tagId = tags[1], unit = "kPa", min = 0, max = 100 }
            }
        }));
        var templateId = template.GetProperty("id").GetInt32();
        var recipeName = "冻结产品" + U();
        var recipe = await Ok(await admin.PostAsJsonAsync("/api/recipes", new
        {
            templateId, name = recipeName,
            values = new[] { new { key = "temp", value = 80.0 }, new { key = "press", value = 20.0 } },
            note = "v1"
        }));
        var rid = recipe.GetProperty("recipe").GetProperty("id").GetInt32();
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/1/publish", new { }));
        var seqTag = await TagAsync(admin, "顺控点"); Set(seqTag, 1);
        var seqId = await SetupSequenceAsync(admin, seqTag, 9);
        var unitBefore = await Ok(await admin.GetAsync($"/api/process-units?areaId={_site.AreaA}"));
        var unit = unitBefore.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == unitId);
        var unitName = unit.GetProperty("name").GetString()!;

        var started = await Ok(await StartBatchAsync(op, "BN-freeze-" + U(), rid, 0, seqId, unitId));
        var id = started.GetProperty("id").GetInt32();
        Assert.Equal("Starting", started.GetProperty("status").GetString());

        // 批次运行期间修改过程单元并发布配方新版本。
        await Ok(await admin.PutAsJsonAsync($"/api/process-units/{unitId}", new
        {
            name = unitName + "改", areaId = _site.AreaA, description = "过程单元", equipmentModules = new[] { "模块A" }, revision = 1
        }));
        var v2 = await Ok(await admin.PutAsJsonAsync($"/api/recipes/{rid}", new
        {
            templateId, name = recipeName, description = (string?)null,
            values = new[] { new { key = "temp", value = 90.0 }, new { key = "press", value = 30.0 } },
            note = "v2", version = 1
        }));
        Assert.Equal(2, v2.GetProperty("recipe").GetProperty("version").GetInt32());
        await Ok(await admin.PostAsJsonAsync($"/api/recipes/{rid}/versions/2/publish", new { }));

        var detail = await Ok(await admin.GetAsync($"/api/production-batches/{id}"));
        var batch = detail.GetProperty("batch");
        Assert.Equal(1, batch.GetProperty("recipeVersion").GetInt32());
        Assert.Equal(recipeName, batch.GetProperty("productName").GetString());
        Assert.Equal(1, batch.GetProperty("unitRevision").GetInt32());
        Assert.Equal(1, batch.GetProperty("recipeTemplateRevision").GetInt32());
        Assert.Equal(1, batch.GetProperty("sequenceRevision").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(batch.GetProperty("keyPointMappingVersion").GetString()));
        var snapshot = detail.GetProperty("snapshot");
        Assert.Equal(unitName, snapshot.GetProperty("unit").GetProperty("name").GetString());
        Assert.Equal(1, snapshot.GetProperty("recipe").GetProperty("version").GetInt32());
        var frozenTemp = snapshot.GetProperty("recipe").GetProperty("values").EnumerateArray()
            .Single(x => x.GetProperty("key").GetString() == "temp").GetProperty("value").GetDouble();
        Assert.Equal(80, frozenTemp);
        Assert.Equal(1, snapshot.GetProperty("sequence").GetProperty("revision").GetInt32());
        Assert.True(snapshot.GetProperty("keyPointMapping").GetArrayLength() >= 3);

        // 已开批次可把冻结的旧配方还原成新草稿，不影响当前发布版本。
        var restored = await Ok(await admin.PostAsJsonAsync($"/api/production-batches/{id}/restore-recipe", new { }));
        Assert.Equal(1, restored.GetProperty("sourceVersion").GetInt32());
        Assert.Equal(3, restored.GetProperty("version").GetInt32());
        Assert.Equal("Draft", restored.GetProperty("status").GetString());
        var versions = await Ok(await admin.GetAsync($"/api/recipes/{rid}/versions"));
        var draft = versions.EnumerateArray().Single(x => x.GetProperty("version").GetInt32() == 3);
        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal(80, draft.GetProperty("values").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "temp").GetProperty("value").GetDouble());
        Assert.Equal(2, (await Ok(await admin.GetAsync($"/api/recipes/{rid}"))).GetProperty("publishedVersion").GetInt32());

        await op.PostAsync($"/api/production-batches/{id}/abort", null);
    }

    [Fact]
    public async Task RecipeSuccessSequenceFailureKeepsRecipeEvidenceAndNeverCompletes()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, _) = await SetupRecipeAsync(admin);
        var seqTag = await TagAsync(admin, "顺控失败点"); Set(seqTag, 1);
        var seqId = await SetupSequenceAsync(admin, seqTag, 9);
        lock (Collector.Writes) Collector.Fail.Add(seqTag);
        try
        {
            var started = await Ok(await StartBatchAsync(op, "BN-seqfail-" + U(), rid, 0, seqId, unitId));
            var detail = await WaitBatchAsync(op, started.GetProperty("id").GetInt32());
            var batch = detail.GetProperty("batch");
            Assert.Equal("Failed", batch.GetProperty("status").GetString());
            Assert.NotEqual("Completed", batch.GetProperty("status").GetString());
            Assert.True(batch.GetProperty("recipeEffective").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, batch.GetProperty("recipeEffectiveTs").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, batch.GetProperty("sequenceStartedTs").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, batch.GetProperty("controlSequenceRunId").ValueKind);
            Assert.False(batch.GetProperty("quantityReconciled").GetBoolean());
            var download = detail.GetProperty("download");
            Assert.Equal("Completed", download.GetProperty("status").GetString());
            Assert.True(download.GetProperty("effective").GetBoolean());
            Assert.All(download.GetProperty("results").EnumerateArray(), r => Assert.Equal("done", r.GetProperty("status").GetString()));
        }
        finally { lock (Collector.Writes) Collector.Fail.Remove(seqTag); }
    }

    [Fact]
    public async Task RecipeEffectiveButSequenceNotStartedUsesDedicatedReviewEntry()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, _) = await SetupRecipeAsync(admin);
        var seqTag = await TagAsync(admin, "待复核顺控点"); Set(seqTag, 1);
        var seqId = await SetupSequenceAsync(admin, seqTag, 9, dualApproval: true);
        var started = await Ok(await StartBatchAsync(op, "BN-notstarted-" + U(), rid, 0, seqId, unitId));
        var id = started.GetProperty("id").GetInt32();

        Guid requestId = default;
        for (var i = 0; i < 60; i++)
        {
            var current = await Ok(await admin.GetAsync($"/api/production-batches/{id}"));
            var request = current.GetProperty("sequenceRequest");
            if (request.ValueKind != JsonValueKind.Null)
            {
                requestId = request.GetProperty("id").GetGuid();
                break;
            }
            await Task.Delay(100);
        }
        Assert.NotEqual(Guid.Empty, requestId);
        await Ok(await admin.PostAsJsonAsync($"/api/control/requests/{requestId}/reject", new { comment = "复核不通过" }));
        var detail = await WaitBatchAsync(op, id);
        var batch = detail.GetProperty("batch");
        Assert.Equal("Failed", batch.GetProperty("status").GetString());
        Assert.True(batch.GetProperty("recipeEffective").GetBoolean());
        Assert.Equal("Completed", detail.GetProperty("download").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, batch.GetProperty("controlSequenceRunId").ValueKind);
        Assert.Contains("顺控复核未通过", batch.GetProperty("message").GetString());

        var reviews = await Ok(await op.GetAsync("/api/production-batches/reviews"));
        var item = reviews.GetProperty("recipeEffectiveNotStarted").EnumerateArray()
            .Single(x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);
        Assert.Equal("RecipeEffectiveNotStarted", item.GetProperty("reviewKind").GetString());
        Assert.Equal(detail.GetProperty("download").GetProperty("id").GetInt32(), item.GetProperty("evidence").GetProperty("recipeDownloadId").GetInt32());
        Assert.DoesNotContain(reviews.GetProperty("startedTraceabilityInterrupted").EnumerateArray(),
            x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);

        var reviewed = await Ok(await op.PostAsJsonAsync($"/api/production-batches/{id}/review",
            new { kind = "RecipeEffectiveNotStarted", result = "Resolved", note = "现场确认未开工" }));
        Assert.True(reviewed.GetProperty("resolved").GetBoolean());
        var after = await Ok(await op.GetAsync("/api/production-batches/reviews"));
        Assert.DoesNotContain(after.GetProperty("recipeEffectiveNotStarted").EnumerateArray(),
            x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);
        var withResolved = await Ok(await op.GetAsync("/api/production-batches/reviews?includeResolved=true"));
        Assert.Contains(withResolved.GetProperty("recipeEffectiveNotStarted").EnumerateArray(),
            x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);
        var final = await Ok(await op.GetAsync($"/api/production-batches/{id}"));
        Assert.Equal("Failed", final.GetProperty("batch").GetProperty("status").GetString());
    }

    [Fact]
    public async Task StartedBatchWithTraceabilityInterruptionUsesDifferentReviewEntry()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, _) = await SetupRecipeAsync(admin);
        var seqTag = await TagAsync(admin, "追溯批次点"); Set(seqTag, 1);
        var seqId = await SetupSequenceAsync(admin, seqTag, 9);
        var started = await Ok(await StartBatchAsync(op, "BN-tracegap-" + U(), rid, 0, seqId, unitId));
        var id = started.GetProperty("id").GetInt32();
        var detail = await WaitBatchAsync(op, id);
        Assert.Equal("Completed", detail.GetProperty("batch").GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("batch").GetProperty("sequenceStartedTs").ValueKind);

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var batch = await runtime.ProductionBatches.SingleAsync(x => x.Id == id);
            runtime.TraceabilityAttempts.Add(new TraceabilityAttempt
            {
                Id = Guid.NewGuid(), JobId = 9001, JobName = "批次追溯任务", AreaId = _site.AreaA, Sn = "SN-9001",
                StartedTs = batch.StartedTs, ClosedTs = batch.EndedTs, Reply = 3,
                FailureKind = TraceabilityFailureKind.Interrupted, Error = "模拟采集中断"
            });
            await runtime.SaveChangesAsync();
        }

        var reviews = await Ok(await admin.GetAsync("/api/production-batches/reviews"));
        var item = reviews.GetProperty("startedTraceabilityInterrupted").EnumerateArray()
            .Single(x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);
        Assert.Equal("StartedTraceabilityInterrupted", item.GetProperty("reviewKind").GetString());
        Assert.Equal(1, item.GetProperty("evidence").GetProperty("traceabilityAttempts").GetArrayLength());
        Assert.DoesNotContain(reviews.GetProperty("recipeEffectiveNotStarted").EnumerateArray(),
            x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);

        var batchDetail = await Ok(await admin.GetAsync($"/api/production-batches/{id}"));
        Assert.True(batchDetail.GetProperty("traceability").GetProperty("interrupted").GetBoolean());
        Assert.Equal("StartedTraceabilityInterrupted", batchDetail.GetProperty("review").GetProperty("kind").GetString());
        var reviewed = await Ok(await admin.PostAsJsonAsync($"/api/production-batches/{id}/review",
            new { kind = "StartedTraceabilityInterrupted", result = "Resolved", note = "已补录并核对" }));
        Assert.True(reviewed.GetProperty("resolved").GetBoolean());
        var after = await Ok(await admin.GetAsync("/api/production-batches/reviews"));
        Assert.DoesNotContain(after.GetProperty("startedTraceabilityInterrupted").EnumerateArray(),
            x => x.GetProperty("batch").GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task BatchQuantitiesReconcileGoodScrapReworkAndPendingInspection()
    {
        var admin = await _site.ClientAsync("admin"); var op = await _site.ClientAsync("opA");
        var (rid, unitId, _) = await SetupRecipeAsync(admin);
        var started = await Ok(await StartBatchAsync(op, "BN-qty-" + U(), rid, 0, null, unitId));
        var id = started.GetProperty("id").GetInt32();
        await WaitBatchAsync(op, id);

        var mismatch = await op.PostAsJsonAsync($"/api/production-batches/{id}/quantities",
            new { goodCount = 8, scrapCount = 1, reworkCount = 2, pendingInspectionCount = 1, totalCount = 11 });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        var negative = await op.PostAsJsonAsync($"/api/production-batches/{id}/quantities",
            new { goodCount = -1, scrapCount = 0, reworkCount = 0, pendingInspectionCount = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        var reconciled = await Ok(await op.PostAsJsonAsync($"/api/production-batches/{id}/quantities",
            new { goodCount = 8, scrapCount = 1, reworkCount = 2, pendingInspectionCount = 1, totalCount = 12, note = "首检核对" }));
        Assert.Equal(8, reconciled.GetProperty("goodCount").GetInt32());
        Assert.Equal(1, reconciled.GetProperty("scrapCount").GetInt32());
        Assert.Equal(2, reconciled.GetProperty("reworkCount").GetInt32());
        Assert.Equal(1, reconciled.GetProperty("pendingInspectionCount").GetInt32());
        Assert.Equal(12, reconciled.GetProperty("quantityTotal").GetInt32());
        Assert.True(reconciled.GetProperty("quantityReconciled").GetBoolean());
        var detail = await Ok(await op.GetAsync($"/api/production-batches/{id}"));
        Assert.True(detail.GetProperty("quantity").GetProperty("reconciled").GetBoolean());
        Assert.Equal(12, detail.GetProperty("quantity").GetProperty("total").GetInt32());

        await using (var runtime = await Runtime.CreateDbContextAsync())
        {
            var running = new ProductionBatch
            {
                BatchNumber = "BN-running-qty-" + U(), AreaId = _site.AreaA, UnitId = unitId, UnitName = "单元",
                RecipeId = rid, RecipeName = "产品", RecipeVersion = 1, Status = ProductionBatchStatus.Running,
                StartedTs = ScadaTime.NowMs(), StartedBy = "admin"
            };
            runtime.ProductionBatches.Add(running);
            await runtime.SaveChangesAsync();
            var blocked = await op.PostAsJsonAsync($"/api/production-batches/{running.Id}/quantities",
                new { goodCount = 1, scrapCount = 0, reworkCount = 0, pendingInspectionCount = 0 });
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }
    }
}
