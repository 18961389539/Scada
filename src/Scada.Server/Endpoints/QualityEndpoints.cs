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

namespace Scada.Server.Endpoints;

public sealed record QualityDefectCodeRequest(string Code, string Name, string? Category, string? Description, bool Enabled = true);

public sealed record QualityInspectionItemRequest(
    int? StandardItemId, string? Name, string? Unit, double? Nominal,
    double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, string? Note, int? Seq = null);

public sealed record QualityInspectionRequest(
    string? Sn, string? BatchNo, string? Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult? Result, int? DefectCodeId, string? Inspector, long? Ts, string? Note,
    string? AmendmentReason = null, long? ExpectedVersion = null,
    int? ProductId = null, int? ProcessUnitId = null, int? StandardId = null, int? StandardVersion = null,
    string? MatchSource = null, int? SnBindingId = null, int? RecheckOfId = null,
    IReadOnlyList<QualityInspectionItemRequest>? Items = null);

public sealed record QualityDeleteRequest(string? Reason, long? ExpectedVersion = null);
public sealed record QualityRevisionView(long Id, int InspectionId, long Ts, string User, string Reason, string Action,
    string? BeforeJson, string? AfterJson);

public sealed record QualityDefectCodeView(int Id, string Code, string Name, string Category, bool Enabled, string Description);

public sealed record QualityInspectionItemView(
    long Id, int? StandardItemId, int? TagId, int Seq, string Name, string Unit,
    double? Nominal, double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, bool Passed, string Note);

public sealed record QualityInspectionView(
    int Id, string Sn, string BatchNo, string Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult Result, int? DefectCodeId, string? DefectCode, string? DefectName, string? DefectCategory,
    string Inspector, long Ts, string Note, string CreatedBy, string? DeviceName, string? TagName,
    long CreatedTs, long UpdatedTs, string UpdatedBy, string AmendmentReason, long? DeletedTs, string? DeletedBy,
    string? DeleteReason, long Version, int? RecheckOfId, int? ProductId, string? ProductName,
    int? ProcessUnitId, string? ProcessUnitName, int? StandardId, int? StandardVersion, string MatchSource,
    int? SnBindingId, QualityDispositionStatus? DispositionStatus, int? DispositionId,
    IReadOnlyList<QualityInspectionItemView> Items);

public sealed record QualityDayPoint(string Date, int Total, int Passed, int Failed, int Rework, int Scrap, double? Yield);
public sealed record QualityDefectPoint(int? DefectCodeId, string Code, string Name, string Category, int Count);
public sealed record QualityAreaPoint(int AreaId, string AreaName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityDevicePoint(int DeviceId, string DeviceName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityProcessUnitPoint(int ProcessUnitId, string ProcessUnitName, int Total, int Passed, int Failed, double? Yield);

public sealed record QualitySummaryView(
    int Total, int Passed, int Failed, int Rework, int Scrap,
    double? Yield, double? FirstPassYield, double? FinalYield, double? ScrapRate, double? ReworkRate, double? DefectRate,
    int PendingDispositions, int OverdueDispositions,
    IReadOnlyList<QualityDayPoint> ByDay, IReadOnlyList<QualityDefectPoint> ByDefect,
    IReadOnlyList<QualityAreaPoint> ByArea, IReadOnlyList<QualityDevicePoint> ByDevice,
    IReadOnlyList<QualityProcessUnitPoint> ByProcessUnit);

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
            long? from, long? to, int? page, int? pageSize, bool? includeDeleted,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var filter = QualityQuery.From(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
                productId, processUnitId, from, to, includeDeleted, dispositionStatus, now);
            if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
            if (filter.To - filter.From > 365L * 24 * 3600_000) return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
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
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var total = await query.CountAsync(ct);
            var rows = await query.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                .Skip((currentPage - 1) * size).Take(size).ToListAsync(ct);
            var views = await ViewManyAsync(db, runtime, rows, ct);
            return Results.Ok(new { total, page = currentPage, pageSize = size, items = views });
        });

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
            if (filter.To - filter.From > 365L * 24 * 3600_000) return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
            var query = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter);
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var visibleAreas = visible.ToArray();
                query = query.Where(x => visibleAreas.Contains(x.AreaId));
            }
            var resultCounts = await query.GroupBy(x => x.Result)
                .Select(g => new { Result = g.Key, Count = g.Count() }).ToListAsync(ct);
            var total = resultCounts.Sum(x => x.Count);
            var passed = resultCounts.Where(x => x.Result == QualityResult.Passed).Sum(x => x.Count);
            var failed = resultCounts.Where(x => x.Result == QualityResult.Failed).Sum(x => x.Count);
            var rework = resultCounts.Where(x => x.Result == QualityResult.Rework).Sum(x => x.Count);
            var scrap = resultCounts.Where(x => x.Result == QualityResult.Scrap).Sum(x => x.Count);
            double? Rate(int count) => total > 0 ? count / (double)total : null;

            var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
            var dayPoints = await query.Select(x => new { x.Ts, x.Result, x.RecheckOfId }).ToListAsync(ct);
            var firstPassPoints = dayPoints.Where(x => x.RecheckOfId == null).ToList();
            var firstPassYield = firstPassPoints.Count > 0
                ? firstPassPoints.Count(x => x.Result == QualityResult.Passed) / (double)firstPassPoints.Count
                : (double?)null;
            var byDay = dayPoints
                .GroupBy(x => ZoneTime.DayStart(x.Ts, zone))
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var dayTotal = g.Count();
                    var dayPassed = g.Count(x => x.Result == QualityResult.Passed);
                    var dayFailed = g.Count(x => x.Result == QualityResult.Failed);
                    var dayRework = g.Count(x => x.Result == QualityResult.Rework);
                    var dayScrap = g.Count(x => x.Result == QualityResult.Scrap);
                    var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(g.Key), zone).ToString("yyyy-MM-dd");
                    return new QualityDayPoint(date, dayTotal, dayPassed, dayFailed, dayRework, dayScrap, dayTotal > 0 ? dayPassed / (double)dayTotal : null);
                })
                .ToList();

            var codes = await db.QualityDefectCodes.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            var defectRows = await query.Where(x => x.Result != QualityResult.Passed)
                .GroupBy(x => x.DefectCodeId)
                .Select(g => new { DefectCodeId = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count).ToListAsync(ct);
            var byDefect = defectRows.Select(g =>
            {
                var code = g.DefectCodeId is int id ? codes.GetValueOrDefault(id) : null;
                return new QualityDefectPoint(g.DefectCodeId, code?.Code ?? "", code?.Name ?? "未分类", code?.Category ?? "", g.Count);
            }).ToList();

            var areas = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var areaRows = await query.GroupBy(x => x.AreaId)
                .Select(g => new
                {
                    AreaId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byArea = areaRows.Select(g => new QualityAreaPoint(g.AreaId, areas.GetValueOrDefault(g.AreaId, $"#{g.AreaId}"),
                g.Total, g.Passed, g.Failed, g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();

            var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var deviceRows = await query.Where(x => x.DeviceId != null).GroupBy(x => x.DeviceId!.Value)
                .Select(g => new
                {
                    DeviceId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byDevice = deviceRows.Select(g => new QualityDevicePoint(g.DeviceId, devices.GetValueOrDefault(g.DeviceId, $"#{g.DeviceId}"),
                g.Total, g.Passed, g.Failed, g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();
            var processUnits = await db.ProcessUnits.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var unitRows = await query.Where(x => x.ProcessUnitId != null).GroupBy(x => x.ProcessUnitId!.Value)
                .Select(g => new
                {
                    ProcessUnitId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byProcessUnit = unitRows.Select(g => new QualityProcessUnitPoint(g.ProcessUnitId,
                processUnits.GetValueOrDefault(g.ProcessUnitId, $"#{g.ProcessUnitId}"), g.Total, g.Passed, g.Failed,
                g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();

            var inspectionIds = query.Select(x => x.Id);
            var openDispositions = runtime.QualityDispositions.AsNoTracking()
                .Where(x => x.Status != QualityDispositionStatus.Closed && inspectionIds.Contains(x.InspectionId));
            var pending = await openDispositions.CountAsync(ct);
            var overdue = await openDispositions.CountAsync(x => x.DueTs != null && x.DueTs < now, ct);

            return Results.Ok(new QualitySummaryView(total, passed, failed, rework, scrap,
                Rate(passed), firstPassYield, Rate(passed), Rate(scrap), Rate(rework), Rate(failed + rework + scrap),
                pending, overdue, byDay, byDefect, byArea, byDevice, byProcessUnit));
        });

        app.MapGet("/export", async (
            string? format, string? search, string? sn, string? batchNo, string? product, QualityResult? result, int? defectCodeId,
            int? areaId, int? deviceId, int? productId, int? processUnitId, long? from, long? to,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var filter = QualityQuery.From(search, sn, batchNo, product, result, defectCodeId, areaId, deviceId,
                productId, processUnitId, from, to, false, null, now);
            if (filter.From >= filter.To) return EndpointHelpers.BadRequest("时间范围无效");
            if (filter.To - filter.From > 365L * 24 * 3600_000) return EndpointHelpers.BadRequest("时间范围不能超过 365 天");
            var query = QualityQuery.Apply(runtime.QualityInspections.AsNoTracking(), filter);
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var visibleAreas = visible.ToArray();
                query = query.Where(x => visibleAreas.Contains(x.AreaId));
            }

            var resultCounts = await query.GroupBy(x => x.Result)
                .Select(g => new { Result = g.Key, Count = g.Count() }).ToListAsync(ct);
            var total = resultCounts.Sum(x => x.Count);
            var passed = resultCounts.Where(x => x.Result == QualityResult.Passed).Sum(x => x.Count);
            var failed = resultCounts.Where(x => x.Result == QualityResult.Failed).Sum(x => x.Count);
            var rework = resultCounts.Where(x => x.Result == QualityResult.Rework).Sum(x => x.Count);
            var scrap = resultCounts.Where(x => x.Result == QualityResult.Scrap).Sum(x => x.Count);
            double? Rate(int count) => total > 0 ? count / (double)total : null;
            var zone = CalcJobEngine.ResolveZone(settings.Value.ShiftTimeZone);
            var dayPoints = await query.Select(x => new { x.Ts, x.Result, x.RecheckOfId }).ToListAsync(ct);
            var firstPassPoints = dayPoints.Where(x => x.RecheckOfId == null).ToList();
            var firstPassYield = firstPassPoints.Count > 0
                ? firstPassPoints.Count(x => x.Result == QualityResult.Passed) / (double)firstPassPoints.Count
                : (double?)null;
            var byDay = dayPoints
                .GroupBy(x => ZoneTime.DayStart(x.Ts, zone))
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var dayTotal = g.Count();
                    var dayPassed = g.Count(x => x.Result == QualityResult.Passed);
                    var dayFailed = g.Count(x => x.Result == QualityResult.Failed);
                    var dayRework = g.Count(x => x.Result == QualityResult.Rework);
                    var dayScrap = g.Count(x => x.Result == QualityResult.Scrap);
                    var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(g.Key), zone).ToString("yyyy-MM-dd");
                    return new QualityDayPoint(date, dayTotal, dayPassed, dayFailed, dayRework, dayScrap, dayTotal > 0 ? dayPassed / (double)dayTotal : null);
                })
                .ToList();
            var codes = await db.QualityDefectCodes.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            var defectRows = await query.Where(x => x.Result != QualityResult.Passed)
                .GroupBy(x => x.DefectCodeId)
                .Select(g => new { DefectCodeId = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count).ToListAsync(ct);
            var byDefect = defectRows.Select(g =>
            {
                var code = g.DefectCodeId is int id ? codes.GetValueOrDefault(id) : null;
                return new QualityDefectPoint(g.DefectCodeId, code?.Code ?? "", code?.Name ?? "未分类", code?.Category ?? "", g.Count);
            }).ToList();
            var areas = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var areaRows = await query.GroupBy(x => x.AreaId)
                .Select(g => new
                {
                    AreaId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byArea = areaRows.Select(g => new QualityAreaPoint(g.AreaId, areas.GetValueOrDefault(g.AreaId, $"#{g.AreaId}"),
                g.Total, g.Passed, g.Failed, g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();
            var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var deviceRows = await query.Where(x => x.DeviceId != null).GroupBy(x => x.DeviceId!.Value)
                .Select(g => new
                {
                    DeviceId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byDevice = deviceRows.Select(g => new QualityDevicePoint(g.DeviceId, devices.GetValueOrDefault(g.DeviceId, $"#{g.DeviceId}"),
                g.Total, g.Passed, g.Failed, g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();
            var processUnits = await db.ProcessUnits.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var unitRows = await query.Where(x => x.ProcessUnitId != null).GroupBy(x => x.ProcessUnitId!.Value)
                .Select(g => new
                {
                    ProcessUnitId = g.Key, Total = g.Count(),
                    Passed = g.Count(x => x.Result == QualityResult.Passed),
                    Failed = g.Count(x => x.Result == QualityResult.Failed)
                })
                .OrderByDescending(g => g.Total).ToListAsync(ct);
            var byProcessUnit = unitRows.Select(g => new QualityProcessUnitPoint(g.ProcessUnitId,
                processUnits.GetValueOrDefault(g.ProcessUnitId, $"#{g.ProcessUnitId}"), g.Total, g.Passed, g.Failed,
                g.Total > 0 ? g.Passed / (double)g.Total : null)).ToList();
            var inspectionIds = query.Select(x => x.Id);
            var openDispositions = runtime.QualityDispositions.AsNoTracking()
                .Where(x => x.Status != QualityDispositionStatus.Closed && inspectionIds.Contains(x.InspectionId));
            var pending = await openDispositions.CountAsync(ct);
            var overdue = await openDispositions.CountAsync(x => x.DueTs != null && x.DueTs < now, ct);
            var summary = new QualitySummaryView(total, passed, failed, rework, scrap,
                Rate(passed), firstPassYield, Rate(passed), Rate(scrap), Rate(rework), Rate(failed + rework + scrap),
                pending, overdue, byDay, byDefect, byArea, byDevice, byProcessUnit);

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
        });

        group.MapPost("", async (QualityInspectionRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (request.Result is null) return EndpointHelpers.BadRequest("请选择检验结果");
            if (await EndpointHelpers.RequireAreaAsync(http, request.AreaId, Permission.Control, "录入质量检验") is { } denied)
                return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            if (await ValidateReferencesAsync(db, runtime, http, request, ct) is { } error) return error;
            var now = ScadaTime.NowMs();
            var inspection = new QualityInspection
            {
                AreaId = request.AreaId, DeviceId = request.DeviceId, TagId = request.TagId,
                Result = request.Result.Value, DefectCodeId = request.DefectCodeId, Ts = request.Ts ?? now,
                CreatedTs = now, UpdatedTs = now, CreatedBy = http.User.GetUserName(),
                Version = 1, RecheckOfId = request.RecheckOfId,
                ProductId = request.ProductId, ProcessUnitId = request.ProcessUnitId,
                StandardId = request.StandardId, StandardVersion = request.StandardVersion,
                MatchSource = ParseMatchSource(request.MatchSource), SnBindingId = request.SnBindingId
            };
            Apply(inspection, request);
            var validation = QualityValidation.Inspection(inspection);
            if (validation is not null) return EndpointHelpers.BadRequest(validation);
            var items = await BuildItemsAsync(db, request, ct);
            if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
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
            if (await ValidateReferencesAsync(db, runtime, http, request, ct) is { } error) return error;
            var items = await BuildItemsAsync(db, request, ct);
            if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
            if (items.Rows.Any(x => !x.Passed) && request.Result.Value == QualityResult.Passed)
                return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
            var before = EndpointHelpers.JsonCopy(inspection);
            Apply(inspection, request);
            inspection.AreaId = request.AreaId; inspection.DeviceId = request.DeviceId; inspection.TagId = request.TagId;
            inspection.Result = request.Result.Value; inspection.DefectCodeId = request.DefectCodeId;
            inspection.Ts = request.Ts ?? inspection.Ts; inspection.UpdatedTs = ScadaTime.NowMs();
            inspection.UpdatedBy = http.User.GetUserName();
            inspection.AmendmentReason = request.AmendmentReason!.Trim();
            inspection.ProductId = request.ProductId; inspection.ProcessUnitId = request.ProcessUnitId;
            inspection.StandardId = request.StandardId; inspection.StandardVersion = request.StandardVersion;
            inspection.MatchSource = ParseMatchSource(request.MatchSource);
            inspection.SnBindingId = request.SnBindingId;
            inspection.Version++;
            var validation = QualityValidation.Inspection(inspection);
            if (validation is not null) return EndpointHelpers.BadRequest(validation);
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                if (request.Items is not null)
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
        Results.Conflict(new { message = "记录已被他人修改，请刷新后重试", currentVersion = version });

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

    internal static async Task<(List<QualityInspectionItem> Rows, string? Error)> BuildItemsAsync(
        ConfigDbContext db, QualityInspectionRequest request, CancellationToken ct)
    {
        if (request.Items is null || request.Items.Count == 0) return ([], null);
        var itemIds = request.Items.Where(x => x.StandardItemId != null).Select(x => x.StandardItemId!.Value).Distinct().ToArray();
        var standardItems = new Dictionary<int, QualityStandardItem>();
        if (itemIds.Length > 0)
        {
            standardItems = await db.QualityStandardItems.AsNoTracking()
                .Where(x => itemIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        }
        var rows = new List<QualityInspectionItem>();
        var seq = 0;
        foreach (var item in request.Items)
        {
            seq++;
            var source = item.StandardItemId is int id ? standardItems.GetValueOrDefault(id) : null;
            if (item.StandardItemId is not null && source is null) return ([], "检验项目不存在");
            if (source is not null && request.StandardId is int standardId && source.StandardId != standardId)
                return ([], "检验项目不属于所选标准");
            var row = new QualityInspectionItem
            {
                StandardItemId = item.StandardItemId,
                Seq = source?.Seq ?? item.Seq ?? seq,
                Name = source?.Name ?? item.Name?.Trim() ?? "",
                Unit = source?.Unit ?? item.Unit?.Trim() ?? "",
                Nominal = source?.Nominal ?? item.Nominal,
                LowerTolerance = source?.LowerTolerance ?? item.LowerTolerance,
                UpperTolerance = source?.UpperTolerance ?? item.UpperTolerance,
                MeasuredValue = item.MeasuredValue,
                Note = item.Note?.Trim() ?? ""
            };
            if (row.Name.Length == 0) return ([], "检验项目名称不能为空");
            row.Passed = row.MeasuredValue is null
                ? !(source?.Required ?? false)
                : InTolerance(row.MeasuredValue.Value, row.Nominal, row.LowerTolerance, row.UpperTolerance);
            rows.Add(row);
        }
        return (rows, null);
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
        var inspectionIds = rows.Select(x => x.Id).ToArray();
        var codes = await db.QualityDefectCodes.AsNoTracking().Where(x => codeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var tags = await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var products = await db.ProductionProducts.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var units = await db.ProcessUnits.AsNoTracking().Where(x => unitIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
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
                    new QualityInspectionItemView(item.Id, item.StandardItemId,
                        item.StandardItemId is int standardItemId && standardItems.TryGetValue(standardItemId, out var standardItem)
                            ? standardItem.TagId : null,
                        item.Seq, item.Name, item.Unit, item.Nominal, item.LowerTolerance, item.UpperTolerance,
                        item.MeasuredValue, item.Passed, item.Note)).ToList());
        }).ToList();
    }

    internal static QualityDefectCodeView View(QualityDefectCode code) =>
        new(code.Id, code.Code, code.Name, code.Category, code.Enabled, code.Description);
}
