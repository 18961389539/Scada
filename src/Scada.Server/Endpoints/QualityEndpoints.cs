using System.Globalization;
using System.Text.Json;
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
using Scada.Server.Localization;
using Scada.Server.Reports;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record QualityDefectCodeRequest(string Code, string Name, string? Category, string? Description, bool Enabled = true);

public sealed record QualityInspectionItemRequest(
    int? StandardItemId, string? Name, string? Unit, double? Nominal,
    double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, string? Note, int? Seq = null,
    string? Instrument = null, double? RawReading = null);

public sealed record QualityInspectionRequest(
    string? Sn, string? BatchNo, string? Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult? Result, int? DefectCodeId, string? Inspector, long? Ts, string? Note,
    string? AmendmentReason = null, long? ExpectedVersion = null,
    int? ProductId = null, int? ProcessUnitId = null, int? StandardId = null, int? StandardVersion = null,
    string? MatchSource = null, int? SnBindingId = null, int? RecheckOfId = null,
    IReadOnlyList<QualityInspectionItemRequest>? Items = null,
    string? Instrument = null, double? RawReading = null);

public sealed record QualityDeleteRequest(string? Reason, long? ExpectedVersion = null);
public sealed record QualityRevisionView(long Id, int InspectionId, long Ts, string User, string Reason, string Action,
    string? BeforeJson, string? AfterJson);

public sealed record QualityDefectCodeView(int Id, string Code, string Name, string Category, bool Enabled, string Description);

public sealed record QualityInspectionItemView(
    long Id, int? StandardItemId, int? TagId, int Seq, string Name, string Unit,
    double? Nominal, double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, bool Passed, string Note,
    bool Required, bool Measured, string Instrument = "", double? RawReading = null);

public sealed record QualityInspectionView(
    int Id, string Sn, string BatchNo, string Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult Result, int? DefectCodeId, string? DefectCode, string? DefectName, string? DefectCategory,
    string Inspector, long Ts, string Note, string CreatedBy, string? DeviceName, string? TagName,
    long CreatedTs, long UpdatedTs, string UpdatedBy, string AmendmentReason, long? DeletedTs, string? DeletedBy,
    string? DeleteReason, long Version, int? RecheckOfId, int? ProductId, string? ProductName,
    int? ProcessUnitId, string? ProcessUnitName, int? StandardId, int? StandardVersion, string MatchSource,
    int? SnBindingId, QualityDispositionStatus? DispositionStatus, int? DispositionId,
    IReadOnlyList<QualityInspectionItemView> Items, string Instrument = "", string? StandardName = null);

public sealed record QualityInspectionPageResponse(int Total, int Page, int PageSize, IReadOnlyList<QualityInspectionView> Items,
    string? NextCursor = null, bool HasMore = false);

public sealed record QualityDayPoint(string Date, int Total, int Passed, int Failed, int Rework, int Scrap,
    double? Yield, long StartTs, long EndTs);
public sealed record QualityDefectPoint(int? DefectCodeId, string Code, string Name, string Category, int Count, int UniqueUnits = 0);
public sealed record QualityAreaPoint(int AreaId, string AreaName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityDevicePoint(int DeviceId, string DeviceName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityProcessUnitPoint(int ProcessUnitId, string ProcessUnitName, int Total, int Passed, int Failed, double? Yield);

public sealed record QualitySummaryView(
    int Total, int Passed, int Failed, int Rework, int Scrap,
    double? Yield, double? FirstPassYield, double? FinalYield, double? ScrapRate, double? ReworkRate, double? DefectRate,
    int PendingDispositions, int OverdueDispositions,
    int OpenDispositionsAll, int OverdueDispositionsAll,
    int FirstPassPassed, int FirstPassTotal,
    int FinalProductPassed, int FinalProductSettled, double? FinalProductYield, int PendingUnits,
    long FromTs, long ToTs,
    IReadOnlyList<QualityDayPoint> ByDay, IReadOnlyList<QualityDefectPoint> ByDefect,
    IReadOnlyList<QualityAreaPoint> ByArea, IReadOnlyList<QualityDevicePoint> ByDevice,
    IReadOnlyList<QualityProcessUnitPoint> ByProcessUnit,
    int ProductionUnits = 0, int FirstPassFailed = 0, int FinalProductFailed = 0);

public sealed record QualityTraceEventView(
    string Kind, long Ts, string Title, int? InspectionId, int? DispositionId,
    string? Result, string? Note, string? Actor, int? StandardId, int? StandardVersion, string? StandardName,
    IReadOnlyList<QualityInspectionItemView>? Items);

public sealed record QualitySnTraceView(
    string Sn, string? Product, string? BatchNo, string FinalStatus,
    bool FirstPassed, int FirstPassCount, int RecheckCount, int DispositionCount,
    IReadOnlyList<QualityTraceEventView> Timeline,
    IReadOnlyList<QualityInspectionView> Inspections,
    IReadOnlyList<QualityDispositionView> Dispositions);

public sealed record QualityRecipeContextView(string BatchNo, string RecipeName, int RecipeVersion, string Status, long? StartedTs, long? EndedTs);
public sealed record QualityAlarmContextView(long Id, string Message, AlarmLevel Level, string Category, long StartTs, long? EndTs, string State);
public sealed record QualityInspectionContextView(int InspectionId, string Sn, long Ts, int? ProcessUnitId, string? ProcessUnitName,
    string? DefectCode, string? DefectName, QualityRecipeContextView? Recipe, IReadOnlyList<QualityAlarmContextView> Alarms,
    int? TrendTagId, long TrendFrom, long TrendTo);

public static class QualityEndpoints
{
    public static void MapQualityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/quality").AddEndpointFilter<AuditFailuresFilter>().RequireAuthorization(AccessPolicies.View);

        MapDefectCodes(group);
        MapInspections(group);
        QualitySnBindingEndpoints.Map(group);
        QualityDispositionEndpoints.Map(group);
        QualityStandardEndpoints.Map(group);
    }

    private static void MapDefectCodes(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/defect-codes");

        group.MapGet("", async (bool? enabled, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.QualityDefectCodes.AsNoTracking();
            if (enabled is bool flag) query = query.Where(x => x.Enabled == flag);
            var rows = await query.OrderBy(x => x.Code).ToListAsync(ct);
            return Results.Ok(rows.Select(View).ToList());
        });

        group.MapPost("", async (QualityDefectCodeRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var code = new QualityDefectCode
            {
                Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "",
                Category = request.Category?.Trim() ?? "", Enabled = request.Enabled,
                Description = request.Description?.Trim() ?? "", CreatedTs = now, UpdatedTs = now
            };
            var error = QualityValidation.DefectCode(code);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.QualityDefectCodes.AnyAsync(x => x.Code == code.Code, ct)) return EndpointHelpers.BadRequest("缺陷代码已存在");
            db.QualityDefectCodes.Add(code);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("缺陷代码已存在"); }
            return Results.Created($"/api/quality/defect-codes/{code.Id}", View(code));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/{id:int}", async (int id, QualityDefectCodeRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var code = await db.QualityDefectCodes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (code is null) return Results.NotFound();
            code.Code = request.Code?.Trim() ?? ""; code.Name = request.Name?.Trim() ?? "";
            code.Category = request.Category?.Trim() ?? ""; code.Enabled = request.Enabled;
            code.Description = request.Description?.Trim() ?? ""; code.UpdatedTs = ScadaTime.NowMs();
            var error = QualityValidation.DefectCode(code);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.QualityDefectCodes.AnyAsync(x => x.Id != id && x.Code == code.Code, ct))
                return EndpointHelpers.BadRequest("缺陷代码已存在");
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("缺陷代码已存在"); }
            return Results.Ok(View(code));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapDelete("/{id:int}", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var code = await db.QualityDefectCodes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (code is null) return Results.NotFound();
            if (await runtime.QualityInspections.AnyAsync(x => x.DefectCodeId == id, ct))
                return EndpointHelpers.BadRequest("该缺陷代码已有检验记录，请停用而不是删除");
            db.QualityDefectCodes.Remove(code);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static void MapInspections(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/inspections");

        group.MapGet("", async (
            string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
            int? areaId, int? deviceId, int? productId, int? processUnitId, QualityDispositionStatus? dispositionStatus,
            long? from, long? to, int? page, int? pageSize, int? limit, string? cursor, bool? includeDeleted,
            bool? dispositionOpen, bool? dispositionOverdue, bool? allTime,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            long? cursorTs = null; long? cursorId = null;
            if (!string.IsNullOrEmpty(cursor))
            {
                if (!EndpointHelpers.TryDecodeLongCursor(cursor, out var decodedTs, out var decodedId)) return EndpointHelpers.InvalidCursor();
                cursorTs = decodedTs; cursorId = decodedId;
            }
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var filter = QualityQuery.From(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
                productId, processUnitId, from, to, includeDeleted, dispositionStatus, now, allTime == true);
            if (!filter.AllTime)
            {
                if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
                if (filter.To - filter.From > 365L * 24 * 3600_000)
                    return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
            }
            var source = filter.IncludeDeleted ? runtime.QualityInspections.IgnoreQueryFilters() : runtime.QualityInspections;
            var query = QualityQuery.Apply(source.AsNoTracking(), filter);
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var visibleAreas = visible.ToArray();
                query = query.Where(x => visibleAreas.Contains(x.AreaId));
            }
            if (filter.DispositionStatus is QualityDispositionStatus status)
            {
                var ids = runtime.QualityDispositions.AsNoTracking().Where(x => x.Status == status).Select(x => x.InspectionId);
                query = query.Where(x => ids.Contains(x.Id));
            }
            if (dispositionOpen == true || dispositionOverdue == true)
            {
                var openIds = runtime.QualityDispositions.AsNoTracking()
                    .Where(x => x.Status != QualityDispositionStatus.Closed);
                if (dispositionOverdue == true)
                    openIds = openIds.Where(x => x.DueTs != null && x.DueTs < now);
                query = query.Where(x => openIds.Any(d => d.InspectionId == x.Id));
            }
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = EndpointHelpers.ResolvePageSize(pageSize, limit, 50, 200);
            var total = await query.CountAsync(ct);
            var pageQuery = query;
            if (cursorId is long afterId && cursorTs is long afterTs)
                pageQuery = pageQuery.Where(x => x.Ts < afterTs || (x.Ts == afterTs && x.Id < afterId));
            var rows = cursorId.HasValue
                ? await pageQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(size + 1).ToListAsync(ct)
                : await pageQuery.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                    .Skip((currentPage - 1) * size).Take(size + 1).ToListAsync(ct);
            var hasMore = rows.Count > size;
            var pageRows = rows.Take(size).ToList();
            var nextCursor = hasMore && pageRows.Count > 0
                ? EndpointHelpers.EncodeCursor(pageRows[^1].Ts, pageRows[^1].Id.ToString(CultureInfo.InvariantCulture))
                : null;
            EndpointHelpers.MarkCursorPage(http, hasMore, nextCursor);
            var views = await ViewManyAsync(db, runtime, pageRows, ct);
            return Results.Ok(new QualityInspectionPageResponse(total, currentPage, size, views, nextCursor, hasMore));
        }).WithQueryBudget(QueryBudgetLane.Mes)
            .Produces<QualityInspectionPageResponse>();

        group.MapGet("/trace", TraceSnAsync).Produces<QualitySnTraceView>();
        // 兼容 /api/quality/sn-trace?sn=... 查询入口。
        app.MapGet("/sn-trace", TraceSnAsync).Produces<QualitySnTraceView>();

        group.MapGet("/{id:int}/context", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await runtime.QualityInspections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, row.AreaId)) return Results.NotFound();
            var unitName = row.ProcessUnitId is int unitId
                ? await db.ProcessUnits.AsNoTracking().Where(x => x.Id == unitId).Select(x => x.Name).FirstOrDefaultAsync(ct)
                : null;
            var defect = row.DefectCodeId is int defectId
                ? await db.QualityDefectCodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == defectId, ct)
                : null;
            QualityRecipeContextView? recipe = null;
            var binding = await runtime.QualitySnBindings.AsNoTracking()
                .Where(x => x.Sn == row.Sn && x.BatchNo != "").OrderByDescending(x => x.Active).FirstOrDefaultAsync(ct);
            if (binding is not null)
            {
                var batches = await runtime.ProductionBatches.AsNoTracking()
                    .Where(x => x.BatchNumber == binding.BatchNo).ToListAsync(ct);
                if (batches.Count == 1)
                {
                    var batch = batches[0];
                    recipe = new(batch.BatchNumber, batch.RecipeName, batch.RecipeVersion, batch.Status.ToString(),
                        batch.StartedTs, batch.EndedTs);
                }
            }
            var from = row.Ts - 10 * 60_000;
            var to = row.Ts + 10 * 60_000;
            var alarmQuery = runtime.AlarmEvents.AsNoTracking().Where(x => x.StartTs >= from && x.StartTs <= to);
            alarmQuery = row.DeviceId is int deviceId ? alarmQuery.Where(x => x.DeviceId == deviceId)
                : row.TagId is int tagId ? alarmQuery.Where(x => x.TagId == tagId)
                : alarmQuery.Where(x => false);
            var alarms = await alarmQuery.OrderBy(x => x.StartTs).Take(50).ToListAsync(ct);
            return Results.Ok(new QualityInspectionContextView(row.Id, row.Sn, row.Ts, row.ProcessUnitId, unitName,
                defect?.Code, defect?.Name, recipe,
                alarms.Select(a => new QualityAlarmContextView(a.Id, a.Message, a.Level, a.Category.ToString(), a.StartTs, a.EndTs,
                    AlarmStates.Of(a))).ToList(),
                row.TagId, from, to));
        }).Produces<QualityInspectionContextView>();

        app.MapGet("/summary", async (
            int? areaId, int? deviceId, string? product, string? batchNo, int? productId, int? processUnitId,
            long? from, long? to, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var filter = QualityQuery.From(null, null, batchNo, product, null, null, areaId, deviceId,
                productId, processUnitId, from, to, false, null, now);
            if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
            if (filter.To - filter.From > 365L * 24 * 3600_000)
                return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
            var query = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter);
            var allScopeQuery = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(),
                filter with { AllTime = true });
            var visibleAreas = access.AreasWith(Permission.View)?.ToArray();
            if (visibleAreas is not null)
            {
                query = query.Where(x => visibleAreas.Contains(x.AreaId));
                allScopeQuery = allScopeQuery.Where(x => visibleAreas.Contains(x.AreaId));
            }
            var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
            var summary = await QualitySummaryBuilder.BuildAsync(db, runtime, query, allScopeQuery,
                filter.From, filter.To, zone, ct);
            return Results.Ok(summary);
        }).WithQueryBudget(QueryBudgetLane.Mes).Produces<QualitySummaryView>();

        app.MapGet("/export", async (
            string? format, string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
            int? areaId, int? deviceId, int? productId, int? processUnitId, long? from, long? to,
            bool? dispositionOpen, bool? dispositionOverdue, bool? allTime,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            IOptions<ScadaSettings> settings, CancellationToken ct) =>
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
            var query = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter);
            var allScopeQuery = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(),
                filter with { AllTime = true });
            var visibleAreas = access.AreasWith(Permission.View)?.ToArray();
            if (visibleAreas is not null)
            {
                query = query.Where(x => visibleAreas.Contains(x.AreaId));
                allScopeQuery = allScopeQuery.Where(x => visibleAreas.Contains(x.AreaId));
            }
            if (dispositionOpen == true || dispositionOverdue == true)
            {
                var openIds = runtime.QualityDispositions.AsNoTracking()
                    .Where(x => x.Status != QualityDispositionStatus.Closed);
                if (dispositionOverdue == true)
                    openIds = openIds.Where(x => x.DueTs != null && x.DueTs < now);
                query = query.Where(x => openIds.Any(d => d.InspectionId == x.Id));
            }

            var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
            var summary = await QualitySummaryBuilder.BuildAsync(db, runtime, query, allScopeQuery,
                filter.From, filter.To, zone, ct);
            var total = summary.Total;
            var truncated = total > QualityExport.MaxRecords;
            var rows = await query.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                .Take(QualityExport.MaxRecords).ToListAsync(ct);
            var views = await ViewManyAsync(db, runtime, rows, ct);
            var locale = Localizer.RequestLocale(http);
            var title = Localizer.T("质量检验", locale);
            var sections = QualityExport.Sections(summary, views, truncated, zone, locale);
            var stamp = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("yyyy-MM-dd HH:mm:ss");
            var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
            var bytes = pdf
                ? OeeExport.Pdf(title, sections, settings.Value.ReportFontPath, Localizer.T($"生成于 {stamp}", locale))
                : OeeExport.Xlsx(title, sections);
            runtime.OperationLogs.Add(Audit.Change(http, "导出质量检验", "QualityInspection", null, null,
                new { format = pdf ? "pdf" : "xlsx", from = filter.From, to = filter.To, total, truncated }));
            await runtime.SaveChangesAsync(ct);
            var fileName = $"quality-{DateTime.UtcNow:yyyyMMddHHmmss}.{(pdf ? "pdf" : "xlsx")}";
            return Results.File(bytes, pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }).WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);

        group.MapPost("", async (QualityInspectionRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (request.Result is null) return EndpointHelpers.BadRequest("请选择检验结果");
            if (await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Control, "录入质量检验") is { } denied)
                return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var activeStandard = await ResolveActiveStandardAsync(db, request.ProductId, request.ProcessUnitId, request.StandardId, ct);
            var effectiveRequest = activeStandard is null ? request
                : request with { StandardId = activeStandard.Id, StandardVersion = activeStandard.Version };
            if (await ValidateReferencesAsync(db, runtime, http, effectiveRequest, ct) is { } error) return error;
            var now = ScadaTime.NowMs();
            var inspection = new QualityInspection
            {
                AreaId = effectiveRequest.AreaId, DeviceId = effectiveRequest.DeviceId, TagId = effectiveRequest.TagId,
                Result = effectiveRequest.Result!.Value, DefectCodeId = effectiveRequest.DefectCodeId, Ts = effectiveRequest.Ts ?? now,
                CreatedTs = now, UpdatedTs = now, CreatedBy = http.User.GetUserName(),
                Version = 1, RecheckOfId = effectiveRequest.RecheckOfId,
                ProductId = effectiveRequest.ProductId, ProcessUnitId = effectiveRequest.ProcessUnitId,
                StandardId = effectiveRequest.StandardId, StandardVersion = effectiveRequest.StandardVersion,
                MatchSource = ParseMatchSource(effectiveRequest.MatchSource), SnBindingId = effectiveRequest.SnBindingId
            };
            Apply(inspection, effectiveRequest);
            var validation = QualityValidation.Inspection(inspection);
            if (validation is not null) return EndpointHelpers.BadRequest(validation);
            var items = await BuildItemsAsync(db, effectiveRequest, ct);
            if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
            if (await ValidateStandardItemsAsync(db, effectiveRequest.StandardId, effectiveRequest.ProductId, effectiveRequest.ProcessUnitId,
                    inspection.Result, items.Rows, ct) is { } standardError)
                return EndpointHelpers.BadRequest(standardError);
            if (items.Rows.Any(x => !x.Passed) && inspection.Result == QualityResult.Passed)
                return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                runtime.QualityInspections.Add(inspection);
                await runtime.SaveChangesAsync(ct);
                foreach (var item in items.Rows) item.InspectionId = inspection.Id;
                runtime.QualityInspectionItems.AddRange(items.Rows);
                AddRevision(runtime, inspection.Id, inspection.CreatedBy, "", "create", null, inspection);
                runtime.OperationLogs.Add(Audit.Change(http, $"录入质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, null, inspection));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.Created($"/api/quality/inspections/{inspection.Id}",
                (await ViewManyAsync(db, runtime, [inspection], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapPut("/{id:int}", async (int id, QualityInspectionRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (request.Result is null) return EndpointHelpers.BadRequest("请选择检验结果");
            if (request.ExpectedVersion is null) return EndpointHelpers.BadRequest("缺少记录版本号，请刷新后重试");
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var inspection = await runtime.QualityInspections.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (inspection is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Configure, $"修改质量检验 #{id}") is { } denied)
                return denied;
            if (request.AreaId != inspection.AreaId &&
                await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Configure, $"移动质量检验 #{id}") is { } deniedMove)
                return deniedMove;
            if (inspection.DeletedTs is not null) return Results.NotFound();
            if (inspection.Version != request.ExpectedVersion.Value)
                return Conflict(inspection.Version);
            if (RequireReason(request.AmendmentReason) is { } reasonError) return EndpointHelpers.BadRequest(reasonError);
            var activeStandard = await ResolveActiveStandardAsync(db, request.ProductId, request.ProcessUnitId, request.StandardId, ct);
            var effectiveRequest = activeStandard is null ? request
                : request with { StandardId = activeStandard.Id, StandardVersion = activeStandard.Version };
            if (await ValidateReferencesAsync(db, runtime, http, effectiveRequest, ct) is { } error) return error;
            var existingItems = await runtime.QualityInspectionItems.AsNoTracking()
                .Where(x => x.InspectionId == id).OrderBy(x => x.Seq).ToListAsync(ct);
            (List<QualityInspectionItem> Rows, string? Error) items;
            if (effectiveRequest.Items is null) items = (existingItems, null);
            else items = await BuildItemsAsync(db, effectiveRequest, ct);
            if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
            if (await ValidateStandardItemsAsync(db, effectiveRequest.StandardId, effectiveRequest.ProductId, effectiveRequest.ProcessUnitId,
                    effectiveRequest.Result!.Value, items.Rows, ct) is { } standardError)
                return EndpointHelpers.BadRequest(standardError);
            if (items.Rows.Any(x => !x.Passed) && effectiveRequest.Result!.Value == QualityResult.Passed)
                return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
            var before = EndpointHelpers.JsonCopy(inspection);
            Apply(inspection, effectiveRequest);
            inspection.AreaId = effectiveRequest.AreaId; inspection.DeviceId = effectiveRequest.DeviceId; inspection.TagId = effectiveRequest.TagId;
            inspection.Result = effectiveRequest.Result!.Value; inspection.DefectCodeId = effectiveRequest.DefectCodeId;
            inspection.Ts = effectiveRequest.Ts ?? inspection.Ts; inspection.UpdatedTs = ScadaTime.NowMs();
            inspection.UpdatedBy = http.User.GetUserName();
            inspection.AmendmentReason = effectiveRequest.AmendmentReason!.Trim();
            inspection.ProductId = effectiveRequest.ProductId; inspection.ProcessUnitId = effectiveRequest.ProcessUnitId;
            inspection.StandardId = effectiveRequest.StandardId; inspection.StandardVersion = effectiveRequest.StandardVersion;
            inspection.MatchSource = ParseMatchSource(effectiveRequest.MatchSource);
            inspection.SnBindingId = effectiveRequest.SnBindingId;
            inspection.Version++;
            var validation = QualityValidation.Inspection(inspection);
            if (validation is not null) return EndpointHelpers.BadRequest(validation);
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                if (effectiveRequest.Items is not null)
                {
                    var existing = await runtime.QualityInspectionItems.Where(x => x.InspectionId == id).ToListAsync(ct);
                    runtime.QualityInspectionItems.RemoveRange(existing);
                    foreach (var item in items.Rows) item.InspectionId = id;
                    runtime.QualityInspectionItems.AddRange(items.Rows);
                }
                AddRevision(runtime, inspection.Id, inspection.UpdatedBy, inspection.AmendmentReason, "update", before, inspection);
                runtime.OperationLogs.Add(Audit.Change(http, $"修改质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, before, inspection));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(ct);
                return Conflict(inspection.Version);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.Ok((await ViewManyAsync(db, runtime, [inspection], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Configure).RequireControlSession();

        group.MapGet("/{id:int}/revisions", async (int id, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var inspection = await runtime.QualityInspections.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (inspection is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.View, $"查看质量检验修订 #{id}") is { } denied)
                return denied;
            var rows = await runtime.QualityInspectionRevisions.AsNoTracking()
                .Where(x => x.InspectionId == id).OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new QualityRevisionView(x.Id, x.InspectionId, x.Ts, x.User, x.Reason, x.Action, x.BeforeJson, x.AfterJson)).ToList());
        });

        group.MapPost("/{id:int}/delete", async (int id, QualityDeleteRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (RequireReason(request.Reason) is { } reasonError) return EndpointHelpers.BadRequest(reasonError);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var inspection = await runtime.QualityInspections.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (inspection is null || inspection.DeletedTs is not null) return Results.NotFound();
            if (request.ExpectedVersion is long expected && inspection.Version != expected) return Conflict(inspection.Version);
            if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Configure, $"删除质量检验 #{id}") is { } denied)
                return denied;
            var before = EndpointHelpers.JsonCopy(inspection);
            inspection.DeletedTs = ScadaTime.NowMs();
            inspection.DeletedBy = http.User.GetUserName();
            inspection.DeleteReason = request.Reason!.Trim();
            inspection.UpdatedTs = inspection.DeletedTs.Value;
            inspection.UpdatedBy = inspection.DeletedBy;
            inspection.Version++;
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                AddRevision(runtime, inspection.Id, inspection.DeletedBy, inspection.DeleteReason, "delete", before, inspection);
                runtime.OperationLogs.Add(Audit.Change(http, $"删除质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, before, inspection));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).RequireControlSession();

        group.MapDelete("/{id:int}", async (int id, string? reason, long? expectedVersion, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (RequireReason(reason) is { } reasonError) return EndpointHelpers.BadRequest(reasonError);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var inspection = await runtime.QualityInspections.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (inspection is null || inspection.DeletedTs is not null) return Results.NotFound();
            if (expectedVersion is long expected && inspection.Version != expected) return Conflict(inspection.Version);
            if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Configure, $"删除质量检验 #{id}") is { } denied)
                return denied;
            var before = EndpointHelpers.JsonCopy(inspection);
            inspection.DeletedTs = ScadaTime.NowMs();
            inspection.DeletedBy = http.User.GetUserName();
            inspection.DeleteReason = reason!.Trim();
            inspection.UpdatedTs = inspection.DeletedTs.Value;
            inspection.UpdatedBy = inspection.DeletedBy;
            inspection.Version++;
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                AddRevision(runtime, inspection.Id, inspection.DeletedBy, inspection.DeleteReason, "delete", before, inspection);
                runtime.OperationLogs.Add(Audit.Change(http, $"删除质量检验：{inspection.Sn}", "QualityInspection", inspection.Id, before, inspection));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).RequireControlSession();
    }

    internal static IResult Conflict(long version) =>
        ApiProblem.Conflict("记录已被他人修改，请刷新后重试", extra: [("currentVersion", version)]);

    internal static string? RequireReason(string? reason)
    {
        var text = reason?.Trim() ?? "";
        if (text.Length == 0) return "必须填写修订或删除原因";
        return text.Length > 500 ? "修订或删除原因不能超过 500 字" : null;
    }

    internal static void AddRevision(RuntimeDbContext runtime, int inspectionId, string user, string reason, string action, object? before, object? after)
    {
        runtime.QualityInspectionRevisions.Add(new QualityInspectionRevision
        {
            InspectionId = inspectionId,
            Ts = ScadaTime.NowMs(),
            User = user,
            Reason = reason,
            Action = action,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after)
        });
    }

    private static QualityMatchSource ParseMatchSource(string? value) =>
        Enum.TryParse<QualityMatchSource>(value, true, out var parsed) ? parsed : QualityMatchSource.Manual;

    private static async Task<IResult?> ValidateReferencesAsync(
        ConfigDbContext db, RuntimeDbContext runtime, HttpContext http, QualityInspectionRequest request, CancellationToken ct)
    {
        if (request.Result != QualityResult.Passed && request.DefectCodeId is null)
            return EndpointHelpers.BadRequest("非合格记录必须选择缺陷代码");
        if (request.DefectCodeId is int codeId)
        {
            var code = await db.QualityDefectCodes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == codeId, ct);
            if (code is null || !code.Enabled) return EndpointHelpers.BadRequest("缺陷代码不存在或已停用");
        }
        if (request.DeviceId is int deviceId)
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, ct);
            if (device is null) return EndpointHelpers.BadRequest("关联设备不存在");
            if (device.AreaId != request.AreaId) return EndpointHelpers.BadRequest("关联设备不属于所选区域");
        }
        if (request.TagId is int tagId)
        {
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tagId, ct);
            if (tag is null) return EndpointHelpers.BadRequest("关联测点不存在");
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.View, tagId)) return await Audit.ForbidAsync(http, "质量检验关联测点", "无权读取该测点");
            if (!access.Model.AreasOfTag(tagId).Contains(request.AreaId))
                return EndpointHelpers.BadRequest("关联测点不属于所选区域");
        }
        if (request.ProductId is int productId && !await db.ProductionProducts.AnyAsync(x => x.Id == productId, ct))
            return EndpointHelpers.BadRequest("产品不存在");
        if (request.ProcessUnitId is int unitId)
        {
            var unit = await db.ProcessUnits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == unitId, ct);
            if (unit is null) return EndpointHelpers.BadRequest("过程单元不存在");
            if (unit.AreaId != request.AreaId) return EndpointHelpers.BadRequest("过程单元不属于所选区域");
        }
        if (request.StandardId is int standardId)
        {
            var standard = await db.QualityStandards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == standardId, ct);
            if (standard is null) return EndpointHelpers.BadRequest("检验标准不存在");
            if (request.StandardVersion is int version && standard.Version != version)
                return EndpointHelpers.BadRequest("检验标准版本不一致");
            if (standard.ProductId != request.ProductId || standard.ProcessUnitId != request.ProcessUnitId)
                return EndpointHelpers.BadRequest("检验标准与产品/工序不一致");
            if (standard.Status == QualityStandardStatus.Draft)
                return EndpointHelpers.BadRequest("检验标准尚未发布");
            if (standard.Status == QualityStandardStatus.Retired &&
                request.ExpectedVersion is null && request.RecheckOfId is null)
                return EndpointHelpers.BadRequest("检验标准已停用");
        }
        if (request.SnBindingId is int bindingId)
        {
            var binding = await runtime.QualitySnBindings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bindingId, ct);
            if (binding is null || !binding.Active) return EndpointHelpers.BadRequest("SN 归属不存在或已停用");
            if (!string.Equals(binding.Sn, request.Sn?.Trim(), StringComparison.Ordinal))
                return EndpointHelpers.BadRequest("SN 与归属记录不一致");
            if (binding.AreaId != request.AreaId) return EndpointHelpers.BadRequest("SN 归属与区域不一致");
            if (!string.IsNullOrWhiteSpace(binding.BatchNo) && !string.Equals(binding.BatchNo, request.BatchNo?.Trim(), StringComparison.Ordinal))
                return EndpointHelpers.BadRequest("批次与 SN 归属不一致");
            if (!string.IsNullOrWhiteSpace(binding.Product) && !string.Equals(binding.Product, request.Product?.Trim(), StringComparison.Ordinal))
                return EndpointHelpers.BadRequest("产品与 SN 归属不一致");
        }
        return null;
    }

    // 合格结论必须建立在“有适用标准时必检项全部实测”之上；非合格记录允许缺项，避免现场无法测量时被迫造假。
    internal static async Task<string?> ValidateStandardItemsAsync(
        ConfigDbContext db, int? standardId, int? productId, int? processUnitId, QualityResult result,
        IReadOnlyList<QualityInspectionItem> rows, CancellationToken ct)
    {
        if (result != QualityResult.Passed) return null;
        QualityStandard? standard = null;
        if (standardId is int id)
        {
            standard = await db.QualityStandards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        }
        else if (productId is int product && processUnitId is int unit)
        {
            standard = await db.QualityStandards.AsNoTracking()
                .Where(x => x.ProductId == product && x.ProcessUnitId == unit &&
                    x.Status == QualityStandardStatus.Active)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        }
        if (standard is null) return null;

        var rowItemIds = rows.Where(x => x.StandardItemId != null)
            .Select(x => x.StandardItemId!.Value).ToArray();
        if (rowItemIds.Length > 0)
        {
            var sources = await db.QualityStandardItems.AsNoTracking()
                .Where(x => rowItemIds.Contains(x.Id))
                .Select(x => new { x.Id, x.StandardId, x.Name }).ToListAsync(ct);
            var sourceById = sources.ToDictionary(x => x.Id);
            foreach (var row in rows.Where(x => x.StandardItemId != null))
            {
                if (!sourceById.TryGetValue(row.StandardItemId!.Value, out var source))
                    return "检验项目不存在";
                if (source.StandardId != standard.Id)
                    return $"检验项目「{source.Name}」不属于当前标准";
            }
        }

        var required = await db.QualityStandardItems.AsNoTracking()
            .Where(x => x.StandardId == standard.Id && x.Required)
            .OrderBy(x => x.Seq).ToListAsync(ct);
        if (required.Count == 0) return null;
        var measured = rows.Where(x => x.StandardItemId != null && x.MeasuredValue != null)
            .Select(x => x.StandardItemId!.Value).ToHashSet();
        var missing = required.Where(x => !measured.Contains(x.Id)).Select(x => x.Name).ToList();
        return missing.Count == 0 ? null : $"必检项未录入实测值：{string.Join("、", missing)}";
    }

    internal static async Task<(List<QualityInspectionItem> Rows, string? Error)> BuildItemsAsync(
        ConfigDbContext db, QualityInspectionRequest request, CancellationToken ct)
    {
        var requestedItems = request.Items ?? [];
        if (requestedItems.Count == 0 && request.StandardId is null) return ([], null);
        var itemIds = requestedItems.Where(x => x.StandardItemId != null)
            .Select(x => x.StandardItemId!.Value).Distinct().ToArray();
        if (itemIds.Length != requestedItems.Count(x => x.StandardItemId != null))
            return ([], "检验项目重复");
        var standardItems = new Dictionary<int, QualityStandardItem>();
        if (request.StandardId is int selectedStandardId)
        {
            standardItems = await db.QualityStandardItems.AsNoTracking()
                .Where(x => x.StandardId == selectedStandardId).ToDictionaryAsync(x => x.Id, ct);
        }
        else if (itemIds.Length > 0)
        {
            standardItems = await db.QualityStandardItems.AsNoTracking()
                .Where(x => itemIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        }
        var rows = new List<QualityInspectionItem>();
        var seq = 0;
        foreach (var item in requestedItems)
        {
            seq++;
            var source = item.StandardItemId is int id ? standardItems.GetValueOrDefault(id) : null;
            if (item.StandardItemId is not null && source is null) return ([], "检验项目不存在");
            if (source is not null && request.StandardId is int standardId && source.StandardId != standardId)
                return ([], "检验项目不属于所选标准");
            var instrument = item.Instrument?.Trim() ?? request.Instrument?.Trim() ?? "";
            if (instrument.Length > 100) return ([], "检验仪器过长（最多 100 个字符）");
            var rawReading = item.RawReading ?? request.RawReading;
            if (rawReading is double rawValue && (double.IsNaN(rawValue) || double.IsInfinity(rawValue)))
                return ([], "原始读数无效");
            var measuredValue = item.MeasuredValue ?? rawReading;
            if (measuredValue is double measured && (double.IsNaN(measured) || double.IsInfinity(measured)))
                return ([], "实测值无效");
            var row = new QualityInspectionItem
            {
                StandardItemId = item.StandardItemId,
                Seq = source?.Seq ?? item.Seq ?? seq,
                Name = source?.Name ?? item.Name?.Trim() ?? "",
                Unit = source?.Unit ?? item.Unit?.Trim() ?? "",
                Nominal = source?.Nominal ?? item.Nominal,
                LowerTolerance = source?.LowerTolerance ?? item.LowerTolerance,
                UpperTolerance = source?.UpperTolerance ?? item.UpperTolerance,
                MeasuredValue = measuredValue,
                RawReading = rawReading,
                Instrument = instrument,
                Note = item.Note?.Trim() ?? ""
            };
            if (row.Name.Length == 0) return ([], "检验项目名称不能为空");
            row.Passed = row.MeasuredValue is null
                ? !(source?.Required ?? false)
                : InTolerance(row.MeasuredValue.Value, row.Nominal, row.LowerTolerance, row.UpperTolerance);
            rows.Add(row);
        }
        if (request.StandardId is int appendStandardId)
        {
            // 可选项目没测也要留下“未测”记录，避免报告里看起来像“通过”。
            var used = rows.Where(x => x.StandardItemId != null)
                .Select(x => x.StandardItemId!.Value).ToHashSet();
            var defaultInstrument = request.Instrument?.Trim() ?? "";
            foreach (var source in standardItems.Values
                         .Where(x => x.StandardId == appendStandardId && !used.Contains(x.Id))
                         .OrderBy(x => x.Seq))
            {
                rows.Add(new QualityInspectionItem
                {
                    StandardItemId = source.Id, Seq = source.Seq, Name = source.Name, Unit = source.Unit,
                    Nominal = source.Nominal, LowerTolerance = source.LowerTolerance,
                    UpperTolerance = source.UpperTolerance, MeasuredValue = null, RawReading = null,
                    Instrument = defaultInstrument, Note = "",
                    Passed = !source.Required
                });
            }
        }
        return (rows, null);
    }

    internal static async Task<QualityStandard?> ResolveActiveStandardAsync(
        ConfigDbContext db, int? productId, int? processUnitId, int? requestedStandardId, CancellationToken ct)
    {
        if (requestedStandardId is not null || productId is not int product || processUnitId is not int unit) return null;
        return await db.QualityStandards.AsNoTracking()
            .Where(x => x.ProductId == product && x.ProcessUnitId == unit &&
                x.Status == QualityStandardStatus.Active)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    }

    private static bool InTolerance(double measured, double? nominal, double? lower, double? upper)
    {
        if (nominal is null || (lower is null && upper is null)) return true;
        var min = nominal.Value + (lower ?? double.NegativeInfinity);
        var max = nominal.Value + (upper ?? double.PositiveInfinity);
        return measured >= min && measured <= max;
    }

    private static void Apply(QualityInspection inspection, QualityInspectionRequest request)
    {
        inspection.Sn = request.Sn?.Trim() ?? "";
        inspection.BatchNo = request.BatchNo?.Trim() ?? "";
        inspection.Product = request.Product?.Trim() ?? "";
        inspection.Inspector = request.Inspector?.Trim() ?? "";
        inspection.Instrument = request.Instrument is null ? inspection.Instrument : request.Instrument.Trim();
        inspection.Note = request.Note?.Trim() ?? "";
    }

    internal static async Task<List<QualityInspectionView>> ViewManyAsync(
        ConfigDbContext db, RuntimeDbContext runtime, IReadOnlyList<QualityInspection> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var codeIds = rows.Where(x => x.DefectCodeId != null).Select(x => x.DefectCodeId!.Value).Distinct().ToArray();
        var deviceIds = rows.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        var tagIds = rows.Where(x => x.TagId != null).Select(x => x.TagId!.Value).Distinct().ToArray();
        var productIds = rows.Where(x => x.ProductId != null).Select(x => x.ProductId!.Value).Distinct().ToArray();
        var unitIds = rows.Where(x => x.ProcessUnitId != null).Select(x => x.ProcessUnitId!.Value).Distinct().ToArray();
        var standardIds = rows.Where(x => x.StandardId != null).Select(x => x.StandardId!.Value).Distinct().ToArray();
        var inspectionIds = rows.Select(x => x.Id).ToArray();
        var codes = await db.QualityDefectCodes.AsNoTracking().Where(x => codeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var tags = await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var products = await db.ProductionProducts.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var units = await db.ProcessUnits.AsNoTracking().Where(x => unitIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var standards = await db.QualityStandards.AsNoTracking().Where(x => standardIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var dispositions = await runtime.QualityDispositions.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId)).ToListAsync(ct);
        var dispositionByInspection = dispositions
            .GroupBy(x => x.InspectionId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Round).First());
        var items = await runtime.QualityInspectionItems.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId)).OrderBy(x => x.Seq).ToListAsync(ct);
        var itemsByInspection = items.GroupBy(x => x.InspectionId).ToDictionary(g => g.Key, g => g.ToList());
        var standardItemIds = items.Where(x => x.StandardItemId != null).Select(x => x.StandardItemId!.Value).Distinct().ToArray();
        var standardItems = standardItemIds.Length == 0
            ? new Dictionary<int, QualityStandardItem>()
            : await db.QualityStandardItems.AsNoTracking().Where(x => standardItemIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return rows.Select(x =>
        {
            var code = x.DefectCodeId is int id ? codes.GetValueOrDefault(id) : null;
            var disposition = dispositionByInspection.GetValueOrDefault(x.Id);
            return new QualityInspectionView(x.Id, x.Sn, x.BatchNo, x.Product, x.AreaId, x.DeviceId, x.TagId,
                x.Result, x.DefectCodeId, code?.Code, code?.Name, code?.Category, x.Inspector, x.Ts, x.Note,
                x.CreatedBy, x.DeviceId is int device ? devices.GetValueOrDefault(device) : null,
                x.TagId is int tag ? tags.GetValueOrDefault(tag) : null,
                x.CreatedTs, x.UpdatedTs, x.UpdatedBy, x.AmendmentReason, x.DeletedTs, x.DeletedBy, x.DeleteReason,
                x.Version, x.RecheckOfId, x.ProductId,
                x.ProductId is int product ? products.GetValueOrDefault(product) : null,
                x.ProcessUnitId, x.ProcessUnitId is int unit ? units.GetValueOrDefault(unit) : null,
                x.StandardId, x.StandardVersion, x.MatchSource.ToString(), x.SnBindingId,
                disposition?.Status, disposition?.Id,
                (itemsByInspection.GetValueOrDefault(x.Id) ?? []).Select(item =>
                {
                    var standardItem = item.StandardItemId is int standardItemId
                        ? standardItems.GetValueOrDefault(standardItemId)
                        : null;
                    return new QualityInspectionItemView(item.Id, item.StandardItemId, standardItem?.TagId,
                        item.Seq, item.Name, item.Unit, item.Nominal, item.LowerTolerance, item.UpperTolerance,
                        item.MeasuredValue, item.Passed, item.Note, standardItem?.Required ?? false,
                        item.MeasuredValue != null, item.Instrument, item.RawReading);
                }).ToList(), x.Instrument, x.StandardId is int standardId ? standards.GetValueOrDefault(standardId) : null);
        }).ToList();
    }

    internal static QualityDefectCodeView View(QualityDefectCode code) =>
        new(code.Id, code.Code, code.Name, code.Category, code.Enabled, code.Description);

    private static async Task<IResult> TraceSnAsync(
        string? sn, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var targetSn = sn?.Trim() ?? "";
        if (targetSn.Length == 0) return EndpointHelpers.BadRequest("请提供 SN");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var access = await http.GetAccessAsync();
        var inspections = (await runtime.QualityInspections.AsNoTracking()
                .Where(x => x.Sn == targetSn).OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct))
            .Where(x => access.Has(Permission.View, x.AreaId)).ToList();
        if (inspections.Count == 0) return Results.NotFound();
        var views = await ViewManyAsync(db, runtime, inspections, ct);
        var inspectionIds = inspections.Select(x => x.Id).ToArray();
        var dispositions = await runtime.QualityDispositions.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId))
            .OrderBy(x => x.OpenedTs).ThenBy(x => x.Id).ToListAsync(ct);
        var dispositionIds = dispositions.Select(x => x.Id).ToArray();
        var dispositionEvents = dispositionIds.Length == 0
            ? []
            : await runtime.QualityDispositionEvents.AsNoTracking()
                .Where(x => dispositionIds.Contains(x.DispositionId))
                .OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct);
        var eventsByDisposition = dispositionEvents.GroupBy(x => x.DispositionId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var dispositionViews = dispositions
            .Select(d => QualityDispositionEndpoints.View(d, eventsByDisposition.GetValueOrDefault(d.Id) ?? []))
            .ToList();

        var timeline = new List<(long Ts, int Order, QualityTraceEventView Event)>();
        foreach (var view in views)
        {
            var first = view.RecheckOfId is null;
            var resultText = view.Result switch
            {
                QualityResult.Passed => "合格",
                QualityResult.Failed => "不合格",
                QualityResult.Rework => "返工",
                QualityResult.Scrap => "报废",
                _ => view.Result.ToString()
            };
            timeline.Add((view.Ts, 0, new QualityTraceEventView(
                first ? "first" : "recheck", view.Ts,
                first ? $"首检{resultText}" : $"复检{resultText}",
                view.Id, null, view.Result.ToString(), view.Note, view.Inspector,
                view.StandardId, view.StandardVersion, view.StandardName, view.Items)));
        }
        foreach (var disposition in dispositions)
        {
            foreach (var ev in eventsByDisposition.GetValueOrDefault(disposition.Id) ?? [])
            {
                var (kind, title, result) = ev.Action switch
                {
                    "open" => ("disposition_open", "创建不合格处置", (string?)null),
                    "rework" => ("rework", "返工", nameof(QualityResult.Rework)),
                    "recheck-pass" => ("recheck_pass", "复检合格待结案", nameof(QualityResult.Passed)),
                    "recheck-fail" => ("recheck_fail", "复检不合格", nameof(QualityResult.Failed)),
                    "close" => ("final_release", "最终放行", nameof(QualityResult.Passed)),
                    "scrap-close" => ("scrap", "报废结案", nameof(QualityResult.Scrap)),
                    _ => (ev.Action, ev.Action, (string?)null)
                };
                var note = !string.IsNullOrWhiteSpace(ev.Note) ? ev.Note : ev.Basis;
                timeline.Add((ev.Ts, 1, new QualityTraceEventView(
                    kind, ev.Ts, title, disposition.InspectionId, disposition.Id, result,
                    note, ev.User, null, null, null, null)));
            }
        }
        var orderedTimeline = timeline.OrderBy(x => x.Ts).ThenBy(x => x.Order).Select(x => x.Event).ToList();

        var latest = inspections.OrderBy(x => x.Ts).ThenBy(x => x.Id).Last();
        var firstPassCount = inspections.Count(x => x.RecheckOfId is null);
        var firstInspection = inspections.FirstOrDefault(x => x.RecheckOfId is null) ?? inspections[0];
        var hasOpenDisposition = dispositions.Any(x => x.Status != QualityDispositionStatus.Closed);
        var hasScrapClosed = dispositions.Any(x => x.Status == QualityDispositionStatus.Closed &&
            x.Method == QualityDispositionMethod.Scrap);
        var finalStatus = hasOpenDisposition
            ? "Pending"
            : hasScrapClosed
                ? "Rejected"
                : latest.Result == QualityResult.Passed ? "Released" : "Pending";
        return Results.Ok(new QualitySnTraceView(
            targetSn, latest.Product, latest.BatchNo, finalStatus,
            firstInspection.Result == QualityResult.Passed, firstPassCount,
            inspections.Count - firstPassCount, dispositions.Count,
            orderedTimeline, views, dispositionViews));
    }
}
