using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class TraceabilityOverviewApiTests : IClassFixture<ControlTests.ControlSite>
{
    private readonly ControlTests.ControlSite _site;
    public TraceabilityOverviewApiTests(ControlTests.ControlSite site) => _site = site;

    private sealed record Seeded(long OriginalRecordId, int OriginalInspectionId, int RecheckInspectionId, string BatchNo, string Sn);

    private async Task<Seeded> SeedLifecycleAsync()
    {
        var now = ScadaTime.NowMs();
        var sn = "OV-" + Guid.NewGuid().ToString("N")[..8];
        var batchNo = "B-OV-" + Guid.NewGuid().ToString("N")[..6];
        long originalRecordId;
        int originalInspectionId, recheckInspectionId;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            db.QualitySnBindings.Add(new QualitySnBinding
            {
                Sn = sn, BatchNo = batchNo, Product = "伺服电机 X1", AreaId = _site.AreaA, Active = true,
                Source = "Manual", CreatedBy = "planner", CreatedTs = now - 100_000, UpdatedTs = now - 100_000
            });
            var download = new RecipeDownload
            {
                RecipeId = 11, RecipeName = "焊接配方", Version = 4, AreaId = _site.AreaA,
                RequestedBy = "recipe-lead", ApprovedBy = "qa-lead", CreatedTs = now - 90_000,
                StartedTs = now - 89_000, EndedTs = now - 88_000, Written = 6, Message = "已写入"
            };
            db.RecipeDownloads.Add(download);
            await db.SaveChangesAsync();
            db.ProductionBatches.Add(new ProductionBatch
            {
                BatchNumber = batchNo, AreaId = _site.AreaA, UnitId = 1, UnitName = "装配线1", ProductName = "伺服电机 X1",
                RecipeId = 11, RecipeName = "焊接配方", RecipeVersion = 4, RecipeEffective = true,
                RecipeEffectiveTs = now - 88_000, RecipeDownloadId = download.Id, Status = ProductionBatchStatus.Running,
                StartedTs = now - 95_000, StartedBy = "line-lead", GoodCount = 8, ScrapCount = 1, ReworkCount = 2,
                PendingInspectionCount = 0, QuantityReconciled = true
            });
            string Values(params TraceabilityValue[] values) => JsonSerializer.Serialize(values);
            db.TraceabilityRecords.AddRange(
                new TraceabilityRecord
                {
                    JobId = 1, JobName = "装配工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 70_000,
                    Outcome = TraceabilityOutcome.Passed, Acknowledged = true, CycleNo = "C-01",
                    ValuesJson = Values(
                        new TraceabilityValue("扭矩", _site.TagA, 12.5, "Nm", TraceabilityOutcome.Passed, now - 70_000),
                        new TraceabilityValue("压装力", _site.TagA, 220, "kN", TraceabilityOutcome.Passed, now - 70_000))
                },
                new TraceabilityRecord
                {
                    JobId = 2, JobName = "视觉检测工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 60_000,
                    Outcome = TraceabilityOutcome.Passed, Acknowledged = true, CycleNo = "C-02",
                    ValuesJson = Values(new TraceabilityValue("视觉检测得分", _site.TagA, 0.98, "", TraceabilityOutcome.Passed, now - 60_000))
                });
            await db.SaveChangesAsync();
            var original = new TraceabilityRecord
            {
                JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 50_000,
                Outcome = TraceabilityOutcome.Failed, Acknowledged = true, CycleNo = "C-03",
                ValuesJson = Values(new TraceabilityValue("电流", _site.TagA, 9.9, "A", TraceabilityOutcome.Failed, now - 50_000))
            };
            db.TraceabilityRecords.Add(original);
            await db.SaveChangesAsync();
            originalRecordId = original.Id;
            db.TraceabilityRecords.AddRange(
                new TraceabilityRecord
                {
                    JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 40_000,
                    Outcome = TraceabilityOutcome.Failed, RunKind = TraceabilityRunKind.Rework, OriginalRecordId = originalRecordId,
                    CycleNo = "R-01", ValuesJson = Values(new TraceabilityValue("电流", _site.TagA, 8.7, "A", TraceabilityOutcome.Failed, now - 40_000))
                },
                new TraceabilityRecord
                {
                    JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 30_000,
                    Outcome = TraceabilityOutcome.Passed, RunKind = TraceabilityRunKind.Rework, OriginalRecordId = originalRecordId,
                    CycleNo = "R-02", ValuesJson = Values(new TraceabilityValue("电流", _site.TagA, 5.1, "A", TraceabilityOutcome.Passed, now - 30_000))
                },
                new TraceabilityRecord
                {
                    JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 20_000,
                    Outcome = TraceabilityOutcome.Failed, RunKind = TraceabilityRunKind.Retest, OriginalRecordId = originalRecordId,
                    CycleNo = "T-01", ValuesJson = Values(new TraceabilityValue("电流", _site.TagA, 6.2, "A", TraceabilityOutcome.Failed, now - 20_000))
                },
                new TraceabilityRecord
                {
                    JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 10_000,
                    Outcome = TraceabilityOutcome.Passed, RunKind = TraceabilityRunKind.Retest, OriginalRecordId = originalRecordId,
                    CycleNo = "T-02", ValuesJson = Values(new TraceabilityValue("电流", _site.TagA, 5.0, "A", TraceabilityOutcome.Passed, now - 10_000))
                },
                new TraceabilityRecord
                {
                    JobId = 4, JobName = "B区喷涂工站", AreaId = _site.AreaB, CycleId = Guid.NewGuid(), Sn = sn, Ts = now - 15_000,
                    Outcome = TraceabilityOutcome.Passed, ValuesJson = Values(new TraceabilityValue("膜厚", _site.TagB, 80, "um", TraceabilityOutcome.Passed, now - 15_000))
                });
            db.TraceabilityAttempts.Add(new TraceabilityAttempt
            {
                Id = Guid.NewGuid(), JobId = 3, JobName = "性能测试工站", AreaId = _site.AreaA, Sn = sn,
                StartedTs = now - 45_000, ClosedTs = now - 44_000, Reply = 3, RetryCount = 1,
                Reason = "读点超时", FailureKind = TraceabilityFailureKind.ReadFailed, Error = "读取失败"
            });
            var inspection = new QualityInspection
            {
                Sn = sn, BatchNo = batchNo, Product = "伺服电机 X1", AreaId = _site.AreaA, Result = QualityResult.Failed,
                Inspector = "qc-li", Instrument = "三坐标", TagId = _site.TagA, Ts = now - 55_000, Note = "尺寸超差",
                MatchSource = QualityMatchSource.Manual, CreatedTs = now - 55_000, UpdatedTs = now - 55_000, CreatedBy = "qc-li", UpdatedBy = "qc-li"
            };
            db.QualityInspections.Add(inspection);
            await db.SaveChangesAsync();
            originalInspectionId = inspection.Id;
            db.QualityInspectionItems.AddRange(
                new QualityInspectionItem
                {
                    InspectionId = originalInspectionId, Seq = 1, Name = "外观缺陷", Unit = "mm", Nominal = 0,
                    LowerTolerance = 0, UpperTolerance = 0.2, MeasuredValue = 0.35, Passed = false, Instrument = "影像仪"
                },
                new QualityInspectionItem
                {
                    InspectionId = originalInspectionId, Seq = 2, Name = "装配间隙", Unit = "mm", Nominal = 1.0,
                    LowerTolerance = 0.9, UpperTolerance = 1.1, MeasuredValue = 1.0, Passed = true, Instrument = "游标卡尺"
                });
            var recheck = new QualityInspection
            {
                Sn = sn, BatchNo = batchNo, Product = "伺服电机 X1", AreaId = _site.AreaA, Result = QualityResult.Passed,
                Inspector = "qc-wang", Instrument = "三坐标", TagId = _site.TagA, Ts = now - 6_000, Note = "返工复检合格",
                RecheckOfId = originalInspectionId, MatchSource = QualityMatchSource.Manual,
                CreatedTs = now - 6_000, UpdatedTs = now - 6_000, CreatedBy = "qc-wang", UpdatedBy = "qc-wang"
            };
            db.QualityInspections.Add(recheck);
            await db.SaveChangesAsync();
            recheckInspectionId = recheck.Id;
            db.QualityInspectionItems.Add(new QualityInspectionItem
            {
                InspectionId = recheckInspectionId, Seq = 1, Name = "外观缺陷", Unit = "mm", Nominal = 0,
                LowerTolerance = 0, UpperTolerance = 0.2, MeasuredValue = 0.08, Passed = true, Instrument = "影像仪"
            });
            var disposition = new QualityDisposition
            {
                InspectionId = originalInspectionId, Round = 1, Status = QualityDispositionStatus.Closed,
                Method = QualityDispositionMethod.Rework, Owner = "quality-mgr", Basis = "外观超差可返工",
                OpenedTs = now - 52_000, OpenedBy = "qc-li", DecidedTs = now - 51_000, DecidedBy = "quality-mgr",
                ClosedTs = now - 4_000, ClosedBy = "quality-mgr", CloseNote = "返工后复检合格",
                RecheckInspectionId = recheckInspectionId, UpdatedTs = now - 4_000
            };
            db.QualityDispositions.Add(disposition);
            await db.SaveChangesAsync();
            db.QualityDispositionEvents.Add(new QualityDispositionEvent
            {
                DispositionId = disposition.Id, Ts = now - 51_000, User = "quality-mgr", Action = "decide",
                FromStatus = QualityDispositionStatus.Pending, ToStatus = QualityDispositionStatus.Rework,
                Basis = "评审通过", Note = "安排返工"
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                TagId = _site.TagA, DeviceId = _site.DeviceA, Level = AlarmLevel.Warning, Message = "测试台温度偏高",
                StartTs = now - 52_000, EndTs = now - 48_000, AckUser = "shift-lead", AckTs = now - 51_000, Value = 88.5
            });
            db.TraceabilityManualRecords.Add(new TraceabilityManualRecord
            {
                JobId = 5, JobName = "手工补录工站", AreaId = _site.AreaA, Sn = sn, Ts = now - 8_000,
                Outcome = TraceabilityOutcome.Passed, Source = "Manual", Reason = "设备恢复补录", Operator = "op-manual",
                OperatorUserId = "op-manual", RawSn = sn, NormalizedSn = sn, CreatedTs = now - 8_000,
                ValuesJson = Values(new TraceabilityValue("人工确认", _site.TagA, 1, "", TraceabilityOutcome.Passed, now - 8_000))
            });
            await db.SaveChangesAsync();
        }
        return new Seeded(originalRecordId, originalInspectionId, recheckInspectionId, batchNo, sn);
    }

    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    [Fact]
    public async Task OverviewAggregatesAllLifecycleEvidenceAndPreservesReworks()
    {
        var seeded = await SeedLifecycleAsync();
        var sn = seeded.Sn;
        using var opA = await _site.ClientAsync("opA");
        using var admin = await _site.ClientAsync("admin");
        var lotNo = "LOT-OV-" + Guid.NewGuid().ToString("N")[..6];
        var lotNo2 = "LOT-OV2-" + Guid.NewGuid().ToString("N")[..6];

        var bind = await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new
        {
            lotNo, sn, materialCode = "MAT-01", materialName = "定子磁钢", supplier = "供应商甲",
            quantity = 12.5, unit = "kg", note = "首件投料"
        });
        Assert.True(bind.StatusCode == HttpStatusCode.Created, await bind.Content.ReadAsStringAsync());
        var bind2 = await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new
        {
            lotNo = lotNo2, sn, materialCode = "MAT-02", materialName = "端盖", supplier = "供应商乙",
            quantity = 2, unit = "件"
        });
        Assert.True(bind2.StatusCode == HttpStatusCode.Created, await bind2.Content.ReadAsStringAsync());

        // 同批次第二个受影响产品，验证批次反查。
        var secondSn = "OV-SECOND-" + Guid.NewGuid().ToString("N")[..6];
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            db.QualitySnBindings.Add(new QualitySnBinding { Sn = secondSn, BatchNo = seeded.BatchNo, Product = "伺服电机 X1", AreaId = _site.AreaA, Active = true, Source = "Manual", CreatedBy = "planner" });
            db.TraceabilityRecords.Add(new TraceabilityRecord
            {
                JobId = 1, JobName = "装配工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = secondSn, Ts = ScadaTime.NowMs(),
                Outcome = TraceabilityOutcome.Failed, ValuesJson = "[]"
            });
            await db.SaveChangesAsync();
        }
        var bindSecond = await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new { lotNo, sn = secondSn, areaId = _site.AreaA, materialName = "定子磁钢" });
        Assert.True(bindSecond.StatusCode == HttpStatusCode.Created, await bindSecond.Content.ReadAsStringAsync());

        // B 区批次：同 SN 可绑定，但 opA 不可见也不能绑定。
        var lotNoB = "LOT-B-" + Guid.NewGuid().ToString("N")[..6];
        var bindB = await admin.PostAsJsonAsync("/api/traceability/material-lots/bind", new
        {
            lotNo = lotNoB, sn = "OV-B-" + Guid.NewGuid().ToString("N")[..5], areaId = _site.AreaB,
            materialName = "B区涂料", supplier = "供应商丙"
        });
        Assert.True(bindB.StatusCode == HttpStatusCode.Created, await bindB.Content.ReadAsStringAsync());
        var forbiddenBind = await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new
        {
            lotNo = lotNoB, sn, areaId = _site.AreaB, materialName = "越权投料"
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenBind.StatusCode);

        var overview = await opA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/overview?curveWindowSec=120");
        Assert.True(overview.GetProperty("found").GetBoolean());
        Assert.Equal("伺服电机 X1", overview.GetProperty("product").GetProperty("productModel").GetString());
        Assert.Equal("Bound", overview.GetProperty("product").GetProperty("batchStatus").GetString());
        Assert.Equal(seeded.BatchNo, overview.GetProperty("batch").GetProperty("batchNumber").GetString());
        Assert.Equal(4, overview.GetProperty("batch").GetProperty("recipeVersion").GetInt32());
        Assert.Equal("Passed", overview.GetProperty("summary").GetProperty("finalResult").GetString());
        Assert.Equal(7, overview.GetProperty("summary").GetProperty("recordCount").GetInt32()); // A 区 7 条，不含 B 区 1 条
        Assert.Equal(2, overview.GetProperty("summary").GetProperty("reworkCount").GetInt32());
        Assert.Equal(2, overview.GetProperty("summary").GetProperty("retestCount").GetInt32());
        Assert.Equal(2, overview.GetProperty("summary").GetProperty("materialLotCount").GetInt32());

        // 原材料批次与投料绑定
        var lots = overview.GetProperty("materialLots").EnumerateArray().ToList();
        Assert.Equal(2, lots.Count);
        Assert.Contains(lots, row => row.GetProperty("lotNo").GetString() == lotNo && row.GetProperty("materialName").GetString() == "定子磁钢"
            && row.GetProperty("quantity").GetDouble() == 12.5 && row.GetProperty("operator").GetString() == "opA");

        // 工站经过记录：原记录 + 两次返工 + 两次复测全部保留，原始失败判定不被覆盖。
        var stations = overview.GetProperty("stations").EnumerateArray().ToList();
        Assert.Equal(7, stations.Count);
        Assert.DoesNotContain(stations, row => row.GetProperty("stationName").GetString() == "B区喷涂工站");
        var originalStation = stations.Single(row => row.GetProperty("id").GetInt64() == seeded.OriginalRecordId);
        Assert.Equal("Failed", originalStation.GetProperty("outcome").GetString());
        Assert.Equal("Normal", originalStation.GetProperty("runKind").GetString());
        Assert.Contains(stations, row => row.GetProperty("runKind").GetString() == "Rework" && row.GetProperty("originalRecordId").GetInt64() == seeded.OriginalRecordId);
        Assert.Contains(stations, row => row.GetProperty("runKind").GetString() == "Retest" && row.GetProperty("originalOutcome").GetString() == "Failed");
        var assembly = stations.Single(row => row.GetProperty("stationName").GetString() == "装配工站");
        var parameters = assembly.GetProperty("parameters").EnumerateArray().ToList();
        Assert.Contains(parameters, row => row.GetProperty("name").GetString() == "扭矩" && row.GetProperty("value").GetDouble() == 12.5 && row.GetProperty("unit").GetString() == "Nm");
        Assert.Equal(3, overview.GetProperty("stationSummaries").GetArrayLength());

        // 视觉检测 + 质量检验（复检独立保留，原检验与项目不被覆盖）
        var vision = overview.GetProperty("visionResults").EnumerateArray().ToList();
        Assert.Contains(vision, row => row.GetProperty("source").GetString() == "Capture" && row.GetProperty("stationName").GetString() == "视觉检测工站");
        Assert.Contains(vision, row => row.GetProperty("source").GetString() == "Inspection" && row.GetProperty("items").GetArrayLength() == 2);
        var inspections = overview.GetProperty("inspections").EnumerateArray().ToList();
        Assert.Equal(2, inspections.Count);
        var originalInspection = inspections.Single(row => row.GetProperty("id").GetInt32() == seeded.OriginalInspectionId);
        Assert.Equal("Failed", originalInspection.GetProperty("result").GetString());
        Assert.Equal(2, originalInspection.GetProperty("items").GetArrayLength());
        var recheckInspection = inspections.Single(row => row.GetProperty("id").GetInt32() == seeded.RecheckInspectionId);
        Assert.Equal("Passed", recheckInspection.GetProperty("result").GetString());
        Assert.Equal(seeded.OriginalInspectionId, recheckInspection.GetProperty("recheckOfId").GetInt32());

        // 测试数据和曲线：无历史时保留采集值单点
        var testData = overview.GetProperty("testData").EnumerateArray().ToList();
        Assert.Equal(7, testData.Count);
        var originalTest = testData.Single(row => row.GetProperty("recordId").GetInt64() == seeded.OriginalRecordId);
        var curve = originalTest.GetProperty("curves").EnumerateArray().Single();
        Assert.Equal("电流", curve.GetProperty("name").GetString());
        Assert.Equal(9.9, curve.GetProperty("capturedValue").GetDouble());
        Assert.Equal(1, curve.GetProperty("pointCount").GetInt32());
        Assert.Equal("Capture", curve.GetProperty("source").GetString());

        // 操作人员、配方版本、设备报警
        var operators = overview.GetProperty("operators").EnumerateArray().Select(row => row.GetProperty("name").GetString()).ToList();
        Assert.Contains("planner", operators);
        Assert.Contains("line-lead", operators);
        Assert.Contains("recipe-lead", operators);
        Assert.Contains("qa-lead", operators);
        Assert.Contains("opA", operators);
        Assert.Contains("qc-li", operators);
        Assert.Contains("qc-wang", operators);
        Assert.Contains("quality-mgr", operators);
        Assert.Contains("shift-lead", operators);
        Assert.Contains("op-manual", operators);
        var recipe = overview.GetProperty("recipes").EnumerateArray().Single();
        Assert.Equal("焊接配方", recipe.GetProperty("recipeName").GetString());
        Assert.Equal(4, recipe.GetProperty("version").GetInt32());
        Assert.Equal("recipe-lead", recipe.GetProperty("requestedBy").GetString());
        Assert.Equal("qa-lead", recipe.GetProperty("approvedBy").GetString());
        Assert.Equal(6, recipe.GetProperty("written").GetInt32());
        var alarm = overview.GetProperty("alarms").EnumerateArray().Single(row => row.GetProperty("message").GetString() == "测试台温度偏高");
        Assert.Equal("测试台温度偏高", alarm.GetProperty("message").GetString());
        Assert.Equal("shift-lead", alarm.GetProperty("ackUser").GetString());
        Assert.Equal("Normal", alarm.GetProperty("state").GetString());

        // 返工及复测记录：4 条工站返工/复测 + 1 条检验复检，轮次连续且记录独立。
        var reworks = overview.GetProperty("reworkRetests").EnumerateArray().ToList();
        Assert.Equal(5, reworks.Count);
        var captureReworks = reworks.Where(row => row.GetProperty("source").GetString() == "Capture").ToList();
        Assert.Equal(4, captureReworks.Count);
        Assert.Equal(2, captureReworks.Count(row => row.GetProperty("type").GetString() == "Rework"));
        Assert.Equal(2, captureReworks.Count(row => row.GetProperty("type").GetString() == "Retest"));
        Assert.Equal([1, 2, 3, 4], captureReworks.Select(row => row.GetProperty("round").GetInt32()).OrderBy(x => x).ToArray());
        Assert.Contains(reworks, row => row.GetProperty("type").GetString() == "Recheck" && row.GetProperty("result").GetString() == "Passed");
        Assert.Equal(1, overview.GetProperty("dispositions").GetArrayLength());
        Assert.Equal(1, overview.GetProperty("manualRecords").GetArrayLength());

        // 管理员可见 B 区工站；区域隔离只影响可见集合，不改变已保存数据。
        var adminOverview = await admin.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/{sn}/overview");
        Assert.Equal(8, adminOverview.GetProperty("stations").GetArrayLength());
        Assert.Contains(adminOverview.GetProperty("stations").EnumerateArray(), row => row.GetProperty("stationName").GetString() == "B区喷涂工站");

        // 原材料批次反查受影响产品（分页），区域隔离不可见批次返回 404。
        var lotView = await opA.GetFromJsonAsync<JsonElement>($"/api/traceability/material-lots/{Uri.EscapeDataString(lotNo)}/products?page=1&pageSize=20");
        Assert.Equal(2, lotView.GetProperty("total").GetInt32());
        var affected = lotView.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(affected, row => row.GetProperty("sn").GetString() == sn && row.GetProperty("recordCount").GetInt32() == 7
            && row.GetProperty("hasReworkRetest").GetBoolean() && row.GetProperty("hasFailure").GetBoolean()
            && row.GetProperty("stationNames").EnumerateArray().Any(s => s.GetString() == "装配工站"));
        Assert.Contains(affected, row => row.GetProperty("sn").GetString() == secondSn && row.GetProperty("latestResult").GetString() == "Failed");
        var hiddenLot = await opA.GetAsync($"/api/traceability/material-lots/{Uri.EscapeDataString(lotNoB)}/products");
        Assert.Equal(HttpStatusCode.NotFound, hiddenLot.StatusCode);
        var lotsList = await opA.GetFromJsonAsync<JsonElement>("/api/traceability/material-lots?search=LOT-&page=1&pageSize=50");
        Assert.DoesNotContain(lotsList.GetProperty("items").EnumerateArray(), row => row.GetProperty("lotNo").GetString() == lotNoB);
        Assert.Contains(lotsList.GetProperty("items").EnumerateArray(), row => row.GetProperty("lotNo").GetString() == lotNo
            && row.GetProperty("affectedProductCount").GetInt32() == 2);

        // 参数校验与契约错误。
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.GetAsync($"/api/traceability/sn/{sn}/overview?curveWindowSec=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new { lotNo = "", sn })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/traceability/material-lots/bind", new { lotNo = "X", sn, quantity = -1 })).StatusCode);
    }

    [Fact]
    public async Task ReportExportsPdfAndXlsxAndIsAudited()
    {
        var now = ScadaTime.NowMs();
        var sn = "RPT-" + Guid.NewGuid().ToString("N")[..8];
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            db.TraceabilityRecords.Add(new TraceabilityRecord
            {
                JobId = 1, JobName = "装配工站", AreaId = _site.AreaA, CycleId = Guid.NewGuid(), Sn = sn, Ts = now,
                Outcome = TraceabilityOutcome.Passed, ValuesJson = "[]"
            });
            await db.SaveChangesAsync();
        }
        using var opA = await _site.ClientAsync("opA");
        var pdf = await opA.GetAsync($"/api/traceability/sn/{sn}/report?format=pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Contains("attachment", pdf.Content.Headers.ContentDisposition?.ToString());
        var pdfBytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 100);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdfBytes, 0, 4));

        var xlsx = await opA.GetAsync($"/api/traceability/sn/{sn}/report?format=xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType?.MediaType);
        var xlsxBytes = await xlsx.Content.ReadAsByteArrayAsync();
        Assert.True(xlsxBytes.Length > 100);
        Assert.Equal([0x50, 0x4B], xlsxBytes[..2]);

        Assert.Equal(HttpStatusCode.BadRequest, (await opA.GetAsync($"/api/traceability/sn/{sn}/report?format=csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/traceability/sn/RPT-MISSING-{Guid.NewGuid():N}/report")).StatusCode);
        Assert.NotNull(await _site.LastLogAsync(log => log.Action == "导出单件质量报告" && log.UserName == "opA"
            && log.Details != null && log.Details.Contains(sn)));
    }

    [Fact]
    public async Task OverviewRequiresAuthenticationAndValidatesInput()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/traceability/sn/ANY/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/traceability/material-lots")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/traceability/sn/ANY/report")).StatusCode);
        using var opA = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.GetAsync("/api/traceability/material-lots?page=0")).StatusCode);
        var missing = await opA.GetFromJsonAsync<JsonElement>($"/api/traceability/sn/NO-SUCH-{Guid.NewGuid():N}/overview");
        Assert.False(missing.GetProperty("found").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/traceability/material-lots/NO-SUCH-{Guid.NewGuid():N}/products")).StatusCode);
    }
}