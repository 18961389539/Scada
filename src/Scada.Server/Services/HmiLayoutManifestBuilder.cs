using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

// 布局发布前/发布时的依赖清单：布局文档、引用画面、画面固化的图元版本与绑定对象（测点/设备/区域）。
// Fingerprint 只覆盖依赖内容，不含生成时间，发布前预览与发布结果可直接比对。
public sealed record HmiLayoutManifest(
    int SchemaVersion,
    long GeneratedTs,
    string Fingerprint,
    HmiManifestLayout Layout,
    IReadOnlyList<HmiManifestScreen> Screens,
    IReadOnlyList<HmiManifestLibraryItem> Library,
    HmiManifestBoundObjects BoundObjects,
    IReadOnlyList<string> Issues,
    HmiManifestCounts Counts);

public sealed record HmiManifestLayout(int Id, string Name, int Revision, string DocumentChecksum, int MonitorCount);

public sealed record HmiManifestScreen(
    int Id,
    string Name,
    int? PublishedRevision,
    bool Published,
    string? Checksum,
    IReadOnlyList<HmiManifestScreenSymbol> Symbols,
    IReadOnlyList<HmiManifestScreenTemplate> Templates,
    IReadOnlyList<int> TagIds);

public sealed record HmiManifestScreenSymbol(
    string Key,
    string? Name,
    int? Version,
    string? FrozenChecksum,
    int? PublishedVersion,
    bool UpToDate);

public sealed record HmiManifestScreenTemplate(
    string Key,
    string? Name,
    int Version,
    string? Checksum,
    int? PublishedVersion,
    bool UpToDate);

public sealed record HmiManifestLibraryItem(
    string Kind,
    string Key,
    string? Name,
    int? Version,
    string? Checksum,
    IReadOnlyList<int> ScreenIds);

public sealed record HmiManifestBoundObjects(
    IReadOnlyList<HmiManifestTag> Tags,
    IReadOnlyList<HmiManifestDevice> Devices,
    IReadOnlyList<HmiManifestArea> Areas);

public sealed record HmiManifestTag(
    int Id,
    string? Name,
    int? DeviceId,
    string? DeviceName,
    int? AreaId,
    string? Kind,
    bool Writable,
    long Revision,
    string? Checksum,
    bool Exists);

public sealed record HmiManifestDevice(
    int Id,
    string? Name,
    string? Protocol,
    int? AreaId,
    long Revision,
    string? Checksum,
    bool Exists);

public sealed record HmiManifestArea(int Id, string? Name, long Revision, bool Exists);

public sealed record HmiManifestCounts(int Screens, int Symbols, int Templates, int Tags, int Devices, int Areas);

public static class HmiLayoutManifestBuilder
{
    public const int CurrentSchemaVersion = 1;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<HmiLayoutManifest> BuildAsync(
        ConfigDbContext db, int layoutId, string name, int revision, string documentJson, CancellationToken cancellationToken)
    {
        var issues = new List<string>();
        HmiLayoutDocument? document = null;
        try { document = JsonSerializer.Deserialize<HmiLayoutDocument>(documentJson, Json); }
        catch (JsonException ex) { issues.Add($"布局文档无法解析：{ex.Message}"); }

        var canonicalDocumentJson = document is null ? documentJson : JsonSerializer.Serialize(document, Json);
        var layoutInfo = new HmiManifestLayout(layoutId, name, revision, Sha256(canonicalDocumentJson), document?.Monitors?.Count ?? 0);

        var screenIds = document is null ? new List<int>() : HmiLayoutDocument.ReferencedScreenIds(document).Distinct().OrderBy(x => x).ToList();
        List<ManifestScreenRow> screenRows = [];
        if (screenIds.Count > 0)
            screenRows = await db.ProcessScreens.AsNoTracking().Where(x => screenIds.Contains(x.Id))
                .Select(x => new ManifestScreenRow(x.Id, x.Name, x.PublishedName, x.PublishedRevision, x.PublishedJson))
                .ToListAsync(cancellationToken);
        var screensById = screenRows.ToDictionary(x => x.Id);

        var libraryItems = await db.HmiLibrary.AsNoTracking().ToListAsync(cancellationToken);
        var libraryVersions = await db.HmiLibraryVersions.AsNoTracking().ToListAsync(cancellationToken);
        var versionsByItem = libraryVersions.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Version).ToList());
        var itemsByKey = libraryItems.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var screens = new List<HmiManifestScreen>();
        var referencedTagIds = new HashSet<int>();
        foreach (var screenId in screenIds)
        {
            if (!screensById.TryGetValue(screenId, out var row))
            {
                issues.Add($"引用的画面 #{screenId} 不存在");
                screens.Add(new HmiManifestScreen(screenId, $"#{screenId}", null, false, null, [], [], []));
                continue;
            }
            var displayName = row.PublishedName ?? row.Name;
            if (row.PublishedJson is null || row.PublishedRevision is null)
            {
                issues.Add($"引用的画面「{displayName}」尚未发布");
                screens.Add(new HmiManifestScreen(row.Id, displayName, null, false, null, [], [], []));
                continue;
            }
            var published = TryParseScreen(row.PublishedJson);
            if (published is null)
            {
                issues.Add($"引用的画面「{displayName}」发布内容无法解析");
                screens.Add(new HmiManifestScreen(row.Id, displayName, row.PublishedRevision, true, Sha256(row.PublishedJson), [], [], []));
                continue;
            }
            var screen = new HmiManifestScreen(
                row.Id, displayName, row.PublishedRevision, true, Sha256(row.PublishedJson),
                BuildScreenSymbols(published, displayName, itemsByKey, versionsByItem, issues),
                BuildScreenTemplates(published, displayName, itemsByKey, versionsByItem, issues),
                CollectTagIds(published));
            screens.Add(screen);
            foreach (var tagId in screen.TagIds) referencedTagIds.Add(tagId);
        }

        var library = BuildLibraryEntries(screens);
        var boundObjects = await BuildBoundObjectsAsync(db, document, referencedTagIds, issues, cancellationToken);

        var counts = new HmiManifestCounts(
            screens.Count,
            library.Count(x => x.Kind == "symbol"),
            library.Count(x => x.Kind == "template"),
            boundObjects.Tags.Count,
            boundObjects.Devices.Count,
            boundObjects.Areas.Count);
        var sortedIssues = issues.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var fingerprint = ComputeFingerprint(layoutInfo, screens, library, boundObjects, sortedIssues);
        return new HmiLayoutManifest(CurrentSchemaVersion, ScadaTime.NowMs(), fingerprint, layoutInfo, screens, library, boundObjects, sortedIssues, counts);
    }

    public static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private sealed record ManifestScreenRow(int Id, string Name, string? PublishedName, int? PublishedRevision, string? PublishedJson);

    private static string ComputeFingerprint(
        HmiManifestLayout layout,
        IReadOnlyList<HmiManifestScreen> screens,
        IReadOnlyList<HmiManifestLibraryItem> library,
        HmiManifestBoundObjects boundObjects,
        IReadOnlyList<string> issues)
    {
        var core = new
        {
            schemaVersion = CurrentSchemaVersion,
            layout,
            screens,
            library,
            boundObjects,
            issues
        };
        return Sha256(JsonSerializer.Serialize(core, Json));
    }

    private static IReadOnlyList<HmiManifestScreenSymbol> BuildScreenSymbols(
        ScreenDocument published,
        string screenName,
        IReadOnlyDictionary<string, HmiLibraryItem> itemsByKey,
        IReadOnlyDictionary<int, List<HmiLibraryVersion>> versionsByItem,
        List<string> issues)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (published.SymbolAssets is not null)
            foreach (var key in published.SymbolAssets.Keys)
                if (key.StartsWith("user:", StringComparison.Ordinal)) keys.Add(key);
        foreach (var node in published.Nodes ?? [])
            if (node?.Symbol is { Length: > 5 } symbol && symbol.StartsWith("user:", StringComparison.Ordinal)) keys.Add(symbol);
        var result = new List<HmiManifestScreenSymbol>();
        foreach (var key in keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            var shortKey = key[5..];
            string? svg = null;
            published.SymbolAssets?.TryGetValue(key, out svg);
            if (string.IsNullOrWhiteSpace(svg)) issues.Add($"画面「{screenName}」缺少符号快照 {key}");
            var frozenChecksum = string.IsNullOrWhiteSpace(svg) ? null : Sha256(svg);
            itemsByKey.TryGetValue(shortKey, out var item);
            if (item is not null && item.Kind != "symbol") item = null;
            if (item is null && frozenChecksum is not null) issues.Add($"画面「{screenName}」使用的图库符号 {shortKey} 已不存在");
            int? version = null;
            if (item is not null && frozenChecksum is not null && versionsByItem.TryGetValue(item.Id, out var versions))
            {
                var matching = versions.Where(v => v.Kind == "symbol" && v.Svg is not null && Sha256(v.Svg) == frozenChecksum).ToList();
                version = (matching.FirstOrDefault(v => v.Version == item.PublishedVersion) ?? matching.LastOrDefault())?.Version;
            }
            var upToDate = item is not null && item.Svg is not null && frozenChecksum is not null && Sha256(item.Svg) == frozenChecksum;
            result.Add(new HmiManifestScreenSymbol(
                shortKey,
                item?.Name,
                version,
                frozenChecksum,
                item?.PublishedVersion is > 0 ? item.PublishedVersion : null,
                upToDate));
        }
        return result;
    }

    private static IReadOnlyList<HmiManifestScreenTemplate> BuildScreenTemplates(
        ScreenDocument published,
        string screenName,
        IReadOnlyDictionary<string, HmiLibraryItem> itemsByKey,
        IReadOnlyDictionary<int, List<HmiLibraryVersion>> versionsByItem,
        List<string> issues)
    {
        var result = new List<HmiManifestScreenTemplate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (published.SourceVersions is not null)
        {
            foreach (var (key, version) in published.SourceVersions.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                seen.Add(key);
                itemsByKey.TryGetValue(key, out var item);
                if (item is not null && item.Kind != "template") item = null;
                HmiLibraryVersion? snapshot = null;
                if (item is not null && versionsByItem.TryGetValue(item.Id, out var versions))
                    snapshot = versions.FirstOrDefault(v => v.Version == version);
                if (snapshot is null) issues.Add($"画面「{screenName}」引用的模板 {key} v{version} 不存在");
                int? publishedVersion = item?.PublishedVersion is > 0 ? item.PublishedVersion : null;
                result.Add(new HmiManifestScreenTemplate(
                    key,
                    snapshot?.Name ?? item?.Name,
                    version,
                    snapshot?.Checksum,
                    publishedVersion,
                    item is not null && version > 0 && item.PublishedVersion == version));
            }
        }
        // 未固化图库的旧发布画面仍保留模板实例节点，需要重新发布。
        foreach (var group in (published.Nodes ?? []).Where(n => n?.Type == "template" && !string.IsNullOrEmpty(n.TemplateKey))
                     .GroupBy(n => n!.TemplateKey!, StringComparer.Ordinal))
        {
            if (!seen.Add(group.Key)) continue;
            itemsByKey.TryGetValue(group.Key, out var item);
            if (item is not null && item.Kind != "template") item = null;
            var version = group.First()?.TemplateVersion ?? 0;
            issues.Add($"画面「{screenName}」引用的模板 {group.Key} 尚未固化，需重新发布画面");
            result.Add(new HmiManifestScreenTemplate(
                group.Key,
                item?.Name,
                version,
                null,
                item?.PublishedVersion is > 0 ? item.PublishedVersion : null,
                false));
        }
        return result;
    }

    private static IReadOnlyList<int> CollectTagIds(ScreenDocument document)
    {
        var ids = new SortedSet<int>();
        void Add(int? id) { if (id is > 0) ids.Add(id.Value); }
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null) continue;
            Add(node.TagId);
            Add(node.AlarmTagId);
            Add(node.Animation?.TagId);
            if (node.Action?.Type == "command") Add(node.Action.TagId);
            if (node.Tags is not null) foreach (var id in node.Tags) Add(id);
            if (node.Bindings is not null) foreach (var binding in node.Bindings) Add(binding?.TagId);
            if (node.Commands is not null) foreach (var command in node.Commands) Add(command?.TagId);
        }
        return ids.ToList();
    }

    private static IReadOnlyList<HmiManifestLibraryItem> BuildLibraryEntries(IReadOnlyList<HmiManifestScreen> screens)
    {
        var entries = new Dictionary<(string Kind, string Key, int? Version, string? Checksum), (string? Name, SortedSet<int> ScreenIds)>();
        void Add(string kind, string key, string? name, int? version, string? checksum, int screenId)
        {
            var id = (kind, key, version, checksum);
            if (!entries.TryGetValue(id, out var existing))
                entries[id] = (name, new SortedSet<int> { screenId });
            else
            {
                existing.ScreenIds.Add(screenId);
                entries[id] = (existing.Name ?? name, existing.ScreenIds);
            }
        }
        foreach (var screen in screens)
        {
            foreach (var symbol in screen.Symbols)
                Add("symbol", symbol.Key, symbol.Name, symbol.Version, symbol.FrozenChecksum, screen.Id);
            foreach (var template in screen.Templates)
                Add("template", template.Key, template.Name, template.Version, template.Checksum, screen.Id);
        }
        return entries
            .OrderBy(x => x.Key.Kind, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Key, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Version ?? 0)
            .Select(x => new HmiManifestLibraryItem(
                x.Key.Kind, x.Key.Key, x.Value.Name, x.Key.Version, x.Key.Checksum, x.Value.ScreenIds.ToList()))
            .ToList();
    }

    private static async Task<HmiManifestBoundObjects> BuildBoundObjectsAsync(
        ConfigDbContext db,
        HmiLayoutDocument? layout,
        IReadOnlySet<int> referencedTagIds,
        List<string> issues,
        CancellationToken cancellationToken)
    {
        var tagIds = referencedTagIds.OrderBy(x => x).ToList();
        List<Tag> tags = [];
        if (tagIds.Count > 0)
            tags = await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToListAsync(cancellationToken);
        var tagsById = tags.ToDictionary(x => x.Id);

        var deviceIds = new SortedSet<int>();
        foreach (var tag in tags) if (tag.DeviceId is int id) deviceIds.Add(id);
        var areaIds = new SortedSet<int>();
        foreach (var tag in tags) if (tag.AreaId is > 0) areaIds.Add(tag.AreaId.Value);
        if (layout?.Monitors is not null)
        {
            foreach (var region in layout.Monitors.SelectMany(m => m.Regions ?? []))
            {
                if (region.AlarmDeviceId is > 0) deviceIds.Add(region.AlarmDeviceId.Value);
                if (region.AlarmAreaId is > 0) areaIds.Add(region.AlarmAreaId.Value);
            }
        }
        List<Device> devices = [];
        if (deviceIds.Count > 0)
            devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToListAsync(cancellationToken);
        var devicesById = devices.ToDictionary(x => x.Id);
        foreach (var device in devices) if (device.AreaId > 0) areaIds.Add(device.AreaId);
        List<Area> areas = [];
        if (areaIds.Count > 0)
            areas = await db.Areas.AsNoTracking().Where(x => areaIds.Contains(x.Id)).ToListAsync(cancellationToken);
        var areasById = areas.ToDictionary(x => x.Id);

        var tagViews = new List<HmiManifestTag>();
        foreach (var id in tagIds)
        {
            if (!tagsById.TryGetValue(id, out var tag))
            {
                issues.Add($"画面绑定的测点 #{id} 不存在");
                tagViews.Add(new HmiManifestTag(id, null, null, null, null, null, false, 0, null, false));
                continue;
            }
            devicesById.TryGetValue(tag.DeviceId ?? 0, out var device);
            tagViews.Add(new HmiManifestTag(
                tag.Id,
                tag.Name,
                tag.DeviceId,
                device?.Name,
                tag.AreaId,
                tag.Kind.ToString(),
                tag.Writable,
                tag.CalculationRevision,
                TagChecksum(tag),
                true));
        }

        var deviceViews = new List<HmiManifestDevice>();
        foreach (var id in deviceIds)
        {
            if (!devicesById.TryGetValue(id, out var device))
            {
                issues.Add($"布局/画面绑定的设备 #{id} 不存在");
                deviceViews.Add(new HmiManifestDevice(id, null, null, null, 0, null, false));
                continue;
            }
            deviceViews.Add(new HmiManifestDevice(
                device.Id,
                device.Name,
                device.Protocol.ToString(),
                device.AreaId,
                device.Revision,
                DeviceChecksum(device),
                true));
        }

        var areaViews = new List<HmiManifestArea>();
        foreach (var id in areaIds)
        {
            if (!areasById.TryGetValue(id, out var area))
            {
                issues.Add($"引用的区域 #{id} 不存在");
                areaViews.Add(new HmiManifestArea(id, null, 0, false));
                continue;
            }
            areaViews.Add(new HmiManifestArea(area.Id, area.Name, area.Revision, true));
        }
        return new HmiManifestBoundObjects(tagViews, deviceViews, areaViews);
    }

    private static string TagChecksum(Tag tag)
    {
        var payload = string.Join('\u001f',
            tag.Id, tag.Name, tag.DeviceId, tag.AreaId, tag.Kind, tag.Area, tag.Address, tag.DbNumber, tag.BitOffset,
            tag.NodeId, tag.DataType, tag.TextLength, tag.Scale, tag.Offset, tag.Unit, tag.Writable, tag.Expression,
            tag.CalculationRevision, tag.CalculationEnabled, tag.CalculationIntervalMs, tag.InputMaxAgeMs,
            tag.ArchiveMode, tag.Deadband, tag.ArchivePeriodSec, tag.MinValue, tag.MaxValue, tag.ScanRateMs);
        return Sha256(payload);
    }

    private static string DeviceChecksum(Device device)
    {
        var payload = string.Join('\u001f',
            device.Id, device.Name, device.Protocol, device.Host, device.Port, device.StationNumber,
            device.PollIntervalMs, device.TimeoutMs, device.Enabled, device.GatewayId, device.ChannelId,
            device.AreaId, device.Revision, device.ProtocolOptions, device.SimulationEnabled);
        return Sha256(payload);
    }

    private static ScreenDocument? TryParseScreen(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ScreenDocument>(json, Json); }
        catch (JsonException) { return null; }
    }
}