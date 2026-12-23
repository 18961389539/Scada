using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Engine.LineTakt;

/// <summary>历史文件加载结果；NeedsCompaction 表示文件存在损坏行、重复行或超出保留上限，需要重写为干净副本。</summary>
public sealed record LineTaktHistoryLoadResult(
    IReadOnlyList<StationCycleSample> Samples,
    int ValidLines,
    int CorruptedLines,
    int DuplicateLines,
    bool Truncated,
    bool NeedsCompaction);

/// <summary>
/// 节拍样本历史文件（JSONL，一行一条样本）。仅追加写并定期原子压缩（临时文件 + 覆盖移动），
/// 不新增 EF 实体/迁移；进程崩溃留下的半行在下次加载时被识别并跳过，不阻断其余历史恢复。
/// </summary>
public sealed class LineTaktHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly string _path;

    public LineTaktHistoryStore(string path)
    {
        _path = Path.GetFullPath(path);
    }

    public string HistoryPath => _path;

    /// <summary>
    /// 读取全部历史：按文件顺序重放，同一 (StationId, Ts) 后写覆盖先写；每个工站只保留按 Ts 最新的 maxSamplesPerStation 条。
    /// 空行跳过；无法解析或字段非法的行计入 CorruptedLines。
    /// </summary>
    public LineTaktHistoryLoadResult Load(int maxSamplesPerStation)
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
                return new LineTaktHistoryLoadResult([], 0, 0, 0, false, false);

            var validLines = 0;
            var corruptedLines = 0;
            var duplicateLines = 0;
            var byStation = new Dictionary<string, Dictionary<long, StationCycleSample>>(StringComparer.Ordinal);

            foreach (var line in ReadLinesShared(_path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                StoredSample? dto;
                try
                {
                    dto = JsonSerializer.Deserialize<StoredSample>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    corruptedLines++;
                    continue;
                }
                if (dto is null || string.IsNullOrWhiteSpace(dto.StationId) || !double.IsFinite(dto.CycleMs))
                {
                    corruptedLines++;
                    continue;
                }

                validLines++;
                var sample = dto.ToSample();
                if (!byStation.TryGetValue(sample.StationId, out var byTs))
                    byStation[sample.StationId] = byTs = new Dictionary<long, StationCycleSample>();
                if (byTs.ContainsKey(sample.Ts)) duplicateLines++;
                byTs[sample.Ts] = sample;
            }

            var max = Math.Max(1, maxSamplesPerStation);
            var truncated = false;
            var result = new List<StationCycleSample>(validLines);
            foreach (var byTs in byStation.Values)
            {
                var ordered = byTs.Values.OrderBy(s => s.Ts).ToArray();
                if (ordered.Length > max)
                {
                    truncated = true;
                    ordered = ordered[^max..];
                }
                result.AddRange(ordered);
            }

            var needsCompaction = corruptedLines > 0 || duplicateLines > 0 || truncated || validLines != result.Count;
            return new LineTaktHistoryLoadResult(result, validLines, corruptedLines, duplicateLines, truncated, needsCompaction);
        }
    }

    /// <summary>批量追加样本（每批至少一次落盘刷新）；若文件末尾因崩溃缺少换行会先补换行，避免新行粘在损坏行上。</summary>
    public void Append(IReadOnlyList<StationCycleSample> samples)
    {
        if (samples.Count == 0) return;
        var sb = new StringBuilder(samples.Count * 200);
        foreach (var sample in samples)
            sb.Append(JsonSerializer.Serialize(StoredSample.From(sample), JsonOptions)).Append('\n');
        var bytes = new UTF8Encoding(false).GetBytes(sb.ToString());

        lock (_gate)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (stream.Length > 0)
            {
                stream.Seek(-1, SeekOrigin.End);
                var last = stream.ReadByte();
                stream.Seek(0, SeekOrigin.End);
                if (last != '\n') stream.WriteByte((byte)'\n');
            }
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
    }

    /// <summary>原子重写历史文件（临时文件写完后覆盖移动），用于淘汰压缩与修复损坏/重复行。</summary>
    public void Rewrite(IReadOnlyList<StationCycleSample> samples)
    {
        var sb = new StringBuilder(samples.Count * 200);
        foreach (var sample in samples)
            sb.Append(JsonSerializer.Serialize(StoredSample.From(sample), JsonOptions)).Append('\n');
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            File.Move(temp, _path, overwrite: true);
        }
    }

    public bool Exists
    {
        get { lock (_gate) return File.Exists(_path); }
    }

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>持久化专用精简 DTO：只存样本原始字段，不带计算属性，避免历史文件膨胀且与模型演进解耦。</summary>
    private sealed record StoredSample(
        string StationId,
        long Ts,
        double CycleMs,
        double? MachineMs,
        double? StarvedMs,
        double? BlockedMs,
        double? ManualWaitMs,
        int? RepeatActionCount,
        double? RepeatActionMs,
        string? Source,
        bool Simulated,
        bool QualityInvalid)
    {
        public static StoredSample From(StationCycleSample s) => new(
            s.StationId, s.Ts, s.CycleMs, s.MachineMs, s.StarvedMs, s.BlockedMs, s.ManualWaitMs,
            s.RepeatActionCount, s.RepeatActionMs, s.Source, s.Simulated, s.QualityInvalid);

        public StationCycleSample ToSample() => new(
            StationId, Ts, CycleMs, MachineMs, StarvedMs, BlockedMs, ManualWaitMs,
            RepeatActionCount, RepeatActionMs, Source, Simulated, QualityInvalid);
    }
}