namespace Scada.Server.Mcp;

/// <summary>
/// AI / MCP 调用的四类能力分级。等级只升不降：
/// ReadOnly（只读查询）→ Analysis（分析诊断）→ Configuration（配置与记录）→ Control（现场控制）。
/// </summary>
public enum McpTier
{
    /// <summary>只读：只读取本站点数据，不推导、不改状态、不调用任何写接口。</summary>
    ReadOnly = 0,
    /// <summary>分析：基于只读数据做诊断、统计、预检；不得修改配置或现场。</summary>
    Analysis = 1,
    /// <summary>配置：维护生产记录、主数据与工程组态；需配置类授权与两步确认，不得触达现场控制。</summary>
    Configuration = 2,
    /// <summary>控制：写测点、顺控、配方、挂牌、报警处置等；需 FieldControl 授权、区域权限与控制确认。</summary>
    Control = 3
}

/// <summary>
/// 全量工具的能力分级目录与不变量守卫。
/// 分类是静态且显式的：新增工具若未登记，TierOf 按最严格的 Control 处理（fail-closed），
/// 完整性与「工具属性 ↔ 分级 ↔ 授权项」的一致性由 McpTierGovernanceTests 对反射结果逐条断言。
/// </summary>
public static class McpToolTiers
{
    public static readonly IReadOnlySet<string> ReadOnlyTools = new HashSet<string>(StringComparer.Ordinal)
    {
        // McpQueryTools
        "search_tags", "get_device_status", "get_realtime", "query_history", "query_alarms",
        // McpGovernanceTools
        "query_health", "get_alarm_summary", "list_alarm_rules", "get_alarm_timeline",
        "get_gateway_overview", "list_areas", "query_audit_log", "get_operations_context",
        // McpProductionQueryTools
        "list_production_catalog", "query_oee", "query_downtimes", "query_traceability",
        "query_report", "list_report_runs", "read_report_run"
    };

    public static readonly IReadOnlySet<string> AnalysisTools = new HashSet<string>(StringComparer.Ordinal)
    {
        // McpAnalysisTools
        "analyze_alarms", "analyze_history", "query_aggregates", "get_collector_diagnostics",
        // McpFaultDiagnosisTools（含 AI 诊断闭环）
        "diagnose_downtime", "diagnose_output", "diagnose_alarms", "diagnose_device_communication",
        "diagnose_parameter_correlation", "suggest_maintenance", "generate_daily_report", "ask_fault_diagnosis",
        // McpControlTools 中的只读预检：只做可行性分析，不执行控制
        "check_tag_write", "check_recipe_download"
    };

    public static readonly IReadOnlySet<string> ConfigurationTools = new HashSet<string>(StringComparer.Ordinal)
    {
        // McpProductionWriteTools
        "confirm_downtime", "save_report_template", "generate_report",
        // McpMasterDataTools
        "create_area", "update_area", "delete_area", "create_device", "update_device", "delete_device",
        "create_tag", "update_tag", "delete_tag", "create_alarm_rule", "update_alarm_rule", "delete_alarm_rule",
        // McpConfigurationTools
        "create_screen", "save_screen_draft", "publish_screen", "save_hmi_layout", "publish_hmi_layout",
        "save_object_template", "publish_object_template"
    };

    public static readonly IReadOnlySet<string> ControlTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "acknowledge_alarm", "annotate_alarm", "shelve_alarm_rule", "unshelve_alarm_rule",
        "write_tag_value", "write_tag_text", "start_control_sequence", "abort_control_sequence",
        "apply_recipe", "set_device_control_mode", "place_control_lockout", "remove_control_lockout",
        "reconnect_device"
    };

    public static readonly IReadOnlyDictionary<string, McpTier> Tiers = BuildTiers();

    private static Dictionary<string, McpTier> BuildTiers()
    {
        var map = new Dictionary<string, McpTier>(StringComparer.Ordinal);
        foreach (var name in ReadOnlyTools) Add(name, McpTier.ReadOnly);
        foreach (var name in AnalysisTools) Add(name, McpTier.Analysis);
        foreach (var name in ConfigurationTools) Add(name, McpTier.Configuration);
        foreach (var name in ControlTools) Add(name, McpTier.Control);
        return map;

        void Add(string name, McpTier tier)
        {
            if (!map.TryAdd(name, tier))
                throw new InvalidOperationException($"MCP 工具被重复分级：{name}（{Describe(map[name])} / {Describe(tier)}）");
        }
    }

    /// <summary>未知工具按 Control 处理，避免新工具未登记时悄悄落入只读白名单。</summary>
    public static McpTier TierOf(string? tool) =>
        tool is not null && Tiers.TryGetValue(tool, out var tier) ? tier : McpTier.Control;

    public static string Describe(McpTier tier) => tier switch
    {
        McpTier.ReadOnly => "read-only",
        McpTier.Analysis => "analysis",
        McpTier.Configuration => "configuration",
        McpTier.Control => "control",
        _ => "unknown"
    };

    public static bool IsWriteTier(McpTier tier) => tier is McpTier.Configuration or McpTier.Control;

    /// <summary>
    /// 调用前硬守卫：分级与授权项必须严格一致，且写授权不得越级。
    /// 这是独立于「调用方是否持有授权」的不变量检查——即使给某把密钥开了全部写授权，
    /// 只读/分析工具也绝不会因此获得写接口调用能力，分析工具也绝不能修改配置或现场。
    /// </summary>
    public static void ValidateInvocation(string? tool, McpAuthorizationItem required, McpAuthorizationItem granted)
    {
        var tier = TierOf(tool);
        switch (tier)
        {
            case McpTier.ReadOnly:
            case McpTier.Analysis:
                if (required != McpAuthorizationItem.None)
                    throw Denied($"{Describe(tier)} tier tools cannot invoke write APIs: {tool}");
                break;
            case McpTier.Configuration:
                if (required is not (McpAuthorizationItem.ProductionRecordWrite
                    or McpAuthorizationItem.MasterDataWrite or McpAuthorizationItem.EngineeringPublish))
                    throw Denied($"configuration tier requires a configuration authorization item: {tool}");
                break;
            case McpTier.Control:
                if (required != McpAuthorizationItem.FieldControl)
                    throw Denied($"control tier requires field-control authorization: {tool}");
                break;
            default:
                throw Denied($"unknown capability tier for tool: {tool}");
        }
        if (required != McpAuthorizationItem.None && (granted & required) != required)
            throw Denied($"Caller is not authorized for {McpAuthorization.Describe(required)}; this change was not performed.");
    }

    /// <summary>变更管道入口兜底：只读/分析工具不得进入预览或确认流程。</summary>
    public static void AssertChangeEligible(string tool)
    {
        if (!IsWriteTier(TierOf(tool)))
            throw Denied($"{Describe(TierOf(tool))} tier tools cannot enter the change pipeline: {tool}");
    }

    private static McpToolException Denied(string message) => new(McpErrorCodes.Forbidden, message);
}
