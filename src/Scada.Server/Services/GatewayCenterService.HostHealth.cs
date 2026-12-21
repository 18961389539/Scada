using System.Collections.Concurrent;
using Scada.Core.Entities;
using Scada.Core.Models;

namespace Scada.Server.Services;

// 网关宿主五态：优先采用网关心跳自报的五维判定（进程活着/配置可用/采集有效/上传畅通/允许下发）；
// 旧版网关没有上报，或上报不属于当前会话时，按中心已知的会话、配置确认与错误信息保守推算，保证五项始终分开显示。
public sealed partial class GatewayCenterService
{
    private readonly ConcurrentDictionary<int, (Guid SessionId, GatewayHostHealth Health)> _reportedHealth = new();

    private void RememberHostHealth(int gatewayId, Guid sessionId, GatewayHostHealth health) => _reportedHealth[gatewayId] = (sessionId, health);
    private void ForgetHostHealth(int gatewayId) => _reportedHealth.TryRemove(gatewayId, out _);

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
}