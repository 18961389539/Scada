using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Scada.Data;
using Scada.Server.Hubs;

namespace Scada.Server.Auth;

/// <summary>
/// SignalR 管理消息：授权模型版本变化时主动通知在线客户端重新拉取权限/重连，
/// 与数据库通知表并行工作（客户端即使错过消息，也会在跨节点版本监听周期内收敛）。
/// </summary>
public sealed class SignalRAuthorizationChangePublisher(
    IHubContext<RealtimeHub> hub,
    ILogger<SignalRAuthorizationChangePublisher> logger) : IAuthorizationChangePublisher
{
    public async Task PublishAsync(AuthorizationVersionSnapshot version, string reason, CancellationToken cancellationToken = default)
    {
        await hub.Clients.All.SendAsync(
            "accessModelChanged",
            new { version = version.Version, changedAt = version.ChangedAt, changedBy = version.ChangedBy, reason },
            cancellationToken);
        logger.LogInformation("已通过 SignalR 广播授权模型变更 Version={Version} Reason={Reason}", version.Version, reason);
    }
}
