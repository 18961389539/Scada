using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Traceability;

namespace Scada.Server.Tests;

public sealed class BusinessSemanticsApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    private const long Minute = 60_000, Hour = 3_600_000;
    public BusinessSemanticsApiTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private IDbContextFactory<ConfigDbContext> Config() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> CreateLineAsync(HttpClient admin, double ideal = 60)
    {
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products", new
        {
            name = "P-" + U(), idealCycleSec = ideal, ratedUnitsPerHour = (double?)null
        }));
        var productId = product.GetProperty("id").GetInt32();
        var line = await Json(await admin.PostAsJsonAsync("/api/oee/lines", new
        {
            name = "Line-" + U(), areaId = _site.AreaA, idealCycleSec = ideal, productId, enabled = true,
            stateMapJson = "{\"1\":\"Running\",\"2\":\"Fault\"}", stateMapStrict = true
        }));
        return line.GetProperty("id").GetInt32();
    }

    private async Task<int> CreateShiftAsync(HttpClient admin)
    {
        var shift = await Json(await admin.PostAsJsonAsync("/api/oee/shifts", new
        {
            name = "Shift-" + U(), areaId = _site.AreaA, startMinute = 0, endMinute = 0, days = 127, enabled = true
        }));
        return shift.GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task OeeRulesAreVersionedProvenanceIsReturnedAndRecomputeShowsRuleDiff()
    {
        var admin = await _site.ClientAsync("admin");
        await Json(await admin.PutAsJsonAsync("/api/oee/shift-timezone", new { timeZone = "UTC" }));
        var lineId = await CreateLineAsync(admin);
        await CreateShiftAsync(admin);
        var reason = await Json(await admin.PostAsJsonAsync("/api/oee/reasons", new
        {
            code = "F" + U(), name = "故障", category = "Availability", isPlanned = false, enabled = true
        }));
        var reasonId = reason.GetProperty("id").GetInt32();
        var from = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var to = from + Hour;
        await Json(await admin.PostAsJsonAsync("/api/oee/downtimes", new
        {
            lineId, startTs = from + 45 * Minute, endTs = from + 55 * Minute, reasonId, state = "Fault", confirmed = true
        }));
        await Json(await admin.PostAsJsonAsync("/api/oee/corrections", new
        {
            lineId, periodFrom = from, periodTo = to, goodDelta = 50.0, rejectDelta = 0.0, scrapDelta = 0.0,
            reason = "manual count", reasonCode = "ManualCount"
        }));

        var analytics = await Json(await admin.GetAsync($"/api/oee/analytics?from={from}&to={to}&lineId={lineId}"));
        var provenance = analytics.GetProperty("provenance");
        Assert.False(string.IsNullOrWhiteSpace(provenance.GetProperty("ruleSetHash").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(provenance.GetProperty("inputDigest").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(provenance.GetProperty("resultHash").GetString()));
        Assert.Equal("UTC", provenance.GetProperty("timeZoneId").GetString());
        Assert.True(provenance.GetProperty("downtimeEventCount").GetInt32() >= 1);
        Assert.True(provenance.GetProperty("correctionCount").GetInt32() >= 1);
        Assert.True(provenance.GetProperty("calendarVersion").GetInt64() >= 1);

        var versionsBefore = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        var baseline = versionsBefore.EnumerateArray().OrderByDescending(x => x.GetProperty("version").GetInt32()).First();
        var baselineId = baseline.GetProperty("id").GetInt64();
        Assert.Equal("active", baseline.GetProperty("status").GetString());
        Assert.Equal(baseline.GetProperty("definitionHash").GetString(), provenance.GetProperty("ruleSetHash").GetString());

        // 将同一故障原因改为计划停机：规则版本递增，原始停机/产量数据不变，重算差异应体现口径变化。
        await Json(await admin.PutAsJsonAsync($"/api/oee/reasons/{reasonId}", new
        {
            code = reason.GetProperty("code").GetString(), name = "计划检修", category = "Availability",
            isPlanned = true, enabled = true, revision = reason.GetProperty("revision").GetInt64()
        }));
        var versionsAfter = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        Assert.True(versionsAfter.GetArrayLength() > versionsBefore.GetArrayLength());
        var active = versionsAfter.EnumerateArray().Single(x => x.GetProperty("status").GetString() == "active");
        Assert.NotEqual(baseline.GetProperty("definitionHash").GetString(), active.GetProperty("definitionHash").GetString());
        var superseded = versionsAfter.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == baselineId);
        Assert.Equal("superseded", superseded.GetProperty("status").GetString());

        var run = await Json(await admin.PostAsJsonAsync("/api/business-semantics/oee/recompute", new
        {
            from = from.ToString(), to = to.ToString(), lineId, baselineVersionId = baselineId
        }));
        Assert.Equal("oee", run.GetProperty("domain").GetString());
        Assert.Equal(baselineId, run.GetProperty("baselineVersionId").GetInt64());
        Assert.Equal(active.GetProperty("id").GetInt64(), run.GetProperty("candidateVersionId").GetInt64());
        Assert.False(string.IsNullOrWhiteSpace(run.GetProperty("inputDigest").GetString()));
        Assert.NotEqual(run.GetProperty("beforeHash").GetString(), run.GetProperty("afterHash").GetString());
        var differences = run.GetProperty("differences").EnumerateArray().ToList();
        Assert.Contains(differences, item => item.GetProperty("metric").GetString() == "reason.isPlanned");
        Assert.Contains(differences, item => item.GetProperty("metric").GetString() == "plannedDownMs");
        var stored = await Json(await admin.GetAsync($"/api/business-semantics/recompute-runs/{run.GetProperty("id").GetInt64()}"));
        Assert.Equal("oee", stored.GetProperty("domain").GetString());
        Assert.True(stored.GetProperty("differences").GetArrayLength() >= differences.Count);
    }

    [Fact]
    public async Task OeeLineAndProductRuleChangesAreCapturedAsImmutableVersions()
    {
        var admin = await _site.ClientAsync("admin");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products", new
        {
            name = "P-" + U(), idealCycleSec = 60, ratedUnitsPerHour = (double?)null
        }));
        var productId = product.GetProperty("id").GetInt32();
        var line = await Json(await admin.PostAsJsonAsync("/api/oee/lines", new
        {
            name = "Line-" + U(), areaId = _site.AreaA, idealCycleSec = 60, productId, enabled = true,
            stateMapJson = "{\"1\":\"Running\",\"2\":\"Fault\"}", stateMapStrict = true
        }));
        var lineId = line.GetProperty("id").GetInt32();
        var before = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        var original = before.EnumerateArray().Single(x => x.GetProperty("status").GetString() == "active");

        var changedProduct = await Json(await admin.PutAsJsonAsync($"/api/oee/products/{productId}", new
        {
            name = product.GetProperty("name").GetString(), code = (string?)null, areaId = (int?)null,
            idealCycleSec = 45, ratedUnitsPerHour = (double?)null, description = (string?)null,
            revision = product.GetProperty("revision").GetInt64()
        }));
        Assert.True(changedProduct.GetProperty("revision").GetInt64() > product.GetProperty("revision").GetInt64());

        var afterProduct = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        var productActive = afterProduct.EnumerateArray().Single(x => x.GetProperty("status").GetString() == "active");
        Assert.NotEqual(original.GetProperty("definitionHash").GetString(), productActive.GetProperty("definitionHash").GetString());
        Assert.Equal("superseded", afterProduct.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == original.GetProperty("id").GetInt64()).GetProperty("status").GetString());

        await Json(await admin.PutAsJsonAsync($"/api/oee/lines/{lineId}", new
        {
            name = line.GetProperty("name").GetString(), areaId = _site.AreaA, description = (string?)null,
            stateTagId = (int?)null, stateMapJson = "{\"1\":\"Running\",\"2\":\"Fault\"}", stateMapStrict = true,
            goodCountTagId = (int?)null, rejectCountTagId = (int?)null, totalCountTagId = (int?)null, productId,
            idealCycleSec = 60, ratedUnitsPerHour = (double?)null, targetUnitsPerHour = 120.0, enabled = true,
            revision = line.GetProperty("revision").GetInt64()
        }));
        var afterLine = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        var lineActive = afterLine.EnumerateArray().Single(x => x.GetProperty("status").GetString() == "active");
        Assert.NotEqual(productActive.GetProperty("definitionHash").GetString(), lineActive.GetProperty("definitionHash").GetString());

        var delete = await admin.DeleteAsync($"/api/oee/products/{productId}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/oee/lines/{lineId}")).StatusCode);
        var afterDelete = await Json(await admin.GetAsync("/api/business-semantics/versions?domain=oee&scope=global"));
        Assert.True(afterDelete.GetArrayLength() > afterLine.GetArrayLength());
    }

    [Fact]
    public async Task PendingCountCorrectionDoesNotAffectMetricsUntilIndependentApproval()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        var lineId = await CreateLineAsync(admin);
        await CreateShiftAsync(admin);
        var from = new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var to = from + Hour;
        var pending = await Json(await admin.PostAsJsonAsync("/api/oee/corrections", new
        {
            lineId, periodFrom = from, periodTo = to, goodDelta = 50.0, rejectDelta = 0.0, scrapDelta = 0.0,
            reason = "sensor missed pieces", reasonCode = "SensorFault", requireApproval = true
        }));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/oee/corrections", new
        {
            lineId, periodFrom = from, periodTo = to, goodDelta = 1.0, rejectDelta = 0.0, scrapDelta = 0.0,
            reason = "bad code", reasonCode = "MadeUpCode"
        })).StatusCode);
        var id = pending.GetProperty("id").GetInt64();
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.True(pending.GetProperty("requiresApproval").GetBoolean());
        var before = await Json(await admin.GetAsync($"/api/oee/analytics?from={from}&to={to}&lineId={lineId}"));
        Assert.Equal(0, before.GetProperty("kpi").GetProperty("good").GetDouble());

        var self = await admin.PostAsJsonAsync($"/api/oee/corrections/{id}/approve", new { note = "self" });
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        var approved = await Json(await cfgA.PostAsJsonAsync($"/api/oee/corrections/{id}/approve", new { note = "verified counter" }));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal("cfgA", approved.GetProperty("approvedBy").GetString());
        Assert.Equal("verified counter", approved.GetProperty("approvalNote").GetString());
        var after = await Json(await admin.GetAsync($"/api/oee/analytics?from={from}&to={to}&lineId={lineId}"));
        Assert.Equal(50, after.GetProperty("kpi").GetProperty("good").GetDouble());
        var pendingList = await admin.GetFromJsonAsync<JsonElement[]>($"/api/oee/corrections?from={from}&to={to}&lineId={lineId}&status=Pending");
        Assert.Empty(pendingList!);
        var audit = await _site.LastLogAsync(row => row.Action == $"审批通过产量修正 #{id}" && row.TargetType == "ProductionCountCorrection");
        Assert.NotNull(audit);
    }

    [Fact]
    public async Task SpcRuleVersionRecomputeProducesHistoricalDifferenceReport()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        object Chart(bool eight) => new
        {
            name = "SPC-" + U(), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "Individuals", subgroupSize = 1, samplingIntervalSec = 86400, baselineSubgroups = 5,
            autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0,
            lowerControlLimit = 0.0, specUpperLimit = 25.0, specLowerLimit = 0.0,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = eight, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await cfgA.PostAsJsonAsync("/api/spc/charts", Chart(true)));
        var chartId = created.GetProperty("id").GetInt32();
        Assert.Equal(1, created.GetProperty("ruleVersion").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(created.GetProperty("ruleSetHash").GetString()));
        var revisions = await Json(await admin.GetAsync($"/api/business-semantics/versions?domain=spc&scope=chart:{chartId}"));
        var baselineId = revisions.EnumerateArray().Single().GetProperty("id").GetInt64();
        Assert.Equal(revisions.EnumerateArray().Single().GetProperty("definitionHash").GetString(), created.GetProperty("ruleSetHash").GetString());
        var start = new DateTimeOffset(2026, 4, 3, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            for (var index = 0; index < 8; index++)
                runtime.SpcSamples.Add(new SpcSample
                {
                    ChartId = chartId, Revision = 1, Ts = start + index * Minute, Mean = 12, Range = 1,
                    SubgroupSize = 1, ValuesJson = "[12]", CenterLine = 10, UpperControlLimit = 20,
                    LowerControlLimit = 0, RangeCenter = 1, RangeUpperControlLimit = 3.267,
                    RangeLowerControlLimit = 0, RuleCodes = index == 7 ? "EightOnOneSide" : "",
                    RangeValid = true
                });
            await runtime.SaveChangesAsync();
        }
        var update = Chart(false);
        var body = JsonSerializer.SerializeToNode(update)!.AsObject();
        body["revision"] = created.GetProperty("revision").GetInt32();
        await Json(await cfgA.PutAsJsonAsync($"/api/spc/charts/{chartId}", body));
        var run = await Json(await admin.PostAsJsonAsync("/api/business-semantics/spc/recompute", new
        {
            chartId, from = start.ToString(), to = (start + Hour).ToString(), baselineVersionId = baselineId
        }));
        Assert.Equal("spc", run.GetProperty("domain").GetString());
        var differences = run.GetProperty("differences").EnumerateArray().ToList();
        Assert.Contains(differences, item => item.GetProperty("metric").GetString() == "RuleCodes"
            && item.GetProperty("beforeText").GetString() == "EightOnOneSide"
            && item.GetProperty("afterText").GetString() == "");
        Assert.Contains(differences, item => item.GetProperty("metric").GetString() == "ruleEightOnOneSide");
    }

    [Fact]
    public async Task TraceabilityVersionAndManualApprovalRecomputeReport()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        var trigger = (await Json(await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = _site.DeviceA, name = "trigger-" + U(), area = "HoldingRegister", address = _site.NextTagAddress(),
            dataType = "UInt16", scale = 1, offset = 0, writable = true, archiveMode = "None", deadband = 0, archivePeriodSec = 600
        }))).GetProperty("id").GetInt32();
        object Job(double pass, double fail, int revision = 0) => new
        {
            name = "job-" + U(), enabled = false, triggerTagId = trigger, snSource = "WebScan",
            snTagIds = Array.Empty<int>(), fields = new[] { new TraceabilityField("Inspection", _site.TagA, new(pass, fail)) },
            revision
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/traceability/jobs", Job(1, 2)));
        var jobId = created.GetProperty("id").GetInt32();
        Assert.False(string.IsNullOrWhiteSpace(created.GetProperty("ruleSetHash").GetString()));
        var versions = await Json(await admin.GetAsync($"/api/business-semantics/versions?domain=traceability&scope=job:{jobId}"));
        var baseline = versions.EnumerateArray().Single();
        var baselineId = baseline.GetProperty("id").GetInt64();
        Assert.Equal(baseline.GetProperty("definitionHash").GetString(), created.GetProperty("ruleSetHash").GetString());
        await Json(await admin.PutAsJsonAsync($"/api/traceability/jobs/{jobId}", Job(2, 1, created.GetProperty("revision").GetInt32())));
        var start = new DateTimeOffset(2026, 4, 4, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            runtime.TraceabilityRecords.Add(new TraceabilityRecord
            {
                Id = 0, CycleId = Guid.NewGuid(), JobId = jobId, JobName = "job", AreaId = _site.AreaA, Sn = "SN-" + U(),
                Ts = start + Minute, Outcome = TraceabilityOutcome.Failed, Acknowledged = true, JobRevision = 1,
                ValuesJson = JsonSerializer.Serialize(new[]
                {
                    new TraceabilityValue("Inspection", _site.TagA, 2, null, TraceabilityOutcome.Failed)
                }, TraceabilityService.Json)
            });
            await runtime.SaveChangesAsync();
        }
        var run = await Json(await admin.PostAsJsonAsync("/api/business-semantics/traceability/recompute", new
        {
            jobId, from = start.ToString(), to = (start + Hour).ToString(), baselineVersionId = baselineId
        }));
        Assert.Equal("traceability", run.GetProperty("domain").GetString());
        Assert.NotEqual(run.GetProperty("beforeHash").GetString(), run.GetProperty("afterHash").GetString());
        Assert.Contains(run.GetProperty("differences").EnumerateArray(), item =>
            item.GetProperty("metric").GetString() == "Outcome"
            && item.GetProperty("beforeText").GetString() == "Failed"
            && item.GetProperty("afterText").GetString() == "Passed");

        var manual = await Json(await admin.PostAsJsonAsync("/api/traceability/manual-records", new
        {
            sn = "MANUAL-" + U(), jobId, ts = start + 2 * Minute,
            values = new[] { new { name = "Inspection", tagId = _site.TagA, value = 1.0 } },
            outcome = "Passed", reason = "recheck", requireApproval = true
        }));
        var manualId = manual.GetProperty("id").GetInt64();
        Assert.Equal("Pending", manual.GetProperty("status").GetString());
        var pendingManual = await Json(await admin.GetAsync($"/api/traceability/manual-records?sn={manual.GetProperty("sn").GetString()}&status=Pending"));
        Assert.Equal(1, pendingManual.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/traceability/manual-records?status=Unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/traceability/manual-records/{manualId}/approve", new { note = "self" })).StatusCode);
        var approved = await Json(await cfgA.PostAsJsonAsync($"/api/traceability/manual-records/{manualId}/approve", new { note = "verified" }));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal("cfgA", approved.GetProperty("approvedBy").GetString());
        var approvedManual = await Json(await admin.GetAsync($"/api/traceability/manual-records?sn={manual.GetProperty("sn").GetString()}&status=Approved"));
        Assert.Equal(1, approvedManual.GetProperty("total").GetInt32());
    }
}
