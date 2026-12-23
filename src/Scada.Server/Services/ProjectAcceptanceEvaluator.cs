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
        ProjectAcceptanceSnapshot snapshot, IReadOnlyList<ProjectAcceptanceDeviceAction>? deviceActions = null)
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
        var notExecuted = 0;
        var notApplicable = 0;
        var errors = 0;
        var warningFindings = 0;

        foreach (var definition in ProjectAcceptanceRuleCatalog.Categories)
        {
            List<ProjectAcceptanceCheckResult> results = checks.TryGetValue(definition.Key, out var list) ? list : [];
            var categoryStatus = ProjectAcceptanceStatus.NotApplicable;
            foreach (var result in results)
            {
                categoryStatus = ProjectAcceptanceStatus.Worst(categoryStatus, result.Status);
                if (result.Status == ProjectAcceptanceStatus.Fail) failed++;
                else if (result.Status == ProjectAcceptanceStatus.Warning) warnings++;
                else if (result.Status == ProjectAcceptanceStatus.NotExecuted) notExecuted++;
                else if (result.Status == ProjectAcceptanceStatus.NotApplicable) notApplicable++;
                else if (result.Status == ProjectAcceptanceStatus.Pass) passed++;
                else failed++; // 未知状态不得归入通过：计入不能签收的失败数，原码经 Worst 保留在汇总状态中
                foreach (var finding in result.Findings)
                {
                    if (finding.Severity == ProjectAcceptanceSeverity.Error) errors++;
                    else warningFindings++;
                }
            }
            overall = ProjectAcceptanceStatus.Worst(overall, categoryStatus == ProjectAcceptanceStatus.NotApplicable
                ? ProjectAcceptanceStatus.Pass : categoryStatus);
            categories.Add(new ProjectAcceptanceCategoryResult(
                definition.Key,
                definition.Name,
                definition.Description,
                categoryStatus,
                results.Count(r => r.Status == ProjectAcceptanceStatus.Pass),
                results.Count(r => r.Status == ProjectAcceptanceStatus.Warning),
                results.Count(r => r.Status == ProjectAcceptanceStatus.Fail),
                results,
                results.Count(r => r.Status == ProjectAcceptanceStatus.NotExecuted),
                results.Count(r => r.Status == ProjectAcceptanceStatus.NotApplicable)));
        }

        var actions = deviceActions ?? [];
        var actionPassed = actions.Count(action => action.Status == ProjectAcceptanceStatus.Pass);
        var actionFailed = actions.Count(action => action.Status == ProjectAcceptanceStatus.Fail);
        var actionNotExecuted = actions.Count(action => action.Status == ProjectAcceptanceStatus.NotExecuted);
        var actionNotApplicable = actions.Count(action => action.Status == ProjectAcceptanceStatus.NotApplicable);
        foreach (var action in actions)
        {
            if (action.Status == ProjectAcceptanceStatus.Fail) errors++;
            if (action.Status != ProjectAcceptanceStatus.Pass && action.Status != ProjectAcceptanceStatus.NotApplicable)
                overall = ProjectAcceptanceStatus.Worst(overall, action.Status);
        }

        var summary = new ProjectAcceptanceSummary(
            overall, ProjectAcceptanceStatus.ResultText(overall), categories.Count,
            passed + warnings + failed + notExecuted + notApplicable,
            passed, warnings, failed, errors, warningFindings, notExecuted, notApplicable,
            actions.Count, actionPassed, actionFailed, actionNotExecuted, actionNotApplicable);
        return (categories, summary);
    }

    public static ProjectAcceptanceCheckResult EvaluateRule(ProjectAcceptanceSnapshot snapshot, string ruleKey) => ruleKey switch
    {
        ProjectAcceptanceRuleCatalog.DeviceOnlineRate => DeviceOnlineRate(snapshot),
        ProjectAcceptanceRuleCatalog.DeviceCommTimeout => DeviceCommTimeout(snapshot),
        ProjectAcceptanceRuleCatalog.DeviceCommLatency => DeviceCommLatency(snapshot),
        ProjectAcceptanceRuleCatalog.TagAddress => TagAddress(snapshot),
        ProjectAcceptanceRuleCatalog.TagDataType => TagDataType(snapshot),
        ProjectAcceptanceRuleCatalog.TagQuality => TagQuality(snapshot),
        ProjectAcceptanceRuleCatalog.TagValidity => TagValidity(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmTrigger => AlarmTrigger(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmRecovery => AlarmRecovery(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmAck => AlarmAck(snapshot),
        ProjectAcceptanceRuleCatalog.AlarmDelay => AlarmDelay(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryStorage => HistoryStorage(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryQuery => HistoryQuery(snapshot),
        ProjectAcceptanceRuleCatalog.HistoryGaps => HistoryGaps(snapshot),
        ProjectAcceptanceRuleCatalog.HmiInvalidBindings => HmiInvalidBindings(snapshot),
        ProjectAcceptanceRuleCatalog.HmiPageLoad => HmiPageLoad(snapshot),
        ProjectAcceptanceRuleCatalog.HmiControlAnomalies => HmiControlAnomalies(snapshot),
        ProjectAcceptanceRuleCatalog.ControlPermission => ControlPermission(snapshot),
        ProjectAcceptanceRuleCatalog.ControlInterlock => ControlInterlock(snapshot),
        ProjectAcceptanceRuleCatalog.ControlFeedback => ControlFeedback(snapshot),
        ProjectAcceptanceRuleCatalog.ControlAudit => ControlAudit(snapshot),
        ProjectAcceptanceRuleCatalog.GatewayOfflineCache => GatewayOfflineCache(snapshot),
        ProjectAcceptanceRuleCatalog.GatewayReconnect => GatewayReconnect(snapshot),
        ProjectAcceptanceRuleCatalog.HaSync => HaSync(snapshot),
        ProjectAcceptanceRuleCatalog.HaTakeover => HaTakeover(snapshot),
        ProjectAcceptanceRuleCatalog.HaWriteIsolation => HaWriteIsolation(snapshot),
        ProjectAcceptanceRuleCatalog.DatabaseCapacity => DatabaseCapacity(snapshot),
        ProjectAcceptanceRuleCatalog.DatabaseBackup => DatabaseBackup(snapshot),
        ProjectAcceptanceRuleCatalog.DatabaseRestore => DatabaseRestore(snapshot),
        ProjectAcceptanceRuleCatalog.PerformanceCpu => PerformanceCpu(snapshot),
        ProjectAcceptanceRuleCatalog.PerformanceMemory => PerformanceMemory(snapshot),
        ProjectAcceptanceRuleCatalog.PerformanceLatency => PerformanceLatency(snapshot),
        ProjectAcceptanceRuleCatalog.ConfigVersion => ConfigVersion(snapshot),
        ProjectAcceptanceRuleCatalog.ConfigDependencies => ConfigDependencies(snapshot),
        ProjectAcceptanceRuleCatalog.ConfigCompatibility => ConfigCompatibility(snapshot),
        ProjectAcceptanceRuleCatalog.ConfigScenarios => ConfigScenarios(snapshot),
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

    private static HashSet<int> EnabledDeviceIds(ProjectAcceptanceSnapshot snapshot) =>
        snapshot.Config.Devices.Where(device => device.Enabled).Select(device => device.Id).ToHashSet();

    // -----------------------------------------------------------------------
    // 1. 设备通信：在线率、超时、通信耗时
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult DeviceOnlineRate(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var statusByDevice = snapshot.Runtime.DeviceStatuses
            .GroupBy(status => status.DeviceId).ToDictionary(group => group.Key, group => group.First());
        var enabled = snapshot.Config.Devices.Where(device => device.Enabled).OrderBy(device => device.Id).ToList();
        if (enabled.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.DeviceOnlineRate, "没有已启用的设备");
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
        return Check(ProjectAcceptanceRuleCatalog.DeviceOnlineRate, enabled.Count,
            $"已检查 {enabled.Count} 台已启用设备，全部在线", sink);
    }

    private static ProjectAcceptanceCheckResult DeviceCommTimeout(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var enabledIds = snapshot.Config.Devices.Where(device => device.Enabled).Select(device => device.Id).ToHashSet();
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);
        var statuses = snapshot.Runtime.DeviceStatuses.Where(status => enabledIds.Contains(status.DeviceId))
            .OrderBy(status => status.DeviceId).ToList();
        if (enabledIds.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.DeviceCommTimeout, "没有已启用的设备");
        if (statuses.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.DeviceCommTimeout, "已启用设备尚未上报运行状态，无法判断通信超时");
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

    private static ProjectAcceptanceCheckResult DeviceCommLatency(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var enabledIds = EnabledDeviceIds(snapshot);
        if (enabledIds.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.DeviceCommLatency, "没有已启用的设备");
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);
        var statuses = snapshot.Runtime.DeviceStatuses.Where(status => enabledIds.Contains(status.DeviceId))
            .OrderBy(status => status.DeviceId).ToList();
        if (statuses.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.DeviceCommLatency, "已启用设备尚未上报运行状态，无法统计通信耗时");
        var measured = new List<double>();
        foreach (var status in statuses)
        {
            var device = devices.GetValueOrDefault(status.DeviceId);
            var name = device?.Name ?? $"设备 #{status.DeviceId}";
            if (!status.Online) continue;
            if (status.LastCycleMs <= 0)
            {
                sink.Put($"device-comm-latency:device:{status.DeviceId}:no-cycle", "尚无通信耗时数据",
                    "设备在线但尚未记录最近采集周期耗时", ProjectAcceptanceSeverity.Warning,
                    "device", status.DeviceId.ToString(CultureInfo.InvariantCulture), name, DeviceLink(status.DeviceId));
                continue;
            }
            measured.Add(status.LastCycleMs);
            var timeout = device?.TimeoutMs ?? 0;
            if (timeout > 0 && status.LastCycleMs > timeout)
            {
                sink.Put($"device-comm-latency:device:{status.DeviceId}:over-timeout", "通信耗时超过超时阈值",
                    $"最近采集周期 {status.LastCycleMs:0} ms，超过设备超时阈值 {timeout} ms", ProjectAcceptanceSeverity.Error,
                    "device", status.DeviceId.ToString(CultureInfo.InvariantCulture), name, DeviceLink(status.DeviceId));
            }
            else if (timeout > 0 && status.LastCycleMs > timeout * 0.8)
            {
                sink.Put($"device-comm-latency:device:{status.DeviceId}:near-timeout", "通信耗时接近超时阈值",
                    $"最近采集周期 {status.LastCycleMs:0} ms，达到超时阈值 {timeout} ms 的 {status.LastCycleMs / timeout * 100:0}%",
                    ProjectAcceptanceSeverity.Warning, "device", status.DeviceId.ToString(CultureInfo.InvariantCulture),
                    name, DeviceLink(status.DeviceId));
            }
        }
        if (measured.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.DeviceCommLatency, "没有被测设备的通信耗时样本");
        var pass = $"已统计 {measured.Count} 台在线设备通信耗时：平均 {measured.Average():0} ms，最大 {measured.Max():0} ms";
        return Check(ProjectAcceptanceRuleCatalog.DeviceCommLatency, measured.Count, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 2. 测点：地址、数据类型、质量、有效期
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult TagAddress(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var physical = snapshot.Config.Tags.Where(tag => tag.Kind == "Physical").ToList();
        if (physical.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.TagAddress, "未配置物理测点");
        foreach (var (first, second) in OverlappingPhysicalTags(snapshot))
        {
            var detail = $"测点“{first.Name}”#{first.Id}（地址 {AddressRange(first)}，{first.DataType}）与" +
                         $"“{second.Name}”#{second.Id}（地址 {AddressRange(second)}，{second.DataType}）地址重叠";
            sink.Put($"tag-address:tag:{second.Id}:with:{first.Id}", "测点地址重叠", detail,
                ProjectAcceptanceSeverity.Error, "tag", second.Id.ToString(CultureInfo.InvariantCulture),
                second.Name, TagLink(second.Id));
        }
        return Check(ProjectAcceptanceRuleCatalog.TagAddress, physical.Count, "未发现重复或重叠的测点地址", sink);
    }

    private static ProjectAcceptanceCheckResult TagDataType(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        if (snapshot.Config.Tags.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.TagDataType, "尚未配置测点");
        foreach (var (first, second) in OverlappingPhysicalTags(snapshot))
        {
            if (string.Equals(first.DataType, second.DataType, StringComparison.Ordinal)) continue;
            var detail = $"同地址测点“{first.Name}”#{first.Id} 类型为 {first.DataType}，" +
                         $"“{second.Name}”#{second.Id} 类型为 {second.DataType}";
            sink.Put($"tag-data-type:overlap:{second.Id}:with:{first.Id}", "同地址测点类型冲突", detail,
                ProjectAcceptanceSeverity.Error, "tag", second.Id.ToString(CultureInfo.InvariantCulture),
                second.Name, TagLink(second.Id));
        }

        foreach (var tag in snapshot.Config.Tags.OrderBy(tag => tag.Id))
        {
            var idText = tag.Id.ToString(CultureInfo.InvariantCulture);
            var isString = string.Equals(tag.DataType, "String", StringComparison.Ordinal);
            if (isString && tag.TextLength <= 0)
            {
                sink.Put($"tag-data-type:tag:{tag.Id}:text-length", "字符串测点长度无效",
                    "字符串测点必须设置大于 0 的字符串长度", ProjectAcceptanceSeverity.Error,
                    "tag", idText, tag.Name, TagLink(tag.Id));
            }
            if (!isString && tag.TextLength != 0)
            {
                sink.Put($"tag-data-type:tag:{tag.Id}:text-length-unused", "非字符串测点设置了字符串长度",
                    $"数据类型 {tag.DataType} 不使用字符串长度（当前 {tag.TextLength}）", ProjectAcceptanceSeverity.Warning,
                    "tag", idText, tag.Name, TagLink(tag.Id));
            }
            if (tag.Kind == "Physical")
            {
                if (tag.Address < 0)
                {
                    sink.Put($"tag-data-type:tag:{tag.Id}:address", "测点地址为负数",
                        $"地址 {tag.Address} 无效", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (tag.DbNumber < 0)
                {
                    sink.Put($"tag-data-type:tag:{tag.Id}:db", "测点 DB 号为负数",
                        $"DB 号 {tag.DbNumber} 无效", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (string.Equals(tag.DataType, "Bool", StringComparison.Ordinal) && tag.BitOffset is < 0 or > 63)
                {
                    sink.Put($"tag-data-type:tag:{tag.Id}:bit", "位偏移无效",
                        $"位偏移 {tag.BitOffset} 不在 0–63 范围", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.Kind is "Calculated" or "Derived")
            {
                if (tag.Kind == "Calculated" && string.IsNullOrWhiteSpace(tag.Expression))
                {
                    sink.Put($"tag-data-type:tag:{tag.Id}:expression", "计算测点缺少表达式",
                        "计算测点未填写计算公式", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
                if (tag.Kind == "Derived" && (tag.JobId is null || string.IsNullOrWhiteSpace(tag.JobOutput)))
                {
                    sink.Put($"tag-data-type:tag:{tag.Id}:derived", "派生测点归属不完整",
                        "派生测点缺少所属计算任务或输出名", ProjectAcceptanceSeverity.Error,
                        "tag", idText, tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.MinValue is double min && tag.MaxValue is double max && min > max)
            {
                sink.Put($"tag-data-type:tag:{tag.Id}:range", "测点量程上下限颠倒",
                    $"量程下限 {min.ToString("0.###", CultureInfo.InvariantCulture)} 大于上限 {max.ToString("0.###", CultureInfo.InvariantCulture)}",
                    ProjectAcceptanceSeverity.Error, "tag", idText, tag.Name, TagLink(tag.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.TagDataType, snapshot.Config.Tags.Count, "测点数据类型与基础配置一致", sink);
    }

    private static List<AcceptanceTag> EnabledPhysicalTags(ProjectAcceptanceSnapshot snapshot)
    {
        var enabledIds = EnabledDeviceIds(snapshot);
        return snapshot.Config.Tags
            .Where(tag => tag.Kind == "Physical" && tag.DeviceId is int id && enabledIds.Contains(id))
            .OrderBy(tag => tag.Id).ToList();
    }

    private static ProjectAcceptanceCheckResult TagQuality(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var tags = EnabledPhysicalTags(snapshot);
        if (tags.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.TagQuality, "没有已启用设备的物理测点");
        var samples = snapshot.Realtime.Tags.ToDictionary(sample => sample.TagId);
        var withSamples = tags.Where(tag => samples.TryGetValue(tag.Id, out var sample) && sample.HasValue
            && !string.IsNullOrWhiteSpace(sample.Quality)).ToList();
        if (withSamples.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.TagQuality, "尚无实时采样值，无法验证测点质量");
        foreach (var tag in tags)
        {
            if (!samples.TryGetValue(tag.Id, out var sample) || !sample.HasValue || string.IsNullOrWhiteSpace(sample.Quality))
            {
                sink.Put($"tag-quality:tag:{tag.Id}:no-sample", "测点尚无实时采样",
                    "已启用设备的测点尚未产生实时采样值", ProjectAcceptanceSeverity.Warning,
                    "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                continue;
            }
            if (string.Equals(sample.Quality, "Bad", StringComparison.OrdinalIgnoreCase))
            {
                sink.Put($"tag-quality:tag:{tag.Id}:bad", "测点实时质量为坏值",
                    $"当前质量 {sample.Quality}，采样时间 {FormatTime(sample.Ts)}", ProjectAcceptanceSeverity.Error,
                    "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
            }
            else if (string.Equals(sample.Quality, "Uncertain", StringComparison.OrdinalIgnoreCase))
            {
                sink.Put($"tag-quality:tag:{tag.Id}:uncertain", "测点实时质量为可疑值",
                    $"当前质量 {sample.Quality}，采样时间 {FormatTime(sample.Ts)}", ProjectAcceptanceSeverity.Warning,
                    "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.TagQuality, tags.Count,
            $"已检查 {withSamples.Count} 个测点实时质量，均为良好", sink);
    }

    private static ProjectAcceptanceCheckResult TagValidity(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var tags = EnabledPhysicalTags(snapshot);
        if (tags.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.TagValidity, "没有已启用设备的物理测点");
        var samples = snapshot.Realtime.Tags.ToDictionary(sample => sample.TagId);
        var withSamples = tags.Where(tag => samples.TryGetValue(tag.Id, out var sample) && sample.HasValue).ToList();
        if (withSamples.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.TagValidity, "尚无实时采样值，无法验证测点有效期");
        foreach (var tag in tags)
        {
            if (!samples.TryGetValue(tag.Id, out var sample) || !sample.HasValue)
            {
                sink.Put($"tag-validity:tag:{tag.Id}:no-sample", "测点尚无实时采样值",
                    "已启用设备的测点尚未产生实时采样值，无法确认有效期", ProjectAcceptanceSeverity.Warning,
                    "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                continue;
            }
            if (sample.Stale)
            {
                var ageMs = Math.Max(0, snapshot.CapturedTs - sample.Ts);
                sink.Put($"tag-validity:tag:{tag.Id}:stale", "测点实时值已超过有效期",
                    $"最近采样 {FormatTime(sample.Ts)}，已过去 {ageMs / 1000} 秒，超过有效期 {sample.StaleAfterMs / 1000} 秒",
                    ProjectAcceptanceSeverity.Error, "tag", tag.Id.ToString(CultureInfo.InvariantCulture),
                    tag.Name, TagLink(tag.Id));
            }
        }
        var validityMin = withSamples.Min(tag => samples[tag.Id].StaleAfterMs);
        var validityMax = withSamples.Max(tag => samples[tag.Id].StaleAfterMs);
        return Check(ProjectAcceptanceRuleCatalog.TagValidity, tags.Count,
            $"已检查 {withSamples.Count} 个测点，实时值均在有效期内（{validityMin / 1000}–{validityMax / 1000} 秒）", sink);
    }

    // -----------------------------------------------------------------------
    // 3. 报警：触发、恢复、确认、延时
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult AlarmTrigger(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var all = snapshot.Config.AlarmRules.OrderBy(rule => rule.Id).ToList();
        if (all.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.AlarmTrigger, "尚未配置报警规则");

        var active = all.Where(rule => rule.Enabled && !rule.OutOfService && rule.TagExists).ToList();
        var numericTypes = new HashSet<string>(StringComparer.Ordinal) { "High", "HighHigh", "Low", "LowLow" };
        var numeric = active.Where(rule => numericTypes.Contains(rule.Type)).ToList();
        foreach (var rule in numeric)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            if (!double.IsFinite(rule.Threshold))
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:nan", "阈值无效", "阈值不是有效数值",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
                continue;
            }
            var isHigh = rule.Type is "High" or "HighHigh";
            if (rule.TagMax is double max && isHigh && rule.Threshold > max)
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:above-max", "高限阈值超出测点量程",
                    $"阈值 {FormatNumber(rule.Threshold)} 高于测点量程上限 {FormatNumber(max)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.TagMin is double min && !isHigh && rule.Threshold < min)
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:below-min", "低限阈值低于测点量程",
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
                sink.Put($"alarm-trigger:rule:{high.Id}:cross:{low.Id}", "高低限阈值交叉",
                    $"高限 {FormatNumber(high.Threshold)} 不高于低限 {FormatNumber(low.Threshold)}，报警区间为空或颠倒",
                    ProjectAcceptanceSeverity.Error, "alarmRule", high.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(high), RuleLink(high.Id));
            }
            if (high is not null && highHigh is not null && highHigh.Threshold <= high.Threshold)
            {
                sink.Put($"alarm-trigger:rule:{highHigh.Id}:order:{high.Id}", "高高限阈值不高于高限",
                    $"高高限 {FormatNumber(highHigh.Threshold)} 应大于高限 {FormatNumber(high.Threshold)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", highHigh.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(highHigh), RuleLink(highHigh.Id));
            }
            if (low is not null && lowLow is not null && lowLow.Threshold >= low.Threshold)
            {
                sink.Put($"alarm-trigger:rule:{lowLow.Id}:order:{low.Id}", "低低限阈值不低于低限",
                    $"低低限 {FormatNumber(lowLow.Threshold)} 应小于低限 {FormatNumber(low.Threshold)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", lowLow.Id.ToString(CultureInfo.InvariantCulture),
                    RuleLabel(lowLow), RuleLink(lowLow.Id));
            }
        }

        foreach (var rule in all)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            var isActive = rule.Enabled && !rule.OutOfService;
            var severity = isActive ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            if (!rule.TagExists)
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:missing-tag", "报警规则目标测点不存在",
                    $"规则引用的测点 #{rule.TagId} 不存在", severity,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.OutOfService && string.IsNullOrWhiteSpace(rule.OutOfServiceReason))
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:oos-reason", "停用规则缺少停用原因",
                    "规则处于停用状态但未填写停用原因", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.Enabled && rule.OutOfService)
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:enabled-oos", "规则同时启用并停用",
                    "规则处于启用状态同时标记为停用，语义冲突", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.Type == "Expression" && string.IsNullOrWhiteSpace(rule.Expression))
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:empty-expression", "复合条件表达式为空",
                    "复合条件报警规则未填写表达式", severity,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.BitIndex is int bit && isActive)
            {
                var bitValid = rule.TagDataType switch
                {
                    "Int16" or "UInt16" => bit is >= 0 and < 16,
                    "Int32" or "UInt32" => bit is >= 0 and < 32,
                    _ => false
                };
                if (!bitValid)
                {
                    sink.Put($"alarm-trigger:rule:{rule.Id}:bit", "位索引无效",
                        $"位索引 {bit} 与测点数据类型 {rule.TagDataType} 不匹配", ProjectAcceptanceSeverity.Error,
                        "alarmRule", idText, name, RuleLink(rule.Id));
                }
            }
            if (string.IsNullOrWhiteSpace(rule.Key))
            {
                sink.Put($"alarm-trigger:rule:{rule.Id}:empty-key", "规则缺少稳定键",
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
                sink.Put($"alarm-trigger:rule:{rule.Id}:duplicate-key", "同一测点内规则键重复",
                    $"规则键“{rule.Key}”在测点 #{rule.TagId} 上出现多次", severity,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), RuleLabel(rule), RuleLink(rule.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmTrigger, all.Count, "报警触发配置有效", sink);
    }

    private static ProjectAcceptanceCheckResult AlarmRecovery(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var active = snapshot.Config.AlarmRules.Where(rule => rule.Enabled && !rule.OutOfService)
            .OrderBy(rule => rule.Id).ToList();
        if (active.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.AlarmRecovery, "没有启用中的报警规则");
        var numericTypes = new HashSet<string>(StringComparer.Ordinal) { "High", "HighHigh", "Low", "LowLow" };
        var activeRules = active.Where(rule => numericTypes.Contains(rule.Type) && rule.TagExists).ToList();
        foreach (var rule in active)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            if (rule.OffDelaySec is < 0 or > 86400)
            {
                sink.Put($"alarm-recovery:rule:{rule.Id}:off-delay", "恢复延时无效",
                    $"恢复延时 {rule.OffDelaySec} 秒不在 0–86400 范围", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (!double.IsFinite(rule.RecoverDeadband) || rule.RecoverDeadband < 0)
            {
                sink.Put($"alarm-recovery:rule:{rule.Id}:negative", "恢复死区无效",
                    $"恢复死区 {FormatNumber(rule.RecoverDeadband)} 必须为非负有限数值", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            else if (rule.TagMin is double min && rule.TagMax is double max && max > min && rule.RecoverDeadband >= max - min)
            {
                sink.Put($"alarm-recovery:rule:{rule.Id}:span", "恢复死区超过测点量程",
                    $"恢复死区 {FormatNumber(rule.RecoverDeadband)} 不小于测点量程跨度 {FormatNumber(max - min)}",
                    ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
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
                    sink.Put($"alarm-recovery:rule:{rule.Id}:cross:{maxLow.Id}", "恢复死区与低限交叉",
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
                    sink.Put($"alarm-recovery:rule:{rule.Id}:cross:{minHigh.Id}", "恢复死区与高限交叉",
                        $"低限恢复点 {FormatNumber(rule.Threshold + rule.RecoverDeadband)} 不低于高限 {FormatNumber(minHigh.Threshold)}",
                        ProjectAcceptanceSeverity.Error, "alarmRule", idText, name, RuleLink(rule.Id));
                }
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmRecovery, active.Count, "报警恢复死区与恢复延时配置合理", sink);
    }

    private static ProjectAcceptanceCheckResult AlarmAck(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var alarms = snapshot.Alarms;
        var enabledRules = snapshot.Config.AlarmRules.Count(rule => rule.Enabled && !rule.OutOfService);
        if (alarms.EventsTotal == 0 && enabledRules == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.AlarmAck, "未配置启用的报警规则，也没有报警事件");
        if (alarms.EventsTotal == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.AlarmAck, "尚无报警事件记录，无法验证报警确认流程");
        var activeUnacked = alarms.RecentEvents.Where(evt => evt.EndTs is null && evt.AckTs is null).ToList();
        foreach (var evt in activeUnacked.OrderBy(item => item.StartTs).ThenBy(item => item.Id))
        {
            var responseSec = evt.ResponseTimeSec > 0 ? evt.ResponseTimeSec : 600;
            var ageMs = Math.Max(0, snapshot.CapturedTs - evt.StartTs);
            if (ageMs <= responseSec * 1000L) continue;
            var targetType = evt.RuleId is not null ? "alarmRule" : evt.TagId is not null ? "tag" : "alarmEvent";
            var targetId = evt.RuleId?.ToString(CultureInfo.InvariantCulture)
                ?? evt.TagId?.ToString(CultureInfo.InvariantCulture) ?? evt.Id.ToString(CultureInfo.InvariantCulture);
            var link = evt.RuleId is int ruleId ? RuleLink(ruleId)
                : evt.TagId is int tagId ? TagLink(tagId) : "/alarms";
            sink.Put($"alarm-ack:event:{evt.Id}:overdue", "活动报警超时未确认",
                $"报警“{evt.Message}”启动于 {FormatTime(evt.StartTs)}，已过去 {ageMs / 1000} 秒，超过允许响应时间 {responseSec} 秒",
                ProjectAcceptanceSeverity.Error, targetType, targetId, evt.TagName ?? evt.Message, link);
        }
        var pass = activeUnacked.Count == 0
            ? $"已检查 {alarms.EventsTotal} 条报警事件（已确认 {alarms.EventsAcked} 条），无活动未确认报警"
            : $"活动未确认报警 {activeUnacked.Count} 条，均在允许响应时间内";
        return Check(ProjectAcceptanceRuleCatalog.AlarmAck, alarms.EventsTotal, pass, sink);
    }

    private static ProjectAcceptanceCheckResult AlarmDelay(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var all = snapshot.Config.AlarmRules.OrderBy(rule => rule.Id).ToList();
        if (all.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.AlarmDelay, "尚未配置报警规则");
        foreach (var rule in all)
        {
            var idText = rule.Id.ToString(CultureInfo.InvariantCulture);
            var name = RuleLabel(rule);
            if (rule.DelaySec is < 0 or > 86400)
            {
                sink.Put($"alarm-delay:rule:{rule.Id}:delay", "触发延时无效",
                    $"触发延时 {rule.DelaySec} 秒不在 0–86400 范围", ProjectAcceptanceSeverity.Error,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.ResponseTimeSec <= 0)
            {
                sink.Put($"alarm-delay:rule:{rule.Id}:response-invalid", "允许响应时间无效",
                    $"允许响应时间 {rule.ResponseTimeSec} 秒必须大于 0", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            else if (rule.ResponseTimeSec > 86400)
            {
                sink.Put($"alarm-delay:rule:{rule.Id}:response-too-long", "允许响应时间过长",
                    $"允许响应时间 {rule.ResponseTimeSec} 秒超过 86400 秒", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
            if (rule.Enabled && !rule.OutOfService && rule.DelaySec > rule.ResponseTimeSec && rule.ResponseTimeSec > 0)
            {
                sink.Put($"alarm-delay:rule:{rule.Id}:delay-over-response", "触发延时超过允许响应时间",
                    $"触发延时 {rule.DelaySec} 秒大于允许响应时间 {rule.ResponseTimeSec} 秒", ProjectAcceptanceSeverity.Warning,
                    "alarmRule", idText, name, RuleLink(rule.Id));
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.AlarmDelay, all.Count, "报警触发延时与响应时间配置合理", sink);
    }

    // -----------------------------------------------------------------------
    // 4. 历史：存储、查询、数据缺口
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult HistoryStorage(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var history = snapshot.History;
        const string link = "/trends";
        if (!history.ArchiveRootExists)
        {
            sink.Put("history-storage:root-missing", "历史归档目录不存在", $"历史根目录 {history.ArchiveRoot} 不存在",
                ProjectAcceptanceSeverity.Error, "history", null, history.ArchiveRoot, link);
        }
        if (history.WriterDegraded)
        {
            var since = history.DegradedSinceTs is long ts
                ? $"（自 {FormatTime(ts)} 起）" : "";
            sink.Put("history-storage:degraded", "历史写入器降级", $"历史写入器处于降级状态{since}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史写入器", link);
        }
        if (history.DbWriteFailures > 0)
        {
            sink.Put("history-storage:db-failures", "历史数据库写入失败",
                $"历史数据库累计写入失败 {history.DbWriteFailures} 次", ProjectAcceptanceSeverity.Error,
                "history", null, "历史数据库", link);
        }
        if (history.SpoolWriteFailures > 0)
        {
            sink.Put("history-storage:spool-failures", "历史暂存写入失败",
                $"历史暂存累计写入失败 {history.SpoolWriteFailures} 次", ProjectAcceptanceSeverity.Error,
                "history", null, "历史暂存", link);
        }
        if (history.ArchiveRootExists && history.HistoryDbFiles == 0)
        {
            sink.Put("history-storage:no-db-files", "尚未生成历史库文件",
                "历史归档目录存在，但还没有历史库文件", ProjectAcceptanceSeverity.Warning,
                "history", null, "历史库", link);
        }
        if (!history.Balanced || history.Unaccounted != 0)
        {
            sink.Put("history-storage:unbalanced", "历史记录计数未平账",
                $"已接收记录与已存储/待写入/丢失记录相差 {history.Unaccounted} 条", ProjectAcceptanceSeverity.Warning,
                "history", null, "历史写入器", link);
        }
        if (history.MemoryMaxRecords > 0 && history.PendingMemoryRecords >= history.MemoryMaxRecords * 0.8)
        {
            sink.Put("history-storage:memory-high", "历史内存积压接近上限",
                $"待写入内存记录 {history.PendingMemoryRecords} 条，上限 {history.MemoryMaxRecords} 条",
                ProjectAcceptanceSeverity.Error, "history", null, "历史内存缓冲", link);
        }
        else if (history.PendingMemoryRecords > 0)
        {
            sink.Put("history-storage:memory-pending", "历史内存存在待写入记录",
                $"待写入内存记录 {history.PendingMemoryRecords} 条（{FormatBytes(history.PendingMemoryBytes)}）",
                ProjectAcceptanceSeverity.Warning, "history", null, "历史内存缓冲", link);
        }
        if (history.MemoryMaxBytes > 0 && history.PendingMemoryBytes >= history.MemoryMaxBytes * 0.8)
        {
            sink.Put("history-storage:memory-bytes-high", "历史内存缓冲接近上限",
                $"待写入内存数据 {FormatBytes(history.PendingMemoryBytes)}，上限 {FormatBytes(history.MemoryMaxBytes)}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史内存缓冲", link);
        }
        if (history.SpoolMaxBytes > 0 && history.PendingSpoolBytes >= history.SpoolMaxBytes * 0.8)
        {
            sink.Put("history-storage:spool-high", "历史暂存积压接近上限",
                $"暂存待写入 {FormatBytes(history.PendingSpoolBytes)}，上限 {FormatBytes(history.SpoolMaxBytes)}",
                ProjectAcceptanceSeverity.Error, "history", null, "历史暂存", link);
        }
        else if (history.PendingSpoolBytes > 0)
        {
            sink.Put("history-storage:spool-pending", "历史暂存存在待写入数据",
                $"暂存待写入 {FormatBytes(history.PendingSpoolBytes)}（约 {history.SpoolPendingSamples} 条样本）",
                ProjectAcceptanceSeverity.Warning, "history", null, "历史暂存", link);
        }
        var pass = history.HistoryDbFiles > 0
            ? $"历史归档可用，库文件 {history.HistoryDbFiles} 个（{FormatBytes(history.HistoryDbBytes)}），无积压"
            : "历史归档状态检查完成";
        return Check(ProjectAcceptanceRuleCatalog.HistoryStorage, 3, pass, sink);
    }

    private static ProjectAcceptanceCheckResult HistoryQuery(ProjectAcceptanceSnapshot snapshot)
    {
        var history = snapshot.History;
        if (!history.QueryProbePerformed)
            return NotExecuted(ProjectAcceptanceRuleCatalog.HistoryQuery, "未执行历史查询探针（无可查询测点或历史查询服务不可用）");
        var sink = new Sink();
        const string link = "/trends";
        var timeoutMs = (history.QueryTimeoutSeconds > 0 ? history.QueryTimeoutSeconds : 30) * 1000d;
        if (!history.QueryProbeOk)
        {
            var error = string.IsNullOrWhiteSpace(history.QueryProbeError) ? "历史查询返回失败" : history.QueryProbeError;
            sink.Put("history-query:failed", "历史查询失败", error, ProjectAcceptanceSeverity.Error,
                "history", null, "历史查询", link);
            return Check(ProjectAcceptanceRuleCatalog.HistoryQuery, 1, "历史查询失败", sink);
        }
        if (history.QueryProbeMs > timeoutMs)
        {
            sink.Put("history-query:timeout", "历史查询超过超时阈值",
                $"只读查询探针耗时 {history.QueryProbeMs} ms，超过阈值 {timeoutMs:0} ms", ProjectAcceptanceSeverity.Error,
                "history", null, "历史查询", link);
        }
        else if (history.QueryProbeMs > timeoutMs * 0.8)
        {
            sink.Put("history-query:slow", "历史查询接近超时阈值",
                $"只读查询探针耗时 {history.QueryProbeMs} ms，超过阈值 {timeoutMs:0} ms 的 80%", ProjectAcceptanceSeverity.Warning,
                "history", null, "历史查询", link);
        }
        var pass = $"只读历史查询成功（测点 #{history.QueryProbeTagId}，{history.QueryProbePoints} 个数据点，耗时 {history.QueryProbeMs} ms）";
        return Check(ProjectAcceptanceRuleCatalog.HistoryQuery, 1, pass, sink);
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

    // -----------------------------------------------------------------------
    // 5. HMI：无效绑定、页面加载、控件异常
    // -----------------------------------------------------------------------

    private static bool IsBindingIssue(AcceptanceScreenIssue issue) =>
        string.Equals(issue.Category, ScreenIssueCategories.MissingBinding, StringComparison.Ordinal);

    private static bool IsControlIssue(AcceptanceScreenIssue issue)
    {
        if (issue.Category is ScreenIssueCategories.UnitMismatch or ScreenIssueCategories.NonWritable
            or ScreenIssueCategories.HiddenAction or ScreenIssueCategories.RestrictedNavigation) return true;
        if (IsBindingIssue(issue)) return false;
        return issue.Message.Contains("目标画面", StringComparison.Ordinal)
            || issue.Message.Contains("跳转", StringComparison.Ordinal)
            || issue.Message.Contains("控件", StringComparison.Ordinal);
    }

    private static ProjectAcceptanceCheckResult HmiInvalidBindings(ProjectAcceptanceSnapshot snapshot)
    {
        if (snapshot.Config.Screens.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HmiInvalidBindings, "尚未配置组态画面");
        var sink = new Sink();
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            foreach (var issue in screen.Issues.Where(IsBindingIssue)
                         .OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                sink.Put($"hmi-invalid-bindings:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    "无效绑定", node + issue.Message, ProjectAcceptanceSeverity.Error,
                    "screen", idText, screen.Name, $"/config/screens/{screen.Id}");
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.HmiInvalidBindings, snapshot.Config.Screens.Count,
            "画面图元绑定均有效", sink);
    }

    private static ProjectAcceptanceCheckResult HmiPageLoad(ProjectAcceptanceSnapshot snapshot)
    {
        if (snapshot.Config.Screens.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HmiPageLoad, "尚未配置组态画面");
        var sink = new Sink();
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/screens/{screen.Id}";
            foreach (var issue in screen.Issues.Where(issue => !IsBindingIssue(issue) && !IsControlIssue(issue))
                         .OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                sink.Put($"hmi-page-load:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    issue.Severity == ProjectAcceptanceSeverity.Warning ? "画面加载提示" : "页面加载异常",
                    node + issue.Message,
                    issue.Severity == ProjectAcceptanceSeverity.Warning ? ProjectAcceptanceSeverity.Warning : ProjectAcceptanceSeverity.Error,
                    "screen", idText, screen.Name, link);
            }
            if (screen.Published && screen.DraftDirty)
            {
                sink.Put($"hmi-page-load:screen:{screen.Id}:draft-dirty", "画面存在未发布修改",
                    "已发布画面之后又修改了草稿，尚未重新发布", ProjectAcceptanceSeverity.Warning,
                    "screen", idText, screen.Name, link);
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.HmiPageLoad, snapshot.Config.Screens.Count,
            $"已检查 {snapshot.Config.Screens.Count} 个画面，页面可正常加载", sink);
    }

    private static ProjectAcceptanceCheckResult HmiControlAnomalies(ProjectAcceptanceSnapshot snapshot)
    {
        if (snapshot.Config.Screens.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HmiControlAnomalies, "尚未配置组态画面");
        var sink = new Sink();
        var examined = 0;
        foreach (var screen in snapshot.Config.Screens.OrderBy(screen => screen.Id))
        {
            examined += screen.NodeCount;
            var idText = screen.Id.ToString(CultureInfo.InvariantCulture);
            foreach (var issue in screen.Issues.Where(IsControlIssue)
                         .OrderBy(issue => issue.NodeId, StringComparer.Ordinal).ThenBy(issue => issue.Message, StringComparer.Ordinal))
            {
                var node = string.IsNullOrWhiteSpace(issue.NodeId) ? "" : $"图元 {issue.NodeId}：";
                sink.Put($"hmi-control-anomalies:screen:{screen.Id}:node:{issue.NodeId}:{issue.Message}",
                    issue.Severity == ProjectAcceptanceSeverity.Warning ? "控件检查提示" : "控件异常", node + issue.Message,
                    issue.Severity == ProjectAcceptanceSeverity.Warning ? ProjectAcceptanceSeverity.Warning : ProjectAcceptanceSeverity.Error,
                    "screen", idText, screen.Name, $"/config/screens/{screen.Id}");
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.HmiControlAnomalies, examined, "画面控件配置正常", sink);
    }

    // -----------------------------------------------------------------------
    // 6. 控制：权限、联锁、反馈、审计
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult ControlPermission(ProjectAcceptanceSnapshot snapshot)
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
                sink.Put($"control-permission:role:{role.Id}:duplicate-name", "角色名称重复",
                    $"角色名称“{group.Key}”出现多次", ProjectAcceptanceSeverity.Warning,
                    "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
            }
        }
        foreach (var role in snapshot.Config.Roles.OrderBy(role => role.Id))
        {
            if (role.Permissions.Count == 0)
            {
                sink.Put($"control-permission:role:{role.Id}:no-permissions", "角色未分配权限",
                    $"角色“{role.Name}”没有任何权限", ProjectAcceptanceSeverity.Warning,
                    "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
            }
        }
        foreach (var assignment in snapshot.Config.RoleAssignments.OrderBy(item => item.Id))
        {
            if (!users.ContainsKey(assignment.UserId))
            {
                sink.Put($"control-permission:assignment:{assignment.Id}:user", "角色分配指向不存在的用户",
                    $"分配记录 #{assignment.Id} 指向的用户 #{assignment.UserId} 不存在", ProjectAcceptanceSeverity.Error,
                    "role", assignment.RoleId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=access");
            }
            if (!roles.ContainsKey(assignment.RoleId))
            {
                sink.Put($"control-permission:assignment:{assignment.Id}:role", "角色分配指向不存在的角色",
                    $"分配记录 #{assignment.Id} 指向的角色 #{assignment.RoleId} 不存在", ProjectAcceptanceSeverity.Error,
                    "user", assignment.UserId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=users");
            }
            if (assignment.AreaId is int areaId && !areas.ContainsKey(areaId))
            {
                sink.Put($"control-permission:assignment:{assignment.Id}:area", "角色分配指向不存在的区域",
                    $"分配记录 #{assignment.Id} 指向的区域 #{areaId} 不存在", ProjectAcceptanceSeverity.Error,
                    "user", assignment.UserId.ToString(CultureInfo.InvariantCulture), null, "/system?tab=access");
            }
        }
        if (!snapshot.Config.Users.Any(user => user.Enabled && user.Role == "Admin"))
        {
            sink.Put("control-permission:no-admin", "缺少可用的管理员账号",
                "没有启用状态的内置管理员（Admin）账号", ProjectAcceptanceSeverity.Error,
                "user", null, "管理员账号", "/system?tab=users");
        }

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
                sink.Put($"control-permission:user:{user.Id}:disabled-assignment", "停用账号仍保留角色分配",
                    $"停用账号“{user.UserName}”仍持有 {assignments.Count} 条角色分配", ProjectAcceptanceSeverity.Warning,
                    "user", idText, name, "/system?tab=users");
            }
            if (user.Enabled && user.MustChangePassword)
            {
                sink.Put($"control-permission:user:{user.Id}:must-change-password", "账号仍使用初始口令",
                    $"账号“{user.UserName}”尚未完成首次登录强制改密", ProjectAcceptanceSeverity.Warning,
                    "user", idText, name, "/system?tab=users");
            }
            if (user.Enabled && user.Role == "Viewer")
            {
                foreach (var role in assignedRoles.Where(role => role.Permissions.Any(elevated.Contains)))
                {
                    sink.Put($"control-permission:user:{user.Id}:viewer-role:{role.Id}", "查看员账号被授予高权限角色",
                        $"查看员“{user.UserName}”被授予包含 {string.Join("、", role.Permissions.Where(elevated.Contains))} 的角色“{role.Name}”",
                        ProjectAcceptanceSeverity.Warning, "user", idText, name, "/system?tab=users");
                }
            }
            if (user.Enabled && user.Role == "Operator")
            {
                foreach (var role in assignedRoles.Where(role => role.Permissions.Any(permission => permission is "Configure" or "ManageUsers" or "System")))
                {
                    sink.Put($"control-permission:user:{user.Id}:operator-role:{role.Id}", "操作员账号被授予配置或系统权限",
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
            sink.Put($"control-permission:assignment:{assignment.Id}:area-scope", "区域级授予系统管理权限无效",
                $"角色“{role.Name}”包含 {string.Join("、", scoped)}，仅全局授予才生效（区域 #{assignment.AreaId} 的分配不会生效）",
                ProjectAcceptanceSeverity.Warning, "role", role.Id.ToString(CultureInfo.InvariantCulture), role.Name, "/system?tab=access");
        }
        var examined = snapshot.Config.Users.Count + snapshot.Config.RoleAssignments.Count
            + snapshot.Config.Roles.Count + snapshot.Config.Areas.Count;
        return Check(ProjectAcceptanceRuleCatalog.ControlPermission, examined, "用户权限与角色配置正常", sink);
    }

    private static ProjectAcceptanceCheckResult ControlInterlock(ProjectAcceptanceSnapshot snapshot)
    {
        var runtime = snapshot.Runtime;
        var controlPoints = snapshot.Config.ControlPoints;
        if (controlPoints.Count == 0 && runtime.Lockouts.Count == 0 && runtime.LocalControlStates.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.ControlInterlock, "未配置控制点与联锁条件");
        var sink = new Sink();
        const string link = "/control";
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        foreach (var point in controlPoints.OrderBy(item => item.Id))
        {
            var tagName = tags.TryGetValue(point.TagId, out var tag) ? tag.Name : $"测点 #{point.TagId}";
            if (point.LimitMin is double min && point.LimitMax is double max && min > max)
            {
                sink.Put($"control-interlock:point:{point.Id}:limits", "控制点上下限颠倒",
                    $"测点“{tagName}”#{point.TagId} 的控制点下限 {FormatNumber(min)} 大于上限 {FormatNumber(max)}",
                    ProjectAcceptanceSeverity.Error, "tag", point.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
            }
            if (point.MaxStep is double step && step <= 0)
            {
                sink.Put($"control-interlock:point:{point.Id}:max-step", "控制点最大步长无效",
                    $"测点“{tagName}”#{point.TagId} 的最大步长 {FormatNumber(step)} 必须大于 0",
                    ProjectAcceptanceSeverity.Warning, "tag", point.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
            }
        }
        foreach (var lockout in runtime.Lockouts.OrderBy(item => item.PlacedTs).ThenBy(item => item.Id))
        {
            var target = lockout.DeviceId is int deviceId ? $"设备 #{deviceId}" : $"测点 #{lockout.TagId}";
            var kindText = lockout.Kind == "NoOperate" ? "禁止操作牌" : "检修牌";
            sink.Put($"control-interlock:lockout:{lockout.Id}", "存在未摘除的操作挂牌",
                $"{target} 挂有{kindText}：{lockout.Reason}（挂牌人 {lockout.PlacedBy}，{FormatTime(lockout.PlacedTs)}）",
                ProjectAcceptanceSeverity.Warning, lockout.DeviceId is not null ? "device" : "tag",
                (lockout.DeviceId ?? lockout.TagId)?.ToString(CultureInfo.InvariantCulture), target, link);
        }
        foreach (var state in runtime.LocalControlStates.OrderBy(item => item.DeviceId))
        {
            sink.Put($"control-interlock:local-mode:device:{state.DeviceId}", "设备处于就地控制状态",
                $"设备 #{state.DeviceId} 控制权在就地：{state.Reason}（{state.ChangedBy}，{FormatTime(state.ChangedTs)}）",
                ProjectAcceptanceSeverity.Warning, "device", state.DeviceId.ToString(CultureInfo.InvariantCulture),
                $"设备 #{state.DeviceId}", link);
        }
        var examined = controlPoints.Count + runtime.Lockouts.Count + runtime.LocalControlStates.Count;
        return Check(ProjectAcceptanceRuleCatalog.ControlInterlock, examined, "控制联锁、许可与挂牌状态正常", sink);
    }

    private static ProjectAcceptanceCheckResult ControlFeedback(ProjectAcceptanceSnapshot snapshot)
    {
        var runtime = snapshot.Runtime;
        var controlPoints = snapshot.Config.ControlPoints;
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        var examined = controlPoints.Count + runtime.ControlRequests.Count + runtime.LocalCommands.Count
            + runtime.GatewayCommands.Count + runtime.SequenceRuns.Count + runtime.RecipeDownloads.Count + runtime.MomentaryLeases.Count;
        if (examined == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.ControlFeedback, "未配置控制点，也没有控制运行记录");
        var sink = new Sink();
        const string link = "/control";

        foreach (var point in controlPoints.OrderBy(item => item.Id))
        {
            var tagName = tags.TryGetValue(point.TagId, out var tag) ? tag.Name : $"测点 #{point.TagId}";
            if (point.FeedbackTimeoutMs < 0)
            {
                sink.Put($"control-feedback:point:{point.Id}:timeout-negative", "控制反馈超时为负数",
                    $"测点“{tagName}”#{point.TagId} 的反馈超时 {point.FeedbackTimeoutMs} ms 无效",
                    ProjectAcceptanceSeverity.Warning, "tag", point.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
            }
            else if (!string.IsNullOrWhiteSpace(point.FeedbackExpression) && point.FeedbackTimeoutMs == 0)
            {
                sink.Put($"control-feedback:point:{point.Id}:timeout-zero", "控制反馈未设置超时",
                    $"测点“{tagName}”#{point.TagId} 配置了反馈表达式但超时为 0 ms",
                    ProjectAcceptanceSeverity.Warning, "tag", point.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
            }
        }
        foreach (var request in runtime.ControlRequests.OrderBy(item => item.RequestedTs).ThenBy(item => item.Id))
        {
            var expired = request.ExpiresTs <= snapshot.CapturedTs;
            var severity = request.Status == "Executing" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var details = request.Kind == "sequence" ? $"顺控 #{request.SequenceId}" : request.TagId is int tagId ? $"测点 #{tagId}" : "控制请求";
            var stateText = expired ? "已过期但未清理" : "等待处理或执行中";
            sink.Put($"control-feedback:request:{request.Id:N}", request.Status == "Executing" ? "控制请求执行中未收尾" : "待复核控制请求未完成",
                $"{details}（{request.Kind}），由 {request.RequestedBy} 于 {FormatTime(request.RequestedTs)} 发起，状态 {request.Status}，{stateText}",
                severity, request.TagId is int id ? "tag" : "control",
                request.TagId?.ToString(CultureInfo.InvariantCulture) ?? request.SequenceId?.ToString(CultureInfo.InvariantCulture),
                request.TagId is int tid && tags.TryGetValue(tid, out var reqTag) ? reqTag.Name : details, link);
        }
        foreach (var command in runtime.LocalCommands.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (command.State is not ("Running" or "Pending" or "Unknown")) continue;
            var title = command.State == "Unknown" ? "本机控制命令结果未知" : "本机控制命令未完成";
            var tagName = tags.TryGetValue(command.TagId, out var tag) ? tag.Name : $"测点 #{command.TagId}";
            sink.Put($"control-feedback:local:{command.Id:N}", title,
                $"设备 #{command.DeviceId} 的测点“{tagName}”#{command.TagId} 命令状态 {command.State}，创建于 {FormatTime(command.CreatedTs)}",
                ProjectAcceptanceSeverity.Error, "tag", command.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
        }
        foreach (var command in runtime.GatewayCommands.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (command.State is not ("Queued" or "Reserved" or "Authorized")) continue;
            var severity = command.State == "Authorized" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var tagName = tags.TryGetValue(command.TagId, out var tag) ? tag.Name : $"测点 #{command.TagId}";
            sink.Put($"control-feedback:gateway:{command.Id:N}", "网关控制命令未完成",
                $"网关 #{command.GatewayId} 设备 #{command.DeviceId} 测点“{tagName}”#{command.TagId} 命令状态 {command.State}，创建于 {FormatTime(command.CreatedTs)}",
                severity, "tag", command.TagId.ToString(CultureInfo.InvariantCulture), tagName, link);
        }
        foreach (var run in runtime.SequenceRuns.OrderBy(item => item.StartedTs).ThenBy(item => item.Id))
        {
            if (run.Status != "Running") continue;
            sink.Put($"control-feedback:sequence-run:{run.Id}", "顺控仍在运行",
                $"顺控“{run.SequenceName}”自 {FormatTime(run.StartedTs)} 起运行中", ProjectAcceptanceSeverity.Error,
                "control", run.SequenceId.ToString(CultureInfo.InvariantCulture), run.SequenceName, link);
        }
        foreach (var download in runtime.RecipeDownloads.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            if (download.Status is not ("Pending" or "Running")) continue;
            var severity = download.Status == "Running" ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            sink.Put($"control-feedback:recipe:{download.Id}", "配方下发未完成",
                $"配方“{download.RecipeName}”下发状态 {download.Status}，创建于 {FormatTime(download.CreatedTs)}",
                severity, "control", download.Id.ToString(CultureInfo.InvariantCulture), download.RecipeName, "/recipes");
        }
        foreach (var lease in runtime.MomentaryLeases.OrderBy(item => item.CreatedTs).ThenBy(item => item.Id))
        {
            var overdue = lease.State == "Starting"
                ? snapshot.CapturedTs > lease.StartDeadlineTs
                : snapshot.CapturedTs > lease.ExpiresTs;
            var severity = overdue ? ProjectAcceptanceSeverity.Error : ProjectAcceptanceSeverity.Warning;
            var title = overdue ? "点动租约过期未释放" : "点动租约仍在保持中";
            var detail = $"测点“{lease.TagName}”#{lease.TagId}（{lease.Kind}，{lease.State}），操作人 {lease.UserName}，" +
                         $"创建于 {FormatTime(lease.CreatedTs)}，过期时间 {FormatTime(lease.ExpiresTs)}";
            sink.Put($"control-feedback:lease:{lease.Id:N}", title, detail, severity,
                "tag", lease.TagId.ToString(CultureInfo.InvariantCulture), lease.TagName, link);
        }
        return Check(ProjectAcceptanceRuleCatalog.ControlFeedback, examined, "控制反馈配置与执行状态正常", sink);
    }

    private static ProjectAcceptanceCheckResult ControlAudit(ProjectAcceptanceSnapshot snapshot)
    {
        var audit = snapshot.Audit;
        if (!audit.Available)
            return NotExecuted(ProjectAcceptanceRuleCatalog.ControlAudit, "审计发件箱状态不可用，无法验证控制审计链路");
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (audit.DeadLetterCount > 0)
        {
            sink.Put("control-audit:dead-letters", "审计发件箱存在损坏隔离记录",
                $"隔离区有 {audit.DeadLetterCount} 条损坏审计记录尚未修复重放", ProjectAcceptanceSeverity.Error,
                "audit", null, "审计发件箱", link);
        }
        if (audit.ConsecutiveFailures >= 2)
        {
            var error = string.IsNullOrWhiteSpace(audit.LastError) ? "未知错误" : audit.LastError;
            sink.Put("control-audit:delivery-failed", "审计投递连续失败",
                $"审计发件箱投递连续失败 {audit.ConsecutiveFailures} 次，最近错误：{error}", ProjectAcceptanceSeverity.Error,
                "audit", null, "审计发件箱", link);
        }
        if (audit.PendingCount > 0)
        {
            var age = audit.OldestPendingTs > 0
                ? Math.Max(0, snapshot.CapturedTs - audit.OldestPendingTs) / 1000 : 0;
            sink.Put("control-audit:pending", "审计发件箱存在积压",
                $"发件箱积压 {audit.PendingCount} 条，最老一条已等待 {age} 秒", ProjectAcceptanceSeverity.Warning,
                "audit", null, "审计发件箱", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.ControlAudit, 1,
            $"审计发件箱投递正常，最近控制审计记录 {audit.RecentControlLogs} 条", sink);
    }

    // -----------------------------------------------------------------------
    // 7. 网关：离线缓存、断线恢复
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult GatewayOfflineCache(ProjectAcceptanceSnapshot snapshot)
    {
        var enabled = snapshot.Gateways.Gateways.Where(gateway => gateway.Enabled).OrderBy(gateway => gateway.Id).ToList();
        if (enabled.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.GatewayOfflineCache, "未配置已启用的采集网关");
        var sink = new Sink();
        foreach (var gateway in enabled)
        {
            var idText = gateway.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/gateways?focus={gateway.Id}";
            var gatewayText = gateway.Error;
            var reportedText = gateway.ReportedError;
            var inboxText = gateway.InboxError;
            if (!string.IsNullOrWhiteSpace(gatewayText))
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:error", "网关通信错误", gatewayText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (!string.IsNullOrWhiteSpace(reportedText))
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:reported-error", "网关上报错误", reportedText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (!string.IsNullOrWhiteSpace(inboxText))
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:inbox-error", "网关收件箱处理错误", inboxText,
                    ProjectAcceptanceSeverity.Error, "gateway", idText, gateway.Name, link);
            }
            if (gateway.DeadLetterBatches > 0)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:dead-letters", "存在死信批次",
                    $"死信批次 {gateway.DeadLetterBatches} 个（{FormatBytes(gateway.DeadLetterBytes)}）", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.StorageLevel == "Full")
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:storage-full", "网关缓存已满",
                    $"待传 {FormatBytes(gateway.PendingBytes)}，{string.Join("；", gateway.StorageReasons)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            else if (gateway.StorageLevel == "Warning")
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:storage-warning", "网关缓存水位告警",
                    $"待传 {FormatBytes(gateway.PendingBytes)}，{string.Join("；", gateway.StorageReasons)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.HasActivePause)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:storage-paused", "网关存储处于暂停区间",
                    "网关本地存储暂停，期间采集批次无法落盘", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.StorageDiskFreeBytes is long free && gateway.StorageDiskReserveBytes is long reserve && reserve > 0 && free <= reserve)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:disk-reserve", "网关磁盘余量低于保留空间",
                    $"磁盘剩余 {FormatBytes(free)}，低于保留空间 {FormatBytes(reserve)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.OldestPendingTs is long oldest && oldest > 0)
            {
                var ageMs = Math.Max(0, snapshot.CapturedTs - oldest);
                if (ageMs >= 3600000)
                {
                    sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:pending-old", "网关待传数据积压超过 1 小时",
                        $"最早待传批次生成于 {FormatTime(oldest)}（已 {ageMs / 60000.0:0.0} 分钟）", ProjectAcceptanceSeverity.Error,
                        "gateway", idText, gateway.Name, link);
                }
                else if (ageMs >= 600000 && gateway.PendingBatches > 0)
                {
                    sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:pending-aging", "网关待传数据积压",
                        $"待传 {gateway.PendingBatches} 批 / {FormatBytes(gateway.PendingBytes)}，最早批次已等待 {ageMs / 60000.0:0.0} 分钟",
                        ProjectAcceptanceSeverity.Warning, "gateway", idText, gateway.Name, link);
                }
            }
            else if (gateway.PendingBatches > 0)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:pending", "存在待传批次",
                    $"待传 {gateway.PendingBatches} 批 / {FormatBytes(gateway.PendingBytes)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.InboxBatches > 0)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:inbox", "服务端收件箱存在待处理批次",
                    $"待处理 {gateway.InboxBatches} 批 / {FormatBytes(gateway.InboxBytes)}", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            if (gateway.HealthFacets.Count == 0)
            {
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:no-health", "网关尚未上报健康五态",
                    "网关心跳中没有健康状态数据", ProjectAcceptanceSeverity.Warning,
                    "gateway", idText, gateway.Name, link);
            }
            foreach (var facet in gateway.HealthFacets.Where(facet => !facet.Ok))
            {
                var indicator = string.IsNullOrWhiteSpace(facet.Detail) ? "未通过" : facet.Detail!;
                sink.Put($"gateway-offline-cache:gateway:{gateway.Id}:health:{facet.Name}", "网关健康检查未通过",
                    $"{facet.Name}：{indicator}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.GatewayOfflineCache, enabled.Count, "网关离线缓存与上传状态正常", sink);
    }

    private static ProjectAcceptanceCheckResult GatewayReconnect(ProjectAcceptanceSnapshot snapshot)
    {
        var enabled = snapshot.Gateways.Gateways.Where(gateway => gateway.Enabled).OrderBy(gateway => gateway.Id).ToList();
        if (enabled.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.GatewayReconnect, "未配置已启用的采集网关");
        var sink = new Sink();
        foreach (var gateway in enabled)
        {
            var idText = gateway.Id.ToString(CultureInfo.InvariantCulture);
            var link = $"/config/gateways?focus={gateway.Id}";
            if (!gateway.Connected)
            {
                var seen = gateway.LastSeenTs > 0 ? $"，最近心跳 {FormatTime(gateway.LastSeenTs)}" : "";
                sink.Put($"gateway-reconnect:gateway:{gateway.Id}:offline", "采集网关未连接",
                    $"网关“{gateway.Name}”当前未连接{seen}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
                continue;
            }
            if (gateway.LeaseUntilTs > 0 && gateway.LeaseUntilTs < snapshot.CapturedTs)
            {
                sink.Put($"gateway-reconnect:gateway:{gateway.Id}:lease-expired", "网关心跳租约已过期",
                    $"网关“{gateway.Name}”心跳租约已于 {FormatTime(gateway.LeaseUntilTs)} 过期", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            if (string.IsNullOrWhiteSpace(gateway.CurrentRevision))
            {
                sink.Put($"gateway-reconnect:gateway:{gateway.Id}:no-revision", "网关缺少当前配置版本",
                    $"网关“{gateway.Name}”尚未生成配置版本", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
            else if (!gateway.ConfigurationConfirmed || !string.Equals(gateway.AppliedRevision, gateway.CurrentRevision, StringComparison.Ordinal))
            {
                var applied = string.IsNullOrWhiteSpace(gateway.AppliedRevision) ? "未确认" : ShortRevision(gateway.AppliedRevision);
                sink.Put($"gateway-reconnect:gateway:{gateway.Id}:revision-mismatch", "网关配置版本未生效",
                    $"已应用版本 {applied}，当前配置版本 {ShortRevision(gateway.CurrentRevision)}", ProjectAcceptanceSeverity.Error,
                    "gateway", idText, gateway.Name, link);
            }
        }
        return Check(ProjectAcceptanceRuleCatalog.GatewayReconnect, enabled.Count,
            $"已启用网关 {enabled.Count} 个，在线且配置版本一致", sink);
    }

    // -----------------------------------------------------------------------
    // 8. 主备：同步、接管、写入隔离
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult HaSync(ProjectAcceptanceSnapshot snapshot)
    {
        var ha = snapshot.Ha;
        if (!ha.Enabled)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HaSync, "单机部署，未启用主备");
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (!string.IsNullOrWhiteSpace(ha.ReplicationError))
        {
            sink.Put("ha-sync:replication-error", "主备复制错误", ha.ReplicationError!,
                ProjectAcceptanceSeverity.Error, "ha", ha.NodeId, "主备复制", link);
        }
        if (ha.RuntimeRowsBehind > 1000)
        {
            sink.Put("ha-sync:runtime-behind-high", "运行库复制严重落后",
                $"运行库落后 {ha.RuntimeRowsBehind} 行", ProjectAcceptanceSeverity.Error, "ha", ha.NodeId, "运行库复制", link);
        }
        else if (ha.RuntimeRowsBehind > 0)
        {
            sink.Put("ha-sync:runtime-behind", "运行库复制落后",
                $"运行库落后 {ha.RuntimeRowsBehind} 行", ProjectAcceptanceSeverity.Warning, "ha", ha.NodeId, "运行库复制", link);
        }
        if (ha.HistoryRowsBehind > 10000)
        {
            sink.Put("ha-sync:history-behind-high", "历史库复制严重落后",
                $"历史库落后 {ha.HistoryRowsBehind} 行", ProjectAcceptanceSeverity.Error, "ha", ha.NodeId, "历史库复制", link);
        }
        else if (ha.HistoryRowsBehind > 0)
        {
            sink.Put("ha-sync:history-behind", "历史库复制落后",
                $"历史库落后 {ha.HistoryRowsBehind} 行", ProjectAcceptanceSeverity.Warning, "ha", ha.NodeId, "历史库复制", link);
        }
        if (ha.RuntimeAgeMs is > 60000)
        {
            sink.Put("ha-sync:runtime-stale", "运行库同步超时",
                $"距最近一次运行库同步已 {ha.RuntimeAgeMs / 1000} 秒", ProjectAcceptanceSeverity.Warning,
                "ha", ha.NodeId, "运行库复制", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.HaSync, 1,
            $"主备同步正常（历史落后 {ha.HistoryRowsBehind} 行，运行库落后 {ha.RuntimeRowsBehind} 行）", sink);
    }

    private static ProjectAcceptanceCheckResult HaTakeover(ProjectAcceptanceSnapshot snapshot)
    {
        var ha = snapshot.Ha;
        if (!ha.Enabled)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HaTakeover, "单机部署，未启用主备");
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (!string.IsNullOrWhiteSpace(ha.WitnessError))
        {
            sink.Put("ha-takeover:witness-error", "主备仲裁不可用", ha.WitnessError!,
                ProjectAcceptanceSeverity.Warning, "ha", ha.NodeId, "主备仲裁", link);
        }
        if (!ha.Qualified)
        {
            sink.Put("ha-takeover:unqualified", "主机资格未通过",
                string.IsNullOrWhiteSpace(ha.QualificationReason) ? "当前节点不满足主机资格" : ha.QualificationReason,
                ProjectAcceptanceSeverity.Error, "ha", ha.NodeId, "主机资格", link);
        }
        if (ha.TakeoverCount == 0)
        {
            if (sink.Items.Count > 0) return Check(ProjectAcceptanceRuleCatalog.HaTakeover, 1, "主备接管配置存在异常", sink);
            return NotExecuted(ProjectAcceptanceRuleCatalog.HaTakeover, "尚无接管记录，无法验证接管流程");
        }
        var last = ha.LastTakeoverTs is long ts ? $"最近接管于 {FormatTime(ts)}" : "已有接管记录";
        return Check(ProjectAcceptanceRuleCatalog.HaTakeover, ha.TakeoverCount, $"接管记录 {ha.TakeoverCount} 次，{last}", sink);
    }

    private static ProjectAcceptanceCheckResult HaWriteIsolation(ProjectAcceptanceSnapshot snapshot)
    {
        var ha = snapshot.Ha;
        if (!ha.Enabled)
            return NotApplicable(ProjectAcceptanceRuleCatalog.HaWriteIsolation, "单机部署，未启用主备");
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (ha.Primary)
        {
            if (!ha.ControlAllowed)
            {
                sink.Put("ha-write-isolation:primary-control-denied", "主机控制许可未开放",
                    string.IsNullOrWhiteSpace(ha.ControlReason) ? "主机当前不允许下发控制" : ha.ControlReason,
                    ProjectAcceptanceSeverity.Error, "ha", ha.NodeId, "主备节点", link);
            }
            if (!ha.RuntimeSessionsTrusted)
            {
                sink.Put("ha-write-isolation:sessions-untrusted", "接管后监视会话未确认对齐",
                    "运行时监视会话尚未对齐，主机已暂停控制下发", ProjectAcceptanceSeverity.Error,
                    "ha", ha.NodeId, "主备节点", link);
            }
            return Check(ProjectAcceptanceRuleCatalog.HaWriteIsolation, 1, "主机控制许可正常，监视会话可信", sink);
        }
        if (ha.ControlAllowed)
        {
            sink.Put("ha-write-isolation:standby-control-allowed", "备机允许控制，写入隔离失效",
                "备机不应允许下发控制或写入运行库", ProjectAcceptanceSeverity.Error,
                "ha", ha.NodeId, "主备节点", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.HaWriteIsolation, 1, "备机只读，写入隔离有效", sink);
    }

    // -----------------------------------------------------------------------
    // 9. 数据库：容量、备份、恢复
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult DatabaseCapacity(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var db = snapshot.Database;
        const string link = "/system?tab=health";
        var warnGb = db.DiskFreeWarnGb > 0 ? db.DiskFreeWarnGb : 5;
        var checkedRoots = new List<string>();
        foreach (var (label, root, total, free) in new[]
                 {
                     ("数据目录", db.DataDiskRoot, db.DataDiskTotalBytes, db.DataDiskFreeBytes),
                     ("历史目录", db.HistoryDiskRoot, db.HistoryDiskTotalBytes, db.HistoryDiskFreeBytes)
                 })
        {
            if (string.IsNullOrWhiteSpace(root) || checkedRoots.Contains(root, StringComparer.OrdinalIgnoreCase)) continue;
            checkedRoots.Add(root);
            var freeGb = free / Gigabyte;
            if (total <= 0)
            {
                sink.Put($"database-capacity:{root}:unknown", "无法读取磁盘容量", $"磁盘 {root} 容量信息不可用",
                    ProjectAcceptanceSeverity.Warning, "database", "capacity", label, link);
                continue;
            }
            if (freeGb < warnGb)
            {
                sink.Put($"database-capacity:{root}:low", "磁盘剩余空间不足",
                    $"{label}（{root}）剩余 {freeGb:0.0} GB，低于告警阈值 {warnGb:0.0} GB",
                    ProjectAcceptanceSeverity.Error, "database", "capacity", label, link);
            }
            else if (freeGb < warnGb * 1.5)
            {
                sink.Put($"database-capacity:{root}:tight", "磁盘剩余空间偏紧",
                    $"{label}（{root}）剩余 {freeGb:0.0} GB，接近告警阈值 {warnGb:0.0} GB",
                    ProjectAcceptanceSeverity.Warning, "database", "capacity", label, link);
            }
        }
        if (db.HistorySizeWarnGb > 0 && db.HistoryDbBytes > 0)
        {
            var sizeGb = db.HistoryDbBytes / Gigabyte;
            if (sizeGb > db.HistorySizeWarnGb)
            {
                sink.Put("database-capacity:history-size", "历史库容量超过阈值",
                    $"历史库 {sizeGb:0.0} GB，超过阈值 {db.HistorySizeWarnGb:0.0} GB",
                    ProjectAcceptanceSeverity.Warning, "database", "history", "历史库", link);
            }
        }
        var pass = $"数据库总大小 {FormatBytes(db.TotalBytes)}（配置库 {FormatBytes(db.ConfigDbBytes)}，运行库 {FormatBytes(db.RuntimeDbBytes)}，历史库 {FormatBytes(db.HistoryDbBytes)}）";
        return Check(ProjectAcceptanceRuleCatalog.DatabaseCapacity, Math.Max(checkedRoots.Count, 1) + 1, pass, sink);
    }

    private static ProjectAcceptanceCheckResult DatabaseBackup(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var backup = snapshot.Backup;
        const string link = "/system?tab=health";
        if (string.IsNullOrWhiteSpace(backup.LatestBackupFileName) || backup.LatestBackupTs is not long latestTs)
        {
            sink.Put("database-backup:none", "尚未生成完整备份", "没有找到任何完整备份文件", ProjectAcceptanceSeverity.Error,
                "backup", null, "数据备份", link);
            return Check(ProjectAcceptanceRuleCatalog.DatabaseBackup, 1, "已有完整备份", sink);
        }
        var ageHours = Math.Max(0, (snapshot.CapturedTs - latestTs) / 3600000d);
        var interval = backup.FullBackupIntervalHours;
        if (interval > 0 && ageHours > interval)
        {
            sink.Put("database-backup:stale", "最近备份已超过备份周期",
                $"最近备份 {backup.LatestBackupFileName} 生成于 {FormatTime(latestTs)}，已过去 {ageHours:0.0} 小时，超过周期 {interval} 小时",
                ProjectAcceptanceSeverity.Error, "backup", null, backup.LatestBackupFileName, link);
        }
        else if (interval > 0 && ageHours > interval * 0.8)
        {
            sink.Put("database-backup:due", "备份即将超过备份周期",
                $"最近备份 {backup.LatestBackupFileName} 已过去 {ageHours:0.0} 小时，接近周期 {interval} 小时",
                ProjectAcceptanceSeverity.Warning, "backup", null, backup.LatestBackupFileName, link);
        }
        if (interval <= 0)
        {
            sink.Put("database-backup:schedule-off", "未启用定时完整备份",
                "FullBackupIntervalHours 为 0，不会自动生成新的完整备份", ProjectAcceptanceSeverity.Warning,
                "backup", null, "备份计划", link);
        }
        if (backup.HasLatestRun && !backup.LatestRunOk)
        {
            var runText = backup.LatestRunError;
            var runDetail = string.IsNullOrWhiteSpace(runText) ? "备份任务返回失败" : runText;
            sink.Put("database-backup:last-run-failed", "最近一次备份执行失败",
                $"最近一次备份任务失败：{runDetail}", ProjectAcceptanceSeverity.Error,
                "backup", null, "备份任务", link);
        }
        var pass = $"最近备份 {backup.LatestBackupFileName}（{ageHours:0.0} 小时前，{FormatBytes(backup.LatestBackupBytes)}）";
        return Check(ProjectAcceptanceRuleCatalog.DatabaseBackup, 1, pass, sink);
    }

    private static ProjectAcceptanceCheckResult DatabaseRestore(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var backup = snapshot.Backup;
        const string link = "/system?tab=health";
        if (!backup.BackupDrillEnabled)
        {
            sink.Put("database-restore:drill-disabled", "未启用备份恢复演练",
                "BackupDrillEnabled 为 false，备份不会自动做恢复验证", ProjectAcceptanceSeverity.Warning,
                "backup", null, "恢复演练", link);
        }
        if (string.IsNullOrWhiteSpace(backup.LatestBackupFileName))
        {
            sink.Put("database-restore:no-backup", "无备份恢复验证记录", "没有可验证的完整备份", ProjectAcceptanceSeverity.Error,
                "backup", null, "数据备份", link);
        }
        else if (!backup.LatestBackupDrillRecorded)
        {
            sink.Put("database-restore:missing", "最近备份缺少恢复验证记录",
                $"备份 {backup.LatestBackupFileName} 没有对应的恢复演练记录", ProjectAcceptanceSeverity.Error,
                "backup", null, backup.LatestBackupFileName, link);
        }
        else if (!backup.LatestBackupDrillOk)
        {
            var problems = backup.LatestBackupDrillProblems.Count == 0
                ? "恢复演练未通过" : string.Join("；", backup.LatestBackupDrillProblems);
            sink.Put("database-restore:failed", "最近备份恢复验证未通过",
                $"备份 {backup.LatestBackupFileName} 的恢复演练失败：{problems}", ProjectAcceptanceSeverity.Error,
                "backup", null, backup.LatestBackupFileName, link);
        }
        var pass = backup.LatestBackupDrillTs is long ts
            ? $"最近备份 {backup.LatestBackupFileName} 已通过恢复验证（{FormatTime(ts)}）"
            : "最近备份已通过恢复验证";
        return Check(ProjectAcceptanceRuleCatalog.DatabaseRestore, 1, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 10. 性能：CPU、内存、延迟
    // -----------------------------------------------------------------------

    private static ProjectAcceptanceCheckResult PerformanceCpu(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var cpu = snapshot.System.CpuPercent;
        const string link = "/system?tab=health";
        if (cpu > 90)
        {
            sink.Put("perf-cpu:high", "CPU 占用过高", $"服务进程 CPU 占用 {cpu:0.0}%，超过 90%",
                ProjectAcceptanceSeverity.Error, "system", null, "CPU", link);
        }
        else if (cpu > 75)
        {
            sink.Put("perf-cpu:warn", "CPU 占用偏高", $"服务进程 CPU 占用 {cpu:0.0}%，超过 75%",
                ProjectAcceptanceSeverity.Warning, "system", null, "CPU", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.PerformanceCpu, 1, $"服务进程 CPU 占用 {cpu:0.0}%（{snapshot.System.ProcessorCount} 核）", sink);
    }

    private static ProjectAcceptanceCheckResult PerformanceMemory(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        var system = snapshot.System;
        const string link = "/system?tab=health";
        if (system.MemoryTotalBytes <= 0)
        {
            sink.Put("perf-memory:unknown", "无法读取系统内存信息", "内存总量为 0，无法计算占用",
                ProjectAcceptanceSeverity.Warning, "system", null, "内存", link);
            return Check(ProjectAcceptanceRuleCatalog.PerformanceMemory, 1, "无法读取系统内存信息", sink);
        }
        var used = system.MemoryUsedPercent;
        if (used > 90)
        {
            sink.Put("perf-memory:high", "内存占用过高",
                $"系统内存占用 {used:0.0}%（已用 {FormatBytes(system.MemoryTotalBytes - system.MemoryAvailableBytes)} / {FormatBytes(system.MemoryTotalBytes)}）",
                ProjectAcceptanceSeverity.Error, "system", null, "内存", link);
        }
        else if (used > 80)
        {
            sink.Put("perf-memory:warn", "内存占用偏高", $"系统内存占用 {used:0.0}%",
                ProjectAcceptanceSeverity.Warning, "system", null, "内存", link);
        }
        return Check(ProjectAcceptanceRuleCatalog.PerformanceMemory, 1,
            $"系统内存占用 {used:0.0}%，可用 {FormatBytes(system.MemoryAvailableBytes)}", sink);
    }

    private static ProjectAcceptanceCheckResult PerformanceLatency(ProjectAcceptanceSnapshot snapshot)
    {
        var enabledIds = EnabledDeviceIds(snapshot);
        if (enabledIds.Count == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.PerformanceLatency, "没有已启用的设备");
        var statuses = snapshot.Runtime.DeviceStatuses.Where(status => enabledIds.Contains(status.DeviceId))
            .OrderBy(status => status.DeviceId).ToList();
        if (statuses.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.PerformanceLatency, "已启用设备尚未上报运行状态，无法统计采集延迟");
        var sink = new Sink();
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);
        var measured = new List<double>();
        foreach (var status in statuses)
        {
            if (!status.Online || status.LastCycleMs <= 0) continue;
            measured.Add(status.LastCycleMs);
            var device = devices.GetValueOrDefault(status.DeviceId);
            var name = device?.Name ?? $"设备 #{status.DeviceId}";
            var timeout = device?.TimeoutMs ?? 0;
            var poll = device?.PollIntervalMs ?? 0;
            if (timeout > 0 && status.LastCycleMs > timeout)
            {
                sink.Put($"perf-latency:device:{status.DeviceId}:over-timeout", "采集延迟超过超时阈值",
                    $"最近采集周期 {status.LastCycleMs:0} ms，超过超时阈值 {timeout} ms", ProjectAcceptanceSeverity.Error,
                    "device", status.DeviceId.ToString(CultureInfo.InvariantCulture), name, DeviceLink(status.DeviceId));
            }
            else if (poll > 0 && status.LastCycleMs > poll)
            {
                sink.Put($"perf-latency:device:{status.DeviceId}:over-poll", "采集延迟超过轮询周期",
                    $"最近采集周期 {status.LastCycleMs:0} ms，超过轮询周期 {poll} ms", ProjectAcceptanceSeverity.Warning,
                    "device", status.DeviceId.ToString(CultureInfo.InvariantCulture), name, DeviceLink(status.DeviceId));
            }
        }
        if (measured.Count == 0)
            return NotExecuted(ProjectAcceptanceRuleCatalog.PerformanceLatency, "没有被测设备的采集延迟样本");
        var pass = $"采集延迟样本 {measured.Count} 个：平均 {measured.Average():0} ms，最大 {measured.Max():0} ms";
        return Check(ProjectAcceptanceRuleCatalog.PerformanceLatency, measured.Count, pass, sink);
    }

    // -----------------------------------------------------------------------
    // 11. 配置：版本、依赖关系、兼容性
    // -----------------------------------------------------------------------

    // 业务场景回归：验收快照采集时已在隔离仿真中执行全部启用场景；这里只判定结果，不重新运行。
    private static ProjectAcceptanceCheckResult ConfigScenarios(ProjectAcceptanceSnapshot snapshot)
    {
        var scenarios = snapshot.Scenarios;
        if (scenarios is null || scenarios.Total == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.ConfigScenarios, "尚未定义业务回归场景");
        if (scenarios.Enabled == 0)
            return NotApplicable(ProjectAcceptanceRuleCatalog.ConfigScenarios, $"已定义 {scenarios.Total} 个业务回归场景，但没有启用中的场景");
        var sink = new Sink();
        var failures = scenarios.FailedNames.Take(20).ToList();
        for (var i = 0; i < failures.Count; i++)
        {
            var name = failures[i];
            var detail = i < scenarios.FailureDetails.Count ? scenarios.FailureDetails[i] : name;
            sink.Put($"config-scenarios:{i + 1}", $"业务场景未通过：{name}", detail,
                ProjectAcceptanceSeverity.Error, "scenario", name, name, "/acceptance/scenarios");
        }
        return Check(ProjectAcceptanceRuleCatalog.ConfigScenarios, scenarios.Enabled,
            $"已启用 {scenarios.Enabled} 个业务回归场景全部通过（{scenarios.Passed} 个通过）", sink);
    }

    private static ProjectAcceptanceCheckResult ConfigVersion(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        const string link = "/system?tab=health";
        if (string.IsNullOrWhiteSpace(snapshot.ServerVersion))
        {
            sink.Put("config-version:server-missing", "服务端版本信息缺失", "无法读取服务端产品版本",
                ProjectAcceptanceSeverity.Error, "version", null, "服务端", link);
        }
        if (string.IsNullOrWhiteSpace(snapshot.Versions.ServerInformationalVersion))
        {
            sink.Put("config-version:no-informational", "服务端程序集版本信息缺失", "程序集未提供 informational version",
                ProjectAcceptanceSeverity.Warning, "version", null, "服务端", link);
        }
        if (string.IsNullOrWhiteSpace(snapshot.ConfigVersion) || snapshot.ConfigVersion == ProjectAcceptanceService.ConfigVersionEmpty)
        {
            sink.Put("config-version:no-config-version", "尚未建立配置版本",
                "没有可用于回滚与对比的配置版本快照，验收结果无法绑定到配置版本", ProjectAcceptanceSeverity.Warning,
                "version", "config", "配置版本", "/config/project");
        }
        if (string.IsNullOrWhiteSpace(snapshot.ConfigContentHash) && snapshot.ConfigVersion != ProjectAcceptanceService.ConfigVersionEmpty)
        {
            sink.Put("config-version:no-content-hash", "配置版本缺少内容指纹",
                "最新配置版本没有内容哈希，无法确认验收结果绑定的配置内容", ProjectAcceptanceSeverity.Warning,
                "version", "config", "配置版本", "/config/project");
        }
        var pass = $"软件版本 {snapshot.ServerVersion}，配置版本 {(string.IsNullOrWhiteSpace(snapshot.ConfigVersion) ? "无" : snapshot.ConfigVersion)}";
        return Check(ProjectAcceptanceRuleCatalog.ConfigVersion, 2, pass, sink);
    }

    private static ProjectAcceptanceCheckResult ConfigDependencies(ProjectAcceptanceSnapshot snapshot)
    {
        var sink = new Sink();
        AddDeviceAddressFindings(sink, snapshot);
        AddTagDanglingFindings(sink, snapshot);
        var examined = snapshot.Config.Devices.Count + snapshot.Config.Tags.Count + snapshot.Config.AlarmRules.Count
            + snapshot.Config.ControlPoints.Count + snapshot.Config.Sequences.Count + snapshot.Config.TagDependencies.Count;
        return Check(ProjectAcceptanceRuleCatalog.ConfigDependencies, examined, "设备、测点、报警、控制与顺控引用均有效", sink);
    }

    private static void AddDeviceAddressFindings(Sink sink, ProjectAcceptanceSnapshot snapshot)
    {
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
                    sink.Put($"config-dependencies:device:{device.Id}:channel-missing", "通道不存在",
                        $"设备绑定的通道 #{channelId} 不存在", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
                else if (!channel.Enabled)
                {
                    sink.Put($"config-dependencies:device:{device.Id}:channel-disabled", "通道已停用",
                        $"设备绑定的通道“{channel.Name}”已停用", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
            }
            if (device.GatewayId is int gatewayId)
            {
                if (!gateways.TryGetValue(gatewayId, out var gateway))
                {
                    sink.Put($"config-dependencies:device:{device.Id}:gateway-missing", "采集网关不存在",
                        $"设备绑定的采集网关 #{gatewayId} 不存在", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
                else if (!gateway.Enabled)
                {
                    sink.Put($"config-dependencies:device:{device.Id}:gateway-disabled", "采集网关已停用",
                        $"设备绑定的采集网关“{gateway.Name}”已停用", ProjectAcceptanceSeverity.Error,
                        "device", idText, device.Name, DeviceLink(device.Id));
                }
            }
            foreach (var message in device.ValidationIssues)
            {
                sink.Put($"config-dependencies:device:{device.Id}:issue:{message}", "设备地址或通信参数异常",
                    message, ProjectAcceptanceSeverity.Error, "device", idText, device.Name, DeviceLink(device.Id));
            }
            if (device.Simulation) continue;
            if (device.EndpointKind == "tcp" && (string.IsNullOrWhiteSpace(device.Host) || device.Port is < 1 or > 65535))
            {
                sink.Put($"config-dependencies:device:{device.Id}:endpoint", "设备端点地址异常",
                    $"主机 {device.Host}，端口 {device.Port}", ProjectAcceptanceSeverity.Error,
                    "device", idText, device.Name, DeviceLink(device.Id));
            }
            else if (device.EndpointKind == "serial" && string.IsNullOrWhiteSpace(device.SerialPort))
            {
                sink.Put($"config-dependencies:device:{device.Id}:serial", "串口名称为空",
                    "串口设备未填写串口名称", ProjectAcceptanceSeverity.Error,
                    "device", idText, device.Name, DeviceLink(device.Id));
            }
        }
    }

    private static void AddTagDanglingFindings(Sink sink, ProjectAcceptanceSnapshot snapshot)
    {
        var tags = snapshot.Config.Tags.ToDictionary(tag => tag.Id);
        var devices = snapshot.Config.Devices.ToDictionary(device => device.Id);

        foreach (var tag in snapshot.Config.Tags.OrderBy(tag => tag.Id))
        {
            if (tag.Kind == "Physical")
            {
                if (tag.DeviceId is not int deviceId)
                {
                    sink.Put($"config-dependencies:tag:{tag.Id}:no-device", "物理测点缺少设备",
                        "物理测点未绑定采集设备", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
                else if (!devices.ContainsKey(deviceId))
                {
                    sink.Put($"config-dependencies:tag:{tag.Id}:device:{deviceId}", "测点引用的设备不存在",
                        $"物理测点绑定的设备 #{deviceId} 已不存在", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
            }
            if (tag.Kind == "Calculated")
            {
                foreach (var refId in ReferencedTagIds(tag.Expression).Distinct().Order())
                {
                    if (tags.ContainsKey(refId)) continue;
                    sink.Put($"config-dependencies:tag:{tag.Id}:expression:{refId}", "计算公式引用的测点不存在",
                        $"计算公式引用的测点 #{refId} 不存在", ProjectAcceptanceSeverity.Error,
                        "tag", tag.Id.ToString(CultureInfo.InvariantCulture), tag.Name, TagLink(tag.Id));
                }
            }
        }

        foreach (var dependency in snapshot.Config.TagDependencies.OrderBy(dep => dep.TagId).ThenBy(dep => dep.InputTagId))
        {
            if (!tags.ContainsKey(dependency.TagId))
            {
                sink.Put($"config-dependencies:dependency:{dependency.TagId}:{dependency.InputTagId}:owner", "计算依赖指向不存在的测点",
                    $"计算依赖的主测点 #{dependency.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "tag", dependency.TagId.ToString(CultureInfo.InvariantCulture), null, TagLink(dependency.TagId));
                continue;
            }
            if (tags.ContainsKey(dependency.InputTagId)) continue;
            var owner = tags[dependency.TagId];
            sink.Put($"config-dependencies:dependency:{dependency.TagId}:{dependency.InputTagId}:input", "计算依赖引用的测点不存在",
                $"测点“{owner.Name}”的计算依赖引用了不存在的测点 #{dependency.InputTagId}", ProjectAcceptanceSeverity.Error,
                "tag", owner.Id.ToString(CultureInfo.InvariantCulture), owner.Name, TagLink(owner.Id));
        }

        foreach (var rule in snapshot.Config.AlarmRules.OrderBy(rule => rule.Id))
        {
            var ruleName = $"报警规则 #{rule.Id}（{(string.IsNullOrWhiteSpace(rule.Key) ? "无键" : rule.Key)}）";
            if (!rule.TagExists)
            {
                sink.Put($"config-dependencies:alarm:{rule.Id}:tag:{rule.TagId}", "报警规则引用的测点不存在",
                    $"{ruleName} 引用的测点 #{rule.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
            if (rule.SuppressTagId is int suppressId && !rule.SuppressTagExists)
            {
                sink.Put($"config-dependencies:alarm:{rule.Id}:suppress:{suppressId}", "报警抑制测点不存在",
                    $"{ruleName} 的抑制测点 #{suppressId} 不存在", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
            foreach (var refId in rule.ExpressionTagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"config-dependencies:alarm:{rule.Id}:expression:{refId}", "报警表达式引用的测点不存在",
                    $"{ruleName} 的条件表达式引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "alarmRule", rule.Id.ToString(CultureInfo.InvariantCulture), ruleName, RuleLink(rule.Id));
            }
        }

        foreach (var point in snapshot.Config.ControlPoints.OrderBy(point => point.Id))
        {
            if (!tags.ContainsKey(point.TagId))
            {
                var pointName = $"控制点 #{point.Id}";
                sink.Put($"config-dependencies:control:{point.Id}:tag:{point.TagId}", "控制点引用的测点不存在",
                    $"{pointName} 引用的测点 #{point.TagId} 不存在", ProjectAcceptanceSeverity.Error,
                    "tag", point.TagId.ToString(CultureInfo.InvariantCulture), pointName, TagLink(point.TagId));
            }
            foreach (var refId in point.ReferencedTagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"config-dependencies:control:{point.Id}:expression:{refId}", "控制表达式引用的测点不存在",
                    $"控制点 #{point.Id} 的许可或反馈表达式引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "tag", refId.ToString(CultureInfo.InvariantCulture), null, TagLink(refId));
            }
        }

        foreach (var sequence in snapshot.Config.Sequences.OrderBy(sequence => sequence.Id))
        {
            const string sequenceLink = "/control";
            if (!sequence.StepsJsonValid)
            {
                sink.Put($"config-dependencies:sequence:{sequence.Id}:json", "顺控步骤定义无效",
                    $"顺控“{sequence.Name}”的步骤 JSON 无法解析", ProjectAcceptanceSeverity.Error,
                    "control", sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Name, sequenceLink);
            }
            foreach (var refId in sequence.TagIds.Distinct().Order())
            {
                if (tags.ContainsKey(refId)) continue;
                sink.Put($"config-dependencies:sequence:{sequence.Id}:tag:{refId}", "顺控步骤引用的测点不存在",
                    $"顺控“{sequence.Name}”的步骤引用了不存在的测点 #{refId}", ProjectAcceptanceSeverity.Error,
                    "control", sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Name, sequenceLink);
            }
        }
    }

    private static ProjectAcceptanceCheckResult ConfigCompatibility(ProjectAcceptanceSnapshot snapshot)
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
                sink.Put($"config-compatibility:client:{client.ClientId}:blocked", "客户端版本低于最低要求",
                    $"{who} 使用版本 {client.AppVersion}，低于最低版本 {versions.DesktopMinimumVersion}", ProjectAcceptanceSeverity.Error,
                    "version", client.ClientId, who, link);
            }
            else if (client.Outdated)
            {
                sink.Put($"config-compatibility:client:{client.ClientId}:outdated", "客户端版本过旧",
                    $"{who} 使用版本 {client.AppVersion}，最新版本 {versions.DesktopLatestVersion}", ProjectAcceptanceSeverity.Warning,
                    "version", client.ClientId, who, link);
            }
            if (string.IsNullOrWhiteSpace(client.AppVersion) || client.AppVersion == "unknown")
            {
                sink.Put($"config-compatibility:client:{client.ClientId}:unknown", "客户端未上报版本号",
                    $"{who} 在线但未上报有效版本号", ProjectAcceptanceSeverity.Warning,
                    "version", client.ClientId, who, link);
            }
        }
        if (!versions.ConfigDbExists)
        {
            sink.Put("config-compatibility:db:config-missing", "配置库文件不存在", $"配置库 {versions.ConfigDbPath} 不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "配置库", link);
        }
        if (!versions.RuntimeDbExists)
        {
            sink.Put("config-compatibility:db:runtime-missing", "运行库文件不存在", $"运行库 {versions.RuntimeDbPath} 不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "运行库", link);
        }
        if (versions.ConfigPendingMigrations.Count > 0)
        {
            sink.Put("config-compatibility:db:config-migrations", "配置库存在待应用迁移",
                $"待迁移 {versions.ConfigPendingMigrations.Count} 项：{string.Join("、", versions.ConfigPendingMigrations.Take(5))}",
                ProjectAcceptanceSeverity.Error, "version", null, "配置库", link);
        }
        if (versions.RuntimePendingMigrations.Count > 0)
        {
            sink.Put("config-compatibility:db:runtime-migrations", "运行库存在待应用迁移",
                $"待迁移 {versions.RuntimePendingMigrations.Count} 项：{string.Join("、", versions.RuntimePendingMigrations.Take(5))}",
                ProjectAcceptanceSeverity.Error, "version", null, "运行库", link);
        }
        if (!versions.HistoryRootExists)
        {
            sink.Put("config-compatibility:db:history-root", "历史库目录不存在", "历史数据根目录不存在",
                ProjectAcceptanceSeverity.Error, "version", null, "历史库", link);
        }
        else if (versions.HistoryDbFiles == 0)
        {
            sink.Put("config-compatibility:db:history-empty", "尚无历史库文件", "历史目录中还没有数据库文件",
                ProjectAcceptanceSeverity.Warning, "version", null, "历史库", link);
        }
        var pass = versions.DesktopOnline == 0
            ? "当前没有在线桌面客户端，数据库与迁移状态正常"
            : $"在线桌面客户端 {versions.DesktopOnline} 台版本符合要求，数据库与迁移状态正常";
        return Check(ProjectAcceptanceRuleCatalog.ConfigCompatibility,
            versions.DesktopClients.Count + 5, pass, sink);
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

    private static ProjectAcceptanceCheckResult NotApplicable(string ruleKey, string summary)
    {
        var rule = ProjectAcceptanceRuleCatalog.ByKey[ruleKey];
        return new ProjectAcceptanceCheckResult(rule.Key, rule.CategoryKey, rule.Name, rule.Description,
            ProjectAcceptanceStatus.NotApplicable, summary, 0, true, []);
    }

    private static ProjectAcceptanceCheckResult NotExecuted(string ruleKey, string summary)
    {
        var rule = ProjectAcceptanceRuleCatalog.ByKey[ruleKey];
        return new ProjectAcceptanceCheckResult(rule.Key, rule.CategoryKey, rule.Name, rule.Description,
            ProjectAcceptanceStatus.NotExecuted, summary, 0, true, []);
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
            .OrderByDescending(item => item.Severity == ProjectAcceptanceSeverity.Error ? 1 : 0)
            .ThenBy(item => item.Key, StringComparer.Ordinal)
            .ToList();

        public int Count => _items.Count;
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