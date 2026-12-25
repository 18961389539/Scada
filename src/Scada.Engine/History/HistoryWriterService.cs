using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Core.Security;

namespace Scada.Engine.History;

/// <summary>历史写入服务运行观测：内存与暂存积压、明确损失、重试与恢复时间，用于对账与容量/故障演练。</summary>
public sealed record HistoryWriterDiagnostics(
    bool Degraded,
    long Accepted,
    long Stored,
    long PendingMemoryRecords,
    long PendingMemoryBytes,
    long PendingSpoolRecords,
    long PendingSpoolBytes,
    long Lost,
    long PeakMemoryRecords,
    long PeakMemoryBytes,
    long RetryAttempts,
    long RetryAttemptsLastMinute,
    long MaxRetryAttemptsPerMinute,
    long DbWriteFailures,
    long SpoolWriteFailures,
    long DrainBudgetStops,
    long Recoveries,
    long? DegradedSinceTs,
    long? LastRecoveredTs,
    long? LastRecoveryDurationMs,
    long Unaccounted,
    bool Balanced,
    long MemoryMaxRecords,
    long MemoryMaxBytes,
    long SpoolSpilledBatches,
    long SpoolDroppedBatches,
    long SpoolCorruptLines,
    long SpoolDeleteFailures,
    long SpoolPendingCorrections,
    // P1-7 故障注入可观测：磁盘写满/库文件损坏/机器时间回拨均有计数与告警，供验收与运维定位。
    long DiskFullFailures = 0,
    long CorruptDatabaseFailures = 0,
    long ClockRollbacks = 0,
    long MaxClockRollbackMs = 0);

public sealed class HistoryWriterService : BackgroundService
{
    // 样本尺寸估算（字节）：固定开销（时间戳/测点/值/质量/标记等）加字符串按 UTF-16 计。
    private const int SampleBaseBytes = 48;
    private readonly IRealtimeBus _bus;
    private readonly IRealtimeCache _cache;
    private readonly IConfigSnapshot _config;
    private readonly IHistoryStore _store;
    private readonly ScadaSettings _settings;
    private readonly HistorySpool _spool;
    private readonly HistoryLossLog? _lossLog;
    private readonly ILogger<HistoryWriterService> _logger;
    private readonly LivenessRegistry? _liveness;
    private readonly INodeRole _role;
    private readonly Func<long> _rawClock;
    private readonly object _clockGate = new();
    private long _lastRawClockMs;
    private long _lastMonotonicTicks;
    private long _logicalNowMs;
    private long _clockRollbacks;
    private long _maxClockRollbackMs;
    private long _diskFullFailures;
    private long _corruptDatabaseFailures;
    private readonly TimeSpan _drainBudget;
    private long _reportedHistoryRejected;
    private long _reportedHistoryGapRejected;
    private long _gapMarkFrom;
    private long _gapMarkTo;
    private int _gapMarkCount;
    private long _eventSequence;
    private string? _sampleRejectEventId;
    private long _sampleRejectEventAt;
    private string? _gapMarkerRejectEventId;
    private long _gapMarkerRejectEventAt;
    private string? _spoolDropEventId;
    private long _spoolDropEventAt;
    private string? _dbOutageEventId;
    private bool _spoolFailed;
    private long _spoolWarningAt;

    private readonly Dictionary<int, ArchiveState> _lastStored = new();
    private readonly Dictionary<int, ArchiveState> _lastBuffered = new();
    private readonly Queue<BufferedSample> _critical = new();
    private readonly Queue<BufferedSample> _normal = new();
    private readonly Dictionary<int, int> _bufferedByTag = new();
    private readonly Dictionary<string, LossBucket> _pendingLosses = new(StringComparer.Ordinal);
    private readonly object _retryLock = new();
    private readonly Queue<long> _retryTimes = new();
    private Dictionary<int, Tag> _tags = new();
    private HashSet<int> _criticalTags = new();
    private int _configVersion = -1;
    private int _pathVersion = -1;
    private readonly IDeviceAcquisitionPaths _paths;
    private readonly ITagDiagnosticsRecorder? _tagDiagnostics;
    private readonly ConcurrentDictionary<int, long> _lastArchivedTs = new();

    // 以下计数允许从诊断线程无锁读取；队列本身只由写入循环线程访问。
    private long _sequence;
    private long _accepted;
    private long _storedToDb;
    private long _lost;
    private long _pendingRecords;
    private long _pendingBytes;
    private long _peakRecords;
    private long _peakBytes;
    private long _retryAttempts;
    private long _maxRetriesPerMinute;
    private long _dbWriteFailures;
    private long _spoolWriteFailures;
    private long _drainBudgetStops;
    private long _recoveries;
    private long _degradedSinceMs;
    private long _lastRecoveredTs;
    private long _lastRecoveryDurationMs;
    private long _spoolBaseline = -1;
    private int _outageFailures;
    private int _dbFailures;
    private long _outageRetryAtMs;
    private long _dbRetryAtMs;
    private long _lastFailureLogTs;
    private long _lastOutageLogTs;
    private long _lastSpoolReconcileAt;
    private bool _outageLogged;

    public HistoryWriterService(
        IRealtimeBus bus,
        IRealtimeCache cache,
        IConfigSnapshot config,
        IHistoryStore store,
        IOptions<ScadaSettings> settings,
        HistorySpool spool,
        ILogger<HistoryWriterService> logger,
        LivenessRegistry? liveness = null,
        HistoryLossLog? lossLog = null,
        INodeRole? role = null,
        IDeviceAcquisitionPaths? paths = null,
        Func<long>? clock = null,
        ITagDiagnosticsRecorder? tagDiagnostics = null)
    {
        _tagDiagnostics = tagDiagnostics;
        _liveness = liveness;
        _role = role ?? new StandaloneNodeRole();
        _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance;
        _paths.PathChanged += (_, _, _) => Interlocked.Increment(ref _pathVersion);
        _bus = bus;
        _cache = cache;
        _config = config;
        _store = store;
        _settings = settings.Value;
        _spool = spool;
        _lossLog = lossLog;
        _logger = logger;
        _rawClock = clock ?? ScadaTime.NowMs;
        _drainBudget = TimeSpan.FromMilliseconds(Math.Max(1, _settings.ArchiveDrainBudgetMs));
    }

    /// <summary>
    /// 单调安全时钟（P1-7 机器时间回拨）：记录原始时钟高水位；回拨时逻辑时间冻结在高水位并计数，
    /// 退避/重试/降级时长/日志节流都用逻辑时间，避免时间回拨把重试截止点推到“未来”导致历史写入一直卡住。
    /// 时钟正常前进后逻辑时间立即跟随真实时间。
    /// </summary>
    private long ClockNow()
    {
        var raw = _rawClock();
        var ticks = Stopwatch.GetTimestamp();
        lock (_clockGate)
        {
            if (_lastRawClockMs == 0 && _logicalNowMs == 0)
            {
                _lastRawClockMs = raw;
                _lastMonotonicTicks = ticks;
                _logicalNowMs = raw;
                return raw;
            }
            if (raw < _lastRawClockMs)
            {
                _clockRollbacks++;
                var rollback = _lastRawClockMs - raw;
                if (rollback > _maxClockRollbackMs) _maxClockRollbackMs = rollback;
            }
            _lastRawClockMs = raw;
            // 逻辑时间 = max(真实回拨后的时钟, 上次逻辑时间 + 单调经过时间)：正常时跟随真实时钟/向前跳变，
            // 回拨后仍按 Stopwatch 速率前进，退避/恢复期限不会被推到 24 小时后。
            var elapsedMs = _lastMonotonicTicks == 0 ? 0d
                : Math.Max(0d, (ticks - _lastMonotonicTicks) * 1000d / Stopwatch.Frequency);
            _lastMonotonicTicks = ticks;
            var monotonicNext = _logicalNowMs + (long)Math.Round(elapsedMs);
            _logicalNowMs = Math.Max(raw, monotonicNext);
            return _logicalNowMs;
        }
    }

    /// <summary>测点最近一次成功进入数据库或磁盘暂存的历史时间戳（线程安全，供测点诊断读取）。</summary>
    public long? LastArchivedTsFor(int tagId) =>
        _lastArchivedTs.TryGetValue(tagId, out var ts) ? ts : null;

    public HistoryWriterDiagnostics Diagnostics()
    {
        EnsureSpoolBaseline();
        var now = ClockNow();
        var pendingMemory = Interlocked.Read(ref _pendingRecords);
        var pendingSpool = _spool.PendingSamples;
        var baseline = Interlocked.Read(ref _spoolBaseline);
        var accepted = Interlocked.Read(ref _accepted);
        var stored = Interlocked.Read(ref _storedToDb);
        var lost = Interlocked.Read(ref _lost);
        var unaccounted = accepted - stored - pendingMemory - (pendingSpool - baseline) - lost;
        long retriesLastMinute;
        lock (_retryLock)
        {
            TrimRetryTimes(now);
            retriesLastMinute = _retryTimes.Count;
        }
        var degradedSince = Interlocked.Read(ref _degradedSinceMs);
        var recovered = Interlocked.Read(ref _lastRecoveredTs);
        return new HistoryWriterDiagnostics(
            degradedSince > 0 || _dbFailures > 0 || _outageFailures > 0 || _spoolFailed,
            accepted, stored, pendingMemory, Interlocked.Read(ref _pendingBytes), pendingSpool,
            _spool.PendingBytes, lost,
            Interlocked.Read(ref _peakRecords), Interlocked.Read(ref _peakBytes),
            Interlocked.Read(ref _retryAttempts), retriesLastMinute, Interlocked.Read(ref _maxRetriesPerMinute),
            Interlocked.Read(ref _dbWriteFailures), Interlocked.Read(ref _spoolWriteFailures),
            Interlocked.Read(ref _drainBudgetStops), Interlocked.Read(ref _recoveries),
            degradedSince > 0 ? degradedSince : null, recovered > 0 ? recovered : null,
            recovered > 0 ? Interlocked.Read(ref _lastRecoveryDurationMs) : (long?)null,
            unaccounted, unaccounted == 0,
            _settings.HistoryMemoryMaxRecords, _settings.HistoryMemoryMaxBytes,
            _spool.SpilledBatches, _spool.DroppedBatches, _spool.CorruptLines,
            _spool.DeleteFailures, _spool.PendingReconcileCorrections,
            Interlocked.Read(ref _diskFullFailures), Interlocked.Read(ref _corruptDatabaseFailures),
            Interlocked.Read(ref _clockRollbacks), Interlocked.Read(ref _maxClockRollbackMs));
    }

    private void EnsureSpoolBaseline()
    {
        if (Interlocked.Read(ref _spoolBaseline) >= 0) return;
        Interlocked.CompareExchange(ref _spoolBaseline, _spool.PendingSamples, -1);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var subscription = _bus.SubscribeHistory(out var reader);
        using var gapSubscription = _bus.SubscribeHistoryGaps(out var gapReader);
        var tickMs = Math.Max(_settings.ArchiveFlushIntervalMs, 10);
        using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(tickMs));
        var tickTask = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
        EnsureSpoolBaseline();

        await RecoverSpoolAsync(stoppingToken);
        Task<bool>? dataTask = null;
        Task<bool>? gapTask = null;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                _liveness?.Beat("history-writer");
                ReloadConfigIfNeeded();
                // 复用尚未完成的通道等待任务：避免每次循环都新挂一个 WaitToReadAsync。
                dataTask ??= reader.WaitToReadAsync(stoppingToken).AsTask();
                gapTask ??= gapReader.WaitToReadAsync(stoppingToken).AsTask();
                var completed = await Task.WhenAny(tickTask, dataTask, gapTask);

                if (!_role.IsActive)
                {
                    while (reader.TryRead(out _)) { }
                    while (gapReader.TryRead(out _)) { }
                    ClearBuffered();
                    if (completed == tickTask)
                    {
                        ReportBusDrops();
                        FlushPendingLosses();
                        tickTask = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
                    }
                    if (completed == dataTask) dataTask = null;
                    if (completed == gapTask) gapTask = null;
                    continue;
                }

                if (completed == dataTask) dataTask = null;
                if (completed == gapTask) gapTask = null;

                while (reader.TryRead(out var value))
                {
                    Evaluate(value);
                    if (Interlocked.Read(ref _pendingRecords) >= _settings.ArchiveBatchSize && CanAttemptFlush())
                        await FlushAsync(stoppingToken);
                }
                while (gapReader.TryRead(out var gap))
                {
                    NoteGapMark(gap.Ts);
                    Evaluate(gap);
                    if (Interlocked.Read(ref _pendingRecords) >= _settings.ArchiveBatchSize && CanAttemptFlush())
                        await FlushAsync(stoppingToken);
                }

                if (completed == tickTask)
                {
                    ReportBusDrops();
                    var tickNow = ClockNow();
                    EvaluatePeriodic(tickNow);
                    await FlushAsync(stoppingToken);
                    FlushPendingLosses();
                    // 定期对账：按磁盘实际积压校正内存待补传计数，捕获异常退出或外部改动导致的漂移。
                    if (tickNow - _lastSpoolReconcileAt >= 60_000)
                    {
                        _lastSpoolReconcileAt = tickNow;
                        _spool.ReconcilePendingCounts();
                    }
                    tickTask = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }

        await FlushAsync(CancellationToken.None, force: true);
        FlushPendingLosses();
    }

    // 退避期间不因每条新样本反复尝试整批；只等退避到期（或定时器到点）再试。
    private bool CanAttemptFlush() => ClockNow() >= _outageRetryAtMs;

    private void Evaluate(TagValue value)
    {
        ReloadConfigIfNeeded();
        if (!_tags.TryGetValue(value.TagId, out var tag) || !IsLocal(tag))
        {
            return;
        }
        if (tag.Kind == TagKind.Calculated && (value.DefinitionRevision != tag.CalculationRevision || value.Ts <= _config.LoadedAt))
        {
            NotifyArchive(value.TagId, value.Ts, TagDiagnosticsArchiveStatus.Skipped, null, null, "计算定义已更新或样本早于配置加载，旧样本不归档");
            return;
        }

        var last = LastAccepted(value.TagId);
        if (ArchivePolicy.ShouldStore(tag, value, last, value.Ts))
        {
            if (Buffer(new HistoryValue(value.TagId, value.Ts, value.Value, value.Quality, value.Text, value.Simulated)))
                NotifyArchive(value.TagId, value.Ts, TagDiagnosticsArchiveStatus.Buffered, null, null, null);
        }
        else
        {
            var detail = tag.ArchiveMode == ArchiveMode.None ? "未启用历史归档" : "未达到归档条件（死区/未变化/周期未到）";
            NotifyArchive(value.TagId, value.Ts, TagDiagnosticsArchiveStatus.Skipped, null, null, detail);
        }
    }

    private void EvaluatePeriodic(long now)
    {
        ReloadConfigIfNeeded();
        foreach (var tag in _tags.Values)
        {
            if (tag.ArchiveMode != ArchiveMode.Periodic || !IsLocal(tag))
            {
                continue;
            }

            var current = _cache.Get(tag.Id);
            if (current is null)
            {
                continue;
            }

            Device? device = tag.DeviceId is int deviceId && _config.TryGetDevice(deviceId, out var found) ? found : null;
            if (!ArchivePolicy.TryStorePeriodic(tag, current, LastAccepted(tag.Id), now, device, out var sample))
            {
                continue;
            }

            if (Buffer(sample))
                NotifyArchive(tag.Id, sample.Ts, TagDiagnosticsArchiveStatus.Buffered, null, null, null);
        }
    }

    private ArchiveState? LastAccepted(int tagId)
    {
        _lastStored.TryGetValue(tagId, out var stored); _lastBuffered.TryGetValue(tagId, out var buffered);
        return buffered is not null && (stored is null || buffered.Ts >= stored.Ts) ? buffered : stored;
    }

    private bool Buffer(HistoryValue value)
    {
        Interlocked.Increment(ref _accepted);
        var size = EstimateSize(value);
        var critical = _criticalTags.Contains(value.TagId);
        var maxRecords = Math.Max(1, _settings.HistoryMemoryMaxRecords);
        var maxBytes = Math.Max(1, _settings.HistoryMemoryMaxBytes);
        if (size > maxBytes)
        {
            RecordLost(value.TagId, value.Ts, "内存缓冲满：单条样本超过字节上限，丢弃");
            return false;
        }
        while (Interlocked.Read(ref _pendingRecords) + 1 > maxRecords || Interlocked.Read(ref _pendingBytes) + size > maxBytes)
        {
            if (critical)
            {
                // 关键点优先保留：先淘汰最旧的普通点，仍不够才覆盖最旧的关键点。
                if (_normal.Count > 0)
                {
                    var evicted = _normal.Dequeue();
                    RemoveBuffered(evicted);
                    RecordLost(evicted.Value.TagId, evicted.Value.Ts, "内存缓冲满：淘汰最旧普通点以保留关键点");
                    continue;
                }
                if (_critical.Count > 0)
                {
                    var evicted = _critical.Dequeue();
                    RemoveBuffered(evicted);
                    RecordLost(evicted.Value.TagId, evicted.Value.Ts, "内存缓冲满：覆盖最旧关键点");
                    continue;
                }
            }
            else if (_normal.Count > 0)
            {
                var evicted = _normal.Dequeue();
                RemoveBuffered(evicted);
                RecordLost(evicted.Value.TagId, evicted.Value.Ts, "内存缓冲满：淘汰最旧普通点");
                continue;
            }

            RecordLost(value.TagId, value.Ts, critical ? "内存缓冲满：无法腾位，丢弃关键点" : "内存缓冲满：关键点占满缓冲，丢弃新普通点");
            return false;
        }

        var sample = new BufferedSample(value, critical, Interlocked.Increment(ref _sequence), size);
        (critical ? _critical : _normal).Enqueue(sample);
        Interlocked.Increment(ref _pendingRecords);
        Interlocked.Add(ref _pendingBytes, size);
        _bufferedByTag[value.TagId] = _bufferedByTag.GetValueOrDefault(value.TagId) + 1;
        RememberBuffered(value);
        UpdatePeaks();
        return true;
    }

    private static int EstimateSize(HistoryValue value) => SampleBaseBytes + (value.Text?.Length ?? 0) * 2;

    private void UpdatePeaks()
    {
        Max(ref _peakRecords, Interlocked.Read(ref _pendingRecords));
        Max(ref _peakBytes, Interlocked.Read(ref _pendingBytes));
    }

    private static void Max(ref long target, long value)
    {
        long current;
        while (value > (current = Interlocked.Read(ref target)) &&
               Interlocked.CompareExchange(ref target, value, current) != current) { }
    }

    private void RemoveBuffered(BufferedSample sample)
    {
        Interlocked.Decrement(ref _pendingRecords);
        Interlocked.Add(ref _pendingBytes, -sample.Bytes);
        if (_bufferedByTag.TryGetValue(sample.Value.TagId, out var count))
        {
            if (count <= 1)
            {
                _bufferedByTag.Remove(sample.Value.TagId);
                _lastBuffered.Remove(sample.Value.TagId);
            }
            else _bufferedByTag[sample.Value.TagId] = count - 1;
        }
    }

    private void RememberBuffered(HistoryValue value)
    {
        if (!_lastBuffered.TryGetValue(value.TagId, out var existing) || value.Ts >= existing.Ts)
            _lastBuffered[value.TagId] = new(value.Ts, value.Value, value.Quality, value.Text, value.Simulated);
    }

    private void ClearBuffered()
    {
        _critical.Clear();
        _normal.Clear();
        _bufferedByTag.Clear();
        _lastBuffered.Clear();
        Interlocked.Exchange(ref _pendingRecords, 0);
        Interlocked.Exchange(ref _pendingBytes, 0);
    }

    private List<BufferedSample> TakeSnapshot()
    {
        var list = new List<BufferedSample>((int)Math.Min(Interlocked.Read(ref _pendingRecords), int.MaxValue));
        while (_critical.Count > 0 || _normal.Count > 0)
        {
            if (_normal.Count == 0 || (_critical.Count > 0 && _critical.Peek().Sequence < _normal.Peek().Sequence))
                list.Add(_critical.Dequeue());
            else
                list.Add(_normal.Dequeue());
        }
        _bufferedByTag.Clear();
        _lastBuffered.Clear();
        Interlocked.Exchange(ref _pendingRecords, 0);
        Interlocked.Exchange(ref _pendingBytes, 0);
        return list;
    }

    // 写入/暂存都失败时把批次放回内存（保持原时间顺序与关键点分类），后续由退避控制重试节奏。
    private void Requeue(List<BufferedSample> snapshot)
    {
        foreach (var sample in snapshot)
        {
            (sample.Critical ? _critical : _normal).Enqueue(sample);
            Interlocked.Increment(ref _pendingRecords);
            Interlocked.Add(ref _pendingBytes, sample.Bytes);
            _bufferedByTag[sample.Value.TagId] = _bufferedByTag.GetValueOrDefault(sample.Value.TagId) + 1;
            RememberBuffered(sample.Value);
        }
        UpdatePeaks();
    }

    private void RecordLost(int tagId, long ts, string reason)
    {
        Interlocked.Increment(ref _lost);
        var now = ClockNow();
        if (Interlocked.Read(ref _degradedSinceMs) == 0) Interlocked.Exchange(ref _degradedSinceMs, now);
        if (!_pendingLosses.TryGetValue(reason, out var bucket))
        {
            _pendingLosses[reason] = bucket = new LossBucket
            {
                Reason = reason, TagId = tagId, DeviceId = DeviceIdFor(tagId)
            };
        }
        else if (bucket.TagId != tagId)
        {
            // 同一原因涉及多个测点时合并为全局窗口，不把某个测点误标成整段时间的归属。
            bucket.TagId = null;
            bucket.DeviceId = null;
        }
        if (ts < bucket.From) bucket.From = ts;
        if (ts > bucket.To) bucket.To = ts;
        bucket.Count++;
        NotifyArchive(tagId, ts, TagDiagnosticsArchiveStatus.Failed, null, reason, null);
    }

    private void FlushPendingLosses()
    {
        if (_pendingLosses.Count == 0)
        {
            _lossLog?.RetryPersist();
            return;
        }
        var now = ClockNow();
        var eventId = ActiveEventId(ref _spoolDropEventId, ref _spoolDropEventAt, "spool-dropped", now, 60_000);
        foreach (var bucket in _pendingLosses.Values)
        {
            if (bucket.Count == 0) continue;
            _lossLog?.Record(HistoryGapKind.SpoolDropped, bucket.From, bucket.To,
                tagId: bucket.TagId,
                detail: $"{bucket.Reason}，共 {bucket.Count} 条", count: bucket.Count,
                deviceId: bucket.DeviceId, eventId: eventId,
                rangeConfidence: HistoryGapRangeConfidence.Exact);
        }
        _pendingLosses.Clear();
        _lossLog?.RetryPersist();
    }

    private async Task FlushAsync(CancellationToken cancellationToken, bool force = false)
    {
        if (!_role.IsActive)
        {
            ClearBuffered();
            return;
        }

        var now = ClockNow();
        if (Interlocked.Read(ref _pendingRecords) == 0)
        {
            // An idle collector still needs to survive a prolonged database outage.
            if (force || now >= _dbRetryAtMs) await RecoverSpoolCoreAsync(now, cancellationToken);
            return;
        }

        if (!force && now < _outageRetryAtMs) return; // 退避期内保留内存，不逐条重试整批

        var snapshot = TakeSnapshot();
        if (snapshot.Count == 0) return;
        var values = snapshot.Select(x => x.Value).ToArray();

        var dbDue = force || now >= _dbRetryAtMs;
        if (dbDue)
        {
            if (_dbFailures > 0 || Interlocked.Read(ref _degradedSinceMs) > 0) RecordRetry(now);
            try
            {
                var drainCompleted = await DrainSpoolWithBudgetAsync(cancellationToken);
                if (!drainCompleted)
                {
                    // 单次排空预算用完：为保持补传顺序，本批先写入暂存，下轮继续补传。
                    await SpillSnapshotAsync(values, snapshot, cancellationToken);
                    return;
                }
                await RunDbOperationAsync(DatabaseMetrics.HistoryWrite, "history.write",
                    token => _store.WriteRawAsync(values, token), values.Length, cancellationToken);
                MarkStored(values, TagDiagnosticsArchiveStatus.Stored);
                Interlocked.Add(ref _storedToDb, values.Length);
                OnDbWriteSucceeded(now);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Requeue(snapshot);
                throw;
            }
            catch (Exception ex)
            {
                OnDbFailure(now, ex, values.Length);
            }
        }

        // 数据库不可用（或仍在退避）：把当前批次落到磁盘暂存，内存腾空继续接新数据。
        try
        {
            await RunSpoolOperationAsync(values, cancellationToken);
            MarkStored(values, TagDiagnosticsArchiveStatus.Spooled);
            _outageFailures = 0;
            _outageRetryAtMs = 0;
            if (_spoolFailed) { _logger.LogInformation("历史暂存写入已恢复"); _spoolFailed = false; }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Requeue(snapshot);
            throw;
        }
        catch (Exception spoolException)
        {
            Requeue(snapshot);
            NotifyArchiveFailure(values, spoolException.Message);
            OnOutageFailure(now, spoolException, values.Length);
        }
    }

    private async Task SpillSnapshotAsync(HistoryValue[] values, List<BufferedSample> snapshot, CancellationToken cancellationToken)
    {
        try
        {
            await RunSpoolOperationAsync(values, cancellationToken);
            MarkStored(values, TagDiagnosticsArchiveStatus.Spooled);
            _outageFailures = 0;
            _outageRetryAtMs = 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Requeue(snapshot);
            throw;
        }
        catch (Exception spoolException)
        {
            Requeue(snapshot);
            NotifyArchiveFailure(values, spoolException.Message);
            OnOutageFailure(ClockNow(), spoolException, values.Length);
        }
    }

    private void OnDbFailure(long now, Exception ex, int count)
    {
        NoteFailureKind(ex, database: true);
        Interlocked.Increment(ref _dbWriteFailures);
        ScadaMetrics.HistoryWriteFailed();
        if (_dbOutageEventId is null) _dbOutageEventId = NextEventId("db-failure", now);
        _dbFailures = Math.Min(_dbFailures + 1, 30);
        _dbRetryAtMs = now + BackoffMs(_dbFailures);
        if (Interlocked.Read(ref _degradedSinceMs) == 0) Interlocked.Exchange(ref _degradedSinceMs, now);
        // 数据库异常是诊断事件，不是已确认丢失：样本转入磁盘暂存，等待补传；补传完成后标记为已恢复并保留发生记录。
        var detail = $"数据库写入失败，数据转入暂存等待补传：{ex.Message}";
        if (detail.Length > 480) detail = detail[..480];
        _lossLog?.Record(HistoryGapKind.DatabaseFailure, now, now,
            detail: detail, eventId: _dbOutageEventId,
            rangeConfidence: HistoryGapRangeConfidence.Estimated,
            recoveryStatus: HistoryGapRecoveryStatus.Pending, eventCount: 1);
        if (_dbFailures == 1 || now - _lastFailureLogTs >= 60_000)
        {
            _lastFailureLogTs = now;
            _logger.LogError(ex, "历史数据写入失败，{Count} 条尝试转入磁盘暂存（连续失败 {Failures} 次，下次重试延迟 {Delay} ms）",
                count, _dbFailures, BackoffMs(_dbFailures));
        }
    }

    private void OnOutageFailure(long now, Exception spoolException, int count)
    {
        NoteFailureKind(spoolException, database: false);
        Interlocked.Increment(ref _spoolWriteFailures);
        ScadaMetrics.HistoryWriteFailed();
        if (_dbOutageEventId is null)
        {
            _dbOutageEventId = NextEventId("db-failure", now);
            var detail = $"历史暂存写入失败，样本留在内存等待重试：{spoolException.Message}";
            if (detail.Length > 480) detail = detail[..480];
            _lossLog?.Record(HistoryGapKind.DatabaseFailure, now, now,
                detail: detail, eventId: _dbOutageEventId,
                rangeConfidence: HistoryGapRangeConfidence.Estimated,
                recoveryStatus: HistoryGapRecoveryStatus.Pending, eventCount: 1);
        }
        _outageFailures = Math.Min(_outageFailures + 1, 30);
        _outageRetryAtMs = now + BackoffMs(_outageFailures);
        if (Interlocked.Read(ref _degradedSinceMs) == 0) Interlocked.Exchange(ref _degradedSinceMs, now);
        if (!_outageLogged || now - _lastOutageLogTs >= 60_000)
        {
            _outageLogged = true;
            _lastOutageLogTs = now;
            _logger.LogCritical(spoolException,
                "历史暂存写入失败，{Count} 条留在内存等待重试（内存 {Records}/{MaxRecords} 条，{Bytes}/{MaxBytes} 字节，下次重试延迟 {Delay} ms）",
                count, Interlocked.Read(ref _pendingRecords), _settings.HistoryMemoryMaxRecords,
                Interlocked.Read(ref _pendingBytes), _settings.HistoryMemoryMaxBytes, BackoffMs(_outageFailures));
        }
    }

    // P1-7 明确告警分类：写满（SQLITE_FULL/低空间拒收）与 SQLite 文件损坏单独计数，供 SystemWatch 输出可操作告警。
    private void NoteFailureKind(Exception ex, bool database)
    {
        // EF Core 可能把底层 SQLite 异常包在 InvalidOperationException/AggregateException 中；
        // 分类时同时检查异常链与消息文本，保证真实月库损坏/写满都能进入明确告警而不是笼统“写入失败”。
        SqliteException? sqlite = null;
        var messages = new List<string>();
        for (var current = ex; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is SqliteException found && sqlite is null) sqlite = found;
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions)
                    if (inner is SqliteException nested && sqlite is null) sqlite = nested;
        }
        var text = string.Join(" | ", messages);
        var diskFull = sqlite is { SqliteErrorCode: 13 } or { SqliteExtendedErrorCode: 13 }
            || text.Contains("SQLITE_FULL", StringComparison.OrdinalIgnoreCase)
            || text.Contains("disk is full", StringComparison.OrdinalIgnoreCase)
            || text.Contains("可用空间低于拒收门槛", StringComparison.Ordinal)
            || text.Contains("暂存已达上限", StringComparison.Ordinal);
        if (diskFull)
            Interlocked.Increment(ref _diskFullFailures);
        if (database && (sqlite is { SqliteErrorCode: 11 or 26 } or { SqliteExtendedErrorCode: 11 or 26 }
            || text.Contains("not a database", StringComparison.OrdinalIgnoreCase)
            || text.Contains("malformed", StringComparison.OrdinalIgnoreCase)))
            Interlocked.Increment(ref _corruptDatabaseFailures);
    }

    private void OnDbWriteSucceeded(long now)
    {
        _dbFailures = 0;
        _dbRetryAtMs = 0;
        if (_spoolFailed) { _logger.LogInformation("历史暂存补传已恢复"); _spoolFailed = false; }
        var since = Interlocked.Read(ref _degradedSinceMs);
        var fullyDrained = Interlocked.Read(ref _pendingRecords) == 0 && _spool.PendingSamples == 0;
        if (fullyDrained)
        {
            // 补传完成：保留数据库异常/等待恢复的缺口发生记录，只更新恢复状态为已完成。
            if (_dbOutageEventId is not null)
            {
                _lossLog?.CompleteRecoveryForEvent(_dbOutageEventId, now);
                _dbOutageEventId = null;
            }
            else if (_lossLog is { PendingRecoveries: > 0 })
            {
                _lossLog.CompletePendingRecoveries(now);
            }
        }
        if (since > 0 && fullyDrained)
        {
            Interlocked.Exchange(ref _lastRecoveryDurationMs, Math.Max(0, now - since));
            Interlocked.Exchange(ref _lastRecoveredTs, now > 0 ? now : 1);
            Interlocked.Increment(ref _recoveries);
            Interlocked.Exchange(ref _degradedSinceMs, 0);
            _outageFailures = 0;
            _outageRetryAtMs = 0;
            _outageLogged = false;
        }
    }

    private long BackoffMs(int failures)
    {
        var baseMs = Math.Max(1, _settings.ArchiveRetryBaseMs);
        var maxMs = Math.Max(baseMs, _settings.ArchiveRetryMaxMs);
        var shift = Math.Clamp(failures - 1, 0, 20);
        return Math.Min(maxMs, baseMs * (1L << shift));
    }

    private void RecordRetry(long now)
    {
        Interlocked.Increment(ref _retryAttempts);
        lock (_retryLock)
        {
            _retryTimes.Enqueue(now);
            TrimRetryTimes(now);
            if (_retryTimes.Count > Interlocked.Read(ref _maxRetriesPerMinute))
                Interlocked.Exchange(ref _maxRetriesPerMinute, _retryTimes.Count);
        }
    }

    private void TrimRetryTimes(long now)
    {
        while (_retryTimes.Count > 0 && _retryTimes.Peek() < now - 60_000) _retryTimes.Dequeue();
    }

    private async Task<bool> DrainSpoolWithBudgetAsync(CancellationToken cancellationToken)
    {
        await _spool.DrainBatchesAsync(async batch =>
        {
            await RunDbOperationAsync(DatabaseMetrics.HistoryWrite, "history.recover.write", async token =>
            {
                _spool.PhaseHook?.Invoke(HistorySpool.PhaseBeforeDbWrite);
                if (_store is IHistoryBatchWriter batchWriter)
                    await batchWriter.WriteRawBatchAsync(batch.BatchId, batch.Values, token);
                else
                    await _store.WriteRawAsync(batch.Values, token);
                _spool.PhaseHook?.Invoke(HistorySpool.PhaseAfterDbWrite);
            }, batch.Values.Length, cancellationToken);
            MarkStored(batch.Values);
            Interlocked.Add(ref _storedToDb, batch.Values.Length);
        }, cancellationToken, _drainBudget);
        var remaining = _spool.PendingBytes > 0;
        if (remaining) Interlocked.Increment(ref _drainBudgetStops);
        return !remaining;
    }

    private async Task RunSpoolOperationAsync(HistoryValue[] values, CancellationToken cancellationToken) =>
        await RunOperationAsync(DatabaseMetrics.HistorySpool, "history.spool",
            token => _spool.AppendAsync(values, token, recordDrop: false), values.Length, cancellationToken);

    private async Task RunDbOperationAsync(string operation, string activityName, Func<CancellationToken, Task> action,
        int records, CancellationToken cancellationToken) =>
        await RunOperationAsync(operation, activityName, action, records, cancellationToken);

    private static async Task RunOperationAsync(string operation, string activityName, Func<CancellationToken, Task> action,
        int records, CancellationToken cancellationToken)
    {
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.History, activityName, ActivityKind.Internal);
        activity?.SetTag("db.system", "sqlite");
        activity?.SetTag("scada.operation", operation);
        activity?.SetTag("scada.history.records", records);
        if (CorrelationContext.Current is { } correlation) activity?.SetTag("scada.correlation_id", correlation);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await action(cancellationToken);
            DatabaseMetrics.Record(operation, true, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (Exception ex)
        {
            DatabaseMetrics.Record(operation, false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task RecoverSpoolAsync(CancellationToken cancellationToken)
    {
        await RecoverSpoolCoreAsync(ClockNow(), cancellationToken);
    }

    private async Task RecoverSpoolCoreAsync(long now, CancellationToken cancellationToken)
    {
        var pendingBefore = _spool.PendingBytes;
        try
        {
            await DrainSpoolWithBudgetAsync(cancellationToken);
            if (_spoolFailed) _logger.LogInformation("历史暂存补传已恢复");
            _spoolFailed = false;
            // 无论本轮开始时是否有积压都走一次成功收口：重启后旧日志里的“等待恢复”窗口需要在这里标记为已恢复。
            if (pendingBefore > 0 || _spool.PendingSamples == 0) OnDbWriteSucceeded(now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _spoolFailed = true;
            OnDbFailure(now, ex, 0);
            if (now - _spoolWarningAt >= 60_000)
            {
                _spoolWarningAt = now;
                _logger.LogWarning(ex, "历史补传未完成，剩余 {Bytes} 字节将在后续周期重试", _spool.PendingBytes);
            }
        }
    }

    internal void NoteGapMark(long ts)
    {
        if (_gapMarkCount == 0)
        {
            _gapMarkFrom = _gapMarkTo = ts;
        }
        else
        {
            if (ts < _gapMarkFrom) _gapMarkFrom = ts;
            if (ts > _gapMarkTo) _gapMarkTo = ts;
        }
        _gapMarkCount++;
    }

    // 只把历史订阅拒收、缺口标记队列溢出与暂存丢弃记入损失日志；界面订阅积压（DroppedTotal）不计入历史缺口。
    // 样本拒收属于实际丢失（SampleRejected，按条数汇总）；缺口标记拒收只是描述丢失的诊断事件（GapMarkerRejected），
    // 单独归类、只累加诊断事件数，汇总实际丢失时不会把它算成额外丢失样本。
    // 时间范围优先用真实样本时间戳或已读到的缺口标记时间戳；都拿不到时才退回本次冲洗周期并标记为估算值。
    internal void ReportBusDrops()
    {
        ReloadConfigIfNeeded();
        var rejected = _bus.HistoryRejected;
        var prevRejected = Interlocked.Exchange(ref _reportedHistoryRejected, rejected);
        var gapRejected = _bus.HistoryGapRejected;
        var prevGapRejected = Interlocked.Exchange(ref _reportedHistoryGapRejected, gapRejected);
        var now = ClockNow();
        var flush = Math.Max(_settings.ArchiveFlushIntervalMs, 10);
        if (rejected > prevRejected)
        {
            var delta = rejected - prevRejected;
            var eventId = ActiveEventId(ref _sampleRejectEventId, ref _sampleRejectEventAt, "sample-rejected", now, Math.Max(flush * 2, 1000));
            long attributed = 0;
            foreach (var group in _bus.DrainHistoryRejections())
            {
                if (group.Count <= 0) continue;
                var take = Math.Min(group.Count, delta - attributed);
                if (take <= 0) break;
                attributed += take;
                _lossLog?.Record(HistoryGapKind.SampleRejected, group.From, group.To, group.TagId,
                    detail: $"总线拒收 {take} 条历史样本", count: take,
                    deviceId: DeviceIdFor(group.TagId), eventId: eventId,
                    rangeConfidence: HistoryGapRangeConfidence.Exact);
            }
            var remainder = delta - attributed;
            if (remainder > 0)
            {
                var hasMarks = _gapMarkCount > 0;
                var from = hasMarks ? _gapMarkFrom : now - flush;
                var to = hasMarks ? _gapMarkTo : now;
                _lossLog?.Record(HistoryGapKind.SampleRejected, from, to,
                    detail: $"总线拒收 {remainder} 条历史样本", count: remainder,
                    eventId: eventId,
                    rangeConfidence: hasMarks ? HistoryGapRangeConfidence.Exact : HistoryGapRangeConfidence.Estimated);
            }
            _logger.LogError("历史订阅队列已满，新增拒收 {Count} 条，累计 {Total} 条", delta, rejected);
        }
        if (gapRejected > prevGapRejected)
        {
            var delta = gapRejected - prevGapRejected;
            var eventId = ActiveEventId(ref _gapMarkerRejectEventId, ref _gapMarkerRejectEventAt, "gap-marker-rejected", now, Math.Max(flush * 2, 1000));
            _lossLog?.Record(HistoryGapKind.GapMarkerRejected, now - flush, now,
                detail: $"缺口标记队列溢出 {delta} 条（诊断事件，不计入实际丢失样本）", count: null,
                eventId: eventId, rangeConfidence: HistoryGapRangeConfidence.Estimated, eventCount: delta);
            _logger.LogError("历史缺口标记队列已满，新增丢弃 {Count} 条，累计 {Total} 条", delta, gapRejected);
        }
        _gapMarkCount = 0;
    }

    private string NextEventId(string prefix, long now) =>
        $"{prefix}-{now}-{Interlocked.Increment(ref _eventSequence)}";

    private string ActiveEventId(ref string? current, ref long lastAt, string prefix, long now, long windowMs)
    {
        if (current is null || now - lastAt > windowMs) current = NextEventId(prefix, now);
        lastAt = now;
        return current;
    }

    private int? DeviceIdFor(int? tagId) =>
        tagId is int id && _tags.TryGetValue(id, out var tag) ? tag.DeviceId : null;

    private void MarkStored(IReadOnlyCollection<HistoryValue> values, string status = TagDiagnosticsArchiveStatus.Stored)
    {
        var now = ClockNow();
        var spooled = status == TagDiagnosticsArchiveStatus.Spooled;
        foreach (var item in values)
        {
            _lastArchivedTs.AddOrUpdate(item.TagId, item.Ts, (_, previous) => Math.Max(previous, item.Ts));
            NotifyArchive(item.TagId, item.Ts, status, now, null, spooled ? "数据库暂不可用，已写入本地暂存待补传" : null);
            if (_lastStored.TryGetValue(item.TagId, out var existing) && existing.Ts > item.Ts)
            {
                continue;
            }

            _lastStored[item.TagId] = new ArchiveState(item.Ts, item.Value, item.Quality, item.Text, item.Simulated);
        }
    }

    // 诊断旁路：只在测点正在录制时回填归档结果；没有会话时只做布尔判断，不影响历史写入主流程。
    private void NotifyArchive(int tagId, long ts, string status, long? archiveTs, string? error, string? detail)
    {
        var recorder = _tagDiagnostics;
        if (recorder is null || !recorder.HasActiveSessions || !recorder.IsRecording(tagId)) return;
        try
        {
            recorder.RecordArchive(tagId, ts, status, archiveTs, error, detail);
        }
        catch
        {
            // 旁路观测，不能影响历史写入。
        }
    }

    private void NotifyArchiveFailure(IEnumerable<HistoryValue> values, string message)
    {
        var recorder = _tagDiagnostics;
        if (recorder is null || !recorder.HasActiveSessions) return;
        var seen = new HashSet<int>();
        foreach (var item in values)
        {
            if (!seen.Add(item.TagId) || !recorder.IsRecording(item.TagId)) continue;
            try
            {
                recorder.RecordArchive(item.TagId, item.Ts, TagDiagnosticsArchiveStatus.Failed, null,
                    "数据库与本地暂存均写入失败：" + message, "样本留在内存等待重试");
            }
            catch
            {
                // 旁路观测，不能影响历史写入。
            }
        }
    }

    private void ReloadConfigIfNeeded()
    {
        var pathVersion = _paths.Version + Volatile.Read(ref _pathVersion);
        if (_config.Version == _configVersion && pathVersion == _loadedPathVersion)
        {
            return;
        }

        _tags = _config.Tags.Where(IsLocal).ToDictionary(x => x.Id);
        var critical = new HashSet<int>();
        foreach (var tag in _tags.Values)
        {
            if (tag.DeviceId is int deviceId && _config.TryGetDevice(deviceId, out var device) && device.Critical)
                critical.Add(tag.Id);
        }
        foreach (var rule in _config.AlarmRules)
        {
            if (rule.Enabled && rule.Level == AlarmLevel.Critical && _tags.ContainsKey(rule.TagId))
                critical.Add(rule.TagId);
        }
        _criticalTags = critical;
        _configVersion = _config.Version;
        _loadedPathVersion = pathVersion;
    }
    private int _loadedPathVersion = -1;
    private bool IsLocal(Tag tag) => tag.DeviceId is not int id || !_config.TryGetDevice(id, out var device) || _paths.Resolve(device).IsLocal;

    internal void ReloadMembershipForTests()
    {
        _configVersion = -1;
        _loadedPathVersion = -1;
        ReloadConfigIfNeeded();
    }

    internal IReadOnlyCollection<int> LocalTagIdsForTests()
    {
        ReloadConfigIfNeeded();
        return _tags.Keys.ToArray();
    }

    private readonly record struct BufferedSample(HistoryValue Value, bool Critical, long Sequence, int Bytes);

    private sealed class LossBucket
    {
        public string Reason = string.Empty;
        public int? TagId;
        public int? DeviceId;
        public long From = long.MaxValue;
        public long To = long.MinValue;
        public long Count;
    }
}
