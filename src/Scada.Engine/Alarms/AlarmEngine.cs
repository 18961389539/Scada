using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Engine.Alarms;

/// <summary>
/// 报警判定引擎：消费实时总线、按规则产生 raise/recover/change 事件并落库。
/// 与 <see cref="AlarmService"/> 的分工：后者负责查询、确认、暂挂等读写操作，不含任何判定逻辑；
/// 判定只在这里做一份，避免"两套报警逻辑各说各话"。
/// 内部状态（_activeEventIds / _suppressed / _raiseHistory / 洪水状态）只在 <see cref="ExecuteAsync"/>
/// 的单线程循环里变更，因此这些字典不加锁；新增公开成员时必须自己保证线程安全。
/// </summary>
public sealed class AlarmEngine : BackgroundService
{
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
    private long _alignedGeneration = long.MinValue;
    private readonly Dictionary<int, bool> _suppressed = new();
    private readonly Dictionary<int, Queue<long>> _raiseHistory = new();
    // 被洪水自动抑制的报警实例；洪水退出时逐个恢复，避免把条件抑制误解除。
    private readonly HashSet<int> _floodSuppressed = new();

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
        DeviceAlarmOccupancy? occupancy = null)
    {
        _shelf = shelf ?? new AlarmShelfService(contextFactory, runtimeFactory, notifier);
        _settings = options?.Value ?? new ScadaSettings();
        _flood = floodGuard ?? new AlarmFloodGuard(_settings);
        _role = role ?? new StandaloneNodeRole();
        _occupancy = occupancy ?? new DeviceAlarmOccupancy();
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
        using var subscription = _bus.Subscribe(out var reader);
        ReloadConfigIfNeeded();
        await AlignWithRoleAsync(stoppingToken);
        using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        var tick = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
        var ready = reader.WaitToReadAsync(stoppingToken).AsTask();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var completed = await Task.WhenAny(ready, tick);
                ReloadConfigIfNeeded();
                await AlignWithRoleAsync(stoppingToken);
                if (completed == ready)
                {
                    if (_role.IsActive)
                    {
                        while (reader.TryRead(out var value)) await EvaluateAsync(value, value.Ts, stoppingToken);
                    }
                    else
                    {
                        while (reader.TryRead(out _)) { }
                    }
                    ready = reader.WaitToReadAsync(stoppingToken).AsTask();
                }
                if (tick.IsCompleted)
                {
                    if (!await tick) break;
                    if (_role.IsActive)
                    {
                        var now = ScadaTime.NowMs();
                        await EvaluateDueAsync(now, stoppingToken);
                        await TickManagementAsync(now, stoppingToken);
                    }
                    tick = ticker.WaitForNextTickAsync(stoppingToken).AsTask();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
    }

    // 采集在数值、文本、质量都没变时只刷新缓存、不推总线。延时和陈旧不能靠下一次变化事件，
    // 所以按到期时刻唤醒：到点的规则继续评，缓存时间戳被静默推进的测点只把陈旧截止往后挪。
    private async Task EvaluateDueAsync(long now, CancellationToken cancellationToken)
    {
        _dueTagIds.Clear();
        foreach (var (tagId, at) in _reevaluateAt)
            if (at <= now) _dueTagIds.Add(tagId);

        foreach (var tagId in _dueTagIds)
        {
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

            var staleMs = StaleWindow(tag);
            if (due != 0 && now <= value.Ts + staleMs && !TimerDue(rules, now))
            {
                RememberNextDue(tagId, value.Ts, now, staleMs, rules);
                continue;
            }

            await EvaluateAsync(value, now, cancellationToken);
        }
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
        var latched = false;
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);

            if (transition.Kind == AlarmTransitionKind.Raise)
            {
                if (_activeEventIds.TryGetValue(rule.Id, out _))
                {
                    latched = true;
                    return;
                }
                var existing = await db.AlarmEvents.FirstOrDefaultAsync(x => x.RuleId == rule.Id && x.EndTs == null, cancellationToken);
                if (existing is not null)
                {
                    _evaluator.RestoreActive(rule.Id);
                    _activeEventIds[rule.Id] = existing.Id;
                    _activeSimulated[rule.Id] = existing.Simulated;
                    _suppressed[rule.Id] = existing.Suppressed;
                    latched = true;
                    return;
                }

                var decision = _flood.OnRaise(areaId, transition.Value.Ts, transition.Value.Simulated || DeviceOf(tag) is { SimulationEnabled: true });
                var alarm = NewAlarm(tag, rule, transition, end: false);
                ApplyFlags(alarm, rule, transition.Value.Ts);
                var floodSuppressed = ShouldSuppressByFlood(alarm, rule, decision) && !decision.Entered;
                if (floodSuppressed)
                {
                    alarm.Suppressed = true;
                    alarm.SuppressReason = FloodReason(areaId, decision.Count);
                }

                // 设备级首出：同一设备当前没有其他同类（正式或演练）活动报警时，本条就是本次报警片段的根因候选。
                // 演练默认不参与正式首出判定，避免把演练当成现场根因。计数在内存里，接管时按库里的未结束事件重建。
                if (tag.DeviceId is int deviceId && !_occupancy.Any(deviceId, alarm.Simulated))
                    alarm.FirstUp = true;

                db.AlarmEvents.Add(alarm);
                db.AlarmActivities.Add(Activity(alarm, "raise", RaiseNote(alarm)));
                await db.SaveChangesAsync(cancellationToken);
                _occupancy.Add(alarm.DeviceId, alarm.Simulated);
                _activeEventIds[rule.Id] = alarm.Id;
                _activeSimulated[rule.Id] = alarm.Simulated;
                latched = true;
                _suppressed[rule.Id] = alarm.Suppressed;
                if (floodSuppressed) TrackFloodSuppressed(areaId, alarm.Id);
                await NotifyAsync(alarm, "raise", cancellationToken);

                if (decision.Entered) await OnFloodEnteredAsync(areaId, decision, cancellationToken);
                if (decision.Exited) await ReleaseFloodSuppressionAsync(areaId, cancellationToken);
            }
            else if (transition.Kind == AlarmTransitionKind.Recover)
            {
                if (!_activeEventIds.TryGetValue(rule.Id, out var eventId))
                {
                    latched = true;
                    return;
                }

                var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == eventId, cancellationToken);
                if (alarm is null || alarm.EndTs is not null)
                {
                    _activeEventIds.Remove(rule.Id);
                    _activeSimulated.Remove(rule.Id);
                    latched = true;
                    return;
                }

                // 仿真样本不得结束正式未结束报警；评估器通常已拦截，这里再守一道。
                if (!alarm.Simulated && (transition.Value.Simulated || DeviceOf(tag) is { SimulationEnabled: true }))
                {
                    _evaluator.RestoreActive(rule.Id);
                    latched = true;
                    return;
                }

                // 洪水抑制随报警恢复结束：恢复记录仍应进入操作员视图（RTN 未确认）。
                var wasFlood = _floodSuppressed.Remove(eventId);
                if (wasFlood) _flood.RemoveSuppressed(areaId, eventId);
                alarm.EndTs = transition.Value.Ts;
                if (rule.OutOfService) alarm.EndReason = Trim($"停用：{rule.OutOfServiceReason}", 100);
                else if (!rule.Enabled) alarm.EndReason = "规则已禁用";
                if (wasFlood)
                {
                    var keep = rule.SuppressMode == AlarmSuppressMode.None ? null : SuppressionReason(rule);
                    alarm.Suppressed = keep is not null;
                    alarm.SuppressReason = keep;
                }

                _suppressed.Remove(rule.Id);
                db.AlarmActivities.Add(Activity(alarm, "recover", alarm.EndReason));
                await db.SaveChangesAsync(cancellationToken);
                _occupancy.Remove(alarm.DeviceId, alarm.Simulated);
                _activeEventIds.Remove(rule.Id);
                _activeSimulated.Remove(rule.Id);
                latched = true;
                await NotifyAsync(alarm, "recover", cancellationToken);
            }
            else
            {
                // 变位不计入洪水，避免一个抖动开关抑制同区域的低等级报警。
                var alarm = NewAlarm(tag, rule, transition, end: true);
                ApplyFlags(alarm, rule, transition.Value.Ts);
                db.AlarmEvents.Add(alarm);
                db.AlarmActivities.Add(Activity(alarm, "change", RaiseNote(alarm)));
                await db.SaveChangesAsync(cancellationToken);
                latched = true;
                await NotifyAsync(alarm, "change", cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!latched) _evaluator.Revert(transition);
            _evaluationFailed = true;
            _logger.LogError(ex, "处理报警规则 {RuleId} 失败", rule.Id);
        }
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

    private void TrackFloodSuppressed(int? areaId, int eventId)
    {
        _floodSuppressed.Add(eventId);
        _flood.TrackSuppressed(areaId, eventId);
    }

    // 进入洪水时补齐首出，并把区域内已活动的低等级报警一并抑制。
    // 候选来自内存里的活动规则报警，区域用测点当前配置判断，只按这些 Id 回表。
    private async Task OnFloodEnteredAsync(int? areaId, AlarmFloodDecision decision, CancellationToken cancellationToken)
    {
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
            foreach (var alarm in suppressed)
            {
                alarm.Suppressed = true;
                alarm.SuppressReason = reason;
                if (alarm.RuleId is int ruleId) _suppressed[ruleId] = true;
                TrackFloodSuppressed(areaId, alarm.Id);
                db.AlarmActivities.Add(Activity(alarm, "suppress", reason));
            }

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
        if (ids.Count == 0) return;
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
            var alarms = await db.AlarmEvents.Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
            var changed = new List<(AlarmEvent Alarm, string Action)>();
            foreach (var alarm in alarms)
            {
                if (!_floodSuppressed.Remove(alarm.Id)) continue;
                var rule = alarm.RuleId is int ruleId && _rules.TryGetValue(ruleId, out var found) ? found : null;
                var reason = rule is null || rule.SuppressMode == AlarmSuppressMode.None ? null : SuppressionReason(rule);
                alarm.Suppressed = reason is not null;
                alarm.SuppressReason = reason;
                if (alarm.RuleId is int id) _suppressed[id] = alarm.Suppressed;
                if (alarm.EndTs is null)
                {
                    var action = reason is null ? "unsuppress" : "suppress";
                    db.AlarmActivities.Add(Activity(alarm, action, reason ?? "洪水结束"));
                    changed.Add((alarm, action));
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            foreach (var (alarm, action) in changed) await NotifyAsync(alarm, action, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "解除洪水抑制失败");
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


    private async Task AlignWithRoleAsync(CancellationToken cancellationToken)
    {
        if (!_role.IsActive)
        {
            _alignedGeneration = long.MinValue;
            return;
        }
        if (_alignedGeneration == _role.Generation) return;
        await RestoreActiveAlarmsAsync(cancellationToken);
        try { await _shelf.EnsureLoadedAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "加载报警暂挂失败"); }
        _alignedGeneration = _role.Generation;
        // 接管时缓存里可能已经是恢复后的值，但总线上没有新事件。下一拍重评一遍，再按到期时刻休眠。
        foreach (var tagId in _rulesByTag.Keys) _reevaluateAt[tagId] = 0;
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
                    dirty = true;
                }

                if (alarm.RuleId is int ruleId)
                {
                    _evaluator.RestoreActive(ruleId);
                    _activeEventIds[ruleId] = alarm.Id;
                    _activeSimulated[ruleId] = alarm.Simulated;
                    _suppressed[ruleId] = alarm.Suppressed;
                }
            }

            var staleOffline = await db.AlarmEvents
                .Where(x => x.EndTs == null && x.DeviceId != null && x.RuleId == null && x.GatewayId == null
                    && !gatewayDeviceIds.Contains(x.DeviceId.Value))
                .ToListAsync(cancellationToken);
            foreach (var alarm in staleOffline)
            {
                alarm.EndTs = now;
            }

            if (dirty || staleOffline.Count > 0)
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

        // 规则删除后清理按 ruleId 索引的内存状态。未结束事件由删除路径关闭，不必再按已不存在的规则登记。
        foreach (var stale in _raiseHistory.Keys.Where(id => !_rules.ContainsKey(id)).ToList()) _raiseHistory.Remove(stale);
        foreach (var stale in _suppressed.Keys.Where(id => !_rules.ContainsKey(id)).ToList()) _suppressed.Remove(stale);
        foreach (var stale in _activeEventIds.Keys.Where(id => !_rules.ContainsKey(id)).ToList())
        {
            _activeEventIds.Remove(stale);
            _activeSimulated.Remove(stale);
        }
    }

    private void ApplyFlags(AlarmEvent alarm, AlarmRule rule, long now)
    {
        alarm.Shelved = _shelf.IsShelved(rule.Id);
        // 新建时若抑制条件无法判定（含仿真条件对正式报警），按不抑制处理，宁可多报。
        if (TrySuppressionReason(rule, alarm.Simulated, out var reason))
        {
            alarm.Suppressed = reason is not null;
            alarm.SuppressReason = reason;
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

    // 定时处理：暂挂到期、活动报警的抑制状态随条件变化。
    private async Task TickManagementAsync(long now, CancellationToken cancellationToken)
    {
        try
        {
            await _shelf.ExpireDueAsync(now, cancellationToken);
            foreach (var areaId in _flood.Tick(now)) await ReleaseFloodSuppressionAsync(areaId, cancellationToken);

            var rules = _rules.Values.Where(x => x.SuppressMode != AlarmSuppressMode.None).ToDictionary(x => x.Id);
            foreach (var (ruleId, eventId) in _activeEventIds.ToList())
            {
                if (!rules.TryGetValue(ruleId, out var rule))
                {
                    if (_floodSuppressed.Contains(eventId)) continue;
                    if (_suppressed.GetValueOrDefault(ruleId)) await SetSuppressedAsync(eventId, ruleId, null, now, cancellationToken);
                    continue;
                }
                if (!TrySuppressionReason(rule, _activeSimulated.GetValueOrDefault(ruleId), out var reason))
                    continue;
                // 条件抑制未生效时保留洪水抑制，等待洪水退出统一释放。
                if (reason is null && _floodSuppressed.Contains(eventId)) continue;
                if ((reason is not null) != _suppressed.GetValueOrDefault(ruleId))
                    await SetSuppressedAsync(eventId, ruleId, reason, now, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "报警暂挂/抑制处理失败");
        }
    }

    private async Task SetSuppressedAsync(int eventId, int ruleId, string? reason, long now, CancellationToken cancellationToken)
    {
        await using var db = await _runtimeFactory.CreateDbContextAsync(cancellationToken);
        var alarm = await db.AlarmEvents.FirstOrDefaultAsync(x => x.Id == eventId, cancellationToken);
        _suppressed[ruleId] = reason is not null;
        if (alarm is null || alarm.EndTs is not null) return;
        alarm.Suppressed = reason is not null;
        alarm.SuppressReason = reason;
        db.AlarmActivities.Add(Activity(alarm, reason is null ? "unsuppress" : "suppress", reason ?? "抑制条件解除"));
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync(alarm, reason is null ? "unsuppress" : "suppress", cancellationToken);
    }

    private static AlarmActivity Activity(AlarmEvent alarm, string action, string? note)
    {
        var activity = new AlarmActivity { Ts = ScadaTime.NowMs(), Action = action, Note = note };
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
