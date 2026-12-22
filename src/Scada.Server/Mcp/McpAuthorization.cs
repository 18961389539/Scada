using Scada.Core.Entities;
using Scada.Server.External;

namespace Scada.Server.Mcp;

// 写操作的四项独立授权。工具按授权项注册在目录里：tools/list 只展示调用方已获授权的写工具，
// 直接调用未授权工具也会在执行前被拒绝（forbidden），而不是依赖模型自觉。
[Flags]
public enum McpAuthorizationItem
{
    None = 0,
    /// <summary>生产记录写：停机确认、报表模板维护、报表生成。</summary>
    ProductionRecordWrite = 1,
    /// <summary>主数据修改：区域、设备、测点、报警规则。</summary>
    MasterDataWrite = 2,
    /// <summary>工程发布：画面、HMI 布局、对象模板的草稿与发布。</summary>
    EngineeringPublish = 4,
    /// <summary>现场控制：写值、顺控、配方、挂牌、重连、报警处置与模式。</summary>
    FieldControl = 8,
    All = ProductionRecordWrite | MasterDataWrite | EngineeringPublish | FieldControl
}

public static class McpAuthorization
{
    public static readonly IReadOnlyDictionary<string, McpAuthorizationItem> ChangeTools =
        new Dictionary<string, McpAuthorizationItem>(StringComparer.Ordinal)
        {
            // 生产记录写
            ["confirm_downtime"] = McpAuthorizationItem.ProductionRecordWrite,
            ["save_report_template"] = McpAuthorizationItem.ProductionRecordWrite,
            ["generate_report"] = McpAuthorizationItem.ProductionRecordWrite,
            // 主数据修改
            ["create_area"] = McpAuthorizationItem.MasterDataWrite,
            ["update_area"] = McpAuthorizationItem.MasterDataWrite,
            ["delete_area"] = McpAuthorizationItem.MasterDataWrite,
            ["create_device"] = McpAuthorizationItem.MasterDataWrite,
            ["update_device"] = McpAuthorizationItem.MasterDataWrite,
            ["delete_device"] = McpAuthorizationItem.MasterDataWrite,
            ["create_tag"] = McpAuthorizationItem.MasterDataWrite,
            ["update_tag"] = McpAuthorizationItem.MasterDataWrite,
            ["delete_tag"] = McpAuthorizationItem.MasterDataWrite,
            ["create_alarm_rule"] = McpAuthorizationItem.MasterDataWrite,
            ["update_alarm_rule"] = McpAuthorizationItem.MasterDataWrite,
            ["delete_alarm_rule"] = McpAuthorizationItem.MasterDataWrite,
            // 工程发布
            ["create_screen"] = McpAuthorizationItem.EngineeringPublish,
            ["save_screen_draft"] = McpAuthorizationItem.EngineeringPublish,
            ["publish_screen"] = McpAuthorizationItem.EngineeringPublish,
            ["save_hmi_layout"] = McpAuthorizationItem.EngineeringPublish,
            ["publish_hmi_layout"] = McpAuthorizationItem.EngineeringPublish,
            ["save_object_template"] = McpAuthorizationItem.EngineeringPublish,
            ["publish_object_template"] = McpAuthorizationItem.EngineeringPublish,
            // 现场控制
            ["acknowledge_alarm"] = McpAuthorizationItem.FieldControl,
            ["annotate_alarm"] = McpAuthorizationItem.FieldControl,
            ["shelve_alarm_rule"] = McpAuthorizationItem.FieldControl,
            ["unshelve_alarm_rule"] = McpAuthorizationItem.FieldControl,
            ["write_tag_value"] = McpAuthorizationItem.FieldControl,
            ["write_tag_text"] = McpAuthorizationItem.FieldControl,
            ["start_control_sequence"] = McpAuthorizationItem.FieldControl,
            ["abort_control_sequence"] = McpAuthorizationItem.FieldControl,
            ["apply_recipe"] = McpAuthorizationItem.FieldControl,
            ["set_device_control_mode"] = McpAuthorizationItem.FieldControl,
            ["place_control_lockout"] = McpAuthorizationItem.FieldControl,
            ["remove_control_lockout"] = McpAuthorizationItem.FieldControl,
            ["reconnect_device"] = McpAuthorizationItem.FieldControl
        };

    public static McpAuthorizationItem RequiredFor(string? tool) =>
        tool is not null && ChangeTools.TryGetValue(tool, out var item) ? item : McpAuthorizationItem.None;

    public static bool IsChangeTool(string? tool) => RequiredFor(tool) != McpAuthorizationItem.None;

    public static string Describe(McpAuthorizationItem item) => item switch
    {
        McpAuthorizationItem.None => "none",
        McpAuthorizationItem.ProductionRecordWrite => "production-record-write",
        McpAuthorizationItem.MasterDataWrite => "master-data-write",
        McpAuthorizationItem.EngineeringPublish => "engineering-publish",
        McpAuthorizationItem.FieldControl => "field-control",
        _ => string.Join("+", Enum.GetValues<McpAuthorizationItem>()
            .Where(flag => flag is not (McpAuthorizationItem.None or McpAuthorizationItem.All) && item.HasFlag(flag))
            .Select(Describe))
    };

    // 无名调用方（未携带 API 密钥）使用全局开关；旧版 AllowConfigurationWrites 只覆盖三类非控制写。
    public static McpAuthorizationItem GlobalScopes(McpOptions options)
    {
        var scopes = McpAuthorizationItem.None;
        if (options.AllowConfigurationWrites || options.AllowProductionRecordWrites)
            scopes |= McpAuthorizationItem.ProductionRecordWrite;
        if (options.AllowConfigurationWrites || options.AllowMasterDataWrites)
            scopes |= McpAuthorizationItem.MasterDataWrite;
        if (options.AllowConfigurationWrites || options.AllowEngineeringPublishes)
            scopes |= McpAuthorizationItem.EngineeringPublish;
        if (options.AllowControlWrites) scopes |= McpAuthorizationItem.FieldControl;
        return scopes;
    }

    // API 密钥的授权项严格映射，不把 ExternalApiScope.Write/All 混入 MCP 写权限。
    public static McpAuthorizationItem FromExternalScopes(ExternalApiScope scopes)
    {
        var items = McpAuthorizationItem.None;
        if (scopes.HasFlag(ExternalApiScope.McpProductionRecordWrite)) items |= McpAuthorizationItem.ProductionRecordWrite;
        if (scopes.HasFlag(ExternalApiScope.McpMasterDataWrite)) items |= McpAuthorizationItem.MasterDataWrite;
        if (scopes.HasFlag(ExternalApiScope.McpEngineeringPublish)) items |= McpAuthorizationItem.EngineeringPublish;
        if (scopes.HasFlag(ExternalApiScope.McpFieldControl)) items |= McpAuthorizationItem.FieldControl;
        return items;
    }

    public static IReadOnlyList<string> ScopeNames(McpAuthorizationItem items) =>
        Enum.GetValues<McpAuthorizationItem>()
            .Where(flag => flag is not (McpAuthorizationItem.None or McpAuthorizationItem.All) && items.HasFlag(flag))
            .Select(Describe)
            .ToArray();
}

// 一次 MCP 请求的外部调用方身份：API 密钥（按密钥授权项）或无名来源（按全局开关）。
// 审计保留外部调用方与站内执行身份 mcp:lan 两条线；预览令牌绑定 StableId（含密钥主键），
// 所以撤销后重建同名密钥也不会继承旧预览。
public sealed class McpCallerIdentity
{
    public const string ItemKey = "scada.mcp.caller";

    private McpCallerIdentity(string name, int? keyId, string address, McpAuthorizationItem scopes,
        ExternalApiScope externalScopes, int[]? areaIds)
    {
        Name = name;
        KeyId = keyId;
        Address = address;
        Scopes = scopes;
        ExternalScopes = externalScopes;
        AreaIds = areaIds;
    }

    public string Name { get; }
    public int? KeyId { get; }
    public string Address { get; }
    public McpAuthorizationItem Scopes { get; }
    // 外部 API 密钥的读取范围与区域限制（用于故障诊断工具沿用与 HTTP 相同的用户/密钥权限，不得绕过）。
    // AreaIds 三态：null=未限定区域（全厂）；非空=仅这些区域；空数组=密钥区域配置损坏（无任何区域授权）。
    public ExternalApiScope ExternalScopes { get; }
    public int[]? AreaIds { get; }
    public bool Authenticated => KeyId is not null;

    public string ExternalCaller => Authenticated ? $"apikey:{Name}#{KeyId}" : "anonymous";
    public string StableId => Authenticated ? $"key:{KeyId}:{Name}" : $"anonymous:{Address}";
    public string SourceLabel => Authenticated ? ExternalCaller : $"anonymous:{Address}";

    public static McpCallerIdentity Anonymous(string address, McpAuthorizationItem scopes,
        ExternalApiScope externalScopes = ExternalApiScope.All, int[]? areaIds = null) =>
        new("anonymous", null, address, scopes, externalScopes, areaIds);

    public static McpCallerIdentity ForKey(ExternalApiKey key, string address) =>
        new(key.Name, key.Id, address, McpAuthorization.FromExternalScopes(key.Scopes), key.Scopes,
            ExternalApiKeyService.ParseAreas(key.AreaIdsJson));
}