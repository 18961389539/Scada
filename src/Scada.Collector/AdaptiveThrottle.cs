namespace Scada.Collector;

/// <summary>
/// 慢设备自适应隔离（每台设备一个实例，只在采集循环内访问，无需加锁）。
/// 观测的是「实测通信耗时 / 该档目标周期」：连续慢样本达到阈值后逐级提高降速倍数（×2 直到上限），
/// 让慢设备少吃 CPU 与共享总线事务；恢复判定带滞回（耗时回到目标周期的 0.6×慢阈值以下），
/// 连续恢复样本达标后逐级回退，避免在临界点来回抖动。
/// 降速倍数是设备级的，落地到各档位时高等级（L1/L2）另有上限（见 <see cref="AcquisitionLevelPolicy.ThrottleCeiling"/>）。
/// </summary>
internal sealed class AdaptiveThrottle
{
    private const int SlowStreakToEscalate = 2;
    private const int FailureStreakToEscalate = 2;
    private const double RecoveryHysteresis = 0.6;

    private readonly double _slowRatio;
    private readonly int _maxFactor;
    private readonly int _recoverySamples;
    private int _slowStreak;
    private int _fastStreak;
    private int _failureStreak;

    public AdaptiveThrottle(double slowRatio, int maxFactor, int recoverySamples)
    {
        _slowRatio = Math.Clamp(slowRatio, 0.1, 1.0);
        _maxFactor = Math.Max(1, maxFactor);
        _recoverySamples = Math.Max(1, recoverySamples);
    }

    public int Factor { get; private set; } = 1;
    public string? Reason { get; private set; }
    public bool IsIsolated => Factor > 1;

    /// <summary>记录一次成功读取，返回降速倍数是否变化（变化时调用方需要重置各档位栅格）。</summary>
    public bool RecordSuccess(double commMs, int targetIntervalMs)
    {
        _failureStreak = 0;
        var target = Math.Max(1, targetIntervalMs);
        var slowThreshold = target * _slowRatio;
        if (commMs >= slowThreshold)
        {
            _fastStreak = 0;
            _slowStreak++;
            if (_slowStreak >= SlowStreakToEscalate && Factor < _maxFactor)
            {
                _slowStreak = 0;
                return Escalate($"通信耗时 {commMs:0}ms 超过 {target}ms 周期的 {slowThreshold:0}ms 阈值");
            }
            return false;
        }

        _slowStreak = 0;
        if (commMs <= slowThreshold * RecoveryHysteresis)
        {
            _fastStreak++;
            if (_fastStreak >= _recoverySamples && Factor > 1)
            {
                _fastStreak = 0;
                Factor = Math.Max(1, Factor / 2);
                Reason = Factor > 1 ? $"通信耗时已恢复（{commMs:0}ms），降速回退至 {Factor} 倍" : null;
                return true;
            }
        }
        else
        {
            // 介于恢复线与慢阈值之间的样本不推进恢复，避免在临界带抖动。
            _fastStreak = 0;
        }
        return false;
    }

    /// <summary>记录一次读失败/超时。连续失败达到阈值同样逐级降速，恢复后按成功样本回退。</summary>
    public bool RecordFailure(bool timeout)
    {
        _fastStreak = 0;
        _slowStreak = 0;
        _failureStreak++;
        if (_failureStreak >= FailureStreakToEscalate && Factor < _maxFactor)
        {
            _failureStreak = 0;
            return Escalate(timeout ? "连续读取超时" : "连续读取失败");
        }
        return false;
    }

    private bool Escalate(string cause)
    {
        Factor = Math.Min(_maxFactor, Factor * 2);
        Reason = $"{cause}，慢设备隔离降速 {Factor} 倍";
        return true;
    }
}