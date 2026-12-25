using System.Collections.Concurrent;
using Scada.Core.Entities;
using Scada.Core.Models;

namespace Scada.Server.Services;

// 网关宿主五态：优先采用网关心跳自报的五维判定（进程活着/配置可用/采集有效/上传畅通/允许下发）；
// 旧版网关没有上报，或上报不属于当前会话时，按中心已知的会话、配置确认与错误信息保守推算，保证五项始终分开显示。
public sealed partial class GatewayCenterService
{
    private readonly ConcurrentDictionary<int, (Guid SessionId, GatewayHostHealth Health)> _reportedHealth = new();
    private readonly ConcurrentDictionary<int, (Guid SessionId, GatewayLifecycleStatus Lifecycle)> _reportedLifecycle = new();

    private void RememberHostHealth(int gatewayId, Guid sessionId, GatewayHostHealth health) => _reportedHealth[gatewayId] = (sessionId, health);
    private void ForgetHostHealth(int gatewayId) => _reportedHealth.TryRemove(gatewayId, out _);
    private void RememberLifecycle(int gatewayId, Guid sessionId, GatewayLifecycleStatus lifecycle) => _reportedLifecycle[gatewayId] = (sessionId, lifecycle);
    private void ForgetLifecycle(int gatewayId) => _reportedLifecycle.TryRemove(gatewayId, out _);
    private void ForgetSessionState(int gatewayId)
    {
        ForgetHostHealth(gatewayId);
        ForgetLifecycle(gatewayId);
        _certificateReports?.Forget(gatewayId);
    }

    private GatewayHostHealth HostHealthFor(AcquisitionGateway gateway, bool connected, string currentRevision, long now)
    {
        if (connected && gateway.SessionId is Guid sessionId && gateway.LastSeenTs > 0
            && now - gateway.LastSeenTs <= _settings.LeaseSeconds * 1000L
            && _reportedHealth.TryGetValue(gateway.Id, out var reported) && reported.SessionId == sessionId)
            return reported.Health;

        var configOk = connected && gateway.AppliedRevision == currentRevision;
        var clean = string.IsNullOrEmpty(gateway.LastError);
        return new GatewayHostHealth(
            new(connected, connected ? null : "进程未连接中心或会话租约已过期"),
            new(configOk, configOk ? null : connected ? "等待网关确认当前配置" : "进程未连接，配置状态无法确认"),
            new(configOk && clean, configOk && clean ? null : !configOk ? "配置未确认，采集状态不可信" : "网关上报错误，采集可能已暂停"),
            new(connected && clean, connected && clean ? null : !connected ? "中心连接暂时不可用，待传数据保留" : "网关上报错误，上传可能受阻"),
            new(configOk && clean, configOk && clean ? null : !configOk ? "配置未确认，不允许下发" : "网关上报错误，不允许下发"),
            now);
    }

    // 首选当前会话的网关自报九态；旧版网关或断连后按中心已确认的配置、五态与缓存报告保守推算。
    private GatewayLifecycleStatus LifecycleFor(AcquisitionGateway gateway, bool connected, string currentRevision,
        GatewayHostHealth health, GatewayStorageReport? storage, long now)
    {
        if (connected && gateway.SessionId is Guid sessionId && gateway.LastSeenTs > 0
            && now - gateway.LastSeenTs <= _settings.LeaseSeconds * 1000L
            && _reportedLifecycle.TryGetValue(gateway.Id, out var reported) && reported.SessionId == sessionId
            && GatewayLifecycleStatus.IsWellFormed(reported.Lifecycle))
            return reported.Lifecycle;

        var certificate = _certificateReports?.Get(gateway.Id, now, _settings.LeaseSeconds * 1000L);
        var backfill = storage?.Backfill;
        var input = new GatewayLifecycleInput(
            HasConfirmedConfiguration: gateway.AppliedRevision is not null,
            Blocked: !gateway.Enabled,
            VersionIncompatible: gateway.LastError?.Contains("版本不兼容", StringComparison.Ordinal) == true,
            UpgradePending: false,
            UpgradeActive: false,
            RollbackActive: false,
            Connected: connected,
            ConfigurationApplying: false,
            AcquisitionValid: health.AcquisitionValid.Ok,
            UploadSmooth: health.UploadSmooth.Ok,
            CommandDispatchAllowed: health.CommandDispatchAllowed.Ok,
            StoragePaused: storage?.ActivePause is not null,
            StorageWarning: storage?.Level is GatewayCapacityLevels.Warning or GatewayCapacityLevels.Full,
            CertificateExpiring: certificate?.ExpiringSoon == true,
            CertificateExpired: certificate?.Expired == true,
            BackfillActive: backfill?.State == GatewayRecoveryStates.Recovering,
            PendingBatches: Math.Max(0, gateway.PendingBatches),
            HasFaultedWorker: !health.AcquisitionValid.Ok && health.ConfigurationUsable.Ok);
        var reason = !gateway.Enabled ? "网关已停用" : gateway.LastError ?? (connected ? null : "中心连接暂时不可用，待传数据保留");
        return GatewayLifecycleStateMachine.Build(input, now, reason, currentVersion: gateway.AgentVersion,
            detailedState: connected ? "CenterObserved" : gateway.AppliedRevision is null ? "Connecting" : "OfflineCollecting");
    }

    // 管理员排队升级/回退后，即使网关尚未领取或当前处于离线，管理面也明确显示 UpgradePending / Upgrading / Rollback。
    private GatewayLifecycleStatus ApplyReleaseLifecycle(GatewayLifecycleStatus lifecycle, GatewayReleaseOperationInfo? operation)
    {
        if (operation is null) return lifecycle;
        var state = operation.State switch
        {
            GatewayReleaseOperationStates.Pending or GatewayReleaseOperationStates.Offered => GatewayLifecycleStates.UpgradePending,
            GatewayReleaseOperationStates.Downloading or GatewayReleaseOperationStates.Applying => GatewayLifecycleStates.Upgrading,
            GatewayReleaseOperationStates.RollingBack => GatewayLifecycleStates.Rollback,
            _ => lifecycle.State
        };
        if (state == lifecycle.State) return lifecycle;
        return lifecycle with
        {
            State = state,
            Reason = state switch
            {
                GatewayLifecycleStates.UpgradePending => $"已排队升级到 {operation.TargetVersion}，等待网关领取",
                GatewayLifecycleStates.Upgrading => $"网关正在执行 {operation.Kind} → {operation.TargetVersion}",
                GatewayLifecycleStates.Rollback => "网关正在回退到上一版本",
                _ => lifecycle.Reason
            },
            TargetVersion = operation.TargetVersion,
            PreviousVersion = operation.FromVersion,
            OperationId = operation.Id.ToString("D"),
            UpdatedTs = Now
        };
    }
}
