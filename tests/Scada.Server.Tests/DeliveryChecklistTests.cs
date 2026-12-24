using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class DeliveryChecklistTests : IAsyncLifetime
{
    private ProjectAcceptanceSite _site = null!;

    public async Task InitializeAsync()
    {
        _site = new ProjectAcceptanceSite();
        await _site.InitializeAsync();
    }

    public async Task DisposeAsync() => await _site.DisposeAsync();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static byte[] EntryBytes(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidOperationException($"缺少 ZIP 条目 {name}");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<JsonElement> AddNoteAsync(HttpClient client, string runId, string key, string summary)
    {
        var response = await client.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/{key}/evidence",
            new { kind = "note", summary, contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(summary)) });
        return await JsonAsync(response);
    }

    [Fact]
    public async Task Checklist_Has16Items_AutoCollects_CopiesPlainText_AndArchiveVerifies()
    {
        var admin = await _site.ClientAsync("admin");
        using (var anonymous = _site.CreateClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/delivery-checklist/catalog")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/delivery-checklist/runs")).StatusCode);
        }

        var catalog = await JsonAsync(await admin.GetAsync("/api/delivery-checklist/catalog?phase=fat"));
        Assert.Equal(16, catalog.GetArrayLength());
        Assert.Equal(Enumerable.Range(1, 16).Select(i => $"DC-{i:D2}"), catalog.EnumerateArray().Select(x => x.GetProperty("key").GetString()));
        var definitions = catalog.EnumerateArray().ToList();
        Assert.All(definitions, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("method").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("expected").GetString()));
        });
        Assert.Contains(definitions, x => x.GetProperty("key").GetString() == "DC-01" && x.GetProperty("commandHint").GetString()!.Contains("BackupTool"));

        await using (var seedDb = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            seedDb.ConfigVersions.Add(new ConfigVersion
            {
                Kind = "manual", Note = "交付检查单测试版本", ChangeReason = "test",
                ContentSha256 = new string('a', 64), CreatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), CreatedBy = "admin"
            });
            await seedDb.SaveChangesAsync();
        }

        var wrong = await admin.PostAsJsonAsync("/api/delivery-checklist/runs", new { phase = "sat", environment = "simulation" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var created = await JsonAsync(await admin.PostAsJsonAsync("/api/delivery-checklist/runs",
            new { phase = "fat", environment = "simulation", title = "16 项交付检查单测试" }));
        var runId = created.GetProperty("id").GetString()!;
        Assert.StartsWith("CHK-FAT-", runId);
        Assert.Equal(16, created.GetProperty("items").GetArrayLength());
        Assert.Equal("delivery-checklist-2026.12-v1", created.GetProperty("templateVersion").GetString());
        Assert.Contains("交付检查单 " + runId, created.GetProperty("plainText").GetString());

        // 出厂标准列表不混入 CHK- 检查单。
        var standardRuns = await JsonAsync(await admin.GetAsync("/api/project-acceptance/case-runs?phase=fat"));
        Assert.DoesNotContain(standardRuns.EnumerateArray(), x => (x.GetProperty("id").GetString() ?? "").StartsWith("CHK-"));

        var auto = created.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "DC-02");
        Assert.Equal("pass", auto.GetProperty("status").GetString());
        Assert.Equal("system:automatic", auto.GetProperty("operator").GetString());
        Assert.True(auto.GetProperty("executedTs").GetInt64() > 0);
        Assert.True(auto.GetProperty("evidenceCount").GetInt32() >= 1);
        Assert.Contains("配置版本", auto.GetProperty("actual").GetString());

        // 自动项不能手工改为通过。
        var manualAuto = await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/DC-02/record",
            new { status = "pass", actual = "手工", note = "" });
        Assert.Equal(HttpStatusCode.BadRequest, manualAuto.StatusCode);
        Assert.Contains("只能通过刷新自动采集", await manualAuto.Content.ReadAsStringAsync());

        // 现场实测项先留证，再记录通过。
        var noEvidence = await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/DC-09/record",
            new { status = "pass", actual = "报警触发恢复正常", note = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noEvidence.StatusCode);
        Assert.Contains("必须上传至少一份证据", await noEvidence.Content.ReadAsStringAsync());
        await AddNoteAsync(admin, runId, "DC-09", "报警触发、确认、恢复截图与说明");
        var recorded = await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/DC-09/record",
            new { status = "pass", actual = "报警触发、确认、恢复与通知正常", note = "现场测试" }));
        var dc09 = recorded.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "DC-09");
        Assert.Equal("pass", dc09.GetProperty("status").GetString());
        Assert.Equal("admin", dc09.GetProperty("operator").GetString());
        Assert.Equal(1, dc09.GetProperty("evidenceCount").GetInt32());
        Assert.Contains("检查方法：", recorded.GetProperty("plainText").GetString());
        Assert.Contains("证据文件：", recorded.GetProperty("plainText").GetString());

        var n = recorded.GetProperty("items").EnumerateArray().ToList();
        foreach (var item in n.Where(x => x.GetProperty("nature").GetString() == "automatic" && x.GetProperty("status").GetString() is not ("pass" or "not-applicable")))
        {
            // 测试环境没有现场网关/证书等外部事实：补证据后直接模拟自动项通过，专门验证后续签认与归档门禁。
            var key = item.GetProperty("key").GetString()!;
            await AddNoteAsync(admin, runId, key, key + " 自动项测试证据");
        }
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var autoRecords = await db.AcceptanceCaseRecords.Where(x => x.RunId == runId && x.Kind == "automatic" && x.Status != "pass" && x.Status != "not-applicable").ToListAsync();
            foreach (var record in autoRecords)
            {
                record.Status = "pass";
                record.Actual = "测试环境预置自动项通过";
                record.Executor = "system:automatic-test";
                record.ExecutedTs = now;
            }
            await db.SaveChangesAsync();
        }

        // 其余现场/归档项逐项留证并记录。
        var current = await JsonAsync(await admin.GetAsync($"/api/delivery-checklist/runs/{runId}"));
        foreach (var item in current.GetProperty("items").EnumerateArray().Where(x => x.GetProperty("nature").GetString() != "automatic" && x.GetProperty("status").GetString() == "not-executed"))
        {
            var key = item.GetProperty("key").GetString()!;
            await AddNoteAsync(admin, runId, key, key + " 现场执行记录与证据");
            await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/{key}/record",
                new { status = "pass", actual = key + " 实际结果符合预期", note = "现场检查完成" }));
        }

        var check = await JsonAsync(await admin.GetAsync($"/api/delivery-checklist/runs/{runId}"));
        Assert.Equal(16, check.GetProperty("counts").GetProperty("passed").GetInt32() + check.GetProperty("counts").GetProperty("notApplicable").GetInt32());
        Assert.False(check.GetProperty("readiness").GetProperty("ready").GetBoolean());
        Assert.Contains(check.GetProperty("readiness").GetProperty("blockers").EnumerateArray(), x => x.GetString()!.Contains("签认"));

        await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/signoffs",
            new { signerRole = "delivery", signerName = "交付工程师", signerIdentity = "EMP-001", signatureNote = "交付证据齐全" }));
        var sameIdentity = await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/signoffs",
            new { signerRole = "customer", signerName = "客户代表", signerIdentity = "EMP-001", signatureNote = "同意" });
        Assert.Equal(HttpStatusCode.BadRequest, sameIdentity.StatusCode);
        await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/signoffs",
            new { signerRole = "customer", signerName = "客户代表", signerIdentity = "CUST-7788", signatureNote = "验收通过" }));
        var scanBytes = Encoding.UTF8.GetBytes("%PDF-1.4 checklist signoff scan");
        await JsonAsync(await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/scan",
            new { fileName = "签认扫描件.pdf", contentType = "application/pdf", contentBase64 = Convert.ToBase64String(scanBytes) }));

        var ready = await JsonAsync(await admin.GetAsync($"/api/delivery-checklist/runs/{runId}"));
        Assert.True(ready.GetProperty("readiness").GetProperty("ready").GetBoolean(), ready.GetProperty("readiness").GetRawText());
        var locked = await JsonAsync(await admin.PostAsync($"/api/delivery-checklist/runs/{runId}/lock", null));
        Assert.True(locked.GetProperty("locked").GetBoolean());
        Assert.Equal("signed", locked.GetProperty("status").GetString());
        var hash = locked.GetProperty("signatureHash").GetString()!;
        Assert.Equal(64, hash.Length);
        var afterLock = await admin.PostAsJsonAsync($"/api/delivery-checklist/runs/{runId}/items/DC-09/record",
            new { status = "fail", actual = "篡改", note = "" });
        Assert.Equal(HttpStatusCode.Conflict, afterLock.StatusCode);

        var archiveResponse = await admin.GetAsync($"/api/delivery-checklist/runs/{runId}/archive");
        Assert.Equal(HttpStatusCode.OK, archiveResponse.StatusCode);
        var archiveBytes = await archiveResponse.Content.ReadAsByteArrayAsync();
        var archiveSha = archiveResponse.Headers.GetValues("X-Archive-Sha256").Single();
        Assert.Equal(Sha256Hex(archiveBytes), archiveSha);
        using var zip = new ZipArchive(new MemoryStream(archiveBytes), ZipArchiveMode.Read);
        var names = zip.Entries.Select(x => x.FullName).ToHashSet(StringComparer.Ordinal);
        foreach (var required in new[] { "delivery-checklist.txt", "delivery-checklist.json", "support/items.json", "support/evidence-index.json", "support/signoffs.json", "support/run.json", "manifest.json", "manifest.sha256", "SHA256SUMS.txt", "support/scan/签认扫描件.pdf" })
            Assert.Contains(required, names);
        using var manifest = JsonDocument.Parse(EntryBytes(zip, "manifest.json"));
        Assert.Equal("delivery-checklist", manifest.RootElement.GetProperty("archiveType").GetString());
        Assert.Equal(runId, manifest.RootElement.GetProperty("runId").GetString());
        Assert.True(manifest.RootElement.GetProperty("locked").GetBoolean());
        Assert.True(manifest.RootElement.GetProperty("files").GetArrayLength() >= 8);
        using var checklist = JsonDocument.Parse(EntryBytes(zip, "delivery-checklist.json"));
        Assert.Equal(16, checklist.RootElement.GetProperty("items").GetArrayLength());
        var text = Encoding.UTF8.GetString(EntryBytes(zip, "delivery-checklist.txt"));
        foreach (var key in Enumerable.Range(1, 16).Select(i => $"[DC-{i:D2}]")) Assert.Contains(key, text);
        Assert.Contains("检查方法：", text);
        Assert.Contains("是否通过：通过", text);
        Assert.Equal(Sha256Hex(scanBytes), Sha256Hex(EntryBytes(zip, "support/scan/签认扫描件.pdf")));
    }
}
