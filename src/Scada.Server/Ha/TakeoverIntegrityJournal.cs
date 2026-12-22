using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Server.Ha;

/// <summary>
/// 接管完整性核对报告日志：每次接管一条任务/报告，持久化在 <c>StateDir/takeover-integrity.json</c>，最多保留最近 50 条。
/// 线程安全；写文件用临时文件 + 原子替换，进程在核对中被杀后重启会从 pending/running 状态继续执行。
/// </summary>
public sealed class TakeoverIntegrityJournal
{
    public const int MaxRecords = 50;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly ILogger? _logger;
    private readonly List<TakeoverIntegrityReport> _records = [];

    public TakeoverIntegrityJournal(string stateDir, ILogger? logger = null)
    {
        _logger = logger;
        Directory.CreateDirectory(stateDir);
        _path = Path.Combine(stateDir, "takeover-integrity.json");
    }

    public TakeoverIntegrityJournal Load()
    {
        lock (_gate)
        {
            _records.Clear();
            if (!File.Exists(_path)) return this;
            try
            {
                var loaded = JsonSerializer.Deserialize<List<TakeoverIntegrityReport>>(File.ReadAllText(_path), Json);
                if (loaded is not null) _records.AddRange(loaded.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.TakeoverId)).TakeLast(MaxRecords));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "读取接管完整性报告日志失败，按空日志继续：{Path}", _path);
            }
            return this;
        }
    }

    public IReadOnlyList<TakeoverIntegrityReport> Records
    {
        get { lock (_gate) return _records.ToArray(); }
    }

    /// <summary>待执行（或上次执行中断）的报告，按创建顺序返回。</summary>
    public IReadOnlyList<TakeoverIntegrityReport> PendingReports
    {
        get
        {
            lock (_gate)
                return _records.Where(r => r.Status is TakeoverIntegrityKinds.Pending or TakeoverIntegrityKinds.Running).ToArray();
        }
    }

    public TakeoverIntegrityReport? Find(string takeoverId)
    {
        lock (_gate) return _records.Find(r => string.Equals(r.TakeoverId, takeoverId, StringComparison.Ordinal));
    }

    public TakeoverIntegrityReport Create(string takeoverId, string nodeId, long takeoverTs, TakeoverIntegrityBaseline baseline, TakeoverIntegrityGap? gap)
    {
        lock (_gate)
        {
            var existing = _records.Find(r => string.Equals(r.TakeoverId, takeoverId, StringComparison.Ordinal));
            if (existing is not null) return existing;
            var report = new TakeoverIntegrityReport
            {
                TakeoverId = takeoverId,
                NodeId = nodeId,
                TakeoverTs = takeoverTs,
                CreatedTs = ScadaTime.NowMs(),
                Status = TakeoverIntegrityKinds.Pending,
                Baseline = baseline,
                Gap = gap
            };
            _records.Add(report);
            Trim();
            Save();
            return report;
        }
    }

    public TakeoverIntegrityReport? Update(TakeoverIntegrityReport report)
    {
        lock (_gate)
        {
            var index = _records.FindIndex(r => string.Equals(r.TakeoverId, report.TakeoverId, StringComparison.Ordinal));
            if (index < 0) return null;
            _records[index] = report;
            Save();
            return report;
        }
    }

    public TakeoverIntegrityReport? AddReview(string takeoverId, TakeoverIntegrityReview review)
    {
        lock (_gate)
        {
            var index = _records.FindIndex(r => string.Equals(r.TakeoverId, takeoverId, StringComparison.Ordinal));
            if (index < 0) return null;
            var updated = _records[index] with { Reviews = [.. _records[index].Reviews, review] };
            _records[index] = updated;
            Save();
            return updated;
        }
    }

    private void Trim()
    {
        while (_records.Count > MaxRecords) _records.RemoveAt(0);
    }

    private void Save()
    {
        var temp = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(_records, Json));
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "写入接管完整性报告日志失败：{Path}", _path);
        }
    }
}