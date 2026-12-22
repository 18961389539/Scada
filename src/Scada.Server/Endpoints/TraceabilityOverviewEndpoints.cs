using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Traceability;
using Scada.Server.Auth;
using Scada.Server.Reports;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record TraceabilityMaterialLotBindRequest(
    string LotNo, string Sn, int? AreaId = null, string? MaterialCode = null, string? MaterialName = null,
    string? Supplier = null, int? JobId = null, string? StationName = null, double? Quantity = null,
    string? Unit = null, string? Note = null, long? BoundTs = null);

public static class TraceabilityOverviewEndpoints
{
    public static void MapTraceabilityOverviewEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/sn/{sn}/overview", async Task<IResult> (string sn, int? curveWindowSec, HttpContext http,
            TraceabilityProductOverviewService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(sn) || sn.Length > 200) return ApiProblem.BadRequest("序列号无效。");
            if (curveWindowSec is < 5 or > 600) return ApiProblem.BadRequest("曲线时间窗口须为 5～600 秒。");
            var access = await http.GetAccessAsync();
            var areas = access.AreasWith(Permission.View)?.ToArray();
            var overview = await service.GetOverviewAsync(sn.Trim(), areas, ct, curveWindowSec ?? 60);
            return TypedResults.Ok(overview);
        }).WithName("GetTraceabilityProductOverview")
            .WithSummary("Aggregate the complete production lifecycle of one product SN: model, material lots, stations, PLC parameters, vision/quality results, test curves, operators, recipe versions, alarms and rework/retest records.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityProductOverview>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/material-lots", async Task<IResult> (string? search, int? page, int? pageSize, HttpContext http,
            TraceabilityProductOverviewService service, CancellationToken ct) =>
        {
            if (search?.Length > 100) return ApiProblem.BadRequest("原材料批次搜索词过长。");
            if (page is < 1 || pageSize is < 1 or > 100) return ApiProblem.BadRequest("分页参数无效。");
            var access = await http.GetAccessAsync();
            var areas = access.AreasWith(Permission.View)?.ToArray();
            return TypedResults.Ok(await service.ListLotsAsync(search, areas, page ?? 1, pageSize ?? 20, ct));
        }).WithName("ListTraceabilityMaterialLots")
            .WithSummary("List raw-material lots with affected product counts. Results are scoped to visible areas.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityMaterialLotPage>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/material-lots/{lotNo}/products", async Task<IResult> (string lotNo, int? page, int? pageSize,
            HttpContext http, TraceabilityProductOverviewService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(lotNo) || lotNo.Length > 100) return ApiProblem.BadRequest("原材料批次号无效。");
            if (page is < 1 || pageSize is < 1 or > 100) return ApiProblem.BadRequest("分页参数无效。");
            var access = await http.GetAccessAsync();
            var areas = access.AreasWith(Permission.View)?.ToArray();
            var result = await service.GetLotAffectedProductsAsync(lotNo.Trim(), areas, page ?? 1, pageSize ?? 20, ct);
            if (result is null) return ApiProblem.NotFound("原材料批次不存在或无权访问。");
            return TypedResults.Ok(result);
        }).WithName("GetTraceabilityLotAffectedProducts")
            .WithSummary("Reverse lookup: list all affected products bound to one raw-material lot, scoped to visible areas.")
            .WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<TraceabilityLotAffectedProductsView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/material-lots/bind", async Task<IResult> (TraceabilityMaterialLotBindRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TraceabilityProductOverviewService service, CancellationToken ct) =>
        {
            if (request is null) return ApiProblem.BadRequest("绑定请求无效。");
            var lotNo = request.LotNo?.Trim() ?? "";
            var sn = request.Sn?.Trim() ?? "";
            if (lotNo.Length is < 1 or > 100 || sn.Length is < 1 or > 200) return ApiProblem.BadRequest("绑定请求无效。");
            if (request.MaterialCode?.Trim().Length > 100 || request.MaterialName?.Trim().Length > 200
                || request.Supplier?.Trim().Length > 200 || request.StationName?.Trim().Length > 100
                || request.Unit?.Trim().Length > 20 || request.Note?.Trim().Length > 500)
                return ApiProblem.BadRequest("绑定请求无效。");
            if (request.Quantity is double quantity && (!double.IsFinite(quantity) || quantity < 0 || quantity > 1_000_000_000))
                return ApiProblem.BadRequest("投料数量无效。");
            if (request.BoundTs is <= 0) return ApiProblem.BadRequest("绑定时间无效。");
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var normalizedSn = TraceabilityCapture.NormalizeTextSn(sn).Normalized;
            var areaId = request.AreaId ?? 0;
            TraceabilityJob? job = null;
            if (request.JobId is int jobId)
            {
                job = await db.TraceabilityJobs.AsNoTracking().FirstOrDefaultAsync(row => row.Id == jobId, ct);
                if (job is null) return ApiProblem.BadRequest("追溯任务不存在。");
                if (areaId == 0)
                {
                    var triggerDeviceId = await db.Tags.AsNoTracking().Where(row => row.Id == job.TriggerTagId)
                        .Select(row => row.DeviceId).FirstOrDefaultAsync(ct);
                    if (triggerDeviceId is int deviceId)
                        areaId = await db.Devices.AsNoTracking().Where(row => row.Id == deviceId)
                            .Select(row => row.AreaId).FirstOrDefaultAsync(ct);
                }
            }
            if (areaId == 0)
            {
                areaId = await runtime.QualitySnBindings.AsNoTracking().Where(row => row.Sn == normalizedSn && row.Active)
                    .OrderByDescending(row => row.UpdatedTs)
                    .Select(row => row.AreaId).FirstOrDefaultAsync(ct);
            }
            if (areaId == 0) areaId = Area.DefaultId;
            if (!await db.Areas.AsNoTracking().AnyAsync(row => row.Id == areaId, ct))
                return ApiProblem.BadRequest("区域不存在。");
            if (!access.Has(Permission.Control, areaId))
                return await Audit.ForbidAsync(http, "绑定原材料批次", $"无权操作区域 #{areaId}", "Area", areaId);
            if (job is not null && !access.CanTag(Permission.Control, job.TriggerTagId))
                return await Audit.ForbidAsync(http, "绑定原材料批次", "无权操作该追溯任务", "TraceabilityJob", job.Id);

            var userName = http.User.GetUserName();
            var outcome = await service.BindMaterialLotAsync(new TraceabilityMaterialBindInput(
                lotNo, normalizedSn, areaId, request.MaterialCode, request.MaterialName, request.Supplier,
                request.JobId, job?.Name ?? request.StationName, request.Quantity, request.Unit,
                userName, "Manual", request.Note, request.BoundTs, userName),
                id => access.Has(Permission.Control, id), ct);
            if (outcome.Status == "forbidden")
                return await Audit.ForbidAsync(http, "绑定原材料批次", "无权访问原材料批次所属区域", "TraceabilityMaterialLot", lotNo);
            if (outcome.Status != "ok" || outcome.Binding is not { } binding)
                return ApiProblem.BadRequest("绑定请求无效。");
            runtime.OperationLogs.Add(Audit.Change(http, "绑定原材料批次", "TraceabilityMaterialBinding", binding.Id, null,
                new { binding.Sn, binding.LotNo, binding.AreaId, binding.JobId, binding.Quantity, binding.Unit, binding.Operator }));
            await runtime.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/traceability/material-lots/{Uri.EscapeDataString(binding.LotNo)}/products", binding);
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite()
            .Produces<TraceabilityMaterialBindingView>(StatusCodes.Status201Created)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);

        group.MapGet("/sn/{sn}/report", async Task<IResult> (string sn, string? format, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, TraceabilityProductOverviewService service,
            IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(sn) || sn.Length > 200) return ApiProblem.BadRequest("序列号无效。");
            var normalizedFormat = (format ?? "pdf").Trim().ToLowerInvariant();
            if (normalizedFormat is not ("pdf" or "xlsx")) return ApiProblem.BadRequest("导出格式仅支持 pdf 或 xlsx。");
            var access = await http.GetAccessAsync();
            var areas = access.AreasWith(Permission.View)?.ToArray();
            var overview = await service.GetOverviewAsync(sn.Trim(), areas, ct);
            if (!overview.Found) return ApiProblem.NotFound("未找到该序列号的生产记录。");
            var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
            var sections = TraceabilityReportBuilder.Sections(overview, zone);
            var stamp = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("yyyy-MM-dd HH:mm:ss");
            var title = $"单件产品质量报告 - {overview.Sn}";
            var pdf = normalizedFormat == "pdf";
            var bytes = pdf
                ? OeeExport.Pdf(title, sections, settings.Value.ReportFontPath, $"生成于 {stamp}")
                : OeeExport.Xlsx(title, sections);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(Audit.Change(http, "导出单件质量报告", "TraceabilityProductOverview", null, null,
                new { sn = overview.Sn, format = normalizedFormat, overview.Summary.StationCount, overview.Summary.RecordCount }));
            await runtime.SaveChangesAsync(ct);
            var safeSn = string.Concat(overview.Sn.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));
            if (safeSn.Length > 40) safeSn = safeSn[..40];
            var fileName = $"traceability-{safeSn}-{DateTime.UtcNow:yyyyMMddHHmmss}.{(pdf ? "pdf" : "xlsx")}";
            return Results.File(bytes, pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }).WithName("ExportTraceabilitySnReport")
            .WithSummary("Export a single-unit quality report (PDF or XLSX) with the complete production lifecycle of one product SN.")
            .WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable,
                StatusCodes.Status504GatewayTimeout);
    }
}