using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Ha;
using Scada.Server.Mcp;
using Scada.Server.Security;

namespace Scada.Server.Tests;

/// <summary>
/// P0-06 安全生产配置回归：密钥来源优先级与脱敏、生产环境默认安全策略、
/// 启动时一次性汇总错误、安全诊断接口权限，以及对外 REST 独立开关。
/// </summary>
public sealed class SecurityConfigurationTests
{
    private const string StrongJwt = "security-config-tests-jwt-key-0123456789abcdef";

    [Fact]
    public void SecretProvidersPreferEnvironmentThenProtectedFileThenSiteFileThenLegacyConfig()
    {
        var root = TempRoot();
        try
        {
            var secrets = Path.Combine(root, "secrets");
            Directory.CreateDirectory(secrets);
            var file = Path.Combine(secrets, DeploymentSecrets.FileName(DeploymentSecrets.JwtKey));
            File.WriteAllText(file, StrongJwt + Environment.NewLine);
            RestrictUnix(file);

            var site = Path.Combine(root, "appsettings.Site.json");
            File.WriteAllText(site, JsonSerializer.Serialize(new { Jwt = new { Key = "site-file-secret-key-0123456789abcdef" } }));
            RestrictUnix(site);

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "legacy-config-secret-key-0123456789abcdef"
            }).Build();
            var envValue = "environment-secret-key-0123456789abcdef";
            var lookup = new Dictionary<string, string?>
            {
                [DeploymentSecrets.EnvironmentVariable(DeploymentSecrets.JwtKey)] = envValue
            };

            var resolver = SecretResolver.Create(configuration, secrets, site, environmentLookup: name => lookup.GetValueOrDefault(name));
            var fromEnv = resolver.Resolve(DeploymentSecrets.JwtKey);
            Assert.Equal(envValue, fromEnv.Value);
            Assert.Equal(SecretSource.Environment, fromEnv.Source);
            Assert.True(fromEnv.IsProtected);

            lookup.Clear();
            resolver = SecretResolver.Create(configuration, secrets, site, environmentLookup: name => lookup.GetValueOrDefault(name));
            var fromFile = resolver.Resolve(DeploymentSecrets.JwtKey);
            Assert.Equal(StrongJwt, fromFile.Value);
            Assert.Equal(SecretSource.File, fromFile.Source);
            Assert.True(fromFile.IsProtected);

            File.Delete(file);
            // 站点文件阶段模拟“没有 CLI/环境/etc 覆盖”的实际配置快照；若有更高优先级值，来源检查应归为普通配置。
            var siteOnlyConfiguration = new ConfigurationBuilder().Build();
            resolver = SecretResolver.Create(siteOnlyConfiguration, secrets, site, environmentLookup: name => lookup.GetValueOrDefault(name));
            var fromSite = resolver.Resolve(DeploymentSecrets.JwtKey);
            Assert.Equal("site-file-secret-key-0123456789abcdef", fromSite.Value);
            Assert.Equal(SecretSource.SiteFile, fromSite.Source);
            Assert.True(fromSite.IsProtected, fromSite.Error);

            File.Delete(site);
            resolver = SecretResolver.Create(configuration, secrets, site, environmentLookup: name => lookup.GetValueOrDefault(name));
            var legacy = resolver.Resolve(DeploymentSecrets.JwtKey);
            Assert.Equal("legacy-config-secret-key-0123456789abcdef", legacy.Value);
            Assert.Equal(SecretSource.Configuration, legacy.Source);
            Assert.False(legacy.IsProtected);

            // 诊断描述只含名称、来源和是否配置，绝不能带出密钥值。
            var diagnostics = SecretDiagnostics.Describe(resolver);
            var json = JsonSerializer.Serialize(diagnostics, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.DoesNotContain("legacy-config-secret-key", json);
            Assert.DoesNotContain(envValue, json);
            Assert.Contains(diagnostics, x => x.Name == DeploymentSecrets.JwtKey && x.Source == "Configuration");
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ProductionEvaluationAggregatesMissingJwtInsecureTransportAndDisabledSecureCookies()
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:Http:Url"] = "http://0.0.0.0:5080",
            ["Jwt:RequireSecureCookies"] = "false"
        });
        var resolver = SecretResolver.Create(configuration, Path.Combine(TempRoot(), "secrets"));
        var report = SecurityConfigurationEvaluator.Evaluate(
            false, "Production", configuration, resolver, new ScadaSettings(), new SecurityOptions(),
            new JwtOptions { Key = "", RequireSecureCookies = false }, new HaOptions(), new McpOptions(),
            new AiOptions(), new ExternalIntegrationOptions(), temporaryJwtKey: false);

        Assert.False(report.Ready);
        Assert.Contains(report.Checks, x => x.Code == "jwt_key_missing" && x.Severity == SecuritySeverity.Error);
        Assert.Contains(report.Checks, x => x.Code == "insecure_transport" && x.Severity == SecuritySeverity.Error);
        Assert.Contains(report.Checks, x => x.Code == "secure_cookie_disabled" && x.Severity == SecuritySeverity.Error);
        Assert.True(report.ErrorCount >= 3);
    }

    [Fact]
    public void ProductionEvaluationRejectsHttpRiskSwitchEvenWithProtectedJwt()
    {
        var root = TempRoot();
        try
        {
            var secrets = Path.Combine(root, "secrets");
            Directory.CreateDirectory(secrets);
            var file = Path.Combine(secrets, DeploymentSecrets.FileName(DeploymentSecrets.JwtKey));
            File.WriteAllText(file, StrongJwt);
            RestrictUnix(file);
            var configuration = Configuration(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:5080",
                ["Security:AllowInsecureHttp"] = "true"
            });
            var resolver = SecretResolver.Create(configuration, secrets);
            var report = SecurityConfigurationEvaluator.Evaluate(
                false, "Production", configuration, resolver, new ScadaSettings(),
                new SecurityOptions { AllowInsecureHttp = true }, new JwtOptions { Key = StrongJwt, RequireSecureCookies = true },
                new HaOptions(), new McpOptions(), new AiOptions(), new ExternalIntegrationOptions(), temporaryJwtKey: false);

            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "insecure_http_forbidden" && x.Severity == SecuritySeverity.Error);
            Assert.Contains(report.Checks, x => x.Code == "insecure_transport" && x.Severity == SecuritySeverity.Error);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_source" && x.Passed);
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ProductionEvaluationRejectsLegacyConfigurationJwtUnlessExplicitlyAllowed()
    {
        var root = TempRoot();
        Directory.CreateDirectory(root);
        try
        {
            var configuration = Configuration(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Https:Url"] = "https://0.0.0.0:5443",
                ["Jwt:Key"] = StrongJwt,
                ["Gateway:MtlsMode"] = "Strict",
                ["Gateway:ClientCertificateCaPath"] = PersistentCertificate(root, "gateway-ca.pem"),
                ["Gateway:MtlsTrustPath"] = Path.Combine(root, "gateway-mtls.json")
            });
            var resolver = SecretResolver.Create(configuration, Path.Combine(root, "secrets"));
            var settings = ProductionSettings(root);
            var gatewayCa = Path.Combine(root, "gateway-ca.pem");
            var options = new ExternalIntegrationOptions { Rest = new ExternalRestOptions { Enabled = false, AllowJwt = false, AllowApiKey = false } };

            var strict = SecurityConfigurationEvaluator.Evaluate(
                false, "Production", configuration, resolver, settings, new SecurityOptions(),
                new JwtOptions { Key = StrongJwt, RequireSecureCookies = true }, new HaOptions(), new McpOptions { Enabled = false },
                new AiOptions(), options, temporaryJwtKey: false);
            Assert.False(strict.Ready);
            Assert.Contains(strict.Checks, x => x.Code == "jwt_key_source" && x.Severity == SecuritySeverity.Error);

            var migrated = SecurityConfigurationEvaluator.Evaluate(
                false, "Production", configuration, resolver, settings,
                new SecurityOptions { AllowLegacyConfigSecrets = true },
                new JwtOptions { Key = StrongJwt, RequireSecureCookies = true }, new HaOptions(), new McpOptions { Enabled = false },
                new AiOptions(), options, temporaryJwtKey: false);
            Assert.True(migrated.Ready, string.Join("; ", migrated.Checks.Where(x => !x.Passed).Select(x => x.Message)));
            Assert.Contains(migrated.Checks, x => x.Code == "jwt_key_source" && x.Severity == SecuritySeverity.Warning);
            Assert.True(File.Exists(gatewayCa));
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ProductionHostFailsWithAllConfigurationErrorsBeforeListening()
    {
        var root = TempRoot();
        try
        {
            await using var factory = Factory(root, "Production", allowInsecureHttp: false, jwtInFile: false);
            var error = Record.Exception(() => _ = factory.Server);
            Assert.NotNull(error);
            var text = error.ToString();
            Assert.Contains("jwt_key_missing", text);
            Assert.Contains("insecure_transport", text);
            var startupLog = Path.Combine(root, "logs", "startup.log");
            Assert.True(File.Exists(startupLog), "启动配置错误必须落入 startup.log");
            var logText = File.ReadAllText(startupLog);
            Assert.Contains("jwt_key_missing", logText);
            Assert.Contains("insecure_transport", logText);
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ProductionHostFailsWhenMcpIsEnabledWithoutAllowedCidrs()
    {
        var root = TempRoot();
        try
        {
            await using var factory = Factory(root, "Production", allowInsecureHttp: false, jwtInFile: true,
                secureProduction: true, extra: new Dictionary<string, string?> { ["Mcp:Enabled"] = "true" });
            var error = Record.Exception(() => _ = factory.Server);
            Assert.NotNull(error);
            Assert.Contains("mcp_sources", error.ToString());
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ProductionHostFailsWhenAllowInsecureHttpRiskSwitchIsEnabled()
    {
        var root = TempRoot();
        try
        {
            await using var factory = Factory(root, "Production", allowInsecureHttp: true, jwtInFile: true,
                secureProduction: true);
            var error = Record.Exception(() => _ = factory.Server);
            Assert.NotNull(error);
            Assert.Contains("insecure_http_forbidden", error.ToString());
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestEnvironmentHostStartsWithTemporaryJwtKey()
    {
        var root = TempRoot();
        try
        {
            await using var factory = Factory(root, "Test", allowInsecureHttp: true, jwtInFile: false);
            _ = factory.Server;
            var report = factory.Services.GetRequiredService<SecurityConfigurationReport>();
            Assert.True(report.Ready);
            Assert.Equal("Test", report.ConfigurationLevel);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_source" && x.Passed && x.Severity == SecuritySeverity.Warning);
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ProductionHostStartsWithProtectedSecretSecuresCookiesAndRedactsDiagnostics()
    {
        var root = TempRoot();
        try
        {
            var secretValue = "runtime-production-jwt-secret-0123456789abcdef";
            await using var factory = Factory(root, "Production", allowInsecureHttp: false, jwtInFile: true, secretValue,
                secureProduction: true);
            _ = factory.Server;
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

            // 生产环境默认启用 Secure Cookie（即使当前请求走显式风险开关允许的 HTTP）。
            using var browserLogin = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
            Assert.Equal(HttpStatusCode.OK, browserLogin.StatusCode);
            var cookies = browserLogin.Headers.GetValues("Set-Cookie").ToArray();
            Assert.Contains("secure", Assert.Single(cookies, x => x.StartsWith(RefreshTokenStore.CookieName + "=", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);

            using var anonymous = await client.GetAsync("/api/security/diagnostics");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { userName = "admin", password = "admin123" })
            };
            login.Headers.Add("X-Scada-Client", "desktop");
            using var loginResponse = await client.SendAsync(login);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            var token = (await loginResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/security/diagnostics");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secretValue, raw);
            using var body = JsonDocument.Parse(raw);
            Assert.True(body.RootElement.GetProperty("ready").GetBoolean());
            var jwt = Assert.Single(body.RootElement.GetProperty("secrets").EnumerateArray(), x => x.GetProperty("name").GetString() == DeploymentSecrets.JwtKey);
            Assert.Equal("File", jwt.GetProperty("source").GetString());
            Assert.True(jwt.GetProperty("protected").GetBoolean());

            var report = factory.Services.GetRequiredService<SecurityConfigurationReport>();
            Assert.True(report.Ready);
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task DisablingExternalRestSwitchRemovesV1Endpoints()
    {
        var root = TempRoot();
        try
        {
            await using var factory = Factory(root, "Development", allowInsecureHttp: true, jwtInFile: false, extra: new Dictionary<string, string?>
            {
                ["External:Rest:Enabled"] = "false",
                ["Mcp:Enabled"] = "false",
                ["Scada:Ai:Enabled"] = "false"
            });
            var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;
            Assert.DoesNotContain(endpoints, x => x is RouteEndpoint route
                && (route.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.OrdinalIgnoreCase) ?? false));
        }
        finally
        {
            TestSqlite.TryDeleteDirectory(root);
        }
    }

    private static WebApplicationFactory<Program> Factory(string root, string environment, bool allowInsecureHttp,
        bool jwtInFile, string secretValue = StrongJwt, Dictionary<string, string?>? extra = null, bool secureProduction = false)
    {
        var secrets = Path.Combine(root, "secrets");
        Directory.CreateDirectory(root);
        var siteSettings = Path.Combine(root, "appsettings.Site.json");
        File.WriteAllText(siteSettings, "{}");
        if (jwtInFile)
        {
            Directory.CreateDirectory(secrets);
            var file = Path.Combine(secrets, DeploymentSecrets.FileName(DeploymentSecrets.JwtKey));
            File.WriteAllText(file, secretValue);
            RestrictUnix(file);
        }
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Scada:DataRoot", root);
            builder.UseSetting("SiteSettings", siteSettings);
            builder.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
            builder.UseSetting("Scada:RuntimeDbPath", Path.Combine(root, "runtime.db"));
            builder.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
            builder.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
            builder.UseSetting("Scada:DiagnosticsRoot", Path.Combine(root, "diag"));
            builder.UseSetting("Scada:ReportsRoot", Path.Combine(root, "reports"));
            builder.UseSetting("Scada:LogRoot", Path.Combine(root, "logs"));
            builder.UseSetting("Scada:SeedDemoData", "false");
            builder.UseSetting("Scada:FullBackupIntervalHours", "0");
            builder.UseSetting("Scada:ReportSchedulerEnabled", "false");
            builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            builder.UseSetting("Scada:OpenBrowserOnStart", "false");
            builder.UseSetting("Security:SecretsDirectory", secrets);
            builder.UseSetting("Security:AllowInsecureHttp", allowInsecureHttp ? "true" : "false");
            builder.UseSetting("Mcp:Enabled", "false");
            builder.UseSetting("Scada:Ai:Enabled", "false");
            if (secureProduction)
            {
                Directory.CreateDirectory(Path.Combine(root, "certs"));
                var certPath = Path.Combine(root, "certs", "server.pfx");
                var caPath = Path.Combine(root, "certs", "gateway-ca.pem");
                WriteCertificateFiles(certPath, caPath);
                builder.UseSetting("Kestrel:Endpoints:Https:Url", "https://127.0.0.1:5443");
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "");
                builder.UseSetting("Kestrel:Certificates:Default:Path", certPath);
                builder.UseSetting("Gateway:MtlsMode", "Strict");
                builder.UseSetting("Gateway:ClientCertificateCaPath", caPath);
                builder.UseSetting("Gateway:MtlsTrustPath", Path.Combine(root, "gateway-mtls.json"));
            }
            if (extra is not null)
                foreach (var (key, value) in extra) builder.UseSetting(key, value);
        });
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "scada-security-config-" + Guid.NewGuid().ToString("N"));

    private static ScadaSettings ProductionSettings(string root) => new()
    {
        ConfigDbPath = Path.Combine(root, "config.db"),
        RuntimeDbPath = Path.Combine(root, "runtime.db"),
        HistoryRoot = Path.Combine(root, "history"),
        BackupRoot = Path.Combine(root, "backups"),
        LogRoot = Path.Combine(root, "logs")
    };

    private static string PersistentCertificate(string root, string fileName)
    {
        var path = Path.Combine(root, fileName);
        if (!File.Exists(path))
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=scada-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllText(path, certificate.ExportCertificatePem());
        }
        return path;
    }

    private static void WriteCertificateFiles(string pfxPath, string caPath)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pfx, "scada-test"));
        File.WriteAllText(caPath, certificate.ExportCertificatePem());
    }

    private static void RestrictUnix(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
