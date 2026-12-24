using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Scada.Server.Services;

/// <summary>
/// 每日配额计数（按 UTC 日重置）：单用户任务数与 AI 调用数。
/// 计数落盘到 {configDir}/cost-control/quotas.json（临时文件 + 原子替换），服务重启不会把当天配额清零；
/// 磁盘不可写时退化为纯内存计数，不能因为配额文件故障阻断主业务。
/// </summary>
public sealed class CostQuotaStore
{
    public sealed record QuotaUsage(int Tasks, int AiCalls);

    private sealed class FileState
    {
        public string Date { get; set; } = "";
        public Dictionary<string, QuotaUsage> Users { get; set; } = new(StringComparer.Ordinal);
    }

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly string? _path;
    private string _day = "";
    private Dictionary<string, QuotaUsage> _users = new(StringComparer.Ordinal);

    public CostQuotaStore(string? path)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : path;
        Load();
    }

    public string Day => CurrentDay();

    public static string CurrentDay() => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>在锁内检查并消费一次配额；返回 false 时 <paramref name="used"/>/<paramref name="limit"/> 用于明确错误提示。</summary>
    public bool TryConsume(string userKey, bool isAi, int taskLimit, int aiLimit, out int used, out int limit, out bool aiExceeded)
    {
        lock (_gate)
        {
            RolloverCore();
            used = 0; limit = 0; aiExceeded = false;
            _users.TryGetValue(userKey, out var usage);
            usage ??= new QuotaUsage(0, 0);
            if (taskLimit > 0 && usage.Tasks >= taskLimit)
            {
                used = usage.Tasks; limit = taskLimit;
                return false;
            }
            if (isAi && aiLimit > 0 && usage.AiCalls >= aiLimit)
            {
                used = usage.AiCalls; limit = aiLimit; aiExceeded = true;
                return false;
            }
            var next = new QuotaUsage(usage.Tasks + 1, isAi ? usage.AiCalls + 1 : usage.AiCalls);
            _users[userKey] = next;
            PersistCore();
            return true;
        }
    }

    public IReadOnlyList<(string UserKey, int Tasks, int AiCalls)> Snapshot()
    {
        lock (_gate)
        {
            RolloverCore();
            return _users.Select(pair => (pair.Key, pair.Value.Tasks, pair.Value.AiCalls))
                .OrderByDescending(x => x.Tasks).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
        }
    }

    public int TasksUsed(string userKey)
    {
        lock (_gate)
        {
            RolloverCore();
            return _users.TryGetValue(userKey, out var usage) ? usage.Tasks : 0;
        }
    }

    private void RolloverCore()
    {
        var today = CurrentDay();
        if (string.Equals(_day, today, StringComparison.Ordinal)) return;
        _day = today;
        _users = new Dictionary<string, QuotaUsage>(StringComparer.Ordinal);
    }

    private void Load()
    {
        if (_path is null) { _day = CurrentDay(); return; }
        try
        {
            if (!File.Exists(_path)) { _day = CurrentDay(); return; }
            var state = JsonSerializer.Deserialize<FileState>(File.ReadAllText(_path), FileJson);
            _day = CurrentDay();
            if (state is null || !string.Equals(state.Date, _day, StringComparison.Ordinal))
            {
                // 跨日：旧一天的计数不再生效。
                _users = new Dictionary<string, QuotaUsage>(StringComparer.Ordinal);
                return;
            }
            _users = new Dictionary<string, QuotaUsage>(state.Users ?? new(), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _day = CurrentDay();
            _users = new Dictionary<string, QuotaUsage>(StringComparer.Ordinal);
        }
    }

    private void PersistCore()
    {
        if (_path is null) return;
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var state = new FileState { Date = _day, Users = _users };
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, FileJson), Encoding.UTF8);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 配额落盘失败不能影响主业务：内存计数继续生效，下次请求再尝试落盘。
        }
    }
}