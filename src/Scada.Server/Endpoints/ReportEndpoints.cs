using ClosedXML.Excel;
using System.Globalization;
using Scada.Core.Interfaces;
using Scada.Core.Security;
using Scada.Engine.Reports;
using Scada.Server.Services;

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
            return await ExportAsync(reportService, config, reportType, ids, fromMs, toMs, Scada.Server.Localization.Localizer.RequestLocale(http), cancellationToken);
        }).WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);
    }

    private static async Task<IResult> ExportAsync(
        ReportService reportService,
        IConfigSnapshot config,
        string type,
        int[] ids,
        long from,
        long to,
        string locale,
        CancellationToken cancellationToken)
    {
        string L(string text) => Scada.Server.Localization.Localizer.T(text, locale);
        var report = await reportService.BuildWithPlaceholdersAsync(type, ids, from, to, cancellationToken);
        using var workbook = new XLWorkbook();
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
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return Results.File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"report_{type}_{DateTime.Now:yyyyMMddHHmmss}.xlsx");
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
