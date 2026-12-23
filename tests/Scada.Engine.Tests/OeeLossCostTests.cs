using Scada.Core.Entities;
using Scada.Engine.Oee;
using Scada.Engine.OeeCost;

namespace Scada.Engine.Tests;

// 生产损失金额分析：用户示例表复算、不重复计算、归属规则、成本缺口、改善项目收益、维修恢复与存储。
public class OeeLossCostTests
{
    // 2026-02-01 00:00 北京时间
    private static readonly long T0 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private const long M = 60_000, H = 3_600_000, D = 86_400_000;

    private static OeeInterval Down(long start, long end, OeeStateKind kind, string name, long? eventId = null,
        bool planned = false, string? note = null, int? reasonId = null, string? code = null) =>
        new(start, end, kind, reasonId, code, name, planned, RawCode: null, EventId: eventId,
            Source: eventId is null ? null : "manual", Note: note, EventIds: eventId is long id ? [id] : null);

    private static OeeInterval Run(long start, long end) => new(start, end, OeeStateKind.Running);

    private static OeeCountSlice Ct(long start, long end, double good, double reject = 0, double scrap = 0, double ideal = 15) =>
        new(start, end, good, reject, scrap, ideal, 0);

    private static OeeLossReport Analyze(long from, long to, OeeLossLineInput[] lines, OeeThresholds? th = null)
    {
        var days = new List<OeeLossDayWindow>();
        for (var d = from; d < to; d += D)
            days.Add(new OeeLossDayWindow(Math.Max(d, from), Math.Min(d + D, to),
                DateTimeOffset.FromUnixTimeMilliseconds(d).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd")));
        var windows = days.Select(x => new OeeLossTimeWindow(x.StartTs, x.EndTs, x.Label)).ToList();
        var inputs = lines.Select(l => l with
        {
            Intervals = l.Intervals.OrderBy(i => i.StartTs).ThenBy(i => i.EndTs).ToList(),
            Shifts = l.Shifts.Count > 0 ? l.Shifts : [new OeeShiftWindow(from, to, 1, "白班")]
        }).ToList();
        return OeeLossMath.Analyze(from, to, to, inputs, days, windows, "day", th ?? new OeeThresholds());
    }

    private static OeeLossLineInput Line(int id, string name, OeeInterval[] intervals, OeeCountSlice[] counts, double ideal = 15) =>
        new(id, name, 1, null, null, intervals, counts, [], ideal);

    private static OeeLossCostConfig MarginConfig(decimal margin = 20m) =>
        new("CNY", margin, DefaultUnitScrapCost: 5m, DefaultUnitRejectCost: 20m);

    [Fact]
    public void SampleTableMatchesUserExample()
    {
        // 用户示例：设备故障 32min/128件/2560元；等待上料 25min/100件/2000元；节拍劣化 18min/72件/1440元；
        // 换型时间 15min/60件/1200元；质量不良 35件/700元；合计 90min/395件/7900元（理想节拍 15s，单位贡献利润 20 元/件）。
        const double ideal = 15;
        // 总产量 = 良品 100 + 不良 35 = 135 件 → 理想用时 2025s；速度损失 18min 要求实际运行 = 2025s + 1080s = 3105s。
        var runMs = (long)(135 * ideal * 1000 + 1080_000);
        var to = T0 + runMs + 72 * M; // 72min 停机（故障 32 + 待料 25 + 换型 15）
        var r1 = 15 * M;
        var r2 = 15 * M;
        var r3 = runMs - r1 - r2;
        var intervals = new[]
        {
            Run(T0, T0 + r1),
            Down(T0 + r1, T0 + r1 + 32 * M, OeeStateKind.Fault, "设备故障", 1),
            Run(T0 + r1 + 32 * M, T0 + r1 + 32 * M + r2),
            Down(T0 + r1 + 32 * M + r2, T0 + r1 + 32 * M + r2 + 25 * M, OeeStateKind.Stopped, "等待上料", 2),
            Down(T0 + r1 + 32 * M + r2 + 25 * M, T0 + r1 + 32 * M + r2 + 25 * M + 15 * M, OeeStateKind.Setup, "换型时间", 3),
            Run(T0 + r1 + 32 * M + r2 + 25 * M + 15 * M, to)
        };
        var loss = Analyze(T0, to, [Line(1, "L1", intervals, [Ct(T0, to, good: 100, reject: 35, scrap: 0, ideal: ideal)], ideal)]);
        var report = OeeLossCostMath.Build(loss, MarginConfig(20m));

        OeeLossCostRow Row(OeeLossCostCategory c) => report.Rows.Single(r => r.Category == c);
        Assert.Equal(32 * M, Row(OeeLossCostCategory.Fault).DurationMs);
        Assert.Equal(128, Row(OeeLossCostCategory.Fault).EstimatedLostUnits, 2);
        Assert.Equal(2560, Row(OeeLossCostCategory.Fault).EstimatedLossAmount!.Value, 2);

        Assert.Equal(25 * M, Row(OeeLossCostCategory.Starved).DurationMs);
        Assert.Equal(100, Row(OeeLossCostCategory.Starved).EstimatedLostUnits, 2);
        Assert.Equal(2000, Row(OeeLossCostCategory.Starved).EstimatedLossAmount!.Value, 2);

        Assert.Equal(18 * M, Row(OeeLossCostCategory.SpeedLoss).DurationMs);
        Assert.Equal(72, Row(OeeLossCostCategory.SpeedLoss).EstimatedLostUnits, 2);
        Assert.Equal(1440, Row(OeeLossCostCategory.SpeedLoss).EstimatedLossAmount!.Value, 2);

        Assert.Equal(15 * M, Row(OeeLossCostCategory.Changeover).DurationMs);
        Assert.Equal(60, Row(OeeLossCostCategory.Changeover).EstimatedLostUnits, 2);
        Assert.Equal(1200, Row(OeeLossCostCategory.Changeover).EstimatedLossAmount!.Value, 2);

        var quality = Row(OeeLossCostCategory.Quality);
        Assert.Equal(0, quality.DurationMs);
        Assert.Equal(35, quality.EstimatedLostUnits, 2);
        Assert.Equal(700, quality.EstimatedLossAmount!.Value, 2);
        Assert.True(quality.IsQuality);

        Assert.Equal(90 * M, report.Summary.DurationMs);
        Assert.Equal(90, report.Summary.Minutes, 2);
        Assert.Equal(395, report.Summary.EstimatedLostUnits, 2);
        Assert.Equal(7900, report.Summary.EstimatedLossAmount!.Value, 2);
        Assert.Equal(0, report.Summary.UncostedUnits, 2);
        Assert.Equal(2560 + 2000 + 1440 + 1200, report.Summary.DowntimeLossAmount!.Value + report.Summary.SpeedLossAmount!.Value, 2);
        Assert.Equal(700, report.Summary.QualityLossAmount!.Value, 2);
        // 台账必须自洽：合计 = 各行之和，不重不漏。
        Assert.Equal(report.Summary.DurationMs, report.Rows.Sum(r => r.DurationMs));
        Assert.Equal(report.Summary.EstimatedLostUnits, report.Rows.Sum(r => r.EstimatedLostUnits), 2);
        Assert.Equal(report.Summary.EstimatedLossAmount!.Value, report.Rows.Sum(r => r.EstimatedLossAmount ?? 0), 2);
        Assert.Empty(report.Gaps);
    }

    [Fact]
    public void OverlapPlannedAndMicroStopAreNotDoubleCounted()
    {
        var from = T0;
        var to = T0 + 4 * H;
        // 重叠：Fault [0,40m) 与 Starved [20m,60m) 归一为 60min，只计一次。
        // 计划停机 30min 不计损失；20s 故障按微停只归入 MicroStop 一类。
        var intervals = new[]
        {
            Down(from, from + 40 * M, OeeStateKind.Fault, "设备故障", 1),
            Down(from + 20 * M, from + 60 * M, OeeStateKind.Stopped, "等待上料", 2),
            Down(from + 60 * M, from + 90 * M, OeeStateKind.PlannedDown, "计划保养", null, planned: true),
            Down(from + 2 * H, from + 2 * H + 20_000, OeeStateKind.Fault, "设备故障", 3),
            Run(from + 90 * M, from + 2 * H),
            Run(from + 2 * H + 20_000, to)
        };
        // 运行时长 = 4h − 重叠停机 60min − 计划停机 30min − 微停 20s = 8980s；理想节拍 1s、产量 8980 件 → 无速度损失干扰。
        var th = new OeeThresholds { MicroStopMaxSec = 60 };
        var loss = Analyze(from, to, [Line(1, "L1", intervals, [Ct(from, to, good: 8980, reject: 0, scrap: 0, ideal: 1)], 1)], th);
        var report = OeeLossCostMath.Build(loss, MarginConfig(20m));

        // 停机损失时间 = 60min + 20s 微停（计划停机不计）；不再出现第二条 20min 重叠损失。
        Assert.Equal(60 * M + 20_000, report.Summary.DurationMs);
        Assert.DoesNotContain(report.Rows, r => r.Category == OeeLossCostCategory.Other);
        var fault = report.Rows.Single(r => r.Category == OeeLossCostCategory.Fault);
        var starved = report.Rows.Single(r => r.Category == OeeLossCostCategory.Starved);
        // 重叠的 [0,40m) 与 [20m,60m) 归一后只留 60min：重叠段归先登记的故障（40min），剩余 20min 归等待上料。
        Assert.Equal(40 * M, fault.DurationMs);
        Assert.Equal(20 * M, starved.DurationMs);
        Assert.Equal(60 * M, fault.DurationMs + starved.DurationMs);
        Assert.Equal(2400, fault.EstimatedLostUnits, 2);
        Assert.Equal(1200, starved.EstimatedLostUnits, 2);
        var micro = report.Rows.Single(r => r.Category == OeeLossCostCategory.MicroStop);
        Assert.Equal(20_000, micro.DurationMs);
        Assert.Equal(1, micro.Count);
        Assert.Equal(report.Summary.EstimatedLostUnits, report.Rows.Sum(r => r.EstimatedLostUnits), 2);
        Assert.Equal(report.Summary.EstimatedLossAmount!.Value, report.Rows.Sum(r => r.EstimatedLossAmount ?? 0), 2);
        // 质量损失未与停机/速度损失产量混算：总产量 8980 件中 0 不良，且无速度损失行。
        Assert.Equal(0, report.Summary.QualityLostUnits, 2);
    }

    [Fact]
    public void AttributionRulesReassignCategoryWithoutChangingTotals()
    {
        var from = T0;
        var to = T0 + H;
        var intervals = new[]
        {
            Down(from, from + 30 * M, OeeStateKind.Fault, "设备故障", 1, reasonId: 7, code: "F1"),
            Run(from + 30 * M, to)
        };
        var loss = Analyze(from, to, [Line(1, "L1", intervals, [Ct(from, to, good: 120, ideal: 15)], 15)]);
        var auto = OeeLossCostMath.Build(loss, MarginConfig());
        Assert.Equal(OeeLossCostCategory.Fault, auto.Rows.Single().Category);
        Assert.Equal("auto", auto.Rows.Single().Attribution);

        // 规则：代码 F1 归入换型时间；金额与总产量不变，只改变类别归属。
        var cfg = MarginConfig() with { AttributionRules = [new OeeLossAttributionRule("F1", null, OeeLossCostCategory.Changeover, "现场约定")] };
        var rule = OeeLossCostMath.Build(loss, cfg);
        var row = rule.Rows.Single();
        Assert.Equal(OeeLossCostCategory.Changeover, row.Category);
        Assert.Equal("rule", row.Attribution);
        Assert.Equal(auto.Summary.EstimatedLossAmount, rule.Summary.EstimatedLossAmount);
        Assert.Equal(auto.Summary.EstimatedLostUnits, rule.Summary.EstimatedLostUnits);
        Assert.Equal(auto.Summary.DurationMs, rule.Summary.DurationMs);
        Assert.Equal(OeeLossCostCategory.Changeover, rule.Reasons.Single().Category);
    }

    [Fact]
    public void MissingCostConfigYieldsNullAmountAndExplicitGap()
    {
        var from = T0;
        var to = T0 + H;
        var intervals = new[] { Down(from, from + 30 * M, OeeStateKind.Fault, "设备故障", 1), Run(from + 30 * M, to) };
        var loss = Analyze(from, to, [Line(1, "L1", intervals, [Ct(from, to, good: 120, reject: 2, ideal: 15)], 15)]);

        var noCost = OeeLossCostMath.Build(loss, OeeLossCostConfig.Empty);
        Assert.Null(noCost.Summary.EstimatedLossAmount);
        Assert.Null(noCost.Rows.Single(r => r.Category == OeeLossCostCategory.Fault).EstimatedLossAmount);
        Assert.Null(noCost.Rows.Single(r => r.Category == OeeLossCostCategory.Quality).EstimatedLossAmount);
        Assert.True(noCost.Summary.UncostedUnits > 0);
        Assert.Contains(noCost.Gaps, g => g.Code == "missing_contribution_margin" && g.LineId == 1);

        var priced = OeeLossCostMath.Build(loss, MarginConfig(20m));
        Assert.NotNull(priced.Summary.EstimatedLossAmount);
        Assert.Equal(0, priced.Summary.UncostedUnits, 2);
    }

    [Fact]
    public void QualityLossUsesScrapCostAndFallsBackToMarginForReject()
    {
        var from = T0;
        var to = T0 + H;
        var intervals = new[] { Run(from, to) };
        var loss = Analyze(from, to, [Line(1, "L1", intervals, [Ct(from, to, good: 200, reject: 20, scrap: 10, ideal: 15)], 15)]);
        // 单位贡献利润 20，报废成本 5，不配不良损失单价 → 不良按 20 回退；报废按 5。
        var cfg = new OeeLossCostConfig("CNY", DefaultUnitContributionMargin: 20m, DefaultUnitScrapCost: 5m);
        var report = OeeLossCostMath.Build(loss, cfg);
        var quality = report.Rows.Single(r => r.Category == OeeLossCostCategory.Quality);
        Assert.Equal(30, quality.EstimatedLostUnits, 2);
        Assert.Equal(20 * 20 + 10 * 5, quality.EstimatedLossAmount!.Value, 2);
        Assert.Contains(report.Gaps, g => g.Code == "reject_cost_fallback_to_margin");
        Assert.DoesNotContain(report.Gaps, g => g.Code == "scrap_cost_fallback_to_margin");
    }

    [Fact]
    public void LineAndProductRatesOverrideDefaults()
    {
        var cfg = new OeeLossCostConfig("CNY", DefaultUnitContributionMargin: 10m,
            Rates:
            [
                new OeeLossCostRateRule(LineId: 1, ProductId: null, UnitContributionMargin: 15m, UnitScrapCost: null, UnitRejectCost: null),
                new OeeLossCostRateRule(LineId: 1, ProductId: 9, UnitContributionMargin: 30m, UnitScrapCost: null, UnitRejectCost: null),
                new OeeLossCostRateRule(LineId: null, ProductId: 9, UnitContributionMargin: 25m, UnitScrapCost: null, UnitRejectCost: null)
            ]);
        var specific = OeeLossCostMath.ResolveRates(cfg, 1, 9);
        Assert.Equal(30m, specific.UnitContributionMargin);
        Assert.Equal("line-product", specific.Source);
        Assert.Equal(30m, specific.UnitScrapCost); // 未配报废成本 → 回退单位贡献利润
        Assert.True(specific.ScrapCostFallbackToMargin);

        var line = OeeLossCostMath.ResolveRates(cfg, 1, null);
        Assert.Equal(15m, line.UnitContributionMargin);
        Assert.Equal("line", line.Source);

        var productOnly = OeeLossCostMath.ResolveRates(cfg, 2, 9);
        Assert.Equal(25m, productOnly.UnitContributionMargin);
        Assert.Equal("product", productOnly.Source);

        var fallback = OeeLossCostMath.ResolveRates(cfg, 2, null);
        Assert.Equal(10m, fallback.UnitContributionMargin);
        Assert.Equal("default", fallback.Source);

        var validation = OeeLossCostMath.ValidateConfig(new OeeLossCostConfig("人民币", -1m, -2m,
            Rates: [new OeeLossCostRateRule(null, null, null, null, null)], AttributionRules: [new OeeLossAttributionRule(null, null, OeeLossCostCategory.Fault)]));
        Assert.Contains(validation, v => v.Code == "currency_invalid");
        Assert.Contains(validation, v => v.Code == "margin_negative");
        Assert.Contains(validation, v => v.Code == "scrap_cost_negative");
        Assert.Contains(validation, v => v.Code == "rate_scope_missing");
        Assert.Contains(validation, v => v.Code == "rate_value_missing");
        Assert.Contains(validation, v => v.Code == "rule_match_missing");
    }

    private static OeeLossCostSummary Summary(double? amount, double units, double oee = 0.6) =>
        new("CNY", 3_600_000, 60, units, amount, 0, 0, 0, amount, 0, 0, 4 * 3_600_000, oee);

    [Fact]
    public void ProjectEvaluationComputesDailySavingPaybackAndMostValuable()
    {
        // 基准期 30 天损失 30,000 元（1000/天）；改善后 20 天损失 10,000 元（500/天）→ 日均节省 500，年化 182,500。
        var project = new OeeImprovementProject(1, "压装机改造", OeeImprovementProjectTypes.Retrofit, 1, "L1", null, null, "更换伺服压头",
            T0 - 50 * D, T0 - 20 * D, T0 - 20 * D, T0, 10_000m, OeeImprovementProjectStatuses.Completed, T0 - 20 * D, T0 - 60 * D, "admin", T0, "admin");
        var eval = OeeLossCostMath.Evaluate(project, Summary(30_000, 3000, 0.55), Summary(10_000, 1000, 0.70));
        Assert.Equal(1000, eval.BaselinePerDay!.Value, 2);
        Assert.Equal(500, eval.AfterPerDay!.Value, 2);
        Assert.Equal(500, eval.DailySaving!.Value, 2);
        Assert.Equal(182_500, eval.AnnualizedSaving!.Value, 2);
        Assert.Equal(172_500, eval.NetAnnualBenefit!.Value, 2);
        Assert.Equal(10_000 / (500 * 365.0 / 12.0), eval.PaybackMonths!.Value, 2);
        Assert.Equal("saving", eval.Verdict);
        Assert.True(eval.Realized);
        Assert.Equal("actual-loss-cost-difference-estimated", eval.Basis);
        Assert.Empty(eval.DataGaps);
        Assert.Equal(0.15, eval.OeeDelta!.Value, 6);

        var worse = OeeLossCostMath.Evaluate(project with { Id = 2, Name = "较差项目" }, Summary(10_000, 1000), Summary(30_000, 3000));
        Assert.Equal("worse", worse.Verdict);
        var insufficient = OeeLossCostMath.Evaluate(project with { Id = 3, Name = "缺配置" }, Summary(null, 3000), Summary(10_000, 1000));
        Assert.Equal("insufficient-data", insufficient.Verdict);
        Assert.Contains("baseline_amount_unavailable", insufficient.DataGaps);

        var best = OeeLossCostMath.PickMostValuable([worse, insufficient, eval with { ProjectId = 4, AnnualizedSaving = 250_000 }]);
        Assert.Equal(4, best!.ProjectId);
        Assert.Null(OeeLossCostMath.PickMostValuable([worse, insufficient]));
    }

    private static OeeCapacityBucket Bucket(int lineId, long ts, double good, double runMs = H, bool hasRun = true) =>
        new(lineId, ts, good, runMs, hasRun);

    [Fact]
    public void RepairRecoveryDetectsSustainedRecoveryAndUnrecoveredCase()
    {
        var faultStart = T0 + 24 * H;
        var repairEnd = faultStart + 2 * H;
        var buckets = new List<OeeCapacityBucket>();
        for (var i = 0; i < 24; i++) buckets.Add(Bucket(1, T0 + i * H, 100)); // 基准 100 件/运行小时
        // 修复后 4 小时：60%、90%、100%、100% → 从第 3 个小时起持续 ≥95%。
        buckets.Add(Bucket(1, repairEnd, 60));
        buckets.Add(Bucket(1, repairEnd + H, 90));
        buckets.Add(Bucket(1, repairEnd + 2 * H, 100));
        buckets.Add(Bucket(1, repairEnd + 3 * H, 100));

        var anchor = new OeeRepairAnchor(11, 1, "L1", null, null, "设备故障", faultStart, repairEnd);
        var rows = OeeRepairRecoveryMath.Analyze([anchor], buckets);
        var row = Assert.Single(rows);
        Assert.Equal("run-hour", row.Basis);
        Assert.Equal(100, row.BaselineUnitsPerHour!.Value, 2);
        Assert.Equal(60, row.FirstHourUnitsPerHour!.Value, 2);
        Assert.Equal(60, row.FirstHourRecoveryPercent!.Value, 2);
        Assert.Equal(87.5, row.AvgRecoveryPercent!.Value, 2);
        Assert.Equal("recovered", row.Status);
        Assert.True(row.Sustained);
        Assert.Equal(3 * H, row.TimeToRecoverMs!.Value); // 从 repairEnd 到第 3 个桶结束
        Assert.Equal(4, row.Buckets.Count);

        // 修复后持续低于 95%：未恢复。
        var bad = new List<OeeCapacityBucket>();
        for (var i = 0; i < 24; i++) bad.Add(Bucket(1, T0 + i * H, 100));
        bad.Add(Bucket(1, repairEnd, 50));
        bad.Add(Bucket(1, repairEnd + H, 80));
        var row2 = Assert.Single(OeeRepairRecoveryMath.Analyze([anchor], bad));
        Assert.Equal("not-recovered", row2.Status);
        Assert.Null(row2.TimeToRecoverMs);
        Assert.False(row2.Sustained);

        // 没有基准数据：数据不足。
        var row3 = Assert.Single(OeeRepairRecoveryMath.Analyze([anchor], [Bucket(1, repairEnd, 50)]));
        Assert.Equal("insufficient-data", row3.Status);
        Assert.Null(row3.BaselineUnitsPerHour);

        // 无运行时长的报工数据降级为件/小时口径（clock-hour）。
        var clock = new List<OeeCapacityBucket>();
        for (var i = 0; i < 24; i++) clock.Add(Bucket(1, T0 + i * H, 80, 0, false));
        clock.Add(Bucket(1, repairEnd, 80, 0, false));
        var row4 = Assert.Single(OeeRepairRecoveryMath.Analyze([anchor], clock));
        Assert.Equal("clock-hour", row4.Basis);
        Assert.Equal(80, row4.BaselineUnitsPerHour!.Value, 2);
        Assert.Equal(100, row4.FirstHourRecoveryPercent!.Value, 2);
        Assert.Equal("recovered", row4.Status);
    }

    [Fact]
    public void StorePersistsConfigAndProjectsWithOptimisticRevision()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scada-oee-cost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "oee-loss-cost.json");
            var store = new OeeLossCostStore(path);
            Assert.Equal(1, store.GetConfig().Revision);
            var saved = store.SaveConfig(new OeeLossCostConfig("cny", 20m, null, null, null, null, 0), "admin", 1000);
            Assert.Equal(2, saved.Revision);
            Assert.Equal("CNY", saved.Currency);
            Assert.Equal("admin", saved.UpdatedBy);
            Assert.Throws<OeeLossCostRevisionException>(() => store.SaveConfig(new OeeLossCostConfig("CNY", 30m, null, null, null, null, 1), "admin", 2000));

            // 新实例从磁盘读取并热加载。
            var store2 = new OeeLossCostStore(path);
            Assert.Equal(20m, store2.GetConfig().DefaultUnitContributionMargin);
            Assert.Equal(2, store2.GetConfig().Revision);

            var draft = new OeeImprovementProject(0, "改造A", OeeImprovementProjectTypes.Retrofit, 1, "L1", null, null, "d",
                T0, T0 + D, T0 + D, T0 + 2 * D, 1000m, OeeImprovementProjectStatuses.Completed, T0 + 2 * D, 0, "", 0, "");
            var created = store2.CreateProject(draft, "admin", 3000);
            Assert.Equal(1, created.Id);
            var updated = store2.UpdateProject(created.Id, created with { Name = "改造A-更新" }, "op", 4000);
            Assert.Equal("改造A-更新", updated!.Name);
            Assert.Equal("op", updated.UpdatedBy);
            Assert.Equal(created.CreatedTs, updated.CreatedTs);
            var store3 = new OeeLossCostStore(path);
            Assert.Equal("改造A-更新", Assert.Single(store3.GetProjects()).Name);
            Assert.True(store3.DeleteProject(1));
            Assert.Empty(store3.GetProjects());
            Assert.Equal(2, store3.CreateProject(draft, "admin", 5000).Id);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void MonthlyReportMarkdownContainsLossTableProjectsRecoveryAndRecommendations()
    {
        var summary = new OeeLossCostSummary("CNY", 90 * M, 90, 395, 7900, 0, 35, 700, 5760, 1440, 20, 480 * M, 0.56);
        var rows = new List<OeeLossCostRow>
        {
            new(1, OeeLossCostCategory.Fault, 32 * M, 32, 128, 2560, 0, 32.41, 32.41, 1, "auto", false, ["downtime"]),
            new(2, OeeLossCostCategory.Quality, 0, 0, 35, 700, 0, 8.86, 8.86, 0, "auto", true, ["quality"])
        };
        var project = new OeeImprovementProject(1, "压装机改造", OeeImprovementProjectTypes.Retrofit, 1, "L1", null, null, "",
            T0 - 40 * D, T0 - 10 * D, T0 - 10 * D, T0, 10_000m, OeeImprovementProjectStatuses.Completed, T0 - 10 * D, 0, "admin", 0, "admin");
        var eval = OeeLossCostMath.Evaluate(project, Summary(30_000, 3000, 0.55), Summary(15_000, 1500, 0.65));
        var recovery = new OeeRepairRecoveryRow(5, 1, "L1", null, "压装机", "设备故障", T0, T0 + 2 * H, 120, 100, 60, 90,
            60, 90, 3 * H, "recovered", "run-hour", true, []);
        var record = new OeeImprovementReportRecord("2026-02", T0, T0 + 28 * D, T0 + 29 * D, "CNY", [1], summary, rows,
            [new(1, OeeLossCostCategory.Fault, "id:1", 1, "F1", "设备故障", 32 * M, 32, 128, 2560, 0, 32.41, 32.41, 1, "auto")],
            [new(1, null, "压装机", [1], ["L1"], 32 * M, 32, 128, 2560, 0, OeeLossCostCategory.Fault, 32 * M, 100, 32.41)],
            [eval], eval, [recovery], [], [], "");
        record = record with { Recommendations = OeeImprovementReportWriter.Recommendations(
            new OeeLossCostReport(T0, T0 + 28 * D, T0 + 29 * D, "CNY", summary, rows, record.TopReasons, record.TopDevices, [], []),
            [eval], eval, [recovery]) };
        var md = OeeImprovementReportWriter.BuildMarkdown(record, TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(8), "test", "test"));
        Assert.Contains("# 设备改善报告 · 2026-02", md);
        Assert.Contains("| 设备故障 | 32 分钟 | 128 件 | ¥2,560.00 | 32.41% |", md);
        Assert.Contains("| **合计** | **90 分钟** | **395 件** | **¥7,900.00** | 100% |", md);
        Assert.Contains("压装机改造", md);
        Assert.Contains("维修后产能恢复", md);
        Assert.Contains("改善建议", md);
        Assert.Contains("设备故障", record.Recommendations[0].Title);
        Assert.True(record.Recommendations.Count >= 3);
    }
}