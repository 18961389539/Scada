using Microsoft.EntityFrameworkCore;
using Scada.Data;
using Scada.Data.Auditing;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

// 双阶段密钥轮换的管理侧撤销入口（第一阶段登记与第二阶段转正在会话/认证路径中完成）。
public sealed partial class GatewayCenterService
{
    // 取消进行中的第一阶段轮换：丢弃待生效的新密钥，原密钥继续有效，不改变任何已建立的会话。
    public async Task CancelKeyRotationAsync(int id, int userId, string userName, CancellationToken ct, string? expectedRevision = null)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
            var gateway = await db.Gateways.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new GatewayRequestException(404, "网关不存在");
            if (expectedRevision is not null && expectedRevision != AdminRevision(gateway)) throw new GatewayRequestException(409, "网关管理状态已变化，请刷新并重新核对", "gateway_changed");
            if (gateway.PendingTokenHash is null) throw new GatewayRequestException(409, "此网关没有进行中的密钥轮换", "key_rotation_absent");
            gateway.PendingTokenHash = null; gateway.PendingTokenExpiresTs = 0; gateway.KeyRotationStartedTs = 0; gateway.KeyRotationStartedBy = null;
            gateway.KeyRotationCompletedTs = null; gateway.KeyRotationCompletedBy = null;
            AuditChange(db, userId, userName, $"取消网关密钥轮换：#{id} {gateway.Name}，原密钥继续有效");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); Remember(gateway);
        }
        finally { _mutations.Release(); }
    }
}