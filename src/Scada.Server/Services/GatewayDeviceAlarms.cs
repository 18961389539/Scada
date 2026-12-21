using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Services;

public sealed partial class GatewayCenterService
{
    private readonly ConcurrentDictionary<int, GatewayDeviceHealth> _deviceHealth = new();
    private static long SampleFreshness(Device device) => Math.Max(3000L, Math.Max(device.PollIntervalMs * 3L, device.PollIntervalMs + (long)device.TimeoutMs));
    private static bool Fresh(long ts, long now, long age) => ts > 0 && ts <= now + 1000 && now - ts <= age;
    private bool CurrentObservation(GatewayDeviceHealth state, AcquisitionGateway gateway, string revision) =>
        state.GatewayId == gateway.Id && state.SessionId == gateway.SessionId && state.ObservedRevision == revision
        && Fresh(state.ReceivedTs, Now, _settings.LeaseSeconds * 1000L) && state.ObservedTs <= Now + 1000;
    private bool Healthy(GatewayDeviceHealth state, Device device) => state.Online
        && Fresh(state.LastPollTs, Now, Math.Max(SampleFreshness(device), _settings.LeaseSeconds * 1000L));

    private async Task<GatewayDeviceHealth> HealthAsync(RuntimeDbContext runtime, Device device, int gatewayId, string revision, CancellationToken ct)
    {
        var state = await runtime.GatewayDeviceHealth.FindAsync([device.Id], ct);
        if (state is null) { state = new() { DeviceId = device.Id }; runtime.GatewayDeviceHealth.Add(state); }
        if (state.GatewayId != gatewayId)
        {
            // 改挂到新活动网关：丢掉旧路径的观察，但不按未知故障清成离线。
            // 对账在新路径确认配置前会抑制官方「设备离线」，宽限从配置就绪后重新起算。
            state.GatewayId = gatewayId; state.SessionId = null; state.ObservedRevision = null;
            state.ReceivedTs = state.ObservedTs = state.LastPollTs = 0;
            state.Error = null; state.ExpectedRevision = ""; state.OfflineSinceTs = null; state.MonitoringSinceTs = Now;
        }
        if (state.ExpectedRevision != revision)
        { state.ExpectedRevision = revision; state.MonitoringSinceTs = Now; state.OfflineSinceTs = null; }
        return state;
    }
    private async Task<GatewayDeviceHealth> ObserveAsync(RuntimeDbContext runtime, Device device, AcquisitionGateway gateway, string revision,
        long observedTs, bool online, long lastPollTs, string? error, CancellationToken ct)
    {
        var state = await HealthAsync(runtime, device, gateway.Id, revision, ct);
        if (observedTs > Now + 1000) return state; // A future source clock cannot recover or poison subsequent valid evidence.
        if (state.SessionId == gateway.SessionId && state.ObservedRevision == revision
            && (observedTs < state.ObservedTs || observedTs == state.ObservedTs && !state.Online && online)) return state;
        state.SessionId = gateway.SessionId; state.ObservedRevision = revision; state.ObservedTs = observedTs;
        state.ReceivedTs = Now; state.LastPollTs = lastPollTs; state.Online = online;
        state.Error = error is null ? null : error[..Math.Min(1000, error.Length)]; return state;
    }
    private void RememberHealth(IEnumerable<GatewayDeviceHealth> states)
    { foreach (var state in states) _deviceHealth[state.DeviceId] = state.Clone(); }

    // Evaluate persisted evidence, never infer recovery from a process restart or an expired alarm ID.
    public async Task<int> ReconcileDeviceAlarmsAsync(CancellationToken ct)
    {
        var notifications = new List<(AlarmEvent Alarm, string Action)>();
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct);
            await using var runtime = await OpenRuntimeAsync(ct);

            // 稳态快路径：没有网关设备、没有设备级报警、也没有历史健康行时，这条 1 秒一次的巡检
            // 不该开写事务。之前无条件先开两个库的写事务，空站点上等于每秒锁一次两个库，
            // 与请求写入（例如登录）抢 SQLite 的写锁，表现为偶发几十秒等待。
            var devices = await db.Devices.AsNoTracking().Include(x => x.AcquisitionPaths).ToDictionaryAsync(x => x.Id, ct);
            int? ActiveGatewayId(Device device) => _paths.Resolve(device).GatewayId;
            var remoteIds = devices.Values.Where(x => ActiveGatewayId(x) != null).Select(x => x.Id).ToArray();
            var hasLocalOff = !_localCollectionEnabled && devices.Values.Any(x => x.Enabled && ActiveGatewayId(x) is null);
            var active = await runtime.AlarmEvents.Where(x => x.DeviceId != null && x.RuleId == null && x.TagId == null && x.EndTs == null
                && (x.GatewayId != null || remoteIds.Contains(x.DeviceId.Value) || hasLocalOff || x.Message.Contains(LocalCollection.ActiveLocalOfflineReason))).ToListAsync(ct);
            var hasHealth = await runtime.GatewayDeviceHealth.AnyAsync(ct);
            if (remoteIds.Length == 0 && active.Count == 0 && !hasHealth && !hasLocalOff) return 0;

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var counts = await db.Tags.Where(x => x.DeviceId != null).GroupBy(x => x.DeviceId!.Value).Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
            var states = await runtime.GatewayDeviceHealth.ToListAsync(ct);
            var stateIds = states.Select(x => x.DeviceId).ToHashSet();
            void Close(AlarmEvent alarm, string reason, bool recovered)
            { alarm.EndTs = Math.Max(Now, alarm.StartTs); alarm.EndReason = reason; notifications.Add((alarm, recovered ? "recover" : "close")); }
            foreach (var alarm in active)
            {
                devices.TryGetValue(alarm.DeviceId!.Value, out var device);
                if (device is null) Close(alarm, "设备已删除", false);
                else if (ActiveGatewayId(device) != alarm.GatewayId) Close(alarm, "采集位置已变更", false);
                else if (!device.Enabled) Close(alarm, "设备采集已停用", false);
                else if (counts.GetValueOrDefault(device.Id) == 0) Close(alarm, "设备已无采集测点", false);
                else if (alarm.GatewayId is null && _localCollectionEnabled && alarm.Message.Contains(LocalCollection.ActiveLocalOfflineReason))
                    Close(alarm, "本机采集已恢复", true);
            }
            var activeByDevice = active.Where(x => x.EndTs is null).ToDictionary(x => x.DeviceId!.Value);
            var gateways = await db.Gateways.ToDictionaryAsync(x => x.Id, ct);
            foreach (var group in devices.Values.Where(x => x.Enabled && ActiveGatewayId(x) != null && counts.GetValueOrDefault(x.Id) > 0).GroupBy(x => ActiveGatewayId(x)!.Value))
            {
                var revision = (await BuildConfigurationAsync(db, group.Key, ct, recordRevision: false)).Revision;
                var gateway = gateways[group.Key]; Remember(gateway);
                foreach (var device in group)
                {
                    var state = await HealthAsync(runtime, device, gateway.Id, revision, ct);
                    if (stateIds.Add(state.DeviceId)) states.Add(state);
                    activeByDevice.TryGetValue(device.Id, out var alarm);
                    var connected = gateway.Enabled && gateway.SessionId != null && gateway.LeaseUntilTs > Now;
                    var ready = connected && gateway.AppliedRevision == revision;
                    var observed = ready && CurrentObservation(state, gateway, revision);
                    if (observed && Healthy(state, device))
                    { state.OfflineSinceTs = null; if (alarm is not null) Close(alarm, "当前网关已确认设备通信恢复", true); continue; }
                    // Explicit current failure is evidence immediately. Unknown startup/configuration state gets a grace interval.
                    var knownFailure = observed && !state.Online;
                    // 网关队列满/磁盘等存储暂停不是 PLC 通信离线：暂停区间由网关容量报告独立展示，不生成设备离线报警。
                    if (knownFailure && DeviceErrorClassifier.Classify(state.Error) is (DeviceErrorCause.Storage or DeviceErrorCause.GatewayQueueFull))
                    { state.OfflineSinceTs = null; continue; }
                    if (!knownFailure && Now - state.MonitoringSinceTs < _settings.DeviceStateGraceMs)
                    { state.OfflineSinceTs = null; continue; }
                    var since = knownFailure ? Math.Min(Now, Math.Max(state.MonitoringSinceTs, state.ObservedTs))
                        : !connected && gateway.LeaseUntilTs > 0 ? Math.Min(Now, Math.Max(state.MonitoringSinceTs, gateway.LeaseUntilTs)) : Now;
                    state.OfflineSinceTs ??= since;
                    if (alarm is not null || Now - state.OfflineSinceTs < _settings.DeviceOfflineDelayMs) continue;
                    string reason;
                    if (!connected)
                    {
                        reason = !gateway.Enabled ? "网关已停用，请启用网关后等待重新连接"
                            : gateway.SessionId is null ? "网关尚未建立会话，请检查网关进程与网络"
                            : "网关租约已过期，请检查网关进程与网络";
                    }
                    else if (!ready) reason = "网关尚未确认最新采集配置，请重新下发网关配置";
                    else if (knownFailure) reason = "网关报告设备通信中断，请检查现场设备与链路";
                    else reason = $"未在 {Math.Max(1, _settings.DeviceStateGraceMs / 1000)} 秒内收到网关上报的设备状态";
                    alarm = new() { DeviceId = device.Id, GatewayId = gateway.Id, Level = AlarmLevel.Warning, StartTs = state.OfflineSinceTs.Value,
                        Category = AlarmCategory.Diagnostic, Consequence = AlarmConsequence.Minor,
                        Message = $"设备离线：{device.Name}（网关：{gateway.Name}）：{reason}",
                        MessageEn = Scada.Engine.Alarms.AlarmMessageBuilder.DeviceOfflineEn(device, reason) };
                    runtime.AlarmEvents.Add(alarm); notifications.Add((alarm, "raise"));
                }
            }
            if (!_localCollectionEnabled)
            {
                foreach (var device in devices.Values.Where(x => x.Enabled && ActiveGatewayId(x) is null && counts.GetValueOrDefault(x.Id) > 0))
                {
                    if (activeByDevice.ContainsKey(device.Id)) continue;
                    var alarm = new AlarmEvent
                    {
                        DeviceId = device.Id, GatewayId = null, Level = AlarmLevel.Warning, StartTs = Now,
                        Category = AlarmCategory.Diagnostic, Consequence = AlarmConsequence.Minor,
                        Message = Scada.Engine.Alarms.AlarmMessageBuilder.DeviceOffline(device, LocalCollection.ActiveLocalOfflineReason),
                        MessageEn = Scada.Engine.Alarms.AlarmMessageBuilder.DeviceOfflineEn(device, LocalCollection.ActiveLocalOfflineReason)
                    };
                    runtime.AlarmEvents.Add(alarm);
                    notifications.Add((alarm, "raise"));
                    activeByDevice[device.Id] = alarm;
                }
            }
            var removed = states.Where(x => !devices.TryGetValue(x.DeviceId, out var device) || !device.Enabled || ActiveGatewayId(device) != x.GatewayId || counts.GetValueOrDefault(x.DeviceId) == 0).ToArray();
            runtime.GatewayDeviceHealth.RemoveRange(removed);
            await Scada.Engine.Alarms.AlarmEventOutboxWriter.AddRangeAsync(runtime, notifications, Now, ct);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            if (_occupancy is not null)
            {
                foreach (var (alarm, action) in notifications)
                {
                    if (action == "raise") _occupancy.Add(alarm.DeviceId, alarm.Simulated);
                    else _occupancy.Remove(alarm.DeviceId, alarm.Simulated);
                }
            }
            RememberHealth(states.Except(removed)); foreach (var state in removed) _deviceHealth.TryRemove(state.DeviceId, out _);
        }
        finally { _mutations.Release(); }
        foreach (var (alarm, action) in notifications)
            try { if (_alarmNotifier is not null) await _alarmNotifier.PublishAlarmAsync(alarm, action, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "网关设备报警已保存，实时推送失败"); }
        return notifications.Count;
    }
    private async Task MonitorDeviceAlarmsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await ReconcileDeviceAlarmsAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "网关设备报警核对失败，保留现有状态后重试"); }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }
}
