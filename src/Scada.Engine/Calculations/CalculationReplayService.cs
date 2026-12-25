using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;

namespace Scada.Engine.Calculations;

/// <summary>
/// 配置发布/修改前的历史样本重放对比：
/// 1. 新旧输出逐样本比较并汇总偏差；
/// 2. 单独识别异常输入（缺失/坏质量/过期/仿真）区间，并统计其对每个下游节点/输出的影响。
/// 重放只读历史样本，不写实时缓存与现场。
/// </summary>
public sealed class CalculationReplayService(
    IDbContextFactory<ConfigDbContext> factory,
    IHistoryStore? history,
    IFactoryCalendar? calendar = null,
    IOptions<ScadaSettings>? options = null)
{
    private const long MaxRangeMs = 31 * 86_400_000L;
    private const int MaxCalculatedSamples = 500;
    private const int MaxJobSamples = 200;

    // P1-6：重放查询默认走底层流式读取并按标签边读边分组，受源点数上限与请求超时保护（超限返回 history_query_read_limit）。
    private Task<IReadOnlyList<HistorySeries>> ReadReplayRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        if (history is null) return Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        var settings = options?.Value ?? new ScadaSettings();
        return history.ReadRawSeriesBoundedAsync(tagIds, from, to, settings.HistoryQueryMaxReadPoints,
            TimeSpan.FromSeconds(Math.Clamp(settings.HistoryQueryTimeoutSeconds, 1, 300)), ct);
    }

    private string TimeZoneId => calendar?.Zone.Id ?? CalcJobEngine.ResolveZone(options?.Value.ShiftTimeZone).Id;
    private TimeZoneInfo Zone => calendar?.Zone ?? CalcJobEngine.ResolveZone(options?.Value.ShiftTimeZone);
    private long CalendarVersion => calendar?.CalendarVersion ?? 0;

    private static void CheckRange(long from, long to)
    {
        if (from <= 0 || to <= from) throw new CalculationRequestException(400, "历史对比时间范围无效：结束时间必须晚于开始时间");
        if (to - from > MaxRangeMs) throw new CalculationRequestException(400, "历史对比时间范围不能超过 31 天");
    }

    private static bool Differs(double? left, double? right)
    {
        if (left.HasValue != right.HasValue) return true;
        if (!left.HasValue) return false;
        return Math.Abs(left.Value - right!.Value) > 1e-9 * Math.Max(1, Math.Max(Math.Abs(left.Value), Math.Abs(right.Value)));
    }

    private static double? Delta(double? oldValue, double? newValue) =>
        oldValue.HasValue && newValue.HasValue ? newValue.Value - oldValue.Value : null;

    private static double? Relative(double? oldValue, double? newValue)
    {
        if (!oldValue.HasValue || !newValue.HasValue || Math.Abs(oldValue.Value) < 1e-12) return null;
        return (newValue.Value - oldValue.Value) / Math.Abs(oldValue.Value) * 100;
    }

    private static CalculationInputTrace? FindTrace(IEnumerable<CalculationExplanation> explanations, int tagId, IEnumerable<CalculationNodeTrace>? chain = null)
    {
        CalculationInputTrace? fallback = null;
        foreach (var explanation in explanations)
            foreach (var input in explanation.Inputs)
                if (input.TagId == tagId)
                {
                    if (input.Simulated || input.Abnormal) return input;
                    fallback ??= input;
                }
        return fallback;
    }

    private static (string Kind, string Reason)? ClassifyInput(CalculationInputTrace trace)
    {
        if (trace.Simulated) return ("Simulated", "仿真数据");
        if (trace.Ts is null) return ("Missing", "缺失");
        if (trace.Quality is TagQuality quality && quality != TagQuality.Good) return ("BadQuality", $"质量非正常（{quality}）");
        if (trace.Issue?.StartsWith("已过期", StringComparison.Ordinal) == true) return ("Stale", trace.Issue);
        if (!trace.Fresh) return ("Stale", trace.Issue ?? "已过期");
        if (trace.Abnormal) return ("Abnormal", trace.Issue ?? "异常");
        return null;
    }

    private static string QualityText(TagValue? value) => value?.Quality.ToString() ?? "None";
    private static double? ValueOf(TagValue? value) => value is not null && double.IsFinite(value.Value) ? value.Value : null;

    private static Tag MapCandidate(CalculatedTagRequest request, Tag? existing, int id)
    {
        var candidate = new Tag
        {
            Id = id,
            Kind = TagKind.Calculated,
            DeviceId = null,
            Name = request.Name?.Trim() ?? "",
            Expression = request.Expression?.Trim() ?? "",
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Unit = string.IsNullOrWhiteSpace(request.Unit) ? null : request.Unit.Trim(),
            DataType = TagDataType.Double,
            Scale = 1,
            Offset = 0,
            Writable = false,
            CalculationEnabled = request.Enabled,
            CalculationIntervalMs = request.IntervalMs,
            InputMaxAgeMs = request.InputMaxAgeMs,
            ArchiveMode = request.ArchiveMode,
            Deadband = request.Deadband,
            ArchivePeriodSec = request.ArchivePeriodSec,
            AreaId = request.AreaId is > 0 ? request.AreaId : null,
            CalculationRevision = existing is null ? 1 : checked(existing.CalculationRevision + 1)
        };
        var error = ConfigurationValidator.Tag(candidate);
        if (error is not null) throw new CalculationRequestException(400, error);
        return candidate;
    }

    private static HashSet<int> ReachablePhysicalInputs(int rootId, IReadOnlyDictionary<int, Tag> tags)
    {
        var result = new HashSet<int>();
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!visited.Add(id) || !tags.TryGetValue(id, out var tag)) continue;
            if (tag.Kind != TagKind.Calculated)
            {
                if (tag.Kind == TagKind.Physical) result.Add(id);
                continue;
            }
            try
            {
                foreach (var dependency in TagExpression.Compile(tag.Expression).Dependencies) stack.Push(dependency);
            }
            catch (TagExpressionException) { /* 无效公式在编译计算图时已处理 */ }
        }
        return result;
    }

    private Dictionary<int, HashSet<int>> BuildDependencyMap(IReadOnlyDictionary<int, Tag> tags)
    {
        var map = new Dictionary<int, HashSet<int>>();
        foreach (var tag in tags.Values.Where(x => x.Kind == TagKind.Calculated))
            try { map[tag.Id] = TagExpression.Compile(tag.Expression).Dependencies.ToHashSet(); }
            catch (TagExpressionException) { map[tag.Id] = []; }
        return map;
    }

    private static bool DependsOn(int nodeId, int inputId, IReadOnlyDictionary<int, HashSet<int>> dependencies, HashSet<int>? visited = null)
    {
        visited ??= [];
        if (!visited.Add(nodeId)) return false;
        if (!dependencies.TryGetValue(nodeId, out var deps)) return false;
        foreach (var dep in deps)
        {
            if (dep == inputId) return true;
            if (dependencies.ContainsKey(dep) && DependsOn(dep, inputId, dependencies, visited)) return true;
        }
        return false;
    }

    private sealed class AbnormalAccumulator
    {
        public sealed class Window
        {
            public required int TagId;
            public required string Name;
            public required string Kind;
            public required string Reason;
            public required long From;
            public long To;
            public int Samples;
        }

        public sealed class Effect
        {
            public required int TagId;
            public required string Name;
            public required string Output;
            public int AbnormalSamples;
            public int ChangedSamples;
            public double? MaxDelta;
            public string? Example;
        }

        public readonly List<Window> Windows = [];
        public readonly Dictionary<(int TagId, int NodeId), Effect> Effects = new();
        private readonly Dictionary<(int TagId, string Kind), Window> _open = new();

        public void BeginEvent(long ts, IReadOnlyDictionary<int, (string Name, string Kind, string Reason)> abnormal,
            IReadOnlyDictionary<int, (double? Value, string Quality)> oldNodes,
            IReadOnlyDictionary<int, (double? Value, string Quality)> newNodes,
            IReadOnlyDictionary<int, string> nodeNames,
            Dictionary<int, HashSet<int>> oldDependencies, Dictionary<int, HashSet<int>> newDependencies)
        {
            foreach (var key in _open.Keys.ToArray())
                if (!abnormal.ContainsKey(key.TagId) || abnormal[key.TagId].Kind != key.Kind || _open[key] is null)
                {
                    var window = _open[key];
                    if (window is not null && !(abnormal.TryGetValue(key.TagId, out var current) && current.Kind == key.Kind))
                    {
                        window.To = Math.Max(window.To, ts);
                        Windows.Add(window);
                        _open.Remove(key);
                    }
                }
            foreach (var (tagId, info) in abnormal)
            {
                var key = (tagId, info.Kind);
                if (!_open.TryGetValue(key, out var window))
                {
                    window = new Window { TagId = tagId, Name = info.Name, Kind = info.Kind, Reason = info.Reason, From = ts, To = ts, Samples = 0 };
                    _open[key] = window;
                }
                window.To = ts;
                window.Samples++;
                var nodeIds = oldNodes.Keys.Concat(newNodes.Keys).Distinct();
                foreach (var nodeId in nodeIds)
                {
                    if (nodeId == tagId) continue;
                    var depends = (oldDependencies.ContainsKey(nodeId) && DependsOn(nodeId, tagId, oldDependencies))
                        || (newDependencies.ContainsKey(nodeId) && DependsOn(nodeId, tagId, newDependencies));
                    if (!depends) continue;
                    oldNodes.TryGetValue(nodeId, out var oldNode);
                    newNodes.TryGetValue(nodeId, out var newNode);
                    var changed = oldNode.Quality != newNode.Quality || Differs(oldNode.Value, newNode.Value);
                    var delta = Delta(oldNode.Value, newNode.Value);
                    if (!Effects.TryGetValue((tagId, nodeId), out var effect))
                    {
                        effect = new Effect { TagId = nodeId, Name = nodeNames.GetValueOrDefault(nodeId, $"#{nodeId}"), Output = nodeNames.GetValueOrDefault(nodeId, $"#{nodeId}") };
                        Effects[(tagId, nodeId)] = effect;
                    }
                    effect.AbnormalSamples++;
                    if (changed)
                    {
                        effect.ChangedSamples++;
                        if (Math.Abs(delta ?? 0) > Math.Abs(effect.MaxDelta ?? 0)) effect.MaxDelta = delta;
                        effect.Example ??= $"旧 {oldNode.Value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "无值"}（{oldNode.Quality}）→ 新 {newNode.Value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "无值"}（{newNode.Quality}）";
                    }
                }
            }
        }

        public void End(long toTs)
        {
            foreach (var window in _open.Values)
            {
                window.To = Math.Max(window.To, toTs);
                Windows.Add(window);
            }
            _open.Clear();
        }

        public IReadOnlyList<CalculationAbnormalImpact> Build()
        {
            var result = new List<CalculationAbnormalImpact>();
            foreach (var group in Windows.GroupBy(x => x.TagId).OrderBy(x => x.Key))
            {
                var name = group.First().Name;
                // 同一输入可能因不同原因分窗，先按 (TagId, Kind) 合并相邻窗口。
                var windows = group.OrderBy(x => x.From)
                    .Select(x => new CalculationAbnormalWindow(group.Key, name, x.From, x.To, x.Kind, x.Reason, x.Samples))
                    .ToArray();
                var downstream = Effects.Where(pair => pair.Key.TagId == group.Key)
                    .Select(pair => new CalculationDownstreamEffect(pair.Value.TagId, pair.Value.Name, pair.Value.Output,
                        pair.Value.AbnormalSamples, pair.Value.ChangedSamples, pair.Value.MaxDelta, pair.Value.Example))
                    .OrderByDescending(x => x.ChangedSamples).ThenBy(x => x.TagId).ToArray();
                result.Add(new CalculationAbnormalImpact(group.Key, name, windows, downstream));
            }
            return result;
        }
    }

    private static double? MaxAbs(double? current, double? delta) =>
        delta is null ? current : Math.Max(Math.Abs(current ?? 0), Math.Abs(delta.Value));

    public async Task<CalculationCompareResult> CompareCalculatedAsync(int? id, CalculatedTagRequest request, long from, long to, CancellationToken ct)
    {
        CheckRange(from, to);
        if (history is null) throw new CalculationRequestException(400, "历史存储不可用，无法进行历史样本对比");
        await using var db = await factory.CreateDbContextAsync(ct);
        var dbTags = await db.Tags.AsNoTracking().ToListAsync(ct);
        var devices = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var existing = id is int existingId ? dbTags.SingleOrDefault(x => x.Id == existingId && x.Kind == TagKind.Calculated) : null;
        if (id is not null && existing is null) throw new CalculationRequestException(404, "计算测点不存在");
        var rootId = existing?.Id ?? 0;
        var candidate = MapCandidate(request, existing, rootId);
        var oldTags = dbTags;
        var newTags = dbTags.Where(x => existing is null || x.Id != existing.Id).Append(candidate).ToList();
        var oldMap = oldTags.ToDictionary(x => x.Id);
        var newMap = newTags.ToDictionary(x => x.Id);
        var oldDependencies = BuildDependencyMap(oldMap);
        var newDependencies = BuildDependencyMap(newMap);
        IReadOnlyList<CalculationNode>? oldPlan = null;
        try
        {
            if (existing is not null) oldPlan = CalculationGraph.Compile(oldTags);
            var newPlan = CalculationGraph.Compile(newTags);
            var inputIds = ReachablePhysicalInputs(rootId, oldMap);
            inputIds.UnionWith(ReachablePhysicalInputs(rootId, newMap));
            if (inputIds.Count == 0)
            {
                // 常量公式：从一个采样时刻开始比较即可。
                var padding = 0L;
                var result = await ReplayCalculatedAsync(db, id, existing, candidate, oldPlan, newPlan, oldMap, newMap, devices,
                    oldDependencies, newDependencies, inputIds, from, to, padding, ct);
                return result;
            }
            var maxAge = newMap.Values.Where(x => x.Kind == TagKind.Calculated).Select(x => (long)x.InputMaxAgeMs).DefaultIfEmpty(15000).Max();
            return await ReplayCalculatedAsync(db, id, existing, candidate, oldPlan, newPlan, oldMap, newMap, devices,
                oldDependencies, newDependencies, inputIds, from, to, Math.Min(maxAge, 3_600_000), ct);
        }
        catch (TagExpressionException ex) { throw new CalculationRequestException(400, ex.Message); }
    }

    private async Task<CalculationCompareResult> ReplayCalculatedAsync(
        ConfigDbContext db, int? id, Tag? existing, Tag candidate,
        IReadOnlyList<CalculationNode>? oldPlan, IReadOnlyList<CalculationNode> newPlan,
        IReadOnlyDictionary<int, Tag> oldMap, IReadOnlyDictionary<int, Tag> newMap, IReadOnlyDictionary<int, Device> devices,
        Dictionary<int, HashSet<int>> oldDependencies, Dictionary<int, HashSet<int>> newDependencies,
        HashSet<int> inputIds, long from, long to, long padding, CancellationToken ct)
    {
        var rootId = existing?.Id ?? 0;
        var historyFrom = Math.Max(0, from - padding);
        IReadOnlyList<HistorySeries> series = inputIds.Count == 0
            ? []
            : await ReadReplayRawAsync(inputIds, historyFrom, to - 1, ct);
        var pointsByTag = series.Where(x => inputIds.Contains(x.TagId)).ToDictionary(x => x.TagId, x => x.Points.OrderBy(p => p.Ts).ToList());
        var eventTimes = inputIds.Count == 0
            ? [from]
            : pointsByTag.Values.SelectMany(x => x).Where(p => p.Ts >= from && p.Ts < to).Select(p => p.Ts).Distinct().Order().ToArray();
        if (eventTimes.Length == 0) eventTimes = [from];
        var cursors = inputIds.ToDictionary(x => x, _ => 0);
        var latest = new Dictionary<int, HistoryPoint>();
        var windows = new AbnormalAccumulator();
        var nodeNames = new Dictionary<int, string>();
        foreach (var pair in newMap) if (pair.Value.Kind == TagKind.Calculated) nodeNames[pair.Key] = pair.Value.Name;
        foreach (var pair in oldMap) if (pair.Value.Kind == TagKind.Calculated) nodeNames.TryAdd(pair.Key, pair.Value.Name);

        int sampleCount = 0, changedCount = 0, oldGood = 0, newGood = 0, abnormalSamples = 0, changedDuringAbnormal = 0;
        double? maxAbsDelta = null, sumAbsDelta = null, maxDeltaDuringAbnormal = null;
        int pairCount = 0;
        double? lastOld = null, lastNew = null;
        var samples = new List<CalculationReplaySample>();
        var truncated = false;

        foreach (var ts in eventTimes)
        {
            foreach (var tagId in inputIds)
            {
                if (!pointsByTag.TryGetValue(tagId, out var list)) continue;
                var index = cursors[tagId];
                while (index < list.Count && list[index].Ts <= ts)
                {
                    latest[tagId] = list[index];
                    index++;
                }
                cursors[tagId] = index;
            }
            var baseState = latest.ToDictionary(pair => pair.Key,
                pair => new TagValue(pair.Key, pair.Value.Value, pair.Value.Quality, pair.Value.Ts, Simulated: pair.Value.Simulated));
            var oldNodes = EvaluatePlan(oldPlan, oldMap, baseState, ts, devices);
            var newNodes = EvaluatePlan(newPlan, newMap, baseState, ts, devices);
            var oldRoot = oldNodes.GetValueOrDefault(rootId);
            var newRoot = newNodes.GetValueOrDefault(rootId);
            var oldValue = ValueOf(oldRoot?.Value);
            var newValue = ValueOf(newRoot?.Value);
            var oldQuality = QualityText(oldRoot?.Value);
            var newQuality = QualityText(newRoot?.Value);
            var simulated = oldRoot?.Explanation?.Simulated == true || newRoot?.Explanation?.Simulated == true ||
                oldRoot?.Value?.Simulated == true || newRoot?.Value?.Simulated == true;

            var abnormal = new Dictionary<int, (string Name, string Kind, string Reason)>();
            foreach (var explanation in oldNodes.Values.Select(x => x.Explanation).Concat(newNodes.Values.Select(x => x.Explanation)).Where(x => x is not null))
                foreach (var input in explanation!.Inputs)
                    if (ClassifyInput(input) is { } classified && !abnormal.ContainsKey(input.TagId))
                        abnormal[input.TagId] = (input.Name, classified.Kind, classified.Reason);
            // 兼容通过上游计算节点的解释仍能看到物理输入，这里已遍历整条依赖图的所有节点。

            var oldComparable = oldNodes.ToDictionary(pair => pair.Key, pair => (ValueOf(pair.Value.Value), QualityText(pair.Value.Value)));
            var newComparable = newNodes.ToDictionary(pair => pair.Key, pair => (ValueOf(pair.Value.Value), QualityText(pair.Value.Value)));
            windows.BeginEvent(ts, abnormal, oldComparable, newComparable, nodeNames, oldDependencies, newDependencies);

            sampleCount++;
            if (oldQuality == nameof(TagQuality.Good)) oldGood++;
            if (newQuality == nameof(TagQuality.Good)) newGood++;
            var changed = oldQuality != newQuality || Differs(oldValue, newValue);
            if (changed) changedCount++;
            var delta = Delta(oldValue, newValue);
            maxAbsDelta = MaxAbs(maxAbsDelta, delta);
            if (delta.HasValue) { sumAbsDelta = (sumAbsDelta ?? 0) + Math.Abs(delta.Value); pairCount++; }
            var abnormalAtT = abnormal.Count > 0;
            if (abnormalAtT) abnormalSamples++;
            if (abnormalAtT && changed)
            {
                changedDuringAbnormal++;
                maxDeltaDuringAbnormal = MaxAbs(maxDeltaDuringAbnormal, delta);
            }
            lastOld = oldValue; lastNew = newValue;
            if (samples.Count < MaxCalculatedSamples)
                samples.Add(new CalculationReplaySample(ts, oldValue, oldQuality, newValue, newQuality, simulated, abnormalAtT));
            else truncated = true;
        }
        windows.End(to);
        var outputs = new[]
        {
            new CalculationOutputDiff(candidate.Name, rootId, lastOld, lastNew, Delta(lastOld, lastNew), maxAbsDelta,
                pairCount == 0 ? null : sumAbsDelta / pairCount, sampleCount, changedCount, oldGood, newGood,
                abnormalSamples, changedDuringAbnormal, maxDeltaDuringAbnormal)
        };
        var impacts = windows.Build();
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"历史样本 {sampleCount} 个：旧公式 v{existing?.CalculationRevision.ToString(CultureInfo.InvariantCulture) ?? "-"} → 新公式 v{candidate.CalculationRevision}，输出变化 {changedCount} 个样本，最大偏差 {(maxAbsDelta?.ToString("0.####", CultureInfo.InvariantCulture) ?? "0")}；异常输入 {impacts.Count} 个，其中 {impacts.Sum(x => x.Downstream.Sum(d => d.ChangedSamples))} 次下游变化受异常输入影响");
        return new CalculationCompareResult("calculated", id, candidate.Name, existing?.Expression ?? "", existing?.CalculationRevision,
            candidate.Expression, candidate.CalculationRevision, from, to, TimeZoneId, CalendarVersion, outputs, impacts,
            samples, truncated, summary);
    }

    private sealed record NodeEvaluation(Tag? Tag, TagValue? Value, CalculationExplanation? Explanation);

    private static Dictionary<int, NodeEvaluation> EvaluatePlan(
        IReadOnlyList<CalculationNode>? plan, IReadOnlyDictionary<int, Tag> tags, Dictionary<int, TagValue> baseState,
        long ts, IReadOnlyDictionary<int, Device> devices)
    {
        var result = new Dictionary<int, NodeEvaluation>();
        if (plan is null) return result;
        var state = new Dictionary<int, TagValue>(baseState);
        foreach (var node in plan)
        {
            var evaluation = CalculationEvaluator.EvaluateWithTrace(node.Tag, node.Expression, tags, devices,
                id => state.GetValueOrDefault(id), ts, long.MinValue, state.GetValueOrDefault(node.Tag.Id));
            state[node.Tag.Id] = evaluation.Value;
            result[node.Tag.Id] = new NodeEvaluation(node.Tag, evaluation.Value, evaluation.Explanation);
        }
        return result;
    }

    public async Task<CalculationCompareResult> CompareJobAsync(CalcJob? existing, CalcJob candidate, long from, long to, CancellationToken ct)
    {
        CheckRange(from, to);
        if (history is null) throw new CalculationRequestException(400, "历史存储不可用，无法进行历史样本对比");
        if (candidate.Kind == CalcJobKind.CSharp || existing?.Kind == CalcJobKind.CSharp)
            throw new CalculationRequestException(400, "C# 脚本不支持历史样本离线重放");
        if (existing is not null) CalcJobPublishedSync.UsePublished(existing);
        IReadOnlyList<int> oldInputs = existing is null ? [] : CalculationJobReplay.InputIds(existing);
        var newInputs = CalculationJobReplay.InputIds(candidate);
        var inputIds = oldInputs.Concat(newInputs).Distinct().ToArray();
        var series = inputIds.Length == 0 ? [] : await ReadReplayRawAsync(inputIds, from, to - 1, ct);
        var historyMap = series.ToDictionary(x => x.TagId, x => (IReadOnlyList<HistoryPoint>)x.Points.OrderBy(p => p.Ts).ToList());
        foreach (var id in inputIds) if (!historyMap.ContainsKey(id)) historyMap[id] = [];
        var zone = Zone;
        var oldReplay = existing is null ? null : CalculationJobReplay.Replay(existing, historyMap, from, to, zone);
        var newReplay = CalculationJobReplay.Replay(candidate, historyMap, from, to, zone);
        IReadOnlyDictionary<long, JobReplayEvent> oldEvents = oldReplay is null ? new Dictionary<long, JobReplayEvent>() : oldReplay.Events.ToDictionary(x => x.Ts);
        IReadOnlyDictionary<long, JobReplayEvent> newEvents = newReplay.Events.ToDictionary(x => x.Ts);
        var times = oldEvents.Keys.Concat(newEvents.Keys).Distinct().Order().ToArray();
        if (times.Length == 0) times = [from];
        var outputNames = newReplay.OutputNames.Concat(oldReplay?.OutputNames ?? []).Distinct().ToArray();
        var windowAccumulator = new AbnormalAccumulator();
        var outputNamesMap = outputNames.Select((name, index) => (Id: -(index + 1), name)).ToDictionary(x => x.Id, x => x.name);
        var outputToId = outputNames.Select((name, index) => (Id: -(index + 1), name)).ToDictionary(x => x.name, x => x.Id);
        await using var nameDb = await factory.CreateDbContextAsync(ct);
        var tagNames = await nameDb.Tags.AsNoTracking().Where(x => inputIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var newDeps = outputNames.ToDictionary(name => outputToId[name], _ => new HashSet<int>(inputIds));
        var oldDepsByOutput = outputNames.ToDictionary(name => outputToId[name], _ => new HashSet<int>(oldInputs));

        var stats = outputNames.ToDictionary(name => name, _ => new OutputStats());
        var samples = new List<CalculationJobReplaySample>();
        var truncated = false;
        foreach (var ts in times)
        {
            IReadOnlyDictionary<long, JobReplayEvent> oldEventLookup = oldEvents;
            IReadOnlyDictionary<long, JobReplayEvent> newEventLookup = newEvents;
            oldEventLookup.TryGetValue(ts, out var oldEvent);
            newEventLookup.TryGetValue(ts, out var newEvent);
            var abnormal = new Dictionary<int, (string Name, string Kind, string Reason)>();
            if (oldEvent is not null) foreach (var item in oldEvent.AbnormalInputs) abnormal.TryAdd(item.TagId, (tagNames.GetValueOrDefault(item.TagId, $"#{item.TagId}"), item.Kind, item.Reason));
            if (newEvent is not null) foreach (var item in newEvent.AbnormalInputs) abnormal.TryAdd(item.TagId, (tagNames.GetValueOrDefault(item.TagId, $"#{item.TagId}"), item.Kind, item.Reason));
            var abnormalAtT = abnormal.Count > 0;
            IReadOnlyDictionary<string, double?> oldOutputs = oldEvent?.Outputs ?? new Dictionary<string, double?>();
            IReadOnlyDictionary<string, double?> newOutputs = newEvent?.Outputs ?? new Dictionary<string, double?>();
            IReadOnlyDictionary<string, bool> oldGoodMap = oldEvent?.OutputGood ?? new Dictionary<string, bool>();
            IReadOnlyDictionary<string, bool> newGoodMap = newEvent?.OutputGood ?? new Dictionary<string, bool>();
            var oldNodeMap = outputNames.ToDictionary(name => outputToId[name], name => (oldOutputs.GetValueOrDefault(name), (oldEvent is not null && oldGoodMap.GetValueOrDefault(name) ? "Good" : (oldEvent?.Quality ?? "None"))));
            var newNodeMap = outputNames.ToDictionary(name => outputToId[name], name => (newOutputs.GetValueOrDefault(name), (newEvent is not null && newGoodMap.GetValueOrDefault(name) ? "Good" : (newEvent?.Quality ?? "None"))));
            windowAccumulator.BeginEvent(ts, abnormal, oldNodeMap, newNodeMap, outputNamesMap, oldDepsByOutput, newDeps);

            foreach (var name in outputNames)
            {
                var hasOld = oldEvent is not null && oldOutputs.ContainsKey(name);
                var hasNew = newEvent is not null && newOutputs.ContainsKey(name);
                var oldValue = hasOld ? oldOutputs[name] : null;
                var newValue = hasNew ? newOutputs[name] : null;
                var oldQ = hasOld ? (oldGoodMap.GetValueOrDefault(name) ? "Good" : oldEvent!.Quality) : "None";
                var newQ = hasNew ? (newGoodMap.GetValueOrDefault(name) ? "Good" : newEvent!.Quality) : "None";
                var stat = stats[name];
                stat.SampleCount++;
                if (oldQ == nameof(TagQuality.Good)) stat.OldGood++;
                if (newQ == nameof(TagQuality.Good)) stat.NewGood++;
                var changed = oldQ != newQ || Differs(oldValue, newValue);
                var delta = Delta(oldValue, newValue);
                if (changed) stat.Changed++;
                stat.MaxAbsDelta = MaxAbs(stat.MaxAbsDelta, delta);
                if (delta.HasValue) { stat.SumAbs += Math.Abs(delta.Value); stat.Pairs++; }
                if (abnormalAtT) stat.AbnormalSamples++;
                if (abnormalAtT && changed) { stat.ChangedDuringAbnormal++; stat.MaxDeltaDuringAbnormal = MaxAbs(stat.MaxDeltaDuringAbnormal, delta); }
                stat.LastOld = oldValue; stat.LastNew = newValue;
            }
            if (samples.Count < MaxJobSamples)
                samples.Add(new CalculationJobReplaySample(ts, new Dictionary<string, double?>(oldOutputs), new Dictionary<string, double?>(newOutputs),
                    oldEvent?.Quality ?? "None", newEvent?.Quality ?? "None",
                    oldEvent?.Simulated == true || newEvent?.Simulated == true, abnormalAtT));
            else truncated = true;
        }
        windowAccumulator.End(to);

        var outputs = outputNames.Select(name =>
        {
            var stat = stats[name];
            return new CalculationOutputDiff(name, 0, stat.LastOld, stat.LastNew, Delta(stat.LastOld, stat.LastNew),
                stat.MaxAbsDelta, stat.Pairs == 0 ? null : stat.SumAbs / stat.Pairs, stat.SampleCount, stat.Changed,
                stat.OldGood, stat.NewGood, stat.AbnormalSamples, stat.ChangedDuringAbnormal, stat.MaxDeltaDuringAbnormal);
        }).ToArray();
        var impacts = windowAccumulator.Build();
        var newVersion = CalculationExplanationBuilder.JobFormulaVersion(candidate);
        var oldVersion = existing is null ? null : (long?)CalculationExplanationBuilder.JobFormulaVersion(existing);
        var changedSamples = outputs.Length == 0 ? 0 : outputs.Max(x => x.ChangedSamples);
        var maxDelta = outputs.Select(x => x.MaxAbsDelta).Where(x => x.HasValue).Select(x => Math.Abs(x!.Value)).DefaultIfEmpty(0).Max();
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"历史样本 {times.Length} 个：旧公式 v{oldVersion?.ToString(CultureInfo.InvariantCulture) ?? "-"} → 新公式 v{newVersion}，输出变化 {changedSamples} 个样本，最大偏差 {maxDelta.ToString("0.####", CultureInfo.InvariantCulture)}；异常输入 {impacts.Count} 个");
        return new CalculationCompareResult("calc-job", existing?.Id ?? (candidate.Id == 0 ? null : candidate.Id), candidate.Name,
            existing is null ? "" : CalculationExplanationBuilder.JobFormula(existing), oldVersion,
            CalculationExplanationBuilder.JobFormula(candidate), newVersion, from, to, TimeZoneId, CalendarVersion,
            outputs, impacts, [], truncated, summary, samples);
    }

    private sealed class OutputStats
    {
        public double? LastOld;
        public double? LastNew;
        public double? MaxAbsDelta;
        public double SumAbs;
        public int Pairs;
        public int SampleCount;
        public int Changed;
        public int OldGood;
        public int NewGood;
        public int AbnormalSamples;
        public int ChangedDuringAbnormal;
        public double? MaxDeltaDuringAbnormal;
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<HistoryPoint>>> QueryHistoryAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken ct)
    {
        if (history is null) throw new CalculationRequestException(400, "历史存储不可用，无法进行历史样本对比");
        if (tagIds.Count == 0) return new Dictionary<int, IReadOnlyList<HistoryPoint>>();
        var series = await ReadReplayRawAsync(tagIds, from, to, ct);
        var map = series.ToDictionary(x => x.TagId, x => (IReadOnlyList<HistoryPoint>)x.Points.OrderBy(p => p.Ts).ToList());
        foreach (var id in tagIds) map.TryAdd(id, []);
        return map;
    }
}
