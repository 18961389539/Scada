using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

// 网关身份与会话授权：令牌精确匹配、mTLS 实时吊销复核和双阶段密钥轮换转正。
public sealed partial class GatewayCenterService
{
    private async Task<AcquisitionGateway> AuthorizedAsync(ConfigDbContext db, GatewayCaller caller, CancellationToken ct)
    {
        var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == caller.Id, ct);
        if (gateway is null || !gateway.Enabled) throw new GatewayRequestException(401, "网关身份已失效", "identity_revoked");
        // mTLS 身份在业务入口复核最新信任库：认证通过后若证书已被吊销，立即拒绝，不等会话过期。
        if (caller.KeyStamp.StartsWith("cert:", StringComparison.Ordinal))
        {
            if (_mtlsTrust?.IsAuthorizedStamp(gateway.Id, caller.KeyStamp) != true)
                throw new GatewayRequestException(401, "网关客户端证书已吊销或未绑定", "identity_revoked");
            return gateway;
        }
        if (gateway.TokenHash == caller.KeyStamp) return gateway;
        // 双阶段轮换第二阶段：目标机首次用宽限期内的新密钥通过认证，才把新密钥转正、作废旧密钥，并结束旧会话。
        if (!KeyRotationPending(gateway, Now) || gateway.PendingTokenHash != caller.KeyStamp)
            throw new GatewayRequestException(401, "网关身份已失效", "identity_revoked");
        gateway.TokenHash = gateway.PendingTokenHash!;
        gateway.PendingTokenHash = null; gateway.PendingTokenExpiresTs = 0;
        gateway.KeyRotationCompletedTs = Now; gateway.KeyRotationCompletedBy = "目标机新密钥首次认证";
        gateway.SessionId = null; gateway.InstanceId = null; gateway.ActiveStreamId = null; gateway.LeaseUntilTs = 0; gateway.AppliedRevision = null;
        AuditChange(db, 0, "gateway", $"完成网关密钥轮换（第二阶段）：#{gateway.Id} {gateway.Name} 新密钥首次通过认证，旧密钥作废");
        await db.SaveChangesAsync(ct);
        Remember(gateway); ForgetSessionState(gateway.Id);
        return gateway;
    }
    private async Task<AcquisitionGateway> SessionAsync(ConfigDbContext db, GatewayCaller caller, Guid sessionId, CancellationToken ct)
    {
        var gateway = await AuthorizedAsync(db, caller, ct);
        if (sessionId == Guid.Empty || gateway.SessionId != sessionId || gateway.LeaseUntilTs <= Now) throw new GatewayRequestException(409, "网关会话已失效，请重新握手", "session_expired"); return gateway;
    }
}
