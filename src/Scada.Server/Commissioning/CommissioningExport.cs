using System.Globalization;
using ClosedXML.Excel;
using Scada.Server.Reports;
using SkiaSharp;

namespace Scada.Server.Commissioning;

/// <summary>调试报告导出：Excel（ClosedXML）与 PDF（SkiaSharp 内嵌中文字体）。</summary>
public static class CommissioningExport
{
    private static string Time(long? ts) => ts is long v
        ? DateTimeOffset.FromUnixTimeMilliseconds(v).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : "-";

    private static string Num(double? value, string format = "0.###") =>
        value is double v && !double.IsNaN(v) && !double.IsInfinity(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "";

    private static string StatusFill(string status) => status switch
    {
        CommissioningTaskStatus.Passed => "#E8F7EE",
        CommissioningTaskStatus.Failed => "#FDE8E8",
        CommissioningTaskStatus.Warning => "#FFF4DB",
        CommissioningTaskStatus.Unverified => "#FDEBD3",
        CommissioningTaskStatus.Blocked => "#F3E8FF",
        CommissioningTaskStatus.Waived => "#EEF1F5",
        _ => "#F1F5F9"
    };

    // ---------------------------------------------------------------------
    // Excel
    // ---------------------------------------------------------------------

    public static byte[] Xlsx(CommissioningReport report)
    {
        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add("调试报告");
        summary.Cell(1, 1).Value = "设备自动调试报告";
        summary.Range(1, 1, 1, 8).Merge();
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(1, 1).Style.Font.FontSize = 16;

        var counts = report.TaskCounts;
        var points = report.Points;
        var issues = report.IssueSummary;
        var acceptanceText = report.Acceptance is null
            ? "未关联"
            : $"{(report.Acceptance.Phase == "sat" ? "SAT" : "FAT")} · {report.Acceptance.AcceptanceReportId} · {report.Acceptance.AcceptanceResultText}";
        var bottleneckText = report.Bottleneck?.Station is null
            ? "-"
            : $"{report.Bottleneck.Station}（实际 {CommissioningText.Duration(report.Bottleneck.CycleMs)} / 要求 {CommissioningText.Duration(report.Bottleneck.TaktTargetMs)} / 负载 {Num(report.Bottleneck.LoadRatio * 100, "0.#")}%）";
        var meta = new (string Label, string Value)[]
        {
            ("会话名称", report.SessionName),
            ("会话编号", report.SessionId),
            ("项目名称", report.ProjectName),
            ("报告编号", report.Id),
            ("生成时间", Time(report.GeneratedTs)),
            ("生成人", report.GeneratedBy),
            ("软件版本", report.ProductVersion),
            ("配置版本", report.ConfigVersion),
            ("会话状态", report.SessionStatus),
            ("采集方式", "只读采集 + 人工确认（不向 PLC 写入任何值）"),
            ("监测开始", Time(report.MonitoringStartedTs)),
            ("监测结束", Time(report.MonitoringStoppedTs)),
            ("总体结论", report.ResultText),
            ("检查任务", $"共 {counts.Total} 项：通过 {counts.Passed}，警告 {counts.Warning}，失败 {counts.Failed}，未验证 {counts.Unverified}，未开始 {counts.Pending}，无法检查 {counts.Blocked}，已豁免 {counts.Waived}，人工确认 {counts.ManuallyConfirmed}"),
            ("点位清单", $"共 {points.Total} 个：已验证 {points.Verified}，人工已确认 {points.ManuallyConfirmed}，未验证 {points.Unverified}，未绑定 {points.Unmapped}；有效变化合计 {points.ValidChanges} 次，采样 {points.TotalSamples} 条，坏质量 {points.BadQualitySamples} 条，仿真 {points.SimulatedSamples} 条"),
            ("问题清单", $"共 {issues.Total} 个：待处理 {issues.Open}，已整改待复验 {issues.Rectified}，复验通过 {issues.Verified}，复验未通过 {issues.Reopened}，已关闭 {issues.Closed}"),
            ("瓶颈工站", bottleneckText),
            ("FAT/SAT 验收关联", acceptanceText),
            ("报告指纹", report.ContentHash)
        };
        var row = 2;
        foreach (var (label, value) in meta)
        {
            summary.Cell(row, 1).Value = label;
            summary.Cell(row, 1).Style.Font.Bold = true;
            summary.Cell(row, 2).Value = value;
            summary.Range(row, 2, row, 8).Merge();
            row++;
        }
        row += 1;
        summary.Cell(row, 1).Value = "八大类检查汇总";
        summary.Cell(row, 1).Style.Font.Bold = true;
        row++;
        string[] catHeaders = ["检查大类", "检查项数", "通过", "失败", "警告", "未验证", "未开始", "无法检查", "已豁免", "说明"];
        for (var i = 0; i < catHeaders.Length; i++) summary.Cell(row, i + 1).Value = catHeaders[i];
        summary.Row(row).Style.Font.Bold = true;
        summary.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        row++;
        foreach (var category in report.Categories)
        {
            summary.Cell(row, 1).Value = category.Name;
            summary.Cell(row, 2).Value = category.Counts.Total;
            summary.Cell(row, 3).Value = category.Counts.Passed;
            summary.Cell(row, 4).Value = category.Counts.Failed;
            summary.Cell(row, 5).Value = category.Counts.Warning;
            summary.Cell(row, 6).Value = category.Counts.Unverified;
            summary.Cell(row, 7).Value = category.Counts.Pending;
            summary.Cell(row, 8).Value = category.Counts.Blocked;
            summary.Cell(row, 9).Value = category.Counts.Waived;
            summary.Cell(row, 10).Value = category.Description;
            summary.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml(StatusFill(category.Counts.Failed > 0 ? CommissioningTaskStatus.Failed : category.Counts.Warning > 0 ? CommissioningTaskStatus.Warning : category.Counts.Passed > 0 ? CommissioningTaskStatus.Passed : CommissioningTaskStatus.Pending));
            row++;
        }
        summary.Columns().AdjustToContents();

        // 检查任务
        var taskSheet = workbook.Worksheets.Add("检查任务");
        string[] taskHeaders = ["检查大类", "检查任务", "检查对象", "状态", "自动结论", "人工确认", "检查要求", "自动摘要", "异常数", "最近评估时间"];
        WriteHeader(taskSheet, taskHeaders);
        row = 2;
        foreach (var category in report.Categories)
        {
            foreach (var task in category.Tasks)
            {
                taskSheet.Cell(row, 1).Value = category.Name;
                taskSheet.Cell(row, 2).Value = task.Title;
                taskSheet.Cell(row, 3).Value = task.TargetName;
                taskSheet.Cell(row, 4).Value = CommissioningText.StatusText(task.Status);
                taskSheet.Cell(row, 5).Value = CommissioningText.StatusText(task.AutoStatus);
                taskSheet.Cell(row, 6).Value = task.Manual is null ? "" : $"{task.Manual.By}：{task.Manual.Result}（{task.Manual.Note}）";
                taskSheet.Cell(row, 7).Value = task.Requirement;
                taskSheet.Cell(row, 8).Value = task.AutoSummary;
                taskSheet.Cell(row, 9).Value = task.Findings.Count;
                taskSheet.Cell(row, 10).Value = Time(task.LastEvaluatedTs);
                taskSheet.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml(StatusFill(task.Status));
                row++;
            }
        }
        taskSheet.SheetView.FreezeRows(1);
        taskSheet.Columns().AdjustToContents(1, 60);

        // 点位清单
        var pointSheet = workbook.Worksheets.Add("点位清单");
        string[] pointHeaders = ["点位编号", "名称", "来源", "方向", "地址", "设备", "工站", "绑定测点", "有效变化次数", "上升", "下降", "累计采样", "坏质量", "仿真", "异常值", "最后一次变化", "验证状态", "人工确认"];
        WriteHeader(pointSheet, pointHeaders);
        row = 2;
        foreach (var point in report.PointChecklist)
        {
            var manual = report.Categories.Where(c => c.Key == CommissioningCategories.Io).SelectMany(c => c.Tasks)
                .FirstOrDefault(t => t.Key == $"io:{point.Key}")?.Manual;
            WritePointRow(pointSheet, row, point, manual is null ? "" : $"{manual.By}：{manual.Note}");
            pointSheet.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml(point.Verification switch
            {
                CommissioningPointVerification.Verified => "#E8F7EE",
                CommissioningPointVerification.ManuallyConfirmed => "#E0F2FE",
                CommissioningPointVerification.Unmapped => "#F3E8FF",
                _ => "#FDEBD3"
            });
            row++;
        }
        pointSheet.SheetView.FreezeRows(1);
        pointSheet.Columns().AdjustToContents(1, 40);

        // 问题清单
        var issueSheet = workbook.Worksheets.Add("问题清单");
        string[] issueHeaders = ["问题编号", "大类", "级别", "状态", "标题", "关联任务", "检查对象", "发现时间", "整改人", "整改时间", "整改说明", "复验次数", "复验结果", "复验人", "复验时间", "复验记录"];
        WriteHeader(issueSheet, issueHeaders);
        row = 2;
        foreach (var issue in report.Issues)
        {
            var last = issue.Verifications.LastOrDefault();
            issueSheet.Cell(row, 1).Value = issue.Id;
            issueSheet.Cell(row, 2).Value = CommissioningText.CategoryName(issue.Category);
            issueSheet.Cell(row, 3).Value = issue.Severity == CommissioningSeverity.Error ? "异常" : "警告";
            issueSheet.Cell(row, 4).Value = CommissioningText.IssueStatusText(issue.Status);
            issueSheet.Cell(row, 5).Value = issue.Title;
            issueSheet.Cell(row, 6).Value = issue.TaskKey;
            issueSheet.Cell(row, 7).Value = issue.TargetName;
            issueSheet.Cell(row, 8).Value = Time(issue.FoundTs);
            issueSheet.Cell(row, 9).Value = issue.RectifiedBy ?? "";
            issueSheet.Cell(row, 10).Value = Time(issue.RectifiedTs);
            issueSheet.Cell(row, 11).Value = issue.RectificationNote ?? "";
            issueSheet.Cell(row, 12).Value = issue.RecheckAttempts;
            issueSheet.Cell(row, 13).Value = last?.Result ?? "";
            issueSheet.Cell(row, 14).Value = last?.By ?? "";
            issueSheet.Cell(row, 15).Value = Time(last?.Ts);
            issueSheet.Cell(row, 16).Value = string.Join("；", issue.Verifications.Select(v => $"#{v.AttemptNo} {v.Result} {Time(v.Ts)} {v.By} {v.Note}".Trim()));
            issueSheet.Row(row).Style.Fill.BackgroundColor = XLColor.FromHtml(issue.Status switch
            {
                CommissioningIssueStatus.Verified or CommissioningIssueStatus.Closed => "#E8F7EE",
                CommissioningIssueStatus.Rectified => "#FFF4DB",
                _ => issue.Severity == CommissioningSeverity.Error ? "#FDE8E8" : "#FEF3C7"
            });
            row++;
        }
        issueSheet.SheetView.FreezeRows(1);
        issueSheet.Columns().AdjustToContents(1, 50);

        // 未验证点位
        var unverified = report.PointChecklist.Where(p => p.Verification != CommissioningPointVerification.Verified).ToList();
        var unverifiedSheet = workbook.Worksheets.Add("未验证点位");
        string[] unverifiedHeaders = ["点位编号", "名称", "方向", "地址", "工站", "绑定测点", "有效变化次数", "累计采样", "验证状态", "未验证原因"];
        WriteHeader(unverifiedSheet, unverifiedHeaders);
        row = 2;
        foreach (var point in unverified)
        {
            WritePointRow(unverifiedSheet, row, point, point.Verification switch
            {
                CommissioningPointVerification.Unmapped => point.MappingMessage ?? CommissioningText.T("io.unmapped"),
                CommissioningPointVerification.ManuallyConfirmed => "人工已确认",
                _ => point.TotalSamples == 0 ? "等待采样" : "未观察到有效变化"
            });
            row++;
        }
        unverifiedSheet.SheetView.FreezeRows(1);
        unverifiedSheet.Columns().AdjustToContents(1, 40);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteHeader(IXLWorksheet sheet, string[] headers)
    {
        for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
    }

    private static void WritePointRow(IXLWorksheet sheet, int row, CommissioningPointRecord point, string tail)
    {
        sheet.Cell(row, 1).Value = point.Code;
        sheet.Cell(row, 2).Value = point.Name;
        sheet.Cell(row, 3).Value = point.Source;
        sheet.Cell(row, 4).Value = point.Direction;
        sheet.Cell(row, 5).Value = point.Address;
        sheet.Cell(row, 6).Value = point.Device;
        sheet.Cell(row, 7).Value = point.Station;
        sheet.Cell(row, 8).Value = point.TagId is null ? "" : $"{point.TagName} #{point.TagId}";
        sheet.Cell(row, 9).Value = point.ValidChangeCount;
        sheet.Cell(row, 10).Value = point.RisingCount;
        sheet.Cell(row, 11).Value = point.FallingCount;
        sheet.Cell(row, 12).Value = point.TotalSamples;
        sheet.Cell(row, 13).Value = point.BadQualitySamples;
        sheet.Cell(row, 14).Value = point.SimulatedSamples;
        sheet.Cell(row, 15).Value = point.AbnormalSamples;
        sheet.Cell(row, 16).Value = Time(point.LastChangeTs);
        sheet.Cell(row, 17).Value = CommissioningText.VerificationText(point.Verification);
        sheet.Cell(row, 18).Value = tail;
    }

    // ---------------------------------------------------------------------
    // PDF
    // ---------------------------------------------------------------------

    public static byte[] Pdf(CommissioningReport report, string? fontPath)
    {
        using var typeface = ReportPdf.ResolveTypeface(fontPath);
        using var stream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Title = $"设备自动调试报告 - {report.SessionName}",
            Creator = "Scada",
            Producer = "Scada / SkiaSharp",
            Creation = DateTime.UtcNow
        };
        using (var document = SKDocument.CreatePdf(stream, metadata))
        {
            const float width = 842, height = 595, margin = 30;
            using var titleFont = new SKFont(typeface, 16);
            using var subFont = new SKFont(typeface, 9);
            using var textFont = new SKFont(typeface, 8.2f);
            using var boldFont = new SKFont(typeface, 8.2f) { Embolden = true };
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var muted = new SKPaint { Color = new SKColor(0x55, 0x60, 0x70), IsAntialias = true };
            using var grid = new SKPaint { Color = new SKColor(0xB0, 0xB8, 0xC4), StrokeWidth = 0.5f, Style = SKPaintStyle.Stroke };
            using var headerFill = new SKPaint { Color = new SKColor(0xE8, 0xEE, 0xF7), Style = SKPaintStyle.Fill };
            using var failFill = new SKPaint { Color = new SKColor(0xFD, 0xE8, 0xE8), Style = SKPaintStyle.Fill };
            using var warnFill = new SKPaint { Color = new SKColor(0xFF, 0xF4, 0xDB), Style = SKPaintStyle.Fill };
            using var pendingFill = new SKPaint { Color = new SKColor(0xFD, 0xEB, 0xD3), Style = SKPaintStyle.Fill };
            using var passFill = new SKPaint { Color = new SKColor(0xE8, 0xF7, 0xEE), Style = SKPaintStyle.Fill };

            SKPaint? FillFor(string status) => status switch
            {
                CommissioningTaskStatus.Failed => failFill,
                CommissioningTaskStatus.Warning => warnFill,
                CommissioningTaskStatus.Unverified or CommissioningTaskStatus.Pending or CommissioningTaskStatus.Blocked => pendingFill,
                CommissioningTaskStatus.Passed => passFill,
                _ => null
            };

            var pageNo = 0;
            SKCanvas? canvas = null;
            float y = 0;
            void BeginPage(string heading)
            {
                canvas = document.BeginPage(width, height);
                pageNo++;
                canvas.DrawText(heading, margin, margin + 12, SKTextAlign.Left, titleFont, ink);
                canvas.DrawText($"第 {pageNo} 页 · 报告 {report.Id} · 生成于 {Time(report.GeneratedTs)} · 只读采集",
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
            List<string> Wrap(string? text, SKFont font, float maxWidth)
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
            float DrawRow(float[] xs, float[] widths, string[] cells, float lineHeight, float padding, SKFont font, SKPaint? fill, bool bold = false)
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
                        c.DrawText(wrapped[i][line], xs[i] + 3, y + padding + lineHeight * (line + 0.78f), SKTextAlign.Left, bold ? boldFont : font, ink);
                }
                y += rowHeight;
                return rowHeight;
            }

            // 第 1 页：概览 + 八大类检查
            BeginPage("设备自动调试报告");
            var counts = report.TaskCounts;
            var points = report.Points;
            var issues = report.IssueSummary;
            var acceptanceText = report.Acceptance is null ? "未关联"
                : $"{(report.Acceptance.Phase == "sat" ? "SAT" : "FAT")} · {report.Acceptance.AcceptanceReportId} · {report.Acceptance.AcceptanceResultText}";
            canvas!.DrawText($"会话：{report.SessionName}（{report.SessionId}）    生成人：{report.GeneratedBy}    生成时间：{Time(report.GeneratedTs)}", margin, y + 6, SKTextAlign.Left, subFont, ink);
            canvas.DrawText($"软件版本：{report.ProductVersion}    配置版本：{report.ConfigVersion}    总体结论：{report.ResultText}", margin, y + 21, SKTextAlign.Left, subFont, ink);
            canvas.DrawText($"检查任务 {counts.Total} 项（通过 {counts.Passed}，警告 {counts.Warning}，失败 {counts.Failed}，未验证 {counts.Unverified}，未开始 {counts.Pending}，无法检查 {counts.Blocked}，豁免 {counts.Waived}）", margin, y + 36, SKTextAlign.Left, subFont, ink);
            var pointText = $"点位 {points.Total} 个（已验证 {points.Verified}，人工确认 {points.ManuallyConfirmed}，未验证 {points.Unverified}，未绑定 {points.Unmapped}）  有效变化合计 {points.ValidChanges} 次";
            canvas.DrawText(pointText, margin, y + 50, SKTextAlign.Left, subFont, ink);
            var issueText = $"问题 {issues.Total} 个（待处理 {issues.Open}，已整改待复验 {issues.Rectified}，复验通过 {issues.Verified}，复验未通过 {issues.Reopened}，已关闭 {issues.Closed}）  FAT/SAT 关联：{acceptanceText}";
            canvas.DrawText(issueText, margin, y + 64, SKTextAlign.Left, subFont, ink);
            y += 78;
            var catXs = new[] { margin, margin + 90, margin + 140, margin + 180, margin + 220, margin + 260, margin + 300, margin + 350, margin + 410, margin + 470 };
            var catWidths = new[] { 90f, 50f, 40f, 40f, 40f, 40f, 40f, 50f, 60f, width - margin - catXs[9] };
            DrawRow(catXs, catWidths, ["检查大类", "检查项", "通过", "失败", "警告", "未验证", "未开始", "无法检查", "已豁免", "自动分析内容"], 13, 3, boldFont, headerFill, bold: true);
            foreach (var category in report.Categories)
            {
                EnsureSpace(22, "设备自动调试报告（续）");
                DrawRow(catXs, catWidths,
                    [category.Name, category.Counts.Total.ToString(CultureInfo.InvariantCulture), category.Counts.Passed.ToString(CultureInfo.InvariantCulture),
                     category.Counts.Failed.ToString(CultureInfo.InvariantCulture), category.Counts.Warning.ToString(CultureInfo.InvariantCulture),
                     category.Counts.Unverified.ToString(CultureInfo.InvariantCulture), category.Counts.Pending.ToString(CultureInfo.InvariantCulture),
                     category.Counts.Blocked.ToString(CultureInfo.InvariantCulture), category.Counts.Waived.ToString(CultureInfo.InvariantCulture), category.Description],
                    13, 3, textFont, FillFor(category.Counts.Failed > 0 ? CommissioningTaskStatus.Failed : category.Counts.Warning > 0 ? CommissioningTaskStatus.Warning : category.Counts.Passed > 0 ? CommissioningTaskStatus.Passed : CommissioningTaskStatus.Pending));
            }

            // 问题清单
            EnsureSpace(60, "调试问题清单（续）");
            y += 6;
            canvas!.DrawText($"调试问题清单（共 {report.Issues.Count} 个）", margin, y + 4, SKTextAlign.Left, boldFont, ink);
            y += 14;
            var issueXs = new[] { margin, margin + 60, margin + 115, margin + 160, margin + 205, margin + 400, margin + 470 };
            var issueWidths = new[] { 60f, 55f, 45f, 45f, 195f, 70f, width - margin - issueXs[6] };
            DrawRow(issueXs, issueWidths, ["编号", "状态", "级别", "大类", "问题描述", "发现时间", "关联任务 / 对象"], 13, 3, boldFont, headerFill, bold: true);
            if (report.Issues.Count == 0)
            {
                EnsureSpace(20, "调试问题清单（续）");
                DrawRow(issueXs, issueWidths, ["-", "-", "-", "-", "未发现问题。", "-", "-"], 13, 3, textFont, null);
            }
            foreach (var issue in report.Issues)
            {
                EnsureSpace(28, "调试问题清单（续）");
                DrawRow(issueXs, issueWidths,
                    [issue.Id, CommissioningText.IssueStatusText(issue.Status), issue.Severity == CommissioningSeverity.Error ? "异常" : "警告",
                     CommissioningText.CategoryName(issue.Category), issue.Title, Time(issue.FoundTs), $"{issue.TaskKey} · {issue.TargetName}"],
                    13, 3, textFont, issue.Severity == CommissioningSeverity.Error ? failFill : warnFill);
            }

            // 未验证点位（最多列 200 个，其余在 Excel 中查看）
            var unverified = report.PointChecklist.Where(p => p.Verification != CommissioningPointVerification.Verified).ToList();
            EndPage();
            BeginPage($"未验证点位（共 {unverified.Count} 个）");
            var unXs = new[] { margin, margin + 90, margin + 230, margin + 290, margin + 360, margin + 420, margin + 480 };
            var unWidths = new[] { 90f, 140f, 60f, 70f, 60f, 60f, width - margin - unXs[6] };
            DrawRow(unXs, unWidths, ["点位编号", "名称", "方向", "地址", "工站", "有效变化", "验证状态 / 原因"], 13, 3, boldFont, headerFill, bold: true);
            if (unverified.Count == 0)
            {
                DrawRow(unXs, unWidths, ["-", "全部点位已验证。", "", "", "", "", ""], 13, 3, textFont, null);
            }
            foreach (var point in unverified.Take(200))
            {
                EnsureSpace(26, $"未验证点位（共 {unverified.Count} 个，续）");
                var reason = point.Verification switch
                {
                    CommissioningPointVerification.Unmapped => point.MappingMessage ?? CommissioningText.T("io.unmapped"),
                    CommissioningPointVerification.ManuallyConfirmed => "人工已确认",
                    _ => point.TotalSamples == 0 ? "等待采样" : "有效变化 0 次"
                };
                DrawRow(unXs, unWidths,
                    [point.Code, point.Name, point.Direction, point.Address, point.Station, $"{point.ValidChangeCount} / {point.TotalSamples}", $"{CommissioningText.VerificationText(point.Verification)} · {reason}"],
                    13, 3, textFont, FillFor(point.Verification == CommissioningPointVerification.Unmapped ? CommissioningTaskStatus.Blocked : CommissioningTaskStatus.Unverified));
            }
            if (unverified.Count > 200)
            {
                EnsureSpace(20, $"未验证点位（共 {unverified.Count} 个，续）");
                canvas!.DrawText($"其余 {unverified.Count - 200} 个未验证点位请查看 Excel 导出的“未验证点位”工作表。", margin, y + 12, SKTextAlign.Left, textFont, muted);
            }
            EndPage();
            document.Close();
        }
        return stream.ToArray();
    }
}