using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Health;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public class GatewayMtlsTests
{
    [Fact]
    public async Task Certificate_Binding_Chain_And_Id_Are_Enforced()
    {
        await using var fx = await MtlsFixture.CreateAsync();
        var cert = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(1, cert, default);

        var ok = await fx.Validator.ValidateAsync(cert);
        Assert.True(ok.Succeeded, ok.Failure);
        Assert.Equal(1, ok.GatewayId);
        Assert.Equal("cert:" + cert.Thumbprint, ok.KeyStamp);

        // 同名编号但由另一根 CA 签发：链不受信任。
        using var rogueCa = CreateCa("Rogue CA");
        using var rogue = IssueCertificate(rogueCa, 1);
        Assert.Contains("证书链不受信任", (await fx.Validator.ValidateAsync(rogue)).Failure);

        // 绑定在网关 #1 的信任库不接受别的指纹。
        using var otherId = fx.Issue(2);
        Assert.Contains("未绑定到网关", (await fx.Validator.ValidateAsync(otherId)).Failure);

        // 为网关 #2 显式绑定一张声明网关 #1 的证书：编号声明与绑定冲突时拒绝。
        using var mislabeled = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(2, mislabeled, default);
        Assert.Contains("网关编号与绑定不一致", (await fx.Validator.ValidateAsync(mislabeled)).Failure);

        // 未绑定证书。
        using var unbound = fx.Issue(3);
        Assert.Contains("未绑定到网关", (await fx.Validator.ValidateAsync(unbound)).Failure);

        // 声明了其他 EKU（仅 ServerAuth）而无 ClientAuth。
        using var noEku = fx.Issue(1, clientAuth: false);
        await fx.Trust.BindCertificateAsync(1, noEku, default);
        Assert.Contains("缺少客户端认证用途", (await fx.Validator.ValidateAsync(noEku)).Failure);

        // 过期证书。
        using var expired = fx.Issue(1, notAfter: DateTimeOffset.UtcNow.AddMinutes(-1));
        await fx.Trust.BindCertificateAsync(3, expired, default);
        Assert.Contains("不在有效期内", (await fx.Validator.ValidateAsync(expired)).Failure);
    }

    [Fact]
    public async Task Revocation_Version_And_Crl_File_Reject_Immediately()
    {
        await using var fx = await MtlsFixture.CreateAsync();
        using var cert = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(1, cert, default);
        Assert.True((await fx.Validator.ValidateAsync(cert)).Succeeded);

        fx.Settings.RevocationVersion = fx.Trust.Snapshot.RevocationVersion + 1;
        Assert.Contains("吊销版本作废", (await fx.Validator.ValidateAsync(cert)).Failure);
        fx.Settings.RevocationVersion = 0;

        // 独立 CRL 文件热加载：不需要重启，也不需要改信任库。
        await File.WriteAllTextAsync(fx.CrlPath, JsonSerializer.Serialize(new
        {
            revocationVersion = 0,
            revokedThumbprints = new[] { cert.Thumbprint },
            revokedSerials = Array.Empty<string>()
        }));
        Assert.Contains("已吊销", (await fx.Validator.ValidateAsync(cert)).Failure);
        File.Delete(fx.CrlPath);
        Assert.True((await fx.Validator.ValidateAsync(cert)).Succeeded);

        // 管理员吊销接口：版本递增 + 指纹入列表，旧证书立即失效。
        await fx.Trust.RevokeAsync(1, default);
        Assert.Contains("已吊销", (await fx.Validator.ValidateAsync(cert)).Failure);
    }

    [Fact]
    public async Task Early_Rotation_Promotes_On_First_Use_And_Invalidates_Old_Certificate()
    {
        await using var fx = await MtlsFixture.CreateAsync();
        using var oldCert = fx.Issue(1);
        using var newCert = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(1, oldCert, default);
        await fx.Trust.StageRotationAsync(1, newCert, default);

        // 宽限期内两把证书都能认证，且首用新证书自动转正。
        Assert.True((await fx.Validator.ValidateAsync(oldCert)).Succeeded);
        var promoted = await fx.Validator.ValidateAsync(newCert);
        Assert.True(promoted.Succeeded, promoted.Failure);
        Assert.True(promoted.PromotedPending);
        Assert.Equal(newCert.Thumbprint, fx.Trust.Snapshot.Gateways[1].Thumbprint);
        Assert.Contains("已吊销", (await fx.Validator.ValidateAsync(oldCert)).Failure);
        Assert.True((await fx.Validator.ValidateAsync(newCert)).Succeeded);
    }

    [Fact]
    public async Task Authentication_Handler_Is_Fail_Closed_On_Bad_Certificate_And_Supports_Transition_To_Strict()
    {
        await using var fx = await MtlsFixture.CreateAsync();
        using var cert = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(1, cert, default);
        using var unbound = fx.Issue(9);
        using var services = fx.BuildAuthServices();

        Assert.True(await AuthenticateAsync(services, fx.TokenHeader, cert: null)); // 过渡令牌
        Assert.True(await AuthenticateAsync(services, fx.TokenHeader, cert: cert)); // 新 mTLS

        // 呈现无效证书但携带合法令牌：必须拒绝，不能降级到令牌。
        Assert.False(await AuthenticateAsync(services, fx.TokenHeader, cert: unbound));

        fx.Settings.MtlsMode = GatewayMtlsMode.Strict;
        Assert.False(await AuthenticateAsync(services, fx.TokenHeader, cert: null));
        Assert.False(await AuthenticateAsync(services, fx.TokenHeader, cert: unbound));
        Assert.True(await AuthenticateAsync(services, null, cert: cert));
    }

    [Fact]
    public async Task Proxy_Forwarded_Certificate_Requires_Trusted_Proxy()
    {
        await using var fx = await MtlsFixture.CreateAsync(new ScadaSettings
        {
            ReverseProxy = new ReverseProxyOptions { Enabled = true, KnownProxies = ["127.0.0.1"] }
        });
        using var cert = fx.Issue(1);
        await fx.Trust.BindCertificateAsync(1, cert, default);
        fx.Settings.MtlsMode = GatewayMtlsMode.Strict;
        using var services = fx.BuildAuthServices();
        var header = Convert.ToBase64String(cert.RawData);

        // 未开启 TrustProxyClientCert 时拒绝。
        Assert.False(await AuthenticateAsync(services, remote: IPAddress.Loopback, proxyCert: header));
        fx.Settings.TrustProxyClientCert = true;
        Assert.True(await AuthenticateAsync(services, remote: IPAddress.Loopback, proxyCert: header));
        Assert.False(await AuthenticateAsync(services, remote: IPAddress.Parse("198.51.100.1"), proxyCert: header));
        Assert.False(await AuthenticateAsync(services, remote: IPAddress.Loopback, proxyCert: "not-base64!!"));
    }

    [Fact]
    public async Task Bound_Gateway_Certificates_Produce_Expiry_Health_Warnings()
    {
        await using var fx = await MtlsFixture.CreateAsync();
        using var soon = fx.Issue(1, notAfter: DateTimeOffset.UtcNow.AddDays(10));
        using var pending = fx.Issue(1, notAfter: DateTimeOffset.UtcNow.AddDays(40));
        await fx.Trust.BindCertificateAsync(1, soon, default);
        await fx.Trust.StageRotationAsync(1, pending, default);

        var health = new CertificateExpiryHealth(null, null, fx.Trust, Options.Create(fx.Settings));
        var infos = health.GatewayCertificates();
        Assert.Equal(2, infos.Count);
        var warnings = CertificateExpiryHealth.Evaluate(DateTime.Now, infos, fx.Settings.CertExpiryWarnDays);
        Assert.Single(warnings);
        Assert.Equal("gateway_client_cert_expiring", warnings[0].Code);
        Assert.Contains(soon.Thumbprint, warnings[0].Message);
        Assert.DoesNotContain(pending.Thumbprint, warnings[0].Message);
        Assert.DoesNotContain("PRIVATE KEY", warnings[0].Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> AuthenticateAsync(IServiceProvider services, string? authorization = null,
        X509Certificate2? cert = null, IPAddress? remote = null, string? proxyCert = null)
    {
        await using var scope = services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Scheme = "https";
        context.Connection.RemoteIpAddress = remote ?? IPAddress.Loopback;
        if (authorization is not null) context.Request.Headers.Authorization = authorization;
        if (cert is not null) context.Connection.ClientCertificate = cert;
        if (proxyCert is not null) context.Request.Headers["X-Scada-Client-Cert"] = proxyCert;
        var result = await context.AuthenticateAsync(GatewayAuthenticationHandler.SchemeName);
        return result.Succeeded;
    }

    internal static X509Certificate2 CreateCa(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
    }

    internal static X509Certificate2 IssueCertificate(X509Certificate2 ca, int gatewayId, DateTimeOffset? notAfter = null, bool clientAuth = true)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=gateway:{gatewayId}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(clientAuth ? GatewayCertificateIds.ClientAuthOid : "1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri($"scada://gateway/{gatewayId}"));
        request.CertificateExtensions.Add(san.Build());
        using var publicCert = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5),
            notAfter ?? DateTimeOffset.UtcNow.AddDays(90), RandomNumberGenerator.GetBytes(8));
        using var withKey = publicCert.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }

    private sealed class MtlsFixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-mtls-test-" + Guid.NewGuid().ToString("N"));
        public X509Certificate2 Ca { get; private set; } = null!;
        public GatewaySettings Settings { get; } = new() { AllowLoopbackHttp = true, ClientCertificateCaPath = "", MtlsTrustPath = "" };
        public GatewayMtlsTrustStore Trust { get; private set; } = null!;
        public GatewayClientCertificateValidator Validator { get; private set; } = null!;
        public TestFactory Factory { get; private set; } = null!;
        public string CrlPath => Path.Combine(_root, "crl.json");
        public string TokenHeader { get; private set; } = "";
        public ScadaSettings Scada { get; }

        private MtlsFixture(ScadaSettings scada) => Scada = scada;

        public static async Task<MtlsFixture> CreateAsync(ScadaSettings? scada = null)
        {
            var fx = new MtlsFixture(scada ?? new ScadaSettings());
            Directory.CreateDirectory(fx._root);
            fx.Ca = CreateCa("SCADA Test Root");
            fx.Settings.ClientCertificateCaPath = Path.Combine(fx._root, "ca.pem");
            await File.WriteAllTextAsync(fx.Settings.ClientCertificateCaPath, fx.Ca.ExportCertificatePem());
            fx.Settings.MtlsTrustPath = Path.Combine(fx._root, "gateway-mtls.json");
            fx.Settings.RevocationListPath = fx.CrlPath;
            fx.Trust = new GatewayMtlsTrustStore(Options.Create(fx.Settings), Options.Create(fx.Scada), NullLogger<GatewayMtlsTrustStore>.Instance);
            fx.Validator = new GatewayClientCertificateValidator(Options.Create(fx.Settings), fx.Trust);
            fx.Factory = new TestFactory(Path.Combine(fx._root, "config.db"));
            await using (var db = fx.Factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                var token = "gw-test-token-" + new string('x', 40);
                fx.TokenHeader = $"Gateway 1:{token}";
                db.Gateways.Add(new AcquisitionGateway { Id = 1, Name = "mtls-gateway", TokenHash = GatewayCenterService.TokenHash(token) });
                await db.SaveChangesAsync();
            }
            return fx;
        }

        public X509Certificate2 Issue(int gatewayId, DateTimeOffset? notAfter = null, bool clientAuth = true) =>
            IssueCertificate(Ca, gatewayId, notAfter, clientAuth);

        public ServiceProvider BuildAuthServices() =>
            new ServiceCollection().AddLogging()
                .AddSingleton<IDbContextFactory<ConfigDbContext>>(Factory)
                .AddSingleton(Options.Create(Settings))
                .AddSingleton(Options.Create(Scada))
                .AddSingleton(Trust)
                .AddSingleton(Validator)
                .AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, GatewayAuthenticationHandler>(GatewayAuthenticationHandler.SchemeName, _ => { })
                .Services.BuildServiceProvider();

        public async ValueTask DisposeAsync()
        {
            Ca.Dispose();
            await Task.CompletedTask;
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class TestFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }

}
