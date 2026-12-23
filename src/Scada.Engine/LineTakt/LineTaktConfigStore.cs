using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Engine.LineTakt;

/// <summary>工站拓扑 JSON 文件存储。不新增 EF 实体/迁移，与配置库同目录，支持热加载。</summary>
public sealed class LineTaktConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string _path;
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private long _lastLength;

    public LineTaktConfigStore(string path)
    {
        _path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public string ConfigPath => _path;

    /// <summary>
    /// 5 工站装配线示例拓扑。StandardCycleMs 为设计标准有效节拍（按用户示例平均节拍扣除等待与异常重复动作后的估计），
    /// 不是含等待的实测平均节拍；现场应以工艺设计值替换。
    /// </summary>
    public static IReadOnlyList<StationDefinition> Example()
    {
        const long t = 1_700_000_000_000L;
        return
        [
            new StationDefinition("load", "上料", 1, 8000, Revision: 1, UpdatedTs: t),
            new StationDefinition("assemble", "装配", 2, 8000, Revision: 1, UpdatedTs: t),
            new StationDefinition("tighten", "拧紧", 3, 12000, Revision: 1, UpdatedTs: t),
            new StationDefinition("vision", "视觉检测", 4, 6500, Revision: 1, UpdatedTs: t),
            new StationDefinition("unload", "下料", 5, 7000, Revision: 1, UpdatedTs: t)
        ];
    }

    /// <summary>
    /// 与示例拓扑配套的 40 件演示节拍分解（Source=demo-synthetic，非现场实测）。
    /// 等待分解口径：上料 2.1s 人工等待；装配 1.3s / 拧紧 0.2s / 视觉检测 5.8s / 下料 5.2s 为上游缺料；
    /// 拧紧含 1 次、1200ms 的异常重复动作。拧紧 P95 尾部拉高到 15.6s。
    /// </summary>
    public static IReadOnlyList<StationCycleSample> ExampleSamples(int cycles = 40)
    {
        var count = Math.Max(5, cycles);
        var t0 = 1_700_000_000_000L;
        var result = new List<StationCycleSample>(count * 5);
        // 37 件常规 + 3 件尾部，使 P95 接近用户给出的 P95 节拍。
        var tailStart = count - 3;
        for (var i = 0; i < count; i++)
        {
            var ts = t0 + i * 13_000L;
            var tail = i >= tailStart;
            var jitter = ((i % 5) - 2) * 40.0;

            // 上料：8.2s 均值，2.1s 人工等待（本工站占用）
            var loadCycle = (tail ? 9_100 : 8_100) + jitter;
            result.Add(new StationCycleSample("load", ts, loadCycle,
                MachineMs: loadCycle - 2_100, StarvedMs: 0, BlockedMs: 0, ManualWaitMs: 2_100,
                RepeatActionCount: 0, RepeatActionMs: 0, Source: "demo-synthetic"));

            // 装配：9.5s 均值，1.3s 上游缺料，占用 8.2s
            var assembleCycle = (tail ? 10_200 : 9_400) + jitter;
            result.Add(new StationCycleSample("assemble", ts, assembleCycle,
                MachineMs: assembleCycle - 1_300, StarvedMs: 1_300, BlockedMs: 0, ManualWaitMs: 0,
                RepeatActionCount: 0, RepeatActionMs: 0, Source: "demo-synthetic"));

            // 拧紧：12.8s 均值，0.2s 上游缺料，1200ms 异常重复动作，P95 15.6s
            var tightenCycle = (tail ? 15_600 : 12_500) + jitter;
            result.Add(new StationCycleSample("tighten", ts, tightenCycle,
                MachineMs: tightenCycle - 200 - 1_200, StarvedMs: 200, BlockedMs: 0, ManualWaitMs: 0,
                RepeatActionCount: 1, RepeatActionMs: 1_200, Source: "demo-synthetic"));

            // 视觉检测：6.5s 均值，5.8s 上游缺料，占用 0.7s
            var visionCycle = (tail ? 7_800 : 6_400) + jitter;
            result.Add(new StationCycleSample("vision", ts, visionCycle,
                MachineMs: visionCycle - 5_800, StarvedMs: 5_800, BlockedMs: 0, ManualWaitMs: 0,
                RepeatActionCount: 0, RepeatActionMs: 0, Source: "demo-synthetic"));

            // 下料：7.1s 均值，5.2s 上游缺料，占用 1.9s
            var unloadCycle = (tail ? 8_200 : 7_000) + jitter;
            result.Add(new StationCycleSample("unload", ts, unloadCycle,
                MachineMs: unloadCycle - 5_200, StarvedMs: 5_200, BlockedMs: 0, ManualWaitMs: 0,
                RepeatActionCount: 0, RepeatActionMs: 0, Source: "demo-synthetic"));
        }
        return result;
    }

    public IReadOnlyList<StationDefinition> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                _lastWriteUtc = DateTime.MinValue;
                _lastLength = 0;
                return [];
            }
            var info = new FileInfo(_path);
            _lastWriteUtc = info.LastWriteTimeUtc;
            _lastLength = info.Length;
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<List<StationDefinition>>(json, JsonOptions) ?? [];
        }
    }

    public bool HasChanged()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return _lastLength != 0;
            var info = new FileInfo(_path);
            return info.LastWriteTimeUtc != _lastWriteUtc || info.Length != _lastLength;
        }
    }

    public void Save(IReadOnlyList<StationDefinition> definitions)
    {
        var errors = definitions.Select(x => x.Validate()).Where(x => x.Length > 0).ToArray();
        if (errors.Length > 0) throw new ArgumentException(string.Join("；", errors));
        if (definitions.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
            throw new ArgumentException("工站编号不能重复");
        if (definitions.Select(x => x.Sequence).Distinct().Count() != definitions.Count)
            throw new ArgumentException("工站顺序不能重复");

        var json = JsonSerializer.Serialize(definitions, JsonOptions);
        var temp = _path + ".tmp";
        lock (_gate)
        {
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
            var info = new FileInfo(_path);
            _lastWriteUtc = info.LastWriteTimeUtc;
            _lastLength = info.Length;
        }
    }
}
