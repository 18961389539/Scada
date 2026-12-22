using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 历史恢复：进程重启后新 HistoryWriter 自动接管 spool 中未落盘的数据，同时继续接收新样本；
/// 多轮“故障落盘 → 重启 → 恢复 + 并发新数据”后，真实 SQLite 中数据有序、无丢失、无重复。
/// </summary>
public sealed class HistoryRecoveryTests
{
    [Fact]
    public async Task RestartedWriterReplaysSpoolInOrderWithoutLossOrDuplicates()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-recovery-");
        using var monitor = new EnduranceMonitor(nameof(RestartedWriterReplaysSpoolInOrderWithoutLossOrDuplicates), profile);

        var historyRoot = Path.Combine(temp.Path, "history");
        var settings = new ScadaSettings
        {
            HistoryRoot = historyRoot,
            ArchiveFlushIntervalMs = 20,
            ArchiveBatchSize = 64,
            ArchiveRetryBaseMs = 40,
            ArchiveRetryMaxMs = 160,
            ArchiveDrainBudgetMs = 200,
            HistoryMemoryMaxRecords = 100_000,
            HistoryMemoryMaxBytes = 64L * 1024 * 1024,
            HistorySpoolMaxBytes = 128L * 1024 * 1024
        };
        var options = Options.Create(settings);
        var realFactory = new HistoryDbFactory(options);
        var faultFactory = new FaultInjectingHistoryDbFactory(realFactory);
        var store = new HistoryStore(faultFactory, options);
        var lossLog = new HistoryLossLog();

        var tagCount = profile.Scale == EnduranceScale.Regression ? 12 : Math.Min(profile.HistoryTags, 100);
        var device = new Device { Id = 1, Name = "RECOVERY-SRC", Enabled = true, AreaId = Area.DefaultId };
        var tags = Enumerable.Range(1, tagCount).Select(i => new Tag
        {
            Id = i,
            DeviceId = 1,
            Name = $"R{i:D5}",
            Kind = TagKind.Physical,
            Area = TagArea.HoldingRegister,
            Address = i,
            DataType = TagDataType.Float,
            ArchiveMode = ArchiveMode.OnChange
        }).ToList();
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();

        var expected = new Dictionary<(int TagId, long Ts), double>();
        long nextTs = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long sampleValue = 0;

        void PublishSamples(int perTag)
        {
            for (var s = 0; s < perTag; s++)
            {
                foreach (var tag in tags)
                {
                    var ts = nextTs++;
                    var value = (double)(++sampleValue);
                    expected[(tag.Id, ts)] = value;
                    bus.Publish(new TagValue(tag.Id, value, TagQuality.Good, ts));
                }
            }
        }

        var cycles = profile.FaultCycles;
        var perTagUnderOutage = profile.HistoryRecoverySamplesPerTag;
        long recoveredTotal = 0;
        var maxRecoveryMs = 0L;

        try
        {
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                var cycleSpooled = (long)tags.Count * perTagUnderOutage;
                var cycleNormal = (long)tags.Count;

                // 1) 数据库故障期间写入：样本进入 spool（模拟进程即将退出前尚未补写完成）。
                faultFactory.Fail = true;
                monitor.FaultInjected("history-db-outage-before-restart");
                var writer1 = new HistoryWriterService(bus, cache, snapshot, store, options,
                    new HistorySpool(historyRoot, lossLog: lossLog), NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);
                try
                {
                    await writer1.StartAsync(CancellationToken.None);
                    await EnduranceWait.UntilAsync(() => bus.Subscriptions.Any(x => x.Lane == "History"),
                        TimeSpan.FromSeconds(10), "历史写入器未订阅总线", monitor);
                    PublishSamples(perTagUnderOutage);
                    await EnduranceWait.UntilAsync(
                        () => writer1.Diagnostics() is { } d && d.Accepted == cycleSpooled && d.Stored == 0
                            && d.PendingMemoryRecords == 0 && d.PendingSpoolRecords >= cycleSpooled,
                        TimeSpan.FromSeconds(20 + cycle * 2), $"第 {cycle + 1} 轮故障期间样本未落 spool", monitor);
                    monitor.FaultTraced("history-db-outage-before-restart");
                }
                finally
                {
                    await writer1.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
                }

                var spoolAfterStop = new HistorySpool(historyRoot, lossLog: lossLog);
                Assert.True(spoolAfterStop.PendingSamples >= cycleSpooled, $"第 {cycle + 1} 轮重启前 spool 中数据不足：{spoolAfterStop.PendingSamples}/{cycleSpooled}");

                // 2) 模拟进程重启：新建写入器/总线订阅，数据库恢复；启动后一边补写 spool 一边接收新样本。
                faultFactory.Fail = false;
                var writer2 = new HistoryWriterService(bus, cache, snapshot, store, options,
                    new HistorySpool(historyRoot, lossLog: lossLog), NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);
                var recoverWatch = Stopwatch.StartNew();
                try
                {
                    await writer2.StartAsync(CancellationToken.None);
                    await EnduranceWait.UntilAsync(() => bus.Subscriptions.Any(x => x.Lane == "History"),
                        TimeSpan.FromSeconds(10), "重启后的历史写入器未订阅总线", monitor);
                    PublishSamples(1);
                    var expectedStored = cycleSpooled + cycleNormal;
                    await EnduranceWait.UntilAsync(
                        () =>
                        {
                            var d = writer2.Diagnostics();
                            return d.Accepted == cycleNormal
                                && d.Stored == expectedStored
                                && d.Unaccounted == 0
                                && d.Balanced
                                && !d.Degraded
                                && d.PendingSpoolRecords <= 0;
                        },
                        TimeSpan.FromSeconds(45 + cycle * 5), $"第 {cycle + 1} 轮重启后未自动补写 spool 并接收新数据", monitor);

                    // 再追加一组正常样本，确认重启后的写入器持续健康。
                    PublishSamples(1);
                    expectedStored += cycleNormal;
                    await EnduranceWait.UntilAsync(
                        () =>
                        {
                            var d = writer2.Diagnostics();
                            return d.Accepted == cycleNormal * 2 && d.Stored == expectedStored && d.Unaccounted == 0 && d.Balanced;
                        },
                        TimeSpan.FromSeconds(20), $"第 {cycle + 1} 轮恢复后持续写入异常", monitor);
                    recoveredTotal += expectedStored;
                    maxRecoveryMs = Math.Max(maxRecoveryMs, recoverWatch.ElapsedMilliseconds);
                    monitor.Counter($"第 {cycle + 1} 轮恢复耗时 ms", recoverWatch.ElapsedMilliseconds);
                }
                finally
                {
                    await writer2.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
                }
            }

            // 3) 回读真实 SQLite：数量、值、顺序、唯一性全部核对。
            var allTagIds = tags.Select(t => t.Id).ToArray();
            var series = await store.QueryRawAsync(allTagIds, nextTs - expected.Count - 10, nextTs + 10, CancellationToken.None);
            var actual = new Dictionary<(int TagId, long Ts), double>();
            long duplicates = 0;
            long outOfOrder = 0;
            foreach (var item in series)
            {
                long lastTs = long.MinValue;
                foreach (var point in item.Points)
                {
                    if (point.Ts <= lastTs) outOfOrder++;
                    lastTs = point.Ts;
                    if (!actual.TryAdd((item.TagId, point.Ts), point.Value)) duplicates++;
                }
            }

            long mismatches = 0;
            foreach (var (key, value) in expected)
                if (!actual.TryGetValue(key, out var persisted) || Math.Abs(persisted - value) > 1e-9) mismatches++;
            var lost = expected.Count - actual.Count + mismatches;

            Assert.Equal(0, mismatches);
            Assert.Equal(0, duplicates);
            Assert.Equal(0, outOfOrder);
            // 重启前的数据库故障/恢复属于诊断事件（DatabaseFailure/RecoveryCompleted），不计入实际丢失样本。
            var lossSummary = lossLog.Summary();
            Assert.Equal(0, lossSummary.ActualLostSamples);
            Assert.Equal(expected.Count, actual.Count);
            Assert.Equal(expected.Count, recoveredTotal);

            monitor.Counter("归档点数", tags.Count);
            monitor.Counter("重启恢复循环数", cycles);
            monitor.Counter("预期/实际持久化样本", $"{expected.Count}/{actual.Count}");
            monitor.Counter("最大单轮恢复耗时 ms", maxRecoveryMs);
            monitor.Gate("历史恢复", "重启后自动补写且有序无重复", $"{cycles} 轮全部恢复，乱序={outOfOrder}，重复={duplicates}",
                cycles == profile.FaultCycles && duplicates == 0 && outOfOrder == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: lost + duplicates + outOfOrder, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
        }
    }
}