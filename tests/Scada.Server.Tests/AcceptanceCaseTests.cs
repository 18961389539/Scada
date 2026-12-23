using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class AcceptanceCaseTests : IAsyncLifetime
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

    private async Task<JsonElement> CreateRunAsync(HttpClient client, string phase, string environment, string? title = null)
    {
        var response = await client.PostAsJsonAsync("/api/project-acceptance/case-runs",
            new { phase, environment, title = title ?? $"{phase.ToUpperInvariant()} 验收测试运行" });
        return await JsonAsync(response);
    }

    private async Task<JsonElement> RecordAsync(HttpClient client, string runId, string caseKey, object body)
    {
        var response = await client.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/{caseKey}/record", body);
        return await JsonAsync(response);
    }

    private async Task<JsonElement> AddEvidenceAsync(HttpClient client, string runId, string caseKey, object body)
    {
        var response = await client.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/{caseKey}/evidence", body);
        return await JsonAsync(response);
    }

    private async Task<string> WriteFakeWriteTestAsync(JsonElement run, bool success, string message, string? checkedBy = "admin")
    {
        var service = _site.Services.GetRequiredService<ProjectAcceptanceService>();
        var dir = Path.Combine(service.Root, "write-tests");
        Directory.CreateDirectory(dir);
        var id = "WT-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var report = new
        {
            id,
            projectName = "SCADA",
            productVersion = run.GetProperty("productVersion").GetString(),
            checkedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            checkedBy = checkedBy ?? "admin",
            deviceId = _site.DeviceA,
            deviceName = "A区设备",
            tagId = _site.TagA,
            tagName = "A温度",
            value = 12.5,
            success,
            readBack = success ? (double?)12.5 : null,
            message,
            durationMs = 15,
            source = ProjectAcceptanceService.WriteTestSource,
            configVersion = run.GetProperty("configVersion").GetString(),
            configContentHash = run.GetProperty("configContentHash").GetString(),
            authorizationId = "DA-TEST-001",
            authorizedBy = "验收负责人",
            siteConditionsConfirmed = true,
            siteConfirmedBy = "现场工程师",
            siteConditionNote = "现场人员与设备安全已确认"
        };
        var payload = new { schema = 1, report };
        await File.WriteAllTextAsync(Path.Combine(dir, id + ".json"),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return id;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] EntryBytes(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidOperationException($"缺少 ZIP 条目 {name}");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Fact]
    public async Task CaseRun_CreateEnforcesPhaseEnvironmentAndReportBinding()
    {
        var admin = await _site.ClientAsync("admin");

        var wrongFat = await admin.PostAsJsonAsync("/api/project-acceptance/case-runs", new { phase = "fat", environment = "site" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongFat.StatusCode);
        Assert.Contains("仅允许 simulation 环境", await wrongFat.Content.ReadAsStringAsync());
        var wrongSat = await admin.PostAsJsonAsync("/api/project-acceptance/case-runs", new { phase = "sat", environment = "simulation" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongSat.StatusCode);
        Assert.Contains("仅允许 site 环境", await wrongSat.Content.ReadAsStringAsync());
        var noPhase = await admin.PostAsJsonAsync("/api/project-acceptance/case-runs", new { environment = "simulation" });
        Assert.Equal(HttpStatusCode.BadRequest, noPhase.StatusCode);

        var catalog = await JsonAsync(await admin.GetAsync("/api/project-acceptance/case-catalog?phase=fat"));
        Assert.Equal(8, catalog.GetArrayLength());
        Assert.All(catalog.EnumerateArray(), item => Assert.Equal("fat", item.GetProperty("phase").GetString()));

        var fat = await CreateRunAsync(admin, "fat", "simulation");
        var fatId = fat.GetProperty("id").GetString()!;
        Assert.StartsWith("FAT-", fatId);
        Assert.Equal("fat", fat.GetProperty("phase").GetString());
        Assert.Equal("simulation", fat.GetProperty("environment").GetString());
        Assert.Equal("active", fat.GetProperty("status").GetString());
        Assert.False(fat.GetProperty("locked").GetBoolean());
        var fatCases = fat.GetProperty("cases").EnumerateArray().ToList();
        Assert.Equal(8, fatCases.Count);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"FAT-{i:D2}"), fatCases.Select(item => item.GetProperty("caseKey").GetString()));
        Assert.All(fatCases, item => Assert.Equal("not-executed", item.GetProperty("status").GetString()));
        Assert.False(fat.GetProperty("readiness").GetProperty("ready").GetBoolean());
        Assert.Contains(fat.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("尚未执行"));
        Assert.Equal(8, fat.GetProperty("counts").GetProperty("notExecuted").GetInt32());

        var sat = await CreateRunAsync(admin, "sat", "site");
        var satId = sat.GetProperty("id").GetString()!;
        Assert.StartsWith("SAT-", satId);
        Assert.Equal("site", sat.GetProperty("environment").GetString());
        Assert.Equal(8, sat.GetProperty("cases").GetArrayLength());
        Assert.All(sat.GetProperty("cases").EnumerateArray(), item => Assert.StartsWith("SAT-", item.GetProperty("caseKey").GetString()));

        // 验收报告阶段绑定：FAT 报告不能用于 SAT 运行，引用证据也不能跨阶段。
        var fatReport = await JsonAsync(await admin.PostAsync("/api/project-acceptance/runs?phase=fat", null));
        var satReport = await JsonAsync(await admin.PostAsync("/api/project-acceptance/runs?phase=sat", null));
        var fatReportId = fatReport.GetProperty("id").GetString()!;
        var satReportId = satReport.GetProperty("id").GetString()!;
        var mismatchReport = await admin.PostAsJsonAsync("/api/project-acceptance/case-runs",
            new { phase = "sat", environment = "site", acceptanceReportId = fatReportId });
        Assert.Equal(HttpStatusCode.BadRequest, mismatchReport.StatusCode);
        Assert.Contains("报告阶段与运行阶段不一致", await mismatchReport.Content.ReadAsStringAsync());
        var linkedFat = await admin.PostAsJsonAsync("/api/project-acceptance/case-runs",
            new { phase = "fat", environment = "simulation", acceptanceReportId = fatReportId });
        var linkedFatView = await JsonAsync(linkedFat);
        Assert.Equal(fatReportId, linkedFatView.GetProperty("acceptanceReportId").GetString());

        var wrongEvidence = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{fatId}/cases/FAT-01/evidence",
            new { kind = "acceptance-report", sourceRecordId = satReportId, summary = "跨阶段报告" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongEvidence.StatusCode);
        Assert.Contains("另一阶段", await wrongEvidence.Content.ReadAsStringAsync());

        var rightEvidence = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{fatId}/cases/FAT-01/evidence",
            new { kind = "acceptance-report", sourceRecordId = fatReportId, summary = "FAT 自动验收报告" });
        var withEvidence = await JsonAsync(rightEvidence);
        var fatCase = withEvidence.GetProperty("cases").EnumerateArray().Single(item => item.GetProperty("caseKey").GetString() == "FAT-01");
        var evidence = Assert.Single(fatCase.GetProperty("evidence").EnumerateArray());
        Assert.Equal("acceptance-report", evidence.GetProperty("kind").GetString());
        Assert.Equal(fatReportId, evidence.GetProperty("sourceRecordId").GetString());
        Assert.True(evidence.GetProperty("simulated").GetBoolean());

        var list = await JsonAsync(await admin.GetAsync("/api/project-acceptance/case-runs?phase=fat"));
        Assert.Contains(list.EnumerateArray(), item => item.GetProperty("id").GetString() == fatId);
        Assert.DoesNotContain(list.EnumerateArray(), item => item.GetProperty("id").GetString() == satId);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/project-acceptance/case-runs/NOPE")).StatusCode);
    }

    [Fact]
    public async Task CaseRun_FullWorkflow_BlocksUntilClosed_DoubleSignsLocksAndArchivesVerifiableSevenMaterials()
    {
        var admin = await _site.ClientAsync("admin");
        var run = await CreateRunAsync(admin, "sat", "site", "SAT 客户见证验收");
        var runId = run.GetProperty("id").GetString()!;

        // 未完成前不能导出归档或锁定。
        var earlyArchive = await admin.GetAsync($"/api/project-acceptance/case-runs/{runId}/archive");
        Assert.Equal(HttpStatusCode.Conflict, earlyArchive.StatusCode);
        var earlyLock = await admin.PostAsync($"/api/project-acceptance/case-runs/{runId}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, earlyLock.StatusCode);
        var earlyLockBody = await earlyLock.Content.ReadAsStringAsync();
        Assert.Contains("尚未执行", earlyLockBody);
        Assert.Contains("缺少交付方（delivery）签认", earlyLockBody);
        Assert.Contains("缺少纸质签认扫描件", earlyLockBody);

        // 未执行/未知状态不可记为通过。
        var unknown = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-01/record",
            new { status = "unknown", actual = "不知道" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var notExecuted = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-01/record",
            new { status = "not-executed", actual = "未做" });
        Assert.Equal(HttpStatusCode.BadRequest, notExecuted.StatusCode);

        // 记录通过但无证据：应提示缺少关键证据。
        var recorded = await RecordAsync(admin, runId, "SAT-01", new { status = "pass", actual = "在线且通信正常" });
        var sat01 = recorded.GetProperty("cases").EnumerateArray().Single(item => item.GetProperty("caseKey").GetString() == "SAT-01");
        Assert.Equal("pass", sat01.GetProperty("status").GetString());
        Assert.Contains(recorded.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("SAT-01 缺少关键证据"));

        // 手工新增证据后不再缺证据；SAT 拒绝模拟值证据。
        var simulatedOnSat = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-01/evidence",
            new { kind = "note", summary = "模拟值", simulated = true });
        Assert.Equal(HttpStatusCode.BadRequest, simulatedOnSat.StatusCode);
        Assert.Contains("不接受模拟值证据", await simulatedOnSat.Content.ReadAsStringAsync());
        var ev1 = await AddEvidenceAsync(admin, runId, "SAT-01", new
        {
            kind = "note", summary = "现场通信检查记录", contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("SAT-01 现场通信正常"))
        });
        Assert.DoesNotContain(ev1.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("SAT-01 缺少关键证据"));

        // 真实动作用例按不适用记录时只需说明原因，不要求写入测试记录（正式通过仍必须关联 write-test）。
        var realActionNotApplicable = await RecordAsync(admin, runId, "SAT-04",
            new { status = "not-applicable", actual = "现场不具备写入条件", note = "演练站无现场 PLC" });
        var sat04NotApplicable = realActionNotApplicable.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("caseKey").GetString() == "SAT-04");
        Assert.Equal("not-applicable", sat04NotApplicable.GetProperty("status").GetString());
        Assert.True(sat04NotApplicable.GetProperty("writeTestId").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);

        // 真实动作：必须引用写入测试记录，且执行人不能与授权人/现场确认人相同。
        var pendingWrite = await WriteFakeWriteTestAsync(run, false, "设备反馈超时，待核实");
        var pendingPass = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-04/record",
            new { status = "pass", actual = "待核实", writeTestId = pendingWrite });
        Assert.Equal(HttpStatusCode.BadRequest, pendingPass.StatusCode);
        Assert.Contains("不能记为通过", await pendingPass.Content.ReadAsStringAsync());
        var pendingRecorded = await RecordAsync(admin, runId, "SAT-04", new { status = "fail", actual = "反馈超时", writeTestId = pendingWrite });
        var pendingCase = pendingRecorded.GetProperty("cases").EnumerateArray().Single(item => item.GetProperty("caseKey").GetString() == "SAT-04");
        Assert.Equal("pending-verification", pendingCase.GetProperty("status").GetString());
        Assert.Contains(pendingRecorded.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("超时待核实"));

        var samePersonWrite = await WriteFakeWriteTestAsync(run, true, "写入测试成功", checkedBy: "验收负责人");
        var samePerson = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-04/record",
            new { status = "pass", actual = "写入一致", writeTestId = samePersonWrite });
        Assert.Equal(HttpStatusCode.BadRequest, samePerson.StatusCode);
        Assert.Contains("必须为不同人员", await samePerson.Content.ReadAsStringAsync());

        var validWrite = await WriteFakeWriteTestAsync(run, true, "写入测试成功，回读一致");
        var withRealAction = await RecordAsync(admin, runId, "SAT-04", new { status = "pass", actual = "写入与回读一致", writeTestId = validWrite });
        var sat04 = withRealAction.GetProperty("cases").EnumerateArray().Single(item => item.GetProperty("caseKey").GetString() == "SAT-04");
        Assert.Equal("pass", sat04.GetProperty("status").GetString());
        Assert.Equal(validWrite, sat04.GetProperty("writeTestId").GetString());
        var writeEvidence = Assert.Single(sat04.GetProperty("evidence").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "write-test" && item.GetProperty("sourceRecordId").GetString() == validWrite);
        Assert.Equal(validWrite, writeEvidence.GetProperty("sourceRecordId").GetString());
        Assert.False(writeEvidence.GetProperty("simulated").GetBoolean());

        // 完成其余只读用例并附上证据。
        foreach (var key in new[] { "SAT-02", "SAT-03", "SAT-05", "SAT-06", "SAT-07", "SAT-08" })
        {
            await RecordAsync(admin, runId, key, new { status = "pass", actual = "现场检查通过", note = "客户见证" });
            await AddEvidenceAsync(admin, runId, key, new
            {
                kind = "note", summary = $"{key} 现场检查记录",
                contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key} 现场实测记录：通过"))
            });
        }
        var allPassed = await JsonAsync(await admin.GetAsync($"/api/project-acceptance/case-runs/{runId}"));
        Assert.Equal(8, allPassed.GetProperty("counts").GetProperty("passed").GetInt32());
        Assert.False(allPassed.GetProperty("readiness").GetProperty("ready").GetBoolean());
        Assert.DoesNotContain(allPassed.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("尚未执行") || item.GetString()!.Contains("缺少关键证据"));

        // 问题闭环：P0 未闭环阻止通过，必须复验通过。
        var findingResponse = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings",
            new { severity = "P0", title = "现场安全联锁未复位", description = "安全门联锁在验收时未复位", owner = "维修员" });
        var withFinding = await JsonAsync(findingResponse);
        var finding = Assert.Single(withFinding.GetProperty("findings").EnumerateArray());
        var findingId = finding.GetProperty("id").GetInt32();
        Assert.Equal("P0", finding.GetProperty("severity").GetString());
        Assert.Equal("open", finding.GetProperty("status").GetString());
        Assert.Contains(withFinding.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("P0 问题") && item.GetString()!.Contains("未闭环"));
        var lockWithP0 = await admin.PostAsync($"/api/project-acceptance/case-runs/{runId}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, lockWithP0.StatusCode);

        var retestFail = await JsonAsync(await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings/{findingId}/retest",
            new { result = "fail", note = "第一次复验仍异常" }));
        var openFinding = retestFail.GetProperty("findings").EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == findingId);
        Assert.Equal("open", openFinding.GetProperty("status").GetString());
        Assert.Equal(1, openFinding.GetProperty("retests").GetArrayLength());
        // 第一次复验失败后再次复验通过。
        var retestPass = await JsonAsync(await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings/{findingId}/retest",
            new { result = "pass", note = "联锁复位后复验通过" }));
        var verified = retestPass.GetProperty("findings").EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == findingId);
        Assert.Equal("verified", verified.GetProperty("status").GetString());
        Assert.Equal("admin", verified.GetProperty("closedBy").GetString());
        Assert.Equal(2, verified.GetProperty("retests").GetArrayLength());
        Assert.DoesNotContain(retestPass.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("未闭环"));
        var retestAgain = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings/{findingId}/retest",
            new { result = "pass", note = "重复复验" });
        Assert.Equal(HttpStatusCode.Conflict, retestAgain.StatusCode);

        // 双签认：交付方 + 客户方，身份必须独立不同；缺少扫描件仍不能锁定。
        var sign1 = await JsonAsync(await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/signoffs",
            new { signerRole = "delivery", signerName = "交付负责人", signerIdentity = "EMP-001", signatureNote = "同意交付" }));
        Assert.Single(sign1.GetProperty("signoffs").EnumerateArray());
        var duplicateSign = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/signoffs",
            new { signerRole = "delivery", signerName = "另一人", signerIdentity = "EMP-002", signatureNote = "重复" });
        Assert.Equal(HttpStatusCode.Conflict, duplicateSign.StatusCode);
        var sameIdentity = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/signoffs",
            new { signerRole = "customer", signerName = "客户代表", signerIdentity = "EMP-001", signatureNote = "通过" });
        Assert.Equal(HttpStatusCode.BadRequest, sameIdentity.StatusCode);
        Assert.Contains("不同身份", await sameIdentity.Content.ReadAsStringAsync());
        var sign2 = await JsonAsync(await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/signoffs",
            new { signerRole = "customer", signerName = "客户代表", signerIdentity = "CUST-002", signatureNote = "现场验收通过" }));
        Assert.Equal(2, sign2.GetProperty("signoffs").GetArrayLength());
        Assert.False(sign2.GetProperty("readiness").GetProperty("ready").GetBoolean());
        Assert.Contains(sign2.GetProperty("readiness").GetProperty("blockers").EnumerateArray(),
            item => item.GetString()!.Contains("缺少纸质签认扫描件"));
        var noScanLock = await admin.PostAsync($"/api/project-acceptance/case-runs/{runId}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, noScanLock.StatusCode);
        Assert.Contains("缺少纸质签认扫描件", await noScanLock.Content.ReadAsStringAsync());

        // 扫描件类型与大小校验。
        var badScanType = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/scan",
            new { fileName = "signoff.exe", contentType = "application/octet-stream", contentBase64 = Convert.ToBase64String([1, 2, 3]) });
        Assert.Equal(HttpStatusCode.BadRequest, badScanType.StatusCode);
        var scanBytes = Encoding.UTF8.GetBytes("%PDF-1.7\n纸质签认扫描件-测试\n%%EOF");
        var scanUpload = await JsonAsync(await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/scan",
            new { fileName = "纸签扫描件.pdf", contentType = "application/pdf", contentBase64 = Convert.ToBase64String(scanBytes) }));
        Assert.True(scanUpload.GetProperty("hasScan").GetBoolean());
        Assert.Equal(64, scanUpload.GetProperty("scanSha256").GetString()!.Length);
        Assert.True(scanUpload.GetProperty("readiness").GetProperty("ready").GetBoolean());

        // 锁定原件：双签认 + 扫描件齐全后签收，后续修改与重复锁定全部拒绝。
        var locked = await JsonAsync(await admin.PostAsync($"/api/project-acceptance/case-runs/{runId}/lock", null));
        Assert.Equal("signed", locked.GetProperty("status").GetString());
        Assert.True(locked.GetProperty("locked").GetBoolean());
        Assert.True(locked.GetProperty("signedTs").GetInt64() > 0);
        Assert.Equal(64, locked.GetProperty("signatureHash").GetString()!.Length);
        var lockedHash = locked.GetProperty("signatureHash").GetString();

        var afterLockRecord = await admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-01/record",
            new { status = "fail", actual = "锁定后篡改" });
        Assert.Equal(HttpStatusCode.Conflict, afterLockRecord.StatusCode);
        Assert.Contains("已签收锁定", await afterLockRecord.Content.ReadAsStringAsync());
        foreach (var request in new[]
        {
            admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/cases/SAT-01/evidence", new { kind = "note", summary = "篡改证据" }),
            admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings", new { severity = "P2", title = "锁定后问题" }),
            admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/findings/{findingId}/retest", new { result = "fail", note = "x" }),
            admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/signoffs", new { signerRole = "delivery", signerName = "x", signerIdentity = "x", signatureNote = "x" }),
            admin.PostAsJsonAsync($"/api/project-acceptance/case-runs/{runId}/scan", new { fileName = "x.pdf", contentType = "application/pdf", contentBase64 = Convert.ToBase64String(scanBytes) }),
            admin.PostAsync($"/api/project-acceptance/case-runs/{runId}/lock", null)
        })
        {
            var response = await request;
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("已签收锁定", await response.Content.ReadAsStringAsync());
        }

        // 七类材料 ZIP 与摘要校验。
        var archiveResponse = await admin.GetAsync($"/api/project-acceptance/case-runs/{runId}/archive");
        Assert.Equal(HttpStatusCode.OK, archiveResponse.StatusCode);
        Assert.Equal("application/zip", archiveResponse.Content.Headers.ContentType!.MediaType);
        Assert.Contains("acceptance-" + runId + ".zip", archiveResponse.Content.Headers.ContentDisposition?.ToString() ?? "");
        var headerManifest = archiveResponse.Headers.GetValues("X-Archive-Manifest-Sha256").Single();
        var headerArchive = archiveResponse.Headers.GetValues("X-Archive-Sha256").Single();
        var zipBytes = await archiveResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(headerArchive, Sha256Hex(zipBytes));

        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
        string[] required =
        [
            "01-FAT报告.html", "02-SAT报告.html", "03-测点检查清单.csv", "04-报警测试记录.csv",
            "05-设备通信报告.csv", "06-系统性能报告.csv", "07-未解决问题清单.csv",
            "manifest.json", "manifest.sha256", "SHA256SUMS.txt",
            "support/run.json", "support/plan.json", "support/cases.json",
            "support/findings-retests.json", "support/evidence-index.json", "support/signoffs.json",
            "support/scan/纸签扫描件.pdf"
        ];
        foreach (var name in required) Assert.Contains(name, names);

        var satHtml = Encoding.UTF8.GetString(EntryBytes(archive, "02-SAT报告.html"));
        Assert.Contains(runId, satHtml);
        Assert.Contains("现场验收（SAT）", satHtml);
        Assert.Contains("客户代表", satHtml);
        Assert.Contains("P0", satHtml);
        Assert.Contains("verified", satHtml);
        var fatHtml = Encoding.UTF8.GetString(EntryBytes(archive, "01-FAT报告.html"));
        Assert.Contains("本次交付归档未包含该阶段的独立验收运行", fatHtml);
        var issuesCsv = Encoding.UTF8.GetString(EntryBytes(archive, "07-未解决问题清单.csv"));
        Assert.Contains("现场安全联锁未复位", issuesCsv);

        var manifestBytes = EntryBytes(archive, "manifest.json");
        Assert.Equal(headerManifest, Sha256Hex(manifestBytes));
        Assert.Equal($"{headerManifest}  manifest.json\n", Encoding.UTF8.GetString(EntryBytes(archive, "manifest.sha256")));
        using var manifest = JsonDocument.Parse(manifestBytes);
        Assert.Equal(runId, manifest.RootElement.GetProperty("runId").GetString());
        Assert.Equal("sat", manifest.RootElement.GetProperty("phase").GetString());
        Assert.Equal("site", manifest.RootElement.GetProperty("environment").GetString());
        Assert.True(manifest.RootElement.GetProperty("locked").GetBoolean());
        Assert.Equal(lockedHash, manifest.RootElement.GetProperty("signatureHash").GetString());
        Assert.Equal(Sha256Hex(scanBytes), manifest.RootElement.GetProperty("scanSha256").GetString());
        Assert.Equal(7, manifest.RootElement.GetProperty("categories").GetArrayLength());
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var path = file.GetProperty("path").GetString()!;
            var bytes = EntryBytes(archive, path);
            Assert.Equal(file.GetProperty("sha256").GetString(), Sha256Hex(bytes));
            Assert.Equal(file.GetProperty("size").GetInt64(), bytes.Length);
        }

        var sums = Encoding.UTF8.GetString(EntryBytes(archive, "SHA256SUMS.txt"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split("  ", 2))
            .ToDictionary(parts => parts[1], parts => parts[0]);
        var expectedFiles = names.Where(name => name != "SHA256SUMS.txt").ToHashSet(StringComparer.Ordinal);
        Assert.Equal(expectedFiles.Count, sums.Count);
        foreach (var (path, hash) in sums)
        {
            Assert.Contains(path, expectedFiles);
            Assert.Equal(hash, Sha256Hex(EntryBytes(archive, path)));
        }
        Assert.Equal(Sha256Hex(scanBytes), Sha256Hex(EntryBytes(archive, "support/scan/纸签扫描件.pdf")));

        var final = await JsonAsync(await admin.GetAsync($"/api/project-acceptance/case-runs/{runId}"));
        Assert.True(final.GetProperty("locked").GetBoolean());
        Assert.Equal("signed", final.GetProperty("status").GetString());
    }

    [Fact]
    public async Task CaseRunEndpoints_RequireAuthentication()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/project-acceptance/case-runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/project-acceptance/case-catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/project-acceptance/case-runs",
            new { phase = "fat", environment = "simulation" })).StatusCode);
    }
}
