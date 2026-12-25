using Microsoft.Extensions.Configuration;
using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Configuration;
using Scada.Server.External;
using Scada.Server.Ha;
using Scada.Server.Mcp;
using Scada.Server.Security;

namespace Scada.Server.Tests;

public sealed class ProductionConfigurationValidatorTests
{
    private const string StrongJwt = "production-config-validator-jwt-key-0123456789abcdef";

    [Theory]
    [InlineData("Development", ConfigurationLevel.Development)]
    [InlineData("Test", ConfigurationLevel.Test)]
    [InlineData("Staging", ConfigurationLevel.Staging)]
    [InlineData("Production", ConfigurationLevel.Production)]
    [InlineData("prod", ConfigurationLevel.Production)]
    [InlineData(null, ConfigurationLevel.Production)]
    public void LevelResolverMapsKnownAndUnknownEnvironments(string? environment, ConfigurationLevel expected) =>
        Assert.Equal(expected, ConfigurationLevelResolver.Resolve(environment));

    [Fact]
    public void TestEnvironmentAllowsTemporaryJwtKeyAndLocalHttp()
    {
        var root = TempRoot();
        try
        {
            var config = Configuration(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:5080"
            });
            var resolver = SecretResolver.Create(config, Path.Combine(root, "secrets"));
            var report = SecurityConfigurationEvaluator.Evaluate(
                false, "Test", config, resolver, CreateSettings(root), new SecurityOptions { AllowInsecureHttp = true },
                new JwtOptions { Key = StrongJwt, RequireSecureCookies = false }, new HaOptions(), new McpOptions { Enabled = false },
                new AiOptions { Enabled = false }, DisabledExternal(), temporaryJwtKey: true);

            Assert.True(report.Ready, string.Join("; ", report.Checks.Where(x => !x.Passed).Select(x => x.Message)));
            Assert.Equal("Test", report.ConfigurationLevel);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_source" && x.Severity == SecuritySeverity.Warning && x.Passed);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public void ProductionAcceptsCompleteConfiguration()
    {
        var rig = Rig.Create();
        try
        {
            var report = rig.Evaluate();
            Assert.True(report.Ready, string.Join("; ", report.Checks.Where(x => !x.Passed).Select(x => x.Message)));
            Assert.Equal("Production", report.ConfigurationLevel);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_length" && x.Passed);
            Assert.Contains(report.Checks, x => x.Code == "insecure_transport" && x.Passed);
            Assert.Contains(report.Checks, x => x.Code == "gateway_mtls" && x.Passed);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsMissingJwtKey()
    {
        var rig = Rig.Create();
        try
        {
            rig.Jwt.Key = "";
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_missing" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsTemporaryJwtKey()
    {
        var rig = Rig.Create();
        try
        {
            var config = rig.BuildConfiguration();
            var resolver = SecretResolver.Create(config, Path.Combine(rig.Root, "secrets"));
            var report = SecurityConfigurationEvaluator.Evaluate(
                false, "Production", config, resolver, rig.Settings, rig.Security, rig.Jwt, new HaOptions(),
                rig.Mcp, new AiOptions { Enabled = false }, rig.External, temporaryJwtKey: true);
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "jwt_key_temporary" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsMcpWithoutAllowedCidrs()
    {
        var rig = Rig.Create();
        try
        {
            rig.Mcp.Enabled = true;
            rig.Mcp.AllowedCidrs = [];
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "mcp_sources" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsInsecureHttpRiskSwitch()
    {
        var rig = Rig.Create();
        try
        {
            rig.Security.AllowInsecureHttp = true;
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "insecure_http_forbidden" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsExternalRestWithoutAuthenticationMethod()
    {
        var rig = Rig.Create();
        try
        {
            rig.External.Rest.Enabled = true;
            rig.External.Rest.AllowJwt = false;
            rig.External.Rest.AllowApiKey = false;
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "external_rest_auth" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsReverseProxyWithoutTrustedProxies()
    {
        var rig = Rig.Create();
        try
        {
            rig.Settings.ReverseProxy.Enabled = true;
            rig.Settings.ReverseProxy.KnownProxies = [];
            rig.Security.ReverseProxyTerminatesTls = true;
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "reverse_proxy_trusted" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsExampleDatabaseConnectionString()
    {
        var rig = Rig.Create();
        try
        {
            rig.Extra["History:Backend"] = "postgresql";
            rig.Extra["History:PostgresConnectionString"] = "Host=db.example.com;Database=scada;Username=scada;Password=change-me";
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "database_connection" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsUnwritableBackupAndLogPaths()
    {
        var rig = Rig.Create();
        try
        {
            var blocker = Path.Combine(rig.Root, "not-a-directory");
            File.WriteAllText(blocker, "blocked");
            rig.Settings.BackupRoot = blocker;
            rig.Settings.LogRoot = blocker;
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "backup_directory" && x.Severity == SecuritySeverity.Error);
            Assert.Contains(report.Checks, x => x.Code == "log_directory" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsMissingCertificatePath()
    {
        var rig = Rig.Create();
        try
        {
            rig.Extra["Kestrel:Certificates:Default:Path"] = Path.Combine(rig.Root, "missing.pfx");
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "certificate_path" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    [Fact]
    public void ProductionRejectsIncompleteGatewayMtls()
    {
        var rig = Rig.Create();
        try
        {
            rig.Extra["Gateway:MtlsMode"] = "Transition";
            rig.Extra["Gateway:ClientCertificateCaPath"] = "";
            var report = rig.Evaluate();
            Assert.False(report.Ready);
            Assert.Contains(report.Checks, x => x.Code == "gateway_mtls" && x.Severity == SecuritySeverity.Error);
        }
        finally { rig.Dispose(); }
    }

    private static ExternalIntegrationOptions DisabledExternal() => new()
    {
        Rest = new ExternalRestOptions { Enabled = false, AllowJwt = false, AllowApiKey = false },
        Tcp = new ExternalTcpOptions { Enabled = false },
        OpcUa = new ExternalOpcUaOptions { Enabled = false }
    };

    private static ScadaSettings CreateSettings(string root) => new()
    {
        ConfigDbPath = Path.Combine(root, "config.db"),
        RuntimeDbPath = Path.Combine(root, "runtime.db"),
        HistoryRoot = Path.Combine(root, "history"),
        BackupRoot = Path.Combine(root, "backups"),
        LogRoot = Path.Combine(root, "logs")
    };

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "scada-production-config-" + Guid.NewGuid().ToString("N"));

    private sealed class Rig : IDisposable
    {
        public string Root { get; }
        public ScadaSettings Settings { get; }
        public SecurityOptions Security { get; } = new();
        public JwtOptions Jwt { get; } = new() { Key = StrongJwt, RequireSecureCookies = true };
        public McpOptions Mcp { get; } = new() { Enabled = false };
        public ExternalIntegrationOptions External { get; } = DisabledExternal();
        public Dictionary<string, string?> Extra { get; } = new();

        private Rig(string root)
        {
            Root = root;
            Directory.CreateDirectory(root);
            Settings = CreateSettings(root);
            var secrets = Path.Combine(root, "secrets");
            Directory.CreateDirectory(secrets);
            var jwtFile = Path.Combine(secrets, DeploymentSecrets.FileName(DeploymentSecrets.JwtKey));
            File.WriteAllText(jwtFile, StrongJwt);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(jwtFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Extra["Kestrel:Endpoints:Https:Url"] = "https://0.0.0.0:5443";
            Extra["Gateway:MtlsMode"] = "Strict";
            Extra["Gateway:ClientCertificateCaPath"] = WriteDummyFile(Path.Combine(root, "gateway-ca.pem"));
            Extra["Gateway:MtlsTrustPath"] = Path.Combine(root, "gateway-mtls.json");
        }

        public static Rig Create() => new(TempRoot());

        public IConfiguration BuildConfiguration()
        {
            var values = new Dictionary<string, string?>(Extra);
            values.TryAdd("History:Backend", "sqlite");
            return Configuration(values);
        }

        public SecurityConfigurationReport Evaluate()
        {
            var config = BuildConfiguration();
            var resolver = SecretResolver.Create(config, Path.Combine(Root, "secrets"));
            return SecurityConfigurationEvaluator.Evaluate(
                false, "Production", config, resolver, Settings, Security, Jwt, new HaOptions(), Mcp,
                new AiOptions { Enabled = false }, External, temporaryJwtKey: false);
        }

        public void Dispose() => TestSqlite.TryDeleteDirectory(Root);

        private static string WriteDummyFile(string path)
        {
            File.WriteAllText(path, "test-certificate-placeholder");
            return path;
        }
    }
}
