using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Gateway.Hosting;

namespace Scada.Gateway.Tests;

public class GatewayMtlsClientTests
{
    [Fact]
    public void Client_Certificate_Source_Loads_Pfx_And_Hot_Reloads_Without_Restart()
    {
        using var ca = CreateCa("Gateway Test Root");
        using var first = IssueClient(ca, 7);
        using var second = IssueClient(ca, 7);
        var root = Path.Combine(Path.GetTempPath(), "scada-gw-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "client.pfx");
            File.WriteAllBytes(path, first.Export(X509ContentType.Pfx));
            var options = new GatewayAgentOptions { GatewayId = 7, ClientCertPath = path, CertExpiryWarnDays = 30 };
            using var source = new GatewayClientCertificateSource(options, NullLogger.Instance);
            source.Load(required: true);
            Assert.Equal(first.Thumbprint, source.Current?.Thumbprint);
            Assert.False(source.Status!.ExpiringSoon);

            // 新证书原样替换文件：下一次请求前自动热加载。
            File.WriteAllBytes(path, second.Export(X509ContentType.Pfx));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            source.EnsureFresh();
            Assert.Equal(second.Thumbprint, source.Current?.Thumbprint);

            // 轮换文件损坏：保留上一份可用证书，不打断在途流量。
            File.WriteAllText(path, "not a pfx");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(4));
            source.EnsureFresh();
            Assert.Equal(second.Thumbprint, source.Current?.Thumbprint);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Client_Certificate_Source_Rejects_Wrong_Gateway_Id_And_Expiring_Certificate()
    {
        using var ca = CreateCa("Gateway Test Root");
        using var wrongId = IssueClient(ca, 8);
        using var expiring = IssueClient(ca, 7, DateTimeOffset.UtcNow.AddDays(5));
        var root = Path.Combine(Path.GetTempPath(), "scada-gw-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "client.pfx");
            File.WriteAllBytes(path, wrongId.Export(X509ContentType.Pfx));
            var options = new GatewayAgentOptions { GatewayId = 7, ClientCertPath = path, CertExpiryWarnDays = 30 };
            using var source = new GatewayClientCertificateSource(options, NullLogger.Instance);
            Assert.Throws<InvalidOperationException>(() => source.Load(required: true));

            File.WriteAllBytes(path, expiring.Export(X509ContentType.Pfx));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            source.Load(required: true);
            Assert.True(source.Status!.ExpiringSoon);
            Assert.False(source.Status.Expired);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Agent_Client_Presents_Client_Certificate_Over_Mutual_Tls_And_Rotates_It()
    {
        using var ca = CreateCa("Gateway Test Root");
        using var serverCert = CreateServerCert(ca);
        using var first = IssueClient(ca, 11);
        using var second = IssueClient(ca, 11);
        var root = Path.Combine(Path.GetTempPath(), "scada-gw-mtls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var caPem = Path.Combine(root, "ca.pem");
            var certPath = Path.Combine(root, "client.pfx");
            await File.WriteAllTextAsync(caPem, ca.ExportCertificatePem());
            await File.WriteAllBytesAsync(certPath, first.Export(X509ContentType.Pfx));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var options = new GatewayAgentOptions
            {
                ServerUrl = $"https://127.0.0.1:{port}/", GatewayId = 11, Token = new string('x', 43),
                ClientCertPath = certPath, ClientCaPath = caPem, CertificateOnly = true
            };
            options.Validate();

            using var source = new GatewayClientCertificateSource(options, NullLogger.Instance);
            using var client = new GatewayAgentClient(options, source);
            var firstCapture = RunTlsEchoAsync(listener, serverCert);
            await client.HelloAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
            var (firstThumbprint, firstAuth) = await firstCapture;
            Assert.Equal(first.Thumbprint, firstThumbprint);
            Assert.DoesNotContain("Authorization: Gateway", firstAuth, StringComparison.OrdinalIgnoreCase);

            // 证书文件热替换后再握手：服务端看到新证书指纹。
            await File.WriteAllBytesAsync(certPath, second.Export(X509ContentType.Pfx));
            File.SetLastWriteTimeUtc(certPath, DateTime.UtcNow.AddSeconds(2));
            var secondCapture = RunTlsEchoAsync(listener, serverCert);
            await client.HelloAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
            var (secondThumbprint, _) = await secondCapture;
            Assert.Equal(second.Thumbprint, secondThumbprint);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task<(string? Thumbprint, string Request)> RunTlsEchoAsync(TcpListener listener, X509Certificate2 serverCert)
    {
        using var tcp = await listener.AcceptTcpClientAsync();
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsServerAsync(serverCert, clientCertificateRequired: true,
            enabledSslProtocols: SslProtocols.None, checkCertificateRevocation: false);
        var thumbprint = (ssl.RemoteCertificate as X509Certificate2)?.Thumbprint;
        var buffer = new byte[8192]; var request = new StringBuilder();
        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await ssl.ReadAsync(buffer);
            if (read == 0) break;
            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
        var body = JsonSerializer.Serialize(new GatewaySession(1, Guid.NewGuid(), 0, 0, 0), GatewayProtocol.Json);
        var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
        await ssl.WriteAsync(Encoding.UTF8.GetBytes(response));
        return (thumbprint, request.ToString());
    }

    internal static X509Certificate2 CreateCa(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
    }

    private static X509Certificate2 CreateServerCert(X509Certificate2 ca)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var pub = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30), RandomNumberGenerator.GetBytes(8));
        using var withKey = pub.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static X509Certificate2 IssueClient(X509Certificate2 ca, int gatewayId, DateTimeOffset? notAfter = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=gateway:{gatewayId}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(GatewayCertificateIds.ClientAuthOid) }, false));
        var san = new SubjectAlternativeNameBuilder(); san.AddUri(new Uri($"scada://gateway/{gatewayId}"));
        request.CertificateExtensions.Add(san.Build());
        using var pub = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5), notAfter ?? DateTimeOffset.UtcNow.AddDays(90), RandomNumberGenerator.GetBytes(8));
        using var withKey = pub.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }
}
