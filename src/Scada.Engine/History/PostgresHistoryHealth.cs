using Scada.Core.Interfaces;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史备份过期/校验失败告警进入统一健康聚合；状态来自内存快照，不做磁盘 IO。
/// 非 PostgreSQL 后端时恒返回空集合。
/// </summary>
public sealed class PostgresHistoryHealth(IHistoryBackend history) : IHealthContributor
{
    public IEnumerable<SystemWarning> HealthWarnings()
    {
        if (history is not PostgresHistoryBackend postgres) return [];
        return postgres.Backups.Warnings(DateTimeOffset.UtcNow);
    }
}
