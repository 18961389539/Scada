using ClosedXML.Excel;
using System.Globalization;
using Scada.Core.Interfaces;
using Scada.Core.Security;
using Scada.Engine.Reports;
using Scada.Server.Services;

// 评审项 09：报表导出内存/行数上限。导出前先按时间跨度估算行数与内存占用，超限直接返回明确错误，
// 避免一次导出把工作簿、DataTable 与序列化副本同时堆在内存里。生成后写临时文件并以 FileStream 流式返回，
// 不再经过 MemoryStream + ToArray 的整份内存拷贝。
namespace Scada.Server.Endpoints;

public static class ReportEndpoints
{
    public static void MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/reports");

        group.MapGet("", async (
            string? type,
            string? from,
            string? to,
            string? tagIds,
            HttpContext http,
            ReportService reportService,
            CancellationToken cancellationToken) =>
        {
            var error = ResolveRange(reportService.Zone, type, from, to, out var reportType, out var fromMs, out var toMs);
            if (error is not null)
            {
                return EndpointHelpers.BadRequest(error);
            }

            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0)
            {
                return EndpointHelpers.BadRequest("请指定 tagIds");
            }

            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.Report, AccessAction.Read, "查询报表") is { } denied) return denied;
            var report = await reportService.BuildWithPlaceholdersAsync(reportType, ids, fromMs, toMs, cancellationToken);
            return Results.Ok(report);
        }).WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<ReportResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);

        group.MapGet("/export", async (
            string? type,
            string? from,
            string? to,
            string? tagIds,
            HttpContext http,
            ReportService reportService,
            IConfigSnapshot config,
            CostControlService cost,
            CancellationToken cancellationToken) =>
        {
            var error = ResolveRange(reportService.Zone, type, from, to, out var reportType, out var fromMs, out var toMs);
            if (error is not null)
            {
                return EndpointHelpers.BadRequest(error);
            }

            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0)
            {
                return EndpointHelpers.BadRequest("请指定 tagIds");
            }

            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.Report, AccessAction.Export, "导出报表") is { } denied) return denied;
            return await ExportAsync(reportService, config, cost, reportType, ids, fromMs, toMs, Scada.Server.Localization.Localizer.RequestLocale(http), cancellationToken);
        }).WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);
    }

    private static async Task<IResult> ExportAsync(
        ReportService reportService,
        IConfigSnapshot config,
        CostControlService cost,
        string type,
        int[] ids,
        long from,
        long to,
        string locale,
        CancellationToken cancellationToken)
    {
        string L(string text) => Scada.Server.Localization.Localizer.T(text, locale);
        var options = cost.Options;
        // 报表按小时聚合点展开：先按跨度估算行数，避免在生成工作簿前就把内存和 CPU 用满。
        var spanHours = Math.Max(1, (long)Math.Ceiling((to - from) / 3_600_000.0));
        var estimatedRows = (long)ids.Length * (spanHours + 1);
        var maxRows = Math.Max(1, options.ExportMaxRows);
        if (estimatedRows > maxRows)
        {
            return ApiProblem.BadRequest(
                $"报表导出行数估算为 {estimatedRows} 行，超过上限 {maxRows} 行，请缩小时间范围或减少测点",
                issues: null, code: "export_row_limit_exceeded",
                ("estimatedRows", estimatedRows), ("limit", maxRows));
        }
        var estimatedBytes = estimatedRows * Math.Max(512, options.ExportBytesPerRowEstimate);
        var budgetMb = Math.Max(1, options.ExportMemoryBudgetMb);
        var budgetBytes = (long)budgetMb * 1024 * 1024;
        if (estimatedBytes > budgetBytes)
        {
            var estimatedMb = (long)Math.Ceiling(estimatedBytes / 1024.0 / 1024.0);
            return ApiProblem.BadRequest(
                $"报表导出预计占用约 {estimatedMb} MB 内存，超过预算 {budgetMb} MB，请缩小时间范围或减少测点",
                issues: null, code: "export_memory_budget_exceeded",
                ("estimatedMb", estimatedMb), ("budgetMb", budgetMb));
        }

        var report = await reportService.BuildWithPlaceholdersAsync(type, ids, from, to, cancellationToken);
        var actualRows = report.Series.Sum(series => Math.Max(1, series.Points.Count));
        if (actualRows > maxRows)
        {
            return ApiProblem.BadRequest(
                $"报表导出行数 {actualRows} 行超过上限 {maxRows} 行，请缩小时间范围或减少测点",
                issues: null, code: "export_row_limit_exceeded",
                ("rows", actualRows), ("limit", maxRows));
        }

        var fileName = $"report_{type}_{DateTime.Now:yyyyMMddHHmmss}.xlsx";
        var exportDirectory = Path.Combine(Path.GetTempPath(), "scada-exports");
        Directory.CreateDirectory(exportDirectory);
        var path = Path.Combine(exportDirectory, $"report_{type}_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.Worksheets.Add(L("报表"));
                var headers = new[] { "时间", "测点", "平均值", "最小值", "最大值", "样本数" }.Select(L).ToArray();
                for (var i = 0; i < headers.Length; i++)
                {
                    sheet.Cell(1, i + 1).Value = headers[i];
                }

                sheet.Row(1).Style.Font.Bold = true;
                sheet.SheetView.FreezeRows(1);

                var row = 2;
                foreach (var series in report.Series)
                {
                    var name = TagName(config, series.TagId);
                    // 无有效样本的测点也保留一行：数值留空，样本数写明原因，避免“测点被静默丢掉”。
                    if (series.Points.Count == 0)
                    {
                        sheet.Cell(row, 2).Value = name;
                        sheet.Cell(row, 6).Value = NoDataText(series.NoDataReason, L);
                        row++;
                        continue;
                    }

                    foreach (var point in series.Points)
                    {
                        sheet.Cell(row, 1).Value = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(point.Ts), reportService.Zone).DateTime;
                        sheet.Cell(row, 1).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
                        sheet.Cell(row, 2).Value = name;
                        sheet.Cell(row, 3).Value = point.Avg;
                        sheet.Cell(row, 4).Value = point.Min;
                        sheet.Cell(row, 5).Value = point.Max;
                        sheet.Cell(row, 6).Value = point.Count;
                        row++;
                    }
                }

                sheet.Columns().AdjustToContents();
                // 直接落盘到临时文件；随后用 DeleteOnClose 的文件流返回，避免 MemoryStream + ToArray 的双份拷贝。
                workbook.SaveAs(path);
            }
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                16 * 1024, FileOptions.DeleteOnClose | FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Results.File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string TagName(IConfigSnapshot config, int tagId)
    {
        if (!config.TryGetTag(tagId, out var tag)) return $"#{tagId}";
        if (tag.DeviceId is int deviceId && config.TryGetDevice(deviceId, out var device)) return $"{device.Name} / {tag.Name}";
        return tag.Name;
    }

    private static string NoDataText(string? reason, Func<string, string> localize) => reason switch
    {
        "simulated" => localize("仅仿真写入，无有效样本"),
        "badQuality" => localize("仅坏质量样本"),
        _ => localize("无有效样本")
    };

    private static string? ResolveRange(TimeZoneInfo zone, string? type, string? from, string? to, out string reportType, out long fromMs, out long toMs)
    {
        reportType = string.Equals(type, "monthly", StringComparison.OrdinalIgnoreCase) ? "monthly" : "daily";
        // 默认范围按工厂时区（ShiftTimeZone）的本地零点划界，与页面、Excel、报表中心归日口径一致。
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
        var defaultFrom = reportType == "monthly" ? new DateTime(localNow.Year, localNow.Month, 1) : localNow.Date;
        var defaultTo = reportType == "monthly" ? defaultFrom.AddMonths(1) : defaultFrom.AddDays(1);

        fromMs = ParseFactoryTime(from, zone, ReportPeriods.ToUtc(defaultFrom, zone));
        toMs = ParseFactoryTime(to, zone, ReportPeriods.ToUtc(defaultTo, zone));
        if (toMs <= fromMs)
        {
            return "结束时间必须晚于开始时间";
        }

        return null;
    }

    // 页面传来的日期按工厂时区解释（yyyy-MM-dd / yyyy-MM / yyyy-MM-ddTHH:mm），
    // 显式时刻（毫秒数或带 Z/偏移的 ISO）按其本身含义处理，保证两端对“同一天”理解一致。
    private static long ParseFactoryTime(string? value, TimeZoneInfo zone, long fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)) return ms;
        if (value.EndsWith('Z') || value.Contains('+') || value.Contains("GMT", StringComparison.OrdinalIgnoreCase))
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)
                ? instant.ToUnixTimeMilliseconds()
                : fallback;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? ReportPeriods.ToUtc(local, zone)
            : fallback;
    }
}
