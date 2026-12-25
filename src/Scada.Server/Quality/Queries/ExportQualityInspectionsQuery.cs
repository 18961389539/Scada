using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Infrastructure.Query;
using Scada.Server.Localization;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;
using Scada.Server.Quality.Services;
using Scada.Server.Reports;

namespace Scada.Server.Quality.Queries;

public static class ExportQualityInspectionsQuery
{
    public static async Task<IResult> ExecuteAsync(
        string? format, string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
        int? areaId, int? deviceId, int? productId, int? processUnitId, long? from, long? to,
        bool? dispositionOpen, bool? dispositionOverdue, bool? allTime, bool? background,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IOptions<ScadaSettings> settings, ExportJobService jobs, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var filter = QualityQuery.From(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
            productId, processUnitId, from, to, false, null, now, allTime == true);
        if (!filter.AllTime)
        {
            if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
            if (filter.To - filter.From > 365L * 24 * 3600_000)
                return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
        }
        IQueryable<Scada.Core.Entities.QualityInspection> QueryFor(RuntimeDbContext target)
        {
            var q = AreaVisibility.WhereAreaVisible(QualityQuery.Apply(target.QualityInspections.AsNoTracking(), filter),
                access, x => x.AreaId, Permission.View);
            if (dispositionOpen == true || dispositionOverdue == true)
            {
                var openIds = target.QualityDispositions.AsNoTracking()
                .Where(x => x.Status != QualityDispositionStatus.Closed);
                if (dispositionOverdue == true)
                    openIds = openIds.Where(x => x.DueTs != null && x.DueTs < now);
                q = q.Where(x => openIds.Any(d => d.InspectionId == x.Id));
            }
            return q;
        }
        var query = QueryFor(runtime);
        var allScopeQuery = AreaVisibility.WhereAreaVisible(
            QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter with { AllTime = true }),
            access, x => x.AreaId, Permission.View);

        var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
        var summary = await QualitySummaryBuilder.BuildAsync(db, runtime, query, allScopeQuery,
            filter.From, filter.To, zone, ct);
        var total = summary.Total;
        var locale = Localizer.RequestLocale(http);
        var title = Localizer.T("质量检验", locale);
        var stamp = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("yyyy-MM-dd HH:mm:ss");
        var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
        var fileName = $"quality-{DateTime.UtcNow:yyyyMMddHHmmss}.{(pdf ? "pdf" : "xlsx")}";
        const string contentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        var limit = Math.Min(QualityExport.MaxRecords, jobs.MaxExportRows);
        var estimated = background == true ? (int?)null : (int)Math.Min(total, int.MaxValue);
        var actorId = http.User.GetUserId();
        var actorName = http.User.GetUserName();
        var requestedFormat = pdf ? "pdf" : "xlsx";

        async Task<byte[]> BuildAsync(ExportJobContext ctx, CancellationToken token)
        {
            await using var exportDb = await factory.CreateDbContextAsync(token);
            await using var exportRuntime = await runtimeFactory.CreateDbContextAsync(token);
            var query = QueryFor(exportRuntime);
            var views = new List<Scada.Server.Quality.Dtos.QualityInspectionView>();
            var chunk = jobs.ChunkSize;
            for (var offset = 0; offset < limit; offset += chunk)
            {
                var rows = await query.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                    .Skip(offset).Take(chunk).ToListAsync(token);
                if (rows.Count == 0) break;
                views.AddRange(await QualityMapper.ViewManyAsync(exportDb, exportRuntime, rows, token));
                ctx.Report(views.Count, estimated);
                if (rows.Count < chunk || views.Count >= limit) break;
                await Task.Delay(5, token);
            }
            if (views.Count > limit) views.RemoveRange(limit, views.Count - limit);
            var truncated = total > views.Count;
            var sections = QualityExport.Sections(summary, views, truncated, zone, locale);
            var bytes = pdf
                ? OeeExport.Pdf(title, sections, settings.Value.ReportFontPath, Localizer.T($"生成于 {stamp}", locale))
                : OeeExport.Xlsx(title, sections);
            exportRuntime.OperationLogs.Add(new Scada.Core.Entities.OperationLog
            {
                UserId = actorId, UserName = actorName, Ts = ScadaTime.NowMs(),
                Action = "导出质量检验", TargetType = "QualityInspection", Result = "成功",
                Details = System.Text.Json.JsonSerializer.Serialize(new { format = requestedFormat, from = filter.From, to = filter.To, total, truncated })
            });
            await exportRuntime.SaveChangesAsync(token);
            return bytes;
        }

        return await jobs.DispatchAsync(http, "quality", fileName, pdf ? "application/pdf" : contentType,
            estimated, BuildAsync, background, ct);
    }
}
