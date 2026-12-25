using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control;
using Scada.Server.Control.Policies;
using Scada.Server.Recipes.Mappers;
using Scada.Server.Recipes.Policies;
using Scada.Server.Recipes.Validators;

namespace Scada.Server.Endpoints;

public sealed record ProductionBatchCheckRequest(int RecipeId, int Version, int? SequenceId, int UnitId);
public sealed record ProductionBatchStartRequest(string BatchNumber, int RecipeId, int Version, int? SequenceId, int UnitId, bool Confirmed, string? Challenge = null);
public sealed record ProductionBatchReviewRequest(string? Kind, string? Result, string? Note);
public sealed record ProductionBatchQuantitiesRequest(int GoodCount, int ScrapCount, int ReworkCount, int PendingInspectionCount, int? TotalCount = null, string? Note = null);

public static class ProductionBatchEndpoints
{
    public static void MapProductionBatchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/production-batches").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/", async (string? batchNumber, int? recipeId, int? recipeVersion, int? before, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ProductionBatches.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(batchNumber))
            {
                var key = batchNumber.Trim();
                query = query.Where(x => x.BatchNumber.Contains(key));
            }
            if (recipeId is int recipe) query = query.Where(x => x.RecipeId == recipe);
            if (recipeVersion is int version) query = query.Where(x => x.RecipeVersion == version);
            if (access.AreasWith(Permission.View) is { } areas) { var allowed = areas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            if (before is int cursor) query = query.Where(x => x.Id < cursor);
            var rows = await query.OrderByDescending(x => x.Id).Take(201).ToListAsync(ct);
            var more = rows.Count > 200;
            if (more) rows.RemoveAt(rows.Count - 1);
            EndpointHelpers.MarkPage(http, more, rows.Count > 0 ? rows[^1].Id : null);
            return Results.Ok(rows.Select(ListView));
        });

        // 异常复核队列：两类异常分开返回，各自带证据与复核入口。
        group.MapGet("/reviews", async (string? kind, bool? includeResolved, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            ProductionBatchReviewKind? filter = null;
            if (!string.IsNullOrWhiteSpace(kind))
            {
                if (!Enum.TryParse<ProductionBatchReviewKind>(kind.Trim(), true, out var parsed) || parsed == ProductionBatchReviewKind.None)
                    return EndpointHelpers.BadRequest("未知的批次复核类型");
                filter = parsed;
            }
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ProductionBatches.AsNoTracking().AsQueryable();
            if (access.AreasWith(Permission.View) is { } allowedAreas) { var allowed = allowedAreas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            var rows = await query.OrderByDescending(x => x.Id).Take(500).ToListAsync(ct);
            var downloadIds = rows.Where(x => x.RecipeDownloadId is int).Select(x => x.RecipeDownloadId!.Value).Distinct().ToList();
            var downloads = downloadIds.Count == 0
                ? new Dictionary<int, RecipeDownload>()
                : await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var attempts = new List<TraceabilityAttempt>();
            if (rows.Count > 0)
            {
                var areas = rows.Select(x => x.AreaId).Distinct().ToList();
                var minTs = rows.Min(x => x.StartedTs);
                var kinds = new[] { TraceabilityFailureKind.Interrupted, TraceabilityFailureKind.ReadFailed, TraceabilityFailureKind.PersistenceFailed };
                attempts = await runtime.TraceabilityAttempts.AsNoTracking()
                    .Where(x => areas.Contains(x.AreaId) && x.StartedTs >= minTs && kinds.Contains(x.FailureKind))
                    .ToListAsync(ct);
            }
            var recipeNotStarted = new List<object>();
            var traceabilityInterrupted = new List<object>();
            foreach (var batch in rows)
            {
                var batchAttempts = AttemptsForBatch(attempts, batch);
                downloads.TryGetValue(batch.RecipeDownloadId ?? 0, out var download);
                var detected = ProductionBatchReviewRules.Detect(batch, download, batchAttempts);
                if (detected == ProductionBatchReviewKind.None) continue;
                var resolved = batch.ReviewResolved && batch.ReviewKind == detected;
                if (resolved && includeResolved != true) continue;
                if (filter is ProductionBatchReviewKind only && detected != only) continue;
                var view = ReviewView(batch, detected, batchAttempts, resolved);
                if (detected == ProductionBatchReviewKind.RecipeEffectiveNotStarted) recipeNotStarted.Add(view);
                else traceabilityInterrupted.Add(view);
            }
            return Results.Ok(new
            {
                recipeEffectiveNotStarted = recipeNotStarted,
                startedTraceabilityInterrupted = traceabilityInterrupted,
                counts = new { recipeEffectiveNotStarted = recipeNotStarted.Count, startedTraceabilityInterrupted = traceabilityInterrupted.Count }
            });
        });

        group.MapGet("/{id:int}", async (int id, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var batch = await runtime.ProductionBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (batch is null || !(await http.GetAccessAsync()).Has(Permission.View, batch.AreaId)) return Results.NotFound();
            RecipeDownload? download = null;
            ControlSequenceRun? run = null;
            ControlRequest? request = null;
            if (batch.RecipeDownloadId is int did)
                download = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == did, ct);
            if (batch.ControlSequenceRunId is int rid)
                run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rid, ct);
            if (batch.SequenceRequestId is Guid qid)
                request = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == qid, ct);
            var attempts = await runtime.TraceabilityAttempts.AsNoTracking()
                .Where(x => x.AreaId == batch.AreaId && x.StartedTs >= batch.StartedTs
                    && (batch.EndedTs == null || x.StartedTs <= batch.EndedTs))
                .OrderByDescending(x => x.StartedTs)
                .Take(100)
                .ToListAsync(ct);
            var detected = ProductionBatchReviewRules.Detect(batch, download, attempts);
            var reviewKind = detected != ProductionBatchReviewKind.None ? detected : batch.ReviewKind;

            var ids = new List<string> { batch.Id.ToString(CultureInfo.InvariantCulture) };
            if (batch.RecipeDownloadId is int d) ids.Add(d.ToString(CultureInfo.InvariantCulture));
            if (batch.ControlSequenceRunId is int r) ids.Add(r.ToString(CultureInfo.InvariantCulture));
            var types = new[] { "ProductionBatch", "RecipeDownload", "ControlSequenceRun", "ControlRequest" };
            var audits = await runtime.OperationLogs.AsNoTracking()
                .Where(x => types.Contains(x.TargetType) && x.TargetId != null && ids.Contains(x.TargetId))
                .OrderBy(x => x.Ts)
                .Take(200)
                .Select(x => new { x.Ts, x.UserName, x.Action, x.Result, x.Details, x.TargetType })
                .ToListAsync(ct);
            return Results.Ok(DetailView(batch, download, run, request, audits, attempts, reviewKind));
        });

        group.MapPost("/check", async (ProductionBatchCheckRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, RecipeService recipes, ControlWorkflowService workflow, BatchConfirmationStore confirmations, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            try
            {
                var (template, recipe, version, sequence, denied) = await LoadAndAuthorizeAsync(http, db, request.RecipeId, request.Version, request.SequenceId, ct);
                if (denied is not null) return await Audit.ForbidAsync(http, $"预检查批次 {recipe.Name}", denied, "Recipe", recipe.Id);
                var (unit, unitError) = await ProcessUnitRules.RequireAsync(db, request.UnitId, template.AreaId, template.UnitId, sequence?.UnitId, ct);
                var check = await recipes.CheckAsync(template, recipe, version, ControlHttp.Actor(http), ct);
                var refusals = check.Refusals.ToList();
                if (unitError is not null) refusals.Add(unitError);
                else
                {
                    await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                    if (await runtime.ProductionBatches.AnyAsync(x => x.UnitId == unit.Id && (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running), ct))
                        refusals.Add("该过程单元已有进行中的批次");
                }
                var dual = check.DualApproval;
                if (sequence is not null)
                {
                    var preflight = await workflow.CheckStartAsync(sequence, ControlHttp.Actor(http), ct);
                    if (!preflight.Ok) refusals.AddRange(preflight.Refusals);
                    dual = dual || sequence.DualApproval;
                }
                    var grant = confirmations.Grant(ControlHttp.Actor(http).UserId, "production-batch", recipe.Id, Fingerprint(template, recipe, version, sequence, request.UnitId), RecipeService.Observation(check));
                return Results.Ok(new
                {
                    recipeId = recipe.Id, version = version.Version, sequenceId = sequence?.Id, sequenceName = sequence?.Name,
                    unitId = unit?.Id ?? request.UnitId, unitName = unit?.Name,
                    areaId = template.AreaId, recipeName = recipe.Name, dualApproval = dual,
                    ok = refusals.Count == 0, refusals,
                    check.Parameters,
                    confirmationChallenge = grant.Challenge, confirmationExpiresTs = grant.ExpiresTs
                });
            }
            catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
        }).RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();

        group.MapPost("/", async (ProductionBatchStartRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, ProductionBatchService batches, BatchConfirmationStore confirmations, CancellationToken ct) =>
        {
            var number = request.BatchNumber?.Trim() ?? "";
            if (number.Length is 0 or > 100) return EndpointHelpers.BadRequest("批号须为 1～100 个字符");
            if (request.RecipeId <= 0) return EndpointHelpers.BadRequest("批次必须绑定配方");
            await using var db = await factory.CreateDbContextAsync(ct);
            try
            {
                var (template, recipe, version, sequence, denied) = await LoadAndAuthorizeAsync(http, db, request.RecipeId, request.Version, request.SequenceId, ct);
                if (denied is not null) return await Audit.ForbidAsync(http, $"开始批次 {number}", denied, "Recipe", recipe.Id);
                if (!request.Confirmed) return EndpointHelpers.BadRequest("开始批次前须确认");
                var consumed = confirmations.Consume(ControlHttp.Actor(http).UserId, "production-batch", recipe.Id, Fingerprint(template, recipe, version, sequence, request.UnitId), request.Challenge);
                if (!consumed.Ok)
                    return EndpointHelpers.BadRequest("开始批次前须先调用检查接口并在确认框中确认");
                var batch = await batches.StartAsync(number, recipe.Id, version.Version, sequence?.Id, request.UnitId, ControlHttp.Actor(http), ct, consumed.Observation);
                return Results.Ok(ListView(batch));
            }
            catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        group.MapPost("/{id:int}/abort", async (int id, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, ProductionBatchService batches, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var batch = await runtime.ProductionBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (batch is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, batch.AreaId))
                return await Audit.ForbidAsync(http, $"中止批次 {batch.BatchNumber}", "无该区域的控制权限", "ProductionBatch", id);
            return await batches.AbortAsync(id, ControlHttp.Actor(http), ct) ? Results.Accepted() : ApiProblem.Conflict("批次已结束");
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        // 异常复核：只记录复核结论，不把“配方生效但未开工”的批次改成完成，也不自动重试顺控或补采追溯。
        group.MapPost("/{id:int}/review", async (int id, ProductionBatchReviewRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var batch = await runtime.ProductionBatches.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (batch is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Control, batch.AreaId))
                return await Audit.ForbidAsync(http, $"复核批次 {batch.BatchNumber}", "无该区域的控制权限", "ProductionBatch", id);
            if (!Enum.TryParse<ProductionBatchReviewResult>(request.Result?.Trim(), true, out var result))
                return EndpointHelpers.BadRequest("请选择复核结果");
            var note = request.Note?.Trim();
            if (note?.Length > 500) return EndpointHelpers.BadRequest("复核说明最多 500 字");
            RecipeDownload? download = null;
            if (batch.RecipeDownloadId is int did)
                download = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == did, ct);
            var attempts = await runtime.TraceabilityAttempts.AsNoTracking()
                .Where(x => x.AreaId == batch.AreaId && x.StartedTs >= batch.StartedTs
                    && (batch.EndedTs == null || x.StartedTs <= batch.EndedTs))
                .OrderByDescending(x => x.StartedTs).Take(100).ToListAsync(ct);
            var detected = ProductionBatchReviewRules.Detect(batch, download, attempts);
            var actualKind = detected != ProductionBatchReviewKind.None ? detected : batch.ReviewKind;
            if (actualKind == ProductionBatchReviewKind.None) return ApiProblem.Conflict("批次当前没有待复核异常");
            if (!string.IsNullOrWhiteSpace(request.Kind))
            {
                if (!Enum.TryParse<ProductionBatchReviewKind>(request.Kind.Trim(), true, out var requestedKind)
                    || requestedKind != actualKind)
                    return EndpointHelpers.BadRequest("复核类型与批次当前异常不一致");
            }
            var now = ScadaTime.NowMs();
            var user = http.User.GetUserName();
            batch.ReviewKind = actualKind;
            batch.ReviewResult = result.ToString();
            batch.ReviewNote = note;
            batch.ReviewedBy = user;
            batch.ReviewedTs = now;
            batch.ReviewResolved = result == ProductionBatchReviewResult.Resolved;
            var resultLabel = result switch
            {
                ProductionBatchReviewResult.Resolved => "已核对并关闭",
                ProductionBatchReviewResult.Rejected => "复核不通过",
                _ => "继续待核对"
            };
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = ControlHttp.Actor(http).UserId, UserName = user, Ts = now,
                Action = $"复核批次 {batch.BatchNumber}（{ProductionBatchReviewRules.Label(actualKind)}）",
                Result = $"{resultLabel}：{(string.IsNullOrEmpty(note) ? "未填写说明" : note)}",
                TargetType = "ProductionBatch", TargetId = id.ToString(CultureInfo.InvariantCulture)
            });
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(ReviewView(batch, actualKind, attempts, batch.ReviewResolved));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite();

        // 批次结束后的数量核对：合格/报废/返工/待检四项，未核对不视为正常结批。
        group.MapPost("/{id:int}/quantities", ReconcileQuantitiesAsync).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite();
        group.MapPost("/{id:int}/reconcile-quantities", ReconcileQuantitiesAsync).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite();

        // 用批次冻结的配方版本还原为新草稿；不改变已开批次的记录，也不影响当前发布版本。
        group.MapPost("/{id:int}/restore-recipe", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var batch = await runtime.ProductionBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (batch is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (!access.Has(Permission.Configure, batch.AreaId))
                return await Audit.ForbidAsync(http, $"从批次 {batch.BatchNumber} 还原配方版本", "无该区域的配置权限", "ProductionBatch", id);
            await using var db = await factory.CreateDbContextAsync(ct);
            var recipe = await db.Recipes.SingleOrDefaultAsync(x => x.Id == batch.RecipeId, ct);
            if (recipe is null) return ApiProblem.Conflict("批次绑定的配方不存在或已删除，无法还原");
            ProductionBatchRecipeSnapshot? snapshot = null;
            if (!string.IsNullOrWhiteSpace(batch.RecipeSnapshotJson) && batch.RecipeSnapshotJson != "{}")
            {
                try { snapshot = JsonSerializer.Deserialize<ProductionBatchRecipeSnapshot>(batch.RecipeSnapshotJson, RecipeService.Json); }
                catch (JsonException) { snapshot = null; }
            }
            if (snapshot is null || snapshot.Parameters.Count == 0)
            {
                var source = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == batch.RecipeId && x.Version == batch.RecipeVersion, ct);
                if (source is null) return ApiProblem.Conflict("批次没有冻结的配方版本快照，无法还原");
                var template = await db.RecipeTemplates.AsNoTracking().SingleAsync(x => x.Id == recipe.TemplateId, ct);
                snapshot = new ProductionBatchRecipeSnapshot(
                    recipe.Id, recipe.Name, template.Id, template.Name, source.TemplateRevision, source.Version, source.Id,
                    source.Note, source.Source, source.StagingApplyTagId, source.PublishedBy, source.PublishedTs,
                    RecipeService.Parameters(source, template), RecipeService.Values(source));
            }
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            if (RecipeRules.ValidateParameters(snapshot.Parameters.ToList(), tags, snapshot.StagingApplyTagId) is string parameterError)
                return EndpointHelpers.BadRequest("还原失败：" + parameterError);
            if (RecipeService.Validate(snapshot.Parameters, snapshot.Values, tags) is { Count: > 0 } errors)
                return EndpointHelpers.BadRequest("还原失败：" + string.Join("；", errors.Take(10)));
            var now = ScadaTime.NowMs();
            var user = http.User.GetUserName();
            recipe.CurrentVersion++;
            recipe.UpdatedTs = now;
            recipe.UpdatedBy = user;
            var draft = new RecipeVersion
            {
                RecipeId = recipe.Id,
                Version = recipe.CurrentVersion,
                ValuesJson = JsonSerializer.Serialize(snapshot.Values, RecipeService.Json),
                ParametersJson = JsonSerializer.Serialize(snapshot.Parameters, RecipeService.Json),
                StagingApplyTagId = snapshot.StagingApplyTagId,
                TemplateRevision = snapshot.TemplateRevision,
                Status = RecipeVersionStatus.Draft,
                Source = "restore",
                Note = $"从批次 {batch.BatchNumber} 冻结版本 v{snapshot.Version} 还原",
                CreatedTs = now,
                CreatedBy = user
            };
            db.RecipeVersions.Add(draft);
            Audit.Enqueue(db, http, $"从批次 {batch.BatchNumber} 还原配方 {recipe.Name} v{snapshot.Version} 为草稿 v{draft.Version}", "Recipe", recipe.Id, null,
                new { sourceBatchNumber = batch.BatchNumber, sourceVersion = snapshot.Version, draftVersion = draft.Version });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                recipeId = recipe.Id,
                recipeName = recipe.Name,
                sourceBatchNumber = batch.BatchNumber,
                sourceVersion = snapshot.Version,
                version = draft.Version,
                status = draft.Status.ToString()
            });
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
    }

    private static async Task<IResult> ReconcileQuantitiesAsync(int id, ProductionBatchQuantitiesRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var batch = await runtime.ProductionBatches.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (batch is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Control, batch.AreaId))
            return await Audit.ForbidAsync(http, $"核对批次 {batch.BatchNumber} 数量", "无该区域的控制权限", "ProductionBatch", id);
        if (batch.Status is ProductionBatchStatus.Starting or ProductionBatchStatus.Running)
            return ApiProblem.Conflict("批次尚未结束，不能核对数量");
        if (request.GoodCount < 0 || request.ScrapCount < 0 || request.ReworkCount < 0 || request.PendingInspectionCount < 0
            || request.GoodCount > 1_000_000_000 || request.ScrapCount > 1_000_000_000 || request.ReworkCount > 1_000_000_000 || request.PendingInspectionCount > 1_000_000_000)
            return EndpointHelpers.BadRequest("数量不能为负数或超过 1000000000");
        long total = (long)request.GoodCount + request.ScrapCount + request.ReworkCount + request.PendingInspectionCount;
        if (request.TotalCount is int declared && declared != total)
            return EndpointHelpers.BadRequest($"数量合计 {total} 与总数 {declared} 不一致");
        var note = request.Note?.Trim();
        if (note?.Length > 500) return EndpointHelpers.BadRequest("数量核对说明最多 500 字");
        var now = ScadaTime.NowMs();
        var user = http.User.GetUserName();
        batch.GoodCount = request.GoodCount;
        batch.ScrapCount = request.ScrapCount;
        batch.ReworkCount = request.ReworkCount;
        batch.PendingInspectionCount = request.PendingInspectionCount;
        batch.QuantityReconciled = true;
        batch.QuantityReconciledBy = user;
        batch.QuantityReconciledTs = now;
        batch.QuantityNote = note;
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = ControlHttp.Actor(http).UserId, UserName = user, Ts = now,
            Action = $"核对批次数量 {batch.BatchNumber}",
            Result = $"合格 {request.GoodCount}、报废 {request.ScrapCount}、返工 {request.ReworkCount}、待检 {request.PendingInspectionCount}，合计 {total}" + (string.IsNullOrEmpty(note) ? "" : $"；{note}"),
            TargetType = "ProductionBatch", TargetId = id.ToString(CultureInfo.InvariantCulture)
        });
        await runtime.SaveChangesAsync(ct);
        return Results.Ok(ListView(batch));
    }

    private static async Task<(RecipeTemplate Template, Recipe Recipe, RecipeVersion Version, ControlSequence? Sequence, string? Denied)> LoadAndAuthorizeAsync(
        HttpContext http, ConfigDbContext db, int recipeId, int version, int? sequenceId, CancellationToken ct)
    {
        var (template, recipe, ver) = await RecipeService.LoadAsync(db, recipeId, version, ct, requirePublished: true);
        var access = await http.GetAccessAsync();
        var denied = RecipeAccessPolicy.DownloadDenial(access, template);
        ControlSequence? sequence = null;
        if (denied is null && sequenceId is int sid)
        {
            sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid, ct)
                ?? throw new ControlWorkflowException("顺控不存在", 404);
            denied = ControlAccessPolicy.CanRun(access, sequence);
        }
        return (template, recipe, ver, sequence, denied);
    }

    private static string Fingerprint(RecipeTemplate template, Recipe recipe, RecipeVersion version, ControlSequence? sequence, int unitId) =>
        BatchConfirmationStore.Fingerprint(
            recipe.Id.ToString(CultureInfo.InvariantCulture),
            version.Version.ToString(CultureInfo.InvariantCulture),
            version.TemplateRevision.ToString(CultureInfo.InvariantCulture),
            (sequence?.Id ?? 0).ToString(CultureInfo.InvariantCulture),
            (sequence?.Revision ?? 0).ToString(CultureInfo.InvariantCulture),
            unitId.ToString(CultureInfo.InvariantCulture));

    public static object ListView(ProductionBatch x) => new
    {
        x.Id, x.BatchNumber, x.AreaId, x.UnitId, x.UnitName, x.UnitRevision, x.ProductName,
        x.RecipeId, x.RecipeName, x.RecipeVersion, x.RecipeTemplateId, x.RecipeTemplateRevision,
        x.SequenceId, x.SequenceName, x.SequenceRevision, x.KeyPointMappingVersion,
        x.RecipeEffective, x.RecipeEffectiveTs, x.SequenceStartedTs,
        x.RecipeDownloadId, x.ControlSequenceRunId, x.SequenceRequestId,
        status = x.Status.ToString(), statusLabel = ProductionBatchService.Label(x.Status),
        x.StartedTs, x.EndedTs, x.StartedBy, x.Message,
        x.GoodCount, x.ScrapCount, x.ReworkCount, x.PendingInspectionCount,
        quantityTotal = (long)x.GoodCount + x.ScrapCount + x.ReworkCount + x.PendingInspectionCount,
        x.QuantityReconciled, x.QuantityReconciledBy, x.QuantityReconciledTs, x.QuantityNote,
        reviewKind = x.ReviewKind.ToString(), reviewKindLabel = ProductionBatchReviewRules.Label(x.ReviewKind),
        x.ReviewResolved, x.ReviewResult, x.ReviewNote, x.ReviewedBy, x.ReviewedTs
    };

    private static List<TraceabilityAttempt> AttemptsForBatch(IEnumerable<TraceabilityAttempt> attempts, ProductionBatch batch) =>
        attempts.Where(x => x.AreaId == batch.AreaId && x.StartedTs >= batch.StartedTs
            && (batch.EndedTs == null || x.StartedTs <= batch.EndedTs)).ToList();

    private static object ReviewView(ProductionBatch batch, ProductionBatchReviewKind kind, IReadOnlyList<TraceabilityAttempt> attempts, bool resolved) => new
    {
        batch = ListView(batch),
        reviewKind = kind.ToString(),
        reviewKindLabel = ProductionBatchReviewRules.Label(kind),
        resolved,
        result = batch.ReviewResult,
        note = batch.ReviewNote,
        reviewedBy = batch.ReviewedBy,
        reviewedTs = batch.ReviewedTs,
        evidence = new
        {
            recipeDownloadId = batch.RecipeDownloadId,
            recipeEffective = batch.RecipeEffective,
            recipeEffectiveTs = batch.RecipeEffectiveTs,
            sequenceId = batch.SequenceId,
            sequenceName = batch.SequenceName,
            sequenceStartedTs = batch.SequenceStartedTs,
            controlSequenceRunId = batch.ControlSequenceRunId,
            traceabilityAttempts = attempts.Where(ProductionBatchReviewRules.IsTraceabilityInterruption).Select(x => new
            {
                x.Id, x.JobId, x.JobName, x.AreaId, x.Sn, x.StartedTs, x.ClosedTs,
                reply = x.Reply, failureKind = x.FailureKind.ToString(), x.Error, x.Acknowledged
            }).ToList()
        }
    };

    private static JsonElement? ParseSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    private static object DetailView(ProductionBatch batch, RecipeDownload? download, ControlSequenceRun? run, ControlRequest? request, object audits,
        IReadOnlyList<TraceabilityAttempt> attempts, ProductionBatchReviewKind reviewKind) => new
    {
        batch = ListView(batch),
        snapshot = new
        {
            unit = ParseSnapshot(batch.UnitSnapshotJson),
            productName = batch.ProductName,
            recipe = ParseSnapshot(batch.RecipeSnapshotJson),
            sequence = ParseSnapshot(batch.SequenceSnapshotJson),
            keyPointMapping = ParseSnapshot(batch.KeyPointMappingJson),
            keyPointMappingVersion = batch.KeyPointMappingVersion,
            frozenAt = batch.StartedTs
        },
        review = new
        {
            kind = reviewKind.ToString(),
            kindLabel = ProductionBatchReviewRules.Label(reviewKind),
            resolved = batch.ReviewResolved && batch.ReviewKind == reviewKind && reviewKind != ProductionBatchReviewKind.None,
            result = batch.ReviewResult,
            note = batch.ReviewNote,
            reviewedBy = batch.ReviewedBy,
            reviewedTs = batch.ReviewedTs
        },
        traceability = new
        {
            interrupted = reviewKind == ProductionBatchReviewKind.StartedTraceabilityInterrupted,
            attempts = attempts.Select(x => new
            {
                x.Id, x.JobId, x.JobName, x.AreaId, x.Sn, x.StartedTs, x.ClosedTs,
                reply = x.Reply, failureKind = x.FailureKind.ToString(), x.Error, x.Acknowledged,
                interruption = ProductionBatchReviewRules.IsTraceabilityInterruption(x)
            })
        },
        quantity = new
        {
            batch.GoodCount, batch.ScrapCount, batch.ReworkCount, batch.PendingInspectionCount,
            total = (long)batch.GoodCount + batch.ScrapCount + batch.ReworkCount + batch.PendingInspectionCount,
            reconciled = batch.QuantityReconciled,
            reconciledBy = batch.QuantityReconciledBy,
            reconciledTs = batch.QuantityReconciledTs,
            note = batch.QuantityNote
        },
        download = download is null ? null : RecipeMapper.DownloadView(download),
        sequenceRun = run is null ? null : new
        {
            run.Id, run.SequenceId, run.SequenceName, run.AreaId, status = run.Status.ToString(),
            run.StartedTs, run.EndedTs, run.StartedBy, run.ApprovedBy, run.Message,
            steps = JsonSerializer.Deserialize<List<ControlStepResult>>(run.StepsJson, ControlWorkflowService.Json)
        },
        sequenceRequest = request is null ? null : new { request.Id, status = request.Status.ToString(), request.RequestedBy, request.DecidedBy, request.Comment, request.RunId },
        audits
    };
}
