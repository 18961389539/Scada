using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class ProjectAcceptanceSite : AuthorizationTests.Site
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IProjectAcceptanceSystemProbe>(new FixedSystemProbe());
    }

    private sealed class FixedSystemProbe : IProjectAcceptanceSystemProbe
    {
        public ProjectAcceptanceSystemMetrics Capture(string dataRoot, string historyRoot) =>
            new(3.5, 8, 16L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024,
                100L * 1024 * 1024 * 1024, 60L * 1024 * 1024 * 1024,
                100L * 1024 * 1024 * 1024, 60L * 1024 * 1024 * 1024);
    }
}

public sealed class ProjectAcceptanceTests(ProjectAcceptanceSite site) : IClassFixture<ProjectAcceptanceSite>
{
    private static readonly string[] AllStatuses =
    [
        ProjectAcceptanceStatus.Pass, ProjectAcceptanceStatus.Warning,
        ProjectAcceptanceStatus.NotExecuted, ProjectAcceptanceStatus.NotApplicable, ProjectAcceptanceStatus.Fail
    ];

    private readonly ProjectAcceptanceSite _site = site;

    private async Task<JsonElement> RunAsync(HttpClient client, string? phase = null)
    {
        var url = string.IsNullOrEmpty(phase) ? "/api/project-acceptance/runs" : $"/api/project-acceptance/runs?phase={phase}";
        var response = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task RunChecksAllCategoriesReadOnlyAndReportsProjectMetadata()
    {
        var admin = await _site.ClientAsync("admin");
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        int requestsBefore, commandsBefore;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            requestsBefore = await runtime.ControlRequests.CountAsync();
            commandsBefore = await runtime.GatewayCommands.CountAsync();
        }

        var report = await RunAsync(admin);

        Assert.StartsWith("AR", report.GetProperty("id").GetString());
        Assert.Equal("acceptance", report.GetProperty("kind").GetString());
        Assert.Equal("fat", report.GetProperty("phase").GetString());
        Assert.True(report.GetProperty("readOnly").GetBoolean());
        Assert.Equal("admin", report.GetProperty("checkedBy").GetString());
        Assert.Equal(ProductVersion.Current, report.GetProperty("productVersion").GetString());
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("projectName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("configVersion").GetString()));
        Assert.True(report.GetProperty("checkedTs").GetInt64() > 0);
        Assert.Equal(64, report.GetProperty("snapshotHash").GetString()!.Length);
        Assert.Equal(64, report.GetProperty("configHash").GetString()!.Length);
        Assert.Equal(64, report.GetProperty("dataHash").GetString()!.Length);
        Assert.Equal(64, report.GetProperty("resultHash").GetString()!.Length);

        // 验收结果与软件版本、配置版本及指纹绑定。
        var binding = report.GetProperty("binding");
        Assert.Equal(ProductVersion.Current, binding.GetProperty("softwareVersion").GetString());
        Assert.Equal(report.GetProperty("configVersion").GetString(), binding.GetProperty("configVersion").GetString());
        Assert.Equal(report.GetProperty("configContentHash").GetString(), binding.GetProperty("configContentHash").GetString());
        Assert.Equal(report.GetProperty("configHash").GetString(), binding.GetProperty("configHash").GetString());
        Assert.Equal(report.GetProperty("snapshotHash").GetString(), binding.GetProperty("snapshotHash").GetString());
        Assert.Equal(report.GetProperty("dataHash").GetString(), binding.GetProperty("dataHash").GetString());
        Assert.Equal(report.GetProperty("resultHash").GetString(), binding.GetProperty("resultHash").GetString());

        var categories = report.GetProperty("categories").EnumerateArray().ToList();
        Assert.Equal(11, categories.Count);
        var checks = categories.SelectMany(category => category.GetProperty("checks").EnumerateArray()).ToList();
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, checks.Count);
        Assert.Equal(36, checks.Count);
        Assert.All(checks, check => Assert.True(check.GetProperty("readOnly").GetBoolean()));
        Assert.All(checks, check => Assert.Contains(check.GetProperty("status").GetString(), AllStatuses));
        foreach (var category in categories)
        {
            var categoryChecks = category.GetProperty("checks").EnumerateArray().ToList();
            var statuses = categoryChecks.Select(check => check.GetProperty("status").GetString()!).ToList();
            var expected = statuses.Aggregate(ProjectAcceptanceStatus.NotApplicable, ProjectAcceptanceStatus.Worst);
            Assert.Equal(expected, category.GetProperty("status").GetString());
            Assert.All(categoryChecks, check =>
            {
                Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("summary").GetString()));
                foreach (var finding in check.GetProperty("findings").EnumerateArray())
                {
                    Assert.False(string.IsNullOrWhiteSpace(finding.GetProperty("targetType").GetString()));
                    Assert.False(string.IsNullOrWhiteSpace(finding.GetProperty("linkPath").GetString()));
                    Assert.False(string.IsNullOrWhiteSpace(finding.GetProperty("detail").GetString()));
                }
            });
        }

        // 测试站点未启用主备：主备检查必须为不适用，不能算作通过项。
        var haChecks = checks.Where(check => check.GetProperty("ruleKey").GetString()!.StartsWith("ha-", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, haChecks.Count);
        Assert.All(haChecks, check => Assert.Equal(ProjectAcceptanceStatus.NotApplicable, check.GetProperty("status").GetString()));
        Assert.Contains(checks, check => check.GetProperty("status").GetString() == ProjectAcceptanceStatus.Pass);

        var summary = report.GetProperty("summary");
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, summary.GetProperty("checks").GetInt32());
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count,
            summary.GetProperty("passed").GetInt32() + summary.GetProperty("warnings").GetInt32()
            + summary.GetProperty("failed").GetInt32() + summary.GetProperty("notExecuted").GetInt32()
            + summary.GetProperty("notApplicable").GetInt32());
        Assert.Contains(summary.GetProperty("resultText").GetString(), new[] { "通过", "有条件通过", "不通过", "未完成" });
        Assert.Contains(summary.GetProperty("status").GetString(), new[] { "pass", "warning", "fail", "not-executed" });
        Assert.True(report.TryGetProperty("deviceActions", out var defaultActions) && defaultActions.ValueKind == JsonValueKind.Array);

        // 测试站点没有完整备份：数据库备份检查应失败，且异常可定位到配置对象。
        var backupCheck = checks.Single(check => check.GetProperty("ruleKey").GetString() == ProjectAcceptanceRuleCatalog.DatabaseBackup);
        Assert.Equal("fail", backupCheck.GetProperty("status").GetString());
        var backupFinding = backupCheck.GetProperty("findings").EnumerateArray().First();
        Assert.Equal("backup", backupFinding.GetProperty("targetType").GetString());
        Assert.Equal("database-backup:none", backupFinding.GetProperty("key").GetString());
        Assert.False(string.IsNullOrWhiteSpace(backupFinding.GetProperty("linkPath").GetString()));

        // 只读验收不产生任何控制请求或网关命令，也不产生写入测试记录。
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            Assert.Equal(requestsBefore, await runtime.ControlRequests.CountAsync());
            Assert.Equal(commandsBefore, await runtime.GatewayCommands.CountAsync());
        }
        var writeTestsBefore = await admin.GetFromJsonAsync<JsonElement[]>("/api/project-acceptance/write-tests");
        Assert.DoesNotContain(writeTestsBefore!, item => item.GetProperty("id").GetString() == report.GetProperty("id").GetString());

        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/project-acceptance/reports/{report.GetProperty("id").GetString()}");
        Assert.Equal(report.GetProperty("resultHash").GetString(), stored.GetProperty("resultHash").GetString());
        var list = await admin.GetFromJsonAsync<JsonElement[]>("/api/project-acceptance/reports");
        Assert.Contains(list!, item => item.GetProperty("id").GetString() == report.GetProperty("id").GetString());
    }

    [Fact]
    public async Task RunSupportsPhasesAndRejectsUnknownPhase()
    {
        var admin = await _site.ClientAsync("admin");
        var precheck = await RunAsync(admin, "precheck");
        Assert.Equal("precheck", precheck.GetProperty("phase").GetString());
        Assert.Equal(0, precheck.GetProperty("deviceActions").GetArrayLength());
        Assert.Equal(0, precheck.GetProperty("summary").GetProperty("deviceActions").GetInt32());

        var sat = await RunAsync(admin, "sat");
        Assert.Equal("sat", sat.GetProperty("phase").GetString());

        var invalid = await admin.PostAsync("/api/project-acceptance/runs?phase=unknown", null);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public void NotExecutedAndNotApplicableAreDistinctFromPass()
    {
        Assert.Equal(ProjectAcceptanceStatus.NotExecuted, ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.Pass, ProjectAcceptanceStatus.NotExecuted));
        Assert.Equal(ProjectAcceptanceStatus.Pass, ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.NotApplicable, ProjectAcceptanceStatus.Pass));
        Assert.Equal(ProjectAcceptanceStatus.NotApplicable, ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.NotApplicable, ProjectAcceptanceStatus.NotApplicable));
        Assert.Equal(ProjectAcceptanceStatus.Fail, ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.NotExecuted, ProjectAcceptanceStatus.Fail));
        Assert.False(ProjectAcceptanceStatus.IsPass(ProjectAcceptanceStatus.NotExecuted));
        Assert.True(ProjectAcceptanceStatus.IsPass(ProjectAcceptanceStatus.NotApplicable));
        Assert.Equal("未完成", ProjectAcceptanceStatus.ResultText(ProjectAcceptanceStatus.NotExecuted));
        Assert.Equal("未执行", ProjectAcceptanceStatus.Label(ProjectAcceptanceStatus.NotExecuted));
        Assert.Equal("不适用", ProjectAcceptanceStatus.Label(ProjectAcceptanceStatus.NotApplicable));
        Assert.Equal(2, ProjectAcceptanceStatus.ExitCode(ProjectAcceptanceStatus.NotExecuted));
        Assert.Equal(0, ProjectAcceptanceStatus.ExitCode(ProjectAcceptanceStatus.Pass));
        Assert.Equal(1, ProjectAcceptanceStatus.ExitCode(ProjectAcceptanceStatus.Warning));
        Assert.Equal(2, ProjectAcceptanceStatus.ExitCode(ProjectAcceptanceStatus.Fail));
    }

    [Fact]
    public async Task RecheckReusesStoredSnapshotAndKeepsResultHash()
    {
        var admin = await _site.ClientAsync("admin");
        var original = await RunAsync(admin);
        var id = original.GetProperty("id").GetString()!;
        var nonPass = original.GetProperty("categories").EnumerateArray()
            .SelectMany(category => category.GetProperty("checks").EnumerateArray())
            .First(check => check.GetProperty("status").GetString() is "fail" or "warning" or "not-executed");
        var ruleKey = nonPass.GetProperty("ruleKey").GetString()!;

        var response = await admin.PostAsJsonAsync($"/api/project-acceptance/reports/{id}/recheck",
            new { ruleKeys = new[] { ruleKey } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rechecked = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("recheck", rechecked.GetProperty("kind").GetString());
        Assert.Equal(id, rechecked.GetProperty("previousReportId").GetString());
        Assert.Equal(original.GetProperty("phase").GetString(), rechecked.GetProperty("phase").GetString());
        Assert.Equal(new[] { ruleKey }, rechecked.GetProperty("recheckedRuleKeys").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal(original.GetProperty("snapshotHash").GetString(), rechecked.GetProperty("snapshotHash").GetString());
        Assert.Equal(original.GetProperty("configHash").GetString(), rechecked.GetProperty("configHash").GetString());
        Assert.Equal(original.GetProperty("dataHash").GetString(), rechecked.GetProperty("dataHash").GetString());
        Assert.Equal(original.GetProperty("resultHash").GetString(), rechecked.GetProperty("resultHash").GetString());
        Assert.Equal(original.GetProperty("binding").GetProperty("configContentHash").GetString(),
            rechecked.GetProperty("binding").GetProperty("configContentHash").GetString());
        Assert.Equal(original.GetProperty("deviceActions").GetRawText(), rechecked.GetProperty("deviceActions").GetRawText());
        var recheckedCheck = rechecked.GetProperty("categories").EnumerateArray()
            .SelectMany(category => category.GetProperty("checks").EnumerateArray())
            .Single(check => check.GetProperty("ruleKey").GetString() == ruleKey);
        Assert.Equal(nonPass.GetProperty("status").GetString(), recheckedCheck.GetProperty("status").GetString());
        Assert.Equal(nonPass.GetProperty("findings").GetArrayLength(), recheckedCheck.GetProperty("findings").GetArrayLength());

        // 不指定规则时重检全部未通过项，同一快照结果仍保持一致。
        var allResponse = await admin.PostAsJsonAsync($"/api/project-acceptance/reports/{id}/recheck", new { });
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        var allRechecked = await allResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(original.GetProperty("resultHash").GetString(), allRechecked.GetProperty("resultHash").GetString());

        // 通过项不能单独重检；未知规则和未知报告返回明确错误。
        var passedKey = original.GetProperty("categories").EnumerateArray()
            .SelectMany(category => category.GetProperty("checks").EnumerateArray())
            .First(check => check.GetProperty("status").GetString() == "pass")
            .GetProperty("ruleKey").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/project-acceptance/reports/{id}/recheck", new { ruleKeys = new[] { passedKey } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/project-acceptance/reports/{id}/recheck", new { ruleKeys = new[] { "not-a-rule" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PostAsJsonAsync("/api/project-acceptance/reports/AR9999-missing/recheck", new { })).StatusCode);
    }

    [Fact]
    public async Task CompareSupportsLatestTwoAndExplicitReports()
    {
        var admin = await _site.ClientAsync("admin");
        var first = await RunAsync(admin);
        var second = await RunAsync(admin);
        var firstId = first.GetProperty("id").GetString()!;
        var secondId = second.GetProperty("id").GetString()!;

        var latest = await admin.GetFromJsonAsync<JsonElement>("/api/project-acceptance/compare");
        Assert.Equal(firstId, latest.GetProperty("fromId").GetString());
        Assert.Equal(secondId, latest.GetProperty("toId").GetString());
        Assert.True(latest.GetProperty("sameConfig").GetBoolean());
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, latest.GetProperty("checks").GetArrayLength());
        Assert.False(string.IsNullOrWhiteSpace(latest.GetProperty("summary").GetProperty("verdict").GetString()));

        var explicitPair = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/project-acceptance/compare?from={firstId}&to={secondId}");
        Assert.Equal(firstId, explicitPair.GetProperty("fromId").GetString());
        Assert.Equal(secondId, explicitPair.GetProperty("toId").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.GetAsync($"/api/project-acceptance/compare?from={firstId}&to={firstId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync($"/api/project-acceptance/compare?from=AR9999-missing&to={secondId}")).StatusCode);
    }

    [Fact]
    public async Task ExportProducesExcelAndPdf()
    {
        var admin = await _site.ClientAsync("admin");
        var report = await RunAsync(admin);
        var id = report.GetProperty("id").GetString()!;

        var xlsxResponse = await admin.GetAsync($"/api/project-acceptance/reports/{id}/export?format=xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsxResponse.StatusCode);
        var xlsx = await xlsxResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal("PK", System.Text.Encoding.ASCII.GetString(xlsx, 0, 2));
        using (var stream = new MemoryStream(xlsx))
        using (var workbook = new XLWorkbook(stream))
        {
            Assert.Contains("验收报告", workbook.Worksheets.Select(sheet => sheet.Name));
            Assert.Contains("异常明细", workbook.Worksheets.Select(sheet => sheet.Name));
            var sheet = workbook.Worksheet("验收报告");
            var usedText = string.Join("|", sheet.CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains(report.GetProperty("projectName").GetString()!, usedText);
            Assert.Contains(report.GetProperty("snapshotHash").GetString()!, usedText);
            Assert.Contains(report.GetProperty("configVersion").GetString()!, usedText);
        }

        var pdfResponse = await admin.GetAsync($"/api/project-acceptance/reports/{id}/export?format=pdf");
        Assert.Equal(HttpStatusCode.OK, pdfResponse.StatusCode);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType?.MediaType);
        var pdf = await pdfResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.True(pdf.Length > 500);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.GetAsync($"/api/project-acceptance/reports/{id}/export?format=doc")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync("/api/project-acceptance/reports/AR9999-missing/export?format=xlsx")).StatusCode);
    }

    [Fact]
    public async Task DeliveryMaterialsExportSevenDocumentsInExcelAndPdf()
    {
        var admin = await _site.ClientAsync("admin");
        var report = await RunAsync(admin, "sat");
        var id = report.GetProperty("id").GetString()!;

        var allResponse = await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=xlsx&doc=all");
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        Assert.Contains("spreadsheetml", allResponse.Content.Headers.ContentType?.MediaType);
        using (var stream = new MemoryStream(await allResponse.Content.ReadAsByteArrayAsync()))
        using (var workbook = new XLWorkbook(stream))
        {
            Assert.Equal(7, workbook.Worksheets.Count);
            foreach (var (key, title) in ProjectAcceptanceDelivery.Documents)
            {
                _ = key;
                Assert.Contains(title, workbook.Worksheets.Select(sheet => sheet.Name));
            }
            var fatText = string.Join("|", workbook.Worksheet("FAT 工厂验收报告").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains(report.GetProperty("projectName").GetString()!, fatText);
            Assert.Contains(report.GetProperty("snapshotHash").GetString()!, fatText);
            Assert.Contains(report.GetProperty("configVersion").GetString()!, fatText);
            Assert.Contains("现场验收（SAT）", fatText);

            var satText = string.Join("|", workbook.Worksheet("SAT 现场验收报告").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("现场条件确认记录", satText);

            var pointsText = string.Join("|", workbook.Worksheet("测点检查清单").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("测点检查清单", pointsText);
            Assert.Contains("A温度", pointsText);

            var alarmsText = string.Join("|", workbook.Worksheet("报警测试记录").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("报警事件测试记录", alarmsText);

            var commText = string.Join("|", workbook.Worksheet("设备通信报告").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("设备通信报告", commText);
            Assert.Contains("A区设备", commText);

            var perfText = string.Join("|", workbook.Worksheet("系统性能报告").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("CPU 占用", perfText);
            Assert.Contains("3.5%", perfText);

            var issuesText = string.Join("|", workbook.Worksheet("未解决问题清单").CellsUsed().Select(cell => cell.GetString()));
            Assert.Contains("尚未生成完整备份", issuesText);
            Assert.Contains("数据备份", issuesText);
            Assert.Contains("/system?tab=health", issuesText);
        }

        // 单文档导出只包含对应材料。
        var fatResponse = await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=xlsx&doc=fat");
        Assert.Equal(HttpStatusCode.OK, fatResponse.StatusCode);
        using (var stream = new MemoryStream(await fatResponse.Content.ReadAsByteArrayAsync()))
        using (var workbook = new XLWorkbook(stream))
        {
            Assert.Single(workbook.Worksheets);
            Assert.Equal("FAT 工厂验收报告", workbook.Worksheet(1).Name);
        }

        var pointsResponse = await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=xlsx&doc=points");
        Assert.Equal(HttpStatusCode.OK, pointsResponse.StatusCode);
        using (var stream = new MemoryStream(await pointsResponse.Content.ReadAsByteArrayAsync()))
        using (var workbook = new XLWorkbook(stream))
        {
            Assert.Single(workbook.Worksheets);
            Assert.Equal("测点检查清单", workbook.Worksheet(1).Name);
        }

        var pdfAll = await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=pdf&doc=all");
        Assert.Equal(HttpStatusCode.OK, pdfAll.StatusCode);
        Assert.Equal("application/pdf", pdfAll.Content.Headers.ContentType?.MediaType);
        var pdfAllBytes = await pdfAll.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdfAllBytes, 0, 4));
        Assert.True(pdfAllBytes.Length > 1500);

        foreach (var doc in new[] { "fat", "sat", "points", "alarms", "communication", "performance", "issues" })
        {
            var pdf = await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=pdf&doc={doc}");
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            var bytes = await pdf.Content.ReadAsByteArrayAsync();
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.True(bytes.Length > 500);
        }

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=xlsx&doc=unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.GetAsync($"/api/project-acceptance/reports/{id}/delivery?format=doc&doc=fat")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync("/api/project-acceptance/reports/AR9999-missing/delivery?format=xlsx&doc=all")).StatusCode);
    }

    [Fact]
    public async Task EvaluatorFlagsDuplicateTagAddressWithLocatableFinding()
    {
        var service = _site.Services.GetRequiredService<ProjectAcceptanceService>();
        var snapshot = await service.CaptureSnapshotAsync();
        var template = snapshot.Config.Tags.First(tag => tag.DeviceId == _site.DeviceA && tag.Kind == "Physical");
        var duplicate = new AcceptanceTag
        {
            Id = 990001, Name = "重复地址测点", DeviceId = template.DeviceId, DeviceName = template.DeviceName,
            AreaId = template.AreaId, Kind = template.Kind, Area = template.Area, Address = template.Address,
            DbNumber = template.DbNumber, BitOffset = template.BitOffset, DataType = template.DataType,
            TextLength = template.TextLength, Writable = template.Writable, ArchiveMode = template.ArchiveMode,
            ArchivePeriodSec = template.ArchivePeriodSec
        };
        snapshot.Config.Tags.Add(duplicate);

        var categories = ProjectAcceptanceRuleCatalog.Rules
            .Select(rule => ProjectAcceptanceEvaluator.EvaluateRule(snapshot, rule.Key)).ToList();
        var secondCategories = ProjectAcceptanceRuleCatalog.Rules
            .Select(rule => ProjectAcceptanceEvaluator.EvaluateRule(snapshot, rule.Key)).ToList();
        Assert.Equal(JsonSerializer.Serialize(categories), JsonSerializer.Serialize(secondCategories));

        var check = categories.Single(item => item.RuleKey == ProjectAcceptanceRuleCatalog.TagAddress);
        Assert.Equal(ProjectAcceptanceStatus.Fail, check.Status);
        var finding = check.Findings.First(item => item.TargetId == duplicate.Id.ToString());
        Assert.Equal("tag", finding.TargetType);
        Assert.Equal(duplicate.Name, finding.TargetName);
        Assert.Contains($"focus={duplicate.Id}", finding.LinkPath);
        Assert.Equal(ProjectAcceptanceSeverity.Error, finding.Severity);
    }

    [Fact]
    public async Task DeviceActionTestRequiresIndependentAuthorizationAndSiteConditions()
    {
        var admin = await _site.ClientAsync("admin");
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");

        // 未启用设备上的测点不能申请设备动作授权。
        var disabledAuth = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = _site.TagA, authorizedBy = "验收负责人", reason = "离线设备", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.BadRequest, disabledAuth.StatusCode);

        // 创建一个已启用设备与可写测点用于授权流程验证。
        var deviceDetail = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/{_site.DeviceA}");
        var areaId = deviceDetail.GetProperty("areaId").GetInt32();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var deviceResponse = await admin.PostAsJsonAsync("/api/devices", new
        {
            name = "验收写入设备" + suffix, protocol = "ModbusTcp", host = "127.0.0.1", port = 1502,
            stationNumber = 1, byteOrder = "ABCD", pollIntervalMs = 1000, timeoutMs = 500, enabled = true, areaId
        });
        Assert.Equal(HttpStatusCode.Created, deviceResponse.StatusCode);
        var deviceId = (await deviceResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var tagResponse = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(deviceId, "验收写入测点" + suffix));
        Assert.Equal(HttpStatusCode.Created, tagResponse.StatusCode);
        var tagId = (await tagResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var tagResponse2 = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(deviceId, "验收写入测点B" + suffix));
        Assert.Equal(HttpStatusCode.Created, tagResponse2.StatusCode);
        var otherTagId = (await tagResponse2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // 没有控制权限的角色不能签发授权。
        var noControl = await cfgA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId, authorizedBy = "验收负责人", reason = "SAT 写入", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.Forbidden, noControl.StatusCode);
        // 跨区域控制角色不能签发其他区域测点的授权。
        var crossArea = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = _site.TagB, authorizedBy = "验收负责人", reason = "越区", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.Forbidden, crossArea.StatusCode);
        // 授权原因、独立授权人和有效期必须合法。
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId, authorizedBy = "验收负责人", reason = " ", validMinutes = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId, authorizedBy = " ", reason = "SAT 写入", validMinutes = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId, authorizedBy = "验收负责人", reason = "SAT 写入", validMinutes = 1441 })).StatusCode);

        // 设备动作计划：可写测点默认未执行，不能自动判为通过。
        var beforeWrite = await RunAsync(admin, "sat");
        var pendingAction = beforeWrite.GetProperty("deviceActions").EnumerateArray()
            .Single(action => action.GetProperty("targetId").GetString() == tagId.ToString());
        Assert.Equal(ProjectAcceptanceStatus.NotExecuted, pendingAction.GetProperty("status").GetString());
        Assert.True(beforeWrite.GetProperty("summary").GetProperty("deviceActionsNotExecuted").GetInt32() >= 1);

        // 签发独立授权。
        var authResponse = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId, authorizedBy = "验收负责人", reason = "SAT 写入联调", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.OK, authResponse.StatusCode);
        var authorization = await authResponse.Content.ReadFromJsonAsync<JsonElement>();
        var authorizationId = authorization.GetProperty("id").GetString()!;
        Assert.StartsWith("DA-", authorizationId);
        Assert.Equal("active", authorization.GetProperty("status").GetString());
        Assert.Equal("验收负责人", authorization.GetProperty("authorizedBy").GetString());
        Assert.Equal("opA", authorization.GetProperty("requestedBy").GetString());

        // 授权列表可见。
        var authList = await admin.GetFromJsonAsync<JsonElement[]>("/api/project-acceptance/device-action-authorizations");
        Assert.Contains(authList!, item => item.GetProperty("id").GetString() == authorizationId);

        // 缺少现场条件确认、确认项不全、确认人为空都拒绝。
        var noConditions = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId, value = 1.0, confirm = true, authorizationId });
        Assert.Equal(HttpStatusCode.BadRequest, noConditions.StatusCode);
        var incomplete = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true, authorizationId,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = false, siteConditionsChecked = true, confirmedBy = "现场工程师" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        var noConfirmer = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true, authorizationId,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true, confirmedBy = " " }
            });
        Assert.Equal(HttpStatusCode.BadRequest, noConfirmer.StatusCode);

        // 授权与目标不匹配必须拒绝。
        var otherAuthResponse = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = otherTagId, authorizedBy = "验收负责人", reason = "用于不匹配测试", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.OK, otherAuthResponse.StatusCode);
        var otherAuthId = (await otherAuthResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var mismatch = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true, authorizationId = otherAuthId,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true, confirmedBy = "现场工程师" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        // 授权被拒绝或条件不全时没有被消费，仍可继续使用。
        var missingAuth = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true, confirmedBy = "现场工程师" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, missingAuth.StatusCode);

        // 通过授权与现场条件确认后执行；设备离线导致写入被拒绝，但作为已执行记录保存并绑定版本。
        var writeResponse = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true, authorizationId,
                siteConditions = new
                {
                    fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true,
                    confirmedBy = "现场工程师", note = "现场人员与安全状态已核对"
                }
            });
        Assert.Equal(HttpStatusCode.OK, writeResponse.StatusCode);
        var writeReport = await writeResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(writeReport.GetProperty("success").GetBoolean());
        Assert.Equal("opA", writeReport.GetProperty("checkedBy").GetString());
        Assert.Equal(tagId, writeReport.GetProperty("tagId").GetInt32());
        Assert.Equal(authorizationId, writeReport.GetProperty("authorizationId").GetString());
        Assert.Equal("验收负责人", writeReport.GetProperty("authorizedBy").GetString());
        Assert.True(writeReport.GetProperty("siteConditionsConfirmed").GetBoolean());
        Assert.Equal("现场工程师", writeReport.GetProperty("siteConfirmedBy").GetString());
        Assert.Equal("现场人员与安全状态已核对", writeReport.GetProperty("siteConditionNote").GetString());
        Assert.False(string.IsNullOrWhiteSpace(writeReport.GetProperty("configVersion").GetString()));
        Assert.True(writeReport.TryGetProperty("configContentHash", out _));
        Assert.False(string.IsNullOrWhiteSpace(writeReport.GetProperty("message").GetString()));
        Assert.Contains("独立写入测试", writeReport.GetProperty("source").GetString());

        // 授权一次性消费：状态变为 consumed，再次使用被拒绝。
        authList = await admin.GetFromJsonAsync<JsonElement[]>("/api/project-acceptance/device-action-authorizations");
        var consumed = authList!.Single(item => item.GetProperty("id").GetString() == authorizationId);
        Assert.Equal("consumed", consumed.GetProperty("status").GetString());
        Assert.Equal("opA", consumed.GetProperty("consumedBy").GetString());
        Assert.Equal(writeReport.GetProperty("id").GetString(), consumed.GetProperty("consumedByRecordId").GetString());
        var replay = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId, value = 1.0, confirm = true, authorizationId,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true, confirmedBy = "现场工程师" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        // 重新验收：设备动作项来自已授权且现场确认的记录，失败项不能被隐藏。
        var afterWrite = await RunAsync(admin, "sat");
        var action = afterWrite.GetProperty("deviceActions").EnumerateArray()
            .Single(item => item.GetProperty("targetId").GetString() == tagId.ToString());
        Assert.Equal(ProjectAcceptanceStatus.Fail, action.GetProperty("status").GetString());
        Assert.Equal(writeReport.GetProperty("id").GetString(), action.GetProperty("recordId").GetString());
        Assert.Equal(authorizationId, action.GetProperty("authorizationId").GetString());
        Assert.Equal("验收负责人", action.GetProperty("authorizedBy").GetString());
        Assert.Equal("现场工程师", action.GetProperty("siteConfirmedBy").GetString());
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, afterWrite.GetProperty("summary").GetProperty("checks").GetInt32());
        Assert.True(afterWrite.GetProperty("summary").GetProperty("deviceActionsFailed").GetInt32() >= 1);
        var afterBinding = afterWrite.GetProperty("binding");
        Assert.Equal(writeReport.GetProperty("configVersion").GetString(), afterBinding.GetProperty("configVersion").GetString());
        Assert.Equal(writeReport.GetProperty("configContentHash").GetString(), afterBinding.GetProperty("configContentHash").GetString());

        // 只读预检阶段不计设备动作项。
        var precheck = await RunAsync(admin, "precheck");
        Assert.Equal(0, precheck.GetProperty("deviceActions").GetArrayLength());

        // 过期授权必须拒绝；直接修改归档的授权记录模拟过期。
        var thirdAuthResponse = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = otherTagId, authorizedBy = "验收负责人", reason = "过期测试", validMinutes = 1 });
        Assert.Equal(HttpStatusCode.OK, thirdAuthResponse.StatusCode);
        var thirdId = (await thirdAuthResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var service = _site.Services.GetRequiredService<ProjectAcceptanceService>();
        var authFile = Path.Combine(service.Root, "device-action-authorizations", thirdId + ".json");
        var storedAuth = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(authFile));
        var storedObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(storedAuth.GetRawText())!;
        var authObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(storedObj["authorization"].GetRawText())!;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        authObj["expiresTs"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds());
        storedObj["authorization"] = JsonSerializer.SerializeToElement(authObj, options);
        await File.WriteAllTextAsync(authFile, JsonSerializer.Serialize(storedObj, options));
        var expired = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new
            {
                tagId = otherTagId, value = 1.0, confirm = true, authorizationId = thirdId,
                siteConditions = new { fieldPersonnelPresent = true, equipmentInSafeState = true, siteConditionsChecked = true, confirmedBy = "现场工程师" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);

        // 只读测点不能申请授权，也不能执行写入测试。
        var body = new
        {
            deviceId, name = "只读测点" + Guid.NewGuid().ToString("N")[..6], area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = "Float", scale = 1.0, offset = 0.0, writable = false,
            archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        };
        var created = await admin.PostAsJsonAsync("/api/tags", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var readonlyTagId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var readonlyAuth = await opA.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = readonlyTagId, authorizedBy = "验收负责人", reason = "只读测点", validMinutes = 30 });
        Assert.Equal(HttpStatusCode.BadRequest, readonlyAuth.StatusCode);
    }

    [Fact]
    public async Task AcceptanceEndpointsRequireAuthentication()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/project-acceptance/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/project-acceptance/runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/project-acceptance/device-action-authorizations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/project-acceptance/device-action-authorizations",
            new { kind = "write-test", tagId = _site.TagA, authorizedBy = "x", reason = "x" })).StatusCode);
    }
}