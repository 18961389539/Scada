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
    private readonly ProjectAcceptanceSite _site = site;

    private async Task<JsonElement> RunAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/project-acceptance/runs", null);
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

        var categories = report.GetProperty("categories").EnumerateArray().ToList();
        Assert.Equal(11, categories.Count);
        var checks = categories.SelectMany(category => category.GetProperty("checks").EnumerateArray()).ToList();
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, checks.Count);
        Assert.Equal(29, checks.Count);
        Assert.All(checks, check => Assert.True(check.GetProperty("readOnly").GetBoolean()));
        foreach (var category in categories)
        {
            var categoryChecks = category.GetProperty("checks").EnumerateArray().ToList();
            var statuses = categoryChecks.Select(check => check.GetProperty("status").GetString()).ToList();
            Assert.Contains(category.GetProperty("status").GetString()!, statuses.Prepend("pass"));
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

        var summary = report.GetProperty("summary");
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, summary.GetProperty("checks").GetInt32());
        Assert.Equal(ProjectAcceptanceRuleCatalog.Rules.Count, summary.GetProperty("passed").GetInt32() + summary.GetProperty("warnings").GetInt32() + summary.GetProperty("failed").GetInt32());
        Assert.Contains(summary.GetProperty("resultText").GetString(), new[] { "通过", "有条件通过", "不通过" });
        Assert.Contains(summary.GetProperty("status").GetString(), new[] { "pass", "warning", "fail" });

        // 测试站点没有完整备份：最近备份检查应失败，且异常可定位。
        var backupCheck = checks.Single(check => check.GetProperty("ruleKey").GetString() == "backup-recent");
        Assert.Equal("fail", backupCheck.GetProperty("status").GetString());
        var backupFinding = backupCheck.GetProperty("findings").EnumerateArray().First();
        Assert.Equal("backup", backupFinding.GetProperty("targetType").GetString());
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
    public async Task RecheckReusesStoredSnapshotAndKeepsResultHash()
    {
        var admin = await _site.ClientAsync("admin");
        var original = await RunAsync(admin);
        var id = original.GetProperty("id").GetString()!;
        var nonPass = original.GetProperty("categories").EnumerateArray()
            .SelectMany(category => category.GetProperty("checks").EnumerateArray())
            .First(check => check.GetProperty("status").GetString() != "pass");
        var ruleKey = nonPass.GetProperty("ruleKey").GetString()!;

        var response = await admin.PostAsJsonAsync($"/api/project-acceptance/reports/{id}/recheck",
            new { ruleKeys = new[] { ruleKey } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rechecked = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("recheck", rechecked.GetProperty("kind").GetString());
        Assert.Equal(id, rechecked.GetProperty("previousReportId").GetString());
        Assert.Equal(new[] { ruleKey }, rechecked.GetProperty("recheckedRuleKeys").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal(original.GetProperty("snapshotHash").GetString(), rechecked.GetProperty("snapshotHash").GetString());
        Assert.Equal(original.GetProperty("configHash").GetString(), rechecked.GetProperty("configHash").GetString());
        Assert.Equal(original.GetProperty("dataHash").GetString(), rechecked.GetProperty("dataHash").GetString());
        Assert.Equal(original.GetProperty("resultHash").GetString(), rechecked.GetProperty("resultHash").GetString());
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

        var first = ProjectAcceptanceEvaluator.Evaluate(snapshot);
        var second = ProjectAcceptanceEvaluator.Evaluate(snapshot);
        Assert.Equal(JsonSerializer.Serialize(first.Categories), JsonSerializer.Serialize(second.Categories));
        Assert.Equal(JsonSerializer.Serialize(first.Summary), JsonSerializer.Serialize(second.Summary));

        var check = first.Categories.SelectMany(category => category.Checks)
            .Single(item => item.RuleKey == ProjectAcceptanceRuleCatalog.TagDuplicateAddress);
        Assert.Equal(ProjectAcceptanceStatus.Fail, check.Status);
        var finding = check.Findings.First(item => item.TargetId == duplicate.Id.ToString());
        Assert.Equal("tag", finding.TargetType);
        Assert.Equal(duplicate.Name, finding.TargetName);
        Assert.Contains($"focus={duplicate.Id}", finding.LinkPath);
        Assert.Equal(ProjectAcceptanceSeverity.Error, finding.Severity);
    }

    [Fact]
    public async Task WriteTestIsIndependentAndRequiresConfirmAndControlPermission()
    {
        var admin = await _site.ClientAsync("admin");
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");

        // 管理员缺少 confirm 时不执行。
        var noConfirm = await admin.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId = _site.TagA, value = 1.0, confirm = false });
        Assert.Equal(HttpStatusCode.BadRequest, noConfirm.StatusCode);

        // 没有控制权限的角色无法调用独立写入测试。
        var noControl = await cfgA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId = _site.TagA, value = 1.0, confirm = true });
        Assert.Equal(HttpStatusCode.Forbidden, noControl.StatusCode);

        // 跨区域测点拒绝并审计。
        var crossArea = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId = _site.TagB, value = 1.0, confirm = true });
        Assert.Equal(HttpStatusCode.Forbidden, crossArea.StatusCode);
        var deniedLog = await _site.LastLogAsync(log => log.UserName == "opA" && log.TargetType == "Tag" && log.TargetId == _site.TagB.ToString());
        Assert.NotNull(deniedLog);

        // 有控制权限的区域内测点：设备未启用，CheckAndGrant 拒绝后记录失败但不抛错。
        var refused = await opA.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId = _site.TagA, value = 1.0, confirm = true });
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var refusedReport = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(refusedReport.GetProperty("success").GetBoolean());
        Assert.Equal("opA", refusedReport.GetProperty("checkedBy").GetString());
        Assert.Equal(_site.TagA, refusedReport.GetProperty("tagId").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(refusedReport.GetProperty("message").GetString()));
        Assert.Contains("独立写入测试", refusedReport.GetProperty("source").GetString());

        var history = await opA.GetFromJsonAsync<JsonElement[]>("/api/project-acceptance/write-tests");
        Assert.Contains(history!, item => item.GetProperty("id").GetString() == refusedReport.GetProperty("id").GetString());

        // 只读测点不能执行写入测试。
        var body = new
        {
            deviceId = _site.DeviceA, name = "只读测点" + Guid.NewGuid().ToString("N")[..6], area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = "Float", scale = 1.0, offset = 0.0, writable = false,
            archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        };
        var created = await admin.PostAsJsonAsync("/api/tags", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var tagId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var readonlyTag = await admin.PostAsJsonAsync("/api/project-acceptance/write-tests",
            new { tagId, value = 1.0, confirm = true });
        Assert.Equal(HttpStatusCode.BadRequest, readonlyTag.StatusCode);
    }

    [Fact]
    public async Task AcceptanceEndpointsRequireAuthentication()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/project-acceptance/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/project-acceptance/runs", null)).StatusCode);
    }
}