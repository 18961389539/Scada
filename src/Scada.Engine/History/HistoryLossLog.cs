using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>
/// 历史拒收、暂存丢弃、数据库异常与恢复状态窗口。默认持久化到历史目录下的 history-loss.jsonl，
/// 保留期与原始历史库一致；进程重启后仍能在趋势上标出这些缺口。
/// 实际丢失样本（SampleRejected / SpoolDropped / 旧版 Rejected）与诊断事件（GapMarkerRejected / DatabaseFailure 等）
/// 分开计数，汇总时不会把缺口标记拒收误算成额外丢失样本。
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
    public int PendingRecoveries
    {
        get { lock (_gate) return _windows.Count(x => x.RecoveryStatus == HistoryGapRecoveryStatus.Pending); }
    }

    /// <summary>真实丢失样本的分类：只有这些分类计入“实际丢失数量”。</summary>
    public static bool IsActualLossKind(HistoryGapKind kind) =>
        kind is HistoryGapKind.SampleRejected or HistoryGapKind.SpoolDropped or HistoryGapKind.Rejected;

    /// <summary>诊断事件分类：描述丢失/异常/恢复情况，本身不代表额外丢失样本。</summary>
    public static bool IsDiagnosticKind(HistoryGapKind kind) =>
        kind is HistoryGapKind.GapMarkerRejected or HistoryGapKind.DatabaseFailure
            or HistoryGapKind.RecoveryPending or HistoryGapKind.RecoveryCompleted
            or HistoryGapKind.DeviceOffline or HistoryGapKind.InvalidQuality
            or HistoryGapKind.Quarantined;

    private static HistoryGapRangeConfidence DefaultConfidence(HistoryGapKind kind) =>
        kind is HistoryGapKind.GapMarkerRejected or HistoryGapKind.DatabaseFailure or HistoryGapKind.RecoveryPending
            ? HistoryGapRangeConfidence.Estimated
            : HistoryGapRangeConfidence.Exact;

    private static HistoryGapRecoveryStatus DefaultRecovery(HistoryGapKind kind) => kind switch
    {
        HistoryGapKind.DatabaseFailure or HistoryGapKind.RecoveryPending => HistoryGapRecoveryStatus.Pending,
        HistoryGapKind.RecoveryCompleted => HistoryGapRecoveryStatus.Completed,
        _ => HistoryGapRecoveryStatus.None
    };

    private static (long? Count, long? EventCount) NormalizeCounts(HistoryGapKind kind, long? count, long? eventCount)
    {
        if (IsActualLossKind(kind)) return (count, eventCount);
        if (kind == HistoryGapKind.Quarantined) return (count, eventCount);
        // 非实际丢失分类：调用方误把数量放在 count 里时归入事件计数，绝不混入实际丢失汇总。
        return (null, eventCount ?? count ?? (kind == HistoryGapKind.GapMarkerRejected ? 0 : 1));
    }

    public void Record(HistoryGapKind kind, long from, long to, int? tagId = null, string? detail = null, long? count = null,
        int? deviceId = null, string? eventId = null,
        HistoryGapRangeConfidence? rangeConfidence = null,
        HistoryGapRecoveryStatus? recoveryStatus = null,
        long? eventCount = null)
    {
        var range = Normalize(from, to);
        var (normalizedCount, normalizedEvents) = NormalizeCounts(kind, count, eventCount);
        var window = new HistoryLossWindow(
            kind, tagId, range.From, range.To, detail, normalizedCount,
            DeviceId: deviceId,
            EventId: eventId,
            RangeConfidence: rangeConfidence ?? DefaultConfidence(kind),
            RecoveryStatus: recoveryStatus ?? DefaultRecovery(kind),
            EventCount: normalizedEvents);
        if (!IsPersistedKind(kind))
        {
            // 其他类型由查询结果直接计算，不进入持久化日志。
            AddMemory(window, persist: false);
            return;
        }
        AddMemory(window, persist: true);
    }

    private static bool IsPersistedKind(HistoryGapKind kind) =>
        kind is HistoryGapKind.Rejected or HistoryGapKind.SpoolDropped or HistoryGapKind.Quarantined
            or HistoryGapKind.SampleRejected or HistoryGapKind.GapMarkerRejected
            or HistoryGapKind.DatabaseFailure or HistoryGapKind.RecoveryPending or HistoryGapKind.RecoveryCompleted;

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

    /// <summary>
    /// 补传完成：保留缺口发生记录，只把等待恢复的窗口标记为已恢复并记录恢复时间。
    /// eventId 为空时处理所有等待恢复的窗口（用于进程重启后接续旧日志）。
    /// </summary>
    public int CompleteRecovery(string? eventId, long recoveredTs)
    {
        lock (_gate)
        {
            var changed = 0;
            for (var i = 0; i < _windows.Count; i++)
            {
                var window = _windows[i];
                if (window.RecoveryStatus != HistoryGapRecoveryStatus.Pending) continue;
                if (eventId is not null && !string.Equals(window.EventId, eventId, StringComparison.Ordinal)) continue;
                _windows[i] = window with
                {
                    RecoveryStatus = HistoryGapRecoveryStatus.Completed,
                    RecoveredTs = recoveredTs
                };
                changed++;
            }
            if (changed > 0) PersistUnlocked();
            return changed;
        }
    }

    public int CompletePendingRecoveries(long recoveredTs) => CompleteRecovery(null, recoveredTs);

    public int CompleteRecoveryForEvent(string eventId, long recoveredTs) =>
        string.IsNullOrWhiteSpace(eventId) ? 0 : CompleteRecovery(eventId, recoveredTs);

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

    /// <summary>
    /// 缺口汇总：实际丢失样本数只统计真实丢失分类；缺口标记拒收、数据库异常等只累加到诊断事件数。
    /// </summary>
    public HistoryLossSummary Summary(long? from = null, long? to = null)
    {
        lock (_gate)
        {
            PruneUnlocked();
            IEnumerable<HistoryLossWindow> rows = _windows;
            if (from is long lo) rows = rows.Where(x => x.To >= lo);
            if (to is long hi) rows = rows.Where(x => x.From <= hi);
            var list = rows.ToArray();
            long actualLost = 0, diagnosticEvents = 0;
            var unknownLoss = 0;
            var estimated = 0;
            var pending = 0;
            var completed = 0;
            var byKind = new List<HistoryLossKindSummary>();
            foreach (var group in list.GroupBy(x => x.Kind).OrderBy(x => (int)x.Key))
            {
                long kindLost = 0, kindEvents = 0;
                var kindEstimated = 0;
                var kindPending = 0;
                var kindCompleted = 0;
                foreach (var window in group)
                {
                    if (IsActualLossKind(window.Kind))
                    {
                        if (window.Count is long lost) kindLost += lost;
                        else unknownLoss++;
                    }
                    else if (window.Kind == HistoryGapKind.Quarantined)
                    {
                        unknownLoss++;
                        kindEvents += window.EventCount ?? 1;
                    }
                    else
                    {
                        kindEvents += window.EventCount ?? 1;
                    }
                    if (window.RangeConfidence == HistoryGapRangeConfidence.Estimated) kindEstimated++;
                    if (window.RecoveryStatus == HistoryGapRecoveryStatus.Pending) kindPending++;
                    if (window.RecoveryStatus == HistoryGapRecoveryStatus.Completed) kindCompleted++;
                }
                actualLost += kindLost;
                diagnosticEvents += kindEvents;
                estimated += kindEstimated;
                pending += kindPending;
                completed += kindCompleted;
                byKind.Add(new HistoryLossKindSummary(group.Key, group.Count(), kindLost, kindEvents, kindEstimated, kindPending, kindCompleted));
            }
            return new HistoryLossSummary(actualLost, diagnosticEvents, list.Length, estimated, pending, completed, unknownLoss, byKind);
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
        var summary = Summary();
        lock (_gate)
        {
            return new HistoryLossStatus(
                Persistent,
                _path,
                _windows.Count,
                _windows.Count == 0 ? null : _windows.Min(x => x.From),
                Persistent
                    ? "拒收、暂存丢弃、数据库异常与恢复窗口已按历史保留期持久化，重启后仍会在趋势上标出。缺失与坏质量来自历史库。"
                    : "拒收、暂存丢弃、数据库异常与恢复窗口仅记在本进程内存中，重启后不再显示。",
                summary.ActualLostSamples,
                summary.DiagnosticEvents,
                summary.EstimatedRangeWindows,
                summary.RecoveryPendingWindows,
                summary.RecoveryCompletedWindows);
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
                    MergeUnlocked(FromRow(row));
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

    private static HistoryGap ToGap(HistoryLossWindow x) => new(
        x.TagId, x.From, x.To, x.Kind, x.Detail,
        x.DeviceId, x.EventId, x.RangeConfidence, x.RecoveryStatus, x.Count, x.EventCount, x.RecoveredTs);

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

    private static long? MaxNullable(long? left, long? right) =>
        left is null ? right : right is null ? left : Math.Max(left.Value, right.Value);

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
            // 不同恢复阶段、不同时间可信度或不同事件编号不合并，避免把估算范围或待恢复状态吞掉。
            if (existing.RecoveryStatus != gap.RecoveryStatus || existing.RangeConfidence != gap.RangeConfidence) continue;
            if (!string.Equals(existing.EventId, gap.EventId, StringComparison.Ordinal)) continue;
            // 同一事件编号（数据库异常期间的多次重试等）合并为一个发生窗口；无事件编号的旧窗口仍要求相邻或重叠。
            var sameEvent = existing.EventId is not null && string.Equals(existing.EventId, gap.EventId, StringComparison.Ordinal);
            if (!sameEvent && (gap.From > existing.To + 1 || gap.To + 1 < existing.From)) continue;
            _windows[i] = existing with
            {
                From = Math.Min(existing.From, gap.From),
                To = Math.Max(existing.To, gap.To),
                Detail = MergeDetail(existing.Detail, gap.Detail),
                Count = SumCounts(existing.Count, gap.Count),
                EventCount = SumCounts(existing.EventCount, gap.EventCount),
                DeviceId = existing.DeviceId ?? gap.DeviceId,
                RecoveredTs = MaxNullable(existing.RecoveredTs, gap.RecoveredTs)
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
                MergeUnlocked(FromRow(row));
            }
        }
        catch (Exception)
        {
            // 损坏的日志不阻断启动；内存窗口以成功解析的行和本进程新记录为准。
        }
        PruneUnlocked();
    }

    // 旧日志没有分类、可信度与恢复状态：按旧语义补齐，不要求人工重建或迁移历史库。
    private static HistoryLossWindow FromRow(LossRow row)
    {
        var kind = row.Kind;
        var detail = row.Detail;
        var confidence = row.RangeConfidence;
        var recovery = row.RecoveryStatus;
        var count = row.Count;
        var eventCount = row.EventCount;
        if (kind == HistoryGapKind.Rejected && detail is not null && detail.Contains("缺口标记", StringComparison.Ordinal))
        {
            // 旧版把缺口标记队列溢出也记成 Rejected；加载时就地纠正为诊断分类，避免历史数据继续被算进实际丢失。
            kind = HistoryGapKind.GapMarkerRejected;
            eventCount ??= count;
            count = null;
            confidence ??= HistoryGapRangeConfidence.Estimated;
        }
        var range = Normalize(row.From, row.To);
        var (normalizedCount, normalizedEvents) = NormalizeCounts(kind, count, eventCount);
        return new HistoryLossWindow(
            kind, row.TagId, range.From, range.To, detail, normalizedCount,
            DeviceId: row.DeviceId,
            EventId: row.EventId,
            RangeConfidence: confidence ?? DefaultConfidence(kind),
            RecoveryStatus: recovery ?? DefaultRecovery(kind),
            EventCount: normalizedEvents,
            RecoveredTs: row.RecoveredTs);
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
                    writer.WriteLine(JsonSerializer.Serialize(new LossRow(
                        gap.Kind, gap.TagId, gap.From, gap.To, gap.Detail, gap.Count,
                        gap.DeviceId, gap.EventId, gap.RangeConfidence, gap.RecoveryStatus,
                        gap.EventCount, gap.RecoveredTs), Json));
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

    private sealed record LossRow(
        HistoryGapKind Kind,
        int? TagId,
        long From,
        long To,
        string? Detail,
        long? Count = null,
        int? DeviceId = null,
        string? EventId = null,
        HistoryGapRangeConfidence? RangeConfidence = null,
        HistoryGapRecoveryStatus? RecoveryStatus = null,
        long? EventCount = null,
        long? RecoveredTs = null);
}

public sealed record HistoryLossWindow(
    HistoryGapKind Kind,
    int? TagId,
    long From,
    long To,
    string? Detail,
    long? Count,
    int? DeviceId = null,
    string? EventId = null,
    HistoryGapRangeConfidence RangeConfidence = HistoryGapRangeConfidence.Exact,
    HistoryGapRecoveryStatus RecoveryStatus = HistoryGapRecoveryStatus.None,
    long? EventCount = null,
    long? RecoveredTs = null);

public sealed record HistoryLossStatus(
    bool Persistent,
    string? Path,
    int Windows,
    long? OldestFrom,
    string Note,
    long ActualLostSamples = 0,
    long DiagnosticEvents = 0,
    int EstimatedRangeWindows = 0,
    int RecoveryPendingWindows = 0,
    int RecoveryCompletedWindows = 0);