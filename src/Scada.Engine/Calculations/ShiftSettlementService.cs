using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Calculations;

/// <summary>
/// 跨午夜班次结算与固定版本重算：
/// 结算时冻结时区、工厂日历版本、公式版本、任务配置快照与输入摘要；
/// 重算始终使用这些冻结值，同一班次重复重算得到相同产量与时间窗；
/// 修改公式后在同一时间窗用冻结时区/日历重放新旧公式并逐字段解释差异来源。
/// </summary>
public sealed class ShiftSettlementService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    CalculationReplayService replay,
    IFactoryCalendar? calendar = null,
    IOptions<ScadaSettings>? options = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DictionaryKeyPolicy = null,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private string InputDigest(IReadOnlyDictionary<int, IReadOnlyList<HistoryPoint>> history, IReadOnlyCollection<int> inputIds, long from, long to)
    {
        var builder = new StringBuilder();
        builder.Append(from.ToString(CultureInfo.InvariantCulture)).Append('|').Append(to.ToString(CultureInfo.InvariantCulture)).Append('|');
        foreach (var id in inputIds.Order())
        {
            builder.Append(id).Append(':');
            if (!history.TryGetValue(id, out var points)) { builder.Append(';'); continue; }
            foreach (var point in points.Where(p => p.Ts >= from && p.Ts < to).OrderBy(p => p.Ts))
                builder.Append(point.Ts.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Value.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append((int)point.Quality).Append(',')
                    .Append(point.Simulated ? '1' : '0').Append(';');
            builder.Append('|');
        }
        return Hash(builder.ToString());
    }

    private (TimeZoneInfo Zone, string ZoneId, long CalendarVersion) CurrentCalendar()
    {
        var zone = calendar?.Zone ?? CalcJobEngine.ResolveZone(options?.Value.ShiftTimeZone);
        return (zone, zone.Id, calendar?.CalendarVersion ?? 0);
    }

    private static TimeZoneInfo ResolvePinnedZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Local; }
    }

    public async Task<ShiftSettlement> SettleAsync(int jobId, long atTs, string userName, string? note, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var job = await db.CalcJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct)
            ?? throw new CalculationRequestException(404, "计算任务不存在");
        if (job.IsScript) CalcJobPublishedSync.UsePublished(job);
        var (zone, zoneId, calendarVersion) = CurrentCalendar();
        if (atTs <= 0) atTs = ScadaTime.NowMs();
        string key; long from, to;
        try { (key, from, to) = CalcJobMath.ShiftWindow(job.ShiftStarts, atTs, zone); }
        catch (TagExpressionException ex) { throw new CalculationRequestException(400, ex.Message); }
        var inputIds = CalculationJobReplay.InputIds(job);
        var history = await replay.QueryHistoryAsync(inputIds, from, to - 1, ct);
        var result = CalculationJobReplay.Replay(job, history, from, to, zone);
        var formula = CalculationExplanationBuilder.JobFormula(job);
        var formulaVersion = CalculationExplanationBuilder.JobFormulaVersion(job);
        var valuesJson = JsonSerializer.Serialize(result.FinalValues, Json);
        var digest = InputDigest(history, inputIds, from, to);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var existing = await runtime.ShiftSettlements.AsNoTracking()
            .FirstOrDefaultAsync(x => x.JobId == jobId && x.ShiftKey == key && x.TimeZoneId == zoneId
                && x.CalendarVersion == calendarVersion && x.FormulaVersion == formulaVersion
                && x.FromTs == from && x.ToTs == to, ct);
        if (existing is not null) return existing;
        var settlement = new ShiftSettlement
        {
            JobId = jobId, ShiftKey = key, ShiftStarts = job.ShiftStarts, FromTs = from, ToTs = to,
            TimeZoneId = zoneId, CalendarVersion = calendarVersion, FormulaVersion = formulaVersion,
            FormulaHash = Hash(formula), Formula = formula, ConfigJson = JsonSerializer.Serialize(job, Json),
            ValuesJson = valuesJson, SampleCount = result.Events.Count, AbnormalSamples = result.AbnormalSamples,
            IncludesSimulation = result.IncludesSimulation, HoldSec = result.HoldSec, ZeroSec = result.ZeroSec,
            SkipSec = result.SkipSec, InputDigest = digest, SettledAtTs = ScadaTime.NowMs(),
            SettledBy = userName, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
        };
        runtime.ShiftSettlements.Add(settlement);
        await runtime.SaveChangesAsync(ct);
        return settlement;
    }

    public async Task<IReadOnlyList<ShiftSettlement>> ListAsync(int jobId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return await runtime.ShiftSettlements.AsNoTracking().Where(x => x.JobId == jobId)
            .OrderByDescending(x => x.SettledAtTs).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);
    }

    public async Task<ShiftSettlement?> GetAsync(long settlementId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return await runtime.ShiftSettlements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == settlementId, ct);
    }

    private static Dictionary<string, double> ParseValues(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, double>>(json, Json) ?? [];

    private static List<ShiftOutputDifference> Differences(IReadOnlyDictionary<string, double> oldValues, IReadOnlyDictionary<string, double> newValues)
    {
        var keys = oldValues.Keys.Concat(newValues.Keys).Distinct().Order().ToArray();
        var result = new List<ShiftOutputDifference>(keys.Length);
        foreach (var key in keys)
        {
            oldValues.TryGetValue(key, out var oldValue); newValues.TryGetValue(key, out var newValue);
            var oldHas = oldValues.ContainsKey(key); var newHas = newValues.ContainsKey(key);
            double? delta = oldHas && newHas ? newValue - oldValue : null;
            double? relative = delta.HasValue && Math.Abs(oldValue) > 1e-12 ? delta.Value / Math.Abs(oldValue) * 100 : null;
            result.Add(new ShiftOutputDifference(key, oldHas ? oldValue : null, newHas ? newValue : null, delta, relative));
        }
        return result;
    }

    private static bool Changed(ShiftOutputDifference diff) =>
        diff.Delta.HasValue ? Math.Abs(diff.Delta.Value) > 1e-9 * Math.Max(1, Math.Max(Math.Abs(diff.OldValue ?? 0), Math.Abs(diff.NewValue ?? 0)))
        : diff.OldValue.HasValue != diff.NewValue.HasValue;

    private static bool SameValues(IReadOnlyDictionary<string, double> left, IReadOnlyDictionary<string, double> right)
    {
        foreach (var key in left.Keys.Concat(right.Keys).Distinct())
        {
            var hasLeft = left.TryGetValue(key, out var a); var hasRight = right.TryGetValue(key, out var b);
            if (hasLeft != hasRight) return false;
            if (hasLeft && Math.Abs(a - b) > 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)))) return false;
        }
        return true;
    }

    public async Task<ShiftSettlementRecomputeResult> RecomputeAsync(long settlementId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var settlement = await runtime.ShiftSettlements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == settlementId, ct)
            ?? throw new CalculationRequestException(404, "班次结算记录不存在");
        CalcJob job;
        try { job = JsonSerializer.Deserialize<CalcJob>(settlement.ConfigJson, Json) ?? throw new JsonException("empty"); }
        catch (JsonException) { throw new CalculationRequestException(400, "班次结算配置快照无法解析，不能按固定版本重算"); }
        var zone = ResolvePinnedZone(settlement.TimeZoneId);
        var inputIds = CalculationJobReplay.InputIds(job);
        var history = await replay.QueryHistoryAsync(inputIds, settlement.FromTs, settlement.ToTs - 1, ct);
        var result = CalculationJobReplay.Replay(job, history, settlement.FromTs, settlement.ToTs, zone);
        var storedValues = ParseValues(settlement.ValuesJson);
        var replayedValues = new Dictionary<string, double>(result.FinalValues);
        string key; long from, to;
        try { (key, from, to) = CalcJobMath.ShiftWindow(settlement.ShiftStarts, settlement.FromTs, zone); }
        catch (TagExpressionException) { key = ""; from = settlement.FromTs; to = settlement.ToTs; }
        var windowMatches = key == settlement.ShiftKey && from == settlement.FromTs && to == settlement.ToTs;
        var digestMatches = InputDigest(history, inputIds, settlement.FromTs, settlement.ToTs) == settlement.InputDigest;
        var valuesMatch = SameValues(storedValues, replayedValues);
        var timeZoneMatches = zone.Id == settlement.TimeZoneId;
        var calendarVersionMatches = settlement.CalendarVersion >= 0;
        var differences = Differences(storedValues, replayedValues);
        var consistent = windowMatches && valuesMatch && timeZoneMatches && calendarVersionMatches;
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"班次 {settlement.ShiftKey} 固定时区 {settlement.TimeZoneId} / 日历 v{settlement.CalendarVersion} / 公式 v{settlement.FormulaVersion} 重算：时间窗 [{settlement.FromTs}, {settlement.ToTs}) {(windowMatches ? "一致" : "不一致")}，产量{(valuesMatch ? "一致" : "存在差异")}，输入摘要{(digestMatches ? "一致" : "已变化")}");
        return new ShiftSettlementRecomputeResult(settlement.Id, settlement.JobId, settlement.ShiftKey, from, to,
            settlement.TimeZoneId, settlement.CalendarVersion, settlement.FormulaVersion, replayedValues,
            timeZoneMatches, calendarVersionMatches, windowMatches, valuesMatch, digestMatches, consistent,
            differences, result.Events.Count, result.AbnormalSamples, summary);
    }

    private static List<string> DescribeConfigChanges(CalcJob oldJob, CalcJob newJob)
    {
        var changes = new List<string>();
        void Compare(string name, string oldValue, string newValue)
        {
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal)) changes.Add($"{name}: {oldValue} → {newValue}");
        }
        Compare("Kind", oldJob.Kind.ToString(), newJob.Kind.ToString());
        Compare("Mode", oldJob.Mode.ToString(), newJob.Mode.ToString());
        Compare("Factor", oldJob.Factor.ToString("G12", CultureInfo.InvariantCulture), newJob.Factor.ToString("G12", CultureInfo.InvariantCulture));
        Compare("CounterMax", oldJob.CounterMax?.ToString("G12", CultureInfo.InvariantCulture) ?? "null", newJob.CounterMax?.ToString("G12", CultureInfo.InvariantCulture) ?? "null");
        Compare("MaxDelta", oldJob.MaxDelta?.ToString("G12", CultureInfo.InvariantCulture) ?? "null", newJob.MaxDelta?.ToString("G12", CultureInfo.InvariantCulture) ?? "null");
        Compare("BadQuality", oldJob.BadQuality.ToString(), newJob.BadQuality.ToString());
        Compare("MaxGapSec", oldJob.MaxGapSec.ToString(CultureInfo.InvariantCulture), newJob.MaxGapSec.ToString(CultureInfo.InvariantCulture));
        Compare("RunThreshold", oldJob.RunThreshold.ToString("G12", CultureInfo.InvariantCulture), newJob.RunThreshold.ToString("G12", CultureInfo.InvariantCulture));
        Compare("ResetPeriod", oldJob.ResetPeriod.ToString(), newJob.ResetPeriod.ToString());
        Compare("ShiftStarts", oldJob.ShiftStarts, newJob.ShiftStarts);
        Compare("TouJson", oldJob.TouJson, newJob.TouJson);
        Compare("InputTagId", oldJob.InputTagId?.ToString(CultureInfo.InvariantCulture) ?? "null", newJob.InputTagId?.ToString(CultureInfo.InvariantCulture) ?? "null");
        Compare("ReadTags", oldJob.ReadTags, newJob.ReadTags);
        Compare("WriteTags", oldJob.WriteTags, newJob.WriteTags);
        if (!string.Equals(oldJob.Script, newJob.Script, StringComparison.Ordinal)) changes.Add($"Script: 已修改（{oldJob.Script.Length} → {newJob.Script.Length} 字符）");
        return changes;
    }

    public async Task<ShiftSettlementCompareResult> CompareAsync(long settlementId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var settlement = await runtime.ShiftSettlements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == settlementId, ct)
            ?? throw new CalculationRequestException(404, "班次结算记录不存在");
        await using var db = await factory.CreateDbContextAsync(ct);
        var current = await db.CalcJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == settlement.JobId, ct)
            ?? throw new CalculationRequestException(404, "计算任务不存在");
        CalcJob oldJob;
        try { oldJob = JsonSerializer.Deserialize<CalcJob>(settlement.ConfigJson, Json) ?? throw new JsonException("empty"); }
        catch (JsonException) { throw new CalculationRequestException(400, "班次结算配置快照无法解析，不能对比公式差异"); }
        var zone = ResolvePinnedZone(settlement.TimeZoneId);
        var oldInputs = CalculationJobReplay.InputIds(oldJob);
        var newInputs = CalculationJobReplay.InputIds(current);
        var inputIds = oldInputs.Concat(newInputs).Distinct().ToArray();
        var history = await replay.QueryHistoryAsync(inputIds, settlement.FromTs, settlement.ToTs - 1, ct);
        var oldResult = CalculationJobReplay.Replay(oldJob, history, settlement.FromTs, settlement.ToTs, zone);
        var newReplay = CalculationJobReplay.Replay(current, history, settlement.FromTs, settlement.ToTs, zone);
        var oldValues = new Dictionary<string, double>(oldResult.FinalValues);
        var newValues = new Dictionary<string, double>(newReplay.FinalValues);
        var differences = Differences(oldValues, newValues);
        var storedValues = ParseValues(settlement.ValuesJson);
        var digestMatches = InputDigest(history, inputIds, settlement.FromTs, settlement.ToTs) == settlement.InputDigest;
        var sources = DescribeConfigChanges(oldJob, current);
        var newVersion = current.Revision;
        var formulaChanged = !string.Equals(oldJob.Script, current.Script, StringComparison.Ordinal) ||
            !string.Equals(CalculationExplanationBuilder.JobFormula(oldJob), CalculationExplanationBuilder.JobFormula(current), StringComparison.Ordinal);
        if (formulaChanged) sources.Insert(0, $"公式已修改（v{settlement.FormulaVersion} → v{newVersion}）");
        else if (settlement.FormulaVersion != newVersion) sources.Insert(0, $"公式未修改，配置版本由 v{settlement.FormulaVersion} 变为 v{newVersion}");
        if (!digestMatches) sources.Add("结算后历史输入样本已变化（与结算时输入摘要不一致）");
        if (!SameValues(storedValues, oldValues) && digestMatches)
            sources.Add("按当前配置重放与原结算产量不一致，请核对结算记录");
        if (differences.All(x => !Changed(x))) sources.Add("当前时间窗内新旧公式产量一致");
        else sources.Add($"差异来自公式/配置变更：{string.Join("；", sources.Where(x => !x.StartsWith("公式已修改", StringComparison.Ordinal) && !x.StartsWith("公式未修改", StringComparison.Ordinal)).DefaultIfEmpty("公式内容变化"))}");
        sources.Add($"时间窗与结算时一致：固定时区 {settlement.TimeZoneId}、日历版本 v{settlement.CalendarVersion}");
        var impacts = BuildJobAbnormalImpacts(oldResult, newReplay, inputIds, differences, history, settlement.FromTs, settlement.ToTs);
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"班次 {settlement.ShiftKey}（[{settlement.FromTs}, {settlement.ToTs})，时区 {settlement.TimeZoneId}，日历 v{settlement.CalendarVersion}）重放：旧公式 v{settlement.FormulaVersion} 对比新公式 v{newVersion}，{differences.Count(Changed)} 个输出发生变化；差异来源：{(sources.Count == 0 ? "无" : string.Join("；", sources.Take(4)))}");
        return new ShiftSettlementCompareResult(settlement.Id, settlement.JobId, settlement.ShiftKey, settlement.FromTs,
            settlement.ToTs, settlement.TimeZoneId, settlement.CalendarVersion, CalculationExplanationBuilder.JobFormula(oldJob),
            settlement.FormulaVersion, CalculationExplanationBuilder.JobFormula(current), newVersion, oldValues, newValues,
            differences, impacts, sources, summary);
    }

    private static IReadOnlyList<CalculationAbnormalImpact> BuildJobAbnormalImpacts(
        JobReplayResult oldResult, JobReplayResult newResult, IReadOnlyList<int> inputIds,
        IReadOnlyList<ShiftOutputDifference> differences, IReadOnlyDictionary<int, IReadOnlyList<HistoryPoint>> history,
        long from, long to)
    {
        var times = oldResult.Events.Select(x => x.Ts).Concat(newResult.Events.Select(x => x.Ts)).Distinct().Order().ToArray();
        if (times.Length == 0) return [];
        var oldByTs = oldResult.Events.ToDictionary(x => x.Ts);
        var newByTs = newResult.Events.ToDictionary(x => x.Ts);
        var windowsByKey = new Dictionary<(int TagId, string Kind), List<(long From, long To, int Samples, string Reason)>>();
        var open = new Dictionary<(int TagId, string Kind), (long From, long To, int Samples, string Reason)>();
        var effects = new Dictionary<(int InputTagId, string Output), (int Abnormal, int Changed, double? MaxDelta, string? Example)>();
        var outputNames = oldResult.OutputNames.Concat(newResult.OutputNames).Distinct().ToArray();
        foreach (var ts in times)
        {
            var current = new Dictionary<(int TagId, string Kind), string>();
            oldByTs.TryGetValue(ts, out var oldEvent);
            newByTs.TryGetValue(ts, out var newEvent);
            if (oldEvent is not null) foreach (var item in oldEvent.AbnormalInputs) current[(item.TagId, item.Kind)] = item.Reason;
            if (newEvent is not null) foreach (var item in newEvent.AbnormalInputs) current[(item.TagId, item.Kind)] = item.Reason;
            foreach (var key in open.Keys.Where(key => !current.ContainsKey(key)).ToArray())
            {
                var window = open[key]; open.Remove(key);
                if (!windowsByKey.TryGetValue(key, out var list)) windowsByKey[key] = list = [];
                list.Add((window.From, ts, window.Samples, window.Reason));
            }
            foreach (var (key, reason) in current)
            {
                if (open.TryGetValue(key, out var window)) open[key] = (window.From, ts, window.Samples + 1, reason);
                else open[key] = (ts, ts, 1, reason);
            }
            foreach (var inputTagId in current.Keys.Select(k => k.TagId).Distinct())
            {
                foreach (var output in outputNames)
                {
                    var oldHas = oldEvent is not null && oldEvent.Outputs.ContainsKey(output);
                    var newHas = newEvent is not null && newEvent.Outputs.ContainsKey(output);
                    var oldValue = oldHas ? oldEvent!.Outputs[output] : null;
                    var newValue = newHas ? newEvent!.Outputs[output] : null;
                    var oldGood = oldHas && oldEvent!.OutputGood.GetValueOrDefault(output);
                    var newGood = newHas && newEvent!.OutputGood.GetValueOrDefault(output);
                    var changed = oldGood != newGood || (oldValue.HasValue != newValue.HasValue) ||
                        (oldValue.HasValue && newValue.HasValue && Math.Abs(oldValue.Value - newValue.Value) > 1e-9 * Math.Max(1, Math.Max(Math.Abs(oldValue.Value), Math.Abs(newValue.Value))));
                    var delta = oldValue.HasValue && newValue.HasValue ? newValue.Value - oldValue.Value : (double?)null;
                    if (!effects.TryGetValue((inputTagId, output), out var effect))
                        effect = (0, 0, null, null);
                    effect.Abnormal++;
                    if (changed)
                    {
                        effect.Changed++;
                        if (Math.Abs(delta ?? 0) >= Math.Abs(effect.MaxDelta ?? 0)) effect.MaxDelta = delta;
                        effect.Example ??= $"旧 {oldValue?.ToString("0.####", CultureInfo.InvariantCulture) ?? "无值"} → 新 {newValue?.ToString("0.####", CultureInfo.InvariantCulture) ?? "无值"}";
                    }
                    effects[(inputTagId, output)] = effect;
                }
            }
        }
        foreach (var (key, window) in open)
        {
            if (!windowsByKey.TryGetValue(key, out var list)) windowsByKey[key] = list = [];
            list.Add((window.From, to, window.Samples, window.Reason));
        }
        var results = new List<CalculationAbnormalImpact>();
        foreach (var group in windowsByKey.GroupBy(x => x.Key.TagId).OrderBy(x => x.Key))
        {
            var list = group.SelectMany(x => x.Value.Select(w => new CalculationAbnormalWindow(group.Key, $"#{group.Key}", w.From, w.To, x.Key.Kind, w.Reason, w.Samples)))
                .OrderBy(x => x.From).ToArray();
            var downstream = outputNames.Select(output =>
            {
                var effect = effects.GetValueOrDefault((group.Key, output));
                return new CalculationDownstreamEffect(0, output, output, effect.Abnormal, effect.Changed, effect.MaxDelta, effect.Example);
            }).Where(x => x.AbnormalSamples > 0).ToArray();
            results.Add(new CalculationAbnormalImpact(group.Key, $"#{group.Key}", list, downstream));
        }
        return results;
    }
}
