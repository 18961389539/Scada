using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Spc;

namespace Scada.Server.Tests;

public sealed class SpcQualityApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public SpcQualityApiTests(AuthorizationTests.Site site) => _site = site;
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..6];

    private static object ChartBody(int areaId, int tagId, string name) => new
    {
        name, enabled = true, areaId, tagId, chartType = "Individuals", subgroupSize = 1,
        samplingIntervalSec = 86400, baselineSubgroups = 5, autoLimits = false,
        centerLine = 10.0, upperControlLimit = 13.0, lowerControlLimit = 7.0,
        specUpperLimit = 15.0, specLowerLimit = 5.0,
        ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
        ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
    };

    [Fact]
    public async Task SpcChartPermissionSamplingRulesAndAlarmLifecycle()
    {
        var opA = await _site.ClientAsync("opA");
        var cfgA = await _site.ClientAsync("cfgA");
        var admin = await _site.ClientAsync("admin");
        var name = Unique("SPC-");
        var body = ChartBody(_site.AreaA, _site.TagA, name);

        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/spc/charts", body)).StatusCode);
        var created = await Json(await cfgA.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PostAsJsonAsync("/api/spc/charts", ChartBody(_site.AreaB, _site.TagB, name + "-B"))).StatusCode);

        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var now = ScadaTime.NowMs();
        cache.Set(new TagValue(_site.TagA, 20, TagQuality.Good, now));
        await monitor.SampleOnceAsync(now, default, forceReload: true);

        var sampleRows = await Json(await opA.GetAsync($"/api/spc/charts/{chartId}/samples?from={now - 1000}&to={now + 1000}"));
        var sample = Assert.Single(sampleRows.EnumerateArray().ToArray());
        Assert.Equal("Beyond3Sigma", sample.GetProperty("ruleCodes").GetString());
        Assert.Equal(20.0, sample.GetProperty("mean").GetDouble());

        var charts = await Json(await opA.GetAsync("/api/spc/charts"));
        var mine = charts.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == chartId);
        Assert.Contains("Beyond3Sigma", mine.GetProperty("activeRules").EnumerateArray().Select(x => x.GetString()));
        await using (var runtime = await Runtime().CreateDbContextAsync())
            Assert.True(await runtime.AlarmEvents.AnyAsync(x => x.TagId == _site.TagA && x.Message.Contains("SPC") && x.EndTs == null));

        cache.Set(new TagValue(_site.TagA, 10, TagQuality.Good, now + 86_400_000));
        await monitor.SampleOnceAsync(now + 86_400_000, default, forceReload: true);
        var recoveredChart = await Json(await opA.GetAsync($"/api/spc/charts/{chartId}"));
        Assert.Empty(recoveredChart.GetProperty("activeRules").EnumerateArray());
        var violations = await Json(await opA.GetAsync($"/api/spc/charts/{chartId}/violations?from={now - 1000}&to={now + 86_400_000 + 1000}"));
        var violation = Assert.Single(violations.EnumerateArray().ToArray());
        Assert.Equal("Beyond3Sigma", violation.GetProperty("rule").GetString());
        Assert.NotEqual(JsonValueKind.Null, violation.GetProperty("recoveredTs").ValueKind);
        await using (var runtime = await Runtime().CreateDbContextAsync())
            Assert.True(await runtime.AlarmEvents.AnyAsync(x => x.TagId == _site.TagA && x.Message.Contains("SPC") && x.EndTs != null));

        // 管理员在 B 区建图，opA 列表不可见。
        var bChart = await Json(await admin.PostAsJsonAsync("/api/spc/charts", ChartBody(_site.AreaB, _site.TagB, name + "-B2")));
        var bId = bChart.GetProperty("id").GetInt32();
        var visible = await Json(await opA.GetAsync("/api/spc/charts"));
        Assert.DoesNotContain(visible.EnumerateArray(), x => x.GetProperty("id").GetInt32() == bId);

        var revision = recoveredChart.GetProperty("revision").GetInt32();
        var update = new
        {
            name = name + "-edit", enabled = true, areaId = _site.AreaA, tagId = _site.TagA, chartType = "Individuals", subgroupSize = 1,
            samplingIntervalSec = 86400, baselineSubgroups = 5, autoLimits = false,
            centerLine = 10.0, upperControlLimit = 13.0, lowerControlLimit = 7.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision
        };
        Assert.Equal(HttpStatusCode.OK, (await cfgA.PutAsJsonAsync($"/api/spc/charts/{chartId}", update)).StatusCode);
        // 只改名称/规格/规则不切换采样代次，之前的历史样本仍应可查。
        var afterEdit = await Json(await opA.GetAsync(
            $"/api/spc/charts/{chartId}/samples?from={now - 1000}&to={now + 86_400_000 + 1000}"));
        Assert.Equal(2, afterEdit.GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await cfgA.PutAsJsonAsync($"/api/spc/charts/{chartId}", update)).StatusCode);
    }

    [Fact]
    public async Task AutoLimitsEstablishBeyondFortySamples()
    {
        var admin = await _site.ClientAsync("admin");
        var name = Unique("SPC-AUTO-");
        var body = new
        {
            name, enabled = true, areaId = _site.AreaB, tagId = _site.TagB, chartType = "Individuals", subgroupSize = 1,
            samplingIntervalSec = 86400, baselineSubgroups = 45, autoLimits = true,
            centerLine = (double?)null, upperControlLimit = (double?)null, lowerControlLimit = (double?)null,
            specUpperLimit = 100.0, specLowerLimit = 0.0,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = true, ruleFourOfFiveBeyond1Sigma = true,
            ruleEightOnOneSide = true, ruleRangeBeyondLimit = true, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var start = ScadaTime.NowMs();
        for (var i = 0; i < 46; i++)
        {
            var ts = start + i * 86_400_000L;
            cache.Set(new TagValue(_site.TagB, 50 + (i % 3) * 0.1, TagQuality.Good, ts));
            await monitor.SampleOnceAsync(ts, default, forceReload: true);
        }
        var view = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}"));
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("limitsEstablishedTs").ValueKind);
        Assert.False(view.GetProperty("limitsProvisional").GetBoolean());
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            var baseline = Assert.Single(runtime.SpcBaselines.Where(x => x.ChartId == chartId));
            Assert.Equal(45, baseline.SubgroupCount);
            Assert.Equal(1, baseline.Revision);
        }
    }

    [Fact]
    public async Task PerNewSampleDeduplicatesFrozenFrameAndAcceptsSameValueNewSamples()
    {
        var admin = await _site.ClientAsync("admin");
        var body = new
        {
            name = Unique("SPC-NEW-"), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "XbarR", subgroupSize = 5, samplingMode = "PerNewSample", samplingIntervalSec = 5,
            baselineSubgroups = 5, autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs() + 40L * 86_400_000;

        // 冻结一帧质量仍为 Good 的数据，连续触发五次“新样本”采样。
        cache.Set(new TagValue(_site.TagA, 10.0, TagQuality.Good, t0));
        for (var i = 0; i < 5; i++)
            await monitor.SampleOnceAsync(t0 + i * 1000L, default, forceReload: true);
        var none = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 20_000}"));
        Assert.Empty(none.EnumerateArray());
        var view = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}"));
        Assert.Contains("重复", view.GetProperty("skipReason").GetString() ?? "");

        // 随后五个数值相同、时间独立的新样本，应正常凑满一个五件子组。
        for (var i = 0; i < 5; i++)
        {
            var ts = t0 + 10_000 + i * 1000L;
            cache.Set(new TagValue(_site.TagA, 10.0, TagQuality.Good, ts));
            await monitor.SampleOnceAsync(ts, default, forceReload: true);
        }
        var rows = (await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 30_000}")))
            .EnumerateArray().ToArray();
        var sample = Assert.Single(rows);
        Assert.Equal(5, sample.GetProperty("subgroupSize").GetInt32());
        Assert.Equal(10.0, sample.GetProperty("mean").GetDouble());
        var values = JsonSerializer.Deserialize<double[]>(sample.GetProperty("valuesJson").GetString()!)!;
        Assert.Equal(new[] { 10.0, 10.0, 10.0, 10.0, 10.0 }, values);
    }

    [Fact]
    public async Task StaleTagDataIsSkippedAndClearsPendingSubgroup()
    {
        var admin = await _site.ClientAsync("admin");
        var body = new
        {
            name = Unique("SPC-STALE-"), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "XbarR", subgroupSize = 3, samplingMode = "Timer", samplingIntervalSec = 5,
            baselineSubgroups = 5, autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs() + 50L * 86_400_000;

        cache.Set(new TagValue(_site.TagA, 1.0, TagQuality.Good, t0));
        await monitor.SampleOnceAsync(t0, default, forceReload: true);
        cache.Set(new TagValue(_site.TagA, 2.0, TagQuality.Good, t0 + 5_000));
        await monitor.SampleOnceAsync(t0 + 5_000, default, forceReload: true);
        // 测点不再更新，超过 TagFreshness 阈值后必须跳过并清空未成组数据。
        await monitor.SampleOnceAsync(t0 + 300_000, default, forceReload: true);
        var staleView = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}"));
        Assert.Contains("过期", staleView.GetProperty("skipReason").GetString() ?? "");

        for (var i = 0; i < 3; i++)
        {
            var ts = t0 + 400_000 + i * 5_000L;
            cache.Set(new TagValue(_site.TagA, 10.0 + i, TagQuality.Good, ts));
            await monitor.SampleOnceAsync(ts, default, forceReload: true);
        }
        var rows = (await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 500_000}")))
            .EnumerateArray().ToArray();
        var sample = Assert.Single(rows);
        var values = JsonSerializer.Deserialize<double[]>(sample.GetProperty("valuesJson").GetString()!)!;
        Assert.Equal(new[] { 10.0, 11.0, 12.0 }, values);
    }

    [Fact]
    public async Task PerPieceSamplingTriggersOncePerPieceAndSeparatesContextBaselines()
    {
        var admin = await _site.ClientAsync("admin");
        var body = new
        {
            name = Unique("SPC-PIECE-"), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "XbarR", subgroupSize = 2, samplingMode = "PerPiece", samplingIntervalSec = 5,
            productId = 101, deviceId = 202, processVersion = "P-1.0",
            baselineSubgroups = 5, autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        Assert.Equal("PerPiece", created.GetProperty("samplingMode").GetString());
        Assert.Equal(101, created.GetProperty("productId").GetInt32());
        Assert.Equal(202, created.GetProperty("deviceId").GetInt32());
        Assert.Equal("P-1.0", created.GetProperty("processVersion").GetString());

        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var now = ScadaTime.NowMs();
        cache.Set(new TagValue(_site.TagA, 10.0, TagQuality.Good, now));
        var first = await Json(await admin.PostAsJsonAsync($"/api/spc/charts/{chartId}/sample", new { pieceId = "P1" }));
        Assert.True(first.GetProperty("accepted").GetBoolean());
        var dup = await Json(await admin.PostAsJsonAsync($"/api/spc/charts/{chartId}/sample", new { pieceId = "P1" }));
        Assert.False(dup.GetProperty("accepted").GetBoolean());
        Assert.Contains("同一件", dup.GetProperty("skipReason").GetString() ?? "");
        Assert.True((await Json(await admin.PostAsJsonAsync($"/api/spc/charts/{chartId}/sample", new { pieceId = "P2" }))).GetProperty("accepted").GetBoolean());

        var rows = (await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={now - 1000}&to={now + 1000}")))
            .EnumerateArray().ToArray();
        Assert.Single(rows);

        // 工艺版本变化会切换采样代次并清空旧基线，避免跨版本复用控制限。
        var revision = created.GetProperty("revision").GetInt32();
        var update = new
        {
            name = created.GetProperty("name").GetString(), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "XbarR", subgroupSize = 2, samplingMode = "PerPiece", samplingIntervalSec = 5,
            productId = 102, deviceId = 202, processVersion = "P-2.0",
            baselineSubgroups = 5, autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision
        };
        var updated = await Json(await admin.PutAsJsonAsync($"/api/spc/charts/{chartId}", update));
        Assert.Equal(revision + 1, updated.GetProperty("revision").GetInt32());
        var baselines = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/baselines"));
        Assert.Empty(baselines.EnumerateArray());
    }

    [Fact]
    public async Task BadQualityDoesNotJoinInterruptedPendingIntoTheSameSubgroup()
    {
        var admin = await _site.ClientAsync("admin");
        var name = Unique("SPC-GAP-");
        var body = new
        {
            name, enabled = true, areaId = _site.AreaA, tagId = _site.TagA, chartType = "XbarR", subgroupSize = 3,
            samplingIntervalSec = 5, baselineSubgroups = 5, autoLimits = false,
            centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = 30.0, specLowerLimit = 0.0,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs();

        cache.Set(new TagValue(_site.TagA, 1, TagQuality.Good, t0));
        await monitor.SampleOnceAsync(t0, default, forceReload: true);
        cache.Set(new TagValue(_site.TagA, 2, TagQuality.Good, t0 + 5_000));
        await monitor.SampleOnceAsync(t0 + 5_000, default, forceReload: true);

        cache.Set(new TagValue(_site.TagA, 99, TagQuality.Bad, t0 + 10_000));
        await monitor.SampleOnceAsync(t0 + 10_000, default, forceReload: true);

        cache.Set(new TagValue(_site.TagA, 10, TagQuality.Good, t0 + 15_000));
        await monitor.SampleOnceAsync(t0 + 15_000, default, forceReload: true);
        cache.Set(new TagValue(_site.TagA, 11, TagQuality.Good, t0 + 20_000));
        await monitor.SampleOnceAsync(t0 + 20_000, default, forceReload: true);
        cache.Set(new TagValue(_site.TagA, 12, TagQuality.Good, t0 + 25_000));
        await monitor.SampleOnceAsync(t0 + 25_000, default, forceReload: true);

        var samples = await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 30_000}"));
        var rows = samples.EnumerateArray().ToArray();
        var sample = Assert.Single(rows);
        var values = System.Text.Json.JsonSerializer.Deserialize<double[]>(sample.GetProperty("valuesJson").GetString()!)!;
        Assert.Equal(new[] { 10.0, 11.0, 12.0 }, values);
        Assert.Equal(11.0, sample.GetProperty("mean").GetDouble());
    }

    [Fact]
    public async Task SamplingGapBreaksMovingRangeAndConsecutiveRules()
    {
        var admin = await _site.ClientAsync("admin");
        var body = new
        {
            name = Unique("SPC-MRGAP-"), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "Individuals", subgroupSize = 1, samplingIntervalSec = 5, baselineSubgroups = 5,
            autoLimits = false, centerLine = 10.0, upperControlLimit = 13.0, lowerControlLimit = 7.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = true, ruleRangeBeyondLimit = false, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs() + 10L * 86_400_000;

        async Task Feed(long ts, double value, TagQuality quality = TagQuality.Good)
        {
            cache.Set(new TagValue(_site.TagA, value, quality, ts));
            await monitor.SampleOnceAsync(ts, default, forceReload: true);
        }
        await Feed(t0, 11);
        await Feed(t0 + 5_000, 11.5);
        await Feed(t0 + 10_000, 99, TagQuality.Bad);
        await Feed(t0 + 15_000, 11.6);
        for (var i = 0; i < 7; i++) await Feed(t0 + (20 + i * 5) * 1000L, 11.7 + i * 0.1);

        var rows = (await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 60_000}")))
            .EnumerateArray().ToArray();
        Assert.Equal(10, rows.Length);
        Assert.True(rows[0].GetProperty("gapBefore").GetBoolean());
        Assert.False(rows[0].GetProperty("rangeValid").GetBoolean());
        var recovered = rows[2];
        Assert.True(recovered.GetProperty("gapBefore").GetBoolean());
        Assert.False(recovered.GetProperty("rangeValid").GetBoolean());
        Assert.Equal(0d, recovered.GetProperty("range").GetDouble());
        // 缺口前的两点不参与“连续 8 点同侧”计数：缺口后第 7 点未触发，第 8 点才触发。
        Assert.DoesNotContain("EightOnOneSide", rows[8].GetProperty("ruleCodes").GetString());
        Assert.Contains("EightOnOneSide", rows[9].GetProperty("ruleCodes").GetString());
    }

    [Fact]
    public async Task ProvisionalHitsAreWarningsAndFormalAlarmsAreConfigurable()
    {
        var admin = await _site.ClientAsync("admin");
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs() + 20L * 86_400_000;

        async Task<int> CreateChart(bool alarmDuringBaseline)
        {
            var body = new
            {
                name = Unique("SPC-BASE-"), enabled = true, areaId = _site.AreaB, tagId = _site.TagB,
                chartType = "Individuals", subgroupSize = 1, samplingIntervalSec = 5, baselineSubgroups = 5,
                autoLimits = true, centerLine = (double?)null, upperControlLimit = (double?)null, lowerControlLimit = (double?)null,
                specUpperLimit = (double?)null, specLowerLimit = (double?)null,
                ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
                ruleEightOnOneSide = false, ruleRangeBeyondLimit = false, description = "", revision = 0,
                alarmDuringBaseline, formalAlarmLevel = "Critical"
            };
            return (await Json(await admin.PostAsJsonAsync("/api/spc/charts", body))).GetProperty("id").GetInt32();
        }
        async Task Feed(params double[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                var ts = t0 + i * 5_000L;
                cache.Set(new TagValue(_site.TagB, values[i], TagQuality.Good, ts));
                await monitor.SampleOnceAsync(ts, default, forceReload: true);
            }
        }

        var warningChart = await CreateChart(false);
        await Feed(50, 51, 100);
        var warningRows = (await Json(await admin.GetAsync($"/api/spc/charts/{warningChart}/samples?from={t0 - 1000}&to={t0 + 20_000}")))
            .EnumerateArray().ToArray();
        Assert.True(warningRows[2].GetProperty("limitsProvisional").GetBoolean());
        Assert.Contains("Beyond3Sigma", warningRows[2].GetProperty("ruleCodes").GetString());
        var warningViolations = (await Json(await admin.GetAsync($"/api/spc/charts/{warningChart}/violations?from={t0 - 1000}&to={t0 + 20_000}")))
            .EnumerateArray().ToArray();
        var warning = Assert.Single(warningViolations);
        Assert.True(warning.GetProperty("isProvisional").GetBoolean());
        Assert.Equal(JsonValueKind.Null, warning.GetProperty("alarmEventId").ValueKind);
        Assert.Contains("预警", warning.GetProperty("message").GetString());
        await using (var runtime = await Runtime().CreateDbContextAsync())
            Assert.False(await runtime.AlarmEvents.AnyAsync(x => x.TagId == _site.TagB && x.Message.Contains("SPC 预警")));

        var alarmChart = await CreateChart(true);
        await Feed(50, 51, 100);
        var alarmViolations = (await Json(await admin.GetAsync($"/api/spc/charts/{alarmChart}/violations?from={t0 - 1000}&to={t0 + 20_000}")))
            .EnumerateArray().ToArray();
        var formal = Assert.Single(alarmViolations);
        Assert.False(formal.GetProperty("isProvisional").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, formal.GetProperty("alarmEventId").ValueKind);
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            var alarm = await runtime.AlarmEvents.FirstOrDefaultAsync(x => x.Id == formal.GetProperty("alarmEventId").GetInt32());
            Assert.NotNull(alarm);
            Assert.Equal(100d, alarm!.Value);
            Assert.Contains("失控", alarm.Message);
        }
    }

    [Fact]
    public async Task RangeViolationAlarmUsesRangeValueAndLimit()
    {
        var admin = await _site.ClientAsync("admin");
        var body = new
        {
            name = Unique("SPC-RANGE-"), enabled = true, areaId = _site.AreaA, tagId = _site.TagA,
            chartType = "XbarR", subgroupSize = 3, samplingIntervalSec = 5, baselineSubgroups = 5,
            autoLimits = false, centerLine = 10.0, upperControlLimit = 20.0, lowerControlLimit = 0.0,
            specUpperLimit = (double?)null, specLowerLimit = (double?)null,
            ruleBeyond3Sigma = true, ruleTwoOfThreeBeyond2Sigma = false, ruleFourOfFiveBeyond1Sigma = false,
            ruleEightOnOneSide = false, ruleRangeBeyondLimit = true, description = "", revision = 0
        };
        var created = await Json(await admin.PostAsJsonAsync("/api/spc/charts", body));
        var chartId = created.GetProperty("id").GetInt32();
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var monitor = _site.Services.GetRequiredService<SpcMonitorService>();
        var t0 = ScadaTime.NowMs() + 30L * 86_400_000;

        var batches = new[] { new[] { 10.0, 11.0, 12.0 }, new[] { 10.0, 12.0, 11.0 }, new[] { 10.0, 18.0, 12.0 } };
        for (var batch = 0; batch < batches.Length; batch++)
            for (var i = 0; i < 3; i++)
            {
                var ts = t0 + (batch * 3 + i) * 5_000L;
                cache.Set(new TagValue(_site.TagA, batches[batch][i], TagQuality.Good, ts));
                await monitor.SampleOnceAsync(ts, default, forceReload: true);
            }

        var rows = (await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/samples?from={t0 - 1000}&to={t0 + 50_000}")))
            .EnumerateArray().ToArray();
        var rangeRows = rows.Where(row => row.GetProperty("ruleCodes").GetString()!.Contains("RangeBeyondLimit")).ToArray();
        var last = Assert.Single(rangeRows);
        Assert.Equal(8d, last.GetProperty("range").GetDouble());
        Assert.DoesNotContain("Beyond3Sigma", last.GetProperty("ruleCodes").GetString());
        var violation = Assert.Single((await Json(await admin.GetAsync($"/api/spc/charts/{chartId}/violations?from={t0 - 1000}&to={t0 + 50_000}")))
            .EnumerateArray().ToArray());
        Assert.Contains("极差 8", violation.GetProperty("message").GetString());
        Assert.Contains("上限", violation.GetProperty("message").GetString());
        await using (var runtime = await Runtime().CreateDbContextAsync())
        {
            var alarm = await runtime.AlarmEvents.FirstOrDefaultAsync(x => x.Id == violation.GetProperty("alarmEventId").GetInt32());
            Assert.NotNull(alarm);
            Assert.Equal(8d, alarm!.Value);
        }
    }

}
