using System.Net;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Options;
using Scada.Server.Auth;
using Scada.Server.Mcp;
using Scada.Server.Security;

namespace Scada.Server.Configuration;

/// <summary>
/// 生产配置启动校验服务。作为 HostedService 在宿主启动阶段再次确认安全配置报告；
/// 更早的评估在 Program/AddScadaSecurity 中完成，避免等到首个请求或登录时才暴露配置错误。
/// </summary>
public sealed class ProductionConfigurationValidator(
    IServiceProvider services,
    IHostEnvironment environment,
    ILogger<ProductionConfigurationValidator> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var level = ConfigurationLevelResolver.Resolve(environment.EnvironmentName);
        var report = services.GetRequiredService<SecurityConfigurationReport>();
        if (level.IsStrict() && !report.Ready)
        {
            var errors = report.Checks.Where(x => x.Severity == SecuritySeverity.Error).ToArray();
            var message = new SecurityConfigurationException(errors).Message;
            logger.LogCritical("配置等级 {Level} 启动校验失败：{Errors}", level, message);
            Console.Error.WriteLine($"[startup] 配置校验失败（{level}）：{Environment.NewLine}{message}");
            throw new SecurityConfigurationException(errors);
        }

        logger.LogInformation(
            "配置等级 {Level}（{Environment}）校验通过：错误 {Errors} 项，告警 {Warnings} 项；传输：{Transport}",
            level, environment.EnvironmentName, report.ErrorCount, report.WarningCount, report.Transport);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// 追加 P0-2 生产配置门禁检查。与既有认证/传输/HA 检查合并后统一输出，
    /// 让一次启动即可看到完整错误列表和修复建议。
    /// </summary>
    public static IReadOnlyList<SecurityCheck> EvaluateAdditional(
        ConfigurationLevel level,
        IConfiguration configuration,
        ScadaSettings scada,
        SecurityOptions security,
        JwtOptions jwt,
        GatewaySettings gateway,
        McpOptions mcp,
        ExternalIntegrationOptions external)
    {
        var checks = new List<SecurityCheck>();
        var strict = level.IsStrict();

        if (external.Rest.Enabled && !external.Rest.AllowJwt && !external.Rest.AllowApiKey)
        {
            checks.Add(new("external_rest_auth", SecuritySeverity.Error, false,
                "External:Rest 已启用，但 AllowJwt 与 AllowApiKey 均为 false，未配置认证方式",
                "启用 External:Rest:AllowApiKey（推荐）或 External:Rest:AllowJwt，或关闭 External:Rest:Enabled"));
        }
        else if (external.Rest.Enabled)
        {
            var methods = new List<string>();
            if (external.Rest.AllowApiKey) methods.Add("API Key");
            if (external.Rest.AllowJwt) methods.Add("JWT");
            checks.Add(new("external_rest_auth", SecuritySeverity.Info, true,
                "外部 REST 认证方式：" + string.Join(" / ", methods)));
        }

        CheckReverseProxy(checks, scada, security);
        CheckDatabaseConfiguration(checks, configuration, scada, strict);
        if (strict)
        {
            CheckConfiguredDirectory(checks, "backup_directory", "备份目录", scada.BackupRoot, scada, "backups");
            CheckConfiguredDirectory(checks, "log_directory", "日志目录", scada.LogRoot, scada, "logs");
            CheckCertificatePaths(checks, configuration, scada, external, gateway);
            CheckGatewayMtls(checks, scada, gateway, level);
        }

        return checks;
    }

    private static void CheckReverseProxy(List<SecurityCheck> checks, ScadaSettings scada, SecurityOptions security)
    {
        var reverseProxy = scada.ReverseProxy;
        if (reverseProxy.Enabled)
        {
            var proxies = reverseProxy.KnownProxies ?? [];
            if (proxies.Length == 0)
            {
                checks.Add(new("reverse_proxy_trusted", SecuritySeverity.Error, false,
                    "Scada:ReverseProxy:Enabled=true，但 KnownProxies 为空，无法确认可信代理",
                    "在 Scada:ReverseProxy:KnownProxies 中列出反向代理 IP"));
            }
            else
            {
                var invalid = proxies.Where(x => !IPAddress.TryParse(x?.Trim(), out _)).ToArray();
                checks.Add(invalid.Length == 0
                    ? new("reverse_proxy_trusted", SecuritySeverity.Info, true,
                        $"反向代理可信地址：{string.Join(",", proxies.Select(x => x.Trim()))}")
                    : new("reverse_proxy_trusted", SecuritySeverity.Error, false,
                        $"Scada:ReverseProxy:KnownProxies 含无效地址：{string.Join(",", invalid)}",
                        "只填写 IPv4/IPv6 地址"));
            }
        }
        else if (security.ReverseProxyTerminatesTls)
        {
            checks.Add(new("reverse_proxy_trusted", SecuritySeverity.Error, false,
                "Security:ReverseProxyTerminatesTls=true，但 Scada:ReverseProxy:Enabled=false 或未配置可信代理",
                "启用 Scada:ReverseProxy 并在 KnownProxies 中配置代理地址"));
        }
    }

    private static void CheckDatabaseConfiguration(List<SecurityCheck> checks, IConfiguration configuration,
        ScadaSettings scada, bool strict)
    {
        var backend = (configuration["History:Backend"] ?? "sqlite").Trim().ToLowerInvariant();
        if (backend is not ("sqlite" or "postgresql"))
        {
            checks.Add(new("history_backend", SecuritySeverity.Error, false,
                $"History:Backend 不受支持：{backend}（仅支持 sqlite 或 postgresql）",
                "修正 History:Backend"));
        }
        else if (backend == "postgresql")
        {
            var connection = configuration["History:PostgresConnectionString"];
            if (string.IsNullOrWhiteSpace(connection))
            {
                checks.Add(new("database_connection", SecuritySeverity.Error, false,
                    "History:Backend=postgresql 但未配置 History:PostgresConnectionString",
                    "通过 SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING 或受限权限密钥文件提供真实连接串"));
            }
            else if (LooksLikeExampleValue(connection))
            {
                checks.Add(new("database_connection", SecuritySeverity.Error, false,
                    "History:PostgresConnectionString 仍使用示例或占位值",
                    "填写现场真实 PostgreSQL 连接串，并从受保护来源注入"));
            }
            else
            {
                checks.Add(new("database_connection", SecuritySeverity.Info, true, "PostgreSQL 连接串已配置"));
            }
        }

        foreach (var (name, value) in new[]
                 {
                     ("Scada:ConfigDbPath", scada.ConfigDbPath),
                     ("Scada:RuntimeDbPath", scada.RuntimeDbPath),
                     ("Scada:HistoryRoot", scada.HistoryRoot)
                 })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                if (name == "Scada:ConfigDbPath" && strict)
                    checks.Add(new("database_path", SecuritySeverity.Error, false, "Scada:ConfigDbPath 不能为空",
                        "配置可写的数据目录路径"));
                continue;
            }
            if (LooksLikeExampleValue(value) || (name != "Scada:HistoryRoot" && value.Contains(":memory:", StringComparison.OrdinalIgnoreCase) && strict))
            {
                checks.Add(new("database_path", SecuritySeverity.Error, false,
                    $"{name} 使用了示例/占位/内存数据库值：{value}",
                    "改为现场持久化数据文件路径"));
            }
        }
    }

    private static bool LooksLikeExampleValue(string value)
    {
        return Regex.IsMatch(value,
            @"(?i)(example|sample|changeme|change[-_ ]?me|your[-_ ]|placeholder|path[/\\]to|<[^>]+>|\.\.\.|请修改|示例|待填写)");
    }

    private static void CheckConfiguredDirectory(List<SecurityCheck> checks, string code, string label,
        string? configured, ScadaSettings scada, string fallback)
    {
        try
        {
            CheckWritableDirectory(checks, code, label, ResolvePath(configured, scada, fallback));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{label}路径无效：{configured}（{ex.Message}）",
                $"将 {label} 指向可写目录"));
        }
    }

    private static void CheckWritableDirectory(List<SecurityCheck> checks, string code, string label, string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{label}路径实际是文件而不是目录：{full}",
                $"将 {label} 指向可写目录"));
            return;
        }

        var probeRoot = full;
        while (!Directory.Exists(probeRoot))
        {
            var parent = Path.GetDirectoryName(probeRoot);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probeRoot, StringComparison.Ordinal)) break;
            probeRoot = parent;
        }
        if (!Directory.Exists(probeRoot))
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{label}路径不存在且找不到可写父目录：{full}",
                "为服务账号创建并授权目录"));
            return;
        }

        var probeFile = Path.Combine(probeRoot, $".scada-write-probe-{Guid.NewGuid():N}");
        try
        {
            using (var stream = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                stream.WriteByte(0);
            try { if (File.Exists(probeFile)) File.Delete(probeFile); } catch (IOException) { }
            checks.Add(new(code, SecuritySeverity.Info, true, $"{label}可写：{full}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{label}不可写：{full}（{ex.Message}）",
                "授予服务账号写权限并重新检查磁盘/挂载点"));
        }
        catch (SecurityException ex)
        {
            checks.Add(new(code, SecuritySeverity.Error, false, $"{label}不可写：{full}（{ex.Message}）",
                "授予服务账号写权限并重新检查磁盘/挂载点"));
        }
    }

    private static string ResolvePath(string? configured, ScadaSettings scada, string fallback)
    {
        var value = string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();
        if (Path.IsPathRooted(value)) return Path.GetFullPath(value);
        var dataDir = Path.GetDirectoryName(Path.GetFullPath(string.IsNullOrWhiteSpace(scada.ConfigDbPath) ? "scada.db" : scada.ConfigDbPath));
        return Path.GetFullPath(Path.Combine(dataDir ?? AppContext.BaseDirectory, value));
    }

    private static void CheckCertificatePaths(List<SecurityCheck> checks, IConfiguration configuration,
        ScadaSettings scada, ExternalIntegrationOptions external, GatewaySettings gateway)
    {
        void CheckFile(string code, string label, string? path, bool required = false)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                if (required)
                    checks.Add(new(code, SecuritySeverity.Error, false, $"{label}未配置路径", "配置有效的证书文件路径"));
                return;
            }
            try
            {
                var full = Path.GetFullPath(path.Trim());
                checks.Add(File.Exists(full)
                    ? new(code, SecuritySeverity.Info, true, $"{label}存在：{full}")
                    : new(code, SecuritySeverity.Error, false, $"{label}不存在：{full}", "放置证书文件或修正路径后重启"));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                checks.Add(new(code, SecuritySeverity.Error, false, $"{label}路径无效：{path}（{ex.Message}）",
                    "修正证书路径"));
            }
        }

        CheckFile("certificate_path", "Kestrel 默认证书", configuration["Kestrel:Certificates:Default:Path"]);
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
            CheckFile("certificate_path", $"Kestrel 端点 {endpoint.Key} 证书", endpoint.GetSection("Certificate")["Path"]);

        if (external.Tcp.Enabled && external.Tcp.Tls)
            CheckFile("certificate_path", "对外 TCP TLS 证书", external.Tcp.TlsCertPath, required: true);
        if (external.OpcUa.Enabled && !string.IsNullOrWhiteSpace(external.OpcUa.ServerCertPath))
            CheckFile("certificate_path", "OPC UA 服务器证书", external.OpcUa.ServerCertPath);
        if (!string.IsNullOrWhiteSpace(scada.ReportSigningCertPath))
            CheckFile("certificate_path", "报表签名证书", scada.ReportSigningCertPath);

        if (!string.IsNullOrWhiteSpace(gateway.ClientCertificateCaPath))
            CheckFile("certificate_path", "网关客户端证书 CA", gateway.ClientCertificateCaPath);
        if (!string.IsNullOrWhiteSpace(gateway.RevocationListPath))
            CheckFile("certificate_path", "网关吊销列表", gateway.RevocationListPath);
    }

    private static void CheckGatewayMtls(List<SecurityCheck> checks, ScadaSettings scada, GatewaySettings gateway, ConfigurationLevel level)
    {
        var errors = new List<string>();
        if (gateway.AllowLoopbackHttp)
            errors.Add("Gateway:AllowLoopbackHttp 在生产环境必须为 false");
        if (gateway.MtlsMode != GatewayMtlsMode.Strict)
            errors.Add("Gateway:MtlsMode 必须为 Strict（不允许令牌回退）");
        if (string.IsNullOrWhiteSpace(gateway.ClientCertificateCaPath))
            errors.Add("Gateway:ClientCertificateCaPath 不能为空");
        if (string.IsNullOrWhiteSpace(gateway.MtlsTrustPath))
            errors.Add("Gateway:MtlsTrustPath 不能为空");
        if (gateway.TrustProxyClientCert &&
            (!scada.ReverseProxy.Enabled || scada.ReverseProxy.KnownProxies.Length == 0))
            errors.Add("Gateway:TrustProxyClientCert=true 时必须启用 Scada:ReverseProxy 并配置 KnownProxies");

        if (errors.Count > 0)
        {
            checks.Add(new("gateway_mtls", SecuritySeverity.Error, false,
                $"{level} 环境网关 mTLS 配置不完整：{string.Join("；", errors)}",
                "按 appsettings.Production.example.json 配置 Gateway:MtlsMode=Strict、客户端 CA 路径与可信代理"));
        }
        else
        {
            checks.Add(new("gateway_mtls", SecuritySeverity.Info, true, "网关 mTLS 配置完整（Strict + 客户端 CA）"));
        }
    }
}
