using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Drivers;

/// <summary>
/// 单个插件的运行时资源配额与异常隔离闸门（同插件所有设备实例共享）：
/// - 调用速率令牌桶（MaxOperationsPerSecond，0 表示不限）；
/// - 连续非取消/非超时异常达到阈值后自动隔离，冷却期内快速失败，冷却后允许单飞探测；
/// - 保留调用/失败/超时/配额拒绝/隔离拒绝计数供诊断快照查询。
/// </summary>
internal sealed class DriverPluginRuntimeGuard
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly DriverPluginResourceQuota _quota;
    private readonly string _pluginId;
    private readonly string _version;
    private readonly ProtocolType _protocol;
    private long _calls, _failures, _timeouts, _quotaRejections, _quarantineRejections;
    private int _consecutiveFailures;
    private long _quarantineUntilMs;
    private bool _probeInFlight;
    private double _tokens;
    private long _lastRefillMs;

    public DriverPluginRuntimeGuard(
        string pluginId,
        string version,
        ProtocolType protocol,
        DriverPluginResourceQuota? quota = null,
        TimeProvider? clock = null)
    {
        _pluginId = pluginId;
        _version = version;
        _protocol = protocol;
        _quota = quota ?? new DriverPluginResourceQuota();
        _clock = clock ?? TimeProvider.System;
        _lastRefillMs = NowMs();
        _tokens = Math.Max(0, _quota.MaxOperationsPerSecond);
    }

    public int MaxConcurrentOperations => Math.Max(1, _quota.MaxConcurrentOperations);
    public int MaxOperationsPerSecond => Math.Max(0, _quota.MaxOperationsPerSecond);
    public int FailureThreshold => Math.Max(1, _quota.FailureThreshold);

    public void BeforeCall(string operation)
    {
        var now = NowMs();
        lock (_gate)
        {
            if (_quarantineUntilMs > now)
                RejectQuarantined("is quarantined");
            if (_quarantineUntilMs > 0 && now >= _quarantineUntilMs)
            {
                // 冷却结束：只放行一个探测请求；成功后解除隔离，再次失败重新计算隔离期。
                if (_probeInFlight) RejectQuarantined("probe is in flight");
                _probeInFlight = true;
            }
            if (MaxOperationsPerSecond > 0)
            {
                if (now < _lastRefillMs)
                {
                    // 时钟回拨：以当前时间为新基准并重置令牌，避免永久卡死或无限放大令牌。
                    _lastRefillMs = now;
                    _tokens = MaxOperationsPerSecond;
                }
                var elapsed = Math.Max(0, now - _lastRefillMs);
                _tokens = Math.Min(MaxOperationsPerSecond, _tokens + elapsed * MaxOperationsPerSecond / 1000.0);
                _lastRefillMs = now;
                if (_tokens < 1)
                {
                    Interlocked.Increment(ref _quotaRejections);
                    throw new DriverSdkException(
                        DriverSdkErrorCodes.QuotaExceeded,
                        $"插件 {_pluginId} 超过每秒 {MaxOperationsPerSecond} 次调用配额（{operation}）",
                        retryable: true);
                }
                _tokens -= 1;
            }
            Interlocked.Increment(ref _calls);
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _quarantineUntilMs = 0;
            _probeInFlight = false;
        }
    }

    public void RecordTimeout()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _timeouts);
            _probeInFlight = false;
        }
    }

    public void RecordCancelled()
    {
        lock (_gate) _probeInFlight = false;
    }

    public void RecordFailure(Exception exception)
    {
        var now = NowMs();
        lock (_gate)
        {
            Interlocked.Increment(ref _failures);
            _consecutiveFailures++;
            _probeInFlight = false;
            if (_consecutiveFailures >= FailureThreshold)
                _quarantineUntilMs = now + Math.Max(1, _quota.QuarantineMs);
        }
    }

    public DriverPluginRuntimeDiagnostics Snapshot(int activeLeases)
    {
        var now = NowMs();
        lock (_gate)
        {
            var quarantined = _quarantineUntilMs > now;
            return new DriverPluginRuntimeDiagnostics(
                _pluginId,
                _version,
                _protocol,
                quarantined,
                quarantined ? _quarantineUntilMs : 0,
                _consecutiveFailures,
                Interlocked.Read(ref _calls),
                Interlocked.Read(ref _failures),
                Interlocked.Read(ref _timeouts),
                Interlocked.Read(ref _quotaRejections),
                Interlocked.Read(ref _quarantineRejections),
                MaxOperationsPerSecond,
                MaxConcurrentOperations,
                Math.Max(0, activeLeases));
        }
    }

    private void RejectQuarantined(string reason)
    {
        Interlocked.Increment(ref _quarantineRejections);
        throw new DriverSdkException(
            DriverSdkErrorCodes.PluginQuarantined,
            $"插件 {_pluginId} 因连续异常已自动隔离（{reason}），至 {_quarantineUntilMs} 后重试",
            retryable: true);
    }

    private long NowMs() => _clock.GetUtcNow().ToUnixTimeMilliseconds();
}
