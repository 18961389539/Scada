using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scada.Server.Projects;

// 跨站同步（B3-07）请求/视图模型与纯逻辑三方合并规划器。
public sealed record ProjectSyncBaselineRequest(
    string? BaselineKey, string? Name, string? Source, string? Note,
    JsonElement? Package = null, string? PackId = null, Dictionary<string, string>? Parameters = null);

public sealed record ProjectSyncBaselineView(
    int Id, string BaselineKey, int Version, string Name, string Source, string ContentSha256,
    IReadOnlyDictionary<string, int> Summary, string Note, string CreatedBy, long CreatedTs);

public sealed record ProjectSyncBaselineDetail(ProjectSyncBaselineView Baseline, ProjectPackage Package);

public sealed record ProjectSyncSiteRequest(
    string? SiteId, string? Name, string? BaselineKey, JsonElement? LivePackage,
    IReadOnlyList<string>? LockedFields = null, bool? Enabled = null);

public sealed record ProjectSyncSnapshotRequest(JsonElement? Package);
public sealed record ProjectSyncLocksRequest(IReadOnlyList<string>? Fields);
public sealed record ProjectSyncEnabledRequest(bool Enabled);
public sealed record ProjectSyncPreviewRequest(string? SiteId, int? BaselineId);
public sealed record ProjectSyncPublishRequest(string? Note);

/// <summary>现场应用回执：目标站导入离线升级包并校验后回传，只有 Success=true 且摘要与版本一致才推进已应用基线。</summary>
public sealed record ProjectSyncApplyReceiptRequest(
    string? ReceiptId = null, string? SiteId = null, int? BaselineVersion = null, string? TargetSha256 = null,
    bool? Success = null, string? Error = null, string? AppliedBy = null, long? AppliedTs = null);

public static class ProjectSyncStatus
{
    public const string Previewed = "previewed";
    public const string Invalidated = "invalidated";
    public const string Failed = "failed";
    public const string AwaitingApply = "awaiting-apply";
    public const string Applied = "applied";
    public const string ApplyFailed = "apply-failed";
    public const string Superseded = "superseded";
    public const string SiteIdle = "idle";
    public const string SiteApplyFailed = "apply-failed";
}

public sealed record ProjectSyncSiteView(
    int Id, string SiteId, string Name, string BaselineKey, bool Enabled,
    int? AppliedBaselineId, int? AppliedBaselineVersion, string AppliedBaselineSha256,
    string LiveSha256, IReadOnlyList<string> LockedFields, string? LastReceiptId, string UpdatedBy, long UpdatedTs,
    string PublishState, string? PendingReceiptId, int? PendingBaselineVersion, string PendingTargetSha256);

/// <summary>字段级三方比较行：同时保留 B（上次母版）、N（新母版）、L（现场）三值与最终结果。</summary>
public sealed record ProjectSyncChangeRow(
    string Section, string SectionLabel, string ObjectKey, string Field,
    string BaseValue, string MasterValue, string LiveValue, string ResultValue,
    string Outcome, string OutcomeLabel, bool Locked, bool Conflict);

public sealed record ProjectSyncRisk(string Level, string Code, string Message);
public sealed record ProjectSyncDependency(string Kind, string Target, string RequiredBy, bool Satisfied, string Detail);
public sealed record ProjectSyncSummary(int TotalRows, int MasterUpdated, int Added, int Removed, int SiteKept, int Locked, int Conflicts, int SiteOnly);
public sealed record ProjectSyncPlanView(
    string PlanId, string SiteId, int BaselineId, int BaselineVersion, string BaselineSha256,
    int? PreviousBaselineId, int? PreviousBaselineVersion, string PreviousBaselineSha256,
    string LiveSha256, string MergedSha256, string RollbackSha256, string RollbackSnapshotSha256,
    int? RollbackBaselineId, int? RollbackBaselineVersion,
    string Status, bool Ready, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings,
    IReadOnlyList<ProjectSyncChangeRow> Changes, IReadOnlyList<ProjectSyncRisk> Risks,
    IReadOnlyList<ProjectSyncDependency> Dependencies, ProjectSyncSummary Summary,
    string CreatedBy, long CreatedTs, string? PublishedBy, long? PublishedTs, string? ReceiptId,
    IReadOnlyList<string> LockedFields, string? AppliedBy, long? AppliedTs);

public sealed record ProjectSyncReceiptView(
    string ReceiptId, string PlanId, string SiteId, int BaselineId, int BaselineVersion, string BaselineSha256,
    string TargetSha256, string SnapshotSha256, int? RollbackBaselineId, int? RollbackBaselineVersion,
    string RollbackSha256, string Status, string? Error, bool BaselineAdvanced, string PublishedBy, long PublishedTs,
    string AppliedSha256, string? AppliedBy, long? AppliedTs, int ApplyAttempts);

public sealed record ProjectSyncPublishResult(ProjectSyncReceiptView Receipt, ProjectSyncSiteView? Site);

/// <summary>应用回执确认结果；Duplicate=true 表示同一回执重复导入，未重复更新任何状态。</summary>
public sealed record ProjectSyncApplyResult(ProjectSyncReceiptView Receipt, ProjectSyncSiteView? Site, bool Duplicate);

public sealed class ProjectSyncMergeResult
{
    public ProjectPackage Merged { get; init; } = new();
    public List<ProjectSyncChangeRow> Changes { get; } = [];
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];
    public int Conflicts { get; set; }
}

/// <summary>
/// 跨站同步三方比较与安全合并：
/// N==B（母版未改）保留现场 L；N!=B 且 L==B（现场未改）采用母版 N；三方分歧时默认保留现场 L，
/// 命中锁定字段（IP、站号、凭据、校准、授权、序列号及站点自定义）记为 locked 且不报冲突，
/// 未锁定分歧记为 conflict、保留现场并阻断发布（不覆盖现场）。
/// </summary>
public static class ProjectSyncPlanner
{
    public const string OutcomeMasterUpdated = "master-updated";
    public const string OutcomeAdded = "added";
    public const string OutcomeRemoved = "removed";
    public const string OutcomeSiteKept = "site-kept";
    public const string OutcomeSiteOnly = "site-only";
    public const string OutcomeLocked = "locked";
    public const string OutcomeConflict = "conflict";
    public const string OutcomeSame = "same";

    public static readonly IReadOnlyCollection<string> LockedSections = ["roles"];
    public static readonly Regex DefaultLockedField = new(
        "^(host|port|stationNumber|serialPort|baudRate|opcEndpointUrl|opcUserName|opcPassword|password|passwd|pwd|secret|token|accessToken|refreshToken|apiKey|credential|credentials|serialNumber|serial|deviceSerial|sn|license|licenseId|licenseKey|zeroOffset|spanOffset|calibration.*)$|(Password|Secret|Token|Credential)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PlaceholderLikeRef = new(@"^#缺失", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string OutcomeLabel(string outcome) => outcome switch
    {
        OutcomeMasterUpdated => "采用母版",
        OutcomeAdded => "新增",
        OutcomeRemoved => "删除",
        OutcomeSiteKept => "保留现场",
        OutcomeSiteOnly => "仅现场存在",
        OutcomeLocked => "锁定保留现场",
        OutcomeConflict => "冲突（保留现场）",
        OutcomeSame => "已一致",
        _ => outcome
    };

    public static bool IsLocked(string section, string fieldPath, IReadOnlyCollection<string>? sitePatterns = null)
    {
        if (LockedSections.Contains(section)) return true;
        var leaf = LeafName(fieldPath);
        if (DefaultLockedField.IsMatch(leaf)) return true;
        if (sitePatterns is null) return false;
        foreach (var raw in sitePatterns)
        {
            var pattern = (raw ?? "").Trim();
            if (pattern.Length == 0) continue;
            string? patternSection = null;
            var rest = pattern;
            var colon = pattern.IndexOf(':');
            if (colon > 0)
            {
                patternSection = pattern[..colon].Trim();
                rest = pattern[(colon + 1)..].Trim();
            }
            else
            {
                var dot = pattern.IndexOf('.');
                if (dot > 0 && !pattern[..dot].Contains('['))
                {
                    patternSection = pattern[..dot].Trim();
                    rest = pattern[(dot + 1)..].Trim();
                }
            }
            if (patternSection is { Length: > 0 } && !string.Equals(patternSection, section, StringComparison.OrdinalIgnoreCase)) continue;
            if (rest.Length == 0) return true;
            if (rest is "*" or "**") return true;
            if (rest.Contains('*'))
            {
                var regex = "^" + Regex.Escape(rest).Replace("\\*", ".*") + "$";
                if (Regex.IsMatch(fieldPath, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                    || Regex.IsMatch(leaf, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
                continue;
            }
            if (string.Equals(fieldPath, rest, StringComparison.OrdinalIgnoreCase)
                || string.Equals(leaf, rest, StringComparison.OrdinalIgnoreCase)
                || fieldPath.EndsWith("." + rest, StringComparison.OrdinalIgnoreCase)
                || fieldPath.EndsWith("]." + rest, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static ProjectSyncMergeResult Merge(
        ProjectPackage? previousBaseline, ProjectPackage master, ProjectPackage live, IReadOnlyCollection<string>? siteLockedFields = null)
    {
        var state = new MergeState(siteLockedFields ?? []) { FirstSync = previousBaseline is null };
        var merged = new ProjectPackage
        {
            Format = master.Format, Product = master.Product, ExportedTs = 0, ExportedBy = "", Partial = false
        };
        foreach (var section in ProjectFormat.Sections)
        {
            var bItems = Index(previousBaseline?.Section(section) ?? []);
            var nItems = Index(master.Section(section));
            var lItems = Index(live.Section(section));
            var keys = bItems.Keys.Concat(nItems.Keys).Concat(lItems.Keys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
            var output = merged.Section(section);
            foreach (var key in keys)
            {
                bItems.TryGetValue(key, out var b);
                nItems.TryGetValue(key, out var n);
                lItems.TryGetValue(key, out var l);
                var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
                if (n is not null)
                {
                    if (l is not null)
                    {
                        var data = MergeObject(b?.Data, n.Data, l.Data, section, key, "", state);
                        output.Add(new ProjectItem { Key = key, Areas = l.Areas.Length > 0 ? l.Areas : n.Areas, Data = data });
                        continue;
                    }
                    if (b is null)
                    {
                        // 母版新增且现场不存在：新增。
                        state.Rows.Add(Row(section, label, key, "*", "", Value(n.Data), "", Value(n.Data), OutcomeAdded, false, false));
                        output.Add(new ProjectItem { Key = key, Areas = n.Areas, Data = CloneObject(n.Data) });
                        continue;
                    }
                    if (NodeEquals(b.Data, n.Data))
                    {
                        // 母版未变，现场删除了该对象：保留现场删除。
                        state.Rows.Add(Row(section, label, key, "*", Value(b.Data), Value(n.Data), "", "", OutcomeRemoved, false, false));
                        continue;
                    }
                    // 母版改过而现场删除了该对象：不覆盖现场，保留缺失并记为冲突。
                    state.Conflicts++;
                    state.Rows.Add(Row(section, label, key, "*", Value(b.Data), Value(n.Data), "", "", OutcomeConflict, false, true));
                    continue;
                }

                if (b is not null)
                {
                    if (l is null) continue;
                    if (NodeEquals(l.Data, b.Data))
                    {
                        // 现场未改，母版删除了该对象：删除。
                        state.Rows.Add(Row(section, label, key, "*", Value(b.Data), "", Value(l.Data), "", OutcomeRemoved, false, false));
                    }
                    else
                    {
                        // 现场改过且母版删除：保留现场并阻断冲突。
                        state.Conflicts++;
                        state.Rows.Add(Row(section, label, key, "*", Value(b.Data), "", Value(l.Data), Value(l.Data), OutcomeConflict, false, true));
                        output.Add(new ProjectItem { Key = key, Areas = l.Areas, Data = CloneObject(l.Data) });
                    }
                    continue;
                }

                // 仅现场存在：保留。
                if (l is null) continue;
                state.Rows.Add(Row(section, label, key, "*", "", "", Value(l.Data), Value(l.Data), OutcomeSiteOnly, false, false));
                output.Add(new ProjectItem { Key = key, Areas = l.Areas, Data = CloneObject(l.Data) });
            }
            output.Sort((a, b2) => string.CompareOrdinal(a.Key, b2.Key));
        }
        var result = new ProjectSyncMergeResult { Merged = merged, Conflicts = state.Conflicts };
        result.Changes.AddRange(state.Rows);
        return result;
    }

    public static (List<ProjectSyncDependency> Dependencies, List<string> Errors) CollectDependencies(ProjectPackage merged)
    {
        var deps = new Dictionary<string, ProjectSyncDependency>(StringComparer.Ordinal);
        var errors = new List<string>();
        var keysBySection = ProjectFormat.Sections.ToDictionary(s => s, s => merged.Section(s).Select(x => x.Key).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var section in ProjectFormat.Sections)
        {
            foreach (var item in merged.Section(section))
            {
                WalkRefs(item.Data, section, item.Key, "", (field, path, value) =>
                {
                    if (string.IsNullOrWhiteSpace(value) || PlaceholderLikeRef.IsMatch(value)) return;
                    if (!ProjectFormat.RefTargets.TryGetValue(field, out var target))
                    {
                        if (field is "gatewayRef" or "standbyGatewayRef" or "emailChannelRef" or "channelRef")
                        {
                            var k = $"environment\u001f{field}\u001f{value}";
                            deps.TryAdd(k, new ProjectSyncDependency("environment", value, $"{section}/{item.Key}.{path}", true, "目标站环境对象，发布前现场核对"));
                        }
                        return;
                    }
                    if (target is null) return;
                    var ok = keysBySection.TryGetValue(target, out var set) && set!.Contains(value);
                    var dedupe = $"{target}\u001f{value}";
                    if (!ok && !deps.ContainsKey(dedupe))
                        errors.Add($"依赖缺失：{section}/{item.Key}.{path} 引用的 {ProjectFormat.SectionLabels.GetValueOrDefault(target, target)} 「{value}」在目标包中不存在");
                    deps.TryAdd(dedupe, new ProjectSyncDependency(target, value, $"{section}/{item.Key}.{path}", ok,
                        ok ? "目标包已包含被引用对象" : "目标包缺少被引用对象"));
                });
            }
        }
        return (deps.Values.ToList(), errors.Distinct(StringComparer.Ordinal).ToList());
    }

    public static List<ProjectSyncRisk> BuildRisks(ProjectSyncMergeResult result)
    {
        var risks = new List<ProjectSyncRisk>();
        var changedSections = result.Changes.Where(x => x.Outcome is OutcomeMasterUpdated or OutcomeAdded or OutcomeRemoved or OutcomeConflict or OutcomeLocked)
            .Select(x => x.Section).ToHashSet(StringComparer.Ordinal);
        if (result.Conflicts > 0)
            risks.Add(new("high", "unresolved-conflict", $"存在 {result.Conflicts} 项未解决冲突，已保留现场值并阻止发布"));
        if (changedSections.Overlaps(["scriptLibraries", "calcJobs"]))
            risks.Add(new("high", "script-calc", "脚本或计算任务发生变化，发布后需人工复核并在试点站验证"));
        if (changedSections.Overlaps(["controlPoints", "controlSequences"]))
            risks.Add(new("high", "control-policy", "控制策略或顺控发生变化，需复核联锁与操作权限"));
        if (changedSections.Contains("alarmRules"))
            risks.Add(new("medium", "alarm-rules", "报警规则发生变化，需核对关键报警文案与阈值"));
        if (changedSections.Contains("devices"))
            risks.Add(new("medium", "devices", "设备连接或参数发生变化，现场需核对地址、站号与凭据"));
        if (changedSections.Overlaps(["screens", "hmiLayouts", "recipeTemplates"]))
            risks.Add(new("low", "hmi-recipe", "画面、布局或配方发生变化，发布后需现场预览"));
        if (result.Changes.Any(x => x.Outcome == OutcomeLocked))
            risks.Add(new("low", "locked-preserved", "锁定字段保留了现场值，未被母版覆盖"));
        if (risks.Count == 0)
            risks.Add(new("info", "no-master-change", "母版相对上次基线没有需要下发的变化"));
        return risks;
    }

    private static ProjectSyncChangeRow Row(string section, string label, string key, string field,
        string baseValue, string masterValue, string liveValue, string resultValue,
        string outcome, bool locked, bool conflict) =>
        new(section, label, key, field, baseValue, masterValue, liveValue, resultValue, outcome, OutcomeLabel(outcome), locked, conflict);

    private sealed class MergeState(IReadOnlyCollection<string> lockedFields)
    {
        public IReadOnlyCollection<string> LockedFields { get; } = lockedFields;
        public bool FirstSync { get; init; }
        public List<ProjectSyncChangeRow> Rows { get; } = [];
        public int Conflicts { get; set; }
    }

    private readonly record struct MergeOutcome(bool Has, JsonNode? Value);

    private static JsonObject MergeObject(JsonNode? bNode, JsonObject nObj, JsonObject lObj, string section, string key, string path, MergeState state)
    {
        var bObj = bNode as JsonObject;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (bObj is not null) foreach (var pair in bObj) names.Add(pair.Key);
        foreach (var pair in nObj) names.Add(pair.Key);
        foreach (var pair in lObj) names.Add(pair.Key);
        var result = new JsonObject();
        foreach (var name in names)
        {
            var childPath = path.Length == 0 ? name : $"{path}.{name}";
            JsonNode? bVal = null, nVal = null, lVal = null;
            var bHas = bObj is not null && bObj.TryGetPropertyValue(name, out bVal);
            var nHas = nObj.TryGetPropertyValue(name, out nVal);
            var lHas = lObj.TryGetPropertyValue(name, out lVal);
            if (bHas && nHas && lHas && bVal is JsonObject && nVal is JsonObject && lVal is JsonObject)
            {
                result[name] = MergeObject(bVal, (JsonObject)nVal, (JsonObject)lVal, section, key, childPath, state);
                continue;
            }
            if (bHas && nHas && lHas && bVal is JsonArray bArr && nVal is JsonArray nArr && lVal is JsonArray lArr
                && bArr.Count == nArr.Count && bArr.Count == lArr.Count)
            {
                var mergedArr = new JsonArray();
                for (var i = 0; i < nArr.Count; i++)
                {
                    if (bArr[i] is JsonObject bItem && nArr[i] is JsonObject nItem && lArr[i] is JsonObject lItem)
                    {
                        mergedArr.Add(MergeObject(bItem, nItem, lItem, section, key, $"{childPath}[{i}]", state));
                        continue;
                    }
                    var itemOutcome = MergeNode(bArr[i], nArr[i], lArr[i], section, key, $"{childPath}[{i}]", state);
                    mergedArr.Add(itemOutcome.Has ? itemOutcome.Value?.DeepClone() : null);
                }
                result[name] = mergedArr;
                continue;
            }
            var outcome = MergeNode(bHas ? bVal : null, nHas ? nVal : null, lHas ? lVal : null,
                section, key, childPath, state, bHas, nHas, lHas);
            if (outcome.Has) result[name] = outcome.Value?.DeepClone();
        }
        return result;
    }

    private static MergeOutcome MergeNode(JsonNode? bVal, JsonNode? nVal, JsonNode? lVal,
        string section, string key, string path, MergeState state,
        bool? bHasParameter = null, bool? nHasParameter = null, bool? lHasParameter = null)
    {
        var bHas = bHasParameter ?? bVal is not null;
        var nHas = nHasParameter ?? nVal is not null;
        var lHas = lHasParameter ?? lVal is not null;
        var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
        var nChanged = !ValueEquals(bVal, bHas, nVal, nHas);
        var lChanged = !ValueEquals(bVal, bHas, lVal, lHas);
        MergeOutcome result;
        string outcome;
        var locked = false;
        var conflict = false;
        if (!nChanged)
        {
            result = lHas ? new MergeOutcome(true, lVal) : new MergeOutcome(false, null);
            if (!lHas && bHas) outcome = OutcomeRemoved;
            else if (!bHas && lHas) outcome = OutcomeSiteOnly;
            else if (lChanged) outcome = OutcomeSiteKept;
            else return result;
        }
        else if (!lChanged)
        {
            result = nHas ? new MergeOutcome(true, nVal) : new MergeOutcome(false, null);
            outcome = nHas ? OutcomeMasterUpdated : OutcomeRemoved;
        }
        else if (ValueEquals(lVal, lHas, nVal, nHas))
        {
            result = lHas ? new MergeOutcome(true, lVal) : new MergeOutcome(false, null);
            outcome = OutcomeSame;
        }
        else
        {
            locked = IsLocked(section, path, state.LockedFields);
            if (locked)
            {
                result = lHas ? new MergeOutcome(true, lVal) : new MergeOutcome(false, null);
                outcome = OutcomeLocked;
            }
            else if (state.FirstSync && !bHas)
            {
                // 首次同步没有上次母版基准：未锁定字段以母版为准落站，锁定字段仍保留现场值。
                result = nHas ? new MergeOutcome(true, nVal) : new MergeOutcome(false, null);
                outcome = nHas ? OutcomeMasterUpdated : OutcomeRemoved;
            }
            else
            {
                result = lHas ? new MergeOutcome(true, lVal) : new MergeOutcome(false, null);
                outcome = OutcomeConflict;
                conflict = true;
                state.Conflicts++;
            }
        }
        state.Rows.Add(Row(section, label, key, path,
            FormatValue(bVal, bHas), FormatValue(nVal, nHas), FormatValue(lVal, lHas),
            FormatValue(result.Value, result.Has), outcome, locked, conflict));
        return result;
    }

    private static bool ValueEquals(JsonNode? a, bool hasA, JsonNode? b, bool hasB)
    {
        if (!hasA || !hasB) return hasA == hasB;
        if (a is null || b is null) return a is null && b is null;
        return JsonNode.DeepEquals(a, b);
    }

    private static bool NodeEquals(JsonObject a, JsonObject b) => JsonNode.DeepEquals(a, b);

    private static string FormatValue(JsonNode? node, bool has)
    {
        if (!has) return "";
        if (node is null) return "null";
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            return node.ToJsonString(ProjectFormat.Json);
        }
        return Truncate(node.ToJsonString(ProjectFormat.Json), 300);
    }

    private static string Value(JsonObject data) => Truncate(data.ToJsonString(ProjectFormat.Json), 300);
    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
    private static JsonObject CloneObject(JsonObject data) => (JsonObject)data.DeepClone();

    private static Dictionary<string, ProjectItem> Index(IEnumerable<ProjectItem> items)
    {
        var map = new Dictionary<string, ProjectItem>(StringComparer.Ordinal);
        foreach (var item in items) map.TryAdd(item.Key, item);
        return map;
    }

    private static string LeafName(string path)
    {
        var end = path;
        if (end.EndsWith(']'))
        {
            var open = end.LastIndexOf('[');
            if (open >= 0) end = end[..open];
        }
        var dot = end.LastIndexOf('.');
        var name = dot >= 0 ? end[(dot + 1)..] : end;
        var bracket = name.LastIndexOf('[');
        return bracket >= 0 ? name[..bracket] : name;
    }

    private static void WalkRefs(JsonNode? node, string section, string key, string path, Action<string, string, string> visit)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj)
                {
                    var childPath = path.Length == 0 ? pair.Key : $"{path}.{pair.Key}";
                    if (ProjectFormat.RefTargets.ContainsKey(pair.Key) || pair.Key is "gatewayRef" or "standbyGatewayRef" or "emailChannelRef" or "channelRef")
                    {
                        if (pair.Value is JsonValue v && v.TryGetValue<string>(out var s)) visit(pair.Key, childPath, s);
                        else if (pair.Value is JsonArray arr)
                            foreach (var item in arr)
                                if (item is JsonValue av && av.TryGetValue<string>(out var asText)) visit(pair.Key, childPath, asText);
                    }
                    WalkRefs(pair.Value, section, key, childPath, visit);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++) WalkRefs(array[i], section, key, $"{path}[{i}]", visit);
                break;
        }
    }
}
