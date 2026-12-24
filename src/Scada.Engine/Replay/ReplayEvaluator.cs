using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Engine.Alarms;

namespace Scada.Engine.Replay;

public sealed record ReplayEvaluationResult(
    IReadOnlyList<ReplayAlarmEvent> AlarmEvents,
    IReadOnlyList<ReplayCalcSample> CalcSamples,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 隔离内存中的报警/计算重算器：直接复用生产的 AlarmEvaluator、CalculationGraph 与 CalculationEvaluator，
/// 但不打开数据库、实时缓存、通知或控制通道。输入按到达时间、事件序号稳定处理，延时报警由虚拟定时队列驱动。
/// </summary>
public sealed class ReplayEvaluator
{
    public ReplayEvaluationResult Evaluate(ReplayPackage package)
    {
        var config = package.Configuration;
        var tags = config.Tags.ToDictionary(x => x.Id);
        var devices = config.Devices.ToDictionary(x => x.Id);
        var rules = config.AlarmRules.Where(x => x.Enabled && !x.OutOfService).OrderBy(x => x.Id).ToList();
        var ruleById = rules.ToDictionary(x => x.Id);
        var rulesByTrigger = new Dictionary<int, List<AlarmRule>>();
        var expressions = new Dictionary<int, TagExpression?>();
        foreach (var rule in rules)
        {
            AddTrigger(rule.TagId, rule);
            if (rule.Type != AlarmRuleType.Expression || string.IsNullOrWhiteSpace(rule.Expression)) continue;
            try
            {
                var expression = TagExpression.Compile(rule.Expression);
                expressions[rule.Id] = expression;
                foreach (var dependency in expression.Dependencies) AddTrigger(dependency, rule);
            }
            catch (TagExpressionException)
            {
                expressions[rule.Id] = null;
            }
        }

        void AddTrigger(int tagId, AlarmRule rule)
        {
            if (!rulesByTrigger.TryGetValue(tagId, out var list))
            {
                list = [];
                rulesByTrigger[tagId] = list;
            }
            if (!list.Any(x => x.Id == rule.Id)) list.Add(rule);
        }

        var calcNodes = CalculationGraph.Compile(config.Tags);
        var calcById = calcNodes.ToDictionary(x => x.Tag.Id);
        var calcDependencies = calcById.ToDictionary(x => x.Key, x => x.Value.Expression.Dependencies.ToHashSet());
        var calcSequence = 0L;
        IReadOnlyList<CalculationNode> AffectedCalculated(HashSet<int> changed)
        {
            var result = new List<CalculationNode>();
            foreach (var node in calcNodes)
            {
                if (changed.Contains(node.Tag.Id)) continue;
                var pending = new Stack<int>(node.Expression.Dependencies);
                var seen = new HashSet<int>();
                while (pending.Count > 0)
                {
                    var id = pending.Pop();
                    if (!seen.Add(id)) continue;
                    if (changed.Contains(id)) { result.Add(node); pending.Clear(); break; }
                    if (calcDependencies.TryGetValue(id, out var children))
                        foreach (var child in children) pending.Push(child);
                }
            }
            // Compile 返回拓扑序，但按依赖触发时仍按原拓扑顺序输出。
            var affectedIds = result.Select(x => x.Tag.Id).ToHashSet();
            return calcNodes.Where(x => affectedIds.Contains(x.Tag.Id)).ToList();
        }

        var samples = package.Samples.OrderBy(x => x.ArrivalTs).ThenBy(x => x.Sequence).ThenBy(x => x.TagId).ToList();
        var horizon = Math.Max(
            package.Scenario is { } scenario ? scenario.StartUtcMs + scenario.DurationMs : 0,
            samples.Count == 0 ? 0 : samples.Max(x => x.ArrivalTs));
        if (horizon <= 0) return new([], [], ["回放包没有可处理的时间范围"]);
        var loadedAt = Math.Min(horizon, samples.Count == 0 ? horizon : samples.Min(x => x.ArrivalTs)) - 1;
        var cache = new Dictionary<int, TagValue>();
        var evaluator = new AlarmEvaluator();
        var due = new SortedSet<(long At, int RuleId)>();
        var calculatorPrevious = new Dictionary<int, TagValue>();
        var alarms = new List<ReplayAlarmEvent>();
        var calcSamples = new List<ReplayCalcSample>();
        var warnings = new List<string>();
        if (expressions.Any(x => x.Value is null))
            foreach (var bad in expressions.Where(x => x.Value is null))
                warnings.Add($"报警规则 #{bad.Key} 表达式无法编译，将保持无法判定状态");
        if (package.Manifest.Kind == ReplayFormat.KindFieldCapture && package.Manifest.TimeShiftMs != 0)
            warnings.Add($"现场包已整体平移 {package.Manifest.TimeShiftMs}ms，对比以包内时间为准");

        long StaleWindow(Tag tag)
        {
            if (tag.Kind == TagKind.Calculated) return Math.Max(15_000L, tag.CalculationIntervalMs * 3L);
            var poll = tag.DeviceId is int deviceId && devices.TryGetValue(deviceId, out var device) ? Math.Max(1, device.PollIntervalMs) : 1000;
            return Math.Max(15_000L, (tag.ScanRateMs ?? poll) * 3L);
        }

        TagValue? At(TagValue? value, int tagId, long now)
        {
            if (value is null) return null;
            if (!tags.TryGetValue(tagId, out var tag)) return value;
            return now - value.Ts > StaleWindow(tag) ? value with { Quality = TagQuality.Bad, Error = "回放：输入已过期" } : value;
        }

        void Reschedule(long afterTs)
        {
            due.Clear();
            foreach (var rule in rules)
                if (evaluator.NextTimerDue(rule) is long at && at > afterTs && at <= horizon) due.Add((at, rule.Id));
        }

        void EvaluateRules(IEnumerable<AlarmRule> activeRules, long now, TagValue? fallback = null)
        {
            foreach (var group in activeRules.GroupBy(x => x.TagId).OrderBy(x => x.Key))
            {
                if (!tags.TryGetValue(group.Key, out var tag)) continue;
                var primary = At(cache.GetValueOrDefault(group.Key) ?? fallback, group.Key, now);
                if (primary is null) continue;
                var transitions = evaluator.Evaluate(
                    tag,
                    primary,
                    group.OrderBy(x => x.Id).ToList(),
                    now,
                    id => At(cache.GetValueOrDefault(id), id, now),
                    targetDeviceSimulated: primary.Simulated,
                    officialActive: null,
                    inputSimulated: null);
                foreach (var transition in transitions)
                {
                    alarms.Add(new ReplayAlarmEvent
                    {
                        RuleId = transition.Rule.Id,
                        TagId = transition.Rule.TagId,
                        Kind = transition.Kind switch
                        {
                            AlarmTransitionKind.Raise => "raise",
                            AlarmTransitionKind.Recover => "recover",
                            _ => "change"
                        },
                        Ts = now,
                        Value = transition.Value.Value,
                        Quality = transition.Value.Quality,
                        Level = transition.Rule.Level,
                        Simulated = primary.Simulated
                    });
                }
            }
        }

        List<int> EvaluateCalculated(IEnumerable<CalculationNode> nodes, long now)
        {
            var changedTags = new List<int>();
            foreach (var node in nodes)
            {
                var previous = calculatorPrevious.GetValueOrDefault(node.Tag.Id);
                var result = CalculationEvaluator.Evaluate(
                    node.Tag,
                    node.Expression,
                    tags,
                    devices,
                    id => cache.GetValueOrDefault(id),
                    now,
                    loadedAt,
                    previous,
                    sourceGeneration: 1,
                    sequence: ++calcSequence);
                cache[node.Tag.Id] = result;
                calculatorPrevious[node.Tag.Id] = result;
                var changed = previous is null
                    || previous.Quality != result.Quality
                    || previous.Value != result.Value;
                if (!changed) continue;
                changedTags.Add(node.Tag.Id);
                calcSamples.Add(new ReplayCalcSample
                {
                    TagId = node.Tag.Id,
                    Ts = now,
                    Value = result.Value,
                    Quality = result.Quality,
                    Error = result.Error,
                    Simulated = result.Simulated
                });
            }
            return changedTags;
        }

        var cursor = 0;
        while (cursor < samples.Count || due.Count > 0)
        {
            var nextSampleTs = cursor < samples.Count ? samples[cursor].ArrivalTs : long.MaxValue;
            var nextDueTs = due.Count > 0 ? due.Min.At : long.MaxValue;
            if (nextDueTs <= nextSampleTs)
            {
                var now = nextDueTs;
                if (now > horizon) break;
                var ruleIds = due.Where(x => x.At == now).Select(x => x.RuleId).ToList();
                foreach (var item in due.Where(x => x.At == now).ToList()) due.Remove(item);
                EvaluateRules(ruleIds.Where(ruleById.ContainsKey).Select(id => ruleById[id]), now);
                Reschedule(now);
                continue;
            }

            var groupTs = samples[cursor].ArrivalTs;
            var touched = new HashSet<int>();
            while (cursor < samples.Count && samples[cursor].ArrivalTs == groupTs)
            {
                var sample = samples[cursor++];
                if (!tags.ContainsKey(sample.TagId)) continue;
                var value = sample.ToTagValue();
                cache[sample.TagId] = value;
                touched.Add(sample.TagId);
            }
            if (touched.Count == 0) continue;

            var calculated = EvaluateCalculated(AffectedCalculated(touched), groupTs);
            foreach (var tagId in calculated) touched.Add(tagId);
            var affectedRules = new List<AlarmRule>();
            foreach (var tagId in touched)
                if (rulesByTrigger.TryGetValue(tagId, out var list)) affectedRules.AddRange(list);
            EvaluateRules(affectedRules.DistinctBy(x => x.Id), groupTs);
            Reschedule(groupTs);
        }

        return new(
            alarms.OrderBy(x => x.Ts).ThenBy(x => x.RuleId).ThenBy(x => x.Kind, StringComparer.Ordinal).ToList(),
            calcSamples.OrderBy(x => x.Ts).ThenBy(x => x.TagId).ToList(),
            warnings);
    }
}
