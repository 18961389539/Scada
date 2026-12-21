using Scada.Core.Models;
using Scada.Data.Auditing;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Server.Health;

/// <summary>
/// 审计发件箱投递健康：配置写入与审计同事务落库后，靠投递器搬到运行库。
/// 如果运行库长时间不可写（例如被报警写入锁死、磁盘满），审计会静默积压在发件箱，
/// 审计页只缺记录、不报错。这里把连续失败暴露成系统告警，让运维在看板上就能发现。
///
/// 只读投递器维护的内存快照，不在 /health 热路径做任何 IO；单次失败多为瞬时锁竞争，
/// 连续两轮（后台 15 秒一轮）仍失败才提示，避免抖动刷告警。
/// </summary>
public sealed class AuditOutboxHealth(AuditOutboxHealthState state) : IHealthContributor
{
    public const int WarnAfterConsecutiveFailures = 2;
    public const string FailedWarningCode = "audit_outbox_failed";
    public const string DeadLetterWarningCode = "audit_outbox_dead_letters";

    public IEnumerable<SystemWarning> HealthWarnings()
    {
        var snapshot = state.Snapshot();
        var warnings = new List<SystemWarning>();
        if (snapshot.ConsecutiveFailures >= WarnAfterConsecutiveFailures)
        {
            // 带上「上次成功距今多久」：运维据此判断审计页缺了多长时间的记录，而不是只知道“投不出去”。
            var age = snapshot.LastSuccessTs > 0
                ? $"上次成功投递在 {Math.Max(1, (ScadaTime.NowMs() - snapshot.LastSuccessTs) / 60_000)} 分钟前"
                : "本次启动以来尚未成功投递过";
            // 最老积压时间比连续失败次数更能说明现场影响：积压越久，审计页缺的记录越多。
            var backlog = snapshot.PendingCount > 0 && snapshot.OldestPendingTs > 0
                ? $"；发件箱积压 {snapshot.PendingCount} 条，最老一条写入于 {Math.Max(1, (ScadaTime.NowMs() - snapshot.OldestPendingTs) / 60_000)} 分钟前"
                : "";
            warnings.Add(new SystemWarning(FailedWarningCode,
                $"审计投递连续失败 {snapshot.ConsecutiveFailures} 次（最近：{snapshot.LastError ?? "未知错误"}），{age}{backlog}；" +
                "配置变更的审计暂时积压在发件箱，审计页会缺少最近的记录。"));
        }
        // 损坏记录已被移出正常投递队列，投递本身可能一直“成功”，但仍有一条审计永远没进操作日志。
        // 只要隔离区里还有未处理的记录就必须持续告警，直到管理员修复重放并清除。
        if (snapshot.DeadLetterCount > 0)
        {
            var isolatedAge = snapshot.OldestDeadLetterTs > 0
                ? $"，最早一条隔离于 {Math.Max(1, (ScadaTime.NowMs() - snapshot.OldestDeadLetterTs) / 60_000)} 分钟前"
                : "";
            warnings.Add(new SystemWarning(DeadLetterWarningCode,
                $"审计发件箱有 {snapshot.DeadLetterCount} 条损坏记录已移入隔离区{isolatedAge}；" +
                "这些操作的审计没有进入操作日志，原始载荷仍保留在隔离区，需要管理员修复后重放。"));
        }
        return warnings;
    }
}
