using System.Text.Json;

namespace Scada.Core.Kiosk;

public static class KioskPlaylistRules
{
    public const int MinIntervalSeconds = 2;
    public const int MaxIntervalSeconds = 600;
    public const int DefaultIntervalSeconds = 20;
    public const int MaxScreens = 50;

    public static int ClampInterval(int seconds) =>
        Math.Clamp(seconds <= 0 ? DefaultIntervalSeconds : seconds, MinIntervalSeconds, MaxIntervalSeconds);

    public static bool TryParseScreenIds(string? json, out List<int> ids, out string? error)
    {
        ids = [];
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "请至少选择一个已发布画面";
            return false;
        }
        try
        {
            var raw = JsonSerializer.Deserialize<int[]>(json);
            if (raw is null)
            {
                error = "画面顺序无效";
                return false;
            }
            var seen = new HashSet<int>();
            foreach (var id in raw)
            {
                if (id <= 0)
                {
                    error = "画面编号无效";
                    return false;
                }
                if (!seen.Add(id)) continue;
                ids.Add(id);
            }
        }
        catch (JsonException)
        {
            error = "画面顺序无效";
            return false;
        }
        if (ids.Count == 0)
        {
            error = "请至少选择一个已发布画面";
            return false;
        }
        if (ids.Count > MaxScreens)
        {
            error = $"播放列表最多包含 {MaxScreens} 个画面";
            return false;
        }
        return true;
    }

    public static string SerializeScreenIds(IEnumerable<int> ids)
    {
        var unique = new List<int>();
        var seen = new HashSet<int>();
        foreach (var id in ids)
        {
            if (id <= 0 || !seen.Add(id)) continue;
            unique.Add(id);
        }
        return JsonSerializer.Serialize(unique);
    }

    // 高优先级报警暂停轮播可按配置选择级别；默认与旧行为一致：严重 + 警告。
    public static readonly string[] SupportedPauseLevels = ["Critical", "Warning"];
    public static readonly string[] DwellTriggers = ["initial", "carousel", "jump", "alarm-focus", "resume", "restored"];
    public static readonly string[] DwellEndReasons = ["rotated", "jump", "alarm-focus", "left", "offline", "stopped"];
    public const int MaxDwellEntriesPerReport = 200;

    public static bool TryNormalizePauseLevels(IEnumerable<string>? levels, bool pauseOnAlarm, out List<string> normalized, out string? error)
    {
        normalized = [];
        error = null;
        if (!pauseOnAlarm) return true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in levels ?? [])
        {
            var level = (raw ?? "").Trim();
            if (level.Length == 0) continue;
            var canonical = SupportedPauseLevels.FirstOrDefault(x => string.Equals(x, level, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                error = "报警暂停级别仅支持 Critical 或 Warning";
                return false;
            }
            seen.Add(canonical);
        }
        foreach (var level in SupportedPauseLevels)
            if (seen.Contains(level)) normalized.Add(level);
        // 启用了按报警暂停但没有指定级别时，保持历史默认（严重 + 警告）。
        if (normalized.Count == 0) normalized.AddRange(SupportedPauseLevels);
        return true;
    }

    public static List<string> ParsePauseLevels(string? json, bool pauseOnAlarm)
    {
        if (!pauseOnAlarm) return [];
        if (string.IsNullOrWhiteSpace(json)) return [.. SupportedPauseLevels];
        try
        {
            var raw = JsonSerializer.Deserialize<string[]>(json);
            if (TryNormalizePauseLevels(raw, true, out var normalized, out _)) return normalized;
        }
        catch (JsonException) { }
        return [.. SupportedPauseLevels];
    }

    public static string SerializePauseLevels(IEnumerable<string> levels) => JsonSerializer.Serialize(levels.ToArray());

    public static string NormalizeDwellTrigger(string? value) =>
        DwellTriggers.FirstOrDefault(x => string.Equals(x, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "carousel";

    public static string NormalizeDwellEndReason(string? value) =>
        DwellEndReasons.FirstOrDefault(x => string.Equals(x, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "rotated";
}
