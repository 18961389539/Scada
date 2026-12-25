using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Localization;
using Scada.Server.Oee.Validators;
using Scada.Server.Oee.Services;
using Scada.Server.Reports;
using Scada.Server.Services;

namespace Scada.Server.Oee.Queries;

public static class OeeAnalyticsQueries
{
    public static async Task<IResult> AnalyticsAsync(string? from, string? to, int? areaId, int? lineId,
        int? productId, int? shiftId, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeService oee, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var filter = await OeeQueryService.FilterAsync(access, f, from, to, areaId, lineId, ScadaTime.NowMs(), ct);
        if (filter.NotFound) return Results.NotFound();
        if (filter.BadRequest is not null) return EndpointHelpers.BadRequest(filter.BadRequest);
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        return Results.Ok(await oee.AnalyzeAsync(filter.From, filter.To, filter.LineIds.ToList(), productId, shiftId, ScadaTime.NowMs(), th, ct));
    }

    public static async Task<IResult> LossAnalysisAsync(string? from, string? to, int? areaId, int? lineId,
        int? productId, int? shiftId, string? compareFrom, string? compareTo, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeService oee, OeeLossService loss, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var filter = await OeeQueryService.FilterAsync(access, f, from, to, areaId, lineId, ScadaTime.NowMs(), ct);
        if (filter.NotFound) return Results.NotFound();
        if (filter.BadRequest is not null) return EndpointHelpers.BadRequest(filter.BadRequest);
        var hasCf = !string.IsNullOrWhiteSpace(compareFrom);
        var hasCt = !string.IsNullOrWhiteSpace(compareTo);
        if (hasCf != hasCt) return EndpointHelpers.BadRequest("对比区间须同时提供开始和结束时间");
        long? cf = null, cto = null;
        if (hasCf)
        {
            cf = EndpointHelpers.ParseTime(compareFrom, 0);
            cto = EndpointHelpers.ParseTime(compareTo, 0);
            if (cf <= 0 || cto <= 0 || cto <= cf || cto - cf > OeeRules.MaxRangeMs)
                return EndpointHelpers.BadRequest("对比区间须有效且不超过 366 天");
        }
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var report = await loss.AnalyzeAsync(filter.From, filter.To, filter.LineIds.ToList(), productId, shiftId,
            ScadaTime.NowMs(), th, ct, cf, cto);
        return Results.Ok(report);
    }

    public static async Task<IResult> ExportAsync(string? format, string? from, string? to, int? areaId,
        int? lineId, int? productId, int? shiftId, HttpContext http, IDbContextFactory<ConfigDbContext> f,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, OeeService oee, IOptions<ScadaSettings> options, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var filter = await OeeQueryService.FilterAsync(access, f, from, to, areaId, lineId, ScadaTime.NowMs(), ct);
        if (filter.NotFound) return Results.NotFound();
        if (filter.BadRequest is not null) return EndpointHelpers.BadRequest(filter.BadRequest);
        var th = (await oee.GetThresholdsAsync(ct)).Thresholds;
        var report = await oee.AnalyzeAsync(filter.From, filter.To, filter.LineIds.ToList(), productId, shiftId,
            ScadaTime.NowMs(), th, ct);
        var locale = Localizer.RequestLocale(http);
        var title = Localizer.T("OEE 生产统计", locale);
        var sections = OeeExport.Sections(report, oee.Zone, locale);
        var stamp = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, oee.Zone).ToString("yyyy-MM-dd HH:mm:ss");
        var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
        var bytes = pdf
            ? OeeExport.Pdf(title, sections, options.Value.ReportFontPath, Localizer.T($"生成于 {stamp}", locale))
            : OeeExport.Xlsx(title, sections);
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(),
            Action = "导出 OEE 分析", Result = "成功", TargetType = "Oee",
            Details = JsonSerializer.Serialize(new { format = pdf ? "pdf" : "xlsx", from = filter.From, to = filter.To, areaId, lineId })
        });
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        var fileName = $"oee-{DateTime.UtcNow:yyyyMMddHHmmss}.{(pdf ? "pdf" : "xlsx")}";
        return Results.File(bytes, pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    public static IResult GetShiftTimeZone(ShiftTimeZoneService zones) => Results.Ok(zones.Get());

    public static async Task<IResult> GetThresholdsAsync(OeeService oee, CancellationToken ct)
    {
        var (th, rev) = await oee.GetThresholdsAsync(ct);
        return Results.Ok(new { thresholds = th, revision = rev, defaults = oee.Defaults() });
    }

    public static async Task<IResult> GetRollupsAsync(IDbContextFactory<RuntimeDbContext> runtime, CancellationToken ct)
    {
        await using var db = await runtime.CreateDbContextAsync(ct);
        var state = await db.OeeRollupStates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        var minutes = await db.OeeRollups.CountAsync(x => x.Granularity == OeeRollup.Minute, ct);
        var hours = await db.OeeRollups.CountAsync(x => x.Granularity == OeeRollup.Hour, ct);
        var days = await db.OeeRollups.CountAsync(x => x.Granularity == OeeRollup.Day, ct);
        return Results.Ok(new { state, minutes, hours, days });
    }
}
