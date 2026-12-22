using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Engine.Alarms;

public sealed record AlarmFloodDevice(int Id, string Name, int AreaId);

public sealed record AlarmFloodRuleInfo(
    int Id, string Name, string Message, string? MessageEn, AlarmLevel Level, AlarmCategory Category, string Cause, string Action);

public sealed record AlarmFloodDependency(int Id, int UpstreamDeviceId, int DownstreamDeviceId, string Relation, string Note, bool Enabled);

public sealed record AlarmFloodKnowledge(
    long Id, int? DeviceId, int? RuleId, string Keywords, string Title, string Cause, string Action, string Reference);

public sealed record AlarmFloodWorkOrder(
    long Id, string Number, int? DeviceId, string FaultCode, string Title, string Resolution, long? CompletedTs);

/// <summary>维修建议来源：rule=报警规则 Cause/Action，knowledge=维修知识，workOrder=同设备历史工单处置。</summary>
public sealed record AlarmFloodAdvice(
    string Source, string Title, string Cause, string Action, string Reference,
    int? RuleId, long? KnowledgeId, long? WorkOrderId, string WorkOrderNumber);

/// <summary>关联组内的因果/衍生链接：FromEvent 是上游报警，ToEvent 是受影响报警。</summary>
public sealed record AlarmFloodLink(long FromEventId, long ToEventId, int? FromDeviceId, int? ToDeviceId, string Relation);

public sealed record AlarmFloodEvent(
    long Id, int? RuleId, int? TagId, int? DeviceId, string DeviceName, int? GatewayId,
    AlarmLevel Level, AlarmCategory Category, string Message, string? MessageEn,
    long StartTs, long? EndTs, long? AckTs, string? AckUser, string State, bool Acknowledged, bool Recovered,
    bool Shelved, bool Suppressed, string? SuppressReason, bool Chattering, bool FirstOut, bool FirstUp, bool Simulated,
    // Role: rootCandidate=可能根因候选（每台根设备最早一条），derived=衍生报警。
    string Role, bool PrimaryRootCause, long? DerivedFromEventId,
    long DurationMs, long DowntimeMs, long? OeeDowntimeMs,
    IReadOnlyList<AlarmFloodAdvice> Advice);

public sealed record AlarmFloodGroup(
    string GroupId, long StartTs, long EndTs, bool Ongoing, long DowntimeMs,
    int EventCount, int RootCauseCandidateCount, int DerivedCount, int SuppressedCount,
    int CriticalCount, AlarmLevel HighestLevel, bool IsFlood,
    long FirstEventId, long PrimaryRootCauseEventId,
    string PrimaryRootCauseMessage, int? PrimaryRootCauseDeviceId, string PrimaryRootCauseDeviceName,
    AlarmLevel PrimaryRootCauseLevel, string RootCauseBasis,
    IReadOnlyList<long> ChainEventIds,
    IReadOnlyList<AlarmFloodLink> Links,
    IReadOnlyList<AlarmFloodEvent> Events);

public sealed record AlarmChatterStat(
    string Source, int? RuleId, int? TagId, int? DeviceId, string DeviceName, string Message, AlarmLevel Level,
    int Activations, int Episodes, int MaxInWindow, int ChatteringEvents, bool Frequent);

public sealed record AlarmFloodSummary(
    int TotalEvents, int GroupCount, int CorrelatedGroupCount, int FloodGroupCount,
    int RootCauseCandidateCount, int DerivedCount, int CriticalEvents, int SuppressedEvents,
    int ChatteringEvents, int ChatteringSources, int FirstOutMarked, int OpenEvents,
    long GroupDowntimeMs, long EventDowntimeMs);

public sealed record AlarmFloodAnalysisResult(
    long From, long To, long GeneratedTs, int WindowMinutes, int FloodThreshold,
    int ChatterCount, int ChatterWindowSec,
    int LoadedEvents, bool Truncated, int? DeviceFilter, string? GroupFilter,
    AlarmFloodSummary Summary,
    IReadOnlyList<AlarmFloodGroup> Groups,
    IReadOnlyList<AlarmChatterStat> Chatter);

public sealed record AlarmFloodAnalyzerInput(
    IReadOnlyList<AlarmEvent> Events,
    IReadOnlyList<AlarmFloodDependency> Dependencies,
    IReadOnlyDictionary<int, AlarmFloodDevice> Devices,
    IReadOnlyDictionary<int, AlarmFloodRuleInfo> Rules,
    IReadOnlyList<AlarmFloodKnowledge> Knowledge,
    IReadOnlyList<AlarmFloodWorkOrder> WorkOrders,
    IReadOnlyDictionary<int, int> TagDeviceIds,
    IReadOnlyDictionary<long, long> OeeDowntimeMs,
    long From, long To, long Now,
    int WindowMinutes, int FloodThreshold,
    int ChatterCount, int ChatterWindowSec,
    int? DeviceFilter = null, string? GroupFilter = null, bool Truncated = false);

/// <summary>
/// 报警洪水分析与根因定位（只读派生，不修改任何原始报警事件）：
/// 1) 按时间窗口 + 设备依赖关系把报警聚为关联组；
/// 2) 组内按“设备最早事件”识别首发报警与可能根因候选，依赖链下游与同设备后续报警标为衍生；
/// 3) 统计频繁抖动、每个报警的持续/停机时间与组影响时长；
/// 4) 附上报警规则、维修知识与同设备历史工单的处理建议。
/// </summary>
public static class AlarmFloodAnalyzer
{
    public static AlarmFloodAnalysisResult Analyze(AlarmFloodAnalyzerInput input)
    {
        var now = input.Now > 0 ? input.Now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var windowMs = Math.Max(1, input.WindowMinutes) * 60_000L;
        var chatterWindowSec = Math.Max(1, input.ChatterWindowSec);
        var chatterThreshold = Math.Max(2, input.ChatterCount);
        var floodThreshold = Math.Max(1, input.FloodThreshold);

        var deps = input.Dependencies
            .Where(x => x.Enabled && x.UpstreamDeviceId != x.DownstreamDeviceId)
            .ToList();
        var ancestors = BuildAncestors(deps);

        int? DeviceOf(AlarmEvent e) =>
            e.DeviceId ?? (e.TagId is int tagId && input.TagDeviceIds.TryGetValue(tagId, out var deviceId) ? deviceId : null);

        string DeviceNameOf(int? deviceId) =>
            deviceId is int id && input.Devices.TryGetValue(id, out var device) ? device.Name : "";

        bool IsRelated(int? a, int? b)
        {
            if (a == b) return true;
            if (a is null || b is null) return false;
            if (ancestors.TryGetValue(a.Value, out var aAncestors) && aAncestors.Contains(b.Value)) return true;
            if (ancestors.TryGetValue(b.Value, out var bAncestors) && bAncestors.Contains(a.Value)) return true;
            return false;
        }

        var scoped = input.Events
            .Where(e => e.StartTs >= input.From && e.StartTs < input.To)
            .OrderBy(e => e.StartTs).ThenBy(e => e.Id)
            .ToList();

        // 关联组：事件与组内某条报警在时间窗口内，且两台设备相同或存在依赖路径（上游/下游任意方向）。
        // 新事件同时连接多个已有组时（例如共享下游设备把两个上游根因组连到一起），把这些组合并为一个关联组。
        var clusters = new List<List<AlarmEvent>>();
        foreach (var e in scoped)
        {
            var device = DeviceOf(e);
            var matched = new List<int>();
            for (var ci = 0; ci < clusters.Count; ci++)
            {
                var cluster = clusters[ci];
                var last = cluster[^1];
                if (e.StartTs - last.StartTs > windowMs) continue;
                var related = false;
                for (var i = cluster.Count - 1; i >= 0; i--)
                {
                    var member = cluster[i];
                    if (e.StartTs - member.StartTs > windowMs) break;
                    if (!IsRelated(DeviceOf(member), device)) continue;
                    related = true;
                    break;
                }
                if (related) matched.Add(ci);
            }
            if (matched.Count == 0)
            {
                clusters.Add([e]);
                continue;
            }
            var target = clusters[matched[0]];
            for (var k = 1; k < matched.Count; k++) target.AddRange(clusters[matched[k]]);
            target.Add(e);
            target.Sort((a, b) => a.StartTs != b.StartTs ? a.StartTs.CompareTo(b.StartTs) : a.Id.CompareTo(b.Id));
            for (var k = matched.Count - 1; k >= 1; k--) clusters.RemoveAt(matched[k]);
        }

        var groups = new List<AlarmFloodGroup>(clusters.Count);
        foreach (var members in clusters)
        {
            groups.Add(BuildGroup(members));
        }

        IEnumerable<AlarmFloodGroup> filtered = groups;
        if (input.DeviceFilter is int deviceFilter)
            filtered = filtered.Where(g => g.Events.Any(e => e.DeviceId == deviceFilter));
        if (!string.IsNullOrWhiteSpace(input.GroupFilter))
        {
            var groupKey = input.GroupFilter.Trim();
            filtered = filtered.Where(g => string.Equals(g.GroupId, groupKey, StringComparison.OrdinalIgnoreCase));
        }
        var finalGroups = filtered
            .OrderByDescending(g => g.StartTs).ThenByDescending(g => g.GroupId, StringComparer.Ordinal)
            .ToList();

        var chatter = BuildChatter(scoped, DeviceOf, DeviceNameOf, input.DeviceFilter, chatterThreshold, chatterWindowSec);

        var summary = new AlarmFloodSummary(
            TotalEvents: finalGroups.Sum(g => g.EventCount),
            GroupCount: finalGroups.Count,
            CorrelatedGroupCount: finalGroups.Count(g => g.EventCount > 1),
            FloodGroupCount: finalGroups.Count(g => g.IsFlood),
            RootCauseCandidateCount: finalGroups.Sum(g => g.RootCauseCandidateCount),
            DerivedCount: finalGroups.Sum(g => g.DerivedCount),
            CriticalEvents: finalGroups.Sum(g => g.CriticalCount),
            SuppressedEvents: finalGroups.Sum(g => g.SuppressedCount),
            ChatteringEvents: finalGroups.Sum(g => g.Events.Count(e => e.Chattering)),
            ChatteringSources: chatter.Count(c => c.Frequent),
            FirstOutMarked: finalGroups.Sum(g => g.Events.Count(e => e.FirstOut)),
            OpenEvents: finalGroups.Sum(g => g.Events.Count(e => e.EndTs is null)),
            GroupDowntimeMs: finalGroups.Sum(g => g.DowntimeMs),
            EventDowntimeMs: finalGroups.Sum(g => g.Events.Sum(e => e.DowntimeMs)));

        return new AlarmFloodAnalysisResult(
            input.From, input.To, now, input.WindowMinutes, floodThreshold,
            chatterThreshold, chatterWindowSec,
            scoped.Count, input.Truncated, input.DeviceFilter,
            string.IsNullOrWhiteSpace(input.GroupFilter) ? null : input.GroupFilter.Trim(),
            summary, finalGroups, chatter);

        AlarmFloodGroup BuildGroup(List<AlarmEvent> ordered)
        {
            var firstEvent = ordered[0];

            var earliestByDevice = new Dictionary<int, AlarmEvent>();
            var devicesInGroup = new List<int>();
            foreach (var e in ordered)
            {
                var d = DeviceOf(e) ?? 0;
                if (!earliestByDevice.ContainsKey(d))
                {
                    earliestByDevice[d] = e;
                    devicesInGroup.Add(d);
                }
            }

            // 根设备 = 组内没有上游设备（祖先）出现的设备；依赖图如果意外成环则退回首发设备所在设备。
            var rootDevices = devicesInGroup
                .Where(d => d != 0 && !devicesInGroup.Any(other => other != 0 && other != d
                    && ancestors.TryGetValue(d, out var anc) && anc.Contains(other)))
                .ToList();
            if (rootDevices.Count == 0) rootDevices.Add(DeviceOf(firstEvent) ?? 0);

            var rootCandidates = rootDevices
                .Select(d => earliestByDevice[d])
                .OrderBy(e => e.StartTs).ThenBy(e => e.Id)
                .ToList();
            var primaryRoot = rootCandidates.FirstOrDefault(e => e.FirstOut)
                              ?? rootCandidates.FirstOrDefault(e => e.FirstUp)
                              ?? rootCandidates[0];

            var roles = new Dictionary<long, (string Role, bool Primary, long? DerivedFrom)>();
            var links = new List<AlarmFloodLink>();

            AlarmEvent? PreviousOn(int deviceKey, int beforeIndex, bool includeLaterFallback = false)
            {
                for (var i = beforeIndex - 1; i >= 0; i--)
                    if ((DeviceOf(ordered[i]) ?? 0) == deviceKey) return ordered[i];
                return includeLaterFallback && earliestByDevice.TryGetValue(deviceKey, out var earliest) ? earliest : null;
            }

            for (var i = 0; i < ordered.Count; i++)
            {
                var e = ordered[i];
                var deviceKey = DeviceOf(e) ?? 0;
                var isEarliestOnDevice = ReferenceEquals(earliestByDevice[deviceKey], e);
                var isRootDevice = rootDevices.Contains(deviceKey);

                if (isRootDevice && isEarliestOnDevice)
                {
                    var isPrimary = e.Id == primaryRoot.Id;
                    roles[e.Id] = ("rootCandidate", isPrimary, null);
                    continue;
                }

                AlarmEvent causeEvent;
                var sameDevicePrevious = PreviousOn(deviceKey, i);
                if (sameDevicePrevious is not null)
                {
                    // 同设备上的后续报警，归到该设备前一条报警（形成同设备内的传播链）。
                    causeEvent = sameDevicePrevious;
                }
                else
                {
                    var ancestorDevices = devicesInGroup
                        .Where(oid => oid != 0 && deviceKey != 0 && oid != deviceKey
                            && ancestors.TryGetValue(deviceKey, out var anc) && anc.Contains(oid))
                        .ToList();
                    var causeDeviceKey = 0;
                    if (ancestorDevices.Count > 0)
                    {
                        // 只保留“最近的上游”：被组内另一个上游设备指向的祖先设备不是最近上游。
                        var nearest = ancestorDevices
                            .Where(a => !ancestorDevices.Any(other => other != a
                                && ancestors.TryGetValue(other, out var otherAnc) && otherAnc.Contains(a)))
                            .ToList();
                        var primaryRootDeviceKey = DeviceOf(primaryRoot) ?? 0;
                        if (nearest.Count > 0)
                        {
                            causeDeviceKey = primaryRootDeviceKey != 0 && nearest.Contains(primaryRootDeviceKey)
                                ? primaryRootDeviceKey
                                : nearest.OrderBy(a => earliestByDevice[a].StartTs).ThenBy(a => a).First();
                        }
                    }
                    if (causeDeviceKey == 0) causeDeviceKey = DeviceOf(primaryRoot) ?? 0;
                    causeEvent = PreviousOn(causeDeviceKey, i, includeLaterFallback: true) ?? primaryRoot;
                }

                var causeDeviceId = DeviceOf(causeEvent);
                var eventDeviceId = deviceKey == 0 ? (int?)null : deviceKey;
                roles[e.Id] = ("derived", false, causeEvent.Id);
                links.Add(new AlarmFloodLink(causeEvent.Id, e.Id, causeDeviceId, eventDeviceId, FindRelation(deps, causeDeviceId, eventDeviceId)));
            }

            var eventOutputs = new List<AlarmFloodEvent>(ordered.Count);
            foreach (var e in ordered)
            {
                var deviceId = DeviceOf(e);
                var role = roles[e.Id];
                var durationMs = Math.Max(0, (e.EndTs ?? now) - e.StartTs);
                var oeeMs = input.OeeDowntimeMs.TryGetValue(e.Id, out var linked) && linked > 0 ? linked : (long?)null;
                var advice = BuildAdvice(e, deviceId, role.Role == "rootCandidate");
                eventOutputs.Add(new AlarmFloodEvent(
                    e.Id, e.RuleId, e.TagId, deviceId, DeviceNameOf(deviceId), e.GatewayId,
                    e.Level, e.Category, e.Message, e.MessageEn,
                    e.StartTs, e.EndTs, e.AckTs, e.AckUser, AlarmStates.Of(e), e.AckTs is not null, e.EndTs is not null,
                    e.Shelved, e.Suppressed, e.SuppressReason, e.Chattering, e.FirstOut, e.FirstUp, e.Simulated,
                    role.Role, role.Primary, role.DerivedFrom,
                    durationMs, oeeMs ?? durationMs, oeeMs,
                    advice));
            }

            var endTs = ordered.Max(e => e.EndTs ?? now);
            var ongoing = ordered.Any(e => e.EndTs is null);
            var rootCauseCandidateCount = eventOutputs.Count(e => e.Role == "rootCandidate");
            var distinctDevices = devicesInGroup.Count(d => d != 0);
            var primaryDeviceKey = DeviceOf(primaryRoot) ?? 0;
            var basis = ordered.Count == 1
                ? "single"
                : distinctDevices <= 1
                    ? "same_device_earliest"
                    : devicesInGroup.Where(d => d != 0 && d != primaryDeviceKey).All(d =>
                        primaryDeviceKey != 0 && ancestors.TryGetValue(d, out var anc) && anc.Contains(primaryDeviceKey))
                        ? "upstream_earliest"
                        : "earliest";

            // 因果链：根因在前，其余按发生顺序（同一时刻按 Id）展开。
            var chainEventIds = new List<long> { primaryRoot.Id };
            chainEventIds.AddRange(eventOutputs
                .Where(e => e.Id != primaryRoot.Id)
                .OrderBy(e => e.StartTs).ThenBy(e => e.Id)
                .Select(e => e.Id));

            var primaryOutput = eventOutputs.First(e => e.Id == primaryRoot.Id);
            return new AlarmFloodGroup(
                GroupId: $"g-{firstEvent.Id}",
                StartTs: firstEvent.StartTs,
                EndTs: endTs,
                Ongoing: ongoing,
                DowntimeMs: Math.Max(0, endTs - firstEvent.StartTs),
                EventCount: eventOutputs.Count,
                RootCauseCandidateCount: rootCauseCandidateCount,
                DerivedCount: eventOutputs.Count(e => e.Role == "derived"),
                SuppressedCount: eventOutputs.Count(e => e.Suppressed),
                CriticalCount: eventOutputs.Count(e => e.Level >= AlarmLevel.Critical),
                HighestLevel: eventOutputs.Max(e => e.Level),
                IsFlood: eventOutputs.Count > floodThreshold && eventOutputs.Count > 1,
                FirstEventId: firstEvent.Id,
                PrimaryRootCauseEventId: primaryOutput.Id,
                PrimaryRootCauseMessage: primaryOutput.Message,
                PrimaryRootCauseDeviceId: primaryOutput.DeviceId,
                PrimaryRootCauseDeviceName: primaryOutput.DeviceName,
                PrimaryRootCauseLevel: primaryOutput.Level,
                RootCauseBasis: basis,
                ChainEventIds: chainEventIds,
                Links: links,
                Events: eventOutputs);
        }

        List<AlarmFloodAdvice> BuildAdvice(AlarmEvent e, int? deviceId, bool includeWorkOrders)
        {
            var list = new List<AlarmFloodAdvice>();
            if (e.RuleId is int ruleId && input.Rules.TryGetValue(ruleId, out var rule)
                && (!string.IsNullOrWhiteSpace(rule.Cause) || !string.IsNullOrWhiteSpace(rule.Action)))
            {
                list.Add(new AlarmFloodAdvice(
                    "rule", string.IsNullOrWhiteSpace(rule.Name) ? $"#{ruleId}" : rule.Name,
                    rule.Cause ?? "", rule.Action ?? "", $"报警规则 #{ruleId}",
                    ruleId, null, null, ""));
            }

            foreach (var k in input.Knowledge)
            {
                if (!MatchesKnowledge(k, e, deviceId)) continue;
                list.Add(new AlarmFloodAdvice(
                    "knowledge", k.Title, k.Cause ?? "", k.Action ?? "", k.Reference ?? "",
                    k.RuleId, k.Id, null, ""));
                if (list.Count >= 6) break;
            }

            if (includeWorkOrders && deviceId is int did)
            {
                var history = input.WorkOrders
                    .Where(w => w.DeviceId == did && !string.IsNullOrWhiteSpace(w.Resolution))
                    .OrderByDescending(w => w.CompletedTs ?? 0).ThenByDescending(w => w.Id)
                    .Take(3);
                foreach (var w in history)
                {
                    list.Add(new AlarmFloodAdvice(
                        "workOrder",
                        string.IsNullOrWhiteSpace(w.Title) ? $"工单 {w.Number}" : $"{w.Number} {w.Title}",
                        "", w.Resolution,
                        string.IsNullOrWhiteSpace(w.FaultCode) ? $"工单 {w.Number}" : $"工单 {w.Number}（故障码 {w.FaultCode}）",
                        null, null, w.Id, w.Number));
                    if (list.Count >= 8) break;
                }
            }
            return list;
        }
    }

    private static List<AlarmChatterStat> BuildChatter(
        IReadOnlyList<AlarmEvent> scoped,
        Func<AlarmEvent, int?> deviceOf,
        Func<int?, string> deviceNameOf,
        int? deviceFilter,
        int chatterThreshold,
        int chatterWindowSec)
    {
        var bySource = new Dictionary<string, List<AlarmEvent>>(StringComparer.Ordinal);
        foreach (var e in scoped)
        {
            var device = deviceOf(e);
            if (deviceFilter is int df && device != df) continue;
            var source = e.RuleId is int rid ? $"r{rid}"
                : e.TagId is int tid ? $"t{tid}"
                : e.DeviceId is int did ? $"d{did}"
                : $"m:{e.Message}";
            if (!bySource.TryGetValue(source, out var list)) bySource[source] = list = [];
            list.Add(e);
        }

        var stats = new List<AlarmChatterStat>(bySource.Count);
        var windowMs = chatterWindowSec * 1000L;
        foreach (var (source, list) in bySource)
        {
            var ordered = list.OrderBy(e => e.StartTs).ThenBy(e => e.Id).ToList();
            var starts = ordered.Select(e => e.StartTs).ToList();
            var (episodes, maxInWindow) = AlarmAnalytics.ChatterEpisodes(starts, chatterThreshold, windowMs);
            var flagged = ordered.Count(e => e.Chattering);
            var first = ordered[0];
            var device = deviceOf(first);
            stats.Add(new AlarmChatterStat(
                source, first.RuleId, first.TagId, device, deviceNameOf(device),
                first.Message, first.Level,
                Activations: ordered.Count,
                Episodes: episodes,
                MaxInWindow: maxInWindow,
                ChatteringEvents: flagged,
                Frequent: episodes > 0 || flagged > 0));
        }
        return stats
            .OrderByDescending(s => s.Episodes).ThenByDescending(s => s.Activations)
            .ThenBy(s => s.Source, StringComparer.Ordinal)
            .Take(100)
            .ToList();
    }

    private static Dictionary<int, HashSet<int>> BuildAncestors(IReadOnlyList<AlarmFloodDependency> deps)
    {
        // 邻接：下游设备 -> 直接上游设备。
        var directUpstream = new Dictionary<int, HashSet<int>>();
        var nodes = new HashSet<int>();
        foreach (var d in deps)
        {
            if (!directUpstream.TryGetValue(d.DownstreamDeviceId, out var set))
                directUpstream[d.DownstreamDeviceId] = set = [];
            set.Add(d.UpstreamDeviceId);
            nodes.Add(d.UpstreamDeviceId);
            nodes.Add(d.DownstreamDeviceId);
        }

        var ancestors = new Dictionary<int, HashSet<int>>(nodes.Count);
        foreach (var node in nodes)
        {
            var set = new HashSet<int>();
            var stack = new Stack<int>();
            if (directUpstream.TryGetValue(node, out var ups))
                foreach (var up in ups) stack.Push(up);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current == node || !set.Add(current)) continue;
                if (directUpstream.TryGetValue(current, out var next))
                    foreach (var n in next) stack.Push(n);
            }
            ancestors[node] = set;
        }
        return ancestors;
    }

    private static bool MatchesKnowledge(AlarmFloodKnowledge k, AlarmEvent e, int? deviceId)
    {
        var hasCriterion = false;
        if (k.RuleId is int ruleId)
        {
            hasCriterion = true;
            if (e.RuleId != ruleId) return false;
        }
        if (k.DeviceId is int knowledgeDevice)
        {
            hasCriterion = true;
            if (deviceId != knowledgeDevice) return false;
        }
        var keywords = SplitKeywords(k.Keywords);
        if (keywords.Count > 0)
        {
            hasCriterion = true;
            var hit = keywords.Any(w =>
                e.Message.Contains(w, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(e.MessageEn) && e.MessageEn.Contains(w, StringComparison.OrdinalIgnoreCase)));
            if (!hit) return false;
        }
        return hasCriterion;
    }

    public static List<string> SplitKeywords(string? keywords)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(keywords)) return result;
        foreach (var part in keywords.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0 && !result.Contains(part, StringComparer.OrdinalIgnoreCase)) result.Add(part);
        }
        return result;
    }

    private static string FindRelation(IReadOnlyList<AlarmFloodDependency> deps, int? fromDevice, int? toDevice)
    {
        if (fromDevice is not int from || toDevice is not int to) return "";
        if (from == to) return "";
        return deps.FirstOrDefault(d => d.UpstreamDeviceId == from && d.DownstreamDeviceId == to)?.Relation ?? "上下游";
    }
}