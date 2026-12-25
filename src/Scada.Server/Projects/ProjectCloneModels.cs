using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scada.Server.Projects;

/// <summary>从模板新建工程（01 工程模板复制）的预览与提交模型。</summary>
public sealed record ProjectCloneRequest(
    string PackId,
    Dictionary<string, string>? Parameters = null,
    string? BaseSha = null,
    string? PreviewToken = null);

public sealed record ProjectCloneObject(
    string Section,
    string SectionLabel,
    string SourceKey,
    string TargetKey,
    IReadOnlyList<string> Areas);

/// <summary>待绑定项：凭据字段或未绑定占位符不随模板复制，留空并在目标站重新绑定。</summary>
public sealed record ProjectClonePendingBinding(string Section, string Key, string Field, string Reason);

/// <summary>外部连接：目标站将配置的设备端点；新设备初始停用，需现场核对后再启用。</summary>
public sealed record ProjectCloneExternalConnection(
    string Section, string Key, string Protocol, string Host, int Port, string StationNumber, bool EnabledAfterClone);

public sealed record ProjectCloneExcluded(string Section, string SectionLabel, int Count, string Reason);

public sealed record ProjectCloneManualReview(string Section, string Key, string Field, string Reason);

/// <summary>复制后的安全默认策略与提示：用于界面展示与审计留痕。</summary>
public sealed record ProjectCloneSafety(
    bool DevicesDisabled,
    int Devices,
    bool CalcJobsDisabled,
    int CalcJobs,
    bool WriteControlDisabled,
    int ControlItems,
    IReadOnlyList<ProjectCloneExcluded> ExcludedSections,
    IReadOnlyList<string> Notes);

public sealed class ProjectClonePrepared
{
    public ProjectPackage Payload { get; init; } = new();
    public List<ProjectCloneObject> Objects { get; } = [];
    public List<ProjectClonePendingBinding> PendingBindings { get; } = [];
    public List<ProjectCloneExternalConnection> ExternalConnections { get; } = [];
    public List<ProjectCloneExcluded> ExcludedSections { get; } = [];
    public List<ProjectCloneManualReview> ManualReviews { get; } = [];
    public ProjectCloneSafety Safety { get; set; } = new(true, 0, true, 0, true, 0, [], []);
}

public sealed record ProjectCloneMapping(
    string Section,
    string SectionLabel,
    string SourceKey,
    string TargetKey,
    string Action,
    string ActionLabel,
    IReadOnlyList<string> Areas,
    IReadOnlyList<string> ManualReview);

public sealed record ProjectCloneSummary(
    int Total, int Added, int Reused, int Conflicts, int Excluded, int PendingBindings, int ManualReviews);

public sealed record ProjectClonePreview(
    string PackId,
    string PackName,
    string PackVersion,
    string PackSource,
    string PackChecksum,
    IReadOnlyDictionary<string, string> Parameters,
    string BaseSha,
    string? PreviewToken,
    IReadOnlyList<ProjectCloneMapping> Mappings,
    ProjectCloneSummary Summary,
    IReadOnlyList<ProjectClonePendingBinding> PendingBindings,
    IReadOnlyList<ProjectCloneExternalConnection> ExternalConnections,
    IReadOnlyList<ProjectCloneExcluded> ExcludedSections,
    ProjectCloneSafety Safety,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Forbidden,
    bool Ready);

public sealed record ProjectCloneCommitResult(
    ProjectApplyResult Apply,
    int? RecordId,
    IReadOnlyList<ProjectCloneMapping> Mappings,
    ProjectCloneSafety Safety);

/// <summary>
/// 工程模板复制的纯逻辑规划器：对已渲染的工程包做安全裁剪、凭据清理、占位符扫描与人工复核标记。
/// 不访问数据库；同一输入重复执行结果一致，便于预览与提交使用同一份变换。
/// </summary>
public static class ProjectClonePlanner
{
    /// <summary>
    /// 默认不随模板复制的分区：授权/角色由目标站本地管理；写控制策略与顺控默认不复制，需目标站确认联锁与权限后配置。
    /// 用户、证书、历史、生产记录、审计、待执行命令与通知收件人不在工程包分区内，天然不会复制。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultExcludedSections = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["roles"] = "角色与授权由目标站本地管理，不随模板复制",
        ["controlPoints"] = "写控制策略默认不复制，需目标站确认联锁与权限后配置",
        ["controlSequences"] = "顺控策略默认不复制，需目标站确认联锁与权限后配置",
    };

    private static readonly Regex SensitiveField = new(
        "^(password|passwd|pwd|passwordHash|opcPasswordProtected|secret|token|accessToken|refreshToken|api[_-]?key|credential|credentials|private[_-]?key|certificate|clientSecret|connectionString)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LeftoverPlaceholder = new(@"\{\{[^{}]+\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ProjectClonePrepared Prepare(ProjectPackage rendered, ProjectPackage? sourceTemplate = null)
    {
        var payload = JsonSerializer.Deserialize<ProjectPackage>(
            JsonSerializer.Serialize(rendered, ProjectFormat.Json), ProjectFormat.Json)
            ?? throw new ProjectException("模板渲染结果为空，无法预览");
        var prepared = new ProjectClonePrepared { Payload = payload };
        var deviceCount = 0;
        var calcJobCount = 0;
        var controlItems = 0;

        foreach (var section in ProjectFormat.Sections)
        {
            var items = payload.Section(section);
            // 只读取源模板，不能调用 Section()：它会把缺失分区补进源模板，污染内置清单并导致后续校验和变化。
            var sourceItems = sourceTemplate is not null && sourceTemplate.Sections.TryGetValue(section, out var existingSource)
                ? existingSource : [];
            if (DefaultExcludedSections.TryGetValue(section, out var exclusionReason))
            {
                if (items.Count == 0) continue;
                prepared.ExcludedSections.Add(new ProjectCloneExcluded(
                    section, ProjectFormat.SectionLabels[section], items.Count, exclusionReason));
                if (section is "controlPoints" or "controlSequences") controlItems += items.Count;
                items.Clear();
                continue;
            }
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var sourceKey = i < sourceItems.Count ? sourceItems[i].Key : item.Key;
                prepared.Objects.Add(new ProjectCloneObject(
                    section, ProjectFormat.SectionLabels[section], sourceKey, item.Key, item.Areas ?? []));
                if (item.Data is not JsonObject data) continue;
                ScrubNode(data, section, item.Key, "$", prepared);
                switch (section)
                {
                    case "devices":
                        // 新设备初始停用：先做模拟检查，再由目标站管理员逐项启用；同时列出目标站要核对的连接端点。
                        data["enabled"] = false;
                        deviceCount++;
                        prepared.ExternalConnections.Add(new ProjectCloneExternalConnection(
                            section, item.Key, ReadText(data, "protocol"), ReadText(data, "host"),
                            ReadInt(data, "port"), ReadText(data, "stationNumber"), false));
                        break;
                    case "calcJobs":
                        // 脚本调度初始停用；脚本中拼接地址的列入人工复核。
                        data["enabled"] = false;
                        calcJobCount++;
                        if (HasDynamicAddress(data, "script"))
                            prepared.ManualReviews.Add(new ProjectCloneManualReview(
                                section, item.Key, "script", "脚本包含动态地址拼接，需人工复核后再启用"));
                        break;
                    case "scriptLibraries":
                        prepared.ManualReviews.Add(new ProjectCloneManualReview(
                            section, item.Key, "script", "脚本库内容需人工复核（动态地址/逻辑不随模板自动改写）"));
                        break;
                }
            }
        }

        prepared.Safety = new ProjectCloneSafety(
            DevicesDisabled: true,
            Devices: deviceCount,
            CalcJobsDisabled: true,
            CalcJobs: calcJobCount,
            WriteControlDisabled: true,
            ControlItems: controlItems,
            ExcludedSections: prepared.ExcludedSections.ToList(),
            Notes:
            [
                "新设备初始停用，请先完成模拟检查，再由目标站管理员逐项启用",
                "计算任务（脚本调度）初始停用，复核脚本内容后再启用",
                "写控制策略与顺控默认不复制，确认联锁与权限后再配置",
                "用户、授权、证书、历史、生产记录、审计、待执行命令与通知收件人不会随模板复制",
                "设备地址、端口与站号需在目标站现场核对后启用，避免误连原设备"
            ]);
        return prepared;
    }

    public static string ActionLabel(string action) => action switch
    {
        "add" => "新增",
        "unchanged" => "复用",
        "skip" => "冲突（跳过）",
        "update" => "冲突（覆盖）",
        "rename" => "冲突（改名）",
        "delete" => "删除",
        _ => "未判定"
    };

    public static bool IsConflict(string action) => action is "skip" or "update" or "rename";

    private static bool HasDynamicAddress(JsonObject data, string field)
    {
        if (data[field] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            return false;
        return text.Contains("Address", StringComparison.OrdinalIgnoreCase)
            || text.Contains("address", StringComparison.OrdinalIgnoreCase);
    }

    private static void ScrubNode(JsonNode? node, string section, string key, string path, ProjectClonePrepared prepared)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(pair => pair.Key).ToList())
                {
                    var childPath = $"{path}.{name}";
                    var value = obj[name];
                    if (SensitiveField.IsMatch(name) && value is JsonValue sensitive
                        && sensitive.TryGetValue<string>(out var secret) && !string.IsNullOrWhiteSpace(secret))
                    {
                        obj[name] = "";
                        prepared.PendingBindings.Add(new ProjectClonePendingBinding(
                            section, key, childPath, "凭据不随模板复制，需在目标站重新绑定"));
                        continue;
                    }
                    if (value is JsonValue textValue && textValue.TryGetValue<string>(out var text)
                        && LeftoverPlaceholder.IsMatch(text))
                    {
                        obj[name] = LeftoverPlaceholder.Replace(text, "");
                        prepared.PendingBindings.Add(new ProjectClonePendingBinding(
                            section, key, childPath, "模板占位符未绑定，需在目标站补充"));
                        continue;
                    }
                    ScrubNode(value, section, key, childPath, prepared);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var childPath = $"{path}[{i}]";
                    if (array[i] is JsonValue itemValue && itemValue.TryGetValue<string>(out var text)
                        && LeftoverPlaceholder.IsMatch(text))
                    {
                        array[i] = LeftoverPlaceholder.Replace(text, "");
                        prepared.PendingBindings.Add(new ProjectClonePendingBinding(
                            section, key, childPath, "模板占位符未绑定，需在目标站补充"));
                        continue;
                    }
                    ScrubNode(array[i], section, key, childPath, prepared);
                }
                break;
        }
    }

    private static string ReadText(JsonObject data, string field)
    {
        if (data[field] is not JsonValue value) return "";
        if (value.TryGetValue<string>(out var text)) return text;
        if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
        if (value.TryGetValue<double>(out var number)) return number.ToString(CultureInfo.InvariantCulture);
        return "";
    }

    private static int ReadInt(JsonObject data, string field)
    {
        if (data[field] is not JsonValue value) return 0;
        if (value.TryGetValue<int>(out var integer)) return integer;
        if (value.TryGetValue<double>(out var number)) return (int)number;
        return int.TryParse(ReadText(data, field), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }
}
