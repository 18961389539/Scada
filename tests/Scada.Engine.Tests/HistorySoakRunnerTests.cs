using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class HistorySoakRunnerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 26, 3, 0, 0, TimeSpan.Zero);

    private static HistoryStore CreateStore(TempDir dir, out IOptions<ScadaSettings> options)
    {
        options = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, ShiftTimeZone = "UTC", AggregationEnabled = false });
        return new HistoryStore(new HistoryDbFactory(options), options);
    }

    [Fact]
    public void LatencyStatKeepsBoundedReservoirAndExactCounters()
    {
        var stat = SoakLatencyStat.Empty;
        for (var i = 1; i <= 5000; i++) stat = stat.Add(i / 10d);
        Assert.Equal(5000, stat.Count);
        Assert.Equal(5000 * 5001 / 2 / 10d, stat.SumMs, 6);
        Assert.Equal(500, stat.MaxMs, 6);
        Assert.Equal(SoakLatencyStat.ReservoirCapacity, stat.SampleMs.Count);
        Assert.InRange(stat.Percentile(0.50), 1, 500);
        Assert.InRange(stat.Percentile(0.95), stat.Percentile(0.50), 500);
        Assert.Equal(0, SoakLatencyStat.Empty.Percentile(0.95));
    }

    [Fact]
    public async Task ShortSqliteSoakCompletesWithZeroErrorsAndRoundTripsCheckpoint()
    {
        using var dir = new TempDir();
        var store = CreateStore(dir, out _);
        // 预热一次 SQLite 建库（首个批次含建表冷启动），避免 soak 时长被初始化耗时吃掉。
        await store.WriteRawAsync([new HistoryValue(1, 1_800_000_000_000L, 1.0, Scada.Core.Enums.TagQuality.Good)], default);
        var options = new HistorySoakOptions(
            DurationHours: 0.00022, // ~0.79s
            Tags: 4,
            RowsPerCycle: 16,
            BatchSize: 8,
            CycleIntervalSeconds: 0.02,
            Backend: "sqlite",
            ServerMajor: 0,
            ServerVersion: "SQLite test",
            Machine: "test-machine",
            Commit: "test-commit",
            BaseTs: 1_900_000_000_000L);
        var checkpoints = 0;
        var state = await HistorySoakRunner.RunAsync(store, options, null, _ => { checkpoints++; return Task.CompletedTask; }, () => FixedNow);
        Assert.True(state.Completed, $"cycles={state.Cycles} elapsed={state.CompletedHours:0.0000}h");
        Assert.True(state.Ok, $"errors={state.ErrorCount} missing={state.MissingOrDuplicate} queryFailures={state.QueryFailures}");
        Assert.True(state.Cycles >= 2, $"cycles={state.Cycles}");
        Assert.Equal(state.Cycles * 16, state.SamplesWritten);
        Assert.Equal(state.SamplesWritten, state.SamplesVerified);
        Assert.Equal(0, state.ErrorCount);
        Assert.Equal(0, state.MissingOrDuplicate);
        Assert.Equal(0, state.QueryFailures);
        Assert.Equal(state.Cycles * 3, state.QueryChecks);
        Assert.Equal(FixedNow, state.StartedAt);
        Assert.True(state.FinishedAt >= FixedNow);
        Assert.True(checkpoints >= state.Cycles);
        Assert.True(state.WriteLatency.Count == state.Cycles);

        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var roundTrip = JsonSerializer.Deserialize<HistorySoakState>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(roundTrip);
        Assert.Equal(state.Cycles, roundTrip!.Cycles);
        Assert.Equal(state.SamplesWritten, roundTrip.SamplesWritten);
        Assert.Equal(state.WriteLatency.Count, roundTrip.WriteLatency.Count);
        Assert.Equal(state.WriteLatency.Percentile(0.95), roundTrip.WriteLatency.Percentile(0.95));
        Assert.True(roundTrip.IsCompatibleWith(options));

        // 合成一个真实 72h 完成态，验证 ToEvidence 能通过 field-soak-72h 门禁（墙钟 72h + 零错误）。
        var longRun = state with
        {
            Backend = "postgresql", ProviderId = "postgresql", ServerMajor = 16, ServerVersion = "16.9",
            PlannedHours = 72, CompletedSeconds = 72 * 3600, StartedAt = FixedNow.AddHours(-72), FinishedAt = FixedNow,
            Completed = true, Ok = true, ErrorCount = 0, MissingOrDuplicate = 0, QueryFailures = 0
        };
        var evidence = HistorySoakRunner.ToEvidence(longRun);
        Assert.True(evidence.Ok);
        using var evidenceDir = new TempDir();
        await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir.Path, evidence);
        var view = PostgresProductionReadiness.Evaluate(evidenceDir.Path, 16, "16.9", FixedNow);
        Assert.Equal("pass", view.Gates.Single(g => g.Key == PostgresProductionReadiness.GateSoak).Status);

        // 短时 SQLite 会话的原始证据不合门禁：backend 非 postgresql 且 plannedHours<72。
        var shortEvidence = HistorySoakRunner.ToEvidence(state);
        Assert.True(shortEvidence.Ok);
        await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir.Path, shortEvidence);
        var shortView = PostgresProductionReadiness.Evaluate(evidenceDir.Path, 16, "16.9", FixedNow);
        // SQLite 会话证据 providerId=sqlite 会被判 invalid（非 PostgreSQL 证据永不通过准入）。
        Assert.Equal("invalid", shortView.Gates.Single(g => g.Key == PostgresProductionReadiness.GateSoak).Status);
    }

    [Fact]
    public async Task ResumeContinuesSequenceAndCyclesWithoutReset()
    {
        using var dir = new TempDir();
        var store = CreateStore(dir, out _);
        await store.WriteRawAsync([new HistoryValue(1, 1_800_000_000_000L, 1.0, Scada.Core.Enums.TagQuality.Good)], default);
        var options = new HistorySoakOptions(
            DurationHours: 72,
            Tags: 3,
            RowsPerCycle: 12,
            BatchSize: 6,
            CycleIntervalSeconds: 0.001,
            Backend: "sqlite",
            ServerMajor: 0,
            ServerVersion: "SQLite test",
            Machine: "test-machine",
            BaseTs: 1_900_100_000_000L,
            MaxCyclesPerRun: 2);
        var first = await HistorySoakRunner.RunAsync(store, options, null, null, () => FixedNow);
        Assert.False(first.Completed);
        Assert.False(first.Ok);
        Assert.Equal(2, first.Cycles);
        Assert.Equal(24, first.NextSequence);
        Assert.Equal(0, first.ErrorCount);

        var resumeOptions = options with { MaxCyclesPerRun = 3 };
        var second = await HistorySoakRunner.RunAsync(store, resumeOptions, first, null, () => FixedNow);
        Assert.False(second.Completed);
        Assert.Equal(5, second.Cycles);
        Assert.Equal(60, second.NextSequence);
        Assert.Equal(60, second.SamplesWritten);
        Assert.Equal(60, second.SamplesVerified);
        Assert.Equal(first.StartedAt, second.StartedAt);
        Assert.Equal(0, second.ErrorCount);
        Assert.True(second.CompletedSeconds > first.CompletedSeconds);

        // 参数不一致（如 tags 变化）必须拒绝恢复。
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HistorySoakRunner.RunAsync(store, resumeOptions with { Tags = 4, RowsPerCycle = 16 }, second, null, () => FixedNow));
    }
}
