using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.External.Slave;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>评审项 33：接口语义、稳定游标、MES/导出独立预算与跨通道一致性。</summary>
public sealed class InterfaceSemanticsTests : IClassFixture<InterfaceSemanticsTests.SemanticsSite>
{
    private readonly SemanticsSite _site;

    public InterfaceSemanticsTests(SemanticsSite site) => _site = site;

    public sealed class SemanticsSite : AuthorizationTests.Site
    {
        protected override void ConfigureSettings(IWebHostBuilder b)
        {
            // 单槽以便占满后验证立即拒绝；真实默认见 appsettings.json（MES 2 / 导出 1）。
            b.UseSetting("QueryBudget:MesMaxConcurrent", "1");
            b.UseSetting("QueryBudget:ExportMaxConcurrent", "1");
            b.UseSetting("QueryBudget:RetryAfterSeconds", "2");
        }
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<(HttpClient Client, int KeyId)> CreateKeyAsync(params string[] scopes)
    {
        var admin = await _site.ClientAsync("admin");
        var created = await Json(await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "semantics-" + Guid.NewGuid().ToString("N")[..8],
            scopes,
            areaIds = new[] { _site.AreaA },
            rateLimitPerMinute = 1000,
            notes = "semantics test"
        }));
        var secret = created.GetProperty("secret").GetString()!;
        var id = created.GetProperty("key").GetProperty("id").GetInt32();
        var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return (client, id);
    }

    [Fact]
    public async Task MesBudgetExhaustionReturnsClear503WhileRealtimeAndAlarmPageStayAvailable()
    {
        var admin = await _site.ClientAsync("admin");
        var budget = _site.Services.GetRequiredService<QueryConcurrencyBudget>();
        Assert.True(budget.TryAcquire(QueryBudgetLane.Mes, out var lease));
        try
        {
            var response = await admin.GetAsync("/api/traceability/records?limit=10");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("2", response.Headers.RetryAfter?.ToString());
            Assert.True(response.Headers.TryGetValues("X-Scada-Query-Budget", out var budgetHeader));
            Assert.Contains("mes", budgetHeader!);
            var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Equal("query_budget_exhausted", problem.RootElement.GetProperty("code").GetString());
            Assert.Equal("mes", problem.RootElement.GetProperty("lane").GetString());
            Assert.Equal(1, problem.RootElement.GetProperty("limit").GetInt32());
            Assert.Equal(1, problem.RootElement.GetProperty("active").GetInt32());
            Assert.Equal(2, problem.RootElement.GetProperty("retryAfterSeconds").GetInt32());
            var detail = problem.RootElement.GetProperty("detail").GetString() ?? "";
            Assert.Contains("MES", detail, StringComparison.OrdinalIgnoreCase);

            // 正常画面与报警刷新不能挂在这条预算上。
            var realtime = await admin.GetAsync($"/api/realtime?tagIds={_site.TagA}");
            Assert.Equal(HttpStatusCode.OK, realtime.StatusCode);
            var alarms = await admin.GetAsync("/api/alarms/page?page=1&pageSize=5");
            Assert.Equal(HttpStatusCode.OK, alarms.StatusCode);
            var check = await admin.PostAsJsonAsync("/api/control/check", new { tagId = _site.TagA, value = 1 });
            Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        }
        finally
        {
            lease.Dispose();
        }

        var recovered = await admin.GetAsync("/api/traceability/records?limit=10");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task ExportBudgetIsIndependentFromMesBudget()
    {
        var admin = await _site.ClientAsync("admin");
        var budget = _site.Services.GetRequiredService<QueryConcurrencyBudget>();
        Assert.True(budget.TryAcquire(QueryBudgetLane.Export, out var exportLease));
        try
        {
            var export = await admin.GetAsync($"/api/reports/export?tagIds={_site.TagA}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, export.StatusCode);
            Assert.Equal("application/problem+json", export.Content.Headers.ContentType?.MediaType);
            var problem = await JsonDocument.ParseAsync(await export.Content.ReadAsStreamAsync());
            Assert.Equal("query_budget_exhausted", problem.RootElement.GetProperty("code").GetString());
            Assert.Equal("export", problem.RootElement.GetProperty("lane").GetString());
            Assert.Contains("导出", problem.RootElement.GetProperty("detail").GetString());

            // 导出槽位占满不影响 MES 查询和实时画面。
            var mes = await admin.GetAsync("/api/traceability/records?limit=5");
            Assert.Equal(HttpStatusCode.OK, mes.StatusCode);
            var realtime = await admin.GetAsync($"/api/realtime?tagIds={_site.TagA}");
            Assert.Equal(HttpStatusCode.OK, realtime.StatusCode);
        }
        finally
        {
            exportLease.Dispose();
        }

        var recovered = await admin.GetAsync($"/api/reports/export?tagIds={_site.TagA}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task TraceabilityCursorIsStableWhenNewerRecordsAreInserted()
    {
        var admin = await _site.ClientAsync("admin");
        var factory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var sn = "CUR-" + Guid.NewGuid().ToString("N")[..8];
        var baseTs = ScadaTime.NowMs() - 60_000;
        long[] seeded = new long[5];
        await using (var db = await factory.CreateDbContextAsync())
        {
            for (var i = 0; i < 5; i++)
            {
                var record = new TraceabilityRecord
                {
                    JobId = 100 + i, JobName = "游标工位", AreaId = _site.AreaA, CycleId = Guid.NewGuid(),
                    Sn = sn, Ts = baseTs + i * 1000, Outcome = TraceabilityOutcome.Passed, ValuesJson = "[]"
                };
                db.TraceabilityRecords.Add(record);
                await db.SaveChangesAsync();
                seeded[i] = record.Id;
            }
        }

        var first = await Json(await admin.GetAsync($"/api/traceability/records?sn={sn}&limit=2"));
        var firstIds = first.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToArray();
        Assert.Equal(new[] { seeded[4], seeded[3] }, firstIds);
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));

        // 翻页过程中插入更新的记录：游标按 (Ts, Id) 定位，旧数据不能重复或跳过。
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TraceabilityRecords.Add(new TraceabilityRecord
            {
                JobId = 999, JobName = "新插入", AreaId = _site.AreaA, CycleId = Guid.NewGuid(),
                Sn = sn, Ts = baseTs + 50_000, Outcome = TraceabilityOutcome.Passed, ValuesJson = "[]"
            });
            await db.SaveChangesAsync();
        }

        var seen = new List<long>(firstIds);
        var next = cursor;
        for (var round = 0; round < 5 && !string.IsNullOrEmpty(next); round++)
        {
            var response = await admin.GetAsync($"/api/traceability/records?sn={sn}&cursor={Uri.EscapeDataString(next)}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            seen.AddRange(page.RootElement.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()));
            var hasMore = page.RootElement.GetProperty("hasMore").GetBoolean();
            Assert.Equal(hasMore ? "1" : "0", response.Headers.GetValues("X-Scada-More").Single());
            next = page.RootElement.GetProperty("nextCursor").GetString();
            if (!hasMore) Assert.Null(next);
        }

        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal(seeded.OrderBy(x => x).ToArray(), seen.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task InvalidCursorReturns400WithInvalidCursorCode()
    {
        var admin = await _site.ClientAsync("admin");
        var response = await admin.GetAsync("/api/traceability/records?cursor=not-a-valid-cursor");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("invalid_cursor", problem.RootElement.GetProperty("code").GetString());
        Assert.Contains("游标", problem.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ExternalRestFreshnessAndSlaveMapAgreeForFreshAndStaleSamples()
    {
        var (client, _) = await CreateKeyAsync("ReadTags");
        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        var config = _site.Services.GetRequiredService<IConfigSnapshot>();
        var now = ScadaTime.NowMs();

        cache.Set(new TagValue(_site.TagA, 12.5, TagQuality.Good, now));
        var fresh = await Json(await client.GetAsync($"/api/v1/realtime?tagIds={_site.TagA}"));
        var freshRow = fresh.EnumerateArray().Single();
        Assert.Equal(12.5, freshRow.GetProperty("value").GetDouble());
        Assert.Equal("Good", freshRow.GetProperty("quality").GetString());
        Assert.False(freshRow.GetProperty("stale").GetBoolean());
        var internalFresh = await Json(await (await _site.ClientAsync("admin")).GetAsync($"/api/realtime?tagIds={_site.TagA}"));
        Assert.Equal(12.5, internalFresh.EnumerateArray().Single().GetProperty("value").GetDouble());
        Assert.Equal("Good", internalFresh.EnumerateArray().Single().GetProperty("quality").GetString());

        var map = new ExportPointMap(config, cache);
        map.Ensure(new ModbusSlaveOptions { AutoAddressing = true, UnitIds = [1], AllowWrite = true }, new Iec104ServerOptions());
        var slot = map.Modbus.HoldingRegisters.Values.First(s => s.TagId == _site.TagA);
        var freshSample = map.Read(slot, null);
        Assert.Equal(TagQuality.Good, freshSample.Quality);
        Assert.Equal(12.5, freshSample.Value);

        // 超过 max(15s, 3×周期) 的冻结值：外部 REST 与从站映射都降为 Bad，不再当作有效当前值。
        var staleTs = now - 120_000;
        cache.Set(new TagValue(_site.TagA, 12.5, TagQuality.Good, staleTs));
        var stale = await Json(await client.GetAsync($"/api/v1/realtime?tagIds={_site.TagA}"));
        var staleRow = stale.EnumerateArray().Single();
        Assert.Equal(12.5, staleRow.GetProperty("value").GetDouble());
        Assert.Equal("Bad", staleRow.GetProperty("quality").GetString());
        Assert.True(staleRow.GetProperty("stale").GetBoolean());
        Assert.Equal(staleTs, staleRow.GetProperty("ts").GetInt64());
        var staleSample = map.Read(slot, null);
        Assert.Equal(TagQuality.Bad, staleSample.Quality);
        Assert.Equal(12.5, staleSample.Value);

        // 原始坏质量同样一致。
        cache.Set(new TagValue(_site.TagA, 3.5, TagQuality.Uncertain, now));
        var uncertain = await Json(await client.GetAsync($"/api/v1/realtime?tagIds={_site.TagA}"));
        Assert.Equal("Uncertain", uncertain.EnumerateArray().Single().GetProperty("quality").GetString());
        Assert.False(uncertain.EnumerateArray().Single().GetProperty("stale").GetBoolean());
        Assert.Equal(TagQuality.Uncertain, map.Read(slot, null).Quality);
    }

    [Fact]
    public async Task NonWritableTagIsRefusedOnInternalAndExternalRestWithoutChangingCache()
    {
        var admin = await _site.ClientAsync("admin");
        var tagId = (await Json(await admin.PostAsJsonAsync("/api/tags", new
        {
            deviceId = _site.DeviceA, name = "只读测点" + Guid.NewGuid().ToString("N")[..6], area = "HoldingRegister",
            address = _site.NextTagAddress(), dataType = "Float", scale = 1.0, offset = 0.0, writable = false,
            archiveMode = "None", deadband = 0.0, archivePeriodSec = 600
        }))).GetProperty("id").GetInt32();

        // 打开设备，确保拒绝原因只来自“测点不可写”，而不是“设备未启用”。
        var device = await Json(await admin.GetAsync($"/api/devices/{_site.DeviceA}"));
        var enabled = await admin.PutAsJsonAsync($"/api/devices/{_site.DeviceA}", new
        {
            name = device.GetProperty("name").GetString(), protocol = device.GetProperty("protocol").GetString(),
            host = device.GetProperty("host").GetString(), port = device.GetProperty("port").GetInt32(),
            stationNumber = device.GetProperty("stationNumber").GetInt32(), byteOrder = device.GetProperty("byteOrder").GetString(),
            pollIntervalMs = device.GetProperty("pollIntervalMs").GetInt32(), timeoutMs = device.GetProperty("timeoutMs").GetInt32(),
            enabled = true, areaId = _site.AreaA
        });
        Assert.True(enabled.IsSuccessStatusCode, await enabled.Content.ReadAsStringAsync());
        var config = _site.Services.GetRequiredService<IConfigSnapshot>();
        for (var i = 0; i < 60 && !(config.TryGetDevice(_site.DeviceA, out var d) && d.Enabled); i++) await Task.Delay(50);

        var cache = _site.Services.GetRequiredService<IRealtimeCache>();
        cache.Set(new TagValue(tagId, 7.5, TagQuality.Good, ScadaTime.NowMs()));

        var check = await Json(await admin.PostAsJsonAsync("/api/control/check", new { tagId, value = 1 }));
        Assert.Contains(check.GetProperty("refusalItems").EnumerateArray(), item => item.GetProperty("code").GetString() == "tag.notWritable");

        var internalResult = await Json(await admin.PostAsJsonAsync("/api/commands", new { tagId, value = 1, confirmed = true, requestId = Guid.NewGuid() }));
        Assert.False(internalResult.GetProperty("success").GetBoolean());
        Assert.Contains("测点不可写", internalResult.GetProperty("message").GetString());
        Assert.Equal(7.5, cache.Get(tagId)!.Value);

        var (external, _) = await CreateKeyAsync("ReadTags", "Write");
        var externalResult = await Json(await external.PostAsJsonAsync("/api/v1/commands", new { tagId, value = 1, confirmed = true, requestId = Guid.NewGuid() }));
        Assert.False(externalResult.GetProperty("success").GetBoolean());
        Assert.Contains("测点不可写", externalResult.GetProperty("message").GetString());
        Assert.Equal(7.5, cache.Get(tagId)!.Value);
    }
}