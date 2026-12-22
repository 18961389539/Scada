using System.Globalization;
using System.Text.Json;

namespace Scada.Server.Ha;

/// <summary>
/// 接管原因分类：用于按原因统计与核对，可读原因文本仍保留在 <see cref="HaTakeoverRecord.Reason"/>。
/// 新增原因时同步补前端 haOps.takeoverKind_* 文案。
/// </summary>
public enum HaTakeoverKind
{
    Unknown = 0,
    InitialElection,
    RestartRecovery,
    HandoverTimeout,
    PrimaryShutdown,
    LeaseExpired,
    ManualSwitchover,
    ManualPromote,
    ForcedPromote,
    SwitchoverRecovered
}

public static class HaTakeoverKinds
{
    public static string Code(HaTakeoverKind kind) => kind switch
    {
        HaTakeoverKind.InitialElection => "initial_election",
        HaTakeoverKind.RestartRecovery => "restart_recovery",
        HaTakeoverKind.HandoverTimeout => "handover_timeout",
        HaTakeoverKind.PrimaryShutdown => "primary_shutdown",
        HaTakeoverKind.LeaseExpired => "lease_expired",
        HaTakeoverKind.ManualSwitchover => "manual_switchover",
        HaTakeoverKind.ManualPromote => "manual_promote",
        HaTakeoverKind.ForcedPromote => "forced_promote",
        HaTakeoverKind.SwitchoverRecovered => "switchover_recovered",
        _ => "unknown"
    };
}

/// <summary>
/// 一次接管的证据快照：接管原因、最后同步位置（各库/历史游标与时间）、恢复耗时、
/// 可能缺失的时间窗口（最后同步时间 → 新主机首次写入时间），以及新主机首次写入运行库的时间与表名。
/// 每条记录按接管顺序追加到 StateDir/takeover-log.json，重启后仍可追溯。
/// </summary>
public sealed record HaTakeoverRecord
{
    public string Id { get; init; } = "";
    public long Ts { get; init; }
    public string NodeId { get; init; } = "";
    public long Term { get; init; }
    public string ReasonKind { get; init; } = "unknown";
    public string Reason { get; init; } = "";
    public string? Actor { get; init; }
    public long LastConfigSyncTs { get; init; }
    public long LastHistorySyncTs { get; init; }
    public long LastRuntimeSyncTs { get; init; }
    public long HistoryRowsBehind { get; init; }
    public long RuntimeRowsBehind { get; init; }
    public string? ConfigSha { get; init; }
    /// <summary>最后同步位置：运行库变更游标（runtime）与历史各文件/表已应用的最大 rowid。</summary>
    public Dictionary<string, long> SyncCursors { get; init; } = new(StringComparer.Ordinal);
    /// <summary>接管时本机运行库变更水位基线（之后的新写入从这之后计数）。</summary>
    public long RuntimeWatermarkAtTakeover { get; init; }
    /// <summary>恢复计时的起点：最近一次看到对端为主机，或本机上次降级的时间。</summary>
    public long? RecoveryFromTs { get; init; }
    public long? RecoveryMs { get; init; }
    public long? LastPeerContactTs { get; init; }
    /// <summary>可能缺失时间窗口起点：接管前最后一次成功同步（历史/运行库取较早者）；无同步记录时取接管时刻。</summary>
    public long? GapFromTs { get; init; }
    /// <summary>可能缺失时间窗口终点：新主机首次写入运行库的时间；首次写入前为空表示窗口仍开放。</summary>
    public long? GapToTs { get; init; }
    public long? FirstWriteTs { get; init; }
    public string? FirstWriteTable { get; init; }
    public long? FirstWriteWatermark { get; init; }
}

/// <summary>
/// 接管的本地持久化日志。写入频率低（只在升主与升主后首次写入时），采用整文件原子替换。
/// </summary>
public sealed class HaTakeoverJournal(string stateDir, ILogger? logger = null)
{
    public const int MaxRecords = 50;
    private readonly object _gate = new();
    private readonly string _path = Path.Combine(stateDir, "takeover-log.json");
    private readonly List<HaTakeoverRecord> _records = [];
    private long _nextId = 1;

    public HaTakeoverJournal Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return this;
                var loaded = JsonSerializer.Deserialize<List<HaTakeoverRecord>>(File.ReadAllText(_path), HaReplication.Json) ?? [];
                _records.AddRange(loaded.TakeLast(MaxRecords));
                foreach (var record in _records)
                    if (long.TryParse(record.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                        _nextId = Math.Max(_nextId, id + 1);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _records.Clear();
                logger?.LogWarning(ex, "读取接管记录失败，按空记录启动");
            }
            return this;
        }
    }

    public IReadOnlyList<HaTakeoverRecord> Records
    {
        get { lock (_gate) return _records.ToArray(); }
    }

    public HaTakeoverRecord? Find(string id)
    {
        lock (_gate) return _records.Find(x => string.Equals(x.Id, id, StringComparison.Ordinal));
    }

    public HaTakeoverRecord? PendingFirstWrite
    {
        get { lock (_gate) return _records.Count > 0 && _records[^1].FirstWriteTs is null ? _records[^1] : null; }
    }

    public HaTakeoverRecord Record(HaTakeoverRecord record)
    {
        lock (_gate)
        {
            var stored = record with { Id = _nextId.ToString(CultureInfo.InvariantCulture) };
            _nextId++;
            _records.Add(stored);
            while (_records.Count > MaxRecords) _records.RemoveAt(0);
            Save();
            return stored;
        }
    }

    /// <summary>记录新主机首次写入运行库的时间；只补最新一条尚未写入的记录。</summary>
    public bool RecordFirstWrite(long ts, string table, long watermark)
    {
        lock (_gate)
        {
            if (_records.Count == 0) return false;
            var last = _records[^1];
            if (last.FirstWriteTs is not null) return false;
            _records[^1] = last with
            {
                FirstWriteTs = ts,
                FirstWriteTable = table,
                FirstWriteWatermark = watermark,
                GapToTs = ts
            };
            Save();
            return true;
        }
    }

    private void Save()
    {
        try
        {
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_records, HaReplication.Json));
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "写接管记录失败");
        }
    }
}