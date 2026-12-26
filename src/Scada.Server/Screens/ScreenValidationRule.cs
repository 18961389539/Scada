namespace Scada.Server.Screens;

// 检查等级使用稳定小写字符串：前后端、审计与测试共用同一组取值，不依赖枚举序列化大小写。
public static class ScreenValidationSeverities
{
    public const string Error = "error";
    public const string Warning = "warning";
}

// 一条发布前检查规则：编号稳定（前端按编号本地化并分组），标题随结果一起返回供接口调用方直接展示。
public sealed record ScreenValidationRule(string Id, string Title, string Severity);

public static class ScreenValidationRules
{
    // —— 12 个发布前自动检查项 ——
    public const string TagDeleted = "tag-deleted";
    public const string ControlReadOnlyTag = "control-readonly-tag";
    public const string ControlValueOutOfRange = "control-value-out-of-range";
    public const string MomentaryReleaseMissing = "momentary-release-missing";
    public const string NavigationTargetMissing = "navigation-target-missing";
    public const string ExpressionUnknownVariable = "expression-unknown-variable";
    public const string NodeOutsideCanvas = "node-outside-canvas";
    public const string OverlapCrowded = "overlap-crowded";
    public const string TooManyTagSubscriptions = "too-many-tag-subscriptions";
    public const string ImageResourceMissing = "image-resource-missing";
    public const string FontColorAbnormal = "font-color-abnormal";
    public const string DevicePanelReferenceInvalid = "device-panel-reference-invalid";
    // —— 既有检查项（保持原有发布语义，仅纳入统一结果与定位） ——
    public const string UnitMismatch = "unit-mismatch";
    public const string HiddenAction = "hidden-action";
    public const string RestrictedNavigation = "restricted-navigation";
    public const string OeeLineUnavailable = "oee-line-unavailable";
    public const string Advisory = "advisory";
    public const string StructureInvalid = "structure-invalid";
    public const string ValidationFailed = "validation-failed";
    // v1.1 补充：组件字段兼容性、模板循环引用与画面跳转循环。
    public const string ComponentIncompatible = "component-incompatible";
    public const string ComponentCycle = "component-cycle";
    public const string ScreenNavigationCycle = "screen-navigation-cycle";
    public const string ComponentPackageInvalid = "component-package-invalid";

    // 发布前检查清单：严重错误阻止发布，警告需确认后再发布。
    public static readonly IReadOnlyList<ScreenValidationRule> All =
    [
        new(TagDeleted, "绑定的测点已经被删除", ScreenValidationSeverities.Error),
        new(ControlReadOnlyTag, "控制按钮绑定只读测点", ScreenValidationSeverities.Error),
        new(ControlValueOutOfRange, "控制写入值超出允许范围", ScreenValidationSeverities.Error),
        new(MomentaryReleaseMissing, "点动按钮缺少有效释放配置", ScreenValidationSeverities.Error),
        new(NavigationTargetMissing, "画面跳转目标不存在", ScreenValidationSeverities.Error),
        new(ExpressionUnknownVariable, "表达式引用不存在的变量", ScreenValidationSeverities.Error),
        new(NodeOutsideCanvas, "图元超出画布", ScreenValidationSeverities.Warning),
        new(OverlapCrowded, "同一位置存在大量重叠图元", ScreenValidationSeverities.Warning),
        new(TooManyTagSubscriptions, "单个页面订阅测点过多", ScreenValidationSeverities.Warning),
        new(ImageResourceMissing, "图片资源不存在", ScreenValidationSeverities.Error),
        new(FontColorAbnormal, "字体或颜色配置异常", ScreenValidationSeverities.Warning),
        new(DevicePanelReferenceInvalid, "设备面板引用失效", ScreenValidationSeverities.Error),
        new(UnitMismatch, "单位不一致", ScreenValidationSeverities.Warning),
        new(HiddenAction, "隐藏控件仍关联动作", ScreenValidationSeverities.Warning),
        new(RestrictedNavigation, "受区域权限限制的跳转", ScreenValidationSeverities.Warning),
        new(OeeLineUnavailable, "OEE 产线不可用", ScreenValidationSeverities.Warning),
        new(Advisory, "其他发布提示", ScreenValidationSeverities.Warning),
        new(StructureInvalid, "画面结构或引用配置无效", ScreenValidationSeverities.Error),
        new(ValidationFailed, "发布前检查执行失败", ScreenValidationSeverities.Error),
        new(ComponentIncompatible, "图元字段与组件类型不兼容", ScreenValidationSeverities.Error),
        new(ComponentCycle, "组件模板存在循环引用", ScreenValidationSeverities.Error),
        new(ScreenNavigationCycle, "画面跳转存在循环引用", ScreenValidationSeverities.Warning),
        new(ComponentPackageInvalid, "SDK 组件包不可用或配置无效", ScreenValidationSeverities.Error)
    ];

    private static readonly Dictionary<string, ScreenValidationRule> ById = All.ToDictionary(rule => rule.Id, StringComparer.Ordinal);

    public static ScreenValidationRule Get(string id) =>
        ById.TryGetValue(id, out var rule) ? rule : new(id, id, ScreenValidationSeverities.Error);

    // 12 个发布前自动检查项的编号集合（测试与文档按此核对检查清单是否齐全）。
    public static readonly IReadOnlyList<string> Checklist = All.Take(12).Select(rule => rule.Id).ToArray();
}
