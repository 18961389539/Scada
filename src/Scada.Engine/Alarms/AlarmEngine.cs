using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Core.Options;
using Scada.Core.Replay;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Alarms;

/// <summary>
/// 报警判定引擎：消费实时总线、按规则产生 raise/recover/change 事件并落库。
/// 与 <see cref="AlarmService"/> 的分工：后者负责查询、确认、暂挂等读写操作，不含任何判定逻辑；
/// 判定只在这里做一份，避免"两套报警逻辑各说各话"。
/// 内部状态（_activeEventIds / _suppressed / _raiseHistory / 洪水状态）只在 <see cref="ExecuteAsync"/>
/// 的单线程循环里变更，因此这些字典不加锁；新增公开成员时必须自己保证线程安全。
/// 实时总线支持边沿日志时，报警判定以可回放的边沿为来源（通道只负责唤醒）；不支持时退回普通通道限量消费。
/// </summary>
public sealed class AlarmEngine : BackgroundService, IHealthContributor
{
    private const string AlarmSubscriptionName = "alarm-engine";
    private const int TickIntervalMs = 250;
    // 单轮最多处理的边沿/到期测点数与时间预算：给 250ms 定时判定与暂挂到期留出调度时间，持续高负载下不被饿死。
    private const int EdgeBatchSize = 256;
    private const int WakeDrainLimit = 2048;
    private const int DueBatchSize = 256;
    private const double EdgeBatchBudgetMs = 25;
    private const double DueBatchBudgetMs = 20;

    private readonly IRealtimeBus _bus;
    private readonly IConfigSnapshot _config;
    private readonly IRealtimeCache _cache;
    private readonly IDbContextFactory<ConfigDbContext> _contextFactory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly IAlarmNotifier _notifier;
    private readonly ILogger<AlarmEngine> _logger;
    private readonly AlarmShelfService _shelf;
    private readonly ScadaSettings _settings;
    private readonly AlarmFloodGuard _flood;
    private readonly INodeRole _role;
    private readonly DeviceAlarmOccupancy _occupancy;
    private readonly IReplayEventSink? _replaySink;
    private long _alignedGeneration = long.MinValue;
    private readonly Dictionary<int, bool> _suppressed = new();
    private readonly Dictionary<int, (long Ts, AlarmTransitionKind Kind)> _lastTransitions = new();
    private readonly object _transitionGate = new();
    private readonly Dictionary<int, Queue<long>> _raiseHistory = new();
    // 被洪水自动抑制的报警实例；洪水退出时逐个恢复，避免把条件抑制误解除。
    private readonly HashSet<int> _floodSuppressed = new();
    // 被设备维护工单自动屏蔽的报警实例；工单完成/取消后恢复，人工/条件抑制优先保留。
    private readonly HashSet<int> _maintenanceSuppressed = new();
    private Dictionary<int, string> _maintenanceDevices = new();
    private long _maintenanceRefreshAt;

    private readonly AlarmEvaluator _evaluator = new();
    private readonly Dictionary<int, int> _activeEventIds = new();
    private readonly Dictionary<int, bool> _activeSimulated = new();
    private Dictionary<int, Tag> _tags = new();
    private Dictionary<int, List<AlarmRule>> _rulesByTag = new();
    private Dictionary<int, AlarmRule> _rules = new();
    private int _configVersion = -1;
    // 测点下一次必须重评的时刻。0 表示配置刚加载，下一拍用当前缓存评一次。
    // 其余时刻只来自触发/恢复延时或陈旧截止，值没变且都未到期的测点不在这里。
    private readonly Dictionary<int, long> _reevaluateAt = new();
    private readonly List<int> _dueTagIds = new();
    private bool _evaluationFailed;
    private readonly object _missedEdgesLock = new();
    private readonly List<RealtimeMissedEdge> _recentMissedEdges = new();
    private long _missedEdgeTotal;

    // 报警订阅自身指标与边沿游标：读取来自任意诊断线程，统一用 Interlocked/Volatile。
    private IRealtimeSubscription? _subscription;
    private bool _useEdgeJournal;
    private long _edgeCursor;
    private long _lastSeenDropped;
    private long _subscriptionDropped;
    private long _lastSubscriptionDropTs;
    private long _edgesProcessed;
    private long _edgesReplayedAfterDrop;
    private long _edgesLost;
    private long _lastEdgeTs;
    private long _ticks;
    private long _lastTickTs;
    private bool _duePending;
    private bool _journalBacklog;
    private bool _legacyBacklog;
    private bool _recoveringFromDrop;
    private bool _resyncAfterGap;

    // 监控缺口：内存里保留未闭合缺口，同时落 RuntimeDb（无法回放时明确记录，而不是假装没发生）。
    private readonly object _gapGate = new();
    private int _gapOpenFlag;
    private long _openGapId;
    private long _openGapStartTs;
    private long _openGapFromEdge;
    private long _openGapToEdge;
    private long _openGapLostEdges;
    private long _openGapSubscriptionDropped;
    private long _gapsRecorded;
    private long _lastGapTs;

    // 主备切换按 AlarmStateMachine 表执行并记录最近一次转换。
    private AlarmEngineMode _mode = AlarmEngineMode.Standby;
    private long _roleTransitions;
    private string? _lastRoleTransition;
    private long _lastRoleTransitionTs;
    private bool _takeoverResyncNeeded;

    public AlarmEngine(
        IRealtimeBus bus,
        IConfigSnapshot config,
        IRealtimeCache cache,
        IDbContextFactory<ConfigDbContext> contextFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IAlarmNotifier notifier,
        ILogger<AlarmEngine> logger,
        AlarmShelfService? shelf = null,
        Microsoft.Extensions.Options.IOptions<ScadaSettings>? options = null,
        AlarmFloodGuard? floodGuard = null,
        INodeRole? role = null,
        DeviceAlarmOccupancy? occupancy = null,
        IReplayEventSink? replaySink = null)
    {
        _shelf = shelf ?? new AlarmShelfService(contextFactory, runtimeFactory, notifier);
        _settings = options?.Value ?? new ScadaSettings();
        _flood = floodGuard ?? new AlarmFloodGuard(_settings);
        _role = role ?? new StandaloneNodeRole();
        _occupancy = occupancy ?? new DeviceAlarmOccupancy();
        _replaySink = replaySink;
        _bus = bus;
        _config = config;
        _cache = cache;
        _contextFactory = contextFactory;
        _runtimeFactory = runtimeFactory;
        _notifier = notifier;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 租约随 ExecuteAsync 结束释放：服务重启后旧队列必须摘掉，否则会留下一个没人读的满队列。
        // 报警走独立通道：队列深度/拒收数单独统计，队列溢出不会和界面积压混在一起。
        using var subscription = _bus.SubscribeAlarm(out var reader);
        _subscription = subscription as IRealtimeSubscription;
        _useEdgeJournal = _bus.SupportsEdgeReplay;
        // 启动时从当前位置开始消费边沿：之前的历史由当前缓存与恢复流程对齐。
        if (_useEdgeJournal) Interlocked.Exchange(ref _edgeCursor, _bus.EdgeCount);
        Interlocked.Exchange(ref _lastSeenDropped, _subscription?.Dropped ?? 0);
        ReloadConfigIfNeeded();
        await AlignWithRoleAsync(stoppingToken);
        using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(TickIntervalMs));
        var tick = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
        var ready = reader.WaitToReadAsync(stoppingToken).AsTask();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // 有未处理完的边沿/到期项时不等待新事件，立即继续下一轮（每轮仍先检查 250ms 定时拍，保证定时任务不被饿死）。
                if (!_duePending && !_journalBacklog && !_legacyBacklog)
                    await Task.WhenAny(ready, tick);

                ReloadConfigIfNeeded();
                await AlignWithRoleAsync(stoppingToken);

                var ticked = false;
                if (tick.IsCompleted)
                {
                    if (!await tick) break;
                    ticked = true;
                    tick = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
                }
                if (ready.IsCompleted)
                {
                    if (ready.IsCompletedSuccessfully && ready.Result)
                        ready = reader.WaitToReadAsync(stoppingToken).AsTask();
                    else
                        // 总线通道已完成（例如总线被释放）：不再等待唤醒，仅靠定时拍推进。
                        ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
                }

                if (!_role.IsActive)
                {
                    // 备机不评估、不写库：清空唤醒队列、边沿游标追平最新，并重置拒收基线（接管后只统计主机期间新增拒收）。
                    DrainChannel(reader);
                    Interlocked.Exchange(ref _lastSeenDropped, _subscription?.Dropped ?? 0);
                    if (_useEdgeJournal) Interlocked.Exchange(ref _edgeCursor, _bus.EdgeCount);
                    _duePending = false;
                    _journalBacklog = false;
                    _legacyBacklog = false;
                    continue;
                }

                var now = ScadaTime.NowMs();
                if (ticked)
                {
                    Interlocked.Exchange(ref _lastTickTs, now);
                    Interlocked.Increment(ref _ticks);
                    // 定时判定优先于积压处理：暂挂到期、洪水退出必须按时执行。
                    await TickManagementAsync(now, stoppingToken);
                }
                await ObserveSubscriptionDropsAsync(now, stoppingToken);
                await CollectMissedEdgesAsync(now, stoppingToken);
                if (ticked || _duePending)
                    _duePending = await EvaluateDueAsync(now, stoppingToken);

                if (_useEdgeJournal)
                {
                    DrainChannel(reader, WakeDrainLimit);
                    var (_, more) = await ProcessJournalRoundAsync(stoppingToken);
                    _journalBacklog = more;
                    _legacyBacklog = false;
                }
                else
                {
                    _journalBacklog = false;
                    _legacyBacklog = await DrainLegacyChannelAsync(reader, stoppingToken);
                }

                if (_duePending)
                    _duePending = await EvaluateDueAsync(ScadaTime.NowMs(), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
    }

    private static void DrainChannel(ChannelReader<TagValue> reader, int max = int.MaxValue)
    {
        for (var n = 0; n < max && reader.TryRead(out _); n++) { }
    }

    // 普通通道模式（总线不支持边沿回放）：限量消费，每轮都回到主循环检查定时拍，不再无界 while 抢占调度。
    private async Task<bool> DrainLegacyChannelAsync(ChannelReader<TagValue> reader, CancellationToken cancellationToken)
    {
        var processed = 0;
        var more = false;
        var started = Stopwatch.GetTimestamp();
        while (reader.TryRead(out var value))
        {
            await EvaluateAsync(value, value.Ts, cancellationToken);
            processed++;
            if (processed >= EdgeBatchSize || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= EdgeBatchBudgetMs)
            {
                more = true;
                break;
            }
        }
        return more && (reader.CanCount ? reader.Count > 0 : true);
    }

    // 报警通道溢出的样本不会静默消失：总线上按测点合并成区间，这里定位到测点和时间范围。
    // 支持边沿日志时由边沿回放还原过程，这里只做诊断记录；不支持回放时退回按当前缓存值重评并保留监控缺口。
    public long MissedEdgeTotal => Interlocked.Read(ref _missedEdgeTotal);

    public IReadOnlyList<RealtimeMissedEdge> RecentMissedEdges
    {
        get { lock (_missedEdgesLock) return _recentMissedEdges.ToArray(); }
    }

    private async Task CollectMissedEdgesAsync(long now, CancellationToken cancellationToken)
    {
        var edges = _bus.DrainMissedEdges();
        foreach (var edge in edges)
        {
            Interlocked.Increment(ref _missedEdgeTotal);
            lock (_missedEdgesLock)
            {
                _recentMissedEdges.Add(edge);
                if (_recentMissedEdges.Count > 128) _recentMissedEdges.RemoveAt(0);
            }
            _logger.LogWarning(
                "报警队列溢出：测点 #{TagId} 在 {FromTs}～{ToTs} 之间丢弃 {Dropped} 条采样，{Mode}",
                edge.TagId, edge.FromTs, edge.ToTs, edge.Dropped,
                _useEdgeJournal ? "将从关键边沿日志按序号补放" : "可能漏掉边沿，按当前缓存值重评");
            if (_useEdgeJournal) continue;
            var latest = _cache.Get(edge.TagId);
            if (latest is not null) await EvaluateAsync(latest, now, cancellationToken);
        }
        if (!_useEdgeJournal) await CloseGapIfCaughtUpAsync("已按当前缓存值对齐（边沿区段无法回放）", cancellationToken);
    }

    private async Task ObserveSubscriptionDropsAsync(long now, CancellationToken cancellationToken)
    {
        var current = _subscription?.Dropped ?? 0;
        var previous = Interlocked.Exchange(ref _lastSeenDropped, current);
        var delta = current - previous;
        if (delta <= 0) return;
        Interlocked.Add(ref _subscriptionDropped, delta);
        Interlocked.Exchange(ref _lastSubscriptionDropTs, now);
        _logger.LogWarning("报警订阅 {Name} 拒收 {Delta} 条采样（累计 {Total}），{Mode}",
            _subscription?.Name ?? AlarmSubscriptionName, delta, current,
            _useEdgeJournal ? "将由关键边沿日志补放" : "无法回放，按当前缓存值重评并记录监控缺口");
        if (_useEdgeJournal)
        {
            // 边沿日志可回放：标记正在补放；若环形窗口已覆盖未消费区段，ProcessJournalRoundAsync 会记监控缺口。
            _recoveringFromDrop = true;
            return;
        }
        await RecordGapAsync(0, 0, delta, "报警订阅拒收且总线不支持边沿回放，已按当前缓存值重评", now, cancellationToken);
    }

    // 边沿回放：按序号消费关键边沿（支持多边沿还原短越限过程），单轮受条数与时间预算约束。
    private async Task<(int Processed, bool More)> ProcessJournalRoundAsync(CancellationToken cancellationToken)
    {
        var cursor = Interlocked.Read(ref _edgeCursor);
        var replay = _bus.ReadEdgesSince(cursor, EdgeBatchSize);
        if (replay.EvictedThrough > cursor)
        {
            var lostFrom = cursor + 1;
            var lostTo = replay.EvictedThrough;
            var lost = lostTo - cursor;
            Interlocked.Add(ref _edgesLost, lost);
            Interlocked.Exchange(ref _edgeCursor, lostTo);
            cursor = lostTo;
            _logger.LogWarning(
                "关键边沿日志已覆盖未消费区段：序号 {From}～{To} 共 {Lost} 条边沿无法回放，保留监控缺口并用当前缓存重评",
                lostFrom, lostTo, lost);
            await RecordGapAsync(lostFrom, lostTo, lost, "关键边沿日志已覆盖未消费区段，无法回放", ScadaTime.NowMs(), cancellationToken);
            ScheduleResync();
        }

        var processed = 0;
        var lastIndex = cursor;
        var lastTs = 0L;
        var stoppedByBudget = false;
        var started = Stopwatch.GetTimestamp();
        foreach (var edge in replay.Edges)
        {
            if (edge.Index <= lastIndex) continue;
            if (processed > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= EdgeBatchBudgetMs)
            {
                stoppedByBudget = true;
                break;
            }
            // 用边沿自带的原始采样时刻评估，使 raise/recover 的 StartTs/EndTs 还原真实越限过程。
            await EvaluateAsync(edge.Value, edge.Value.Ts, cancellationToken);
            processed++;
            lastIndex = edge.Index;
            lastTs = edge.Value.Ts;
        }

        if (processed > 0)
        {
            Interlocked.Exchange(ref _edgeCursor, lastIndex);
            Interlocked.Add(ref _edgesProcessed, processed);
            Interlocked.Exchange(ref _lastEdgeTs, lastTs);
            if (_recoveringFromDrop) Interlocked.Add(ref _edgesReplayedAfterDrop, processed);
        }

        var latest = _bus.EdgeCount;
        var caughtUp = (!stoppedByBudget || processed == 0) && lastIndex >= latest;
        if (caughtUp)
        {
            _recoveringFromDrop = false;
            if (_resyncAfterGap)
            {
                ScheduleResync();
                _resyncAfterGap = false;
            }
            await CloseGapIfCaughtUpAsync("已追平边沿日志", cancellationToken);
        }
        return (processed, !caughtUp);
    }

    private void ScheduleResync()
    {
        foreach (var tagId in _rulesByTag.Keys) _reevaluateAt[tagId] = 0;
        _duePending = true;
    }

    // 采集在数值、文本、质量都没变时只刷新缓存、不推总线。延时和陈旧不能靠下一次变化事件，
    // 所以按到期时刻唤醒：到点的规则继续评，缓存时间戳被静默推进的测点只把陈旧截止往后挪。
    // 单轮限制条数与时间，返回 true 表示还有到期项需要下一轮继续处理。
    private async Task<bool> EvaluateDueAsync(long now, CancellationToken cancellationToken)
    {
        _dueTagIds.Clear();
        var truncated = false;
        foreach (var (tagId, at) in _reevaluateAt)
        {
            if (at > now) continue;
            if (_dueTagIds.Count >= DueBatchSize)
            {
                truncated = true;
                break;
            }
            _dueTagIds.Add(tagId);
        }
        if (_dueTagIds.Count == 0) return false;

        var cursorSnapshot = _useEdgeJournal ? Interlocked.Read(ref _edgeCursor) : long.MaxValue;
        var more = truncated;
        var processed = 0;
        var started = Stopwatch.GetTimestamp();
        foreach (var tagId in _dueTagIds)
        {
            if (processed > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= DueBatchBudgetMs)
            {
                more = true;
                break;
            }
            if (!_reevaluateAt.TryGetValue(tagId, out var due) || due > now) continue;
            if (!_tags.TryGetValue(tagId, out var tag) || !_rulesByTag.TryGetValue(tagId, out var rules))
            {
                _reevaluateAt.Remove(tagId);
                continue;
            }

            var value = _cache.Get(tagId);
            if (value is null)
            {
                _reevaluateAt.Remove(tagId);
                continue;
            }

            if (_useEdgeJournal && _bus.LatestEdgeIndexForTag(tagId) > cursorSnapshot)
            {
                // 该测点还有未消费的边沿：先让边沿按原序处理，不能用更新后的缓存值直接判定延时/陈旧。
                more = true;
                continue;
            }

            var staleMs = StaleWindow(tag);
            if (due != 0 && now <= value.Ts + staleMs && !TimerDue(rules, now))
            {
                RememberNextDue(tagId, value.Ts, now, staleMs, rules);
                continue;
            }

            await EvaluateAsync(value, now, cancellationToken);
            processed++;
        }
        return more;
    }

    private async Task EvaluateAsync(TagValue value, long now, CancellationToken cancellationToken)
    {
        ReloadConfigIfNeeded();
        if (!_tags.TryGetValue(value.TagId, out var tag) || !_rulesByTag.TryGetValue(value.TagId, out var rules))
        {
            _reevaluateAt.Remove(value.TagId);
            return;
        }
        if (tag.Kind == Core.Enums.TagKind.Calculated && (value.DefinitionRevision != tag.CalculationRevision || value.Ts <= _config.LoadedAt))
        {
            _reevaluateAt.Remove(value.TagId);
            return;
        }
        // 陈旧判定按测点自身的有效采集周期：多档位设备上慢档测点的更新间隔本来就长于设备默认周期。
        var sampleTs = value.Ts;
        var staleMs = StaleWindow(tag);
        if (now - sampleTs > staleMs) value = value with { Quality = Core.Enums.TagQuality.Bad };
        // 复合条件需要读取其他测点的当前值：与主测点使用同一套陈旧判定，坏质量由评估器保持现有状态。
        TagValue? Lookup(int id)
        {
            var other = _cache.Get(id);
            if (other is null) return null;
            if (!_tags.TryGetValue(id, out var otherTag)) return other;
            var otherStale = StaleWindow(otherTag);
            return now - other.Ts > otherStale ? other with { Quality = Core.Enums.TagQuality.Bad } : other;
        }

        _evaluationFailed = false;
        try
        {
            // 设备退出仿真或主测点收到正式样本时，先结束仍活动的演练报警，再按现条件决定是否升正式报警。
            await CloseSimulatedOnOfficialAsync(tag, value, now, cancellationToken);

            foreach (var transition in _evaluator.Evaluate(tag, value, rules, now, Lookup,
                         DeviceOf(tag) is { SimulationEnabled: true }, IsOfficialActive, IsInputSimulated))
                await ApplyTransitionAsync(tag, transition with { Value = transition.Value with { Ts = now } }, cancellationToken);
        }
        finally
        {
            RememberNextDue(value.TagId, sampleTs, now, staleMs, rules);
            // 落库失败会撤回闩锁。若这里跟着休眠到陈旧截止，这条报警要等十几秒才重试。
            if (_evaluationFailed) _reevaluateAt[value.TagId] = 0;
        }
    }

    private long StaleWindow(Tag tag) =>
        tag.DeviceId is int deviceId && _config.TryGetDevice(deviceId, out var device)
            ? Math.Max(15000L, ScanCadence.Effective(device, tag) * 3L)
            : Math.Max(15000L, tag.CalculationIntervalMs * 3L);

    private bool TimerDue(IReadOnlyList<AlarmRule> rules, long now)
    {
        foreach (var rule in rules)
            if (_evaluator.NextTimerDue(rule) is long at && at <= now) return true;
        return false;
    }

    private void RememberNextDue(int tagId, long sampleTs, long evaluatedAt, long staleMs, IReadOnlyList<AlarmRule> rules)
    {
        long? next = null;
        if (evaluatedAt <= sampleTs + staleMs)
            next = sampleTs + staleMs + 1;
        foreach (var rule in rules)
        {
            // 这次评估没把到点的计时消化掉（坏质量或表达式无法判定会跳过状态机），
            // 不能把已经过去的时刻再登记上，否则这个测点会每拍空转。
            if (_evaluator.NextTimerDue(rule) is not long at || at <= evaluatedAt) continue;
            if (next is null || at < next) next = at;
        }

        if (next is long due) _reevaluateAt[tagId] = due;
        else _reevaluateAt.Remove(tagId);
    }

    private const string SimulationEndedReason = "仿真结束";

    private bool IsOfficialSample(Tag tag, TagValue value) =>
        !value.Simulated && DeviceOf(tag) is not { SimulationEnabled: true };

    private async Task CloseSimulatedOnOfficialAsync(Tag tag, TagValue value, long now, CancellationToken cancellationToken)
    {
        if (!IsOfficialSample(tag, value) || !_rulesByTag.TryGetValue(tag.Id, out var rules)) return;
        foreach (var rule in rules)
        {
            if (rule.TagId != tag.Id || !_activeEventIds.TryGetValue(rule.Id, out var eventId)) continue;
            try
            {
                await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
                var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == eventId, cancellationToken);
                if (alarm is null || alarm.EndTs is not null || !alarm.Simulated) continue;

                var areaId = AreaOf(tag);
                var wasFlood = _floodSuppressed.Remove(eventId);
                if (wasFlood) _flood.RemoveSuppressed(areaId, eventId);
                alarm.EndTs = now;
                alarm.EndReason = SimulationEndedReason;
                if (wasFlood)
                {
                    var keep = rule.SuppressMode == AlarmSuppressMode.None ? null : SuppressionReason(rule);
                    alarm.Suppressed = keep is not null;
                    alarm.SuppressReason = keep;
                }

                _suppressed.Remove(rule.Id);
                db.AlarmActivities.Add(Activity(alarm, "recover", SimulationEndedReason));
                await AlarmEventOutboxWriter.AddAsync(db, alarm, "recover", now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                _occupancy.Remove(alarm.DeviceId, alarm.Simulated);
                _activeEventIds.Remove(rule.Id);
                _activeSimulated.Remove(rule.Id);
                _evaluator.ClearActive(rule.Id);
                await NotifyAsync(alarm, "recover", cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _evaluationFailed = true;
                _logger.LogError(ex, "结束演练报警规则 {RuleId} 失败", rule.Id);
            }
        }
    }

    private async Task ApplyTransitionAsync(Tag triggerTag, AlarmTransition transition, CancellationToken cancellationToken)
    {
        var rule = transition.Rule;
        // 复合条件规则可能由引用测点触发，事件必须归属规则的主测点（区域、设备、消息都以主测点为准）。
        var tag = _tags.TryGetValue(rule.TagId, out var primary) ? primary : triggerTag;
        var areaId = AreaOf(tag);
        using var correlationScope = CorrelationContext.With(CorrelationContext.Current ?? CorrelationContext.NewId());
        // 乱序旧事件不得回退状态：同一规则只接受时间单调推进的事件，同一时刻同类重复事件直接忽略。
        lock (_transitionGate)
        {
            if (_lastTransitions.TryGetValue(rule.Id, out var last)
                && (transition.Value.Ts < last.Ts
                    || transition.Value.Ts == last.Ts && transition.Kind == last.Kind))
            {
                _logger.LogDebug("忽略乱序/重复报警事件：RuleId={RuleId}, Kind={Kind}, Ts={Ts}, LastTs={LastTs}", rule.Id, transition.Kind, transition.Value.Ts, last.Ts);
                return;
            }
        }
        var latched = false;
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);

            if (transition.Kind == AlarmTransitionKind.Raise)
            {
                if (_activeEventIds.TryGetValue(rule.Id, out _))
                {
                    RememberTransition(rule.Id, transition);
                    latched = true;
                    return;
                }
                var existing = await db.AlarmEvents.FirstOrDefaultAsync(x => x.RuleId == rule.Id && x.EndTs == null, cancellationToken);
                if (existing is not null)
                {
                    // 主备接管/边沿重放再次触发：状态机判定为 already-active（拒绝重复创建），复用未结束事件并记录合并次数。
                    var duplicate = AlarmStateMachine.Decide(AlarmStateMachine.LifecycleOf(existing), AlarmLifecycleEvent.Raise);
                    _ = AlarmStateMachine.DecideStatus(existing, AlarmLifecycleEvent.Raise);
                    if (!duplicate.Allowed)
                    {
                        existing.MergedCount++;
                        db.AlarmActivities.Add(new AlarmActivity
                        {
                            AlarmEventId = existing.Id, Ts = transition.Value.Ts, Action = "merge",
                            Note = "重复触发已合并到未关闭报警，不新建事件",
                            CorrelationId = CorrelationContext.Current
                        });
                        await db.SaveChangesAsync(cancellationToken);
                        await NotifyAsync(existing, "change", cancellationToken);
                    }
                    _evaluator.RestoreActive(rule.Id);
                    _activeEventIds[rule.Id] = existing.Id;
                    _activeSimulated[rule.Id] = existing.Simulated;
                    _suppressed[rule.Id] = existing.Suppressed;
                    if (existing.SuppressSource == "Maintenance" || existing.SuppressSource == "Flood") _suppressed[rule.Id] = true;
                    RememberTransition(rule.Id, transition);
                    latched = true;
                    return;
                }

                // 设备维护期间自动屏蔽：工单进行中/挂起或资产处于 Maintenance 时，新报警照常记录但标记
                // Suppressed(Maintenance) 不发声、不外发，工单结束自动解除。
                await RefreshMaintenanceAsync(ScadaTime.NowMs(), cancellationToken);
                var maintenanceReason = tag.DeviceId is int dev && _maintenanceDevices.TryGetValue(dev, out var work) ? work : null;
                var decision = _flood.OnRaise(areaId, transition.Value.Ts, transition.Value.Simulated || DeviceOf(tag) is { SimulationEnabled: true });
                var alarm = NewAlarm(tag, rule, transition, end: false);
                ApplyFlags(alarm, rule, transition.Value.Ts, maintenanceReason);
                var floodSuppressed = ShouldSuppressByFlood(alarm, rule, decision) && !decision.Entered;
                if (floodSuppressed)
                {
                    alarm.Suppressed = true;
                    alarm.SuppressReason = FloodReason(areaId, decision.Count);
                    alarm.SuppressSource = "Flood";
                }

                // 设备级首出：同一设备当前没有其他同类（正式或演练）活动报警时，本条就是本次报警片段的根因候选。
                // 演练默认不参与正式首出判定，避免把演练当成现场根因。计数在内存里，接管时按库里的未结束事件重建。
                if (tag.DeviceId is int deviceId && !_occupancy.Any(deviceId, alarm.Simulated))
                    alarm.FirstUp = true;

                db.AlarmEvents.Add(alarm);
                db.AlarmActivities.Add(Activity(alarm, "raise", RaiseNote(alarm)));
                if (alarm.Suppressed && alarm.SuppressSource == "Maintenance")
                    db.AlarmActivities.Add(Activity(alarm, "suppress", alarm.SuppressReason));
                await AlarmEventOutboxWriter.AddAsync(db, alarm, "raise", transition.Value.Ts, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                _occupancy.Add(alarm.DeviceId, alarm.Simulated);
                _activeEventIds[rule.Id] = alarm.Id;
                _activeSimulated[rule.Id] = alarm.Simulated;
                latched = true;
                _suppressed[rule.Id] = alarm.Suppressed;
                if (floodSuppressed) TrackFloodSuppressed(areaId, alarm.Id);
                if (alarm.SuppressSource == "Maintenance") _maintenanceSuppressed.Add(alarm.Id);
                RecordReplayAlarm(rule, tag, alarm, transition, "raise");
                await NotifyAsync(alarm, "raise", cancellationToken);

                if (decision.Entered) await OnFloodEnteredAsync(areaId, decision, cancellationToken);
                if (decision.Exited) await ReleaseFloodSuppressionAsync(areaId, cancellationToken);
            }
            else if (transition.Kind == AlarmTransitionKind.Recover)
            {
                if (!_activeEventIds.TryGetValue(rule.Id, out var eventId))
                {
                    RememberTransition(rule.Id, transition);
                    latched = true;
                    return;
                }

                var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == eventId, cancellationToken);
                if (alarm is null || alarm.EndTs is not null)
                {
                    RememberTransition(rule.Id, transition);
                    _activeEventIds.Remove(rule.Id);
                    _activeSimulated.Remove(rule.Id);
                    latched = true;
                    return;
                }
                if (transition.Value.Ts < alarm.StartTs)
                {
                    RememberTransition(rule.Id, transition);
                    latched = true;
                    return;
                }

                // 仿真样本不得结束正式未结束报警；评估器通常已拦截，这里再守一道。
                if (!alarm.Simulated && (transition.Value.Simulated || DeviceOf(tag) is { SimulationEnabled: true }))
                {
                    RememberTransition(rule.Id, transition);
                    _evaluator.RestoreActive(rule.Id);
                    latched = true;
                    return;
                }

                // 状态转换表：恢复（Unack→RtnUnack / Acked→Normal）或规则停用（OutOfService，EndReason=停用：原因）。
                var lifecycleEvent = rule.OutOfService ? AlarmLifecycleEvent.OutOfService : AlarmLifecycleEvent.Recover;
                var stateDecision = AlarmStateMachine.Decide(AlarmStateMachine.LifecycleOf(alarm), lifecycleEvent);
                if (!stateDecision.Allowed)
                {
                    RememberTransition(rule.Id, transition);
                    _activeEventIds.Remove(rule.Id);
                    _activeSimulated.Remove(rule.Id);
                    latched = true;
                    return;
                }

                // 洪水抑制随报警恢复结束：恢复记录仍应进入操作员视图（RTN 未确认）。
                var wasFlood = _floodSuppressed.Remove(eventId);
                if (wasFlood) _flood.RemoveSuppressed(areaId, eventId);
                _maintenanceSuppressed.Remove(eventId);
                alarm.EndTs = transition.Value.Ts;
                if (rule.OutOfService) alarm.EndReason = Trim($"停用：{rule.OutOfServiceReason}", 100);
                else if (!rule.Enabled) alarm.EndReason = "规则已禁用";
                alarm.OutOfService = rule.OutOfService;
                if (wasFlood)
                {
                    var keep = rule.SuppressMode == AlarmSuppressMode.None ? null : SuppressionReason(rule);
                    alarm.Suppressed = keep is not null;
                    alarm.SuppressReason = keep;
                    alarm.SuppressSource = keep is null ? null : "Condition";
                }

                _suppressed.Remove(rule.Id);
                db.AlarmActivities.Add(Activity(alarm, "recover", alarm.EndReason));
                await AlarmEventOutboxWriter.AddAsync(db, alarm, "recover", transition.Value.Ts, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                _occupancy.Remove(alarm.DeviceId, alarm.Simulated);
                _activeEventIds.Remove(rule.Id);
                _activeSimulated.Remove(rule.Id);
                latched = true;
                RecordReplayAlarm(rule, tag, alarm, transition, "recover");
                await NotifyAsync(alarm, "recover", cancellationToken);
            }
            else
            {
                // 变位不计入洪水，避免一个抖动开关抑制同区域的低等级报警。
                var alarm = NewAlarm(tag, rule, transition, end: true);
                ApplyFlags(alarm, rule, transition.Value.Ts);
                db.AlarmEvents.Add(alarm);
                db.AlarmActivities.Add(Activity(alarm, "change", RaiseNote(alarm)));
                await AlarmEventOutboxWriter.AddAsync(db, alarm, "change", transition.Value.Ts, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                latched = true;
                RecordReplayAlarm(rule, tag, alarm, transition, "change");
                await NotifyAsync(alarm, "change", cancellationToken);
            }
            RememberTransition(rule.Id, transition);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!latched) _evaluator.Revert(transition);
            _evaluationFailed = true;
            _logger.LogError(ex, "处理报警规则 {RuleId} 失败", rule.Id);
        }
    }

    private void RememberTransition(int ruleId, AlarmTransition transition)
    {
        lock (_transitionGate) _lastTransitions[ruleId] = (transition.Value.Ts, transition.Kind);
    }

    // 事件快照：类别/后果/响应时间随规则在触发时固化，消息同时生成中英文，规则后续修改或删除不影响历史。
    private AlarmEvent NewAlarm(Tag tag, AlarmRule rule, AlarmTransition transition, bool end)
    {
        var device = DeviceOf(tag);
        return new AlarmEvent
        {
            TagId = tag.Id,
            DeviceId = tag.DeviceId,
            RuleId = rule.Id,
            Level = rule.Level,
            Category = rule.Category,
            Consequence = rule.Consequence,
            ResponseTimeSec = rule.ResponseTimeSec,
            Value = transition.Value.Value,
            StartTs = transition.Value.Ts,
            EndTs = end ? transition.Value.Ts : null,
            Message = AlarmMessageBuilder.Build(tag, device, rule, transition.Value.Value, transition.PreviousValue, transition.Value.Quality),
            MessageEn = AlarmMessageBuilder.BuildEn(tag, device, rule, transition.Value.Value, transition.PreviousValue, transition.Value.Quality),
            Simulated = transition.Value.Simulated || device is { SimulationEnabled: true }
        };
    }

    private bool ShouldSuppressByFlood(AlarmEvent alarm, AlarmRule rule, AlarmFloodDecision decision) =>
        !alarm.Simulated && decision.Suppress && rule.Level <= _flood.SuppressMaxLevel && !alarm.Shelved && !alarm.Suppressed && !alarm.Chattering;

    private void RecordReplayAlarm(AlarmRule rule, Tag tag, AlarmEvent alarm, AlarmTransition transition, string kind)
    {
        if (_replaySink is null) return;
        try
        {
            _replaySink.RecordAlarm(new ReplayAlarmEvent
            {
                RuleId = rule.Id,
                TagId = tag.Id,
                Kind = kind,
                Ts = transition.Value.Ts,
                // raise/recover/change 都记录本次判定值，与离线重算的 ReplayAlarmEvent 口径一致；
                // 报警起值仍保存在 AlarmEvent.Value 供页面与报表使用。
                Value = transition.Value.Value,
                Quality = transition.Value.Quality,
                Level = alarm.Level,
                Simulated = alarm.Simulated
            });
        }
        catch (Exception ex)
        {
            // 现场录制侧异常不能改变报警落库、去重或通知结果。
            _logger.LogWarning(ex, "记录报警回放事件失败，规则 {RuleId}", rule.Id);
        }
    }

    private void TrackFloodSuppressed(int? areaId, int eventId)
    {
        _floodSuppressed.Add(eventId);
        _flood.TrackSuppressed(areaId, eventId);
    }

    // 进入洪水时补齐首出，并把区域内已活动的低等级报警一并抑制。
    // 候选来自内存里的活动规则报警，区域用测点当前配置判断，只按这些 Id 回表。
    private async Task OnFloodEnteredAsync(int? areaId, AlarmFloodDecision decision, CancellationToken cancellationToken)
    {
        // 洪水触发系统级告警（独立于是否自动抑制低等级报警）；区域/全局路由均可收到。
        await EnsureFloodSystemAlarmAsync(areaId, decision, cancellationToken);
        if (!_flood.AutoSuppress && !_flood.FirstOutEnabled) return;
        var ids = ActiveOfficialEventIdsInArea(areaId);
        if (ids.Count == 0) return;
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var since = ScadaTime.NowMs() - AlarmFloodGuard.WindowMs;
            var loaded = new List<AlarmEvent>(ids.Count);
            foreach (var chunk in ids.Chunk(500))
            {
                var idChunk = chunk;
                loaded.AddRange(await db.AlarmEvents
                    .Where(x => idChunk.Contains(x.Id) && x.EndTs == null && x.RuleId != null && x.StartTs >= since && !x.Shelved && !x.Suppressed && !x.Chattering && !x.Simulated)
                    .ToListAsync(cancellationToken));
            }

            var candidates = loaded.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(2000).ToList();

            var first = _flood.FirstOutEnabled ? candidates.FirstOrDefault() : null;
            if (first is not null)
            {
                first.FirstOut = true;
                _flood.MarkFirstOut(areaId, first.Id);
                db.AlarmActivities.Add(Activity(first, "firstout", "洪水首出"));
            }

            var suppressed = _flood.AutoSuppress
                ? candidates.Where(x => x.Id != first?.Id && x.Level <= _flood.SuppressMaxLevel).ToList()
                : [];
            var reason = FloodReason(areaId, decision.Count);
            var floodNow = ScadaTime.NowMs();
            foreach (var alarm in suppressed)
            {
                alarm.Suppressed = true;
                alarm.SuppressReason = reason;
                alarm.SuppressSource = "Flood";
                alarm.SuppressedBy = "system:flood";
                alarm.SuppressedTs ??= floodNow;
                if (alarm.RuleId is int ruleId) _suppressed[ruleId] = true;
                TrackFloodSuppressed(areaId, alarm.Id);
                db.AlarmActivities.Add(Activity(alarm, "suppress", reason));
            }

            await AlarmEventOutboxWriter.AddRangeAsync(db, suppressed.Select(alarm => (alarm, "suppress")), cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var alarm in suppressed) await NotifyAsync(alarm, "suppress", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "洪水抑制处理失败");
        }
    }

    private async Task ReleaseFloodSuppressionAsync(int? areaId, CancellationToken cancellationToken)
    {
        var ids = _flood.ReleaseSuppressed(areaId);
        if (ids.Count > 0)
        {
            try
            {
                await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
                var alarms = await db.AlarmEvents.Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
                var changed = new List<(AlarmEvent Alarm, string Action)>();
                foreach (var alarm in alarms)
                {
                    if (!_floodSuppressed.Remove(alarm.Id)) continue;
                    // 人工/维护抑制优先：洪水退出不能静默解除这些来源的抑制。
                    if (alarm.EndTs is null && alarm.Suppressed && alarm.SuppressSource is "Manual" or "Maintenance")
                    {
                        if (alarm.RuleId is int rid) _suppressed[rid] = true;
                        continue;
                    }
                    var rule = alarm.RuleId is int ruleId && _rules.TryGetValue(ruleId, out var found) ? found : null;
                    var reason = rule is null || rule.SuppressMode == AlarmSuppressMode.None ? null : SuppressionReason(rule);
                    alarm.Suppressed = reason is not null;
                    alarm.SuppressReason = reason;
                    alarm.SuppressSource = reason is null ? null : "Condition";
                    if (reason is null)
                    {
                        alarm.SuppressedBy = null;
                        alarm.SuppressedTs = null;
                        alarm.SuppressUntilTs = null;
                    }
                    if (alarm.RuleId is int id) _suppressed[id] = alarm.Suppressed;
                    if (alarm.EndTs is null)
                    {
                        var action = reason is null ? "unsuppress" : "suppress";
                        db.AlarmActivities.Add(Activity(alarm, action, reason ?? "洪水结束"));
                        changed.Add((alarm, action));
                    }
                }

                await AlarmEventOutboxWriter.AddRangeAsync(db, changed.Select(x => (x.Alarm, x.Action)), cancellationToken: cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                foreach (var (alarm, action) in changed) await NotifyAsync(alarm, action, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "解除洪水抑制失败");
            }
        }
        await CloseFloodSystemAlarmAsync(areaId, cancellationToken);
    }

    // 报警洪水系统级告警：进入洪水时新建一条无测点/无设备的诊断类 Critical 报警（同一区域去重），
    // 写发件箱走统一通知路由（标签/区域为空时按洪水区域路由），洪水退出时自动恢复关闭。
    private async Task EnsureFloodSystemAlarmAsync(int? areaId, AlarmFloodDecision decision, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var exists = await db.AlarmEvents.AsNoTracking().AnyAsync(x =>
                x.EndTs == null && x.FloodAreaId == areaId && x.RuleId == null && x.TagId == null && x.DeviceId == null
                && x.Category == AlarmCategory.Diagnostic, cancellationToken);
            if (exists) return;
            var now = ScadaTime.NowMs();
            var areaName = areaId is int id
                ? (_config.TryGetArea(id, out var found) ? found.Name : $"区域 #{id}")
                : "全部区域";
            var minutes = Math.Max(1, (int)(AlarmFloodGuard.WindowMs / 60000));
            var alarm = new AlarmEvent
            {
                Level = AlarmLevel.Critical,
                Category = AlarmCategory.Diagnostic,
                Consequence = AlarmConsequence.Major,
                Value = decision.Count,
                StartTs = now,
                FloodAreaId = areaId,
                Message = Trim($"报警洪水：{areaName} {minutes} 分钟内 {decision.Count} 条报警，触发系统级告警", 500),
                MessageEn = Trim($"Alarm flood: {decision.Count} alarms in {minutes} min in {areaName}; system-level alarm raised", 500),
                CorrelationId = CorrelationContext.Current ?? CorrelationContext.NewId()
            };
            db.AlarmEvents.Add(alarm);
            db.AlarmActivities.Add(Activity(alarm, "raise", "报警洪水触发系统级告警"));
            await AlarmEventOutboxWriter.AddAsync(db, alarm, "raise", now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await NotifyAsync(alarm, "system", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "创建报警洪水系统级告警失败");
        }
    }

    internal async Task CloseFloodSystemAlarmAsync(int? areaId, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var alarms = await db.AlarmEvents.Where(x =>
                x.EndTs == null && x.FloodAreaId == areaId && x.RuleId == null && x.TagId == null && x.DeviceId == null
                && x.Category == AlarmCategory.Diagnostic).ToListAsync(cancellationToken);
            if (alarms.Count == 0) return;
            var now = ScadaTime.NowMs();
            foreach (var alarm in alarms)
            {
                alarm.EndTs = now;
                alarm.EndReason = "报警洪水结束";
                db.AlarmActivities.Add(Activity(alarm, "recover", "报警洪水结束"));
            }
            await AlarmEventOutboxWriter.AddRangeAsync(db, alarms.Select(x => (x, "recover")), now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var alarm in alarms) await NotifyAsync(alarm, "system-recover", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "关闭报警洪水系统级告警失败");
        }
    }

    private string FloodReason(int? areaId, int count)
    {
        var area = areaId is int id
            ? _config.TryGetArea(id, out var found) ? $"区域「{found.Name}」" : $"区域 #{id}"
            : "全部区域";
        var minutes = Math.Max(1, (int)(AlarmFloodGuard.WindowMs / 60000));
        return Trim($"报警洪水：{area} {minutes} 分钟内 {count} 条，自动抑制低等级报警", 200);
    }

    private Device? DeviceOf(Tag tag) =>
        tag.DeviceId is int deviceId && _config.TryGetDevice(deviceId, out var device) ? device : null;

    private bool IsOfficialActive(int ruleId) =>
        _activeEventIds.ContainsKey(ruleId) && !_activeSimulated.GetValueOrDefault(ruleId);

    private bool IsInputSimulated(int tagId)
    {
        var value = _cache.Get(tagId);
        Device? device = null;
        if (_tags.TryGetValue(tagId, out var tag)) device = DeviceOf(tag);
        return ControlCommandService.IsSimulatedInput(value, device);
    }

    private int? AreaOf(Tag tag) =>
        tag.AreaId ?? (tag.DeviceId is int deviceId && _config.TryGetDevice(deviceId, out var device) ? device.AreaId : null);

    private int? AreaOfTagId(int? tagId) =>
        tagId is int id && _tags.TryGetValue(id, out var tag) ? AreaOf(tag) : null;

    // 洪水入口只关心本区域仍未结束的正式规则报警。演练和别的区域不进候选。
    private List<int> ActiveOfficialEventIdsInArea(int? areaId)
    {
        var ids = new List<int>();
        foreach (var (ruleId, eventId) in _activeEventIds)
        {
            if (_activeSimulated.GetValueOrDefault(ruleId)) continue;
            if (!_rules.TryGetValue(ruleId, out var rule) || AreaOfTagId(rule.TagId) != areaId) continue;
            ids.Add(eventId);
        }

        return ids;
    }


    // 无法回放的丢失区段必须留下明确监控缺口：首次写入一条未闭合记录，追平边沿日志后补 EndTs/EndNote。
    private async Task RecordGapAsync(long fromEdge, long toEdge, long lostEdges, string reason, long now, CancellationToken cancellationToken)
    {
        bool isNew;
        long gapId;
        long startTs, allFrom, allTo, totalLost, subDropped;
        lock (_gapGate)
        {
            var currentSub = Interlocked.Read(ref _subscriptionDropped);
            if (Volatile.Read(ref _gapOpenFlag) == 0)
            {
                isNew = true;
                gapId = 0;
                startTs = now;
                allFrom = fromEdge;
                allTo = toEdge;
                totalLost = lostEdges;
                subDropped = currentSub;
                Interlocked.Exchange(ref _openGapStartTs, startTs);
                Interlocked.Exchange(ref _openGapFromEdge, allFrom);
                Interlocked.Exchange(ref _openGapToEdge, allTo);
                Interlocked.Exchange(ref _openGapLostEdges, totalLost);
                Interlocked.Exchange(ref _openGapSubscriptionDropped, subDropped);
                Interlocked.Exchange(ref _openGapId, 0);
                Volatile.Write(ref _gapOpenFlag, 1);
                Interlocked.Increment(ref _gapsRecorded);
                Interlocked.Exchange(ref _lastGapTs, now);
            }
            else
            {
                isNew = false;
                var openFrom = Interlocked.Read(ref _openGapFromEdge);
                if (fromEdge > 0 && (openFrom == 0 || fromEdge < openFrom)) Interlocked.Exchange(ref _openGapFromEdge, fromEdge);
                if (toEdge > Interlocked.Read(ref _openGapToEdge)) Interlocked.Exchange(ref _openGapToEdge, toEdge);
                Interlocked.Add(ref _openGapLostEdges, lostEdges);
                Interlocked.Exchange(ref _openGapSubscriptionDropped, currentSub);
                Interlocked.Exchange(ref _lastGapTs, now);
                gapId = Interlocked.Read(ref _openGapId);
                startTs = Interlocked.Read(ref _openGapStartTs);
                allFrom = Interlocked.Read(ref _openGapFromEdge);
                allTo = Interlocked.Read(ref _openGapToEdge);
                totalLost = Interlocked.Read(ref _openGapLostEdges);
                subDropped = currentSub;
            }
        }

        var detail = MissedEdgeDetail();
        var areaIds = CurrentRuleAreaIds();
        _logger.LogWarning("记录报警监控缺口：边沿 {From}～{To} 丢失 {Lost} 条，原因：{Reason}", allFrom, allTo, totalLost, reason);
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            if (isNew)
            {
                var entity = new AlarmMonitoringGap
                {
                    StartTs = startTs,
                    FromEdge = allFrom,
                    ToEdge = allTo,
                    LostEdges = totalLost,
                    SubscriptionDropped = subDropped,
                    Reason = Trim(reason, 500),
                    AreaIds = areaIds,
                    Detail = detail
                };
                db.AlarmMonitoringGaps.Add(entity);
                await db.SaveChangesAsync(cancellationToken);
                lock (_gapGate)
                {
                    if (Volatile.Read(ref _gapOpenFlag) != 0 && Interlocked.Read(ref _openGapId) == 0)
                        Interlocked.Exchange(ref _openGapId, entity.Id);
                }
            }
            else if (gapId > 0)
            {
                var row = await db.AlarmMonitoringGaps.FirstOrDefaultAsync(x => x.Id == gapId, cancellationToken);
                if (row is not null && row.EndTs is null)
                {
                    row.FromEdge = allFrom;
                    row.ToEdge = allTo;
                    row.LostEdges = totalLost;
                    row.SubscriptionDropped = subDropped;
                    row.Reason = Trim(reason, 500);
                    row.AreaIds = areaIds;
                    row.Detail = detail;
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "保存报警监控缺口失败，内存诊断仍保留");
        }
    }

    private async Task CloseGapIfCaughtUpAsync(string endNote, CancellationToken cancellationToken)
    {
        long gapId, from, to, lost;
        lock (_gapGate)
        {
            if (Volatile.Read(ref _gapOpenFlag) == 0) return;
            // 先读取缺口信息，数据库闭合成功后再清空内存标志：避免诊断先显示已闭合而持久化行仍为打开状态。
            gapId = Interlocked.Read(ref _openGapId);
            from = Interlocked.Read(ref _openGapFromEdge);
            to = Interlocked.Read(ref _openGapToEdge);
            lost = Interlocked.Read(ref _openGapLostEdges);
        }
        if (gapId > 0)
        {
            try
            {
                await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
                var row = await db.AlarmMonitoringGaps.FirstOrDefaultAsync(x => x.Id == gapId, cancellationToken);
                if (row is not null && row.EndTs is null)
                {
                    row.EndTs = ScadaTime.NowMs();
                    row.EndNote = Trim(endNote, 200);
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "关闭报警监控缺口记录失败");
            }
        }
        lock (_gapGate)
        {
            if (Volatile.Read(ref _gapOpenFlag) != 0 && Interlocked.Read(ref _openGapId) == gapId)
            {
                Volatile.Write(ref _gapOpenFlag, 0);
                Interlocked.Exchange(ref _openGapId, 0);
                Interlocked.Exchange(ref _openGapFromEdge, 0);
                Interlocked.Exchange(ref _openGapToEdge, 0);
                Interlocked.Exchange(ref _openGapLostEdges, 0);
                Interlocked.Exchange(ref _openGapStartTs, 0);
                Interlocked.Exchange(ref _openGapSubscriptionDropped, 0);
            }
        }
        _logger.LogWarning("报警监控缺口已闭合：边沿 {From}～{To} 丢失 {Lost} 条（{Note}）", from, to, lost, endNote);
    }

    // 引擎重启或主备接管时，上一任未闭合的缺口记录补上闭合时间与说明（丢失区段仍保留可查）。
    private async Task CloseStaleMonitoringGapsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var now = ScadaTime.NowMs();
            await db.AlarmMonitoringGaps
                .Where(x => x.EndTs == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EndTs, now)
                    .SetProperty(x => x.EndNote, "引擎重启或主备接管时关闭（丢失区段保留）"), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "关闭历史报警监控缺口失败");
        }
    }

    private void ResetOpenGapInMemory()
    {
        lock (_gapGate)
        {
            Volatile.Write(ref _gapOpenFlag, 0);
            Interlocked.Exchange(ref _openGapId, 0);
            Interlocked.Exchange(ref _openGapStartTs, 0);
            Interlocked.Exchange(ref _openGapFromEdge, 0);
            Interlocked.Exchange(ref _openGapToEdge, 0);
            Interlocked.Exchange(ref _openGapLostEdges, 0);
            Interlocked.Exchange(ref _openGapSubscriptionDropped, 0);
        }
    }

    private string? MissedEdgeDetail()
    {
        List<RealtimeMissedEdge> recent;
        lock (_missedEdgesLock) recent = _recentMissedEdges.TakeLast(8).ToList();
        if (recent.Count == 0) return null;
        return Trim(string.Join("；", recent.Select(x => $"tag#{x.TagId} {x.FromTs}～{x.ToTs} 丢 {x.Dropped} 条")), 2000);
    }

    private string? CurrentRuleAreaIds()
    {
        var areas = new SortedSet<int>();
        foreach (var rule in _rules.Values)
            if (_tags.TryGetValue(rule.TagId, out var tag) && AreaOf(tag) is int areaId) areas.Add(areaId);
        return areas.Count == 0 ? null : string.Join(",", areas);
    }

    // 对外诊断快照（/api/alarms/summary、诊断包、/metrics、/health 共用同一数据源）。只读，可跨线程调用。
    public AlarmEngineDiagnostics Diagnostics()
    {
        var cursor = Interlocked.Read(ref _edgeCursor);
        var latest = _bus.SupportsEdgeReplay ? _bus.EdgeCount : 0;
        var evicted = _bus.SupportsEdgeReplay ? _bus.EdgeEvictedThrough : 0;
        var subscription = _subscription;
        return new AlarmEngineDiagnostics(
            Active: _role.IsActive,
            Generation: _role.Generation,
            EdgeJournalEnabled: _useEdgeJournal,
            SubscriptionName: subscription?.Name ?? AlarmSubscriptionName,
            SubscriptionCapacity: subscription?.Capacity ?? 0,
            SubscriptionBacklog: subscription?.Backlog ?? 0,
            SubscriptionDropped: Interlocked.Read(ref _subscriptionDropped),
            SubscriptionDroppedCurrent: subscription?.Dropped ?? 0,
            LastSubscriptionDropTs: Interlocked.Read(ref _lastSubscriptionDropTs),
            EdgeCursor: cursor,
            EdgeLatest: latest,
            EdgeEvictedThrough: evicted,
            EdgeLag: Math.Max(0, latest - cursor),
            EdgesProcessed: Interlocked.Read(ref _edgesProcessed),
            EdgesReplayedAfterDrop: Interlocked.Read(ref _edgesReplayedAfterDrop),
            EdgesLost: Interlocked.Read(ref _edgesLost),
            MissedEdgeIntervals: MissedEdgeTotal,
            Ticks: Interlocked.Read(ref _ticks),
            LastTickTs: Interlocked.Read(ref _lastTickTs),
            LastEdgeTs: Interlocked.Read(ref _lastEdgeTs),
            OpenGap: Volatile.Read(ref _gapOpenFlag) != 0,
            OpenGapId: Interlocked.Read(ref _openGapId),
            OpenGapStartTs: Interlocked.Read(ref _openGapStartTs),
            OpenGapFromEdge: Interlocked.Read(ref _openGapFromEdge),
            OpenGapToEdge: Interlocked.Read(ref _openGapToEdge),
            OpenGapLostEdges: Interlocked.Read(ref _openGapLostEdges),
            GapsRecorded: Interlocked.Read(ref _gapsRecorded),
            LastGapTs: Interlocked.Read(ref _lastGapTs),
            RoleTransitions: Interlocked.Read(ref _roleTransitions),
            LastRoleTransition: Volatile.Read(ref _lastRoleTransition),
            LastRoleTransitionTs: Interlocked.Read(ref _lastRoleTransitionTs),
            RecentMissedEdges: RecentMissedEdges);
    }

    // 健康聚合只读字段；监控缺口或报警订阅拒收都必须能从 /health 看到。
    public IEnumerable<SystemWarning> HealthWarnings()
    {
        var now = ScadaTime.NowMs();
        var warnings = new List<SystemWarning>();
        if (Volatile.Read(ref _gapOpenFlag) != 0)
        {
            var lost = Interlocked.Read(ref _openGapLostEdges);
            var from = Interlocked.Read(ref _openGapFromEdge);
            var to = Interlocked.Read(ref _openGapToEdge);
            warnings.Add(new SystemWarning("alarm_edge_gap_open",
                $"报警监控缺口未闭合：边沿 {from}～{to} 丢失 {lost} 条，报警状态可能未还原"));
        }
        else
        {
            var gaps = Interlocked.Read(ref _gapsRecorded);
            var lastGap = Interlocked.Read(ref _lastGapTs);
            if (gaps > 0 && lastGap > 0 && now - lastGap < 3_600_000)
                warnings.Add(new SystemWarning("alarm_edge_gap",
                    $"最近 1 小时出现 {gaps} 次报警监控缺口，共丢失 {Interlocked.Read(ref _edgesLost)} 条边沿，详见报警诊断"));
        }
        var dropped = Interlocked.Read(ref _subscriptionDropped);
        var lastDrop = Interlocked.Read(ref _lastSubscriptionDropTs);
        if (dropped > 0 && lastDrop > 0 && now - lastDrop < 300_000)
        {
            warnings.Add(new SystemWarning("alarm_subscription_dropped",
                $"报警订阅被拒收 {dropped} 条采样（边沿补放 {Interlocked.Read(ref _edgesReplayedAfterDrop)} 条，丢失 {Interlocked.Read(ref _edgesLost)} 条）"));
        }
        return warnings;
    }

    private void RecordModeTransition(string description)
    {
        Interlocked.Increment(ref _roleTransitions);
        Interlocked.Exchange(ref _lastRoleTransitionTs, ScadaTime.NowMs());
        Volatile.Write(ref _lastRoleTransition, description);
        _logger.LogInformation("报警引擎角色转换：{Transition}", description);
    }

    private async Task AlignWithRoleAsync(CancellationToken cancellationToken)
    {
        if (!_role.IsActive)
        {
            if (_mode == AlarmEngineMode.Active)
            {
                var decision = AlarmStateMachine.DecideMode(_mode, AlarmLifecycleEvent.EnterStandby);
                if (decision.Allowed) _mode = decision.To;
                RecordModeTransition($"EnterStandby: {decision.From}→{decision.To}");
                ResetOpenGapInMemory();
                _resyncAfterGap = false;
                _recoveringFromDrop = false;
            }
            _takeoverResyncNeeded = true;
            _alignedGeneration = long.MinValue;
            return;
        }
        if (_alignedGeneration == _role.Generation) return;
        await RestoreActiveAlarmsAsync(cancellationToken);
        try { await _shelf.EnsureLoadedAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "加载报警暂挂失败"); }
        if (_takeoverResyncNeeded)
        {
            // 备机→主机：边沿游标定位最新，不重放备机期间历史；缓存重评覆盖当前状态。
            if (_useEdgeJournal) Interlocked.Exchange(ref _edgeCursor, _bus.EdgeCount);
            _takeoverResyncNeeded = false;
            _resyncAfterGap = false;
            _recoveringFromDrop = false;
        }
        ResetOpenGapInMemory();
        await CloseStaleMonitoringGapsAsync(cancellationToken);
        var modeDecision = AlarmStateMachine.DecideMode(_mode, AlarmLifecycleEvent.BecomeActive);
        if (modeDecision.Allowed)
        {
            _mode = modeDecision.To;
            RecordModeTransition($"BecomeActive: {modeDecision.From}→{modeDecision.To} (gen {_role.Generation})");
        }
        _alignedGeneration = _role.Generation;
        // 接管时缓存里可能已经是恢复后的值，但总线上没有新事件。下一拍重评一遍，再按到期时刻休眠。
        foreach (var tagId in _rulesByTag.Keys) _reevaluateAt[tagId] = 0;
        _duePending = true;
    }

    private async Task RestoreActiveAlarmsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var config = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var gatewayDeviceIds = await config.Devices.AsNoTracking()
                .Where(d => d.GatewayId != null)
                .Select(d => d.Id)
                .ToListAsync(cancellationToken);
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var active = await db.AlarmEvents
                .Where(x => x.EndTs == null && x.RuleId != null)
                .ToListAsync(cancellationToken);
            var dirty = false;
            var now = ScadaTime.NowMs();
            foreach (var alarm in active)
            {
                if (alarm.RuleId is int missing && !_rules.ContainsKey(missing))
                {
                    alarm.EndTs = now;
                    alarm.EndReason = "规则已删除";
                    dirty = true;
                    continue;
                }

                // 洪水状态不跨重启保留：恢复仍带洪水抑制的活动报警，条件抑制仍有效的继续保留。
                if (alarm.Suppressed && alarm.SuppressReason?.StartsWith("报警洪水", StringComparison.Ordinal) == true)
                {
                    var keep = alarm.RuleId is int id && _rules.TryGetValue(id, out var rule) && rule.SuppressMode != AlarmSuppressMode.None
                        ? SuppressionReason(rule)
                        : null;
                    alarm.Suppressed = keep is not null;
                    alarm.SuppressReason = keep;
                    alarm.SuppressSource = keep is not null ? "Condition" : null;
                    dirty = true;
                }

                if (alarm.RuleId is int ruleId)
                {
                    _evaluator.RestoreActive(ruleId);
                    _activeEventIds[ruleId] = alarm.Id;
                    _activeSimulated[ruleId] = alarm.Simulated;
                    _suppressed[ruleId] = alarm.Suppressed;
                    if (alarm.Suppressed && alarm.SuppressSource == "Maintenance") _maintenanceSuppressed.Add(alarm.Id);
                }
            }

            // 洪水状态不跨重启保留：上一进程遗留的报警洪水系统级告警随引擎重启关闭恢复。
            var staleFloodSystems = await db.AlarmEvents
                .Where(x => x.EndTs == null && x.FloodAreaId != null && x.RuleId == null && x.TagId == null && x.DeviceId == null)
                .ToListAsync(cancellationToken);
            foreach (var alarm in staleFloodSystems)
            {
                alarm.EndTs = now;
                alarm.EndReason = "报警洪水结束（引擎重启）";
                db.AlarmActivities.Add(new AlarmActivity
                {
                    AlarmEventId = alarm.Id, Ts = now, Action = "recover", Note = "报警洪水结束（引擎重启）"
                });
            }

            var staleOffline = await db.AlarmEvents
                .Where(x => x.EndTs == null && x.DeviceId != null && x.RuleId == null && x.GatewayId == null
                    && !gatewayDeviceIds.Contains(x.DeviceId.Value))
                .ToListAsync(cancellationToken);
            foreach (var alarm in staleOffline)
            {
                alarm.EndTs = now;
            }

            if (staleFloodSystems.Count > 0)
                await AlarmEventOutboxWriter.AddRangeAsync(db, staleFloodSystems.Select(x => (x, "recover")), now, cancellationToken);
            if (dirty || staleOffline.Count > 0 || staleFloodSystems.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            var open = await db.AlarmEvents.AsNoTracking()
                .Where(x => x.EndTs == null && x.DeviceId != null)
                .Select(x => new { DeviceId = x.DeviceId!.Value, x.Simulated })
                .ToListAsync(cancellationToken);
            _occupancy.Reset(open.Select(x => (x.DeviceId, x.Simulated)));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "恢复报警状态失败");
        }
    }

    private void ReloadConfigIfNeeded()
    {
        if (_config.Version == _configVersion)
        {
            return;
        }

        _tags = _config.Tags.ToDictionary(x => x.Id);
        _rules = _config.AlarmRules.ToDictionary(x => x.Id);
        // 复合条件规则同时挂到所有引用测点下：任一输入变化都会重新判定。
        // 事件仍归属规则的主测点，避免按引用测点产生错误设备/区域。
        var byTag = new Dictionary<int, List<AlarmRule>>();
        void Add(int tagId, AlarmRule rule)
        {
            if (!byTag.TryGetValue(tagId, out var list)) byTag[tagId] = list = [];
            if (!list.Contains(rule)) list.Add(rule);
        }

        foreach (var rule in _config.AlarmRules)
        {
            Add(rule.TagId, rule);
            if (rule.Type != AlarmRuleType.Expression || string.IsNullOrWhiteSpace(rule.Expression)) continue;
            try
            {
                foreach (var dependency in TagExpression.Compile(rule.Expression).Dependencies)
                {
                    if (dependency != rule.TagId) Add(dependency, rule);
                }
            }
            catch (TagExpressionException)
            {
                // 表达式非法时只按主测点轮询；保存接口已拦截，工程包导入的坏数据不应阻塞引擎启动。
            }
        }

        _rulesByTag = byTag;
        _configVersion = _config.Version;
        // 阈值、延时或表达式改了之后，值可能不会再变。下一拍用当前缓存重评一遍，再按各自的到期时刻休眠。
        _reevaluateAt.Clear();
        foreach (var tagId in _rulesByTag.Keys) _reevaluateAt[tagId] = 0;
        _duePending = true;

        // 规则删除后清理按 ruleId 索引的内存状态。未结束事件由删除路径关闭，不必再按已不存在的规则登记。
        foreach (var stale in _raiseHistory.Keys.Where(id => !_rules.ContainsKey(id)).ToList()) _raiseHistory.Remove(stale);
        foreach (var stale in _suppressed.Keys.Where(id => !_rules.ContainsKey(id)).ToList()) _suppressed.Remove(stale);
        foreach (var stale in _activeEventIds.Keys.Where(id => !_rules.ContainsKey(id)).ToList())
        {
            _activeEventIds.Remove(stale);
            _activeSimulated.Remove(stale);
        }
    }

    private void ApplyFlags(AlarmEvent alarm, AlarmRule rule, long now, string? maintenanceReason = null)
    {
        alarm.Shelved = _shelf.IsShelved(rule.Id);
        // 新建时若抑制条件无法判定（含仿真条件对正式报警），按不抑制处理，宁可多报。
        if (TrySuppressionReason(rule, alarm.Simulated, out var reason))
        {
            alarm.Suppressed = reason is not null;
            alarm.SuppressReason = reason;
            alarm.SuppressSource = reason is null ? null : "Condition";
            alarm.SuppressedTs = reason is null ? null : now;
        }
        if (maintenanceReason is not null)
        {
            // 设备维护自动屏蔽优先于条件抑制：原因明确指向维护工单/资产维护状态。
            alarm.Suppressed = true;
            alarm.SuppressReason = Trim($"设备维护：{maintenanceReason}", 200);
            alarm.SuppressSource = "Maintenance";
            alarm.SuppressedTs = now;
            alarm.SuppressedBy = "system:maintenance";
        }

        // 抖动：窗口内触发次数达到阈值即标记。演练默认不计入正式抖动窗口，避免一次演练把后续正式报警标成抖动。
        if (!alarm.Simulated)
        {
            if (!_raiseHistory.TryGetValue(rule.Id, out var history)) _raiseHistory[rule.Id] = history = new Queue<long>();
            var window = Math.Max(_settings.AlarmChatterWindowSec, 1) * 1000L;
            while (history.Count > 0 && now - history.Peek() > window) history.Dequeue();
            history.Enqueue(now);
            alarm.Chattering = _settings.AlarmChatterCount > 0 && history.Count >= _settings.AlarmChatterCount;
        }
    }

    private string? SuppressionReason(AlarmRule rule, bool forSimulatedAlarm = false)
    {
        TrySuppressionReason(rule, forSimulatedAlarm, out var reason);
        return reason;
    }

    // 条件抑制：条件测点质量不好时不抑制（宁可多报，不可漏报）。
    // 仿真抑制条件不得改写正式报警：无法判定时返回 false，调用方保持现状。
    private bool TrySuppressionReason(AlarmRule rule, bool forSimulatedAlarm, out string? reason)
    {
        reason = null;
        if (rule.SuppressMode == AlarmSuppressMode.None || rule.SuppressTagId is not int conditionId) return true;
        var value = _cache.Get(conditionId);
        if (value is null || value.Quality != TagQuality.Good) return true;
        var conditionTag = _tags.TryGetValue(conditionId, out var found) ? found : null;
        var conditionDevice = conditionTag is null ? null : DeviceOf(conditionTag);
        if (ControlCommandService.IsSimulatedInput(value, conditionDevice) && !forSimulatedAlarm)
            return false;
        var on = value.Value >= 0.5;
        var name = conditionTag?.Name ?? $"#{conditionId}";
        var reading = value.Value.ToString("0.###");
        reason = rule.SuppressMode switch
        {
            AlarmSuppressMode.WhenOn when on => Trim($"条件抑制：{name} = {reading}，抑制条件成立", 200),
            AlarmSuppressMode.WhenOff when !on => Trim($"条件抑制：{name} = {reading}，设备处于停机状态", 200),
            _ => null
        };
        return true;
    }

    // 定时处理：暂挂到期、人工抑制到期、设备维护自动屏蔽/解除、洪水退出与条件抑制变化。
    private async Task TickManagementAsync(long now, CancellationToken cancellationToken)
    {
        try
        {
            await _shelf.ExpireDueAsync(now, cancellationToken);
            await RefreshMaintenanceAsync(now, cancellationToken);
            await ExpireManualSuppressionAsync(now, cancellationToken);
            foreach (var areaId in _flood.Tick(now)) await ReleaseFloodSuppressionAsync(areaId, cancellationToken);
            await ReconcileMaintenanceSuppressionAsync(now, cancellationToken);

            foreach (var (ruleId, eventId) in _activeEventIds.ToList())
            {
                if (!_rules.TryGetValue(ruleId, out var rule))
                {
                    if (_floodSuppressed.Contains(eventId) || _maintenanceSuppressed.Contains(eventId)) continue;
                    if (_suppressed.GetValueOrDefault(ruleId)) await SetSuppressedAsync(eventId, ruleId, null, now, cancellationToken);
                    continue;
                }
                if (!TrySuppressionReason(rule, _activeSimulated.GetValueOrDefault(ruleId), out var reason))
                    continue;
                // 条件抑制未生效时保留洪水/维护抑制，等待对应释放路径统一处理。
                if (reason is null && (_floodSuppressed.Contains(eventId) || _maintenanceSuppressed.Contains(eventId))) continue;
                if ((reason is not null) != _suppressed.GetValueOrDefault(ruleId))
                    await SetSuppressedAsync(eventId, ruleId, reason, now, cancellationToken, reason is null ? null : "Condition");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "报警暂挂/抑制处理失败");
        }
    }

    // 读取设备维护期间自动屏蔽清单（工单 InProgress/OnHold 或资产 Maintenance），1 秒节流，避免每拍查库。
    private async Task RefreshMaintenanceAsync(long now, CancellationToken cancellationToken)
    {
        if (_maintenanceRefreshAt != 0 && now - _maintenanceRefreshAt < 1000) return;
        _maintenanceRefreshAt = now;
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var orders = await db.MaintenanceWorkOrders.AsNoTracking()
                .Where(x => x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold)
                .Select(x => new { x.Id, x.Number, x.DeviceId, x.AssetId, x.Status })
                .ToListAsync(cancellationToken);
            var assetIds = orders.Where(x => x.AssetId != null).Select(x => x.AssetId!.Value).Distinct().ToList();
            var assets = await db.Assets.AsNoTracking()
                .Where(x => x.DeviceId != null && (assetIds.Contains(x.Id) || x.Status == AssetStatus.Maintenance))
                .Select(x => new { x.Id, x.Name, x.DeviceId, x.Status })
                .ToListAsync(cancellationToken);
            var map = new Dictionary<int, string>();
            foreach (var asset in assets.Where(x => x.Status == AssetStatus.Maintenance && x.DeviceId is not null))
                map[asset.DeviceId!.Value] = $"资产维护：{asset.Name}";
            var byId = assets.ToDictionary(x => x.Id);
            foreach (var order in orders.OrderBy(x => x.Id))
            {
                var deviceId = order.DeviceId ?? (order.AssetId is int aid && byId.TryGetValue(aid, out var asset) ? asset.DeviceId : null);
                if (deviceId is int id) map[id] = $"工单 {order.Number}（{order.Status}）";
            }
            _maintenanceDevices = map;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "读取设备维护状态失败，沿用上一份维护屏蔽清单");
        }
    }

    // 设备进入维护：对已活动且未暂挂/未人工抑制的报警补标记 Maintenance 抑制；维护结束：恢复为条件抑制或解除。
    private async Task ReconcileMaintenanceSuppressionAsync(long now, CancellationToken cancellationToken)
    {
        foreach (var (ruleId, eventId) in _activeEventIds.ToList())
        {
            var rule = _rules.TryGetValue(ruleId, out var found) ? found : null;
            var deviceId = rule is not null && _tags.TryGetValue(rule.TagId, out var tag) ? tag.DeviceId : null;
            var maintenance = deviceId is int id && _maintenanceDevices.TryGetValue(id, out var work) ? work : null;
            if (maintenance is not null)
            {
                if (_maintenanceSuppressed.Contains(eventId) || _floodSuppressed.Contains(eventId)) continue;
                _maintenanceSuppressed.Add(eventId);
                if (_suppressed.GetValueOrDefault(ruleId)) continue; // 已有条件抑制：保留条件来源，维护结束后按最新条件恢复
                await SetSuppressedAsync(eventId, ruleId, Trim($"设备维护：{maintenance}", 200), now, cancellationToken, "Maintenance");
            }
            else if (_maintenanceSuppressed.Remove(eventId))
            {
                if (_floodSuppressed.Contains(eventId)) continue;
                string? nextReason = null;
                if (rule is not null && rule.SuppressMode != AlarmSuppressMode.None && TrySuppressionReason(rule, _activeSimulated.GetValueOrDefault(ruleId), out var condition))
                    nextReason = condition;
                // 条件抑制仍在生效且已抑制：保留现状，由条件抑制循环推进后续变化；无条件且未抑制时也无需写库。
                if ((nextReason is not null) == _suppressed.GetValueOrDefault(ruleId)) continue;
                await SetSuppressedAsync(eventId, ruleId, nextReason, now, cancellationToken, nextReason is null ? null : "Condition");
            }
        }
    }

    // 人工抑制到期自动解除（未设置到期时间的手动抑制或报警恢复不受影响）。
    private async Task ExpireManualSuppressionAsync(long now, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var due = await db.AlarmEvents
                .Where(x => x.EndTs == null && x.Suppressed && x.SuppressSource == "Manual" && x.SuppressUntilTs != null && x.SuppressUntilTs <= now)
                .ToListAsync(cancellationToken);
            if (due.Count == 0) return;
            var changed = new List<AlarmEvent>();
            foreach (var alarm in due)
            {
                alarm.Suppressed = false;
                alarm.SuppressReason = null;
                alarm.SuppressSource = null;
                alarm.SuppressedBy = null;
                alarm.SuppressedTs = null;
                alarm.SuppressUntilTs = null;
                db.AlarmActivities.Add(Activity(alarm, "unsuppress", "人工抑制到期自动解除"));
                changed.Add(alarm);
                if (alarm.RuleId is int ruleId) _suppressed[ruleId] = false;
            }
            await AlarmEventOutboxWriter.AddRangeAsync(db, changed.Select(x => (x, "unsuppress")), now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var alarm in changed) await NotifyAsync(alarm, "unsuppress", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "人工抑制到期解除失败");
        }
    }

    private async Task SetSuppressedAsync(int eventId, int ruleId, string? reason, long now, CancellationToken cancellationToken, string? source = null)
    {
        await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == eventId, cancellationToken);
        if (alarm is null || alarm.EndTs is not null)
        {
            _suppressed[ruleId] = reason is not null;
            return;
        }
        // 人工抑制最高优先：条件解除/洪水退出/维护结束都不能静默清除人工抑制。
        if (alarm.Suppressed && alarm.SuppressSource == "Manual" && source != "Manual")
        {
            _suppressed[ruleId] = true;
            return;
        }
        // 维护抑制在维护工单结束前保持；由 ReconcileMaintenanceSuppressionAsync 显式释放。
        if (alarm.Suppressed && alarm.SuppressSource == "Maintenance" && source is not ("Maintenance" or "Manual") && _maintenanceSuppressed.Contains(eventId))
        {
            _suppressed[ruleId] = true;
            return;
        }
        // 洪水抑制由洪水退出统一释放；避免条件抑制变化提前清除。
        if (reason is null && _floodSuppressed.Contains(eventId))
        {
            _suppressed[ruleId] = true;
            return;
        }
        _suppressed[ruleId] = reason is not null;
        alarm.Suppressed = reason is not null;
        alarm.SuppressReason = reason;
        alarm.SuppressSource = reason is null ? null : (source ?? "Condition");
        if (reason is null)
        {
            alarm.SuppressedBy = null;
            alarm.SuppressedTs = null;
            alarm.SuppressUntilTs = null;
        }
        else if (source == "Maintenance")
        {
            alarm.SuppressedBy = "system:maintenance";
            alarm.SuppressedTs ??= now;
            alarm.SuppressUntilTs = null;
        }
        else if (source == "Condition" || source is null)
        {
            alarm.SuppressedBy = null;
            alarm.SuppressedTs ??= now;
            alarm.SuppressUntilTs = null;
        }
        var note = reason ?? (source == "Condition" ? "抑制条件解除" : "抑制解除");
        db.AlarmActivities.Add(Activity(alarm, reason is null ? "unsuppress" : "suppress", note));
        await AlarmEventOutboxWriter.AddAsync(db, alarm, reason is null ? "unsuppress" : "suppress", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync(alarm, reason is null ? "unsuppress" : "suppress", cancellationToken);
    }

    private static AlarmActivity Activity(AlarmEvent alarm, string action, string? note)
    {
        var activity = new AlarmActivity
        {
            Ts = ScadaTime.NowMs(), Action = action, Note = note,
            CorrelationId = CorrelationContext.Current ?? CorrelationContext.NewId()
        };
        // 已落库的事件直接写外键。还没有编号的事件靠导航，同一次 SaveChanges 会先插入事件再写活动。
        if (alarm.Id > 0) activity.AlarmEventId = alarm.Id;
        else activity.Event = alarm;
        return activity;
    }

    private static string? RaiseNote(AlarmEvent alarm)
    {
        var flags = new List<string>();
        if (alarm.Shelved) flags.Add("已暂挂");
        if (alarm.Suppressed) flags.Add(alarm.SuppressReason ?? "已抑制");
        if (alarm.Chattering) flags.Add("抖动");
        return flags.Count == 0 ? null : string.Join("；", flags);
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..max];

    private async Task NotifyAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken)
    {
        try
        {
            await _notifier.PublishAlarmAsync(alarm, action, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "报警推送失败");
        }
    }
}
