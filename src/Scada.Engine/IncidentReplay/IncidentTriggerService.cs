using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.IncidentReplay;

public sealed record IncidentTriggerAccepted(
    string CaptureId,
    string Kind,
    long TriggerTs,
    long WindowFromTs,
    long WindowToTs,
    string Status);

/// <summary>
/// 故障触发、封存与保存编排（唯一负责封存和保存故障包的后台服务）：
/// - 手动触发（操作员显式请求）与自动触发（Critical 报警 / 停机事件）；
/// - 冷却窗口与事件 ID 去重，避免一次事故生成大量重复故障包；
/// - 只由本服务调用 <see cref="IncidentRecorder.SealDue"/> 封存到期捕获，录制器只负责采样和缓冲；
/// - 封存后的原始捕获先进入持久化待保存队列，再异步生成故障包；保存失败自动重试，服务异常重启后从磁盘恢复；
/// - 每个录制任务有确定性故障包编号和可查询状态，重复保存严格幂等，一次有效录制只生成一个故障包。
/// 只读取运行库事件，不持有任何 PLC 写入或控制下发能力。
/// </summary>
public sealed class IncidentTriggerService : BackgroundService
{
    private readonly IncidentRecorder _recorder;
    private readonly IncidentTimelineService _timeline;
    private readonly IncidentSnapshotStore _store;
    private readonly IncidentReplayService _replay;
    private readonly IncidentTaskStore _taskStore;
    private readonly IDbContextFactory<RuntimeDbContext>? _runtime;
    private readonly IncidentOptions _options;
    private readonly Func<long> _clock;
    private readonly ILogger<IncidentTriggerService>? _logger;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _pumpGate = new(1, 1);
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly Dictionary<string, PendingSaveItem> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenEvents = new(StringComparer.Ordinal);
    private readonly List<IncidentTrigger> _pendingMergedTriggers = [];
    private IncidentCapture? _lastCapture;
    private long _lastTriggerTs;
    // 复合游标（时间戳 + 事件 ID）：同一毫秒内触发的多条报警/停机事件也能逐条推进，不会被 > 比较跳过。
    private long _lastAlarmCursorTs;
    private int _lastAlarmCursorId;
    private long _lastDowntimeCursorTs;
    private long _lastDowntimeCursorId;
    private bool _cursorInitialized;
    private volatile bool _initialized;

    public IncidentTriggerService(
        IncidentRecorder recorder,
        IncidentTimelineService timeline,
        IncidentSnapshotStore store,
        IncidentReplayService replay,
        IOptions<IncidentOptions> options,
        IDbContextFactory<RuntimeDbContext>? runtime = null,
        ILogger<IncidentTriggerService>? logger = null)
        : this(recorder, timeline, store, replay, options, runtime, logger, ScadaTime.NowMs)
    {
    }

    internal IncidentTriggerService(
        IncidentRecorder recorder,
        IncidentTimelineService timeline,
        IncidentSnapshotStore store,
        IncidentReplayService replay,
        IOptions<IncidentOptions> options,
        IDbContextFactory<RuntimeDbContext>? runtime,
        ILogger<IncidentTriggerService>? logger,
        Func<long> clock,
        IncidentTaskStore? taskStore = null)
    {
        _recorder = recorder;
        _timeline = timeline;
        _store = store;
        _replay = replay;
        _runtime = runtime;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _taskStore = taskStore ?? new IncidentTaskStore(Path.Combine(store.Root, ".tasks"));
    }

    /// <summary>手动触发一次故障录制。立即返回，后台在故障后窗口结束时封存并落盘；冷却期内重复触发返回 null。</summary>
    public IncidentTriggerAccepted? TriggerManual(string reason, string? @operator = null)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("请填写故障触发原因", nameof(reason));
        var trigger = new IncidentTrigger(IncidentTriggerKinds.Manual, _clock(), reason.Trim(), @operator);
        return Start(trigger);
    }

    /// <summary>由事件轮询或测试显式触发一次自动捕获。</summary>
    public IncidentTriggerAccepted? TriggerEvent(IncidentTrigger trigger)
    {
        var key = trigger.AlarmEventId is long a ? $"alarm:{a}"
            : trigger.DowntimeEventId is long d ? $"downtime:{d}" : null;
        lock (_gate)
        {
            if (key is not null && !_seenEvents.Add(key)) return null;
        }
        return Start(trigger);
    }

    private IncidentTriggerAccepted? Start(IncidentTrigger trigger)
    {
        var cooldownMs = Math.Max(0, _options.TriggerCooldownSeconds) * 1000L;
        lock (_gate)
        {
            if (cooldownMs > 0 && trigger.TriggerTs - _lastTriggerTs < cooldownMs)
            {
                // 冷却窗口内的触发不单独生成故障包，但必须作为合并记录并入当前捕获（或下一次捕获），不静默丢弃。
                RecordMergedTriggerLocked(trigger);
                return null;
            }
            _lastTriggerTs = trigger.TriggerTs;
            var capture = _recorder.BeginCapture(trigger);
            _lastCapture = capture;
            if (_pendingMergedTriggers.Count > 0)
            {
                foreach (var merged in _pendingMergedTriggers) _recorder.AddMergedTrigger(capture, merged);
                _pendingMergedTriggers.Clear();
            }
            _taskStore.RecordStarted(trigger, capture.CaptureId, capture.WindowFromTs, capture.WindowToTs, _clock());
            return new IncidentTriggerAccepted(
                capture.CaptureId, trigger.Kind, trigger.TriggerTs,
                capture.WindowFromTs, capture.WindowToTs, IncidentTaskStatuses.Recording);
        }
    }

    private void RecordMergedTriggerLocked(IncidentTrigger trigger)
    {
        if (_lastCapture is not null && !_lastCapture.Sealed && _recorder.AddMergedTrigger(_lastCapture, trigger))
            return;
        _pendingMergedTriggers.Add(trigger);
    }

    private void InitializeEventCursors(long now)
    {
        // 与旧语义一致：服务启动时只处理 now 之后的新事件，启动前及同毫秒的存量事件不补触发。
        _lastAlarmCursorTs = now;
        _lastAlarmCursorId = int.MaxValue;
        _lastDowntimeCursorTs = now;
        _lastDowntimeCursorId = long.MaxValue;
    }

    /// <summary>推进录制器时钟：封存到期捕获进入待保存队列，并处理待保存队列（保存或自动重试）。后台循环与测试共用。</summary>
    public async Task<IReadOnlyList<IncidentManifest>> AdvanceAsync(CancellationToken cancellationToken = default)
    {
        await _pumpGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            var now = _clock();
            var sealedData = _recorder.SealDue(now);
            foreach (var data in sealedData)
                EnqueueSealed(data, now);
            return await DrainPendingAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pumpGate.Release();
        }
    }

    /// <summary>把一次已封存的原始捕获组装为时间线 + 工程版本并落盘为不可变故障包（保留原有直接保存入口）。</summary>
    public Task<IncidentManifest> CompleteCaptureAsync(
        IncidentCaptureData data, CancellationToken cancellationToken = default) =>
        CompleteCaptureAsync(data, IncidentSnapshotStore.NewId(data.Trigger.TriggerTs), cancellationToken);

    /// <summary>按指定故障包编号保存；编号已存在时直接返回已有清单，不重复生成第二个故障包。</summary>
    public async Task<IncidentManifest> CompleteCaptureAsync(
        IncidentCaptureData data, string incidentId, CancellationToken cancellationToken = default)
    {
        var existing = await _store.FindManifestAsync(incidentId, cancellationToken).ConfigureAwait(false);
        if (existing is not null) return existing;
        return await SaveCaptureAsync(data, incidentId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>查询录制任务状态概览（支持按状态过滤）。返回当前进程与磁盘恢复的任务状态。</summary>
    public async Task<IncidentTaskOverview> QueryTasksAsync(
        string? status = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return _taskStore.BuildOverview(status, Math.Clamp(limit, 1, 5000));
    }

    /// <summary>按录制编号查询单个任务状态。</summary>
    public async Task<IncidentRecordingTask?> GetTaskAsync(
        string captureId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return _taskStore.GetTask(captureId);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        InitializeEventCursors(_clock());
        _cursorInitialized = true;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(200, _options.TriggerPollMs)));
        try
        {
            // 启动立即恢复磁盘上的待保存队列并处理一次，然后进入唯一的周期封存/保存循环。
            await RunCycleSafelyAsync(stoppingToken, pollEvents: false).ConfigureAwait(false);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await RunCycleSafelyAsync(stoppingToken, pollEvents: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task RunCycleSafelyAsync(CancellationToken stoppingToken, bool pollEvents)
    {
        try
        {
            if (pollEvents) await PollEventsAsync(stoppingToken).ConfigureAwait(false);
            await AdvanceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "故障触发或待保存队列处理异常，将在下个周期自动重试");
        }
    }

    /// <summary>启动恢复：恢复持久化待保存队列、补齐任务状态，并把上次异常退出遗留的录制中任务显式标记为中断。</summary>
    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized) return;
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            var complete = true;
            var now = _clock();
            _taskStore.EnsureLoaded();
            foreach (var task in _taskStore.ListAllTasks())
            {
                if (task.Status == IncidentTaskStatuses.Recording &&
                    !string.Equals(task.RunId, _taskStore.RunId, StringComparison.Ordinal))
                {
                    _taskStore.MarkInterrupted(task.CaptureId, IncidentTaskStore.RestartInterruptedReason, now);
                }
            }
            foreach (var pending in _taskStore.LoadPending())
            {
                if (_pending.ContainsKey(pending.CaptureId)) continue;
                _pending[pending.CaptureId] = new PendingSaveItem
                {
                    CaptureId = pending.CaptureId,
                    IncidentId = pending.IncidentId,
                    Data = pending.Data,
                    Attempts = pending.Attempts,
                    LastError = pending.LastError,
                    NextRetryTs = pending.NextRetryTs,
                    Persisted = true,
                    SealedTs = pending.PersistedTs
                };
                _taskStore.MarkPending(pending.CaptureId, pending.IncidentId, pending.Data, now,
                    pending.Attempts, pending.LastError, pending.NextRetryTs);
            }
            foreach (var task in _taskStore.ListAllTasks())
            {
                if (task.Status != IncidentTaskStatuses.PendingSave || string.IsNullOrWhiteSpace(task.IncidentId))
                    continue;
                if (_pending.ContainsKey(task.CaptureId)) continue;
                IncidentManifest? existing;
                try
                {
                    existing = await _store.FindManifestAsync(task.IncidentId, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IncidentIntegrityException)
                {
                    // 磁盘暂时不可读时保留待保存状态，下个周期继续核对，绝不清掉任务。
                    complete = false;
                    _logger?.LogWarning(ex, "启动恢复核对故障包失败，稍后重试：{IncidentId}", task.IncidentId);
                    continue;
                }
                if (existing is not null)
                {
                    _taskStore.MarkSaved(task.CaptureId, existing.Id, now);
                    _taskStore.DeletePending(task.CaptureId);
                }
                else
                {
                    _taskStore.MarkInterrupted(task.CaptureId, IncidentTaskStore.PendingDataMissingReason, now);
                }
            }
            _initialized = complete;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private void EnqueueSealed(IncidentCaptureData data, long now)
    {
        var captureId = string.IsNullOrWhiteSpace(data.CaptureId)
            ? IncidentCapture.NewCaptureId(data.Trigger.TriggerTs)
            : data.CaptureId;
        if (!string.Equals(data.CaptureId, captureId, StringComparison.Ordinal))
            data = data with { CaptureId = captureId };
        if (_pending.ContainsKey(captureId))
        {
            _logger?.LogWarning("忽略重复封存的故障捕获：{CaptureId}", captureId);
            return;
        }
        var incidentId = IncidentSnapshotStore.NewIdForCapture(data.Trigger.TriggerTs, captureId);
        var item = new PendingSaveItem
        {
            CaptureId = captureId,
            IncidentId = incidentId,
            Data = data,
            Persisted = false,
            SealedTs = now
        };
        _pending[captureId] = item;
        _taskStore.MarkPending(captureId, incidentId, data, now);
        try
        {
            _taskStore.SavePending(item.ToRecord(now));
            item.Persisted = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 磁盘暂不可写时保留内存待保存队列，由 DrainPendingAsync 记录失败并自动重试。
            _logger?.LogWarning(ex, "待保存故障数据落盘失败，保留内存队列并自动重试：{CaptureId}", captureId);
        }
    }

    private async Task<IReadOnlyList<IncidentManifest>> DrainPendingAsync(CancellationToken cancellationToken)
    {
        var saved = new List<IncidentManifest>();
        if (_pending.Count == 0) return saved;
        var items = _pending.Values
            .OrderBy(x => x.SealedTs)
            .ThenBy(x => x.CaptureId, StringComparer.Ordinal)
            .ToArray();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock();
            if (item.NextRetryTs is long retryAt && retryAt > now) continue;
            try
            {
                if (!item.Persisted)
                {
                    _taskStore.SavePending(item.ToRecord(now));
                    item.Persisted = true;
                }
                var existing = await _store.FindManifestAsync(item.IncidentId, cancellationToken).ConfigureAwait(false);
                IncidentManifest manifest;
                if (existing is not null)
                {
                    // 上次保存已成功但没来得及确认（或清理待保存文件失败）：按确定性编号幂等收口，不再生成第二个包。
                    manifest = existing;
                    _replay.Invalidate(manifest.Id);
                    _logger?.LogInformation("待保存故障包已存在，按幂等结果收口：{Id}", manifest.Id);
                }
                else
                {
                    manifest = await SaveCaptureAsync(item.Data, item.IncidentId, cancellationToken).ConfigureAwait(false);
                }
                _taskStore.MarkSaved(item.CaptureId, manifest.Id, _clock());
                _taskStore.DeletePending(item.CaptureId);
                _pending.Remove(item.CaptureId);
                saved.Add(manifest);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var nowFail = _clock();
                var delay = Math.Max(20, _options.PendingRetryIntervalMs);
                item.Attempts++;
                item.LastError = Clip(ex.Message, 500);
                item.NextRetryTs = nowFail + delay;
                try
                {
                    _taskStore.SavePending(item.ToRecord(nowFail));
                    item.Persisted = true;
                }
                catch (Exception persistEx) when (persistEx is IOException or UnauthorizedAccessException)
                {
                    _logger?.LogWarning(persistEx, "记录待保存故障数据重试状态失败：{CaptureId}", item.CaptureId);
                }
                _taskStore.MarkAttemptFailed(item.CaptureId, item.LastError, nowFail, item.NextRetryTs.Value);
                _logger?.LogWarning(ex, "故障包保存失败，{Delay}ms 后自动重试（第 {Attempts} 次）：{CaptureId}",
                    delay, item.Attempts, item.CaptureId);
            }
        }
        return saved;
    }

    private async Task<IncidentManifest> SaveCaptureAsync(
        IncidentCaptureData data, string incidentId, CancellationToken cancellationToken)
    {
        var mergedTriggers = data.MergedTriggers ?? [];
        var timeline = await _timeline.BuildAsync(data.WindowFromTs, data.WindowToTs, data.Trigger,
            mergedTriggers, cancellationToken).ConfigureAwait(false);
        var manifest = new IncidentManifest(
            incidentId, IncidentPrecision.FormatVersion, true, _clock(),
            data.WindowFromTs, data.WindowToTs, data.Trigger, data.Precision,
            data.Samples.Count, data.Samples.Select(x => x.TagId).Distinct().Count(),
            timeline.Events.Count, data.Gaps, timeline.Sources, timeline.Engineering, "")
        {
            TagProfiles = data.TagProfiles ?? [],
            MergedTriggers = mergedTriggers
        };
        var saved = await _store.SaveAsync(
            new IncidentPackageData(manifest, data.Samples, timeline.Events, timeline.Engineering), cancellationToken).ConfigureAwait(false);
        _replay.Invalidate(incidentId);
        _logger?.LogInformation("故障包已落盘：{Id}，触发 {Kind}，样本 {Count}，缺口 {Gaps}，时间线 {Events}",
            saved.Id, data.Trigger.Kind, data.Samples.Count, data.Gaps.Count, timeline.Events.Count);
        return saved;
    }

    /// <summary>轮询新增的 Critical 报警与停机事件，生成自动触发。</summary>
    public async Task PollEventsAsync(CancellationToken cancellationToken = default)
    {
        if (_runtime is null) return;
        var now = _clock();
        if (!_cursorInitialized)
        {
            InitializeEventCursors(now);
            _cursorInitialized = true;
            return;
        }
        const int maxEventsPerPoll = 200;
        await using var db = await _runtime.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // 复合游标 (StartTs, Id)：同一毫秒内多条报警按 ID 升序逐条处理，每轮最多 maxEventsPerPoll 条，剩余下轮继续。
        for (var i = 0; i < maxEventsPerPoll; i++)
        {
            var cursorTs = _lastAlarmCursorTs;
            var cursorId = _lastAlarmCursorId;
            var alarm = await db.AlarmEvents.AsNoTracking()
                .Where(x => x.Level >= _options.MinimumAlarmLevel &&
                    (x.StartTs > cursorTs || (x.StartTs == cursorTs && x.Id > cursorId)))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (alarm is null)
            {
                var advance = now - 5000;
                if (advance > _lastAlarmCursorTs)
                {
                    _lastAlarmCursorTs = advance;
                    _lastAlarmCursorId = 0;
                }
                break;
            }
            _lastAlarmCursorTs = alarm.StartTs;
            _lastAlarmCursorId = alarm.Id;
            TriggerEvent(new IncidentTrigger(IncidentTriggerKinds.Alarm, alarm.StartTs, alarm.Message,
                alarm.AckUser, alarm.Id, null, alarm.DeviceId, alarm.TagId));
        }

        for (var i = 0; i < maxEventsPerPoll; i++)
        {
            var cursorTs = _lastDowntimeCursorTs;
            var cursorId = _lastDowntimeCursorId;
            var downtime = await db.DowntimeEvents.AsNoTracking()
                .Where(x => x.State == LineState.Stopped &&
                    (x.StartTs > cursorTs || (x.StartTs == cursorTs && x.Id > cursorId)))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (downtime is null)
            {
                var advance = now - 5000;
                if (advance > _lastDowntimeCursorTs)
                {
                    _lastDowntimeCursorTs = advance;
                    _lastDowntimeCursorId = 0;
                }
                break;
            }
            _lastDowntimeCursorTs = downtime.StartTs;
            _lastDowntimeCursorId = downtime.Id;
            TriggerEvent(new IncidentTrigger(IncidentTriggerKinds.Downtime, downtime.StartTs,
                $"产线 #{downtime.LineId} 停机" + (downtime.Note is null ? "" : $"：{downtime.Note}"),
                downtime.CreatedBy, null, downtime.Id));
        }
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed class PendingSaveItem
    {
        public required string CaptureId { get; init; }
        public required string IncidentId { get; init; }
        public required IncidentCaptureData Data { get; init; }
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public long? NextRetryTs { get; set; }
        public bool Persisted { get; set; }
        public long SealedTs { get; init; }

        public IncidentPendingCapture ToRecord(long persistedTs) =>
            new(CaptureId, IncidentId, Data, Attempts, LastError, NextRetryTs, persistedTs);
    }
}