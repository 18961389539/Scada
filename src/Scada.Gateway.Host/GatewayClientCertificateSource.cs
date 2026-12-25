using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Gateway.Hosting;

public sealed record GatewayCertificateStatus(string Subject, string Thumbprint, DateTime NotAfter, bool ExpiringSoon, bool Expired);

/// <summary>
/// 网关客户端证书源：按文件签名热加载，使提前轮换无需重启服务；
/// 同时校验证书私钥、网关编号声明与到期预警，轮换文件损坏时保留上一份有效证书。
/// </summary>
public sealed class GatewayClientCertificateSource(GatewayAgentOptions options, ILogger? logger = null, TimeProvider? clock = null) : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private X509Certificate2? _current;
    private (long Ticks, long Length) _signature;
    private string _lastWarning = "";

    public bool Enabled => !string.IsNullOrWhiteSpace(options.ClientCertPath) || !string.IsNullOrWhiteSpace(options.ClientCertThumbprint);
    public X509Certificate2? Current => Volatile.Read(ref _current);

    public GatewayCertificateStatus? Status
    {
        get
        {
            var cert = Current;
            if (cert is null) return null;
            var now = _clock.GetUtcNow().UtcDateTime;
            var until = now.AddDays(Math.Clamp(options.CertExpiryWarnDays, 1, 365));
            var notAfterUtc = cert.NotAfter.ToUniversalTime();
            return new GatewayCertificateStatus(cert.Subject ?? "", cert.Thumbprint ?? "", cert.NotAfter,
                notAfterUtc <= until, notAfterUtc <= now);
        }
    }

    /// <summary>转换为随心跳/status.json 上报的公开状态；不包含私钥、口令或证书文件路径。</summary>
    public GatewayCertificateReport? Report()
    {
        var status = Status;
        if (status is null) return null;
        var now = _clock.GetUtcNow().UtcDateTime;
        var notAfterUtc = status.NotAfter.ToUniversalTime();
        var days = (int)Math.Floor((notAfterUtc - now).TotalDays);
        var warning = status.Expired
            ? $"网关客户端证书已于 {notAfterUtc:yyyy-MM-dd HH:mm} 过期，请立即轮换"
            : status.ExpiringSoon
                ? $"网关客户端证书（指纹 {status.Thumbprint}，主题 {status.Subject}）将于 {notAfterUtc:yyyy-MM-dd HH:mm} 过期，请提前轮换"
                : null;
        return new(status.Subject, status.Thumbprint, new DateTimeOffset(notAfterUtc).ToUnixTimeMilliseconds(),
            status.ExpiringSoon, status.Expired, days, warning);
    }

    public void EnsureFresh()
    {
        if (!Enabled) return;
        var signature = FileSignature(options.ClientCertPath);
        if (signature == _signature && Current is not null) return;
        Load(required: false);
    }

    /// <summary>后台定时检查热轮换与到期预警；不因证书文件损坏中断采集。</summary>
    public void Refresh()
    {
        if (!Enabled) return;
        EnsureFresh();
        if (Current is { } cert) WarnIfExpiring(cert);
    }

    /// <summary>首次启动或 ValidateConfig 时强制加载；配置错误直接抛出，避免带病运行。</summary>
    public void Load(bool required = true)
    {
        if (!Enabled) return;
        lock (_gate)
        {
            var signature = FileSignature(options.ClientCertPath);
            if (signature == _signature && _current is not null) return;
            try
            {
                var cert = LoadCertificate();
                var declared = GatewayCertificateIds.TryExtractGatewayId(cert);
                if (declared is int id && id != options.GatewayId)
                    throw new InvalidOperationException($"客户端证书声明的网关编号为 {id}，与配置的 {options.GatewayId} 不一致");
                if (!GatewayCertificateIds.HasClientAuthEku(cert))
                    throw new InvalidOperationException("客户端证书缺少客户端认证用途（EKU ClientAuth）");
                var now = _clock.GetUtcNow().UtcDateTime;
                if (cert.NotAfter.ToUniversalTime() <= now)
                    throw new InvalidOperationException($"客户端证书已于 {cert.NotAfter:yyyy-MM-dd HH:mm} 过期，请提前轮换");
                if (cert.NotBefore.ToUniversalTime() > now)
                    throw new InvalidOperationException($"客户端证书尚未生效（生效时间 {cert.NotBefore:yyyy-MM-dd HH:mm}）");

                var previous = _current;
                _current = cert; _signature = signature;
                WarnIfExpiring(cert);
                if (previous is not null)
                    logger?.LogInformation("网关客户端证书已热轮换：{Subject} / {Thumbprint}，有效期至 {NotAfter:yyyy-MM-dd}",
                        cert.Subject, cert.Thumbprint, cert.NotAfter);
            }
            catch (Exception ex) when (!required && ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
            {
                // 提前轮换时新文件损坏不打断在途流量：保留上一份有效证书并告警。
                var message = $"网关客户端证书热加载失败，继续使用当前证书：{ex.Message}";
                if (message != _lastWarning)
                {
                    _lastWarning = message;
                    logger?.LogWarning(ex, "{Message}", message);
                }
            }
        }
    }

    private X509Certificate2 LoadCertificate()
    {
        if (!string.IsNullOrWhiteSpace(options.ClientCertPath))
        {
            var path = Path.GetFullPath(options.ClientCertPath);
            if (!File.Exists(path)) throw new FileNotFoundException("网关客户端证书文件不存在", path);
            // Windows Schannel 对 EphemeralKeySet 的 PFX 私钥支持不稳定，沿用对外 TCP TLS 的默认密钥存储。
            X509Certificate2 cert;
            if (path.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".crt", StringComparison.OrdinalIgnoreCase))
            {
#pragma warning disable SYSLIB0057
                using var pem = X509Certificate2.CreateFromPem(File.ReadAllText(path));
#pragma warning restore SYSLIB0057
                if (!pem.HasPrivateKey) throw new InvalidOperationException("网关客户端证书缺少私钥");
                cert = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx), null);
            }
            else cert = X509CertificateLoader.LoadPkcs12FromFile(path, options.ClientCertPassword);
            if (!cert.HasPrivateKey) { cert.Dispose(); throw new InvalidOperationException("网关客户端证书缺少私钥"); }
            return cert;
        }
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        try { store.Open(OpenFlags.ReadOnly); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException)
        {
            using var userStore = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            userStore.Open(OpenFlags.ReadOnly);
            return FindInStore(userStore);
        }
        return FindInStore(store);
    }

    private X509Certificate2 FindInStore(X509Store store)
    {
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, options.ClientCertThumbprint, validOnly: false)
            .OfType<X509Certificate2>().FirstOrDefault(x => x.HasPrivateKey)
            ?? throw new InvalidOperationException($"本机证书存储中未找到含私钥的网关客户端证书（指纹 {options.ClientCertThumbprint}）");
        return X509CertificateLoader.LoadPkcs12(found.Export(X509ContentType.Pfx), null);
    }

    private void WarnIfExpiring(X509Certificate2 cert)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var warnDays = Math.Clamp(options.CertExpiryWarnDays, 1, 365);
        if (cert.NotAfter.ToUniversalTime() > now.AddDays(warnDays)) return;
        var message = $"网关客户端证书（指纹 {cert.Thumbprint}，主题 {cert.Subject}）将于 {cert.NotAfter:yyyy-MM-dd HH:mm} 过期，请提前轮换";
        if (message != _lastWarning)
        {
            _lastWarning = message;
            logger?.LogWarning("{Message}", message);
        }
    }

    private static (long Ticks, long Length) FileSignature(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return default;
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    public void Dispose()
    {
        var cert = Interlocked.Exchange(ref _current, null);
        cert?.Dispose();
    }
}
