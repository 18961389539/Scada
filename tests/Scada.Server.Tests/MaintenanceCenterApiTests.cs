using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Server.Tests;

public sealed class MaintenanceCenterApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public MaintenanceCenterApiTests(AuthorizationTests.Site site) => _site = site;

    [Fact]
    public async Task MaintenanceCenterExposesOverviewPreviewOperationsAndExceptionRecovery()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");

        // 只读接口：有全局系统权限可读。
        var overview = await admin.GetFromJsonAsync<JsonElement>("/api/maintenance/center");
        Assert.True(overview.GetProperty("capacity").GetProperty("systemDbBytes").GetInt64() > 0);
        Assert.Equal(30, overview.GetProperty("forecast").GetProperty("warnDays").GetDouble());
        Assert.Equal(7, overview.GetProperty("forecast").GetProperty("criticalDays").GetDouble());
        Assert.True(overview.GetProperty("precheck").GetProperty("items").GetArrayLength() >= 5);
        Assert.Equal(JsonValueKind.Array, overview.GetProperty("recentOperations").ValueKind);
        Assert.Equal(JsonValueKind.Array, overview.GetProperty("alerts").ValueKind);
        var history = await admin.GetFromJsonAsync<JsonElement>("/api/maintenance/capacity/history?days=7");
        Assert.Equal(JsonValueKind.Array, history.ValueKind);
        var preview = await admin.GetFromJsonAsync<JsonElement>("/api/maintenance/retention/preview");
        Assert.True(preview.GetProperty("scanComplete").GetBoolean());
        Assert.Equal(JsonValueKind.Array, preview.GetProperty("rawFiles").ValueKind);
        Assert.True(preview.GetProperty("rawRetentionMonths").GetInt32() >= 1);

        // 写接口受全局系统权限保护：区域操作员不可执行。
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsync("/api/maintenance/integrity-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsync("/api/maintenance/retention/cleanup", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsync("/api/maintenance/center/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsync("/api/maintenance/exceptions/none/ack", null)).StatusCode);

        var integrity = await admin.PostAsync("/api/maintenance/integrity-check", null);
        Assert.Equal(HttpStatusCode.OK, integrity.StatusCode);
        var checkOutcome = await integrity.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(checkOutcome.GetProperty("ok").GetBoolean(), checkOutcome.GetRawText());
        Assert.True(checkOutcome.GetProperty("result").GetProperty("databases").GetArrayLength() >= 2);
        Assert.NotNull(await _site.LastLogAsync(x => x.Action == "数据库完整性检查" && x.TargetType == "Maintenance"));

        var cleanup = await admin.PostAsync("/api/maintenance/retention/cleanup", null);
        Assert.Equal(HttpStatusCode.OK, cleanup.StatusCode);
        var cleanupOutcome = await cleanup.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(cleanupOutcome.GetProperty("ok").GetBoolean(), cleanupOutcome.GetRawText());
        Assert.False(cleanupOutcome.GetProperty("blocked").GetBoolean());
        Assert.NotNull(await _site.LastLogAsync(x => x.Action == "历史保留清理" && x.TargetType == "Maintenance"));
        var afterCleanup = await admin.GetFromJsonAsync<JsonElement>("/api/maintenance/retention/preview");
        Assert.Equal(0, afterCleanup.GetProperty("rawFilesToDelete").GetInt32());

        var run = await admin.PostAsync("/api/maintenance/center/run", null);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var runOutcome = await run.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(runOutcome.GetProperty("blocked").GetBoolean());
        Assert.True(runOutcome.GetProperty("ok").GetBoolean(), runOutcome.GetRawText());
        Assert.True(runOutcome.GetProperty("result").GetProperty("steps").GetArrayLength() >= 3);
        Assert.NotNull(await _site.LastLogAsync(x => x.Action == "数据库维护" && x.TargetType == "Maintenance"));

        var refreshed = await admin.GetFromJsonAsync<JsonElement>("/api/maintenance/center");
        Assert.True(refreshed.GetProperty("recentOperations").GetArrayLength() >= 3);
        Assert.NotEqual(JsonValueKind.Null, refreshed.GetProperty("lastIntegrityCheck").ValueKind);

        // 异常处理报告与恢复路径：损坏历史库后完整性检查生成异常，可查询并确认。
        var settings = _site.Services.GetRequiredService<IOptions<ScadaSettings>>().Value;
        Directory.CreateDirectory(settings.HistoryRoot);
        var corruptPath = Path.Combine(settings.HistoryRoot, "raw_202001.db");
        await File.WriteAllTextAsync(corruptPath, "this is not a sqlite database");
        try
        {
            var broken = await admin.PostAsync("/api/maintenance/integrity-check", null);
            Assert.Equal(HttpStatusCode.OK, broken.StatusCode);
            var brokenOutcome = await broken.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(brokenOutcome.GetProperty("ok").GetBoolean());
            var exceptionId = brokenOutcome.GetProperty("exceptionId").GetString();
            Assert.False(string.IsNullOrEmpty(exceptionId));
            Assert.True(brokenOutcome.GetProperty("recoveryPath").GetArrayLength() > 0);

            var exceptions = await admin.GetFromJsonAsync<JsonElement[]>("/api/maintenance/exceptions?limit=10");
            Assert.Contains(exceptions!, x => x.GetProperty("id").GetString() == exceptionId && x.GetProperty("stage").GetString() == "history:raw_202001.db");

            var ack = await admin.PostAsJsonAsync($"/api/maintenance/exceptions/{exceptionId}/ack", new { note = "已按恢复路径处理" });
            Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
            var acked = await ack.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(acked.GetProperty("acknowledged").GetBoolean());
            Assert.Equal("已按恢复路径处理", acked.GetProperty("acknowledgedBy").GetString());
            Assert.NotNull(await _site.LastLogAsync(x => x.Action == "确认维护异常" && x.TargetType == "Maintenance"));

            var missing = await admin.PostAsJsonAsync("/api/maintenance/exceptions/not-exist/ack", new { note = "x" });
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            if (File.Exists(corruptPath)) File.Delete(corruptPath);
        }
    }
}