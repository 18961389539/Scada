using System.Collections.Concurrent;
using Scada.Core.Models;

namespace Scada.Server.Auth;

/// <summary>
/// 网关自报客户端证书状态的短期登记表。只登记当前有效会话，供 /health 证书到期健康项读取；
/// 不把证书状态写进配置库，避免为纯运行态信息新增数据库迁移。
/// </summary>
public sealed class GatewayCertificateReportRegistry
{
    private readonly ConcurrentDictionary<int, Entry> _entries = new();

    public void Remember(int gatewayId, Guid sessionId, GatewayCertificateReport report, long nowTs) =>
        _entries[gatewayId] = new Entry(sessionId, report, nowTs);

    public void Forget(int gatewayId) => _entries.TryRemove(gatewayId, out _);

    public void Forget(int gatewayId, Guid sessionId)
    {
        if (_entries.TryGetValue(gatewayId, out var entry) && entry.SessionId == sessionId)
            _entries.TryRemove(new KeyValuePair<int, Entry>(gatewayId, entry));
    }

    public GatewayCertificateReport? Get(int gatewayId, long nowTs, long maxAgeMs = 60_000)
    {
        if (!_entries.TryGetValue(gatewayId, out var entry)) return null;
        return nowTs >= entry.ObservedTs && nowTs - entry.ObservedTs <= Math.Max(maxAgeMs, 1_000) ? entry.Report : null;
    }

    public IReadOnlyList<(int GatewayId, GatewayCertificateReport Report)> Current(long nowTs, long maxAgeMs = 60_000) =>
        _entries.Where(x => nowTs >= x.Value.ObservedTs && nowTs - x.Value.ObservedTs <= Math.Max(maxAgeMs, 1_000))
            .OrderBy(x => x.Key).Select(x => (x.Key, x.Value.Report)).ToArray();

    private sealed record Entry(Guid SessionId, GatewayCertificateReport Report, long ObservedTs);
}
