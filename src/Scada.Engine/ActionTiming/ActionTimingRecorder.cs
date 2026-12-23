using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.ActionTiming;

/// <summary>
/// 动作时序检测器。纯逻辑、事件驱动，全部时间来自原始样本时间戳；
/// 不持有 PLC、总线或数据库依赖，因此也不会向现场写入任何数据。
/// </summary>
public sealed class ActionTimingRecorder
{
    private const long MaxGapAssociationMs = 60_000;

    private readonly object _gate = new();
    private readonly ActionTimingOptions _options;
    private readonly Dictionary<string, ActionDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ActionDefinition[]> _definitionsByTag = new();
    private readonly Dictionary<string, ActiveAction> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ActionTimingRecord>> _history = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompletedMark> _lastEnd = new(StringComparer.Ordinal);
    private readonly Dictionary<int, TagValue> _lastByTag = new();
    private readonly LinkedList<ActionAnomaly> _anomalies = new();
    private long _definitionsRevision;
    private long _droppedBusSamples;
    private long _filteredSamples;

    private static readonly IReadOnlyList<ActionTimingRecord> EmptyRecords = Array.Empty<ActionTimingRecord>();

    public ActionTimingRecorder(ActionTimingOptions? options = null) => _options = options ?? new ActionTimingOptions();

    private sealed class ActiveAction
    {
        public required string Id { get; init; }
        public required ActionState State { get; set; }
        public TagValue? StartSample { get; set; }
        public long StartWallTs { get; set; }
        public long StartDeviceTs { get; set; }
        public long? GapBeforeMs { get; set; }
        public string? PreviousActionId { get; set; }
    }

    private enum ActionState
    {
        Idle,
        Running,
        WaitingReset
    }

    private sealed record CompletedMark(int Sequence, long EndTs, string ActionId);

    /// <summary>热加载动作定义。Revision 变化时清空未完成动作，避免新旧口径混算。</summary>
    public void LoadDefinitions(IReadOnlyList<ActionDefinition> definitions)
    {
        lock (_gate)
        {
            var revision = definitions.Aggregate(0L, (acc, d) => acc * 31 + d.Revision + d.Id.GetHashCode(StringComparison.Ordinal));
            if (revision == _definitionsRevision) return;
            _definitionsRevision = revision;
            _definitions.Clear();
            var byTag = new Dictionary<int, List<ActionDefinition>>();
            foreach (var def in definitions)
            {
                _definitions[def.Id] = def;
                AddDefinitionForTag(byTag, def.StartCondition.TagId, def);
                if (def.EndCondition.TagId != def.StartCondition.TagId)
                    AddDefinitionForTag(byTag, def.EndCondition.TagId, def);
            }
            _definitionsByTag.Clear();
            foreach (var (tagId, list) in byTag)
                _definitionsByTag[tagId] = list.ToArray();
            _active.Clear();
            _lastEnd.Clear();
            // 只保留当前配置仍涉及的测点上一拍：仍在用的测点边沿判定连续，已移除的测点不再占用字典。
            foreach (var tagId in _lastByTag.Keys.Where(id => !_definitionsByTag.ContainsKey(id)).ToArray())
                _lastByTag.Remove(tagId);
            foreach (var id in _history.Keys.Where(id => !_definitions.ContainsKey(id)).ToArray())
                _history.Remove(id);
        }
    }

    private static void AddDefinitionForTag(Dictionary<int, List<ActionDefinition>> byTag, int tagId, ActionDefinition def)
    {
        if (!byTag.TryGetValue(tagId, out var list))
            byTag[tagId] = list = new List<ActionDefinition>(2);
        list.Add(def);
    }

    public IReadOnlyList<ActionDefinition> Definitions
    {
        get { lock (_gate) return _definitions.Values.OrderBy(x => x.Sequence).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray(); }
    }

    public long DroppedBusSamples => Interlocked.Read(ref _droppedBusSamples);

    /// <summary>不参与任何动作定义、在入口处直接过滤掉的样本数。</summary>
    public long FilteredSamples => Interlocked.Read(ref _filteredSamples);

    public int DefinitionCount { get { lock (_gate) return _definitions.Count; } }

    /// <summary>当前配置实际涉及的测点数（开始/结束条件测点去重）。</summary>
    public int TrackedTagCount { get { lock (_gate) return _definitionsByTag.Count; } }

    public void ReportBusDrop(long count) => Interlocked.Add(ref _droppedBusSamples, Math.Max(0, count));

    /// <summary>喂入一条实时样本，返回本次产生的动作结果（通常 0 或 1 条）。</summary>
    public IReadOnlyList<ActionTimingRecord> Observe(TagValue value)
    {
        List<ActionTimingRecord>? produced = null;
        lock (_gate)
        {
            // 高频路径优先过滤：不参与动作分析的测点不分配、不记上一拍、不做超时巡检。
            if (!_definitionsByTag.TryGetValue(value.TagId, out var related))
            {
                Interlocked.Increment(ref _filteredSamples);
                return EmptyRecords;
            }
            var previous = _lastByTag.TryGetValue(value.TagId, out var prev) ? prev : null;
            _lastByTag[value.TagId] = value;

            // 先按当前样本时间判超时，再处理这条样本，避免跨越超时的结束条件被误算成正常完成。
            ExpireTimeoutsLocked(value.Ts, ref produced);
            foreach (var def in related)
            {
                if (!def.Enabled) continue;
                ProcessLocked(def, value, previous, ref produced);
            }
        }
        return produced is null ? EmptyRecords : produced;
    }

    /// <summary>没有新样本时的超时巡检，用墙钟推进超时判定。</summary>
    public IReadOnlyList<ActionTimingRecord> ScanTimeouts(long nowTs)
    {
        List<ActionTimingRecord>? produced = null;
        lock (_gate) ExpireTimeoutsLocked(nowTs, ref produced);
        return produced is null ? EmptyRecords : produced;
    }

    /// <summary>生成完整分析快照：统计画像、当前异常、最近记录。</summary>
    public ActionTimingSnapshot Analyze(long nowTs)
    {
        lock (_gate)
        {
            var defs = _definitions.Values.OrderBy(x => x.Sequence).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
            var stats = new List<ActionTimingStats>(defs.Length);
            var anomalies = new List<ActionAnomaly>();
            var recent = new List<ActionTimingRecord>();
            foreach (var def in defs)
            {
                var history = _history.TryGetValue(def.Id, out var list) ? list : [];
                var stat = ActionTimingAnalytics.ComputeStats(def, history, _options);
                stats.Add(stat);
                anomalies.AddRange(ActionTimingAnalytics.DetectAnomalies(def, stat, history, nowTs, _options));
                recent.AddRange(history.TakeLast(20));
            }
            foreach (var anomaly in anomalies)
            {
                _anomalies.AddLast(anomaly);
                while (_anomalies.Count > _options.MaxAnomalies) _anomalies.RemoveFirst();
            }
            return new ActionTimingSnapshot(
                nowTs, true, defs, stats,
                anomalies.OrderBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.ActionId, StringComparer.Ordinal).ToArray(),
                recent.OrderBy(x => x.StartTs).Take(100).ToArray(),
                _droppedBusSamples);
        }
    }

    /// <summary>返回某动作当前保留的历史记录（按完成顺序）。用于劣化预测等跨动作统计，不修改录制状态。</summary>
    public IReadOnlyList<ActionTimingRecord> GetHistory(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return EmptyRecords;
        lock (_gate)
        {
            return _history.TryGetValue(actionId.Trim(), out var list) && list.Count > 0
                ? list.ToArray()
                : EmptyRecords;
        }
    }

    public IReadOnlyList<ActionAnomaly> RecentAnomalies
    {
        get { lock (_gate) return _anomalies.ToArray(); }
    }

    private void ProcessLocked(
        ActionDefinition def, TagValue value, TagValue? previousOfTag, ref List<ActionTimingRecord>? produced)
    {
        if (!_active.TryGetValue(def.Id, out var state))
        {
            state = new ActiveAction { Id = def.Id, State = ActionState.Idle };
            _active[def.Id] = state;
        }

        var badQuality = value.Quality != TagQuality.Good || value.Simulated;
        var startHit = def.StartCondition.Matches(value, previousOfTag);
        var endHit = def.EndCondition.Matches(value, previousOfTag);

        switch (state.State)
        {
            case ActionState.Idle:
                if (startHit) BeginLocked(def, state, value);
                break;

            case ActionState.Running:
                if (badQuality)
                {
                    // 通信中断/仿真值不能当作动作完成：显式废弃，不混入耗时分布。
                    EmitLocked(def, state, value.Ts, null, ActionOutcome.Aborted, ref produced,
                        maxError: def.TimeSource == ActionTimeSource.SourceTs ? 0 : def.NominalPollIntervalMs,
                        fallback: false,
                        detail: "动作期间测点质量无效或为仿真值，样本已废弃");
                    state.State = ActionState.WaitingReset;
                    state.StartSample = null;
                }
                else if (endHit)
                {
                    EmitLocked(def, state, value.Ts, value, ActionOutcome.Normal, ref produced,
                        maxError: def.TimeSource == ActionTimeSource.SourceTs ? 0 : def.NominalPollIntervalMs,
                        fallback: false, detail: null);
                    state.State = ActionState.WaitingReset;
                    state.StartSample = null;
                }
                break;

            case ActionState.WaitingReset:
                // 开始条件是电平且仍为真时，必须等它释放后才允许下一次动作，避免重复计数。
                if (!def.StartCondition.IsEdge && startHit) break;
                state.State = ActionState.Idle;
                if (startHit) BeginLocked(def, state, value);
                break;
        }
    }

    private void BeginLocked(ActionDefinition def, ActiveAction state, TagValue value)
    {
        var (gap, prevId) = FindPreviousGapLocked(def, value.Ts);
        state.State = ActionState.Running;
        state.StartSample = value;
        state.StartWallTs = value.Ts;
        state.StartDeviceTs = value.SourceTs ?? value.Ts;
        state.GapBeforeMs = gap;
        state.PreviousActionId = prevId;
    }

    private (long? Gap, string? PreviousActionId) FindPreviousGapLocked(ActionDefinition def, long startTs)
    {
        if (def.Sequence <= 0) return (null, null);
        CompletedMark? best = null;
        foreach (var mark in _lastEnd.Values)
        {
            if (mark.Sequence >= def.Sequence || mark.ActionId == def.Id) continue;
            if (best is null || mark.Sequence > best.Sequence) best = mark;
        }
        if (best is null) return (null, null);
        var gap = startTs - best.EndTs;
        if (gap < 0 || gap > MaxGapAssociationMs) return (null, null);
        return (gap, best.ActionId);
    }

    private void ExpireTimeoutsLocked(long nowTs, ref List<ActionTimingRecord>? produced)
    {
        // 不复制活动列表：EmitLocked 只修改状态对象，不会增删 _active 字典条目。
        foreach (var state in _active.Values)
        {
            if (state.State != ActionState.Running) continue;
            if (!_definitions.TryGetValue(state.Id, out var def)) continue;
            if (nowTs - state.StartWallTs < def.TimeoutMs) continue;
            EmitLocked(def, state, state.StartWallTs + (long)def.TimeoutMs, null, ActionOutcome.Timeout, ref produced,
                maxError: def.TimeSource == ActionTimeSource.SourceTs ? 0 : def.NominalPollIntervalMs,
                fallback: false,
                detail: "超时未收到结束条件；耗时记为超时阈值，不计入完成耗时分布");
            state.State = ActionState.WaitingReset;
            state.StartSample = null;
        }
    }

    private void EmitLocked(
        ActionDefinition def, ActiveAction state, long endWallTs, TagValue? endSample,
        ActionOutcome outcome, ref List<ActionTimingRecord>? produced, double maxError, bool fallback, string? detail)
    {
        var start = state.StartSample;
        var wallDuration = endWallTs - state.StartWallTs;
        if (start is null || wallDuration < 0) return;

        double duration = wallDuration;
        var timeSource = ActionTimingRecord.SourceSampleTs;
        var confidence = ActionTimingConfidence.BoundedByPolling;
        var endDeviceTs = endSample?.SourceTs;

        if (outcome == ActionOutcome.Normal &&
            def.TimeSource == ActionTimeSource.SourceTs &&
            start.SourceTs is long startDeviceTs &&
            endDeviceTs is long endDevice &&
            endDevice >= startDeviceTs &&
            endDevice - startDeviceTs <= def.TimeoutMs + 2L * Math.Max(0, def.NominalPollIntervalMs))
        {
            duration = endDevice - startDeviceTs;
            timeSource = ActionTimingRecord.SourceDeviceTs;
            confidence = ActionTimingConfidence.Exact;
            maxError = 0;
            detail = string.IsNullOrEmpty(detail)
                ? "耗时按 PLC 内部时间戳差值计算，不受轮询周期影响"
                : detail;
        }
        else if (def.TimeSource == ActionTimeSource.SourceTs)
        {
            fallback = true;
            confidence = ActionTimingConfidence.Fallback;
            maxError = def.NominalPollIntervalMs;
            detail = string.IsNullOrEmpty(detail)
                ? "设备内部时间戳缺失或异常，已降级为采集时间戳并声明轮询误差上界"
                : detail;
        }

        if (outcome == ActionOutcome.Normal)
        {
            if (duration >= def.TimeoutMs) outcome = ActionOutcome.Timeout;
            else if (duration > def.WarningMs) outcome = ActionOutcome.Warning;
        }
        if (outcome == ActionOutcome.Warning || outcome == ActionOutcome.Timeout)
        {
            var note = $"耗时 {duration:F0}ms 超过预警 {def.WarningMs:F0}ms";
            detail = string.IsNullOrEmpty(detail) ? note : detail + "；" + note;
        }

        var deviation = def.StandardMs > 0 ? (duration - def.StandardMs) / def.StandardMs : 0;
        var record = new ActionTimingRecord(
            def.Id, def.Name, def.Sequence,
            state.StartWallTs, endWallTs, duration, deviation, outcome,
            timeSource, confidence, maxError, fallback,
            def.StartCondition.TagId, def.EndCondition.TagId,
            start.Value, endSample?.Value,
            state.GapBeforeMs, detail, state.PreviousActionId);

        var history = _history.TryGetValue(def.Id, out var list)
            ? list
            : _history[def.Id] = new List<ActionTimingRecord>();
        history.Add(record);
        var cap = Math.Max(10, _options.MaxHistoryPerAction);
        if (history.Count > cap) history.RemoveRange(0, history.Count - cap);

        if (outcome is not ActionOutcome.Aborted)
            _lastEnd[def.Id] = new CompletedMark(def.Sequence, endWallTs, def.Id);

        (produced ??= new List<ActionTimingRecord>(1)).Add(record);
    }
}
