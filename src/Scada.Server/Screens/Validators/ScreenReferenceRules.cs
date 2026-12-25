using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Server.Screens.Dtos;

namespace Scada.Server.Screens.Validators;

public static class ScreenReferenceRules
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool PublishedReferences(string json, int screenId, out bool unreadable)
    {
        unreadable = !ScreenDocumentCodec.TryParse(json, false, out var document, out _, out _);
        if (unreadable) return false;
        return document?.Nodes?.Any(node => node?.Action?.Type is "navigate" or "popup" && node.Action.ScreenId == screenId) == true;
    }

    // 已发布画面里 navigate/popup 指向的目标画面（去重）；解析失败标记为不可读，由调用方决定如何提示。
    public static List<int> PublishedTargets(string json, out bool unreadable)
    {
        unreadable = !ScreenDocumentCodec.TryParse(json, false, out var document, out _, out _);
        if (unreadable || document?.Nodes is null) return [];
        var targets = new List<int>();
        foreach (var node in document.Nodes)
            if (node?.Action?.Type is "navigate" or "popup" && node.Action.ScreenId is int target && target > 0 && !targets.Contains(target))
                targets.Add(target);
        return targets;
    }

    public static int[] ScreenRefs(string? json)
    {
        if (json is null) return [];
        HmiLayoutDocument? layout;
        try { layout = JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json); }
        catch (JsonException) { return []; }
        return layout?.Monitors.SelectMany(m => m.Regions)
            .Where(r => r.Kind == "screen" && r.ScreenId is > 0).Select(r => r.ScreenId!.Value).ToArray() ?? [];
    }

    public static void AddRefNames(Dictionary<int, List<string>> map, int screenId, IEnumerable<string> names)
    {
        if (!map.TryGetValue(screenId, out var list)) map[screenId] = list = new List<string>();
        foreach (var name in names)
            if (!string.IsNullOrWhiteSpace(name) && !list.Contains(name)) list.Add(name);
    }

    public static string[] RefNames(Dictionary<int, List<string>> map, int screenId) =>
        map.TryGetValue(screenId, out var names) ? names.Take(5).ToArray() : [];

    public static int RefCount(Dictionary<int, List<string>> map, int screenId) =>
        map.TryGetValue(screenId, out var names) ? names.Count : 0;

    public static string? ShortThumbnailText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= 40 ? text : text[..40];

    public static ScreenThumbnail BuildThumbnail(ScreenDocument document)
    {
        var source = (document.Nodes ?? []).Where(node => node is not null && node.Hidden != true).ToList();
        var nodes = source.Take(400).Select(node => new ScreenThumbnailNode(
            node.Id ?? "", node.Type ?? "", node.X, node.Y, node.Width, node.Height, node.Rotation,
            node.Color ?? "#7394b8",
            // 图片 data URI 可能接近 700 KB，缩略图只画占位框，不回传整段内容。
            node.Type == "image" ? null : ShortThumbnailText(node.Text),
            node.Type == "polyline" ? node.Points : null)).ToList();
        return new ScreenThumbnail(document.Width, document.Height, document.Background ?? "#101b2d", source.Count > 400, nodes);
    }
}
