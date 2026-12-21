using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Kiosk;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Server.Auth;
using Scada.Server.Screens;

namespace Scada.Server.Endpoints;

// 大屏轮播、值守与确认：
// - 每块屏通过“值守会话（duty）”登记站点、当前画面版本、最后有效数据时间和在线心跳；
// - 轮播停留（dwells）与人工确认（confirmations / confirm）分开记录；
// - 人工确认必须持有当前账号在本终端上的有效值守资格：切换账号、重启客户端会重新登记并吊销旧资格，
//   同一修订号只签收一次，重传/恢复不会重复签收。
public static class KioskPlaylistEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const long DutyLifetimeMs = 12 * 3600_000L;
    private const long DutyOnlineWindowMs = 30_000L;
    private const string DutyInvalidMessage = "值守资格已失效，请重新进入值守";
    private const string ConfirmInvalidMessage = "确认资格已失效，请使用当前账号重新进入值守后再确认";

    public static void MapKioskPlaylistEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/kiosk-playlists").RequireAuthorization();
        group.MapGet("", async (IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await db.KioskPlaylists.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
            var screenIds = rows.SelectMany(ScreenIdsOf).Distinct().ToList();
            var screens = await LoadScreensAsync(db, screenIds, ct);
            return Results.Ok(rows.Select(row => View(row, ScreensFor(row, screens))).ToList());
        });
        group.MapGet("/{id:int}", async (int id, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.KioskPlaylists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var screens = await LoadScreensAsync(db, ScreenIdsOf(row), ct);
            return Results.Ok(View(row, ScreensFor(row, screens)));
        });
        group.MapPost("/{id:int}/enter-monitor", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, KioskMonitorSessionStore sessions, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.KioskPlaylists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.MonitorOnly) sessions.Enter(http, row.Id);
            else sessions.Leave(http);
            return Results.Ok(new { monitorOnly = row.MonitorOnly, entered = row.MonitorOnly });
        }).MarkConfigurationWrite();
        group.MapPost("/leave-monitor", (HttpContext http, KioskMonitorSessionStore sessions) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            sessions.Leave(http);
            return Results.NoContent();
        }).MarkConfigurationWrite();

        // 登记值守会话：同一终端重新登记（切换账号/重启客户端）即吊销旧资格。
        group.MapPost("/{id:int}/duty", async (int id, KioskDutyRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, IOptions<ScadaSettings> options, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            var terminalId = request.TerminalId?.Trim() ?? "";
            if (terminalId.Length is 0 or > 64) return EndpointHelpers.BadRequest("终端编号须为 1～64 个字符");
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.KioskPlaylists.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var now = ScadaTime.NowMs();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            await using var tx = await runtime.Database.BeginTransactionAsync(ct);
            await runtime.KioskDutySessions
                .Where(x => x.TerminalId == terminalId && x.RevokedTs == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedTs, now).SetProperty(x => x.RevokeReason, "superseded"), ct);
            var duty = new KioskDutySession
            {
                DutyId = Guid.NewGuid().ToString("N"),
                PlaylistId = id,
                TerminalId = terminalId,
                UserId = userId,
                UserName = http.User.GetUserName(),
                SessionId = http.User.GetSessionId() ?? "",
                SiteName = options.Value.SiteName.Trim(),
                ScreenId = request.ScreenId is int sid && sid > 0 ? sid : null,
                ScreenRevision = request.ScreenRevision,
                LastValidDataTs = request.LastValidDataTs,
                StartedTs = now,
                LastSeenTs = now,
                ExpiresTs = now + DutyLifetimeMs
            };
            runtime.KioskDutySessions.Add(duty);
            await runtime.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(DutyView(duty));
        }).Produces<KioskDutyView>(200).MarkConfigurationWrite();

        // 值守心跳：刷新在线状态、当前画面版本与最后有效数据时间；失效资格返回 409。
        group.MapPut("/{id:int}/duty/{dutyId}", async (int id, string dutyId, KioskDutyHeartbeatRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, IOptions<ScadaSettings> options, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            var now = ScadaTime.NowMs();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var duty = await runtime.KioskDutySessions.SingleOrDefaultAsync(x => x.DutyId == dutyId, ct);
            var error = DutyError(duty, id, userId, now, DutyInvalidMessage);
            if (error is not null) return error;
            duty!.LastSeenTs = now;
            duty.ExpiresTs = now + DutyLifetimeMs;
            if (request.ScreenId is int sid && sid > 0) duty.ScreenId = sid;
            if (request.ScreenRevision is int revision) duty.ScreenRevision = revision;
            if (request.LastValidDataTs is long lastValid) duty.LastValidDataTs = lastValid;
            duty.SiteName = options.Value.SiteName.Trim();
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(DutyView(duty));
        }).Produces<KioskDutyView>(200).MarkConfigurationWrite();

        // 离开值守：主动吊销当前终端的值守资格。
        group.MapPost("/{id:int}/duty/{dutyId}/end", async (int id, string dutyId, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            var now = ScadaTime.NowMs();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var duty = await runtime.KioskDutySessions.SingleOrDefaultAsync(x => x.DutyId == dutyId && x.PlaylistId == id && x.UserId == userId, ct);
            var ended = false;
            if (duty is not null && duty.RevokedTs is null)
            {
                duty.RevokedTs = now;
                duty.RevokeReason = "left";
                await runtime.SaveChangesAsync(ct);
                ended = true;
            }
            return Results.Ok(new KioskDutyEndView(dutyId, ended));
        }).Produces<KioskDutyEndView>(200).MarkConfigurationWrite();

        // 人工确认（显式签收）：必须持有当前账号的有效值守资格；同一修订号只记录一次。
        group.MapPost("/{id:int}/confirm", (int id, KioskPlaylistAckRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            ConfirmAsync(id, request, http, factory, runtimeFactory, ct)).Produces<KioskPlaylistAckView>(200).MarkConfigurationWrite();
        // 旧路径保留为 /confirm 的别名，同一套资格与幂等规则。
        group.MapPost("/{id:int}/ack", (int id, KioskPlaylistAckRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            ConfirmAsync(id, request, http, factory, runtimeFactory, ct)).Produces<KioskPlaylistAckView>(200).MarkConfigurationWrite();

        // 人工确认记录（与轮播停留分开查询）。
        group.MapGet("/{id:int}/confirmations", async (int id, int? limit, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.KioskPlaylists.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var take = Math.Clamp(limit ?? 50, 1, 200);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.KioskConfirmationRecords.AsNoTracking()
                .Where(x => x.PlaylistId == id)
                .OrderByDescending(x => x.ConfirmedTs).ThenByDescending(x => x.Id)
                .Take(take).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new KioskConfirmationView(x.Id, x.PlaylistRevision, x.DutyId, x.TerminalId,
                x.UserId, x.UserName, x.Workstation, x.ScreenId, x.ScreenRevision, x.RequestId, x.ConfirmedTs)).ToList());
        }).Produces<List<KioskConfirmationView>>(200);

        // 轮播停留记录上报：按 entryId 幂等，断网恢复后重传不会重复记账。
        group.MapPost("/{id:int}/dwells", async (int id, KioskDwellBatchRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
            var now = ScadaTime.NowMs();
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.KioskPlaylists.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var duty = await runtime.KioskDutySessions.AsNoTracking().SingleOrDefaultAsync(x => x.DutyId == request.DutyId, ct);
            var dutyError = DutyError(duty, id, userId, now, DutyInvalidMessage);
            if (dutyError is not null) return dutyError;
            var entries = request.Entries ?? [];
            if (entries.Length > KioskPlaylistRules.MaxDwellEntriesPerReport)
                return EndpointHelpers.BadRequest("停留记录一次最多上报 200 条");
            var rows = new List<KioskDwellRecord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                var entryId = entry.EntryId?.Trim() ?? "";
                if (entryId.Length is 0 or > 64) return EndpointHelpers.BadRequest("停留记录编号无效");
                if (entry.ScreenId <= 0 || entry.StartedTs <= 0 || entry.EndedTs < entry.StartedTs)
                    return EndpointHelpers.BadRequest("停留记录无效");
                if (!seen.Add(entryId)) continue;
                rows.Add(new KioskDwellRecord
                {
                    EntryId = entryId,
                    PlaylistId = id,
                    PlaylistRevision = entry.PlaylistRevision ?? 0,
                    DutyId = duty!.DutyId,
                    TerminalId = duty.TerminalId,
                    UserId = userId,
                    UserName = http.User.GetUserName(),
                    ScreenId = entry.ScreenId,
                    ScreenRevision = entry.ScreenRevision,
                    Trigger = KioskPlaylistRules.NormalizeDwellTrigger(entry.Trigger),
                    StartedTs = entry.StartedTs,
                    EndedTs = entry.EndedTs,
                    DurationMs = entry.EndedTs - entry.StartedTs,
                    EndReason = KioskPlaylistRules.NormalizeDwellEndReason(entry.EndReason),
                    RecordedTs = now
                });
            }
            if (rows.Count == 0) return Results.Ok(new KioskDwellReportResult(0, 0));
            var ids = rows.Select(x => x.EntryId).ToList();
            var existing = (await runtime.KioskDwellRecords.AsNoTracking()
                .Where(x => ids.Contains(x.EntryId)).Select(x => x.EntryId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var added = rows.Where(x => !existing.Contains(x.EntryId)).ToList();
            var duplicates = rows.Count - added.Count;
            if (added.Count > 0)
            {
                runtime.KioskDwellRecords.AddRange(added);
                try { await runtime.SaveChangesAsync(ct); }
                catch (DbUpdateException)
                {
                    // 并发重传：唯一索引兜底，重新核对已落库的条目数。
                    foreach (var row in added) runtime.Entry(row).State = EntityState.Detached;
                    var total = await runtime.KioskDwellRecords.AsNoTracking().CountAsync(x => ids.Contains(x.EntryId), ct);
                    var recorded = Math.Clamp(total - existing.Count, 0, added.Count);
                    return Results.Ok(new KioskDwellReportResult(recorded, rows.Count - recorded));
                }
            }
            return Results.Ok(new KioskDwellReportResult(added.Count, duplicates));
        }).Produces<KioskDwellReportResult>(200).MarkConfigurationWrite();

        // 轮播停留记录查询。
        group.MapGet("/{id:int}/dwells", async (int id, int? limit, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.KioskPlaylists.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var take = Math.Clamp(limit ?? 50, 1, 200);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.KioskDwellRecords.AsNoTracking()
                .Where(x => x.PlaylistId == id)
                .OrderByDescending(x => x.StartedTs).ThenByDescending(x => x.Id)
                .Take(take).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new KioskDwellView(x.Id, x.EntryId, x.DutyId, x.TerminalId, x.UserId, x.UserName,
                x.ScreenId, x.ScreenRevision, x.PlaylistRevision, x.Trigger, x.StartedTs, x.EndedTs, x.DurationMs, x.EndReason, x.RecordedTs)).ToList());
        }).Produces<List<KioskDwellView>>(200);

        // 每块屏的状态：站点、当前画面版本、最后有效数据时间、在线状态由最近心跳推导。
        group.MapGet("/{id:int}/displays", async (int id, IDbContextFactory<ConfigDbContext> factory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var config = await factory.CreateDbContextAsync(ct);
            var row = await config.KioskPlaylists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var ids = ScreenIdsOf(row);
            var names = (await config.ProcessScreens.AsNoTracking().Where(x => ids.Contains(x.Id))
                .Select(x => new { x.Id, x.Name, x.PublishedName }).ToListAsync(ct))
                .ToDictionary(x => x.Id, x => string.IsNullOrWhiteSpace(x.PublishedName) ? x.Name : x.PublishedName!);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var duties = await runtime.KioskDutySessions.AsNoTracking()
                .Where(x => x.PlaylistId == id && x.RevokedTs == null)
                .OrderByDescending(x => x.LastSeenTs).Take(50).ToListAsync(ct);
            return Results.Ok(duties.Select(d => new KioskDisplayView(
                d.DutyId, d.TerminalId, d.UserId, d.UserName,
                d.ScreenId, d.ScreenId is int sid ? (names.TryGetValue(sid, out var name) ? name : $"#{sid}") : null,
                d.ScreenRevision, d.SiteName, d.LastValidDataTs, d.LastSeenTs, d.StartedTs,
                d.ExpiresTs > now && d.LastSeenTs >= now - DutyOnlineWindowMs)).ToList());
        }).Produces<List<KioskDisplayView>>(200);

        group.MapPost("", (KioskPlaylistRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            SaveAsync(null, request, http, factory, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", (int id, KioskPlaylistRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            SaveAsync(id, request, http, factory, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", async (int id, long? revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.KioskPlaylists.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (revision is long expected && expected != row.UpdatedTs) return ApiProblem.Conflict("播放列表已被他人修改，请刷新后重试");
            var before = View(row);
            db.KioskPlaylists.Remove(row);
            Audit.Enqueue(db, http, $"删除 Kiosk 播放列表 {row.Name}", "KioskPlaylist", row.Id, before, null);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return ApiProblem.Conflict("播放列表已被他人修改，请刷新后重试"); }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
    }

    private static async Task<IResult> ConfirmAsync(
        int id, KioskPlaylistAckRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (http.User.GetUserId() is not int userId) return Results.Unauthorized();
        var now = ScadaTime.NowMs();
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.KioskPlaylists.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (request.Revision <= 0 || request.Revision > row.UpdatedTs)
            return EndpointHelpers.BadRequest("播放列表修订号无效");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var duty = await runtime.KioskDutySessions.AsNoTracking().SingleOrDefaultAsync(x => x.DutyId == request.DutyId, ct);
        var dutyError = DutyError(duty, id, userId, now, ConfirmInvalidMessage);
        if (dutyError is not null) return dutyError;
        var requestId = string.IsNullOrWhiteSpace(request.RequestId) ? null : request.RequestId.Trim();
        if (requestId is { Length: > 64 }) return EndpointHelpers.BadRequest("确认请求编号不能超过 64 个字符");
        if (requestId is not null)
        {
            var replay = await runtime.KioskConfirmationRecords.AsNoTracking()
                .FirstOrDefaultAsync(x => x.PlaylistId == id && x.RequestId == requestId, ct);
            if (replay is not null) return Results.Ok(AckView(row, replay.Id, true, replay.DutyId));
        }
        if (row.AckRevision == request.Revision)
        {
            // 该修订号已经签收过：幂等返回已有记录，不改写原签收人/时间，也不新增记录。
            var existing = await runtime.KioskConfirmationRecords.AsNoTracking()
                .Where(x => x.PlaylistId == id && x.PlaylistRevision == request.Revision)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            return Results.Ok(AckView(row, existing?.Id, true, existing?.DutyId ?? duty!.DutyId));
        }
        var workstation = http.Request.Headers["X-Scada-Workstation"].ToString().Trim();
        if (workstation.Length > 100) workstation = workstation[..100];
        row.AckRevision = request.Revision;
        row.AckTs = now;
        row.AckBy = string.IsNullOrWhiteSpace(workstation)
            ? http.User.GetUserName()
            : $"{http.User.GetUserName()}@{workstation}";
        // 回执是运行状态，不改 UpdatedTs/UpdatedBy，也不生成“保存播放列表”审计。
        using (AuditContext.Suppress()) await db.SaveChangesAsync(ct);
        var record = new KioskConfirmationRecord
        {
            PlaylistId = id,
            PlaylistRevision = request.Revision,
            DutyId = duty!.DutyId,
            TerminalId = duty.TerminalId,
            UserId = userId,
            UserName = http.User.GetUserName(),
            Workstation = string.IsNullOrWhiteSpace(workstation) ? null : workstation,
            ScreenId = request.ScreenId ?? duty.ScreenId,
            ScreenRevision = request.ScreenRevision ?? duty.ScreenRevision,
            RequestId = requestId,
            ConfirmedTs = now
        };
        runtime.KioskConfirmationRecords.Add(record);
        try { await runtime.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // 并发重复确认：唯一索引兜底，返回已有记录，不再重复签收。
            runtime.Entry(record).State = EntityState.Detached;
            var existing = await runtime.KioskConfirmationRecords.AsNoTracking()
                .Where(x => x.PlaylistId == id && x.PlaylistRevision == request.Revision)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            return Results.Ok(AckView(row, existing?.Id, true, existing?.DutyId ?? duty.DutyId));
        }
        return Results.Ok(AckView(row, record.Id, false, duty.DutyId));
    }

    private static IResult? DutyError(KioskDutySession? duty, int playlistId, int userId, long now, string message)
    {
        if (duty is null || duty.PlaylistId != playlistId || duty.RevokedTs is not null || duty.ExpiresTs <= now || duty.UserId != userId)
            return ApiProblem.Conflict(message, null, "kiosk_duty_invalid");
        return null;
    }

    private static KioskPlaylistAckView AckView(KioskPlaylist row, long? confirmationId, bool alreadyConfirmed, string? dutyId) =>
        new(row.Id, row.AckRevision ?? 0, row.AckTs ?? 0, row.AckBy ?? "", confirmationId, alreadyConfirmed, dutyId);

    private static KioskDutyView DutyView(KioskDutySession duty) =>
        new(duty.DutyId, duty.PlaylistId, duty.TerminalId, duty.UserId, duty.UserName, duty.SiteName,
            duty.StartedTs, duty.ExpiresTs, duty.ScreenId, duty.ScreenRevision, duty.LastValidDataTs, duty.LastSeenTs);

    private static List<int> ScreenIdsOf(KioskPlaylist row)
    {
        KioskPlaylistRules.TryParseScreenIds(row.ScreenIdsJson, out var ids, out _);
        return ids;
    }

    private static List<KioskPlaylistScreenView> ScreensFor(KioskPlaylist row, Dictionary<int, KioskPlaylistScreenView> screens) =>
        ScreenIdsOf(row).Select(id => screens.TryGetValue(id, out var view) ? view : new KioskPlaylistScreenView(id, $"#{id}", null, [])).ToList();

    private static async Task<Dictionary<int, KioskPlaylistScreenView>> LoadScreensAsync(ConfigDbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var map = new Dictionary<int, KioskPlaylistScreenView>();
        if (ids.Count == 0) return map;
        var rows = await db.ProcessScreens.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.PublishedName, x.PublishedRevision, x.PublishedJson }).ToListAsync(ct);
        foreach (var row in rows)
        {
            var tagIds = new List<int>();
            if (!string.IsNullOrWhiteSpace(row.PublishedJson))
            {
                try
                {
                    var document = JsonSerializer.Deserialize<ScreenDocument>(row.PublishedJson, Json);
                    tagIds = ScreenTagCollector.TagIds(document).Where(t => t > 0).Distinct().Take(500).ToList();
                }
                catch (JsonException) { }
            }
            map[row.Id] = new KioskPlaylistScreenView(row.Id, row.PublishedName ?? row.Name, row.PublishedRevision, tagIds);
        }
        return map;
    }

    private static async Task<IResult> SaveAsync(
        int? id, KioskPlaylistRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return EndpointHelpers.BadRequest("名称须为 1～100 个字符");
        var interval = KioskPlaylistRules.ClampInterval(request.IntervalSeconds);
        if (!KioskPlaylistRules.TryParseScreenIds(JsonSerializer.Serialize(request.ScreenIds ?? []), out var ids, out var parseError))
            return EndpointHelpers.BadRequest(parseError!);
        if (!KioskPlaylistRules.TryNormalizePauseLevels(request.PauseAlarmLevels, request.PauseOnAlarm, out var pauseLevels, out var pauseError))
            return EndpointHelpers.BadRequest(pauseError!);

        await using var db = await factory.CreateDbContextAsync(ct);
        var published = (await db.ProcessScreens.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.PublishedJson != null)
            .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var missing = ids.Where(x => !published.Contains(x)).ToList();
        if (missing.Count > 0) return EndpointHelpers.BadRequest("播放列表只能包含已发布的画面");

        KioskPlaylist row;
        object? before = null;
        if (id is int existingId)
        {
            var existing = await db.KioskPlaylists.SingleOrDefaultAsync(x => x.Id == existingId, ct);
            if (existing is null) return Results.NotFound();
            row = existing;
            if (request.Revision is long expected && expected != row.UpdatedTs)
                return ApiProblem.Conflict("播放列表已被他人修改，请刷新后重试");
            before = View(row);
        }
        else
        {
            row = db.KioskPlaylists.Add(new KioskPlaylist()).Entity;
        }

        if (await db.KioskPlaylists.AnyAsync(x => x.Name == name && x.Id != row.Id, ct))
            return EndpointHelpers.BadRequest("已存在同名播放列表");

        row.Name = name;
        row.ScreenIdsJson = KioskPlaylistRules.SerializeScreenIds(ids);
        row.IntervalSeconds = interval;
        row.MonitorOnly = request.MonitorOnly;
        row.PauseOnAlarm = request.PauseOnAlarm;
        row.AlarmPauseLevelsJson = KioskPlaylistRules.SerializePauseLevels(pauseLevels);
        row.UpdatedTs = Math.Max(ScadaTime.NowMs(), row.UpdatedTs + 1);
        row.UpdatedBy = http.User.GetUserName();
        var savedScreens = await LoadScreensAsync(db, ids, ct);
        var auditAfter = View(row, ScreensFor(row, savedScreens));
        Audit.Enqueue(db, http, $"{(id is null ? "新建" : "保存")} Kiosk 播放列表 {row.Name}", "KioskPlaylist",
            id is null ? null : row.Id, before, auditAfter, lateTargetId: id is null ? () => row.Id : null);
        // KioskPlaylist 实现 IAuditedEntity：不抑制会再多一条「新建/保存 Kiosk 播放列表」的自动审计，
        // 同一次保存出现两行。业务化文案已带改动前后，保留它并关掉自动那条。
        try { using (AuditContext.Suppress()) await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return EndpointHelpers.BadRequest("已存在同名播放列表");
        }
        var after = View(row, ScreensFor(row, savedScreens));
        return id is null ? Results.Created($"/api/kiosk-playlists/{row.Id}", after) : Results.Ok(after);
    }

    internal static object View(KioskPlaylist row, IReadOnlyList<KioskPlaylistScreenView>? screens = null)
    {
        KioskPlaylistRules.TryParseScreenIds(row.ScreenIdsJson, out var ids, out _);
        return new
        {
            row.Id,
            row.Name,
            ScreenIds = ids,
            row.IntervalSeconds,
            row.MonitorOnly,
            PauseOnAlarm = row.PauseOnAlarm,
            PauseAlarmLevels = KioskPlaylistRules.ParsePauseLevels(row.AlarmPauseLevelsJson, row.PauseOnAlarm),
            Screens = screens ?? [],
            Revision = row.UpdatedTs,
            row.UpdatedTs,
            row.UpdatedBy,
            row.AckRevision,
            row.AckTs,
            row.AckBy
        };
    }
}

public sealed class KioskPlaylistRequest
{
    public string? Name { get; set; }
    public int[]? ScreenIds { get; set; }
    public int IntervalSeconds { get; set; } = KioskPlaylistRules.DefaultIntervalSeconds;
    public bool MonitorOnly { get; set; }
    public bool PauseOnAlarm { get; set; } = true;
    public string[]? PauseAlarmLevels { get; set; }
    public long? Revision { get; set; }
}

public sealed class KioskPlaylistAckRequest
{
    public long Revision { get; set; }
    public string? DutyId { get; set; }
    public string? RequestId { get; set; }
    public int? ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
}

public sealed class KioskDutyRequest
{
    public string? TerminalId { get; set; }
    public int? ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    public long? LastValidDataTs { get; set; }
}

public sealed class KioskDutyHeartbeatRequest
{
    public int? ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    public long? LastValidDataTs { get; set; }
}

public sealed class KioskDwellEntryRequest
{
    public string? EntryId { get; set; }
    public int ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    public long? PlaylistRevision { get; set; }
    public long StartedTs { get; set; }
    public long EndedTs { get; set; }
    public string? Trigger { get; set; }
    public string? EndReason { get; set; }
}

public sealed class KioskDwellBatchRequest
{
    public string? DutyId { get; set; }
    public KioskDwellEntryRequest[]? Entries { get; set; }
}

public sealed record KioskPlaylistScreenView(int Id, string Name, int? PublishedRevision, IReadOnlyList<int> TagIds);

public sealed record KioskPlaylistAckView(int Id, long AckRevision, long AckTs, string AckBy, long? ConfirmationId = null, bool AlreadyConfirmed = false, string? DutyId = null);

public sealed record KioskDutyView(string DutyId, int PlaylistId, string TerminalId, int UserId, string UserName, string SiteName,
    long StartedTs, long ExpiresTs, int? ScreenId, int? ScreenRevision, long? LastValidDataTs, long LastSeenTs);

public sealed record KioskDutyEndView(string DutyId, bool Ended);

public sealed record KioskDwellReportResult(int Recorded, int Duplicates);

public sealed record KioskDwellView(long Id, string EntryId, string DutyId, string TerminalId, int UserId, string UserName,
    int ScreenId, int? ScreenRevision, long PlaylistRevision, string Trigger, long StartedTs, long EndedTs, long DurationMs, string EndReason, long RecordedTs);

public sealed record KioskConfirmationView(long Id, long PlaylistRevision, string DutyId, string TerminalId, int UserId, string UserName,
    string? Workstation, int? ScreenId, int? ScreenRevision, string? RequestId, long ConfirmedTs);

public sealed record KioskDisplayView(string DutyId, string TerminalId, int UserId, string UserName, int? ScreenId, string? ScreenName,
    int? ScreenRevision, string SiteName, long? LastValidDataTs, long LastSeenTs, long StartedTs, bool Online);