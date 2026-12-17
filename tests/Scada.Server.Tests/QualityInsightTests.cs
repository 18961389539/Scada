using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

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
}