namespace Scada.Server.Security;

/// <summary>
/// 部署期安全策略（节 "Security"）。这些开关只影响部署安全姿态，不改变业务配置或设备凭据格式。
/// </summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>
    /// 仅允许 Development/Test 使用明文 HTTP 的显式风险开关。Staging/Production 设为 true
    /// 会在启动阶段直接失败；开发/测试环境仍应优先配置 HTTPS。
    /// </summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>
    /// 反向代理终止 TLS 的明确声明。只有同时启用 <c>Scada:ReverseProxy</c> 并配置可信代理时才生效；
    /// 不能仅凭请求头判断，因为伪造的 X-Forwarded-Proto 不能作为启动期安全证据。
    /// </summary>
    public bool ReverseProxyTerminatesTls { get; set; }

    /// <summary>
    /// 兼容旧部署的迁移开关：允许 Jwt:Key 继续来自普通配置/命令行。默认关闭，
    /// 生产环境推荐迁移到环境变量或受保护密钥文件后再关闭。
    /// </summary>
    public bool AllowLegacyConfigSecrets { get; set; }

    /// <summary>密钥文件目录；相对路径以数据目录为基准，默认 secrets。</summary>
    public string? SecretsDirectory { get; set; }
}
