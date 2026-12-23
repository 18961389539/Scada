using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

// 生产损失金额分析 API：配置权限/校验/修订冲突、金额分析、项目收益评估、洞察、维修恢复与月度报告。
public sealed class OeeLossCostApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public OeeLossCostApiTests(AuthorizationTests.Site site) => _site = site;
    private const long M = 60_000, H = 3_600_000;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> ResetConfigAsync(HttpClient admin, decimal margin = 20m, decimal scrap = 5m, decimal reject = 20m)
    {
        var cur = await Json(await admin.GetAsync("/api/oee/loss-cost/config"));
        var rev = cur.GetProperty("revision").GetInt64();
        var resp = await admin.PutAsJsonAsync("/api/oee/loss-cost/config", new
        {
            currency = "CNY", defaultUnitContributionMargin = margin, defaultUnitScrapCost = scrap, defaultUnitRejectCost = reject,
            rates = Array.Empty<object>(), attributionRules = Array.Empty<object>(), revision = rev, updatedTs = 0L, updatedBy = (string?)null
        });
        Assert.True(resp.IsSuccessStatusCode, await resp.Content.ReadAsStringAsync());
        return await Json(resp);
    }

    private static async Task EnsureShiftAsync(HttpClient admin, int areaId, string name)
    {
        var shifts = await admin.GetFromJsonAsync<JsonElement[]>("/api/oee/shifts");
        if (shifts is not null && shifts.Any(s => s.TryGetProperty("areaId", out var a) && a.ValueKind == JsonValueKind.Number && a.GetInt32() == areaId))
            return;
        await Json(await admin.PostAsJsonAsync("/api/oee/shifts", new { name, areaId, startMinute = 0, endMinute = 1439, days = 127, enabled = true }));
    }

    private static async Task<int> CreateLineAsync(HttpClient admin, string prefix, int areaId, double idealCycleSec = 15.0, int? productId = null)
    {
        var line = await Json(await admin.PostAsJsonAsync("/api/oee/lines", new
        {
            name = $"{prefix}-{Guid.NewGuid():N}"[..18], areaId, idealCycleSec, productId, enabled = true
        }));
        return line.GetProperty("id").GetInt32();
    }

    private static async Task<int> CreateReasonAsync(HttpClient admin, string name)
    {
        var reason = await Json(await admin.PostAsJsonAsync("/api/oee/reasons", new
        {
            code = $"C{Guid.NewGuid():N}"[..10], name, category = "Availability", isPlanned = false, enabled = true
        }));
        return reason.GetProperty("id").GetInt32();
    }

    private static async Task<JsonElement> AddDowntimeAsync(HttpClient admin, int lineId, long start, long end, int reasonId, string state)
    {
        return await Json(await admin.PostAsJsonAsync("/api/oee/downtimes", new
        {
            lineId, startTs = start, endTs = end, reasonId, state, confirmed = true
        }));
    }

    private static async Task AddCorrectionAsync(HttpClient admin, int lineId, int productId, long from, long to, double good, double reject)
    {
        await Json(await admin.PostAsJsonAsync("/api/oee/corrections", new
        {
            lineId, productId, periodFrom = from, periodTo = to, goodDelta = good, rejectDelta = reject, scrapDelta = 0.0, reason = "loss-cost-test"
        }));
    }

    [Fact]
    public async Task ConfigApiRequiresGlobalConfigureValidatesAndUsesRevision()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        var cur = await Json(await admin.GetAsync("/api/oee/loss-cost/config"));
        var rev = cur.GetProperty("revision").GetInt64();

        var valid = new Dictionary<string, object?>
        {
            ["currency"] = "CNY", ["defaultUnitContributionMargin"] = 25m, ["defaultUnitScrapCost"] = 5m, ["defaultUnitRejectCost"] = 20m,
            ["rates"] = Array.Empty<object>(), ["attributionRules"] = Array.Empty<object>(),
            ["revision"] = rev, ["updatedTs"] = 0L, ["updatedBy"] = null
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PutAsJsonAsync("/api/oee/loss-cost/config", valid)).StatusCode);

        var invalid = new Dictionary<string, object?>(valid)
        {
            ["currency"] = "人民币", ["defaultUnitContributionMargin"] = -1m, ["rates"] = new object[] { new { note = "no scope" } }
        };
        var badResp = await admin.PutAsJsonAsync("/api/oee/loss-cost/config", invalid);
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
        var badText = await badResp.Content.ReadAsStringAsync();
        Assert.Contains("margin_negative", badText);
        Assert.Contains("rate_scope_missing", badText);

        var saved = await Json(await admin.PutAsJsonAsync("/api/oee/loss-cost/config", valid));
        Assert.Equal(rev + 1, saved.GetProperty("revision").GetInt64());
        Assert.Equal(25m, saved.GetProperty("defaultUnitContributionMargin").GetDecimal());

        // 旧修订号再提交：409 冲突，不覆盖他人修改。
        var stale = new Dictionary<string, object?>(valid) { ["defaultUnitContributionMargin"] = 30m };
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/oee/loss-cost/config", stale)).StatusCode);

        var reread = await Json(await admin.GetAsync("/api/oee/loss-cost/config"));
        Assert.Equal(25m, reread.GetProperty("defaultUnitContributionMargin").GetDecimal());
        await ResetConfigAsync(admin);
    }

    [Fact]
    public async Task AnalysisReturnsMoneyTimeUnitsAndIsAreaScoped()
    {
        var admin = await _site.ClientAsync("admin");
        var opA = await _site.ClientAsync("opA");
        await ResetConfigAsync(admin);
        await EnsureShiftAsync(admin, _site.AreaA, "LC-ShiftA");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products", new
        {
            name = $"LP-{Guid.NewGuid():N}"[..16], idealCycleSec = 15.0, ratedUnitsPerHour = (double?)null
        }));
        var productId = product.GetProperty("id").GetInt32();
        var lineA = await CreateLineAsync(admin, "LCA", _site.AreaA, 15.0, productId);
        var lineB = await CreateLineAsync(admin, "LCB", _site.AreaB, 15.0);
        var faultReason = await CreateReasonAsync(admin, "设备故障");
        var t0 = new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        var to = t0 + 8 * H;
        await AddDowntimeAsync(admin, lineA, t0 + H, t0 + H + 30 * M, faultReason, "Fault");
        await AddCorrectionAsync(admin, lineA, productId, t0, to, good: 1000, reject: 10);

        var q = $"from={t0}&to={to}&lineId={lineA}";
        var report = await Json(await admin.GetAsync($"/api/oee/loss-cost/analysis?{q}"));
        Assert.Equal("CNY", report.GetProperty("currency").GetString());
        var rows = report.GetProperty("rows").EnumerateArray().ToList();
        var fault = rows.Single(r => r.GetProperty("category").GetString() == "Fault");
        // 故障 30min，标准节拍 15s → 120 件；单位贡献利润 20 元 → 2400 元。
        Assert.Equal(30, fault.GetProperty("minutes").GetDouble(), 2);
        Assert.Equal(120, fault.GetProperty("estimatedLostUnits").GetDouble(), 2);
        Assert.Equal(2400m, fault.GetProperty("estimatedLossAmount").GetDecimal());
        var quality = rows.Single(r => r.GetProperty("category").GetString() == "Quality");
        Assert.Equal(10, quality.GetProperty("estimatedLostUnits").GetDouble(), 2);
        Assert.Equal(200m, quality.GetProperty("estimatedLossAmount").GetDecimal());
        var summary = report.GetProperty("summary");
        Assert.True(summary.GetProperty("estimatedLossAmount").GetDecimal() > 2400m);
        Assert.True(summary.GetProperty("estimatedLostUnits").GetDouble() > 130);
        Assert.Equal(0, report.GetProperty("gaps").GetArrayLength());

        // 对比区间：损失金额变化与比例可用。
        var compared = await Json(await admin.GetAsync($"/api/oee/loss-cost/analysis?{q}&compareFrom={t0 - 8 * H}&compareTo={t0}"));
        Assert.NotEqual(JsonValueKind.Null, compared.GetProperty("comparison").ValueKind);
        Assert.Equal(JsonValueKind.Number, compared.GetProperty("comparison").GetProperty("lossAmountDelta").ValueKind);

        // 区域隔离：opA 只见本区域；跨区域 or 非本区域产线 404。
        var mine = await Json(await opA.GetAsync($"/api/oee/loss-cost/analysis?{q}"));
        Assert.Equal(fault.GetProperty("estimatedLossAmount").GetDecimal(),
            mine.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("category").GetString() == "Fault").GetProperty("estimatedLossAmount").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/oee/loss-cost/analysis?from={t0}&to={to}&lineId={lineB}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/oee/loss-cost/analysis?from={t0}&to={to}&areaId={_site.AreaB}")).StatusCode);

        // 参数校验。
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/oee/loss-cost/analysis?from={to}&to={t0}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/oee/loss-cost/analysis?{q}&compareFrom={t0}")).StatusCode);
    }

    [Fact]
    public async Task ProjectsCrudPermissionAndEvaluationWork()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        var opA = await _site.ClientAsync("opA");
        await ResetConfigAsync(admin);
        await EnsureShiftAsync(admin, _site.AreaA, "LC-ShiftA");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products", new
        {
            name = $"LP-{Guid.NewGuid():N}"[..16], idealCycleSec = 15.0, ratedUnitsPerHour = (double?)null
        }));
        var productId = product.GetProperty("id").GetInt32();
        var lineA = await CreateLineAsync(admin, "LPA", _site.AreaA, 15.0, productId);
        var lineB = await CreateLineAsync(admin, "LPB", _site.AreaB, 15.0);
        var faultReason = await CreateReasonAsync(admin, "设备故障");
        var t0 = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        // 基准期 24h 停机 30min，改善后 24h 停机 10min；两期报工与可用运行时长相匹配（15s/件），无额外速度损失。
        await AddDowntimeAsync(admin, lineA, t0 + H, t0 + H + 30 * M, faultReason, "Fault");
        await AddCorrectionAsync(admin, lineA, productId, t0, t0 + 24 * H, good: 5640, reject: 0);
        await AddDowntimeAsync(admin, lineA, t0 + 24 * H + H, t0 + 24 * H + H + 10 * M, faultReason, "Fault");
        await AddCorrectionAsync(admin, lineA, productId, t0 + 24 * H, t0 + 48 * H, good: 5720, reject: 0);

        object Body(string name, int lineId, string type = "retrofit", string status = "completed") => new
        {
            name, type, lineId, deviceId = (int?)null, deviceName = "压装机", description = "更换伺服压头",
            baselineFrom = t0, baselineTo = t0 + 24 * H, afterFrom = t0 + 24 * H, afterTo = t0 + 48 * H,
            investmentAmount = 5000m, status
        };

        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/oee/loss-cost/projects", Body("无权项目", lineA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PostAsJsonAsync("/api/oee/loss-cost/projects", Body("跨区项目", lineB))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PostAsJsonAsync("/api/oee/loss-cost/projects", Body("", lineA))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfgA.PostAsJsonAsync("/api/oee/loss-cost/projects", Body("坏类型", lineA, type: "nope"))).StatusCode);

        var created = await Json(await cfgA.PostAsJsonAsync("/api/oee/loss-cost/projects", Body("压装机改造", lineA)));
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal("压装机改造", created.GetProperty("name").GetString());
        Assert.Equal("cfgA", created.GetProperty("createdBy").GetString());

        var list = await Json(await opA.GetAsync("/api/oee/loss-cost/projects"));
        var item = list.EnumerateArray().Single(p => p.GetProperty("projectId").GetInt32() == id);
        Assert.Equal("saving", item.GetProperty("verdict").GetString());
        Assert.True(item.GetProperty("annualizedSaving").GetDecimal() > 0);
        Assert.Equal("actual-loss-cost-difference-estimated", item.GetProperty("basis").GetString());
        Assert.True(item.GetProperty("baselinePerDay").GetDecimal() > item.GetProperty("afterPerDay").GetDecimal());

        var eval = await Json(await opA.GetAsync($"/api/oee/loss-cost/projects/{id}/evaluation"));
        Assert.Equal(id, eval.GetProperty("projectId").GetInt32());
        Assert.Equal(5000m, eval.GetProperty("investmentAmount").GetDecimal());

        var updated = await Json(await cfgA.PutAsJsonAsync($"/api/oee/loss-cost/projects/{id}", Body("压装机改造二期", lineA)));
        Assert.Equal("压装机改造二期", updated.GetProperty("name").GetString());
        Assert.Equal(created.GetProperty("createdTs").GetInt64(), updated.GetProperty("createdTs").GetInt64());

        Assert.Equal(HttpStatusCode.Forbidden, (await opA.DeleteAsync($"/api/oee/loss-cost/projects/{id}")).StatusCode);
        var del = await cfgA.DeleteAsync($"/api/oee/loss-cost/projects/{id}");
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        Assert.True((await Json(del)).GetProperty("deleted").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await cfgA.GetAsync($"/api/oee/loss-cost/projects/{id}/evaluation")).StatusCode);
    }

    [Fact]
    public async Task InsightsRecoveryAndMonthlyReportsWork()
    {
        var admin = await _site.ClientAsync("admin");
        var cfgA = await _site.ClientAsync("cfgA");
        var opA = await _site.ClientAsync("opA");
        await ResetConfigAsync(admin);
        var lineA = await CreateLineAsync(admin, "RCA", _site.AreaA, 15.0);
        var lineB = await CreateLineAsync(admin, "RCB", _site.AreaB, 15.0);
        var faultReason = await CreateReasonAsync(admin, "设备故障");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var down = await AddDowntimeAsync(admin, lineA, now - 3 * H, now - 2 * H, faultReason, "Fault");
        var eventId = down.GetProperty("id").GetInt64();

        // 维修后产能恢复：已结束的故障事件生成一条待评估记录（无产量数据时明确标 insufficient-data）。
        var rows = await Json(await admin.GetAsync($"/api/oee/loss-cost/repair-recovery?days=7&lineId={lineA}"));
        var row = rows.EnumerateArray().Single(r => r.GetProperty("eventId").GetInt64() == eventId);
        Assert.Equal("insufficient-data", row.GetProperty("status").GetString());
        Assert.Equal(60.0, row.GetProperty("repairMinutes").GetDouble(), 1);
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/oee/loss-cost/repair-recovery?days=7&lineId={lineB}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/oee/loss-cost/repair-recovery?days=7&threshold=5")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await opA.GetAsync($"/api/oee/loss-cost/repair-recovery?days=7&lineId={lineA}")).StatusCode);

        // 经营洞察：结构完整，跨区域产线 404。
        var insights = await Json(await admin.GetAsync("/api/oee/loss-cost/insights"));
        Assert.Equal(JsonValueKind.Object, insights.GetProperty("todaySummary").ValueKind);
        Assert.Equal(JsonValueKind.Object, insights.GetProperty("monthSummary").ValueKind);
        Assert.Equal(JsonValueKind.Array, insights.GetProperty("monthTopDevices").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/oee/loss-cost/insights?lineId={lineB}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await opA.GetAsync($"/api/oee/loss-cost/insights?lineId={lineA}")).StatusCode);

        // 月度报告：只有全局 Configure 可生成；生成后可列表、可读取，非法月份 400，缺失 404。
        Assert.Equal(HttpStatusCode.Forbidden, (await cfgA.PostAsync("/api/oee/loss-cost/reports/generate?month=2026-04", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/oee/loss-cost/reports/generate?month=2026-13", null)).StatusCode);
        var gen = await admin.PostAsync("/api/oee/loss-cost/reports/generate?month=2026-04", null);
        Assert.True(gen.IsSuccessStatusCode, await gen.Content.ReadAsStringAsync());
        var record = await gen.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2026-04", record.GetProperty("month").GetString());
        Assert.Contains("设备改善报告 · 2026-04", record.GetProperty("markdown").GetString());
        Assert.Contains("损失原因", record.GetProperty("markdown").GetString());
        Assert.Equal(JsonValueKind.Array, record.GetProperty("recommendations").ValueKind);

        var infos = await Json(await admin.GetAsync("/api/oee/loss-cost/reports"));
        Assert.Contains(infos.EnumerateArray(), r => r.GetProperty("month").GetString() == "2026-04");
        var detail = await Json(await admin.GetAsync("/api/oee/loss-cost/reports/2026-04"));
        Assert.Equal("2026-04", detail.GetProperty("month").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/oee/loss-cost/reports/1999-01")).StatusCode);
    }
}