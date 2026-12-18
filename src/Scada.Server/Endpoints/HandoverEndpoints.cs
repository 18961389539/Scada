using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record HandoverDraftRequest(
    int? Id, long? Version, string? ShiftName, int? AreaId, string? AreaName, string? HandoverBy, string? DraftJson);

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
    long? AcceptedTs, string? AcceptedBy, long? AcceptedVersion, string? AcceptNote);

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

    public static void MapHandoverEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/handover").AddEndpointFilter<AuditFailuresFilter>()
            .RequireAuthorization(AccessPolicies.View);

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
                    return Results.Conflict(new { message = "该交班记录已提交，不能再覆盖为草稿" });
                if (found.CreatedBy.Length > 0 && found.CreatedBy != user)
                    return Results.Conflict(new { message = "只能编辑自己创建的草稿" });
                if (request.Version is long version && version != found.Version)
                    return Results.Conflict(new { message = "草稿已被其他窗口更新，请刷新后重试" });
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
            IDbContextFactory<RuntimeDbContext> factory, CancellationToken ct) =>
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
                return Results.Conflict(new { message = "该交班记录已提交，不能重复提交" });
            if (record.CreatedBy.Length > 0 && record.CreatedBy != user)
                return Results.Conflict(new { message = "只能提交自己创建的草稿" });
            if (record.Version != request.Version)
                return Results.Conflict(new { message = "交班记录版本已变化，请刷新后重试" });

            var shiftName = Clean(request.ShiftName, 100);
            var areaName = Clean(request.AreaName, 100);
            var handoverBy = Clean(request.HandoverBy, 100);
            if (shiftName.Length == 0) return EndpointHelpers.BadRequest("请填写班次");
            if (areaName.Length == 0) return EndpointHelpers.BadRequest("请填写区域");
            if (handoverBy.Length == 0) handoverBy = user;

            var now = ScadaTime.NowMs();
            record.ShiftName = shiftName;
            record.AreaId = request.AreaId;
            record.AreaName = areaName;
            record.HandoverBy = handoverBy;
            record.SnapshotJson = snapshotJson;
            record.DraftJson = snapshotJson;
            record.CutoffTs = request.CutoffTs is long cutoff && cutoff > 0 ? cutoff : now;
            record.SubmittedTs = now;
            record.Status = ShiftHandoverStatus.Submitted;
            record.Version += 1;
            record.UpdatedTs = now;
            record.UpdatedBy = user;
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
                return Results.Conflict(new { message = "草稿尚未提交，不能签收" });
            if (record.Status == ShiftHandoverStatus.Accepted)
                return Results.Conflict(new { message = "该交班记录已签收，不能重复签收" });
            if (record.Version != request.Version)
                return Results.Conflict(new { message = "交班记录已有新版本，请刷新后按最新版本签收" });

            var now = ScadaTime.NowMs();
            record.Status = ShiftHandoverStatus.Accepted;
            record.AcceptedBy = user;
            record.AcceptedTs = now;
            record.AcceptedVersion = request.Version;
            record.AcceptNote = note.Length == 0 ? null : note;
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
                    return Results.Conflict(new { message = "已关闭的跟进事项不能修改" });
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
                return Results.Conflict(new { message = "该跟进事项已关闭" });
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
        x.AcceptedTs, x.AcceptedBy, x.AcceptedVersion, x.AcceptNote);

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
