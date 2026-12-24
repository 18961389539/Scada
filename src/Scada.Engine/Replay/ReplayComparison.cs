using System.Globalization;
using System.Text;
using Scada.Core.Replay;

namespace Scada.Engine.Replay;

public sealed class ReplayTolerance
{
    public double Absolute { get; set; } = 1e-9;
    public double Relative { get; set; } = 1e-6;
}

public sealed class ReplayCompareOptions
{
    public double DefaultAbsoluteTolerance { get; set; } = 1e-9;
    public double DefaultRelativeTolerance { get; set; } = 1e-6;
    public long AlarmTimeToleranceMs { get; set; }
    public long CalcTimeToleranceMs { get; set; }
    public Dictionary<int, ReplayTolerance> TagTolerances { get; set; } = [];
}

public sealed class ReplayDifference
{
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public int? RuleId { get; set; }
    public int? TagId { get; set; }
    public long? BaselineTs { get; set; }
    public long? CandidateTs { get; set; }
    public double? BaselineValue { get; set; }
    public double? CandidateValue { get; set; }
    public double? Delta { get; set; }
}

public sealed class ReplayComparisonReport
{
    public string BaselinePackageId { get; set; } = "";
    public string CandidatePackageId { get; set; } = "";
    public bool Equivalent { get; set; }
    public int BaselineAlarmCount { get; set; }
    public int CandidateAlarmCount { get; set; }
    public int BaselineCalcCount { get; set; }
    public int CandidateCalcCount { get; set; }
    public int InputGapCount { get; set; }
    public List<ReplayDifference> Differences { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public string Summary { get; set; } = "";

    public string ToMarkdown()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 回放对比报告");
        builder.AppendLine();
        builder.AppendLine($"- 基线包：`{BaselinePackageId}`");
        builder.AppendLine($"- 候选包：`{CandidatePackageId}`");
        builder.AppendLine($"- 结论：**{(Equivalent ? "一致" : "存在差异")}**");
        builder.AppendLine($"- 报警事件：基线 {BaselineAlarmCount}，候选 {CandidateAlarmCount}");
        builder.AppendLine($"- 计算输出：基线 {BaselineCalcCount}，候选 {CandidateCalcCount}");
        builder.AppendLine($"- 输入缺口：{InputGapCount} 段（缺口不会被补齐，也不会被当作正常数据）");
        builder.AppendLine($"- 摘要：{Summary}");
        if (Warnings.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## 提示");
            foreach (var warning in Warnings) builder.AppendLine($"- {warning}");
        }
        builder.AppendLine();
        builder.AppendLine("## 差异明细");
        if (Differences.Count == 0) builder.AppendLine("- 无");
        else
        {
            builder.AppendLine("| 类别 | 对象 | 基线时间 | 候选时间 | 基线值 | 候选值 | 说明 |");
            builder.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var item in Differences)
            {
                var target = item.RuleId is int rule ? $"规则 #{rule}" : item.TagId is int tag ? $"测点 #{tag}" : "—";
                builder.AppendLine($"| {Escape(item.Category)} | {target} | {item.BaselineTs?.ToString(CultureInfo.InvariantCulture) ?? "—"} | {item.CandidateTs?.ToString(CultureInfo.InvariantCulture) ?? "—"} | {Format(item.BaselineValue)} | {Format(item.CandidateValue)} | {Escape(item.Summary)} |");
            }
        }
        return builder.ToString();
    }

    private static string Format(double? value) => value?.ToString("G17", CultureInfo.InvariantCulture) ?? "—";
    private static string Escape(string text) => text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

public sealed class ReplayComparisonService
{
    public ReplayComparisonReport Compare(
        IReadOnlyList<ReplayAlarmEvent> baselineAlarms,
        IReadOnlyList<ReplayAlarmEvent> candidateAlarms,
        IReadOnlyList<ReplayCalcSample> baselineCalc,
        IReadOnlyList<ReplayCalcSample> candidateCalc,
        ReplayCompareOptions? options = null,
        string baselineId = "baseline",
        string candidateId = "candidate",
        int inputGapCount = 0)
    {
        options ??= new ReplayCompareOptions();
        var differences = new List<ReplayDifference>();
        CompareAlarms(baselineAlarms, candidateAlarms, options, differences);
        CompareCalculations(baselineCalc, candidateCalc, options, differences);
        var report = new ReplayComparisonReport
        {
            BaselinePackageId = baselineId,
            CandidatePackageId = candidateId,
            Equivalent = differences.Count == 0,
            BaselineAlarmCount = baselineAlarms.Count,
            CandidateAlarmCount = candidateAlarms.Count,
            BaselineCalcCount = baselineCalc.Count,
            CandidateCalcCount = candidateCalc.Count,
            InputGapCount = inputGapCount,
            Differences = differences,
            Warnings = inputGapCount > 0 ? [$"输入存在 {inputGapCount} 段显式缺口；对比仅基于实际收到的样本"] : [],
            Summary = differences.Count == 0
                ? "报警生命周期与计算输出均在容差内一致"
                : $"发现 {differences.Count} 项差异（报警 {differences.Count(x => x.Category.StartsWith("alarm-", StringComparison.Ordinal))}，计算 {differences.Count(x => x.Category.StartsWith("calc-", StringComparison.Ordinal))}）"
        };
        return report;
    }

    private static void CompareAlarms(
        IReadOnlyList<ReplayAlarmEvent> baseline,
        IReadOnlyList<ReplayAlarmEvent> candidate,
        ReplayCompareOptions options,
        List<ReplayDifference> differences)
    {
        var left = baseline.GroupBy(x => (x.RuleId, x.Kind)).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Ts).ToList());
        var right = candidate.GroupBy(x => (x.RuleId, x.Kind)).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Ts).ToList());
        foreach (var key in left.Keys.Concat(right.Keys).Distinct().OrderBy(x => x.RuleId).ThenBy(x => x.Kind, StringComparer.Ordinal))
        {
            var a = left.GetValueOrDefault(key) ?? [];
            var b = right.GetValueOrDefault(key) ?? [];
            var i = 0;
            var j = 0;
            while (i < a.Count || j < b.Count)
            {
                if (i >= a.Count)
                {
                    var extra = b[j++];
                    differences.Add(new ReplayDifference
                    {
                        Category = "alarm-extra", RuleId = key.RuleId, CandidateTs = extra.Ts, CandidateValue = extra.Value,
                        Summary = $"候选版本多出 {key.Kind} 报警"
                    });
                    continue;
                }
                if (j >= b.Count)
                {
                    var missing = a[i++];
                    differences.Add(new ReplayDifference
                    {
                        Category = "alarm-missing", RuleId = key.RuleId, BaselineTs = missing.Ts, BaselineValue = missing.Value,
                        Summary = $"候选版本漏掉 {key.Kind} 报警"
                    });
                    continue;
                }
                var expected = a[i];
                var actual = b[j];
                if (Math.Abs(expected.Ts - actual.Ts) > options.AlarmTimeToleranceMs)
                {
                    // 时间偏差按最近的事件配对，避免后续事件因一个位移全部误报为漏报/多报。
                    if (expected.Ts < actual.Ts - options.AlarmTimeToleranceMs)
                    {
                        i++;
                        differences.Add(new ReplayDifference
                        {
                            Category = "alarm-missing", RuleId = key.RuleId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                            BaselineValue = expected.Value, CandidateValue = actual.Value, Summary = $"候选版本漏掉 {key.Kind} 报警"
                        });
                        continue;
                    }
                    if (actual.Ts < expected.Ts - options.AlarmTimeToleranceMs)
                    {
                        j++;
                        differences.Add(new ReplayDifference
                        {
                            Category = "alarm-extra", RuleId = key.RuleId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                            BaselineValue = expected.Value, CandidateValue = actual.Value, Summary = $"候选版本多出 {key.Kind} 报警"
                        });
                        continue;
                    }
                }
                i++; j++;
                var timeDelta = actual.Ts - expected.Ts;
                if (Math.Abs(timeDelta) > options.AlarmTimeToleranceMs)
                {
                    differences.Add(new ReplayDifference
                    {
                        Category = "alarm-time", RuleId = key.RuleId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        BaselineValue = expected.Value, CandidateValue = actual.Value,
                        Summary = $"{key.Kind} 报警时间偏差 {timeDelta}ms，超过 {options.AlarmTimeToleranceMs}ms"
                    });
                }
                else if (expected.Level != actual.Level)
                {
                    differences.Add(new ReplayDifference
                    {
                        Category = "alarm-level", RuleId = key.RuleId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        Summary = $"{key.Kind} 报警等级由 {expected.Level} 变为 {actual.Level}"
                    });
                }
            }
        }
    }

    private static void CompareCalculations(
        IReadOnlyList<ReplayCalcSample> baseline,
        IReadOnlyList<ReplayCalcSample> candidate,
        ReplayCompareOptions options,
        List<ReplayDifference> differences)
    {
        var left = baseline.GroupBy(x => x.TagId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Ts).ToList());
        var right = candidate.GroupBy(x => x.TagId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Ts).ToList());
        foreach (var tagId in left.Keys.Concat(right.Keys).Distinct().OrderBy(x => x))
        {
            var a = left.GetValueOrDefault(tagId) ?? [];
            var b = right.GetValueOrDefault(tagId) ?? [];
            var i = 0;
            var j = 0;
            while (i < a.Count || j < b.Count)
            {
                if (i >= a.Count)
                {
                    var extra = b[j++];
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-extra", TagId = tagId, CandidateTs = extra.Ts, CandidateValue = extra.Value,
                        Summary = "候选版本产生额外计算输出"
                    });
                    continue;
                }
                if (j >= b.Count)
                {
                    var missing = a[i++];
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-missing", TagId = tagId, BaselineTs = missing.Ts, BaselineValue = missing.Value,
                        Summary = "候选版本缺少计算输出"
                    });
                    continue;
                }
                var expected = a[i];
                var actual = b[j];
                if (expected.Ts < actual.Ts - options.CalcTimeToleranceMs)
                {
                    i++;
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-missing", TagId = tagId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        BaselineValue = expected.Value, CandidateValue = actual.Value, Summary = "候选版本缺少对应时刻的计算输出"
                    });
                    continue;
                }
                if (actual.Ts < expected.Ts - options.CalcTimeToleranceMs)
                {
                    j++;
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-extra", TagId = tagId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        BaselineValue = expected.Value, CandidateValue = actual.Value, Summary = "候选版本产生额外计算输出"
                    });
                    continue;
                }
                i++; j++;
                if (expected.Quality != actual.Quality)
                {
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-quality", TagId = tagId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        BaselineValue = expected.Value, CandidateValue = actual.Value,
                        Summary = $"质量码由 {expected.Quality} 变为 {actual.Quality}"
                    });
                    continue;
                }
                if (expected.Value is null || actual.Value is null)
                {
                    if ((expected.Value is null) != (actual.Value is null))
                    {
                        differences.Add(new ReplayDifference
                        {
                            Category = "calc-value", TagId = tagId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                            BaselineValue = expected.Value, CandidateValue = actual.Value, Summary = "一端有数值而另一端为空"
                        });
                    }
                    continue;
                }
                var delta = actual.Value.Value - expected.Value.Value;
                var tolerance = options.TagTolerances.TryGetValue(tagId, out var custom) ? custom : null;
                var absolute = tolerance?.Absolute ?? options.DefaultAbsoluteTolerance;
                var relative = tolerance?.Relative ?? options.DefaultRelativeTolerance;
                var allowed = absolute + relative * Math.Max(Math.Abs(expected.Value.Value), Math.Abs(actual.Value.Value));
                if (Math.Abs(delta) > allowed)
                {
                    differences.Add(new ReplayDifference
                    {
                        Category = "calc-value", TagId = tagId, BaselineTs = expected.Ts, CandidateTs = actual.Ts,
                        BaselineValue = expected.Value, CandidateValue = actual.Value, Delta = delta,
                        Summary = $"计算值超出容差 {allowed:G6}（差值 {delta:G17}）"
                    });
                }
            }
        }
    }
}
