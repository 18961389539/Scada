using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scada.Core.Enums;
using Scada.Core.Versioning;

namespace Scada.Core.Models;

/// <summary>
/// HMI 组件 SDK v1 契约。外部组件以签名 manifest.json 声明元数据、参数、测点绑定、权限、
/// 实时订阅、生命周期、国际化、主题与受限声明式视图；不执行包内脚本或任意 HTML。
/// </summary>
public static class HmiComponentSdk
{
    public const int CurrentSdkVersion = 1;
    public const string PackageKind = "hmi-component";
    public const string ManifestFileName = "manifest.json";
    public const string SignatureFileName = "manifest.sig";
    public const int MaxManifestBytes = 512 * 1024;
    public const int MaxViewDepth = 6;
    public const int MaxViewNodes = 128;
    public const int MaxParams = 32;
    public const int MaxBindings = 12;
    public const int MaxI18nLocales = 16;
    public const int MaxInstalledVersions = 20;

    public static readonly IReadOnlySet<string> AllowedPermissions =
        new HashSet<string>(StringComparer.Ordinal) { "view", "realtime.read" };
    public static readonly IReadOnlySet<string> AllowedParamTypes =
        new HashSet<string>(StringComparer.Ordinal) { "string", "number", "boolean", "color", "enum" };
    public static readonly IReadOnlySet<string> AllowedViewTypes =
        new HashSet<string>(StringComparer.Ordinal) { "stack", "row", "text", "value", "bar", "badge", "divider" };
    public static readonly IReadOnlySet<string> AllowedTones =
        new HashSet<string>(StringComparer.Ordinal) { "accent", "success", "warning", "danger", "muted", "neutral", "text" };
    public static readonly IReadOnlySet<string> AllowedVariants =
        new HashSet<string>(StringComparer.Ordinal) { "caption", "body", "title", "metric", "small" };
    public static readonly IReadOnlySet<string> AllowedAlign =
        new HashSet<string>(StringComparer.Ordinal) { "start", "center", "end", "stretch" };
    public static readonly IReadOnlySet<string> AllowedJustify =
        new HashSet<string>(StringComparer.Ordinal) { "start", "center", "end", "between" };
    public static readonly IReadOnlySet<string> BuiltInThemeTokens =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "surface", "surfaceAlt", "border", "text", "muted", "accent", "success", "warning", "danger"
        };
}

public sealed class HmiComponentSize
{
    public double DefaultWidth { get; set; } = 360;
    public double DefaultHeight { get; set; } = 220;
    public double MinWidth { get; set; } = 120;
    public double MinHeight { get; set; } = 80;
}

public sealed class HmiComponentParamDefinition
{
    public string Key { get; set; } = "";
    public string Type { get; set; } = "string";
    public string Label { get; set; } = "";
    public string? Description { get; set; }
    public bool Required { get; set; }
    public JsonElement? Default { get; set; }
    public List<string>? Options { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public int? MinLength { get; set; }
    public int? MaxLength { get; set; }
    public string? Pattern { get; set; }
}

public sealed class HmiComponentBindingDefinition
{
    public string Key { get; set; } = "";
    public string Type { get; set; } = "tag";
    public string Label { get; set; } = "";
    public bool Required { get; set; }
    public List<string>? DataTypes { get; set; }
}

public sealed class HmiComponentSubscriptionDefinition
{
    public string Mode { get; set; } = "realtime";
    public int ThrottleMs { get; set; }
}

public sealed class HmiComponentLifecycleDefinition
{
    public string Mount { get; set; } = "subscribe";
    public string Update { get; set; } = "reactive";
    public string Unmount { get; set; } = "release";
    public bool PauseWhenHidden { get; set; } = true;
}

/// <summary>
/// 受限声明式视图节点。支持容器 stack/row 与基础展示图元；所有文本、颜色和绑定都经过白名单校验。
/// </summary>
public sealed class HmiComponentViewNode
{
    public string Type { get; set; } = "stack";
    public string? Text { get; set; }
    public string? Binding { get; set; }
    public string? Tone { get; set; }
    public string? Variant { get; set; }
    public string? Align { get; set; }
    public string? Justify { get; set; }
    public double? Gap { get; set; }
    public double? Padding { get; set; }
    public string? Background { get; set; }
    public string? Border { get; set; }
    public string? Color { get; set; }
    public double? Radius { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public int? Decimals { get; set; }
    public string? PrecisionParam { get; set; }
    public bool? ShowUnit { get; set; }
    public bool? ShowQuality { get; set; }
    public List<HmiComponentViewNode>? Children { get; set; }
}

public sealed class HmiComponentManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string PackageKind { get; set; } = HmiComponentSdk.PackageKind;
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public int SdkVersion { get; set; } = HmiComponentSdk.CurrentSdkVersion;
    public string MinimumHostVersion { get; set; } = ProductVersion.Current;
    public string? MaximumHostVersion { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "custom";
    public string Kind { get; set; } = "dashboard";
    public HmiComponentSize Size { get; set; } = new();
    public List<HmiComponentParamDefinition> Params { get; set; } = [];
    public List<HmiComponentBindingDefinition> Bindings { get; set; } = [];
    public List<string> Permissions { get; set; } = [];
    public HmiComponentSubscriptionDefinition Subscription { get; set; } = new();
    public HmiComponentLifecycleDefinition Lifecycle { get; set; } = new();
    public HmiComponentViewNode View { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>>? I18n { get; set; }
    public Dictionary<string, Dictionary<string, string>>? Themes { get; set; }
}

public sealed record HmiComponentIssue(string Code, string Message, string? NodeId = null);

public sealed record HmiComponentInstalledVersion(
    string Version,
    string ManifestSha256,
    string? SignatureSha256,
    bool SignatureVerified,
    long InstalledTs);

public sealed record HmiComponentLifecycleEntry(
    string ComponentKey,
    string? ActiveVersion,
    string? PreviousVersion,
    bool Enabled,
    string Status,
    IReadOnlyList<HmiComponentInstalledVersion> InstalledVersions,
    string? LastError,
    long UpdatedTs);

public sealed record HmiComponentPackageView(
    string Id,
    string Version,
    string ManifestSha256,
    string? SignatureSha256,
    bool SignatureVerified,
    bool Active,
    long InstalledTs,
    HmiComponentManifest Manifest);

public sealed record HmiComponentPrecheckResult(
    bool Ok,
    HmiComponentManifest? Manifest,
    string? ManifestSha256,
    bool SignatureVerified,
    IReadOnlyList<HmiComponentIssue> Issues);

public sealed record HmiComponentOperationResult(
    bool Ok,
    string Action,
    string ComponentKey,
    string? ActiveVersion,
    string? PreviousVersion,
    string Message,
    IReadOnlyList<HmiComponentIssue> Issues,
    HmiComponentLifecycleEntry? Lifecycle,
    HmiComponentPackageView? Package);

public sealed record HmiComponentCatalogSnapshot(
    long CapturedTs,
    string Root,
    bool RequireSignature,
    IReadOnlyList<HmiComponentPackageView> Packages,
    IReadOnlyList<HmiComponentLifecycleEntry> Lifecycle);

public static class HmiComponentManifestValidator
{
    private static readonly Regex KeyPattern = new(@"^[a-zA-Z][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex IdPattern = new(@"^[a-z][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^\d+(?:\.\d+){1,3}(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ColorPattern = new(@"^#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TokenPattern = new(@"^[a-zA-Z][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LocalePattern = new(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex I18nRefPattern = new(@"^i18n\.([A-Za-z0-9_.-]{1,80})$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ParamRefPattern = new(@"^params\.([A-Za-z][A-Za-z0-9_-]{0,63})$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex BindingRefPattern = new(@"^binding\.([A-Za-z][A-Za-z0-9_-]{0,63})\.(value|unit|quality|text|ts)$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ThemeRefPattern = new(@"^theme\.([a-zA-Z][a-zA-Z0-9_-]{0,63})$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex InterpolationPattern = new(@"\{\{([^{}]{1,120})\}\}", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<HmiComponentIssue> Validate(HmiComponentManifest? manifest)
    {
        var issues = new List<HmiComponentIssue>();
        void Add(string code, string message) => issues.Add(new(code, message));
        if (manifest is null) { Add("hmi.manifest_invalid", "组件清单为空"); return issues; }
        if (manifest.SchemaVersion != 1) Add("hmi.schema_unsupported", $"不支持的组件清单版本：{manifest.SchemaVersion}");
        if (!string.Equals(manifest.PackageKind, HmiComponentSdk.PackageKind, StringComparison.Ordinal))
            Add("hmi.package_kind_invalid", $"packageKind 必须为 {HmiComponentSdk.PackageKind}");
        if (string.IsNullOrEmpty(manifest.Id) || !IdPattern.IsMatch(manifest.Id))
            Add("hmi.id_invalid", "组件 id 须为小写字母开头的 2～64 位小写字母、数字、点、下划线或连字符");
        if (string.IsNullOrEmpty(manifest.Version) || !VersionPattern.IsMatch(manifest.Version))
            Add("hmi.version_invalid", "组件版本须为 2～4 段数字版本（可带预发布后缀）");
        if (manifest.SdkVersion != HmiComponentSdk.CurrentSdkVersion)
            Add("hmi.sdk_incompatible", $"组件 SDK 版本 {manifest.SdkVersion} 与当前 SDK {HmiComponentSdk.CurrentSdkVersion} 不兼容");
        if (!ProductVersion.IsCompatible(manifest.MinimumHostVersion))
            Add("hmi.host_too_old", $"组件要求宿主版本至少 {manifest.MinimumHostVersion}，当前 {ProductVersion.Current}");
        if (!string.IsNullOrWhiteSpace(manifest.MaximumHostVersion))
        {
            if (!AppVersionRule.TryParse(manifest.MaximumHostVersion, out var maximum)
                || !AppVersionRule.TryParse(ProductVersion.Current, out var current)
                || current > maximum)
                Add("hmi.host_too_new", $"当前宿主版本 {ProductVersion.Current} 高于组件支持上限 {manifest.MaximumHostVersion}");
        }
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100) Add("hmi.name_invalid", "组件名称须为 1～100 个字符");
        if ((manifest.Description?.Length ?? 0) > 500) Add("hmi.description_too_long", "组件说明最多 500 个字符");
        if (string.IsNullOrWhiteSpace(manifest.Category) || manifest.Category.Length > 40) Add("hmi.category_invalid", "组件分类须为 1～40 个字符");
        if (string.IsNullOrWhiteSpace(manifest.Kind) || manifest.Kind.Length > 40 || !TokenPattern.IsMatch(manifest.Kind))
            Add("hmi.kind_invalid", "组件 kind 须为 1～40 位字母、数字、下划线或连字符");

        var size = manifest.Size ?? new HmiComponentSize();
        if (!Finite(size.DefaultWidth, 32, 4096) || !Finite(size.DefaultHeight, 32, 4096)
            || !Finite(size.MinWidth, 16, size.DefaultWidth) || !Finite(size.MinHeight, 16, size.DefaultHeight))
            Add("hmi.size_invalid", "组件尺寸无效：默认 32～4096，最小尺寸 16～默认尺寸");

        var parameters = (manifest.Params ?? []).Where(x => x is not null).ToList();
        if (parameters.Count > HmiComponentSdk.MaxParams) Add("hmi.params_too_many", $"参数最多 {HmiComponentSdk.MaxParams} 个");
        var paramKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var param in parameters)
        {
            var key = param.Key ?? "";
            if (!KeyPattern.IsMatch(key)) Add("hmi.param_key_invalid", $"参数键无效：{key}");
            else if (!paramKeys.Add(key)) Add("hmi.param_key_duplicate", $"参数键重复：{key}");
            if (!HmiComponentSdk.AllowedParamTypes.Contains(param.Type ?? ""))
                Add("hmi.param_type_invalid", $"参数 {key} 类型不受支持：{param.Type}");
            if ((param.Label?.Length ?? 0) > 100) Add("hmi.param_label_too_long", $"参数 {key} 标签过长");
            if ((param.Description?.Length ?? 0) > 300) Add("hmi.param_description_too_long", $"参数 {key} 说明过长");
            ValidateParamDefault(param, key, Add);
        }

        var bindings = (manifest.Bindings ?? []).Where(x => x is not null).ToList();
        if (bindings.Count > HmiComponentSdk.MaxBindings) Add("hmi.bindings_too_many", $"测点绑定最多 {HmiComponentSdk.MaxBindings} 个");
        var bindingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            var key = binding.Key ?? "";
            if (!KeyPattern.IsMatch(key)) Add("hmi.binding_key_invalid", $"绑定键无效：{key}");
            else if (!bindingKeys.Add(key)) Add("hmi.binding_key_duplicate", $"绑定键重复：{key}");
            if (!string.Equals(binding.Type, "tag", StringComparison.Ordinal))
                Add("hmi.binding_type_invalid", $"绑定 {key} 类型只支持 tag");
            if ((binding.Label?.Length ?? 0) > 100) Add("hmi.binding_label_too_long", $"绑定 {key} 标签过长");
            foreach (var dataType in binding.DataTypes ?? [])
                if (!Enum.TryParse<TagDataType>(dataType, ignoreCase: false, out _))
                    Add("hmi.binding_data_type_invalid", $"绑定 {key} 数据类型无效：{dataType}");
        }

        var permissions = (manifest.Permissions ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (permissions.Count == 0) Add("hmi.permissions_missing", "组件必须声明权限，至少包含 view");
        if (permissions.Distinct(StringComparer.Ordinal).Count() != permissions.Count)
            Add("hmi.permission_duplicate", "组件权限声明存在重复项");
        foreach (var permission in permissions)
            if (!HmiComponentSdk.AllowedPermissions.Contains(permission))
                Add("hmi.permission_unsupported", $"组件权限不受支持：{permission}");
        if (!permissions.Contains("view", StringComparer.Ordinal))
            Add("hmi.permission_view_required", "组件必须声明 view 权限");
        if (bindings.Count > 0 && !permissions.Contains("realtime.read", StringComparer.Ordinal))
            Add("hmi.permission_realtime_required", "声明测点绑定的组件必须声明 realtime.read 权限");

        var subscription = manifest.Subscription ?? new HmiComponentSubscriptionDefinition();
        if (!string.Equals(subscription.Mode, "realtime", StringComparison.Ordinal))
            Add("hmi.subscription_mode_invalid", "订阅模式只支持 realtime");
        if (subscription.ThrottleMs is < 0 or > 60000)
            Add("hmi.subscription_throttle_invalid", "订阅节流须在 0～60000ms 之间");

        var lifecycle = manifest.Lifecycle ?? new HmiComponentLifecycleDefinition();
        if (lifecycle.Mount is not ("subscribe" or "none")) Add("hmi.lifecycle_invalid", "生命周期 mount 只支持 subscribe 或 none");
        if (lifecycle.Update != "reactive") Add("hmi.lifecycle_invalid", "生命周期 update 只支持 reactive");
        if (lifecycle.Unmount is not ("release" or "none")) Add("hmi.lifecycle_invalid", "生命周期 unmount 只支持 release 或 none");

        ValidateI18n(manifest.I18n, Add);
        ValidateThemes(manifest.Themes, Add);
        if (manifest.View is null) Add("hmi.view_missing", "组件缺少声明式视图");
        else
        {
            var counter = new ViewCounter();
            ValidateView(manifest.View, manifest, paramKeys, bindingKeys, counter, 1, Add);
        }
        return issues.Distinct().ToList();
    }

    private static void ValidateParamDefault(HmiComponentParamDefinition param, string key, Action<string, string> add)
    {
        if (param.Min is double min && param.Max is double max && min > max) add("hmi.param_range_invalid", $"参数 {key} 最小值不能大于最大值");
        if (param.MinLength is int minLength && param.MaxLength is int maxLength && (minLength < 0 || maxLength < minLength))
            add("hmi.param_length_invalid", $"参数 {key} 长度范围无效");
        if (!string.IsNullOrEmpty(param.Pattern))
        {
            if (param.Pattern.Length > 200) add("hmi.param_pattern_invalid", $"参数 {key} 正则过长");
            else
            {
                try { _ = new Regex(param.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { add("hmi.param_pattern_invalid", $"参数 {key} 正则无效"); }
            }
        }
        if (param.Options is { } options)
        {
            if (param.Type != "enum") add("hmi.param_options_invalid", $"参数 {key} 只有 enum 类型可配置选项");
            if (options.Count is 0 or > 64 || options.Any(string.IsNullOrWhiteSpace) || options.Any(x => x.Length > 64))
                add("hmi.param_options_invalid", $"参数 {key} 选项须为 1～64 个非空短字符串");
            if (options.Distinct(StringComparer.Ordinal).Count() != options.Count)
                add("hmi.param_options_duplicate", $"参数 {key} 选项重复");
        }
        if (param.Type == "enum" && param.Options is not { Count: > 0 })
            add("hmi.param_options_required", $"枚举参数 {key} 必须配置 options");
        if (param.Default is not { } defaultValue) return;
        switch (param.Type)
        {
            case "string":
                if (defaultValue.ValueKind != JsonValueKind.String) { add("hmi.param_default_invalid", $"参数 {key} 默认值应为字符串"); break; }
                var text = defaultValue.GetString() ?? "";
                if (text.Length > 500 || param.MinLength is int minLen && text.Length < minLen || param.MaxLength is int maxLen && text.Length > maxLen)
                    add("hmi.param_default_invalid", $"参数 {key} 默认值长度不符");
                if (!string.IsNullOrEmpty(param.Pattern))
                    try { if (!Regex.IsMatch(text, param.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) add("hmi.param_default_invalid", $"参数 {key} 默认值不匹配格式"); }
                    catch (RegexMatchTimeoutException) { add("hmi.param_default_invalid", $"参数 {key} 默认值格式校验超时"); }
                break;
            case "number":
                if (defaultValue.ValueKind != JsonValueKind.Number || !defaultValue.TryGetDouble(out var number) || !double.IsFinite(number)
                    || param.Min is double numberMin && number < numberMin || param.Max is double numberMax && number > numberMax)
                    add("hmi.param_default_invalid", $"参数 {key} 默认值应为限定范围内的数字");
                break;
            case "boolean":
                if (defaultValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    add("hmi.param_default_invalid", $"参数 {key} 默认值应为布尔值");
                break;
            case "color":
                if (defaultValue.ValueKind != JsonValueKind.String || defaultValue.GetString() is not { } color || !ColorPattern.IsMatch(color))
                    add("hmi.param_default_invalid", $"参数 {key} 默认值应为 #RRGGBB 颜色");
                break;
            case "enum":
                if (defaultValue.ValueKind != JsonValueKind.String || param.Options is not { } enumOptions
                    || !enumOptions.Contains(defaultValue.GetString() ?? "", StringComparer.Ordinal))
                    add("hmi.param_default_invalid", $"参数 {key} 默认值不在枚举选项中");
                break;
        }
    }

    private static void ValidateI18n(Dictionary<string, Dictionary<string, string>>? i18n, Action<string, string> add)
    {
        if (i18n is null) return;
        if (i18n.Count > HmiComponentSdk.MaxI18nLocales) { add("hmi.i18n_too_many", $"国际化语言最多 {HmiComponentSdk.MaxI18nLocales} 个"); return; }
        foreach (var (locale, values) in i18n)
        {
            if (!LocalePattern.IsMatch(locale)) add("hmi.i18n_locale_invalid", $"国际化语言标识无效：{locale}");
            if (values is null) { add("hmi.i18n_values_invalid", $"国际化 {locale} 内容为空"); continue; }
            if (values.Count > 256) add("hmi.i18n_too_many_keys", $"国际化 {locale} 键最多 256 个");
            foreach (var (key, value) in values)
            {
                if (key.Length is 0 or > 100) add("hmi.i18n_key_invalid", $"国际化键无效：{locale}/{key}");
                if (value is null || value.Length > 500) add("hmi.i18n_value_too_long", $"国际化文本过长：{locale}/{key}");
            }
        }
    }

    private static void ValidateThemes(Dictionary<string, Dictionary<string, string>>? themes, Action<string, string> add)
    {
        if (themes is null) return;
        if (themes.Count > 8) { add("hmi.themes_too_many", "主题最多 8 套"); return; }
        foreach (var (themeName, tokens) in themes)
        {
            if (!TokenPattern.IsMatch(themeName)) add("hmi.theme_name_invalid", $"主题名称无效：{themeName}");
            if (tokens is null) { add("hmi.theme_tokens_invalid", $"主题 {themeName} 缺少 token"); continue; }
            if (tokens.Count > 40) add("hmi.theme_tokens_too_many", $"主题 {themeName} token 最多 40 个");
            foreach (var (token, value) in tokens)
            {
                if (!TokenPattern.IsMatch(token)) add("hmi.theme_token_invalid", $"主题 token 无效：{themeName}/{token}");
                if (value is null || !(ColorPattern.IsMatch(value) || HmiComponentSdk.BuiltInThemeTokens.Contains(token) && ColorPattern.IsMatch(value)))
                    add("hmi.theme_value_invalid", $"主题 {themeName}/{token} 必须为 #RRGGBB 或 #RRGGBBAA 颜色");
            }
        }
    }

    private sealed class ViewCounter { public int Count; }

    private static void ValidateView(HmiComponentViewNode node, HmiComponentManifest manifest, HashSet<string> paramKeys,
        HashSet<string> bindingKeys, ViewCounter counter, int depth, Action<string, string> add)
    {
        if (depth > HmiComponentSdk.MaxViewDepth) { add("hmi.view_too_deep", $"声明式视图嵌套超过 {HmiComponentSdk.MaxViewDepth} 层"); return; }
        if (++counter.Count > HmiComponentSdk.MaxViewNodes) { add("hmi.view_too_large", $"声明式视图节点超过 {HmiComponentSdk.MaxViewNodes} 个"); return; }
        var type = node.Type ?? "";
        if (!HmiComponentSdk.AllowedViewTypes.Contains(type)) add("hmi.view_type_invalid", $"视图节点类型不受支持：{type}");
        if (type is "value" or "bar" && string.IsNullOrWhiteSpace(node.Binding))
            add("hmi.view_binding_required", $"视图节点 {type} 必须指定 binding");
        if (!string.IsNullOrWhiteSpace(node.Binding) && !bindingKeys.Contains(node.Binding))
            add("hmi.view_binding_unknown", $"视图节点引用了未声明的绑定：{node.Binding}");
        if (node.Text is { Length: > 300 }) add("hmi.view_text_too_long", "视图文本最多 300 个字符");
        if (!string.IsNullOrWhiteSpace(node.Tone) && !HmiComponentSdk.AllowedTones.Contains(node.Tone))
            add("hmi.view_tone_invalid", $"视图 tone 不受支持：{node.Tone}");
        if (!string.IsNullOrWhiteSpace(node.Variant) && !HmiComponentSdk.AllowedVariants.Contains(node.Variant))
            add("hmi.view_variant_invalid", $"视图 variant 不受支持：{node.Variant}");
        if (!string.IsNullOrWhiteSpace(node.Align) && !HmiComponentSdk.AllowedAlign.Contains(node.Align))
            add("hmi.view_align_invalid", $"视图 align 不受支持：{node.Align}");
        if (!string.IsNullOrWhiteSpace(node.Justify) && !HmiComponentSdk.AllowedJustify.Contains(node.Justify))
            add("hmi.view_justify_invalid", $"视图 justify 不受支持：{node.Justify}");
        if (node.Gap is double gap && (!double.IsFinite(gap) || gap is < 0 or > 64)) add("hmi.view_gap_invalid", "视图 gap 须在 0～64 之间");
        if (node.Padding is double padding && (!double.IsFinite(padding) || padding is < 0 or > 64)) add("hmi.view_padding_invalid", "视图 padding 须在 0～64 之间");
        if (node.Radius is double radius && (!double.IsFinite(radius) || radius is < 0 or > 64)) add("hmi.view_radius_invalid", "视图 radius 须在 0～64 之间");
        if (node.Decimals is int decimals && decimals is < 0 or > 6) add("hmi.view_decimals_invalid", "视图 decimals 须在 0～6 之间");
        if (!string.IsNullOrWhiteSpace(node.PrecisionParam) && !paramKeys.Contains(node.PrecisionParam))
            add("hmi.view_precision_param_unknown", $"视图引用了未声明的精度参数：{node.PrecisionParam}");
        if (node.Min is double min && node.Max is double max && min >= max) add("hmi.view_range_invalid", "视图 Min 必须小于 Max");
        foreach (var (field, value) in new[] { ("background", node.Background), ("border", node.Border), ("color", node.Color) })
            if (!string.IsNullOrWhiteSpace(value) && !IsThemeToken(value) && !ColorPattern.IsMatch(value))
                add("hmi.view_style_invalid", $"视图 {field} 必须为 #RRGGBB 颜色或 theme.<token>：{value}");
        ValidateInterpolation(node.Text, manifest, paramKeys, bindingKeys, add);
        ValidateInterpolation(node.Tone, manifest, paramKeys, bindingKeys, add);
        if (node.Children is { Count: > 32 }) add("hmi.view_children_too_many", "单个容器子节点最多 32 个");
        if (node.Children is { Count: > 0 } && type is not ("stack" or "row"))
            add("hmi.view_children_invalid", "只有 stack/row 容器可以有子节点");
        foreach (var child in node.Children ?? [])
            if (child is null) add("hmi.view_child_empty", "视图子节点不能为空");
            else ValidateView(child, manifest, paramKeys, bindingKeys, counter, depth + 1, add);
    }

    private static bool IsThemeToken(string value) => ThemeRefPattern.IsMatch(value);

    private static void ValidateInterpolation(string? text, HmiComponentManifest manifest, HashSet<string> paramKeys,
        HashSet<string> bindingKeys, Action<string, string> add)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal)) return;
        foreach (Match match in InterpolationPattern.Matches(text))
        {
            var token = match.Groups[1].Value.Trim();
            if (ParamRefPattern.Match(token) is { Success: true } pm && paramKeys.Contains(pm.Groups[1].Value)) continue;
            if (BindingRefPattern.Match(token) is { Success: true } bm && bindingKeys.Contains(bm.Groups[1].Value)) continue;
            if (I18nRefPattern.Match(token) is { Success: true } im && HasI18nKey(manifest.I18n, im.Groups[1].Value)) continue;
            if (ThemeRefPattern.Match(token) is { Success: true } tm
                && (HmiComponentSdk.BuiltInThemeTokens.Contains(tm.Groups[1].Value) || HasThemeToken(manifest.Themes, tm.Groups[1].Value))) continue;
            add("hmi.view_token_invalid", $"视图文本插值引用无效：{{{{{token}}}}}");
        }
    }

    private static bool HasI18nKey(Dictionary<string, Dictionary<string, string>>? i18n, string key) =>
        i18n?.Values.Any(values => values.ContainsKey(key)) == true;

    private static bool HasThemeToken(Dictionary<string, Dictionary<string, string>>? themes, string token) =>
        themes?.Values.Any(values => values.ContainsKey(token)) == true;

    private static bool Finite(double value, double min, double max) => double.IsFinite(value) && value >= min && value <= max;
}

public static class HmiComponentSignature
{
    public static bool Verify(byte[] manifestBytes, string? signatureBase64, IEnumerable<string>? trustedPublicKeys)
    {
        if (manifestBytes.Length is 0 or > HmiComponentSdk.MaxManifestBytes || string.IsNullOrWhiteSpace(signatureBase64) || trustedPublicKeys is null)
            return false;
        byte[] signature;
        try { signature = Convert.FromBase64String(signatureBase64.Trim()); }
        catch (FormatException) { return false; }
        foreach (var pem in trustedPublicKeys)
        {
            if (string.IsNullOrWhiteSpace(pem)) continue;
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                if (rsa.KeySize >= 2048 && rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    return true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException) { }
        }
        return false;
    }

    public static string Sign(byte[] manifestBytes, string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        if (rsa.KeySize < 2048) throw new CryptographicException("HMI 组件签名 RSA 密钥不得小于 2048 位");
        return Convert.ToBase64String(rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public static string PublicKeyFromPrivate(string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }
}

public static class HmiComponentVersions
{
    public static bool IsValid(string? version) =>
        !string.IsNullOrWhiteSpace(version) && AppVersionRule.TryParse(version, out _)
        && Regex.IsMatch(version, @"^\d+(?:\.\d+){1,3}(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant);

    public static int Compare(string? left, string? right)
    {
        if (!AppVersionRule.TryParse(left, out var lv) || !AppVersionRule.TryParse(right, out var rv))
            return string.CompareOrdinal(left, right);
        var numeric = lv.CompareTo(rv);
        if (numeric != 0) return numeric;
        var leftPre = Prerelease(left);
        var rightPre = Prerelease(right);
        if (leftPre.Length == 0 && rightPre.Length == 0) return 0;
        if (leftPre.Length == 0) return 1;
        if (rightPre.Length == 0) return -1;
        var leftParts = leftPre.Split('.');
        var rightParts = rightPre.Split('.');
        for (var index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
        {
            var leftPart = leftParts[index];
            var rightPart = rightParts[index];
            if (leftPart == rightPart) continue;
            var leftNumeric = long.TryParse(leftPart, NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
            var rightNumeric = long.TryParse(rightPart, NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);
            if (leftNumeric && rightNumeric) return leftNumber.CompareTo(rightNumber);
            if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
            return string.CompareOrdinal(leftPart, rightPart);
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static string Prerelease(string? version)
    {
        var text = version?.Trim() ?? "";
        var dash = text.IndexOf('-');
        if (dash < 0) return "";
        var prerelease = text[(dash + 1)..];
        var plus = prerelease.IndexOf('+');
        return plus < 0 ? prerelease : prerelease[..plus];
    }
}
