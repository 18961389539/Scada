using System.Globalization;
using ClosedXML.Excel;
using SkiaSharp;
using Scada.Server.Reports;

namespace Scada.Server.Services;

/// <summary>验收报告导出：Excel（ClosedXML）与 PDF（SkiaSharp，嵌入中文字体子集）。</summary>
public static class ProjectAcceptanceExport
{
    // 只有明确的已知通过才显示“通过”；未知/空状态保留原码，不能归入通过。
    private static string StatusText(string status) => status switch
    {
        ProjectAcceptanceStatus.Pass => "通过",
        ProjectAcceptanceStatus.Fail => "不通过",
        ProjectAcceptanceStatus.Warning => "警告",
        ProjectAcceptanceStatus.NotExecuted => "未执行",
        ProjectAcceptanceStatus.NotApplicable => "不适用",
        _ => string.IsNullOrWhiteSpace(status) ? "未知状态（空）" : $"未知状态（{status}）"
    };

    private static string StatusFill(string status) => status switch
    {
        ProjectAcceptanceStatus.Pass => "#E8F7EE",
        ProjectAcceptanceStatus.Fail => "#FDE8E8",
        ProjectAcceptanceStatus.Warning => "#FFF4DB",
        ProjectAcceptanceStatus.NotExecuted => "#FDEBD3",
        ProjectAcceptanceStatus.NotApplicable => "#EEF1F5",
        _ => "#E5E7EB"
    };

    private static string KindText(string kind) => kind switch
    {
        "recheck" => "失败项重检",
        _ => "首次验收"
    };

    private static string TimeText(long ts) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ts).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string SeverityText(string severity) =>
        severity == ProjectAcceptanceSeverity.Error ? "异常" : "警告";

    // -----------------------------------------------------------------------
    // Excel
    // -----------------------------------------------------------------------

    public static byte[] Xlsx(ProjectAcceptanceReport report)
    {
        using var workbook = new XLWorkbook();
        var summaryName = "验收报告";
        var sheet = workbook.Worksheets.Add(summaryName);
        sheet.Cell(1, 1).Value = "项目交付自动验收报告";
        sheet.Range(1, 1, 1, 6).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;

        var meta = new (string Label, string Value)[]
        {
            ("项目名称", report.ProjectName),
            ("验收阶段", ProjectAcceptanceService.PhaseLabel(report.Phase)),
            ("软件版本", report.ProductVersion),
            ("配置版本", report.ConfigVersion),
            ("配置内容指纹", string.IsNullOrWhiteSpace(report.ConfigContentHash) ? (report.Binding?.ConfigContentHash ?? "") : report.ConfigContentHash),
            ("检查时间", TimeText(report.CheckedTs)),
            ("检查人", report.CheckedBy),
            ("检查类型", KindText(report.Kind)),
            ("总体结论", report.Summary.ResultText),
            ("检查统计", $"检查 {report.Summary.Checks} 项：通过 {report.Summary.Passed}，警告 {report.Summary.Warnings}，失败 {report.Summary.Failed}，未执行 {report.Summary.NotExecuted}，不适用 {report.Summary.NotApplicable}"),
            ("设备动作", $"共 {report.Summary.DeviceActions} 项：通过 {report.Summary.DeviceActionsPassed}，失败 {report.Summary.DeviceActionsFailed}，未执行 {report.Summary.DeviceActionsNotExecuted}，不适用 {report.Summary.DeviceActionsNotApplicable}"),
            ("异常统计", $"异常 {report.Summary.Errors} 项，警告 {report.Summary.WarningFindings} 项"),
            ("快照指纹", report.SnapshotHash),
            ("结果指纹", report.ResultHash),
            ("检查模式", "只读检查一键执行；设备动作测试需独立授权与现场条件确认，未执行项不能判为通过")
        };
        var row = 2;
        foreach (var (label, value) in meta)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            sheet.Cell(row, 2).Value = value;
            sheet.Range(row, 2, row, 6).Merge();
            row++;
        }
        if (report.RecheckedRuleKeys.Count > 0)
        {
            sheet.Cell(row, 1).Value = "重检项";
            sheet.Cell(row, 1).Style.Font.Bold = true;
            sheet.Cell(row, 2).Value = string.Join("、", report.RecheckedRuleKeys
                .Select(key => ProjectAcceptanceRuleCatalog.Find(key)?.Name ?? key));
            sheet.Range(row, 2, row, 6).Merge();
            row++;
        }
        row++;

        var headerRow = row;
        string[] headers = ["验收大类", "检查项", "状态", "检查摘要", "检查对象数", "异常数"];
        for (var i = 0; i < headers.Length; i++)
        {
            sheet.Cell(headerRow, i + 1).Value = headers[i];
        }
        sheet.Row(headerRow).Style.Font.Bold = true;
        sheet.Row(headerRow).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        row = headerRow + 1;
        foreach (var category in report.Categories)
        {
            foreach (var check in category.Checks)
            {
                sheet.Cell(row, 1).Value = category.Name;
                sheet.Cell(row, 2).Value = check.Name;
                sheet.Cell(row, 3).Value = StatusText(check.Status);
                sheet.Cell(row, 4).Value = check.Summary;
                sheet.Cell(row, 5).Value = check.Examined;
                sheet.Cell(row, 6).Value = check.Findings.Count;
                sheet.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml(StatusFill(check.Status));
                row++;
            }
        }
        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns().AdjustToContents();
        sheet.Column(4).Width = Math.Min(Math.Max(sheet.Column(4).Width, 50), 80);
        sheet.Protect();

        var actions = report.DeviceActions ?? [];
        if (actions.Count > 0)
        {
            var actionSheet = workbook.Worksheets.Add("设备动作测试");
            string[] actionHeaders = ["测试项", "对象", "状态", "说明", "授权编号", "授权人", "现场确认人", "检查人", "检查时间", "记录编号"];
            for (var i = 0; i < actionHeaders.Length; i++) actionSheet.Cell(1, i + 1).Value = actionHeaders[i];
            actionSheet.Row(1).Style.Font.Bold = true;
            actionSheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
            var actionRow = 2;
            foreach (var action in actions)
            {
                actionSheet.Cell(actionRow, 1).Value = action.Name;
                actionSheet.Cell(actionRow, 2).Value = $"{action.TargetType} {action.TargetId} {action.TargetName}".Trim();
                actionSheet.Cell(actionRow, 3).Value = StatusText(action.Status);
                actionSheet.Cell(actionRow, 4).Value = action.Detail;
                actionSheet.Cell(actionRow, 5).Value = action.AuthorizationId ?? "";
                actionSheet.Cell(actionRow, 6).Value = action.AuthorizedBy ?? "";
                actionSheet.Cell(actionRow, 7).Value = action.SiteConfirmedBy ?? "";
                actionSheet.Cell(actionRow, 8).Value = action.CheckedBy ?? "";
                actionSheet.Cell(actionRow, 9).Value = action.CheckedTs is long ts ? TimeText(ts) : "";
                actionSheet.Cell(actionRow, 10).Value = action.RecordId ?? "";
                actionSheet.Row(actionRow).Style.Fill.BackgroundColor = XLColor.FromHtml(StatusFill(action.Status));
                actionRow++;
            }
            actionSheet.SheetView.FreezeRows(1);
            actionSheet.Columns().AdjustToContents();
            actionSheet.Column(4).Width = 60;
            actionSheet.Protect();
        }

        var detailName = "异常明细";
        var details = workbook.Worksheets.Add(detailName);
        string[] detailHeaders = ["验收大类", "检查项", "级别", "异常标题", "详情", "对象类型", "对象编号", "对象名称", "定位链接"];
        for (var i = 0; i < detailHeaders.Length; i++) details.Cell(1, i + 1).Value = detailHeaders[i];
        details.Row(1).Style.Font.Bold = true;
        details.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        var detailRow = 2;
        foreach (var category in report.Categories)
        {
            foreach (var check in category.Checks)
            {
                foreach (var finding in check.Findings)
                {
                    details.Cell(detailRow, 1).Value = category.Name;
                    details.Cell(detailRow, 2).Value = check.Name;
                    details.Cell(detailRow, 3).Value = SeverityText(finding.Severity);
                    details.Cell(detailRow, 4).Value = finding.Title;
                    details.Cell(detailRow, 5).Value = finding.Detail;
                    details.Cell(detailRow, 6).Value = finding.TargetType;
                    details.Cell(detailRow, 7).Value = finding.TargetId ?? "";
                    details.Cell(detailRow, 8).Value = finding.TargetName ?? "";
                    details.Cell(detailRow, 9).Value = finding.LinkPath;
                    if (finding.Severity == ProjectAcceptanceSeverity.Error)
                        details.Row(detailRow).Style.Fill.BackgroundColor = XLColor.FromHtml("#FDE8E8");
                    else
                        details.Row(detailRow).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF4DB");
                    detailRow++;
                }
            }
        }
        if (detailRow == 2)
        {
            details.Cell(2, 1).Value = "未发现异常";
        }
        details.SheetView.FreezeRows(1);
        details.Columns().AdjustToContents();
        details.Column(5).Width = 60;
        details.Column(9).Width = 30;
        details.Protect();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    // -----------------------------------------------------------------------
    // PDF
    // -----------------------------------------------------------------------

    public static byte[] Pdf(ProjectAcceptanceReport report, string? fontPath)
    {
        using var typeface = ReportPdf.ResolveTypeface(fontPath);
        using var stream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Title = $"项目交付自动验收报告 - {report.ProjectName}",
            Creator = "Scada", Producer = "Scada / SkiaSharp", Creation = DateTime.UtcNow
        };
        using (var document = SKDocument.CreatePdf(stream, metadata))
        {
            const float width = 842, height = 595, margin = 32;
            using var titleFont = new SKFont(typeface, 16);
            using var subFont = new SKFont(typeface, 9);
            using var textFont = new SKFont(typeface, 8.5f);
            using var boldFont = new SKFont(typeface, 8.5f) { Embolden = true };
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var muted = new SKPaint { Color = new SKColor(0x55, 0x60, 0x70), IsAntialias = true };
            using var grid = new SKPaint { Color = new SKColor(0xB0, 0xB8, 0xC4), StrokeWidth = 0.5f, Style = SKPaintStyle.Stroke };
            using var headerFill = new SKPaint { Color = new SKColor(0xE8, 0xEE, 0xF7), Style = SKPaintStyle.Fill };
            using var failFill = new SKPaint { Color = new SKColor(0xFD, 0xE8, 0xE8), Style = SKPaintStyle.Fill };
            using var warnFill = new SKPaint { Color = new SKColor(0xFF, 0xF4, 0xDB), Style = SKPaintStyle.Fill };
            using var pendingFill = new SKPaint { Color = new SKColor(0xFD, 0xEB, 0xD3), Style = SKPaintStyle.Fill };
            using var naFill = new SKPaint { Color = new SKColor(0xEE, 0xF1, 0xF5), Style = SKPaintStyle.Fill };
            using var unknownFill = new SKPaint { Color = new SKColor(0xE5, 0xE7, 0xEB), Style = SKPaintStyle.Fill };
            SKPaint? FillFor(string status) => status == ProjectAcceptanceStatus.Fail ? failFill
                : status == ProjectAcceptanceStatus.Warning ? warnFill
                : status == ProjectAcceptanceStatus.NotExecuted ? pendingFill
                : status == ProjectAcceptanceStatus.NotApplicable ? naFill
                : status == ProjectAcceptanceStatus.Pass ? null
                : unknownFill;

            var pageNo = 0;
            SKCanvas? canvas = null;
            float y = 0;
            void BeginPage(string heading)
            {
                canvas = document.BeginPage(width, height);
                pageNo++;
                canvas.DrawText(heading, margin, margin + 12, SKTextAlign.Left, titleFont, ink);
                canvas.DrawText($"第 {pageNo} 页 · 快照 {ShortHash(report.SnapshotHash)} · 生成于 {TimeText(report.CheckedTs)}",
                    width - margin, height - margin / 2, SKTextAlign.Right, textFont, muted);
                y = margin + 34;
            }

            void EndPage()
            {
                if (canvas is null) return;
                document.EndPage();
                canvas = null;
            }

            void EnsureSpace(float needed, string heading)
            {
                if (y + needed <= height - margin - 12) return;
                EndPage();
                BeginPage(heading);
            }

            List<string> Wrap(string text, SKFont font, float maxWidth)
            {
                var lines = new List<string>();
                foreach (var paragraph in (text ?? "").Replace("\r", "").Split('\n'))
                {
                    var current = "";
                    foreach (var ch in paragraph)
                    {
                        var candidate = current + ch;
                        if (current.Length > 0 && font.MeasureText(candidate) > maxWidth)
                        {
                            lines.Add(current);
                            current = ch.ToString();
                        }
                        else current = candidate;
                    }
                    lines.Add(current);
                }
                return lines.Count == 0 ? [""] : lines;
            }

            float DrawWrappedRow(float[] xs, float[] widths, string[] cells, float lineHeight, float padding,
                SKFont font, SKPaint? fill, bool bold = false)
            {
                var wrapped = cells.Select((cell, index) => Wrap(cell, font, widths[index] - 5)).ToList();
                var maxLines = wrapped.Max(lines => lines.Count);
                var rowHeight = Math.Max(lineHeight + padding * 2, maxLines * lineHeight + padding * 2);
                var c = canvas!;
                if (fill is not null) c.DrawRect(xs[0], y, widths.Sum(), rowHeight, fill);
                for (var i = 0; i < cells.Length; i++)
                {
                    c.DrawRect(xs[i], y, widths[i], rowHeight, grid);
                    for (var line = 0; line < wrapped[i].Count; line++)
                    {
                        c.DrawText(wrapped[i][line], xs[i] + 3, y + padding + lineHeight * (line + 0.78f),
                            SKTextAlign.Left, bold ? boldFont : font, ink);
                    }
                }
                y += rowHeight;
                return rowHeight;
            }

            // ---- 第 1 页概览 ----
            BeginPage("项目交付自动验收报告");
            canvas!.DrawText($"项目名称：{report.ProjectName}    验收阶段：{ProjectAcceptanceService.PhaseLabel(report.Phase)}", margin, y + 6, SKTextAlign.Left, subFont, ink);
            canvas.DrawText($"软件版本：{report.ProductVersion}    配置版本：{report.ConfigVersion}    检查类型：{KindText(report.Kind)}    检查人：{report.CheckedBy}",
                margin, y + 22, SKTextAlign.Left, subFont, ink);
            canvas.DrawText($"检查时间：{TimeText(report.CheckedTs)}    总体结论：{report.Summary.ResultText}    检查 {report.Summary.Checks} 项（通过 {report.Summary.Passed}，警告 {report.Summary.Warnings}，失败 {report.Summary.Failed}，未执行 {report.Summary.NotExecuted}，不适用 {report.Summary.NotApplicable}）",
                margin, y + 38, SKTextAlign.Left, subFont, ink);
            canvas.DrawText($"设备动作 {report.Summary.DeviceActions} 项（通过 {report.Summary.DeviceActionsPassed}，失败 {report.Summary.DeviceActionsFailed}，未执行 {report.Summary.DeviceActionsNotExecuted}）  异常 {report.Summary.Errors} 项，警告 {report.Summary.WarningFindings} 项",
                margin, y + 52, SKTextAlign.Left, subFont, ink);
            y += 68;

            var checkXs = new[] { margin, margin + 76, margin + 186, margin + 230, margin + 640 };
            var checkWidths = new[] { 76f, 110f, 44f, 410f, width - margin - checkXs[4] };
            DrawWrappedRow(checkXs, checkWidths, ["验收大类", "检查项", "状态", "检查摘要", "异常数"],
                13, 3, boldFont, headerFill, bold: true);
            foreach (var category in report.Categories)
            {
                foreach (var check in category.Checks)
                {
                    var fill = FillFor(check.Status);
                    var estimated = 13 + 6 + (Wrap(check.Summary, textFont, 405).Count - 1) * 12;
                    EnsureSpace(estimated + 2, "项目交付自动验收报告（续）");
                    DrawWrappedRow(checkXs, checkWidths,
                        [category.Name, check.Name, StatusText(check.Status), check.Summary, check.Findings.Count.ToString(CultureInfo.InvariantCulture)],
                        13, 3, textFont, fill);
                }
            }

            // ---- 设备动作测试 ----
            var deviceActions = report.DeviceActions ?? [];
            if (deviceActions.Count > 0)
            {
                EndPage();
                BeginPage($"设备动作测试（共 {deviceActions.Count} 项）");
                var actionXs = new[] { margin, margin + 170, margin + 300, margin + 360 };
                var actionWidths = new[] { 170f, 130f, 60f, width - margin - actionXs[3] };
                DrawWrappedRow(actionXs, actionWidths, ["测试项 / 对象", "授权 / 现场确认", "状态", "说明"],
                    13, 3, boldFont, headerFill, bold: true);
                foreach (var action in deviceActions)
                {
                    EnsureSpace(30, $"设备动作测试（共 {deviceActions.Count} 项，续）");
                    var evidence = $"授权 {action.AuthorizationId ?? "无"}（{action.AuthorizedBy ?? "无"}）· 现场确认 {action.SiteConfirmedBy ?? "无"}";
                    DrawWrappedRow(actionXs, actionWidths,
                        [$"{action.Name}（{action.TargetType} {action.TargetId ?? ""} {action.TargetName ?? ""}）", evidence, StatusText(action.Status), action.Detail],
                        13, 3, textFont, FillFor(action.Status));
                }
            }

            // ---- 异常明细 ----
            var findings = report.Categories.SelectMany(category => category.Checks
                .SelectMany(check => check.Findings.Select(finding => (Category: category, Check: check, Finding: finding)))).ToList();
            EndPage();
            BeginPage($"异常明细（共 {findings.Count} 项）");
            if (findings.Count == 0)
            {
                canvas!.DrawText("未发现异常。", margin, y + 8, SKTextAlign.Left, subFont, ink);
            }
            else
            {
                var detailXs = new[] { margin, margin + 150, margin + 260 };
                var detailWidths = new[] { 150f, 110f, width - margin - detailXs[2] };
                DrawWrappedRow(detailXs, detailWidths, ["检查项 / 标题", "级别 · 对象", "详情与定位"],
                    13, 3, boldFont, headerFill, bold: true);
                foreach (var (category, check, finding) in findings)
                {
                    var target = string.Join(" · ", new[]
                    {
                        string.IsNullOrWhiteSpace(finding.TargetName) ? "" : finding.TargetName,
                        string.IsNullOrWhiteSpace(finding.TargetId) ? "" : $"#{finding.TargetId}",
                        finding.LinkPath
                    }.Where(part => !string.IsNullOrWhiteSpace(part)));
                    var detail = $"{finding.Detail}（{SeverityText(finding.Severity)} · {category.Name}/{check.Name} · {finding.TargetType} {target}）";
                    var estimated = 19 + (Wrap(finding.Detail, textFont, detailWidths[2] - 5).Count - 1) * 12;
                    EnsureSpace(estimated + 8, $"异常明细（共 {findings.Count} 项，续）");
                    DrawWrappedRow(detailXs, detailWidths,
                        [$"{check.Name} / {finding.Title}", $"{SeverityText(finding.Severity)} · {finding.TargetName ?? finding.TargetType}", detail],
                        13, 3, textFont, finding.Severity == ProjectAcceptanceSeverity.Error ? failFill : warnFill);
                }
            }
            EndPage();
            document.Close();
        }
        return stream.ToArray();
    }

    private static string ShortHash(string? hash) =>
        string.IsNullOrWhiteSpace(hash) ? "" : hash.Length <= 12 ? hash : hash[..12];
}