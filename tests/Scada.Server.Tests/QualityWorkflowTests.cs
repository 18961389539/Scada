using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Server.Tests;

public sealed class QualityWorkflowTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public QualityWorkflowTests(AuthorizationTests.Site site) => _site = site;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    private async Task<int> DefectCodeAsync(HttpClient client)
    {
        var code = await Json(await client.PostAsJsonAsync("/api/quality/defect-codes",
            new { code = Unique("D-"), name = "尺寸超差", category = "尺寸", description = "", enabled = true }));
        return code.GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task SnBindingMatchesUniquelyAndRejectsTamperedBatch()
    {
        var admin = await _site.ClientAsync("admin");
        var sn = Unique("SN-");
        var binding = await Json(await admin.PostAsJsonAsync("/api/quality/sn-bindings",
            new { sn, batchNo = "B-1", product = "M80", areaId = _site.AreaA, deviceId = _site.DeviceA, active = true }));
        var bindingId = binding.GetProperty("id").GetInt32();

        var match = await Json(await admin.GetAsync($"/api/quality/sn-match?sn={Uri.EscapeDataString(sn)}"));
        Assert.Equal("Unique", match.GetProperty("status").GetString());
        Assert.Equal(bindingId, match.GetProperty("candidates")[0].GetProperty("bindingId").GetInt32());

        var created = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn, batchNo = "B-1", product = "M80", areaId = _site.AreaA, deviceId = _site.DeviceA, tagId = (int?)null,
                result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "",
                matchSource = "Scan", snBindingId = bindingId }));
        Assert.Equal(bindingId, created.GetProperty("snBindingId").GetInt32());
        Assert.Equal("Scan", created.GetProperty("matchSource").GetString());

        var tampered = await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn, batchNo = "B-2", product = "M80", areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "",
                matchSource = "Scan", snBindingId = bindingId });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);

        var missing = await Json(await admin.GetAsync($"/api/quality/sn-match?sn={Uri.EscapeDataString(Unique("NONE-"))}"));
        Assert.Equal("None", missing.GetProperty("status").GetString());
    }

    [Fact]
    public async Task SnHistoryWithDifferentBatchesIsReportedAsAmbiguous()
    {
        var admin = await _site.ClientAsync("admin");
        var sn = Unique("SN-");
        foreach (var batch in new[] { "A", "B" })
        {
            await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
                new { sn, batchNo = batch, product = "P", areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                    result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "" }));
        }
        var match = await Json(await admin.GetAsync($"/api/quality/sn-match?sn={Uri.EscapeDataString(sn)}"));
        Assert.Equal("Ambiguous", match.GetProperty("status").GetString());
        Assert.Equal(2, match.GetProperty("candidates").GetArrayLength());
    }

    [Fact]
    public async Task InspectionVersionConflictAndRevisionSnapshot()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = "P1", areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "" }));
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal(1, created.GetProperty("version").GetInt64());

        var updated = await Json(await admin.PutAsJsonAsync($"/api/quality/inspections/{id}",
            new { sn = created.GetProperty("sn").GetString(), batchNo = "B1", product = "P2", areaId = _site.AreaA,
                deviceId = (int?)null, tagId = (int?)null, result = "Passed", defectCodeId = (int?)null,
                inspector = "admin", ts = created.GetProperty("ts").GetInt64(), note = "",
                amendmentReason = "更正产品", expectedVersion = 1 }));
        Assert.Equal(2, updated.GetProperty("version").GetInt64());

        var conflict = await admin.PutAsJsonAsync($"/api/quality/inspections/{id}",
            new { sn = created.GetProperty("sn").GetString(), batchNo = "B1", product = "P3", areaId = _site.AreaA,
                deviceId = (int?)null, tagId = (int?)null, result = "Passed", defectCodeId = (int?)null,
                inspector = "admin", ts = created.GetProperty("ts").GetInt64(), note = "",
                amendmentReason = "再次更正", expectedVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var revisions = await Json(await admin.GetAsync($"/api/quality/inspections/{id}/revisions"));
        var update = revisions.EnumerateArray().First(x => x.GetProperty("action").GetString() == "update");
        Assert.Contains("P1", update.GetProperty("beforeJson").GetString());
        Assert.Contains("P2", update.GetProperty("afterJson").GetString());
    }

    [Fact]
    public async Task DispositionWorkflowKeepsOriginalFailedAndClosesAfterRecheck()
    {
        var admin = await _site.ClientAsync("admin");
        var codeId = await DefectCodeAsync(admin);
        var original = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = "P1", areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Failed", defectCodeId = codeId, inspector = "admin", ts = ScadaTime.NowMs(), note = "首检不合格" }));
        var originalId = original.GetProperty("id").GetInt32();

        var disposition = await Json(await admin.PostAsJsonAsync($"/api/quality/inspections/{originalId}/disposition",
            new { owner = "admin", basis = "尺寸超差，返工处理" }));
        var dispositionId = disposition.GetProperty("id").GetInt32();
        Assert.Equal("Pending", disposition.GetProperty("status").GetString());

        var rework = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/decide",
            new { method = "Rework", owner = "admin", basis = "返工" }));
        Assert.Equal("Rework", rework.GetProperty("status").GetString());

        var recheck = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/recheck",
            new { result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "复检合格" }));
        Assert.Equal("Recheck", recheck.GetProperty("status").GetString());
        var recheckId = recheck.GetProperty("recheckInspectionId").GetInt32();

        var closed = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/close",
            new { note = "复检合格，结案" }));
        Assert.Equal("Closed", closed.GetProperty("status").GetString());
        Assert.Equal(4, closed.GetProperty("events").GetArrayLength());

        var reloaded = await Json(await admin.GetAsync($"/api/quality/inspections?page=1&pageSize=50&from={ScadaTime.NowMs() - 3600_000}&to={ScadaTime.NowMs() + 60_000}"));
        var items = reloaded.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("Failed", items.Single(x => x.GetProperty("id").GetInt32() == originalId).GetProperty("result").GetString());
        var rechecked = items.Single(x => x.GetProperty("id").GetInt32() == recheckId);
        Assert.Equal(originalId, rechecked.GetProperty("recheckOfId").GetInt32());
        Assert.Equal("Passed", rechecked.GetProperty("result").GetString());
    }

    [Fact]
    public async Task ScrapDispositionClosesImmediatelyAndCannotBeRechecked()
    {
        var admin = await _site.ClientAsync("admin");
        var codeId = await DefectCodeAsync(admin);
        var original = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = "P1", areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Scrap", defectCodeId = codeId, inspector = "admin", ts = ScadaTime.NowMs(), note = "" }));
        var originalId = original.GetProperty("id").GetInt32();
        var disposition = await Json(await admin.PostAsJsonAsync($"/api/quality/inspections/{originalId}/disposition",
            new { owner = "admin", basis = "报废" }));
        var dispositionId = disposition.GetProperty("id").GetInt32();
        var scrap = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/decide",
            new { method = "Scrap", owner = "admin", basis = "无法返工" }));
        Assert.Equal("Closed", scrap.GetProperty("status").GetString());

        var recheck = await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/recheck",
            new { result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "" });
        Assert.Equal(HttpStatusCode.BadRequest, recheck.StatusCode);
    }

    [Fact]
    public async Task StandardVersionFreezesAndOutOfToleranceRejectsPassedResult()
    {
        var admin = await _site.ClientAsync("admin");
        var productName = Unique("P-");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products",
            new { name = productName, code = "", areaId = _site.AreaA, idealCycleSec = 60, ratedUnitsPerHour = (double?)null, description = "" }));
        var productId = product.GetProperty("id").GetInt32();
        var unit = await Json(await admin.PostAsJsonAsync("/api/process-units",
            new { name = Unique("U-"), areaId = _site.AreaA, description = "", equipmentModules = Array.Empty<string>() }));
        var unitId = unit.GetProperty("id").GetInt32();
        var standard = await Json(await admin.PostAsJsonAsync("/api/quality/standards",
            new { name = "终检标准", productId, processUnitId = unitId, description = "", items = new[] {
                new { seq = 1, name = "长度", unit = "mm", nominal = 10.0, lowerTolerance = -0.1, upperTolerance = 0.1, required = true, method = "卡尺", tagId = (int?)null, description = "" }
            } }));
        var standardId = standard.GetProperty("id").GetInt32();
        var version = standard.GetProperty("version").GetInt32();
        var itemId = standard.GetProperty("items")[0].GetProperty("id").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/standards/{standardId}/publish", new { }));

        var passed = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = productName, areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "",
                productId, processUnitId = unitId, standardId, standardVersion = version,
                items = new[] { new { standardItemId = itemId, measuredValue = 10.05, note = "" } } }));
        Assert.Equal(1, passed.GetProperty("items").GetArrayLength());
        Assert.True(passed.GetProperty("items")[0].GetProperty("passed").GetBoolean());

        var codeId = await DefectCodeAsync(admin);
        var outOfTolerance = await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = productName, areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = ScadaTime.NowMs(), note = "",
                productId, processUnitId = unitId, standardId, standardVersion = version,
                items = new[] { new { standardItemId = itemId, measuredValue = 10.5, note = "" } } });
        Assert.Equal(HttpStatusCode.BadRequest, outOfTolerance.StatusCode);

        var failed = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn = Unique("SN-"), batchNo = "B1", product = productName, areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Failed", defectCodeId = codeId, inspector = "admin", ts = ScadaTime.NowMs(), note = "",
                productId, processUnitId = unitId, standardId, standardVersion = version,
                items = new[] { new { standardItemId = itemId, measuredValue = 10.5, note = "超差" } } }));
        Assert.False(failed.GetProperty("items")[0].GetProperty("passed").GetBoolean());
        Assert.Equal(version, failed.GetProperty("standardVersion").GetInt32());

        await Json(await admin.PostAsJsonAsync($"/api/quality/standards/{standardId}/retire", new { }));
        var reloaded = await Json(await admin.GetAsync($"/api/quality/inspections?page=1&pageSize=50&product={Uri.EscapeDataString(productName)}&from={ScadaTime.NowMs() - 3600_000}&to={ScadaTime.NowMs() + 60_000}"));
        var row = reloaded.GetProperty("items").EnumerateArray().First(x => x.GetProperty("id").GetInt32() == failed.GetProperty("id").GetInt32());
        Assert.Equal(version, row.GetProperty("standardVersion").GetInt32());
    }

    [Fact]
    public async Task StandardChangeRecheckPassesKeepsOriginalSnapshotAndCountsOneProductionUnit()
    {
        var admin = await _site.ClientAsync("admin");
        var codeId = await DefectCodeAsync(admin);
        var productName = Unique("P-");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products",
            new { name = productName, code = "", areaId = _site.AreaA, idealCycleSec = 60, ratedUnitsPerHour = (double?)null, description = "" }));
        var productId = product.GetProperty("id").GetInt32();
        var unit = await Json(await admin.PostAsJsonAsync("/api/process-units",
            new { name = Unique("U-"), areaId = _site.AreaA, description = "", equipmentModules = Array.Empty<string>() }));
        var unitId = unit.GetProperty("id").GetInt32();

        var standardV1 = await Json(await admin.PostAsJsonAsync("/api/quality/standards",
            new { name = "终检标准", productId, processUnitId = unitId, description = "", items = new[] {
                new { seq = 1, name = "长度", unit = "mm", nominal = 10.0, lowerTolerance = -0.1, upperTolerance = 0.1, required = true, method = "卡尺", tagId = (int?)null, description = "" }
            } }));
        var standardV1Id = standardV1.GetProperty("id").GetInt32();
        var itemV1Id = standardV1.GetProperty("items")[0].GetProperty("id").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/standards/{standardV1Id}/publish", new { }));

        var sn = Unique("SN-");
        var now = ScadaTime.NowMs();
        var original = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new { sn, batchNo = "B1", product = productName, areaId = _site.AreaA, deviceId = (int?)null, tagId = (int?)null,
                result = "Failed", defectCodeId = codeId, inspector = "admin", ts = now, note = "首检超差",
                instrument = "卡尺-A", productId, processUnitId = unitId, standardId = standardV1Id, standardVersion = 1,
                items = new[] { new { standardItemId = itemV1Id, measuredValue = 10.5, rawReading = 10.52, instrument = "卡尺-A", note = "原始读数 10.52" } } }));
        var originalId = original.GetProperty("id").GetInt32();
        Assert.Equal(1, original.GetProperty("standardVersion").GetInt32());
        Assert.Equal("终检标准", original.GetProperty("standardName").GetString());
        Assert.Equal("卡尺-A", original.GetProperty("instrument").GetString());
        var originalItem = original.GetProperty("items")[0];
        Assert.Equal(0.1, originalItem.GetProperty("upperTolerance").GetDouble());
        Assert.Equal("mm", originalItem.GetProperty("unit").GetString());
        Assert.Equal("卡尺-A", originalItem.GetProperty("instrument").GetString());
        Assert.Equal(10.52, originalItem.GetProperty("rawReading").GetDouble());
        Assert.False(originalItem.GetProperty("passed").GetBoolean());

        // 标准换版放宽公差，原首检仍按 v1 判定展示；复检按当前生效 v2 判定。
        var standardV2 = await Json(await admin.PostAsJsonAsync("/api/quality/standards",
            new { name = "终检标准", productId, processUnitId = unitId, description = "", items = new[] {
                new { seq = 1, name = "长度", unit = "mm", nominal = 10.0, lowerTolerance = -0.5, upperTolerance = 0.5, required = true, method = "卡尺", tagId = (int?)null, description = "" }
            } }));
        var standardV2Id = standardV2.GetProperty("id").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/standards/{standardV2Id}/publish", new { }));

        var disposition = await Json(await admin.PostAsJsonAsync($"/api/quality/inspections/{originalId}/disposition",
            new { owner = "admin", basis = "首检超差" }));
        var dispositionId = disposition.GetProperty("id").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/decide",
            new { method = "Rework", owner = "admin", basis = "返工" }));

        // 第一次复检仍按新版超差，用于验证缺陷“发生次数”与“唯一工件数”分列。
        var failedRecheck = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/recheck",
            new { result = "Failed", defectCodeId = codeId, inspector = "admin", ts = now + 1000, note = "返工后仍超差",
                instrument = "卡尺-B", rawReading = 11.02,
                items = new[] { new { standardItemId = itemV1Id, measuredValue = 11.0, note = "" } } }));
        Assert.Equal("Pending", failedRecheck.GetProperty("status").GetString());
        var failedRecheckId = failedRecheck.GetProperty("recheckInspectionId").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/decide",
            new { method = "Rework", owner = "admin", basis = "二次返工" }));

        var recheck = await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/recheck",
            new { result = "Passed", defectCodeId = (int?)null, inspector = "admin", ts = now + 2000, note = "按新标准复检合格",
                instrument = "卡尺-B", rawReading = 10.47,
                items = new[] { new { standardItemId = itemV1Id, measuredValue = 10.45, note = "" } } }));
        Assert.Equal("Recheck", recheck.GetProperty("status").GetString());
        var recheckId = recheck.GetProperty("recheckInspectionId").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{dispositionId}/close",
            new { note = "按新版标准复检合格，最终放行" }));

        var reloaded = await Json(await admin.GetAsync(
            $"/api/quality/inspections?page=1&pageSize=50&sn={Uri.EscapeDataString(sn)}&from={now - 3600_000}&to={now + 60_000}"));
        var rows = reloaded.GetProperty("items").EnumerateArray().ToArray();
        var originalRow = rows.Single(x => x.GetProperty("id").GetInt32() == originalId);
        Assert.Equal(1, originalRow.GetProperty("standardVersion").GetInt32());
        Assert.Equal(0.1, originalRow.GetProperty("items")[0].GetProperty("upperTolerance").GetDouble());
        Assert.Equal(10.52, originalRow.GetProperty("items")[0].GetProperty("rawReading").GetDouble());
        Assert.False(originalRow.GetProperty("items")[0].GetProperty("passed").GetBoolean());
        Assert.Equal("Failed", originalRow.GetProperty("result").GetString());

        var recheckRow = rows.Single(x => x.GetProperty("id").GetInt32() == recheckId);
        Assert.Equal(2, recheckRow.GetProperty("standardVersion").GetInt32());
        Assert.Equal(0.5, recheckRow.GetProperty("items")[0].GetProperty("upperTolerance").GetDouble());
        Assert.Equal(10.47, recheckRow.GetProperty("items")[0].GetProperty("rawReading").GetDouble());
        Assert.Equal("卡尺-B", recheckRow.GetProperty("items")[0].GetProperty("instrument").GetString());
        Assert.True(recheckRow.GetProperty("items")[0].GetProperty("passed").GetBoolean());
        Assert.Equal("Passed", recheckRow.GetProperty("result").GetString());
        var failedRecheckRow = rows.Single(x => x.GetProperty("id").GetInt32() == failedRecheckId);
        Assert.Equal(2, failedRecheckRow.GetProperty("standardVersion").GetInt32());
        Assert.Equal(11.02, failedRecheckRow.GetProperty("items")[0].GetProperty("rawReading").GetDouble());

        var trace = await Json(await admin.GetAsync($"/api/quality/inspections/trace?sn={Uri.EscapeDataString(sn)}"));
        Assert.Equal("Released", trace.GetProperty("finalStatus").GetString());
        Assert.False(trace.GetProperty("firstPassed").GetBoolean());
        Assert.Equal(1, trace.GetProperty("firstPassCount").GetInt32());
        Assert.Equal(2, trace.GetProperty("recheckCount").GetInt32());
        var kinds = trace.GetProperty("timeline").EnumerateArray().Select(x => x.GetProperty("kind").GetString()).ToList();
        Assert.Contains("first", kinds);
        Assert.Contains("rework", kinds);
        Assert.Contains("recheck", kinds);
        Assert.Contains("final_release", kinds);
        var traceFirst = trace.GetProperty("timeline").EnumerateArray().First(x => x.GetProperty("kind").GetString() == "first");
        Assert.Equal("Failed", traceFirst.GetProperty("result").GetString());
        Assert.Equal(1, traceFirst.GetProperty("standardVersion").GetInt32());
        Assert.Equal(0.1, traceFirst.GetProperty("items")[0].GetProperty("upperTolerance").GetDouble());
        var traceAlias = await Json(await admin.GetAsync($"/api/quality/sn-trace?sn={Uri.EscapeDataString(sn)}"));
        Assert.Equal("Released", traceAlias.GetProperty("finalStatus").GetString());

        var summary = await Json(await admin.GetAsync(
            $"/api/quality/summary?productId={productId}&from={now - 3600_000}&to={now + 60_000}"));
        Assert.Equal(1, summary.GetProperty("productionUnits").GetInt32());
        Assert.Equal(1, summary.GetProperty("firstPassTotal").GetInt32());
        Assert.Equal(0, summary.GetProperty("firstPassPassed").GetInt32());
        Assert.Equal(1, summary.GetProperty("firstPassFailed").GetInt32());
        Assert.Equal(1, summary.GetProperty("finalProductPassed").GetInt32());
        Assert.Equal(1, summary.GetProperty("finalProductSettled").GetInt32());
        Assert.Equal(1.0, summary.GetProperty("finalProductYield").GetDouble());
        var defect = summary.GetProperty("byDefect").EnumerateArray().Single(x => x.GetProperty("defectCodeId").GetInt32() == codeId);
        Assert.Equal(2, defect.GetProperty("count").GetInt32());
        Assert.Equal(1, defect.GetProperty("uniqueUnits").GetInt32());
    }
}