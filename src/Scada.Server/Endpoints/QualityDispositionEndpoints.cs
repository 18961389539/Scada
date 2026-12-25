using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Services;

namespace Scada.Server.Endpoints;

public sealed record QualityDispositionOpenRequest(string? Owner, string? Basis, long? DueTs);
public sealed record QualityDispositionDecideRequest(string? Method, string? Owner, string? Basis, long? DueTs);
public sealed record QualityDispositionCloseRequest(string? Note);
public sealed record QualityRecheckRequest(
    QualityResult? Result, int? DefectCodeId, string? Inspector, long? Ts, string? Note,
    IReadOnlyList<QualityInspectionItemRequest>? Items,
    string? Instrument = null, double? RawReading = null);

public sealed record QualityDispositionEventView(
    long Id, long Ts, string User, string Action, QualityDispositionStatus FromStatus,
    QualityDispositionStatus ToStatus, string Basis, string Note);

public sealed record QualityDispositionView(
    int Id, int InspectionId, int Round, QualityDispositionStatus Status, QualityDispositionMethod Method,
    string Owner, string Basis, long OpenedTs, string OpenedBy, long? DueTs, long? DecidedTs,
    string DecidedBy, long? ClosedTs, string ClosedBy, string CloseNote, int? RecheckInspectionId,
    long UpdatedTs, IReadOnlyList<QualityDispositionEventView> Events);

public sealed record QualityDispositionListItem(
    int Id, int InspectionId, int Round, string Sn, string BatchNo, string Product, int AreaId,
    QualityResult InspectionResult, QualityDispositionStatus Status, QualityDispositionMethod Method,
    string Owner, string Basis, long OpenedTs, long? DueTs, long? ClosedTs);

public sealed record QualityDispositionPageView(
    int Total, int Page, int PageSize, IReadOnlyList<QualityDispositionListItem> Items);

public static class QualityDispositionEndpoints
{
    public static void Map(RouteGroupBuilder app)
    {
        var group = app.MapGroup("/dispositions");

        group.MapGet("", async (QualityDispositionStatus? status, int? areaId, string? owner, int? inspectionId,
            int? page, int? pageSize, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.QualityDispositions.AsNoTracking();
            if (status is QualityDispositionStatus value) query = query.Where(x => x.Status == value);
            if (owner is { Length: > 0 }) query = query.Where(x => x.Owner.Contains(owner.Trim()));
            if (inspectionId is int inspection) query = query.Where(x => x.InspectionId == inspection);
            var dispositions = await query.OrderBy(x => x.Status == QualityDispositionStatus.Closed)
                .ThenByDescending(x => x.UpdatedTs).ToListAsync(ct);
            var inspections = await runtime.QualityInspections.IgnoreQueryFilters().AsNoTracking()
                .Where(x => dispositions.Select(d => d.InspectionId).Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var areas = visible.ToArray();
                dispositions = dispositions.Where(x => inspections.TryGetValue(x.InspectionId, out var i) && areas.Contains(i.AreaId)).ToList();
            }
            if (areaId is int area)
                dispositions = dispositions.Where(x => inspections.TryGetValue(x.InspectionId, out var i) && i.AreaId == area).ToList();
            var total = dispositions.Count;
            var currentPage = Math.Clamp(page ?? 1, 1, 100000);
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var items = dispositions.Skip((currentPage - 1) * size).Take(size).Select(x =>
            {
                var inspection = inspections[x.InspectionId];
                return new QualityDispositionListItem(x.Id, x.InspectionId, x.Round, inspection.Sn, inspection.BatchNo,
                    inspection.Product, inspection.AreaId, inspection.Result, x.Status, x.Method, x.Owner, x.Basis,
                    x.OpenedTs, x.DueTs, x.ClosedTs);
            }).ToList();
            return Results.Ok(new QualityDispositionPageView(total, currentPage, size, items));
        }).Produces<QualityDispositionPageView>();

        group.MapGet("/{id:int}", async (int id, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var disposition = await runtime.QualityDispositions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (disposition is null) return Results.NotFound();
            if (await RequireViewAsync(http, runtime, disposition.InspectionId, ct) is { } denied) return denied;
            var events = await runtime.QualityDispositionEvents.AsNoTracking()
                .Where(x => x.DispositionId == id).OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct);
            return Results.Ok(View(disposition, events));
        }).Produces<QualityDispositionView>();

        app.MapPost("/inspections/{inspectionId:int}/disposition", async (int inspectionId,
            QualityDispositionOpenRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            var basis = request.Basis?.Trim() ?? "";
            if (basis.Length == 0) return EndpointHelpers.BadRequest("必须填写处置依据");
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var inspection = await runtime.QualityInspections.FirstOrDefaultAsync(x => x.Id == inspectionId, ct);
            if (inspection is null) return Results.NotFound();
            if (inspection.Result == QualityResult.Passed) return EndpointHelpers.BadRequest("合格记录不能创建处置单");
            if (await EndpointHelpers.RequireAreaAsync(http, inspection.AreaId, Permission.Control, "创建不合格处置") is { } denied)
                return denied;
            var existing = await runtime.QualityDispositions
                .Where(x => x.InspectionId == inspectionId && x.Status != QualityDispositionStatus.Closed)
                .OrderByDescending(x => x.Round).FirstOrDefaultAsync(ct);
            if (existing is not null) return Results.Ok(await LoadViewAsync(runtime, existing.Id, ct));
            var round = await runtime.QualityDispositions.Where(x => x.InspectionId == inspectionId)
                .MaxAsync(x => (int?)x.Round, ct) ?? 0;
            var now = ScadaTime.NowMs();
            var disposition = new QualityDisposition
            {
                InspectionId = inspectionId, Round = round + 1, Status = QualityDispositionStatus.Pending,
                Method = QualityDispositionMethod.None, Owner = request.Owner?.Trim() ?? http.User.GetUserName(),
                Basis = basis, OpenedTs = now, OpenedBy = http.User.GetUserName(), DueTs = request.DueTs,
                UpdatedTs = now
            };
            runtime.QualityDispositions.Add(disposition);
            await runtime.SaveChangesAsync(ct);
            AddEvent(runtime, disposition, http.User.GetUserName(), "open", QualityDispositionStatus.Pending,
                QualityDispositionStatus.Pending, basis, "");
            runtime.OperationLogs.Add(Audit.Change(http, $"创建不合格处置：{inspection.Sn}", "QualityDisposition",
                disposition.Id, null, disposition));
            await runtime.SaveChangesAsync(ct);
            return Results.Created($"/api/quality/dispositions/{disposition.Id}", await LoadViewAsync(runtime, disposition.Id, ct));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<QualityDispositionView>();

        group.MapPost("/{id:int}/decide", async (int id, QualityDispositionDecideRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!Enum.TryParse<QualityDispositionMethod>(request.Method, true, out var method) ||
                method is not (QualityDispositionMethod.Rework or QualityDispositionMethod.Scrap))
                return EndpointHelpers.BadRequest("处置方式必须为返工或报废");
            var basis = request.Basis?.Trim() ?? "";
            if (basis.Length == 0) return EndpointHelpers.BadRequest("必须填写处置依据");
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var disposition = await runtime.QualityDispositions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (disposition is null) return Results.NotFound();
            if (disposition.Status != QualityDispositionStatus.Pending)
                return EndpointHelpers.BadRequest("只有待处置状态可以做出返工或报废决定");
            if (await EndpointHelpers.RequireAreaAsync(http, await AreaOfAsync(runtime, disposition.InspectionId, ct),
                    Permission.Configure, "处置不合格记录") is { } denied) return denied;
            var now = ScadaTime.NowMs();
            var before = new { disposition.Status, disposition.Method };
            disposition.Method = method;
            disposition.Owner = request.Owner?.Trim() ?? disposition.Owner;
            disposition.Basis = basis;
            disposition.DecidedTs = now;
            disposition.DecidedBy = http.User.GetUserName();
            disposition.DueTs = request.DueTs ?? disposition.DueTs;
            disposition.UpdatedTs = now;
            if (method == QualityDispositionMethod.Scrap)
            {
                disposition.Status = QualityDispositionStatus.Closed;
                disposition.ClosedTs = now;
                disposition.ClosedBy = http.User.GetUserName();
                disposition.CloseNote = basis;
                AddEvent(runtime, disposition, http.User.GetUserName(), "scrap-close",
                    QualityDispositionStatus.Pending, QualityDispositionStatus.Closed, basis, "报废结案");
            }
            else
            {
                disposition.Status = QualityDispositionStatus.Rework;
                AddEvent(runtime, disposition, http.User.GetUserName(), "rework",
                    QualityDispositionStatus.Pending, QualityDispositionStatus.Rework, basis, "");
            }
            runtime.OperationLogs.Add(Audit.Change(http, $"处置不合格记录：{method}", "QualityDisposition",
                disposition.Id, before, new { disposition.Status, disposition.Method }));
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(await LoadViewAsync(runtime, disposition.Id, ct));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityDispositionView>();

        group.MapPost("/{id:int}/recheck", async (int id, QualityRecheckRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            if (request.Result is null) return EndpointHelpers.BadRequest("请选择复检结果");
            if (request.Result != QualityResult.Passed && request.DefectCodeId is null)
                return EndpointHelpers.BadRequest("非合格复检必须选择缺陷代码");
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            if (request.DefectCodeId is int defectCodeId)
            {
                var defect = await db.QualityDefectCodes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == defectCodeId, ct);
                if (defect is null || !defect.Enabled) return EndpointHelpers.BadRequest("缺陷代码不存在或已停用");
            }
            var disposition = await runtime.QualityDispositions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (disposition is null) return Results.NotFound();
            if (disposition.Status != QualityDispositionStatus.Rework)
                return EndpointHelpers.BadRequest("只有返工中的处置单可以复检");
            var original = await runtime.QualityInspections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == disposition.InspectionId, ct);
            if (original is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, original.AreaId, Permission.Control, "录入复检") is { } denied)
                return denied;
            // 复检按“当前生效标准”判定：标准变更后可按新版本复检合格；原首检记录及其标准快照保持不变。
            var activeStandard = original.ProductId is int originalProduct && original.ProcessUnitId is int originalUnit
                ? await db.QualityStandards.AsNoTracking()
                    .Where(x => x.ProductId == originalProduct && x.ProcessUnitId == originalUnit &&
                        x.Status == QualityStandardStatus.Active)
                    .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct)
                : null;
            var recheckStandardId = activeStandard?.Id ?? original.StandardId;
            var recheckStandardVersion = activeStandard?.Version ?? original.StandardVersion;
            var recheckItems = await MapRecheckItemsAsync(db, original, recheckStandardId, request.Items, ct);
            if (recheckItems.Error is not null) return EndpointHelpers.BadRequest(recheckItems.Error);
            var requestForItems = new QualityInspectionRequest(original.Sn, original.BatchNo, original.Product, original.AreaId,
                original.DeviceId, original.TagId, request.Result, request.DefectCodeId, request.Inspector, request.Ts,
                request.Note, null, null, original.ProductId, original.ProcessUnitId, recheckStandardId,
                recheckStandardVersion, original.MatchSource.ToString(), original.SnBindingId, original.Id,
                recheckItems.Items, request.Instrument, request.RawReading);
            var items = await BuildItems(db, requestForItems, ct);
            if (items.Error is not null) return EndpointHelpers.BadRequest(items.Error);
            if (await QualityInspectionService.ValidateStandardItemsAsync(db, recheckStandardId, original.ProductId,
                    original.ProcessUnitId, request.Result.Value, items.Rows, ct) is { } standardError)
                return EndpointHelpers.BadRequest(standardError);
            if (items.Rows.Any(x => !x.Passed) && request.Result == QualityResult.Passed)
                return EndpointHelpers.BadRequest("存在超差检验项，不能判为合格");
            var now = ScadaTime.NowMs();
            var inspection = new QualityInspection
            {
                Sn = original.Sn, BatchNo = original.BatchNo, Product = original.Product, AreaId = original.AreaId,
                DeviceId = original.DeviceId, TagId = original.TagId, Result = request.Result.Value,
                DefectCodeId = request.DefectCodeId, Inspector = request.Inspector?.Trim() ?? "",
                Instrument = request.Instrument is null ? original.Instrument : request.Instrument.Trim(),
                Ts = request.Ts ?? now, Note = request.Note?.Trim() ?? "", RecheckOfId = original.Id,
                ProductId = original.ProductId, ProcessUnitId = original.ProcessUnitId, StandardId = recheckStandardId,
                StandardVersion = recheckStandardVersion, MatchSource = original.MatchSource,
                SnBindingId = original.SnBindingId, Version = 1, CreatedTs = now, UpdatedTs = now,
                CreatedBy = http.User.GetUserName()
            };
            if (QualityValidation.Inspection(inspection) is { } validation) return EndpointHelpers.BadRequest(validation);
            var before = new { disposition.Status, disposition.Round };
            await using var transaction = await runtime.Database.BeginTransactionAsync(ct);
            try
            {
                runtime.QualityInspections.Add(inspection);
                await runtime.SaveChangesAsync(ct);
                foreach (var item in items.Rows) item.InspectionId = inspection.Id;
                runtime.QualityInspectionItems.AddRange(items.Rows);
                disposition.RecheckInspectionId = inspection.Id;
                disposition.UpdatedTs = now;
                if (request.Result == QualityResult.Passed)
                {
                    disposition.Status = QualityDispositionStatus.Recheck;
                    AddEvent(runtime, disposition, http.User.GetUserName(), "recheck-pass",
                        QualityDispositionStatus.Rework, QualityDispositionStatus.Recheck, "", $"复检记录 #{inspection.Id}");
                }
                else
                {
                    disposition.Status = QualityDispositionStatus.Pending;
                    disposition.Round++;
                    AddEvent(runtime, disposition, http.User.GetUserName(), "recheck-fail",
                        QualityDispositionStatus.Rework, QualityDispositionStatus.Pending, "", $"复检记录 #{inspection.Id}");
                }
                QualityInspectionService.AddRevision(runtime, inspection.Id, inspection.CreatedBy, "", "create", null, inspection);
                runtime.OperationLogs.Add(Audit.Change(http, $"复检质量检验：{inspection.Sn}", "QualityInspection",
                    inspection.Id, null, inspection));
                runtime.OperationLogs.Add(Audit.Change(http, "不合格复检", "QualityDisposition", disposition.Id,
                    before, new { disposition.Status, disposition.Round, disposition.RecheckInspectionId }));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.Ok(await LoadViewAsync(runtime, disposition.Id, ct));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<QualityDispositionView>();

        group.MapPost("/{id:int}/close", async (int id, QualityDispositionCloseRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var disposition = await runtime.QualityDispositions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (disposition is null) return Results.NotFound();
            if (disposition.Status != QualityDispositionStatus.Recheck)
                return EndpointHelpers.BadRequest("只有复检合格的处置单可以结案");
            if (await EndpointHelpers.RequireAreaAsync(http, await AreaOfAsync(runtime, disposition.InspectionId, ct),
                    Permission.Configure, "结案不合格处置") is { } denied) return denied;
            var now = ScadaTime.NowMs();
            var before = new { disposition.Status };
            disposition.Status = QualityDispositionStatus.Closed;
            disposition.ClosedTs = now;
            disposition.ClosedBy = http.User.GetUserName();
            disposition.CloseNote = request.Note?.Trim() ?? "";
            disposition.UpdatedTs = now;
            AddEvent(runtime, disposition, http.User.GetUserName(), "close",
                QualityDispositionStatus.Recheck, QualityDispositionStatus.Closed, disposition.Basis, disposition.CloseNote);
            runtime.OperationLogs.Add(Audit.Change(http, "不合格处置结案", "QualityDisposition", disposition.Id,
                before, new { disposition.Status, disposition.CloseNote }));
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(await LoadViewAsync(runtime, disposition.Id, ct));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityDispositionView>();
    }

    private static Task<(List<QualityInspectionItem> Rows, string? Error)> BuildItems(
        ConfigDbContext db, QualityInspectionRequest request, CancellationToken ct) =>
        QualityInspectionService.BuildItemsAsync(db, request, ct);

    // 标准换版后复检：前端可能仍提交旧版标准项 ID，按名称映射到新版标准项，保留测量值并重新按新版上下限判定。
    private static async Task<(IReadOnlyList<QualityInspectionItemRequest>? Items, string? Error)> MapRecheckItemsAsync(
        ConfigDbContext db, QualityInspection original, int? recheckStandardId,
        IReadOnlyList<QualityInspectionItemRequest>? requested, CancellationToken ct)
    {
        if (requested is null || requested.Count == 0 || recheckStandardId is null ||
            recheckStandardId == original.StandardId)
            return (requested, null);
        var activeItems = await db.QualityStandardItems.AsNoTracking()
            .Where(x => x.StandardId == recheckStandardId.Value).ToListAsync(ct);
        var activeIds = activeItems.Select(x => x.Id).ToHashSet();
        var activeByName = activeItems
            .GroupBy(x => x.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Seq).First().Id, StringComparer.OrdinalIgnoreCase);
        var oldNames = original.StandardId is int oldStandardId
            ? await db.QualityStandardItems.AsNoTracking()
                .Where(x => x.StandardId == oldStandardId)
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct)
            : new Dictionary<int, string>();
        var mapped = new List<QualityInspectionItemRequest>(requested.Count);
        foreach (var item in requested)
        {
            if (item.StandardItemId is int oldId && !activeIds.Contains(oldId))
            {
                var name = oldNames.GetValueOrDefault(oldId) ?? item.Name?.Trim();
                if (!string.IsNullOrWhiteSpace(name) &&
                    activeByName.TryGetValue(name.Trim(), out var mappedId))
                {
                    mapped.Add(item with { StandardItemId = mappedId });
                }
                else
                {
                    return (null, $"检验项目「{name ?? item.Name ?? oldId.ToString()}」不属于当前标准");
                }
            }
            else
            {
                mapped.Add(item);
            }
        }
        return (mapped, null);
    }

    private static async Task<QualityDispositionView> LoadViewAsync(RuntimeDbContext runtime, int id, CancellationToken ct)
    {
        var disposition = await runtime.QualityDispositions.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var events = await runtime.QualityDispositionEvents.AsNoTracking()
            .Where(x => x.DispositionId == id).OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct);
        return View(disposition, events);
    }

    internal static QualityDispositionView View(QualityDisposition x, IReadOnlyList<QualityDispositionEvent> events) => new(
        x.Id, x.InspectionId, x.Round, x.Status, x.Method, x.Owner, x.Basis, x.OpenedTs, x.OpenedBy,
        x.DueTs, x.DecidedTs, x.DecidedBy, x.ClosedTs, x.ClosedBy, x.CloseNote, x.RecheckInspectionId,
        x.UpdatedTs, events.Select(e => new QualityDispositionEventView(e.Id, e.Ts, e.User, e.Action,
            e.FromStatus, e.ToStatus, e.Basis, e.Note)).ToList());

    private static void AddEvent(RuntimeDbContext runtime, QualityDisposition disposition, string user, string action,
        QualityDispositionStatus from, QualityDispositionStatus to, string basis, string note)
    {
        runtime.QualityDispositionEvents.Add(new QualityDispositionEvent
        {
            DispositionId = disposition.Id, Ts = ScadaTime.NowMs(), User = user, Action = action,
            FromStatus = from, ToStatus = to, Basis = basis, Note = note
        });
    }

    private static async Task<int> AreaOfAsync(RuntimeDbContext runtime, int inspectionId, CancellationToken ct) =>
        await runtime.QualityInspections.Where(x => x.Id == inspectionId).Select(x => x.AreaId).FirstAsync(ct);

    private static async Task<IResult?> RequireViewAsync(HttpContext http, RuntimeDbContext runtime, int inspectionId, CancellationToken ct) =>
        await EndpointHelpers.RequireAreaAsync(http, await AreaOfAsync(runtime, inspectionId, ct), Permission.View, "查看不合格处置");
}
