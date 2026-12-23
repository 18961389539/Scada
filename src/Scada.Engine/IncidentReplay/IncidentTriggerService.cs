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
/// 故障触发与封存编排：
/// - 手动触发（操作员显式请求）与自动触发（Critical 报警 / 停机事件）；
/// - 冷却窗口与事件 ID 去重，避免一次事故生成大量重复故障包；
/// - 捕获窗口结束后，合并时间线与工程版本快照并写入不可变故障包。
/// 只读取运行库事件，不持有任何 PLC 写入或控制下发能力。
/// </summary>
public sealed class IncidentTriggerService : BackgroundService
{
    private readonly IncidentRecorder _recorder;
    private readonly IncidentTimelineService _timeline;
    private readonly IncidentSnapshotStore _store;
    private readonly IncidentReplayService _replay;
    private readonly IDbContextFactory<RuntimeDbContext>? _runtime;
    private readonly IncidentOptions _options;
    private readonly Func<long> _clock;
    private readonly ILogger<IncidentTriggerService>? _logger;
    private readonly object _gate = new();
    private readonly HashSet<string> _seenEvents = new(StringComparer.Ordinal);
    private long _lastTriggerTs;
    private long _lastAlarmCursor;
    private long _lastDowntimeCursor;
    private bool _cursorInitialized;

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
        Func<long> clock)
    {
        _recorder = recorder;
        _timeline = timeline;
        _store = store;
        _replay = replay;
        _runtime = runtime;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>手动触发一次故障录制。立即返回，后台在故障后窗口结束时落盘；冷却期内重复触发返回 null。</summary>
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
                return null;
            _lastTriggerTs = trigger.TriggerTs;
            var capture = _recorder.BeginCapture(trigger);
            return new IncidentTriggerAccepted(
                $"pending-{trigger.TriggerTs}", trigger.Kind, trigger.TriggerTs,
                capture.WindowFromTs, capture.WindowToTs, "recording");
        }
    }

    /// <summary>推进录制器时钟并封存所有到期捕获。后台循环与测试共用。</summary>
    public async Task<IReadOnlyList<IncidentManifest>> AdvanceAsync(CancellationToken cancellationToken = default)
    {
        var sealedData = _recorder.Advance(_clock());
        var manifests = new List<IncidentManifest>();
        foreach (var data in sealedData)
            manifests.Add(await CompleteCaptureAsync(data, cancellationToken));
        return manifests;
    }

    /// <summary>把一次已封存的原始捕获组装为时间线 + 工程版本并落盘为不可变故障包。</summary>
    public async Task<IncidentManifest> CompleteCaptureAsync(
        IncidentCaptureData data, CancellationToken cancellationToken = default)
    {
        var id = IncidentSnapshotStore.NewId(data.Trigger.TriggerTs);
        var timeline = await _timeline.BuildAsync(data.WindowFromTs, data.WindowToTs, data.Trigger, cancellationToken);
        var manifest = new IncidentManifest(
            id, IncidentPrecision.FormatVersion, true, _clock(),
            data.WindowFromTs, data.WindowToTs, data.Trigger, data.Precision,
            data.Samples.Count, data.Samples.Select(x => x.TagId).Distinct().Count(),
            timeline.Events.Count, data.Gaps, timeline.Sources, timeline.Engineering, "");
        var saved = await _store.SaveAsync(new IncidentPackageData(manifest, data.Samples, timeline.Events, timeline.Engineering), cancellationToken);
        _replay.Invalidate(id);
        _logger?.LogInformation("故障包已落盘：{Id}，触发 {Kind}，样本 {Count}，缺口 {Gaps}，时间线 {Events}",
            id, data.Trigger.Kind, data.Samples.Count, data.Gaps.Count, timeline.Events.Count);
        return saved;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var now = _clock();
        _lastAlarmCursor = now;
        _lastDowntimeCursor = now;
        _cursorInitialized = true;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(200, _options.TriggerPollMs)));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await PollEventsAsync(stoppingToken);
                await AdvanceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>轮询新增的 Critical 报警与停机事件，生成自动触发。</summary>
    public async Task PollEventsAsync(CancellationToken cancellationToken = default)
    {
        if (_runtime is null) return;
        var now = _clock();
        if (!_cursorInitialized)
        {
            _lastAlarmCursor = now;
            _lastDowntimeCursor = now;
            _cursorInitialized = true;
            return;
        }
        await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.AsNoTracking()
            .Where(x => x.StartTs > _lastAlarmCursor && x.Level >= _options.MinimumAlarmLevel)
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (alarm is not null)
        {
            _lastAlarmCursor = alarm.StartTs;
            TriggerEvent(new IncidentTrigger(IncidentTriggerKinds.Alarm, alarm.StartTs, alarm.Message,
                alarm.AckUser, alarm.Id, null, alarm.DeviceId, alarm.TagId));
        }
        else _lastAlarmCursor = Math.Max(_lastAlarmCursor, now - 5000);

        var downtime = await db.DowntimeEvents.AsNoTracking()
            .Where(x => x.StartTs > _lastDowntimeCursor && x.State == LineState.Stopped)
            .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (downtime is not null)
        {
            _lastDowntimeCursor = downtime.StartTs;
            TriggerEvent(new IncidentTrigger(IncidentTriggerKinds.Downtime, downtime.StartTs,
                $"产线 #{downtime.LineId} 停机" + (downtime.Note is null ? "" : $"：{downtime.Note}"),
                downtime.CreatedBy, null, downtime.Id));
        }
        else _lastDowntimeCursor = Math.Max(_lastDowntimeCursor, now - 5000);
    }
}
