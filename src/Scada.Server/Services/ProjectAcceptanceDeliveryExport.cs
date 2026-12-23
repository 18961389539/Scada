using System.Globalization;
using ClosedXML.Excel;
using SkiaSharp;
using Scada.Server.Reports;

namespace Scada.Server.Services;

/// <summary>
/// 客户交付材料导出：七类材料均支持 Excel（ClosedXML）与 PDF（SkiaSharp，嵌入中文字体子集）。
/// doc=all 时 Excel 生成 7 个工作表、PDF 生成含封面与 7 个章节的完整交付包。
/// </summary>
public static class ProjectAcceptanceDeliveryExport
{
    private static readonly string[] FillForLabel =
    [
        "不通过", "异常", "警告", "未执行", "不适用", "未启用", "通过"
    ];

    // -----------------------------------------------------------------------
    // Excel
    // -----------------------------------------------------------------------

    public static byte[] Xlsx(ProjectAcceptanceDeliveryPackage package, string doc)
    {
        var normalized = ProjectAcceptanceDelivery.NormalizeDocument(doc);
        using var workbook = new XLWorkbook();
        var keys = normalized == ProjectAcceptanceDelivery.DocAll
            ? ProjectAcceptanceDelivery.Documents.Select(item => item.Key).ToList()
            : [normalized];
        foreach (var key in keys) WriteSheet(workbook, package, key);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteSheet(XLWorkbook workbook, ProjectAcceptanceDeliveryPackage package, string doc)
    {
        var title = ProjectAcceptanceDelivery.DocumentTitle(doc);
        var sheet = workbook.Worksheets.Add(title);
        switch (doc)
        {
            case ProjectAcceptanceDelivery.DocFat: WriteFatSatSheet(sheet, package, sat: false); break;
            case ProjectAcceptanceDelivery.DocSat: WriteFatSatSheet(sheet, package, sat: true); break;
            case ProjectAcceptanceDelivery.DocPoints: WritePointsSheet(sheet, package); break;
            case ProjectAcceptanceDelivery.DocAlarms: WriteAlarmsSheet(sheet, package); break;
            case ProjectAcceptanceDelivery.DocCommunication: WriteCommunicationSheet(sheet, package); break;
            case ProjectAcceptanceDelivery.DocPerformance: WritePerformanceSheet(sheet, package); break;
            case ProjectAcceptanceDelivery.DocIssues: WriteIssuesSheet(sheet, package); break;
        }
        sheet.Columns().AdjustToContents();
        foreach (var column in sheet.ColumnsUsed())
        {
            if (column.Width > 60) column.Width = 60;
            if (column.Width < 8) column.Width = 8;
        }
        sheet.Protect();
    }

    private static int Title(IXLWorksheet sheet, string text, int columns)
    {
        sheet.Cell(1, 1).Value = text;
        sheet.Range(1, 1, 1, Math.Max(columns, 6)).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;
        sheet.Row(1).Height = 26;
        return 2;
    }

    private static int Meta(IXLWorksheet sheet, int row, int columns, IEnumerable<(string Label, string Value)> entries)
    {
        foreach (var (label, value) in entries)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            sheet.Cell(row, 2).Value = value;
            sheet.Cell(row, 2).Style.Alignment.WrapText = true;
            if (columns > 2) sheet.Range(row, 2, row, columns).Merge();
            row++;
        }
        return row;
    }

    private static int Heading(IXLWorksheet sheet, int row, string text)
    {
        sheet.Cell(row, 1).Value = text;
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 11;
        return row + 1;
    }

    private static int Table(IXLWorksheet sheet, int row, string[] headers, IEnumerable<string[]> rows)
    {
        var headerRow = row;
        for (var i = 0; i < headers.Length; i++) sheet.Cell(row, i + 1).Value = headers[i];
        var headerRange = sheet.Range(row, 1, row, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        headerRange.Style.Alignment.WrapText = true;
        row++;
        var any = false;
        foreach (var cells in rows)
        {
            any = true;
            for (var i = 0; i < headers.Length; i++)
            {
                var cell = sheet.Cell(row, i + 1);
                cell.Value = i < cells.Length ? cells[i] ?? "" : "";
                cell.Style.Alignment.WrapText = true;
            }
            var label = cells.FirstOrDefault(IsStatusLabel);
            if (label is not null)
                sheet.Range(row, 1, row, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml(FillFor(label));
            row++;
        }
        if (!any)
        {
            sheet.Cell(row, 1).Value = "无记录";
            if (headers.Length > 1) sheet.Range(row, 1, row, headers.Length).Merge();
            row++;
        }
        sheet.Range(headerRow, 1, row - 1, headers.Length).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        sheet.Range(headerRow, 1, row - 1, headers.Length).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.SheetView.FreezeRows(headerRow);
        return row + 1;
    }

    private static bool IsStatusLabel(string? text) => text is not null && (FillForLabel.Contains(text)
        || text.StartsWith("未执行", StringComparison.Ordinal)
        || text.StartsWith("未知状态", StringComparison.Ordinal));

    private static string FillFor(string? status) => status switch
    {
        "不通过" or "异常" => "#FDE8E8",
        "警告" => "#FFF4DB",
        "未执行" or "未执行（未授权）" => "#FDEBD3",
        "不适用" or "未启用" => "#EEF1F5",
        "通过" => "#E8F7EE",
        _ when status?.StartsWith("未知状态", StringComparison.Ordinal) == true => "#E5E7EB",
        _ => "#FFFFFF"
    };

    private static (string Label, string Value)[] ReportMeta(ProjectAcceptanceDeliveryPackage package, bool includePhase)
    {
        var report = package.Report;
        var binding = package.Binding;
        var result = new List<(string, string)>
        {
            ("项目名称", report.ProjectName),
            ("报告编号", report.Id),
            ("报告类型", report.Kind == "recheck" ? "未通过项重检" : "首次验收"),
        };
        if (includePhase) result.Add(("验收阶段", ProjectAcceptanceService.PhaseLabel(report.Phase)));
        result.AddRange(
        [
            ("软件版本", binding.SoftwareVersion),
            ("配置版本", binding.ConfigVersion),
            ("配置内容指纹", string.IsNullOrWhiteSpace(binding.ConfigContentHash) ? "（无）" : binding.ConfigContentHash),
            ("配置指纹", binding.ConfigHash),
            ("快照指纹", binding.SnapshotHash),
            ("结果指纹", binding.ResultHash),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(report.CheckedTs)),
            ("检查人", report.CheckedBy),
            ("总体结论", report.Summary.ResultText),
            ("检查统计", $"检查 {report.Summary.Checks} 项：通过 {report.Summary.Passed}，警告 {report.Summary.Warnings}，失败 {report.Summary.Failed}，未执行 {report.Summary.NotExecuted}，不适用 {report.Summary.NotApplicable}"),
            ("设备动作统计", $"共 {report.Summary.DeviceActions} 项：通过 {report.Summary.DeviceActionsPassed}，失败 {report.Summary.DeviceActionsFailed}，未执行 {report.Summary.DeviceActionsNotExecuted}"),
            ("报告耗时", $"{report.DurationMs} 毫秒"),
            ("版本绑定说明", "验收结论与软件版本、配置版本及上述指纹绑定；版本或配置变更后原报告不再代表当前项目状态")
        ]);
        return result.ToArray();
    }

    private static void WriteFatSatSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package, bool sat)
    {
        var report = package.Report;
        var row = Title(sheet, sat ? "SAT 现场验收报告" : "FAT 工厂验收报告", 9);
        row = Meta(sheet, row, 9, ReportMeta(package, includePhase: true));
        row++;
        row = Heading(sheet, row, "一、验收检查结果（11 类 / 35 项只读检查）");
        row = Table(sheet, row, ["验收大类", "检查项", "状态", "检查摘要", "检查对象数", "异常数"],
            report.Categories.SelectMany(category => category.Checks.Select(check => new[]
            {
                category.Name, check.Name, ProjectAcceptanceDelivery.StatusLabel(check.Status), check.Summary,
                check.Examined.ToString(CultureInfo.InvariantCulture), check.Findings.Count.ToString(CultureInfo.InvariantCulture)
            })));

        row = Heading(sheet, row, "二、设备动作测试（独立授权与现场条件确认）");
        var actions = report.DeviceActions ?? [];
        row = Table(sheet, row, ["测试项", "对象", "状态", "说明", "授权编号", "授权人", "现场确认人", "检查人", "检查时间"],
            actions.Count == 0
                ? [new[] { "本项目没有需要执行设备动作测试的已启用可写测点", "", "", "", "", "", "", "", "" }]
                : actions.Select(action => new[]
                {
                    action.Name, $"{action.TargetType} {action.TargetId} {action.TargetName}".Trim(),
                    ProjectAcceptanceDelivery.StatusLabel(action.Status), action.Detail,
                    action.AuthorizationId ?? "—", action.AuthorizedBy ?? "—", action.SiteConfirmedBy ?? "—",
                    action.CheckedBy ?? "—", action.CheckedTs is long ts ? ProjectAcceptanceDelivery.TimeText(ts) : "—"
                }));

        if (sat)
        {
            row = Heading(sheet, row, "三、现场条件确认记录");
            row = Table(sheet, row, ["测试项", "授权编号", "授权人", "现场人员在场", "设备处于安全状态", "现场条件已核对", "现场确认人", "检查时间", "备注"],
                actions.Count == 0
                    ? [new[] { "无设备动作测试项", "", "", "", "", "", "", "", "" }]
                    : actions.Select(action => new[]
                    {
                        action.Name, action.AuthorizationId ?? "—", action.AuthorizedBy ?? "—",
                        action.SiteConfirmedBy is null ? "—" : "是", action.SiteConfirmedBy is null ? "—" : "是",
                        action.SiteConfirmedBy is null ? "—" : "是", action.SiteConfirmedBy ?? "—",
                        action.CheckedTs is long ts ? ProjectAcceptanceDelivery.TimeText(ts) : "—",
                        action.Status == ProjectAcceptanceStatus.NotExecuted ? "未执行：待独立授权与现场条件确认" : action.Detail
                    }));
        }

        var issueStart = sat ? "四" : "三";
        row = Heading(sheet, row, $"{issueStart}、未解决问题清单（共 {package.Issues.Count} 项）");
        row = Table(sheet, row, ["序号", "验收大类", "级别", "问题标题", "详情", "定位对象", "定位链接"],
            package.Issues.Select(issue => new[]
            {
                issue.Sequence.ToString(CultureInfo.InvariantCulture), issue.Category, issue.Level, issue.Title, issue.Detail,
                $"{issue.TargetType} {issue.TargetId} {issue.TargetName}".Trim(), issue.LinkPath
            }));

        sheet.Cell(row, 1).Value = "制造商（集成商）代表：________________    客户代表：________________    验收日期：________________";
        sheet.Range(row, 1, row, 9).Merge();
        row++;
        sheet.Cell(row, 1).Value = "本报告由 SCADA 项目验收中心自动生成；验收结论与软件版本、配置版本绑定，未执行项不判为通过。";
        sheet.Range(row, 1, row, 9).Merge();
        sheet.Cell(row, 1).Style.Font.Italic = true;
    }

    private static void WritePointsSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package)
    {
        var row = Title(sheet, "测点检查清单", 15);
        row = Meta(sheet, row, 15,
        [
            ("项目名称", package.Report.ProjectName),
            ("报告编号", package.Report.Id),
            ("软件版本", package.Binding.SoftwareVersion),
            ("配置版本", package.Binding.ConfigVersion),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)),
            ("测点总数", package.Points.Count.ToString(CultureInfo.InvariantCulture)),
            ("检查说明", "地址、数据类型、实时质量、有效期与配置关联检查结果；结论为不通过/警告的测点可按备注定位")
        ]);
        row++;
        row = Table(sheet, row,
            ["序号", "测点编号", "测点名称", "类型", "设备", "区域", "地址/表达式", "数据类型", "读写", "归档", "实时质量", "采样时间", "有效期", "检查结论", "备注"],
            package.Points.Select((point, index) => new[]
            {
                (index + 1).ToString(CultureInfo.InvariantCulture), point.TagId.ToString(CultureInfo.InvariantCulture),
                point.Name, point.Kind, point.DeviceName, point.Area, point.Address, point.DataType, point.Writable,
                point.Archive, point.Quality, point.SampleTime, point.Validity, point.Conclusion, point.Note
            }));
    }

    private static void WriteAlarmsSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package)
    {
        var snapshotAlarm = package.AlarmRules.Count;
        var row = Title(sheet, "报警测试记录", 13);
        row = Meta(sheet, row, 13,
        [
            ("项目名称", package.Report.ProjectName),
            ("报告编号", package.Report.Id),
            ("软件版本", package.Binding.SoftwareVersion),
            ("配置版本", package.Binding.ConfigVersion),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)),
            ("报警规则数", snapshotAlarm.ToString(CultureInfo.InvariantCulture)),
            ("事件记录数", package.AlarmEvents.Count.ToString(CultureInfo.InvariantCulture)),
            ("检查说明", "触发/恢复/确认/延时配置检查结果，以及最近 200 条报警事件的实际触发、恢复与确认记录")
        ]);
        row++;
        row = Heading(sheet, row, "一、报警规则检查");
        row = Table(sheet, row,
            ["规则编号", "规则键", "测点", "类型", "条件", "等级", "触发延时(s)", "恢复死区", "恢复延时(s)", "允许响应(s)", "状态", "检查结论", "说明"],
            package.AlarmRules.Select(rule => new[]
            {
                rule.RuleId.ToString(CultureInfo.InvariantCulture), rule.Key, rule.TagName, rule.Type, rule.Condition,
                rule.Level, rule.DelaySec.ToString(CultureInfo.InvariantCulture), rule.RecoverDeadband.ToString("0.###", CultureInfo.InvariantCulture),
                rule.OffDelaySec.ToString(CultureInfo.InvariantCulture), rule.ResponseTimeSec.ToString(CultureInfo.InvariantCulture),
                rule.State, rule.Result, rule.Note
            }));
        row = Heading(sheet, row, "二、报警事件测试记录（最近 200 条）");
        row = Table(sheet, row,
            ["事件编号", "规则编号", "测点", "等级", "报警信息", "触发时间", "恢复时间", "确认时间", "确认人", "状态", "持续时间", "响应", "来源"],
            package.AlarmEvents.Select(evt => new[]
            {
                evt.EventId.ToString(CultureInfo.InvariantCulture), evt.RuleId, evt.TagName, evt.Level, evt.Message,
                evt.StartTime, evt.EndTime, evt.AckTime, evt.AckUser, evt.State, evt.Duration, evt.Response, evt.Source
            }));
    }

    private static void WriteCommunicationSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package)
    {
        var devices = package.Devices;
        var row = Title(sheet, "设备通信报告", 15);
        row = Meta(sheet, row, 15,
        [
            ("项目名称", package.Report.ProjectName),
            ("报告编号", package.Report.Id),
            ("软件版本", package.Binding.SoftwareVersion),
            ("配置版本", package.Binding.ConfigVersion),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)),
            ("设备总数", devices.Count.ToString(CultureInfo.InvariantCulture)),
            ("已启用", devices.Count(device => device.Enabled == "已启用").ToString(CultureInfo.InvariantCulture)),
            ("在线", devices.Count(device => device.Online == "在线").ToString(CultureInfo.InvariantCulture)),
            ("离线", devices.Count(device => device.Online == "离线").ToString(CultureInfo.InvariantCulture)),
            ("未上报状态", devices.Count(device => device.Online == "未上报").ToString(CultureInfo.InvariantCulture)),
            ("检查说明", "在线率、超时与通信耗时实时值，结论仅针对已启用设备")
        ]);
        row++;
        row = Table(sheet, row,
            ["设备编号", "设备名称", "区域", "协议", "端点", "启用状态", "在线状态", "最近轮询", "最近耗时(ms)", "轮询周期(ms)", "超时阈值(ms)", "通信失败次数", "检查结论", "最近错误", "说明"],
            devices.Select(device => new[]
            {
                device.DeviceId.ToString(CultureInfo.InvariantCulture), device.Name, device.Area, device.Protocol, device.Endpoint,
                device.Enabled, device.Online, device.LastPoll, device.LastCycleMs,
                device.PollIntervalMs.ToString(CultureInfo.InvariantCulture), device.TimeoutMs.ToString(CultureInfo.InvariantCulture),
                device.CommFailures.ToString(CultureInfo.InvariantCulture), device.Result, device.Error, device.Note
            }));
    }

    private static void WritePerformanceSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package)
    {
        var performance = package.Performance;
        var row = Title(sheet, "系统性能报告", 8);
        row = Meta(sheet, row, 8,
        [
            ("项目名称", package.Report.ProjectName),
            ("报告编号", package.Report.Id),
            ("软件版本", package.Binding.SoftwareVersion),
            ("配置版本", package.Binding.ConfigVersion),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)),
            ("CPU 占用", $"{performance.CpuPercent:0.0}%（{performance.ProcessorCount} 核）"),
            ("内存占用", $"{performance.MemoryUsedPercent:0.0}%（总 {FormatBytes(performance.MemoryTotalBytes)}，可用 {FormatBytes(performance.MemoryAvailableBytes)}）"),
            ("数据磁盘", $"{performance.DataDiskRoot} 可用 {FormatBytes(performance.DataDiskFreeBytes)} / {FormatBytes(performance.DataDiskTotalBytes)}"),
            ("历史磁盘", $"{performance.HistoryDiskRoot} 可用 {FormatBytes(performance.HistoryDiskFreeBytes)} / {FormatBytes(performance.HistoryDiskTotalBytes)}"),
            ("采集延迟", $"样本 {performance.LatencySamples} 个，平均 {performance.AverageCycleMs:0} ms，最大 {performance.MaxCycleMs:0} ms"),
            ("验收耗时", $"{performance.DurationMs} 毫秒")
        ]);
        row++;
        row = Heading(sheet, row, "一、设备采集延迟明细");
        row = Table(sheet, row,
            ["设备编号", "设备名称", "启用", "在线", "最近采集耗时(ms)", "轮询周期(ms)", "超时阈值(ms)", "通信失败次数"],
            performance.Devices.Select(device => new[]
            {
                device.DeviceId.ToString(CultureInfo.InvariantCulture), device.Name, device.Enabled ? "是" : "否",
                device.Online ? "在线" : "离线", device.LastCycleMs.ToString(CultureInfo.InvariantCulture),
                device.PollIntervalMs.ToString(CultureInfo.InvariantCulture), device.TimeoutMs.ToString(CultureInfo.InvariantCulture),
                device.CommFailures.ToString(CultureInfo.InvariantCulture)
            }));
        row = Heading(sheet, row, "二、性能相关检查项");
        var keys = new[] { ProjectAcceptanceRuleCatalog.PerformanceCpu, ProjectAcceptanceRuleCatalog.PerformanceMemory, ProjectAcceptanceRuleCatalog.PerformanceLatency };
        var checks = package.Report.Categories.SelectMany(category => category.Checks).Where(check => keys.Contains(check.RuleKey)).ToList();
        row = Table(sheet, row, ["检查项", "状态", "检查摘要"],
            checks.Select(check => new[] { check.Name, ProjectAcceptanceDelivery.StatusLabel(check.Status), check.Summary }));
    }

    private static void WriteIssuesSheet(IXLWorksheet sheet, ProjectAcceptanceDeliveryPackage package)
    {
        var row = Title(sheet, "未解决问题清单", 11);
        row = Meta(sheet, row, 11,
        [
            ("项目名称", package.Report.ProjectName),
            ("报告编号", package.Report.Id),
            ("软件版本", package.Binding.SoftwareVersion),
            ("配置版本", package.Binding.ConfigVersion),
            ("总体结论", package.Report.Summary.ResultText),
            ("问题总数", package.Issues.Count.ToString(CultureInfo.InvariantCulture)),
            ("检查时间", ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)),
            ("说明", "包含全部异常、警告、未执行检查项与未通过/未执行的设备动作测试；未执行项不判为通过")
        ]);
        row++;
        row = Table(sheet, row,
            ["序号", "验收大类", "检查项", "级别", "问题标题", "详情", "对象类型", "对象编号", "对象名称", "定位链接", "状态"],
            package.Issues.Count == 0
                ? [new[] { "—", "", "", "通过", "未发现未解决问题", "", "", "", "", "", "通过" }]
                : package.Issues.Select(issue => new[]
                {
                    issue.Sequence.ToString(CultureInfo.InvariantCulture), issue.Category, issue.Check, issue.Level,
                    issue.Title, issue.Detail, issue.TargetType, issue.TargetId, issue.TargetName, issue.LinkPath, issue.Status
                }));
    }

    // -----------------------------------------------------------------------
    // PDF
    // -----------------------------------------------------------------------

    public static byte[] Pdf(ProjectAcceptanceDeliveryPackage package, string doc, string? fontPath)
    {
        var normalized = ProjectAcceptanceDelivery.NormalizeDocument(doc);
        var report = package.Report;
        using var typeface = ReportPdf.ResolveTypeface(fontPath);
        using var stream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Title = normalized == ProjectAcceptanceDelivery.DocAll
                ? $"项目交付验收材料包 - {report.ProjectName}"
                : $"{ProjectAcceptanceDelivery.DocumentTitle(normalized)} - {report.ProjectName}",
            Creator = "Scada",
            Producer = "Scada / SkiaSharp",
            Creation = DateTime.UtcNow
        };
        using var document = SKDocument.CreatePdf(stream, metadata);
        using var pdf = new PdfWriter(document, typeface, report);
        if (normalized == ProjectAcceptanceDelivery.DocAll)
        {
            pdf.NewPage("项目交付验收材料包");
            WriteCover(pdf, package);
            foreach (var (key, title) in ProjectAcceptanceDelivery.Documents)
            {
                pdf.NewPage(title);
                WritePdfDocument(pdf, package, key, title);
            }
        }
        else
        {
            var title = ProjectAcceptanceDelivery.DocumentTitle(normalized);
            pdf.NewPage(title);
            WritePdfDocument(pdf, package, normalized, title);
        }
        pdf.Complete();
        return stream.ToArray();
    }

    private static void WritePdfDocument(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string doc, string title)
    {
        switch (doc)
        {
            case ProjectAcceptanceDelivery.DocFat: WriteFatSatPdf(pdf, package, sat: false, title); break;
            case ProjectAcceptanceDelivery.DocSat: WriteFatSatPdf(pdf, package, sat: true, title); break;
            case ProjectAcceptanceDelivery.DocPoints: WritePointsPdf(pdf, package, title); break;
            case ProjectAcceptanceDelivery.DocAlarms: WriteAlarmsPdf(pdf, package, title); break;
            case ProjectAcceptanceDelivery.DocCommunication: WriteCommunicationPdf(pdf, package, title); break;
            case ProjectAcceptanceDelivery.DocPerformance: WritePerformancePdf(pdf, package, title); break;
            case ProjectAcceptanceDelivery.DocIssues: WriteIssuesPdf(pdf, package, title); break;
        }
    }

    private static void WriteCover(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package)
    {
        var report = package.Report;
        var binding = package.Binding;
        pdf.Paragraph($"项目名称：{report.ProjectName}", pdf.SubFont, pdf.Ink);
        pdf.Paragraph($"验收报告：{report.Id}    {ProjectAcceptanceService.PhaseLabel(report.Phase)}    总体结论：{report.Summary.ResultText}", pdf.SubFont, pdf.Ink);
        pdf.Paragraph($"软件版本：{binding.SoftwareVersion}    配置版本：{binding.ConfigVersion}", pdf.SubFont, pdf.Ink);
        pdf.Paragraph($"配置内容指纹：{(string.IsNullOrWhiteSpace(binding.ConfigContentHash) ? "（无）" : binding.ConfigContentHash)}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"配置指纹：{binding.ConfigHash}    快照指纹：{binding.SnapshotHash}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"结果指纹：{binding.ResultHash}    检查时间：{ProjectAcceptanceDelivery.TimeText(report.CheckedTs)}    检查人：{report.CheckedBy}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"检查统计：检查 {report.Summary.Checks} 项（通过 {report.Summary.Passed}，警告 {report.Summary.Warnings}，失败 {report.Summary.Failed}，未执行 {report.Summary.NotExecuted}，不适用 {report.Summary.NotApplicable}）；设备动作 {report.Summary.DeviceActions} 项（通过 {report.Summary.DeviceActionsPassed}，失败 {report.Summary.DeviceActionsFailed}，未执行 {report.Summary.DeviceActionsNotExecuted}）", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(10);
        pdf.Heading("材料目录");
        pdf.Table([40, 746], ["序号", "交付材料"],
            ProjectAcceptanceDelivery.Documents.Select((item, index) => new[]
            {
                (index + 1).ToString(CultureInfo.InvariantCulture), item.Title
            }), _ => null);
        pdf.Spacer(8);
        pdf.Paragraph("说明：本材料包由 SCADA 项目验收中心基于同一份验收报告与快照生成。只读检查一键执行；涉及设备动作的测试需独立授权与现场条件确认，未执行项不判为通过。验收结论与软件版本、配置版本及指纹绑定。",
            pdf.SmallFont, pdf.Muted);
    }

    private static void WriteFatSatPdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, bool sat, string title)
    {
        var report = package.Report;
        var binding = package.Binding;
        pdf.Paragraph($"项目名称：{report.ProjectName}    报告编号：{report.Id}    验收阶段：{ProjectAcceptanceService.PhaseLabel(report.Phase)}", pdf.SubFont, pdf.Ink);
        pdf.Paragraph($"软件版本：{binding.SoftwareVersion}    配置版本：{binding.ConfigVersion}    检查时间：{ProjectAcceptanceDelivery.TimeText(report.CheckedTs)}    检查人：{report.CheckedBy}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"配置内容指纹：{(string.IsNullOrWhiteSpace(binding.ConfigContentHash) ? "（无）" : binding.ConfigContentHash)}    配置指纹：{binding.ConfigHash}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"快照指纹：{binding.SnapshotHash}    结果指纹：{binding.ResultHash}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"总体结论：{report.Summary.ResultText}    检查 {report.Summary.Checks} 项（通过 {report.Summary.Passed}，警告 {report.Summary.Warnings}，失败 {report.Summary.Failed}，未执行 {report.Summary.NotExecuted}，不适用 {report.Summary.NotApplicable}）", pdf.SubFont, pdf.Ink);
        pdf.Spacer(6);
        pdf.Heading("一、验收检查结果");
        pdf.Table([70, 92, 46, 476, 52, 50], ["验收大类", "检查项", "状态", "检查摘要", "检查对象数", "异常数"],
            report.Categories.SelectMany(category => category.Checks.Select(check => new[]
            {
                category.Name, check.Name, ProjectAcceptanceDelivery.StatusLabel(check.Status), check.Summary,
                check.Examined.ToString(CultureInfo.InvariantCulture), check.Findings.Count.ToString(CultureInfo.InvariantCulture)
            })), cells => PdfFill(cells[2], pdf));

        pdf.Spacer(6);
        pdf.Heading("二、设备动作测试（独立授权与现场条件确认）");
        var actions = report.DeviceActions ?? [];
        pdf.Table([128, 118, 46, 256, 116, 62, 60], ["测试项", "对象", "状态", "说明", "授权编号 / 授权人", "现场确认人", "检查人"],
            actions.Count == 0
                ? [new[] { "无设备动作测试项", "", "", "", "", "", "" }]
                : actions.Select(action => new[]
                {
                    action.Name, $"{action.TargetType} {action.TargetId} {action.TargetName}".Trim(),
                    ProjectAcceptanceDelivery.StatusLabel(action.Status), action.Detail,
                    $"{action.AuthorizationId ?? "—"} / {action.AuthorizedBy ?? "—"}",
                    action.SiteConfirmedBy ?? "—", action.CheckedBy ?? "—"
                }), cells => PdfFill(cells[2], pdf));

        if (sat)
        {
            pdf.Spacer(6);
            pdf.Heading("三、现场条件确认记录");
            pdf.Table([138, 110, 70, 110, 80, 108, 170], ["测试项", "授权编号", "授权人", "现场条件确认", "现场确认人", "检查时间", "备注"],
                actions.Count == 0
                    ? [new[] { "无设备动作测试项", "", "", "", "", "", "" }]
                    : actions.Select(action => new[]
                    {
                        action.Name, action.AuthorizationId ?? "—", action.AuthorizedBy ?? "—",
                        action.SiteConfirmedBy is null ? "—" : "人员在场 / 设备安全 / 条件已核对",
                        action.SiteConfirmedBy ?? "—",
                        action.CheckedTs is long ts ? ProjectAcceptanceDelivery.TimeText(ts) : "—",
                        action.Status == ProjectAcceptanceStatus.NotExecuted ? "未执行：待独立授权与现场条件确认" : action.Detail
                    }), cells => PdfFill(cells[2], pdf));
        }

        pdf.Spacer(6);
        pdf.Heading($"{(sat ? "四" : "三")}、未解决问题清单（共 {package.Issues.Count} 项）");
        pdf.Table([28, 52, 40, 112, 300, 130, 124], ["序号", "验收大类", "级别", "问题标题", "详情", "定位对象", "定位链接"],
            package.Issues.Select(issue => new[]
            {
                issue.Sequence.ToString(CultureInfo.InvariantCulture), issue.Category, issue.Level, issue.Title, issue.Detail,
                $"{issue.TargetType} {issue.TargetId} {issue.TargetName}".Trim(), issue.LinkPath
            }), cells => PdfFill(cells[2], pdf));

        pdf.Spacer(10);
        pdf.Paragraph("制造商（集成商）代表：________________    客户代表：________________    验收日期：________________", pdf.SubFont, pdf.Ink);
        pdf.Paragraph("本报告由 SCADA 项目验收中心自动生成；验收结论与软件版本、配置版本绑定，未执行项不判为通过。", pdf.SmallFont, pdf.Muted);
    }

    private static void WritePointsPdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string title)
    {
        pdf.Paragraph($"项目：{package.Report.ProjectName}    报告：{package.Report.Id}    软件版本：{package.Binding.SoftwareVersion}    配置版本：{package.Binding.ConfigVersion}    测点总数：{package.Points.Count}", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(4);
        pdf.Table([30, 76, 40, 58, 46, 96, 42, 32, 48, 44, 76, 44, 40, 114],
            ["编号", "测点名称", "类型", "设备", "区域", "地址/表达式", "数据类型", "读写", "归档", "质量", "采样时间", "有效期", "结论", "备注"],
            package.Points.Select(point => new[]
            {
                point.TagId.ToString(CultureInfo.InvariantCulture), point.Name, point.Kind, point.DeviceName, point.Area,
                point.Address, point.DataType, point.Writable, point.Archive, point.Quality, point.SampleTime,
                point.Validity, point.Conclusion, point.Note
            }), cells => PdfFill(cells[12], pdf));
    }

    private static void WriteAlarmsPdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string title)
    {
        pdf.Paragraph($"项目：{package.Report.ProjectName}    报告：{package.Report.Id}    软件版本：{package.Binding.SoftwareVersion}    配置版本：{package.Binding.ConfigVersion}", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(4);
        pdf.Heading($"一、报警规则检查（{package.AlarmRules.Count} 条）");
        pdf.Table([28, 50, 52, 42, 98, 32, 34, 44, 44, 44, 40, 42, 236],
            ["编号", "规则键", "测点", "类型", "条件", "等级", "延时(s)", "死区", "恢复延时", "响应(s)", "状态", "结论", "说明"],
            package.AlarmRules.Count == 0
                ? [new[] { "—", "尚未配置报警规则", "", "", "", "", "", "", "", "", "", "", "" }]
                : package.AlarmRules.Select(rule => new[]
                {
                    rule.RuleId.ToString(CultureInfo.InvariantCulture), rule.Key, rule.TagName, rule.Type, rule.Condition, rule.Level,
                    rule.DelaySec.ToString(CultureInfo.InvariantCulture), rule.RecoverDeadband.ToString("0.###", CultureInfo.InvariantCulture),
                    rule.OffDelaySec.ToString(CultureInfo.InvariantCulture), rule.ResponseTimeSec.ToString(CultureInfo.InvariantCulture),
                    rule.State, rule.Result, rule.Note
                }), cells => PdfFill(cells[11], pdf));
        pdf.Spacer(6);
        pdf.Heading($"二、报警事件测试记录（最近 {package.AlarmEvents.Count} 条）");
        pdf.Table([28, 34, 50, 34, 118, 78, 78, 78, 44, 52, 44, 102, 46],
            ["编号", "规则", "测点", "等级", "报警信息", "触发时间", "恢复时间", "确认时间", "确认人", "状态", "持续", "响应", "来源"],
            package.AlarmEvents.Count == 0
                ? [new[] { "—", "尚无报警事件记录", "", "", "", "", "", "", "", "", "", "", "" }]
                : package.AlarmEvents.Select(evt => new[]
                {
                    evt.EventId.ToString(CultureInfo.InvariantCulture), evt.RuleId, evt.TagName, evt.Level, evt.Message,
                    evt.StartTime, evt.EndTime, evt.AckTime, evt.AckUser, evt.State, evt.Duration, evt.Response, evt.Source
                }), _ => null);
    }

    private static void WriteCommunicationPdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string title)
    {
        var devices = package.Devices;
        pdf.Paragraph($"项目：{package.Report.ProjectName}    报告：{package.Report.Id}    软件版本：{package.Binding.SoftwareVersion}    配置版本：{package.Binding.ConfigVersion}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"设备总数 {devices.Count}，已启用 {devices.Count(d => d.Enabled == "已启用")}，在线 {devices.Count(d => d.Online == "在线")}，离线 {devices.Count(d => d.Online == "离线")}，未上报 {devices.Count(d => d.Online == "未上报")}", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(4);
        pdf.Table([26, 64, 42, 46, 90, 34, 34, 76, 34, 34, 34, 34, 42, 108, 88],
            ["编号", "设备名称", "区域", "协议", "端点", "启用", "在线", "最近轮询", "耗时ms", "周期ms", "超时ms", "失败", "结论", "最近错误", "说明"],
            devices.Select(device => new[]
            {
                device.DeviceId.ToString(CultureInfo.InvariantCulture), device.Name, device.Area, device.Protocol, device.Endpoint,
                device.Enabled, device.Online, device.LastPoll, device.LastCycleMs,
                device.PollIntervalMs.ToString(CultureInfo.InvariantCulture), device.TimeoutMs.ToString(CultureInfo.InvariantCulture),
                device.CommFailures.ToString(CultureInfo.InvariantCulture), device.Result, device.Error, device.Note
            }), cells => PdfFill(cells[12], pdf));
    }

    private static void WritePerformancePdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string title)
    {
        var performance = package.Performance;
        pdf.Paragraph($"项目：{package.Report.ProjectName}    报告：{package.Report.Id}    软件版本：{package.Binding.SoftwareVersion}    配置版本：{package.Binding.ConfigVersion}    检查时间：{ProjectAcceptanceDelivery.TimeText(package.Report.CheckedTs)}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"CPU 占用：{performance.CpuPercent:0.0}%（{performance.ProcessorCount} 核）    内存占用：{performance.MemoryUsedPercent:0.0}%（总 {FormatBytes(performance.MemoryTotalBytes)}，可用 {FormatBytes(performance.MemoryAvailableBytes)}）", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"数据磁盘 {performance.DataDiskRoot} 可用 {FormatBytes(performance.DataDiskFreeBytes)} / {FormatBytes(performance.DataDiskTotalBytes)}    历史磁盘 {performance.HistoryDiskRoot} 可用 {FormatBytes(performance.HistoryDiskFreeBytes)} / {FormatBytes(performance.HistoryDiskTotalBytes)}", pdf.SmallFont, pdf.Ink);
        pdf.Paragraph($"采集延迟样本 {performance.LatencySamples} 个，平均 {performance.AverageCycleMs:0} ms，最大 {performance.MaxCycleMs:0} ms    验收耗时 {performance.DurationMs} 毫秒", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(6);
        pdf.Heading("一、设备采集延迟明细");
        pdf.Table([45, 170, 50, 50, 110, 110, 110, 80],
            ["设备编号", "设备名称", "启用", "在线", "最近采集耗时(ms)", "轮询周期(ms)", "超时阈值(ms)", "通信失败次数"],
            performance.Devices.Select(device => new[]
            {
                device.DeviceId.ToString(CultureInfo.InvariantCulture), device.Name, device.Enabled ? "是" : "否",
                device.Online ? "在线" : "离线", device.LastCycleMs.ToString(CultureInfo.InvariantCulture),
                device.PollIntervalMs.ToString(CultureInfo.InvariantCulture), device.TimeoutMs.ToString(CultureInfo.InvariantCulture),
                device.CommFailures.ToString(CultureInfo.InvariantCulture)
            }), _ => null);
        pdf.Spacer(6);
        pdf.Heading("二、性能相关检查项");
        var keys = new[] { ProjectAcceptanceRuleCatalog.PerformanceCpu, ProjectAcceptanceRuleCatalog.PerformanceMemory, ProjectAcceptanceRuleCatalog.PerformanceLatency };
        pdf.Table([120, 50, 616], ["检查项", "状态", "检查摘要"],
            package.Report.Categories.SelectMany(category => category.Checks).Where(check => keys.Contains(check.RuleKey))
                .Select(check => new[] { check.Name, ProjectAcceptanceDelivery.StatusLabel(check.Status), check.Summary }),
            cells => PdfFill(cells[1], pdf));
    }

    private static void WriteIssuesPdf(PdfWriter pdf, ProjectAcceptanceDeliveryPackage package, string title)
    {
        pdf.Paragraph($"项目：{package.Report.ProjectName}    报告：{package.Report.Id}    软件版本：{package.Binding.SoftwareVersion}    配置版本：{package.Binding.ConfigVersion}    总体结论：{package.Report.Summary.ResultText}    问题 {package.Issues.Count} 项", pdf.SmallFont, pdf.Ink);
        pdf.Spacer(4);
        pdf.Table([26, 48, 62, 40, 108, 286, 110, 106],
            ["序号", "验收大类", "检查项", "级别", "问题标题", "详情", "定位对象", "定位链接"],
            package.Issues.Count == 0
                ? [new[] { "—", "", "", "通过", "未发现未解决问题", "", "", "" }]
                : package.Issues.Select(issue => new[]
                {
                    issue.Sequence.ToString(CultureInfo.InvariantCulture), issue.Category, issue.Check, issue.Level, issue.Title,
                    issue.Detail, $"{issue.TargetType} {issue.TargetId} {issue.TargetName}".Trim(), issue.LinkPath
                }), cells => PdfFill(cells[3], pdf));
    }

    private static SKPaint? PdfFill(string? status, PdfWriter pdf) => status switch
    {
        "不通过" or "异常" => pdf.FailFill,
        "警告" => pdf.WarnFill,
        "未执行" => pdf.PendingFill,
        "不适用" or "未启用" => pdf.NaFill,
        _ => null
    };

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024d):0.0} MB";
        return $"{bytes / (1024d * 1024d * 1024d):0.0} GB";
    }

    /// <summary>轻量 PDF 分页写入器：自动换行、跨页续表、页眉页脚与状态底色。</summary>
    private sealed class PdfWriter : IDisposable
    {
        private const float PageWidth = 842, PageHeight = 595, Margin = 28;
        private readonly SKDocument _document;
        private readonly SKFont _titleFont, _subFont, _smallFont, _boldFont, _sectionFont;
        private SKCanvas? _canvas;
        private string _heading = "";
        private int _pageNo;
        private float _y;

        public readonly SKFont SubFont;
        public readonly SKFont SmallFont;
        public readonly SKPaint Ink = new() { Color = SKColors.Black, IsAntialias = true };
        public readonly SKPaint Muted = new() { Color = new SKColor(0x55, 0x60, 0x70), IsAntialias = true };
        public readonly SKPaint HeaderFill = new() { Color = new SKColor(0xE8, 0xEE, 0xF7), Style = SKPaintStyle.Fill };
        public readonly SKPaint FailFill = new() { Color = new SKColor(0xFD, 0xE8, 0xE8), Style = SKPaintStyle.Fill };
        public readonly SKPaint WarnFill = new() { Color = new SKColor(0xFF, 0xF4, 0xDB), Style = SKPaintStyle.Fill };
        public readonly SKPaint PendingFill = new() { Color = new SKColor(0xFD, 0xEB, 0xD3), Style = SKPaintStyle.Fill };
        public readonly SKPaint NaFill = new() { Color = new SKColor(0xEE, 0xF1, 0xF5), Style = SKPaintStyle.Fill };
        private readonly SKPaint _grid = new() { Color = new SKColor(0xB0, 0xB8, 0xC4), StrokeWidth = 0.5f, Style = SKPaintStyle.Stroke };
        private readonly SKTypeface _typeface;
        private readonly ProjectAcceptanceReport _report;
        private bool _disposed;

        public PdfWriter(SKDocument document, SKTypeface typeface, ProjectAcceptanceReport report)
        {
            _document = document;
            _typeface = typeface;
            _report = report;
            _titleFont = new SKFont(typeface, 15);
            _subFont = new SKFont(typeface, 9.5f);
            _smallFont = new SKFont(typeface, 8f);
            _boldFont = new SKFont(typeface, 8f) { Embolden = true };
            _sectionFont = new SKFont(typeface, 9.5f) { Embolden = true };
            SubFont = _subFont;
            SmallFont = _smallFont;
        }

        public void NewPage(string heading)
        {
            EndPage();
            _heading = heading;
            _canvas = _document.BeginPage(PageWidth, PageHeight);
            _pageNo++;
            _canvas.DrawText(heading, Margin, Margin + 13, SKTextAlign.Left, _titleFont, Ink);
            _canvas.DrawText($"第 {_pageNo} 页 · 报告 {_report.Id} · 软件 {_report.ProductVersion} · 配置 {_report.ConfigVersion}",
                PageWidth - Margin, PageHeight - Margin / 2, SKTextAlign.Right, _smallFont, Muted);
            _canvas.DrawLine(Margin, Margin + 20, PageWidth - Margin, Margin + 20, _grid);
            _y = Margin + 36;
        }

        private void EndPage()
        {
            if (_canvas is null) return;
            _document.EndPage();
            _canvas = null;
        }

        public void Complete()
        {
            EndPage();
            _document.Close();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _titleFont.Dispose();
            _subFont.Dispose();
            _smallFont.Dispose();
            _boldFont.Dispose();
            _sectionFont.Dispose();
            Ink.Dispose();
            Muted.Dispose();
            HeaderFill.Dispose();
            FailFill.Dispose();
            WarnFill.Dispose();
            PendingFill.Dispose();
            NaFill.Dispose();
            _grid.Dispose();
        }

        private float UsableWidth => PageWidth - Margin * 2;

        public void Spacer(float height) => _y += height;

        public void Heading(string text)
        {
            EnsureSpace(28);
            _canvas!.DrawText(text, Margin, _y + 10, SKTextAlign.Left, _sectionFont, Ink);
            _y += 20;
        }

        public void Paragraph(string text, SKFont font, SKPaint paint, float? maxWidth = null)
        {
            var width = maxWidth ?? UsableWidth;
            var lines = Wrap(text, font, width);
            EnsureSpace(lines.Count * (font.Size + 4) + 4);
            foreach (var line in lines)
            {
                _canvas!.DrawText(line, Margin, _y + font.Size, SKTextAlign.Left, font, paint);
                _y += font.Size + 4;
            }
        }

        public void Table(float[] weights, string[] headers, IEnumerable<string[]> rows, Func<string[], SKPaint?> fillForRow)
        {
            var total = weights.Sum();
            var widths = weights.Select(weight => weight / total * UsableWidth).ToArray();
            DrawRow(widths, headers, _boldFont, HeaderFill, bold: true);
            foreach (var row in rows)
            {
                var cells = Enumerable.Range(0, headers.Length).Select(index => index < row.Length ? row[index] ?? "" : "").ToArray();
                DrawRow(widths, cells, _smallFont, fillForRow(cells), bold: false);
            }
            _y += 5;
        }

        private void DrawRow(float[] widths, string[] cells, SKFont font, SKPaint? fill, bool bold)
        {
            const float padding = 3, lineHeight = 11f;
            var wrapped = cells.Select((cell, index) => Wrap(cell, font, Math.Max(8, widths[index] - 5))).ToList();
            var maxLines = wrapped.Max(lines => lines.Count);
            var rowHeight = Math.Max(lineHeight + padding * 2, maxLines * lineHeight + padding * 2);
            if (_y + rowHeight > PageHeight - Margin - 12)
            {
                var currentHeading = _heading;
                NewPage(currentHeading + "（续）");
                if (bold) DrawRow(widths, cells, font, fill, bold);
            }
            var canvas = _canvas!;
            if (fill is not null) canvas.DrawRect(Margin, _y, widths.Sum(), rowHeight, fill);
            var x = Margin;
            for (var i = 0; i < cells.Length; i++)
            {
                canvas.DrawRect(x, _y, widths[i], rowHeight, _grid);
                for (var line = 0; line < wrapped[i].Count; line++)
                {
                    canvas.DrawText(wrapped[i][line], x + 3, _y + padding + lineHeight * (line + 0.78f),
                        SKTextAlign.Left, bold ? _boldFont : font, Ink);
                }
                x += widths[i];
            }
            _y += rowHeight;
        }

        private void EnsureSpace(float needed)
        {
            if (_y + needed <= PageHeight - Margin - 12) return;
            NewPage(_heading + "（续）");
        }

        private static List<string> Wrap(string? text, SKFont font, float maxWidth)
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
    }
}

