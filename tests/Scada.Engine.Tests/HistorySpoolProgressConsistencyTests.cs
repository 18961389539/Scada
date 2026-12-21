using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

// 评审项 12：历史补传中断后的进度一致性。
// 覆盖稳定段编号/批次编号、逐批持久化断点、数据库批次幂等账本、删除失败告警并继续、
// 以及定期对账内存计数与磁盘实际积压。
public sealed class HistorySpoolProgressConsistencyTests
{
    private const int TagId = 7;
    private const long BaseTs = 1_800_000_000_000L;

    [Fact]
    public async Task BatchLedgerReplayIsIdempotentAndProtectsLegalSameTimestampBatch()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var ts = BaseTs;

        // 两个不同批次在同一测点同一时间都有合法采样：第二个批次仍必须被应用（更差质量覆盖先到点）。
        await store.WriteRawBatchAsync("batch-a", [new HistoryValue(1, ts, 10, TagQuality.Good)], default);
        await store.WriteRawBatchAsync("batch-b", [new HistoryValue(1, ts, 11, TagQuality.CommFailure)], default);
        // 重放已应用批次应直接跳过，不产生第二次有效写入。
        await store.WriteRawBatchAsync("batch-a", [new HistoryValue(1, ts, 10, TagQuality.Good)], default);

        var point = (await store.QueryRawAsync([1], ts, ts, default)).Single().Points.Single();
        Assert.Equal(11d, point.Value);
        Assert.Equal(TagQuality.CommFailure, point.Quality);
        Assert.Equal(1, store.SkippedAppliedBatches);
    }

    [Fact]
    public async Task LegacyRawArrayDuplicateLinesUseStableDerivedBatchIdAndReplayOnlyOnce()
    {
        using var dir = new TempDir();
        var spoolDir = Path.Combine(dir.Path, "_spool");
        Directory.CreateDirectory(spoolDir);
        var line = JsonSerializer.Serialize(new[]
        {
            new HistoryValue(TagId, BaseTs, 1, TagQuality.Good),
            new HistoryValue(TagId, BaseTs + 1000, 2, TagQuality.Good)
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var path = Path.Combine(spoolDir, "history-spool-000001.ndjson");
        await File.WriteAllTextAsync(path, line + "\n" + line + "\n");

        var store = NewStore(dir);
        var spool = new HistorySpool(dir.Path);
        await DrainToStoreAsync(spool, store);

        var points = (await store.QueryRawAsync([TagId], BaseTs, BaseTs + 1000, default)).Single().Points;
        Assert.Equal(2, points.Count);
        Assert.Equal(1, store.SkippedAppliedBatches);
        Assert.Equal(0, spool.PendingSamples);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(HistorySpool.PhaseBeforeDbWrite, 0, true)]
    [InlineData(HistorySpool.PhaseAfterDbWrite, 1, true)]
    [InlineData(HistorySpool.PhaseBeforeProgressCommit, 1, true)]
    [InlineData(HistorySpool.PhaseBeforeFileDelete, 0, false)]
    public async Task InterruptMatrixRecoversWithoutLossOrUnexpectedDuplicates(
        string phase, int expectedSkippedReplays, bool interruptedBeforeDelete)
    {
        using var dir = new TempDir();
        const int batchCount = 4;
        const int perBatch = 3;
        var store = NewStore(dir);
        var firstSpool = new HistorySpool(dir.Path);
        for (var b = 0; b < batchCount; b++)
            await firstSpool.AppendAsync(Batch(b * perBatch, perBatch), default);

        var segment = Assert.Single(Directory.GetFiles(firstSpool.DirectoryPath, "history-spool-*.ndjson"));
        firstSpool.PhaseHook = p => { if (p == phase) throw new HistorySpool.HistorySpoolCrashException(p); };
        await Assert.ThrowsAsync<HistorySpool.HistorySpoolCrashException>(() => DrainToStoreAsync(firstSpool, store));

        if (interruptedBeforeDelete) Assert.True(File.Exists(segment), "删除前中断时原始分段文件必须仍然存在且可恢复");
        else Assert.True(File.Exists(segment));

        // 模拟进程重启：重建暂存与数据库访问对象，仅依赖磁盘上的分段、断点和数据库账本恢复。
        var restartedSpool = new HistorySpool(dir.Path);
        var restartedStore = NewStore(dir);
        await DrainToStoreAsync(restartedSpool, restartedStore);

        Assert.Equal(expectedSkippedReplays, restartedStore.SkippedAppliedBatches);
        Assert.Equal(0, restartedSpool.PendingSamples);
        Assert.Equal(0, restartedSpool.PendingBytes);
        Assert.Equal(0, restartedSpool.SegmentCount);
        Assert.Empty(Directory.GetFiles(restartedSpool.DirectoryPath, "history-spool-*.ndjson"));
        var points = (await restartedStore.QueryRawAsync([TagId], BaseTs, BaseTs + (batchCount * perBatch - 1) * 1000L, default))
            .Single().Points;
        Assert.Equal(batchCount * perBatch, points.Count);
        Assert.Equal(Enumerable.Range(1, batchCount * perBatch).Select(x => (double)x), points.Select(p => p.Value));
    }

    [Fact]
    public async Task DeleteFailureLogsVisibleWarningContinuesOtherSegmentsAndRetriesLater()
    {
        using var dir = new TempDir();
        var logger = new CaptureLogger<HistorySpool>();
        var store = NewStore(dir);
        var spool = new HistorySpool(dir.Path, maxBytes: 64 * 1024, segmentBytes: 600, logger: logger);
        for (var b = 0; b < 3; b++)
            await spool.AppendAsync(Batch(b * 4, 4), default);
        var segments = Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson").OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.True(segments.Length >= 2, $"需要多个分段验证继续处理，实际 {segments.Length}");
        var locked = segments[0];

        spool.DeleteFaultInjector = p => string.Equals(p, locked, StringComparison.OrdinalIgnoreCase)
            ? new IOException("segment is locked by another reader")
            : null;
        // 删除失败不应中断补传，也不应无限重试同一分段；其他分段照常删除。
        await DrainToStoreAsync(spool, store);
        Assert.Equal(1, spool.DeleteFailures);
        Assert.Contains("locked", spool.LastDeleteError);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("删除失败"));
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(segments[^1]));
        Assert.Equal(12, (await store.QueryRawAsync([TagId], BaseTs, BaseTs + 11_000, default)).Single().Points.Count);

        // 文件锁释放后的下一周期只重试删除，不重放已提交批次。
        spool.DeleteFaultInjector = null;
        await DrainToStoreAsync(spool, store);
        Assert.False(File.Exists(locked));
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(0, spool.SegmentCount);
        Assert.Equal(0, spool.PendingSamples);
        Assert.Equal(0, store.SkippedAppliedBatches);
    }

    [Fact]
    public async Task CorruptMainCheckpointFallsBackToLastReliableBackupAndResumesIdempotently()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var firstSpool = new HistorySpool(dir.Path);
        for (var b = 0; b < 3; b++)
            await firstSpool.AppendAsync(Batch(b * 2, 2), default);
        var segment = Assert.Single(Directory.GetFiles(firstSpool.DirectoryPath, "history-spool-*.ndjson"));
        var checkpoint = HistorySpoolCheckpoint.PathFor(segment);
        var backup = HistorySpoolCheckpoint.BackupPathFor(segment);

        // 让删除失败以保留已完成分段和断点/备份文件。
        firstSpool.DeleteFaultInjector = _ => new IOException("delete blocked");
        await DrainToStoreAsync(firstSpool, store);
        Assert.True(File.Exists(checkpoint));
        Assert.True(File.Exists(backup), "原子替换应保留上一版可靠断点备份");

        // 主断点文件被损坏后，重启应自动回退到 .bak（最近可靠进度），重放最后一批由批次账本去重。
        await File.WriteAllTextAsync(checkpoint, "{corrupt-progress");

        var restartedSpool = new HistorySpool(dir.Path);
        var restartedStore = NewStore(dir);
        await DrainToStoreAsync(restartedSpool, restartedStore);

        Assert.Equal(1, restartedStore.SkippedAppliedBatches);
        Assert.Equal(6, (await restartedStore.QueryRawAsync([TagId], BaseTs, BaseTs + 5000, default)).Single().Points.Count);
        Assert.Equal(0, restartedSpool.PendingSamples);
        Assert.Equal(0, restartedSpool.PendingBytes);
        Assert.False(File.Exists(segment));
    }

    [Fact]
    public async Task ReconcilePendingCountsDetectsDriftAgainstDiskAndLogsWarning()
    {
        using var dir = new TempDir();
        var logger = new CaptureLogger<HistorySpool>();
        var spool = new HistorySpool(dir.Path, logger: logger);
        await spool.AppendAsync(Batch(0, 3), default);
        Assert.Equal(3, spool.PendingSamples);

        var field = typeof(HistorySpool).GetField("_pendingSamples", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(spool, 99L);
        var corrected = spool.ReconcilePendingCounts();
        Assert.True(corrected.Corrected);
        Assert.Equal(99, corrected.MemorySamplesBefore);
        Assert.Equal(3, corrected.DiskSamples);
        Assert.Equal(1, corrected.DiskSegments);
        Assert.Equal(3, spool.PendingSamples);
        Assert.Equal(1, spool.PendingReconcileCorrections);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("不一致"));

        // 外部删除分段后，内存计数应被对账拉回磁盘实际值。
        foreach (var file in Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"))
            File.Delete(file);
        var cleared = spool.ReconcilePendingCounts();
        Assert.True(cleared.Corrected);
        Assert.Equal(3, cleared.MemorySamplesBefore);
        Assert.Equal(0, cleared.DiskSamples);
        Assert.Equal(0, spool.PendingSamples);
        Assert.Equal(2, spool.PendingReconcileCorrections);
    }

    [Fact]
    public async Task StableSegmentNamesAreNeverReusedAfterDeletionAndRestart()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path);
        await spool.AppendAsync(Batch(0, 1), default);
        var first = Assert.Single(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
        var firstId = Path.GetFileName(first);
        await DrainToStoreAsync(spool, NewStore(dir));

        var restarted = new HistorySpool(dir.Path);
        await restarted.AppendAsync(Batch(1, 1), default);
        var second = Assert.Single(Directory.GetFiles(restarted.DirectoryPath, "history-spool-*.ndjson"));
        Assert.NotEqual(firstId, Path.GetFileName(second));
        Assert.Matches(@"^history-spool-\d{6}-[0-9a-f]{8}\.ndjson$", Path.GetFileName(second));
    }

    [Fact]
    public async Task RandomizedHundredInterruptionsLoseNoValidDataAndCreateNoUnexpectedDuplicates()
    {
        var rng = new Random(20261221);
        const int rounds = 100;
        for (var round = 0; round < rounds; round++)
        {
            using var dir = new TempDir();
            var store = NewStore(dir);
            var spool = new HistorySpool(dir.Path);
            var batchCount = rng.Next(1, 7);
            var perBatch = rng.Next(1, 4);
            var total = batchCount * perBatch;
            for (var b = 0; b < batchCount; b++)
                await spool.AppendAsync(Batch(b * perBatch, perBatch), default);

            // 六种中断/故障位置随机选择：写库前、提交后、进度写入时、文件删除前、删除失败、进度文件损坏。
            var scenario = rng.Next(6);
            int expectedSkipped;
            if (scenario == 4)
            {
                // 文件删除失败：不抛异常，告警后继续；下一周期重试删除成功，期间不重放已提交数据。
                spool.DeleteFaultInjector = _ => new IOException("random injected delete failure");
                await DrainToStoreAsync(spool, store);
                Assert.Equal(1, spool.DeleteFailures);
                spool.DeleteFaultInjector = null;
                await DrainToStoreAsync(spool, store);
                expectedSkipped = 0;
            }
            else if (scenario == 5)
            {
                // 进度文件损坏：强制保留断点/备份后再破坏主断点，重启回退 .bak。
                spool.DeleteFaultInjector = _ => new IOException("hold segment for checkpoint corruption");
                await DrainToStoreAsync(spool, store);
                var held = Assert.Single(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
                await File.WriteAllTextAsync(HistorySpoolCheckpoint.PathFor(held), "{broken");
                spool.DeleteFaultInjector = null;
                var restarted = new HistorySpool(dir.Path);
                var restartedStore = NewStore(dir);
                await DrainToStoreAsync(restarted, restartedStore);
                store = restartedStore;
                spool = restarted;
                expectedSkipped = 1;
            }
            else
            {
                var phase = scenario switch
                {
                    0 => HistorySpool.PhaseBeforeDbWrite,
                    1 => HistorySpool.PhaseAfterDbWrite,
                    2 => HistorySpool.PhaseBeforeProgressCommit,
                    _ => HistorySpool.PhaseBeforeFileDelete
                };
                var occurrence = phase == HistorySpool.PhaseBeforeFileDelete ? 1 : rng.Next(1, batchCount + 1);
                var seen = 0;
                spool.PhaseHook = p =>
                {
                    if (p != phase) return;
                    seen++;
                    if (seen == occurrence) throw new HistorySpool.HistorySpoolCrashException(p);
                };
                await Assert.ThrowsAsync<HistorySpool.HistorySpoolCrashException>(() => DrainToStoreAsync(spool, store));
                var restarted = new HistorySpool(dir.Path);
                var restartedStore = NewStore(dir);
                await DrainToStoreAsync(restarted, restartedStore);
                store = restartedStore;
                spool = restarted;
                expectedSkipped = scenario is 1 or 2 ? 1 : 0;
            }

            Assert.True(expectedSkipped == store.SkippedAppliedBatches,
                $"round={round} scenario={scenario} batches={batchCount} perBatch={perBatch} expectedSkipped={expectedSkipped} actualSkipped={store.SkippedAppliedBatches}");
            Assert.Equal(0, spool.PendingSamples);
            Assert.Equal(0, spool.PendingBytes);
            Assert.Equal(0, spool.SegmentCount);
            Assert.Empty(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
            var series = Assert.Single(await store.QueryRawAsync([TagId], BaseTs, BaseTs + (total - 1) * 1000L, default));
            Assert.Equal(total, series.Points.Count);
            Assert.Equal(Enumerable.Range(1, total).Select(x => (double)x), series.Points.Select(p => p.Value));
        }
    }

    private static HistoryValue[] Batch(int startIndex, int count) =>
        Enumerable.Range(0, count)
            .Select(i => new HistoryValue(TagId, BaseTs + (startIndex + i) * 1000L, startIndex + i + 1, TagQuality.Good))
            .ToArray();

    private static HistoryStore NewStore(TempDir dir) =>
        new(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = dir.Path })));

    private static async Task DrainToStoreAsync(HistorySpool spool, IHistoryStore store, CancellationToken cancellationToken = default)
    {
        await spool.DrainBatchesAsync(async batch =>
        {
            spool.PhaseHook?.Invoke(HistorySpool.PhaseBeforeDbWrite);
            if (store is IHistoryBatchWriter writer)
                await writer.WriteRawBatchAsync(batch.BatchId, batch.Values, cancellationToken);
            else
                await store.WriteRawAsync(batch.Values, cancellationToken);
            spool.PhaseHook?.Invoke(HistorySpool.PhaseAfterDbWrite);
        }, cancellationToken);
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}