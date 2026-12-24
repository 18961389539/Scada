using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class HistoryReliabilityTests
{
    [Fact]
    public async Task HistoryWriteEmitsTraceWithBoundedTags()
    {
        using var dir = new TempDir();
        using var bus = new ObservedBus();
        var store = new FlakyStore();
        var tag = new Tag
        {
            Id = 1, DeviceId = 1, Name = "forbidden-point-name", DataType = TagDataType.Double,
            ArchiveMode = ArchiveMode.OnChange
        };
        var stopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ScadaTelemetry.HistorySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "history.write") stopped.TrySetResult(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new Snapshot(tag), store,
            Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 100, ArchiveBatchSize = 1, HistoryRoot = dir.Path }),
            new HistorySpool(dir.Path), NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default);
        try
        {
            await bus.Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bus.Publish(new TagValue(1, 42, TagQuality.Good, 1000, DefinitionRevision: 1));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var span = await stopped.Task.WaitAsync(timeout.Token);
            Assert.Equal("sqlite", span.GetTagItem("db.system"));
            Assert.Equal(DatabaseMetrics.HistoryWrite, span.GetTagItem("scada.operation"));
            Assert.Equal(1, span.GetTagItem("scada.history.records"));
            Assert.Null(span.GetTagItem("tag_name"));
            Assert.Null(span.GetTagItem("tag"));
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public async Task RepeatedCalculationScansInOneBatchArchiveOnlyValueAndQualityTransitions()
    {
        using var dir = new TempDir(); using var bus = new ObservedBus(); var store = new FlakyStore();
        var tag = new Tag { Id = 1, Name = "constant calculation", Kind = TagKind.Calculated, DataType = TagDataType.Double };
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new Snapshot(tag), store,
            Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 500, ArchiveBatchSize = 2000, HistoryRoot = dir.Path }), new HistorySpool(dir.Path), NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default); await bus.Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            for (var i = 0; i < 100; i++) bus.Publish(new(1, 42, TagQuality.Good, 1000 + i, DefinitionRevision: 1));
            bus.Publish(new(1, 42, TagQuality.Uncertain, 1101, DefinitionRevision: 1));
            bus.Publish(new(1, 42, TagQuality.Good, 1102, DefinitionRevision: 1));
            bus.Publish(new(1, 43, TagQuality.Good, 1103, DefinitionRevision: 1));
            await Until(() => store.Attempts > 0);
        }
        finally { await writer.StopAsync(default); }
        var written = store.Written.ToArray(); Assert.Equal(4, written.Length);
        Assert.Equal(new[] { 1000L, 1101L, 1102L, 1103L }, written.Select(x => x.Ts));
    }

    [Fact]
    public async Task StringOnChangeArchivesOnlyRealTextChangesAfterFlush()
    {
        using var dir = new TempDir(); using var bus = new ObservedBus(); var store = new FlakyStore();
        var tag = new Tag { Id = 1, DeviceId = 1, Name = "lot", DataType = TagDataType.String, TextLength = 32, ArchiveMode = ArchiveMode.OnChange };
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new Snapshot(tag), store,
            Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 100, ArchiveBatchSize = 1, HistoryRoot = dir.Path }), new HistorySpool(dir.Path), NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default); await bus.Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            bus.Publish(new TagValue(1, 0, TagQuality.Good, 1000, Text: "LOT-A"));
            await Until(() => store.Written.Count == 1);
            bus.Publish(new TagValue(1, 0, TagQuality.Good, 1001, Text: "LOT-A"));
            await Task.Delay(300);
            Assert.Single(store.Written);
            bus.Publish(new TagValue(1, 0, TagQuality.Good, 1002, Text: "LOT-B"));
            await Until(() => store.Written.Count == 2);
        }
        finally { await writer.StopAsync(default); }
        Assert.Equal(["LOT-A", "LOT-B"], store.Written.Select(x => x.Text));
    }

    private static HistoryValue[] Batch(int tagId, long ts) => new[] { new HistoryValue(tagId, ts, tagId * 10, TagQuality.Good) };

    [Fact]
    public async Task SpilledBatchesSurviveRestartAndReplayInOrder()
    {
        using var dir = new TempDir();
        var before = new HistorySpool(dir.Path);
        await before.AppendAsync(Batch(1, 1000), default);
        await before.AppendAsync(Batch(2, 2000), default);
        Assert.True(before.PendingBytes > 0);

        var after = new HistorySpool(dir.Path);
        var written = new List<HistoryValue>();
        await after.DrainAsync(batch => { written.AddRange(batch); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 1, 2 }, written.Select(x => x.TagId));
        Assert.Equal(0, after.PendingBytes);
        Assert.Equal(0, after.SegmentCount);
        Assert.Empty(Directory.Exists(after.DirectoryPath) ? Directory.GetFiles(after.DirectoryPath, "history-spool*.ndjson") : []);
    }

    [Fact]
    public async Task DrainStopsAtFirstFailureAndKeepsUnwrittenBatches()
    {
        using var dir = new TempDir(); var spool = new HistorySpool(dir.Path);
        for (var i = 1; i <= 3; i++) await spool.AppendAsync(Batch(i, i * 1000), default);

        var attempted = new List<int>();
        await Assert.ThrowsAsync<IOException>(() => spool.DrainAsync(batch =>
        {
            var tagId = batch.First().TagId; attempted.Add(tagId);
            return tagId == 2 ? Task.FromException(new IOException("history db unavailable")) : Task.CompletedTask;
        }, default));

        Assert.Equal(new[] { 1, 2 }, attempted);
        Assert.True(spool.PendingBytes > 0);

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 2, 3 }, written);
        Assert.Equal(0, spool.PendingBytes);
    }

    [Fact]
    public async Task SpoolRefusesBatchesBeyondItsLimitAndCountsThem()
    {
        using var dir = new TempDir(); var spool = new HistorySpool(dir.Path, maxBytes: 512);
        var rejected = 0;
        for (var i = 1; i <= 20; i++)
        {
            try { await spool.AppendAsync(Batch(i, i * 1000), default); }
            catch (IOException) { rejected++; break; }
        }

        Assert.Equal(1, rejected);
        Assert.Equal(1, spool.DroppedBatches);
        Assert.True(spool.PendingBytes > 0);
    }

    [Fact]
    public async Task HistoryWriterSpillsWhenStoreFailsAndReplaysAfterRecovery()
    {
        using var dir = new TempDir();
        var bus = new RealtimeBus(); var store = new FlakyStore { Fail = true }; var spool = new HistorySpool(dir.Path);
        var settings = Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 100, ArchiveBatchSize = 8, HistoryRoot = dir.Path });
        var writer = new HistoryWriterService(bus, new RealtimeCache(), new Snapshot(new Tag { Id = 1, DeviceId = 1, ArchiveMode = ArchiveMode.OnChange }), store, settings, spool, NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default);
        try
        {
            // 采集器在宿主启动后才开始轮询，这里同样持续发布直到写入服务确实订阅并处理。
            for (var i = 0; i < 100 && spool.PendingBytes == 0; i++)
            {
                bus.Publish(new TagValue(1, 10 + i, TagQuality.Good, ScadaTime.NowMs(), 0));
                await Task.Delay(50);
            }
            Assert.True(spool.PendingBytes > 0, "写库失败后批次应转入磁盘暂存");

            store.Fail = false;
            await Until(() => spool.PendingBytes == 0 && store.Written.Count > 0, () => $"pending={spool.PendingBytes} written={store.Written.Count}");

            Assert.NotEmpty(store.Written);
            Assert.All(store.Written, x => Assert.Equal(1, x.TagId));
            Assert.True(store.Written.Select(x => x.Value).SequenceEqual(store.Written.Select(x => x.Value).OrderBy(x => x)));
        }
        finally { await writer.StopAsync(default); writer.Dispose(); }
    }

    [Fact]
    public async Task IdleWriterKeepsRetryingAPersistedBacklogDuringAProlongedOutage()
    {
        using var dir = new TempDir(); var spool = new HistorySpool(dir.Path);
        await spool.AppendAsync(Batch(1, 1000), default);
        var store = new FlakyStore { Fail = true };
        var settings = Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 200, HistoryRoot = dir.Path });
        using var writer = new HistoryWriterService(new RealtimeBus(), new RealtimeCache(), new Snapshot(), store, settings, spool, NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default);
        try
        {
            await Until(() => store.Attempts >= 3 || writer.ExecuteTask!.IsCompleted);
            Assert.False(writer.ExecuteTask!.IsCompleted, writer.ExecuteTask.Exception?.ToString());
            Assert.True(spool.PendingBytes > 0);
            store.Fail = false;
            await Until(() => spool.PendingBytes == 0 && store.Written.Count == 1);
            Assert.Equal(1000, store.Written.Single().Ts);
        }
        finally { await writer.StopAsync(default); }
    }

    [Theory]
    [InlineData(HistoryResolution.Raw, 100)]
    [InlineData(HistoryResolution.FiveMinute, 60000)]
    [InlineData(HistoryResolution.Hour, 3600000)]
    public async Task TrendQueryStreamsAcrossYearBoundaryWithinTotalPointBudget(HistoryResolution resolution, long step)
    {
        using var dir = new TempDir();
        var store = new HistoryStore(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = dir.Path })));
        var start = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var values = Enumerable.Range(0, 500).SelectMany(index => new[] { 1, 2 }.Select(tagId =>
            new HistoryValue(tagId, start + index * step, index == 250 ? 999 : 1, index == 251 ? TagQuality.Bad : TagQuality.Good))).ToArray();
        if (resolution == HistoryResolution.Raw) await store.WriteRawAsync(values, default);
        else
        {
            var aggregates = values.Select(x => new AggregateValue(x.TagId, x.Ts, x.Value, x.Value, x.Value, 1)).ToArray();
            if (resolution == HistoryResolution.FiveMinute) await store.WriteAggregate5MinAsync(aggregates, default);
            else await store.WriteAggregateHourAsync(aggregates, default);
        }
        var result = await new HistoryQueryService(store).QueryAsync([1, 2], start, start + 499 * step, maxPoints: 100);
        Assert.Equal(resolution, result.Resolution);
        Assert.True(result.Downsampled);
        Assert.Equal(2, result.Series.Count);
        Assert.InRange(result.Series.Sum(x => x.Points.Count), 4, 100);
        foreach (var series in result.Series)
        {
            Assert.Equal(start, series.Points[0].Ts);
            Assert.Equal(start + 499 * step, series.Points[^1].Ts);
            Assert.Contains(series.Points, point => point.Value == 999);
            if (resolution == HistoryResolution.Raw) Assert.Contains(series.Points, point => point.Quality == TagQuality.Bad);
        }
    }

    [Fact]
    public async Task QueryBudgetsRejectIncompleteResultsAndReleaseConcurrencySlot()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = dir.Path })));
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await store.WriteRawAsync([new HistoryValue(1, start, 1, TagQuality.Good), new HistoryValue(1, start + 1, 2, TagQuality.Bad)], default);
        using var query = new HistoryQueryService(store, Options.Create(new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 1, HistoryQueryMaxReadPoints = 1, HistoryAnalysisMaxPoints = 1
        }));
        var trendError = await Assert.ThrowsAsync<HistoryQueryException>(() => query.QueryAsync([1], start, start + 1, maxPoints: 10));
        Assert.Equal("history_query_read_limit", trendError.Code);
        var analysisError = await Assert.ThrowsAsync<HistoryQueryException>(() => query.QueryRawExactAsync([1], start, start + 1));
        Assert.Equal("history_query_read_limit", analysisError.Code);
        Assert.Equal(2, query.ReadLimitedQueries);
        Assert.Equal(0, query.ActiveQueries);
        Assert.Single((await query.QueryRawExactAsync([1], start, start)).Single().Points);
    }

    [Fact]
    public async Task RawSegmentQueryKeepsRawResolutionAndReportsGaps()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = dir.Path })));
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await store.WriteRawAsync([new HistoryValue(1, start, 1, TagQuality.Good), new HistoryValue(1, start + 60_000, 2, TagQuality.Good)], default);
        var loss = new HistoryLossLog();
        loss.Record(HistoryGapKind.Rejected, start + 10_000, start + 20_000, detail: "bus");
        using var query = new HistoryQueryService(store, Options.Create(new ScadaSettings { HistoryRoot = dir.Path }), loss);
        var result = await query.QueryRawExactResultAsync([1], start, start + 60_000);
        Assert.Equal(HistoryResolution.Raw, result.Resolution);
        Assert.False(result.Downsampled);
        Assert.Equal(2, Assert.Single(result.Series).Points.Count);
        Assert.Contains(result.Gaps!, gap => gap.Kind == HistoryGapKind.Rejected && gap.From == start + 10_000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueryDeadlineAndCallerCancellationReleaseBusySlot(bool deadline)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<HistoryValue> Block([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            yield break;
        }
        var store = new FlakyStore { ReadValues = Block };
        using var query = new HistoryQueryService(store, Options.Create(new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 1, HistoryQueryTimeoutSeconds = 1
        }));
        using var cancel = new CancellationTokenSource();
        var running = query.QueryAsync([1], 0, 1, cancel.Token, 10);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var busy = await Assert.ThrowsAsync<HistoryQueryException>(() => query.QueryAsync([1], 0, 1, maxPoints: 10));
        Assert.Equal("history_query_busy", busy.Code);
        if (deadline)
        {
            var timeout = await Assert.ThrowsAsync<HistoryQueryException>(() => running);
            Assert.Equal("history_query_timeout", timeout.Code);
            Assert.Equal(1, query.TimedOutQueries);
        }
        else
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            Assert.Equal(0, query.TimedOutQueries);
        }
        Assert.Equal(0, query.ActiveQueries);
        Assert.Equal(1, query.RejectedQueries);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(30, 1)]
    public async Task RetentionKeepsRecentDataAndOnlyExpiresHoursWhenExplicitlyConfigured(int hourDays, int expectedHours)
    {
        using var dir = new TempDir();
        var settings = new ScadaSettings
        {
            ConfigDbPath = Path.Combine(dir.Path, "missing-config.db"), HistoryRoot = Path.Combine(dir.Path, "history"),
            BackupRoot = Path.Combine(dir.Path, "backups"), HistoryRetentionMonths = 1,
            Agg5MinRetentionDays = 7, AggHourRetentionDays = hourDays, AggregationEnabled = false
        };
        var factory = new HistoryDbFactory(Options.Create(settings));
        var store = new HistoryStore(factory);
        var now = DateTimeOffset.UtcNow;
        var current = now.AddDays(-1).ToUnixTimeMilliseconds();
        var oldFive = now.AddDays(-10).ToUnixTimeMilliseconds();
        var oldHour = now.AddDays(-40).ToUnixTimeMilliseconds();
        await store.WriteAggregate5MinAsync([new AggregateValue(1, oldFive, 1, 1, 1, 1), new AggregateValue(1, current, 2, 2, 2, 1)], default);
        await store.WriteAggregateHourAsync([new AggregateValue(1, oldHour, 1, 1, 1, 1), new AggregateValue(1, current, 2, 2, 2, 1)], default);
        var oldMonth = now.AddMonths(-3);
        var expired = factory.GetRawPath(oldMonth.Year, oldMonth.Month);
        var recent = factory.GetRawPath(now.Year, now.Month);
        await store.WriteRawAsync([new HistoryValue(1, oldMonth.ToUnixTimeMilliseconds(), 1, TagQuality.Good),
            new HistoryValue(1, now.ToUnixTimeMilliseconds(), 2, TagQuality.Good)], default);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        using var maintenance = new Scada.Engine.Maintenance.MaintenanceService(Options.Create(settings), store,
            NullLogger<Scada.Engine.Maintenance.MaintenanceService>.Instance, runtime);
        await maintenance.RunOnceAsync(default);
        Assert.False(File.Exists(expired));
        Assert.False(File.Exists(expired + "-wal"));
        Assert.True(File.Exists(recent));
        await store.WriteRawAsync([new HistoryValue(1, oldMonth.ToUnixTimeMilliseconds(), 3, TagQuality.Good)], default);
        Assert.Equal(3, (await store.QueryRawAsync([1], oldMonth.ToUnixTimeMilliseconds(), oldMonth.ToUnixTimeMilliseconds(), default)).Single().Points.Single().Value);
        Assert.Single((await store.QueryAggregate5MinAsync([1], oldHour, now.ToUnixTimeMilliseconds(), default)).Single().Points);
        Assert.Equal(expectedHours, (await store.QueryAggregateHourAsync([1], oldHour, now.ToUnixTimeMilliseconds(), default)).Single().Points.Count);
    }

    [Fact]
    public async Task RawHistoryReplayAfterCommitIsIdempotentAndStillWritesFollowingValues()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings));
        var ts = new DateTimeOffset(2026, 10, 24, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await store.WriteRawAsync(Batch(1, ts), default);
        // The process can stop after a database commit and before removing its spool batch.
        await store.WriteRawAsync([.. Batch(1, ts), .. Batch(2, ts + 1)], default);
        await store.WriteRawAsync([new HistoryValue(1, ts, 999, TagQuality.Bad)], default);
        var series = await store.QueryRawAsync([1, 2], ts, ts + 1, default);
        Assert.Equal(2, series.Sum(x => x.Points.Count));
        Assert.Equal(20, series.Single(x => x.TagId == 2).Points.Single().Value);
        // 相同质量的重放保持先写入的值。更差的质量要盖住先到的 Good，避免坏点被藏起来。
        Assert.Equal(999, series.Single(x => x.TagId == 1).Points.Single().Value);
        Assert.Equal(TagQuality.Bad, series.Single(x => x.TagId == 1).Points.Single().Quality);
    }

    [Fact]
    public async Task SpoolBackupWaitsForReplayAndCopiesOnlyTheRemainingCompleteBatches()
    {
        using var dir = new TempDir(); var spool = new HistorySpool(dir.Path);
        await spool.AppendAsync(Batch(1, 1000), default); await spool.AppendAsync(Batch(2, 2000), default);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = spool.DrainAsync(async batch =>
        {
            if (batch.First().TagId == 1) { started.SetResult(); await release.Task; }
            else throw new IOException("second batch unavailable");
        }, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var copy = spool.CopyToAsync(Path.Combine(dir.Path, "snapshot.ndjson"), default);
        try { Assert.False(copy.IsCompleted); }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<IOException>(() => drain); Assert.True(await copy);
        var lines = await File.ReadAllLinesAsync(Path.Combine(dir.Path, "snapshot.ndjson"));
        var recovered = System.Text.Json.JsonSerializer.Deserialize<HistoryValue[]>(Assert.Single(lines), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal(2, Assert.Single(recovered!).TagId);
    }


    [Fact]
    public async Task AppendRollsToNewSegmentWhenSegmentLimitReached()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 64 * 1024, segmentBytes: 256);
        for (var i = 1; i <= 20; i++) await spool.AppendAsync(Batch(i, i * 1000), default);
        var files = Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson");
        Assert.True(files.Length >= 2, $"expected rolled segments, got {files.Length}");
        Assert.Equal(files.Length, spool.SegmentCount);

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);
        Assert.Equal(Enumerable.Range(1, 20), written);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(0, spool.SegmentCount);
    }

    [Fact]
    public async Task CrossSegmentDrainPreservesAppendOrder()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 64 * 1024, segmentBytes: 180);
        for (var i = 1; i <= 8; i++) await spool.AppendAsync(Batch(i, i * 100), default);
        Assert.True(spool.SegmentCount >= 2);

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);
        Assert.Equal(Enumerable.Range(1, 8), written);
    }

    [Fact]
    public async Task CorruptLinesAndTruncatedTailDoNotBlockGoodBatches()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 64 * 1024, segmentBytes: 4 * 1024);
        await spool.AppendAsync(Batch(1, 1000), default);
        await spool.AppendAsync(Batch(2, 2000), default);
        var path = Directory.GetFiles(spool.DirectoryPath, "history-spool*.ndjson").Single();
        var good = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(path, good + "{not-json\n" + good.Split('\n', StringSplitOptions.RemoveEmptyEntries)[1] + "\n" + "{\"partial\":");

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 1, 2, 2 }, written);
        Assert.True(spool.CorruptLines >= 1);
        Assert.Equal(0, spool.PendingBytes);
        Assert.True(File.Exists(path + ".corrupt") || spool.CorruptLines >= 2);
    }

    private static readonly JsonSerializerOptions SpoolJson = new(JsonSerializerDefaults.Web);

    private static string JsonLine(HistoryValue[] batch) => JsonSerializer.Serialize(batch, SpoolJson);

    private static string SingleSegment(HistorySpool spool) =>
        Directory.GetFiles(spool.DirectoryPath, HistorySpool.SegmentPrefix + "*" + HistorySpool.SegmentSuffix).Single();

    private static long FixedClock() =>
        new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task TruncatedTailIsQuarantinedAndValidBatchesRecover()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        await spool.AppendAsync(Batch(2, 2000), default);
        var path = SingleSegment(spool);
        var partial = "[{\"tagId\":3,\"ts\":3000,\"value\":30";
        await File.AppendAllTextAsync(path, partial);
        var fileName = Path.GetFileName(path);

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 1, 2 }, written);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(1, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(fileName, record.SourceFile);
        Assert.Equal(3, record.LineNumber);
        Assert.Equal(1, record.LineCount);
        Assert.Equal(FixedClock(), record.DiscoveredAt);
        Assert.Equal(HistoryQuarantineErrorTypes.TruncatedTail, record.ErrorType);
        Assert.Equal(partial, record.RawContent);
        Assert.Equal(new[] { 3 }, record.TagIds);
        Assert.Equal(3000, record.TimeFrom);
        Assert.Equal(3000, record.TimeTo);
        Assert.Null(record.MissingSamples);
        Assert.True(record.Repairable);
        Assert.Equal(HistoryQuarantineStatus.Pending, record.RecoveryStatus);
        var dayDir = Path.Combine(spool.Quarantine.Root, "2026-12-21");
        Assert.True(File.Exists(Path.Combine(dayDir, Path.GetFileName(record.MetadataFile))));
        var payload = Assert.Single(Directory.GetFiles(dayDir, "*.corrupt"));
        Assert.Equal(partial, await File.ReadAllTextAsync(payload));
        using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dayDir, Path.GetFileName(record.MetadataFile))));
        Assert.Equal(fileName, meta.RootElement.GetProperty("sourceFile").GetString());
        Assert.Equal(3, meta.RootElement.GetProperty("lineNumber").GetInt32());
        Assert.Equal(JsonValueKind.Null, meta.RootElement.GetProperty("missingSamples").ValueKind);
        Assert.Equal(partial, meta.RootElement.GetProperty("rawContent").GetString());
    }

    [Fact]
    public async Task SingleMidFileCorruptLineIsQuarantinedAndOtherBatchesReplay()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 2000));
        var corrupt = "[{\"tagId\":4,\"ts\":4000,\"value\":40,\"qual";
        await File.WriteAllTextAsync(path, good1 + "\n" + corrupt + "\n" + good2 + "\n");
        var expectedOffset = System.Text.Encoding.UTF8.GetByteCount(good1 + "\n");

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 1, 2 }, written);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(1, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(Path.GetFileName(path), record.SourceFile);
        Assert.Equal(expectedOffset, record.SourceOffset);
        Assert.Equal(2, record.LineNumber);
        Assert.Equal(1, record.LineCount);
        Assert.Equal(HistoryQuarantineErrorTypes.InvalidJson, record.ErrorType);
        Assert.Equal(corrupt, record.RawContent);
        Assert.Equal(new[] { 4 }, record.TagIds);
        Assert.Equal(4000, record.TimeFrom);
        Assert.Equal(4000, record.TimeTo);
        Assert.True(record.Repairable);
        Assert.Null(record.MissingSamples);
        Assert.NotEqual((long?)record.LineCount, record.MissingSamples);
    }

    [Fact]
    public async Task HundredConsecutiveCorruptLinesKeepCompleteQuarantineRecord()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 9000));
        var corruptLines = Enumerable.Range(0, 100)
            .Select(i => $"[{{\"tagId\":5,\"ts\":{5000 + i},\"value\":5,\"qual")
            .ToArray();
        await File.WriteAllTextAsync(path, good1 + "\n" + string.Join("\n", corruptLines) + "\n" + good2 + "\n");

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);

        Assert.Equal(new[] { 1, 2 }, written);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(100, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(2, record.LineNumber);
        Assert.Equal(100, record.LineCount);
        Assert.Equal(100, record.RawContent.Split('\n').Length);
        Assert.Equal(string.Join("\n", corruptLines), record.RawContent);
        Assert.Equal(new[] { 5 }, record.TagIds);
        Assert.Equal(5000, record.TimeFrom);
        Assert.Equal(5099, record.TimeTo);
        Assert.Null(record.MissingSamples);
        var payload = Path.Combine(spool.Quarantine.Root, record.PayloadFile.Replace('/', Path.DirectorySeparatorChar));
        var payloadLines = (await File.ReadAllTextAsync(payload)).Split('\n');
        Assert.Equal(corruptLines, payloadLines);
        var metadata = Path.Combine(spool.Quarantine.Root, record.MetadataFile.Replace('/', Path.DirectorySeparatorChar));
        var reparsed = JsonSerializer.Deserialize<HistoryQuarantineRecord>(await File.ReadAllTextAsync(metadata), SpoolJson);
        Assert.NotNull(reparsed);
        Assert.Equal(record.Id, reparsed!.Id);
        Assert.Equal(100, reparsed.LineCount);
        Assert.Equal(100, reparsed.RawContent.Split('\n').Length);
    }

    [Fact]
    public async Task UnwritableQuarantineDirectoryPreservesRawCorruptData()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 2000));
        var corrupt = "[{\"tagId\":4,\"ts\":4000,\"broken";
        await File.WriteAllTextAsync(path, good1 + "\n" + corrupt + "\n" + good2 + "\n");
        var blocker = Path.Combine(spool.DirectoryPath, HistoryQuarantineStore.DirectoryName);
        await File.WriteAllTextAsync(blocker, "blocked");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => spool.DrainAsync(_ => Task.CompletedTask, default));

            var kept = await File.ReadAllTextAsync(path);
            Assert.Contains(corrupt, kept);
            Assert.Contains(good2, kept);
            Assert.True(spool.IsolateFailures >= 1);
            Assert.Equal(0, spool.QuarantineRecordCount);
            Assert.True(spool.PendingBytes > 0);
        }
        finally
        {
            File.Delete(blocker);
        }

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);
        Assert.Contains(2, written);
        Assert.Equal(0, spool.PendingBytes);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(corrupt, record.RawContent);
    }

    [Fact]
    public async Task UnwritableQuarantineDirectoryKeepsTruncatedTailFileUntouched()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        await spool.AppendAsync(Batch(2, 2000), default);
        var path = SingleSegment(spool);
        var original = await File.ReadAllTextAsync(path);
        var partial = "[{\"tagId\":3,\"ts\":3000";
        await File.WriteAllTextAsync(path, original + partial);
        var before = await File.ReadAllBytesAsync(path);
        var blocker = Path.Combine(spool.DirectoryPath, HistoryQuarantineStore.DirectoryName);
        await File.WriteAllTextAsync(blocker, "blocked");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => spool.DrainAsync(_ => Task.CompletedTask, default));

            Assert.Equal(before, await File.ReadAllBytesAsync(path));
            Assert.True(spool.IsolateFailures >= 1);
            Assert.Equal(0, spool.QuarantineRecordCount);
            Assert.True(spool.PendingBytes > 0);
        }
        finally
        {
            File.Delete(blocker);
        }

        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);
        Assert.Equal(new[] { 1, 2 }, written);
        Assert.Equal(0, spool.PendingBytes);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(HistoryQuarantineErrorTypes.TruncatedTail, record.ErrorType);
        Assert.Equal(partial, record.RawContent);
    }

    [Fact]
    public async Task RepeatedStartupReplayDoesNotDuplicateQuarantineRecords()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 2000));
        var corrupt = "[{\"tagId\":4,\"ts\":4000,\"value\":40,\"qual";
        var content = good1 + "\n" + corrupt + "\n" + good2 + "\n";
        await File.WriteAllTextAsync(path, content);

        await spool.DrainAsync(_ => Task.CompletedTask, default);
        var first = Assert.Single(spool.Quarantine.List());
        var filesAfterFirst = Directory.GetFiles(spool.Quarantine.Root, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();
        Assert.Equal(2, filesAfterFirst.Length);

        // 模拟“隔离记录已落盘但源分段尚未来得及改写/删除”时的重启补传。
        await File.WriteAllTextAsync(path, content);
        var restarted = new HistorySpool(dir.Path, clock: FixedClock);
        await restarted.DrainAsync(_ => Task.CompletedTask, default);

        var again = Assert.Single(restarted.Quarantine.List());
        Assert.Equal(first.Id, again.Id);
        var filesAfterSecond = Directory.GetFiles(restarted.Quarantine.Root, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();
        Assert.Equal(filesAfterFirst, filesAfterSecond);
        Assert.Equal(1, restarted.CorruptLines);
        Assert.Equal(0, restarted.PendingBytes);
    }

    [Fact]
    public async Task TrendGapShowsQuarantinedReasonAndUnknownLostSampleCount()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings));
        var lossPath = Path.Combine(dir.Path, HistoryLossLog.FileName);
        var loss = new HistoryLossLog(lossPath, null);
        var spool = new HistorySpool(dir.Path, lossLog: loss, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 9000));
        var corrupt = "[{\"tagId\":4,\"ts\":4000,\"value\":40,\"qual";
        await File.WriteAllTextAsync(path, good1 + "\n" + corrupt + "\n" + good2 + "\n");

        await spool.DrainAsync(batch => store.WriteRawAsync(batch, default), default);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Null(record.MissingSamples);

        using var query = new HistoryQueryService(store, settings, loss);
        var result = await query.QueryRawExactResultAsync([4], 0, 10_000, default);
        var gap = Assert.Single(result.Gaps!, x => x.Kind == HistoryGapKind.Quarantined && x.TagId == 4);
        Assert.Equal(4000, gap.From);
        Assert.Equal(4001, gap.To);
        Assert.Contains($"[q:{record.Id}]", gap.Detail!);
        Assert.Contains(record.SourceFile, gap.Detail!);
        Assert.Contains("第 2 行", gap.Detail!);
        Assert.Contains("invalid_json", gap.Detail!);
        Assert.Contains("丢失样本数未知", gap.Detail!);
        Assert.DoesNotContain("丢失 1 条", gap.Detail!);

        // 重启后缺口日志仍保留隔离缺口与原因。
        var reloadedLoss = new HistoryLossLog(lossPath, null);
        using var reloadedQuery = new HistoryQueryService(store, settings, reloadedLoss);
        var reloaded = await reloadedQuery.QueryRawExactResultAsync([4], 0, 10_000, default);
        Assert.Contains(reloaded.Gaps!, x => x.Kind == HistoryGapKind.Quarantined && x.TagId == 4 && x.Detail!.Contains($"[q:{record.Id}]"));
    }

    [Fact]
    public async Task RepairedQuarantineDataCanBeValidatedAndReimported()
    {
        using var dir = new TempDir();
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path });
        var store = new HistoryStore(new HistoryDbFactory(settings));
        var lossPath = Path.Combine(dir.Path, HistoryLossLog.FileName);
        var loss = new HistoryLossLog(lossPath, null);
        var spool = new HistorySpool(dir.Path, lossLog: loss, clock: FixedClock);
        await spool.AppendAsync(Batch(1, 1000), default);
        var path = SingleSegment(spool);
        var good1 = JsonLine(Batch(1, 1000));
        var good2 = JsonLine(Batch(2, 9000));
        var good3 = JsonLine(Batch(3, 9500));
        var corrupt1 = "[{\"tagId\":4,\"ts\":4000,\"value\":40,\"qual";
        var corrupt2 = "[{\"tagId\":5,\"ts\":6000,\"value\":60,\"qual";
        await File.WriteAllTextAsync(path, good1 + "\n" + corrupt1 + "\n" + good2 + "\n" + corrupt2 + "\n" + good3 + "\n");
        await spool.DrainAsync(batch => store.WriteRawAsync(batch, default), default);
        var records = spool.Quarantine.List();
        Assert.Equal(2, records.Count);
        var record1 = records.Single(x => x.RawContent == corrupt1);
        var record2 = records.Single(x => x.RawContent == corrupt2);
        var repairedAt = FixedClock() + 60_000;
        var service = new HistoryQuarantineService(spool.Quarantine, spool, loss, () => repairedAt);

        var bad = service.Validate(record1.Id, "{still broken");
        Assert.False(bad.Valid);
        Assert.NotEmpty(bad.Errors);

        var repaired = JsonLine([new HistoryValue(4, 4000, 40, TagQuality.Good)]);
        var valid = service.Validate(record1.Id, repaired);
        Assert.True(valid.Valid);
        Assert.Equal(1, valid.SampleCount);
        Assert.Equal(new[] { 4 }, valid.TagIds);
        Assert.Equal(4000, valid.TimeFrom);

        using (var query = new HistoryQueryService(store, settings, loss))
        {
            var before = await query.QueryRawExactResultAsync([4], 0, 10_000, default);
            Assert.Contains(before.Gaps!, x => x.Kind == HistoryGapKind.Quarantined && x.TagId == 4);
        }

        var reimported = await service.ReimportAsync(record1.Id, repaired, "alice", "手工修复", default);
        Assert.True(reimported.Ok);
        Assert.True(reimported.Validation.Valid);
        Assert.Equal(HistoryQuarantineStatus.Reimported, reimported.Record!.RecoveryStatus);
        Assert.Equal(repairedAt, reimported.Record.ReimportedAt);
        Assert.Equal("alice", reimported.Record.ReimportedBy);
        Assert.Equal(1, reimported.Record.ImportedSamples);
        Assert.True(spool.PendingBytes > 0);

        // 再次导入被拒绝，不会重复追加。
        var duplicate = await service.ReimportAsync(record1.Id, repaired, "alice", null, default);
        Assert.False(duplicate.Ok);

        var written = new List<HistoryValue>();
        await spool.DrainAsync(batch => { written.AddRange(batch); return store.WriteRawAsync(batch, default); }, default);
        Assert.Contains(written, x => x.TagId == 4 && x.Ts == 4000 && x.Value == 40);
        Assert.Equal(0, spool.PendingBytes);

        using (var query = new HistoryQueryService(store, settings, loss))
        {
            var after = await query.QueryRawExactResultAsync([4], 0, 10_000, default);
            Assert.DoesNotContain(after.Gaps!, x => x.Kind == HistoryGapKind.Quarantined && x.TagId == 4);
            Assert.Equal(40, Assert.Single(Assert.Single(after.Series).Points).Value);
        }
        Assert.DoesNotContain(new HistoryLossLog(lossPath, null).Snapshot(), x => x.Kind == HistoryGapKind.Quarantined && x.Detail!.Contains($"[q:{record1.Id}]"));

        // 人工直接编辑 .corrupt 文件后，不带请求内容也可校验并重新导入。
        var payload2 = Path.Combine(spool.Quarantine.Root, record2.PayloadFile.Replace('/', Path.DirectorySeparatorChar));
        var repaired2 = JsonLine([new HistoryValue(5, 6000, 60, TagQuality.Good)]);
        await File.WriteAllTextAsync(payload2, repaired2);
        var validEdited = service.Validate(record2.Id, null);
        Assert.True(validEdited.Valid);
        Assert.Equal(1, validEdited.SampleCount);
        var reimported2 = await service.ReimportAsync(record2.Id, null, "bob", "编辑隔离文件", default);
        Assert.True(reimported2.Ok);
        Assert.Equal(1, reimported2.Record!.ImportedSamples);
        Assert.Equal(HistoryQuarantineStatus.Reimported, new HistoryQuarantineStore(dir.Path).Get(record1.Id).RecoveryStatus);
    }

    [Fact]
    public async Task LegacySingleFileSpoolStillDrains()
    {
        using var dir = new TempDir();
        var spoolDir = Path.Combine(dir.Path, "_spool");
        Directory.CreateDirectory(spoolDir);
        var legacy = Path.Combine(spoolDir, HistorySpool.LegacyFileName);
        var line1 = System.Text.Json.JsonSerializer.Serialize(Batch(1, 1000), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var line2 = System.Text.Json.JsonSerializer.Serialize(Batch(2, 2000), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        await File.WriteAllTextAsync(legacy, line1 + "\n" + line2 + "\n");

        var spool = new HistorySpool(dir.Path);
        Assert.True(spool.PendingBytes > 0);
        var written = new List<int>();
        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => x.TagId)); return Task.CompletedTask; }, default);
        Assert.Equal(new[] { 1, 2 }, written);
        Assert.False(File.Exists(legacy));
        Assert.Equal(0, spool.PendingBytes);
    }

    [Fact]
    public async Task DropOldestOnFullCanMakeRoomWhenEnabled()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 600, segmentBytes: 200, dropOldestOnFull: true);
        for (var i = 1; i <= 30; i++)
        {
            try { await spool.AppendAsync(Batch(i, i * 1000), default); }
            catch (IOException) { break; }
        }
        Assert.True(spool.SpilledBatches >= 1);
        // 开启丢旧后，应仍能继续写入而不是永久拒收（除非单批大于上限）。
        await spool.AppendAsync(Batch(999, 999000), default);
        Assert.True(spool.DroppedBatches >= 1);
    }

    [Fact]
    public async Task FreeSpaceBetweenMinAndWarnStillSpills()
    {
        // 剩 4.9GB：低于告警阈值 5GB，但远高于 512MB 拒收门槛，必须照常落盘。
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, minFreeMb: 512, freeBytesProbe: () => (long)(4.9 * 1024 * 1024 * 1024));
        await spool.AppendAsync(Batch(1, 1000), default);
        Assert.Equal(1, spool.SpilledBatches);
        Assert.Equal(0, spool.DroppedBatches);
    }

    [Fact]
    public async Task FreeSpaceBelowMinRejects()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, minFreeMb: 512, freeBytesProbe: () => 100L * 1024 * 1024);
        await Assert.ThrowsAsync<IOException>(() => spool.AppendAsync(Batch(1, 1000), default));
        Assert.Equal(1, spool.DroppedBatches);
        Assert.Equal(0, spool.SpilledBatches);
    }

    [Fact]
    public async Task MinFreeZeroDisablesDiskCheck()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, minFreeMb: 0, freeBytesProbe: () => 1L);
        await spool.AppendAsync(Batch(1, 1000), default);
        Assert.Equal(1, spool.SpilledBatches);
    }

    [Fact]
    public void DefaultSettingsSeparateWarnAndRejectThresholds()
    {
        var s = new ScadaSettings();
        Assert.Equal(5, s.DiskFreeWarnGb);
        Assert.Equal(512, s.HistorySpoolMinFreeMb);
        Assert.True(s.HistorySpoolMinFreeMb < s.DiskFreeWarnGb * 1024);
        Assert.Equal(6, s.HistoryRetentionMonths);
    }

    [Fact]
    public void ShippedAndSmallSiteConfigsUseSixMonthRawRetention()
    {
        var root = RepoRoot();
        // ASP.NET Core 的 JSON 配置提供程序允许 // 注释与尾随逗号（appsettings.json 用注释说明 TLS 的两种接法），
        // 读同一份文件必须用同样的解析选项，否则配置里新增一行说明就会让这个用例挂掉。
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var shipped = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", "Scada.Server", "appsettings.json")), options);
        Assert.Equal(6, shipped.RootElement.GetProperty("Scada").GetProperty("HistoryRetentionMonths").GetInt32());

        using var example = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs", "examples", "appsettings.History.Small.json")), options);
        var scada = example.RootElement.GetProperty("Scada");
        Assert.Equal(6, scada.GetProperty("HistoryRetentionMonths").GetInt32());
        Assert.Equal(80, scada.GetProperty("HistorySizeWarnGb").GetDouble());
        Assert.Equal(64L * 1024 * 1024, scada.GetProperty("HistorySpoolMaxBytes").GetInt64());
        Assert.Equal(8L * 1024 * 1024, scada.GetProperty("HistorySpoolSegmentBytes").GetInt64());
        Assert.Equal(32L * 1024 * 1024, scada.GetProperty("HistorySpoolWarnBytes").GetInt64());
        Assert.False(scada.GetProperty("HistorySpoolDropOldestOnFull").GetBoolean());
        Assert.Equal(512, scada.GetProperty("HistorySpoolMinFreeMb").GetInt64());
        Assert.Equal(2, scada.GetProperty("HistoryQueryMaxConcurrent").GetInt32());
        Assert.Equal(30, scada.GetProperty("HistoryQueryTimeoutSeconds").GetInt32());
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        // 可移植 PDB 会把源码路径映射成 /_/...，CallerFilePath 在 CI/覆盖率采集下指不到仓库；
        // 依次退回测试程序集目录与当前目录，保证同一用例在本地和 CI 都能找到 Scada.sln。
        foreach (var start in new[] { Path.GetDirectoryName(source), AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    private static async Task Until(Func<bool> condition, Func<string>? describe = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (!condition()) await Task.Delay(25, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"条件未在时限内满足：{describe?.Invoke() ?? "无诊断信息"}");
        }
    }

    private sealed class Snapshot(params Tag[] tags) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => Array.Empty<Device>();
        public IReadOnlyList<Tag> Tags => tags;
        public IReadOnlyList<AlarmRule> AlarmRules => Array.Empty<AlarmRule>();
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag)
        {
            var found = tags.FirstOrDefault(x => x.Id == tagId); tag = found!; return found is not null;
        }
        public bool TryGetDevice(int deviceId, out Device device) { device = null!; return false; }
    }

    private sealed class ObservedBus : IRealtimeBus, IDisposable
    {
        private readonly RealtimeBus _bus = new();
        public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Backlog => _bus.Backlog; public long DroppedTotal => _bus.DroppedTotal;
        public void Publish(TagValue value) => _bus.Publish(value);
        public System.Threading.Channels.ChannelReader<TagValue> Subscribe() { var reader = _bus.Subscribe(); Subscribed.TrySetResult(); return reader; }
        public void Dispose() => _bus.Dispose();
    }

    private sealed class FlakyStore : IHistoryStore, IHistoryStreamReader
    {
        public Func<CancellationToken, IAsyncEnumerable<HistoryValue>>? ReadValues { get; init; }
        public IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken)
            => ReadValues!(cancellationToken);
        private volatile bool _fail;
        private int _attempts;
        public bool Fail { get => _fail; set => _fail = value; }
        public int Attempts => Volatile.Read(ref _attempts);
        public System.Collections.Concurrent.ConcurrentQueue<HistoryValue> Written { get; } = new();
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            if (Fail) return Task.FromException(new IOException("history db unavailable"));
            foreach (var value in values) Written.Enqueue(value); return Task.CompletedTask;
        }
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
