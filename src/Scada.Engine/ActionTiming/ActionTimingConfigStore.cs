using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Engine.ActionTiming;

/// <summary>动作配置 JSON 文件存储。不新增 EF 实体/迁移，与配置库同目录，支持热加载。</summary>
public sealed class ActionTimingConfigStore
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

    public ActionTimingConfigStore(string path)
    {
        _path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public string ConfigPath => _path;

    /// <summary>机器人上下料工站示例配置。tagId 为占位值，导入前需替换为现场测点。</summary>
    public static IReadOnlyList<ActionDefinition> Example()
    {
        var t = 1_700_000_000_000L;
        return
        [
            new ActionDefinition("cylinder-extend", "气缸伸出",
                new ActionCondition(101, ActionConditionOperator.Rising, 1),
                new ActionCondition(102, ActionConditionOperator.Rising, 1),
                500, 750, 1200, 1000, Sequence: 1, Category: ActionTimingCategory.Motion,
                NominalPollIntervalMs: 200, IdleGapThresholdMs: 1000, Revision: 1, UpdatedTs: t),
            new ActionDefinition("robot-pick", "机器人取料",
                new ActionCondition(103, ActionConditionOperator.Rising, 1),
                new ActionCondition(104, ActionConditionOperator.Rising, 1),
                3200, 4000, 6000, 1000, Sequence: 2, Category: ActionTimingCategory.Motion,
                NominalPollIntervalMs: 200, IdleGapThresholdMs: 1000, Revision: 1, UpdatedTs: t),
            new ActionDefinition("robot-move", "机器人移动",
                new ActionCondition(105, ActionConditionOperator.Rising, 1),
                new ActionCondition(106, ActionConditionOperator.Rising, 1),
                2500, 3200, 5000, 1000, Sequence: 3, Category: ActionTimingCategory.Motion,
                NominalPollIntervalMs: 200, IdleGapThresholdMs: 1000, Revision: 1, UpdatedTs: t),
            new ActionDefinition("clamp", "夹具夹紧",
                new ActionCondition(107, ActionConditionOperator.Rising, 1),
                new ActionCondition(108, ActionConditionOperator.Rising, 1),
                600, 900, 1500, 1000, Sequence: 4, Category: ActionTimingCategory.Motion,
                NominalPollIntervalMs: 200, IdleGapThresholdMs: 1000, Revision: 1, UpdatedTs: t),
            new ActionDefinition("inspection", "检测完成",
                new ActionCondition(109, ActionConditionOperator.Rising, 1),
                new ActionCondition(110, ActionConditionOperator.Rising, 1),
                1500, 1900, 3000, 1000, Sequence: 5, Category: ActionTimingCategory.Sensor,
                NominalPollIntervalMs: 200, IdleGapThresholdMs: 1000, Revision: 1, UpdatedTs: t)
        ];
    }

    public IReadOnlyList<ActionDefinition> Load()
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
            return JsonSerializer.Deserialize<List<ActionDefinition>>(json, JsonOptions) ?? [];
        }
    }

    /// <summary>配置是否相对上次 Load 发生变化（按文件大小与 UTC 修改时间粗判）。</summary>
    public bool HasChanged()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return _lastLength != 0;
            var info = new FileInfo(_path);
            return info.LastWriteTimeUtc != _lastWriteUtc || info.Length != _lastLength;
        }
    }

    public void Save(IReadOnlyList<ActionDefinition> definitions)
    {
        var errors = definitions.Select(x => x.Validate()).Where(x => x.Length > 0).ToArray();
        if (errors.Length > 0)
            throw new ArgumentException(string.Join("；", errors));
        if (definitions.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
            throw new ArgumentException("动作编号不能重复");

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
