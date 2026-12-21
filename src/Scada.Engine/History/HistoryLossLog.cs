using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>
/// 历史拒收、暂存丢弃与损坏隔离窗口。默认持久化到历史目录下的 history-loss.jsonl，
/// 保留期与原始历史库一致；进程重启后仍能在趋势上标出这些缺口。
/// 缺失与坏质量来自历史库本身，不写入本日志，避免与曲线计算结果重复计数。
/// </summary>
public sealed class HistoryLossLog
{
    public const string FileName = "history-loss.jsonl";
    public const int Capacity = 512;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly List<HistoryLossWindow> _windows = new();
    private readonly string? _path;
    private readonly Func<long>? _cutoffMs;
    private long _persistFailures;
    private bool _persistDirty;

    public HistoryLossLog() : this(null, null) { }

    public HistoryLossLog(string? path, Func<long>? cutoffMs)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : path;
        _cutoffMs = cutoffMs;
        if (_path is not null) LoadUnlocked();
    }

    public bool Persistent => _path is not null;
    public string? Path => _path;
    public int Count { get { lock (_gate) return _windows.Count; } }
    public long? OldestFrom
    {
        get { lock (_gate) return _windows.Count == 0 ? null : _windows.Min(x => x.From); }
    }
    // 历史目录不可写时缺口窗口仍保留在内存，持久化失败次数用于诊断；恢复后 RetryPersist 会把积压写回。
    public long PersistFailures => Interlocked.Read(ref _persistFailures);
    public bool PersistPending { get { lock (_gate) return _persistDirty; } }

    public void Record(HistoryGapKind kind, long from, long to, int? tagId = null, string? detail = null, long? count = null)
    {
        var range = Normalize(from, to);
        var window = new HistoryLossWindow(kind, tagId, range.From, range.To, detail, count);
        if (!IsPersistedKind(kind))
        {
            // 其他类型由查询结果直接计算，不进入持久化日志。
            AddMemory(window, persist: false);
            return;
        }
        AddMemory(window, persist: true);
    }

    private static bool IsPersistedKind(HistoryGapKind kind) =>
        kind is HistoryGapKind.Rejected or HistoryGapKind.SpoolDropped or HistoryGapKind.Quarantined;

    /// <summary>
    /// 人工修复并重新导入隔离数据后，移除对应隔离记录在趋势上留下的缺口窗口。
    /// 隔离窗口带 [q:记录ID] 标记，按标记精确匹配；其他拒收/丢弃窗口不受影响。
    /// </summary>
    public bool ResolveQuarantine(string quarantineId)
    {
        if (string.IsNullOrWhiteSpace(quarantineId)) return false;
        var marker = $"[q:{quarantineId}]";
        lock (_gate)
        {
            var removed = _windows.RemoveAll(x => x.Kind == HistoryGapKind.Quarantined
                                                  && x.Detail is not null
                                                  && x.Detail.Contains(marker, StringComparison.Ordinal));
            if (removed > 0) PersistUnlocked();
            return removed > 0;
        }
    }

    public IReadOnlyList<HistoryGap> Overlapping(long from, long to, int? tagId = null)
    {
        lock (_gate)
        {
            PruneUnlocked();
            return _windows.Where(x => x.To >= from && x.From <= to
                                       && (tagId is null || x.TagId is null || x.TagId == tagId))
                           .Select(ToGap)
                           .ToArray();
        }
    }

    public IReadOnlyList<HistoryGap> Snapshot()
    {
        lock (_gate)
        {
            PruneUnlocked();
            return _windows.Select(ToGap).ToArray();
        }
    }

    // 保留点数与原因的结构化视图（不改变查询响应的 HistoryGap 契约）。
    public IReadOnlyList<HistoryLossWindow> DetailedSnapshot()
    {
        lock (_gate)
        {
            PruneUnlocked();
            return _windows.ToArray();
        }
    }

    // 历史目录恢复可写后把内存中的窗口重新持久化；失败继续留在内存等待下一次。
    public void RetryPersist()
    {
        if (_path is null) return;
        lock (_gate)
        {
            if (_persistDirty) PersistUnlocked();
        }
    }

    public HistoryLossStatus Status()
    {
        lock (_gate)
        {
            PruneUnlocked();
            return new HistoryLossStatus(
                Persistent,
                _path,
                _windows.Count,
                _windows.Count == 0 ? null : _windows.Min(x => x.From),
                Persistent
                    ? "拒收与暂存丢弃窗口已按历史保留期持久化，重启后仍会在趋势上标出。缺失与坏质量来自历史库。"
                    : "拒收与暂存丢弃窗口仅记在本进程内存中，重启后不再显示。");
        }
    }


    /// <summary>
    /// 合并另一份缺口日志（例如接管时从对端拷贝），重叠窗口按已有规则去重合并。
    /// </summary>
    public int MergeFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return 0;
        var added = 0;
        lock (_gate)
        {
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var row = JsonSerializer.Deserialize<LossRow>(line, Json);
                    if (row is null) continue;
                    if (!IsPersistedKind(row.Kind)) continue;
                    var range = Normalize(row.From, row.To);
                    MergeUnlocked(new HistoryLossWindow(row.Kind, row.TagId, range.From, range.To, row.Detail, row.Count));
                    added++;
                }
            }
            catch (Exception)
            {
                // 损坏的对端日志不阻断接管，已解析的窗口仍然保留。
            }
            PruneUnlocked();
            PersistUnlocked();
        }
        return added;
    }
    private static (long From, long To) Normalize(long from, long to)
    {
        if (to < from) (from, to) = (to, from);
        if (to == from) to = from + 1;
        return (from, to);
    }

    private static HistoryGap ToGap(HistoryLossWindow x) => new(x.TagId, x.From, x.To, x.Kind, x.Detail);

    private void AddMemory(HistoryLossWindow gap, bool persist)
    {
        lock (_gate)
        {
            PruneUnlocked();
            MergeUnlocked(gap);
            if (persist) PersistUnlocked();
        }
    }

    private static long? SumCounts(long? left, long? right) =>
        left is null && right is null ? null : (left ?? 0) + (right ?? 0);

    // 合并窗口时保留两边的丢失原因，避免后写的原因覆盖先写的。
    private static string? MergeDetail(string? left, string? right)
    {
        if (string.IsNullOrEmpty(left)) return right;
        if (string.IsNullOrEmpty(right) || string.Equals(left, right, StringComparison.Ordinal)) return left;
        var merged = left.Contains(right, StringComparison.Ordinal) ? left : $"{left}；{right}";
        return merged.Length > 480 ? merged[..480] : merged;
    }

    private void MergeUnlocked(HistoryLossWindow gap)
    {
        if (gap.Kind == HistoryGapKind.Quarantined)
        {
            for (var i = 0; i < _windows.Count; i++)
            {
                var existing = _windows[i];
                if (existing.Kind != gap.Kind || existing.TagId != gap.TagId) continue;
                // 同一隔离记录（相同标记、范围）重复登记时去重；不同记录不合并，便于重新导入后精确移除。
                if (existing.From == gap.From && existing.To == gap.To
                    && string.Equals(existing.Detail, gap.Detail, StringComparison.Ordinal))
                    return;
            }
            _windows.Add(gap);
            CapUnlocked();
            return;
        }
        for (var i = 0; i < _windows.Count; i++)
        {
            var existing = _windows[i];
            if (existing.Kind != gap.Kind || existing.TagId != gap.TagId) continue;
            // 相邻或重叠的同一类窗口合并，避免回放与重复记录在图上叠两层。
            if (gap.From > existing.To + 1 || gap.To + 1 < existing.From) continue;
            _windows[i] = existing with
            {
                From = Math.Min(existing.From, gap.From),
                To = Math.Max(existing.To, gap.To),
                Detail = MergeDetail(existing.Detail, gap.Detail),
                Count = SumCounts(existing.Count, gap.Count)
            };
            return;
        }
        _windows.Add(gap);
        CapUnlocked();
    }

    private void PruneUnlocked()
    {
        if (_cutoffMs is null) return;
        var cutoff = _cutoffMs();
        _windows.RemoveAll(x => x.To < cutoff);
        CapUnlocked();
    }

    private void CapUnlocked()
    {
        while (_windows.Count > Capacity)
        {
            var oldest = _windows.MinBy(x => x.From) ?? _windows[0];
            _windows.Remove(oldest);
        }
    }

    private void LoadUnlocked()
    {
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            foreach (var line in File.ReadLines(_path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var row = JsonSerializer.Deserialize<LossRow>(line, Json);
                if (row is null) continue;
                if (!IsPersistedKind(row.Kind)) continue;
                var range = Normalize(row.From, row.To);
                MergeUnlocked(new HistoryLossWindow(row.Kind, row.TagId, range.From, range.To, row.Detail, row.Count));
            }
        }
        catch (Exception)
        {
            // 损坏的日志不阻断启动；内存窗口以成功解析的行和本进程新记录为准。
        }
        PruneUnlocked();
    }

    private void PersistUnlocked()
    {
        if (_path is null) return;
        try
        {
            var directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = _path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream))
            {
                foreach (var gap in _windows.Where(x => IsPersistedKind(x.Kind)))
                    writer.WriteLine(JsonSerializer.Serialize(new LossRow(gap.Kind, gap.TagId, gap.From, gap.To, gap.Detail, gap.Count), Json));
            }
            File.Move(temp, _path, true);
            _persistDirty = false;
        }
        catch (Exception)
        {
            // 历史目录不可写时不能因为记缺口失败而打断写入恢复流程：窗口留在内存，恢复后补写。
            Interlocked.Increment(ref _persistFailures);
            _persistDirty = true;
        }
    }

    private sealed record LossRow(HistoryGapKind Kind, int? TagId, long From, long To, string? Detail, long? Count = null);
}

public sealed record HistoryLossWindow(HistoryGapKind Kind, int? TagId, long From, long To, string? Detail, long? Count);

public sealed record HistoryLossStatus(
    bool Persistent,
    string? Path,
    int Windows,
    long? OldestFrom,
    string Note);
