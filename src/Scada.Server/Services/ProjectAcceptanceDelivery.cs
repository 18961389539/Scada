using System.Globalization;

namespace Scada.Server.Services;

public sealed record ProjectAcceptancePointRow(
    int TagId,
    string Name,
    string Kind,
    string DeviceName,
    string Area,
    string Address,
    string DataType,
    string Writable,
    string Archive,
    string Quality,
    string SampleTime,
    string Validity,
    string Conclusion,
    string Note);

public sealed record ProjectAcceptanceAlarmRuleRow(
    int RuleId,
    string Key,
    string TagName,
    string Type,
    string Condition,
    string Level,
    int DelaySec,
    double RecoverDeadband,
    int OffDelaySec,
    int ResponseTimeSec,
    string State,
    string Result,
    string Note);

public sealed record ProjectAcceptanceAlarmEventRow(
    int EventId,
    string RuleId,
    string TagName,
    string Level,
    string Message,
    string StartTime,
    string EndTime,
    string AckTime,
    string AckUser,
    string State,
    string Duration,
    string Response,
    string Source);

public sealed record ProjectAcceptanceDeviceCommRow(
    int DeviceId,
    string Name,
    string Area,
    string Protocol,
    string Endpoint,
    string Enabled,
    string Online,
    string LastPoll,
    string LastCycleMs,
    int PollIntervalMs,
    int TimeoutMs,
    long CommFailures,
    string Result,
    string Error,
    string Note);

public sealed record ProjectAcceptanceDeviceLatencyRow(
    int DeviceId,
    string Name,
    bool Enabled,
    bool Online,
    long LastCycleMs,
    int PollIntervalMs,
    int TimeoutMs,
    long CommFailures);

public sealed record ProjectAcceptancePerformanceSummary(
    double CpuPercent,
    int ProcessorCount,
    double MemoryUsedPercent,
    long MemoryTotalBytes,
    long MemoryAvailableBytes,
    string DataDiskRoot,
    long DataDiskFreeBytes,
    long DataDiskTotalBytes,
    string HistoryDiskRoot,
    long HistoryDiskFreeBytes,
    long HistoryDiskTotalBytes,
    long DurationMs,
    int LatencySamples,
    double AverageCycleMs,
    double MaxCycleMs,
    IReadOnlyList<ProjectAcceptanceDeviceLatencyRow> Devices);

public sealed record ProjectAcceptanceIssueRow(
    int Sequence,
    string Category,
    string Check,
    string Level,
    string Title,
    string Detail,
    string TargetType,
    string TargetId,
    string TargetName,
    string LinkPath,
    string Status);

/// <summary>
/// 客户交付材料模型：从已归档的验收报告与快照派生七类材料，供 Excel/PDF 导出共用。
/// 报告是唯一结论来源；测点、报警、设备、性能清单按报告绑定快照展开，确保材料与报告指纹一致。
/// </summary>
public sealed record ProjectAcceptanceDeliveryPackage(
    ProjectAcceptanceReport Report,
    ProjectAcceptanceBinding Binding,
    IReadOnlyList<ProjectAcceptancePointRow> Points,
    IReadOnlyList<ProjectAcceptanceAlarmRuleRow> AlarmRules,
    IReadOnlyList<ProjectAcceptanceAlarmEventRow> AlarmEvents,
    IReadOnlyList<ProjectAcceptanceDeviceCommRow> Devices,
    ProjectAcceptancePerformanceSummary Performance,
    IReadOnlyList<ProjectAcceptanceIssueRow> Issues);

public static class ProjectAcceptanceDelivery
{
    public const string DocAll = "all";
    public const string DocFat = "fat";
    public const string DocSat = "sat";
    public const string DocPoints = "points";
    public const string DocAlarms = "alarms";
    public const string DocCommunication = "communication";
    public const string DocPerformance = "performance";
    public const string DocIssues = "issues";

    public static readonly IReadOnlyList<(string Key, string Title)> Documents =
    [
        (DocFat, "FAT 工厂验收报告"),
        (DocSat, "SAT 现场验收报告"),
        (DocPoints, "测点检查清单"),
        (DocAlarms, "报警测试记录"),
        (DocCommunication, "设备通信报告"),
        (DocPerformance, "系统性能报告"),
        (DocIssues, "未解决问题清单")
    ];

    public static string NormalizeDocument(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return DocAll;
        var value = doc.Trim().ToLowerInvariant();
        if (value == DocAll || Documents.Any(item => item.Key == value)) return value;
        throw new ArgumentException($"未知的交付材料类型：{doc}（支持 all、fat、sat、points、alarms、communication、performance、issues）");
    }

    public static string DocumentTitle(string doc) =>
        Documents.FirstOrDefault(item => item.Key == doc).Title ?? "项目交付验收材料包";

    public static string TimeText(long ts) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ts).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static string StatusLabel(string? status) => ProjectAcceptanceStatus.Label(status);

    public static ProjectAcceptanceBinding EffectiveBinding(ProjectAcceptanceReport report) =>
        report.Binding ?? new ProjectAcceptanceBinding(report.ProductVersion, report.ConfigVersion,
            report.ConfigContentHash, report.ConfigHash, report.SnapshotHash, report.DataHash, report.ResultHash);

    public static ProjectAcceptanceDeliveryPackage Build(ProjectAcceptanceReport report, ProjectAcceptanceSnapshot? snapshot)
    {
        snapshot ??= new ProjectAcceptanceSnapshot();
        var tags = snapshot.Config.Tags;
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);
        var areas = snapshot.Config.Areas.ToDictionary(area => area.Id, area => area.Name);
        var samples = snapshot.Realtime.Tags.ToDictionary(sample => sample.TagId);
        var statuses = snapshot.Runtime.DeviceStatuses.ToDictionary(status => status.DeviceId);
        var checkMap = report.Categories.SelectMany(category => category.Checks)
            .ToDictionary(check => check.RuleKey, check => check, StringComparer.Ordinal);
        var categoryNameByCheck = report.Categories.SelectMany(category => category.Checks.Select(check => (check.RuleKey, category.Name)))
            .ToDictionary(item => item.RuleKey, item => item.Name, StringComparer.Ordinal);

        // ---- 测点检查清单 ----
        var points = new List<ProjectAcceptancePointRow>();
        foreach (var tag in tags.OrderBy(tag => tag.Id))
        {
            var device = tag.DeviceId is int deviceId && devices.TryGetValue(deviceId, out var dev) ? dev : null;
            var isPhysical = tag.Kind == "Physical";
            var sample = samples.GetValueOrDefault(tag.Id);
            samples.TryGetValue(tag.Id, out var foundSample);
            sample ??= foundSample;
            var hasSample = isPhysical && sample is { HasValue: true };
            var isEnabledDevice = isPhysical && device is { Enabled: true };
            string quality;
            string sampleTime;
            string validity;
            if (!isPhysical)
            {
                quality = "—";
                sampleTime = "—";
                validity = "—";
            }
            else if (!hasSample)
            {
                quality = "无采样";
                sampleTime = "—";
                validity = isEnabledDevice ? "无采样" : device is null ? "无采样" : "设备未启用";
            }
            else
            {
                quality = sample!.Quality switch
                {
                    "Good" => "良好",
                    "Bad" => "坏值",
                    "Uncertain" => "可疑",
                    _ => sample.Quality
                };
                sampleTime = TimeText(sample.Ts);
                validity = sample.Stale ? "已过期" : "有效";
            }
            var address = tag.Kind switch
            {
                "Physical" => $"{tag.Area} {tag.DbNumber}:{tag.Address}" + (tag.BitOffset is > 0 ? $".{tag.BitOffset}" : ""),
                "Calculated" => string.IsNullOrWhiteSpace(tag.Expression) ? "（未配置表达式）" : tag.Expression!,
                "Derived" => $"计算任务 {tag.JobId?.ToString(CultureInfo.InvariantCulture) ?? "?"}/{tag.JobOutput ?? "?"}",
                _ => tag.Kind
            };
            var tagFindings = report.Categories
                .SelectMany(category => category.Checks.SelectMany(check => check.Findings.Select(finding => (Category: category, Check: check, Finding: finding))))
                .Where(item => item.Finding.TargetType == "tag"
                    && string.Equals(item.Finding.TargetId, tag.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                .ToList();
            string conclusion;
            if (isPhysical && device is { Enabled: false })
            {
                conclusion = "不适用";
            }
            else if (tagFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Error)) conclusion = "不通过";
            else if (tagFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Warning)) conclusion = "警告";
            else if (isEnabledDevice && (!hasSample)
                && (checkMap.GetValueOrDefault(ProjectAcceptanceRuleCatalog.TagQuality)?.Status == ProjectAcceptanceStatus.NotExecuted
                    || checkMap.GetValueOrDefault(ProjectAcceptanceRuleCatalog.TagValidity)?.Status == ProjectAcceptanceStatus.NotExecuted))
                conclusion = "未执行";
            else conclusion = "通过";
            var note = string.Join("；", tagFindings.Select(item => $"{item.Finding.Title}：{item.Finding.Detail}").Distinct());
            if (isPhysical && device is { Enabled: false }) note = string.IsNullOrWhiteSpace(note) ? "设备未启用" : note + "；设备未启用";
            var areaName = (tag.AreaId is int areaId && areas.TryGetValue(areaId, out var aName) ? aName : null)
                ?? device?.Name ?? "—";
            points.Add(new ProjectAcceptancePointRow(tag.Id, tag.Name, tag.Kind, device?.Name ?? "—", areaName, address,
                tag.DataType, tag.Writable ? "可写" : "只读", tag.ArchiveMode,
                quality, sampleTime, validity, conclusion, note));
        }

        // ---- 报警测试记录 ----
        var alarmRules = new List<ProjectAcceptanceAlarmRuleRow>();
        foreach (var rule in snapshot.Config.AlarmRules.OrderBy(rule => rule.Id))
        {
            var condition = rule.Type == "Expression"
                ? rule.Expression
                : rule.Type is "High" or "HighHigh" or "Low" or "LowLow"
                    ? $"{rule.Type} {rule.Threshold.ToString("0.###", CultureInfo.InvariantCulture)}"
                    : rule.Type == "Discrete" || rule.Type == "Bit"
                        ? $"{rule.Type} {rule.ActiveWhen} 位 {rule.BitIndex?.ToString(CultureInfo.InvariantCulture) ?? "—"}"
                        : $"{rule.Type} {rule.ActiveWhen}";
            var ruleFindings = report.Categories
                .SelectMany(category => category.Checks.SelectMany(check => check.Findings.Select(finding => (Category: category, Check: check, Finding: finding))))
                .Where(item => item.Finding.TargetType == "alarmRule"
                    && string.Equals(item.Finding.TargetId, rule.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                .ToList();
            var result = ruleFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Error) ? "不通过"
                : ruleFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Warning) ? "警告"
                : "通过";
            alarmRules.Add(new ProjectAcceptanceAlarmRuleRow(rule.Id, rule.Key, string.IsNullOrWhiteSpace(rule.TagName) ? $"#{rule.TagId}" : rule.TagName,
                rule.Type, condition, rule.Level, rule.DelaySec, rule.RecoverDeadband, rule.OffDelaySec, rule.ResponseTimeSec,
                rule.OutOfService ? "停用" : rule.Enabled ? "启用" : "未启用", result,
                string.Join("；", ruleFindings.Select(item => $"{item.Finding.Title}：{item.Finding.Detail}").Distinct())));
        }

        var alarmEvents = new List<ProjectAcceptanceAlarmEventRow>();
        foreach (var evt in snapshot.Alarms.RecentEvents.OrderByDescending(evt => evt.StartTs).ThenByDescending(evt => evt.Id))
        {
            var endTs = evt.EndTs;
            var state = evt.EndTs is null && evt.AckTs is null ? "活动未确认"
                : evt.EndTs is null ? "活动已确认"
                : evt.AckTs is null ? "恢复未确认" : "已恢复已确认";
            var duration = endTs is long end ? FormatDuration(Math.Max(0, end - evt.StartTs)) : "持续中";
            var response = evt.AckTs is long ack
                ? $"确认耗时 {FormatDuration(Math.Max(0, ack - evt.StartTs))}"
                : $"允许响应 {evt.ResponseTimeSec} 秒";
            alarmEvents.Add(new ProjectAcceptanceAlarmEventRow(evt.Id,
                evt.RuleId?.ToString(CultureInfo.InvariantCulture) ?? "—", evt.TagName ?? "—", evt.Level, evt.Message,
                TimeText(evt.StartTs), evt.EndTs is long e ? TimeText(e) : "—", evt.AckTs is long a ? TimeText(a) : "—",
                evt.AckUser ?? "—", state, duration, response,
                evt.Simulated ? "仿真" : evt.Shelved ? "暂挂" : evt.Suppressed ? "抑制" : "现场"));
        }

        // ---- 设备通信报告 ----
        var commFindings = report.Categories
            .Where(category => category.Key == ProjectAcceptanceRuleCatalog.DeviceCommunication)
            .SelectMany(category => category.Checks.SelectMany(check => check.Findings.Select(finding => (Category: category, Check: check, Finding: finding))))
            .ToList();
        var commRows = new List<ProjectAcceptanceDeviceCommRow>();
        foreach (var device in snapshot.Config.Devices.OrderBy(device => device.Id))
        {
            statuses.TryGetValue(device.Id, out var status);
            var deviceFindings = commFindings.Where(item => item.Finding.TargetType == "device"
                && string.Equals(item.Finding.TargetId, device.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)).ToList();
            string result;
            if (!device.Enabled) result = "未启用";
            else if (deviceFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Error)) result = "不通过";
            else if (deviceFindings.Any(item => item.Finding.Severity == ProjectAcceptanceSeverity.Warning)) result = "警告";
            else if (status is null) result = "未执行";
            else if (!status.Online) result = "不通过";
            else result = "通过";
            var endpoint = device.EndpointKind == "tcp" ? $"{device.Host}:{device.Port}"
                : device.EndpointKind == "serial" ? device.SerialPort ?? ""
                : device.Protocol;
            var note = string.Join("；", deviceFindings.Select(item => $"{item.Check.Name}：{item.Finding.Title}（{item.Finding.Detail}）").Distinct());
            var areaName = areas.TryGetValue(device.AreaId, out var deviceArea) ? deviceArea : "—";
            commRows.Add(new ProjectAcceptanceDeviceCommRow(device.Id, device.Name, areaName, device.Protocol, endpoint,
                device.Enabled ? "已启用" : "未启用", status is null ? "未上报" : status.Online ? "在线" : "离线",
                status is { LastPollTs: > 0 } ? TimeText(status.LastPollTs) : "—",
                status is null ? "—" : status.LastCycleMs > 0 ? $"{status.LastCycleMs:0}" : "—",
                device.PollIntervalMs, device.TimeoutMs, status?.CommFailures ?? 0, result,
                status?.Error ?? "—", note));
        }

        // ---- 系统性能报告 ----
        var latencyRows = new List<ProjectAcceptanceDeviceLatencyRow>();
        foreach (var device in snapshot.Config.Devices.OrderBy(device => device.Id))
        {
            statuses.TryGetValue(device.Id, out var status);
            latencyRows.Add(new ProjectAcceptanceDeviceLatencyRow(device.Id, device.Name, device.Enabled,
                status?.Online ?? false, (long)(status?.LastCycleMs ?? 0), device.PollIntervalMs, device.TimeoutMs, status?.CommFailures ?? 0));
        }
        var measuredLatency = latencyRows.Where(row => row.Enabled && row.Online && row.LastCycleMs > 0).Select(row => (double)row.LastCycleMs).ToList();
        var system = snapshot.System;
        var performance = new ProjectAcceptancePerformanceSummary(
            system.CpuPercent, system.ProcessorCount, system.MemoryUsedPercent, system.MemoryTotalBytes, system.MemoryAvailableBytes,
            system.DataDiskRoot, system.DataDiskFreeBytes, system.DataDiskTotalBytes,
            system.HistoryDiskRoot, system.HistoryDiskFreeBytes, system.HistoryDiskTotalBytes, report.DurationMs,
            measuredLatency.Count, measuredLatency.Count > 0 ? measuredLatency.Average() : 0, measuredLatency.Count > 0 ? measuredLatency.Max() : 0,
            latencyRows);

        // ---- 未解决问题清单 ----
        var issues = new List<ProjectAcceptanceIssueRow>();
        void AddIssue(string category, string check, string level, string title, string detail,
            string targetType, string targetId, string targetName, string link, string status)
        {
            issues.Add(new ProjectAcceptanceIssueRow(issues.Count + 1, category, check, level, title, detail,
                targetType, targetId, targetName, link, status));
        }
        foreach (var category in report.Categories)
        {
            foreach (var check in category.Checks)
            {
                foreach (var finding in check.Findings)
                {
                    AddIssue(category.Name, check.Name,
                        finding.Severity == ProjectAcceptanceSeverity.Error ? "异常" : "警告",
                        finding.Title, finding.Detail, finding.TargetType, finding.TargetId ?? "", finding.TargetName ?? "",
                        finding.LinkPath, finding.Severity == ProjectAcceptanceSeverity.Error ? "不通过" : "警告");
                }
                if (check.Status == ProjectAcceptanceStatus.NotExecuted)
                {
                    AddIssue(category.Name, check.Name, "未执行", "检查未执行", check.Summary,
                        "check", check.RuleKey, check.Name, "", "未执行");
                }
            }
        }
        foreach (var action in report.DeviceActions ?? [])
        {
            if (action.Status is not (ProjectAcceptanceStatus.Fail or ProjectAcceptanceStatus.NotExecuted or ProjectAcceptanceStatus.Warning))
                continue;
            var level = action.Status switch
            {
                ProjectAcceptanceStatus.Fail => "异常",
                ProjectAcceptanceStatus.NotExecuted => "未执行",
                _ => "警告"
            };
            var link = action.TargetType == "tag" && action.TargetId is not null
                ? $"/config/tags?focus={action.TargetId}" : "";
            AddIssue("设备动作", action.Name, level,
                action.Status == ProjectAcceptanceStatus.NotExecuted ? "设备动作测试未执行" : "设备动作测试未通过",
                action.Detail, action.TargetType, action.TargetId ?? "", action.TargetName ?? "", link,
                StatusLabel(action.Status));
        }

        return new ProjectAcceptanceDeliveryPackage(report, EffectiveBinding(report), points, alarmRules, alarmEvents,
            commRows, performance, issues);
    }

    private static string FormatDuration(long ms)
    {
        if (ms < 60_000) return $"{ms / 1000.0:0.0} 秒";
        if (ms < 3_600_000) return $"{ms / 60_000.0:0.0} 分钟";
        return $"{ms / 3_600_000.0:0.0} 小时";
    }
}