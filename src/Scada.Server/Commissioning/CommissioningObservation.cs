using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Server.Commissioning;

public enum ActionSignalRole
{
    Start,
    Done,
    Done2,
    Target,
    Actual,
    Busy,
    Fault,
    Pressure
}

public readonly record struct ActionSignalRef(string ActionKey, ActionSignalRole Role);

/// <summary>测点号 → 点位/动作信号 的快速索引，供只读采样回调 O(1) 定位。</summary>
public sealed class CommissioningRuntimeIndex
{
    public Dictionary<int, List<string>> PointKeysByTag { get; } = new();
    public Dictionary<int, List<ActionSignalRef>> ActionSignalsByTag { get; } = new();
    public Dictionary<string, CommissioningPointRecord> PointByKey { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CommissioningActionRecord> ActionByKey { get; } = new(StringComparer.Ordinal);

    public static CommissioningRuntimeIndex Build(CommissioningSessionDocument doc)
    {
        var index = new CommissioningRuntimeIndex();
        foreach (var point in doc.Points)
        {
            index.PointByKey[point.Key] = point;
            if (point.TagId is not int tagId) continue;
            if (!index.PointKeysByTag.TryGetValue(tagId, out var list)) index.PointKeysByTag[tagId] = list = [];
            list.Add(point.Key);
        }
        foreach (var action in doc.Actions)
        {
            index.ActionByKey[action.Key] = action;
            void Add(int? tagId, ActionSignalRole role)
            {
                if (tagId is not int id) return;
                if (!index.ActionSignalsByTag.TryGetValue(id, out var list)) index.ActionSignalsByTag[id] = list = [];
                list.Add(new ActionSignalRef(action.Key, role));
            }
            Add(action.StartTagId, ActionSignalRole.Start);
            Add(action.DoneTagId, ActionSignalRole.Done);
            Add(action.Done2TagId, ActionSignalRole.Done2);
            Add(action.TargetTagId, ActionSignalRole.Target);
            Add(action.ActualTagId, ActionSignalRole.Actual);
            Add(action.BusyTagId, ActionSignalRole.Busy);
            Add(action.FaultTagId, ActionSignalRole.Fault);
            Add(action.PressureTagId, ActionSignalRole.Pressure);
        }
        return index;
    }
}

/// <summary>
/// 只读采样处理：消费实时总线上的 TagValue（不写任何设备），累计点位有效变化次数，
/// 并驱动气缸/伺服/机器人/真空/工序状态机。仿真值、坏质量、NaN/Infinity、乱序旧样本不计入有效变化。
/// </summary>
public static class CommissioningObservation
{
    public static void ObservePoint(CommissioningPointRecord p, TagValue v)
    {
        p.TotalSamples++;
        if (v.Simulated) { p.SimulatedSamples++; return; }
        if (v.Quality != TagQuality.Good) { p.BadQualitySamples++; p.LastQuality = v.Quality.ToString(); return; }
        var isText = v.IsText;
        if (!isText && (double.IsNaN(v.Value) || double.IsInfinity(v.Value))) { p.AbnormalSamples++; return; }
        if (p.HasBaseline && p.LastValueTs is long prevTs && v.Ts < prevTs) { p.OutOfOrderSamples++; return; }

        var ts = v.Ts;
        p.LastQuality = "Good";
        p.LastSampleTs = ts;
        p.FirstSampleTs ??= ts;
        if (!p.HasBaseline)
        {
            p.HasBaseline = true;
            p.LastValue = isText ? null : v.Value;
            p.LastText = isText ? v.Text : null;
            p.LastValueTs = ts;
            return;
        }

        var changed = false;
        if (isText) changed = !string.Equals(p.LastText ?? "", v.Text ?? "", StringComparison.Ordinal);
        else if (p.SignalType == "bool")
        {
            var prevOn = p.LastValue is double prev && Math.Abs(prev) > 1e-9;
            var nowOn = Math.Abs(v.Value) > 1e-9;
            if (prevOn != nowOn)
            {
                changed = true;
                if (nowOn) p.RisingCount++; else p.FallingCount++;
            }
        }
        else if (p.LastValue is double last && Math.Abs(v.Value - last) > 1e-12) changed = true;

        if (changed)
        {
            p.ValidChangeCount++;
            p.FirstChangeTs ??= ts;
            p.LastChangeTs = ts;
            if (p.SignalType == "bool")
            {
                p.RecentEdges.Add(new CommissioningEdgeRecord { Ts = ts, On = Math.Abs(v.Value) > 1e-9 });
                if (p.RecentEdges.Count > 32) p.RecentEdges.RemoveRange(0, p.RecentEdges.Count - 32);
            }
        }
        if (isText) { p.LastText = v.Text; p.LastValue = null; }
        else { p.LastValue = v.Value; p.LastText = null; }
        p.LastValueTs = ts;
    }

    public static CommissioningActionState GetActionState(CommissioningSessionDocument doc, string actionKey)
    {
        if (!doc.Runtime.Actions.TryGetValue(actionKey, out var state))
        {
            state = new CommissioningActionState();
            doc.Runtime.Actions[actionKey] = state;
        }
        return state;
    }

    public static CommissioningStationState GetStationState(CommissioningSessionDocument doc, string station)
    {
        if (!doc.Runtime.Stations.TryGetValue(station, out var state))
        {
            state = new CommissioningStationState();
            doc.Runtime.Stations[station] = state;
        }
        return state;
    }

    public static void ObserveActionSignal(CommissioningSessionDocument doc, CommissioningActionRecord action, ActionSignalRole role, TagValue v)
    {
        if (v.Simulated || v.Quality != TagQuality.Good) return;
        if (!v.IsText && (double.IsNaN(v.Value) || double.IsInfinity(v.Value))) return;
        var state = GetActionState(doc, action.Key);
        var hadPrev = state.Signals.TryGetValue(v.TagId, out var prev) && prev is not null;
        if (hadPrev && v.Ts < prev!.Ts) return;
        state.Signals[v.TagId] = new CommissioningSignalSnapshot { Value = v.Value, Text = v.Text, Ts = v.Ts };
        var ts = v.Ts;
        switch (role)
        {
            case ActionSignalRole.Start:
                if (!hadPrev)
                {
                    // 首个样本只建立基线：启动信号本来就在 1 时不算一次新的启动边沿。
                    if (action.Kind is CommissioningActionKinds.Cylinder or CommissioningActionKinds.Generic) state.StartOn = On(v);
                    break;
                }
                var rising = !On(prev!) && On(v);
                var falling = On(prev!) && !On(v);
                if (rising) HandleStartRising(doc, action, state, ts);
                else if (falling) HandleStartFalling(action, state, ts);
                break;
            case ActionSignalRole.Done:
                if (!hadPrev) { if (action.Kind is CommissioningActionKinds.Cylinder or CommissioningActionKinds.Generic) state.DoneOn = On(v); break; }
                if (!On(prev!) && On(v)) HandleDoneRising(doc, action, state, ts);
                else if (On(prev!) && !On(v)) HandleDoneFalling(action, state);
                break;
            case ActionSignalRole.Done2:
                if (!hadPrev) { state.Done2On = On(v); break; }
                if (!On(prev!) && On(v)) HandleDone2Rising(action, state, ts);
                else if (On(prev!) && !On(v)) state.Done2On = false;
                break;
            case ActionSignalRole.Busy:
                if (!hadPrev) break;
                if (!On(prev!) && On(v)) HandleBusyRising(action, state, ts);
                else if (On(prev!) && !On(v)) HandleBusyFalling(action, state, ts);
                break;
            case ActionSignalRole.Fault:
                if (!hadPrev) break;
                if (!On(prev!) && On(v)) HandleFaultRising(action, state, ts);
                else if (On(prev!) && !On(v)) HandleFaultFalling(state);
                break;
            case ActionSignalRole.Target:
                if (action.Kind != CommissioningActionKinds.Servo || v.IsText) break;
                state.LastTarget = v.Value;
                if (action.StartTagId is null)
                {
                    // 无启动信号时：目标值变化视为一次新的移动命令。
                    state.MoveStartTs = ts;
                    state.MoveTimedOut = false;
                    state.MoveTarget = v.Value;
                    state.MoveCount++;
                    state.IdleDeviationActive = false;
                }
                EvaluateServoReach(doc, action, state, ts);
                break;
            case ActionSignalRole.Actual:
                if (action.Kind != CommissioningActionKinds.Servo || v.IsText) break;
                state.LastActual = v.Value;
                EvaluateServoReach(doc, action, state, ts);
                break;
            case ActionSignalRole.Pressure:
                if (action.Kind != CommissioningActionKinds.Vacuum || v.IsText) break;
                HandlePressure(doc, action, state, v.Value, ts);
                break;
        }
    }

    private static bool On(TagValue v) => On(v.Value);

    private static bool On(CommissioningSignalSnapshot v) => On(v.Value);

    private static bool On(double value) => Math.Abs(value) > 1e-9;

    private static void HandleStartRising(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        switch (action.Kind)
        {
            case CommissioningActionKinds.Cylinder:
            case CommissioningActionKinds.Generic:
                state.StartOn = true;
                state.StartTs = ts;
                state.PendingDoneSinceTs = ts;
                state.PendingDoneTimedOut = false;
                state.PendingRetractSinceTs = null;
                RecordActionStart(doc, action, ts);
                break;
            case CommissioningActionKinds.Servo:
                state.MoveStartTs = ts;
                state.MoveTimedOut = false;
                state.MoveTarget = state.LastTarget ?? action.TargetValue;
                state.MoveCount++;
                state.IdleDeviationActive = false;
                RecordActionStart(doc, action, ts);
                EvaluateServoReach(doc, action, state, ts);
                break;
            case CommissioningActionKinds.Robot:
                state.RobotStartTs = ts;
                state.RobotPhase = "waiting-busy";
                state.RobotBusySeen = false;
                state.RobotDoneSeen = false;
                state.RobotFaultThisCycle = false;
                RecordActionStart(doc, action, ts);
                break;
            case CommissioningActionKinds.Vacuum:
                state.VacuumOn = true;
                state.VacuumStartTs = ts;
                state.VacuumPhase = "establishing";
                state.VacuumCycleCount++;
                state.VacuumBandExceeded = false;
                state.PressureSamples = 0;
                state.PressureSum = 0;
                state.PressureSumSquares = 0;
                state.PressureMinSeen = null;
                state.PressureMaxSeen = null;
                RecordActionStart(doc, action, ts);
                break;
        }
    }

    private static void HandleStartFalling(CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        switch (action.Kind)
        {
            case CommissioningActionKinds.Cylinder:
            case CommissioningActionKinds.Generic:
                state.StartOn = false;
                if (action.Kind == CommissioningActionKinds.Cylinder && (state.DoneOn || (action.Done2TagId is not null && !state.Done2On)))
                    state.PendingRetractSinceTs = ts;
                break;
            case CommissioningActionKinds.Robot:
                if (state.RobotPhase is "done" or "timeout") { state.RobotPhase = "idle"; state.RobotStartTs = null; }
                break;
            case CommissioningActionKinds.Vacuum:
                state.VacuumOn = false;
                state.VacuumPhase = "idle";
                state.VacuumStartTs = null;
                break;
        }
    }

    private static void HandleDoneRising(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        if (action.Kind == CommissioningActionKinds.Robot)
        {
            if (state.RobotStartTs is null) return; // 没有启动边沿的完成信号不计入握手
            state.RobotDoneSeen = true;
            if (state.RobotPhase == "waiting-busy") { state.MissingBusyCount++; state.LastMissingBusyTs = ts; }
            if (state.RobotPhase == "timeout") { state.HandshakeTimeoutCount++; state.LastHandshakeTimeoutTs = ts; }
            var handshake = ts - state.RobotStartTs.Value;
            state.LastHandshakeMs = handshake;
            if (state.MaxHandshakeMs is null || handshake > state.MaxHandshakeMs) state.MaxHandshakeMs = handshake;
            state.RobotHandshakeCount++;
            state.LastCompleteTs = ts;
            state.CompletionCount++;
            state.RobotPhase = "done";
            OnActionCompleted(doc, action, ts);
            return;
        }

        // 气缸 / 通用动作的到位（完成）信号
        state.DoneOn = true;
        if (action.Kind == CommissioningActionKinds.Cylinder && action.Done2TagId is not null && state.Done2On)
        {
            state.SensorConflictCount++;
            state.LastSensorConflictTs = ts;
        }
        if (action.Kind == CommissioningActionKinds.Generic && action.StartTagId is null)
        {
            // 未绑定启动信号的通用动作：完成信号边沿即视为完成事件。
            state.CompletionCount++;
            state.LastCompleteTs = ts;
            OnActionCompleted(doc, action, ts);
            return;
        }
        if (state.StartOn || state.PendingDoneSinceTs is not null)
        {
            var start = state.StartTs ?? state.PendingDoneSinceTs ?? ts;
            var duration = ts >= start ? ts - start : 0;
            state.CompletionCount++;
            state.LastCompleteTs = ts;
            state.LastDurationMs = duration;
            if (state.MaxDurationMs is null || duration > state.MaxDurationMs) state.MaxDurationMs = duration;
            state.DurationSumMs += duration;
            state.PendingDoneSinceTs = null;
            state.PendingDoneTimedOut = false;
            state.PendingRetractSinceTs = null;
            OnActionCompleted(doc, action, ts);
        }
    }

    private static void HandleDoneFalling(CommissioningActionRecord action, CommissioningActionState state)
    {
        state.DoneOn = false;
        if (action.Kind == CommissioningActionKinds.Cylinder && action.Done2TagId is null) state.PendingRetractSinceTs = null;
    }

    private static void HandleDone2Rising(CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        state.Done2On = true;
        if (action.Kind == CommissioningActionKinds.Cylinder && state.DoneOn)
        {
            state.SensorConflictCount++;
            state.LastSensorConflictTs = ts;
        }
        if (state.PendingRetractSinceTs is not null) state.PendingRetractSinceTs = null;
    }

    private static void HandleBusyRising(CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        if (action.Kind != CommissioningActionKinds.Robot) return;
        if (state.RobotPhase is "waiting-busy" or "busy")
        {
            state.RobotBusySeen = true;
            state.RobotPhase = "busy";
            // 完成信号已经为 1 时忙碌信号才上升：握手时序冲突（异常握手）。
            if (!state.RobotDoneSeen && action.DoneTagId is int doneTag && state.Signals.TryGetValue(doneTag, out var done) && Math.Abs(done.Value) > 1e-9)
            {
                state.HandshakeConflictCount++;
                state.LastHandshakeConflictTs = ts;
            }
        }
    }

    private static void HandleBusyFalling(CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        if (action.Kind != CommissioningActionKinds.Robot) return;
        if (state.RobotPhase != "busy") return;
        if (!state.RobotDoneSeen && !state.RobotFaultThisCycle)
        {
            state.MissingDoneCount++;
            state.LastMissingDoneTs = ts;
        }
        if (state.RobotPhase == "busy") { state.RobotPhase = "idle"; state.RobotStartTs = null; }
    }

    private static void HandleFaultRising(CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        if (action.Kind != CommissioningActionKinds.Robot) return;
        state.FaultCount++;
        state.LastFaultTs = ts;
        if (state.RobotStartTs is not null) state.RobotFaultThisCycle = true;
        if (state.RobotPhase is "waiting-busy" or "busy") state.RobotPhase = "fault";
        state.SensorConflictCount += 0; // 异常握手单独计数，不混入气缸冲突
    }

    private static void HandleFaultFalling(CommissioningActionState state)
    {
        if (state.RobotPhase == "fault") { state.RobotPhase = "idle"; state.RobotStartTs = null; }
    }

    private static void EvaluateServoReach(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningActionState state, long ts)
    {
        var target = state.MoveTarget ?? state.LastTarget ?? action.TargetValue;
        if (state.LastActual is not double actual || target is not double t) return;
        var tolerance = action.Tolerance ?? 1.0;
        var deviation = Math.Abs(actual - t);
        state.LastDeviation = deviation;
        if (state.MoveStartTs is long startTs)
        {
            if (deviation <= tolerance)
            {
                var settle = ts >= startTs ? ts - startTs : 0;
                state.SettleCount++;
                state.LastSettleMs = settle;
                if (state.MaxSettleMs is null || settle > state.MaxSettleMs) state.MaxSettleMs = settle;
                if (state.MaxDeviation is null || deviation > state.MaxDeviation) state.MaxDeviation = deviation;
                state.MoveStartTs = null;
                state.MoveTimedOut = false;
                state.IdleDeviationActive = false;
                state.LastCompleteTs = ts;
                state.CompletionCount++;
                OnActionCompleted(doc, action, ts);
            }
            return;
        }
        if (state.MoveCount == 0) return;
        if (deviation > tolerance)
        {
            if (!state.IdleDeviationActive)
            {
                state.IdleDeviationActive = true;
                state.DeviationCount++;
                state.LastDeviationTs = ts;
            }
            if (state.MaxDeviation is null || deviation > state.MaxDeviation) state.MaxDeviation = deviation;
        }
        else state.IdleDeviationActive = false;
    }

    private static void HandlePressure(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningActionState state, double pressure, long ts)
    {
        state.PressureLast = pressure;
        if (!state.VacuumOn) return;

        if (state.VacuumPhase is "establishing" or "timeout")
        {
            // 建立阶段的抽气过渡值不纳入稳定期统计，避免把正常的抽真空过程误判为压力波动。
            if (action.PressureMax is double max && pressure <= max)
            {
                state.VacuumPhase = "established";
                var establish = state.VacuumStartTs is long start && ts >= start ? ts - start : 0;
                state.LastEstablishMs = establish;
                if (state.MaxEstablishMs is null || establish > state.MaxEstablishMs) state.MaxEstablishMs = establish;
                state.LastCompleteTs = ts;
                state.CompletionCount++;
                OnActionCompleted(doc, action, ts);
            }
            return;
        }
        if (state.VacuumPhase != "established") return;

        if (action.PressureMax is double limit && pressure > limit)
        {
            state.VacuumLossCount++;
            state.LastVacuumLossTs = ts;
            return;
        }
        // 稳定期：统计压力样本并检查波动带宽。
        state.PressureSamples++;
        state.PressureSum += pressure;
        state.PressureSumSquares += pressure * pressure;
        state.PressureMinSeen = state.PressureMinSeen is double lo ? Math.Min(lo, pressure) : pressure;
        state.PressureMaxSeen = state.PressureMaxSeen is double hi ? Math.Max(hi, pressure) : pressure;
        if (action.StabilityBand is double band && !state.VacuumBandExceeded &&
            state.PressureMinSeen is double minSeen && state.PressureMaxSeen is double maxSeen && maxSeen - minSeen > band)
        {
            state.VacuumBandExceeded = true;
            state.InstabilityCount++;
            state.LastInstabilityTs = ts;
        }
    }

    // ---------------------------------------------------------------------
    // 工站：动作开始（等待时间/周期起点）与动作完成（工序推进、气缸顺序、节拍）
    // ---------------------------------------------------------------------

    public static void RecordActionStart(CommissioningSessionDocument doc, CommissioningActionRecord action, long ts)
    {
        if (string.IsNullOrWhiteSpace(action.Station)) return;
        var station = GetStationState(doc, action.Station);
        var ordered = OrderedActions(doc, action.Station);
        if (action.Order > 0 && ordered.Count >= 1 && ordered[0].Key == action.Key && station.CycleStartTs is null)
            station.CycleStartTs = ts;
        if (station.LastActionDoneTs is long doneTs && station.LastActionKey is not null && station.LastActionKey != action.Key && ts >= doneTs)
        {
            var wait = ts - doneTs;
            if (station.MaxWaitMs is null || wait > station.MaxWaitMs) station.MaxWaitMs = wait;
            var record = doc.Stations.FirstOrDefault(s => string.Equals(s.Name, action.Station, StringComparison.Ordinal));
            var limit = record?.MaxWaitMs ?? doc.Thresholds.DefaultWaitMs;
            if (limit > 0 && wait > limit)
            {
                station.WaitExceededCount++;
                station.LastWaitExceededTs = ts;
            }
        }
    }

    public static void OnActionCompleted(CommissioningSessionDocument doc, CommissioningActionRecord action, long ts)
    {
        if (string.IsNullOrWhiteSpace(action.Station)) return;
        var station = GetStationState(doc, action.Station);
        AdvanceCylinderOrder(doc, action, station, ts);
        AdvanceSequence(doc, action, station, ts);
        station.LastActionDoneTs = ts;
        station.LastActionKey = action.Key;
    }

    public static List<CommissioningActionRecord> OrderedActions(CommissioningSessionDocument doc, string station) =>
        doc.Actions.Where(a => string.Equals(a.Station, station, StringComparison.Ordinal) && a.Order > 0)
            .OrderBy(a => a.Order).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();

    private static void AdvanceSequence(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningStationState st, long ts)
    {
        if (action.Order <= 0) return;
        var ordered = OrderedActions(doc, action.Station);
        var orderNumbers = ordered.Select(a => a.Order).Distinct().OrderBy(o => o).ToList();
        if (orderNumbers.Count < 2) return;
        var first = orderNumbers[0];
        var last = orderNumbers[^1];
        st.FirstOrder = first;
        st.LastOrder = last;
        var expected = st.ExpectedOrder == 0 ? first : st.ExpectedOrder;

        if (action.Order == expected)
        {
            if (!st.CycleActive) { st.CycleActive = true; st.CycleStartTs ??= ts; }
            if (action.Order == last) CompleteCycle(doc, action.Station, st, ts);
            else st.ExpectedOrder = orderNumbers.First(o => o > action.Order);
        }
        else if (action.Order > expected)
        {
            var missing = orderNumbers.Where(o => o >= expected && o < action.Order).ToList();
            st.SkippedCount++;
            st.LastSequenceIssueTs = ts;
            st.LastSequenceDetail = $"期望顺序 {expected}，但顺序 {action.Order} 直接完成（缺少顺序 {string.Join("、", missing)}）";
            st.CycleActive = true;
            st.CycleStartTs ??= ts;
            if (action.Order == last) CompleteCycle(doc, action.Station, st, ts);
            else st.ExpectedOrder = orderNumbers.First(o => o > action.Order);
        }
        else if (action.Order == first)
        {
            var missing = orderNumbers.Where(o => o >= expected).ToList();
            if (st.CycleActive && missing.Count > 0)
            {
                st.SkippedCount++;
                st.LastSequenceIssueTs = ts;
                st.LastSequenceDetail = $"上一轮缺少顺序 {string.Join("、", missing)} 未完成即开始新一轮";
            }
            st.CycleActive = true;
            st.CycleStartTs = ts;
            st.ExpectedOrder = orderNumbers[1];
        }
        else if (action.Order == st.LastActionOrder)
        {
            st.RepeatedCount++;
            st.LastSequenceIssueTs = ts;
            st.LastSequenceDetail = $"顺序 {action.Order} 重复完成（期望顺序 {expected}）";
        }
        else
        {
            st.OutOfOrderCount++;
            st.LastSequenceIssueTs = ts;
            st.LastSequenceDetail = $"期望顺序 {expected}，实际完成顺序 {action.Order}";
        }
        st.LastActionOrder = action.Order;
    }

    private static void CompleteCycle(CommissioningSessionDocument doc, string stationName, CommissioningStationState st, long ts)
    {
        if (st.CycleStartTs is long start && ts >= start)
        {
            var cycleMs = ts - start;
            st.CompletedCycles++;
            st.LastCycleMs = cycleMs;
            if (st.MaxCycleMs is null || cycleMs > st.MaxCycleMs) st.MaxCycleMs = cycleMs;
            st.CycleSumMs += cycleMs;
            var record = doc.Stations.FirstOrDefault(s => string.Equals(s.Name, stationName, StringComparison.Ordinal));
            if (record?.TaktTargetMs > 0 && cycleMs > record.TaktTargetMs)
            {
                st.OverTaktCount++;
                st.LastOverTaktTs = ts;
            }
        }
        st.LastCycleEndTs = ts;
        st.CycleStartTs = null;
        st.CycleActive = false;
        st.ExpectedOrder = st.FirstOrder;
    }

    private static void AdvanceCylinderOrder(CommissioningSessionDocument doc, CommissioningActionRecord action, CommissioningStationState st, long ts)
    {
        if (action.Kind != CommissioningActionKinds.Cylinder || action.Order <= 0) return;
        var orders = doc.Actions.Where(a => string.Equals(a.Station, action.Station, StringComparison.Ordinal) &&
                                            a.Kind == CommissioningActionKinds.Cylinder && a.Order > 0)
            .Select(a => a.Order).Distinct().OrderBy(o => o).ToList();
        if (orders.Count < 2) return;
        var first = orders[0];
        st.CylinderFirstOrder = first;
        st.CylinderCompletions++;
        if (st.CylinderLastOrder == 0) { st.CylinderLastOrder = action.Order; return; }
        if (action.Order > st.CylinderLastOrder) { st.CylinderLastOrder = action.Order; return; }
        if (action.Order == st.CylinderLastOrder) return;
        if (action.Order == first) { st.CylinderLastOrder = first; return; }
        st.CylinderOrderViolationCount++;
        st.LastCylinderOrderViolationTs = ts;
        st.LastCylinderOrderViolationOrder = action.Order;
        st.LastCylinderOrderViolationPrevious = st.CylinderLastOrder;
        st.LastCylinderOrderViolationDetail = $"顺序 {action.Order} 在顺序 {st.CylinderLastOrder} 之前完成";
        st.CylinderLastOrder = action.Order;
    }

    /// <summary>时间推进：只推进“超时未到位/未握手/未建立真空/未进入偏差”这类与当前时刻有关的判定（幂等）。</summary>
    public static void AdvanceTime(CommissioningSessionDocument doc, long now)
    {
        foreach (var action in doc.Actions)
        {
            if (!doc.Runtime.Actions.TryGetValue(action.Key, out var st)) continue;
            switch (action.Kind)
            {
                case CommissioningActionKinds.Cylinder:
                case CommissioningActionKinds.Generic:
                    if (st.PendingDoneSinceTs is long pending && !st.PendingDoneTimedOut && now - pending > action.TimeoutMs)
                    {
                        st.PendingDoneTimedOut = true;
                        st.DoneTimeoutCount++;
                        st.LastDoneTimeoutTs = now;
                        st.PendingDoneSinceTs = null;
                    }
                    if (st.PendingRetractSinceTs is long retract && now - retract > action.TimeoutMs)
                    {
                        st.PendingRetractSinceTs = null;
                        st.RetractTimeoutCount++;
                        st.LastRetractTimeoutTs = now;
                    }
                    break;
                case CommissioningActionKinds.Servo:
                    if (st.MoveStartTs is long moveStart && !st.MoveTimedOut && now - moveStart > action.TimeoutMs)
                    {
                        st.MoveTimedOut = true;
                        st.MoveStartTs = null;
                        st.SettleTimeoutCount++;
                        st.LastSettleTimeoutTs = now;
                        st.DeviationCount++;
                        st.LastDeviationTs = now;
                        st.IdleDeviationActive = true;
                        if (st.LastDeviation is double d && (st.MaxDeviation is null || d > st.MaxDeviation)) st.MaxDeviation = d;
                    }
                    break;
                case CommissioningActionKinds.Robot:
                    if (st.RobotPhase is "waiting-busy" or "busy" && st.RobotStartTs is long robotStart && now - robotStart > action.TimeoutMs)
                    {
                        st.HandshakeTimeoutCount++;
                        st.LastHandshakeTimeoutTs = now;
                        st.RobotPhase = "timeout";
                    }
                    break;
                case CommissioningActionKinds.Vacuum:
                    if (st.VacuumPhase == "establishing" && st.VacuumStartTs is long vacuumStart && now - vacuumStart > action.EstablishMs)
                    {
                        st.EstablishTimeoutCount++;
                        st.LastEstablishTimeoutTs = now;
                        st.VacuumPhase = "timeout";
                    }
                    break;
            }
        }
    }
}