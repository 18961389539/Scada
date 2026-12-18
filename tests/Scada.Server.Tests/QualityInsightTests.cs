using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Calculations;

namespace Scada.Server.Tests;

public sealed class QualityInsightTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public QualityInsightTests(AuthorizationTests.Site site) => _site = site;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task SummarySeparatesFirstPassFromFinalAndAddsProcessUnitDimension()
    {
        var admin = await _site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        int unitId;
        await using (var config = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var unit = new ProcessUnit { AreaId = _site.AreaA, Name = Unique("工位-"), UpdatedTs = now, UpdatedBy = "admin" };
            config.ProcessUnits.Add(unit);
            await config.SaveChangesAsync();
            unitId = unit.Id;
        }
        await using (var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = Unique("Q-"), BatchNo = "B", Product = "P", AreaId = _site.AreaA, Result = QualityResult.Passed,
                Inspector = "t", Ts = now - 3000, ProcessUnitId = unitId, CreatedBy = "t"
            });
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = Unique("Q-"), BatchNo = "B", Product = "P", AreaId = _site.AreaA, Result = QualityResult.Failed,
                Inspector = "t", Ts = now - 2000, ProcessUnitId = unitId, CreatedBy = "t"
            });
            await runtime.SaveChangesAsync();
            var failed = await runtime.QualityInspections.OrderByDescending(x => x.Id).FirstAsync();
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = failed.Sn, BatchNo = "B", Product = "P", AreaId = _site.AreaA, Result = QualityResult.Passed,
                Inspector = "t", Ts = now - 1000, ProcessUnitId = unitId, RecheckOfId = failed.Id, CreatedBy = "t"
            });
            await runtime.SaveChangesAsync();
        }

        var summary = await Json(await admin.GetAsync($"/api/quality/summary?from={now - 60_000}&to={now + 60_000}&processUnitId={unitId}"));
        Assert.Equal(3, summary.GetProperty("total").GetInt32());
        Assert.Equal(0.5, summary.GetProperty("firstPassYield").GetDouble(), 3);
        Assert.Equal(2d / 3d, summary.GetProperty("finalYield").GetDouble(), 3);
        Assert.Equal(1, summary.GetProperty("firstPassPassed").GetInt32());
        Assert.Equal(2, summary.GetProperty("firstPassTotal").GetInt32());
        // 同一 SN 首检失败、复检通过：记录合格率 2/3，但产品最终结果是 2/2 合格。
        Assert.Equal(2, summary.GetProperty("finalProductPassed").GetInt32());
        Assert.Equal(2, summary.GetProperty("finalProductSettled").GetInt32());
        Assert.Equal(1d, summary.GetProperty("finalProductYield").GetDouble(), 3);
        Assert.Equal(0, summary.GetProperty("pendingUnits").GetInt32());
        var unitRow = Assert.Single(summary.GetProperty("byProcessUnit").EnumerateArray());
        Assert.Equal(3, unitRow.GetProperty("total").GetInt32());
        Assert.Equal(2, unitRow.GetProperty("passed").GetInt32());
    }

    [Fact]
    public async Task InspectionContextLinksProcessUnitRecipeAlarmsAndTrend()
    {
        var admin = await _site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        var sn = Unique("CTX-");
        var unitName = Unique("工位-");
        int unitId, defectId, inspectionId;
        await using (var config = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var unit = new ProcessUnit { AreaId = _site.AreaA, Name = unitName, UpdatedTs = now, UpdatedBy = "admin" };
            var defect = new QualityDefectCode { Code = Unique("D-"), Name = "尺寸超差", Category = "尺寸", Enabled = true };
            config.ProcessUnits.Add(unit);
            config.QualityDefectCodes.Add(defect);
            await config.SaveChangesAsync();
            unitId = unit.Id; defectId = defect.Id;
        }
        await using (var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            runtime.QualitySnBindings.Add(new QualitySnBinding
            {
                Sn = sn, BatchNo = "B-CTX", Product = "P", AreaId = _site.AreaA, Active = true, Source = "Manual", CreatedBy = "admin"
            });
            runtime.ProductionBatches.Add(new ProductionBatch
            {
                BatchNumber = "B-CTX", AreaId = _site.AreaA, UnitId = unitId, UnitName = unitName, RecipeId = 1,
                RecipeName = "配方X", RecipeVersion = 4, Status = ProductionBatchStatus.Completed, StartedTs = now - 60_000, EndedTs = now
            });
            runtime.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = _site.DeviceA, TagId = _site.TagA, Level = AlarmLevel.Warning, Message = "检验时报警", StartTs = now - 30_000
            });
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = sn, BatchNo = "B-CTX", Product = "P", AreaId = _site.AreaA, DeviceId = _site.DeviceA, TagId = _site.TagA,
                Result = QualityResult.Failed, DefectCodeId = defectId, Inspector = "t", Ts = now, ProcessUnitId = unitId, CreatedBy = "t"
            });
            await runtime.SaveChangesAsync();
            inspectionId = await runtime.QualityInspections.OrderByDescending(x => x.Id).Select(x => x.Id).FirstAsync();
        }

        var context = await Json(await admin.GetAsync($"/api/quality/inspections/{inspectionId}/context"));
        Assert.Equal(unitName, context.GetProperty("processUnitName").GetString());
        Assert.Equal("尺寸超差", context.GetProperty("defectName").GetString());
        Assert.Equal("配方X", context.GetProperty("recipe").GetProperty("recipeName").GetString());
        Assert.Equal(4, context.GetProperty("recipe").GetProperty("recipeVersion").GetInt32());
        Assert.Contains(context.GetProperty("alarms").EnumerateArray(), item => item.GetProperty("message").GetString() == "检验时报警");
        Assert.Equal(_site.TagA, context.GetProperty("trendTagId").GetInt32());
        Assert.Equal(now - 10 * 60_000, context.GetProperty("trendFrom").GetInt64());
    }

    [Fact]
    public async Task SummaryKeepsEmptyDaysAndExposesFactoryDayBounds()
    {
        var admin = await _site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        var product = Unique("DAY-");
        var zone = CalcJobEngine.ResolveZone(
            _site.Services.GetRequiredService<IOptions<ScadaSettings>>().Value.ShiftTimeZone);
        var firstDay = ZoneTime.DayStart(now - 2 * 86_400_000, zone);
        var lastDay = ZoneTime.DayStart(now, zone);
        await using (var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = Unique("D-"), BatchNo = "B", Product = product, AreaId = _site.AreaA,
                Result = QualityResult.Passed, Inspector = "t", Ts = firstDay + 3_600_000, CreatedBy = "t"
            });
            runtime.QualityInspections.Add(new QualityInspection
            {
                Sn = Unique("D-"), BatchNo = "B", Product = product, AreaId = _site.AreaA,
                Result = QualityResult.Failed, Inspector = "t", Ts = now, CreatedBy = "t"
            });
            await runtime.SaveChangesAsync();
        }

        var summary = await Json(await admin.GetAsync(
            $"/api/quality/summary?product={Uri.EscapeDataString(product)}&from={firstDay}&to={now}"));
        var days = summary.GetProperty("byDay").EnumerateArray().ToArray();
        Assert.Equal(3, days.Length);
        Assert.Equal(0, days[1].GetProperty("total").GetInt32());
        Assert.True(days[1].GetProperty("yield").ValueKind == JsonValueKind.Null);
        Assert.Equal(firstDay, days[0].GetProperty("startTs").GetInt64());
        Assert.Equal(ZoneTime.NextDay(firstDay, zone) - 1, days[0].GetProperty("endTs").GetInt64());
        Assert.Equal(lastDay, days[2].GetProperty("startTs").GetInt64());
        Assert.Equal(ZoneTime.NextDay(lastDay, zone) - 1, days[2].GetProperty("endTs").GetInt64());
    }

    [Fact]
    public async Task OpenDispositionSummaryAndDrillKeepScopeConsistent()
    {
        var admin = await _site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        var product = Unique("OPEN-");
        var defect = await Json(await admin.PostAsJsonAsync("/api/quality/defect-codes",
            new { code = Unique("DO-"), name = "开口缺陷", category = "试验", description = "", enabled = true }));
        var defectId = defect.GetProperty("id").GetInt32();

        async Task<int> CreateFailedAsync(long ts)
        {
            var response = await admin.PostAsJsonAsync("/api/quality/inspections",
                new
                {
                    sn = Unique("SN-"), batchNo = "B", product, areaId = _site.AreaA, deviceId = (int?)null,
                    tagId = (int?)null, result = "Failed", defectCodeId = defectId, inspector = "admin",
                    ts, note = ""
                });
            return (await Json(response)).GetProperty("id").GetInt32();
        }

        var oldId = await CreateFailedAsync(now - 40L * 86_400_000);
        var recentId = await CreateFailedAsync(now - 60_000);
        var oldDisposition = await Json(await admin.PostAsJsonAsync($"/api/quality/inspections/{oldId}/disposition",
            new { owner = "admin", basis = "遗留问题", dueTs = now - 86_400_000 }));
        await Json(await admin.PostAsJsonAsync($"/api/quality/dispositions/{oldDisposition.GetProperty("id").GetInt32()}/decide",
            new { method = "Rework", owner = "admin", basis = "返工", dueTs = now - 86_400_000 }));
        var recentDisposition = await Json(await admin.PostAsJsonAsync($"/api/quality/inspections/{recentId}/disposition",
            new { owner = "admin", basis = "本班问题", dueTs = now - 3_600_000 }));

        var summary = await Json(await admin.GetAsync(
            $"/api/quality/summary?product={Uri.EscapeDataString(product)}&from={now - 7 * 86_400_000}&to={now}"));
        Assert.Equal(1, summary.GetProperty("pendingDispositions").GetInt32());
        Assert.Equal(1, summary.GetProperty("overdueDispositions").GetInt32());
        Assert.Equal(2, summary.GetProperty("openDispositionsAll").GetInt32());
        Assert.Equal(2, summary.GetProperty("overdueDispositionsAll").GetInt32());
        Assert.Equal(1, summary.GetProperty("pendingUnits").GetInt32());
        Assert.Equal(0, summary.GetProperty("finalProductSettled").GetInt32());

        var periodOpen = await Json(await admin.GetAsync(
            $"/api/quality/inspections?product={Uri.EscapeDataString(product)}&from={now - 7 * 86_400_000}&to={now}" +
            "&dispositionOpen=true&page=1&pageSize=50"));
        Assert.Equal(1, periodOpen.GetProperty("total").GetInt32());
        Assert.Equal(recentDisposition.GetProperty("inspectionId").GetInt32(),
            periodOpen.GetProperty("items")[0].GetProperty("id").GetInt32());

        var allOpen = await Json(await admin.GetAsync(
            $"/api/quality/inspections?product={Uri.EscapeDataString(product)}&allTime=true" +
            "&dispositionOpen=true&page=1&pageSize=50"));
        Assert.Equal(2, allOpen.GetProperty("total").GetInt32());

        var pendingOnly = await Json(await admin.GetAsync(
            $"/api/quality/inspections?product={Uri.EscapeDataString(product)}&from={now - 7 * 86_400_000}&to={now}" +
            "&dispositionStatus=Pending&page=1&pageSize=50"));
        Assert.Equal(1, pendingOnly.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task PassedRequiresRequiredStandardItemsAndMarksOptionalUnmeasured()
    {
        var admin = await _site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        var productName = Unique("STD-P-");
        var product = await Json(await admin.PostAsJsonAsync("/api/oee/products",
            new { name = productName, code = "", areaId = _site.AreaA, idealCycleSec = 60,
                ratedUnitsPerHour = (double?)null, description = "" }));
        var productId = product.GetProperty("id").GetInt32();
        var unit = await Json(await admin.PostAsJsonAsync("/api/process-units",
            new { name = Unique("STD-U-"), areaId = _site.AreaA, description = "",
                equipmentModules = Array.Empty<string>() }));
        var unitId = unit.GetProperty("id").GetInt32();
        var standard = await Json(await admin.PostAsJsonAsync("/api/quality/standards",
            new
            {
                name = "必检校验标准", productId, processUnitId = unitId, description = "", items = new[]
                {
                    new { seq = 1, name = "长度", unit = "mm", nominal = (double?)10.0, lowerTolerance = (double?)(-0.1),
                        upperTolerance = (double?)0.1, required = true, method = "卡尺", tagId = (int?)null, description = "" },
                    new { seq = 2, name = "外观", unit = "", nominal = (double?)null, lowerTolerance = (double?)null,
                        upperTolerance = (double?)null, required = false, method = "目视", tagId = (int?)null, description = "" }
                }
            }));
        var standardId = standard.GetProperty("id").GetInt32();
        var version = standard.GetProperty("version").GetInt32();
        var requiredItemId = standard.GetProperty("items")[0].GetProperty("id").GetInt32();
        var optionalItemId = standard.GetProperty("items")[1].GetProperty("id").GetInt32();
        await Json(await admin.PostAsJsonAsync($"/api/quality/standards/{standardId}/publish", new { }));

        var missing = await admin.PostAsJsonAsync("/api/quality/inspections",
            new
            {
                sn = Unique("SN-"), batchNo = "B", product = productName, areaId = _site.AreaA,
                deviceId = (int?)null, tagId = (int?)null, result = "Passed", defectCodeId = (int?)null,
                inspector = "admin", ts = now, note = "", productId, processUnitId = unitId,
                standardId, standardVersion = version, items = Array.Empty<object>()
            });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("必检项未录入实测值", await missing.Content.ReadAsStringAsync());

        var passed = await Json(await admin.PostAsJsonAsync("/api/quality/inspections",
            new
            {
                sn = Unique("SN-"), batchNo = "B", product = productName, areaId = _site.AreaA,
                deviceId = (int?)null, tagId = (int?)null, result = "Passed", defectCodeId = (int?)null,
                inspector = "admin", ts = now, note = "", productId, processUnitId = unitId,
                standardId, standardVersion = version,
                items = new[] { new { standardItemId = requiredItemId, measuredValue = 10.05, note = "" } }
            }));
        var passedItems = passed.GetProperty("items").EnumerateArray().ToArray();
        Assert.True(passedItems.Single(x => x.GetProperty("standardItemId").GetInt32() == requiredItemId)
            .GetProperty("measured").GetBoolean());
        Assert.False(passedItems.Single(x => x.GetProperty("standardItemId").GetInt32() == optionalItemId)
            .GetProperty("measured").GetBoolean());
        Assert.False(passedItems.Single(x => x.GetProperty("standardItemId").GetInt32() == optionalItemId)
            .GetProperty("required").GetBoolean());
    }
}