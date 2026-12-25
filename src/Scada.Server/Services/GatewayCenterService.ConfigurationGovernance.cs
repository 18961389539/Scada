using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Data.Auditing;

namespace Scada.Server.Services;

// 网关配置修订的生成/下发/应用审计与目录聚合辅助，独立于会话和目录主体以控制单文件职责。
public sealed partial class GatewayCenterService
{
    private readonly ConcurrentDictionary<(int GatewayId, Guid SessionId, string Revision), byte> _deliveredRevisions = new();

    private async Task<Dictionary<int, GatewayReleaseOperationInfo>> LoadActiveReleasesAsync(CancellationToken ct)
    {
        if (_releases is null) return [];
        return (await _releases.ListOperationsAsync(null, ct))
            .Where(x => !GatewayReleaseOperationStates.IsTerminal(x.State))
            .GroupBy(x => x.GatewayId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedTs).First());
    }

    private void RecordConfigurationGenerationAudit(ConfigDbContext db, int gatewayId, GatewayConfiguration configuration, string revision)
    {
        AuditOutbox.Enqueue(db, new OperationLog
        {
            UserName = "system", Ts = Now, Action = $"生成网关 #{gatewayId} 配置修订 {revision[..12]}",
            Result = "成功", TargetType = "GatewayConfiguration", TargetId = gatewayId.ToString(),
            NewValue = revision,
            Details = JsonSerializer.Serialize(new
            {
                gatewayId, revision,
                deviceCount = configuration.Devices.Count,
                enabledDeviceCount = configuration.Devices.Count(x => x.Device.Enabled),
                tagCount = configuration.Tags.Count
            }, GatewayProtocol.Json)
        });
    }

    private async Task RecordConfigurationDeliveryAuditAsync(RuntimeDbContext runtime, int gatewayId, Guid sessionId,
        GatewayConfiguration configuration, CancellationToken ct)
    {
        if (_deliveredRevisions.Count > 4096) _deliveredRevisions.Clear();
        if (!_deliveredRevisions.TryAdd((gatewayId, sessionId, configuration.Revision), 0)) return;
        runtime.OperationLogs.Add(new OperationLog
        {
            UserName = "system", Ts = Now, Action = $"下发网关 #{gatewayId} 配置修订 {configuration.Revision[..12]}",
            Result = "成功", TargetType = "GatewayConfiguration", TargetId = gatewayId.ToString(),
            NewValue = configuration.Revision,
            Details = JsonSerializer.Serialize(new
            {
                gatewayId, sessionId, configuration.Revision,
                deviceCount = configuration.Devices.Count,
                enabledDeviceCount = configuration.Devices.Count(x => x.Device.Enabled),
                tagCount = configuration.Tags.Count
            }, GatewayProtocol.Json)
        });
        await runtime.SaveChangesAsync(ct);
    }

    private void RecordConfigurationAppliedAudit(RuntimeDbContext runtime, AcquisitionGateway gateway, string revision)
    {
        runtime.OperationLogs.Add(new OperationLog
        {
            UserName = "system", Ts = Now, Action = $"网关 #{gateway.Id} 应用配置修订 {revision[..12]}",
            Result = "成功", TargetType = "GatewayConfiguration", TargetId = gateway.Id.ToString(),
            NewValue = revision,
            Details = JsonSerializer.Serialize(new { gatewayId = gateway.Id, revision, agentVersion = gateway.AgentVersion }, GatewayProtocol.Json)
        });
    }
}
