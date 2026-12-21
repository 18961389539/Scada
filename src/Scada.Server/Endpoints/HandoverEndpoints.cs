using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record HandoverDraftRequest(
    int? Id, long? Version, string? ShiftName, int? AreaId, string? AreaName, string? HandoverBy, string? DraftJson);

/// <summary>从 AI 现场诊断结果一键生成交班草稿：只创建 Draft 记录，不自动提交，不触发控制。</summary>
public sealed record HandoverDiagnosisDraftRequest(
    string? Source, int? LineId = null, int? AreaId = null, int? ShiftId = null, long? At = null, int? Top = null,
    int? AlarmId = null, int? WindowMinutes = null, string? Sn = null, int? JobId = null, long? From = null, long? To = null,
    string? HandoverBy = null, string? ShiftName = null, string? AreaName = null);

public sealed record HandoverSubmitRequest(
    long Version, string? ShiftName, int? AreaId, string? AreaName, string? HandoverBy, long? CutoffTs, string? SnapshotJson);

public sealed record HandoverAcceptRequest(long Version, string? Note);

public sealed record HandoverFollowUpRequest(
    int? Id, string? SourceType, string? SourceId, string? Title, string? LinkPath,
    string? Owner, string? NextCheck, long? ReviewDueTs, int? OriginHandoverId);

public sealed record HandoverFollowUpCloseRequest(string? Note);

public sealed record HandoverRecordView(
    int Id, long Version, string Status, string ShiftName, int? AreaId, string AreaName,
    string HandoverBy, string CreatedBy, long CreatedTs, long UpdatedTs, string UpdatedBy,
    long? CutoffTs, long? SubmittedTs, string DraftJson, string SnapshotJson,
    long? AcceptedTs, string? AcceptedBy, long? AcceptedVersion, string? AcceptNote,
    string ChecklistJson = "{}", string? AcceptedSnapshotJson = null);

// 签收时冻结的快照：除交班快照原文外，保留当时的自动交班清单与关联未结事项，之后关闭跟进不回写旧单。
public sealed record HandoverAcceptedSnapshot(
    long AcceptedTs, string AcceptedBy, long Version, string? Note, string SnapshotJson,
    HandoverChecklist? Checklist, IReadOnlyList<HandoverFollowUpView> FollowUps);

public sealed record HandoverFollowUpView(
    int Id, string SourceType, string SourceId, string Title, string LinkPath,
    string Owner, string NextCheck, long? ReviewDueTs, string Status, int? OriginHandoverId,
    string CreatedBy, long CreatedTs, string UpdatedBy, long UpdatedTs,
    long? ClosedTs, string? ClosedBy, string? CloseNote);

public sealed record HandoverStateView(
    HandoverRecordView? Draft, HandoverRecordView? Latest, IReadOnlyList<HandoverFollowUpView> FollowUps, long ServerTs);

public static class HandoverEndpoints
{
    private const int MaxJsonLength = 300_000;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private const long ChecklistMaxRangeMs = 31 * 86_400_000L;

    public static void MapHandoverEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/handover").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

        // 自动生成交班清单：当前未恢复高优先级报警、重复报警、临时搁置、失联设备、未知命令、未完成工单。
        group.MapGet("/checklist", async (int? areaId, long? fromTs, long? cutoffTs, string? handoverBy, HttpContext http,
            HandoverChecklistService checklistService, IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (areaId is int a && !access.Has(Permission.View, a)) return Results.NotFound();
            var now = ScadaTime.NowMs();
            var cutoff = cutoffTs is > 0 ? cutoffTs.Value : now;
            long from;
            if (fromTs is > 0) from = fromTs.Value;
            else
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                var previous = await db.ShiftHandovers.AsNoTracking()
                    .Where(x => x.Status != ShiftHandoverStatus.Draft && x.CutoffTs != null && x.CutoffTs <= cutoff)
                    .OrderByDescending(x => x.CutoffTs).ThenByDescending(x => x.Id)
                    .Select(x => x.CutoffTs).FirstOrDefaultAsync(ct);
                from = previous is long p && p < cutoff ? p : cutoff - HandoverChecklistService.DefaultWindowMs;
            }
            if (from >= cutoff) return EndpointHelpers.BadRequest("交班清单开始时间须早于截止时间");
            if (cutoff - from > ChecklistMaxRangeMs) return EndpointHelpers.BadRequest("交班清单时间范围不能超过 31 天");
            var owner = Clean(handoverBy, 100);
            if (owner.Length == 0) owner = http.User.GetUserName();
            return Results.Ok(await checklistService.BuildAsync(access, areaId, from, cutoff, owner, ct));
        }).Produces<HandoverChecklist>();

        group.MapGet("/records", async (int? take, IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var limit = Math.Clamp(take ?? 20, 1, 100);
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await db.ShiftHandovers.AsNoTracking()
                .Where(x => x.Status != ShiftHandoverStatus.Draft)
                .OrderByDescending(x => x.SubmittedTs).ThenByDescending(x => x.Id)
                .Take(limit).ToListAsync(ct);
            return Results.Ok(rows.Select(View).ToList());
        }).Produces<List<HandoverRecordView>>();

        group.MapGet("/records/{id:int}", async (int id, IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.ShiftHandovers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return record is null ? Results.NotFound() : Results.Ok(View(record));
        }).Produces<HandoverRecordView>();

        group.MapGet("/state", async (HttpContext http, IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            await using var db = await factory.CreateDbContextAsync(ct);
            var draft = await db.ShiftHandovers.AsNoTracking()
                .Where(x => x.Status == ShiftHandoverStatus.Draft && x.CreatedBy == user)
                .OrderByDescending(x => x.UpdatedTs).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            var latest = await db.ShiftHandovers.AsNoTracking()
                .Where(x => x.Status != ShiftHandoverStatus.Draft)
                .OrderByDescending(x => x.SubmittedTs).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            var followUps = await db.ShiftHandoverFollowUps.AsNoTracking()
                .Where(x => x.Status == ShiftHandoverFollowUpStatus.Open)
                .OrderBy(x => x.ReviewDueTs == null).ThenBy(x => x.ReviewDueTs).ThenBy(x => x.Id)
                .ToListAsync(ct);
            return Results.Ok(new HandoverStateView(
                draft is null ? null : View(draft),
                latest is null ? null : View(latest),
                followUps.Select(View).ToList(),
                ScadaTime.NowMs()));
        }).Produces<HandoverStateView>();

        group.MapPost("/drafts", async (HandoverDraftRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var shiftName = Clean(request.ShiftName, 100);
            var areaName = Clean(request.AreaName, 100);
            var handoverBy = Clean(request.HandoverBy, 100);
            if (handoverBy.Length == 0) handoverBy = user;
            var draftJson = string.IsNullOrWhiteSpace(request.DraftJson) ? "{}" : request.DraftJson!;
            if (draftJson.Length > MaxJsonLength) return EndpointHelpers.BadRequest("草稿内容过大");
            if (!TryParseJson(draftJson, out _)) return EndpointHelpers.BadRequest("草稿内容不是有效的 JSON");

            await using var db = await factory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            ShiftHandover record;
            if (request.Id is int id)
            {
                var found = await db.ShiftHandovers.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (found is null) return Results.NotFound();
                if (found.Status != ShiftHandoverStatus.Draft)
                    return ApiProblem.Conflict("该交班记录已提交，不能再覆盖为草稿");
                if (found.CreatedBy.Length > 0 && found.CreatedBy != user)
                    return ApiProblem.Conflict("只能编辑自己创建的草稿");
                if (request.Version is long version && version != found.Version)
                    return ApiProblem.Conflict("草稿已被其他窗口更新，请刷新后重试");
                record = found;
                record.Version += 1;
                record.UpdatedTs = now;
                record.UpdatedBy = user;
            }
            else
            {
                record = new ShiftHandover
                {
                    Version = 1,
                    Status = ShiftHandoverStatus.Draft,
                    CreatedBy = user,
                    CreatedTs = now,
                    UpdatedBy = user,
                    UpdatedTs = now
                };
                db.ShiftHandovers.Add(record);
            }
            record.ShiftName = shiftName;
            record.AreaId = request.AreaId;
            record.AreaName = areaName;
            record.HandoverBy = handoverBy;
            record.DraftJson = draftJson;
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "保存值班交接草稿", $"版本 {record.Version}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverRecordView>();

        group.MapPost("/{id:int}/submit", async (int id, HandoverSubmitRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, HandoverChecklistService checklistService, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var snapshotJson = request.SnapshotJson ?? "";
            if (snapshotJson.Length == 0 || snapshotJson.Length > MaxJsonLength)
                return EndpointHelpers.BadRequest("交接快照无效");
            if (!TryParseJson(snapshotJson, out var root)) return EndpointHelpers.BadRequest("交接快照不是有效的 JSON");
            if (!IsCompleteSnapshot(root)) return EndpointHelpers.BadRequest("关键分区未核实，只能保存草稿，不能正式提交");

            await using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.ShiftHandovers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (record is null) return Results.NotFound();
            if (record.Status != ShiftHandoverStatus.Draft)
                return ApiProblem.Conflict("该交班记录已提交，不能重复提交");
            if (record.CreatedBy.Length > 0 && record.CreatedBy != user)
                return ApiProblem.Conflict("只能提交自己创建的草稿");
            if (record.Version != request.Version)
                return ApiProblem.Conflict("交班记录版本已变化，请刷新后重试");

            var shiftName = Clean(request.ShiftName, 100);
            var areaName = Clean(request.AreaName, 100);
            var handoverBy = Clean(request.HandoverBy, 100);
            if (shiftName.Length == 0) return EndpointHelpers.BadRequest("请填写班次");
            if (areaName.Length == 0) return EndpointHelpers.BadRequest("请填写区域");
            if (handoverBy.Length == 0) handoverBy = user;

            var now = ScadaTime.NowMs();
            var cutoff = request.CutoffTs is long requestedCutoff && requestedCutoff > 0 ? requestedCutoff : now;
            var previousCutoff = await db.ShiftHandovers.AsNoTracking()
                .Where(x => x.Id != id && x.Status != ShiftHandoverStatus.Draft && x.CutoffTs != null && x.CutoffTs <= cutoff)
                .OrderByDescending(x => x.CutoffTs).ThenByDescending(x => x.Id)
                .Select(x => x.CutoffTs).FirstOrDefaultAsync(ct);
            var fromTs = previousCutoff is long previous && previous < cutoff ? previous : cutoff - HandoverChecklistService.DefaultWindowMs;
            var access = await http.GetAccessAsync();
            var checklist = await checklistService.BuildAsync(access, request.AreaId, fromTs, cutoff, handoverBy, ct);
            record.ShiftName = shiftName;
            record.AreaId = request.AreaId;
            record.AreaName = areaName;
            record.HandoverBy = handoverBy;
            record.SnapshotJson = snapshotJson;
            record.DraftJson = snapshotJson;
            record.ChecklistJson = HandoverChecklistService.Serialize(checklist);
            record.CutoffTs = cutoff;
            record.SubmittedTs = now;
            record.Status = ShiftHandoverStatus.Submitted;
            record.Version += 1;
            record.UpdatedTs = now;
            record.UpdatedBy = user;
            // 自动交班清单里的每条事项只在没有同源未结跟进时创建，避免跨班重复派发同一原始事件。
            var openKeys = (await db.ShiftHandoverFollowUps.AsNoTracking()
                .Where(x => x.Status == ShiftHandoverFollowUpStatus.Open)
                .Select(x => new { x.SourceType, x.SourceId }).ToListAsync(ct))
                .Select(x => $"{x.SourceType}\u001f{x.SourceId}").ToHashSet(StringComparer.Ordinal);
            foreach (var item in checklist.Items)
            {
                if (!openKeys.Add($"{item.SourceType}\u001f{item.SourceId}")) continue;
                var linkPath = item.LinkPath.StartsWith('/') ? Clean(item.LinkPath, 500) : "/handover";
                db.ShiftHandoverFollowUps.Add(new ShiftHandoverFollowUp
                {
                    SourceType = Clean(item.SourceType, 40),
                    SourceId = Clean(item.SourceId, 200),
                    Title = Clean(item.Title, 200),
                    LinkPath = linkPath,
                    Owner = Clean(string.IsNullOrWhiteSpace(item.Owner) ? handoverBy : item.Owner, 100),
                    NextCheck = Clean(string.IsNullOrWhiteSpace(item.OriginalEvent) ? item.Title : item.OriginalEvent, 500),
                    ReviewDueTs = item.DueTs > 0 ? item.DueTs : null,
                    Status = ShiftHandoverFollowUpStatus.Open,
                    OriginHandoverId = record.Id,
                    CreatedBy = user,
                    CreatedTs = now,
                    UpdatedBy = user,
                    UpdatedTs = now
                });
            }
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "提交值班交接", $"版本 {record.Version}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverRecordView>();

        group.MapPost("/{id:int}/accept", async (int id, HandoverAcceptRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var note = Clean(request.Note, 500);
            await using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.ShiftHandovers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (record is null) return Results.NotFound();
            if (record.Status == ShiftHandoverStatus.Draft)
                return ApiProblem.Conflict("草稿尚未提交，不能签收");
            if (record.Status == ShiftHandoverStatus.Accepted)
                return ApiProblem.Conflict("该交班记录已签收，不能重复签收");
            if (record.Version != request.Version)
                return ApiProblem.Conflict("交班记录已有新版本，请刷新后按最新版本签收");

            var now = ScadaTime.NowMs();
            HandoverChecklist? checklist = null;
            if (!string.IsNullOrWhiteSpace(record.ChecklistJson) && record.ChecklistJson != "{}")
            {
                try { checklist = JsonSerializer.Deserialize<HandoverChecklist>(record.ChecklistJson, WebJson); }
                catch (JsonException) { checklist = null; }
            }
            var linkedFollowUps = await db.ShiftHandoverFollowUps.AsNoTracking()
                .Where(x => x.OriginHandoverId == record.Id && x.Status == ShiftHandoverFollowUpStatus.Open)
                .OrderBy(x => x.ReviewDueTs == null).ThenBy(x => x.ReviewDueTs).ThenBy(x => x.Id)
                .ToListAsync(ct);
            record.Status = ShiftHandoverStatus.Accepted;
            record.AcceptedBy = user;
            record.AcceptedTs = now;
            record.AcceptedVersion = request.Version;
            record.AcceptNote = note.Length == 0 ? null : note;
            record.AcceptedSnapshotJson = JsonSerializer.Serialize(new HandoverAcceptedSnapshot(
                now, user, request.Version, note.Length == 0 ? null : note, record.SnapshotJson,
                checklist, linkedFollowUps.Select(View).ToList()), WebJson);
            record.UpdatedTs = now;
            record.UpdatedBy = user;
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "签收值班交接", $"版本 {request.Version}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverRecordView>();

        group.MapPost("/follow-ups", async (HandoverFollowUpRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var sourceType = Clean(request.SourceType, 40);
            var sourceId = Clean(request.SourceId, 200);
            var title = Clean(request.Title, 200);
            var linkPath = Clean(request.LinkPath, 500);
            var owner = Clean(request.Owner, 100);
            var nextCheck = Clean(request.NextCheck, 500);
            if (sourceType.Length == 0 || sourceId.Length == 0) return EndpointHelpers.BadRequest("跟进事项必须引用原记录");
            if (title.Length == 0) return EndpointHelpers.BadRequest("请填写跟进事项标题");
            if (linkPath.Length == 0 || !linkPath.StartsWith('/')) return EndpointHelpers.BadRequest("跟进事项必须指向原记录");
            if (owner.Length == 0) return EndpointHelpers.BadRequest("请填写接手人");
            if (nextCheck.Length == 0) return EndpointHelpers.BadRequest("请填写下一步核查内容");
            if (request.ReviewDueTs is <= 0) return EndpointHelpers.BadRequest("复核时间无效");

            await using var db = await factory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            ShiftHandoverFollowUp record;
            if (request.Id is int id)
            {
                var found = await db.ShiftHandoverFollowUps.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (found is null) return Results.NotFound();
                if (found.Status == ShiftHandoverFollowUpStatus.Closed)
                    return ApiProblem.Conflict("已关闭的跟进事项不能修改");
                record = found;
                record.UpdatedBy = user;
                record.UpdatedTs = now;
            }
            else
            {
                record = new ShiftHandoverFollowUp
                {
                    Status = ShiftHandoverFollowUpStatus.Open,
                    OriginHandoverId = request.OriginHandoverId,
                    CreatedBy = user,
                    CreatedTs = now,
                    UpdatedBy = user,
                    UpdatedTs = now
                };
                db.ShiftHandoverFollowUps.Add(record);
            }
            record.SourceType = sourceType;
            record.SourceId = sourceId;
            record.Title = title;
            record.LinkPath = linkPath;
            record.Owner = owner;
            record.NextCheck = nextCheck;
            record.ReviewDueTs = request.ReviewDueTs;
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "保存跨班跟进事项", $"{sourceType}:{sourceId}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverFollowUpView>();

        group.MapPost("/follow-ups/{id:int}/close", async (int id, HandoverFollowUpCloseRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
        {
            var user = http.User.GetUserName();
            var note = Clean(request.Note, 500);
            await using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.ShiftHandoverFollowUps.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (record is null) return Results.NotFound();
            if (record.Status == ShiftHandoverFollowUpStatus.Closed)
                return ApiProblem.Conflict("该跟进事项已关闭");
            var now = ScadaTime.NowMs();
            record.Status = ShiftHandoverFollowUpStatus.Closed;
            record.ClosedTs = now;
            record.ClosedBy = user;
            record.CloseNote = note.Length == 0 ? null : note;
            record.UpdatedBy = user;
            record.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "关闭跨班跟进事项", $"{record.SourceType}:{record.SourceId}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverFollowUpView>();

        // 从 AI 现场诊断「一键生成交班草稿」：服务端重跑同一只读诊断，把结论/事实/待检查原因/缺口写进 DraftJson，
        // 仅创建 Draft 记录（complete=false、missing 非空 → 必须由人在交接页核实后重新提交），不触发任何控制。
        group.MapPost("/drafts/from-diagnosis", async (HandoverDiagnosisDraftRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> factory, IOptions<AiOptions> aiOptions, CancellationToken ct) =>
        {
            if (!aiOptions.Value.Enabled) return ApiProblem.FromStatus(404, "AI 只读接口未启用");
            var source = AiFieldDiagnosis.NormalizeSource(request.Source);
            if (source is null) return EndpointHelpers.BadRequest("未知的诊断类型：Source 须为 shift-downtime / alarm-context / sn-ng");
            var access = await http.GetAccessAsync();
            var query = new FieldDiagnosisQuery(source, request.LineId, request.AreaId, request.ShiftId, request.At, request.Top,
                request.AlarmId, request.WindowMinutes, request.Sn, request.JobId, request.From, request.To);
            var diagnosis = await AiFieldDiagnosis.RunAsync(query, access, http.RequestServices, ct);
            if (diagnosis.Answer is not { } answer)
                return ApiProblem.FromStatus(diagnosis.Status, diagnosis.Error ?? "诊断失败");

            var user = http.User.GetUserName();
            var handoverBy = Clean(request.HandoverBy, 100);
            if (handoverBy.Length == 0) handoverBy = user;
            var shiftName = Clean(request.ShiftName, 100);
            if (shiftName.Length == 0) shiftName = Clean(answer.TimeRange.ShiftName, 100);
            var areaName = Clean(request.AreaName, 100);
            var areaId = request.AreaId;
            if (areaId is null)
            {
                var areas = answer.Devices.Where(d => d.AreaId is not null).Select(d => d.AreaId!.Value).Distinct().ToList();
                if (areas.Count == 1) areaId = areas[0];
            }
            if (areaName.Length == 0 && areaId is int resolvedArea)
                areaName = Clean(answer.Devices.FirstOrDefault(d => d.AreaId == resolvedArea)?.AreaName, 100);
            var now = ScadaTime.NowMs();

            // 沿用交接页的 items 形状（key/section/label/link），让人工确认时能直接跳到原始记录/待检查项。
            var items = new List<object>();
            var n = 0;
            foreach (var link in answer.Links.RawRecords.Take(3))
                items.Add(new { key = $"ai-diagnosis-{source}-{++n}", section = "aiDiagnosis", label = link.Label, link = link.UiPath });
            foreach (var check in answer.CheckCandidates.Where(x => !string.IsNullOrWhiteSpace(x.Link)).Take(2))
                items.Add(new { key = $"ai-diagnosis-check-{source}-{++n}", section = "aiDiagnosis", label = $"待检查：{check.Topic}", link = check.Link! });

            var snapshot = new
            {
                schema = 1,
                source = "ai-diagnosis",
                diagnosis = source,
                generatedTs = now,
                complete = false,
                missing = new[] { "AI 诊断草稿：请人工逐项核实事件顺序、待检查原因与数据缺口，并补齐交接快照后再提交" },
                summary = answer.Summary,
                timeRange = answer.TimeRange,
                quality = answer.Quality,
                verifiedSequence = answer.VerifiedSequence,
                checkCandidates = answer.CheckCandidates,
                gaps = answer.Gaps,
                links = answer.Links,
                items
            };
            var draftJson = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (draftJson.Length > MaxJsonLength) return EndpointHelpers.BadRequest("诊断草稿内容过大，请缩小诊断范围后重试");

            await using var db = await factory.CreateDbContextAsync(ct);
            var record = new ShiftHandover
            {
                Version = 1,
                Status = ShiftHandoverStatus.Draft,
                ShiftName = shiftName,
                AreaId = areaId,
                AreaName = areaName,
                HandoverBy = handoverBy,
                DraftJson = draftJson,
                CreatedBy = user,
                CreatedTs = now,
                UpdatedBy = user,
                UpdatedTs = now
            };
            db.ShiftHandovers.Add(record);
            await db.SaveChangesAsync(ct);
            AddAudit(db, http, record.Id, "生成 AI 诊断交班草稿", $"{source}：{Truncate(answer.Summary, 200)}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(record));
        }).RequireAuthorization(AccessPolicies.AckAlarm).MarkConfigurationWrite().Produces<HandoverRecordView>();
    }

    private static string Truncate(string? value, int maxLength)
    {
        var text = (value ?? "").Trim();
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    private static string Clean(string? value, int maxLength)
    {
        var text = (value ?? "").Trim();
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    private static bool TryParseJson(string json, out JsonElement root)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            root = default;
            return false;
        }
    }

    // 提交快照必须由客户端声明数据完整，且没有缺失分区；服务端兜底防止未核实数据被正式提交。
    private static bool IsCompleteSnapshot(JsonElement root)
    {
        if (!root.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.True) return false;
        if (root.TryGetProperty("missing", out var missing))
        {
            if (missing.ValueKind != JsonValueKind.Array || missing.GetArrayLength() > 0) return false;
        }
        return true;
    }

    private static HandoverRecordView View(ShiftHandover x) => new(
        x.Id, x.Version, x.Status.ToString(), x.ShiftName, x.AreaId, x.AreaName,
        x.HandoverBy, x.CreatedBy, x.CreatedTs, x.UpdatedTs, x.UpdatedBy,
        x.CutoffTs, x.SubmittedTs, x.DraftJson, x.SnapshotJson,
        x.AcceptedTs, x.AcceptedBy, x.AcceptedVersion, x.AcceptNote,
        x.ChecklistJson, x.AcceptedSnapshotJson);

    private static HandoverFollowUpView View(ShiftHandoverFollowUp x) => new(
        x.Id, x.SourceType, x.SourceId, x.Title, x.LinkPath,
        x.Owner, x.NextCheck, x.ReviewDueTs, x.Status, x.OriginHandoverId,
        x.CreatedBy, x.CreatedTs, x.UpdatedBy, x.UpdatedTs,
        x.ClosedTs, x.ClosedBy, x.CloseNote);

    private static void AddAudit(RuntimeDbContext db, HttpContext http, int targetId, string action, string result)
    {
        db.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(),
            UserName = http.User.GetUserName(),
            Ts = ScadaTime.NowMs(),
            Action = action,
            TargetType = "ShiftHandover",
            TargetId = targetId.ToString(),
            Result = result
        });
    }
}
