using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

// 第 18 项验收：统一配置版本、发布前快照、差异页（对象|属性|原值|新值）、删除测点引用位置、
// 发布/回滚预检查、操作人与变更原因、回滚边界（不动历史数据/不执行控制动作）以及旧版本工程兼容。
public sealed class ConfigVersionAcceptanceTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public ConfigVersionAcceptanceTests(AuthorizationTests.Site site) => _site = site;

    private IDbContextFactory<ConfigDbContext> Factory(AuthorizationTests.Site? site = null) => (site ?? _site).Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime(AuthorizationTests.Site? site = null) => (site ?? _site).Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private static string U() => Guid.NewGuid().ToString("N")[..5];

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> Text(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    private static async Task<JsonObject> ExportAsync(HttpClient c) =>
        JsonNode.Parse(await (await c.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();

    private static JsonObject Item(JsonObject package, string section, string key) =>
        package["sections"]![section]!.AsArray().OfType<JsonObject>().Single(x => x["key"]!.GetValue<string>() == key);

    private static JsonElement PrecheckItem(JsonElement view, string key) =>
        view.GetProperty("precheck").GetProperty("items").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key);

    private static object ControlPointBody(int feedbackMs, string? permit = null, string? feedback = null) => new
    {
        requireConfirm = false, requireFreshReference = false, dualApproval = false, approvalTimeoutSec = 300,
        permitExpression = permit, permitMessage = (string?)null, limitMin = (double?)0, limitMax = (double?)100,
        maxStep = (double?)null, feedbackExpression = feedback, feedbackTimeoutMs = feedbackMs
    };

    private static object SpcBody(int areaId, int tagId, string name) => new
    {
        name, enabled = true, areaId, tagId, chartType = "Individuals", subgroupSize = 1,
        samplingIntervalSec = 86400, baselineSubgroups = 5, autoLimits = false,
        centerLine = 10.0, upperControlLimit = 13.0, lowerControlLimit = 7.0,
        specUpperLimit = 15.0, specLowerLimit = 5.0,
        ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
        ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
    };

    private static object AnnunciatorBody(int areaId, int tagId, string name) => new
    {
        name, areaId, enabled = true, latchMode = "Follow", silenceMinutes = 5,
        flashOnMs = 400, flashOffMs = 400, criticalFlashOnMs = 200, criticalFlashOffMs = 200, browserSound = true,
        outputs = new object[] { new { kind = "Horn", tagId, activeValue = 1.0, inactiveValue = 0.0, enabled = true } },
        levels = new object[]
        {
            new { level = "Critical", horn = true, beacon = false, towerRed = true, towerYellow = false, towerBlue = false, towerGreen = false, flash = true, soundKey = "critical" },
            new { level = "Warning", horn = true, beacon = true, towerRed = false, towerYellow = true, towerBlue = false, towerGreen = false, flash = true, soundKey = "warning" },
            new { level = "Info", horn = false, beacon = true, towerRed = false, towerYellow = false, towerBlue = true, towerGreen = false, flash = false, soundKey = "info" }
        }
    };

    [Fact]
    public async Task AnyTwoVersionsDiffShowsObjectPropertyOldValueNewValueAndVersionMetadata()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        var deviceName = "PLC01-" + u;
        var device = (await Ok(await admin.PostAsJsonAsync("/api/devices", new
        {
            name = deviceName, protocol = "ModbusTcp", host = "192.168.1.10", port = 1502, stationNumber = 1,
            byteOrder = "ABCD", pollIntervalMs = 500, timeoutMs = 500, enabled = false, areaId = _site.AreaA
        }))).GetProperty("id").GetInt32();
        var tempName = "温度01-" + u;
        var temp = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device, tempName)))).GetProperty("id").GetInt32();
        var motorName = "电机01-" + u;
        var motor = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device, motorName)))).GetProperty("id").GetInt32();
        var alarmMessage = "温度报警-" + u;
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId = temp, type = "High", threshold = 80.0, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = alarmMessage
        }));
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{motor}", ControlPointBody(3000)));
        await using (var db = await Factory().CreateDbContextAsync())
            await db.Tags.Where(x => x.Id == temp).ExecuteUpdateAsync(x => x.SetProperty(t => t.ScanRateMs, 500));

        var v1 = await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "差异基线" + u, reason = "首次投运基线" }));
        var v1Id = v1.GetProperty("id").GetInt32();
        Assert.Equal("首次投运基线", v1.GetProperty("changeReason").GetString());
        Assert.Equal("admin", v1.GetProperty("createdBy").GetString());

        // 模拟随后发生的四类配置变化，覆盖建议差异页的四行示例。
        await using (var db = await Factory().CreateDbContextAsync())
        {
            await db.Devices.Where(x => x.Id == device).ExecuteUpdateAsync(x => x
                .SetProperty(d => d.Host, "192.168.1.20")
                .SetProperty(d => d.PollIntervalMs, 100));
            await db.Tags.Where(x => x.Id == temp).ExecuteUpdateAsync(x => x.SetProperty(t => t.ScanRateMs, 100));
            await db.AlarmRules.Where(x => x.Message == alarmMessage).ExecuteUpdateAsync(x => x.SetProperty(r => r.Threshold, 85.0));
            await db.ControlPoints.Where(x => x.TagId == motor).ExecuteUpdateAsync(x => x.SetProperty(p => p.FeedbackTimeoutMs, 5000));
        }
        var v2Reason = "工艺参数调整" + u;
        var v2 = await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "差异目标" + u, reason = v2Reason }));
        var v2Id = v2.GetProperty("id").GetInt32();
        Assert.Equal(v1Id, v2.GetProperty("previousVersionId").GetInt32());
        Assert.Equal("admin", v2.GetProperty("createdBy").GetString());

        // 任意两个版本比较：旧→新、新→旧以及旧→当前，差异页逐属性返回 对象 | 属性 | 原值 | 新值。
        var diff = await Ok(await admin.GetAsync($"/api/project/diff?from={v1Id}&to={v2Id}"));
        var rows = diff.GetProperty("changeRows").EnumerateArray().ToList();
        JsonElement Row(string objectName, string property) => rows.Single(x =>
            x.GetProperty("object").GetString() == objectName && x.GetProperty("property").GetString() == property);

        var host = Row(deviceName, "host");
        Assert.Equal("IP地址", host.GetProperty("propertyLabel").GetString());
        Assert.Equal("192.168.1.10", host.GetProperty("oldValue").GetString());
        Assert.Equal("192.168.1.20", host.GetProperty("newValue").GetString());

        var scan = Row(tempName, "scanRateMs");
        Assert.Equal("采集周期", scan.GetProperty("propertyLabel").GetString());
        Assert.Equal("500", scan.GetProperty("oldValue").GetString());
        Assert.Equal("100", scan.GetProperty("newValue").GetString());

        var threshold = Row(alarmMessage, "threshold");
        Assert.Equal("上限", threshold.GetProperty("propertyLabel").GetString());
        Assert.Equal("80", threshold.GetProperty("oldValue").GetString());
        Assert.Equal("85", threshold.GetProperty("newValue").GetString());

        var feedback = Row(motorName, "feedbackTimeoutMs");
        Assert.Equal("反馈超时", feedback.GetProperty("propertyLabel").GetString());
        Assert.Equal("3000", feedback.GetProperty("oldValue").GetString());
        Assert.Equal("5000", feedback.GetProperty("newValue").GetString());

        var reverse = await Ok(await admin.GetAsync($"/api/project/diff?from={v2Id}&to={v1Id}"));
        var reverseHost = reverse.GetProperty("changeRows").EnumerateArray().Single(x =>
            x.GetProperty("object").GetString() == deviceName && x.GetProperty("property").GetString() == "host");
        Assert.Equal("192.168.1.20", reverseHost.GetProperty("oldValue").GetString());
        Assert.Equal("192.168.1.10", reverseHost.GetProperty("newValue").GetString());

        var current = await Ok(await admin.GetAsync($"/api/project/diff?from={v1Id}&to=current"));
        Assert.Contains(current.GetProperty("changeRows").EnumerateArray(), x =>
            x.GetProperty("object").GetString() == deviceName && x.GetProperty("property").GetString() == "host"
            && x.GetProperty("newValue").GetString() == "192.168.1.20");

        // 版本历史支持按变更原因检索，返回操作人与版本链。
        var page = await Ok(await admin.GetAsync($"/api/project/versions?reason={Uri.EscapeDataString(v2Reason)}"));
        var item = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == v2Id);
        Assert.Equal(v2Reason, item.GetProperty("changeReason").GetString());
        Assert.Equal(v1Id, item.GetProperty("previousVersionId").GetInt32());
        Assert.Equal("admin", item.GetProperty("createdBy").GetString());

        // 快照写差分审计，自动记录操作人与变更原因。
        var log = await _site.LastLogAsync(x => x.Action == $"创建配置快照：差异目标{u}");
        Assert.NotNull(log);
        Assert.Equal(v2Reason, log!.Reason);
        Assert.Equal("admin", log.UserName);
        Assert.Contains(v2Reason, log.Details);
        Assert.Contains("operatorName", log.Details);
    }

    [Fact]
    public async Task DeletingReferencedTagListsAllReferenceLocationsAndRollbackIsBlockedByResidualReferences()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();
        // 产品与工艺单元先于基线存在，避免回滚时删产品/单元的外键冲突掩盖测点引用预检查。
        var productId = (await Ok(await admin.PostAsJsonAsync("/api/oee/products", new { name = "引用产品" + u, code = "", areaId = _site.AreaA, idealCycleSec = 60, ratedUnitsPerHour = (double?)null, description = "" }))).GetProperty("id").GetInt32();
        var unitId = (await Ok(await admin.PostAsJsonAsync("/api/process-units", new { name = "引用单元" + u, areaId = _site.AreaA, description = "", equipmentModules = Array.Empty<string>() }))).GetProperty("id").GetInt32();
        var baselineId = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "引用检查基线" + u, reason = "引用检查基线" }))).GetProperty("id").GetInt32();

        var device = (await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest("引用设备" + u, _site.AreaA)))).GetProperty("id").GetInt32();
        var tagName = "被引用点" + u;
        var tag = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(device, tagName)))).GetProperty("id").GetInt32();

        var screenName = "引用画面" + u;
        var screen = (await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = screenName }))).GetProperty("id").GetInt32();
        var document = new { schemaVersion = 1, width = 800, height = 600, background = "#101b2d", nodes = new object[] { new { id = "n1", type = "value", x = 10, y = 10, width = 100, height = 40, tagId = tag } } };
        await Ok(await admin.PutAsJsonAsync($"/api/screens/{screen}", new { name = screenName, document, revision = 1 }));

        var ruleMessage = "引用报警" + u;
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId = tag, type = "High", threshold = 80.0, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = ruleMessage }));
        var sequenceName = "引用顺控" + u;
        await Ok(await admin.PostAsJsonAsync("/api/control/sequences", new { name = sequenceName, areaId = _site.AreaA, dualApproval = false, steps = new[] { new { id = "s1", type = "write", name = "写入", tagId = tag, value = 1.0, next = (string?)null, onFailure = (string?)null, onFailureGoto = (string?)null, confirmExpression = (string?)null, timeoutMs = 500, delayMs = 0 } } }));
        var recipeName = "引用配方" + u;
        await Ok(await admin.PostAsJsonAsync("/api/recipes/templates", new { name = recipeName, areaId = _site.AreaA, dualApproval = false, parameters = new[] { new { key = "temp", name = "温度", tagId = tag, unit = "℃", min = 0.0, max = 100.0 } } }));
        await Ok(await admin.PutAsJsonAsync($"/api/control/points/{tag}", ControlPointBody(10000, permit: $"#{tag} >= 0")));
        var jobName = "引用计算" + u;
        await Ok(await admin.PostAsJsonAsync("/api/calc-jobs", new { name = jobName, kind = "Accumulator", areaId = _site.AreaA, inputTagId = tag, mode = "Flow", factor = 1, resetPeriod = "Day", unit = "m³" }));
        var reportName = "引用报表" + u;
        await Ok(await admin.PostAsJsonAsync("/api/report-templates", new { name = reportName, period = "Day", areaId = _site.AreaA, columns = new object[] { new { key = "q", title = "温度", kind = "TagAvg", tagId = tag, decimals = 1 } } }));
        var panelName = "引用声光" + u;
        await Ok(await admin.PostAsJsonAsync("/api/annunciators", AnnunciatorBody(_site.AreaA, tag, panelName)));
        var spcName = "引用SPC" + u;
        await Ok(await admin.PostAsJsonAsync("/api/spc/charts", SpcBody(_site.AreaA, tag, spcName)));

        var triggerTag = (await Ok(await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = device, name = "追溯触发" + u, area = "HoldingRegister", address = _site.NextTagAddress(),
            dataType = "UInt16", scale = 1, offset = 0, writable = true, archiveMode = "None", deadband = 0, archivePeriodSec = 600
        }))).GetProperty("id").GetInt32();
        var traceName = "引用追溯" + u;
        await Ok(await admin.PostAsJsonAsync("/api/traceability/jobs", new
        {
            name = traceName, enabled = false, triggerTagId = triggerTag, snSource = "WebScan", snTagIds = Array.Empty<int>(),
            fields = new[] { new TraceabilityField("Inspection", tag, new(1, 2)) }, revision = 0, duplicateCheckEnabled = true
        }));

        var standardName = "引用检验标准" + u;
        await Ok(await admin.PostAsJsonAsync("/api/quality/standards", new
        {
            name = standardName, productId, processUnitId = unitId, description = "", items = new[]
            {
                new { seq = 1, name = "温度", unit = "℃", nominal = 50.0, lowerTolerance = -1.0, upperTolerance = 1.0, required = true, method = "仪表", tagId = (int?)tag, description = "" }
            }
        }));
        var lineName = "引用产线" + u;
        await using (var db = await Factory().CreateDbContextAsync())
        {
            db.ProductionLines.Add(new ProductionLine { Name = lineName, AreaId = _site.AreaA, StateTagId = tag, GoodCountTagId = tag, RejectCountTagId = tag, TotalCountTagId = tag, IdealCycleSec = 60, Enabled = false });
            await db.SaveChangesAsync();
        }

        // 单点引用查询与直接删除都必须列出全部引用位置，而不是只报第一个。
        var usage = await Ok(await admin.GetAsync($"/api/tags/{tag}/usage"));
        var categories = usage.GetProperty("references").EnumerateArray().Select(x => x.GetProperty("category").GetString()).ToHashSet();
        foreach (var expected in new[] { "screenDraft", "alarmRule", "sequence", "recipe", "controlPoint", "calcJob", "reportTemplate", "productionLine", "annunciator", "spcChart", "traceabilityJob", "qualityStandard" })
            Assert.Contains(expected, categories);

        var delete = await admin.DeleteAsync($"/api/tags/{tag}");
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
        var deleteText = await Text(delete);
        Assert.Contains("仍被", deleteText);
        foreach (var location in new[] { "画面草稿", "报警规则", "顺控", "配方模板", "控制策略", "计算任务", "报表模板", "产线", "声光面板", "SPC 控制图", "追溯任务", "检验标准" })
            Assert.Contains(location, deleteText);
        foreach (var name in new[] { screenName, ruleMessage, sequenceName, recipeName, jobName, reportName, panelName, spcName, traceName, standardName, lineName })
            Assert.Contains(name, deleteText);
        await using (var db = await Factory().CreateDbContextAsync()) Assert.True(await db.Tags.AnyAsync(x => x.Id == tag));

        // 回滚到基线时，包外模块（产线/SPC/追溯/检验标准）仍在引用该测点：回滚预检查阻断并列出全部残留引用位置。
        var preview = await Ok(await admin.PostAsync($"/api/project/versions/{baselineId}/rollback/preview", null));
        var errors = preview.GetProperty("errors").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Contains(errors, x => x.Contains("测点仍被") && x.Contains("引用"));
        var blocked = preview.GetProperty("deletedTagReferences").EnumerateArray().Single(x => x.GetProperty("tagName").GetString() == tagName);
        var refs = blocked.GetProperty("references").EnumerateArray().ToList();
        var residualCategories = refs.Select(x => x.GetProperty("category").GetString()).ToHashSet();
        // 包内模块（画面/报警/顺控/配方/控制策略/计算任务/报表/产线/声光面板）会随回滚先被删除，
        // 包外模块（SPC/追溯/检验标准）残留引用必须阻断删除并全部列出。
        Assert.Contains("spcChart", residualCategories);
        Assert.Contains("traceabilityJob", residualCategories);
        Assert.Contains("qualityStandard", residualCategories);
        Assert.True(refs.Count >= 3);
        Assert.All(refs, r => Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("categoryLabel").GetString())));
        Assert.All(refs, r => Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("name").GetString())));
        Assert.True(blocked.GetProperty("locations").GetArrayLength() >= 3);

        var precheck = preview.GetProperty("precheck");
        Assert.False(precheck.GetProperty("passed").GetBoolean());
        var tagRefItem = PrecheckItem(preview, "tag.references");
        Assert.False(tagRefItem.GetProperty("passed").GetBoolean());
        Assert.True(tagRefItem.GetProperty("blocking").GetBoolean());
        Assert.Contains(tagName, tagRefItem.GetProperty("detail").GetString());
        Assert.False(PrecheckItem(preview, "validation").GetProperty("passed").GetBoolean());

        var apply = await admin.PostAsJsonAsync($"/api/project/versions/{baselineId}/rollback", new
        {
            baseSha = preview.GetProperty("baseSha").GetString(), previewToken = preview.GetProperty("previewToken").GetString(), reason = "引用阻断回滚" + u
        });
        Assert.Equal(HttpStatusCode.BadRequest, apply.StatusCode);
        await using (var db = await Factory().CreateDbContextAsync())
        {
            Assert.True(await db.Tags.AnyAsync(x => x.Id == tag));
            Assert.True(await db.Devices.AnyAsync(x => x.Id == device));
        }
    }

    [Fact]
    public async Task InvalidPackageCannotBePublishedAndFailedRuntimeReloadKeepsOldConfigurationRunning()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();

        // 不支持的 format 直接拒绝，不生成版本。
        int versionCount;
        await using (var db = await Factory().CreateDbContextAsync()) versionCount = await db.ConfigVersions.CountAsync();
        var unsupported = await admin.PostAsJsonAsync("/api/project/import/preview", new { package = new JsonObject { ["format"] = 99 }, resolution = "Skip" });
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        Assert.Contains("不受支持", await Text(unsupported));
        await using (var db = await Factory().CreateDbContextAsync()) Assert.Equal(versionCount, await db.ConfigVersions.CountAsync());

        // 不合法配置：预览标出错误且预检查阻断；带预览凭据发布也被拒绝，不产生新版本、不改当前配置。
        await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "非法发布基线" + u, reason = "非法发布基线" }));
        await using (var db = await Factory().CreateDbContextAsync()) versionCount = await db.ConfigVersions.CountAsync();
        var package = await ExportAsync(admin);
        var devices = package["sections"]!["devices"]!.AsArray();
        var extra = (JsonObject)Item(package, "devices", "A区设备").DeepClone();
        extra["key"] = "新设备" + u;
        extra["data"]!["name"] = "新设备" + u;
        devices.Add(extra);
        var badRule = (JsonObject?)package["sections"]!["alarmRules"]!.AsArray().FirstOrDefault()?.DeepClone() ?? new JsonObject();
        if (badRule.Count == 0)
        {
            badRule = new JsonObject
            {
                ["key"] = "x|High|9",
                ["areas"] = new JsonArray("A车间"),
                ["data"] = new JsonObject { ["tagRef"] = "不存在/测点", ["type"] = "High", ["threshold"] = 1, ["level"] = "Warning", ["enabled"] = true, ["message"] = "坏规则" + u }
            };
        }
        badRule["key"] = "不存在/测点|High|99";
        badRule["data"]!["tagRef"] = "不存在/测点";
        badRule["data"]!["message"] = "坏规则" + u;
        package["sections"]!["alarmRules"]!.AsArray().Add(badRule);

        var preview = await Ok(await admin.PostAsJsonAsync("/api/project/import/preview", new { package, resolution = "Skip", reason = "尝试发布非法配置" + u }));
        var previewErrors = preview.GetProperty("errors").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Contains(previewErrors, x => x.Contains("不存在/测点"));
        Assert.False(preview.GetProperty("precheck").GetProperty("passed").GetBoolean());
        Assert.False(PrecheckItem(preview, "validation").GetProperty("passed").GetBoolean());
        Assert.Equal("尝试发布非法配置" + u, preview.GetProperty("changeReason").GetString());
        Assert.Equal("admin", preview.GetProperty("operatorName").GetString());

        var failed = await admin.PostAsJsonAsync("/api/project/import", new
        {
            package, resolution = "Skip", baseSha = preview.GetProperty("baseSha").GetString(),
            previewToken = preview.GetProperty("previewToken").GetString(), reason = "尝试发布非法配置" + u
        });
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        var failedBody = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(failedBody.GetProperty("precheck").GetProperty("passed").GetBoolean());
        await using (var db = await Factory().CreateDbContextAsync())
        {
            Assert.Equal(versionCount, await db.ConfigVersions.CountAsync());
            Assert.False(await db.Devices.AnyAsync(x => x.Name == "新设备" + u));
            Assert.False(await db.AlarmRules.AnyAsync(x => x.Message == "坏规则" + u));
            Assert.True(await db.Devices.AnyAsync(x => x.Id == _site.DeviceA));
        }
        var snapshot = _site.Services.GetRequiredService<IConfigSnapshot>();
        Assert.True(snapshot.TryGetDevice(_site.DeviceA, out _)); // 不合法配置被拒后原配置继续运行

        // 运行时重载失败：配置已保存为新版本，但旧快照继续运行；随后可重试生效。
        var failingSite = new FailingReloadSite();
        await failingSite.InitializeAsync();
        try
        {
            var failingAdmin = await failingSite.ClientAsync("admin");
            var baseline = (await Ok(await failingAdmin.PostAsJsonAsync("/api/project/versions", new { note = "重载失败基线" + u, reason = "重载失败基线" }))).GetProperty("id").GetInt32();
            var tempDeviceName = "待回滚设备" + u;
            var tempDevice = (await Ok(await failingAdmin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(tempDeviceName, failingSite.AreaA)))).GetProperty("id").GetInt32();
            var failingSnapshot = (FailingReloadSnapshot)failingSite.Services.GetRequiredService<IConfigSnapshot>();
            await failingSnapshot.ReloadAsync();
            Assert.True(failingSnapshot.TryGetDevice(tempDevice, out _));
            var rollbackPreview = await Ok(await failingAdmin.PostAsync($"/api/project/versions/{baseline}/rollback/preview", null));
            failingSnapshot.FailReload = true;
            var failedReload = await Ok(await failingAdmin.PostAsJsonAsync($"/api/project/versions/{baseline}/rollback", new
            {
                baseSha = rollbackPreview.GetProperty("baseSha").GetString(), previewToken = rollbackPreview.GetProperty("previewToken").GetString(), reason = "回滚重载失败" + u
            }));
            Assert.True(failedReload.GetProperty("versionId").GetInt32() > 0);
            Assert.Equal("runtime", failedReload.GetProperty("publish").GetProperty("stage").GetString());
            Assert.False(failedReload.GetProperty("status").GetProperty("runtimeLoaded").GetBoolean());
            Assert.True(failedReload.GetProperty("precheck").GetProperty("guarantees").GetProperty("historyUntouched").GetBoolean());
            Assert.False(failedReload.GetProperty("precheck").GetProperty("guarantees").GetProperty("controlActionsExecuted").GetBoolean());
            Assert.True(failingSnapshot.TryGetDevice(tempDevice, out _)); // 旧配置快照仍在运行
            await using (var db = await Factory(failingSite).CreateDbContextAsync())
                Assert.False(await db.Devices.AnyAsync(x => x.Name == tempDeviceName));

            failingSnapshot.FailReload = false;
            var retried = await Ok(await failingAdmin.PostAsync($"/api/project/versions/{failedReload.GetProperty("versionId").GetInt32()}/publish", null));
            Assert.Equal("done", retried.GetProperty("stage").GetString());
            Assert.False(failingSnapshot.TryGetDevice(tempDevice, out _)); // 重试成功后新快照生效
        }
        finally { await failingSite.DisposeAsync(); }
    }

    [Fact]
    public async Task LegacyPackagesAndStoredVersionsAreCompatibleAndRollbackDoesNotTouchHistoryOrControlActions()
    {
        var admin = await _site.ClientAsync("admin");
        var u = U();

        // 旧版本工程包：缺少 format、缺少新分区、旧布局只有 document、报警规则无稳定键。
        var tagName = "旧规则点" + u;
        var tag = (await Ok(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagName)))).GetProperty("id").GetInt32();
        var ruleMessage = "旧规则" + u;
        await Ok(await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId = tag, type = "High", threshold = 66.0, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = ruleMessage }));
        var layoutName = "旧布局" + u;
        await using (var db = await Factory().CreateDbContextAsync())
        {
            db.HmiLayouts.Add(new HmiLayout
            {
                Name = layoutName,
                DocumentJson = JsonSerializer.Serialize(new HmiLayoutDocument
                {
                    Monitors = [new HmiMonitor { Name = "主屏", Regions = [new HmiRegion { Id = "r1", Kind = "alarmList", Title = "报警列表", ColSpan = 12, RowSpan = 12 }] }]
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
            await db.SaveChangesAsync();
        }

        var legacy = await ExportAsync(admin);
        legacy.Remove("format");
        if (legacy["sections"] is not JsonObject legacySections) throw new InvalidOperationException("legacy package sections missing");
        var empty = legacySections.FirstOrDefault(kv => kv.Key != "areas" && kv.Value is JsonArray arr && arr.Count == 0);
        if (empty.Key is not null) legacySections.Remove(empty.Key);
        var ruleItem = legacy["sections"]!["alarmRules"]!.AsArray().OfType<JsonObject>().Single(x => x["data"]!["message"]?.GetValue<string>() == ruleMessage);
        var legacyRuleKey = $"A区设备/{tagName}|High|1";
        ruleItem["key"] = legacyRuleKey;
        ruleItem["data"]!.AsObject().Remove("key");
        var layoutData = Item(legacy, "hmiLayouts", layoutName)["data"]!.AsObject();
        var legacyDocument = layoutData["draft"]?.DeepClone() ?? new JsonObject();
        foreach (var key in layoutData.Select(x => x.Key).ToList()) layoutData.Remove(key);
        layoutData["name"] = layoutName;
        layoutData["document"] = legacyDocument;

        var legacyJson = legacy.ToJsonString();
        var legacyPreview = await Ok(await admin.PostAsJsonAsync("/api/project/import/preview", new { package = legacy, resolution = "Overwrite", reason = "兼容旧工程包" + u }));
        Assert.Empty(legacyPreview.GetProperty("errors").EnumerateArray());
        var upgrades = legacyPreview.GetProperty("compatibilityUpgrades").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Contains(upgrades, x => x.Contains("缺少 format"));
        Assert.Contains(upgrades, x => x.Contains("报警规则"));
        Assert.Contains(upgrades, x => x.Contains("运行布局"));
        Assert.True(PrecheckItem(legacyPreview, "package.compatibility").GetProperty("passed").GetBoolean());
        Assert.Contains("旧版", PrecheckItem(legacyPreview, "package.compatibility").GetProperty("detail").GetString());

        var legacyReason = "兼容旧版本工程导入" + u;
        var imported = await Ok(await admin.PostAsJsonAsync("/api/project/import", new
        {
            package = legacy, resolution = "Overwrite", baseSha = legacyPreview.GetProperty("baseSha").GetString(),
            previewToken = legacyPreview.GetProperty("previewToken").GetString(), reason = legacyReason
        }));
        var importedId = imported.GetProperty("versionId").GetInt32();
        Assert.True(importedId > 0);
        Assert.Equal(legacyReason, imported.GetProperty("changeReason").GetString());
        Assert.Equal("admin", imported.GetProperty("operatorName").GetString());
        Assert.Contains(imported.GetProperty("compatibilityUpgrades").EnumerateArray(), x => x.GetString()!.Contains("缺少 format"));
        var importLog = await _site.LastLogAsync(x => x.Action == "导入工程并发布" && x.Reason == legacyReason);
        Assert.NotNull(importLog);
        Assert.Equal("admin", importLog!.UserName);
        Assert.Contains(legacyReason, importLog.Details);
        await using (var db = await Factory().CreateDbContextAsync())
        {
            var version = await db.ConfigVersions.AsNoTracking().SingleAsync(x => x.Id == importedId);
            Assert.Equal(legacyReason, version.ChangeReason);
            Assert.Equal("admin", version.CreatedBy);
            Assert.NotNull(version.PreviousVersionId);
        }

        // 旧格式版本快照（保存时即无 format/旧布局/旧规则键）仍可通过完整性校验并参与回滚比较。
        var rawHash = ProjectFormat.RawContentHash(legacyJson);
        Assert.NotNull(rawHash);
        int legacyVersionId;
        await using (var db = await Factory().CreateDbContextAsync())
        {
            var parsed = ProjectFormat.Parse(legacyJson);
            var version = new ConfigVersion
            {
                Kind = "manual", Note = "旧格式版本" + u, ChangeReason = "旧版本保存", CreatedTs = ScadaTime.NowMs(),
                CreatedBy = "legacy", ContentSha256 = rawHash!, PackageJson = legacyJson,
                SummaryJson = JsonSerializer.Serialize(ProjectFormat.Summary(parsed))
            };
            db.ConfigVersions.Add(version);
            await db.SaveChangesAsync();
            legacyVersionId = version.Id;
        }
        var legacyRollback = await Ok(await admin.PostAsync($"/api/project/versions/{legacyVersionId}/rollback/preview", null));
        var integrity = PrecheckItem(legacyRollback, "version.integrity");
        Assert.True(integrity.GetProperty("passed").GetBoolean());
        Assert.Contains("SHA-256", integrity.GetProperty("detail").GetString());

        // 回滚边界：只恢复配置，不删除/改写历史与生产数据，也不自动执行任何控制动作。
        var baseId = (await Ok(await admin.PostAsJsonAsync("/api/project/versions", new { note = "回滚边界基线" + u, reason = "回滚边界基线" }))).GetProperty("id").GetInt32();
        var tempDeviceName = "回滚临时设备" + u;
        await Ok(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(tempDeviceName, _site.AreaA)));
        // 故意不再手动快照：当前配置已偏离最新版本，回滚发布前应自动生成 pre-rollback 快照。

        var now = ScadaTime.NowMs();
        var alarmMessage = "历史报警" + u;
        var downloadName = "历史配方" + u;
        var sequenceName = "历史顺控" + u;
        Guid controlRequestId;
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            runtime.AlarmEvents.Add(new AlarmEvent { TagId = _site.TagA, DeviceId = _site.DeviceA, StartTs = now - 10_000, EndTs = now - 5_000, Message = alarmMessage, Level = AlarmLevel.Warning });
            runtime.RecipeDownloads.Add(new RecipeDownload
            {
                RecipeId = 88001, RecipeName = downloadName, Version = 1, TemplateId = 1, AreaId = _site.AreaA,
                Status = RecipeDownloadStatus.Completed, RequestedBy = "admin", CreatedTs = now - 9_000, Written = 1, ResultsJson = "[]"
            });
            runtime.ControlSequenceRuns.Add(new ControlSequenceRun
            {
                SequenceId = 88002, SequenceName = sequenceName, AreaId = _site.AreaA, Status = ControlRunStatus.Completed,
                StartedTs = now - 8_000, StartedBy = "admin", StepsJson = "[]"
            });
            controlRequestId = Guid.NewGuid();
            runtime.ControlRequests.Add(new ControlRequest
            {
                Id = controlRequestId, Kind = "command", TagId = _site.TagA, Value = 1, Source = "test",
                RequestedByUserId = 1, RequestedBy = "admin", RequestedTs = now - 7_000, ExpiresTs = now - 1_000, Status = ControlRequestStatus.Executed
            });
            runtime.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = Guid.NewGuid(), DeviceId = _site.DeviceA, TagId = _site.TagA, Value = 1,
                UserName = "admin", State = "Done", CreatedTs = now - 6_000
            });
            await runtime.SaveChangesAsync();
        }

        var rollbackPreview = await Ok(await admin.PostAsync($"/api/project/versions/{baseId}/rollback/preview", null));
        Assert.Empty(rollbackPreview.GetProperty("errors").EnumerateArray());
        var rollbackReason = "回滚到投运基线" + u;
        var rolled = await Ok(await admin.PostAsJsonAsync($"/api/project/versions/{baseId}/rollback", new
        {
            baseSha = rollbackPreview.GetProperty("baseSha").GetString(),
            previewToken = rollbackPreview.GetProperty("previewToken").GetString(),
            reason = rollbackReason
        }));
        Assert.Equal(rollbackReason, rolled.GetProperty("changeReason").GetString());
        Assert.Equal("admin", rolled.GetProperty("operatorName").GetString());
        var guarantees = rolled.GetProperty("precheck").GetProperty("guarantees");
        Assert.True(guarantees.GetProperty("historyUntouched").GetBoolean());
        Assert.True(guarantees.GetProperty("productionDataUntouched").GetBoolean());
        Assert.False(guarantees.GetProperty("controlActionsExecuted").GetBoolean());
        Assert.True(PrecheckItem(rolled, "rollback.boundaries").GetProperty("passed").GetBoolean());
        Assert.True(PrecheckItem(rolled, "operator.audit").GetProperty("passed").GetBoolean());
        Assert.Contains(rollbackReason, PrecheckItem(rolled, "operator.audit").GetProperty("detail").GetString());
        Assert.Contains("admin", PrecheckItem(rolled, "operator.audit").GetProperty("detail").GetString());

        await using (var db = await Factory().CreateDbContextAsync())
        {
            Assert.False(await db.Devices.AnyAsync(x => x.Name == tempDeviceName));
            var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id).Take(2).ToListAsync();
            Assert.Equal("rollback", latest[0].Kind);
            Assert.Equal(rollbackReason, latest[0].ChangeReason);
            Assert.Equal("admin", latest[0].CreatedBy);
            Assert.Equal("pre-rollback", latest[1].Kind);
            Assert.Equal(latest[1].Id, latest[0].PreviousVersionId);
            Assert.StartsWith("发布前自动快照：", latest[1].ChangeReason);
        }
        var rollbackLog = await _site.LastLogAsync(x => x.Action == $"回滚到配置版本 #{baseId}" && x.Reason == rollbackReason);
        Assert.NotNull(rollbackLog);
        Assert.Equal(rollbackReason, rollbackLog!.Reason);
        Assert.Equal("admin", rollbackLog.UserName);
        Assert.Contains(rollbackReason, rollbackLog.Details);
        Assert.Contains("operatorName", rollbackLog.Details);

        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            // 历史与生产数据原样保留。
            var alarm = await runtime.AlarmEvents.AsNoTracking().SingleAsync(x => x.Message == alarmMessage);
            Assert.Equal(_site.TagA, alarm.TagId);
            Assert.Equal(now - 5_000, alarm.EndTs);
            Assert.Null(alarm.AckTs);
            var download = await runtime.RecipeDownloads.AsNoTracking().SingleAsync(x => x.RecipeName == downloadName);
            Assert.Equal(RecipeDownloadStatus.Completed, download.Status);
            var sequence = await runtime.ControlSequenceRuns.AsNoTracking().SingleAsync(x => x.SequenceName == sequenceName);
            Assert.Equal(ControlRunStatus.Completed, sequence.Status);
            // 控制账本未因回滚新增任何控制动作。
            Assert.Equal(1, await runtime.ControlRequests.AsNoTracking().CountAsync(x => x.Id == controlRequestId));
            Assert.Equal(ControlRequestStatus.Executed, (await runtime.ControlRequests.AsNoTracking().SingleAsync(x => x.Id == controlRequestId)).Status);
            Assert.Equal(1, await runtime.ControlSequenceRuns.AsNoTracking().CountAsync(x => x.SequenceName == sequenceName));
            Assert.Equal(1, await runtime.RecipeDownloads.AsNoTracking().CountAsync(x => x.RecipeName == downloadName));
            Assert.Equal(1, await runtime.LocalControlCommands.AsNoTracking().CountAsync(x => x.DeviceId == _site.DeviceA && x.TagId == _site.TagA && x.CreatedTs == now - 6_000));
        }
    }

    private sealed class FailingReloadSite : AuthorizationTests.Site
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.RemoveAll<IConfigSnapshot>();
            services.AddSingleton<IConfigSnapshot>(sp => new FailingReloadSnapshot(
                new ConfigSnapshot(sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>())));
        }
    }

    private sealed class FailingReloadSnapshot(IConfigSnapshot inner) : IConfigSnapshot
    {
        public bool FailReload { get; set; }
        public IReadOnlyList<Device> Devices => inner.Devices;
        public IReadOnlyList<Tag> Tags => inner.Tags;
        public IReadOnlyList<Area> Areas => inner.Areas;
        public IReadOnlyList<AlarmRule> AlarmRules => inner.AlarmRules;
        public int Version => inner.Version;
        public int CollectionVersion => inner.CollectionVersion;
        public int AlarmVersion => inner.AlarmVersion;
        public int AddressSpaceVersion => inner.AddressSpaceVersion;
        public long LoadedAt => inner.LoadedAt;
        public Task ReloadAsync(CancellationToken cancellationToken = default) =>
            FailReload ? throw new InvalidOperationException("模拟运行时重载失败") : inner.ReloadAsync(cancellationToken);
        public bool TryGetTag(int tagId, out Tag tag) => inner.TryGetTag(tagId, out tag);
        public bool TryGetDevice(int deviceId, out Device device) => inner.TryGetDevice(deviceId, out device);
        public IReadOnlyList<Tag> TagsOfDevice(int deviceId) => inner.TagsOfDevice(deviceId);
        public bool TryGetArea(int areaId, out Area area) => inner.TryGetArea(areaId, out area);
    }
}