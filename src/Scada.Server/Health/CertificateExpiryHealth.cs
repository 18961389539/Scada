using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;
using Scada.Server.Auth;
using Scada.Server.External.Tcp;
using Scada.Server.Reports;

namespace Scada.Server.Health;

/// <summary>
/// 报表签名证书、已启用的对外 TCP TLS 证书与已绑定网关客户端证书的过期前预警。
/// 健康检查只读缓存；证书文件只在后台刷新时读取，不在 /health 热路径做 IO，也不返回私钥。
/// </summary>
public sealed class CertificateExpiryHealth(
    ReportSigner? signer,
    ExternalTcpHost? tcp,
    GatewayMtlsTrustStore trust,
    IOptions<GatewaySettings> gateway,
    GatewayCertificateReportRegistry? reported = null,
    TimeProvider? clock = null) : IHealthContributor, IHostedService, IDisposable
{
    public const int WarnDays = 30;
    private volatile IReadOnlyList<SystemWarning> _warnings = [];
    private Timer? _timer;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public IEnumerable<SystemWarning> HealthWarnings() => _warnings;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Refresh();
        _timer = new Timer(_ => Refresh(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Change(Timeout.Infinite, 0);
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    internal void Refresh()
    {
        var certs = new List<CertificatePublicInfo>();
        if (signer?.TryGetExistingPublicInfo() is { } report)
            certs.Add(report);
        if (tcp?.TryGetTlsPublicInfo() is { } tls)
            certs.Add(tls);
        var now = _clock.GetUtcNow().UtcDateTime;
        var warnings = new List<SystemWarning>(Evaluate(now, certs, WarnDays));
        var gatewayCerts = AllCertificates();
        warnings.AddRange(Evaluate(now, gatewayCerts,
            Math.Clamp(gateway.Value.CertExpiryWarnDays, 1, 365)));
        _warnings = warnings;
    }

    /// <summary>信任库已绑定证书与当前会话自报证书合并去重后的公开信息。</summary>
    public IReadOnlyList<CertificatePublicInfo> AllCertificates()
    {
        var gatewayCerts = GatewayCertificates().ToList();
        if (reported is not null)
        {
            var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            foreach (var (gatewayId, cert) in reported.Current(nowMs))
            {
                var notAfter = DateTimeOffset.FromUnixTimeMilliseconds(cert.NotAfterTs).UtcDateTime;
                gatewayCerts.Add(new CertificatePublicInfo("gateway-client-cert",
                    $"网关 #{gatewayId}（自报 {cert.Subject}）", cert.Thumbprint, notAfter));
            }
        }
        return gatewayCerts.DistinctBy(x => (x.Role, x.Thumbprint, x.NotAfter)).ToArray();
    }

    /// <summary>已绑定网关客户端证书（含提前轮换待生效证书）的公开信息，不含私钥。</summary>
    public IReadOnlyList<CertificatePublicInfo> GatewayCertificates()
    {
        trust.Refresh();
        var result = new List<CertificatePublicInfo>();
        foreach (var binding in trust.Snapshot.Gateways.Values)
        {
            if (!string.IsNullOrWhiteSpace(binding.Thumbprint) && binding.NotAfter != default)
                result.Add(new CertificatePublicInfo("gateway-client-cert", $"网关 #{binding.GatewayId}（{binding.Subject}）", binding.Thumbprint, binding.NotAfter));
            if (!string.IsNullOrWhiteSpace(binding.PendingThumbprint) && binding.PendingNotAfter is { } pendingNotAfter)
                result.Add(new CertificatePublicInfo("gateway-client-cert", $"网关 #{binding.GatewayId} 待生效证书（{binding.PendingSubject}）",
                    binding.PendingThumbprint, pendingNotAfter));
        }
        return result;
    }

    public static IReadOnlyList<SystemWarning> Evaluate(DateTime now, IEnumerable<CertificatePublicInfo> certs, int warnDays = WarnDays)
    {
        var list = new List<SystemWarning>();
        var until = now.AddDays(warnDays);
        foreach (var cert in certs)
        {
            var (codeBase, title) = cert.Role switch
            {
                "report-signing" => ("report_signing_cert", "报表签名证书"),
                "external-tcp-tls" => ("external_tcp_tls_cert", "对外 TCP TLS 证书"),
                "gateway-client-cert" => ("gateway_client_cert", "网关客户端证书"),
                _ => (cert.Role, cert.Role)
            };
            var when = cert.NotAfter.ToString("yyyy-MM-dd HH:mm");
            var detail = $"{title}（主题 {cert.Subject}，指纹 {cert.Thumbprint}）";
            if (cert.NotAfter <= now)
                list.Add(new SystemWarning($"{codeBase}_expired", $"{detail}已于 {when} 过期，请更换"));
            else if (cert.NotAfter <= until)
                list.Add(new SystemWarning($"{codeBase}_expiring", $"{detail}将于 {when} 过期，请提前更换"));
        }
        return list;
    }
}
