using Microsoft.Data.Sqlite;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Gateway.Tests;

[Collection("gateway-recovery-serial")]
public sealed class GatewaySpoolHealthTests
{
    private const string Revision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static TagValue Point(int id = 1, double value = 12.5) => new(id, value, TagQuality.Good, ScadaTime.NowMs(), 1234567);
    private static GatewaySpoolStatus Status(long batches, long bytes, long? oldest = null) => new(Guid.NewGuid(), batches, bytes, oldest, 0, 10);
    private static GatewayFlowSummary Flow(long added, long acked, long seconds = 900) => new(seconds, added, acked, 1, 1, null);
    private static GatewayStorageReport Evaluate(GatewaySpoolStatus status, long maxBytes, GatewayFlowSummary flow, GatewayDiskSpace disk,
        IReadOnlyList<GatewayPauseInterval>? pauses = null, GatewayCommandJournalStatus? commands = null, GatewayCapacityThresholds? limits = null, long now = 1_000_000_000)
        => GatewaySpoolHealthEvaluator.Evaluate(status, maxBytes, flow, commands ?? new(0, 0, 100_000), pauses ?? [], disk, limits ?? new(0.8, 100, 600), now);

    [Fact]
    public void EstimatesRemainingOfflineFromQueueOrDiskLimit()
    {
        var now = 1_000_000_000L;
        var queueLimited = Evaluate(Status(10, 100, now - 5000), 1000, Flow(900, 0), new(200_000_000_000, 300_000_000_000), now: now);
        Assert.Equal(900, queueLimited.EstimatedOfflineSeconds);
        Assert.Equal(GatewaySpoolHealthEvaluator.LimitQueue, queueLimited.LimitSource);
        Assert.Equal(1.0, queueLimited.NetBytesPerSecond, 3);
        Assert.Equal(GatewayCapacityLevels.Normal, queueLimited.Level);
        Assert.Equal(5000, queueLimited.OldestPendingAgeMs);
        Assert.Equal(now, queueLimited.UpdatedTs);

        var diskLimited = Evaluate(Status(10, 100), 1000, Flow(900, 0), new(600, 10_000), now: now);
        Assert.Equal(500, diskLimited.EstimatedOfflineSeconds);
        Assert.Equal(GatewaySpoolHealthEvaluator.LimitDisk, diskLimited.LimitSource);
        Assert.Equal(GatewayCapacityLevels.Warning, diskLimited.Level);
        Assert.Contains("offline_duration_low", diskLimited.Reasons);

        var draining = Evaluate(Status(10, 100), 1000, Flow(100, 500), new(200_000_000_000, 300_000_000_000), now: now);
        Assert.Null(draining.EstimatedOfflineSeconds);
        Assert.Null(draining.LimitSource);
        Assert.True(draining.NetBytesPerSecond < 0);
    }

    [Fact]
    public void WarnsOnQueueRatioAndFlagsFullWithActivePause()
    {
        var now = 1_000_000_000L;
        var warning = Evaluate(Status(800, 800), 1000, Flow(0, 0), GatewayDiskSpace.Unknown, now: now);
        Assert.Equal(GatewayCapacityLevels.Warning, warning.Level);
        Assert.Contains("queue_threshold", warning.Reasons);

        var full = Evaluate(Status(100, 1000), 1000, Flow(0, 0), GatewayDiskSpace.Unknown, now: now);
        Assert.Equal(GatewayCapacityLevels.Full, full.Level);
        Assert.Contains("spool_full", full.Reasons);

        var active = new GatewayPauseInterval(1, now - 5000, null, "queue_full", 1000, 10);
        var closed = new GatewayPauseInterval(0, now - 20_000, now - 12_000, "queue_full", 900, 9);
        var paused = Evaluate(Status(100, 900), 1000, Flow(0, 0), GatewayDiskSpace.Unknown, [active, closed],
            new GatewayCommandJournalStatus(3, 2, 100), new(0.8, 0, 600), now);
        Assert.Equal(GatewayCapacityLevels.Full, paused.Level);
        Assert.Contains("storage_pause_active", paused.Reasons);
        Assert.Equal(active, paused.ActivePause);
        Assert.Equal(2, paused.PauseCount);
        Assert.Equal(13_000, paused.PausedTotalMs);
        Assert.Equal(2, paused.RecentPauses.Count);
        Assert.Equal(3, paused.CommandJournal.Total);
        Assert.Equal(2, paused.CommandJournal.Unreported);
    }

    [Fact]
    public async Task FullSpoolRecordsPauseIntervalUntilFirstSuccessfulSampleAndPersistsAcrossReopen()
    {
        using var temp = new StoreDirectory(); var store = temp.Open(1024); var ids = new List<long>();
        for (var i = 0; i < 20; i++)
        {
            try { ids.Add(await store.AppendAsync(1, Revision, new[] { Point(value: i) })); }
            catch (GatewaySpoolFullException) { break; }
        }
        Assert.NotEmpty(ids); var beforePause = await store.StatusAsync();
        await Assert.ThrowsAsync<GatewaySpoolFullException>(() => store.AppendAsync(1, Revision, new[] { Point() }));
        await Assert.ThrowsAsync<GatewaySpoolFullException>(() => store.AppendAsync(1, Revision, new[] { Point() }));

        var active = Assert.Single(await store.ListPauseIntervalsAsync());
        Assert.Null(active.ResumedFirstSampleTs); Assert.Equal("queue_full", active.Reason);
        Assert.Equal(beforePause.PendingBytes, active.PendingBytesAtStart); Assert.Equal(beforePause.PendingBatches, active.PendingBatchesAtStart);
        var fullReport = await store.GetStorageReportAsync(new GatewayCapacityThresholds(0.8, 0, 600));
        Assert.Equal(GatewayCapacityLevels.Full, fullReport.Level);
        Assert.Contains("storage_pause_active", fullReport.Reasons);
        // 已保存待传与暂停未采集分开核算：暂停不会改变已落盘批次数与字节数。
        Assert.Equal(beforePause.PendingBatches, fullReport.PendingBatches);
        Assert.Equal(beforePause.PendingBytes, fullReport.PendingBytes);
        Assert.Equal(1, fullReport.PauseCount);
        Assert.NotNull(fullReport.ActivePause);

        var flow = await store.GetFlowSummaryAsync();
        Assert.Equal(beforePause.PendingBatches, flow.AddedBatches);
        Assert.Equal(beforePause.PendingBytes, flow.NetBytes);
        Assert.Equal(0, flow.AcknowledgedBatches);

        await store.AcknowledgeAsync(new(store.StreamId, ids[0]));
        var resumed = await store.AppendAsync(1, Revision, new[] { Point(value: 99) });
        long resumedTs;
        using (var db = new SqliteConnection($"Data Source={temp.FilePath};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "SELECT CreatedTs FROM Outbox WHERE Sequence=$seq"; command.Parameters.AddWithValue("$seq", resumed);
            resumedTs = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        var reopened = temp.Open(1024);
        var closed = Assert.Single(await reopened.ListPauseIntervalsAsync());
        Assert.Equal(active.StartTs, closed.StartTs); Assert.Equal(resumedTs, closed.ResumedFirstSampleTs);
        Assert.Equal(resumedTs - active.StartTs, closed.ResumedFirstSampleTs - closed.StartTs);
        Assert.Equal(ids[^1] + 1, resumed);
        var closedReport = await reopened.GetStorageReportAsync(new GatewayCapacityThresholds(0.8, 0, 600));
        Assert.Null(closedReport.ActivePause); Assert.Equal(1, closedReport.PauseCount); Assert.Equal(resumedTs - active.StartTs, closedReport.PausedTotalMs);
        var flowAfter = await reopened.GetFlowSummaryAsync();
        Assert.Equal(beforePause.PendingBatches + 1, flowAfter.AddedBatches);
        Assert.Equal(1, flowAfter.AcknowledgedBatches);
    }

    [Fact]
    public async Task StorageReportIncludesCommandJournalUsageAndDiskSpace()
    {
        using var temp = new StoreDirectory(); var store = temp.Open(maxCommands: 5);
        var command = new GatewayCommand(Guid.NewGuid(), 1, 1, 20, Revision, ScadaTime.NowMs(), ScadaTime.NowMs() + 5000);
        await store.ReserveCommandAsync(command, command.CreatedTs);
        await store.MarkCommandStartedAsync(command.Id, "grant", command.CreatedTs);
        await store.CompleteCommandAsync(command.Id, new GatewayCommandResult(GatewayCommandOutcome.Confirmed, "ok", 20));
        var report = await store.GetStorageReportAsync();
        Assert.Equal(1, report.CommandJournal.Total); Assert.Equal(1, report.CommandJournal.Unreported); Assert.Equal(5, report.CommandJournal.Limit);
        await store.AcknowledgeCommandResultAsync(command.Id);
        Assert.Equal(0, (await store.GetStorageReportAsync()).CommandJournal.Unreported);
        Assert.True(report.DiskTotalBytes > 0); Assert.True(report.DiskFreeBytes > 0);
    }

    [Fact]
    public async Task SchemaOneIsUpgradedInPlaceWithoutLosingQueuedPackets()
    {
        using var temp = new StoreDirectory(); var store = temp.Open(); var first = await store.AppendAsync(1, Revision, new[] { Point() });
        var before = await store.StatusAsync();
        using (var db = new SqliteConnection($"Data Source={temp.FilePath};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "DROP TABLE SpoolFlow; DROP TABLE PauseIntervals; DROP TABLE RecoveryRuns; DROP TABLE Quarantine; DROP TABLE LaneFlow; PRAGMA user_version=1"; command.ExecuteNonQuery();
        }
        var upgraded = temp.Open();
        Assert.Equal(store.StreamId, upgraded.StreamId); Assert.Equal(before.PendingBatches, (await upgraded.StatusAsync()).PendingBatches);
        Assert.Empty(await upgraded.ListPauseIntervalsAsync());
        Assert.Equal(first + 1, await upgraded.AppendAsync(1, Revision, new[] { Point(value: 2) }));
        // v1 没有流量桶，升级前已排队的批次保留但不补记过去流量；升级后新写入的批次进入流量统计。
        Assert.Equal(1, (await upgraded.GetFlowSummaryAsync()).AddedBatches);
        using var check = new SqliteConnection($"Data Source={temp.FilePath};Pooling=False");
        check.Open(); using var version = check.CreateCommand(); version.CommandText = "PRAGMA user_version";
        Assert.Equal(3L, version.ExecuteScalar());
    }

    [Fact]
    public async Task OldFlowBucketsOutsideFifteenMinuteWindowAreIgnored()
    {
        using var temp = new StoreDirectory(); var store = temp.Open();
        await store.AppendAsync(1, Revision, new[] { Point() });
        var now = ScadaTime.NowMs();
        using (var db = new SqliteConnection($"Data Source={temp.FilePath};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "UPDATE SpoolFlow SET BucketTs=$ts"; command.Parameters.AddWithValue("$ts", now - 20 * 60_000); command.ExecuteNonQuery();
        }
        var expired = await store.GetFlowSummaryAsync(15, now);
        Assert.Equal(0, expired.AddedBytes); Assert.Equal(0, expired.AddedBatches); Assert.Null(expired.FirstBucketTs);
        Assert.Equal(0, (await store.GetStorageReportAsync(nowMs: now)).NetBytesPerSecond);
    }

    internal sealed class StoreDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "scada-gateway-health-" + Guid.NewGuid().ToString("N"));
        public string FilePath => Path.Combine(Root, "gateway.db");
        public GatewayAgentStore Open(long maxBytes = 1024 * 1024, int maxCommands = 100_000) => new(FilePath, maxBytes, maxCommands);
        public StoreDirectory() => Directory.CreateDirectory(Root);
        public void Dispose()
        {
            var full = Path.GetFullPath(Root); var parent = Path.GetFullPath(Path.GetTempPath());
            if (string.Equals(Path.GetDirectoryName(full)?.TrimEnd(Path.DirectorySeparatorChar), parent.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("scada-gateway-health-")) Directory.Delete(full, true);
        }
    }
}