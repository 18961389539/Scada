namespace Scada.Data.Auditing;

/// <summary>发件箱投递状态的只读快照，供健康检查与运维页面读取。</summary>
public sealed record AuditOutboxHealthSnapshot(long LastSuccessTs, long LastFailureTs, int ConsecutiveFailures, string? LastError);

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

    public AuditOutboxHealthSnapshot Snapshot()
    {
        lock (_gate) return new(_lastSuccessTs, _lastFailureTs, _failures, _lastError);
    }
}
