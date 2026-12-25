using Scada.Core.Options;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Configuration;
using Scada.Server.External;
using Scada.Server.Ha;
using Scada.Server.Mcp;

namespace Scada.Server.Security;

public static class SecuritySeverity
{
    public const string Error = "Error";
    public const string Warning = "Warning";
    public const string Info = "Info";
}

public sealed record SecurityCheck(string Code, string Severity, bool Passed, string Message, string? Remediation = null);

public sealed record ServiceExposure(string Service, bool Enabled, string Policy, string Binding);

public sealed record SecurityConfigurationReport(
    string Environment,
    string ConfigurationLevel,
    DateTimeOffset EvaluatedAt,
    bool Ready,
    int ErrorCount,
    int WarningCount,
    string Transport,
    IReadOnlyList<SecurityCheck> Checks,
    IReadOnlyList<SecretDiagnostic> Secrets,
    IReadOnlyList<ServiceExposure> Services);

public sealed class SecurityConfigurationException : InvalidOperationException
{
    public IReadOnlyList<SecurityCheck> Errors { get; }

    public SecurityConfigurationException(IReadOnlyList<SecurityCheck> errors)
        : base("安全配置校验失败，共 " + errors.Count + " 项错误：" + Environment.NewLine
            + string.Join(Environment.NewLine, errors.Select(x =>
                "  - [" + x.Code + "] " + x.Message + (string.IsNullOrWhiteSpace(x.Remediation) ? "" : "；处理建议：" + x.Remediation))))
    {
        Errors = errors;
    }
}

public static class SecurityConfigurationEvaluator
{
    public static SecurityConfigurationReport Evaluate(
        bool isDevelopment,
        string environmentName,
        IConfiguration configuration,
        SecretResolver secrets,
        ScadaSettings scada,
        SecurityOptions security,
        JwtOptions jwt,
        HaOptions ha,
        McpOptions mcp,
        AiOptions ai,
        ExternalIntegrationOptions external,
        bool temporaryJwtKey)
    {
        var level = isDevelopment
            ? ConfigurationLevel.Development
            : ConfigurationLevelResolver.Resolve(environmentName);
        var production = level.IsStrict();
        var checks = new List<SecurityCheck>();
        var transport = SecurityTransportInspector.Inspect(configuration, scada, security);
        var secretDiagnostics = SecretDiagnostics.Describe(secrets);
        var jwtResolution = secrets.Resolve(DeploymentSecrets.JwtKey);
        var gateway = configuration.GetSection("Gateway").Get<GatewaySettings>() ?? new GatewaySettings();

        // JWT：长度与来源分开报告，便于一次修完。
        if (string.IsNullOrWhiteSpace(jwt.Key))
        {
            var temporaryAllowed = temporaryJwtKey && level.AllowsTemporaryJwtKey();
            checks.Add(temporaryAllowed
                ? Check("jwt_key_missing", SecuritySeverity.Warning, false, $"{level} 环境使用临时 JWT 密钥，重启后已签发令牌会失效")
                : Check("jwt_key_missing", production ? SecuritySeverity.Error : SecuritySeverity.Warning, false,
                    "未配置 Jwt:Key，生产环境禁止使用空密钥启动",
                    "设置环境变量 SCADA_SECRET_JWT_KEY（兼容 Jwt__Key），或写入受限权限的 secrets/jwt-key 文件"));
        }
        else if (System.Text.Encoding.UTF8.GetByteCount(jwt.Key) < 32)
        {
            checks.Add(Check("jwt_key_length", SecuritySeverity.Error, false,
                $"Jwt:Key 长度不足：至少 32 字节，当前 {System.Text.Encoding.UTF8.GetByteCount(jwt.Key)} 字节",
                "生成至少 32 字节的随机密钥"));
        }
        else
        {
            checks.Add(Check("jwt_key_length", SecuritySeverity.Info, true, "JWT 签名密钥长度满足要求"));
        }

        if (temporaryJwtKey)
        {
            checks.Add(level.AllowsTemporaryJwtKey()
                ? Check("jwt_key_source", SecuritySeverity.Warning, true, $"{level} 环境临时密钥不用于生产验收")
                : Check("jwt_key_temporary", SecuritySeverity.Error, false, $"{level} 环境禁止使用临时 JWT 密钥",
                    "通过受保护的持久密钥来源配置 Jwt:Key"));
        }
        else if (jwtResolution.Error is not null)
        {
            checks.Add(Check("jwt_key_source", SecuritySeverity.Error, false, "JWT 密钥来源不可用：" + jwtResolution.Error,
                "修正密钥文件权限或重新通过环境变量/密钥文件提供 Jwt:Key"));
        }
        else if (string.IsNullOrWhiteSpace(jwt.Key))
        {
            // 缺失本身已由 jwt_key_missing 报告，不重复追加来源错误。
        }
        else if (!jwtResolution.Found && !string.IsNullOrWhiteSpace(jwt.Key))
        {
            // 理论上只有测试直接构造 Options 时会走到这里；没有解析来源就不能证明来源可信。
            checks.Add(Check("jwt_key_source", SecuritySeverity.Error, false, "Jwt:Key 已填充但没有可验证的密钥来源",
                "通过 ISecretProvider、环境变量或受限权限密钥文件提供 Jwt:Key"));
        }
        else if (jwtResolution.IsProtected)
        {
            checks.Add(Check("jwt_key_source", SecuritySeverity.Info, true,
                "JWT 密钥来自受保护来源：" + jwtResolution.Source));
        }
        else if (!production || security.AllowLegacyConfigSecrets)
        {
            checks.Add(Check("jwt_key_source", SecuritySeverity.Warning, false,
                production
                    ? "JWT 密钥仍来自普通配置或命令行；已由 Security:AllowLegacyConfigSecrets 显式放行"
                    : "开发环境 JWT 密钥来自普通配置或命令行",
                production ? "迁移到环境变量或 secrets/jwt-key 后关闭该兼容开关" : null));
        }
        else
        {
            checks.Add(Check("jwt_key_source", SecuritySeverity.Error, false,
                "JWT 密钥来自普通配置或命令行，生产环境要求受保护来源",
                "迁移到环境变量 SCADA_SECRET_JWT_KEY 或 secrets/jwt-key；临时兼容可显式设置 Security:AllowLegacyConfigSecrets=true"));
        }

        var secureTransport = transport.HttpsEndpoint || transport.ReverseProxyTrusted;
        if (production && security.AllowInsecureHttp)
        {
            checks.Add(Check("insecure_http_forbidden", SecuritySeverity.Error, false,
                $"{level} 环境禁止 Security:AllowInsecureHttp=true",
                "配置 Kestrel HTTPS 端点或启用受信任反向代理终止 TLS，并删除该风险开关"));
        }
        if (!secureTransport)
        {
            if (production)
            {
                checks.Add(Check("insecure_transport", SecuritySeverity.Error, false,
                    "生产认证接口未配置 HTTPS 或受信任反向代理终止 TLS",
                    "配置 Kestrel HTTPS 端点，或启用 Scada:ReverseProxy 与 Security:ReverseProxyTerminatesTls"));
            }
            else if (security.AllowInsecureHttp)
            {
                checks.Add(Check("insecure_transport", SecuritySeverity.Warning, false,
                    $"{level} 环境认证接口运行在明文 HTTP；已由 Security:AllowInsecureHttp 显式放行",
                    "配置 HTTPS 或受信任的反向代理终止 TLS 后关闭该开关"));
            }
            else
            {
                checks.Add(Check("insecure_transport", SecuritySeverity.Warning, true,
                    $"{level} 环境未配置 HTTPS（本地开发允许，生产环境将阻断启动）"));
            }
        }
        else if (production && security.AllowInsecureHttp)
        {
            // 已在上面给出 insecure_http_forbidden；即使已配置 HTTPS，也不允许生产保留该风险开关。
        }
        else
        {
            checks.Add(Check("insecure_transport", SecuritySeverity.Info, true, "传输安全：" + transport.Description));
        }

        if (!jwt.RequireSecureCookies)
        {
            checks.Add(production
                ? Check("secure_cookie_disabled", SecuritySeverity.Error, false, "生产环境未启用 Secure Cookie",
                    "设置 Jwt:RequireSecureCookies=true 或移除显式 false 以使用生产默认值")
                : Check("secure_cookie_disabled", SecuritySeverity.Warning, false,
                    "Secure Cookie 当前关闭；在明文 HTTP 部署下浏览器不会回送 Secure Cookie，属于显式风险",
                    "使用 HTTPS 并设置 Jwt:RequireSecureCookies=true"));
        }
        else
        {
            checks.Add(Check("secure_cookie", SecuritySeverity.Info, true, "浏览器会话 Cookie 强制 Secure"));
        }

        // MCP 来源：默认只回环；显式 "*" 在诊断里给出告警。
        if (!mcp.Enabled)
        {
            checks.Add(Check("mcp_sources", SecuritySeverity.Info, true, "MCP 未启用"));
        }
        else if (mcp.AllowedCidrs.Any(x => !McpSourceGuard.IsValidRule(x)))
        {
            checks.Add(Check("mcp_sources", SecuritySeverity.Error, false, "Mcp:AllowedCidrs 含无效来源规则",
                "使用单个 IP、CIDR 或显式的 \"*\""));
        }
        else if (mcp.AllowedCidrs.Contains(McpSourceGuard.AnySource, StringComparer.Ordinal))
        {
            checks.Add(Check("mcp_sources", production ? SecuritySeverity.Error : SecuritySeverity.Warning, false,
                production ? "生产环境 MCP 禁止允许任意来源（Mcp:AllowedCidrs 含 \"*\"）" : "MCP 允许任意来源（Mcp:AllowedCidrs 含 \"*\"）",
                production ? "改为明确的回环或受控网段" : "改为明确的回环或受控网段"));
        }
        else if (mcp.AllowedCidrs.Length == 0)
        {
            checks.Add(production
                ? Check("mcp_sources", SecuritySeverity.Error, false,
                    "Mcp:Enabled=true，但生产环境未配置 Mcp:AllowedCidrs 允许网段",
                    "配置明确的回环/受控 CIDR（例如 127.0.0.1/32、::1/128），或设置 Mcp:Enabled=false")
                : Check("mcp_sources", SecuritySeverity.Info, true, "MCP 允许来源：仅本机回环"));
        }
        else
        {
            var sources = string.Join(",", mcp.AllowedCidrs);
            checks.Add(Check("mcp_sources", SecuritySeverity.Info, true, "MCP 允许来源：" + sources));
        }

        // 主备安全：对等 HTTPS、密钥来源与轮换、第三方见证和目录权限；规则同时用于启动门与预检。
        checks.AddRange(HaSecurityInspector.Inspect(ha, scada, secrets, security, production));

        if (external.Rest.DefaultRateLimitPerMinute is < 1 or > 100_000)
            checks.Add(Check("external_rest_rate_limit", SecuritySeverity.Error, false, "External:Rest:DefaultRateLimitPerMinute 超出 1～100000",
                "修正限流配置"));

        checks.AddRange(ProductionConfigurationValidator.EvaluateAdditional(
            level, configuration, scada, security, jwt, gateway, mcp, external));

        if (external.Tcp.Enabled && !external.Tcp.Tls && external.Tcp.IpAllowlist.Length > 0)
        {
            checks.Add(Check("external_tcp_tls", SecuritySeverity.Warning, false,
                "对外 TCP 已启用但未启用 TLS；API Key 会以明文穿过网络",
                "设置 External:Tcp:Tls=true 并配置证书，或仅绑定受控回环地址"));
        }

        var exposures = new List<ServiceExposure>
        {
            new("REST", external.Rest.Enabled, external.Rest.AllowJwt ? "API Key / JWT + scope" : "API Key + scope",
                external.Rest.Enabled ? transport.ListenSummary : "已关闭（/api/v1 不注册）"),
            new("MCP", mcp.Enabled, mcp.AllowedCidrs.Length == 0 ? "仅回环 + 工具授权" : "来源白名单 + 工具授权",
                mcp.Enabled ? transport.ListenSummary : "已关闭"),
            new("AI", ai.Enabled, "API Key / JWT + 只读/区域/总量限制", ai.Enabled ? transport.ListenSummary : "已关闭"),
            new("OPC UA", external.OpcUa.Enabled, external.OpcUa.AllowAnonymous ? "允许匿名" : "禁止匿名 + 安全策略",
                external.OpcUa.Enabled ? external.OpcUa.EndpointUrl : "已关闭"),
            new("TCP", external.Tcp.Enabled, external.Tcp.IpAllowlist.Length == 0 ? "白名单为空（拒绝全部）" : "IP 白名单 + API Key scope",
                external.Tcp.Enabled ? $"{external.Tcp.ListenAddress}:{external.Tcp.Port} tls={external.Tcp.Tls}" : "已关闭")
        };

        var errors = checks.Count(x => x.Severity == SecuritySeverity.Error);
        var warnings = checks.Count(x => x.Severity == SecuritySeverity.Warning);
        return new SecurityConfigurationReport(environmentName, level.ToString(), DateTimeOffset.UtcNow, errors == 0, errors, warnings,
            transport.Description, checks, secretDiagnostics, exposures);
    }

    private static SecurityCheck Check(string code, string severity, bool passed, string message, string? remediation = null) =>
        new(code, severity, passed, message, remediation);
}

internal sealed record TransportSecurityAssessment(bool HttpsEndpoint, bool ReverseProxyTrusted, bool InsecureAllowed,
    IReadOnlyList<string> Urls)
{
    public bool Protected => HttpsEndpoint || ReverseProxyTrusted || InsecureAllowed;
    public string Description => HttpsEndpoint ? "Kestrel HTTPS" : ReverseProxyTrusted ? "受信任反向代理终止 TLS"
        : InsecureAllowed ? "明文 HTTP（显式风险开关）" : "明文 HTTP";
    public string ListenSummary => Urls.Count == 0 ? "默认监听" : string.Join(",", Urls);
}

internal static class SecurityTransportInspector
{
    public static TransportSecurityAssessment Inspect(IConfiguration configuration, ScadaSettings scada, SecurityOptions security)
    {
        var urls = new List<string>();
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint["Url"];
            if (!string.IsNullOrWhiteSpace(url)) urls.Add(url.Trim());
        }
        var raw = configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        if (!string.IsNullOrWhiteSpace(raw))
            urls.AddRange(raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (urls.Count == 0) urls.Add("http://localhost:5000");
        var https = urls.Any(x => x.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        var trustedProxy = security.ReverseProxyTerminatesTls && scada.ReverseProxy.Enabled
            && scada.ReverseProxy.KnownProxies.Length > 0;
        return new TransportSecurityAssessment(https, trustedProxy, security.AllowInsecureHttp, urls.Distinct().ToArray());
    }
}
