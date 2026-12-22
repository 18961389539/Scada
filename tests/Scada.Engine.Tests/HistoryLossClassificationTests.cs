using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class HistoryLossClassificationTests
{
    [Fact]
    public void Acceptance_10000SamplesWith1000RejectedAnd100GapMarkersRejected_CountsActualLossAs1000()
    {
        using var dir = new TempDir();
        var bus = new StubBus { HistoryRejected = 1_000, HistoryGapRejected = 100 };
        var log = new HistoryLossLog();
        using var writer = Writer(bus, dir.Path, log, new EmptySnapshot());

        writer.NoteGapMark(1_700_000_000_000);
        writer.NoteGapMark(1_700_000_000_800);
        writer.ReportBusDrops();

        var summary = log.Summary();
        Assert.Equal(1_000, summary.ActualLostSamples);
        Assert.Equal(100, summary.DiagnosticEvents);
        Assert.Equal(2, summary.Windows);

        var sample = Assert.Single(log.Snapshot(), x => x.Kind == HistoryGapKind.SampleRejected);
        Assert.Equal(1_000, sample.LostSamples);
        Assert.Equal(HistoryGapRangeConfidence.Exact, sample.RangeConfidence);
        Assert.Equal(1_700_000_000_000, sample.From);
        Assert.Equal(1_700_000_000_800, sample.To);
        Assert.NotNull(sample.EventId);

        var marker = Assert.Single(log.Snapshot(), x => x.Kind == HistoryGapKind.GapMarkerRejected);
        Assert.Null(marker.LostSamples);
        Assert.Equal(100, marker.DiagnosticEvents);
        Assert.Equal(HistoryGapRangeConfidence.Estimated, marker.RangeConfidence);
        Assert.True(marker.RangeEstimated);
        Assert.NotNull(marker.EventId);

        // 实际丢失只来自 SampleRejected；100 条缺口标记拒收只是诊断事件，不能把 1000 累加成 1100。
        Assert.DoesNotContain(summary.ByKind, x => x.Kind == HistoryGapKind.SampleRejected && x.ActualLostSamples != 1_000);
        Assert.DoesNotContain(summary.ByKind, x => x.Kind == HistoryGapKind.GapMarkerRejected && x.ActualLostSamples != 0);
    }

    [Fact]
    public void ReportBusDropsAttributesTagIdDeviceIdAndExactSampleRangeFromBusDetails()
    {
        using var dir = new TempDir();
        var bus = new StubBus
        {
            HistoryRejected = 1_000,
            Rejections = [new RealtimeHistoryRejection(1, 100, 200, 600)]
        };
        var tags = new[] { new Tag { Id = 1, DeviceId = 42, Name = "flow", ArchiveMode = ArchiveMode.Periodic } };
        var log = new HistoryLossLog();
        using var writer = Writer(bus, dir.Path, log, new Snapshot([], tags));

        writer.NoteGapMark(500);
        writer.NoteGapMark(900);
        writer.ReportBusDrops();

        var gaps = log.Snapshot();
        var tagged = Assert.Single(gaps, x => x.Kind == HistoryGapKind.SampleRejected && x.TagId == 1);
        Assert.Equal(42, tagged.DeviceId);
        Assert.Equal(600, tagged.LostSamples);
        Assert.Equal((100L, 200L), (tagged.From, tagged.To));
        Assert.Equal(HistoryGapRangeConfidence.Exact, tagged.RangeConfidence);

        var rest = Assert.Single(gaps, x => x.Kind == HistoryGapKind.SampleRejected && x.TagId is null);
        Assert.Equal(400, rest.LostSamples);
        Assert.Equal((500L, 900L), (rest.From, rest.To));
        Assert.Equal(HistoryGapRangeConfidence.Exact, rest.RangeConfidence);
        Assert.Equal(1_000, log.Summary().ActualLostSamples);
        Assert.Equal(0, log.Summary().DiagnosticEvents);
    }

    [Fact]
    public void MissingGapMarkFallsBackToFlushCycleAndMarksRangeAsEstimated()
    {
        using var dir = new TempDir();
        var clock = new ManualClock(1_700_000_000_000);
        var bus = new StubBus { HistoryRejected = 12 };
        var log = new HistoryLossLog();
        using var writer = Writer(bus, dir.Path, log, new EmptySnapshot(), clock: () => clock.Now);

        writer.ReportBusDrops();

        var gap = Assert.Single(log.Snapshot());
        Assert.Equal(HistoryGapKind.SampleRejected, gap.Kind);
        Assert.True(gap.RangeEstimated);
        Assert.Equal((clock.Now - 200, clock.Now), (gap.From, gap.To));
        Assert.Equal(12, gap.LostSamples);
    }

    [Fact]
    public void OldLossLogLoadsWithoutManualMigrationAndKeepsLegacyEnumNumbersCompatible()
    {
        // 旧库/旧日志按枚举数值持久化，新分类只能追加，旧值序号保持不变。
        Assert.Equal(0, (int)HistoryGapKind.BadQuality);
        Assert.Equal(1, (int)HistoryGapKind.Missing);
        Assert.Equal(2, (int)HistoryGapKind.Rejected);
        Assert.Equal(3, (int)HistoryGapKind.SpoolDropped);
        Assert.Equal(4, (int)HistoryGapKind.Simulated);
        Assert.Equal(5, (int)HistoryGapKind.Disconnected);
        Assert.Equal(6, (int)HistoryGapKind.Quarantined);
        Assert.Equal(7, (int)HistoryGapKind.SampleRejected);
        Assert.Equal(8, (int)HistoryGapKind.GapMarkerRejected);
        Assert.Equal(9, (int)HistoryGapKind.DatabaseFailure);
        Assert.Equal(10, (int)HistoryGapKind.DeviceOffline);
        Assert.Equal(11, (int)HistoryGapKind.InvalidQuality);
        Assert.Equal(12, (int)HistoryGapKind.RecoveryPending);
        Assert.Equal(13, (int)HistoryGapKind.RecoveryCompleted);

        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, HistoryLossLog.FileName);
        File.WriteAllLines(path,
        [
            "{\"kind\":2,\"tagId\":7,\"from\":1000,\"to\":2000,\"detail\":\"总线拒收 5 条历史样本\",\"count\":5}",
            "{\"kind\":2,\"tagId\":null,\"from\":3000,\"to\":3500,\"detail\":\"缺口标记队列溢出 2 条\",\"count\":2}"
        ]);

        var log = new HistoryLossLog(path, () => 0);
        var snapshot = log.Snapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Contains(snapshot, x => x.Kind == HistoryGapKind.Rejected && x.TagId == 7 && x.LostSamples == 5);
        var migrated = Assert.Single(snapshot, x => x.Kind == HistoryGapKind.GapMarkerRejected);
        Assert.Null(migrated.LostSamples);
        Assert.Equal(2, migrated.DiagnosticEvents);
        Assert.True(migrated.RangeEstimated);

        var summary = log.Summary();
        Assert.Equal(5, summary.ActualLostSamples);
        Assert.Equal(2, summary.DiagnosticEvents);
        Assert.Equal(1, summary.EstimatedRangeWindows);
    }

    [Fact]
    public async Task ReplayCompletionKeepsDatabaseFailureWindowAndMarksItRecovered()
    {
        using var dir = new TempDir();
        var start = 1_700_000_000_000L;
        var clock = new ManualClock(start);
        var store = new ToggleStore { Fail = true };
        var logPath = Path.Combine(dir.Path, HistoryLossLog.FileName);
        var loss = new HistoryLossLog(logPath, () => 0);
        var tags = new[] { new Tag { Id = 1, DeviceId = 9, Name = "t1", ArchiveMode = ArchiveMode.OnChange } };
        var bus = new RealtimeBus();
        var settings = Options.Create(new ScadaSettings
        {
            HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10, ArchiveBatchSize = 10,
            ArchiveRetryBaseMs = 20, ArchiveRetryMaxMs = 40
        });
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new Snapshot([], tags), store,
            settings, new HistorySpool(dir.Path, lossLog: loss), NullLogger<HistoryWriterService>.Instance,
            lossLog: loss, clock: () => clock.Now);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(60);
            bus.Publish(new TagValue(1, 1, TagQuality.Good, clock.Now, 0));
            await WaitUntilAsync(() => loss.Snapshot().Any(x => x.Kind == HistoryGapKind.DatabaseFailure));
            await WaitUntilAsync(() => writer.Diagnostics().PendingSpoolRecords > 0);

            var pending = Assert.Single(loss.Snapshot(), x => x.Kind == HistoryGapKind.DatabaseFailure);
            Assert.Equal(HistoryGapRecoveryStatus.Pending, pending.RecoveryStatus);
            Assert.True(pending.RangeEstimated);
            Assert.Null(pending.LostSamples);
            Assert.Equal(0, loss.Summary().ActualLostSamples);
            Assert.Equal(1, loss.Summary().RecoveryPendingWindows);
            Assert.Equal(PendingStatus, pending.RecoveryStatus);

            store.Fail = false;
            clock.Advance(5_000);
            await WaitUntilAsync(() => loss.Summary().RecoveryCompletedWindows == 1 && writer.Diagnostics().PendingSpoolRecords == 0);

            // 补传完成后缺口发生记录仍保留，只更新恢复状态与恢复时间。
            var recovered = Assert.Single(loss.Snapshot(), x => x.Kind == HistoryGapKind.DatabaseFailure);
            Assert.Equal(HistoryGapRecoveryStatus.Completed, recovered.RecoveryStatus);
            Assert.NotNull(recovered.RecoveredTs);
            Assert.NotNull(recovered.EventId);
            Assert.Equal(0, loss.Summary().ActualLostSamples);
            Assert.Equal(0, loss.Summary().RecoveryPendingWindows);
            Assert.Equal(1, loss.Summary().RecoveryCompletedWindows);
            Assert.Contains(store.Written, x => x.TagId == 1);

            // 重启后仍能读到已完成恢复的发生记录，无需人工重建。
            var reloaded = new HistoryLossLog(logPath, () => 0);
            var persisted = Assert.Single(reloaded.Snapshot(), x => x.Kind == HistoryGapKind.DatabaseFailure);
            Assert.Equal(HistoryGapRecoveryStatus.Completed, persisted.RecoveryStatus);
            Assert.NotNull(persisted.RecoveredTs);
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public void UnrecoveredGapBlocksConstantHoldButRecoveredGapAllowsReconnection()
    {
        const long t0 = 1_700_000_000_000;
        const long min = 60_000;
        var series = new HistorySeries
        {
            TagId = 1,
            Points =
            [
                new HistoryPoint(t0, 1, TagQuality.Good),
                new HistoryPoint(t0 + 55 * min, 1, TagQuality.Good)
            ]
        };
        var archive = new Dictionary<int, HistoryArchiveSemantics>
        {
            [1] = new(1, ArchiveMode.OnChange, TagDataType.Bool, 0, 7)
        };
        var pending = new[]
        {
            new HistoryGap(null, t0 + 20 * min, t0 + 35 * min, HistoryGapKind.DatabaseFailure,
                "db down", DeviceId: 7, EventId: "evt-1",
                RangeConfidence: HistoryGapRangeConfidence.Estimated,
                RecoveryStatus: HistoryGapRecoveryStatus.Pending)
        };
        var blocked = HistoryGapFinder.Analyze([series], t0, t0 + 60 * min, HistoryResolution.Raw,
            pending, archive, offline: null);
        Assert.Contains(blocked.Gaps, x => x.DeviceId == 7 && x.EventId == "evt-1"
                                           && x.RangeConfidence == HistoryGapRangeConfidence.Estimated
                                           && x.RecoveryStatus == HistoryGapRecoveryStatus.Pending);
        Assert.DoesNotContain(blocked.Holds, h => h.From < t0 + 20 * min && h.To > t0 + 20 * min);

        var recovered = pending.Select(x => x with { RecoveryStatus = HistoryGapRecoveryStatus.Completed }).ToArray();
        var reconnected = HistoryGapFinder.Analyze([series], t0, t0 + 60 * min, HistoryResolution.Raw,
            recovered, archive, offline: null);
        // 已补传恢复的缺口保留发生记录，但不再阻断保持证据/曲线连续。
        Assert.Contains(reconnected.Gaps, x => x.Kind == HistoryGapKind.DatabaseFailure
                                               && x.RecoveryStatus == HistoryGapRecoveryStatus.Completed);
        Assert.DoesNotContain(reconnected.Holds, h => h.From == t0 + 35 * min && h.To == t0 + 55 * min);
    }

    [Fact]
    public void DeviceOfflineAndInvalidQualityGapsCarryDeviceAndEventMetadata()
    {
        const long t0 = 1_700_000_000_000;
        var series = new HistorySeries
        {
            TagId = 1,
            Points =
            [
                new HistoryPoint(t0, 1, TagQuality.Bad),
                new HistoryPoint(t0 + 2_000, 2, TagQuality.Good)
            ]
        };
        var archive = new Dictionary<int, HistoryArchiveSemantics>
        {
            [1] = new(1, ArchiveMode.Periodic, TagDataType.Float, 1_000, 5)
        };
        var offline = new[] { new HistoryOfflineWindow(5, t0 - 5_000, t0, "通信中断") };
        var result = HistoryGapFinder.Analyze([series], t0 - 5_000, t0 + 2_000, HistoryResolution.Raw, null, archive, offline);

        var deviceGap = Assert.Single(result.Gaps, x => x.Kind == HistoryGapKind.DeviceOffline);
        Assert.Equal(5, deviceGap.DeviceId);
        Assert.Equal("offline:5:" + (t0 - 5_000), deviceGap.EventId);
        var qualityGap = Assert.Single(result.Gaps, x => x.Kind == HistoryGapKind.InvalidQuality);
        Assert.Equal(5, qualityGap.DeviceId);
    }

    private const HistoryGapRecoveryStatus PendingStatus = HistoryGapRecoveryStatus.Pending;

    private static HistoryWriterService Writer(IRealtimeBus bus, string root, HistoryLossLog log, IConfigSnapshot snapshot, Func<long>? clock = null) =>
        new(bus, new RealtimeCache(), snapshot, new NoopStore(),
            Options.Create(new ScadaSettings { ArchiveFlushIntervalMs = 200, HistoryRoot = root }),
            new HistorySpool(root), NullLogger<HistoryWriterService>.Instance, lossLog: log, clock: clock);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5_000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("条件未在时限内满足");
            await Task.Delay(5);
        }
    }

    private sealed class ManualClock(long now)
    {
        private long _now = now;
        public long Now => Interlocked.Read(ref _now);
        public void Advance(long ms) => Interlocked.Add(ref _now, ms);
    }

    private sealed class StubBus : IRealtimeBus
    {
        public int Backlog => 0;
        public long DroppedTotal { get; set; }
        public long HistoryRejected { get; set; }
        public long HistoryGapRejected { get; set; }
        public IReadOnlyList<RealtimeHistoryRejection> Rejections { get; set; } = [];
        public IReadOnlyList<RealtimeHistoryRejection> DrainHistoryRejections()
        {
            var rows = Rejections;
            Rejections = [];
            return rows;
        }
        public void Publish(TagValue value) { }
        public ChannelReader<TagValue> Subscribe() => Channel.CreateUnbounded<TagValue>().Reader;
    }

    private sealed class Snapshot(IReadOnlyList<Device> devices, IReadOnlyList<Tag> tags) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => devices;
        public IReadOnlyList<Tag> Tags => tags;
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag)
        {
            tag = tags.FirstOrDefault(x => x.Id == tagId)!;
            return tag is not null;
        }
        public bool TryGetDevice(int deviceId, out Device device)
        {
            device = devices.FirstOrDefault(x => x.Id == deviceId)!;
            return device is not null;
        }
    }

    private sealed class EmptySnapshot : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => [];
        public IReadOnlyList<Tag> Tags => [];
        public IReadOnlyList<AlarmRule> AlarmRules => [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag) { tag = null!; return false; }
        public bool TryGetDevice(int deviceId, out Device device) { device = null!; return false; }
    }

    private sealed class NoopStore : IHistoryStore
    {
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> Query5MinAggregatePointsAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }

    private sealed class ToggleStore : IHistoryStore
    {
        private volatile bool _fail;
        public bool Fail { get => _fail; set => _fail = value; }
        public ConcurrentQueue<HistoryValue> Written { get; } = new();
        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            if (Fail) throw new IOException("history db unavailable");
            foreach (var value in values) Written.Enqueue(value);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> Query5MinAggregatePointsAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }
}