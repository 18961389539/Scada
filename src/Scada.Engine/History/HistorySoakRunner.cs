using System.Diagnostics;
using System.Globalization;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

/// <summary>有界延迟样本（蓄水池采样最多 1024 个，序列化体积固定），P95 为近似值，Count/Sum/Max 精确。</summary>
public sealed record SoakLatencyStat(long Count, double SumMs, double MaxMs, IReadOnlyList<double> SampleMs)
{
    public const int ReservoirCapacity = 1024;
    public static readonly SoakLatencyStat Empty = new(0, 0, 0, []);

    public SoakLatencyStat Add(double ms)
    {
        var ordinal = Count + 1;
        var samples = SampleMs.ToList();
        if (samples.Count < ReservoirCapacity)
        {
            samples.Add(ms);
        }
        else
        {
            // 确定性蓄水池抽样：同一条记录在断点续跑/重放时得到相同替换位置。
            var hash = (ulong)ordinal * 11400714819323198485UL;
            hash ^= hash >> 32;
            var slot = (int)(hash % (ulong)ordinal);
            if (slot < ReservoirCapacity) samples[slot] = ms;
        }
        return new SoakLatencyStat(ordinal, SumMs + ms, Math.Max(MaxMs, ms), samples);
    }

    public double Percentile(double p)
    {
        if (SampleMs.Count == 0) return 0;
        var sorted = SampleMs.OrderBy(x => x).ToArray();
        var index = Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return Math.Round(sorted[index], 3);
    }
}

public sealed record HistorySoakOptions(
    double DurationHours,
    int Tags = 100,
    int RowsPerCycle = 500,
    int BatchSize = 500,
    double CycleIntervalSeconds = 5d,
    string Backend = "postgresql",
    int ServerMajor = 0,
    string? ServerVersion = null,
    string? Machine = null,
    string? Commit = null,
    long BaseTs = 1_900_000_000_000L,
    int MaxCyclesPerRun = 0);

/// <summary>长稳会话状态；即 --report 文件内容，也是断点续跑的检查点（每轮循环原子落盘）。</summary>
public sealed record HistorySoakState(
    int SchemaVersion,
    string Backend,
    string ProviderId,
    int ServerMajor,
    string? ServerVersion,
    string? Machine,
    string? Commit,
    long BaseTs,
    int Tags,
    int RowsPerCycle,
    int BatchSize,
    double CycleIntervalSeconds,
    double PlannedHours,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    double CompletedSeconds,
    long Cycles,
    long SamplesWritten,
    long SamplesVerified,
    long AggregatesWritten,
    long MissingOrDuplicate,
    long ErrorCount,
    long QueryChecks,
    long QueryFailures,
    long NextSequence,
    SoakLatencyStat WriteLatency,
    SoakLatencyStat VerifyLatency,
    double? PeakWorkingSetMb,
    double? PeakGcHeapMb,
    string? LastError,
    bool Completed,
    bool Ok)
{
    public const int CurrentSchemaVersion = 1;

    public double CompletedHours => CompletedSeconds / 3600d;
    public double P50WriteMs => WriteLatency.Percentile(0.50);
    public double P95WriteMs => WriteLatency.Percentile(0.95);
    public double P99WriteMs => WriteLatency.Percentile(0.99);
    public double P95VerifyMs => VerifyLatency.Percentile(0.95);

    public bool IsCompatibleWith(HistorySoakOptions options) =>
        SchemaVersion == CurrentSchemaVersion &&
        string.Equals(Backend, options.Backend, StringComparison.OrdinalIgnoreCase) &&
        BaseTs == options.BaseTs &&
        Tags == options.Tags &&
        RowsPerCycle == NormalizedRowsPerCycle(options) &&
        BatchSize == options.BatchSize &&
        Math.Abs(PlannedHours - options.DurationHours) < 1e-9;

    public static int NormalizedRowsPerCycle(HistorySoakOptions options)
    {
        var tags = Math.Max(1, options.Tags);
        return Math.Max(1, options.RowsPerCycle / tags) * tags;
    }
}

/// <summary>
/// 72 小时现场/固定机长稳 runner：持续按固定节奏写入原始+5 分钟聚合、回读校验（原始序列、LastBefore、聚合桶）、
/// 每 10 轮重放同值写入验证不产生重复，并把进度（计数、延迟分布、内存峰值、错误、下一序列）原子写入检查点。
/// 支持 --resume 断点续跑（保留原始 StartedAt/计数/序列）；墙钟时长与零错误由 PostgresProductionReadiness 门禁复核。
/// 负载是合成、确定性的，不替代真实采集配置；现场执行时应同时按运维手册观察真实业务负载、备份与网络条件。
/// </summary>
public static class HistorySoakRunner
{
    public static async Task<HistorySoakState> RunAsync(IHistoryBackend backend, HistorySoakOptions options, HistorySoakState? resume,
        Func<HistorySoakState, Task>? checkpoint = null, Func<DateTimeOffset>? clock = null, CancellationToken ct = default)
    {
        if (!(options.DurationHours > 0)) throw new ArgumentOutOfRangeException(nameof(options), "DurationHours 必须大于 0");
        if (options.Tags <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Tags 必须大于 0");
        if (options.BatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(options), "BatchSize 必须大于 0");
        if (options.CycleIntervalSeconds < 0.001) throw new ArgumentOutOfRangeException(nameof(options), "CycleIntervalSeconds 不能小于 0.001");
        if (options.MaxCyclesPerRun < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxCyclesPerRun 不能为负");
        clock ??= () => DateTimeOffset.UtcNow;
        var rowsPerCycle = HistorySoakState.NormalizedRowsPerCycle(options);
        var durationSeconds = options.DurationHours * 3600d;

        HistorySoakState state;
        if (resume is null)
        {
            var now = clock();
            state = new HistorySoakState(
                HistorySoakState.CurrentSchemaVersion,
                options.Backend.ToLowerInvariant(),
                backend.Capabilities.ProviderId,
                options.ServerMajor,
                options.ServerVersion,
                options.Machine ?? Environment.MachineName,
                options.Commit,
                options.BaseTs,
                options.Tags,
                rowsPerCycle,
                options.BatchSize,
                options.CycleIntervalSeconds,
                options.DurationHours,
                now,
                null,
                0,
                0, 0, 0, 0, 0, 0, 0, 0, 0,
                SoakLatencyStat.Empty,
                SoakLatencyStat.Empty,
                null,
                null,
                null,
                false,
                false);
        }
        else
        {
            if (!resume.IsCompatibleWith(options))
                throw new InvalidOperationException("检查点与本次 soak 参数不一致（backend/base-ts/tags/rows/batch/interval/duration）；拒绝用旧会话续跑");
            state = resume with { Completed = false, Ok = false, FinishedAt = null };
        }

        var baseCompleted = state.CompletedSeconds;
        var runWatch = Stopwatch.StartNew();
        var cyclesThisRun = 0;
        var consecutiveErrors = 0;
        while (!state.Completed)
        {
            ct.ThrowIfCancellationRequested();
            var cycleWatch = Stopwatch.StartNew();
            HistorySoakState? next = null;
            try
            {
                next = await RunCycleAsync(backend, state, ct);
                consecutiveErrors = 0;
            }
            catch (OperationCanceledException)
            {
                state = state with { CompletedSeconds = baseCompleted + runWatch.Elapsed.TotalSeconds, LastError = "cancelled", Ok = false };
                if (checkpoint is not null) await checkpoint(state);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                consecutiveErrors++;
                state = state with
                {
                    Cycles = state.Cycles + 1,
                    ErrorCount = state.ErrorCount + 1,
                    LastError = $"{ex.GetType().Name}: {ex.Message}",
                    CompletedSeconds = baseCompleted + runWatch.Elapsed.TotalSeconds,
                    Ok = false
                };
                if (checkpoint is not null) await checkpoint(state);
                if (consecutiveErrors >= 3) break;
                await DelayRemainingAsync(cycleWatch, options.CycleIntervalSeconds, ct);
                cyclesThisRun++;
                if (options.MaxCyclesPerRun > 0 && cyclesThisRun >= options.MaxCyclesPerRun) break;
                continue;
            }

            state = next!;
            try
            {
                await DelayRemainingAsync(cycleWatch, options.CycleIntervalSeconds, ct);
            }
            catch (OperationCanceledException)
            {
                state = state with { CompletedSeconds = baseCompleted + runWatch.Elapsed.TotalSeconds, LastError = "cancelled", Ok = false };
                if (checkpoint is not null) await checkpoint(state);
                throw;
            }
            var elapsed = baseCompleted + runWatch.Elapsed.TotalSeconds;
            var process = Process.GetCurrentProcess();
            var peakWorkingSet = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1);
            var peakGcHeap = Math.Round(GC.GetTotalMemory(false) / (1024d * 1024d), 1);
            state = state with
            {
                CompletedSeconds = elapsed,
                PeakWorkingSetMb = Math.Max(state.PeakWorkingSetMb ?? 0, peakWorkingSet),
                PeakGcHeapMb = Math.Max(state.PeakGcHeapMb ?? 0, peakGcHeap)
            };
            if (elapsed >= durationSeconds - 0.0005)
            {
                state = state with { Completed = true, FinishedAt = clock() };
                state = Finalize(state);
            }
            if (checkpoint is not null) await checkpoint(state);
            cyclesThisRun++;
            if (!state.Completed && options.MaxCyclesPerRun > 0 && cyclesThisRun >= options.MaxCyclesPerRun) break;
        }
        if (state.Completed) state = Finalize(state);
        return state;
    }

    private static HistorySoakState Finalize(HistorySoakState state)
    {
        var ok = state.Completed && state.ErrorCount == 0 && state.MissingOrDuplicate == 0 && state.QueryFailures == 0 &&
                 state.SamplesWritten > 0 && state.SamplesVerified >= state.SamplesWritten;
        return state with { Ok = ok };
    }

    private static async Task DelayRemainingAsync(Stopwatch cycleWatch, double intervalSeconds, CancellationToken ct)
    {
        var remaining = intervalSeconds - cycleWatch.Elapsed.TotalSeconds;
        if (remaining > 0.001) await Task.Delay(TimeSpan.FromSeconds(remaining), ct);
    }

    private static async Task<HistorySoakState> RunCycleAsync(IHistoryBackend backend, HistorySoakState state, CancellationToken ct)
    {
        var tags = state.Tags;
        var rowsPerCycle = state.RowsPerCycle;
        var rows = new List<HistoryValue>(rowsPerCycle);
        var firstTs = state.BaseTs + (state.NextSequence / tags) * 1000L;
        var lastTs = state.BaseTs + ((state.NextSequence + rowsPerCycle - 1) / tags) * 1000L;
        for (var i = 0; i < rowsPerCycle; i++)
        {
            var seq = state.NextSequence + i;
            var tag = (int)(seq % tags) + 1;
            var ts = state.BaseTs + (seq / tags) * 1000L;
            var value = Math.Round(Math.Sin(seq * 0.01d) * 50d + 100d, 3);
            var quality = seq % 97 == 0 ? TagQuality.Uncertain : TagQuality.Good;
            var text = seq % 50 == 0 ? $"T{seq}" : null;
            var simulated = seq % 101 == 0;
            rows.Add(new HistoryValue(tag, ts, value, quality, text, simulated));
        }
        var expectedLines = rows.Select(FormatRaw).OrderBy(x => x, StringComparer.Ordinal).ToList();

        var writeWatch = Stopwatch.StartNew();
        for (var offset = 0; offset < rows.Count; offset += state.BatchSize)
        {
            var batch = rows.GetRange(offset, Math.Min(state.BatchSize, rows.Count - offset));
            await backend.WriteRawAsync(batch, ct);
        }
        if (state.Cycles % 10 == 0)
        {
            // 同值重放最后一批：验证同 (TagId,Ts) 幂等覆盖不会产生重复/错误值。
            var lastOffset = Math.Max(0, (rows.Count - 1) / state.BatchSize * state.BatchSize);
            await backend.WriteRawAsync(rows.GetRange(lastOffset, rows.Count - lastOffset), ct);
        }
        var cycleIndex = state.Cycles;
        var avg = Math.Round(100d + cycleIndex % 20, 3);
        var aggTs = state.BaseTs + cycleIndex * 300_000L;
        var aggregates = new List<Scada.Core.Models.AggregateValue>(tags);
        for (var tag = 1; tag <= tags; tag++)
            aggregates.Add(new Scada.Core.Models.AggregateValue(tag, aggTs, avg, avg - 1, avg + 1, 12, 0, 0));
        await backend.WriteAggregate5MinAsync(aggregates, ct);
        var writeMs = writeWatch.Elapsed.TotalMilliseconds;

        var verifyWatch = Stopwatch.StartNew();
        var queryFailures = 0L;
        var missing = 0L;
        var verified = 0L;
        var tagIds = Enumerable.Range(1, tags).ToArray();
        var series = await backend.QueryRawAsync(tagIds, firstTs, lastTs, ct);
        var actualLines = new List<string>();
        foreach (var s in series)
            foreach (var p in s.Points)
                actualLines.Add(FormatPoint(s.TagId, p));
        actualLines.Sort(StringComparer.Ordinal);
        var matched = CountCommon(expectedLines, actualLines);
        verified += matched;
        if (matched != expectedLines.Count || actualLines.Count != expectedLines.Count)
        {
            queryFailures++;
            missing += expectedLines.Count - matched + Math.Max(0, actualLines.Count - expectedLines.Count);
        }
        var lastBefore = await backend.LastBeforeAsync(tagIds, lastTs, ct);
        if (lastBefore.Count != tags)
        {
            queryFailures++;
            missing += Math.Abs(tags - lastBefore.Count);
        }
        else
        {
            var expectedLastPerTag = rows.GroupBy(r => r.TagId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Ts).Last());
            foreach (var actual in lastBefore)
            {
                if (!expectedLastPerTag.TryGetValue(actual.TagId, out var expected) || !SameRaw(actual, expected))
                {
                    queryFailures++;
                    missing++;
                }
            }
        }
        var aggSeries = await backend.QueryAggregate5MinAsync([1], aggTs, aggTs, ct);
        var aggPoints = aggSeries.Sum(x => x.Points.Count);
        if (aggPoints != 1 || Math.Abs(aggSeries[0].Points[0].Value - avg) > 1e-9)
        {
            queryFailures++;
            missing++;
        }
        var verifyMs = verifyWatch.Elapsed.TotalMilliseconds;

        return state with
        {
            Cycles = state.Cycles + 1,
            NextSequence = state.NextSequence + rowsPerCycle,
            SamplesWritten = state.SamplesWritten + rowsPerCycle,
            SamplesVerified = state.SamplesVerified + verified,
            AggregatesWritten = state.AggregatesWritten + tags,
            MissingOrDuplicate = state.MissingOrDuplicate + missing,
            QueryChecks = state.QueryChecks + 3,
            QueryFailures = state.QueryFailures + queryFailures,
            WriteLatency = state.WriteLatency.Add(writeMs),
            VerifyLatency = state.VerifyLatency.Add(verifyMs)
        };
    }

    private static long CountCommon(List<string> expected, List<string> actual)
    {
        // 两列表均已排序；按多重集交集计数（同一规范行可出现多次时也不会多算）。
        long common = 0;
        int i = 0, j = 0;
        while (i < expected.Count && j < actual.Count)
        {
            var cmp = string.CompareOrdinal(expected[i], actual[j]);
            if (cmp == 0) { common++; i++; j++; }
            else if (cmp < 0) i++;
            else j++;
        }
        return common;
    }

    private static bool SameRaw(HistoryValue a, HistoryValue b) =>
        a.TagId == b.TagId && a.Ts == b.Ts && Math.Abs(a.Value - b.Value) < 1e-9 && a.Quality == b.Quality &&
        a.Simulated == b.Simulated && string.Equals(a.Text, b.Text, StringComparison.Ordinal);

    private static string FormatRaw(HistoryValue v) =>
        $"R|{v.TagId}|{v.Ts}|{D(v.Value)}|{(int)v.Quality}|{(v.Simulated ? 1 : 0)}|{v.Text ?? ""}";

    private static string FormatPoint(int tagId, Scada.Core.Models.HistoryPoint p) =>
        $"R|{tagId}|{p.Ts}|{D(p.Value)}|{(int)p.Quality}|{(p.Simulated ? 1 : 0)}|{p.Text ?? ""}";

    private static string D(double value)
    {
        var rounded = Math.Round(value, 9);
        if (rounded == 0) rounded = 0;
        return rounded.ToString("0.#########", CultureInfo.InvariantCulture);
    }

    /// <summary>把长稳会话状态转换为 field-soak-72h 准入证据；是否达到 72h/零错误由准入校验器再次复核。</summary>
    public static PostgresAdmissionEvidence ToEvidence(HistorySoakState state)
    {
        var metrics = new Dictionary<string, double>
        {
            ["plannedHours"] = Math.Round(state.PlannedHours, 6),
            ["completedHours"] = Math.Round(state.CompletedHours, 6),
            ["cycles"] = state.Cycles,
            ["samplesWritten"] = state.SamplesWritten,
            ["samplesVerified"] = state.SamplesVerified,
            ["aggregatesWritten"] = state.AggregatesWritten,
            ["missingOrDuplicate"] = state.MissingOrDuplicate,
            ["errorCount"] = state.ErrorCount,
            ["queryChecks"] = state.QueryChecks,
            ["queryFailures"] = state.QueryFailures,
            ["p50WriteMs"] = state.P50WriteMs,
            ["p95WriteMs"] = state.P95WriteMs,
            ["p99WriteMs"] = state.P99WriteMs,
            ["maxWriteMs"] = Math.Round(state.WriteLatency.MaxMs, 3),
            ["p95VerifyMs"] = state.P95VerifyMs,
            ["peakWorkingSetMb"] = state.PeakWorkingSetMb ?? 0,
            ["peakGcHeapMb"] = state.PeakGcHeapMb ?? 0
        };
        var facts = new Dictionary<string, string>
        {
            ["backend"] = state.Backend,
            ["providerId"] = state.ProviderId,
            ["completed"] = state.Completed ? "true" : "false",
            ["machine"] = state.Machine ?? "",
            ["commit"] = state.Commit ?? "",
            ["serverVersion"] = state.ServerVersion ?? ""
        };
        var problems = new List<string>();
        if (!state.Completed) problems.Add("soak-not-completed");
        if (state.ErrorCount > 0) problems.Add($"errorCount={state.ErrorCount}");
        if (state.MissingOrDuplicate > 0) problems.Add($"missingOrDuplicate={state.MissingOrDuplicate}");
        if (state.QueryFailures > 0) problems.Add($"queryFailures={state.QueryFailures}");
        if (state.LastError is not null) problems.Add(state.LastError);
        return new PostgresAdmissionEvidence(
            PostgresProductionReadiness.EvidenceSchemaVersion,
            PostgresProductionReadiness.GateSoak,
            PostgresProductionReadiness.ProviderId,
            state.ServerMajor,
            state.ServerVersion ?? "",
            state.Ok,
            state.StartedAt,
            state.FinishedAt ?? state.StartedAt,
            metrics,
            facts,
            problems);
    }
}
