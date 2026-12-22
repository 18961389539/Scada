namespace Scada.Server.Projects;

// 建议差异页面的一行：对象 | 属性 | 原值 | 新值（附分区/动作/对象键用于筛选）。
public sealed record ProjectChangeRow(
    string Section,
    string SectionLabel,
    string Object,
    string ObjectKey,
    string Action,
    string Property,
    string PropertyLabel,
    string? OldValue,
    string? NewValue);

public static class ProjectFieldLabels
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["name"] = "名称", ["host"] = "IP地址", ["port"] = "端口", ["address"] = "地址",
        ["protocol"] = "协议", ["stationNumber"] = "站号", ["byteOrder"] = "字节序",
        ["pollIntervalMs"] = "采集周期", ["scanRateMs"] = "采集周期", ["timeoutMs"] = "超时",
        ["feedbackTimeoutMs"] = "反馈超时", ["threshold"] = "上限/阈值", ["recoverDeadband"] = "恢复回差",
        ["delaySec"] = "延时", ["enabled"] = "启用", ["description"] = "描述",
        ["areaRef"] = "区域", ["deviceRef"] = "设备", ["tagRef"] = "测点", ["alarmTagRef"] = "报警测点",
        ["dataType"] = "数据类型", ["scale"] = "缩放", ["offset"] = "偏移", ["writable"] = "可写",
        ["archiveMode"] = "归档方式", ["archivePeriodSec"] = "归档周期", ["deadband"] = "死区",
        ["permitExpression"] = "许可表达式", ["feedbackExpression"] = "反馈表达式",
        ["requireConfirm"] = "需要确认", ["dualApproval"] = "双人复核", ["approvalTimeoutSec"] = "复核超时",
        ["type"] = "类型", ["level"] = "等级", ["message"] = "消息", ["expression"] = "表达式",
        ["script"] = "脚本", ["intervalMs"] = "执行周期", ["inputTagRef"] = "输入测点",
        ["readTagRefs"] = "读取测点", ["writeTagRefs"] = "写入测点", ["steps"] = "步骤",
        ["parameters"] = "参数", ["columns"] = "列", ["draft"] = "草稿", ["published"] = "已发布",
        ["key"] = "对象键", ["units"] = "单位", ["unit"] = "单位", ["value"] = "值"
    };

    public static string Label(string section, string field) => (section, field) switch
    {
        ("devices", "host") => "IP地址",
        ("tags", "scanRateMs") => "采集周期",
        ("devices", "pollIntervalMs") => "采集周期",
        ("alarmRules", "threshold") => "上限",
        ("controlPoints", "feedbackTimeoutMs") => "反馈超时",
        _ => Labels.GetValueOrDefault(field, field)
    };
}

public static class ProjectDiffRows
{
    private const int DefaultLimit = 2000;

    public static IReadOnlyList<ProjectChangeRow> Build(IEnumerable<PlanEntry> entries, int limit = DefaultLimit)
    {
        var rows = new List<ProjectChangeRow>();
        foreach (var entry in entries)
        {
            if (entry.Action is "unchanged" or "skip") continue;
            var sectionLabel = ProjectFormat.SectionLabels.GetValueOrDefault(entry.Section, entry.Section);
            var objectName = ObjectDisplay(entry);
            var objectKey = entry.Action == "rename" ? entry.FinalKey : entry.FinalKey;
            if (entry.Action == "rename")
            {
                rows.Add(new(entry.Section, sectionLabel, objectName, objectKey, entry.Action, "key", "对象键", entry.Key, entry.FinalKey));
                continue;
            }
            if (entry.Changes.Count == 0)
            {
                var label = entry.Action == "add" ? "新增对象" : entry.Action == "delete" ? "删除对象" : "变更";
                rows.Add(new(entry.Section, sectionLabel, objectName, objectKey, entry.Action, "object", label,
                    entry.Action == "add" ? null : "存在", entry.Action == "delete" ? null : "存在"));
                continue;
            }
            foreach (var change in entry.Changes)
            {
                rows.Add(new(entry.Section, sectionLabel, objectName, objectKey, entry.Action, change.Field,
                    ProjectFieldLabels.Label(entry.Section, change.Field), change.Old, change.New));
                if (rows.Count >= limit) return rows;
            }
        }
        return rows;
    }

    private static string ObjectDisplay(PlanEntry entry)
    {
        if (entry.Data?["name"]?.GetValue<string>() is { Length: > 0 } name) return name;
        if (entry.Section == "alarmRules" && entry.Data?["message"]?.GetValue<string>() is { Length: > 0 } message) return message;
        if (entry.Section == "controlPoints" && entry.FinalKey.LastIndexOf('/') is var slash && slash >= 0 && slash < entry.FinalKey.Length - 1)
            return entry.FinalKey[(slash + 1)..];
        return entry.FinalKey;
    }
}