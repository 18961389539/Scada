using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record HmiLayoutRequest(string Name, HmiLayoutDocument Document, int Revision = 0);
public sealed record HmiLayoutPublishRequest(int Revision, string Note);
public sealed record HmiLayoutRollbackRequest(int Revision, int TargetRevision, string Note);
public sealed record HmiWorkstationRequest(string Name, string? Description, int? LayoutId, bool AllowControl = true, long? ExpectedUpdatedTs = null);
public sealed record HmiLayoutMetaView(int Id, string? Name, int? Revision, long? PublishedTs);
public sealed record HmiLayoutDeleteImpactStation(int Id, string Name, long UpdatedTs, bool AllowControl);
public sealed record HmiLayoutDeleteImpactView(int LayoutId, int Revision,
    IReadOnlyList<HmiLayoutDeleteImpactStation> Workstations);

// 运行布局（多显示器/区域）与工作站分配。
public static class HmiLayoutEndpoints
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapHmiLayoutEndpoints(this IEndpointRouteBuilder app)
    {
        var layouts = app.MapGroup("/api/hmi/layouts").RequireAuthorization();
        layouts.MapGet("", async (bool? draft, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (draft == true && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure)) return Results.Forbid();
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.HmiLayouts.AsNoTracking();
            if (draft != true) query = query.Where(x => x.PublishedJson != null);
            var rows = await query.ToListAsync(ct);
            return Results.Ok(rows.OrderBy(x => draft == true ? x.Name : x.PublishedName).Select(x => View(x, draft == true)));
        });
        // 控制台版本心跳只需要版本号：不带布局文档，避免每 10 秒传输全量 JSON。
        layouts.MapGet("/published-meta", async (IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            // 先排序再投影：EF 无法翻译投影记录构造后的 OrderBy(x => x.Name)。
            return Results.Ok(await db.HmiLayouts.AsNoTracking().Where(x => x.PublishedJson != null)
                .OrderBy(x => x.PublishedName)
                .Select(x => new HmiLayoutMetaView(x.Id, x.PublishedName, x.PublishedRevision, x.PublishedTs))
                .ToListAsync(ct));
        }).Produces<IReadOnlyList<HmiLayoutMetaView>>();
        layouts.MapGet("/{id:int}", async (int id, bool? draft, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (draft == true && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure)) return Results.Forbid();
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null || draft != true && row.PublishedJson is null) return Results.NotFound();
            return Results.Ok(View(row, draft == true));
        });
        layouts.MapPost("", (HmiLayoutRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct) => SaveAsync(null, r, http, f, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        layouts.MapPut("/{id:int}", (int id, HmiLayoutRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct) => SaveAsync(id, r, http, f, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        layouts.MapPost("/{id:int}/publish", (int id, HmiLayoutPublishRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct) => PublishAsync(id, r.Revision, r.Note, null, http, f, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<object>(200).MarkConfigurationWrite();
        layouts.MapPost("/{id:int}/rollback", (int id, HmiLayoutRollbackRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct) => PublishAsync(id, r.Revision, r.Note, r.TargetRevision, http, f, runtimeFactory, commands, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<object>(200).MarkConfigurationWrite();
        layouts.MapGet("/{id:int}/versions", async (int id, int? limit, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.HmiLayouts.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            return Results.Ok(await db.HmiLayoutVersions.AsNoTracking().Where(x => x.LayoutId == id).OrderByDescending(x => x.Revision)
                .Take(Math.Clamp(limit ?? 100, 1, 200)).Select(x => new { x.Revision, x.Name, x.PublishedTs, x.PublishedBy, x.Note, x.RestoredFromRevision, x.Kind, x.ManifestFingerprint }).ToListAsync(ct));
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<object>(200);
        layouts.MapGet("/{id:int}/versions/{revision:int}", async (int id, int revision, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var version = await db.HmiLayoutVersions.AsNoTracking().SingleOrDefaultAsync(x => x.LayoutId == id && x.Revision == revision, ct);
            if (version is null) return Results.NotFound();
            HmiLayoutManifest? manifest = null;
            if (!string.IsNullOrWhiteSpace(version.ManifestJson))
            {
                try { manifest = JsonSerializer.Deserialize<HmiLayoutManifest>(version.ManifestJson, HmiLayoutManifestBuilder.Json); }
                catch (JsonException) { manifest = null; }
            }
            bool? manifestMatchesCurrent = null;
            if (version.ManifestFingerprint is not null && manifest is not null)
            {
                var current = await HmiLayoutManifestBuilder.BuildAsync(db, id, version.Name, version.Revision, version.DocumentJson, ct);
                manifestMatchesCurrent = current.Fingerprint == version.ManifestFingerprint;
            }
            return Results.Ok(new { version.Revision, version.Name, version.PublishedTs, version.PublishedBy, version.Note, version.RestoredFromRevision, version.Kind, ScreenRevisions = LayoutScreenRevisionCapture.Parse(version.ScreenRevisionsJson), Document = JsonSerializer.Deserialize<HmiLayoutDocument>(version.DocumentJson, Json), ManifestFingerprint = version.ManifestFingerprint, Manifest = manifest, ManifestMatchesCurrent = manifestMatchesCurrent });
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<object>(200);
        // 发布/回退前的依赖版本清单：不写库，fingerprint 与真正发布后的版本清单一致，供发布前核对。
        layouts.MapGet("/{id:int}/manifest", async (int id, int? targetRevision, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var name = row.Name;
            var documentJson = row.DocumentJson;
            if (targetRevision is int target)
            {
                var version = await db.HmiLayoutVersions.AsNoTracking().SingleOrDefaultAsync(x => x.LayoutId == id && x.Revision == target, ct);
                if (version is null) return ApiProblem.NotFound("指定的布局发布版本不存在");
                name = version.Name;
                documentJson = version.DocumentJson;
            }
            var manifest = await HmiLayoutManifestBuilder.BuildAsync(db, row.Id, name, row.Revision + 1, documentJson, ct);
            return Results.Ok(manifest);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiLayoutManifest>(200);
        layouts.MapGet("/{id:int}/delete-impact", async (int id, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var stations = await db.HmiWorkstations.AsNoTracking().Where(x => x.LayoutId == id).OrderBy(x => x.Name)
                .Select(x => new HmiLayoutDeleteImpactStation(x.Id, x.Name, x.UpdatedTs, x.AllowControl)).ToListAsync(ct);
            return Results.Ok(new HmiLayoutDeleteImpactView(id, row.Revision, stations));
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiLayoutDeleteImpactView>(200);
        layouts.MapDelete("/{id:int}", async (int id, int? revision, string? expectedWorkstationIds, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var row = await db.HmiLayouts.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            if (revision != row.Revision) return Conflict();
            if (!TryParseWorkstationIds(expectedWorkstationIds, out var expectedIds))
                return EndpointHelpers.BadRequest("请先核对受影响工作站再删除布局");
            var assignedIds = await db.HmiWorkstations.AsNoTracking().Where(x => x.LayoutId == id)
                .OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(ct);
            if (!assignedIds.SequenceEqual(expectedIds))
            {
                var current = await db.HmiWorkstations.AsNoTracking().Where(x => x.LayoutId == id).OrderBy(x => x.Name)
                    .Select(x => new HmiLayoutDeleteImpactStation(x.Id, x.Name, x.UpdatedTs, x.AllowControl)).ToListAsync(ct);
                return ApiProblem.Conflict("工作站分配在核对后已变化，请重新核对受影响名单后再删除", extra: [("workstations", current)]);
            }
            // Invalidate workstation edit snapshots when deletion clears their assignment.
            var assigned = await db.HmiWorkstations.Where(x => x.LayoutId == id).ToListAsync(ct);
            foreach (var station in assigned)
            {
                station.LayoutId = null;
                station.UpdatedTs = Math.Max(ScadaTime.NowMs(), station.UpdatedTs + 1);
                station.UpdatedBy = http.User.GetUserName();
            }
            db.HmiLayouts.Remove(row);
            Audit.Enqueue(db, http, $"删除运行布局 {row.Name}", "HmiLayout", row.Id, View(row), null);
            try { await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();

        var ws = app.MapGroup("/api/hmi/workstations").RequireAuthorization();
        ws.MapGet("", async (IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await db.HmiWorkstations.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
            await presence.StampAsync(db, rows, ct);
            return Results.Ok(rows);
        });
        // 本机工作站解析：返回工作站与其布局（任何登录用户可读，用于自动打开布局）。
        ws.MapGet("/resolve", async (string? name, int? id, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var station = id is int stableId
                ? await db.HmiWorkstations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == stableId, ct)
                : await db.HmiWorkstations.AsNoTracking().SingleOrDefaultAsync(x => x.Name == name, ct);
            if (station is null) return ApiProblem.NotFound("工作站未登记");
            await presence.StampAsync(db, [station], ct);
            var layout = station.LayoutId is int lid ? await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == lid && x.PublishedJson != null, ct) : null;
            return Results.Ok(new { workstation = station, layout = layout is null ? null : View(layout, false) });
        });
        ws.MapPost("", (HmiWorkstationRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct) => SaveStationAsync(null, r, http, f, runtimeFactory, presence, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        ws.MapPut("/{id:int}", (int id, HmiWorkstationRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct) => SaveStationAsync(id, r, http, f, runtimeFactory, presence, ct)).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        ws.MapDelete("/{id:int}", async (int id, long? updatedTs, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var row = await db.HmiWorkstations.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            if (updatedTs != row.UpdatedTs) return StationConflict();
            db.HmiWorkstations.Remove(row);
            try { await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { return StationConflict(); }
            presence.Forget(id);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        ws.MapPut("/{id:int}/monitor-map", async (int id, List<HmiMonitorMapping> mappings, HttpContext http, IDbContextFactory<ConfigDbContext> factory, HmiWorkstationPresenceService presence, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiWorkstations.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return ApiProblem.NotFound("工作站未登记");
            row.MonitorMapJson = HmiWorkstationPresence.SerializeMap(mappings);
            row.LastSeenTs = ScadaTime.NowMs();
            row.UpdatedTs = Math.Max(ScadaTime.NowMs(), row.UpdatedTs + 1);
            row.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            await presence.StampAsync(db, [row], ct);
            return Results.Ok(row);
        }).MarkConfigurationWrite();
        ws.MapPost("/{id:int}/heartbeat", async (int id, HttpRequest request, IDbContextFactory<ConfigDbContext> factory, HmiWorkstationPresenceService presence, CancellationToken ct) =>
        {
            HmiWorkstationHeartbeatRequest? heartbeat = null;
            if (request.ContentLength is > 0 || request.HasJsonContentType())
            {
                try { heartbeat = await request.ReadFromJsonAsync<HmiWorkstationHeartbeatRequest>(Json, ct); }
                catch (JsonException) { return EndpointHelpers.BadRequest("心跳请求内容无法解析"); }
            }
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiWorkstations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return ApiProblem.NotFound("工作站未登记");
            await presence.TouchAsync(id, ct, heartbeat?.Displays, heartbeat);
            await presence.StampAsync(db, [row], ct);
            return Results.Ok(row);
        }).Produces<object>(200).MarkConfigurationWrite();
    }

    private static async Task<IResult> SaveAsync(int? id, HmiLayoutRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return Map(await commands.SaveAsync(db, runtime, id, r.Name, r.Document, r.Revision, http.User.GetUserName(), http.User.GetUserId(), ct));
    }

    private static async Task<IResult> PublishAsync(int id, int revision, string? note, int? targetRevision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiLayoutCommandService commands, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return Map(await commands.PublishAsync(db, runtime, id, revision, note, targetRevision, http.User.GetUserName(), http.User.GetUserId(), ct));
    }

    private static IResult Map(HmiLayoutCommandResult result)
    {
        if (result.Success) return Results.Ok(View(result.Layout!, manifestFingerprint: result.ManifestFingerprint));
        return result.Error switch
        {
            HmiLayoutCommandError.NotFound => Results.NotFound(),
            HmiLayoutCommandError.VersionNotFound => ApiProblem.NotFound(result.Message!),
            HmiLayoutCommandError.Conflict => Conflict(),
            _ => EndpointHelpers.BadRequest(result.Message ?? "")
        };
    }

    private static async Task<IResult> SaveStationAsync(int? id, HmiWorkstationRequest r, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HmiWorkstationPresenceService presence, CancellationToken ct)
    {
        var name = r.Name?.Trim() ?? "";
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_.-]{1,60}$")) return EndpointHelpers.BadRequest("工作站名称须为 1～60 个字母、数字、点、下划线或连字符");
        if ((r.Description ?? "").Length > 200) return EndpointHelpers.BadRequest("说明最多 200 个字符");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = id is int sid ? await db.HmiWorkstations.SingleOrDefaultAsync(x => x.Id == sid, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && r.ExpectedUpdatedTs != row.UpdatedTs) return StationConflict();
        if (r.LayoutId is int lid)
        {
            var target = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == lid, ct);
            if (target is null) return EndpointHelpers.BadRequest("布局不存在");
            if (target.PublishedJson is null) return EndpointHelpers.BadRequest("工作站只能绑定已发布的布局，请先发布布局或清除绑定");
        }
        if (await db.HmiWorkstations.AnyAsync(x => x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("名称已存在");
        row ??= db.HmiWorkstations.Add(new HmiWorkstation()).Entity;
        row.Name = name; row.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(); row.LayoutId = r.LayoutId; row.AllowControl = r.AllowControl;
        row.UpdatedTs = Math.Max(ScadaTime.NowMs(), row.UpdatedTs + 1); row.UpdatedBy = http.User.GetUserName();
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { return StationConflict(); }
        await presence.StampAsync(db, [row], ct);
        return Results.Ok(row);
    }

    private static IResult Conflict() => ApiProblem.Conflict("布局已被他人修改，请刷新并合并修改");
    private static IResult StationConflict() => ApiProblem.Conflict("工作站已被他人修改，请重新加载后核对分配和控制权限");

    private static bool TryParseWorkstationIds(string? text, out List<int> ids)
    {
        ids = [];
        if (text is null) return false;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out var id) || id <= 0) return false;
            if (!ids.Contains(id)) ids.Add(id);
        }
        return true;
    }

    public static object View(HmiLayout x, bool draft = true, string? manifestFingerprint = null) => new
    {
        x.Id, Name = draft ? x.Name : x.PublishedName, Revision = draft ? (int?)x.Revision : x.PublishedRevision,
        UpdatedTs = draft ? x.UpdatedTs : x.PublishedTs, UpdatedBy = draft ? x.UpdatedBy : x.PublishedBy,
        Document = JsonSerializer.Deserialize<HmiLayoutDocument>(draft ? x.DocumentJson : x.PublishedJson!, Json),
        x.PublishedRevision, x.PublishedName, x.PublishedTs, x.PublishedBy,
        HasDraftChanges = x.PublishedJson is null || x.Name != x.PublishedName || !JsonNode.DeepEquals(JsonNode.Parse(x.DocumentJson), JsonNode.Parse(x.PublishedJson)),
        ManifestFingerprint = manifestFingerprint
    };
}
