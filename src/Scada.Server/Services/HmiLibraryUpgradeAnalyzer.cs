using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Endpoints;
using Scada.Server.Screens;

namespace Scada.Server.Services;

// 图元/模板升级影响面：遍历全部画面的草稿与已发布内容（含模板间接引用），列出会被升级改变的画面、
// 固化版本与目标版本，并给出可渲染的升级预览文档（不落库）。
public sealed record HmiLibraryUpgradeItem(
    int Id, string Key, string Name, string Kind, int LatestVersion, int PublishedVersion,
    bool HasUnpublishedChanges, int? TargetVersion, string TargetSource, string Checksum);

public sealed record HmiLibraryUpgradeScreen(
    int Id, string Name, int? PublishedRevision, bool Published,
    bool DraftAffected, bool PublishedAffected, bool Indirect,
    IReadOnlyList<string> ViaTemplates,
    int? CurrentVersion, int? TargetVersion, string Change, string Status,
    IReadOnlyList<string> Layouts, IReadOnlyList<string> Workstations);

public sealed record HmiLibraryUpgradeTemplate(
    string Key, string Name, int? Version, bool ReferencesSymbol, IReadOnlyList<string> Screens);

public sealed record HmiLibraryUpgradeSummary(
    int AffectedScreens, int PublishedScreens, int DraftOnlyScreens,
    int UpgradeAvailable, int UpToDate, int RequiresRepublish, int Templates, int Layouts, int Workstations);

public sealed record HmiLibraryUpgradeImpact(
    HmiLibraryUpgradeItem Item,
    IReadOnlyList<HmiLibraryUpgradeScreen> Screens,
    IReadOnlyList<HmiLibraryUpgradeTemplate> Templates,
    IReadOnlyList<string> Layouts,
    IReadOnlyList<string> Workstations,
    HmiLibraryUpgradeSummary Summary,
    IReadOnlyList<string> Issues);

public sealed record HmiLibraryUpgradeTargetContent(
    string Key, string Name, string Kind, int? Version, string Source, string Checksum,
    string? Svg, string? DocumentJson, string? PlaceholdersJson, double Width, double Height);

public sealed record HmiLibraryUpgradeResult(
    HmiLibraryUpgradeImpact? Impact, HmiLibraryUpgradeTargetContent? Target,
    string? ErrorCode = null, string? ErrorMessage = null);

public sealed record HmiLibraryUpgradePreview(
    int ItemId, string ItemKey, string ItemKind, int? TargetVersion,
    int ScreenId, string Name, int? PublishedRevision, bool FromDraft,
    ScreenDocument? Document, IReadOnlyList<ScreenIssue> Issues);

public sealed record HmiLibraryUpgradePreviewResult(
    HmiLibraryUpgradePreview? Preview, string? ErrorCode = null, string? ErrorMessage = null);

public static class HmiLibraryUpgradeAnalyzer
{
    public const string StatusUpgradeAvailable = "upgradeAvailable";
    public const string StatusUpToDate = "upToDate";
    public const string StatusDraftOnly = "draftOnly";
    public const string StatusRequiresRepublish = "requiresRepublish";
    public const string ChangeSvg = "svgChanged";
    public const string ChangeTemplate = "templateChanged";
    public const string ChangeUnchanged = "unchanged";
    public const string ChangeDraftOnly = "draftOnly";
    public const string ChangeUnknown = "unknown";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<HmiLibraryUpgradeResult> AnalyzeAsync(ConfigDbContext db, int itemId, int? version, CancellationToken cancellationToken)
    {
        var loaded = await LoadTargetAsync(db, itemId, version, cancellationToken);
        if (loaded.Error is not null) return new(null, null, loaded.Error, loaded.Message);
        var item = loaded.Item!;
        var target = loaded.Target!;
        var versions = loaded.Versions;
        var latestPublished = versions.LastOrDefault();
        var itemView = new HmiLibraryUpgradeItem(
            item.Id, item.Key, item.Name, item.Kind, item.LatestVersion, item.PublishedVersion,
            latestPublished is not null && latestPublished.Checksum != HmiLibraryEndpoints.Checksum(item),
            target.Version, target.Source, target.Checksum);

        var screenRows = await db.ProcessScreens.AsNoTracking()
            .Select(x => new ScreenRow(x.Id, x.Name, x.PublishedName, x.PublishedRevision, x.DraftJson, x.PublishedJson))
            .ToListAsync(cancellationToken);
        var allItems = await db.HmiLibrary.AsNoTracking().ToListAsync(cancellationToken);
        var allVersions = await db.HmiLibraryVersions.AsNoTracking().ToListAsync(cancellationToken);
        var templates = allItems.Where(x => x.Kind == "template").OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        var templateLookup = BuildTemplateLookup(templates, allVersions);

        var layouts = await db.HmiLayouts.AsNoTracking().Where(x => x.PublishedJson != null)
            .Select(x => new { x.Id, Name = x.PublishedName ?? x.Name, x.PublishedJson })
            .ToListAsync(cancellationToken);
        var layoutUsers = new Dictionary<int, List<(int Id, string Name)>>();
        foreach (var layout in layouts)
        {
            var document = TryParseLayout(layout.PublishedJson);
            if (document is null) continue;
            foreach (var screenId in HmiLayoutDocument.ReferencedScreenIds(document).Distinct())
            {
                if (!layoutUsers.TryGetValue(screenId, out var list)) layoutUsers[screenId] = list = [];
                list.Add((layout.Id, layout.Name));
            }
        }
        var stations = await db.HmiWorkstations.AsNoTracking()
            .Select(x => new { x.Id, x.Name, x.LayoutId }).ToListAsync(cancellationToken);
        var stationUsers = stations.Where(x => x.LayoutId is not null).GroupBy(x => x.LayoutId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name).ToList());

        var issues = new List<string>();
        var screens = new List<HmiLibraryUpgradeScreen>();
        var symbolKey = $"user:{item.Key}";
        var targetSvgHash = item.Kind == "symbol" && target.Svg is not null ? Sha256(target.Svg) : null;
        var targetDocHash = item.Kind == "template" ? CanonicalDocHash(target.DocumentJson) : null;

        foreach (var row in screenRows)
        {
            var draft = TryParseScreen(row.DraftJson);
            var published = TryParseScreen(row.PublishedJson);
            var displayName = row.PublishedName ?? row.Name;
            var draftInstances = TemplateInstances(draft);
            var publishedInstances = published is not null && ScreenPublication.RequiresRepublish(published)
                ? TemplateInstances(published) : [];
            var layoutList = layoutUsers.GetValueOrDefault(row.Id) ?? [];
            var layoutNames = layoutList.Select(x => x.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var stationNames = layoutList.SelectMany(x => stationUsers.GetValueOrDefault(x.Id) ?? []).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

            if (item.Kind == "symbol")
            {
                var draftDirect = draft is not null && (draft.Nodes ?? []).Any(n => n?.Symbol == symbolKey);
                var publishedDirect = published is not null && (published.Nodes ?? []).Any(n => n?.Symbol == symbolKey);
                var draftVia = draftInstances.Where(x => DocReferencesSymbol(ResolveTemplateDoc(templateLookup, x.Key, x.Version), symbolKey))
                    .Select(x => x.Key).Distinct().ToList();
                var publishedVia = publishedInstances.Where(x => DocReferencesSymbol(ResolveTemplateDoc(templateLookup, x.Key, x.Version), symbolKey))
                    .Select(x => x.Key).Distinct().ToList();
                var viaTemplates = draftVia.Concat(publishedVia).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                var draftAffected = draftDirect || draftVia.Count > 0;
                var publishedAffected = publishedDirect || publishedVia.Count > 0;
                if (!draftAffected && !publishedAffected) continue;

                int? currentVersion = null;
                string change;
                string status;
                if (published is null)
                {
                    change = ChangeDraftOnly; status = StatusDraftOnly;
                }
                else if (ScreenPublication.RequiresRepublish(published))
                {
                    change = ChangeUnknown; status = StatusRequiresRepublish;
                    issues.Add($"画面「{displayName}」的发布版本尚未固化图库，需要重新发布");
                }
                else if (!publishedAffected)
                {
                    change = ChangeDraftOnly; status = StatusDraftOnly;
                }
                else
                {
                    string? frozenSvg = null;
                    published.SymbolAssets?.TryGetValue(symbolKey, out frozenSvg);
                    var frozenHash = string.IsNullOrWhiteSpace(frozenSvg) ? null : Sha256(frozenSvg);
                    if (frozenHash is null)
                    {
                        change = ChangeUnknown; status = StatusRequiresRepublish;
                        issues.Add($"画面「{displayName}」缺少符号 {symbolKey} 的固化快照");
                    }
                    else
                    {
                        currentVersion = MatchSymbolVersion(versions, item, frozenHash);
                        var unchanged = targetSvgHash is not null && frozenHash == targetSvgHash;
                        change = unchanged ? ChangeUnchanged : ChangeSvg;
                        status = unchanged ? StatusUpToDate : StatusUpgradeAvailable;
                    }
                }
                screens.Add(new HmiLibraryUpgradeScreen(
                    row.Id, displayName, row.PublishedRevision, published is not null,
                    draftAffected, publishedAffected, !draftDirect && !publishedDirect,
                    viaTemplates, currentVersion, target.Version, change, status,
                    layoutNames, stationNames));
            }
            else
            {
                var draftAffected = draftInstances.Any(x => x.Key == item.Key);
                var publishedAffected = false;
                var legacy = false;
                int? currentVersion = null;
                if (published is not null)
                {
                    if (!ScreenPublication.RequiresRepublish(published) && published.SourceVersions is { } sourceVersions
                        && sourceVersions.TryGetValue(item.Key, out var usedVersion) && usedVersion > 0)
                    {
                        publishedAffected = true;
                        currentVersion = usedVersion;
                    }
                    else if ((published.Nodes ?? []).Any(n => n?.Type == "template" && n.TemplateKey == item.Key))
                    {
                        publishedAffected = true;
                        legacy = true;
                        currentVersion = (published.Nodes ?? []).FirstOrDefault(n => n?.Type == "template" && n.TemplateKey == item.Key)?.TemplateVersion;
                    }
                }
                if (!draftAffected && !publishedAffected) continue;

                string change;
                string status;
                if (published is null)
                {
                    change = ChangeDraftOnly; status = StatusDraftOnly;
                }
                else if (legacy)
                {
                    change = ChangeUnknown; status = StatusRequiresRepublish;
                    issues.Add($"画面「{displayName}」的发布版本尚未固化图库，需要重新发布");
                }
                else if (!publishedAffected)
                {
                    change = ChangeDraftOnly; status = StatusDraftOnly;
                }
                else
                {
                    var snapshot = currentVersion is int used ? versions.FirstOrDefault(v => v.Version == used) : null;
                    if (snapshot is null)
                    {
                        change = ChangeUnknown; status = StatusRequiresRepublish;
                        issues.Add($"画面「{displayName}」引用的模板 {item.Key} v{currentVersion?.ToString() ?? "?"} 快照不存在");
                    }
                    else
                    {
                        var unchanged = CanonicalDocHash(snapshot.DocumentJson) == targetDocHash;
                        change = unchanged ? ChangeUnchanged : ChangeTemplate;
                        status = unchanged ? StatusUpToDate : StatusUpgradeAvailable;
                    }
                }
                screens.Add(new HmiLibraryUpgradeScreen(
                    row.Id, displayName, row.PublishedRevision, published is not null,
                    draftAffected, publishedAffected, false, [],
                    currentVersion, target.Version, change, status,
                    layoutNames, stationNames));
            }
        }

        var templateViews = new List<HmiLibraryUpgradeTemplate>();
        if (item.Kind == "symbol")
        {
            foreach (var template in templates)
            {
                var templateVersions = allVersions.Where(v => v.ItemId == template.Id).ToList();
                var references = DocReferencesSymbol(template.DocumentJson, symbolKey)
                    || templateVersions.Any(v => DocReferencesSymbol(v.DocumentJson, symbolKey));
                if (!references) continue;
                var users = new HashSet<string>();
                foreach (var row in screenRows)
                {
                    var draft = TryParseScreen(row.DraftJson);
                    var published = TryParseScreen(row.PublishedJson);
                    var usesTemplate = draft is not null && TemplateInstances(draft).Any(x => x.Key == template.Key)
                        || published?.SourceVersions?.ContainsKey(template.Key) == true
                        || published is not null && (published.Nodes ?? []).Any(n => n?.Type == "template" && n.TemplateKey == template.Key);
                    if (!usesTemplate) continue;
                    var screen = screens.FirstOrDefault(x => x.Id == row.Id);
                    if (screen is not null) users.Add(screen.Name);
                }
                templateViews.Add(new HmiLibraryUpgradeTemplate(
                    template.Key, template.Name, template.PublishedVersion is > 0 ? template.PublishedVersion : null, true,
                    users.OrderBy(x => x, StringComparer.Ordinal).ToList()));
            }
        }

        var orderedScreens = screens.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Id).ToList();
        var allLayouts = orderedScreens.SelectMany(x => x.Layouts).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var allStations = orderedScreens.SelectMany(x => x.Workstations).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var summary = new HmiLibraryUpgradeSummary(
            orderedScreens.Count,
            orderedScreens.Count(x => x.Status != StatusDraftOnly),
            orderedScreens.Count(x => x.Status == StatusDraftOnly),
            orderedScreens.Count(x => x.Status == StatusUpgradeAvailable),
            orderedScreens.Count(x => x.Status == StatusUpToDate),
            orderedScreens.Count(x => x.Status == StatusRequiresRepublish),
            templateViews.Count,
            allLayouts.Count,
            allStations.Count);
        var impact = new HmiLibraryUpgradeImpact(
            itemView, orderedScreens, templateViews, allLayouts, allStations, summary,
            issues.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList());
        return new HmiLibraryUpgradeResult(impact, target);
    }

    public static async Task<HmiLibraryUpgradePreviewResult> PreviewAsync(
        ConfigDbContext db, int itemId, int screenId, int? version, CancellationToken cancellationToken)
    {
        var loaded = await LoadTargetAsync(db, itemId, version, cancellationToken);
        if (loaded.Error is not null) return new(null, loaded.Error, loaded.Message);
        var item = loaded.Item!;
        var target = loaded.Target!;
        var screen = await db.ProcessScreens.AsNoTracking().SingleOrDefaultAsync(x => x.Id == screenId, cancellationToken);
        if (screen is null) return new(null, "screenNotFound", "画面不存在");
        var published = TryParseScreen(screen.PublishedJson);
        var draft = TryParseScreen(screen.DraftJson);
        var issues = new List<ScreenIssue>();
        ScreenDocument? document = null;
        var fromDraft = published is null;

        if (target.Kind == "symbol")
        {
            var symbolKey = $"user:{target.Key}";
            if (published is not null && !ScreenPublication.RequiresRepublish(published)
                && published.SymbolAssets is not null && published.SymbolAssets.ContainsKey(symbolKey))
            {
                // 已固化画面：只替换该符号的固化快照，等同重新发布后会固化的内容。
                if (string.IsNullOrWhiteSpace(target.Svg)) issues.Add(new("", $"图库符号 {target.Key} 没有可用的 SVG"));
                else
                {
                    published.SymbolAssets[symbolKey] = target.Svg;
                    issues.AddRange(ScreenPublication.ValidateAssets(published));
                    if (issues.Count == 0) document = published;
                }
                fromDraft = false;
            }
            else if (draft is not null)
            {
                var prepared = await ScreenPublication.PrepareAsync(db, draft, screenId, cancellationToken,
                    new ScreenLibraryOverride("symbol", target.Key, target.Version, target.Svg, null, null, 0, 0));
                issues.AddRange(prepared.Issues);
                document = prepared.Document;
                fromDraft = true;
            }
            else issues.Add(new("", "画面没有可预览的草稿或已发布内容"));
        }
        else
        {
            var draftUses = draft is not null && (draft.Nodes ?? []).Any(n => n?.Type == "template" && n.TemplateKey == target.Key);
            if (draftUses)
            {
                var prepared = await ScreenPublication.PrepareAsync(db, draft!, screenId, cancellationToken,
                    new ScreenLibraryOverride("template", target.Key, target.Version, null, target.DocumentJson, target.PlaceholdersJson, target.Width, target.Height));
                issues.AddRange(prepared.Issues);
                document = prepared.Document;
                fromDraft = true;
            }
            else if (published is not null)
            {
                document = published;
                fromDraft = false;
                issues.Add(new("", "草稿未引用该模板，已发布画面为固化内容；请先在草稿中引用模板后再发布"));
            }
            else issues.Add(new("", "画面没有可预览的草稿或已发布内容"));
        }

        var preview = new HmiLibraryUpgradePreview(
            item.Id, item.Key, item.Kind, target.Version,
            screen.Id, screen.PublishedName ?? screen.Name, screen.PublishedRevision, fromDraft,
            document, issues.Distinct().ToList());
        return new HmiLibraryUpgradePreviewResult(preview);
    }

    private sealed record LoadedTarget(
        HmiLibraryItem? Item, HmiLibraryUpgradeTargetContent? Target, List<HmiLibraryVersion> Versions,
        string? Error, string? Message);

    private static async Task<LoadedTarget> LoadTargetAsync(ConfigDbContext db, int itemId, int? version, CancellationToken cancellationToken)
    {
        var item = await db.HmiLibrary.AsNoTracking().SingleOrDefaultAsync(x => x.Id == itemId, cancellationToken);
        if (item is null) return new(null, null, [], "itemNotFound", "图库项不存在");
        var versions = await db.HmiLibraryVersions.AsNoTracking().Where(x => x.ItemId == itemId)
            .OrderBy(x => x.Version).ToListAsync(cancellationToken);
        if (version is int requested)
        {
            var snapshot = versions.FirstOrDefault(x => x.Version == requested);
            if (snapshot is null) return new(item, null, versions, "versionNotFound", $"图库版本 v{requested} 不存在");
            return new(item, new HmiLibraryUpgradeTargetContent(
                item.Key, snapshot.Name, snapshot.Kind, snapshot.Version, "version", snapshot.Checksum,
                snapshot.Svg, snapshot.DocumentJson, snapshot.PlaceholdersJson, snapshot.Width, snapshot.Height), versions, null, null);
        }
        var latestPublished = versions.LastOrDefault();
        var hasUnpublished = latestPublished is not null && latestPublished.Checksum != HmiLibraryEndpoints.Checksum(item);
        var targetVersion = hasUnpublished || latestPublished is null ? (latestPublished?.Version ?? 0) + 1 : latestPublished.Version;
        return new(item, new HmiLibraryUpgradeTargetContent(
            item.Key, item.Name, item.Kind, targetVersion, "draft", HmiLibraryEndpoints.Checksum(item),
            item.Svg, item.DocumentJson, item.PlaceholdersJson, item.Width, item.Height), versions, null, null);
    }

    private static int? MatchSymbolVersion(IReadOnlyList<HmiLibraryVersion> versions, HmiLibraryItem item, string frozenHash)
    {
        var matching = versions.Where(v => v.Kind == "symbol" && v.Svg is not null && Sha256(v.Svg) == frozenHash).ToList();
        if (matching.Count == 0) return null;
        return (matching.FirstOrDefault(v => v.Version == item.PublishedVersion) ?? matching[^1]).Version;
    }

    private sealed record ScreenRow(int Id, string Name, string? PublishedName, int? PublishedRevision, string? DraftJson, string? PublishedJson);
    private sealed record TemplateInstance(string Key, int? Version);

    private static List<TemplateInstance> TemplateInstances(ScreenDocument? document)
    {
        if (document?.Nodes is null) return [];
        return document.Nodes.Where(n => n?.Type == "template" && !string.IsNullOrEmpty(n.TemplateKey))
            .Select(n => new TemplateInstance(n.TemplateKey!, n.TemplateVersion)).ToList();
    }

    // 模板键 → (版本 → 文档)；以及键 → 当前发布（或最新）模板文档（未固定版本的模板实例按此展开）。
    private sealed record TemplateLookup(Dictionary<(string Key, int Version), string> ByVersion, Dictionary<string, string> Current);

    private static TemplateLookup BuildTemplateLookup(IReadOnlyList<HmiLibraryItem> templates, IReadOnlyList<HmiLibraryVersion> allVersions)
    {
        var byVersion = new Dictionary<(string, int), string>();
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var template in templates)
        {
            var versions = allVersions.Where(v => v.ItemId == template.Id).OrderBy(v => v.Version).ToList();
            foreach (var version in versions) byVersion[(template.Key, version.Version)] = version.DocumentJson ?? "{}";
            var published = versions.FirstOrDefault(v => v.Version == template.PublishedVersion) ?? versions.LastOrDefault();
            current[template.Key] = published?.DocumentJson ?? template.DocumentJson ?? "{}";
        }
        return new TemplateLookup(byVersion, current);
    }

    private static string? ResolveTemplateDoc(TemplateLookup lookup, string key, int? pinnedVersion)
    {
        if (pinnedVersion is > 0) return lookup.ByVersion.GetValueOrDefault((key, pinnedVersion.Value));
        return lookup.Current.GetValueOrDefault(key);
    }

    private static bool DocReferencesSymbol(string? documentJson, string symbol)
    {
        if (string.IsNullOrWhiteSpace(documentJson)) return false;
        var doc = TryParseScreen(documentJson);
        return doc is not null && (doc.Nodes ?? []).Any(n => n?.Symbol == symbol);
    }

    private static string CanonicalDocHash(string? documentJson)
    {
        if (string.IsNullOrWhiteSpace(documentJson)) return Sha256("");
        var document = TryParseScreen(documentJson);
        return document is null ? Sha256(documentJson) : Sha256(JsonSerializer.Serialize(document, Json));
    }

    private static HmiLayoutDocument? TryParseLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static ScreenDocument? TryParseScreen(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ScreenDocument>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}