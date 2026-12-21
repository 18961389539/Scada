using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Tests;

public sealed class TraceabilityApiTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private IDbContextFactory<RuntimeDbContext> Runtime() => site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    [Fact]
    public async Task OutcomeFiltersPrecedePaginationRespectAreasAndNeverReclassifyHistory()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var admin = await site.ClientAsync("admin");
        using var operatorA = await site.ClientAsync("opA");
        async Task<int> Trigger(int deviceId)
        {
            var response = await admin.PostAsJsonAsync("/api/tags", new
            {
                deviceId, name = "outcome-" + Guid.NewGuid().ToString("N"), area = "HoldingRegister", address = site.NextTagAddress(),
                dataType = "UInt16", scale = 1, offset = 0, writable = true, archiveMode = "None", deadband = 0, archivePeriodSec = 600
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        object Input(int trigger, int tag, double pass = 1, double fail = 2, int revision = 0) => new
        {
            name = "outcome-" + trigger, enabled = false, triggerTagId = trigger, snSource = "WebScan",
            snTagIds = Array.Empty<int>(), fields = new[] { new TraceabilityField("Inspection", tag, new(pass, fail)) }, revision,
            duplicateCheckEnabled = true
        };
        var triggerA = await Trigger(site.DeviceA);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/traceability/jobs", Input(triggerA, site.TagA, 1, 1))).StatusCode);
        var responseA = await admin.PostAsJsonAsync("/api/traceability/jobs", Input(triggerA, site.TagA));
        Assert.Equal(HttpStatusCode.Created, responseA.StatusCode);
        var jobA = await responseA.Content.ReadFromJsonAsync<JsonElement>();
        var idA = jobA.GetProperty("id").GetInt32();
        Assert.True(jobA.GetProperty("duplicateCheckEnabled").GetBoolean());
        var triggerB = await Trigger(site.DeviceB);
        var responseB = await admin.PostAsJsonAsync("/api/traceability/jobs", Input(triggerB, site.TagB));
        Assert.Equal(HttpStatusCode.Created, responseB.StatusCode);
        var idB = (await responseB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var sn = "OUTCOMES-" + Guid.NewGuid().ToString("N");
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var outcomes = new[] { TraceabilityOutcome.Failed, TraceabilityOutcome.Unknown, TraceabilityOutcome.Passed, TraceabilityOutcome.NotEvaluated, TraceabilityOutcome.Failed };
            for (var index = 0; index < outcomes.Length; index++)
                runtime.TraceabilityRecords.Add(new TraceabilityRecord
                {
                    JobId = idA, JobName = "A", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = sn,
                    Ts = ScadaTime.NowMs() - 100 - index, Outcome = outcomes[index], Acknowledged = true
                });
            runtime.TraceabilityRecords.Add(new TraceabilityRecord
            {
                JobId = idB, JobName = "B", AreaId = site.AreaB, CycleId = Guid.NewGuid(), Sn = sn,
                Ts = ScadaTime.NowMs(), Outcome = TraceabilityOutcome.Failed, Acknowledged = true
            });
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
        var failed = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/records?sn={sn}&outcome=Failed&pageSize=1");
        Assert.Equal(2, failed.GetProperty("total").GetInt32());
        var item = Assert.Single(failed.GetProperty("items").EnumerateArray());
        Assert.Equal(idA, item.GetProperty("jobId").GetInt32());
        Assert.Equal("Failed", item.GetProperty("outcome").GetString());
        Assert.True(item.GetProperty("acknowledged").GetBoolean());
        var second = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/records?sn={sn}&outcome=Failed&pageSize=1&page=2");
        Assert.NotEqual(item.GetProperty("id").GetInt64(), Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await operatorA.GetAsync("/api/traceability/records?outcome=999")).StatusCode);
        var changed = await admin.PutAsJsonAsync($"/api/traceability/jobs/{idA}", Input(triggerA, site.TagA, 2, 1, jobA.GetProperty("revision").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        foreach (var (outcome, count) in new[] { ("Failed", 2), ("Passed", 1), ("Unknown", 1), ("NotEvaluated", 1) })
        {
            var records = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/records?sn={sn}&outcome={outcome}");
            Assert.Equal(count, records.GetProperty("total").GetInt32());
            Assert.All(records.GetProperty("items").EnumerateArray(), row => Assert.Equal(outcome, row.GetProperty("outcome").GetString()));
        }
    }

    [Theory]
    [InlineData("Tcp")]
    [InlineData("Serial")]
    public async Task ScannerSettingsRoundTripAndConflictsAreRejected(string source)
    {
        using var admin = await site.ClientAsync("admin");
        async Task<int> Trigger()
        {
            var response = await admin.PostAsJsonAsync("/api/tags", new
            {
                deviceId = site.DeviceA, name = "scanner-" + Guid.NewGuid().ToString("N"), area = "HoldingRegister", address = site.NextTagAddress(),
                dataType = "UInt16", scale = 1, offset = 0, writable = true, archiveMode = "None", deadband = 0, archivePeriodSec = 600
            });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        var scanner = new { tcpMode = "Server", host = "127.0.0.1", port = 29541, serialPort = "scada-test-" + Guid.NewGuid().ToString("N"),
            baudRate = 19200, dataBits = 8, parity = "Even", stopBits = "Two", terminator = "Lf", encoding = "Ascii" };
        object Input(int trigger, object settings) => new { name = "scanner-" + trigger, enabled = true, triggerTagId = trigger, snSource = source,
            snFormat = "Numeric", snTagIds = Array.Empty<int>(), fields = new[] { new { name = "Current", tagId = site.TagA } }, scanner = settings };
        var firstTrigger = await Trigger();
        var secondTrigger = await Trigger();
        var invalid = await admin.PostAsJsonAsync("/api/traceability/jobs", Input(firstTrigger, new { host = "", port = 0, serialPort = "", baudRate = 0 }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var created = await admin.PostAsJsonAsync("/api/traceability/jobs", Input(firstTrigger, scanner));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var job = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = job.GetProperty("id").GetInt32();
        try
        {
            Assert.Equal("Lf", job.GetProperty("scanner").GetProperty("terminator").GetString());
            Assert.Equal(19200, job.GetProperty("scanner").GetProperty("baudRate").GetInt32());
            var conflict = await admin.PostAsJsonAsync("/api/traceability/jobs", Input(secondTrigger, scanner));
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/traceability/jobs/{id}/scan", new { sn = "WEB-NOT-ALLOWED" })).StatusCode);
            var jobs = await admin.GetFromJsonAsync<JsonElement[]>("/api/traceability/jobs");
            Assert.Equal(scanner.serialPort, jobs!.Single(item => item.GetProperty("id").GetInt32() == id).GetProperty("scanner").GetProperty("serialPort").GetString());
        }
        finally
        {
            await using var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
            (await db.TraceabilityJobs.SingleAsync(item => item.Id == id)).Enabled = false;
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task JobsRecordsAndScanBindingsRespectAreaAndClientPermissions()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var admin = await site.ClientAsync("admin");
        using var operatorA = await site.ClientAsync("opA");
        using var configA = await site.ClientAsync("cfgA");
        async Task<JsonElement> Ok(HttpResponseMessage response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task<int> Trigger(int deviceId) => (await Ok(await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId, name = "trace-trigger-" + Guid.NewGuid().ToString("N"), area = "HoldingRegister", address = site.NextTagAddress(),
            dataType = "UInt16", scale = 1, offset = 0, writable = true, archiveMode = "None", deadband = 0, archivePeriodSec = 600
        }))).GetProperty("id").GetInt32();
        var triggerA = await Trigger(site.DeviceA);
        var triggerB = await Trigger(site.DeviceB);
        object Input(int trigger, int tag) => new { name = "trace-" + trigger, enabled = true, triggerTagId = trigger, snSource = "WebScan",
            snFormat = "Numeric", snTagIds = Array.Empty<int>(), fields = new[] { new { name = "Current", tagId = tag } }, scanExpirySeconds = 300 };
        var jobA = await Ok(await admin.PostAsJsonAsync("/api/traceability/jobs", Input(triggerA, site.TagA)));
        var jobB = await Ok(await admin.PostAsJsonAsync("/api/traceability/jobs", Input(triggerB, site.TagB)));
        var idA = jobA.GetProperty("id").GetInt32();
        var idB = jobB.GetProperty("id").GetInt32();
        var visible = await operatorA.GetFromJsonAsync<JsonElement[]>("/api/traceability/jobs");
        Assert.Contains(visible!, job => job.GetProperty("id").GetInt32() == idA);
        Assert.DoesNotContain(visible!, job => job.GetProperty("id").GetInt32() == idB);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorA.PostAsJsonAsync($"/api/traceability/jobs/{idB}/scan", new { sn = "FOREIGN" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await configA.PostAsJsonAsync($"/api/traceability/jobs/{idA}/scan", new { sn = "READONLY" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await configA.PostAsJsonAsync("/api/traceability/jobs", Input(triggerA, site.TagA))).StatusCode);
        await Ok(await operatorA.PostAsJsonAsync($"/api/traceability/jobs/{idA}/scan", new { sn = "OWN-SN" }));
        Assert.Equal(HttpStatusCode.Conflict, (await operatorA.PostAsJsonAsync($"/api/traceability/jobs/{idA}/scan", new { sn = "REPLACEMENT" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await operatorA.DeleteAsync($"/api/traceability/jobs/{idA}/scan")).StatusCode);
        var options = site.Services.GetRequiredService<IOptionsMonitor<MobileOptions>>().CurrentValue;
        try
        {
            options.AllowControl = false;
            using var mobile = new HttpRequestMessage(HttpMethod.Post, $"/api/traceability/jobs/{idA}/scan") { Content = JsonContent.Create(new { sn = "MOBILE" }) };
            mobile.Headers.Add(ClientControlPolicy.ClientHeader, "mobile");
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(mobile)).StatusCode);
        }
        finally { options.AllowControl = true; }
        var factory = site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            runtime.TraceabilityRecords.AddRange(
                new TraceabilityRecord { JobId = idA, JobName = "A", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = "SHARED", Ts = ScadaTime.NowMs() },
                new TraceabilityRecord { JobId = idB, JobName = "B", AreaId = site.AreaB, CycleId = Guid.NewGuid(), Sn = "SHARED", Ts = ScadaTime.NowMs() });
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
        var records = await Ok(await operatorA.GetAsync("/api/traceability/records?sn=SHARED"));
        Assert.Equal(1, records.GetProperty("total").GetInt32());
        Assert.Equal(idA, records.GetProperty("items")[0].GetProperty("jobId").GetInt32());
    }

    [Fact]
    public async Task RecordQueryRejectsInvalidRangeInChinese()
    {
        using var admin = await site.ClientAsync("admin");
        var response = await admin.GetAsync("/api/traceability/records?from=20&to=10");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("序列号或时间范围无效", body);
        Assert.DoesNotContain("Invalid SN", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AttemptsFilterByKindAndRespectAreaPermissions()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        var missingId = Guid.NewGuid();
        runtime.TraceabilityAttempts.AddRange(
            new TraceabilityAttempt { Id = Guid.NewGuid(), JobId = 1, JobName = "A工位", AreaId = site.AreaA, Sn = "DUP-1", StartedTs = now - 1000, ClosedTs = now - 500, Reply = 3, FailureKind = TraceabilityFailureKind.Duplicate },
            new TraceabilityAttempt { Id = Guid.NewGuid(), JobId = 2, JobName = "B工位", AreaId = site.AreaB, Sn = "DUP-2", StartedTs = now - 2000, ClosedTs = now - 1500, Reply = 3, FailureKind = TraceabilityFailureKind.Duplicate },
            new TraceabilityAttempt { Id = missingId, JobId = 3, JobName = "A工位", AreaId = site.AreaA, Sn = null, StartedTs = now - 3000, ClosedTs = now - 2500, Reply = 3, FailureKind = TraceabilityFailureKind.MissingSn });
        await runtime.SaveChangesAsync();
        var duplicate = await operatorA.GetFromJsonAsync<JsonElement>("/api/traceability/attempts?kind=Duplicate");
        Assert.Equal(1, duplicate.GetProperty("total").GetInt32());
        Assert.Equal("DUP-1", duplicate.GetProperty("items")[0].GetProperty("sn").GetString());
        var missing = await operatorA.GetFromJsonAsync<JsonElement>("/api/traceability/attempts?kind=MissingSn");
        Assert.Equal(1, missing.GetProperty("total").GetInt32());
        Assert.Equal("MissingSn", missing.GetProperty("items")[0].GetProperty("failureKind").GetString());
        Assert.Equal("未关联", missing.GetProperty("items")[0].GetProperty("sn").ValueKind == JsonValueKind.Null ? "未关联" : "有值");
        var focused = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/attempts?attemptId={missingId}");
        Assert.Equal(1, focused.GetProperty("total").GetInt32());
        Assert.Equal(missingId, focused.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task RepeatedOnlyStaysWithinJobAndReturnsOccurrenceCount()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var admin = await site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        runtime.TraceabilityRecords.AddRange(
            new TraceabilityRecord { JobId = 11, JobName = "A工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = "SAME", Ts = now - 1000, Outcome = TraceabilityOutcome.Passed },
            new TraceabilityRecord { JobId = 11, JobName = "A工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = "SAME", Ts = now - 2000, Outcome = TraceabilityOutcome.Passed },
            new TraceabilityRecord { JobId = 12, JobName = "B工位", AreaId = site.AreaB, CycleId = Guid.NewGuid(), Sn = "SAME", Ts = now - 500, Outcome = TraceabilityOutcome.Passed });
        await runtime.SaveChangesAsync();
        var result = await admin.GetFromJsonAsync<JsonElement>("/api/traceability/records?sn=SAME&repeatedOnly=true");
        Assert.Equal(2, result.GetProperty("total").GetInt32());
        Assert.All(result.GetProperty("items").EnumerateArray(), item =>
        {
            Assert.Equal(11, item.GetProperty("jobId").GetInt32());
            Assert.Equal(2, item.GetProperty("occurrenceCount").GetInt32());
        });
        var legacy = await admin.GetFromJsonAsync<JsonElement>("/api/traceability/records?sn=SAME&duplicateOnly=true");
        Assert.Equal(2, legacy.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ManualRecordNeverOverwritesOriginalAndIsAudited()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        int jobId;
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var job = new TraceabilityJob { Name = "补录工位", Enabled = true, TriggerTagId = site.TagA, SnSource = TraceabilitySnSource.WebScan };
            db.TraceabilityJobs.Add(job);
            await db.SaveChangesAsync();
            jobId = job.Id;
        }
        var original = new TraceabilityRecord { JobId = jobId, JobName = "补录工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = "MANUAL-SN", Ts = ScadaTime.NowMs() - 1000, ValuesJson = "[]", Outcome = TraceabilityOutcome.Passed };
        runtime.TraceabilityRecords.Add(original);
        await runtime.SaveChangesAsync();
        var response = await operatorA.PostAsJsonAsync("/api/traceability/manual-records", new
        {
            sn = "MANUAL-SN", jobId, ts = ScadaTime.NowMs(), values = new[] { new { name = "Current", tagId = site.TagA, value = 12.3, unit = "A", outcome = "Passed" } },
            outcome = "Passed", source = "Manual", reason = "现场仪表故障后补录", originalRecordId = original.Id
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var unchanged = await runtime.TraceabilityRecords.SingleAsync(row => row.Id == original.Id);
        Assert.Equal("[]", unchanged.ValuesJson);
        var manual = await runtime.TraceabilityManualRecords.SingleAsync();
        Assert.Equal("MANUAL-SN", manual.Sn);
        Assert.Equal("现场仪表故障后补录", manual.Reason);
        Assert.Equal(original.Id, manual.OriginalRecordId);
        Assert.Contains("Current", manual.ValuesJson);
        Assert.True(await runtime.OperationLogs.AnyAsync(log => log.Action == "人工补录追溯记录"));
    }

    [Fact]
    public async Task JobVersionsAreWrittenOnEverySave()
    {
        using var admin = await site.ClientAsync("admin");
        var triggerResponse = await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = site.DeviceA, name = "version-trigger-" + Guid.NewGuid().ToString("N"), area = "HoldingRegister",
            address = site.NextTagAddress(), dataType = "UInt16", scale = 1, offset = 0, writable = true,
            archiveMode = "None", deadband = 0, archivePeriodSec = 600
        });
        Assert.True(triggerResponse.IsSuccessStatusCode, await triggerResponse.Content.ReadAsStringAsync());
        var triggerId = (await triggerResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        object Input(string name, long revision) => new
        {
            name, enabled = false, triggerTagId = triggerId, snSource = "WebScan", snFormat = "Numeric",
            snTagIds = Array.Empty<int>(), fields = new[] { new { name = "Current", tagId = site.TagA } }, revision
        };
        var created = await admin.PostAsJsonAsync("/api/traceability/jobs", Input("版本工位", 0));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var job = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = job.GetProperty("id").GetInt32();
        var first = await admin.GetFromJsonAsync<JsonElement>($"/api/traceability/jobs/{id}/versions");
        Assert.Single(first.EnumerateArray());
        Assert.Equal(1, first[0].GetProperty("revision").GetInt64());
        Assert.Equal("版本工位", first[0].GetProperty("snapshot").GetProperty("name").GetString());
        var updated = await admin.PutAsJsonAsync($"/api/traceability/jobs/{id}", Input("版本工位2", job.GetProperty("revision").GetInt64()));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var second = await admin.GetFromJsonAsync<JsonElement>($"/api/traceability/jobs/{id}/versions");
        Assert.Equal(2, second.GetArrayLength());
        Assert.Equal(2, second[0].GetProperty("revision").GetInt64());
        Assert.Equal("版本工位2", second[0].GetProperty("snapshot").GetProperty("name").GetString());
    }

    [Fact]
    public async Task SnHistoryLinksOnlyUniqueBatchAndNeverGuessesByTime()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        runtime.QualitySnBindings.Add(new QualitySnBinding
        {
            Sn = "HIS-1", BatchNo = "B-HIS", Product = "P", AreaId = site.AreaA, Active = true, Source = "Manual", CreatedBy = "admin"
        });
        runtime.ProductionBatches.Add(new ProductionBatch
        {
            BatchNumber = "B-HIS", AreaId = site.AreaA, UnitId = 1, UnitName = "线1", RecipeId = 1, RecipeName = "配方",
            RecipeVersion = 3, Status = ProductionBatchStatus.Completed, StartedTs = now - 5000, EndedTs = now
        });
        runtime.TraceabilityRecords.Add(new TraceabilityRecord
        {
            JobId = 1, JobName = "A工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = "HIS-1", Ts = now - 1000,
            Outcome = TraceabilityOutcome.Passed
        });
        runtime.TraceabilityAttempts.Add(new TraceabilityAttempt
        {
            Id = Guid.NewGuid(), JobId = 1, JobName = "A工位", AreaId = site.AreaA, Sn = "HIS-1", StartedTs = now - 2000,
            ClosedTs = now - 1500, Reply = 3, FailureKind = TraceabilityFailureKind.ReadFailed, Error = "读取失败"
        });
        runtime.QualityInspections.Add(new QualityInspection
        {
            Sn = "HIS-1", BatchNo = "B-HIS", Product = "P", AreaId = site.AreaA, Result = QualityResult.Passed,
            Inspector = "qc", Ts = now - 500
        });
        await runtime.SaveChangesAsync();
        var history = await operatorA.GetFromJsonAsync<JsonElement>("/api/traceability/sn/HIS-1/history");
        Assert.Equal("Bound", history.GetProperty("batch").GetProperty("state").GetString());
        Assert.Equal("B-HIS", history.GetProperty("batch").GetProperty("batchNumber").GetString());
        Assert.Equal(3, history.GetProperty("events").GetArrayLength());
        var eventTypes = history.GetProperty("events").EnumerateArray().Select(item => item.GetProperty("type").GetString()).ToList();
        Assert.Equal(["captureFailure", "capture", "inspection"], eventTypes);
        runtime.QualitySnBindings.Add(new QualitySnBinding
        {
            Sn = "HIS-2", BatchNo = "", Product = "P", AreaId = site.AreaA, Active = true, Source = "Manual", CreatedBy = "admin"
        });
        runtime.ProductionBatches.Add(new ProductionBatch
        {
            BatchNumber = "B-OVERLAP", AreaId = site.AreaA, UnitId = 1, UnitName = "线1", RecipeId = 1, RecipeName = "配方",
            RecipeVersion = 1, Status = ProductionBatchStatus.Running, StartedTs = now - 5000, EndedTs = now
        });
        await runtime.SaveChangesAsync();
        var unbound = await operatorA.GetFromJsonAsync<JsonElement>("/api/traceability/sn/HIS-2/history");
        Assert.Equal("Unbound", unbound.GetProperty("batch").GetProperty("state").GetString());
    }

    [Fact]
    public async Task SnHistoryDiagnosisDistinguishesNoScanFromInsufficientVisibility()
    {
        using var admin = await site.ClientAsync("admin");
        using var operatorA = await site.ClientAsync("opA");
        var sn = "NO-SCAN-" + Guid.NewGuid().ToString("N");
        var adminView = await admin.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/history");
        Assert.Equal("NoScanReceived", adminView.GetProperty("diagnosis").GetProperty("state").GetString());
        var limitedView = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/history");
        Assert.Equal("UnableToDetermine", limitedView.GetProperty("diagnosis").GetProperty("state").GetString());
    }

    [Fact]
    public async Task SnHistoryDiagnosisKeepsHistoricalCaptureAndLaterFailureTogether()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        var sn = "SPLIT-" + Guid.NewGuid().ToString("N");
        runtime.TraceabilityRecords.Add(new TraceabilityRecord
        {
            JobId = 1, JobName = "A工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 2000,
            Outcome = TraceabilityOutcome.Passed, Acknowledged = true
        });
        runtime.TraceabilityAttempts.Add(new TraceabilityAttempt
        {
            Id = Guid.NewGuid(), JobId = 2, JobName = "B工位", AreaId = site.AreaA, Sn = sn, StartedTs = now - 1000,
            ClosedTs = now - 900, Reply = 4, FailureKind = TraceabilityFailureKind.ReadFailed, Error = "读点超时"
        });
        await runtime.SaveChangesAsync();
        var history = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/history");
        Assert.Equal("CaptureFailed", history.GetProperty("diagnosis").GetProperty("state").GetString());
        var facts = history.GetProperty("diagnosis").GetProperty("facts").EnumerateArray().ToList();
        Assert.Contains(facts, item => item.GetProperty("kind").GetString() == "capture"
            && item.GetProperty("state").GetString() == "Acknowledged" && item.GetProperty("jobName").GetString() == "A工位");
        Assert.Contains(facts, item => item.GetProperty("kind").GetString() == "captureFailure"
            && item.GetProperty("state").GetString() == "Failed" && item.GetProperty("jobName").GetString() == "B工位");
    }

    [Fact]
    public async Task SnHistoryDiagnosisReportsHistoryOnlyForInspectionOrManualEvidence()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        var inspected = "HIST-INSPECT-" + Guid.NewGuid().ToString("N");
        var manual = "HIST-MANUAL-" + Guid.NewGuid().ToString("N");
        runtime.QualityInspections.Add(new QualityInspection
        {
            Sn = inspected, AreaId = site.AreaA, Result = QualityResult.Passed, Inspector = "qc", Ts = now - 1000
        });
        runtime.TraceabilityManualRecords.Add(new TraceabilityManualRecord
        {
            Sn = manual, JobId = 1, JobName = "A工位", AreaId = site.AreaA, Ts = now - 500,
            Outcome = TraceabilityOutcome.NotEvaluated, Source = "Manual", Reason = "设备恢复补录",
            ValuesJson = "[]", Operator = "op"
        });
        await runtime.SaveChangesAsync();
        var inspectedView = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{inspected}/history");
        Assert.Equal("HistoryOnly", inspectedView.GetProperty("diagnosis").GetProperty("state").GetString());
        Assert.Contains(inspectedView.GetProperty("diagnosis").GetProperty("facts").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "inspection");
        var manualView = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{manual}/history");
        Assert.Equal("HistoryOnly", manualView.GetProperty("diagnosis").GetProperty("state").GetString());
        Assert.Contains(manualView.GetProperty("diagnosis").GetProperty("facts").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "manual");
    }

    [Fact]
    public async Task SnHistoryPagesOlderEventsByStableCursor()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        var sn = "PAGE-" + Guid.NewGuid().ToString("N");
        for (var index = 0; index < 5; index++)
            runtime.TraceabilityRecords.Add(new TraceabilityRecord
            {
                JobId = 1, JobName = "A工位", AreaId = site.AreaA, CycleId = Guid.NewGuid(), Sn = sn,
                Ts = now - 5000 + index * 1000, Outcome = TraceabilityOutcome.Passed, Acknowledged = true
            });
        await runtime.SaveChangesAsync();
        var first = await operatorA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/history?limit=2");
        Assert.Equal(2, first.GetProperty("events").GetArrayLength());
        Assert.Equal(2, first.GetProperty("page").GetProperty("limit").GetInt32());
        Assert.True(first.GetProperty("page").GetProperty("hasMore").GetBoolean());
        var second = await FetchOlder(operatorA, sn, first);
        Assert.Equal(2, second.GetProperty("events").GetArrayLength());
        Assert.True(second.GetProperty("page").GetProperty("hasMore").GetBoolean());
        var third = await FetchOlder(operatorA, sn, second);
        Assert.Single(third.GetProperty("events").EnumerateArray());
        Assert.False(third.GetProperty("page").GetProperty("hasMore").GetBoolean());
        var keys = first.GetProperty("events").EnumerateArray().Concat(second.GetProperty("events").EnumerateArray())
            .Concat(third.GetProperty("events").EnumerateArray())
            .Select(item => item.GetProperty("eventKey").GetString()).ToList();
        Assert.Equal(5, keys.Distinct().Count());
    }

    [Fact]
    public async Task RecordsExposeCycleAndRawSnWhileManualEntriesStayInSeparateEndpoint()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        using var admin = await site.ClientAsync("admin");
        var triggerResponse = await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = site.DeviceA, name = "cycle-" + Guid.NewGuid().ToString("N"), area = "HoldingRegister",
            address = site.NextTagAddress(), dataType = "UInt16", scale = 1, offset = 0, writable = true,
            archiveMode = "None", deadband = 0, archivePeriodSec = 600
        });
        Assert.Equal(HttpStatusCode.Created, triggerResponse.StatusCode);
        var triggerId = (await triggerResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var jobResponse = await admin.PostAsJsonAsync("/api/traceability/jobs", new
        {
            name = "cycle-job-" + triggerId, enabled = false, triggerTagId = triggerId, snSource = "WebScan",
            snTagIds = Array.Empty<int>(), fields = new[] { new { name = "Current", tagId = site.TagA } }, revision = 0
        });
        Assert.Equal(HttpStatusCode.Created, jobResponse.StatusCode);
        var jobId = (await jobResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var sn = "000123";
        var now = ScadaTime.NowMs();
        runtime.TraceabilityRecords.Add(new TraceabilityRecord
        {
            JobId = jobId, JobName = "cycle-job-" + triggerId, AreaId = site.AreaA, CycleId = Guid.NewGuid(),
            Sn = sn, RawSn = " 000123 ", NormalizedSn = sn, SnPath = "Text", CycleNo = "CYC-API-1",
            Ts = now, Outcome = TraceabilityOutcome.Passed, Acknowledged = true
        });
        await runtime.SaveChangesAsync();
        var records = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/traceability/records?cycleNo=CYC-API-1&jobId={jobId}");
        var record = Assert.Single(records.GetProperty("items").EnumerateArray());
        Assert.Equal("CYC-API-1", record.GetProperty("cycleNo").GetString());
        Assert.Equal(" 000123 ", record.GetProperty("rawSn").GetString());
        Assert.Equal("000123", record.GetProperty("normalizedSn").GetString());
        Assert.Equal("Text", record.GetProperty("snPath").GetString());

        var manualResponse = await admin.PostAsJsonAsync("/api/traceability/manual-records", new
        {
            sn = " 000123 ", jobId, ts = now + 1000,
            values = new[] { new { name = "Current", tagId = site.TagA, value = 12.5, unit = "A" } },
            outcome = "NotEvaluated", source = "Manual", reason = "设备回写超时后人工补录", cycleNo = "CYC-API-2"
        });
        Assert.True(manualResponse.IsSuccessStatusCode, await manualResponse.Content.ReadAsStringAsync());
        var manual = await manualResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(" 000123 ", manual.GetProperty("rawSn").GetString());
        Assert.Equal("000123", manual.GetProperty("normalizedSn").GetString());
        Assert.Equal("CYC-API-2", manual.GetProperty("cycleNo").GetString());

        // 人工补录不混入设备实采记录；两者分别按各自接口分栏查询。
        var deviceOnly = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/traceability/records?sn={Uri.EscapeDataString(sn)}&cycleNo=CYC-API-2&jobId={jobId}");
        Assert.Equal(0, deviceOnly.GetProperty("total").GetInt32());
        var manualOnly = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/traceability/manual-records?sn={Uri.EscapeDataString(sn)}&cycleNo=CYC-API-2&jobId={jobId}");
        var manualRow = Assert.Single(manualOnly.GetProperty("items").EnumerateArray());
        Assert.Equal("CYC-API-2", manualRow.GetProperty("cycleNo").GetString());
        Assert.Equal("000123", manualRow.GetProperty("normalizedSn").GetString());
    }

    private static async Task<JsonElement> FetchOlder(HttpClient client, string sn, JsonElement page)
    {
        var cursor = page.GetProperty("page");
        var query = $"?limit=2&beforeTs={cursor.GetProperty("nextBeforeTs").GetInt64()}"
            + $"&beforeType={Uri.EscapeDataString(cursor.GetProperty("nextBeforeType").GetString()!)}"
            + $"&beforeEventKey={Uri.EscapeDataString(cursor.GetProperty("nextBeforeEventKey").GetString()!)}";
        return await client.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/history{query}");
    }
}
