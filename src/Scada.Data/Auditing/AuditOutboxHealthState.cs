namespace Scada.Data.Auditing;

/// <summary>
/// 发件箱投递状态的只读快照，供健康检查与运维页面读取。
/// <para><see cref="OldestPendingTs"/> 是最老一条仍留在发件箱里的审计写入时间（毫秒），
/// 无积压时为 0；<see cref="PendingCount"/> 是当前积压条数。</para>
/// <para><see cref="DeadLetterCount"/> 是隔离区里尚未处理（未修复重放）的损坏审计条数，
/// <see cref="OldestDeadLetterTs"/> 是其中最早一条的隔离时间（毫秒），没有损坏记录时为 0。</para>
/// </summary>
public sealed record AuditOutboxHealthSnapshot(
    long LastSuccessTs,
    long LastFailureTs,
    int ConsecutiveFailures,
    string? LastError,
    long OldestPendingTs = 0,
    int PendingCount = 0,
    int DeadLetterCount = 0,
    long OldestDeadLetterTs = 0);

/// <summary>
/// 投递器与健康告警共享的状态：投递器写，健康聚合只读。
///
/// 状态放在独立对象而不是投递器属性里，是为了让健康检查不依赖具体的 DbContext 工厂：
/// <see cref="Scada.Engine.Health.IHealthContributor"/> 约定不能做 IO，只读这里的内存快照即可。
/// </summary>
public sealed class AuditOutboxHealthState
{
    private const int MaxErrorLength = 300;
    private readonly object _gate = new();
    private long _lastSuccessTs;
    private long _lastFailureTs;
    private int _failures;
    private string? _lastError;
    private long _oldestPendingTs;
    private int _pendingCount;
    private int _deadLetterCount;
    private long _oldestDeadLetterTs;

    public void RecordSuccess(long ts)
    {
        lock (_gate)
        {
            _lastSuccessTs = ts;
            // 一次成功就把连续失败清零：健康告警只反映「现在仍投不出去」，不追究历史抖动。
            _failures = 0;
            _lastError = null;
        }
    }

    public void RecordFailure(long ts, string error)
    {
        lock (_gate)
        {
            _lastFailureTs = ts;
            _failures++;
            _lastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
        }
    }

    /// <summary>
    /// 记录发件箱当前的积压水位：最老一条的写入时间与总条数。
    /// 与最后一次成功/失败分开记录，是为了运行库一直写不进去时仍能看到“最老积压了多久”，
    /// 而不只是“失败了 N 次”；清空后 oldest 归 0。
    /// </summary>
    public void RecordBacklog(long oldestPendingTs, int pendingCount)
    {
        lock (_gate)
        {
            _pendingCount = Math.Max(0, pendingCount);
            _oldestPendingTs = _pendingCount == 0 ? 0 : oldestPendingTs;
        }
    }

    /// <summary>
    /// 记录隔离区里尚未处理的损坏审计条数与最早隔离时间；全部处理完后归零。
    /// 与投递成功/失败分开记录：投递恢复正常后，隔离区里的损坏记录仍需管理员处理，告警不能随之消失。
    /// </summary>
    public void RecordDeadLetters(int count, long oldestFailedTs)
    {
        lock (_gate)
        {
            _deadLetterCount = Math.Max(0, count);
            _oldestDeadLetterTs = _deadLetterCount == 0 ? 0 : oldestFailedTs;
        }
    }

    public AuditOutboxHealthSnapshot Snapshot()
    {
        lock (_gate) return new(_lastSuccessTs, _lastFailureTs, _failures, _lastError, _oldestPendingTs, _pendingCount, _deadLetterCount, _oldestDeadLetterTs);
    }
}
