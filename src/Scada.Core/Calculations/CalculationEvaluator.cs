using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Calculations;

/// <summary>一次表达式求值的输出与解释快照（解释保留输入时间、单位、质量与仿真状态）。</summary>
public sealed record CalculationEvaluation(TagValue Value, CalculationExplanation Explanation);

public static class CalculationEvaluator
{
    public static TagValue Evaluate(Tag tag, TagExpression expression, IReadOnlyDictionary<int, Tag> tags,
        IReadOnlyDictionary<int, Device> devices, Func<int, TagValue?> read, long now, long loadedAt, TagValue? previous = null,
        long? sourceGeneration = null, long? sequence = null) =>
        EvaluateWithTrace(tag, expression, tags, devices, read, now, loadedAt, previous, sourceGeneration, sequence).Value;

    public static CalculationEvaluation EvaluateWithTrace(Tag tag, TagExpression expression, IReadOnlyDictionary<int, Tag> tags,
        IReadOnlyDictionary<int, Device> devices, Func<int, TagValue?> read, long now, long loadedAt, TagValue? previous = null,
        long? sourceGeneration = null, long? sequence = null, long? configVersion = null)
    {
        TagValue Failure(TagQuality quality, string error) => TagValueFactory.CalculatedPoint(tag, sourceGeneration, sequence,
            previous is { Value: var old } && double.IsFinite(old) ? old : 0, quality, now, error: error);
        if (!tag.CalculationEnabled)
        {
            var disabled = Failure(TagQuality.Uncertain, "计算测点已停用");
            return new(disabled, new CalculationExplanation("calculated", tag.Id, tag.Name, tag.Name, tag.Unit,
                tag.CalculationRevision, tag.Expression, now, double.IsFinite(disabled.Value) ? disabled.Value : null,
                disabled.Quality, false, "计算测点已停用", [], Source: disabled.Source, SourceTs: disabled.SourceTs,
                ConfigVersion: configVersion));
        }
        var inputs = new Dictionary<int, TagValue>();
        var traces = new List<CalculationInputTrace>(expression.Dependencies.Count);
        string? failure = null;
        foreach (var id in expression.Dependencies)
        {
            if (!tags.TryGetValue(id, out var source))
            {
                var missing = $"输入 #{id} 不存在";
                traces.Add(new CalculationInputTrace(id, $"#{id}", null, null, null, null, false, null, tag.InputMaxAgeMs,
                    false, true, missing));
                failure ??= missing;
                continue;
            }

            var current = read(id);
            var deviceUnavailable = source.Kind == TagKind.Physical &&
                (source.DeviceId is not int deviceId || !devices.TryGetValue(deviceId, out var device) || !device.Enabled);
            string? error = null;
            string? issue = null;
            if (deviceUnavailable)
            {
                error = $"输入 #{id} 的设备不可用";
                issue = "设备不可用";
            }
            else if (current is null)
            {
                error = $"输入 #{id} 缺失、质量非正常或配置未确认";
                issue = "缺失";
            }
            else if (current.Quality != TagQuality.Good)
            {
                error = $"输入 #{id} 缺失、质量非正常或配置未确认";
                issue = $"质量非正常（{current.Quality}）";
            }
            else if (!double.IsFinite(current.Value))
            {
                error = $"输入 #{id} 缺失、质量非正常或配置未确认";
                issue = "数值无效";
            }
            else if (source.Kind == TagKind.Calculated && !source.CalculationEnabled)
            {
                error = $"输入 #{id} 缺失、质量非正常或配置未确认";
                issue = "计算已停用";
            }
            else if (source.Kind == TagKind.Calculated && current.DefinitionRevision != source.CalculationRevision)
            {
                error = $"输入 #{id} 缺失、质量非正常或配置未确认";
                issue = "配置未确认";
            }
            else if (current.Ts <= loadedAt)
            {
                error = $"输入 #{id} 已过期、早于配置或时间异常";
                issue = "早于当前配置加载时间";
            }
            else if (current.Ts > now + 1000)
            {
                error = $"输入 #{id} 已过期、早于配置或时间异常";
                issue = "时间戳晚于当前时刻";
            }
            else if (now - current.Ts > tag.InputMaxAgeMs)
            {
                error = $"输入 #{id} 已过期、早于配置或时间异常";
                issue = $"已过期（{now - current.Ts}ms > {tag.InputMaxAgeMs}ms）";
            }

            var age = current is null ? (long?)null : now - current.Ts;
            var fresh = current is not null && current.Ts > loadedAt && current.Ts <= now + 1000 &&
                now - current.Ts <= tag.InputMaxAgeMs && !deviceUnavailable;
            traces.Add(new CalculationInputTrace(
                id, source.Name, current is { } finite && double.IsFinite(finite.Value) ? finite.Value : null,
                current?.Ts, source.Unit, current?.Quality, current?.Simulated ?? false, age, tag.InputMaxAgeMs,
                fresh, issue is not null, issue, null, current?.SourceTs));
            if (error is not null)
            {
                failure ??= error;
                continue;
            }
            inputs[id] = current!;
        }

        CalculationExplanation Explain(TagValue value, string? error, bool simulated) => new(
            "calculated", tag.Id, tag.Name, tag.Name, tag.Unit, tag.CalculationRevision, tag.Expression,
            now, double.IsFinite(value.Value) ? value.Value : null, value.Quality, simulated, error, traces,
            Source: value.Source, SourceTs: value.SourceTs, ConfigVersion: configVersion);

        if (failure is not null)
        {
            var value = Failure(TagQuality.Uncertain, failure);
            return new(value, Explain(value, failure, traces.Any(x => x.Simulated)));
        }

        try
        {
            var computed = expression.Evaluate(id => inputs[id].Value);
            var sourceTs = inputs.Count == 0 ? (long?)null : inputs.Values.Min(x => x.SourceTs ?? x.Ts);
            var simulated = inputs.Values.Any(x => x.Simulated);
            var result = TagValueFactory.CalculatedPoint(tag, sourceGeneration, sequence, computed, TagQuality.Good, now, sourceTs,
                simulated: simulated);
            return new(result, Explain(result, null, simulated));
        }
        catch (TagExpressionException ex)
        {
            var value = Failure(TagQuality.Bad, ex.Message);
            return new(value, Explain(value, ex.Message, traces.Any(x => x.Simulated)));
        }
    }
}
