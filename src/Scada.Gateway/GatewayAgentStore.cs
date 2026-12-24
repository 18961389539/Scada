using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scada.Core.Models;

namespace Scada.Gateway;

public sealed record GatewaySpoolStatus(Guid StreamId, long PendingBatches, long PendingBytes, long? OldestTs, long LastAcknowledged, long NextSequence);
public sealed record GatewayPendingTelemetry(long Sequence, string Json, string Sha256, GatewayTelemetry Packet, IReadOnlyList<long>? SkippedSequences = null);
public sealed record GatewayStoredCommand(GatewayCommand Command, string State, string? ProtectedExecutionToken, GatewayCommandResult? Result, bool Reported);
public sealed class GatewaySpoolFullException(string message) : IOException(message);

// This file belongs to one gateway installation. Packet sequences and command tombstones survive restart.
public sealed class GatewayAgentStore
{
    private const int ApplicationId = 0x53434757;
    private const int SchemaVersion = 3;
    private const int WriteAttempts = 8;
    private const int WriteRetryDelayMs = 20;
    private const string UploadLaneRealtime = "realtime";
    private const string UploadLaneBackfill = "backfill";
    private static readonly TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(30);
    // One gate per database file: several store instances in one process must not race for the SQLite write lock.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> WriteGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path, _connectionString;
    private readonly long _maxPendingBytes;
    private readonly int _maxCommands;
    private readonly GatewayUploadBudgetOptions _uploadBudget;
    private readonly SemaphoreSlim _writeGate;
    private readonly object _diskLock = new();
    private long _lastFlowBucket, _diskCheckedTick = long.MinValue, _diskFree, _diskTotal;
    public Guid StreamId { get; }

    private sealed record RecoveryRunRow(long Id, long StartedTs, long? CompletedTs, long InitialBatches, long InitialBytes,
        long TotalBatches, long TotalBytes, long RecoveredBatches, long RecoveredBytes, long? LastAckTs);

    public GatewayAgentStore(string path, long maxPendingBytes = 256L * 1024 * 1024, int maxCommands = 100_000,
        GatewayUploadBudgetOptions? uploadBudget = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("网关存储路径不能为空", nameof(path));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPendingBytes, 1024);
        if (maxCommands is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(maxCommands));
        _uploadBudget = uploadBudget ?? new GatewayUploadBudgetOptions();
        _uploadBudget.Validate();
        _path = Path.GetFullPath(path); _maxPendingBytes = maxPendingBytes; _maxCommands = maxCommands;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = 5 }.ToString();
        _writeGate = WriteGates.GetOrAdd(_path, _ => new SemaphoreSlim(1, 1));
        StreamId = Initialize();
    }

    private Guid Initialize()
    {
        if (!_writeGate.Wait(WriteLockTimeout)) throw new TimeoutException("网关存储初始化等待写入锁超时");
        try
        {
            using var db = Open();
            var existingApp = AsInt(Scalar(db, null, "PRAGMA application_id")); var existingVersion = AsInt(Scalar(db, null, "PRAGMA user_version"));
            if (existingApp != 0 && existingApp != ApplicationId || existingVersion is < 0 or > SchemaVersion || existingVersion != 0 && existingApp != ApplicationId
                || existingVersion == 0 && AsLong(Scalar(db, null, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")) != 0)
                throw new InvalidDataException("此文件不是受支持的网关存储，未进行修改");
            Execute(db, null, "PRAGMA journal_mode=WAL");
            using var tx = BeginWrite(db);
            var app = AsInt(Scalar(db, tx, "PRAGMA application_id")); var version = AsInt(Scalar(db, tx, "PRAGMA user_version"));
            if (app != 0 && app != ApplicationId || version is < 0 or > SchemaVersion || version != 0 && app != ApplicationId) throw new InvalidDataException("此文件不是受支持的网关存储，未进行修改");
            if (version == 0)
            {
                if (AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")) != 0)
                    throw new InvalidDataException("网关存储路径指向已有数据库，未进行修改");
                Execute(db, tx, $"""
                    CREATE TABLE Meta (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                    CREATE TABLE Outbox (Sequence INTEGER PRIMARY KEY, DeviceId INTEGER NOT NULL, Revision TEXT NOT NULL,
                        CreatedTs INTEGER NOT NULL, Payload TEXT NOT NULL, Bytes INTEGER NOT NULL, Sha256 TEXT NOT NULL);
                    CREATE TABLE CommandJournal (Id TEXT PRIMARY KEY, Body TEXT NOT NULL, BodyHash TEXT NOT NULL, State TEXT NOT NULL,
                        ExpiresTs INTEGER NOT NULL, ProtectedToken TEXT NULL, Result TEXT NULL, Reported INTEGER NOT NULL DEFAULT 0);
                    CREATE TABLE SpoolFlow (BucketTs INTEGER PRIMARY KEY, AddedBytes INTEGER NOT NULL, AckedBytes INTEGER NOT NULL,
                        AddedBatches INTEGER NOT NULL, AckedBatches INTEGER NOT NULL);
                    CREATE TABLE PauseIntervals (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartTs INTEGER NOT NULL, ResumedFirstSampleTs INTEGER NULL,
                        Reason TEXT NOT NULL, PendingBytesAtStart INTEGER NOT NULL, PendingBatchesAtStart INTEGER NOT NULL);
                    CREATE TABLE RecoveryRuns (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartedTs INTEGER NOT NULL, CompletedTs INTEGER NULL,
                        InitialBatches INTEGER NOT NULL, InitialBytes INTEGER NOT NULL, TotalBatches INTEGER NOT NULL, TotalBytes INTEGER NOT NULL,
                        RecoveredBatches INTEGER NOT NULL DEFAULT 0, RecoveredBytes INTEGER NOT NULL DEFAULT 0, LastAckTs INTEGER NULL);
                    CREATE TABLE Quarantine (Id INTEGER PRIMARY KEY AUTOINCREMENT, Sequence INTEGER NOT NULL, Payload TEXT NOT NULL, Sha256 TEXT NOT NULL,
                        Error TEXT NOT NULL, QuarantinedTs INTEGER NOT NULL, ResolvedTs INTEGER NULL, Resolution TEXT NULL);
                    CREATE TABLE LaneFlow (BucketTs INTEGER NOT NULL, Lane TEXT NOT NULL, Batches INTEGER NOT NULL, Bytes INTEGER NOT NULL,
                        PRIMARY KEY(BucketTs, Lane));
                    """);
                Execute(db, tx, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version={SchemaVersion}");
                SetMeta(db, tx, "StreamId", Guid.NewGuid().ToString("D")); SetMeta(db, tx, "NextSequence", "1");
                SetMeta(db, tx, "PendingBytes", "0"); SetMeta(db, tx, "LastAcknowledged", "0");
            }
            else if (version < SchemaVersion)
            {
                // v1/v2 → v3：只新增补传恢复进度、本地异常隔离与实时/补传分流统计表，既有 Outbox 与命令日志原样保留。
                Execute(db, tx, """
                    CREATE TABLE IF NOT EXISTS SpoolFlow (BucketTs INTEGER PRIMARY KEY, AddedBytes INTEGER NOT NULL, AckedBytes INTEGER NOT NULL,
                        AddedBatches INTEGER NOT NULL, AckedBatches INTEGER NOT NULL);
                    CREATE TABLE IF NOT EXISTS PauseIntervals (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartTs INTEGER NOT NULL, ResumedFirstSampleTs INTEGER NULL,
                        Reason TEXT NOT NULL, PendingBytesAtStart INTEGER NOT NULL, PendingBatchesAtStart INTEGER NOT NULL);
                    CREATE TABLE IF NOT EXISTS RecoveryRuns (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartedTs INTEGER NOT NULL, CompletedTs INTEGER NULL,
                        InitialBatches INTEGER NOT NULL, InitialBytes INTEGER NOT NULL, TotalBatches INTEGER NOT NULL, TotalBytes INTEGER NOT NULL,
                        RecoveredBatches INTEGER NOT NULL DEFAULT 0, RecoveredBytes INTEGER NOT NULL DEFAULT 0, LastAckTs INTEGER NULL);
                    CREATE TABLE IF NOT EXISTS Quarantine (Id INTEGER PRIMARY KEY AUTOINCREMENT, Sequence INTEGER NOT NULL, Payload TEXT NOT NULL, Sha256 TEXT NOT NULL,
                        Error TEXT NOT NULL, QuarantinedTs INTEGER NOT NULL, ResolvedTs INTEGER NULL, Resolution TEXT NULL);
                    CREATE TABLE IF NOT EXISTS LaneFlow (BucketTs INTEGER NOT NULL, Lane TEXT NOT NULL, Batches INTEGER NOT NULL, Bytes INTEGER NOT NULL,
                        PRIMARY KEY(BucketTs, Lane));
                    """);
                Execute(db, tx, $"PRAGMA user_version={SchemaVersion}");
            }
            var streamId = Guid.Parse(Meta(db, tx, "StreamId")); tx.Commit(); return streamId;
        }
        finally { _writeGate.Release(); }
    }

    public GatewayProcessLease AcquireProcessLease() => new(this, new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));

    public Task<long> AppendAsync(int deviceId, string revision, IReadOnlyList<TagValue> values, CancellationToken ct = default)
    {
        ValidateBatch(deviceId, revision, values); ct.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(InWriteTransaction((db, tx) =>
            {
                ct.ThrowIfCancellationRequested();
                var sequence = Number(db, tx, "NextSequence");
                var now = ScadaTime.NowMs();
                var json = JsonSerializer.Serialize(new GatewayTelemetry(GatewayProtocol.Version, StreamId, sequence, deviceId, revision, now, values), GatewayProtocol.Json);
                var bytes = Encoding.UTF8.GetByteCount(json); var pending = Number(db, tx, "PendingBytes");
                if (bytes > _maxPendingBytes - pending) throw new GatewaySpoolFullException("网关持久队列已满，采集暂停；已保存数据不会被自动丢弃");
                Execute(db, tx, "INSERT INTO Outbox VALUES ($seq,$device,$revision,$ts,$payload,$bytes,$hash)",
                    ("$seq", sequence), ("$device", deviceId), ("$revision", revision), ("$ts", now), ("$payload", json), ("$bytes", bytes), ("$hash", Hash(json)));
                SetMeta(db, tx, "NextSequence", checked(sequence + 1).ToString(CultureInfo.InvariantCulture));
                SetMeta(db, tx, "PendingBytes", checked(pending + bytes).ToString(CultureInfo.InvariantCulture));
                AddFlow(db, tx, now, bytes, 0);
                // 恢复进行期间继续落盘的新批次也计入本轮补传目标，剩余量 = 目标 − 已确认。
                Execute(db, tx, "UPDATE RecoveryRuns SET TotalBatches=TotalBatches+1, TotalBytes=TotalBytes+$bytes WHERE CompletedTs IS NULL", ("$bytes", bytes));
                // 恢复后首条成功落盘样本关闭存储暂停区间：区间终点明确取该样本的采样/提交时间。
                Execute(db, tx, "UPDATE PauseIntervals SET ResumedFirstSampleTs=MAX(StartTs,$ts) WHERE ResumedFirstSampleTs IS NULL", ("$ts", now));
                PruneFlow(db, tx, now);
                ct.ThrowIfCancellationRequested(); return sequence;
            }));
        }
        catch (GatewaySpoolFullException) { TryRecordPause("queue_full"); throw; }
        catch (Exception ex) when (ex is SqliteException or IOException) { TryRecordPause("storage_error"); throw; }
    }

    public Task<GatewayPendingTelemetry?> PeekAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            long sequence; string json, sha256;
            using (var db = Open())
            using (var command = Command(db, null, "SELECT Sequence,Payload,Sha256 FROM Outbox ORDER BY Sequence LIMIT 1"))
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read()) return Task.FromResult<GatewayPendingTelemetry?>(null);
                sequence = reader.GetInt64(0); json = reader.GetString(1); sha256 = reader.GetString(2);
            }
            string? error = null; GatewayTelemetry? packet = null;
            try
            {
                if (Hash(json) != sha256) error = "数据校验失败：内容摘要不匹配";
                else
                {
                    packet = JsonSerializer.Deserialize<GatewayTelemetry>(json, GatewayProtocol.Json);
                    if (packet is null) error = "数据包为空";
                    else if (packet.StreamId != StreamId) error = "数据流标识不匹配";
                    else if (packet.Sequence != sequence) error = "数据序号与队列位置不一致";
                }
            }
            catch (JsonException) { error = "数据包无法解析"; }
            if (error is not null)
            {
                // 队首异常包隔离到 Quarantine，不再让整条队列永久卡死；序号以跳过清单随下一个正常包显式上报中心。
                QuarantineHead(sequence, json, sha256, error, ct);
                continue;
            }
            return Task.FromResult<GatewayPendingTelemetry?>(new(sequence, json, sha256, packet!, ReadSkippedSequences()));
        }
        throw new InvalidDataException("网关队列中异常数据包过多，已隔离首批后停止继续读取");
    }

    private void QuarantineHead(long sequence, string payload, string sha256, string error, CancellationToken ct)
    {
        InWriteTransaction<object?>((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var head = Scalar(db, tx, "SELECT Sequence FROM Outbox ORDER BY Sequence LIMIT 1");
            if (head is null || AsLong(head) != sequence) return null; // 另一写入者已处理队首，重新读取即可
            var bytes = AsLong(Scalar(db, tx, "SELECT Bytes FROM Outbox WHERE Sequence=$seq", ("$seq", sequence)));
            Execute(db, tx, "DELETE FROM Outbox WHERE Sequence=$seq", ("$seq", sequence));
            SetMeta(db, tx, "PendingBytes", Math.Max(0, Number(db, tx, "PendingBytes") - bytes).ToString(CultureInfo.InvariantCulture));
            var now = ScadaTime.NowMs();
            Execute(db, tx, "INSERT INTO Quarantine (Sequence,Payload,Sha256,Error,QuarantinedTs) VALUES ($seq,$payload,$hash,$error,$ts)",
                ("$seq", sequence), ("$payload", payload), ("$hash", sha256), ("$error", error), ("$ts", now));
            var skipped = ParseSkipped(ReadMetaOrNull(db, tx, "SkippedSequences"));
            if (!skipped.Contains(sequence)) skipped.Add(sequence);
            SetMeta(db, tx, "SkippedSequences", JsonSerializer.Serialize(skipped));
            Execute(db, tx, "UPDATE RecoveryRuns SET TotalBatches=MAX(0,TotalBatches-1), TotalBytes=MAX(0,TotalBytes-$bytes) WHERE CompletedTs IS NULL", ("$bytes", bytes));
            if (AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox")) == 0)
                Execute(db, tx, "UPDATE RecoveryRuns SET CompletedTs=$now WHERE CompletedTs IS NULL", ("$now", now));
            ct.ThrowIfCancellationRequested();
            return null;
        });
    }

    private List<long> ReadSkippedSequences()
    {
        using var db = Open();
        return ParseSkipped(ReadMetaOrNull(db, null, "SkippedSequences"));
    }

    private static List<long> ParseSkipped(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        try { return (JsonSerializer.Deserialize<List<long>>(raw) ?? []).Where(x => x > 0).Distinct().OrderBy(x => x).ToList(); }
        catch (JsonException) { return []; }
    }

    private static string? ReadMetaOrNull(SqliteConnection db, SqliteTransaction? tx, string key) =>
        Scalar(db, tx, "SELECT Value FROM Meta WHERE Key=$key", ("$key", key)) as string;

    public Task AcknowledgeAsync(GatewayAcknowledgement acknowledgement, CancellationToken ct = default)
    {
        if (acknowledgement.StreamId != StreamId || acknowledgement.Sequence < 1) throw new ArgumentException("确认不属于当前数据流");
        ct.ThrowIfCancellationRequested();
        InWriteTransaction<object?>((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var last = Number(db, tx, "LastAcknowledged"); if (acknowledgement.Sequence <= last) return null;
            using var command = Command(db, tx, "SELECT Sequence,Bytes FROM Outbox ORDER BY Sequence LIMIT 1");
            long sequence, bytes;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.GetInt64(0) != acknowledgement.Sequence) throw new InvalidOperationException("确认必须匹配队首数据包，不能跳过未确认数据");
                sequence = reader.GetInt64(0); bytes = reader.GetInt64(1);
            }
            Execute(db, tx, "DELETE FROM Outbox WHERE Sequence=$seq", ("$seq", sequence));
            SetMeta(db, tx, "PendingBytes", checked(Number(db, tx, "PendingBytes") - bytes).ToString(CultureInfo.InvariantCulture));
            SetMeta(db, tx, "LastAcknowledged", sequence.ToString(CultureInfo.InvariantCulture));
            // 只有确认了正常数据包才清除跳过清单；错误确认/失败重试都会保留隔离序号供下次请求重发。
            Execute(db, tx, "DELETE FROM Meta WHERE Key='SkippedSequences'");
            var now = ScadaTime.NowMs(); AddFlow(db, tx, now, 0, bytes);
            var activeRun = Scalar(db, tx, "SELECT Id FROM RecoveryRuns WHERE CompletedTs IS NULL ORDER BY Id DESC LIMIT 1");
            AddLaneFlow(db, tx, now, activeRun is null ? UploadLaneRealtime : UploadLaneBackfill, bytes);
            if (activeRun is not null)
            {
                var runId = AsLong(activeRun);
                Execute(db, tx, "UPDATE RecoveryRuns SET RecoveredBatches=RecoveredBatches+1, RecoveredBytes=RecoveredBytes+$bytes, LastAckTs=$now WHERE Id=$id",
                    ("$id", runId), ("$bytes", bytes), ("$now", now));
                if (AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox")) == 0)
                    Execute(db, tx, "UPDATE RecoveryRuns SET CompletedTs=$now WHERE Id=$id", ("$id", runId), ("$now", now));
            }
            PruneFlow(db, tx, now);
            ct.ThrowIfCancellationRequested(); return null;
        });
        return Task.CompletedTask;
    }

    public Task<GatewaySpoolStatus> StatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var count = AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox")); var oldest = Scalar(db, tx, "SELECT MIN(CreatedTs) FROM Outbox");
        return Task.FromResult(new GatewaySpoolStatus(StreamId, count, Number(db, tx, "PendingBytes"), oldest is DBNull ? null : AsLong(oldest), Number(db, tx, "LastAcknowledged"), Number(db, tx, "NextSequence")));
    }

    public Task<long?> EnsureRecoveryRunAsync(long? nowMs = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = nowMs ?? ScadaTime.NowMs();
        return Task.FromResult(InWriteTransaction<long?>((db, tx) =>
        {
            var active = Scalar(db, tx, "SELECT Id FROM RecoveryRuns WHERE CompletedTs IS NULL ORDER BY Id DESC LIMIT 1");
            if (active is not null) return AsLong(active);
            var count = AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox"));
            if (count == 0) return null;
            var bytes = Number(db, tx, "PendingBytes");
            Execute(db, tx, "INSERT INTO RecoveryRuns (StartedTs,InitialBatches,InitialBytes,TotalBatches,TotalBytes) VALUES ($ts,$b,$by,$b,$by)",
                ("$ts", now), ("$b", count), ("$by", bytes));
            return AsLong(Scalar(db, tx, "SELECT last_insert_rowid()"));
        }));
    }

    public Task<bool> HasActiveRecoveryRunAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open();
        return Task.FromResult(AsLong(Scalar(db, null, "SELECT COUNT(*) FROM RecoveryRuns WHERE CompletedTs IS NULL")) > 0);
    }

    public Task<GatewayBackfillProgress> GetBackfillProgressAsync(long? nowMs = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = nowMs ?? ScadaTime.NowMs();
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var pendingBatches = AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox"));
        var pendingBytes = Number(db, tx, "PendingBytes");
        var active = ReadRecoveryRun(db, tx, activeOnly: true);
        var latest = active ?? ReadRecoveryRun(db, tx, activeOnly: false);
        var lane = ReadLaneStats(db, tx, now, 60);
        var budget = GatewayUploadBudgetPolicy.Status(_uploadBudget, null);

        string state; long initialBatches = 0, initialBytes = 0, totalBatches = 0, totalBytes = 0, recoveredBatches = 0, recoveredBytes = 0;
        long? startedTs = null, completedTs = null, lastAckTs = null;
        if (active is not null)
        {
            state = GatewayRecoveryStates.Recovering;
            initialBatches = active.InitialBatches; initialBytes = active.InitialBytes;
            totalBatches = Math.Max(active.TotalBatches, active.RecoveredBatches + pendingBatches);
            totalBytes = Math.Max(active.TotalBytes, active.RecoveredBytes + pendingBytes);
            recoveredBatches = active.RecoveredBatches; recoveredBytes = active.RecoveredBytes;
            startedTs = active.StartedTs; lastAckTs = active.LastAckTs;
        }
        else if (pendingBatches > 0)
        {
            state = GatewayRecoveryStates.Waiting;
            totalBatches = pendingBatches; totalBytes = pendingBytes;
        }
        else if (latest is not null && latest.CompletedTs is long done)
        {
            state = GatewayRecoveryStates.Completed;
            initialBatches = latest.InitialBatches; initialBytes = latest.InitialBytes;
            totalBatches = latest.TotalBatches; totalBytes = latest.TotalBytes;
            recoveredBatches = latest.RecoveredBatches; recoveredBytes = latest.RecoveredBytes;
            startedTs = latest.StartedTs; completedTs = done; lastAckTs = latest.LastAckTs;
        }
        else state = GatewayRecoveryStates.Idle;

        var progress = totalBatches > 0 ? Math.Round(Math.Clamp((double)recoveredBatches / totalBatches, 0, 1), 4)
            : state == GatewayRecoveryStates.Completed ? 1 : 0;
        double bytesRate = 0, batchesRate = 0; var source = "none";
        if (state is GatewayRecoveryStates.Recovering or GatewayRecoveryStates.Waiting)
        {
            if (lane.BackfillBytes > 0 && lane.WindowSeconds > 0)
            {
                bytesRate = Math.Round((double)lane.BackfillBytes / lane.WindowSeconds, 4);
                batchesRate = Math.Round((double)lane.BackfillBatches / lane.WindowSeconds, 4);
                source = "measured";
            }
            else
            {
                // 尚无实测确认吞吐时按补传预算估算 ETA，页面仍能给出预计恢复时间。
                var avgBatchBytes = pendingBatches > 0 ? (double)pendingBytes / pendingBatches : 1;
                if (budget.EffectiveBackfillBytesPerSecond > 0)
                {
                    bytesRate = budget.EffectiveBackfillBytesPerSecond;
                    batchesRate = bytesRate / Math.Max(1, avgBatchBytes);
                    source = "budget";
                }
                else if (budget.EffectiveBackfillIntervalMs > 0)
                {
                    bytesRate = avgBatchBytes * 1000d / budget.EffectiveBackfillIntervalMs;
                    batchesRate = 1000d / budget.EffectiveBackfillIntervalMs;
                    source = "budget";
                }
                else if (pendingBatches > 0)
                {
                    bytesRate = Math.Max(1, pendingBytes); batchesRate = pendingBatches; source = "budget";
                }
            }
        }
        long? remainingSeconds = null, completionTs = null;
        if ((state is GatewayRecoveryStates.Recovering or GatewayRecoveryStates.Waiting) && pendingBytes > 0 && bytesRate > 0)
        {
            var seconds = pendingBytes / bytesRate;
            remainingSeconds = seconds >= 3_153_600_000d ? 3_153_600_000L : Math.Max(1, (long)Math.Ceiling(seconds));
            completionTs = remainingSeconds.Value >= (long.MaxValue - now) / 1000L ? long.MaxValue : now + remainingSeconds.Value * 1000L;
        }
        return Task.FromResult(new GatewayBackfillProgress(state, initialBatches, initialBytes, totalBatches, totalBytes,
            recoveredBatches, recoveredBytes, pendingBatches, pendingBytes, progress, bytesRate, batchesRate,
            remainingSeconds, completionTs, source, startedTs, completedTs, lastAckTs));
    }

    public Task<GatewayUploadLaneStats> GetUploadLaneStatsAsync(int windowSeconds = 60, long? nowMs = null, CancellationToken ct = default)
    {
        if (windowSeconds is < 1 or > 3600) throw new ArgumentOutOfRangeException(nameof(windowSeconds));
        ct.ThrowIfCancellationRequested();
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        return Task.FromResult(ReadLaneStats(db, tx, nowMs ?? ScadaTime.NowMs(), windowSeconds));
    }

    public Task<GatewayQuarantineStatus> GetQuarantineStatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open();
        using var command = Command(db, null, "SELECT COUNT(*), COALESCE(SUM(CASE WHEN ResolvedTs IS NULL THEN 1 ELSE 0 END),0), MIN(CASE WHEN ResolvedTs IS NULL THEN QuarantinedTs END) FROM Quarantine");
        using var reader = command.ExecuteReader(); reader.Read();
        var total = AsInt(reader.GetInt64(0)); var open = AsInt(reader.GetInt64(1)); long? oldest = reader.IsDBNull(2) ? null : reader.GetInt64(2);
        return Task.FromResult(new GatewayQuarantineStatus(open, total, oldest));
    }

    public Task<IReadOnlyList<GatewayQuarantineItem>> ListQuarantineAsync(int limit = 100, CancellationToken ct = default)
    {
        if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
        ct.ThrowIfCancellationRequested(); using var db = Open();
        using var command = Command(db, null, "SELECT Id,Sequence,Payload,Sha256,Error,QuarantinedTs,ResolvedTs,Resolution FROM Quarantine ORDER BY Id DESC LIMIT $limit", ("$limit", limit));
        using var reader = command.ExecuteReader(); var list = new List<GatewayQuarantineItem>();
        while (reader.Read())
            list.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetInt64(6), reader.IsDBNull(7) ? null : reader.GetString(7)));
        return Task.FromResult<IReadOnlyList<GatewayQuarantineItem>>(list);
    }

    public Task<bool> ResolveQuarantineAsync(long id, string resolution, long? nowMs = null, CancellationToken ct = default)
    {
        if (id < 1) throw new ArgumentOutOfRangeException(nameof(id));
        if (string.IsNullOrWhiteSpace(resolution) || resolution.Length > 200) throw new ArgumentException("隔离数据包处理说明须为 1～200 个字符", nameof(resolution));
        ct.ThrowIfCancellationRequested();
        var now = nowMs ?? ScadaTime.NowMs();
        var changed = InWriteTransaction((db, tx) => Execute(db, tx, "UPDATE Quarantine SET ResolvedTs=$now,Resolution=$resolution WHERE Id=$id AND ResolvedTs IS NULL",
            ("$id", id), ("$now", now), ("$resolution", resolution.Trim())));
        return Task.FromResult(changed > 0);
    }

    private static RecoveryRunRow? ReadRecoveryRun(SqliteConnection db, SqliteTransaction tx, bool activeOnly)
    {
        var where = activeOnly ? "WHERE CompletedTs IS NULL " : "";
        using var command = Command(db, tx, $"SELECT Id,StartedTs,CompletedTs,InitialBatches,InitialBytes,TotalBatches,TotalBytes,RecoveredBatches,RecoveredBytes,LastAckTs FROM RecoveryRuns {where}ORDER BY Id DESC LIMIT 1");
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4),
            reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8), reader.IsDBNull(9) ? null : reader.GetInt64(9));
    }

    private static GatewayUploadLaneStats ReadLaneStats(SqliteConnection db, SqliteTransaction tx, long now, int windowSeconds)
    {
        var windowStart = now - windowSeconds * 1000L;
        using var command = Command(db, tx,
            "SELECT BucketTs,Lane,SUM(Batches),SUM(Bytes) FROM LaneFlow WHERE BucketTs >= $cutoff GROUP BY BucketTs,Lane ORDER BY BucketTs",
            ("$cutoff", windowStart - 1000));
        using var reader = command.ExecuteReader();
        long realtimeBatches = 0, realtimeBytes = 0, backfillBatches = 0, backfillBytes = 0; long? first = null;
        while (reader.Read())
        {
            var bucket = reader.GetInt64(0); if (bucket + 1000 <= windowStart) continue;
            first ??= bucket;
            var batches = reader.GetInt64(2); var bytes = reader.GetInt64(3);
            if (reader.GetString(1) == UploadLaneBackfill) { backfillBatches += batches; backfillBytes += bytes; }
            else { realtimeBatches += batches; realtimeBytes += bytes; }
        }
        if (first is null) return new GatewayUploadLaneStats(windowSeconds, 0, 0, 0, 0, null);
        var span = Math.Clamp((now - Math.Max(windowStart, first.Value)) / 1000L, 1L, windowSeconds);
        return new GatewayUploadLaneStats(span, realtimeBatches, realtimeBytes, backfillBatches, backfillBytes, first);
    }

    public Task<GatewayFlowSummary> GetFlowSummaryAsync(int windowMinutes = GatewaySpoolHealthEvaluator.RateWindowMinutes, long? nowMs = null, CancellationToken ct = default)
    {
        if (windowMinutes is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(windowMinutes));
        ct.ThrowIfCancellationRequested();
        var now = nowMs ?? ScadaTime.NowMs(); var window = windowMinutes * 60L; var windowStart = now - window * 1000L;
        using var db = Open();
        using var command = Command(db, null, "SELECT BucketTs,AddedBytes,AckedBytes,AddedBatches,AckedBatches FROM SpoolFlow WHERE BucketTs > $cutoff ORDER BY BucketTs", ("$cutoff", windowStart - 60_000));
        using var reader = command.ExecuteReader();
        long added = 0, acked = 0; int addedBatches = 0, ackedBatches = 0; long? first = null;
        while (reader.Read())
        {
            var bucket = reader.GetInt64(0); if (bucket + 60_000 <= windowStart) continue;
            first ??= bucket; added += reader.GetInt64(1); acked += reader.GetInt64(2);
            addedBatches += reader.GetInt32(3); ackedBatches += reader.GetInt32(4);
        }
        if (first is null) return Task.FromResult(new GatewayFlowSummary(window, 0, 0, 0, 0, null));
        // 分钟桶至少有 60 秒粒度；最早桶较新时按实际跨度计，避免把一分钟内的一次写入摊成 15 分钟。
        var span = Math.Clamp((now - Math.Max(windowStart, first.Value)) / 1000L, 60L, window);
        return Task.FromResult(new GatewayFlowSummary(span, added, acked, addedBatches, ackedBatches, first));
    }

    public Task<IReadOnlyList<GatewayPauseInterval>> ListPauseIntervalsAsync(int limit = 100, CancellationToken ct = default)
    {
        if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
        ct.ThrowIfCancellationRequested(); using var db = Open();
        using var command = Command(db, null, "SELECT Id,StartTs,ResumedFirstSampleTs,Reason,PendingBytesAtStart,PendingBatchesAtStart FROM PauseIntervals ORDER BY Id DESC LIMIT $limit", ("$limit", limit));
        using var reader = command.ExecuteReader(); var list = new List<GatewayPauseInterval>();
        while (reader.Read())
            list.Add(new GatewayPauseInterval(reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5)));
        return Task.FromResult<IReadOnlyList<GatewayPauseInterval>>(list);
    }

    public Task<GatewayCommandJournalStatus> GetCommandJournalStatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open();
        using var command = Command(db, null, "SELECT COUNT(*), COALESCE(SUM(CASE WHEN Result IS NOT NULL AND Reported=0 THEN 1 ELSE 0 END),0) FROM CommandJournal");
        using var reader = command.ExecuteReader(); reader.Read();
        return Task.FromResult(new GatewayCommandJournalStatus(AsInt(reader.GetInt64(0)), AsInt(reader.GetInt64(1)), _maxCommands));
    }

    public GatewayDiskSpace GetDiskSpace()
    {
        lock (_diskLock)
        {
            var tick = Environment.TickCount64;
            if (_diskCheckedTick != long.MinValue && tick >= _diskCheckedTick && tick - _diskCheckedTick < 5000)
                return new GatewayDiskSpace(_diskFree, _diskTotal);
            _diskCheckedTick = tick;
            try
            {
                var root = Path.GetPathRoot(_path);
                if (string.IsNullOrEmpty(root)) { _diskFree = _diskTotal = 0; return GatewayDiskSpace.Unknown; }
                var info = new DriveInfo(root);
                if (!info.IsReady) { _diskFree = _diskTotal = 0; return GatewayDiskSpace.Unknown; }
                _diskFree = Math.Max(0, info.AvailableFreeSpace); _diskTotal = Math.Max(0, info.TotalSize);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { _diskFree = 0; _diskTotal = 0; }
            return new GatewayDiskSpace(_diskFree, _diskTotal);
        }
    }

    public async Task<GatewayStorageReport> GetStorageReportAsync(GatewayCapacityThresholds? limits = null, long? nowMs = null, CancellationToken ct = default, GatewayUploadBudgetStatus? uploadBudget = null)
    {
        limits ??= new GatewayCapacityThresholds();
        var now = nowMs ?? ScadaTime.NowMs();
        var status = await StatusAsync(ct).ConfigureAwait(false);
        var flow = await GetFlowSummaryAsync(GatewaySpoolHealthEvaluator.RateWindowMinutes, now, ct).ConfigureAwait(false);
        var pauses = await ListPauseIntervalsAsync(100, ct).ConfigureAwait(false);
        var commands = await GetCommandJournalStatusAsync(ct).ConfigureAwait(false);
        var backfill = await GetBackfillProgressAsync(now, ct).ConfigureAwait(false);
        var lanes = await GetUploadLaneStatsAsync(60, now, ct).ConfigureAwait(false);
        var quarantine = await GetQuarantineStatusAsync(ct).ConfigureAwait(false);
        uploadBudget ??= GatewayUploadBudgetPolicy.Status(_uploadBudget, null);
        return GatewaySpoolHealthEvaluator.Evaluate(status, _maxPendingBytes, flow, commands, pauses, GetDiskSpace(), limits, now,
            backfill, lanes, uploadBudget, quarantine);
    }

    public Task SaveProtectedConfigurationAsync(string protectedConfiguration, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(protectedConfiguration) || protectedConfiguration.Length > 8 * 1024 * 1024) throw new ArgumentException("受保护配置为空或过大");
        ct.ThrowIfCancellationRequested();
        InWriteTransaction<object?>((db, tx) => { ct.ThrowIfCancellationRequested(); SetMeta(db, tx, "ProtectedConfiguration", protectedConfiguration); ct.ThrowIfCancellationRequested(); return null; });
        return Task.CompletedTask;
    }
    public Task<string?> LoadProtectedConfigurationAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open();
        return Task.FromResult(Scalar(db, null, "SELECT Value FROM Meta WHERE Key='ProtectedConfiguration'") as string);
    }

    public Task<GatewayStoredCommand> ReserveCommandAsync(GatewayCommand request, long serverNowTs, CancellationToken ct = default)
    {
        ValidateCommand(request); ct.ThrowIfCancellationRequested();
        return Task.FromResult(InWriteTransaction((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var body = JsonSerializer.Serialize(request, GatewayProtocol.Json); var existing = ReadCommand(db, tx, request.Id);
            if (existing is not null)
            {
                if (Hash(JsonSerializer.Serialize(existing.Command, GatewayProtocol.Json)) != Hash(body)) throw new InvalidOperationException("相同命令 ID 的内容已变化");
                return existing;
            }
            if (AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM CommandJournal")) >= _maxCommands)
                throw new GatewaySpoolFullException("网关命令日志已满，拒绝新命令；已有执行记录不会被自动覆盖");
            var expired = request.ExpiresTs <= serverNowTs;
            var result = expired ? new GatewayCommandResult(GatewayCommandOutcome.NotSent, "命令到达网关时已经过期，未下发") : null;
            Execute(db, tx, "INSERT INTO CommandJournal (Id,Body,BodyHash,State,ExpiresTs,Result) VALUES ($id,$body,$hash,$state,$expires,$result)",
                ("$id", request.Id.ToString("D")), ("$body", body), ("$hash", Hash(body)), ("$state", expired ? "Completed" : "Reserved"), ("$expires", request.ExpiresTs),
                ("$result", result is null ? null : JsonSerializer.Serialize(result, GatewayProtocol.Json)));
            ct.ThrowIfCancellationRequested(); return new GatewayStoredCommand(request, expired ? "Completed" : "Reserved", null, result, false);
        }));
    }

    public Task<bool> MarkCommandStartedAsync(Guid id, string protectedExecutionToken, long serverNowTs, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(protectedExecutionToken) || protectedExecutionToken.Length > 16384) throw new ArgumentException("缺少受保护的执行授权");
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(InWriteTransaction((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var command = ReadCommand(db, tx, id) ?? throw new KeyNotFoundException("命令未预留");
            if (command.State != "Reserved") return false;
            if (command.Command.ExpiresTs <= serverNowTs)
            {
                var expired = new GatewayCommandResult(GatewayCommandOutcome.NotSent, "命令在执行前已经过期，未下发");
                Execute(db, tx, "UPDATE CommandJournal SET State='Completed',Result=$result WHERE Id=$id", ("$id", id.ToString("D")), ("$result", JsonSerializer.Serialize(expired, GatewayProtocol.Json)));
                return false;
            }
            Execute(db, tx, "UPDATE CommandJournal SET State='Started',ProtectedToken=$token WHERE Id=$id", ("$id", id.ToString("D")), ("$token", protectedExecutionToken));
            ct.ThrowIfCancellationRequested(); return true;
        }));
    }

    public Task CompleteCommandAsync(Guid id, GatewayCommandResult result, CancellationToken ct = default)
    {
        ValidateResult(result); ct.ThrowIfCancellationRequested();
        InWriteTransaction<object?>((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var command = ReadCommand(db, tx, id) ?? throw new KeyNotFoundException("命令不存在");
            if (command.Result is not null)
            {
                if (command.Result != result) throw new InvalidOperationException("命令已经有终态结果，不能覆盖");
                return null;
            }
            if (command.State != "Started") throw new InvalidOperationException("命令没有执行授权");
            Execute(db, tx, "UPDATE CommandJournal SET State=$state,Result=$result,Reported=0 WHERE Id=$id", ("$id", id.ToString("D")),
                ("$state", result.Outcome == GatewayCommandOutcome.Unknown ? "Unknown" : "Completed"), ("$result", JsonSerializer.Serialize(result, GatewayProtocol.Json)));
            ct.ThrowIfCancellationRequested(); return null;
        });
        return Task.CompletedTask;
    }

    public Task AbandonReservedCommandAsync(Guid id, string message, CancellationToken ct = default)
    {
        var result = new GatewayCommandResult(GatewayCommandOutcome.NotSent, message); ValidateResult(result); ct.ThrowIfCancellationRequested();
        InWriteTransaction<object?>((db, tx) =>
        {
            ct.ThrowIfCancellationRequested();
            var command = ReadCommand(db, tx, id) ?? throw new KeyNotFoundException("命令未预留");
            if (command.Result is not null) return null;
            if (command.State != "Reserved") throw new InvalidOperationException("已开始的命令不能归类为授权前取消");
            Execute(db, tx, "UPDATE CommandJournal SET State='Completed',Result=$result,Reported=0 WHERE Id=$id", ("$id", id.ToString("D")), ("$result", JsonSerializer.Serialize(result, GatewayProtocol.Json)));
            ct.ThrowIfCancellationRequested(); return null;
        });
        return Task.CompletedTask;
    }

    public Task<int> RecoverInterruptedCommandsAsync(GatewayProcessLease lease, CancellationToken ct = default)
    {
        lock (lease.Sync)
        {
            lease.Verify(this); ct.ThrowIfCancellationRequested();
            return Task.FromResult(InWriteTransaction((db, tx) =>
            {
                var unknown = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.Unknown, "网关在命令执行期间重启，执行结果未知；不会自动重发"), GatewayProtocol.Json);
                var notSent = JsonSerializer.Serialize(new GatewayCommandResult(GatewayCommandOutcome.NotSent, "网关在执行授权落盘前重启，命令未下发"), GatewayProtocol.Json);
                var count = Execute(db, tx, "UPDATE CommandJournal SET State='Unknown',Result=$result,Reported=0 WHERE State='Started'", ("$result", unknown));
                count += Execute(db, tx, "UPDATE CommandJournal SET State='Completed',Result=$result,Reported=0 WHERE State='Reserved'", ("$result", notSent));
                ct.ThrowIfCancellationRequested(); return count;
            }));
        }
    }

    public Task<IReadOnlyList<GatewayStoredCommand>> UnreportedResultsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); using var db = Open(); using var command = Command(db, null, "SELECT Body,State,ProtectedToken,Result,Reported,BodyHash FROM CommandJournal WHERE Result IS NOT NULL AND Reported=0 ORDER BY ExpiresTs LIMIT 100");
        using var reader = command.ExecuteReader(); var results = new List<GatewayStoredCommand>();
        while (reader.Read()) results.Add(StoredCommand(reader)); return Task.FromResult<IReadOnlyList<GatewayStoredCommand>>(results);
    }
    public Task AcknowledgeCommandResultAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        InWriteTransaction<object?>((db, tx) => { Execute(db, tx, "UPDATE CommandJournal SET Reported=1 WHERE Id=$id AND Result IS NOT NULL", ("$id", id.ToString("D"))); return null; });
        return Task.CompletedTask;
    }

    public Task<int> PruneAcknowledgedCommandsAsync(long serverNowTs, int retentionDays = 7, CancellationToken ct = default)
    {
        if (serverNowTs < 1 || retentionDays is < 1 or > 365) throw new ArgumentException("命令日志保留参数无效");
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(InWriteTransaction((db, tx) => Execute(db, tx, "DELETE FROM CommandJournal WHERE Reported=1 AND Result IS NOT NULL AND ExpiresTs<$cutoff",
            ("$cutoff", serverNowTs - retentionDays * 86_400_000L))));
    }

    private void TryRecordPause(string reason)
    {
        try
        {
            InWriteTransaction<object?>((db, tx) =>
            {
                if (AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM PauseIntervals WHERE ResumedFirstSampleTs IS NULL")) > 0) return null;
                Execute(db, tx, "INSERT INTO PauseIntervals (StartTs,Reason,PendingBytesAtStart,PendingBatchesAtStart) VALUES ($ts,$reason,$bytes,$batches)",
                    ("$ts", ScadaTime.NowMs()), ("$reason", reason), ("$bytes", Number(db, tx, "PendingBytes")),
                    ("$batches", AsLong(Scalar(db, tx, "SELECT COUNT(*) FROM Outbox"))));
                return null;
            });
        }
        // 存储本身不可写（磁盘满/锁死）时无法再落暂停区间，采集故障态仍由调用方保持并重试。
        catch (Exception ex) when (ex is SqliteException or IOException) { }
    }

    private static void AddFlow(SqliteConnection db, SqliteTransaction tx, long ts, long addedBytes, long ackedBytes)
    {
        var bucket = ts - ts % 60_000;
        Execute(db, tx, """
            INSERT INTO SpoolFlow (BucketTs,AddedBytes,AckedBytes,AddedBatches,AckedBatches) VALUES ($bucket,$added,$acked,$addedBatch,$ackedBatch)
            ON CONFLICT(BucketTs) DO UPDATE SET AddedBytes=AddedBytes+excluded.AddedBytes, AckedBytes=AckedBytes+excluded.AckedBytes,
                AddedBatches=AddedBatches+excluded.AddedBatches, AckedBatches=AckedBatches+excluded.AckedBatches
            """, ("$bucket", bucket), ("$added", addedBytes), ("$acked", ackedBytes),
            ("$addedBatch", addedBytes > 0 ? 1 : 0), ("$ackedBatch", ackedBytes > 0 ? 1 : 0));
    }

    private static void AddLaneFlow(SqliteConnection db, SqliteTransaction tx, long ts, string lane, long bytes)
    {
        var bucket = ts - ts % 1000;
        Execute(db, tx, """
            INSERT INTO LaneFlow (BucketTs,Lane,Batches,Bytes) VALUES ($bucket,$lane,1,$bytes)
            ON CONFLICT(BucketTs,Lane) DO UPDATE SET Batches=Batches+1, Bytes=Bytes+excluded.Bytes
            """, ("$bucket", bucket), ("$lane", lane), ("$bytes", bytes));
    }

    private void PruneFlow(SqliteConnection db, SqliteTransaction tx, long now)
    {
        var bucket = now - now % 60_000;
        if (bucket == Interlocked.Exchange(ref _lastFlowBucket, bucket)) return;
        Execute(db, tx, "DELETE FROM SpoolFlow WHERE BucketTs < $cutoff", ("$cutoff", now - 2 * 3_600_000L));
        Execute(db, tx, "DELETE FROM LaneFlow WHERE BucketTs < $cutoff", ("$cutoff", now - 2 * 3_600_000L));
        Execute(db, tx, "DELETE FROM PauseIntervals WHERE ResumedFirstSampleTs IS NOT NULL AND Id NOT IN (SELECT Id FROM PauseIntervals ORDER BY Id DESC LIMIT 100)");
        Execute(db, tx, "DELETE FROM RecoveryRuns WHERE CompletedTs IS NOT NULL AND Id NOT IN (SELECT Id FROM RecoveryRuns ORDER BY Id DESC LIMIT 20)");
    }

    // Writes are serialized per database file inside this process and retried across processes:
    // SQLite reports BUSY/LOCKED (or READONLY while a WAL is being recovered) instead of queueing.
    private T InWriteTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (!_writeGate.Wait(WriteLockTimeout)) throw new TimeoutException("网关存储写入等待超时，另一个写入任务长时间未完成");
            try
            {
                using var db = Open();
                using var tx = BeginWrite(db);
                var result = work(db, tx);
                tx.Commit();
                return result;
            }
            catch (SqliteException ex) when (IsWriteContention(ex) && attempt < WriteAttempts)
            {
                // 争用来自进程外（另一个进程持有 SQLite 写锁）。重试前必须在 finally 里释放本地写锁，
                // 否则等待退避的这段时间会挡住本进程内其它写者，把一次跨进程争用放大成整条写入链阻塞。
            }
            finally
            {
                _writeGate.Release();
            }

            Thread.Sleep(WriteRetryDelayMs * (attempt + 1));
        }
    }

    private static SqliteTransaction BeginWrite(SqliteConnection db)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return db.BeginTransaction(deferred: false); }
            catch (SqliteException ex) when (IsWriteContention(ex) && attempt < WriteAttempts) { Thread.Sleep(WriteRetryDelayMs * (attempt + 1)); }
        }
    }

    private static bool IsWriteContention(SqliteException ex) => ex.SqliteErrorCode is 5 or 6 or 8;

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        try
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL"; command.ExecuteNonQuery(); return db;
        }
        catch { db.Dispose(); throw; }
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = db.CreateCommand(); command.Transaction = tx; command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value); return command;
    }
    private static object? Scalar(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    { using var command = Command(db, tx, sql, parameters); return command.ExecuteScalar(); }
    private static int Execute(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    { using var command = Command(db, tx, sql, parameters); return command.ExecuteNonQuery(); }
    private static string Meta(SqliteConnection db, SqliteTransaction tx, string key) => (string?)Scalar(db, tx, "SELECT Value FROM Meta WHERE Key=$key", ("$key", key)) ?? throw new InvalidDataException("网关存储元数据缺失");
    private static long Number(SqliteConnection db, SqliteTransaction tx, string key) => long.Parse(Meta(db, tx, key), CultureInfo.InvariantCulture);

    // SQLite 标量已经是整数。先按装箱类型取出，避免 Convert.ToInt64(object) 再按当前区域解释。
    private static long AsLong(object? value) => value switch
    {
        long number => number,
        int number => number,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
    };

    private static int AsInt(object? value) => value switch
    {
        int number => number,
        long number => checked((int)number),
        _ => Convert.ToInt32(value, CultureInfo.InvariantCulture)
    };
    private static void SetMeta(SqliteConnection db, SqliteTransaction tx, string key, string value) => Execute(db, tx, "INSERT INTO Meta VALUES($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value", ("$key", key), ("$value", value));
    private static GatewayStoredCommand? ReadCommand(SqliteConnection db, SqliteTransaction tx, Guid id)
    {
        using var command = Command(db, tx, "SELECT Body,State,ProtectedToken,Result,Reported,BodyHash FROM CommandJournal WHERE Id=$id", ("$id", id.ToString("D")));
        using var reader = command.ExecuteReader(); return reader.Read() ? StoredCommand(reader) : null;
    }
    private static GatewayStoredCommand StoredCommand(SqliteDataReader reader)
    {
        if (Hash(reader.GetString(0)) != reader.GetString(5)) throw new InvalidDataException("网关命令内容校验失败");
        return new(JsonSerializer.Deserialize<GatewayCommand>(reader.GetString(0), GatewayProtocol.Json) ?? throw new InvalidDataException("命令内容无效"), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : JsonSerializer.Deserialize<GatewayCommandResult>(reader.GetString(3), GatewayProtocol.Json), reader.GetBoolean(4));
    }
    private static void ValidateBatch(int deviceId, string revision, IReadOnlyList<TagValue> values)
    {
        if (deviceId < 1 || !GatewayProtocol.IsRevision(revision) || values is null || values.Count is < 1 or > GatewayProtocol.MaxValuesPerBatch
            || values.Any(x => x is null || x.TagId < 1 || !double.IsFinite(x.Value) || !Enum.IsDefined(x.Quality) || x.Ts < 1 || x.SourceTs is < 0 || x.Error?.Length > 1000)
            || values.Select(x => x.TagId).Distinct().Count() != values.Count) throw new ArgumentException("网关采集批次无效");
    }
    private static void ValidateCommand(GatewayCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Id == Guid.Empty || command.DeviceId < 1 || command.TagId < 1 || !GatewayProtocol.IsRevision(command.ConfigurationRevision)
            || command.CreatedTs < 1 || command.ExpiresTs <= command.CreatedTs || command.ExpiresTs - command.CreatedTs > 120_000
            || command.CorrelationId?.Length > 100
            || command.Text is null && !double.IsFinite(command.Value)
            || command.Text is { Length: 0 or > 4000 }) throw new ArgumentException("网关命令无效");
    }
    private static void ValidateResult(GatewayCommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Enum.IsDefined(result.Outcome) || string.IsNullOrWhiteSpace(result.Message) || result.Message.Length > 2000
            || result.ReadBack is double number && !double.IsFinite(number) || result.ReadBackText is { Length: > 4000 }) throw new ArgumentException("命令结果无效");
    }
}

public sealed class GatewayProcessLease : IDisposable
{
    internal object Sync { get; } = new();
    private readonly GatewayAgentStore _owner;
    private FileStream? _stream;
    internal GatewayProcessLease(GatewayAgentStore owner, FileStream stream) { _owner = owner; _stream = stream; }
    internal void Verify(GatewayAgentStore owner) { if (!ReferenceEquals(owner, _owner) || _stream is null) throw new InvalidOperationException("恢复命令需要当前网关进程的独占存储租约"); }
    public void Dispose() { lock (Sync) { _stream?.Dispose(); _stream = null; } }
}
