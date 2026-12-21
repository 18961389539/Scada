using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Entities;

namespace Scada.Core.Models;

public sealed class HmiMonitorMapping
{
    public int LogicalIndex { get; set; }
    public string? DeviceName { get; set; }
    public string? Label { get; set; }
}

public sealed class HmiReportedDisplay
{
    public string DeviceName { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Primary { get; set; }
}

// 控制台心跳随附的运行态上报：实际加载的布局/画面版本、已加载的显示器数量与最近一次加载错误。
public sealed class HmiWorkstationHeartbeatRequest
{
    public int? LayoutId { get; set; }
    public int? LoadedLayoutRevision { get; set; }
    public int? LoadedMonitorCount { get; set; }
    public Dictionary<int, int>? LoadedScreenRevisions { get; set; }
    public List<HmiReportedDisplay>? Displays { get; set; }
    public string? LoadError { get; set; }
}

public static class HmiWorkstationVersion
{
    public const string Unknown = "unknown";
    public const string InSync = "inSync";
    public const string NotRestarted = "notRestarted";
    public const string DownloadFailed = "downloadFailed";
    public const string TopologyChanged = "topologyChanged";

    // 区分：上报了加载错误（下载失败）、显示器拓扑与期望不一致、实际加载版本落后于期望（尚未重启/应用）、一致。
    public static string Assess(
        int? assignedLayoutId,
        int? expectedLayoutRevision,
        int? loadedLayoutId,
        int? loadedLayoutRevision,
        bool runtimeReported,
        string? loadError,
        int expectedMonitorCount,
        int? loadedMonitorCount,
        IReadOnlyDictionary<int, int>? expectedScreenRevisions,
        IReadOnlyDictionary<int, int>? loadedScreenRevisions,
        IReadOnlyList<HmiReportedDisplay>? reportedDisplays,
        IReadOnlyList<HmiMonitorMapping>? monitorMap)
    {
        if (assignedLayoutId is null || expectedLayoutRevision is null) return Unknown;
        if (!runtimeReported) return Unknown;
        if (!string.IsNullOrWhiteSpace(loadError)) return DownloadFailed;
        if (IsTopologyChanged(expectedMonitorCount, loadedMonitorCount, reportedDisplays, monitorMap)) return TopologyChanged;

        if (loadedLayoutId is int loadedId && loadedId != assignedLayoutId.Value) return NotRestarted;
        if (loadedLayoutRevision != expectedLayoutRevision) return NotRestarted;
        if (expectedScreenRevisions is { Count: > 0 } expected)
        {
            var loaded = loadedScreenRevisions ?? new Dictionary<int, int>();
            foreach (var (screenId, revision) in expected)
                if (!loaded.TryGetValue(screenId, out var loadedRevision) || loadedRevision != revision) return NotRestarted;
        }
        return InSync;
    }

    private static bool IsTopologyChanged(
        int expectedMonitorCount,
        int? loadedMonitorCount,
        IReadOnlyList<HmiReportedDisplay>? reportedDisplays,
        IReadOnlyList<HmiMonitorMapping>? monitorMap)
    {
        var displays = reportedDisplays ?? [];
        if (displays.Count == 0) return false;
        if (expectedMonitorCount > displays.Count) return true;
        if (loadedMonitorCount is int loaded && loaded > displays.Count) return true;
        if (monitorMap is not { Count: > 0 }) return false;
        var names = displays.Select(x => x.DeviceName?.Trim()).Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in monitorMap)
        {
            if (mapping.LogicalIndex < 0 || mapping.LogicalIndex >= expectedMonitorCount) continue;
            if (string.IsNullOrWhiteSpace(mapping.DeviceName)) continue;
            if (!names.Contains(mapping.DeviceName.Trim())) return true;
        }
        return false;
    }
}

public static class HmiWorkstationPresence
{
    public const int OnlineWindowMs = 45_000;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool IsOnline(long lastSeenTs, long now) =>
        lastSeenTs > 0 && now - lastSeenTs <= OnlineWindowMs;

    public static IReadOnlyList<HmiMonitorMapping> ParseMap(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var items = JsonSerializer.Deserialize<List<HmiMonitorMapping>>(json, Json);
            if (items is null) return [];
            return items
                .Where(x => x.LogicalIndex >= 0)
                .GroupBy(x => x.LogicalIndex)
                .Select(g => g.Last())
                .OrderBy(x => x.LogicalIndex)
                .Take(8)
                .ToList();
        }
        catch (JsonException) { return []; }
    }

    public static string? SerializeMap(IEnumerable<HmiMonitorMapping>? items)
    {
        var list = (items ?? []).Where(x => x.LogicalIndex >= 0).OrderBy(x => x.LogicalIndex).Take(8).ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, Json);
    }

    public static string[]? DeviceNames(IReadOnlyList<HmiMonitorMapping> map, int count)
    {
        if (count < 1) return null;
        var names = new string[count];
        foreach (var item in map)
        {
            if (item.LogicalIndex >= 0 && item.LogicalIndex < count && !string.IsNullOrWhiteSpace(item.DeviceName))
                names[item.LogicalIndex] = item.DeviceName.Trim();
        }
        return names.Any(x => !string.IsNullOrWhiteSpace(x)) ? names : null;
    }

    public static void Stamp(HmiWorkstation row, string? layoutName = null, long? now = null)
    {
        var ts = now ?? ScadaTime.NowMs();
        row.Online = IsOnline(row.LastSeenTs, ts);
        row.LayoutName = layoutName;
        row.MonitorMap = ParseMap(row.MonitorMapJson);
        row.ReportedDisplays = ParseDisplays(row.DisplaysJson);
    }

    public static IReadOnlyList<HmiReportedDisplay> ParseDisplays(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var items = JsonSerializer.Deserialize<List<HmiReportedDisplay>>(json, Json);
            if (items is null) return [];
            return NormalizeDisplays(items);
        }
        catch (JsonException) { return []; }
    }

    public static string? SerializeScreenRevisions(IReadOnlyDictionary<int, int>? revisions)
    {
        if (revisions is null || revisions.Count == 0) return null;
        var map = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, value) in revisions)
            if (key > 0 && value > 0) map[key.ToString(System.Globalization.CultureInfo.InvariantCulture)] = value;
        return map.Count == 0 ? null : JsonSerializer.Serialize(map, Json);
    }

    public static IReadOnlyDictionary<int, int> ParseScreenRevisions(string? json)
    {
        var result = new Dictionary<int, int>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, int>>(json, Json);
            if (raw is null) return result;
            foreach (var (key, value) in raw)
                if (int.TryParse(key, out var id) && id > 0 && value > 0) result[id] = value;
        }
        catch (JsonException) { /* 忽略损坏的上报内容 */ }
        return result;
    }

    public static string? SerializeDisplays(IEnumerable<HmiReportedDisplay>? items)
    {
        var list = NormalizeDisplays(items ?? []);
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, Json);
    }

    private static IReadOnlyList<HmiReportedDisplay> NormalizeDisplays(IEnumerable<HmiReportedDisplay> items) =>
        items
            .Where(x => !string.IsNullOrWhiteSpace(x.DeviceName))
            .Select(x => new HmiReportedDisplay
            {
                DeviceName = x.DeviceName.Trim(),
                X = x.X,
                Y = x.Y,
                Width = x.Width,
                Height = x.Height,
                Primary = x.Primary
            })
            .GroupBy(x => x.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .Take(8)
            .ToList();
}
