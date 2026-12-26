using System.Globalization;
using ClosedXML.Excel;
using Scada.Engine.Oee;
using Scada.Server.Localization;
using SkiaSharp;

namespace Scada.Server.Reports;

public static class OeeExport
{
    public sealed record Section(string Title, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<object?>> Rows);

    public static List<Section> Sections(OeeReport report, TimeZoneInfo zone, string locale)
    {
        string L(string s) => Localizer.T(s, locale);
        string Pct(double? v) => v is null ? "" : (v.Value * 100).ToString("0.00", CultureInfo.InvariantCulture);
        string Num(double? v, string f = "0.##") => v is null ? "" : v.Value.ToString(f, CultureInfo.InvariantCulture);
        string Ts(long ms) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).ToString("yyyy-MM-dd HH:mm:ss", Scada.Engine.Reports.ReportCultures.Display(locale));
        // 数据完整性原因码 → 可读说明。导出必须把「为什么不可信」写清楚，不能只给一个数字。
        string Gap(string reason) => reason switch
        {
            "counts_outside_shift" => L("存在落在班次外的产量，未计入 A/P/Q"),
            "no_shift_configured" => L("该区域未配置有效班次，计划时间不可用"),
            "counter_abnormal_decrease" => L("计数器异常下降，未猜测为回绕或复位"),
            _ => reason
        };
        var k = report.Kpi;
        string Mode(string mode) => mode == "strict" ? L("严格") : L("宽松");
        var sections = new List<Section>
        {
            new(L("KPI 总览"), [L("指标"), L("值")],
            [
                [L("可用率 %"), Pct(k.Availability)], [L("表现率 %"), Pct(k.Performance)], [L("质量率 %"), Pct(k.Quality)], [L("OEE %"), Pct(k.Oee)],
                [L("计划小时"), Num(k.PlannedMs / (double)OeeMath.HourMs)], [L("运行小时"), Num(k.RunMs / (double)OeeMath.HourMs)], [L("停机小时"), Num(k.DownMs / (double)OeeMath.HourMs)],
                [L("排除小时"), Num(k.ExcludedMs / (double)OeeMath.HourMs)],
                [L("可用率分子-运行秒"), Num(k.RunMs / 1000.0)], [L("可用率分母-计划秒"), Num(k.PlannedMs / 1000.0)],
                [L("表现率分子-理想秒"), Num(k.IdealSeconds)], [L("表现率分母-运行秒"), Num(k.RunMs / 1000.0)],
                [L("质量率分子-好品"), Num(k.Good)], [L("质量率分母-总量"), Num(k.Total)],
                [L("好品"), Num(k.Good)], [L("废品"), Num(k.Reject + k.Scrap)], [L("废品率 %"), Pct(k.ScrapRate)],
                [L("MTBF 小时"), Num(k.MtbfHours)], [L("MTTR 小时"), Num(k.MttrHours)], [L("故障次数"), k.FaultCount],
                report.UsedRollups
                    ? [L("口径"), L(report.FaultCountsStored
                        ? "较早区间的故障次数按预聚合次数。停机帕累托仍按时长近似，不是逐次原因。"
                        : "较早区间的 MTBF、MTTR、故障次数和停机帕累托按时长近似，不是逐次故障。")]
                    : [L("口径"), L("逐次故障")],
                [L("产量/目标 %"), k.ProductionVsTargetPercent is null ? L("未设目标或暂无产量") : Num(k.ProductionVsTargetPercent)],
                [L("性能超100%"), k.PerformanceOver100 ? L("是") : L("否")], [L("性能已封顶"), k.PerformanceClamped ? L("是") : L("否")]
            ]),
            new(L("停机帕累托"), [L("代码"), L("名称"), L("类别"), L("计划"), L("小时"), L("次数"), L("占比%"), L("累计%")],
                (k.DowntimeParetoAll ?? k.DowntimePareto).Select(d => (IReadOnlyList<object?>)[d.Code, d.IsOther ? L("其他") : d.Name, d.Category, d.IsPlanned ? L("是") : L("否"), Num(d.Hours), d.Count, d.Percent, d.CumulativePercent]).ToList()),
            new(L("数据完整性"), [L("产线"), L("指标"), L("原因")],
                (k.DataGaps ?? []).Select(g => (IReadOnlyList<object?>)[g.LineName ?? "", g.Metric, Gap(g.Reason)]).ToList()),
            new(L("未映射状态码"), [L("产线"), L("原始码"), L("小时"), L("次数"), L("严格排除")],
                (report.UnmappedCodes ?? []).Select(u => (IReadOnlyList<object?>)[u.LineName ?? "", u.RawCode, Num(u.Ms / (double)OeeMath.HourMs), u.Count, u.StrictExcluded ? L("是") : L("否")]).ToList()),
            new(L("口径对比"), [L("口径"), L("可用率%"), L("表现率%"), L("质量率%"), L("OEE%"), L("计划小时"), L("运行小时"), L("排除小时"), L("好品"), L("总量")],
                report.StrictComparison is null ? [] :
                new[] { report.StrictComparison.Strict, report.StrictComparison.Loose }
                    .Select(s => (IReadOnlyList<object?>)[Mode(s.Mode), Pct(s.Availability), Pct(s.Performance), Pct(s.Quality), Pct(s.Oee),
                        Num(s.PlannedMs / (double)OeeMath.HourMs), Num(s.RunMs / (double)OeeMath.HourMs), Num(s.ExcludedMs / (double)OeeMath.HourMs), Num(s.Good), Num(s.Total)]).ToList()),
            new(L("计数器事件"), [L("时间"), L("产线"), L("计数器"), L("类型"), L("旧值"), L("新值"), L("增量")],
                (report.CounterEvents ?? []).Select(c => (IReadOnlyList<object?>)[Ts(c.Ts), c.LineName ?? "", c.Counter, c.Kind, Num(c.PrevValue), Num(c.CurValue), Num(c.Delta)]).ToList()),
            new(L("按班次"), [L("班次"), L("可用率%"), L("表现率%"), L("质量率%"), L("OEE%"), L("好品"), L("总量")],
                k.ByShift.Select(r => (IReadOnlyList<object?>)[r.ShiftName ?? r.Label, Pct(r.Availability), Pct(r.Performance), Pct(r.Quality), Pct(r.Oee), Num(r.Good), Num(r.Total)]).ToList()),
            new(L("按产品"), [L("产品"), L("可用率%"), L("表现率%"), L("质量率%"), L("OEE%"), L("好品"), L("废品")],
                k.ByProduct.Select(r => (IReadOnlyList<object?>)[r.ProductName ?? r.Label, Pct(r.Availability), Pct(r.Performance), Pct(r.Quality), Pct(r.Oee), Num(r.Good), Num(r.Reject + r.Scrap)]).ToList()),
            new(L("按日"), [L("日期"), L("可用率%"), L("表现率%"), L("质量率%"), L("OEE%"), L("好品"), L("总量"), L("MTBF 小时")],
                k.ByDay.Select(r => (IReadOnlyList<object?>)[r.Label, Pct(r.Availability), Pct(r.Performance), Pct(r.Quality), Pct(r.Oee), Num(r.Good), Num(r.Total), Num(r.MtbfHours)]).ToList()),
            new(L("故障明细"), [L("开始"), L("结束"), L("小时"), L("原因")],
                k.Faults.Select(f => (IReadOnlyList<object?>)[Ts(f.StartTs), Ts(f.EndTs), Num(f.Ms / (double)OeeMath.HourMs), f.ReasonName ?? ""]).ToList())
        };
        if (report.Provenance is { } provenance)
        {
            sections.Insert(0, new(L("口径来源"), [L("项目"), L("值")],
            [
                [L("时区"), provenance.TimeZoneId],
                [L("工厂日历版本"), provenance.CalendarVersion],
                [L("规则指纹"), provenance.RuleSetHash],
                [L("输入摘要"), provenance.InputDigest],
                [L("结果摘要"), provenance.ResultHash],
                [L("计算时间"), Ts(provenance.ComputedAtTs)],
                [L("停机事件数"), provenance.DowntimeEventCount],
                [L("排除区间数"), provenance.ExcludedIntervalCount],
                [L("已批准修正数"), provenance.CorrectionCount],
                [L("预聚合桶数"), provenance.RollupCount]
            ]));
        }
        return sections;
    }

    public static byte[] Xlsx(string title, IReadOnlyList<Section> sections)
    {
        using var workbook = new XLWorkbook();
        var used = new HashSet<string>();
        foreach (var section in sections)
        {
            var name = new string(section.Title.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
            if (name.Length > 28) name = name[..28];
            if (string.IsNullOrWhiteSpace(name)) name = "sheet";
            var baseName = name; var n = 1;
            while (!used.Add(name)) name = $"{baseName}_{++n}";
            var ws = workbook.Worksheets.Add(name);
            ws.Cell(1, 1).Value = title;
            ws.Range(1, 1, 1, Math.Max(1, section.Headers.Count)).Merge().Style.Font.SetBold();
            for (var c = 0; c < section.Headers.Count; c++) ws.Cell(3, c + 1).Value = section.Headers[c];
            ws.Row(3).Style.Font.Bold = true;
            for (var r = 0; r < section.Rows.Count; r++)
                for (var c = 0; c < section.Rows[r].Count; c++)
                {
                    var v = section.Rows[r][c];
                    var cell = ws.Cell(r + 4, c + 1);
                    switch (v)
                    {
                        case null: break;
                        case double d: cell.Value = d; break;
                        case int i: cell.Value = i; break;
                        case long l: cell.Value = l; break;
                        case bool b: cell.Value = b; break;
                        default: cell.Value = v.ToString(); break;
                    }
                }
            ws.Columns().AdjustToContents();
        }
        if (workbook.Worksheets.Count == 0) workbook.AddWorksheet("empty");
        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] Pdf(string title, IReadOnlyList<Section> sections, string? fontPath, string footer)
    {
        using var typeface = ReportPdf.ResolveTypeface(fontPath);
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Title = title, Creator = "Scada", Producer = "Scada / SkiaSharp", Creation = DateTime.UtcNow }))
        {
            const float width = 842, height = 595, margin = 32, rowHeight = 15;
            using var titleFont = new SKFont(typeface, 14);
            using var head = new SKFont(typeface, 10) { Embolden = true };
            using var body = new SKFont(typeface, 7.5f);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var grid = new SKPaint { Color = new SKColor(0xB0, 0xB8, 0xC4), StrokeWidth = 0.5f, Style = SKPaintStyle.Stroke };
            using var fill = new SKPaint { Color = new SKColor(0xE8, 0xEE, 0xF7), Style = SKPaintStyle.Fill };
            SKCanvas? canvas = null; float y = 0; var page = 0;
            void NewPage()
            {
                if (canvas is not null) { canvas.DrawText($"{footer} · {page}", width - margin, height - margin / 2, SKTextAlign.Right, body, ink); document.EndPage(); }
                canvas = document.BeginPage(width, height); page++;
                canvas.DrawText(title, margin, margin + 12, SKTextAlign.Left, titleFont, ink);
                y = margin + 30;
            }
            void Cell(string value, float x, float w, SKFont font, bool header)
            {
                if (header) canvas!.DrawRect(x, y, w, rowHeight, fill);
                canvas!.DrawRect(x, y, w, rowHeight, grid);
                var shown = value;
                while (shown.Length > 1 && font.MeasureText(shown) > w - 4) shown = shown[..^1];
                canvas.DrawText(shown, x + 3, y + rowHeight - 4, SKTextAlign.Left, font, ink);
            }
            NewPage();
            foreach (var section in sections)
            {
                if (y > height - 80) NewPage();
                canvas!.DrawText(section.Title, margin, y + 12, SKTextAlign.Left, head, ink); y += 18;
                var cols = Math.Max(1, section.Headers.Count);
                var colW = (width - 2 * margin) / cols;
                for (var c = 0; c < cols; c++) Cell(section.Headers[c], margin + c * colW, colW, body, true);
                y += rowHeight;
                foreach (var row in section.Rows.Take(60))
                {
                    if (y > height - 40) NewPage();
                    for (var c = 0; c < Math.Min(cols, row.Count); c++) Cell(row[c]?.ToString() ?? "", margin + c * colW, colW, body, false);
                    y += rowHeight;
                }
                y += 10;
            }
            if (canvas is not null) { canvas.DrawText($"{footer} · {page}", width - margin, height - margin / 2, SKTextAlign.Right, body, ink); document.EndPage(); }
        }
        return stream.ToArray();
    }
}
