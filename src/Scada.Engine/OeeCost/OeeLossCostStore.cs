using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Engine.OeeCost;

// 生产损失金额配置与改善项目的 JSON 文件存储（配置目录 oee-loss-cost.json）。
// 不新增 EF 实体/迁移；写入采用临时文件 + 原子替换，读取按文件时间/长度热加载。
public sealed class OeeLossCostState
{
    public OeeLossCostConfig Config { get; set; } = new();
    public List<OeeImprovementProject> Projects { get; set; } = [];
    public int NextProjectId { get; set; } = 1;
}

public sealed class OeeLossCostRevisionException(long currentRevision) : Exception($"配置版本冲突，当前版本 {currentRevision}")
{
    public long CurrentRevision { get; } = currentRevision;
}

public sealed class OeeLossCostStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string _path;
    private OeeLossCostState _state = new();
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private long _lastLength;

    public OeeLossCostStore(string path)
    {
        _path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Reload();
    }

    public string ConfigPath => _path;

    public bool HasChanged()
    {
        try
        {
            var info = new FileInfo(_path);
            return !info.Exists || info.LastWriteTimeUtc != _lastWriteUtc || info.Length != _lastLength;
        }
        catch (IOException) { return false; }
    }

    public void Reload()
    {
        lock (_gate)
        {
            _state = ReadFromDisk();
        }
    }

    private OeeLossCostState ReadFromDisk()
    {
        try
        {
            if (!File.Exists(_path)) return new OeeLossCostState();
            var info = new FileInfo(_path);
            var json = File.ReadAllText(_path);
            var state = JsonSerializer.Deserialize<OeeLossCostState>(json, JsonOptions) ?? new OeeLossCostState();
            state.Config = OeeLossCostMath.Normalize(state.Config);
            state.Projects = state.Projects ?? [];
            var maxId = state.Projects.Count == 0 ? 0 : state.Projects.Max(p => p.Id);
            if (state.NextProjectId <= maxId) state.NextProjectId = maxId + 1;
            _lastWriteUtc = info.LastWriteTimeUtc;
            _lastLength = info.Length;
            return state;
        }
        catch (JsonException)
        {
            // 损坏文件不覆盖：返回空状态让调用方显式重建/报错，下一次成功写入前原文件仍保留。
            return new OeeLossCostState();
        }
    }

    private void EnsureFresh()
    {
        if (HasChanged()) Reload();
    }

    public OeeLossCostConfig GetConfig()
    {
        lock (_gate) { EnsureFresh(); return _state.Config; }
    }

    public IReadOnlyList<OeeImprovementProject> GetProjects()
    {
        lock (_gate) { EnsureFresh(); return _state.Projects.ToList(); }
    }

    public OeeImprovementProject? FindProject(int id)
    {
        lock (_gate) { EnsureFresh(); return _state.Projects.FirstOrDefault(p => p.Id == id); }
    }

    public OeeLossCostConfig SaveConfig(OeeLossCostConfig request, string user, long now)
    {
        var normalized = OeeLossCostMath.Normalize(request);
        lock (_gate)
        {
            EnsureFresh();
            if (normalized.Revision != 0 && normalized.Revision != _state.Config.Revision)
                throw new OeeLossCostRevisionException(_state.Config.Revision);
            normalized = normalized with
            {
                Revision = Math.Max(1, _state.Config.Revision) + 1,
                UpdatedTs = now,
                UpdatedBy = user
            };
            _state.Config = normalized;
            Persist();
            return normalized;
        }
    }

    public OeeImprovementProject CreateProject(OeeImprovementProject draft, string user, long now)
    {
        lock (_gate)
        {
            EnsureFresh();
            var id = Math.Max(1, _state.NextProjectId);
            var row = draft with
            {
                Id = id,
                CreatedTs = now,
                CreatedBy = user,
                UpdatedTs = now,
                UpdatedBy = user
            };
            _state.NextProjectId = id + 1;
            _state.Projects.Add(row);
            Persist();
            return row;
        }
    }

    public OeeImprovementProject? UpdateProject(int id, OeeImprovementProject draft, string user, long now)
    {
        lock (_gate)
        {
            EnsureFresh();
            var index = _state.Projects.FindIndex(p => p.Id == id);
            if (index < 0) return null;
            var old = _state.Projects[index];
            var row = draft with
            {
                Id = id,
                CreatedTs = old.CreatedTs,
                CreatedBy = old.CreatedBy,
                UpdatedTs = now,
                UpdatedBy = user
            };
            _state.Projects[index] = row;
            Persist();
            return row;
        }
    }

    public bool DeleteProject(int id)
    {
        lock (_gate)
        {
            EnsureFresh();
            var removed = _state.Projects.RemoveAll(p => p.Id == id) > 0;
            if (removed) Persist();
            return removed;
        }
    }

    private void Persist()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_state, JsonOptions));
        File.Move(tmp, _path, true);
        var info = new FileInfo(_path);
        _lastWriteUtc = info.LastWriteTimeUtc;
        _lastLength = info.Length;
    }
}