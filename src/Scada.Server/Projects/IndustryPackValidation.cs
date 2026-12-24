using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scada.Core.Versioning;

namespace Scada.Server.Projects;

public sealed record IndustryPackValidationCheck(string Id, string Title, string Status, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);
public sealed record IndustryPackValidationResult(bool Valid, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, IReadOnlyList<IndustryPackValidationCheck> Checks);

// 行业资源包静态校验：一次收集全部错误与警告，供安装前错误列表、模板验证端点与升级前差异提示使用。
// 校验只依赖清单本身（不查数据库），预览/安装随后仍会做依赖、校验和与渲染后的最终检查。
public sealed partial class IndustryPackService
{
    private static readonly Regex StrictVersionPattern = new("^(0|[1-9]\\d*)\\.(0|[1-9]\\d*)\\.(0|[1-9]\\d*)$", RegexOptions.Compiled);
    private static readonly Regex MinProductVersionPattern = new("^\\d{4}\\.(0[1-9]|1[0-2])$", RegexOptions.Compiled);
    private static readonly Regex ColumnKeyPattern = new("^[A-Za-z][A-Za-z0-9_]{0,31}$", RegexOptions.Compiled);
    private static readonly Regex AlarmKeyPattern = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex FormulaVariablePattern = new("\\$([A-Za-z][A-Za-z0-9_]{0,31})", RegexOptions.Compiled);
    private static readonly Regex AddressOffsetPattern = new("^\\{\\{\\s*[A-Za-z][A-Za-z0-9_]*\\s*([+-])\\s*(\\d+)\\s*\\}\\}$", RegexOptions.Compiled);

    private static readonly HashSet<string> ReportTagColumnKinds = new(StringComparer.Ordinal) { "TagAvg", "TagMax", "TagMin", "TagDiff", "TagSum" };
    private static readonly HashSet<string> ReportKinds = new(StringComparer.Ordinal) { "TagAvg", "TagMax", "TagMin", "TagDiff", "TagSum", "CalcSnapshot", "AlarmCount", "Formula", "AlarmKpi", "OeeKpi" };
    private static readonly string[] TemplateInternalIdFields = ["tagId", "alarmTagId", "screenId", "jobId", "lineId", "recipeId", "sequenceId", "recipeTemplateId"];

    private sealed class PackCheckDraft(string id, string title)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public List<string> Errors { get; } = [];
        public List<string> Warnings { get; } = [];
        public bool Skipped { get; set; }
        public string Status => Skipped ? "skip" : Errors.Count > 0 ? "fail" : Warnings.Count > 0 ? "warn" : "pass";
    }

    public static IndustryPackValidationResult ValidateAll(IndustryPackManifest? manifest)
    {
        var drafts = new List<PackCheckDraft>();
        PackCheckDraft Begin(string id, string title)
        {
            var draft = new PackCheckDraft(id, title);
            drafts.Add(draft);
            return draft;
        }
        if (manifest is null)
        {
            Begin("structure", "资源包结构").Errors.Add("资源包清单无效");
            return BuildValidation(drafts);
        }

        var version = Begin("version", "版本号与来源");
        if (manifest.Format != 1) version.Errors.Add("资源包格式版本不支持");
        if (manifest.PackId is null || !PackIdPattern.IsMatch(manifest.PackId)) version.Errors.Add("资源包 ID 须为 3～64 位小写字母、数字或连字符");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100) version.Errors.Add("资源包名称须为 1～100 个字符");
        var versionText = manifest.Version ?? "";
        if (!StrictVersionPattern.IsMatch(versionText)) version.Errors.Add("资源包版本须为 x.y.z");
        if (manifest.SchemaVersion != 1) version.Errors.Add("资源包内容格式版本不支持");
        var source = manifest.Source ?? "";
        if (string.IsNullOrWhiteSpace(source) || !SourcePattern.IsMatch(source))
            version.Errors.Add("资源包须声明来源与版本标识（来源@x.y.z）");
        else if (!source[(source.LastIndexOf('@') + 1)..].Equals(versionText, StringComparison.Ordinal))
            version.Errors.Add("资源包来源标识中的版本须与包版本一致");
        if (!string.IsNullOrWhiteSpace(manifest.MinProductVersion))
        {
            if (!MinProductVersionPattern.IsMatch(manifest.MinProductVersion) || !AppVersionRule.TryParse(manifest.MinProductVersion, out _))
                version.Errors.Add("资源包最低产品版本格式无效");
            else if (!ProductVersion.IsCompatible(manifest.MinProductVersion))
                version.Errors.Add($"资源包需要产品版本 {manifest.MinProductVersion} 或更高，当前为 {ProductVersion.Current}");
        }

        var structure = Begin("structure", "资源包结构");
        var payload = manifest.Payload;
        if (payload is null || payload.Sections is null || payload.Sections.Count == 0) structure.Errors.Add("资源包没有可安装内容");
        else
        {
            if (payload.Sections.Any(x => x.Value is null)) structure.Errors.Add("资源包分区内容无效");
            foreach (var section in payload.Sections.Keys)
                if (!ProjectFormat.Sections.Contains(section)) structure.Errors.Add($"未知分区：{section}");
        }
        if ((manifest.Description ?? "").Length > 1000) structure.Errors.Add("资源包说明不能超过 1000 个字符");

        var parameters = Begin("parameters", "参数定义");
        var parameterByKey = new Dictionary<string, IndustryPackParameter>(StringComparer.Ordinal);
        if (manifest.Parameters is null || manifest.Parameters.Count > 24) parameters.Errors.Add("资源包参数清单无效");
        if (manifest.Parameters is not null)
        {
            foreach (var parameter in manifest.Parameters)
            {
                if (parameter is null || string.IsNullOrWhiteSpace(parameter.Key) || !ParameterKeyPattern.IsMatch(parameter.Key) || parameterByKey.ContainsKey(parameter.Key))
                {
                    AddUnique(parameters.Errors, "资源包参数标识无效或重复");
                    continue;
                }
                parameterByKey[parameter.Key] = parameter;
                if (string.IsNullOrWhiteSpace(parameter.Label) || parameter.Label.Length > 60) AddUnique(parameters.Errors, "资源包参数名称须为 1～60 个字符");
                if (parameter.Type is not ("string" or "number"))
                {
                    AddUnique(parameters.Errors, "资源包参数类型只支持 string 或 number");
                    continue;
                }
                if (parameter.MaxLength is < 1 or > 200) AddUnique(parameters.Errors, "资源包参数长度上限须在 1～200 之间");
                if (parameter.Min is double min && parameter.Max is double max && min > max) AddUnique(parameters.Errors, "资源包参数的最小值不能大于最大值");
                if (!string.IsNullOrEmpty(parameter.Pattern))
                {
                    if (parameter.Type != "string") AddUnique(parameters.Errors, "只有文本参数可以设置格式校验");
                    else
                    {
                        try { _ = new Regex(parameter.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
                        catch (ArgumentException) { AddUnique(parameters.Errors, "资源包参数格式表达式无效"); }
                    }
                }
                if (!string.IsNullOrWhiteSpace(parameter.Default))
                {
                    if (CheckParameterValue(parameter, parameter.Default) is string defaultError) AddUnique(parameters.Errors, defaultError);
                }
                else if (parameter.Required && parameter.Type == "number") AddUnique(parameters.Errors, "数值参数须提供默认值");
            }
        }

        var placeholders = Begin("placeholders", "参数占位符");
        var texts = new List<string>();
        if (payload?.Sections is not null)
        {
            // 逐字段扫描字符串，不能把整段 JSON 当文本：JSON 对象自身的右花括号会被误判成不完整的占位符。
            foreach (var items in payload.Sections.Values)
            {
                if (items is null) continue;
                foreach (var item in items)
                {
                    if (item is null) continue;
                    if (item.Key is not null) texts.Add(item.Key);
                    CollectStrings(item.Data, texts);
                }
            }
        }
        if (manifest.Attachments is not null)
            foreach (var attachment in manifest.Attachments)
                if (!string.IsNullOrEmpty(attachment?.Content)) texts.Add(attachment.Content);
        var malformedReported = false;
        foreach (var text in texts)
        {
            foreach (Match match in PlaceholderPattern.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!parameterByKey.TryGetValue(key, out var definition))
                {
                    AddUnique(placeholders.Errors, $"资源包占位符 {key} 未在参数中定义");
                    continue;
                }
                if (!match.Groups[2].Success) continue;
                if (definition.Type != "number")
                {
                    AddUnique(placeholders.Errors, $"只有数值参数可以参与地址偏移计算：{definition.Key}");
                    continue;
                }
                if (!long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) || offset > 65535)
                {
                    AddUnique(placeholders.Errors, $"资源包占位符偏移量无效：{definition.Key}");
                    continue;
                }
                var defaultText = (definition.Default ?? "").Trim();
                if (defaultText.Length == 0) continue;
                if (!double.TryParse(defaultText, NumberStyles.Float, CultureInfo.InvariantCulture, out var baseNumber) || !double.IsFinite(baseNumber)
                    || baseNumber != Math.Floor(baseNumber) || baseNumber is < 0 or > 65535)
                {
                    AddUnique(placeholders.Errors, $"模板占位符偏移参数须为 0～65535 的整数：{definition.Key}");
                    continue;
                }
                var result = baseNumber + (match.Groups[2].Value == "-" ? -offset : offset);
                if (result is < 0 or > 65535) AddUnique(placeholders.Errors, $"模板占位符偏移结果超出范围：{definition.Key}");
            }
            var leftover = PlaceholderPattern.Replace(text, "");
            if (!malformedReported && (leftover.Contains("{{", StringComparison.Ordinal) || leftover.Contains("}}", StringComparison.Ordinal)))
            {
                placeholders.Errors.Add("资源包存在未闭合或语法无效的占位符");
                malformedReported = true;
            }
        }

        var dependencies = Begin("dependencies", "依赖项");
        if (manifest.Dependencies is null) dependencies.Errors.Add("依赖项须填写包 ID 和版本");
        else
        {
            var dependencyIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependency in manifest.Dependencies)
            {
                if (dependency is null || string.IsNullOrWhiteSpace(dependency.PackId) || string.IsNullOrWhiteSpace(dependency.Version))
                {
                    dependencies.Errors.Add("依赖项须填写包 ID 和版本");
                    continue;
                }
                if (!PackIdPattern.IsMatch(dependency.PackId)) dependencies.Errors.Add($"依赖项包 ID 无效：{dependency.PackId}");
                if (!StrictVersionPattern.IsMatch(dependency.Version)) dependencies.Errors.Add($"依赖项版本须为 x.y.z：{dependency.Version}");
                if (dependency.PackId == manifest.PackId) dependencies.Errors.Add("模板不能依赖自身");
                if (!dependencyIds.Add(dependency.PackId)) dependencies.Errors.Add($"依赖项重复：{dependency.PackId}");
            }
        }

        var attachments = Begin("attachments", "附件 SHA-256");
        if (manifest.Attachments is null || manifest.Attachments.Count > 16) attachments.Errors.Add("资源包附件清单无效");
        if (manifest.Attachments is not null)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;
            foreach (var attachment in manifest.Attachments)
            {
                if (attachment is null || !AttachmentKeyPattern.IsMatch(attachment.Key) || !keys.Add(attachment.Key))
                {
                    attachments.Errors.Add("资源包附件标识无效或重复");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(attachment.Name) || attachment.Name.Length > 100) attachments.Errors.Add("资源包附件名称须为 1～100 个字符");
                if (string.IsNullOrWhiteSpace(attachment.Kind) || !AttachmentKindPattern.IsMatch(attachment.Kind)) attachments.Errors.Add("资源包附件类型无效");
                if (string.IsNullOrWhiteSpace(attachment.MediaType) || attachment.MediaType.Length > 100) attachments.Errors.Add("资源包附件媒体类型无效");
                if (attachment.Content is null)
                {
                    attachments.Errors.Add($"资源包附件 {attachment.Key} 缺少内容");
                    continue;
                }
                if (attachment.Content.Length > 2_000_000) attachments.Errors.Add($"资源包附件 {attachment.Key} 过大");
                totalBytes += System.Text.Encoding.UTF8.GetByteCount(attachment.Content);
                if (totalBytes > 5_000_000) attachments.Errors.Add("资源包附件总大小超过限制");
                if (string.IsNullOrWhiteSpace(attachment.Sha256) || !attachment.Sha256.Equals(Sha256(attachment.Content), StringComparison.OrdinalIgnoreCase))
                    attachments.Errors.Add($"资源包附件 {attachment.Key} 校验和不匹配");
            }
        }

        var checksum = Begin("checksum", "校验和");
        if (payload is not null && !string.IsNullOrWhiteSpace(manifest.Checksum)
            && !manifest.Checksum.Equals(Checksum(payload), StringComparison.OrdinalIgnoreCase))
            checksum.Errors.Add("资源包校验和不匹配，文件可能已损坏");

        // 以下为语义检查：模板结构缺失/损坏时跳过，避免对空内容产生误报；安装自定义的极简包（如仅含图库）仍可通过。
        var tagIds = Begin("tag-ids", "测点 ID 唯一性");
        var alarms = Begin("alarm-bindings", "报警绑定");
        var screens = Begin("screen-bindings", "画面绑定");
        var reports = Begin("report-references", "报表引用");
        var recipes = Begin("recipe-fields", "配方字段");
        var simulation = Begin("simulation-coverage", "模拟点覆盖");
        var restore = Begin("uninstall-restore", "完整卸载与恢复");
        var semanticChecks = new[] { tagIds, alarms, screens, reports, recipes, simulation, restore };
        if (payload is null || payload.Sections is null || payload.Sections.Count == 0 || payload.Sections.Any(x => x.Value is null))
        {
            foreach (var check in semanticChecks) check.Skipped = true;
            return BuildValidation(drafts);
        }
        try
        {
            CheckTagIds(payload, tagIds);
            CheckAlarmBindings(payload, alarms);
            CheckScreenBindings(payload, screens);
            CheckReportReferences(payload, reports);
            CheckRecipeFields(payload, recipes);
            CheckSimulationCoverage(payload, simulation, manifest.Attachments);
            CheckUninstallRestore(payload, restore);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
        {
            // 畸形 JSON 值不应让校验端点 500：记录一条可定位的错误，其余检查结果仍保留。
            restore.Errors.Add($"资源包内容结构异常，无法完成全部静态检查：{ex.Message}");
        }
        return BuildValidation(drafts);
    }

    private static IndustryPackValidationResult BuildValidation(List<PackCheckDraft> drafts)
    {
        var errors = drafts.SelectMany(x => x.Errors).ToList();
        var warnings = drafts.SelectMany(x => x.Warnings).ToList();
        var checks = drafts.Select(x => new IndustryPackValidationCheck(x.Id, x.Title, x.Status, x.Errors.ToArray(), x.Warnings.ToArray())).ToList();
        return new IndustryPackValidationResult(errors.Count == 0, errors, warnings, checks);
    }

    private static void AddUnique(List<string> list, string message)
    {
        if (!list.Contains(message, StringComparer.Ordinal)) list.Add(message);
    }

    private static string? Str(JsonObject? obj, string key) => obj?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static double? Num(JsonObject? obj, string key)
    {
        if (obj?[key] is not JsonValue value) return null;
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number)) return number;
        if (value.TryGetValue<long>(out var integer)) return integer;
        if (value.TryGetValue<int>(out var small)) return small;
        return null;
    }

    private static bool? Bool(JsonObject? obj, string key) => obj?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static JsonObject? Obj(JsonNode? node) => node as JsonObject;
    private static JsonArray? Arr(JsonNode? node) => node as JsonArray;

    private static bool IsNullNode(JsonNode? node) => node is null || (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null);

    private static bool TryGetString(JsonNode? node, out string text)
    {
        text = "";
        if (node is JsonValue value && value.TryGetValue<string>(out var s)) { text = s; return true; }
        return false;
    }

    private static bool IsNumeric(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<double>(out var d) && double.IsFinite(d)) { number = d; return true; }
        if (value.TryGetValue<long>(out var l)) { number = l; return true; }
        if (value.TryGetValue<int>(out var i)) { number = i; return true; }
        if (value.TryGetValue<decimal>(out var m)) { number = (double)m; return true; }
        return false;
    }

    private static void CollectStrings(JsonNode? node, List<string> texts)
    {
        if (node is JsonObject obj)
        {
            foreach (var (_, child) in obj) CollectStrings(child, texts);
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array) CollectStrings(child, texts);
        }
        else if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            texts.Add(text);
        }
    }

    private static string Fmt(double value) => value == Math.Floor(value) && Math.Abs(value) < 9e15
        ? ((long)value).ToString(CultureInfo.InvariantCulture)
        : value.ToString("R", CultureInfo.InvariantCulture);

    private static IEnumerable<(ProjectItem Item, JsonObject Data)> SectionItems(ProjectPackage payload, string section)
    {
        if (!payload.Sections.TryGetValue(section, out var items) || items is null) yield break;
        foreach (var item in items)
            if (item?.Data is JsonObject data) yield return (item, data);
    }

    private static HashSet<string> TagKeys(ProjectPackage payload)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "tags"))
        {
            if (!string.IsNullOrEmpty(item.Key)) keys.Add(item.Key);
            var device = Str(data, "deviceRef"); var name = Str(data, "name");
            if (!string.IsNullOrWhiteSpace(device) && !string.IsNullOrWhiteSpace(name)) keys.Add($"{device}/{name}");
        }
        return keys;
    }

    private static Dictionary<string, JsonObject> TagDataMap(ProjectPackage payload)
    {
        var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "tags"))
        {
            if (!string.IsNullOrEmpty(item.Key)) map[item.Key] = data;
            var device = Str(data, "deviceRef"); var name = Str(data, "name");
            if (!string.IsNullOrWhiteSpace(device) && !string.IsNullOrWhiteSpace(name)) map.TryAdd($"{device}/{name}", data);
        }
        return map;
    }

    private static Dictionary<string, HashSet<string>> KeysBySection(ProjectPackage payload)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (section, items) in payload.Sections)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (items is not null)
                foreach (var item in items)
                    if (!string.IsNullOrEmpty(item?.Key)) keys.Add(item.Key);
            if (section == "tags")
                foreach (var key in TagKeys(payload)) keys.Add(key);
            result[section] = keys;
        }
        return result;
    }

    private static void CheckTagIds(ProjectPackage payload, PackCheckDraft draft)
    {
        var deviceNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "devices"))
        {
            var name = Str(data, "name") ?? item.Key;
            if (!string.IsNullOrWhiteSpace(name) && !deviceNames.Add(name)) draft.Errors.Add($"设备名称重复：{name}");
        }
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var namesByDevice = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "tags"))
        {
            var key = item.Key ?? "";
            var device = Str(data, "deviceRef");
            var name = Str(data, "name");
            if (string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(name))
                draft.Errors.Add($"测点缺少名称或所属设备：{key}");
            if (!string.IsNullOrWhiteSpace(key) && !seenKeys.Add(key)) draft.Errors.Add($"测点 ID 重复：{key}");
            var computed = $"{device}/{name}";
            if (!string.IsNullOrWhiteSpace(device) && !string.IsNullOrWhiteSpace(name))
            {
                if (!string.Equals(computed, key, StringComparison.Ordinal) && !seenKeys.Add(computed)) draft.Errors.Add($"测点 ID 重复：{computed}");
                if (!namesByDevice.Add(computed)) draft.Errors.Add($"同一设备下测点名称重复：{computed}");
            }
        }
    }

    private static void CheckAlarmBindings(ProjectPackage payload, PackCheckDraft draft)
    {
        if (!payload.Sections.ContainsKey("alarmRules")) return;
        var tagKeys = TagKeys(payload);
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "alarmRules"))
        {
            var itemKey = item.Key ?? "";
            var tagRef = Str(data, "tagRef");
            if (string.IsNullOrWhiteSpace(tagRef)) draft.Errors.Add($"报警规则 {itemKey} 缺少测点绑定 tagRef");
            else if (!tagKeys.Contains(tagRef)) draft.Errors.Add($"报警规则 {itemKey} 引用的测点不存在：{tagRef}");
            var key = Str(data, "key");
            if (string.IsNullOrWhiteSpace(key) || !AlarmKeyPattern.IsMatch(key)) draft.Errors.Add($"报警规则 {itemKey} 缺少合法的规则键 key");
            else if (!string.IsNullOrWhiteSpace(tagRef) && !pairs.Add($"{tagRef}|{key}")) draft.Errors.Add($"报警规则键在同一测点下重复：{tagRef}|{key}");
        }
    }

    private static void CheckScreenBindings(ProjectPackage payload, PackCheckDraft draft)
    {
        if (!payload.Sections.ContainsKey("screens")) return;
        var tagKeys = TagKeys(payload);
        var screenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "screens"))
        {
            if (!string.IsNullOrEmpty(item.Key)) screenKeys.Add(item.Key);
            if (Str(data, "name") is string screenName) screenKeys.Add(screenName);
        }
        var jobKeys = SectionItems(payload, "calcJobs").Select(x => x.Item.Key).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.Ordinal);
        var lineKeys = SectionItems(payload, "productionLines").Select(x => x.Item.Key).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.Ordinal);
        var screenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, data) in SectionItems(payload, "screens"))
        {
            var screenKey = item.Key ?? "";
            if (Str(data, "name") is string name && !screenNames.Add(name)) draft.Errors.Add($"画面名称重复：{name}");
            if (!string.IsNullOrWhiteSpace(Str(data, "areaRef")) || !string.IsNullOrWhiteSpace(Str(data, "folderRef")))
                draft.Errors.Add($"画面 {screenKey} 不能绑定外部区域或目录（模板画面须自包含）");
            var draftDoc = Obj(data["draft"]);
            if (draftDoc is null || Arr(draftDoc["nodes"]) is null)
            {
                draft.Errors.Add($"画面 {screenKey} 的 draft 缺少图元列表");
                continue;
            }
            foreach (var documentName in new[] { "draft", "published" })
            {
                var document = Obj(data[documentName]);
                if (document is null || Arr(document["nodes"]) is not JsonArray nodes) continue;
                var nodeIds = new HashSet<string>(StringComparer.Ordinal);
                var index = 0;
                foreach (var node in nodes)
                {
                    index++;
                    if (node is not JsonObject nodeObject) continue;
                    var nodeId = Str(nodeObject, "id") ?? $"#{index}";
                    if (!nodeIds.Add(nodeId)) draft.Errors.Add($"画面 {screenKey}（{documentName}）图元编号重复：{nodeId}");
                    WalkScreenNode(nodeObject, screenKey, documentName, nodeId, tagKeys, screenKeys, jobKeys, lineKeys, draft.Errors);
                }
            }
        }
    }

    private static void WalkScreenNode(JsonNode? node, string screenKey, string documentName, string nodeId,
        HashSet<string> tagKeys, HashSet<string> screenKeys, HashSet<string> jobKeys, HashSet<string> lineKeys, List<string> errors)
    {
        if (node is JsonObject obj)
        {
            foreach (var (field, value) in obj.ToList())
            {
                if (field is "tagId" or "alarmTagId" or "screenId" && IsNumeric(value, out var numeric))
                {
                    AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 不能写死内部编号 {field}={Fmt(numeric)}");
                    continue;
                }
                if (field is "tagRef" or "alarmTagRef")
                {
                    if (!IsNullNode(value))
                    {
                        if (!TryGetString(value, out var text) || string.IsNullOrWhiteSpace(text)) { if (!IsNullNode(value)) AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 {field} 引用不存在的测点：{value?.ToJsonString() ?? ""}"); }
                        else if (!tagKeys.Contains(text)) AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 {field} 引用不存在的测点：{text}");
                    }
                    continue;
                }
                if (field is "tagRefs" or "screenRefs")
                {
                    if (IsNullNode(value)) continue;
                    if (value is not JsonArray array) { AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 {field} 须为数组"); continue; }
                    var target = field == "tagRefs" ? tagKeys : screenKeys;
                    var targetLabel = field == "tagRefs" ? "测点" : "画面";
                    foreach (var entry in array)
                    {
                        if (!TryGetString(entry, out var text) || string.IsNullOrWhiteSpace(text) || !target.Contains(text))
                            AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 {field} 引用不存在的{targetLabel}：{entry?.ToJsonString() ?? ""}");
                    }
                    continue;
                }
                if (field == "screenRef")
                {
                    if (!IsNullNode(value) && (!TryGetString(value, out var text) || string.IsNullOrWhiteSpace(text) || !screenKeys.Contains(text)))
                        AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 screenRef 引用不存在的画面：{value?.ToJsonString() ?? ""}");
                    continue;
                }
                if (field == "jobRef")
                {
                    if (!IsNullNode(value) && (!TryGetString(value, out var text) || string.IsNullOrWhiteSpace(text) || !jobKeys.Contains(text)))
                        AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 jobRef 引用不存在的计算任务：{value?.ToJsonString() ?? ""}");
                    continue;
                }
                if (field == "lineRef")
                {
                    if (!IsNullNode(value) && (!TryGetString(value, out var text) || string.IsNullOrWhiteSpace(text) || !lineKeys.Contains(text)))
                        AddUnique(errors, $"画面 {screenKey}（{documentName}）图元 {nodeId} 的 lineRef 引用不存在的产线：{value?.ToJsonString() ?? ""}");
                    continue;
                }
                WalkScreenNode(value, screenKey, documentName, nodeId, tagKeys, screenKeys, jobKeys, lineKeys, errors);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array) WalkScreenNode(child, screenKey, documentName, nodeId, tagKeys, screenKeys, jobKeys, lineKeys, errors);
        }
    }

    private static void CheckReportReferences(ProjectPackage payload, PackCheckDraft draft)
    {
        if (!payload.Sections.ContainsKey("reportTemplates")) return;
        var tagKeys = TagKeys(payload);
        var jobKeys = SectionItems(payload, "calcJobs").Select(x => x.Item.Key).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.Ordinal);
        foreach (var (item, data) in SectionItems(payload, "reportTemplates"))
        {
            var reportKey = item.Key ?? "";
            if (Arr(data["columns"]) is not JsonArray columns) { draft.Errors.Add($"报表 {reportKey} 缺少列定义"); continue; }
            var seenColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var columnIndex = 0;
            foreach (var columnNode in columns)
            {
                columnIndex++;
                if (columnNode is not JsonObject column) continue;
                var columnKey = Str(column, "key") ?? $"#{columnIndex}";
                if (columnKey.StartsWith('#')) draft.Errors.Add($"报表 {reportKey} 列键无效：{columnKey}");
                else if (!ColumnKeyPattern.IsMatch(columnKey)) draft.Errors.Add($"报表 {reportKey} 列键无效：{columnKey}");
                else if (!seenColumns.Add(columnKey)) draft.Errors.Add($"报表 {reportKey} 列键重复：{columnKey}");
                var kind = Str(column, "kind");
                if (kind is null || !ReportKinds.Contains(kind)) continue;
                var tagRef = Str(column, "tagRef");
                if (ReportTagColumnKinds.Contains(kind))
                {
                    if (string.IsNullOrWhiteSpace(tagRef)) draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 类型 {kind} 必须绑定测点 tagRef");
                    else if (!tagKeys.Contains(tagRef)) draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 引用了不存在的测点：{tagRef}");
                }
                else if (!string.IsNullOrWhiteSpace(tagRef))
                {
                    draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 类型 {kind} 不应绑定测点：{tagRef}");
                }
                if (kind == "CalcSnapshot")
                {
                    var jobRef = Str(column, "jobRef");
                    if (string.IsNullOrWhiteSpace(jobRef) || !jobKeys.Contains(jobRef))
                        draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 引用了不存在的计算任务：{jobRef ?? ""}");
                }
                else if (!string.IsNullOrWhiteSpace(Str(column, "jobRef")))
                {
                    draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 只有 CalcSnapshot 可以绑定 jobRef");
                }
                if (kind == "AlarmCount" && Num(column, "minLevel") is double minLevel && (minLevel != Math.Floor(minLevel) || minLevel is < 0 or > 3))
                    draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 的最低等级须为 0～3");
                if (kind == "Formula" && Str(column, "formula") is string formula)
                {
                    foreach (Match match in FormulaVariablePattern.Matches(formula))
                    {
                        var variable = match.Groups[1].Value;
                        if (variable.Equals(columnKey, StringComparison.OrdinalIgnoreCase) || !seenColumns.Contains(variable))
                            draft.Errors.Add($"报表 {reportKey} 的列 {columnKey} 的公式引用了未在前面定义的列 ${variable}");
                    }
                }
            }
        }
    }

    private static void CheckRecipeFields(ProjectPackage payload, PackCheckDraft draft)
    {
        if (!payload.Sections.ContainsKey("recipeTemplates")) return;
        var tagData = TagDataMap(payload);
        var templateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, data) in SectionItems(payload, "recipeTemplates"))
        {
            var templateKey = item.Key ?? "";
            if (Str(data, "name") is string templateName && !templateNames.Add(templateName)) draft.Errors.Add($"配方模板名称重复：{templateName}");
            if (Arr(data["parameters"]) is not JsonArray parameters)
            {
                draft.Errors.Add($"配方 {templateKey} 缺少参数定义");
                continue;
            }
            var bounds = new Dictionary<string, (double? Min, double? Max)>(StringComparer.Ordinal);
            var paramIndex = 0;
            foreach (var parameterNode in parameters)
            {
                paramIndex++;
                if (parameterNode is not JsonObject parameter) continue;
                var paramKey = Str(parameter, "key");
                if (string.IsNullOrWhiteSpace(paramKey) || bounds.ContainsKey(paramKey))
                {
                    draft.Errors.Add($"配方 {templateKey} 参数键无效或重复：{paramKey ?? $"#{paramIndex}"}");
                    continue;
                }
                var tagRef = Str(parameter, "tagRef");
                if (string.IsNullOrWhiteSpace(tagRef) || !tagData.TryGetValue(tagRef, out var tag))
                    draft.Errors.Add($"配方 {templateKey} 参数 {paramKey} 引用的测点不存在：{tagRef ?? ""}");
                else if (Bool(tag, "writable") != true)
                    draft.Errors.Add($"配方 {templateKey} 参数 {paramKey} 绑定的测点不可写：{tagRef}");
                var min = Num(parameter, "min");
                var max = Num(parameter, "max");
                if (min is double minValue && max is double maxValue && minValue > maxValue)
                    draft.Errors.Add($"配方 {templateKey} 参数 {paramKey} 的最小值不能大于最大值");
                var defaultValue = Num(parameter, "defaultValue");
                if (defaultValue is not double def)
                    draft.Errors.Add($"配方 {templateKey} 参数 {paramKey} 缺少有效的默认值");
                else if ((min is double lower && def < lower) || (max is double upper && def > upper))
                    draft.Errors.Add($"配方 {templateKey} 参数 {paramKey} 的默认值超出范围");
                bounds[paramKey] = (min, max);
            }
            var staging = Str(data, "stagingApplyTagRef");
            if (!string.IsNullOrWhiteSpace(staging))
            {
                if (!tagData.TryGetValue(staging, out var stagingTag))
                    draft.Errors.Add($"配方 {templateKey} 的整组生效信号引用的测点不存在：{staging}");
                else if (Bool(stagingTag, "writable") != true)
                    draft.Errors.Add($"配方 {templateKey} 的整组生效信号绑定的测点不可写：{staging}");
            }
            if (Arr(data["recipes"]) is not JsonArray recipes)
            {
                draft.Errors.Add($"配方 {templateKey} 缺少 recipes 列表");
                continue;
            }
            var recipeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var recipeIndex = 0;
            foreach (var recipeNode in recipes)
            {
                recipeIndex++;
                if (recipeNode is not JsonObject recipe) continue;
                var recipeName = Str(recipe, "name") ?? $"#{recipeIndex}";
                if (Str(recipe, "name") is string name && !recipeNames.Add(name)) draft.Errors.Add($"配方模板 {templateKey} 下配方名称重复：{name}");
                if (Arr(recipe["values"]) is not JsonArray values)
                {
                    draft.Errors.Add($"配方 {templateKey}/{recipeName} 缺少参数值列表");
                    continue;
                }
                var seenValues = new HashSet<string>(StringComparer.Ordinal);
                foreach (var valueNode in values)
                {
                    if (valueNode is not JsonObject valueEntry) continue;
                    var valueKey = Str(valueEntry, "key");
                    if (string.IsNullOrWhiteSpace(valueKey)) continue;
                    if (!seenValues.Add(valueKey))
                    {
                        draft.Errors.Add($"配方 {templateKey}/{recipeName} 参数键重复赋值：{valueKey}");
                        continue;
                    }
                    if (!bounds.TryGetValue(valueKey, out var limit))
                    {
                        draft.Errors.Add($"配方 {templateKey}/{recipeName} 包含未定义的参数：{valueKey}");
                        continue;
                    }
                    if (Num(valueEntry, "value") is not double value)
                    {
                        draft.Errors.Add($"配方 {templateKey}/{recipeName} 参数 {valueKey} 的值无效");
                        continue;
                    }
                    if ((limit.Min is double minimum && value < minimum) || (limit.Max is double maximum && value > maximum))
                        draft.Errors.Add($"配方 {templateKey}/{recipeName} 参数 {valueKey} 的值 {Fmt(value)} 超出范围");
                }
                var missing = bounds.Keys.Where(k => !seenValues.Contains(k)).ToList();
                if (missing.Count > 0) draft.Errors.Add($"配方 {templateKey}/{recipeName} 缺少参数值：{string.Join("、", missing)}");
            }
        }
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else quoted = false;
                }
                else current.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { result.Add(current.ToString()); current.Clear(); }
            else current.Append(ch);
        }
        result.Add(current.ToString());
        return result;
    }

    private static void CheckSimulationCoverage(ProjectPackage payload, PackCheckDraft draft, List<IndustryPackAttachment>? attachments)
    {
        var attachment = attachments?.FirstOrDefault(x => x is not null && (x.Key == "simulation-points" || x.Kind == "simulationPoints"));
        if (attachment?.Content is null)
        {
            draft.Skipped = true;
            return;
        }
        var lines = attachment.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (lines.Count == 0) { draft.Errors.Add("模拟点表缺少列：tag、address_offset、unit、min、max、writable"); return; }
        var headers = ParseCsvLine(lines[0].TrimStart('\uFEFF')).Select(x => x.Trim()).ToList();
        var required = new[] { "tag", "address_offset", "unit", "min", "max", "writable" };
        var missingColumns = required.Where(x => !headers.Contains(x, StringComparer.Ordinal)).ToList();
        if (missingColumns.Count > 0) draft.Errors.Add($"模拟点表缺少列：{string.Join("、", missingColumns)}");
        int Index(string name) => headers.FindIndex(x => x == name);
        var tagIndex = Index("tag");
        int offsetIndex = Index("address_offset"), unitIndex = Index("unit"), minIndex = Index("min"), maxIndex = Index("max"), writableIndex = Index("writable");
        if (tagIndex < 0 || offsetIndex < 0 || unitIndex < 0 || minIndex < 0 || maxIndex < 0 || writableIndex < 0) return;
        var rows = new Dictionary<string, (int Offset, string Unit, double Min, double Max, bool Writable)>(StringComparer.Ordinal);
        for (var lineIndex = 1; lineIndex < lines.Count; lineIndex++)
        {
            var cells = ParseCsvLine(lines[lineIndex]);
            string Cell(int index) => index >= 0 && index < cells.Count ? cells[index].Trim() : "";
            var tag = Cell(tagIndex);
            if (string.IsNullOrWhiteSpace(tag)) { draft.Errors.Add($"模拟点表第 {lineIndex + 1} 行缺少 tag"); continue; }
            if (rows.ContainsKey(tag)) { draft.Errors.Add($"模拟点重复：{tag}"); continue; }
            if (!int.TryParse(Cell(offsetIndex), NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) || offset is < 0 or > 65535
                || !double.TryParse(Cell(minIndex), NumberStyles.Float, CultureInfo.InvariantCulture, out var min)
                || !double.TryParse(Cell(maxIndex), NumberStyles.Float, CultureInfo.InvariantCulture, out var max))
            {
                draft.Errors.Add($"模拟点 {tag} 的 address_offset/min/max 必须为数字");
                continue;
            }
            var writableText = Cell(writableIndex).ToLowerInvariant();
            if (writableText is not ("true" or "false" or "1" or "0" or "yes" or "no")) { draft.Errors.Add($"模拟点 {tag} 的 writable 须为布尔值"); continue; }
            rows[tag] = (offset, Cell(unitIndex), min, max, writableText is "true" or "1" or "yes");
        }
        var tags = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (_, data) in SectionItems(payload, "tags"))
            if (Str(data, "name") is string name) tags[name] = data;
        foreach (var name in tags.Keys)
            if (!rows.ContainsKey(name)) draft.Errors.Add($"模拟点未覆盖必需测点：{name}");
        foreach (var (tag, row) in rows)
        {
            if (!tags.TryGetValue(tag, out var tagData))
            {
                draft.Errors.Add($"模拟点引用了不存在的测点：{tag}");
                continue;
            }
            if ((Bool(tagData, "writable") ?? false) != row.Writable)
                draft.Errors.Add($"模拟点 {tag} 的 writable 与测点不一致：{row.Writable.ToString().ToLowerInvariant()}≠{(Bool(tagData, "writable") ?? false).ToString().ToLowerInvariant()}");
            var unit = Str(tagData, "unit") ?? "";
            if (unit != row.Unit) draft.Errors.Add($"模拟点 {tag} 的 unit 与测点不一致：{row.Unit}≠{unit}");
            if (Num(tagData, "minValue") is double minValue && Math.Abs(minValue - row.Min) > 1e-9)
                draft.Errors.Add($"模拟点 {tag} 的 min 与测点不一致：{Fmt(row.Min)}≠{Fmt(minValue)}");
            if (Num(tagData, "maxValue") is double maxValue && Math.Abs(maxValue - row.Max) > 1e-9)
                draft.Errors.Add($"模拟点 {tag} 的 max 与测点不一致：{Fmt(row.Max)}≠{Fmt(maxValue)}");
            var address = Str(tagData, "address") ?? "";
            var offsetMatch = AddressOffsetPattern.Match(address);
            var expectedOffset = offsetMatch.Success
                ? (offsetMatch.Groups[1].Value == "-" ? -int.Parse(offsetMatch.Groups[2].Value, CultureInfo.InvariantCulture) : int.Parse(offsetMatch.Groups[2].Value, CultureInfo.InvariantCulture))
                : 0;
            if (offsetMatch.Success && row.Offset != expectedOffset)
                draft.Errors.Add($"模拟点 {tag} 的 address_offset 与测点不一致：{row.Offset}≠{expectedOffset}");
        }
    }

    private static void CheckUninstallRestore(ProjectPackage payload, PackCheckDraft draft)
    {
        // 1) 每个分区的对象键不能为空或重复。
        foreach (var (section, items) in payload.Sections)
        {
            if (items is null) continue;
            var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in items)
            {
                index++;
                if (item is null) { draft.Errors.Add($"{label}[{index}] 缺少内容"); continue; }
                if (string.IsNullOrWhiteSpace(item.Key)) { draft.Errors.Add($"{label}[{index}] 键不能为空"); continue; }
                if (!seen.Add(item.Key)) draft.Errors.Add($"{label} 键重复：{item.Key}");
                if (item.Data is null) draft.Errors.Add($"{label} {item.Key} 缺少 data");
            }
        }
        var keysBySection = KeysBySection(payload);
        var edges = new HashSet<(string Source, string Target)>();
        foreach (var (section, items) in payload.Sections)
        {
            if (items is null) continue;
            var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
            foreach (var item in items)
            {
                if (item?.Data is not JsonObject data) continue;
                var itemKey = item.Key ?? "";
                if (section == "objectTemplates")
                {
                    CheckObjectTemplateDocument(itemKey, data, draft.Errors);
                    continue;
                }
                WalkTemplateReferences(data, section, label, itemKey, keysBySection, edges, draft.Errors);
            }
        }
        // 2) 模板必须自包含：按“没有任何剩余分区引用它即可先卸载”的拓扑顺序模拟完整卸载；存在循环则无法确定安全卸载顺序。
        var remaining = payload.Sections.Where(x => x.Value is { Count: > 0 }).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var ready = remaining.Where(section => !edges.Any(edge => edge.Source != section && edge.Target == section && remaining.Contains(edge.Source)))
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (ready.Count == 0)
            {
                var labels = remaining.OrderBy(x => x, StringComparer.Ordinal).Select(x => ProjectFormat.SectionLabels.GetValueOrDefault(x, x));
                draft.Errors.Add($"模板对象引用存在循环，无法确定完整卸载顺序：{string.Join("、", labels)}");
                break;
            }
            foreach (var section in ready) { remaining.Remove(section); removed.Add(section); }
        }
        // 3) 恢复：卸载后依据保留快照重新加入所有对象，应回到与安装时一致的完整对象集合（键与分区一一对应）。
        var restoredKeys = payload.Sections.Where(x => x.Value is { Count: > 0 }).ToDictionary(x => x.Key, x => x.Value.Select(i => i.Key).ToHashSet(StringComparer.Ordinal));
        foreach (var (section, items) in payload.Sections)
        {
            if (items is null || items.Count == 0) continue;
            if (!restoredKeys.TryGetValue(section, out var keys) || items.Any(i => !keys.Contains(i.Key!)))
                draft.Errors.Add($"模板 {ProjectFormat.SectionLabels.GetValueOrDefault(section, section)} 卸载后恢复的对象集合不完整");
        }
        _ = removed;
    }

    private static void WalkTemplateReferences(JsonNode? node, string section, string sectionLabel, string itemKey,
        Dictionary<string, HashSet<string>> keysBySection, HashSet<(string Source, string Target)> edges, List<string> errors)
    {
        if (node is JsonObject obj)
        {
            foreach (var (field, value) in obj.ToList())
            {
                if (TemplateInternalIdFields.Contains(field, StringComparer.Ordinal) && IsNumeric(value, out var numericId))
                {
                    AddUnique(errors, $"{sectionLabel} {itemKey} 的 {field} 写死了内部编号 {Fmt(numericId)}");
                    continue;
                }
                if (ProjectFormat.RefTargets.TryGetValue(field, out var target))
                {
                    if (IsNullNode(value)) continue;
                    if (value is JsonArray array)
                    {
                        foreach (var entry in array)
                        {
                            if (IsNullNode(entry)) continue;
                            CheckReference(entry, field, target, section, sectionLabel, itemKey, keysBySection, edges, errors);
                        }
                    }
                    else CheckReference(value, field, target, section, sectionLabel, itemKey, keysBySection, edges, errors);
                    continue;
                }
                if (ProjectFormat.ExpressionFields.Contains(field) && TryGetString(value, out var expression))
                {
                    foreach (Match match in ProjectFormat.KeyReference.Matches(expression))
                    {
                        var tagKey = match.Groups[1].Value;
                        if (!keysBySection.TryGetValue("tags", out var tagKeys) || !tagKeys.Contains(tagKey))
                            AddUnique(errors, $"{sectionLabel} {itemKey} 的 {field} 表达式引用了不存在的测点：{tagKey}");
                        else edges.Add((section, "tags"));
                    }
                    if (ProjectFormat.IdReference.IsMatch(expression))
                        AddUnique(errors, $"{sectionLabel} {itemKey} 的 {field} 表达式不能写死内部编号");
                    continue;
                }
                WalkTemplateReferences(value, section, sectionLabel, itemKey, keysBySection, edges, errors);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array) WalkTemplateReferences(child, section, sectionLabel, itemKey, keysBySection, edges, errors);
        }
    }

    private static void CheckReference(JsonNode? node, string field, string? target, string section, string sectionLabel, string itemKey,
        Dictionary<string, HashSet<string>> keysBySection, HashSet<(string Source, string Target)> edges, List<string> errors)
    {
        if (target is null)
        {
            AddUnique(errors, $"模板对象 {sectionLabel} {itemKey} 的 {field} 引用外部环境对象 {node?.ToJsonString() ?? ""}，无法完整卸载/恢复");
            return;
        }
        if (!TryGetString(node, out var reference) || string.IsNullOrWhiteSpace(reference))
        {
            AddUnique(errors, $"{sectionLabel} {itemKey} 的 {field} 引用值无效：{node?.ToJsonString() ?? ""}");
            return;
        }
        if (!keysBySection.TryGetValue(target, out var targetKeys) || !targetKeys.Contains(reference))
        {
            var targetLabel = ProjectFormat.SectionLabels.GetValueOrDefault(target, target);
            AddUnique(errors, $"{sectionLabel} {itemKey} 的 {field} 引用了不存在的{targetLabel}：{reference}");
            return;
        }
        edges.Add((section, target));
    }

    private static void CheckObjectTemplateDocument(string itemKey, JsonObject data, List<string> errors)
    {
        var name = Str(data, "name") ?? itemKey;
        var documents = new List<(string Label, JsonObject Document)>();
        if (Obj(data["draft"]) is JsonObject draft) documents.Add(("draft", draft));
        else errors.Add($"对象模板 {name} 缺少草稿文档");
        var versionNumbers = new HashSet<int>();
        if (Arr(data["versions"]) is JsonArray versions)
        {
            var index = 0;
            foreach (var versionNode in versions)
            {
                index++;
                if (versionNode is not JsonObject versionEntry) continue;
                if (!IsNumeric(versionEntry["version"], out var number) || number < 1 || number != Math.Floor(number) || !versionNumbers.Add((int)number))
                    errors.Add($"对象模板 {name} 的发布版本号无效或重复：{versionEntry["version"]?.ToJsonString() ?? $"#{index}"}");
                if (Obj(versionEntry["document"]) is JsonObject versionDocument) documents.Add(($"v{number}", versionDocument));
            }
        }
        foreach (var (label, document) in documents)
        {
            var tagKeys = new HashSet<string>(StringComparer.Ordinal);
            var tagNames = new HashSet<string>(StringComparer.Ordinal);
            var offsets = new HashSet<int>();
            if (Arr(document["tags"]) is JsonArray tags)
            {
                foreach (var tagNode in tags)
                {
                    if (tagNode is not JsonObject tag) continue;
                    var tagKey = Str(tag, "key");
                    if (string.IsNullOrWhiteSpace(tagKey) || !tagKeys.Add(tagKey)) { errors.Add($"对象模板 {name} 测点键无效或重复：{tagKey ?? ""}"); continue; }
                    var properties = Obj(tag["properties"]);
                    if (Str(properties, "name") is string tagName && !tagNames.Add(tagName)) errors.Add($"对象模板 {name} 测点名称重复：{tagName}");
                    if (Num(tag, "addressOffset") is double offset && offset >= 0 && offset <= 65535 && offset == Math.Floor(offset))
                    {
                        if (!offsets.Add((int)offset)) errors.Add($"对象模板 {name} 测点 {tagKey} 的地址偏移重复：{Fmt(offset)}");
                    }
                    else errors.Add($"对象模板 {name} 测点 {tagKey} 缺少整数 addressOffset");
                }
            }
            if (Arr(document["alarms"]) is JsonArray alarms)
            {
                var alarmKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var alarmNode in alarms)
                {
                    if (alarmNode is not JsonObject alarm) continue;
                    var alarmKey = Str(alarm, "key");
                    if (string.IsNullOrWhiteSpace(alarmKey) || !alarmKeys.Add(alarmKey)) { errors.Add($"对象模板 {name} 报警键无效或重复：{alarmKey ?? ""}"); continue; }
                    var tagKey = Str(alarm, "tagKey");
                    if (string.IsNullOrWhiteSpace(tagKey) || !tagKeys.Contains(tagKey))
                        errors.Add($"对象模板 {name} 报警 {alarmKey} 引用了不存在的测点逻辑键：{tagKey ?? ""}");
                }
            }
            var bindingKeys = new HashSet<string>(StringComparer.Ordinal);
            if (document["bindings"] is JsonObject bindings)
            {
                foreach (var (bindingKey, bindingValue) in bindings)
                {
                    bindingKeys.Add(bindingKey);
                    if (!TryGetString(bindingValue, out var tagKey) || !tagKeys.Contains(tagKey))
                        errors.Add($"对象模板 {name} 绑定 {bindingKey} 引用了不存在的测点逻辑键：{bindingValue?.ToJsonString() ?? ""}");
                }
            }
            if (document["actionBindings"] is JsonObject actionBindings)
            {
                foreach (var (bindingKey, bindingValue) in actionBindings)
                {
                    if (!TryGetString(bindingValue, out var tagKey) || !tagKeys.Contains(tagKey))
                        errors.Add($"对象模板 {name} 动作绑定 {bindingKey} 引用了不存在的测点逻辑键：{bindingValue?.ToJsonString() ?? ""}");
                }
            }
            if (Obj(document["panel"]) is JsonObject panel && Arr(panel["nodes"]) is JsonArray nodes)
            {
                var nodeIds = new HashSet<string>(StringComparer.Ordinal);
                var index = 0;
                foreach (var node in nodes)
                {
                    index++;
                    if (node is not JsonObject nodeObject) continue;
                    var nodeId = Str(nodeObject, "id") ?? $"#{index}";
                    if (!nodeIds.Add(nodeId)) errors.Add($"对象模板 {name} 面板图元编号重复：{nodeId}");
                    foreach (var idField in new[] { "tagId", "alarmTagId" })
                        if (!IsNullNode(nodeObject[idField]) && IsNumeric(nodeObject[idField], out var numeric))
                            errors.Add($"对象模板 {name} 面板图元 {nodeId} 不能写死 {idField}={Fmt(numeric)}");
                    foreach (var bindField in new[] { "bind", "alarmBind" })
                    {
                        if (IsNullNode(nodeObject[bindField])) continue;
                        if (!TryGetString(nodeObject[bindField], out var placeholder) || !bindingKeys.Contains(placeholder))
                            errors.Add($"对象模板 {name} 面板图元 {nodeId} 的 {bindField} 未在 bindings 中定义：{nodeObject[bindField]?.ToJsonString() ?? ""}");
                    }
                    if (nodeObject["action"] is JsonObject action)
                    {
                        if (!IsNullNode(action["tagId"]) && IsNumeric(action["tagId"], out var actionTagId))
                            errors.Add($"对象模板 {name} 面板图元 {nodeId} 不能写死 tagId={Fmt(actionTagId)}");
                        if (!IsNullNode(action["bind"]) && (!TryGetString(action["bind"], out var actionBind) || !bindingKeys.Contains(actionBind)))
                            errors.Add($"对象模板 {name} 面板图元 {nodeId} 的 action.bind 未在 bindings 中定义：{action["bind"]?.ToJsonString() ?? ""}");
                    }
                }
            }
        }
    }
}