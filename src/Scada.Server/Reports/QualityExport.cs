using System.Globalization;
using Scada.Core.Entities;
using Scada.Server.Endpoints;
using Scada.Server.Localization;
using Scada.Server.Quality.Dtos;

namespace Scada.Server.Reports;

public static class QualityExport
{
    public const int MaxRecords = 10000;

    public static List<OeeExport.Section> Sections(
        QualitySummaryView summary,
        IReadOnlyList<QualityInspectionView> records,
        bool truncated,
        TimeZoneInfo zone,
        string locale)
    {
        string L(string s) => Localizer.T(s, locale);
        string Pct(double? v) => v is null ? "" : (v.Value * 100).ToString("0.00", CultureInfo.InvariantCulture);
        string Ts(long ms) => ms <= 0 ? "" : TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).ToString("yyyy-MM-dd HH:mm:ss", Scada.Engine.Reports.ReportCultures.Display(locale));
        string Result(QualityResult result) => result switch
        {
            QualityResult.Passed => L("合格"),
            QualityResult.Failed => L("不合格"),
            QualityResult.Rework => L("返工"),
            QualityResult.Scrap => L("报废"),
            _ => result.ToString()
        };
        string MatchSource(string source) => source switch
        {
            "Scan" => L("扫码匹配"),
            "ScanFallback" => L("扫码未匹配人工核对"),
            _ => L("手工录入")
        };
        string Disposition(QualityDispositionStatus? status) => status switch
        {
            QualityDispositionStatus.Pending => L("待处置"),
            QualityDispositionStatus.Rework => L("返工中"),
            QualityDispositionStatus.Scrap => L("已报废"),
            QualityDispositionStatus.Recheck => L("待结案"),
            QualityDispositionStatus.Closed => L("已结案"),
            _ => ""
        };

        return
        [
            new(L("汇总"), [L("指标"), L("值")],
            [
                [L("生产件数"), summary.ProductionUnits],
                [L("检验数"), summary.Total],
                [L("合格数"), summary.Passed],
                [L("不合格数"), summary.Failed],
                [L("返工数"), summary.Rework],
                [L("报废数"), summary.Scrap],
                [L("检验记录合格率 %"), Pct(summary.Yield)],
                [L("首检合格率 %"), Pct(summary.FirstPassYield)],
                [L("首检不合格数"), summary.FirstPassFailed],
                [L("产品最终合格率 %"), Pct(summary.FinalProductYield)],
                [L("产品最终合格判定数"), summary.FinalProductSettled],
                [L("产品最终合格数"), summary.FinalProductPassed],
                [L("最终不合格数"), summary.FinalProductFailed],
                [L("待定件数"), summary.PendingUnits],
                [L("不良率 %"), Pct(summary.DefectRate)],
                [L("报废率 %"), Pct(summary.ScrapRate)],
                [L("返工率 %"), Pct(summary.ReworkRate)],
                [L("所选时段未结数"), summary.PendingDispositions],
                [L("所选时段超期未处置数"), summary.OverdueDispositions],
                [L("全部未结数"), summary.OpenDispositionsAll],
                [L("全部超期未处置数"), summary.OverdueDispositionsAll],
                truncated ? [L("记录截断"), L($"仅导出前 {MaxRecords} 条检验记录")] : [L("记录数"), records.Count]
            ]),
            new(L("按日"), [L("日期"), L("检验数"), L("合格"), L("不合格"), L("返工"), L("报废"), L("良率 %")],
                summary.ByDay.Select(d => (IReadOnlyList<object?>)[d.Date, d.Total, d.Passed, d.Failed, d.Rework, d.Scrap, Pct(d.Yield)]).ToList()),
            new(L("按缺陷"), [L("代码"), L("名称"), L("分类"), L("唯一工件数"), L("发生次数")],
                summary.ByDefect.Select(d => (IReadOnlyList<object?>)[d.Code, d.Name, d.Category, d.UniqueUnits, d.Count]).ToList()),
            new(L("按区域"), [L("区域"), L("检验数"), L("合格"), L("不合格"), L("良率 %")],
                summary.ByArea.Select(d => (IReadOnlyList<object?>)[d.AreaName, d.Total, d.Passed, d.Failed, Pct(d.Yield)]).ToList()),
            new(L("按设备"), [L("设备"), L("检验数"), L("合格"), L("不合格"), L("良率 %")],
                summary.ByDevice.Select(d => (IReadOnlyList<object?>)[d.DeviceName, d.Total, d.Passed, d.Failed, Pct(d.Yield)]).ToList()),
            new(L("检验记录"),
                [L("检验时间"), L("SN"), L("批次号"), L("产品"), L("区域编号"), L("结果"), L("缺陷代码"), L("缺陷名称"),
                    L("设备"), L("测点"), L("检验员"), L("检验仪器"), L("检验标准版本"), L("匹配来源"), L("处置状态"), L("复检原记录"),
                    L("备注"), L("创建人"), L("创建时间"), L("更新人"), L("更新时间"), L("已修订")],
                records.Select(r =>
                {
                    var revised = r.UpdatedTs > r.CreatedTs;
                    return (IReadOnlyList<object?>)[Ts(r.Ts), r.Sn, r.BatchNo, r.Product, r.AreaId, Result(r.Result),
                        r.DefectCode ?? "", r.DefectName ?? "", r.DeviceName ?? "", r.TagName ?? "",
                        r.Inspector, r.Instrument, r.StandardVersion?.ToString() ?? "", MatchSource(r.MatchSource),
                        Disposition(r.DispositionStatus), r.RecheckOfId?.ToString() ?? "",
                        r.Note, r.CreatedBy, Ts(r.CreatedTs), r.UpdatedBy, Ts(r.UpdatedTs),
                        revised ? L("是") : L("否")];
                }).ToList())
        ];
    }
}
