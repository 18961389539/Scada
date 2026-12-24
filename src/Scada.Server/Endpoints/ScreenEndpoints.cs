using Scada.Core.Security;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Screens;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ScreenCreateRequest(string Name, int? AreaId = null, int? FolderId = null);
public sealed record ScreenSaveRequest(string Name, int Revision, ScreenDocument Document, int? AreaId = null, bool UpdateArea = false, int? FolderId = null, bool UpdateFolder = false);
public sealed record ScreenFolderRequest(string Name, int? AreaId = null, int? ParentId = null, int SortOrder = 0, long? Revision = null);
public sealed record ScreenFolderView(int Id, int? AreaId, int? ParentId, string Name, int SortOrder, long Revision);
public sealed record ScreenFolderMoveRequest(int? FolderId);
// ConfirmWarnings：发布前检查只有警告项时，调用方在用户确认后显式传 true 才允许发布；严重错误始终阻断。
public sealed record ScreenRevisionRequest(int Revision, string? Note = null, bool ConfirmWarnings = false);
public sealed record ScreenRollbackRequest(int Revision, int TargetRevision, string? Note);
public sealed record ScreenRuntimeReportRequest(string Kind, string? Message = null, int? PublishedRevision = null);
public sealed record ScreenCommandRequest(int PublishedRevision, Guid? RequestId = null, bool Confirmed = false, double? Value = null, string? Operation = null, string? Phase = null,
    Guid? CommandId = null);
public sealed record ScreenThumbnailNode(string Id, string Type, double X, double Y, double Width, double Height, double Rotation, string Color, string? Text, IReadOnlyList<ScreenPoint>? Points);
public sealed record ScreenThumbnail(double Width, double Height, string Background, bool Truncated, IReadOnlyList<ScreenThumbnailNode> Nodes);
public sealed record ScreenTagScreen(int Id, string Name);
/// <summary>测点 → 已发布画面索引的一行；用于运行端从报警直接跳转画面。</summary>
public sealed record ScreenTagIndexEntry(int TagId, IReadOnlyList<ScreenTagScreen> Screens);
/// <summary>画面 → 测点/设备名索引的一行；用于画面目录按测点或设备名检索。</summary>
public sealed record ScreenSearchTermRow(int ScreenId, IReadOnlyList<string> Terms);
/// <summary>画面被谁引用：布局、工作站、对象实例与其他画面；列表只返回前若干个名称，避免大现场响应膨胀。</summary>
public sealed record ScreenRefsView(IReadOnlyList<string> Workstations, int WorkstationCount, IReadOnlyList<string> Screens, int ScreenCount, IReadOnlyList<string> Objects, int ObjectCount, bool Unreadable);

public static class ScreenEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapScreenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/screens").RequireAuthorization();

        group.MapGet("", async (bool? draft, bool? refs, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (draft == true && !access.HasAny(Permission.Configure)) return ApiProblem.FromStatus(403, "需要至少一个区域的配置权限，请联系管理员授权");
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.ProcessScreens.AsNoTracking();
            if (draft != true)
            {
                query = query.Where(x => x.PublishedJson != null);
                // 可选治理策略：运行画面目录只显示账号可见区域的画面；跨区域画面始终可见。
                if (settings.Value.FilterPublishedScreensByArea && access.AreasWith(Permission.View) is { } visible)
                {
                    var areaIds = visible.ToArray();
                    query = query.Where(x => x.AreaId == null || areaIds.Contains(x.AreaId.Value));
                }
            }
            else if (!access.HasGlobal(Permission.Configure))
            {
                var areas = (access.AreasWith(Permission.Configure) ?? new HashSet<int>()).ToList();
                query = query.Where(x => x.PublishedJson != null || x.AreaId != null && areas.Contains(x.AreaId.Value));
            }
            var screens = await query.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.AreaId, x.FolderId, Name = draft == true ? x.Name : x.PublishedName,
                Revision = draft == true ? x.Revision : x.PublishedRevision,
                x.PublishedRevision, x.UpdatedTs, x.UpdatedBy,
                HasDraftChanges = draft == true && x.DraftDirty
            }).ToListAsync(ct);
            // 列表直接带布局引用数：同一布局对同一画面只计一次；草稿列表合并草稿与已发布引用，运行列表只看已发布版本。
            var layouts = draft == true
                ? await db.HmiLayouts.AsNoTracking().Select(x => new { x.Id, x.Name, x.PublishedName, Draft = (string?)x.DocumentJson, Published = x.PublishedJson }).ToListAsync(ct)
                : await db.HmiLayouts.AsNoTracking().Where(x => x.PublishedJson != null).Select(x => new { x.Id, x.Name, x.PublishedName, Draft = (string?)null, Published = x.PublishedJson }).ToListAsync(ct);
            var layoutCounts = new Dictionary<int, int>();
            var layoutLabels = new Dictionary<int, List<string>>();
            var layoutLinks = new List<(int LayoutId, HashSet<int> ScreenIds)>();
            foreach (var layout in layouts)
            {
                var draftIds = draft == true ? new HashSet<int>(ScreenRefs(layout.Draft)) : new HashSet<int>();
                var publishedIds = new HashSet<int>(ScreenRefs(layout.Published));
                var screenIds = new HashSet<int>(draftIds);
                screenIds.UnionWith(publishedIds);
                layoutLinks.Add((layout.Id, screenIds));
                foreach (var screenId in screenIds)
                {
                    layoutCounts[screenId] = layoutCounts.GetValueOrDefault(screenId) + 1;
                    var label = draftIds.Contains(screenId) ? layout.Name : string.IsNullOrWhiteSpace(layout.PublishedName) ? layout.Name : layout.PublishedName;
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    if (!layoutLabels.TryGetValue(screenId, out var names)) layoutLabels[screenId] = names = new List<string>();
                    if (!names.Contains(label)) names.Add(label);
                }
            }
            // 发布人/发布时间：取与当前已发布版本号匹配的版本记录，只有已发布画面才有。
            var publishedRevisions = screens.Where(x => x.PublishedRevision != null).ToDictionary(x => x.Id, x => x.PublishedRevision!.Value);
            var publishedMeta = new Dictionary<int, (string By, long Ts)>();
            if (publishedRevisions.Count > 0)
            {
                var versionIds = publishedRevisions.Keys.ToList();
                var versionRows = await db.ProcessScreenVersions.AsNoTracking()
                    .Where(v => versionIds.Contains(v.ScreenId))
                    .Select(v => new { v.ScreenId, v.Revision, v.PublishedBy, v.PublishedTs }).ToListAsync(ct);
                foreach (var row in versionRows)
                    if (publishedRevisions.TryGetValue(row.ScreenId, out var publishedRevision) && publishedRevision == row.Revision)
                        publishedMeta[row.ScreenId] = (row.PublishedBy, row.PublishedTs);
            }
            // 引用摘要：按需计算，避免查看列表也要解析全部画面文档。
            var refWorkstations = new Dictionary<int, List<string>>();
            var refScreens = new Dictionary<int, List<string>>();
            var refObjects = new Dictionary<int, List<string>>();
            var refsUnreadable = false;
            if (refs == true)
            {
                var stationsByLayout = (await db.HmiWorkstations.AsNoTracking().Where(x => x.LayoutId != null)
                    .Select(x => new { x.Name, x.LayoutId }).ToListAsync(ct))
                    .GroupBy(x => x.LayoutId!.Value).ToDictionary(g => g.Key, g => g.Select(x => x.Name).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList());
                foreach (var link in layoutLinks)
                {
                    if (!stationsByLayout.TryGetValue(link.LayoutId, out var stationNames)) continue;
                    foreach (var screenId in link.ScreenIds) AddRefNames(refWorkstations, screenId, stationNames);
                }
                var objectRows = await db.ObjectInstances.AsNoTracking().Select(x => new { x.Name, x.ScreenId }).ToListAsync(ct);
                foreach (var row in objectRows)
                    if (row.ScreenId > 0 && !string.IsNullOrWhiteSpace(row.Name)) AddRefNames(refObjects, row.ScreenId, [row.Name]);
                var listedIds = screens.Select(x => x.Id).ToHashSet();
                var publishedDocs = await db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null)
                    .Select(x => new { x.Id, x.Name, x.PublishedName, x.PublishedJson }).ToListAsync(ct);
                foreach (var row in publishedDocs)
                {
                    var targets = PublishedTargets(row.PublishedJson!, out var unreadable);
                    if (unreadable) refsUnreadable = true;
                    if (targets.Count == 0) continue;
                    var label = string.IsNullOrWhiteSpace(row.PublishedName) ? row.Name : row.PublishedName!;
                    foreach (var target in targets)
                        if (target != row.Id && listedIds.Contains(target)) AddRefNames(refScreens, target, [label]);
                }
            }
            return Results.Ok(screens.Select(x =>
            {
                var hasMeta = publishedMeta.TryGetValue(x.Id, out var meta);
                return new
                {
                    x.Id, x.AreaId, x.FolderId, x.Name, x.Revision, x.PublishedRevision, x.UpdatedTs, x.UpdatedBy, x.HasDraftChanges,
                    PublishedBy = hasMeta ? meta.By : null,
                    PublishedTs = hasMeta ? meta.Ts : (long?)null,
                    LayoutCount = layoutCounts.GetValueOrDefault(x.Id),
                    LayoutNames = layoutLabels.TryGetValue(x.Id, out var names) ? names.ToArray() : Array.Empty<string>(),
                    Refs = refs == true
                        ? new ScreenRefsView(
                            RefNames(refWorkstations, x.Id), RefCount(refWorkstations, x.Id),
                            RefNames(refScreens, x.Id), RefCount(refScreens, x.Id),
                            RefNames(refObjects, x.Id), RefCount(refObjects, x.Id),
                            refsUnreadable)
                        : null
                };
            }));
        });

        // 测点 → 已发布画面。运行端第一次从报警跳画面时用这一次请求建索引，不再按画面逐张取文档。
        group.MapGet("/tag-index", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null);
            if (settings.Value.FilterPublishedScreensByArea && access.AreasWith(Permission.View) is { } visible)
            {
                var areaIds = visible.ToArray();
                query = query.Where(x => x.AreaId == null || areaIds.Contains(x.AreaId.Value));
            }
            var screens = await query.OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.PublishedName, x.PublishedJson })
                .ToListAsync(ct);
            var index = new Dictionary<int, List<ScreenTagScreen>>();
            var parsed = 0;
            foreach (var screen in screens)
            {
                ScreenDocument? document;
                try { document = JsonSerializer.Deserialize<ScreenDocument>(screen.PublishedJson!, Json); }
                catch (JsonException) { continue; }
                if (document is null) continue;
                parsed++;
                var seen = new HashSet<int>();
                foreach (var tagId in Screens.ScreenTagCollector.TagIds(document))
                {
                    if (tagId <= 0 || !seen.Add(tagId)) continue;
                    if (!index.TryGetValue(tagId, out var rows)) index[tagId] = rows = new List<ScreenTagScreen>();
                    rows.Add(new ScreenTagScreen(screen.Id, screen.PublishedName ?? ""));
                }
            }
            if (screens.Count > 0 && parsed == 0)
                return ApiProblem.FromStatus(500, "已发布画面都无法解析");
            return Results.Ok(index.OrderBy(x => x.Key).Select(x => new ScreenTagIndexEntry(x.Key, x.Value)).ToList());
        }).Produces<IReadOnlyList<ScreenTagIndexEntry>>();

        // 画面目录搜索索引：画面 → 测点名/设备名。运行目录只索引已发布文档，配置视角按草稿（未保存过草稿时回落已发布）。
        group.MapGet("/search-index", async (bool? draft, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (draft == true && !access.HasAny(Permission.Configure))
                return ApiProblem.FromStatus(403, "需要至少一个区域的配置权限，请联系管理员授权");
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.ProcessScreens.AsNoTracking();
            if (draft != true)
            {
                query = query.Where(x => x.PublishedJson != null);
                if (settings.Value.FilterPublishedScreensByArea && access.AreasWith(Permission.View) is { } visible)
                {
                    var areaIds = visible.ToArray();
                    query = query.Where(x => x.AreaId == null || areaIds.Contains(x.AreaId.Value));
                }
            }
            else if (!access.HasGlobal(Permission.Configure))
            {
                var areas = (access.AreasWith(Permission.Configure) ?? new HashSet<int>()).ToList();
                query = query.Where(x => x.PublishedJson != null || x.AreaId != null && areas.Contains(x.AreaId.Value));
            }
            var rows = await query.OrderBy(x => x.Id)
                .Select(x => new { x.Id, Json = draft == true ? x.DraftJson : x.PublishedJson })
                .ToListAsync(ct);
            var screenTags = new List<(int ScreenId, List<int> TagIds)>();
            var tagIds = new HashSet<int>();
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Json)) continue;
                ScreenDocument? document;
                try { document = JsonSerializer.Deserialize<ScreenDocument>(row.Json, Json); }
                catch (JsonException) { continue; }
                var ids = Screens.ScreenTagCollector.TagIds(document).Where(id => id > 0).Distinct().ToList();
                if (ids.Count == 0) continue;
                screenTags.Add((row.Id, ids));
                foreach (var id in ids) tagIds.Add(id);
            }
            var tags = await db.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Name, t.DeviceId }).ToListAsync(ct);
            var deviceIds = tags.Where(t => t.DeviceId != null).Select(t => t.DeviceId!.Value).Distinct().ToList();
            var devices = await db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id))
                .Select(d => new { d.Id, d.Name }).ToListAsync(ct);
            var tagNames = tags.ToDictionary(t => t.Id, t => t.Name);
            var tagDeviceIds = tags.ToDictionary(t => t.Id, t => t.DeviceId);
            var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);
            var result = new List<ScreenSearchTermRow>(screenTags.Count);
            foreach (var (screenId, ids) in screenTags)
            {
                var terms = new List<string>();
                foreach (var id in ids)
                {
                    if (tagNames.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)) terms.Add(name);
                    if (tagDeviceIds.TryGetValue(id, out var deviceId) && deviceId is int device && deviceNames.TryGetValue(device, out var deviceName) && !string.IsNullOrWhiteSpace(deviceName))
                        terms.Add(deviceName);
                }
                if (terms.Count > 0) result.Add(new ScreenSearchTermRow(screenId, terms.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
            }
            return Results.Ok(result);
        }).Produces<IReadOnlyList<ScreenSearchTermRow>>();

        group.MapGet("/folders", async (int? areaId, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.ProcessScreenFolders.AsNoTracking().AsQueryable();
            if (areaId is int area) query = query.Where(x => x.AreaId == area);
            var folders = await query.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ToListAsync(ct);
            if (!access.HasGlobal(Permission.Configure) && !access.HasGlobal(Permission.View))
            {
                var visible = (access.AreasWith(Permission.View) ?? new HashSet<int>()).ToHashSet();
                visible.UnionWith(access.AreasWith(Permission.Configure) ?? new HashSet<int>());
                folders = folders.Where(x => x.AreaId is null || visible.Contains(x.AreaId.Value)).ToList();
            }
            return Results.Ok(folders.Select(FolderView).ToList());
        }).Produces<IReadOnlyList<ScreenFolderView>>();
        group.MapPost("/folders", async (ScreenFolderRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            await SaveFolderAsync(null, request, http, factory, ct)).RequireAuthorization(AccessPolicies.Configure).Produces<ScreenFolderView>().MarkConfigurationWrite();
        group.MapPut("/folders/{id:int}", async (int id, ScreenFolderRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
            await SaveFolderAsync(id, request, http, factory, ct)).RequireAuthorization(AccessPolicies.Configure).Produces<ScreenFolderView>().Produces(StatusCodes.Status409Conflict).MarkConfigurationWrite();
        group.MapPut("/{id:int}/folder", async (int id, ScreenFolderMoveRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var screen = await db.ProcessScreens.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (screen is null) return Results.NotFound();
            if (!Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId)) return Denied();
            if (await Screens.ProcessScreenFolderRules.EnsureAssignableAsync(db, request.FolderId, screen.AreaId, ct) is string folderError)
                return EndpointHelpers.BadRequest(folderError);
            screen.FolderId = request.FolderId;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { screen.Id, screen.AreaId, screen.FolderId });
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapDelete("/folders/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.ProcessScreenFolders.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (!Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), row.AreaId)) return Denied();
            var children = await db.ProcessScreenFolders.Where(x => x.ParentId == id).ToListAsync(ct);
            foreach (var child in children)
            {
                child.ParentId = row.ParentId;
                child.Revision = ConfigRevision.Next(child.Revision);
            }
            var screens = await db.ProcessScreens.Where(x => x.FolderId == id).ToListAsync(ct);
            foreach (var screen in screens) screen.FolderId = row.ParentId;
            db.ProcessScreenFolders.Remove(row);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return FolderConflict(null); }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/{id:int}", async (int id, bool? draft, long? asOf, int? revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var screen = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (screen is null) return Results.NotFound();
            if (asOf is > 0 || revision is > 0)
            {
                var historical = await Screens.ScreenHistoricalLookup.FindAsync(db, id, asOf, revision, ct);
                if (historical is null) return Results.NotFound();
                var historicDocument = JsonSerializer.Deserialize<ScreenDocument>(historical.DocumentJson, Json)!;
                var historicRepublish = Screens.ScreenPublication.RequiresRepublish(historicDocument);
                return Results.Ok(new
                {
                    screen.Id, screen.AreaId, screen.FolderId, Name = historical.Name,
                    Revision = historical.Revision,
                    screen.PublishedRevision, screen.UpdatedTs, screen.UpdatedBy,
                    Historical = true, historical.PublishedTs, historical.PublishedBy,
                    Document = historicDocument, RequiresRepublish = historicRepublish,
                    Message = historicRepublish ? Screens.ScreenPublication.RepublishMessage : null
                });
            }
            if (draft != true && screen.PublishedJson is null) return Results.NotFound();
            if (draft == true && !Screens.ScreenAreaRules.CanEdit(access, screen.AreaId)) return Denied();
            var document = JsonSerializer.Deserialize<ScreenDocument>(draft == true ? screen.DraftJson : screen.PublishedJson!, Json)!;
            var requiresRepublish = draft != true && Screens.ScreenPublication.RequiresRepublish(document);
            return Results.Ok(new
            {
                screen.Id, screen.AreaId, screen.FolderId, Name = draft == true ? screen.Name : screen.PublishedName,
                Revision = draft == true ? screen.Revision : screen.PublishedRevision,
                screen.PublishedRevision, screen.UpdatedTs, screen.UpdatedBy,
                Document = document, RequiresRepublish = requiresRepublish,
                Message = requiresRepublish ? Screens.ScreenPublication.RepublishMessage : null
            });
        });

        group.MapGet("/{id:int}/thumbnail", async (int id, bool? draft, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var screen = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (screen is null || draft != true && screen.PublishedJson is null) return Results.NotFound();
            if (draft == true && !Screens.ScreenAreaRules.CanEdit(access, screen.AreaId)) return Denied();
            ScreenDocument? document;
            try { document = JsonSerializer.Deserialize<ScreenDocument>(draft == true ? screen.DraftJson : screen.PublishedJson!, Json); }
            catch (JsonException) { return EndpointHelpers.BadRequest("画面内容无法解析"); }
            if (document is null) return EndpointHelpers.BadRequest("画面内容不能为空");
            var source = (document.Nodes ?? []).Where(node => node is not null && node.Hidden != true).ToList();
            var nodes = source.Take(400).Select(node => new ScreenThumbnailNode(
                node.Id ?? "", node.Type ?? "", node.X, node.Y, node.Width, node.Height, node.Rotation,
                node.Color ?? "#7394b8",
                // 图片 data URI 可能接近 700 KB，缩略图只画占位框，不回传整段内容。
                node.Type == "image" ? null : ShortThumbnailText(node.Text),
                node.Type == "polyline" ? node.Points : null)).ToList();
            return Results.Ok(new ScreenThumbnail(document.Width, document.Height, document.Background ?? "#101b2d", source.Count > 400, nodes));
        });

        group.MapPost("", async (ScreenCreateRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct) =>
        {
            if (!Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), request.AreaId)) return Denied();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            return MapWrite(await screens.CreateAsync(db, runtime, request.Name, request.AreaId, http.User.GetUserName(), http.User.GetUserId(), ct, request.FolderId), created: true);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPut("/{id:int}", async (int id, ScreenSaveRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var current = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return Results.NotFound();
            var nextArea = request.UpdateArea ? request.AreaId : current.AreaId;
            if (!Screens.ScreenAreaRules.CanEdit(access, current.AreaId) || !Screens.ScreenAreaRules.CanEdit(access, nextArea)) return Denied();
            return MapWrite(await screens.SaveDraftAsync(db, runtime, id, request.Name, request.Revision, request.Document, request.AreaId, request.UpdateArea, http.User.GetUserName(), http.User.GetUserId(), ct, request.FolderId, request.UpdateFolder));
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/validate", async (ScreenDocument document, int? screenId, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenValidationService validator, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            // issues / warnings 保留旧结构供既有调用方读取；results 为带规则编号与等级的统一明细，durationMs 为本次检查耗时。
            var result = await validator.ValidateAsync(db, document, screenId, ct, await http.GetAccessAsync());
            return Results.Ok(new { issues = result.Issues, warnings = result.Warnings, results = result.Items, durationMs = result.DurationMs });
        }).RequireAuthorization(AccessPolicies.Configure).MarkReadOnlyQuery();

        group.MapGet("/{id:int}/versions", async (int id, int? limit, int? beforeRevision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (beforeRevision is <= 0) return EndpointHelpers.BadRequest("版本游标须为正整数");
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
            var query = db.ProcessScreenVersions.AsNoTracking().Where(x => x.ScreenId == id);
            if (beforeRevision is int before) query = query.Where(x => x.Revision < before);
            return Results.Ok(await query.OrderByDescending(x => x.Revision).Take(Math.Clamp(limit ?? 50, 1, 200))
                .Select(x => new { x.Revision, x.Name, x.PublishedTs, x.PublishedBy, x.Note, x.Kind, x.RestoredFromRevision }).ToListAsync(ct));
        }).RequireAuthorization(AccessPolicies.Configure);

        group.MapGet("/{id:int}/versions/{revision:int}", async (int id, int revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
            var version = await db.ProcessScreenVersions.AsNoTracking().SingleOrDefaultAsync(x => x.ScreenId == id && x.Revision == revision, ct);
            if (version is null) return Results.NotFound();
            ScreenDocument? document;
            try { document = JsonSerializer.Deserialize<ScreenDocument>(version.DocumentJson, Json); }
            catch (JsonException) { return EndpointHelpers.BadRequest("历史画面内容无法解析"); }
            if (document is null) return EndpointHelpers.BadRequest("历史画面内容不能为空");
            return Results.Ok(new
            {
                version.Revision, version.Name, version.PublishedTs, version.PublishedBy, version.Note, version.Kind, version.RestoredFromRevision,
                Document = document, RequiresRepublish = Screens.ScreenPublication.RequiresRepublish(document)
            });
        }).RequireAuthorization(AccessPolicies.Configure);

        group.MapGet("/{id:int}/usage", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await GuardAsync(http, db, id, ct) is { } denied) return denied;
            var layouts = await db.HmiLayouts.AsNoTracking().ToListAsync(ct);
            bool References(string? json) => json is not null && JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json) is { } doc
                && doc.Monitors.Any(m => m.Regions.Any(r => r.Kind == "screen" && r.ScreenId == id));
            var affected = layouts.Select(row => new
            {
                row.Id, row.Name, row.PublishedName,
                InDraft = References(row.DocumentJson), InPublished = References(row.PublishedJson)
            }).Where(x => x.InDraft || x.InPublished).ToList();
            var layoutIds = affected.Select(x => x.Id).ToHashSet();
            var stations = await db.HmiWorkstations.AsNoTracking()
                .Where(x => x.LayoutId != null && layoutIds.Contains(x.LayoutId.Value))
                .Select(x => new { x.Id, x.Name, x.LayoutId }).ToListAsync(ct);
            var instances = await db.ObjectInstances.AsNoTracking()
                .Where(x => x.ScreenId == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.Name }).ToListAsync(ct);
            var published = await db.ProcessScreens.AsNoTracking()
                .Where(x => x.Id != id && x.PublishedJson != null)
                .Select(x => new { x.Id, x.Name, x.PublishedName, x.PublishedJson }).ToListAsync(ct);
            var referencedBy = new List<(int Id, string Name)>();
            var unreadable = false;
            foreach (var row in published)
            {
                if (PublishedReferences(row.PublishedJson!, id, out var bad))
                    referencedBy.Add((row.Id, string.IsNullOrWhiteSpace(row.PublishedName) ? row.Name : row.PublishedName));
                if (bad) unreadable = true;
            }
            return Results.Ok(new
            {
                ScreenId = id, Layouts = affected, Workstations = stations, ObjectInstances = instances,
                ReferencedBy = referencedBy.Select(x => new { x.Id, x.Name }).ToList(), Unreadable = unreadable
            });
        }).RequireAuthorization(AccessPolicies.Configure);
        group.MapPost("/{id:int}/publish", (int id, ScreenRevisionRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct) =>
            PublishAsync(id, request.Revision, null, request.Note, request.ConfirmWarnings, http, factory, runtimeFactory, screens, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/{id:int}/rollback", (int id, ScreenRollbackRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct) =>
            PublishAsync(id, request.Revision, request.TargetRevision, request.Note, false, http, factory, runtimeFactory, screens, ct)).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        // 运行端异常上报：只写健康摘要与审计，不改变画面配置；同一画面同类异常由服务端节流。
        group.MapPost("/{id:int}/runtime-report", async (int id, ScreenRuntimeReportRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenRuntimeHealth health, CancellationToken ct) =>
        {
            var kind = request.Kind?.Trim() ?? "";
            if (!ScreenRuntimeHealth.Kinds.Contains(kind)) return EndpointHelpers.BadRequest("运行端上报类型无效");
            var message = (request.Message ?? "").Trim();
            if (message.Length > 500) return EndpointHelpers.BadRequest("上报内容最多 500 个字符");
            await using var db = await factory.CreateDbContextAsync(ct);
            var screen = await db.ProcessScreens.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new { x.Name, x.PublishedName, x.AreaId, x.PublishedJson })
                .FirstOrDefaultAsync(ct);
            if (screen is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            if (screen.PublishedJson is null && !Screens.ScreenAreaRules.CanEdit(access, screen.AreaId)) return Results.NotFound();
            var name = string.IsNullOrWhiteSpace(screen.PublishedName) ? screen.Name : screen.PublishedName;
            var now = ScadaTime.NowMs();
            if (!health.Report(id, name, kind, message, now)) return Results.NoContent();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = now,
                Action = $"运行端异常：{name}（{kind}）", Result = "失败",
                TargetType = "ScreenRuntime", TargetId = id.ToString(),
                Details = JsonSerializer.Serialize(new { kind, message, request.PublishedRevision })
            });
            await runtime.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization().MarkConfigurationWrite();

        group.MapDelete("/{id:int}", async (int id, int revision, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var screen = await db.ProcessScreens.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (screen is null) return Results.NotFound();
            if (screen.Revision != revision) return Conflict();
            if (!Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId)) return Denied();
            if (await db.ObjectInstances.AnyAsync(x => x.ScreenId == id, ct))
                return EndpointHelpers.BadRequest("此面板仍属于模板对象，请先解除对象关联");
            var others = await db.ProcessScreens.Where(x => x.Id != id && x.PublishedJson != null).ToListAsync(ct);
            if (others.Any(x => JsonSerializer.Deserialize<ScreenDocument>(x.PublishedJson!, Json)!.Nodes
                .Any(n => n.Action.Type is "navigate" or "popup" && n.Action.ScreenId == id)))
                return EndpointHelpers.BadRequest("其他已发布画面引用了此画面，请先修改并发布引用方");
            var layouts = await db.HmiLayouts.AsNoTracking().ToListAsync(ct);
            bool ReferencesScreen(string? json) => json is not null && JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json)?.Monitors.Any(m => m.Regions.Any(r => r.Kind == "screen" && r.ScreenId == id)) == true;
            if (layouts.FirstOrDefault(l => ReferencesScreen(l.DocumentJson) || ReferencesScreen(l.PublishedJson)) is { } usedBy)
                return EndpointHelpers.BadRequest($"运行布局 {usedBy.Name} 的草稿或已发布版本引用了此画面，请先修改草稿并发布布局");
            db.ProcessScreens.Remove(screen);
            AuditAction(runtime, http, $"删除画面 {screen.Name}");
            try { await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); await runtime.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/{id:int}/actions/{nodeId}", (int id, string nodeId, ScreenCommandRequest request,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlCommandService commands, MomentaryControlService momentary, CancellationToken ct) =>
            Screens.ScreenActions.ExecuteAsync(id, nodeId, request, http, factory, commands, momentary, ct)).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
    }

    private static async Task<IResult> PublishAsync(int id, int revision, int? targetRevision, string? note, bool confirmWarnings, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var current = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (current is null) return Results.NotFound();
        if (!Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), current.AreaId)) return Denied();
        var result = await screens.PublishAsync(db, runtime, id, revision, targetRevision, note, http.User.GetUserName(), http.User.GetUserId(), ct,
            await http.GetAccessAsync(), confirmWarnings: confirmWarnings);
        if (result.Success)
        {
            var warning = result.SnapshotFailed
                ? "运行画面已更新，但自动创建配置快照失败，请在工程管理中手动创建快照；详情见系统告警"
                : (string?)null;
            return Results.Ok(new { result.Screen!.Id, result.Screen.Revision, result.Screen.PublishedRevision, versionId = result.ConfigVersionId, warning, warnings = result.Warnings, validation = result.Validation });
        }
        return MapWrite(result);
    }

    private static string? ShortThumbnailText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= 40 ? text : text[..40];

    private static async Task<IResult> SaveFolderAsync(int? id, ScreenFolderRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        if (Screens.ProcessScreenFolderRules.ValidateName(request.Name) is string nameError)
            return EndpointHelpers.BadRequest(nameError);
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = id is int fid ? await db.ProcessScreenFolders.SingleOrDefaultAsync(x => x.Id == fid, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && !ConfigRevision.TryAccept(row.Revision, request.Revision, out var revisionIssue))
            return FolderConflict(revisionIssue);
        var areaId = row?.AreaId ?? request.AreaId;
        if (row is not null && request.AreaId is int requested && requested != row.AreaId)
            return EndpointHelpers.BadRequest("文件夹所属区域不能修改");
        if (!Screens.ScreenAreaRules.CanEdit(access, areaId)) return Denied();
        if (areaId is int area && !await db.Areas.AnyAsync(x => x.Id == area, ct))
            return EndpointHelpers.BadRequest("区域不存在");
        var name = request.Name.Trim();
        var parentId = request.ParentId;
        if (await Screens.ProcessScreenFolderRules.EnsureParentAsync(db, areaId, parentId, id, ct) is string parentError)
            return EndpointHelpers.BadRequest(parentError);
        if (await Screens.ProcessScreenFolderRules.EnsureUniqueNameAsync(db, areaId, parentId, name, id, ct) is string uniqueError)
            return EndpointHelpers.BadRequest(uniqueError);
        var creating = row is null;
        row ??= db.ProcessScreenFolders.Add(new ProcessScreenFolder { AreaId = areaId, Revision = ConfigRevision.Initial }).Entity;
        row.Name = name;
        row.ParentId = parentId;
        row.SortOrder = request.SortOrder;
        row.Revision = creating ? ConfigRevision.Initial : ConfigRevision.Next(row.Revision);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return FolderConflict(null); }
        return Results.Ok(FolderView(row));
    }

    private static ScreenFolderView FolderView(ProcessScreenFolder x) => new(x.Id, x.AreaId, x.ParentId, x.Name, x.SortOrder, x.Revision);

    private static IResult FolderConflict(ValidationIssue? issue) =>
        ApiProblem.Conflict(ConfigRevision.ConflictMessage, new[] { (issue ?? new ValidationIssue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage)).ToApiIssue() });

    private static IResult MapWrite(ScreenCommandResult result, bool created = false)
    {
        if (result.Success)
        {
            var body = new { result.Screen!.Id, result.Screen.Revision, result.Screen.AreaId, result.Screen.FolderId };
            return created ? Results.Created($"/api/screens/{result.Screen.Id}", body) : Results.Ok(body);
        }
        return result.Error switch
        {
            ScreenCommandError.InvalidName => EndpointHelpers.BadRequest("画面名称须为 1～100 个字符"),
            ScreenCommandError.InvalidNote => EndpointHelpers.BadRequest(result.Message ?? "说明无效"),
            ScreenCommandError.InvalidDocument => ApiProblem.BadRequest("画面格式无效", result.Issues),
            ScreenCommandError.EmptyDocument => EndpointHelpers.BadRequest("画面内容不能为空"),
            ScreenCommandError.Unreadable => EndpointHelpers.BadRequest("画面内容无法解析"),
            ScreenCommandError.AreaMissing => EndpointHelpers.BadRequest("区域不存在"),
            ScreenCommandError.AreaMismatch => EndpointHelpers.BadRequest(result.Message ?? "画面绑定了其他区域的测点"),
            ScreenCommandError.NotFound or ScreenCommandError.VersionNotFound => Results.NotFound(),
            ScreenCommandError.Conflict => Conflict(),
            ScreenCommandError.ValidationFailed => ApiProblem.BadRequest(result.Message ?? "发布校验未通过", result.Issues,
                "validation_failed", ("warnings", result.Warnings), ("validation", result.Validation)),
            ScreenCommandError.WarningsUnconfirmed => ApiProblem.Create(StatusCodes.Status409Conflict, "warnings_require_confirmation",
                result.Message ?? "发布前检查存在警告项，确认后才能发布新版本", ScadaErrorCategory.Business, null,
                extra: [("warnings", result.Warnings), ("validation", result.Validation)]),
            ScreenCommandError.FolderInvalid => EndpointHelpers.BadRequest(result.Message ?? "文件夹无效"),
            _ => EndpointHelpers.BadRequest(result.Message ?? "画面写入失败")
        };
    }

    private static IResult Denied() => ApiProblem.FromStatus(403, "需要该画面所属区域的配置权限");
    private static async Task<IResult?> GuardAsync(HttpContext http, ConfigDbContext db, int id, CancellationToken ct)
    {
        var screen = await db.ProcessScreens.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.AreaId }).FirstOrDefaultAsync(ct);
        if (screen is null) return Results.NotFound();
        return Screens.ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId) ? null : Denied();
    }
    // Delete refuses a published navigate/popup target. Usage reports the same set so the confirm dialog can name it.
    private static bool PublishedReferences(string json, int screenId, out bool unreadable)
    {
        unreadable = false;
        ScreenDocument? document;
        try { document = JsonSerializer.Deserialize<ScreenDocument>(json, Json); }
        catch (JsonException) { unreadable = true; return false; }
        return document?.Nodes?.Any(node => node?.Action?.Type is "navigate" or "popup" && node.Action.ScreenId == screenId) == true;
    }
    // 已发布画面里 navigate/popup 指向的目标画面（去重）；解析失败标记为不可读，由调用方决定如何提示。
    private static List<int> PublishedTargets(string json, out bool unreadable)
    {
        unreadable = false;
        ScreenDocument? document;
        try { document = JsonSerializer.Deserialize<ScreenDocument>(json, Json); }
        catch (JsonException) { unreadable = true; return []; }
        if (document?.Nodes is null) return [];
        var targets = new List<int>();
        foreach (var node in document.Nodes)
            if (node?.Action?.Type is "navigate" or "popup" && node.Action.ScreenId is int target && target > 0 && !targets.Contains(target))
                targets.Add(target);
        return targets;
    }
    private static void AddRefNames(Dictionary<int, List<string>> map, int screenId, IEnumerable<string> names)
    {
        if (!map.TryGetValue(screenId, out var list)) map[screenId] = list = new List<string>();
        foreach (var name in names)
            if (!string.IsNullOrWhiteSpace(name) && !list.Contains(name)) list.Add(name);
    }
    private static string[] RefNames(Dictionary<int, List<string>> map, int screenId) =>
        map.TryGetValue(screenId, out var names) ? names.Take(5).ToArray() : [];
    private static int RefCount(Dictionary<int, List<string>> map, int screenId) =>
        map.TryGetValue(screenId, out var names) ? names.Count : 0;
    private static int[] ScreenRefs(string? json)
    {
        if (json is null) return [];
        HmiLayoutDocument? layout;
        try { layout = JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json); } catch (JsonException) { return []; }
        return layout?.Monitors.SelectMany(m => m.Regions)
            .Where(r => r.Kind == "screen" && r.ScreenId is > 0).Select(r => r.ScreenId!.Value).ToArray() ?? [];
    }
    private static IResult Conflict() => ApiProblem.Conflict("画面已被其他窗口修改，请重新打开并合并修改");
    internal static async Task<(IReadOnlyList<ScreenIssue> Issues, IReadOnlyList<ScreenIssue> Warnings)> ValidateReferencesAsync(ConfigDbContext db, ScreenDocument document, int? selfId, CancellationToken ct, Scada.Core.Security.AccessContext? access = null)
    {
        var validator = new ScreenValidationService();
        var result = await validator.ValidateAsync(db, document, selfId, ct, access);
        return (result.Issues, result.Warnings);
    }
    private static void AuditAction(RuntimeDbContext runtime, HttpContext http, string action) => runtime.OperationLogs.Add(new OperationLog
    {
        UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(), Action = action, Result = "成功"
    });
}
