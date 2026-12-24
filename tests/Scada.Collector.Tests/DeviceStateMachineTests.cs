using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Tests;

// 评审项 05：设备状态机统一表达，每次状态切换都要有明确原因、前后状态、时间、错误、自动恢复动作与操作者。
public sealed class DeviceStateMachineTests
{
    private static Device NewDevice(bool enabled = true) => new()
    {
        Id = 7, Name = "泵站", Protocol = ProtocolType.ModbusTcp, Host = "10.0.0.7", Port = 502,
        PollIntervalMs = 1000, TimeoutMs = 1000, Enabled = enabled
    };

    private static Tag NewTag() => new()
    {
        Id = 11, DeviceId = 7, Name = "温度", Kind = TagKind.Physical, DataType = TagDataType.Float, Address = 0
    };

    private static DeviceDiagnostics NewDiagnostics(Action<DeviceStateChange>? onChanged = null, bool enabled = true, bool withTag = true)
    {
        var tag = NewTag();
        IReadOnlyList<Tag> tags = withTag ? [tag] : [];
        return new DeviceDiagnostics(NewDevice(enabled), tags, new ReadPlan { DeviceId = 7, Tags = tags }, 3, onChanged);
    }

    [Fact]
    public void EnumExposesUnifiedStatesAndLabels()
    {
        Assert.Equal(
            new[] { DeviceState.Created, DeviceState.Connecting, DeviceState.Connected, DeviceState.Degraded, DeviceState.Disconnected, DeviceState.Recovering, DeviceState.Disabled, DeviceState.Faulted },
            Enum.GetValues<DeviceState>());
        Assert.Equal("已创建", DeviceStateMachine.Label(DeviceState.Created));
        Assert.Equal("在线", DeviceStateMachine.Label(DeviceState.Connected));
        Assert.Equal("离线", DeviceStateMachine.Label(DeviceState.Disconnected));
        Assert.Equal("降级", DeviceStateMachine.Label(DeviceState.Degraded));
        Assert.Equal("恢复中", DeviceStateMachine.Label(DeviceState.Recovering));
        Assert.Equal("已停用", DeviceStateMachine.Label(DeviceState.Disabled));
        Assert.Equal("故障", DeviceStateMachine.Label(DeviceState.Faulted));
    }

    [Fact]
    public void TransitionTableOnlyReferencesDeclaredStatesAndEvents()
    {
        Assert.NotEmpty(DeviceStateMachine.Table);
        foreach (var row in DeviceStateMachine.Table)
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Effect));
            if (row.From == "任意") continue;
            Assert.True(Enum.TryParse<DeviceState>(row.From, out _), $"未知起始状态 {row.From}");
        }
        // 每个非幂等的“当前状态/事件”组合都能在表里找到对应说明。
        foreach (var from in Enum.GetValues<DeviceState>())
        foreach (var evt in Enum.GetValues<DeviceStateEvent>())
        {
            var decision = DeviceStateMachine.Decide(from, evt);
            if (decision.Allowed && decision.StateChanged) Assert.NotEmpty(decision.Effect);
        }
    }

    [Fact]
    public void TrackerEmitsOnlyOnRealChangesAndKeepsFullRecord()
    {
        var changes = new List<DeviceStateChange>();
        var tracker = new DeviceStateTracker(DeviceState.Created, 7, "泵站", "collector", changes.Add, () => 123456);

        var first = tracker.Apply(DeviceStateEvent.StartConnect, "connect_start", "开始连接");
        Assert.NotNull(first);
        Assert.Equal(DeviceState.Created, first!.PreviousState);
        Assert.Equal(DeviceState.Connecting, first.CurrentState);
        Assert.Equal("connect_start", first.Trigger);
        Assert.Equal("开始连接", first.Reason);
        Assert.Equal(123456, first.OccurredTs);
        Assert.Equal("system", first.Operator);
        Assert.Equal(7, first.DeviceId);
        Assert.Equal("泵站", first.DeviceName);
        Assert.Equal("collector", first.Source);

        // 同一状态重复上报（例如反复连接失败）不再产生记录。
        Assert.Null(tracker.Apply(DeviceStateEvent.StartConnect, "connect_start", "开始连接"));
        Assert.Null(tracker.Apply(DeviceStateEvent.StartConnect, "connect_start", "开始连接"));
        Assert.Single(changes);
        Assert.Equal(DeviceState.Connecting, tracker.State);
    }

    [Fact]
    public void TrackerRejectsIllegalEventsWithoutChangingState()
    {
        var changes = new List<DeviceStateChange>();
        var tracker = new DeviceStateTracker(DeviceState.Disabled, 7, "泵站", "collector", changes.Add);

        Assert.Null(tracker.Apply(DeviceStateEvent.BeginRecovery, "manual_reconnect", "执行手动重连"));
        Assert.Equal(DeviceState.Disabled, tracker.State);
        Assert.NotNull(tracker.LastRejected);
        Assert.False(tracker.LastRejected!.Allowed);
        Assert.Empty(changes);

        var restarted = tracker.Apply(DeviceStateEvent.StartConnect, "enable", "设备重新启用");
        Assert.NotNull(restarted);
        Assert.Equal(DeviceState.Disabled, restarted!.PreviousState);
        Assert.Equal(DeviceState.Connecting, restarted.CurrentState);
    }

    [Fact]
    public void StaleAndDuplicateEventSequencesAreRejectedWithStableCodesWithoutRollback()
    {
        var tracker = new DeviceStateTracker(DeviceState.Created, 7, "泵站", "collector");
        Assert.NotNull(tracker.Apply(DeviceStateEvent.StartConnect, "connect_start", "开始连接", eventSequence: 2));
        Assert.Equal(DeviceState.Connecting, tracker.State);

        Assert.Null(tracker.Apply(DeviceStateEvent.ConnectFailed, "stale_failure", "旧失败事件", eventSequence: 1));
        Assert.False(tracker.LastRejected!.Allowed);
        Assert.Equal(DeviceStateMachine.StaleEventCode, tracker.LastRejected.RejectCode);
        Assert.Equal(DeviceState.Connecting, tracker.State);

        Assert.Null(tracker.Apply(DeviceStateEvent.ConnectFailed, "duplicate", "重复序号事件", eventSequence: 2));
        Assert.Equal(DeviceStateMachine.DuplicateEventCode, tracker.LastRejected!.RejectCode);
        Assert.Equal(DeviceState.Connecting, tracker.State);

        Assert.NotNull(tracker.Apply(DeviceStateEvent.ConnectSucceeded, "connect_succeeded", "连接建立", eventSequence: 3));
        Assert.Equal(DeviceState.Recovering, tracker.State);
        Assert.Null(tracker.Apply(DeviceStateEvent.PollFailed, "late_poll_failure", "旧读取失败", eventSequence: 2));
        Assert.Equal(DeviceStateMachine.StaleEventCode, tracker.LastRejected!.RejectCode);
        Assert.Equal(DeviceState.Recovering, tracker.State);
    }

    [Fact]
    public void LegacyProjectionKeepsFaultForNonCommunicationErrors()
    {
        Assert.Equal(DeviceState.Connected, DeviceStateProjection.FromLegacy(true, null));
        Assert.Equal(DeviceState.Degraded, DeviceStateProjection.FromLegacy(true, "部分测点异常"));
        Assert.Equal(DeviceState.Disconnected, DeviceStateProjection.FromLegacy(false, "timeout", DeviceErrorCause.Communication));
        Assert.Equal(DeviceState.Disconnected, DeviceStateProjection.FromLegacy(false, null));
        Assert.Equal(DeviceState.Faulted, DeviceStateProjection.FromLegacy(false, "timeout"));
        Assert.Equal(DeviceState.Disabled, DeviceStateProjection.FromLegacy(false, null, enabled: false));
        Assert.Equal(DeviceState.Disabled, DeviceStateProjection.FromLegacy(true, null, tagCount: 0));
    }

    [Fact]
    public void DiagnosticsWalksConnectingRecoveringConnected()
    {
        var changes = new List<DeviceStateChange>();
        var diagnostics = NewDiagnostics(changes.Add);
        Assert.Equal(DeviceState.Created, diagnostics.CurrentState);

        diagnostics.Connecting();
        Assert.Equal(DeviceState.Connecting, diagnostics.CurrentState);

        diagnostics.Connected();
        Assert.Equal(DeviceState.Recovering, diagnostics.CurrentState);
        Assert.Equal("connect_succeeded", diagnostics.LastStateChange!.Trigger);

        diagnostics.Point(new TagValue(11, 21.5, TagQuality.Good, 1000), 21.5);
        diagnostics.Polled(4.2, null);
        Assert.Equal(DeviceState.Connected, diagnostics.CurrentState);

        var snapshot = diagnostics.Snapshot(0, false);
        Assert.Equal(DeviceState.Connected, snapshot.DeviceState);
        Assert.Equal("poll_ok", diagnostics.LastStateChange!.Trigger);
        Assert.Equal("采集成功，全部测点质量正常", snapshot.StateReason);
        Assert.NotNull(snapshot.StateChangedTs);
        Assert.Equal("system", snapshot.Operator);
        Assert.Equal(
            new[] { DeviceState.Connecting, DeviceState.Recovering, DeviceState.Connected },
            changes.Select(x => x.CurrentState).ToArray());
        Assert.All(changes, x => Assert.False(string.IsNullOrWhiteSpace(x.Reason)));
    }

    [Fact]
    public void DiagnosticsRepeatedConnectFailuresDoNotEmitDuplicateChanges()
    {
        var changes = new List<DeviceStateChange>();
        var diagnostics = NewDiagnostics(changes.Add);

        diagnostics.Connecting();
        diagnostics.ConnectionFailed("连接超时", CollectorErrorKind.Timeout, 1000);
        diagnostics.ConnectionFailed("连接超时", CollectorErrorKind.Timeout, 2000);
        diagnostics.ConnectionFailed("连接超时", CollectorErrorKind.Timeout, 4000);

        Assert.Equal(DeviceState.Disconnected, diagnostics.CurrentState);
        Assert.Equal(
            new[] { DeviceState.Connecting, DeviceState.Disconnected },
            changes.Select(x => x.CurrentState).ToArray());
        var failed = changes[^1];
        Assert.Equal("connect_failed", failed.Trigger);
        Assert.Equal("连接超时", failed.Error);
        Assert.Equal("自动重连（1000 ms 后）", failed.RecoveryAction);
        Assert.Equal(DeviceState.Connecting, failed.PreviousState);
        Assert.Equal(DeviceState.Disconnected, failed.CurrentState);
        Assert.Equal(3, diagnostics.Snapshot(0, false).Metrics.ConnectFailures);
    }

    [Fact]
    public void DiagnosticsPollDegradedAndFailureCarryReasons()
    {
        var changes = new List<DeviceStateChange>();
        var diagnostics = NewDiagnostics(changes.Add);
        diagnostics.Connecting();
        diagnostics.Connected();
        diagnostics.Polled(3, null);

        // 没有任何好测点 → 降级。
        Assert.Equal(DeviceState.Degraded, diagnostics.CurrentState);
        var degraded = diagnostics.LastStateChange!;
        Assert.Equal("poll_degraded", degraded.Trigger);
        Assert.Contains("质量异常", degraded.Reason);

        diagnostics.PollFailed(5, "读超时", CollectorErrorKind.Timeout, 500);
        Assert.Equal(DeviceState.Disconnected, diagnostics.CurrentState);
        Assert.Equal("poll_failed", diagnostics.LastStateChange!.Trigger);
        Assert.Equal("读超时", diagnostics.LastStateChange.Error);
        Assert.Equal("自动重连（500 ms 后）", diagnostics.LastStateChange.RecoveryAction);

        // 退避后重新连接：Connecting → Recovering → 成功读取确认恢复。
        diagnostics.Connecting();
        diagnostics.Connected();
        diagnostics.Point(new TagValue(11, 21.5, TagQuality.Good, 2000), 21.5);
        diagnostics.Polled(3, null);
        Assert.Equal(DeviceState.Connected, diagnostics.CurrentState);
    }

    [Fact]
    public void DiagnosticsManualReconnectRecordsOperator()
    {
        var changes = new List<DeviceStateChange>();
        var diagnostics = NewDiagnostics(changes.Add);
        diagnostics.Connecting();
        diagnostics.Connected();
        diagnostics.Point(new TagValue(11, 21.5, TagQuality.Good, 1000), 21.5);
        diagnostics.Polled(3, null);

        diagnostics.Reconnecting();
        var change = diagnostics.LastStateChange!;
        Assert.Equal(DeviceState.Recovering, change.CurrentState);
        Assert.Equal("manual_reconnect", change.Trigger);
        Assert.Equal("operator", change.Operator);
        Assert.Equal("重新建立连接并等待首次采集确认", change.RecoveryAction);
    }

    [Fact]
    public void DiagnosticsStorageFaultAndRecoveryUseUnifiedStates()
    {
        var changes = new List<DeviceStateChange>();
        var diagnostics = NewDiagnostics(changes.Add);
        diagnostics.Connecting();
        diagnostics.Point(new TagValue(11, 21.5, TagQuality.Good, 1000), 21.5);
        diagnostics.Polled(3, null);

        diagnostics.StorageFaulted("磁盘已满");
        Assert.Equal(DeviceState.Faulted, diagnostics.CurrentState);
        Assert.Equal("storage_fault", diagnostics.LastStateChange!.Trigger);
        Assert.Equal("磁盘已满", diagnostics.LastStateChange.Error);
        Assert.NotNull(diagnostics.LastStateChange.RecoveryAction);

        diagnostics.StorageRecovered();
        Assert.Equal(DeviceState.Recovering, diagnostics.CurrentState);
        Assert.Equal("storage_recovered", diagnostics.LastStateChange!.Trigger);
        Assert.Equal("等待下一次采集确认", diagnostics.LastStateChange.RecoveryAction);
    }

    [Fact]
    public void DiagnosticsStoppedAndDisabledDevicesMapToDisabledOrFaulted()
    {
        var clean = NewDiagnostics();
        clean.Connecting();
        clean.Stopped();
        Assert.Equal(DeviceState.Disabled, clean.CurrentState);
        Assert.Equal("worker_stopped", clean.LastStateChange!.Trigger);

        var crashed = NewDiagnostics();
        crashed.Connecting();
        crashed.Stopped("驱动异常");
        Assert.Equal(DeviceState.Faulted, crashed.CurrentState);
        Assert.Equal("worker_stopped", crashed.LastStateChange!.Trigger);
        Assert.Equal("驱动异常", crashed.LastStateChange.Error);

        Assert.Equal(DeviceState.Disabled, NewDiagnostics(enabled: false).CurrentState);
        Assert.Equal(DeviceState.Disabled, NewDiagnostics(withTag: false).CurrentState);
    }
}
