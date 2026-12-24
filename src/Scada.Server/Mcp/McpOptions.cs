namespace Scada.Server.Mcp;

public sealed class McpOptions
{
    public bool Enabled { get; set; } = true;
    public int RequestsPerMinute { get; set; } = 120;

    /// <summary>
    /// 允许访问 MCP 端点的来源网段（CIDR 或单个地址）。为空表示只允许本机回环；
    /// 只有显式写 "*" 才表示不限制来源，且仅应在明确可控的网络上使用。
    /// </summary>
    public string[] AllowedCidrs { get; set; } = [];

    /// <summary>
    /// 本 MCP 端点所属站点标识；未配置时回退 Scada:SiteName。
    /// 跨站点请求（X-Scada-Site 或工具参数 siteId/site 指向其他站点）一律拒绝，
    /// 且每次调用审计都记录该站点范围。
    /// </summary>
    public string? SiteId { get; set; }

    /// <summary>
    /// 允许现场控制（写测点、顺控、配方下发、挂牌、设备重连、报警确认/标注/暂挂、控制模式）。
    /// 默认关闭；打开时必须同时指定 <see cref="ControlUser"/>，写操作按该用户的区域权限执行。
    /// 持有外部 API 密钥的调用方还需该密钥带有 <c>McpFieldControl</c> 授权项。
    /// </summary>
    public bool AllowControlWrites { get; set; }

    /// <summary>
    /// 控制写所代表的站内用户名。只使用该用户的区域权限，审计身份仍是 mcp:lan。
    /// <see cref="AllowControlWrites"/> 为 true 时不能为空。
    /// </summary>
    public string? ControlUser { get; set; }

    /// <summary>
    /// 允许无名调用方（未携带 API 密钥）修改生产记录：停机确认、报表模板、报表生成。
    /// 与主数据、工程发布、现场控制分开授权；API 密钥调用方按密钥的授权项单独判定。
    /// </summary>
    public bool AllowProductionRecordWrites { get; set; }

    /// <summary>允许无名调用方修改主数据：区域、设备、测点、报警规则。</summary>
    public bool AllowMasterDataWrites { get; set; }

    /// <summary>允许无名调用方修改/发布工程组态：画面、HMI 布局、对象模板。</summary>
    public bool AllowEngineeringPublishes { get; set; }

    /// <summary>
    /// 旧版合并开关：等价于同时打开 <see cref="AllowProductionRecordWrites"/>、
    /// <see cref="AllowMasterDataWrites"/> 与 <see cref="AllowEngineeringPublishes"/>。
    /// 仅为兼容既有部署保留，新部署应使用三个独立开关或按调用方发放带授权项的 API 密钥。
    /// </summary>
    public bool AllowConfigurationWrites { get; set; }

    public const int DefaultPreviewTtlSeconds = 300;

    /// <summary>
    /// 预览确认令牌的有效期（秒）。变更工具第一次调用返回影响与差异预览，
    /// 第二次携带 confirmToken 的调用必须在有效期内、由同一调用方、针对同一对象版本确认。
    /// </summary>
    public int PreviewTtlSeconds { get; set; } = DefaultPreviewTtlSeconds;

    /// <summary>
    /// 审计落库的最长等待（毫秒）。0 表示只入队不等待：数据库抖动时不会拖慢工具响应，
    /// 代价是客户端收到响应时审计可能尚未落库。
    /// </summary>
    public int AuditFlushTimeoutMs { get; set; } = 5000;
}