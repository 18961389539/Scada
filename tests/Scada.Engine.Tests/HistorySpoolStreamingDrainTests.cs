using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.History;

namespace Scada.Engine.Tests;

public sealed class HistorySpoolStreamingDrainTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static HistoryValue[] Batch(int firstTagId, int count, long tsBase) =>
        Enumerable.Range(0, count)
            .Select(i => new HistoryValue(firstTagId + i, tsBase + i, i, TagQuality.Good))
            .ToArray();

    [Fact]
    public async Task CancelledStreamingDrainResumesFromCheckpointWithoutDuplicatesOrLoss()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 64L * 1024 * 1024, segmentBytes: 8 * 1024);
        var expected = new List<long>();
        for (var i = 0; i < 120; i++)
        {
            var batch = Batch(i * 10, 3, 1_000_000 + i * 100);
            await spool.AppendAsync(batch, default);
            expected.AddRange(batch.Select(x => x.Ts));
        }
        Assert.True(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson").Length > 1, "测试需要跨多个分段");

        using var cts = new CancellationTokenSource();
        var firstRun = new List<long>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => spool.DrainAsync(batch =>
        {
            firstRun.AddRange(batch.Select(x => x.Ts));
            if (firstRun.Count >= 75) cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token));

        Assert.Equal(75, firstRun.Count);
        Assert.True(spool.PendingBytes > 0);
        Assert.NotEmpty(Directory.GetFiles(spool.DirectoryPath, "*.checkpoint.json"));

        // 模拟进程重启：新实例读取磁盘断点继续，已确认批次不重复、不丢失。
        var restarted = new HistorySpool(dir.Path, maxBytes: 64L * 1024 * 1024, segmentBytes: 8 * 1024);
        var secondRun = new List<long>();
        await restarted.DrainAsync(batch =>
        {
            secondRun.AddRange(batch.Select(x => x.Ts));
            return Task.CompletedTask;
        }, default);

        Assert.Equal(expected, firstRun.Concat(secondRun).ToArray());
        Assert.Equal(0, restarted.PendingBytes);
        Assert.Equal(0, restarted.SegmentCount);
        Assert.Empty(Directory.GetFiles(restarted.DirectoryPath, "*.checkpoint*"));
    }

    [Fact]
    public async Task RealtimeAppendKeepsRunningWhileDrainIsInFlightAndNewSegmentsAreReplayed()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 64L * 1024 * 1024, segmentBytes: 8 * 1024);
        for (var i = 0; i < 40; i++)
            await spool.AppendAsync(Batch(i * 2, 2, 2_000_000 + i * 10), default);

        var firstBatchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<int>();
        var sync = new object();

        var drainTask = spool.DrainAsync(async batch =>
        {
            lock (sync) written.AddRange(batch.Select(x => x.TagId));
            if (!firstBatchStarted.Task.IsCompleted)
            {
                firstBatchStarted.SetResult();
                await releaseFirstBatch.Task;
            }
        }, default);

        await firstBatchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 10; i++)
        {
            // 补传被写入回调阻塞期间，实时采集写入必须仍能很快落盘，不能被补传锁住。
            await spool.AppendAsync(Batch(1000 + i * 2, 2, 3_000_000 + i * 10), default)
                .WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.False(drainTask.IsCompleted);

        releaseFirstBatch.SetResult();
        await drainTask.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(100, written.Count);
        Assert.Equal(100, written.Distinct().Count());
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(0, spool.SegmentCount);
    }

    [Fact]
    public async Task OversizedLineIsQuarantinedWithBoundedPreviewAndDoesNotBlockGoodBatches()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBatchBytes: 4096);
        await spool.AppendAsync(Batch(1, 1, 1000), default);
        var segment = Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson").Single();
        await File.AppendAllTextAsync(segment, new string('x', 200_000) + "\n");
        await spool.AppendAsync(Batch(3, 1, 3000), default);

        var written = new List<int>();
        await spool.DrainAsync(batch =>
        {
            written.AddRange(batch.Select(x => x.TagId));
            return Task.CompletedTask;
        }, default);

        Assert.Equal(new[] { 1, 3 }, written);
        Assert.Equal(1, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(HistoryQuarantineErrorTypes.LineTooLarge, record.ErrorType);
        Assert.Equal(2, record.LineNumber);
        Assert.True(record.RawContent.Length <= HistorySpoolReader.TooLargePreviewBytes);
        Assert.Contains("200000", record.ErrorDetail);
        Assert.Equal(0, spool.PendingBytes);
    }

    [Fact]
    public async Task OversizedTruncatedTailIsQuarantinedWithBoundedPreview()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBatchBytes: 4096);
        await spool.AppendAsync(Batch(1, 1, 1000), default);
        var segment = Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson").Single();
        await File.AppendAllTextAsync(segment, new string('y', 200_000));

        var written = new List<int>();
        await spool.DrainAsync(batch =>
        {
            written.AddRange(batch.Select(x => x.TagId));
            return Task.CompletedTask;
        }, default);

        Assert.Equal(new[] { 1 }, written);
        Assert.Equal(1, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(HistoryQuarantineErrorTypes.TruncatedTail, record.ErrorType);
        Assert.True(record.RawContent.Length <= HistorySpoolReader.TooLargePreviewBytes);
        Assert.Contains("超过单批上限", record.ErrorDetail);
        Assert.Equal(0, spool.PendingBytes);
        Assert.False(File.Exists(segment));
    }

    [Fact]
    public async Task CorruptSegmentDoesNotBlockRecoverableFollowingSegments()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBatchBytes: 64 * 1024);
        Directory.CreateDirectory(spool.DirectoryPath);

        await File.WriteAllTextAsync(Path.Combine(spool.DirectoryPath, "history-spool-000001.ndjson"),
            "{not-json\n{\"still\":\"broken\"\n");
        await File.WriteAllTextAsync(Path.Combine(spool.DirectoryPath, "history-spool-000002.ndjson"),
            JsonSerializer.Serialize(Batch(10, 2, 10_000), WebJson) + "\n");
        await File.WriteAllTextAsync(Path.Combine(spool.DirectoryPath, "history-spool-000003.ndjson"),
            JsonSerializer.Serialize(Batch(20, 3, 20_000), WebJson) + "\n");

        var written = new List<int>();
        await spool.DrainAsync(batch =>
        {
            written.AddRange(batch.Select(x => x.TagId));
            return Task.CompletedTask;
        }, default);

        Assert.Equal(new[] { 10, 11, 20, 21, 22 }, written);
        Assert.Equal(2, spool.CorruptLines);
        var record = Assert.Single(spool.Quarantine.List());
        Assert.Equal(HistoryQuarantineErrorTypes.InvalidJson, record.ErrorType);
        Assert.Equal(2, record.LineCount);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Empty(Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson"));
    }

    [Fact]
    public async Task StaleCheckpointForReplacedSegmentIsInvalidatedAndFileIsReplayedFromStart()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path);
        for (var i = 1; i <= 3; i++)
            await spool.AppendAsync(Batch(1, 1, i * 1000), default);
        var segment = Directory.GetFiles(spool.DirectoryPath, "history-spool-*.ndjson").Single();

        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => spool.DrainAsync(_ =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token));
        Assert.True(File.Exists(HistorySpoolCheckpoint.PathFor(segment)));

        await File.WriteAllTextAsync(segment,
            JsonSerializer.Serialize(Batch(100, 1, 100_000), WebJson) + "\n" +
            JsonSerializer.Serialize(Batch(101, 1, 101_000), WebJson) + "\n");

        var restarted = new HistorySpool(dir.Path);
        var written = new List<int>();
        await restarted.DrainAsync(batch =>
        {
            written.AddRange(batch.Select(x => x.TagId));
            return Task.CompletedTask;
        }, default);

        Assert.Equal(new[] { 100, 101 }, written);
        Assert.Equal(0, restarted.PendingBytes);
    }

    [Fact]
    public async Task StreamingDrainOfLargeBacklogKeepsPrivateMemoryBoundedAndCountsExact()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path, maxBytes: 2L * 1024 * 1024 * 1024, segmentBytes: 32L * 1024 * 1024);
        Directory.CreateDirectory(spool.DirectoryPath);

        // 每个分段 32MB、共 4 段 = 128MB 积压；单行约 0.5MB（4000 条样本），用于验证内存不随文件总容量线性增长。
        const int samplesPerLine = 4000;
        const long segmentBytes = 32L * 1024 * 1024;
        const int segmentCount = 4;
        var sampleLine = JsonSerializer.Serialize(
            Enumerable.Range(0, samplesPerLine)
                .Select(i => new HistoryValue(1, 1_000_000 + i, i, TagQuality.Good, "streaming-memory-test"))
                .ToArray(), WebJson);
        var lineBytes = Encoding.UTF8.GetBytes(sampleLine + "\n");
        long totalSamples = 0;
        for (var s = 1; s <= segmentCount; s++)
        {
            var lines = (int)Math.Ceiling((double)segmentBytes / lineBytes.Length);
            totalSamples += (long)lines * samplesPerLine;
            await using var stream = new FileStream(
                Path.Combine(spool.DirectoryPath, $"history-spool-{s:D6}.ndjson"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous);
            for (var i = 0; i < lines; i++)
                await stream.WriteAsync(lineBytes);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var process = Process.GetCurrentProcess();
        var baselinePrivate = process.PrivateMemorySize64;
        var baselineManaged = GC.GetTotalMemory(true);
        long peakPrivate = baselinePrivate;
        using var samplerCts = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!samplerCts.IsCancellationRequested)
            {
                var current = process.PrivateMemorySize64;
                if (current > peakPrivate) peakPrivate = current;
                try { await Task.Delay(5, samplerCts.Token); }
                catch (OperationCanceledException) { break; }
            }
        });

        long counted = 0;
        await spool.DrainAsync(batch =>
        {
            Interlocked.Add(ref counted, batch.Count);
            return Task.CompletedTask;
        }, default);

        samplerCts.Cancel();
        await sampler;
        var peakDelta = peakPrivate - baselinePrivate;
        var retainedManaged = GC.GetTotalMemory(true) - baselineManaged;

        Assert.Equal(totalSamples, counted);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(0, spool.SegmentCount);
        Assert.True(peakDelta < 256L * 1024 * 1024,
            $"补传 128MB 积压时进程私有内存峰值增量 {peakDelta / (1024.0 * 1024.0):F1} MB，超过 256MB 门槛");
        Assert.True(retainedManaged < 64L * 1024 * 1024,
            $"补传结束后托管堆净增 {retainedManaged / (1024.0 * 1024.0):F1} MB，疑似存在随文件容量保留的引用");
    }
}