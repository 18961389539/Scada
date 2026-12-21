using System.Globalization;
using System.Text.RegularExpressions;
using Scada.Core.Models;

namespace Scada.Server.Services;

/// <summary>
/// 验收评估器：只读取 ProjectAcceptanceSnapshot，不访问数据库、时钟或外部服务。
/// 因此同一份快照无论评估多少次（含单独重检失败项）都得到逐字一致的结果。
/// </summary>
public static partial class ProjectAcceptanceEvaluator
{
    private const double Gigabyte = 1024d * 1024d * 1024d;

    [GeneratedRegex(@"#(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex TagReference();

    public static (IReadOnlyList<ProjectAcceptanceCategoryResult> Categories, ProjectAcceptanceSummary Summary) Evaluate(
        ProjectAcceptanceSnapshot snapshot)
    {
        var checks = ProjectAcceptanceRuleCatalog.Rules
            .Select(rule => EvaluateRule(snapshot, rule.Key))
            .GroupBy(check => check.CategoryKey)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        var categories = new List<ProjectAcceptanceCategoryResult>();
        var overall = ProjectAcceptanceStatus.Pass;
        var passed = 0;
        var warnings = 0;
        var failed = 0;
        var errors = 0;
        var warningFindings = 0;

        foreach (var definition in ProjectAcceptanceRuleCatalog.Categories)
        {
            List<ProjectAcceptanceCheckResult> results = checks.TryGetValue(definition.Key, out var list) ? list : [];
            var categoryStatus = ProjectAcceptanceStatus.Pass;
            foreach (var result in results)
            {
                categoryStatus = ProjectAcceptanceStatus.Worst(categoryStatus, result.Status);
                if (result.Status == ProjectAcceptanceStatus.Fail) failed++;
                else if (result.Status == ProjectAcceptanceStatus.Warning) warnings++;
                else passed++;
                foreach (var finding in result.Findings)
                {
                    if (finding.Severity == ProjectAcceptanceSeverity.Error) errors++;
                    else warningFindings++;
                }
            }
            overall = ProjectAcceptanceStatus.Worst(overall, categoryStatus);
            categories.Add(new ProjectAcceptanceCategoryResult(
                definition.Key,
                definition.Name,
                definition.Description,
                categoryStatus,
                results.Count(r => r.Status == ProjectAcceptanceStatus.Pass),
                results.Count(r => r.Status == ProjectAcceptanceStatus.Warning),
                results.Count(r => r.Status == ProjectAcceptanceStatus.Fail),
                results));
        }

        var resultText = overall == ProjectAcceptanceStatus.Fail
            ? "不通过"
            : overall == ProjectAcceptanceStatus.Warning ? "有条件通过" : "通过";
        var summary = new ProjectAcceptanceSummary(
            overall, resultText, categories.Count, passed + warnings + failed,
            passed, warnings, failed, errors, warningFindings);
        return (categories, summary);
    }

    public static ProjectAcceptanceCheckResult EvaluateRule(ProjectAcceptanceSnapshot snapshot, string ruleKey) => ruleKey switch
    {
        ProjectAcceptanceRuleCatalog.DeviceOnlineRate => DeviceOnlineRate(snapshot),
        ProjectAcceptanceRuleCatalog.DeviceCommTimeout => DeviceCommTimeout(snapshot),
        ProjectAcceptanceRuleCatalog.DeviceAddress => DeviceAddress(snapshot),
        ProjectAcceptanceRuleCatalog.TagDuplicateAddress => TagDuplicateAddress(snapshot),
        ProjectAcceptanceRuleCatalog.TagDanglingReference => TagDanglingReference(snapshot),
        ProjectAcceptanceRuleCatalog.TagTypeConflict => TagTypeConflict(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmLimits => AlarmLimits(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmDeadband => AlarmDeadband(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmInvalidRules => AlarmInvalidRules(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryArchive => HistoryArchive(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryGaps => HistoryGaps(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryBacklog => HistoryBacklog(snapshot),
        ProjectAcceptanceRuleCatalog.ScreenInvalidElements => ScreenInvalidElements(snapshot),
        ProjectAcceptanceRuleCatalog.ScreenMissingBindings => ScreenMissingBindings(snapshot),
        ProjectAcceptanceRuleCatalog.ScreenNavigation => ScreenNavigation(snapshot),
        ProjectAcceptanceRuleCatalog.RoleConfig => RoleConfig(snapshot),
        ProjectAcceptanceRuleCatalog.PermissionAnomalies => PermissionAnomalies(snapshot),
        ProjectAcceptanceRuleCatalog.ControlUnfinished => ControlUnfinished(snapshot),
        ProjectAcceptanceRuleCatalog.ControlLeases => ControlLeases(snapshot),
        ProjectAcceptanceRuleCatalog.BackupRecent => BackupRecent(snapshot),
        ProjectAcceptanceRuleCatalog.BackupRestoreVerification => BackupRestoreVerification(snapshot),
        ProjectAcceptanceRuleCatalog.GatewayConfigVersion => GatewayConfigVersion(snapshot),
        ProjectAcceptanceRuleCatalog.GatewayCache => GatewayCache(snapshot),
        ProjectAcceptanceRuleCatalog.SystemCpu => SystemCpu(snapshot),
        ProjectAcceptanceRuleCatalog.SystemMemory => SystemMemory(snapshot),
        ProjectAcceptanceRuleCatalog.SystemDisk => SystemDisk(snapshot),
        ProjectAcceptanceRuleCatalog.VersionServer => VersionServer(snapshot),
        ProjectAcceptanceRuleCatalog.VersionClient => VersionClient(snapshot),
        ProjectAcceptanceRuleCatalog.VersionDatabase => VersionDatabase(snapshot),
        _ => throw new ArgumentOutOfRangeException(nameof(ruleKey), ruleKey, "未知的验收规则")
    };

    // -----------------------------------------------------------------------
    // 报告对比
    // -----------------------------------------------------------------------

    public static ProjectAcceptanceComparison Compare(ProjectAcceptanceReport from, ProjectAcceptanceReport to)
    {
        var fromChecks = from.Categories.SelectMany(category => category.Checks)
            .ToDictionary(check => check.RuleKey, StringComparer.Ordinal);
        var toChecks = to.Categories.SelectMany(category => category.Checks)
            .ToDictionary(check => check.RuleKey, StringComparer.Ordinal);

        var rows = new List<ProjectAcceptanceCheckComparison>();
        int unchanged = 0, improved = 0, regressed = 0, changed = 0, added = 0, removed = 0, newFindings = 0, resolvedFindings = 0;

        foreach (var rule in ProjectAcceptanceRuleCatalog.Rules)
        {
            fromChecks.TryGetValue(rule.Key, out var before);
            toChecks.TryGetValue(rule.Key, out var after);
            if (before is null && after is null) continue;

            HashSet<string> beforeKeys = before is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : before.Findings.Select(finding => finding.Key).ToHashSet(StringComparer.Ordinal);
            HashSet<string> afterKeys = after is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : after.Findings.Select(finding => finding.Key).ToHashSet(StringComparer.Ordinal);
            var fresh = (after?.Findings ?? []).Where(finding => !beforeKeys.Contains(finding.Key)).Select(ToDelta).ToList();
            var resolved = (before?.Findings ?? []).Where(finding => !afterKeys.Contains(finding.Key)).Select(ToDelta).ToList();
            newFindings += fresh.Count;
            resolvedFindings += resolved.Count;

            string change;
            if (before is null) { change = "added"; added++; }
            else if (after is null) { change = "removed"; removed++; }
            else
            {
                var beforeRank = ProjectAcceptanceStatus.Rank(before.Status);
                var afterRank = ProjectAcceptanceStatus.Rank(after.Status);
                if (afterRank > beforeRank) { change = "regressed"; regressed++; }
                else if (afterRank < beforeRank) { change = "improved"; improved++; }
                else if (fresh.Count > 0 || resolved.Count > 0) { change = "changed"; changed++; }
                else { change = "unchanged"; unchanged++; }
            }

            rows.Add(new ProjectAcceptanceCheckComparison(
                rule.Key, rule.CategoryKey, rule.Name,
                before?.Status, after?.Status, change,
                before?.Findings.Count ?? 0, after?.Findings.Count ?? 0,
                fresh, resolved));
        }

        var sameResults = string.Equals(from.ResultHash, to.ResultHash, StringComparison.Ordinal);
        var verdict = sameResults
            ? "两次检查结果完全一致"
            : regressed > 0
                ? $"存在回退：{regressed} 项检查降级，新增 {newFindings} 项异常"
                : improved > 0 || resolvedFindings > 0
                    ? $"有所改善：{improved} 项检查改善，消除 {resolvedFindings} 项异常"
                    : $"存在差异：新增 {newFindings} 项异常，消除 {resolvedFindings} 项异常";
        var summary = new ProjectAcceptanceComparisonSummary(
            unchanged, improved, regressed, changed, added, removed, newFindings, resolvedFindings, verdict);
        return new ProjectAcceptanceComparison(
            from.Id, to.Id, from.CheckedTs, to.CheckedTs,
            string.Equals(from.SnapshotHash, to.SnapshotHash, StringComparison.Ordinal),
            string.Equals(from.ConfigHash, to.ConfigHash, StringComparison.Ordinal),
            sameResults, from.Summary.Status, to.Summary.Status, summary, rows);
    }

    private static ProjectAcceptanceFindingDelta ToDelta(ProjectAcceptanceFinding finding) =>
        new(finding.Key, finding.Title, finding.Detail, finding.Severity, finding.TargetType,
            finding.TargetId, finding.TargetName, finding.LinkPath);

    // -----------------------------------------------------------------------
    // 1. 设备通信
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult DeviceOnlineRate(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var statusByDevice = snapshot.Runtime.DeviceStatuses
            .GroupBy(status => status.DeviceId).ToDictionary(group => group.Key, group => group.First());
        var enabled = snapshot.Config.Devices.Where(device => device.Enabled).OrderBy(device => device.Id).ToList();
        foreach (var device in enabled)
        {
            if (!statusByDevice.TryGetValue(device.Id, out var status))
            {
                sink.Put($"device-online-rate:device:{device.Id}:no-status", "设备尚未上报状态",
                    "采集器还没有该设备的运行状态，可能是启动后尚未完成首轮采集", ProjectAcceptanceSeverity.Warning,
                    "device", device.Id.ToString(CultureInfo.InvariantCulture), device.Name, DeviceLink(device.Id));
                continue;
            }
            if (status.Online) continue;
            var statusText = status.Error;
            var detail = string.IsNullOrWhiteSpace(statusText) ? "设备离线" : statusText;
            sink.Put($"device-online-rate:device:{device.Id}", "设备离线", detail, ProjectAcceptanceSeverity.Error,
                "device", device.Id.ToString(CultureInfo.InvariantCulture), device.Name, DeviceLink(device.Id));
        }
        var pass = enabled.Count == 0 ? "没有已启用的设备" : $"已检查 {enabled.Count} 台已启用设备，全部在线";
        return Check(ProjectAcceptanceRuleCatalog.DeviceOnlineRate, enabled.Count, pass, sink);
    }

    private static ProjectAcceptanceCheckResult DeviceCommTimeout(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var enabledIds = snapshot.Config.Devices.Where(device => device.Enabled).Select(device => device.Id).ToHashSet();
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);
        var statuses = snapshot.Runtime.DeviceStatuses.Where(status => enabledIds.Contains(status.DeviceId))
            .OrderBy(status => status.DeviceId).ToList();
        foreach (var status in statuses)
        {
            var name = devices.TryGetValue(status.DeviceId, out var device) ? device.Name : $"设备 #{status.DeviceId}";
            var timeoutMs = device?.TimeoutMs ?? 0;
            var cause = status.ErrorCause;
            var errorText = status.Error ?? "";
            var isTimeout = string.Equals(cause, "Timeout", StringComparison.OrdinalIgnoreCase)
                || errorText.Contains("超时", StringComparison.OrdinalIgnoreCase)
                || errorText.Contains("timeout", StringComparison.OrdinalIgnoreCase);
            if (isTimeout)
            {
                var detail = string.IsNullOrWhiteSpace(errorText) ? "设备通信超时" : errorText;
                sink.Put($"device-comm-timeout:device:{status.DeviceId}:timeout", "通信超时", detail,
                    ProjectAcceptanceSeverity.Error, "device", status.DeviceId.ToString(CultureInfo.InvariantCulture),
                    name, DeviceLink(status.DeviceId));
                continue;
            }
            if (status.CommFailures > 0)
            {
                var detail = $"累计通信失败 {status.CommFailures} 次" + (string.IsNullOrWhiteSpace(errorText) ? "" : $"；最近错误：{errorText}");
                sink.Put($"device-comm-timeout:device:{status.DeviceId}:failures", "通信失败", detail,
                    ProjectAcceptanceSeverity.Warning, "device", status.DeviceId.ToString(CultureInfo.InvariantCulture),
                    name, DeviceLink(status.DeviceId));
                continue;
            }
            if (status.Online && timeoutMs > 0 && status.LastCycleMs > timeoutMs)
            {
                var detail = $"最近采集周期 {status.LastCycleMs:0} ms，超过设备超时阈值 {timeoutMs} ms";
                sink.Put($"device-comm-timeout:device:{status.DeviceId}:slow", "采集周期超过超时阈值", detail,
                    ProjectAcceptanceSeverity.Warning, "device", status.DeviceId.ToString(CultureInfo.InvariantCulture),
                    name, DeviceLink(status.DeviceId));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.DeviceCommTimeout, statuses.Count, "未发现通信超时或连续通信失败", sink);
    }

    private static ProjectAcceptanceCheckResult DeviceAddress(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var channels = snapshot.Config.Channels.ToDictionary(channel => channel.Id);
        var gateways = snapshot.Config.Gateways.ToDictionary(gateway => gateway.Id);
        var enabled = snapshot.Config.Devices.Where(device => device.Enabled).OrderBy(device => device.Id).ToList();
        foreach (var device in enabled)
        {
            var idText = device.Id.ToString(CultureInfo.InvariantCulture);
            if (device.ChannelId is int channelId)
            {
                if (!channels.TryGetValue(channelId, out var channel))
                {
                    sink.Put($"device-address:device:{device.Id}:channel-missing", "通道不存在",
                        $"设备绑定的通道 #{channelId} 不存在", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
                else if (!channel.Enabled)
                {
                    sink.Put($"device-address:device:{device.Id}:channel-disabled", "通道已停用",
                        $"设备绑定的通道“{channel.Name}”已停用", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
            }
            if (device.GatewayId is int gatewayId)
            {
                if (!gateways.TryGetValue(gatewayId, out var gateway))
                {
                    sink.Put($"device-address:device:{device.Id}:gateway-missing", "采集网关不存在",
                        $"设备绑定的采集网关 #{gatewayId} 不存在", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
                else if (!gateway.Enabled)
                {
                    sink.Put($"device-address:device:{device.Id}:gateway-disabled", "采集网关已停用",
                        $"设备绑定的采集网关“{gateway.Name}”已停用", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
            }
            foreach (var message in device.ValidationIssues)
            {
                sink.Put($"device-address:device:{device.Id}:issue:{message}", "设备地址或通信参数异常",
                    message, ProjectAcceptanceSeverity.Error, "device", idText, device.Name, DeviceLink(device.Id));
            }
            if (device.Simulation) continue;
            if (device.EndpointKind == "tcp" && (string.IsNullOrWhiteSpace(device.Host) || device.Port is < 1 or > 65535))
            {
                sink.Put($"device-address:device:{device.Id}:endpoint", "设备端点地址异常",
                    $"主机 {device.Host}，端口 {device.Port}", ProjectAcceptanceSeverity.Error,
                    "device", idText, device.Name, DeviceLink(device.Id));
            }
            else if (device.EndpointKind == "serial" && string.IsNullOrWhiteSpace(device.SerialPort))
            {
                sink.Put($"device-address:device:{device.Id}:serial", "串口名称为空",
                    "串口设备未填写串口名称", ProjectAcceptanceSeverity.Error,
                    "device", idText, device.Name, DeviceLink(device.Id));
            }
        }
        var deviceAddressKey = ProjectAcceptanceRuleCatalog.DeviceAddress;
        return Check(deviceAddressKey, enabled.Count, "设备端点、通道与网关归属配置有效", sink);
    }

    // -----------------------------------------------------------------------
    // 2. 测点配置
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult TagDuplicateAddress(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var physical = snapshot.Config.Tags.Where(tag => tag.Kind == "Physical").ToList();
        foreach (var (first, second) in OverlappingPhysicalTags(snapshot))
        {
            var detail = $"测点“{first.Name}”#{first.Id}（地址 {AddressRange(first)}，{first.DataType}）与" +
                         $"“{second.Name}”#{second.Id}（地址 {AddressRange(second)}，{second.DataType}）地址重叠";
            sink.Put($"tag-duplicate-address:tag:{second.Id}:with:{first.Id}", "测点地址重叠", detail,
                ProjectAcceptanceSeverity.Error, "tag", second.Id.ToString(CultureInfo.InvariantCulture),
                second.Name, TagLink(second.Id));
        }
        var deviceAddressKey = ProjectAcceptanceRuleCatalog.TagDuplicateAddress;
        return Check(deviceAddressKey, physical.Count, "未发现重复或重叠的测点地址", sink);
    }

    private static ProjectAcceptanceCheckResult TagDanglingReference(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);

        foreach (var tag in snapshot.Config.Tags.OrderBy(tag => tag.Id))
        {
            if (tag.Kind == "Physical")
            {
                if (tag.DeviceId is not int deviceId)
                {
                    sink.Put($"tag-dangling-reference:tag:{tag.Id}:no-device", "物理测点缺少设备",
                        "物理测点未绑定采集设备", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
                else if (!devices.ContainsKey(deviceId))
                {
                    sink.Put($"tag-dangling-reference:tag:{tag.Id}:device:{deviceId}", "测点引用的设备不存在",
                        $"物理测点绑定的设备 #{deviceId} 已不存在", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.Kind == "Calculated")
            {
                foreach (var refId in ReferencedTagIds(tag.Expression).Distinct().Order())
                {
                    if (tags.ContainsKey(refId)) continue;
                    sink.Put($"tag-dangling-reference:tag:{tag.Id}:expression:{refId}", "计算公式引用的测点不存在",
                        $"计算公式引用的测点 #{refId} 不存在", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
            }
        }

        foreach (var dependency in snapshot.Config.TagDependencies.OrderBy(dep => dep.TagId).ThenBy(dep => dep.InputTagId))
        {
            if (!tags.ContainsKey(dependency.TagId))
            {
                sink.Put($"tag-dangling-reference:dependency:{dependency.TagId}:{dependency.InputTagId}:owner", "计算依赖指向不存在的测点",
                    $"计算依赖的主测点 #{dependency.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "tag", dependency.TagId.ToString(CultureInfo.InvariantCulture), null, TagLink(dependency.TagId));
                continue;
            }
            if (tags.ContainsKey(dependency.InputTagId)) continue;
            var owner = tags[dependency.TagId];
            sink.Put($"tag-dangling-reference:dependency:{dependency.TagId}:{dependency.InputTagId}:input", "计算依赖引用的测点不存在",
                $"测点“{owner.Name}”的计算依赖引用了不存在的测点 #{dependency.InputTagId}", ProjectAcceptanceSeverity.Error,
                "tag", owner.Id.ToString(CultureInfo.InvariantCulture), owner.Name, TagLink(owner.Id));
        }

        foreach (var rule in snapshot.Config.AlarmRules.OrderBy(rule => rule.Id))
        {
            var ruleName = $"报警规则 #{rule.Id}（{(string.IsNullOrWhiteSpace(rule.Key) ? "无键" : rule.Key)}）";
            if (!rule.TagExists)
            {
                sink.Put($"tag-dangling-reference:alarm:{rule.Id}:tag:{rule.TagId}", "报警规则引用的测点不存在",
                    $"{ruleName} 引用的测点 #{rule.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
            if (rule.SuppressTagId is int suppressId && !rule.SuppressTagExists)
            {
                sink.Put($"tag-dangling-reference:alarm:{rule.Id}:suppress:{suppressId}", "报警抑制测点不存在",
                    $"{ruleName} 的抑制测点 #{suppressId} 不存在", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
            foreach (var refId in rule.ExpressionTagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"tag-dangling-reference:alarm:{rule.Id}:expression:{refId}", "报警表达式引用的测点不存在",
                    $"{ruleName} 的条件表达式引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
        }

        foreach (var point in snapshot.Config.ControlPoints.OrderBy(point => point.Id))
        {
            if (!tags.ContainsKey(point.TagId))
            {
                var pointName = $"控制点 #{point.Id}";
                sink.Put($"tag-dangling-reference:control:{point.Id}:tag:{point.TagId}", "控制点引用的测点不存在",
                    $"{pointName} 引用的测点 #{point.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "tag", point.TagId.ToString(CultureInfo.InvariantCulture), pointName, TagLink(point.TagId));
            }
            foreach (var refId in point.ReferencedTagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"tag-dangling-reference:control:{point.Id}:expression:{refId}", "控制表达式引用的测点不存在",
                    $"控制点 #{point.Id} 的许可或反馈表达式引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "tag", refId.ToString(CultureInfo.InvariantCulture), null, TagLink(refId));
            }
        }

        foreach (var sequence in snapshot.Config.Sequences.OrderBy(sequence => sequence.Id))
        {
            var sequenceLink = "/control";
            if (!sequence.StepsJsonValid)
            {
                sink.Put($"tag-dangling-reference:sequence:{sequence.Id}:json", "顺控步骤定义无效",
                    $"顺控“{sequence.Name}”的步骤 JSON 无法解析", ProjectAcceptanceSeverity.Error,
                    "control", sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Name, sequenceLink);
            }
            foreach (var refId in sequence.TagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"tag-dangling-reference:sequence:{sequence.Id}:tag:{refId}", "顺控步骤引用的测点不存在",
                    $"顺控“{sequence.Name}”的步骤引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "control", sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Name, sequenceLink);
            }
        }

        var examined = snapshot.Config.Tags.Count + snapshot.Config.AlarmRules.Count
            + snapshot.Config.ControlPoints.Count + snapshot.Config.Sequences.Count + snapshot.Config.TagDependencies.Count;
        return Check(ProjectAcceptanceRuleCatalog.TagDanglingReference, examined, "测点、报警、控制与顺控引用均有效", sink);
    }

    private static ProjectAcceptanceCheckResult TagTypeConflict(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        foreach (var (first, second) in OverlappingPhysicalTags(snapshot))
        {
            if (string.Equals(first.DataType, second.DataType, StringComparison.Ordinal)) continue;
            var detail = $"同地址测点“{first.Name}”#{first.Id} 类型为 {first.DataType}，" +
                         $"“{second.Name}”#{second.Id} 类型为 {second.DataType}";
            sink.Put($"tag-type-conflict:overlap:{second.Id}:with:{first.Id}", "同地址测点类型冲突", detail,
                ProjectAcceptanceSeverity.Error, "tag", second.Id.ToString(CultureInfo.InvariantCulture),
                second.Name, TagLink(second.Id));
        }

        foreach (var tag in snapshot.Config.Tags.OrderBy(tag => tag.Id))
        {
            var idText = tag.Id.ToString(CultureInfo.InvariantCulture);
            var isString = string.Equals(tag.DataType, "String", StringComparison.Ordinal);
            if (isString && tag.TextLength <= 0)
            {
                sink.Put($"tag-type-conflict:tag:{tag.Id}:text-length", "字符串测点长度无效",
                    "字符串测点必须设置大于 0 的字符串长度", ProjectAcceptanceSeverity.Error,
                    "tag", idText, tag.Name, TagLink(tag.Id));
            }
            if (!isString && tag.TextLength != 0)
            {
                sink.Put($"tag-type-conflict:tag:{tag.Id}:text-length-unused", "非字符串测点设置了字符串长度",
                    $"数据类型 {tag.DataType} 不使用字符串长度（当前 {tag.TextLength}）", ProjectAcceptanceSeverity.Warning,
                    "tag", idText, tag.Name, TagLink(tag.Id));
            }
            if (tag.Kind == "Physical")
            {
                if (tag.Address < 0)
                {
                    sink.Put($"tag-type-conflict:tag:{tag.Id}:address", "测点地址为负数",
                        $"地址 {tag.Address} 无效", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (tag.DbNumber < 0)
                {
                    sink.Put($"tag-type-conflict:tag:{tag.Id}:db", "测点 DB 号为负数",
                        $"DB 号 {tag.DbNumber} 无效", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (string.Equals(tag.DataType, "Bool", StringComparison.Ordinal) && tag.BitOffset is < 0 or > 63)
                {
                    sink.Put($"tag-type-conflict:tag:{tag.Id}:bit", "位偏移无效",
                        $"位偏移 {tag.BitOffset} 不在 0–63 范围", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.Kind is "Calculated" or "Derived")
            {
                if (tag.Kind == "Calculated" && string.IsNullOrWhiteSpace(tag.Expression))
                {
                    sink.Put($"tag-type-conflict:tag:{tag.Id}:expression", "计算测点缺少表达式",
                        "计算测点未填写计算公式", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (tag.Kind == "Derived" && (tag.JobId is null || string.IsNullOrWhiteSpace(tag.JobOutput)))
                {
                    sink.Put($"tag-type-conflict:tag:{tag.Id}:derived", "派生测点归属不完整",
                        "派生测点缺少所属计算任务或输出名", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.MinValue is double min && tag.MaxValue is double max && min > max)
            {
                sink.Put($"tag-type-conflict:tag:{tag.Id}:range", "测点量程上下限颠倒",
                    $"量程下限 {min.ToString("0.###", CultureInfo.InvariantCulture)} 大于上限 {max.ToString("0.###", CultureInfo.InvariantCulture)}",
                    ProjectAcceptanceSeverity.Error, "tag", idText, tag.Name, TagLink(tag.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.TagTypeConflict, snapshot.Config.Tags.Count, "测点类型与基础配置一致", sink);
    }

    // -----------------------------------------------------------------------
    // 3. 报警配置
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult AlarmLimits(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var active = snapshot.Config.AlarmRules.Where(rule => rule.Enabled && !rule.OutOfService && rule.TagExists)
            .OrderBy(rule => rule.Id).ToList();
        var numericTypes = new HashSet<string>(StringComparer.Ordinal) { "High", "HighHigh", "Low", "LowLow" };
        var numeric = active.Where(rule => numericTypes.Contains(rule.Type)).ToList();

        foreach (var rule in numeric)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            if (!double.IsFinite(rule.Threshold))
            {
                sink.Put($"alarm-limits:rule:{rule.Id}:nan", "阈值无效", "阈值不是有效数值",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
                continue;
            }
            var isHigh = rule.Type is "High" or "HighHigh";
            if (rule.TagMax is double max && isHigh && rule.Threshold > max)
            {
                sink.Put($"alarm-limits:rule:{rule.Id}:above-max", "高限阈值超出测点量程",
                    $"阈值 {FormatNumber(rule.Threshold)} 高于测点量程上限 {FormatNumber(max)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.TagMin is double min && !isHigh && rule.Threshold < min)
            {
                sink.Put($"alarm-limits:rule:{rule.Id}:below-min", "低限阈值低于测点量程",
                    $"阈值 {FormatNumber(rule.Threshold)} 低于测点量程下限 {FormatNumber(min)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
            }
        }

        foreach (var group in numeric.GroupBy(rule => rule.TagId))
        {
            var rules = group.ToList();
            var high = rules.Where(rule => rule.Type == "High").OrderBy(rule => rule.Threshold).ThenBy(rule => rule.Id).FirstOrDefault();
            var highHigh = rules.Where(rule => rule.Type == "HighHigh").OrderBy(rule => rule.Threshold).ThenBy(rule => rule.Id).FirstOrDefault();
            var low = rules.Where(rule => rule.Type == "Low").OrderByDescending(rule => rule.Threshold).ThenBy(rule => rule.Id).FirstOrDefault();
            var lowLow = rules.Where(rule => rule.Type == "LowLow").OrderByDescending(rule => rule.Threshold).ThenBy(rule => rule.Id).FirstOrDefault();
            if (high is not null && low is not null && high.Threshold <= low.Threshold)
            {
                sink.Put($"alarm-limits:rule:{high.Id}:cross:{low.Id}", "高低限阈值交叉",
                    $"高限 {FormatNumber(high.Threshold)} 不高于低限 {FormatNumber(low.Threshold)}，报警区间为空或颠倒",
                    ProjectAcceptanceSeverity.Error, "alarmRule", high.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(high), RuleLink(high.Id));
            }
            if (high is not null && highHigh is not null && highHigh.Threshold <= high.Threshold)
            {
                sink.Put($"alarm-limits:rule:{highHigh.Id}:order:{high.Id}", "高高限阈值不高于高限",
                    $"高高限 {FormatNumber(highHigh.Threshold)} 应大于高限 {FormatNumber(high.Threshold)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", highHigh.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(highHigh), RuleLink(highHigh.Id));
            }
            if (low is not null && lowLow is not null && lowLow.Threshold >= low.Threshold)
            {
                sink.Put($"alarm-limits:rule:{lowLow.Id}:order:{low.Id}", "低低限阈值不低于低限",
                    $"低低限 {FormatNumber(lowLow.Threshold)} 应小于低限 {FormatNumber(low.Threshold)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", lowLow.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(lowLow), RuleLink(lowLow.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmLimits, numeric.Count, "阈值型报警规则的上下限配置有效", sink);
    }

    private static ProjectAcceptanceCheckResult AlarmDeadband(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var active = snapshot.Config.AlarmRules.Where(rule => rule.Enabled && !rule.OutOfService)
            .OrderBy(rule => rule.Id).ToList();
        var numericTypes = new HashSet<string>(StringComparer.Ordinal) { "High", "HighHigh", "Low", "LowLow" };
        var activeRules = active.Where(rule => numericTypes.Contains(rule.Type) && rule.TagExists).ToList();
        foreach (var rule in active)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            if (rule.DelaySec is < 0 or > 86400)
            {
                sink.Put($"alarm-deadband:rule:{rule.Id}:delay", "触发延时无效",
                    $"触发延时 {rule.DelaySec} 秒不在 0–86400 范围", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.OffDelaySec is < 0 or > 86400)
            {
                sink.Put($"alarm-deadband:rule:{rule.Id}:off-delay", "恢复延时无效",
                    $"恢复延时 {rule.OffDelaySec} 秒不在 0–86400 范围", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (!double.IsFinite(rule.RecoverDeadband) || rule.RecoverDeadband < 0)
            {
                sink.Put($"alarm-deadband:rule:{rule.Id}:negative", "恢复死区无效",
                    $"恢复死区 {FormatNumber(rule.RecoverDeadband)} 必须为非负有限数值", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            else if (rule.TagMin is double min && rule.TagMax is double max && max > min && rule.RecoverDeadband >= max - min)
            {
                sink.Put($"alarm-deadband:rule:{rule.Id}:span", "恢复死区超过测点量程",
                    $"恢复死区 {FormatNumber(rule.RecoverDeadband)} 不小于测点量程跨度 {FormatNumber(max - min)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
            }

            if (rule.BitIndex is int bit)
            {
                var bitValid = rule.TagDataType switch
                {
                    "Int16" or "UInt16" => bit is >= 0 and < 16,
                    "Int32" or "UInt32" => bit is >= 0 and < 32,
                    _ => false
                };
                if (!bitValid)
                {
                    sink.Put($"alarm-deadband:rule:{rule.Id}:bit", "位索引无效",
                        $"位索引 {bit} 与测点数据类型 {rule.TagDataType} 不匹配", ProjectAcceptanceSeverity.Error,
                        "alarmRule", idText, name, RuleLink(rule.Id));
                }
            }
        }

        foreach (var rule in activeRules)
        {
            if (!double.IsFinite(rule.RecoverDeadband) || rule.RecoverDeadband <= 0) continue;
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            var sameTag = activeRules.Where(other => other.TagId == rule.TagId && other.Id != rule.Id).ToList();
            if (rule.Type is "High" or "HighHigh")
            {
                var maxLow = sameTag.Where(other => other.Type is "Low" or "LowLow")
                    .OrderByDescending(other => other.Threshold).FirstOrDefault();
                if (maxLow is not null && rule.Threshold - rule.RecoverDeadband <= maxLow.Threshold)
                {
                    sink.Put($"alarm-deadband:rule:{rule.Id}:cross:{maxLow.Id}", "恢复死区与低限交叉",
                        $"高限恢复点 {FormatNumber(rule.Threshold - rule.RecoverDeadband)} 不高于低限 {FormatNumber(maxLow.Threshold)}",
                        ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
                }
            }
            else if (rule.Type is "Low" or "LowLow")
            {
                var minHigh = sameTag.Where(other => other.Type is "High" or "HighHigh")
                    .OrderBy(other => other.Threshold).FirstOrDefault();
                if (minHigh is not null && rule.Threshold + rule.RecoverDeadband >= minHigh.Threshold)
                {
                    sink.Put($"alarm-deadband:rule:{rule.Id}:cross:{minHigh.Id}", "恢复死区与高限交叉",
                        $"低限恢复点 {FormatNumber(rule.Threshold + rule.RecoverDeadband)} 不低于高限 {FormatNumber(minHigh.Threshold)}",
                        ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
                }
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmDeadband, active.Count, "报警死区、延时与位索引配置合理", sink);
    }

    private static ProjectAcceptanceCheckResult AlarmInvalidRules(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var all = snapshot.Config.AlarmRules.OrderBy(rule => rule.Id).ToList();
        foreach (var rule in all)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            var isActive = rule.Enabled && !rule.OutOfService;
            var severity = isActive ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            if (!rule.TagExists)
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:missing-tag", "报警规则目标测点不存在",
                    $"规则引用的测点 #{rule.TagId} 不存在", severity,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.OutOfService && string.IsNullOrWhiteSpace(rule.OutOfServiceReason))
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:oos-reason", "停用规则缺少停用原因",
                    "规则处于停用状态但未填写停用原因", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.Enabled && rule.OutOfService)
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:enabled-oos", "规则同时启用并停用",
                    "规则处于启用状态同时标记为停用，语义冲突", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.Type == "Expression" && string.IsNullOrWhiteSpace(rule.Expression))
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:empty-expression", "复合条件表达式为空",
                    "复合条件报警规则未填写表达式", severity,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (isActive && rule.Type is ("High" or "HighHigh" or "Low" or "LowLow") && !double.IsFinite(rule.Threshold))
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:nan", "阈值无效",
                    "报警阈值不是有效数值", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.ResponseTimeSec <= 0)
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:response", "允许响应时间无效",
                    $"允许响应时间 {rule.ResponseTimeSec} 秒必须大于 0", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (string.IsNullOrWhiteSpace(rule.Key))
            {
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:empty-key", "规则缺少稳定键",
                    "报警规则 Key 为空，跨环境导入时难以稳定匹配", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
        }

        foreach (var group in all.Where(rule => !string.IsNullOrWhiteSpace(rule.Key))
                     .GroupBy(rule => (rule.TagId, rule.Key), StringTupleComparer.Instance)
                     .Where(group => group.Count() > 1))
        {
            foreach (var rule in group.Skip(1))
            {
                var severity = rule.Enabled && !rule.OutOfService ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
                sink.Put($"alarm-invalid-rules:rule:{rule.Id}:duplicate-key", "同一测点内规则键重复",
                    $"规则键“{rule.Key}”在测点 #{rule.TagId} 上出现多次", severity,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), RuleLabel(rule), RuleLink(rule.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmInvalidRules, all.Count, "未发现无效报警规则", sink);
    }

    // -----------------------------------------------------------------------
    // 4. 历史数据
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult HistoryArchive(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var history = snapshot.History;
        const string link = "/trends";
        if (!history.ArchiveRootExists)
        {
            sink.Put("history-archive:root-missing", "历史归档目录不存在", $"历史根目录 {history.ArchiveRoot} 不存在",
                ProjectAcceptanceSeverity.Error, "history", null, history.ArchiveRoot, link);
        }
        if (history.WriterDegraded)
        {
            var since = history.DegradedSinceTs is long ts
                ? $"（自 {FormatTime(ts)} 起）" : "";
            sink.Put("history-archive:degraded", "历史写入器降级", $"历史写入器处于降级状态{since}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史写入器", link);
        }
        if (history.DbWriteFailures > 0)
        {
            sink.Put("history-archive:db-failures", "历史数据库写入失败",
                $"历史数据库累计写入失败 {history.DbWriteFailures} 次", ProjectAcceptanceSeverity.Error,
                "history", null, "历史数据库", link);
        }
        if (history.SpoolWriteFailures > 0)
        {
            sink.Put("history-archive:spool-failures", "历史暂存写入失败",
                $"历史暂存累计写入失败 {history.SpoolWriteFailures} 次", ProjectAcceptanceSeverity.Error,
                "history", null, "历史暂存", link);
        }
        if (history.ArchiveRootExists && history.HistoryDbFiles == 0)
        {
            sink.Put("history-archive:no-db-files", "尚未生成历史库文件",
                "历史归档目录存在，但还没有历史库文件", ProjectAcceptanceSeverity.Warning,
                "history", null, "历史库", link);
        }
        if (!history.Balanced || history.Unaccounted != 0)
        {
            sink.Put("history-archive:unbalanced", "历史记录计数未平账",
                $"已接收记录与已存储/待写入/丢失记录相差 {history.Unaccounted} 条", ProjectAcceptanceSeverity.Warning,
                "history", null, "历史写入器", link);
        }
        var pass = history.HistoryDbFiles > 0
            ? $"历史归档可用，库文件 {history.HistoryDbFiles} 个"
            : "历史归档状态检查完成";
        return Check(ProjectAcceptanceRuleCatalog.HistoryArchive, 2, pass, sink);
    }

    private static ProjectAcceptanceCheckResult HistoryGaps(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var history = snapshot.History;
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        foreach (var window in history.LossWindows.OrderBy(window => window.From).ThenBy(window => window.TagId)
                     .ThenBy(window => window.Kind, StringComparer.Ordinal))
        {
            var tagName = window.TagId is int tagId && tags.TryGetValue(tagId, out var tag) ? tag.Name : null;
            var targetType = window.TagId is not null ? "tag" : "history";
            var targetId = window.TagId?.ToString(CultureInfo.InvariantCulture);
            var detail = $"{FormatTime(window.From)} – {FormatTime(window.To)}，类型 {window.Kind}"
                + (window.Count is long count ? $"，约 {count} 条" : "")
                + (string.IsNullOrWhiteSpace(window.Detail) ? "" : $"，{window.Detail}");
            sink.Put($"history-gaps:{window.Kind}:{window.TagId?.ToString(CultureInfo.InvariantCulture) ?? "all"}:{window.From}:{window.To}",
                "历史数据缺口", detail, ProjectAcceptanceSeverity.Error,
                targetType, targetId, tagName ?? "历史数据", window.TagId is int id ? TagLink(id) : "/trends");
        }
        if (history.SpoolCorruptLines > 0)
        {
            sink.Put("history-gaps:corrupt-lines", "历史暂存存在损坏行",
                $"历史暂存检测到 {history.SpoolCorruptLines} 行损坏内容", ProjectAcceptanceSeverity.Error,
                "history", null, "历史暂存", "/trends");
        }
        if (history.QuarantinePending > 0)
        {
            sink.Put("history-gaps:quarantine-pending", "历史隔离记录待处理",
                $"还有 {history.QuarantinePending} 条历史隔离记录待处理", ProjectAcceptanceSeverity.Error,
                "history", null, "历史隔离记录", "/trends");
        }
        var examined = history.LossWindows.Count + 2;
        return Check(ProjectAcceptanceRuleCatalog.HistoryGaps, examined, "未发现历史数据缺口或隔离记录", sink);
    }

    private static ProjectAcceptanceCheckResult HistoryBacklog(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var history = snapshot.History;
        if (history.MemoryMaxRecords > 0 && history.PendingMemoryRecords >= history.MemoryMaxRecords * 0.8)
        {
            sink.Put("history-backlog:memory-high", "历史内存积压接近上限",
                $"待写入内存记录 {history.PendingMemoryRecords} 条，上限 {history.MemoryMaxRecords} 条",
                ProjectAcceptanceSeverity.Error, "history", null, "历史内存缓冲", "/trends");
        }
        else if (history.PendingMemoryRecords > 0)
        {
            sink.Put("history-backlog:memory-pending", "历史内存存在待写入记录",
                $"待写入内存记录 {history.PendingMemoryRecords} 条（{FormatBytes(history.PendingMemoryBytes)}）",
                ProjectAcceptanceSeverity.Warning, "history", null, "历史内存缓冲", "/trends");
        }
        if (history.MemoryMaxBytes > 0 && history.PendingMemoryBytes >= history.MemoryMaxBytes * 0.8)
        {
            sink.Put("history-backlog:memory-bytes-high", "历史内存缓冲接近上限",
                $"待写入内存数据 {FormatBytes(history.PendingMemoryBytes)}，上限 {FormatBytes(history.MemoryMaxBytes)}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史内存缓冲", "/trends");
        }
        if (history.SpoolMaxBytes > 0 && history.PendingSpoolBytes >= history.SpoolMaxBytes * 0.8)
        {
            sink.Put("history-backlog:spool-high", "历史暂存积压接近上限",
                $"暂存待写入 {FormatBytes(history.PendingSpoolBytes)}，上限 {FormatBytes(history.SpoolMaxBytes)}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史暂存", "/trends");
        }
        else if (history.PendingSpoolBytes > 0)
        {
            sink.Put("history-backlog:spool-pending", "历史暂存存在待写入数据",
                $"暂存待写入 {FormatBytes(history.PendingSpoolBytes)}（约 {history.SpoolPendingSamples} 条样本）",
                ProjectAcceptanceSeverity.Warning, "history", null, "历史暂存", "/trends");
        }
        if (history.WriterDegraded && (history.PendingMemoryRecords > 0 || history.PendingSpoolBytes > 0))
        {
            sink.Put("history-backlog:degraded", "历史写入器降级导致积压",
                "写入器处于降级状态，积压数据可能持续增长", ProjectAcceptanceSeverity.Error,
                "history", null, "历史写入器", "/trends");
        }
        return Check(ProjectAcceptanceRuleCatalog.HistoryBacklog, 3, "历史写入无积压", sink);
    }

    // -----------------------------------------------------------------------
    // 5. 组态画面
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult ScreenInvalidElements(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/screens/{screen.Id}";
            foreach (var issue in screen.Issues.OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                if (IsBindingIssue(issue) || IsNavigationIssue(issue)) continue;
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                var severity = issue.Severity == ProjectAcceptanceSeverity.Warning
                    ? ProjectAcceptanceSeverity.Warning : ProjectAcceptanceSeverity.Error;
                sink.Put($"screen-invalid-elements:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    issue.Severity == ProjectAcceptanceSeverity.Warning ? "画面检查提示" : "无效图元",
                    node + issue.Message, severity, "screen", idText, screen.Name, link);
            }
            if (screen.Published && screen.DraftDirty)
            {
                sink.Put($"screen-invalid-elements:screen:{screen.Id}:draft-dirty", "画面存在未发布修改",
                    "已发布画面之后又修改了草稿，尚未重新发布", ProjectAcceptanceSeverity.Warning,
                    "screen", idText, screen.Name, link);
            }
        }
        var pass = snapshot.Config.Screens.Count == 0
            ? "尚未配置组态画面" : $"已检查 {snapshot.Config.Screens.Count} 个画面，图元定义有效";
        return Check(ProjectAcceptanceRuleCatalog.ScreenInvalidElements, snapshot.Config.Screens.Count, pass, sink);
    }

    private static ProjectAcceptanceCheckResult ScreenMissingBindings(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            foreach (var issue in screen.Issues.Where(IsBindingIssue)
                         .OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                sink.Put($"screen-missing-bindings:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    "失效绑定", node + issue.Message, ProjectAcceptanceSeverity.Error,
                    "screen", idText, screen.Name, $"/config/screens/{screen.Id}");
            }
        }
        var pass = snapshot.Config.Screens.Count == 0
            ? "尚未配置组态画面" : "画面图元绑定的测点均有效";
        return Check(ProjectAcceptanceRuleCatalog.ScreenMissingBindings, snapshot.Config.Screens.Count, pass, sink);
    }

    private static ProjectAcceptanceCheckResult ScreenNavigation(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            foreach (var issue in screen.Issues.Where(IsNavigationIssue)
                         .OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                sink.Put($"screen-navigation:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    "画面跳转异常", node + issue.Message, ProjectAcceptanceSeverity.Error,
                    "screen", idText, screen.Name, $"/config/screens/{screen.Id}");
            }
        }
        var pass = snapshot.Config.Screens.Count == 0
            ? "尚未配置组态画面" : "画面跳转与弹窗目标均存在且已发布";
        return Check(ProjectAcceptanceRuleCatalog.ScreenNavigation, snapshot.Config.Screens.Count, pass, sink);
    }

    private static bool IsBindingIssue(AcceptanceScreenIssue issue) =>
        string.Equals(issue.Category, ScreenIssueCategories.MissingBinding, StringComparison.Ordinal);

    private static bool IsNavigationIssue(AcceptanceScreenIssue issue) =>
        !IsBindingIssue(issue) && issue.Message.Contains("目标画面", StringComparison.Ordinal);

    // -----------------------------------------------------------------------
    // 6. 用户权限
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult RoleConfig(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var users = snapshot.Config.Users.ToDictionary(user => user.Id);
        var roles = snapshot.Config.Roles.ToDictionary(role => role.Id);
        var areas = snapshot.Config.Areas.ToDictionary(area => area.Id);

        foreach (var group in snapshot.Config.Roles.GroupBy(role => role.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            foreach (var role in group.OrderBy(role => role.Id))
            {
                sink.Put($"role-config:role:{role.Id}:duplicate-name", "角色名称重复",
                    $"角色名称“{group.Key}”出现多次", ProjectAcceptanceSeverity.Warning,
                    "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
            }
        }
        foreach (var role in snapshot.Config.Roles.OrderBy(role => role.Id))
        {
            if (role.Permissions.Count == 0)
            {
                sink.Put($"role-config:role:{role.Id}:no-permissions", "角色未分配权限",
                    $"角色“{role.Name}”没有任何权限", ProjectAcceptanceSeverity.Warning,
                    "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
            }
        }
        foreach (var assignment in snapshot.Config.RoleAssignments.OrderBy(item => item.Id))
        {
            if (!users.ContainsKey(assignment.UserId))
            {
                sink.Put($"role-config:assignment:{assignment.Id}:user", "角色分配指向不存在的用户",
                    $"分配记录 #{assignment.Id} 指向的用户 #{assignment.UserId} 不存在", ProjectAcceptanceSeverity.Error,
                    "role", assignment.RoleId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=access");
            }
            if (!roles.ContainsKey(assignment.RoleId))
            {
                sink.Put($"role-config:assignment:{assignment.Id}:role", "角色分配指向不存在的角色",
                    $"分配记录 #{assignment.Id} 指向的角色 #{assignment.RoleId} 不存在", ProjectAcceptanceSeverity.Error,
                    "user", assignment.UserId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=users");
            }
            if (assignment.AreaId is int areaId && !areas.ContainsKey(areaId))
            {
                sink.Put($"role-config:assignment:{assignment.Id}:area", "角色分配指向不存在的区域",
                    $"分配记录 #{assignment.Id} 指向的区域 #{areaId} 不存在", ProjectAcceptanceSeverity.Error,
                    "user", assignment.UserId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=access");
            }
        }
        if (!snapshot.Config.Users.Any(user => user.Enabled && user.Role == "Admin"))
        {
            sink.Put("role-config:no-admin", "缺少可用的管理员账号",
                "没有启用状态的内置管理员（Admin）账号", ProjectAcceptanceSeverity.Error,
                "user", null, "管理员账号", "/system?tab=users");
        }
        var examined = snapshot.Config.Roles.Count + snapshot.Config.RoleAssignments.Count + snapshot.Config.Users.Count;
        return Check(ProjectAcceptanceRuleCatalog.RoleConfig, examined, "角色与授权引用配置正常", sink);
    }

    private static ProjectAcceptanceCheckResult PermissionAnomalies(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var users = snapshot.Config.Users.ToDictionary(user => user.Id);
        var roles = snapshot.Config.Roles.ToDictionary(role => role.Id);
        var assignmentsByUser = snapshot.Config.RoleAssignments.GroupBy(item => item.UserId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var elevated = new HashSet<string>(StringComparer.Ordinal) { "Control", "Configure", "ManageUsers", "System" };
        var systemLevel = new HashSet<string>(StringComparer.Ordinal) { "ManageUsers", "System" };

        foreach (var user in snapshot.Config.Users.OrderBy(user => user.Id))
        {
            var idText = user.Id.ToString(CultureInfo.InvariantCulture);
            var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName;
            assignmentsByUser.TryGetValue(user.Id, out var assignments);
            var assignedRoles = (assignments ?? []).Where(item => roles.ContainsKey(item.RoleId))
                .Select(item => roles[item.RoleId]).ToList();

            if (!user.Enabled && assignments is { Count: > 0 })
            {
                sink.Put($"permission-anomalies:user:{user.Id}:disabled-assignment", "停用账号仍保留角色分配",
                    $"停用账号“{user.UserName}”仍持有 {assignments.Count} 条角色分配", ProjectAcceptanceSeverity.Warning,
                    "user", idText, name, "/system?tab=users");
            }
            if (user.Enabled && user.MustChangePassword)
            {
                sink.Put($"permission-anomalies:user:{user.Id}:must-change-password", "账号仍使用初始口令",
                    $"账号“{user.UserName}”尚未完成首次登录强制改密", ProjectAcceptanceSeverity.Warning,
                    "user", idText, name, "/system?tab=users");
            }
            if (user.Enabled && user.Role == "Viewer")
            {
                foreach (var role in assignedRoles.Where(role => role.Permissions.Any(elevated.Contains)))
                {
                    sink.Put($"permission-anomalies:user:{user.Id}:viewer-role:{role.Id}", "查看员账号被授予高权限角色",
                        $"查看员“{user.UserName}”被授予包含 {string.Join("、", role.Permissions.Where(elevated.Contains))} 的角色“{role.Name}”",
                        ProjectAcceptanceSeverity.Warning, "user", idText, name, "/system?tab=users");
                }
            }
            if (user.Enabled && user.Role == "Operator")
            {
                foreach (var role in assignedRoles.Where(role => role.Permissions.Any(permission => permission is "Configure" or "ManageUsers" or "System")))
                {
                    sink.Put($"permission-anomalies:user:{user.Id}:operator-role:{role.Id}", "操作员账号被授予配置或系统权限",
                        $"操作员“{user.UserName}”被授予角色“{role.Name}”（{string.Join("、", role.Permissions.Where(permission => permission is "Configure" or "ManageUsers" or "System"))}）",
                        ProjectAcceptanceSeverity.Warning, "user", idText, name, "/system?tab=users");
                }
            }
        }

        foreach (var assignment in snapshot.Config.RoleAssignments.OrderBy(item => item.Id))
        {
            if (assignment.AreaId is null || !roles.TryGetValue(assignment.RoleId, out var role)) continue;
            var scoped = role.Permissions.Where(systemLevel.Contains).ToList();
            if (scoped.Count == 0) continue;
            sink.Put($"permission-anomalies:assignment:{assignment.Id}:area-scope", "区域级授予系统管理权限无效",
                $"角色“{role.Name}”包含 {string.Join("、", scoped)}，仅全局授予才生效（区域 #{assignment.AreaId} 的分配不会生效）",
                ProjectAcceptanceSeverity.Warning, "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
        }
        var examined = snapshot.Config.Users.Count + snapshot.Config.RoleAssignments.Count;
        return Check(ProjectAcceptanceRuleCatalog.PermissionAnomalies, examined, "用户权限分配正常", sink);
    }

    // -----------------------------------------------------------------------
    // 7. 控制功能
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult ControlUnfinished(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var runtime = snapshot.Runtime;
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        const string link = "/control";

        foreach (var request in runtime.ControlRequests.OrderBy(item => item.RequestedTs).ThenBy(item => item.Id))
        {
            var expired = request.ExpiresTs <= snapshot.CapturedTs;
            var severity = request.Status == "Executing" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var details = request.Kind == "sequence" ? $"顺控 #{request.SequenceId}" : request.TagId is int tagId ? $"测点 #{tagId}" : "控制请求";
            var stateText = expired ? "已过期但未清理" : "等待处理或执行中";
            sink.Put($"control-unfinished:request:{request.Id:N}", request.Status == "Executing" ? "控制请求执行中未收尾" : "待复核控制请求未完成",
                $"{details}（{request.Kind}），由 {request.RequestedBy} 于 {FormatTime(request.RequestedTs)} 发起，状态 {request.Status}，{stateText}",
                severity, request.TagId is int id ? "tag" : "control",
                request.TagId?.ToString(CultureInfo.InvariantCulture) ?? request.SequenceId?.ToString(CultureInfo.InvariantCulture),
                request.TagId is int tid && tags.TryGetValue(tid, out var tag) ? tag.Name : details, link);
        }
        foreach (var command in runtime.LocalCommands.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (command.State is not ("Running" or "Pending" or "Unknown")) continue;
            var title = command.State == "Unknown" ? "本机控制命令结果未知" : "本机控制命令未完成";
            var tagName = tags.TryGetValue(command.TagId, out var tag) ? tag.Name : $"测点 #{command.TagId}";
            sink.Put($"control-unfinished:local:{command.Id:N}", title,
                $"设备 #{command.DeviceId} 的测点“{tagName}”#{command.TagId} 命令状态 {command.State}，创建于 {FormatTime(command.CreatedTs)}",
                ProjectAcceptanceSeverity.Error, "tag", command.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
        }
        foreach (var command in runtime.GatewayCommands.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (command.State is not ("Queued" or "Reserved" or "Authorized")) continue;
            var severity = command.State == "Authorized" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var tagName = tags.TryGetValue(command.TagId, out var tag) ? tag.Name : $"测点 #{command.TagId}";
            sink.Put($"control-unfinished:gateway:{command.Id:N}", "网关控制命令未完成",
                $"网关 #{command.GatewayId} 设备 #{command.DeviceId} 测点“{tagName}”#{command.TagId} 命令状态 {command.State}，创建于 {FormatTime(command.CreatedTs)}",
                severity, "tag", command.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
        }
        foreach (var run in runtime.SequenceRuns.OrderBy(item => item.StartedTs).ThenBy(item => item.Id))
        {
            if (run.Status != "Running") continue;
            sink.Put($"control-unfinished:sequence-run:{run.Id}", "顺控仍在运行",
                $"顺控“{run.SequenceName}”自 {FormatTime(run.StartedTs)} 起运行中", ProjectAcceptanceSeverity.Error,
                "control", run.SequenceId.ToString(CultureInfo.InvariantCulture), run.SequenceName, link);
        }
        foreach (var download in runtime.RecipeDownloads.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (download.Status is not ("Pending" or "Running")) continue;
            var severity = download.Status == "Running" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            sink.Put($"control-unfinished:recipe:{download.Id}", "配方下发未完成",
                $"配方“{download.RecipeName}”下发状态 {download.Status}，创建于 {FormatTime(download.CreatedTs)}",
                severity, "control", download.Id.ToString(CultureInfo.InvariantCulture), download.RecipeName, "/recipes");
        }
        var examined = runtime.ControlRequests.Count + runtime.LocalCommands.Count + runtime.GatewayCommands.Count
            + runtime.SequenceRuns.Count + runtime.RecipeDownloads.Count;
        return Check(ProjectAcceptanceRuleCatalog.ControlUnfinished, examined, "没有未完成的控制请求、命令或顺控", sink);
    }

    private static ProjectAcceptanceCheckResult ControlLeases(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var runtime = snapshot.Runtime;
        const string link = "/control";
        foreach (var lease in runtime.MomentaryLeases.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            var overdue = lease.State == "Starting"
                ? snapshot.CapturedTs > lease.StartDeadlineTs
                : snapshot.CapturedTs > lease.ExpiresTs;
            var severity = overdue ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var title = overdue ? "点动租约过期未释放" : "点动租约仍在保持中";
            var detail = $"测点“{lease.TagName}”#{lease.TagId}（{lease.Kind}，{lease.State}），操作人 {lease.UserName}，" +
                         $"创建于 {FormatTime(lease.CreatedTs)}，过期时间 {FormatTime(lease.ExpiresTs)}";
            sink.Put($"control-leases:lease:{lease.Id:N}", title, detail, severity,
                "tag", lease.TagId.ToString(CultureInfo.InvariantCulture), lease.TagName, link);
        }
        foreach (var lockout in runtime.Lockouts.OrderBy(item => item.PlacedTs).ThenBy(item => item.Id))
        {
            var target = lockout.DeviceId is int deviceId ? $"设备 #{deviceId}" : $"测点 #{lockout.TagId}";
            var kindText = lockout.Kind == "NoOperate" ? "禁止操作牌" : "检修牌";
            sink.Put($"control-leases:lockout:{lockout.Id}", "存在未摘除的操作挂牌",
                $"{target} 挂有{kindText}：{lockout.Reason}（挂牌人 {lockout.PlacedBy}，{FormatTime(lockout.PlacedTs)}）",
                ProjectAcceptanceSeverity.Warning, lockout.DeviceId is not null ? "device" : "tag",
                (lockout.DeviceId ?? lockout.TagId)?.ToString(CultureInfo.InvariantCulture), target, link);
        }
        foreach (var state in runtime.LocalControlStates.OrderBy(item => item.DeviceId))
        {
            sink.Put($"control-leases:local-mode:device:{state.DeviceId}", "设备处于就地控制状态",
                $"设备 #{state.DeviceId} 控制权在就地：{state.Reason}（{state.ChangedBy}，{FormatTime(state.ChangedTs)}）",
                ProjectAcceptanceSeverity.Warning, "device", state.DeviceId.ToString(CultureInfo.InvariantCulture),
                $"设备 #{state.DeviceId}", link);
        }
        var examined = runtime.MomentaryLeases.Count + runtime.Lockouts.Count + runtime.LocalControlStates.Count;
        return Check(ProjectAcceptanceRuleCatalog.ControlLeases, examined, "无残留点动租约、操作挂牌或就地状态", sink);
    }

    // -----------------------------------------------------------------------
    // 8. 数据备份
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult BackupRecent(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var backup = snapshot.Backup;
        const string link = "/system?tab=health";
        if (string.IsNullOrWhiteSpace(backup.LatestBackupFileName) || backup.LatestBackupTs is not long latestTs)
        {
            sink.Put("backup-recent:none", "尚未生成完整备份", "没有找到任何完整备份文件", ProjectAcceptanceSeverity.Error,
                "backup", null, "数据备份", link);
            return Check(ProjectAcceptanceRuleCatalog.BackupRecent, 1, "已有完整备份", sink);
        }
        var ageHours = Math.Max(0, (snapshot.CapturedTs - latestTs) / 3600000d);
        var interval = backup.FullBackupIntervalHours;
        if (interval > 0 && ageHours > interval)
        {
            sink.Put("backup-recent:stale", "最近备份已超过备份周期",
                $"最近备份 {backup.LatestBackupFileName} 生成于 {FormatTime(latestTs)}，已过去 {ageHours:0.0} 小时，超过周期 {interval} 小时",
                ProjectAcceptanceSeverity.Error, "backup", null, backup.LatestBackupFileName, link);
        }
        else if (interval > 0 && ageHours > interval * 0.8)
        {
            sink.Put("backup-recent:due", "备份即将超过备份周期",
                $"最近备份 {backup.LatestBackupFileName} 已过去 {ageHours:0.0} 小时，接近周期 {interval} 小时",
                ProjectAcceptanceSeverity.Warning, "backup", null, backup.LatestBackupFileName, link);
        }
        if (interval <= 0)
        {
            sink.Put("backup-recent:schedule-off", "未启用定时完整备份",
                "FullBackupIntervalHours 为 0，不会自动生成新的完整备份", ProjectAcceptanceSeverity.Warning,
                "backup", null, "备份计划", link);
        }
        if (backup.HasLatestRun && !backup.LatestRunOk)
        {
            var runText = backup.LatestRunError;
            var runDetail = string.IsNullOrWhiteSpace(runText) ? "备份任务返回失败" : runText;
            sink.Put("backup-recent:last-run-failed", "最近一次备份执行失败",
                $"最近一次备份任务失败：{runDetail}", ProjectAcceptanceSeverity.Error,
                "backup", null, "备份任务", link);
        }
        var pass = $"最近备份 {backup.LatestBackupFileName}（{ageHours:0.0} 小时前，{FormatBytes(backup.LatestBackupBytes)}）";
        return Check(ProjectAcceptanceRuleCatalog.BackupRecent, 1, pass, sink);
    }

    private static ProjectAcceptanceCheckResult BackupRestoreVerification(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var backup = snapshot.Backup;
        const string link = "/system?tab=health";
        if (!backup.BackupDrillEnabled)
        {
            sink.Put("backup-restore:drill-disabled", "未启用备份恢复演练",
                "BackupDrillEnabled 为 false，备份不会自动做恢复验证", ProjectAcceptanceSeverity.Warning,
                "backup", null, "恢复演练", link);
        }
        if (string.IsNullOrWhiteSpace(backup.LatestBackupFileName))
        {
            sink.Put("backup-restore:no-backup", "无备份恢复验证记录", "没有可验证的完整备份", ProjectAcceptanceSeverity.Error,
                "backup", null, "数据备份", link);
        }
        else if (!backup.LatestBackupDrillRecorded)
        {
            sink.Put("backup-restore:missing", "最近备份缺少恢复验证记录",
                $"备份 {backup.LatestBackupFileName} 没有对应的恢复演练记录", ProjectAcceptanceSeverity.Error,
                "backup", null, backup.LatestBackupFileName, link);
        }
        else if (!backup.LatestBackupDrillOk)
        {
            var problems = backup.LatestBackupDrillProblems.Count == 0
                ? "恢复演练未通过" : string.Join("；", backup.LatestBackupDrillProblems);
            sink.Put("backup-restore:failed", "最近备份恢复验证未通过",
                $"备份 {backup.LatestBackupFileName} 的恢复演练失败：{problems}", ProjectAcceptanceSeverity.Error,
                "backup", null, backup.LatestBackupFileName, link);
        }
        var pass = backup.LatestBackupDrillTs is long ts
            ? $"最近备份 {backup.LatestBackupFileName} 已通过恢复验证（{FormatTime(ts)}）"
            : "最近备份已通过恢复验证";
        return Check(ProjectAcceptanceRuleCatalog.BackupRestoreVerification, 1, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 9. 网关
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult GatewayConfigVersion(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var enabled = snapshot.Gateways.Gateways.Where(gateway => gateway.Enabled).OrderBy(gateway => gateway.Id).ToList();
        foreach (var gateway in enabled)
        {
            var idText = gateway.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/gateways?focus={gateway.Id}";
            if (!gateway.Connected)
            {
                var seen = gateway.LastSeenTs > 0 ? $"，最近心跳 {FormatTime(gateway.LastSeenTs)}" : "";
                sink.Put($"gateway-config-version:gateway:{gateway.Id}:offline", "采集网关未连接",
                    $"网关“{gateway.Name}”当前未连接{seen}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
                continue;
            }
            if (string.IsNullOrWhiteSpace(gateway.CurrentRevision))
            {
                sink.Put($"gateway-config-version:gateway:{gateway.Id}:no-revision", "网关缺少当前配置版本",
                    $"网关“{gateway.Name}”尚未生成配置版本", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            else if (!gateway.ConfigurationConfirmed || !string.Equals(gateway.AppliedRevision, gateway.CurrentRevision, StringComparison.Ordinal))
            {
                var applied = string.IsNullOrWhiteSpace(gateway.AppliedRevision) ? "未确认" : ShortRevision(gateway.AppliedRevision);
                sink.Put($"gateway-config-version:gateway:{gateway.Id}:revision-mismatch", "网关配置版本未生效",
                    $"已应用版本 {applied}，当前配置版本 {ShortRevision(gateway.CurrentRevision)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
        }
        var pass = enabled.Count == 0 ? "未配置已启用的采集网关" : $"已启用网关 {enabled.Count} 个，配置版本一致";
        return Check(ProjectAcceptanceRuleCatalog.GatewayConfigVersion, enabled.Count, pass, sink);
    }

    private static ProjectAcceptanceCheckResult GatewayCache(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var enabled = snapshot.Gateways.Gateways.Where(gateway => gateway.Enabled).OrderBy(gateway => gateway.Id).ToList();
        foreach (var gateway in enabled)
        {
            var idText = gateway.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/gateways?focus={gateway.Id}";
            var gatewayText = gateway.Error;
            var reportedText = gateway.ReportedError;
            var inboxText = gateway.InboxError;
            if (!string.IsNullOrWhiteSpace(gatewayText))
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:error", "网关通信错误", gatewayText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (!string.IsNullOrWhiteSpace(reportedText))
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:reported-error", "网关上报错误", reportedText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (!string.IsNullOrWhiteSpace(inboxText))
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:inbox-error", "网关收件箱处理错误", inboxText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (gateway.DeadLetterBatches > 0)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:dead-letters", "存在死信批次",
                    $"死信批次 {gateway.DeadLetterBatches} 个（{FormatBytes(gateway.DeadLetterBytes)}）", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.StorageLevel == "Full")
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:storage-full", "网关缓存已满",
                    $"待传 {FormatBytes(gateway.PendingBytes)}，{string.Join("；", gateway.StorageReasons)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            else if (gateway.StorageLevel == "Warning")
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:storage-warning", "网关缓存水位告警",
                    $"待传 {FormatBytes(gateway.PendingBytes)}，{string.Join("；", gateway.StorageReasons)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.HasActivePause)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:storage-paused", "网关存储处于暂停区间",
                    "网关本地存储暂停，期间采集批次无法落盘", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.StorageDiskFreeBytes is long free && gateway.StorageDiskReserveBytes is long reserve && reserve > 0 && free <= reserve)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:disk-reserve", "网关磁盘余量低于保留空间",
                    $"磁盘剩余 {FormatBytes(free)}，低于保留空间 {FormatBytes(reserve)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.OldestPendingTs is long oldest && oldest > 0)
            {
                var ageMs = Math.Max(0, snapshot.CapturedTs - oldest);
                if (ageMs >= 3600000)
                {
                    sink.Put($"gateway-cache:gateway:{gateway.Id}:pending-old", "网关待传数据积压超过 1 小时",
                        $"最早待传批次生成于 {FormatTime(oldest)}（已 {ageMs / 60000.0:0.0} 分钟）", ProjectAcceptanceSeverity.Error,
                        "gateway", idText, gateway.Name, link);
                }
                else if (ageMs >= 600000 && gateway.PendingBatches > 0)
                {
                    sink.Put($"gateway-cache:gateway:{gateway.Id}:pending-aging", "网关待传数据积压",
                        $"待传 {gateway.PendingBatches} 批 / {FormatBytes(gateway.PendingBytes)}，最早批次已等待 {ageMs / 60000.0:0.0} 分钟",
                        ProjectAcceptanceSeverity.Warning, "gateway", idText, gateway.Name, link);
                }
            }
            else if (gateway.PendingBatches > 0)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:pending", "存在待传批次",
                    $"待传 {gateway.PendingBatches} 批 / {FormatBytes(gateway.PendingBytes)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.InboxBatches > 0)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:inbox", "服务端收件箱存在待处理批次",
                    $"待处理 {gateway.InboxBatches} 批 / {FormatBytes(gateway.InboxBytes)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.HealthFacets.Count == 0)
            {
                sink.Put($"gateway-cache:gateway:{gateway.Id}:no-health", "网关尚未上报健康五态",
                    "网关心跳中没有健康状态数据", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            foreach (var facet in gateway.HealthFacets.Where(facet => !facet.Ok))
            {
                var indicator = string.IsNullOrWhiteSpace(facet.Detail) ? "未通过" : facet.Detail!;
                sink.Put($"gateway-cache:gateway:{gateway.Id}:health:{facet.Name}", "网关健康检查未通过",
                    $"{facet.Name}：{indicator}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
        }
        var pass = enabled.Count == 0 ? "未配置已启用的采集网关" : "网关缓存与上传状态正常";
        return Check(ProjectAcceptanceRuleCatalog.GatewayCache, enabled.Count, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 10. 系统资源
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult SystemCpu(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var cpu = snapshot.System.CpuPercent;
        const string link = "/system?tab=health";
        if (cpu > 90)
        {
            sink.Put("system-cpu:high", "CPU 占用过高", $"服务进程 CPU 占用 {cpu:0.0}%，超过 90%",
                ProjectAcceptanceSeverity.Error, "system", null, "CPU", link);
        }
        else if (cpu > 75)
        {
            sink.Put("system-cpu:warn", "CPU 占用偏高", $"服务进程 CPU 占用 {cpu:0.0}%，超过 75%",
                ProjectAcceptanceSeverity.Warning, "system", null, "CPU", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.SystemCpu, 1, $"服务进程 CPU 占用 {cpu:0.0}%（{snapshot.System.ProcessorCount} 核）", sink);
    }

    private static ProjectAcceptanceCheckResult SystemMemory(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var system = snapshot.System;
        const string link = "/system?tab=health";
        if (system.MemoryTotalBytes <= 0)
        {
            sink.Put("system-memory:unknown", "无法读取系统内存信息", "内存总量为 0，无法计算占用",
                ProjectAcceptanceSeverity.Warning, "system", null, "内存", link);
            return Check(ProjectAcceptanceRuleCatalog.SystemMemory, 1, "无法读取系统内存信息", sink);
        }
        var used = system.MemoryUsedPercent;
        if (used > 90)
        {
            sink.Put("system-memory:high", "内存占用过高",
                $"系统内存占用 {used:0.0}%（已用 {FormatBytes(system.MemoryTotalBytes - system.MemoryAvailableBytes)} / {FormatBytes(system.MemoryTotalBytes)}）",
                ProjectAcceptanceSeverity.Error, "system", null, "内存", link);
        }
        else if (used > 80)
        {
            sink.Put("system-memory:warn", "内存占用偏高", $"系统内存占用 {used:0.0}%",
                ProjectAcceptanceSeverity.Warning, "system", null, "内存", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.SystemMemory, 1,
            $"系统内存占用 {used:0.0}%，可用 {FormatBytes(system.MemoryAvailableBytes)}", sink);
    }

    private static ProjectAcceptanceCheckResult SystemDisk(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var system = snapshot.System;
        const string link = "/system?tab=health";
        var warnGb = system.DiskFreeWarnGb > 0 ? system.DiskFreeWarnGb : 5;
        var checkedRoots = new List<string>();
        var minimumFree = double.MaxValue;
        foreach (var (label, root, total, free) in new[]
                 {
                     ("数据目录", system.DataDiskRoot, system.DataDiskTotalBytes, system.DataDiskFreeBytes),
                     ("历史目录", system.HistoryDiskRoot, system.HistoryDiskTotalBytes, system.HistoryDiskFreeBytes)
                 })
        {
            if (string.IsNullOrWhiteSpace(root) || checkedRoots.Contains(root, StringComparer.OrdinalIgnoreCase)) continue;
            checkedRoots.Add(root);
            var freeGb = free / Gigabyte;
            minimumFree = Math.Min(minimumFree, freeGb);
            if (total <= 0)
            {
                sink.Put($"system-disk:{root}:unknown", "无法读取磁盘容量", $"磁盘 {root} 容量信息不可用",
                    ProjectAcceptanceSeverity.Warning, "system", null, label, link);
                continue;
            }
            if (freeGb < warnGb)
            {
                sink.Put($"system-disk:{root}:low", "磁盘剩余空间不足",
                    $"{label}（{root}）剩余 {freeGb:0.0} GB，低于告警阈值 {warnGb:0.0} GB",
                    ProjectAcceptanceSeverity.Error, "system", null, label, link);
            }
            else if (freeGb < warnGb * 1.5)
            {
                sink.Put($"system-disk:{root}:tight", "磁盘剩余空间偏紧",
                    $"{label}（{root}）剩余 {freeGb:0.0} GB，接近告警阈值 {warnGb:0.0} GB",
                    ProjectAcceptanceSeverity.Warning, "system", null, label, link);
            }
        }
        var pass = checkedRoots.Count == 0
            ? "磁盘余量信息不可用"
            : $"磁盘剩余空间满足要求（最小 {minimumFree:0.0} GB，阈值 {warnGb:0.0} GB）";
        return Check(ProjectAcceptanceRuleCatalog.SystemDisk, Math.Max(checkedRoots.Count, 1), pass, sink);
    }

    // -----------------------------------------------------------------------
    // 11. 软件版本
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult VersionServer(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (string.IsNullOrWhiteSpace(snapshot.ServerVersion))
        {
            sink.Put("version-server:missing", "服务端版本信息缺失", "无法读取服务端产品版本",
                ProjectAcceptanceSeverity.Error, "version", null, "服务端", link);
        }
        if (string.IsNullOrWhiteSpace(snapshot.Versions.ServerInformationalVersion))
        {
            sink.Put("version-server:no-informational", "服务端程序集版本信息缺失", "程序集未提供 informational version",
                ProjectAcceptanceSeverity.Warning, "version", null, "服务端", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.VersionServer, 1, $"服务端版本 {snapshot.ServerVersion}", sink);
    }

    private static ProjectAcceptanceCheckResult VersionClient(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var versions = snapshot.Versions;
        const string link = "/system?tab=health";
        foreach (var client in versions.DesktopClients.OrderBy(client => client.ClientId, StringComparer.Ordinal))
        {
            if (!client.Online) continue;
            var who = $"{client.MachineName}（{client.UserName ?? client.ClientId}）";
            if (client.Blocked)
            {
                sink.Put($"version-client:client:{client.ClientId}:blocked", "客户端版本低于最低要求",
                    $"{who} 使用版本 {client.AppVersion}，低于最低版本 {versions.DesktopMinimumVersion}", ProjectAcceptanceSeverity.Error,
                    "version", client.ClientId, who, link);
            }
            else if (client.Outdated)
            {
                sink.Put($"version-client:client:{client.ClientId}:outdated", "客户端版本过旧",
                    $"{who} 使用版本 {client.AppVersion}，最新版本 {versions.DesktopLatestVersion}", ProjectAcceptanceSeverity.Warning,
                    "version", client.ClientId, who, link);
            }
            if (string.IsNullOrWhiteSpace(client.AppVersion) || client.AppVersion == "unknown")
            {
                sink.Put($"version-client:client:{client.ClientId}:unknown", "客户端未上报版本号",
                    $"{who} 在线但未上报有效版本号", ProjectAcceptanceSeverity.Warning,
                    "version", client.ClientId, who, link);
            }
        }
        var pass = versions.DesktopOnline == 0
            ? "当前没有在线桌面客户端"
            : $"在线桌面客户端 {versions.DesktopOnline} 台，版本符合要求";
        return Check(ProjectAcceptanceRuleCatalog.VersionClient, versions.DesktopClients.Count, pass, sink);
    }

    private static ProjectAcceptanceCheckResult VersionDatabase(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var versions = snapshot.Versions;
        const string link = "/system?tab=health";
        if (!versions.ConfigDbExists)
        {
            sink.Put("version-database:config-missing", "配置库文件不存在", $"配置库 {versions.ConfigDbPath} 不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "配置库", link);
        }
        if (!versions.RuntimeDbExists)
        {
            sink.Put("version-database:runtime-missing", "运行库文件不存在", $"运行库 {versions.RuntimeDbPath} 不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "运行库", link);
        }
        if (versions.ConfigPendingMigrations.Count > 0)
        {
            sink.Put("version-database:config-migrations", "配置库存在待应用迁移",
                $"待迁移 {versions.ConfigPendingMigrations.Count} 项：{string.Join("、", versions.ConfigPendingMigrations.Take(5))}",
                ProjectAcceptanceSeverity.Error, "version", null, "配置库", link);
        }
        if (versions.RuntimePendingMigrations.Count > 0)
        {
            sink.Put("version-database:runtime-migrations", "运行库存在待应用迁移",
                $"待迁移 {versions.RuntimePendingMigrations.Count} 项：{string.Join("、", versions.RuntimePendingMigrations.Take(5))}",
                ProjectAcceptanceSeverity.Error, "version", null, "运行库", link);
        }
        if (!versions.HistoryRootExists)
        {
            sink.Put("version-database:history-root", "历史库目录不存在", "历史数据根目录不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "历史库", link);
        }
        else if (versions.HistoryDbFiles == 0)
        {
            sink.Put("version-database:history-empty", "尚无历史库文件", "历史目录中还没有数据库文件",
                ProjectAcceptanceSeverity.Warning, "version", null, "历史库", link);
        }
        if (string.IsNullOrWhiteSpace(snapshot.ConfigVersion) || snapshot.ConfigVersion == "未建立")
        {
            sink.Put("version-database:no-config-version", "尚未建立配置版本",
                "没有可用于回滚与对比的配置版本快照", ProjectAcceptanceSeverity.Warning,
                "version", null, "配置版本", "/config/project");
        }
        var pass = $"数据库与迁移状态正常（配置版本 {(string.IsNullOrWhiteSpace(snapshot.ConfigVersion) ? "无" : snapshot.ConfigVersion)}）";
        return Check(ProjectAcceptanceRuleCatalog.VersionDatabase, 5, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 公共辅助
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult Check(string ruleKey, int examined, string passSummary, Sink sink)
    {
        var rule = ProjectAcceptanceRuleCatalog.ByKey[ruleKey];
        var items = sink.Items;
        var errorCount = items.Count(item => item.Severity == ProjectAcceptanceSeverity.Error);
        var warningCount = items.Count - errorCount;
        var status = errorCount > 0
            ? ProjectAcceptanceStatus.Fail
            : warningCount > 0 ? ProjectAcceptanceStatus.Warning : ProjectAcceptanceStatus.Pass;
        var summary = items.Count == 0 ? passSummary : $"发现 {errorCount} 项异常、{warningCount} 项警告";
        return new ProjectAcceptanceCheckResult(rule.Key, rule.CategoryKey, rule.Name, rule.Description,
            status, summary, examined, true, items);
    }

    private static IEnumerable<int> ReferencedTagIds(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) yield break;
        foreach (Match match in TagReference().Matches(expression))
        {
            if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0)
                yield return id;
        }
    }

    private static IEnumerable<(AcceptanceTag First, AcceptanceTag Second)> OverlappingPhysicalTags(ProjectAcceptanceSnapshot snapshot)
    {
        var groups = snapshot.Config.Tags
            .Where(tag => tag.Kind == "Physical" && tag.DeviceId is not null && tag.Address >= 0)
            .GroupBy(tag => (DeviceId: tag.DeviceId!.Value, tag.Area, tag.DbNumber))
            .OrderBy(group => group.Key.DeviceId).ThenBy(group => group.Key.Area, StringComparer.Ordinal).ThenBy(group => group.Key.DbNumber);
        foreach (var group in groups)
        {
            var rows = group.Select(tag => (Tag: tag, Start: (long)tag.Address, End: (long)tag.Address + RegisterWidth(tag) - 1))
                .OrderBy(row => row.Start).ThenBy(row => row.Tag.Id).ToList();
            var active = new List<(AcceptanceTag Tag, long Start, long End)>();
            foreach (var row in rows)
            {
                active.RemoveAll(item => item.End < row.Start);
                foreach (var other in active.OrderBy(item => item.Tag.Id))
                {
                    if (other.End >= row.Start) yield return (other.Tag, row.Tag);
                }
                active.Add((row.Tag, row.Start, row.End));
            }
        }
    }

    private static int RegisterWidth(AcceptanceTag tag) => tag.DataType switch
    {
        "Bool" or "Int16" or "UInt16" => 1,
        "Int32" or "UInt32" or "Float" => 2,
        "Double" => 4,
        "String" => Math.Max(1, (Math.Max(tag.TextLength, 1) + 1) / 2),
        _ => 1
    };

    private static string AddressRange(AcceptanceTag tag)
    {
        var end = (long)tag.Address + RegisterWidth(tag) - 1;
        return end == tag.Address ? tag.Address.ToString(CultureInfo.InvariantCulture) : $"{tag.Address}–{end}";
    }

    private static string RuleLabel(AcceptanceAlarmRule rule)
    {
        var key = string.IsNullOrWhiteSpace(rule.Key) ? "无键" : rule.Key;
        return string.IsNullOrWhiteSpace(rule.TagName)
            ? $"报警规则 #{rule.Id}（{key}）"
            : $"报警规则 #{rule.Id}（{rule.TagName} · {key}）";
    }

    private static string DeviceLink(int id) => $"/config/devices?focus={id}";
    private static string TagLink(int id) => $"/config/tags?focus={id}";
    private static string RuleLink(int id) => $"/config/rules?focus={id}";

    private static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatTime(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024d):0.0} MB";
        return $"{bytes / Gigabyte:0.0} GB";
    }

    private static string ShortRevision(string? revision) =>
        string.IsNullOrWhiteSpace(revision) ? "无" : revision.Length <= 12 ? revision : revision[..12];

    private sealed class Sink
    {
        private readonly List<ProjectAcceptanceFinding> _items = [];

        public void Put(string key, string title, string detail, string severity, string targetType,
            string? targetId, string? targetName, string link)
        {
            _items.Add(new ProjectAcceptanceFinding(key, title, detail, severity, targetType, targetId,
                string.IsNullOrWhiteSpace(targetName) ? null : targetName, link));
        }

        public IReadOnlyList<ProjectAcceptanceFinding> Items => _items
            .OrderByDescending(item => ProjectAcceptanceStatus.Rank(item.Severity == ProjectAcceptanceSeverity.Error
                ? ProjectAcceptanceStatus.Fail : ProjectAcceptanceStatus.Warning))
            .ThenBy(item => item.Key, StringComparer.Ordinal)
            .ToList();
    }

    private sealed class StringTupleComparer : IEqualityComparer<(int TagId, string Key)>
    {
        public static readonly StringTupleComparer Instance = new();
        public bool Equals((int TagId, string Key) x, (int TagId, string Key) y) =>
            x.TagId == y.TagId && string.Equals(x.Key, y.Key, StringComparison.Ordinal);
        public int GetHashCode((int TagId, string Key) obj) =>
            HashCode.Combine(obj.TagId, StringComparer.Ordinal.GetHashCode(obj.Key));
    }
}