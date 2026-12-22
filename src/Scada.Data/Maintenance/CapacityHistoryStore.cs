using System.Text;
using System.Text.Json;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Data.Maintenance;

/// <summary>
/// 容量采样历史（JSONL，位于配置库同目录，避免被历史目录容量扫描计入）。
/// 追加写入为主；超过上限时按"14 天内全量、更早按小时抽稀"压缩并原子重写，损坏行跳过不影响启动。
/// </summary>
public sealed class CapacityHistoryStore
{
    public const string FileName = "capacity-history.jsonl";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly int _retentionDays;
    private readonly int _maxSamples;
    private List<CapacitySample>? _cache;

    public CapacityHistoryStore(string path, int retentionDays = 45, int maxSamples = 16_000)
    {
        _path = Path.GetFullPath(path);
        _retentionDays = Math.Clamp(retentionDays, 2, 3650);
        _maxSamples = Math.Max(200, maxSamples);
    }

    public string FilePath => _path;

    public static string ResolvePath(ScadaSettings settings)
    {
        var configPath = settings.ConfigDbPath;
        string dir;
        if (string.IsNullOrWhiteSpace(configPath) || configPath == ":memory:")
        {
            var history = Path.GetFullPath(string.IsNullOrWhiteSpace(settings.HistoryRoot) ? "data/history" : settings.HistoryRoot);
            dir = Path.GetDirectoryName(history) ?? history;
        }
        else
        {
            dir = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? "data";
        }
        return Path.Combine(dir, FileName);
    }

    public static CapacityHistoryStore ForSettings(ScadaSettings settings) =>
        new(ResolvePath(settings), settings.CapacityHistoryRetentionDays);

    public IReadOnlyList<CapacitySample> Load()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _cache!.ToArray();
        }
    }

    public void Append(CapacitySample sample)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var cache = _cache!;
            if (cache.Count > 0 && cache[^1].Ts == sample.Ts) cache[^1] = sample;
            else if (cache.Count == 0 || cache[^1].Ts < sample.Ts) cache.Add(sample);
            else
            {
                cache.Add(sample);
                cache.Sort((a, b) => a.Ts.CompareTo(b.Ts));
            }

            var cutoff = sample.Ts - _retentionDays * 86_400_000L;
            var compacted = Compact(cache, cutoff, sample.Ts);
            var needsRewrite = compacted.Count != cache.Count || cache.Count >= _maxSamples;
            _cache = compacted;

            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (needsRewrite)
                {
                    WriteAll(compacted);
                }
                else
                {
                    var line = JsonSerializer.Serialize(sample, Json) + "\n";
                    File.AppendAllText(_path, line, Encoding.UTF8);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 采样写入失败不应打断主循环；内存缓存仍保留，下个周期继续尝试。
            }
        }
    }

    private void EnsureLoaded()
    {
        if (_cache is not null) return;
        var list = new List<CapacitySample>();
        try
        {
            if (File.Exists(_path))
            {
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var sample = JsonSerializer.Deserialize<CapacitySample>(line, Json);
                        if (sample is { Ts: > 0 }) list.Add(sample);
                    }
                    catch (JsonException) { /* 跳过损坏行 */ }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        list.Sort((a, b) => a.Ts.CompareTo(b.Ts));
        var deduped = new List<CapacitySample>(list.Count);
        foreach (var sample in list)
        {
            if (deduped.Count > 0 && deduped[^1].Ts == sample.Ts) deduped[^1] = sample;
            else deduped.Add(sample);
        }
        _cache = deduped;
    }

    private List<CapacitySample> Compact(List<CapacitySample> samples, long cutoffTs, long nowTs)
    {
        var result = new List<CapacitySample>(Math.Min(samples.Count, _maxSamples));
        var denseFrom = nowTs - 14 * 86_400_000L;
        HashSet<long>? seenHour = null;
        foreach (var sample in samples)
        {
            if (sample.Ts < cutoffTs) continue;
            if (sample.Ts >= denseFrom)
            {
                result.Add(sample);
                continue;
            }
            seenHour ??= new HashSet<long>();
            var bucket = sample.Ts / 3_600_000L;
            if (!seenHour.Add(bucket)) continue;
            result.Add(sample);
        }
        if (result.Count <= _maxSamples) return result;
        // 极端高频采样仍超上限：保留最近 _maxSamples 个完整点（预测只用 7 天，保留窗口足够）。
        return result.GetRange(result.Count - _maxSamples, _maxSamples);
    }

    private void WriteAll(IReadOnlyList<CapacitySample> samples)
    {
        var temp = _path + ".tmp";
        using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
        {
            foreach (var sample in samples)
                writer.WriteLine(JsonSerializer.Serialize(sample, Json));
        }
        File.Move(temp, _path, overwrite: true);
    }
}