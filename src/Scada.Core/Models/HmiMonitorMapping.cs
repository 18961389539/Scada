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
    }
}
