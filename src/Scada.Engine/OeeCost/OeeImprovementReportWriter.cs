using System.Globalization;
using System.Text;

namespace Scada.Engine.OeeCost;

// 月度设备改善报告的改善建议生成与 Markdown 渲染（中文，面向管理层阅读）。
public static class OeeImprovementReportWriter
{
    public static string CategoryLabel(OeeLossCostCategory category) => category switch
    {
        OeeLossCostCategory.Fault => "设备故障",
        OeeLossCostCategory.Starved => "等待上料",
        OeeLossCostCategory.Blocked => "等待下料/堵料",
        OeeLossCostCategory.Changeover => "换型时间",
        OeeLossCostCategory.Waiting => "等待/待机",
        OeeLossCostCategory.MicroStop => "微停",
        OeeLossCostCategory.SpeedLoss => "节拍劣化",
        OeeLossCostCategory.Quality => "质量不良",
        _ => "其他"
    };

    public static string ReasonLabel(OeeLossCostReasonRow row) =>
        !string.IsNullOrWhiteSpace(row.ReasonName) ? row.ReasonName!
        : row.Category == OeeLossCostCategory.SpeedLoss ? "节拍劣化"
        : row.Category == OeeLossCostCategory.Quality ? "质量不良"
        : CategoryLabel(row.Category);

    public static string Money(double? amount, string currency)
    {
        if (amount is null) return "—";
        var symbol = string.Equals(currency, "CNY", StringComparison.OrdinalIgnoreCase) ? "¥" : currency + " ";
        return symbol + amount.Value.ToString("N2", CultureInfo.InvariantCulture);
    }

    public static string Minutes(long ms) => (ms / 60000.0).ToString("0.#", CultureInfo.InvariantCulture) + " 分钟";

    public static string Units(double units) => units.ToString("0.##", CultureInfo.InvariantCulture) + " 件";

    public static IReadOnlyList<OeeImprovementRecommendation> Recommendations(OeeLossCostReport report,
        IReadOnlyList<OeeImprovementEvaluation> evaluations, OeeImprovementEvaluation? mostValuable,
        IReadOnlyList<OeeRepairRecoveryRow> recoveries)
    {
        var list = new List<OeeImprovementRecommendation>();
        var s = report.Summary;
        var top = report.Rows.FirstOrDefault(r => r.EstimatedLostUnits > 0 || r.EstimatedLossAmount > 0);
        if (top is not null)
        {
            list.Add(new("top-category", "high", top.Category, null, null, top.EstimatedLossAmount,
                $"聚焦最大损失类别：{CategoryLabel(top.Category)}",
                $"本期「{CategoryLabel(top.Category)}」造成损失时间 {Minutes(top.DurationMs)}、损失产量约 {Units(top.EstimatedLostUnits)}，" +
                $"估算损失 {Money(top.EstimatedLossAmount, s.Currency)}，占估算损失金额的 {top.PercentOfAmount.ToString("0.##", CultureInfo.InvariantCulture)}%。建议列为下月首要改善方向。"));
        }

        var topDevice = report.Devices.FirstOrDefault();
        if (topDevice is not null && topDevice.DurationMs > 0)
        {
            list.Add(new("top-device", "high", topDevice.TopCategory, topDevice.DeviceId, null, topDevice.EstimatedLossAmount,
                $"本月主要停机设备：{topDevice.DeviceName}",
                $"该设备累计停机/速度损失 {Minutes(topDevice.DurationMs)}（占全部损失时间 {topDevice.PercentOfDuration.ToString("0.##", CultureInfo.InvariantCulture)}%），" +
                $"估算损失 {Money(topDevice.EstimatedLossAmount, s.Currency)}；建议优先安排点检、备件储备与预防性维护。"));
        }

        var topReason = report.Reasons.FirstOrDefault(r => r.Category != OeeLossCostCategory.Quality && r.Category != OeeLossCostCategory.SpeedLoss);
        if (topReason is not null && !string.IsNullOrWhiteSpace(topReason.ReasonName))
        {
            list.Add(new("top-reason", "medium", topReason.Category, null, topReason.ReasonId, topReason.EstimatedLossAmount,
                $"重点消除高频损失原因：{topReason.ReasonName}",
                $"原因「{topReason.ReasonName}」累计 {Minutes(topReason.DurationMs)}、约 {Units(topReason.EstimatedLostUnits)}，估算损失 {Money(topReason.EstimatedLossAmount, s.Currency)}；" +
                "建议结合停机事件追溯与现场复核制定针对性措施。"));
        }

        var quality = report.Rows.FirstOrDefault(r => r.Category == OeeLossCostCategory.Quality);
        if (quality is not null && quality.EstimatedLostUnits > 0)
        {
            list.Add(new("quality-loss", "medium", OeeLossCostCategory.Quality, null, null, quality.EstimatedLossAmount,
                "降低质量不良损失",
                $"本期质量不良 {Units(quality.EstimatedLostUnits)}（不良/报废），估算损失 {Money(quality.EstimatedLossAmount, s.Currency)}；建议核查来料、工艺参数与检验环节。"));
        }

        if (mostValuable is not null)
        {
            var paybackText = mostValuable.PaybackMonths is double pm
                ? "，投资回收期约 " + pm.ToString("0.#", CultureInfo.InvariantCulture) + " 个月。"
                : "。";
            list.Add(new("best-project", "medium", null, mostValuable.DeviceId, null, mostValuable.AnnualizedSaving,
                $"推广高回报改善项目：{mostValuable.Name}",
                $"基准期日均损失 {Money(mostValuable.BaselinePerDay, mostValuable.Currency)} → 改善后日均损失 {Money(mostValuable.AfterPerDay, mostValuable.Currency)}，" +
                $"日均节省 {Money(mostValuable.DailySaving, mostValuable.Currency)}，年化估算节省 {Money(mostValuable.AnnualizedSaving, mostValuable.Currency)}" +
                paybackText));
        }

        var notRecovered = recoveries.Where(r => r.Status == "not-recovered").ToList();
        if (notRecovered.Count > 0)
        {
            list.Add(new("repair-recovery", "high", null, null, null, null,
                $"{notRecovered.Count} 次维修后产能未恢复",
                $"本期有 {notRecovered.Count} 次故障维修结束后，产能未能在观察窗内持续恢复到基准的 95%；建议复盘维修质量、备件更换与开机调试流程。"));
        }

        if (report.Gaps.Count > 0)
        {
            list.Add(new("cost-gaps", "info", null, null, null, null,
                "补齐损失金额核算配置",
                $"存在 {report.Gaps.Count} 条成本口径缺口（未配置单位贡献利润/报废成本等），未定价产量 {Units(s.UncostedUnits)}；缺失部分未计入估算损失金额，避免误读为实际为零。"));
        }

        _ = evaluations;
        return list;
    }

    public static string BuildMarkdown(OeeImprovementReportRecord record, TimeZoneInfo zone)
    {
        var sb = new StringBuilder();
        var s = record.Summary;
        string Time(long ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string Day(long ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        sb.AppendLine($"# 设备改善报告 · {record.Month}");
        sb.AppendLine();
        sb.AppendLine($"- 统计区间：{Time(record.From)} ~ {Time(record.To)}");
        sb.AppendLine($"- 生成时间：{Time(record.GeneratedTs)}");
        sb.AppendLine($"- 覆盖产线：{record.LineIds.Count} 条");
        sb.AppendLine($"- 估算损失金额合计：{Money(s.EstimatedLossAmount, record.Currency)}" +
                      (s.UncostedUnits > 0 ? $"（另有 {Units(s.UncostedUnits)} 未定价，未计入金额）" : ""));
        sb.AppendLine($"- 损失时间合计：{Minutes(s.DurationMs)}；损失产量合计：{Units(s.EstimatedLostUnits)}" +
                      (s.Oee is double oee ? $"；OEE：{(oee * 100).ToString("0.##", CultureInfo.InvariantCulture)}%" : ""));
        sb.AppendLine();

        sb.AppendLine("## 一、损失概览（按损失原因）");
        sb.AppendLine();
        sb.AppendLine("| 损失原因 | 损失时间 | 损失产量 | 估算损失金额 | 金额占比 |");
        sb.AppendLine("|---|---:|---:|---:|---:|");
        foreach (var row in record.Rows)
        {
            sb.AppendLine($"| {CategoryLabel(row.Category)} | {(row.IsQuality ? "—" : Minutes(row.DurationMs))} | {Units(row.EstimatedLostUnits)} | " +
                          $"{Money(row.EstimatedLossAmount, record.Currency)} | {row.PercentOfAmount.ToString("0.##", CultureInfo.InvariantCulture)}% |");
        }
        sb.AppendLine($"| **合计** | **{Minutes(s.DurationMs)}** | **{Units(s.EstimatedLostUnits)}** | **{Money(s.EstimatedLossAmount, record.Currency)}** | 100% |");
        sb.AppendLine();
        sb.AppendLine($"- 停机损失：{Money(s.DowntimeLossAmount, record.Currency)}；速度损失（节拍劣化）：{Money(s.SpeedLossAmount, record.Currency)}；质量不良：{UnitlessQuality(s)}，{Money(s.QualityLossAmount, record.Currency)}。");
        sb.AppendLine("- 口径说明：停机损失来自已归一化的停机事件（不重复计时、不含计划停机）；速度损失仅来自运行时间内超出理想节拍的等效损失；质量损失仅计不良/报废产量，与停机/速度损失产量互斥。");
        sb.AppendLine();

        sb.AppendLine("## 二、主要损失原因 Top 10");
        sb.AppendLine();
        if (record.TopReasons.Count == 0) sb.AppendLine("本期无可分析的损失。");
        else
        {
            sb.AppendLine("| # | 损失原因 | 类别 | 损失时间 | 损失产量 | 估算损失金额 | 金额占比 |");
            sb.AppendLine("|---:|---|---|---:|---:|---:|---:|");
            foreach (var r in record.TopReasons.Take(10))
                sb.AppendLine($"| {r.Rank} | {ReasonLabel(r)} | {CategoryLabel(r.Category)} | {Minutes(r.DurationMs)} | {Units(r.EstimatedLostUnits)} | {Money(r.EstimatedLossAmount, record.Currency)} | {r.PercentOfAmount.ToString("0.##", CultureInfo.InvariantCulture)}% |");
        }
        sb.AppendLine();

        sb.AppendLine("## 三、本月主要停机设备 Top 5");
        sb.AppendLine();
        if (record.TopDevices.Count == 0) sb.AppendLine("本期无设备停机损失。");
        else
        {
            sb.AppendLine("| # | 设备 | 停机/速度损失时间 | 主要类别 | 损失产量 | 估算损失金额 |");
            sb.AppendLine("|---:|---|---:|---|---:|---:|");
            foreach (var d in record.TopDevices.Take(5))
                sb.AppendLine($"| {d.Rank} | {d.DeviceName} | {Minutes(d.DurationMs)} | {(d.TopCategory is OeeLossCostCategory c ? CategoryLabel(c) : "—")} | {Units(d.EstimatedLostUnits)} | {Money(d.EstimatedLossAmount, record.Currency)} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 四、最有价值的改善项目");
        sb.AppendLine();
        if (record.MostValuableProject is null) sb.AppendLine("本期暂无收益可计算的改善项目。");
        else
        {
            var p = record.MostValuableProject;
            sb.AppendLine($"**{p.Name}**（{TypeLabel(p.Type)}，产线 {p.LineName ?? p.LineId.ToString(CultureInfo.InvariantCulture)}）");
            sb.AppendLine();
            sb.AppendLine($"- 基准期 {Day(p.BaselineFrom)} ~ {Day(p.BaselineTo)}：日均损失 {Money(p.BaselinePerDay, p.Currency)}");
            sb.AppendLine($"- 改善后 {Day(p.AfterFrom)} ~ {Day(p.AfterTo)}：日均损失 {Money(p.AfterPerDay, p.Currency)}");
            sb.AppendLine($"- 日均节省 {Money(p.DailySaving, p.Currency)}，年化估算节省 {Money(p.AnnualizedSaving, p.Currency)}，投资 {Money((double)p.InvestmentAmount, p.Currency)}，回收期 {(p.PaybackMonths is double pm ? pm.ToString("0.#", CultureInfo.InvariantCulture) + " 个月" : "—")}");
            sb.AppendLine("- 口径：按基准期与改善后期间的实际损失金额日均差值年化，属于损失成本口径的估算收益，不等同于财务审计利润。");
        }
        sb.AppendLine();

        sb.AppendLine("## 五、改善/改造项目收益对比");
        sb.AppendLine();
        if (record.Projects.Count == 0) sb.AppendLine("本月无已登记的改善项目。");
        else
        {
            sb.AppendLine("| 项目 | 类型 | 产线 | 基准期日均损失 | 改善后日均损失 | 日均节省 | 年化估算节省 | 投资 | 回收期(月) | 结论 |");
            sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---|");
            foreach (var p in record.Projects)
                sb.AppendLine($"| {p.Name} | {TypeLabel(p.Type)} | {p.LineName ?? p.LineId.ToString(CultureInfo.InvariantCulture)} | {Money(p.BaselinePerDay, p.Currency)} | {Money(p.AfterPerDay, p.Currency)} | {Money(p.DailySaving, p.Currency)} | {Money(p.AnnualizedSaving, p.Currency)} | {Money((double)p.InvestmentAmount, p.Currency)} | {(p.PaybackMonths is double pm ? pm.ToString("0.#", CultureInfo.InvariantCulture) : "—")} | {VerdictLabel(p.Verdict)} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 六、维修后产能恢复");
        sb.AppendLine();
        if (record.RepairRecoveries.Count == 0) sb.AppendLine("本期无已结束的故障维修记录。");
        else
        {
            sb.AppendLine("| 修复结束 | 设备/产线 | 故障原因 | 修复耗时 | 修前基准产能(件/时) | 首小时产能 | 首小时恢复率 | 恢复用时 | 状态 |");
            sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---|");
            foreach (var r in record.RepairRecoveries)
            {
                var pct = r.FirstHourRecoveryPercent is double fp ? fp.ToString("0.##", CultureInfo.InvariantCulture) + "%" : "—";
                var rec = r.TimeToRecoverMs is long tm ? Minutes(tm) : "—";
                sb.AppendLine($"| {Time(r.RepairEndTs)} | {r.DeviceName ?? r.LineName} | {r.ReasonName ?? "—"} | {r.RepairMinutes.ToString("0.#", CultureInfo.InvariantCulture)} 分钟 | {(r.BaselineUnitsPerHour is double b ? b.ToString("0.##", CultureInfo.InvariantCulture) : "—")} | {(r.FirstHourUnitsPerHour is double f ? f.ToString("0.##", CultureInfo.InvariantCulture) : "—")} | {pct} | {rec} | {RecoveryStatusLabel(r.Status)} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 七、改善建议");
        sb.AppendLine();
        if (record.Recommendations.Count == 0) sb.AppendLine("暂无改善建议。");
        else
        {
            var i = 1;
            foreach (var rec in record.Recommendations)
            {
                sb.AppendLine($"{i++}. **{rec.Title}** — {rec.Detail}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 八、数据口径与缺口");
        sb.AppendLine();
        if (record.Gaps.Count == 0) sb.AppendLine("- 成本口径完整：所有损失产量均已按配置的单位贡献利润/报废成本估算金额。");
        else
        {
            foreach (var g in record.Gaps.GroupBy(g => g.Code))
            {
                var lines = string.Join("、", g.Select(x => x.LineName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
                sb.AppendLine($"- {GapLabel(g.Key)}{(string.IsNullOrWhiteSpace(lines) ? "" : "：" + lines)}");
            }
        }
        sb.AppendLine("- 金额为损失成本口径的估算值，用于管理决策与改善排序；涉及财务口径的收益确认请与财务部门复核。");
        return sb.ToString();
    }

    private static string UnitlessQuality(OeeLossCostSummary s) => Units(s.QualityLostUnits);

    private static string TypeLabel(string type) => type switch
    {
        OeeImprovementProjectTypes.Retrofit => "设备改造",
        OeeImprovementProjectTypes.Process => "工艺改善",
        OeeImprovementProjectTypes.Maintenance => "维修改善",
        _ => "其他"
    };

    private static string VerdictLabel(string verdict) => verdict switch
    {
        "saving" => "节省",
        "worse" => "恶化",
        "no-change" => "持平",
        "insufficient-data" => "数据不足",
        _ => verdict
    };

    private static string RecoveryStatusLabel(string status) => status switch
    {
        "recovered" => "已恢复",
        "not-recovered" => "未恢复",
        "insufficient-data" => "数据不足",
        _ => status
    };

    private static string GapLabel(string code) => code switch
    {
        "missing_contribution_margin" => "未配置单位贡献利润，相关损失未计入金额",
        "scrap_cost_fallback_to_margin" => "未配置报废成本，报废损失按单位贡献利润估算",
        "reject_cost_fallback_to_margin" => "未配置不良损失单价，不良损失按单位贡献利润估算",
        "missing_ideal_cycle" => "未配置标准节拍，无法折算损失产量",
        _ => code
    };
}