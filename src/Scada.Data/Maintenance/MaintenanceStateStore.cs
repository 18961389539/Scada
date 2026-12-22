using System.Text;
using System.Text.Json;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Data.Maintenance;

/// <summary>维护中心状态文件（最近完整性检查、最近保留清理、最近一次全量维护）。</summary>
public sealed class MaintenanceStateStore
{
    public const string FileName = "maintenance-state.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private MaintenancePersistedState? _cache;

    public MaintenanceStateStore(string path) => _path = Path.GetFullPath(path);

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

    public static MaintenanceStateStore ForSettings(ScadaSettings settings) => new(ResolvePath(settings));

    public string FilePath => _path;

    public MaintenancePersistedState Load()
    {
        lock (_gate)
        {
            if (_cache is not null) return _cache;
            try
            {
                _cache = File.Exists(_path)
                    ? JsonSerializer.Deserialize<MaintenancePersistedState>(File.ReadAllText(_path), Json) ?? new()
                    : new MaintenancePersistedState();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _cache = new MaintenancePersistedState();
            }
            return _cache;
        }
    }

    public MaintenancePersistedState Update(Func<MaintenancePersistedState, MaintenancePersistedState> mutate)
    {
        lock (_gate)
        {
            var current = _cache ?? Load();
            var next = mutate(current);
            _cache = next;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(next, Json), new UTF8Encoding(false));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 状态文件写失败不覆盖内存结果。
            }
            return next;
        }
    }
}

/// <summary>数据库异常处理报告日志（JSONL，保留最近 200 条，支持确认）。</summary>
public sealed class DatabaseExceptionLog
{
    public const string FileName = "maintenance-exceptions.jsonl";
    private const int MaxRecords = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private List<MaintenanceExceptionRecord>? _cache;

    public DatabaseExceptionLog(string path) => _path = Path.GetFullPath(path);

    public static string ResolvePath(ScadaSettings settings)
    {
        var state = MaintenanceStateStore.ResolvePath(settings);
        return Path.Combine(Path.GetDirectoryName(state) ?? "data", FileName);
    }

    public static DatabaseExceptionLog ForSettings(ScadaSettings settings) => new(ResolvePath(settings));

    public string FilePath => _path;

    public MaintenanceExceptionRecord Record(string operation, string stage, Exception exception, string? context, IReadOnlyList<string> recoveryPath)
        => RecordCore(new MaintenanceExceptionRecord(
            Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            operation,
            stage,
            exception.GetType().Name,
            exception.Message,
            context,
            recoveryPath));

    public MaintenanceExceptionRecord Record(string operation, string stage, string errorType, string message, string? context, IReadOnlyList<string> recoveryPath)
        => RecordCore(new MaintenanceExceptionRecord(
            Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, operation, stage, errorType, message, context, recoveryPath));

    private MaintenanceExceptionRecord RecordCore(MaintenanceExceptionRecord record)
    {
        lock (_gate)
        {
            EnsureLoaded();
            _cache!.Add(record);
            if (_cache.Count > MaxRecords) _cache.RemoveRange(0, _cache.Count - MaxRecords);
            WriteAll();
            return record;
        }
    }

    public IReadOnlyList<MaintenanceExceptionRecord> List(int limit = 50, bool includeAcknowledged = true)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var query = _cache!.AsEnumerable().Reverse();
            if (!includeAcknowledged) query = query.Where(x => !x.Acknowledged);
            return query.Take(Math.Clamp(limit, 1, 200)).ToArray();
        }
    }

    public MaintenanceExceptionRecord? Acknowledge(string id, string by, DateTimeOffset at)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var index = _cache!.FindIndex(x => x.Id == id);
            if (index < 0) return null;
            var updated = _cache[index] with { Acknowledged = true, AcknowledgedAt = at, AcknowledgedBy = by };
            _cache[index] = updated;
            WriteAll();
            return updated;
        }
    }

    public int OpenCount()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _cache!.Count(x => !x.Acknowledged);
        }
    }

    private void EnsureLoaded()
    {
        if (_cache is not null) return;
        var list = new List<MaintenanceExceptionRecord>();
        try
        {
            if (File.Exists(_path))
            {
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var record = JsonSerializer.Deserialize<MaintenanceExceptionRecord>(line, Json);
                        if (record is not null && !string.IsNullOrEmpty(record.Id)) list.Add(record);
                    }
                    catch (JsonException) { }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _cache = list;
    }

    private void WriteAll()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = _path + ".tmp";
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                foreach (var record in _cache!)
                    writer.WriteLine(JsonSerializer.Serialize(record, Json));
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}