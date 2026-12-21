using System.Globalization;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.Calculations;

internal sealed record JobReplayAbnormal(int TagId, string Kind, string Reason);

internal sealed record JobReplayEvent(
    long Ts,
    IReadOnlyDictionary<string, double?> Outputs,
    IReadOnlyDictionary<string, bool> OutputGood,
    string Quality,
    string? Error,
    bool Simulated,
    bool InputAbnormal,
    IReadOnlyList<JobReplayAbnormal> AbnormalInputs);

internal sealed record JobReplayResult(
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<JobReplayEvent> Events,
    IReadOnlyDictionary<string, double> FinalValues,
    int AbnormalSamples,
    bool IncludesSimulation,
    double HoldSec,
    double ZeroSec,
    double SkipSec,
    string? Error);

/// <summary>
/// 计算任务历史重放：按历史采样时间在固定时区重算累计/积分/运行时长/受限脚本输出。
/// 仅读取历史样本，不写实时缓存、不写现场，用于发布前新旧输出对比与跨夜班次结算重算。
/// </summary>
internal static class CalculationJobReplay
{
    public static IReadOnlyList<int> InputIds(CalcJob job)
    {
        if (!job.IsScript) return job.InputTagId is int id ? [id] : [];
        return CalcScript.ParseIds(job.ReadTags).Order().ToArray();
    }

    public static IReadOnlyList<string> OutputNames(CalcJob job)
    {
        if (!job.IsScript) return CalcJobMath.Outputs(job.Kind);
        if (job.Kind == CalcJobKind.CSharp) throw new CalculationRequestException(400, "C# 脚本不支持历史样本离线重放");
        return CalcScript.Compile(job.Script, CalcScript.ParseIds(job.ReadTags), CalcScript.ParseIds(job.WriteTags)).Outputs;
    }

    public static JobReplayResult Replay(
        CalcJob job, IReadOnlyDictionary<int, IReadOnlyList<HistoryPoint>> history, long from, long to, TimeZoneInfo zone)
    {
        if (to <= from) throw new CalculationRequestException(400, "重放时间窗无效：结束时间必须晚于开始时间");
        var inputIds = InputIds(job);
        var maxAge = Math.Max(1, job.MaxGapSec) * 1000L;
        var script = job.IsScript
            ? (job.Kind == CalcJobKind.CSharp
                ? throw new CalculationRequestException(400, "C# 脚本不支持历史样本离线重放")
                : CalcScript.Compile(job.Script, CalcScript.ParseIds(job.ReadTags), CalcScript.ParseIds(job.WriteTags)))
            : null;
        var outputNames = script?.Outputs ?? CalcJobMath.Outputs(job.Kind);
        var timestamps = history.Values
            .SelectMany(points => points)
            .Where(point => point.Ts >= from && point.Ts < to)
            .Select(point => point.Ts)
            .Distinct().Order().ToArray();

        var state = new JobRuntimeState();
        var events = new List<JobReplayEvent>(timestamps.Length);
        var last = new Dictionary<int, HistoryPoint>();
        var cursors = inputIds.ToDictionary(id => id, _ => 0);
        string? lastError = null;

        foreach (var ts in timestamps)
        {
            foreach (var id in inputIds)
            {
                if (!history.TryGetValue(id, out var series)) continue;
                var index = cursors.GetValueOrDefault(id);
                while (index < series.Count && series[index].Ts <= ts)
                {
                    if (series[index].Ts >= from && series[index].Ts < to) last[id] = series[index];
                    index++;
                }
                cursors[id] = index;
            }

            var abnormal = new List<JobReplayAbnormal>();
            foreach (var id in inputIds)
            {
                if (!last.TryGetValue(id, out var point)) { abnormal.Add(new(id, "Missing", "缺失")); continue; }
                if (point.Quality != TagQuality.Good) abnormal.Add(new(id, "BadQuality", $"质量非正常（{point.Quality}）"));
                else if (point.Simulated) abnormal.Add(new(id, "Simulated", "仿真数据"));
                else if (ts - point.Ts > maxAge) abnormal.Add(new(id, "Stale", $"已过期（{ts - point.Ts}ms > {maxAge}ms）"));
            }
            if (abnormal.Any(item => item.Kind == "Simulated") || last.Values.Any(point => point.Simulated)) state.PeriodIncludesSimulation = true;

            var quality = TagQuality.Good;
            var outputs = new Dictionary<string, double?>();
            var outputGood = new Dictionary<string, bool>();
            if (script is null)
            {
                CalcJobMath.Roll(job, state, ts, zone);
                var sample = job.InputTagId is int inputId && last.TryGetValue(inputId, out var inputPoint)
                    ? new JobSample(inputPoint.Value, inputPoint.Quality == TagQuality.Good, inputPoint.Ts, inputPoint.Simulated)
                    : (JobSample?)null;
                try
                {
                    switch (job.Kind)
                    {
                        case CalcJobKind.Accumulator:
                            CalcJobMath.Accumulate(job, state, sample, ts);
                            if (sample is not { Good: true }) quality = TagQuality.Uncertain;
                            break;
                        case CalcJobKind.Energy:
                            CalcJobMath.Energy(job, state, sample, ts, job.Kind == CalcJobKind.Energy ? CalcJobMath.ParseTou(job.TouJson) : [], zone);
                            if (state.LastValue is null) quality = TagQuality.Uncertain;
                            break;
                        case CalcJobKind.RunHours:
                            CalcJobMath.RunHours(job, state, sample, ts);
                            if (state.LastRunning is null) quality = TagQuality.Uncertain;
                            break;
                    }
                    lastError = null;
                }
                catch (TagExpressionException ex)
                {
                    quality = TagQuality.Bad;
                    lastError = ex.Message;
                }
            }
            else
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone);
                var builtIns = new Dictionary<string, double>
                {
                    ["dt"] = state.LastTs is long previousTs ? (ts - previousTs) / 1000.0 : 0,
                    ["hour"] = local.Hour, ["minute"] = local.Minute, ["weekday"] = (int)local.DayOfWeek,
                    ["day"] = local.Day, ["month"] = local.Month
                };
                state.LastTs = ts;
                double Read(int id)
                {
                    if (!last.TryGetValue(id, out var point) || point.Quality != TagQuality.Good || !double.IsFinite(point.Value) || ts - point.Ts > maxAge)
                        throw new TagExpressionException($"输入 #{id} 缺失、质量非正常或已过期");
                    return point.Value;
                }
                try
                {
                    var result = script.Execute(Read, builtIns);
                    foreach (var (name, value) in result.Outputs) state.Values[name] = value;
                    lastError = null;
                }
                catch (TagExpressionException ex)
                {
                    quality = TagQuality.Bad;
                    lastError = ex.Message;
                }
            }

            foreach (var name in outputNames)
            {
                var hasValue = state.Values.TryGetValue(name, out var value);
                outputs[name] = hasValue ? value : null;
                outputGood[name] = hasValue && quality == TagQuality.Good;
            }
            events.Add(new JobReplayEvent(ts, outputs, outputGood, quality.ToString(), lastError,
                last.Values.Any(point => point.Simulated), abnormal.Count > 0, abnormal));
        }

        var finalValues = outputNames.ToDictionary(name => name, name => state.Get(name));
        return new JobReplayResult(outputNames, events, finalValues,
            events.Count(item => item.InputAbnormal || item.Quality != nameof(TagQuality.Good)),
            state.PeriodIncludesSimulation, state.PeriodHoldSec, state.PeriodZeroSec, state.PeriodSkipSec, lastError);
    }
}
