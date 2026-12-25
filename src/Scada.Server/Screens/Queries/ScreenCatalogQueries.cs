using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Screens;
using Scada.Server.Screens.Dtos;
using Scada.Server.Screens.Mappers;
using Scada.Server.Screens.Validators;

namespace Scada.Server.Screens.Queries;

public static class ScreenCatalogQueries
{
    // 列表辅助扫描（布局引用、工作站、对象实例、发布文档）单独限界。
    private const int MaxAuxiliaryScan = 5000;

    public static async Task<IResult> ListAsync(bool? draft, bool? refs, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IOptions<ScadaSettings> settings, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        if (draft == true && !access.HasAny(Permission.Configure))
            return ApiProblem.FromStatus(403, "需要至少一个区域的配置权限，请联系管理员授权");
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
        var screenPage = await PagedQuery.ExecuteAsync(http, query.OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.AreaId, x.FolderId, Name = draft == true ? x.Name : x.PublishedName,
            Revision = draft == true ? x.Revision : x.PublishedRevision,
            x.PublishedRevision, x.UpdatedTs, x.UpdatedBy,
            HasDraftChanges = draft == true && x.DraftDirty
        }), size, ct);
        var screens = screenPage.Items;
        // 列表直接带布局引用数：同一布局对同一画面只计一次；草稿列表合并草稿与已发布引用，运行列表只看已发布版本。
        var layouts = draft == true
            ? await db.HmiLayouts.AsNoTracking().Select(x => new { x.Id, x.Name, x.PublishedName, Draft = (string?)x.DocumentJson, Published = x.PublishedJson }).Take(MaxAuxiliaryScan).ToListAsync(ct)
            : await db.HmiLayouts.AsNoTracking().Where(x => x.PublishedJson != null).Select(x => new { x.Id, x.Name, x.PublishedName, Draft = (string?)null, Published = x.PublishedJson }).Take(MaxAuxiliaryScan).ToListAsync(ct);
        var layoutCounts = new Dictionary<int, int>();
        var layoutLabels = new Dictionary<int, List<string>>();
        var layoutLinks = new List<(int LayoutId, HashSet<int> ScreenIds)>();
        foreach (var layout in layouts)
        {
            var draftIds = draft == true ? new HashSet<int>(ScreenReferenceRules.ScreenRefs(layout.Draft)) : new HashSet<int>();
            var publishedIds = new HashSet<int>(ScreenReferenceRules.ScreenRefs(layout.Published));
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
                .Select(x => new { x.Name, x.LayoutId }).Take(MaxAuxiliaryScan).ToListAsync(ct))
                .GroupBy(x => x.LayoutId!.Value).ToDictionary(g => g.Key, g => g.Select(x => x.Name).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList());
            foreach (var link in layoutLinks)
            {
                if (!stationsByLayout.TryGetValue(link.LayoutId, out var stationNames)) continue;
                foreach (var screenId in link.ScreenIds) ScreenReferenceRules.AddRefNames(refWorkstations, screenId, stationNames);
            }
            var objectRows = await db.ObjectInstances.AsNoTracking()
                .Where(x => x.ScreenId > 0)
                .Select(x => new { x.Name, x.ScreenId }).Take(MaxAuxiliaryScan).ToListAsync(ct);
            foreach (var row in objectRows)
                if (row.ScreenId > 0 && !string.IsNullOrWhiteSpace(row.Name))
                    ScreenReferenceRules.AddRefNames(refObjects, row.ScreenId, [row.Name]);
            var listedIds = screens.Select(x => x.Id).ToHashSet();
            var publishedDocs = await db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null)
                .Select(x => new { x.Id, x.Name, x.PublishedName, x.PublishedJson }).Take(MaxAuxiliaryScan).ToListAsync(ct);
            foreach (var row in publishedDocs)
            {
                var targets = ScreenReferenceRules.PublishedTargets(row.PublishedJson!, out var unreadable);
                if (unreadable) refsUnreadable = true;
                if (targets.Count == 0) continue;
                var label = string.IsNullOrWhiteSpace(row.PublishedName) ? row.Name : row.PublishedName!;
                foreach (var target in targets)
                    if (target != row.Id && listedIds.Contains(target))
                        ScreenReferenceRules.AddRefNames(refScreens, target, [label]);
            }
        }
        PageGovernance.Apply(http, size, screens, screenPage.HasMore, setLegacyHeaders: false);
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
                        ScreenReferenceRules.RefNames(refWorkstations, x.Id), ScreenReferenceRules.RefCount(refWorkstations, x.Id),
                        ScreenReferenceRules.RefNames(refScreens, x.Id), ScreenReferenceRules.RefCount(refScreens, x.Id),
                        ScreenReferenceRules.RefNames(refObjects, x.Id), ScreenReferenceRules.RefCount(refObjects, x.Id),
                        refsUnreadable)
                    : null
            };
        }));
    }

    public static async Task<IResult> ListFoldersAsync(int? areaId, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.ProcessScreenFolders.AsNoTracking().AsQueryable();
        if (areaId is int area) query = query.Where(x => x.AreaId == area);
        if (!access.HasGlobal(Permission.Configure) && !access.HasGlobal(Permission.View))
        {
            var visible = (access.AreasWith(Permission.View) ?? new HashSet<int>()).ToHashSet();
            visible.UnionWith(access.AreasWith(Permission.Configure) ?? new HashSet<int>());
            var allowed = visible.ToArray();
            query = query.Where(x => x.AreaId == null || allowed.Contains(x.AreaId.Value));
        }
        var page = await PagedQuery.ExecuteAsync(http, query.OrderBy(x => x.SortOrder).ThenBy(x => x.Name), size, ct);
        return Results.Ok(page.Items.Select(ScreenMapper.FolderView).ToList());
    }

    // 测点 → 已发布画面。运行端第一次从报警跳画面时用这一次请求建索引，不再按画面逐张取文档。
    public static async Task<IResult> TagIndexAsync(int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IOptions<ScadaSettings> settings, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null);
        if (settings.Value.FilterPublishedScreensByArea && access.AreasWith(Permission.View) is { } visible)
        {
            var areaIds = visible.ToArray();
            query = query.Where(x => x.AreaId == null || areaIds.Contains(x.AreaId.Value));
        }
        var screens = await query.OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.PublishedName, x.PublishedJson })
            .Take(size + 1).ToListAsync(ct);
        var hasMore = screens.Count > size;
        if (hasMore) screens.RemoveAt(screens.Count - 1);
        var index = new Dictionary<int, List<ScreenTagScreen>>();
        var parsed = 0;
        foreach (var screen in screens)
        {
            if (!ScreenDocumentCodec.TryParse(screen.PublishedJson, false, out var document, out _, out _)) continue;
            parsed++;
            var seen = new HashSet<int>();
            foreach (var tagId in ScreenTagCollector.TagIds(document))
            {
                if (tagId <= 0 || !seen.Add(tagId)) continue;
                if (!index.TryGetValue(tagId, out var rows)) index[tagId] = rows = new List<ScreenTagScreen>();
                rows.Add(new ScreenTagScreen(screen.Id, screen.PublishedName ?? ""));
            }
        }
        if (screens.Count > 0 && parsed == 0)
            return ApiProblem.FromStatus(500, "已发布画面都无法解析");
        var entries = index.OrderBy(x => x.Key).Select(x => new ScreenTagIndexEntry(x.Key, x.Value)).ToList();
        PageGovernance.Apply(http, size, entries, hasMore);
        return Results.Ok(entries);
    }

    // 画面目录搜索索引：画面 → 测点名/设备名。运行目录只索引已发布文档，配置视角按草稿（未保存过草稿时回落已发布）。
    public static async Task<IResult> SearchIndexAsync(bool? draft, int? take, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IOptions<ScadaSettings> settings, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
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
            .Take(size + 1).ToListAsync(ct);
        var hasMore = rows.Count > size;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var screenTags = new List<(int ScreenId, List<int> TagIds)>();
        var tagIds = new HashSet<int>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Json)) continue;
            if (!ScreenDocumentCodec.TryParse(row.Json, false, out var document, out _, out _)) continue;
            var ids = ScreenTagCollector.TagIds(document).Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) continue;
            screenTags.Add((row.Id, ids));
            foreach (var id in ids) if (tagIds.Count < 2000) tagIds.Add(id);
        }
        var tagIdList = tagIds.ToArray();
        var tags = tagIdList.Length == 0 ? []
            : await db.Tags.AsNoTracking().Where(t => tagIdList.Contains(t.Id))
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
        PageGovernance.Apply(http, size, result, hasMore);
        return Results.Ok(result);
    }
}
