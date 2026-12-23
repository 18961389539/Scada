using Scada.Core.Models;

namespace Scada.Engine.ActionTiming;

/// <summary>
/// 设备动作劣化预测服务：汇总实时录制器的动作历史与分工况基准，产出退化率、健康评分与预测报告。
/// 同时提供纯内存离线试算与合成示例数据（明确标记为 demo-synthetic，不冒充现场实测）。
/// </summary>
public sealed class ActionPredictionService
{
    private readonly ActionTimingRecorder _recorder;
    private readonly ActionBaselineService _baselines;
    private readonly ActionDegradationService _degradation;
    private readonly ActionPredictionOptions _options;

    public ActionPredictionService(
        ActionTimingRecorder recorder,
        ActionBaselineService baselines,
        ActionDegradationService degradation,
        ActionPredictionOptions options)
    {
        _recorder = recorder;
        _baselines = baselines;
        _degradation = degradation;
        _options = options;
    }

    public ActionPredictionOptions Options => _options;
    public ActionBaselineService Baselines => _baselines;

    /// <summary>对当前动作时序录制器内的历史做实时劣化预测。factors 为空时不做多变量相关。</summary>
    public ActionDegradationReport AnalyzeLive(
        string? actionId = null,
        ActionOperatingContext? context = null,
        IReadOnlyList<ActionFactorSeries>? factors = null,
        long? nowTs = null)
    {
        var items = new List<ActionDegradationItem>();
        foreach (var def in _recorder.Definitions)
        {
            if (!string.IsNullOrWhiteSpace(actionId) &&
                !string.Equals(def.Id, actionId.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var ctx = ResolveContext(def, context);
            var resolution = _baselines.Resolve(def.Id, ctx, def.StandardMs, def.Name, nowTs);
            items.Add(_degradation.Analyze(def, _recorder.GetHistory(def.Id), ctx, resolution, factors, nowTs));
        }
        return BuildReport("live", items, nowTs);
    }

    /// <summary>纯内存离线试算：不读写持久化基准、不触碰录制器与现场设备。</summary>
    public static ActionDegradationReport AnalyzeOffline(
        IReadOnlyList<ActionDefinition> definitions,
        IReadOnlyList<ActionTimingRecord> records,
        IReadOnlyList<ActionBaselineProfile>? baselines = null,
        IReadOnlyList<ActionFactorSeries>? factors = null,
        IReadOnlyDictionary<string, ActionOperatingContext>? contexts = null,
        long? nowTs = null,
        ActionPredictionOptions? options = null,
        string basis = "offline")
    {
        var opt = options ?? new ActionPredictionOptions();
        var degradation = new ActionDegradationService(opt);
        var store = new ActionBaselineService(path: null, opt);
        store.Import(baselines);
        var items = new List<ActionDegradationItem>();
        foreach (var def in definitions)
        {
            ActionOperatingContext? supplied = null;
            if (contexts is not null && !contexts.TryGetValue(def.Id, out supplied))
            {
                foreach (var pair in contexts)
                {
                    if (!string.Equals(pair.Key, def.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    supplied = pair.Value;
                    break;
                }
            }
            var ctx = ResolveContext(def, supplied);
            var resolution = store.Resolve(def.Id, ctx, def.StandardMs, def.Name, nowTs);
            var defRecords = records
                .Where(r => string.Equals(r.ActionId, def.Id, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            items.Add(degradation.Analyze(def, defRecords, ctx, resolution, factors, nowTs));
        }
        return BuildReport(basis, items, nowTs);
    }

    /// <summary>生成与需求示例表一致的合成数据（夹紧气缸伸出 320→431ms 等），仅用于界面演示与算法验收。</summary>
    public static ActionDegradationReport BuildDemo(long? nowTs = null, ActionPredictionOptions? options = null)
    {
        var opt = options ?? new ActionPredictionOptions();
        var end = nowTs ?? ScadaTime.NowMs();
        const int samplesPerWeek = 10;
        const int weeks = 5;
        const int totalSamples = samplesPerWeek * weeks;
        var spacingMs = 7L * 24 * 60 * 60 * 1000 / samplesPerWeek;
        var start = end - (totalSamples - 1) * spacingMs;

        var definitions = new List<ActionDefinition>();
        var records = new List<ActionTimingRecord>();
        var baselines = new List<ActionBaselineProfile>();
        var factors = new List<ActionFactorSeries>();
        var contexts = new Dictionary<string, ActionOperatingContext>(StringComparer.Ordinal);

        var specs = new[]
        {
            new DemoSpec(
                "clamp-cylinder-extend", "夹紧气缸伸出", 1, 101, 102, 320, 600, 1000,
                new ActionOperatingContext("SC50-100", "R-2026-A", "80%", "steady"),
                [320, 326, 348, 385, 431], 1.0),
            new DemoSpec(
                "locate-cylinder-extend", "定位气缸伸出", 2, 103, 104, 280, 450, 1000,
                new ActionOperatingContext("SC40-80", "R-2026-A", "60%", "steady"),
                [280, 281, 282, 283, 285], 0.6),
            new DemoSpec(
                "vacuum-pick", "真空吸取", 3, 105, 106, 650, 1000, 1500,
                new ActionOperatingContext("VGS-20", "R-2026-B", "70%", "high-cycle"),
                [650, 670, 705, 760, 820], 2.0),
            new DemoSpec(
                "servo-home", "伺服回原点", 4, 107, 108, 1500, 2200, 3000,
                new ActionOperatingContext("SV-750W", "R-2026-A", "50%", "steady"),
                [1500, 1501, 1503, 1507, 1512], 1.2)
        };

        // 零均值且中位数为 0 的对称噪声：保证周均值与周中位数都严格等于目标值。
        var noise = new[] { -1.2, -0.6, -0.3, -0.1, 0.0, 0.0, 0.2, 0.4, 0.7, 0.9 };
        var baselineStore = new ActionBaselineService(path: null, opt);

        foreach (var spec in specs)
        {
            var def = new ActionDefinition(
                spec.Id, spec.Name,
                new ActionCondition(spec.StartTagId, ActionConditionOperator.Rising, 1),
                new ActionCondition(spec.EndTagId, ActionConditionOperator.Rising, 1),
                spec.StandardMs, spec.WarningMs, spec.TimeoutMs,
                WindowSize: 1000, Sequence: spec.Sequence,
                Category: ActionTimingCategory.Motion,
                DeviceModel: spec.Context.DeviceModel);
            definitions.Add(def);
            contexts[spec.Id] = spec.Context;

            var values = BuildWeeklySeries(spec.WeeklyTargets, noise, spec.NoiseScale);
            var firstWeek = values.Take(samplesPerWeek).ToArray();
            baselines.Add(baselineStore.Establish(
                spec.Id, spec.Name, spec.Context, firstWeek, spec.StandardMs, start,
                ActionBaselineProfile.SourceDemo));

            for (var k = 0; k < values.Length; k++)
            {
                var endTs = start + k * spacingMs;
                var duration = values[k];
                records.Add(new ActionTimingRecord(
                    spec.Id, spec.Name, spec.Sequence,
                    endTs - (long)Math.Round(duration), endTs,
                    duration,
                    (duration - spec.StandardMs) / spec.StandardMs,
                    ActionOutcome.Normal,
                    ActionTimingRecord.SourceSampleTs,
                    ActionTimingConfidence.BoundedByPolling,
                    200, false,
                    spec.StartTagId, spec.EndTagId,
                    0, 1));
            }

            // 合成外部因素序列，用于演示多变量相关性（与动作完成时刻对齐）。
            if (spec.Id == "clamp-cylinder-extend")
            {
                factors.Add(new ActionFactorSeries("气源压力", "bar",
                    BuildFactorSeries(records, spec.Id, 6.40, -1.45, 0.03), spec.Id));
                factors.Add(new ActionFactorSeries("驱动电流", "A",
                    BuildFactorSeries(records, spec.Id, 0.90, 0.70, 0.02), spec.Id));
            }
            else if (spec.Id == "vacuum-pick")
            {
                factors.Add(new ActionFactorSeries("环境温度", "°C",
                    BuildFactorSeries(records, spec.Id, 24.0, 7.0, 0.15), spec.Id));
                factors.Add(new ActionFactorSeries("真空泵电流", "A",
                    BuildFactorSeries(records, spec.Id, 3.20, 0.90, 0.03), spec.Id));
            }
        }

        return AnalyzeOffline(definitions, records, baselines, factors, contexts, end, opt, "demo-synthetic");
    }

    public static ActionDegradationReport BuildReport(
        string basis,
        IEnumerable<ActionDegradationItem> items,
        long? nowTs = null)
    {
        var array = items.ToArray();
        var scored = array.Where(i => i.Status != ActionHealthStatus.NoData).ToArray();
        var worst = scored
            .OrderBy(i => i.HealthScore)
            .ThenByDescending(i => i.DegradationPct)
            .FirstOrDefault();
        var summary = new ActionPredictionSummary(
            array.Length,
            array.Count(i => i.Status == ActionHealthStatus.Normal),
            array.Count(i => i.Status == ActionHealthStatus.Watch),
            array.Count(i => i.Status == ActionHealthStatus.Warning),
            array.Count(i => i.Status == ActionHealthStatus.Critical),
            array.Count(i => i.Status == ActionHealthStatus.NoData),
            scored.Length > 0 ? Math.Round(scored.Average(i => i.HealthScore), 1) : 0,
            worst?.ActionId,
            worst?.ActionName);
        return new ActionDegradationReport(nowTs ?? ScadaTime.NowMs(), true, basis, array, summary);
    }

    private static ActionOperatingContext ResolveContext(ActionDefinition def, ActionOperatingContext? supplied)
    {
        if (supplied is null || supplied.IsEmpty)
            return new ActionOperatingContext(DeviceModel: def.DeviceModel);
        return new ActionOperatingContext(
            supplied.DeviceModel ?? def.DeviceModel,
            supplied.RecipeId,
            supplied.LoadLevel,
            supplied.Condition).Normalized();
    }

    /// <summary>
    /// 按周目标值生成 5 周 × 10 个连续样本：每周以目标值为中心、用相邻周的平均斜率做零均值线性展开，
    /// 既保证周均值严格等于给定目标（320→326→348→385→431），又让相邻周平滑衔接、不制造人为阶跃。
    /// </summary>
    private static double[] BuildWeeklySeries(double[] weeklyTargets, double[] noise, double noiseScale)
    {
        var weeks = weeklyTargets.Length;
        var perWeek = noise.Length;
        var total = weeks * perWeek;
        var result = new double[total];
        for (var w = 0; w < weeks; w++)
        {
            var slope = w == 0 ? weeklyTargets[1] - weeklyTargets[0]
                : w == weeks - 1 ? weeklyTargets[w] - weeklyTargets[w - 1]
                : (weeklyTargets[w + 1] - weeklyTargets[w - 1]) / 2.0;
            for (var i = 0; i < perWeek; i++)
            {
                var x = (i - (perWeek - 1) / 2.0) / perWeek; // 关于周中心对称，均值为 0
                result[w * perWeek + i] = weeklyTargets[w] + slope * x + noise[i] * noiseScale;
            }
        }
        return result;
    }

    private static IReadOnlyList<ActionFactorSample> BuildFactorSeries(
        IReadOnlyList<ActionTimingRecord> records, string actionId, double startValue, double delta, double jitter)
    {
        var actionRecords = records.Where(r => r.ActionId == actionId).OrderBy(r => r.EndTs).ToArray();
        var samples = new ActionFactorSample[actionRecords.Length];
        for (var k = 0; k < actionRecords.Length; k++)
        {
            var progress = actionRecords.Length > 1 ? (double)k / (actionRecords.Length - 1) : 0;
            var wave = Math.Sin(k * 0.9) * jitter;
            samples[k] = new ActionFactorSample(actionRecords[k].EndTs, Math.Round(startValue + delta * progress + wave, 3));
        }
        return samples;
    }

    private sealed record DemoSpec(
        string Id,
        string Name,
        int Sequence,
        int StartTagId,
        int EndTagId,
        double StandardMs,
        double WarningMs,
        double TimeoutMs,
        ActionOperatingContext Context,
        double[] WeeklyTargets,
        double NoiseScale);
}