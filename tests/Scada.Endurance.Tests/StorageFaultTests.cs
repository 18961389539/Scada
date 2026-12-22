using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 存储类故障注入：数据库被锁（SQLITE_BUSY）期间应转入 spool 并在解锁后自动补传；
/// 磁盘写满（写库报 SQLITE_FULL 且 spool 可用空间低于拒收门槛）时应产生系统告警并进入受控降级
/// （内存有界、明确记录拒收/淘汰、不崩溃），腾出空间后自动恢复并继续写入。
/// </summary>
public sealed class StorageFaultTests
{
    [Fact]
    public async Task HistoryDatabaseLockSpoolsUntilUnlocked()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-lock-");
        using var monitor = new EnduranceMonitor(nameof(HistoryDatabaseLockSpoolsUntilUnlocked), profile);

        var historyRoot = Path.Combine(temp.Path, "history");
        var settings = NewStorageSettings(historyRoot);
        var options = Options.Create(settings);
        var realFactory = new HistoryDbFactory(options);
        var realStore = new HistoryStore(realFactory, options);
        var faultStore = new FaultInjectingHistoryStore(realStore);
        var lossLog = new HistoryLossLog();
        var spool = new HistorySpool(historyRoot, lossLog: lossLog);

        var tagCount = profile.Scale == EnduranceScale.Regression ? 12 : Math.Min(profile.HistoryTags, 40);
        var device = new Device { Id = 1, Name = "LOCK-SRC", Enabled = true, AreaId = Area.DefaultId };
        var tags = Enumerable.Range(1, tagCount).Select(i => new Tag
        {
            Id = i, DeviceId = 1, Name = $"L{i:D4}", Kind = TagKind.Physical, Area = TagArea.HoldingRegister,
            Address = i, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.OnChange
        }).ToList();
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var writer = new HistoryWriterService(bus, cache, snapshot, faultStore, options, spool,
            NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);

        var expected = new Dictionary<(int TagId, long Ts), double>();
        long nextTs = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long expectedTotal = 0;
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
                expectedTotal += tags.Count;
            }
        }

        try
        {
            await writer.StartAsync(CancellationToken.None);
            await Task.Delay(50);
            PublishSamples(1);
            await EnduranceWait.UntilAsync(
                () => writer.Diagnostics() is { Balanced: true } d && d.Accepted == expectedTotal && d.Stored == expectedTotal,
                TimeSpan.FromSeconds(20), "锁定前基线样本未写入历史库", monitor);

            var cycles = profile.FaultCycles;
            long maxPublishMs = 0;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                var spoolBefore = spool.PendingSamples;
                var dBefore = writer.Diagnostics();
                var rejectedBefore = faultStore.RejectedWrites;
                var cycleSamples = (long)tags.Count * 2;

                faultStore.Mode = HistoryFaultMode.Locked;
                monitor.FaultInjected("database-lock");
                var publishWatch = Stopwatch.StartNew();
                PublishSamples(2);
                maxPublishMs = Math.Max(maxPublishMs, (long)publishWatch.Elapsed.TotalMilliseconds);

                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        return d.Accepted == expectedTotal
                            && spool.PendingSamples >= spoolBefore + cycleSamples
                            && d.PendingMemoryRecords == 0
                            && d.DbWriteFailures > dBefore.DbWriteFailures;
                    },
                    TimeSpan.FromSeconds(30 + cycle * 2), $"第 {cycle + 1} 次数据库锁定期间样本未进入 spool", monitor);

                var lockedDiag = writer.Diagnostics();
                Assert.True(lockedDiag.Degraded, "数据库锁定期间 HistoryWriter 未进入降级状态");
                Assert.True(lockedDiag.Balanced, $"数据库锁定期间账目不平：{lockedDiag}");
                Assert.Equal(0, lockedDiag.Unaccounted);
                Assert.Equal(0, lockedDiag.Lost);
                Assert.True(faultStore.RejectedWrites > rejectedBefore, "未实际触发数据库锁定异常（SQLITE_BUSY）");
                monitor.FaultTraced("database-lock");

                var holdWatch = Stopwatch.StartNew();
                while (holdWatch.ElapsedMilliseconds < 40)
                {
                    await Task.Delay(20);
                    monitor.Beat();
                }

                faultStore.Mode = HistoryFaultMode.None;
                var recoverWatch = Stopwatch.StartNew();
                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        return spool.PendingSamples == 0 && d.Stored == expectedTotal && d.Accepted == expectedTotal
                            && d.Balanced && d.Unaccounted == 0 && !d.Degraded;
                    },
                    TimeSpan.FromSeconds(60 + cycle * 5), $"第 {cycle + 1} 次数据库解锁后未自动补传完成", monitor);
                monitor.Counter($"第 {cycle + 1} 次解锁补传耗时 ms", recoverWatch.ElapsedMilliseconds);
            }

            await EnduranceWait.WithTimeoutAsync(writer.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止历史写入器", monitor);
            var finalDiag = writer.Diagnostics();

            var allTagIds = tags.Select(t => t.Id).ToArray();
            var series = await realStore.QueryRawAsync(allTagIds, nextTs - expectedTotal - 10, nextTs + 10, CancellationToken.None);
            var actual = new Dictionary<(int TagId, long Ts), double>();
            long duplicates = 0;
            foreach (var item in series)
                foreach (var point in item.Points)
                    if (!actual.TryAdd((item.TagId, point.Ts), point.Value)) duplicates++;
            long mismatches = 0;
            foreach (var (key, value) in expected)
                if (!actual.TryGetValue(key, out var persisted) || Math.Abs(persisted - value) > 1e-9) mismatches++;

            var lossSummary = lossLog.Summary();
            Assert.Equal(0, duplicates);
            Assert.Equal(0, mismatches);
            Assert.Equal(expected.Count, actual.Count);
            // 数据库锁定属于诊断事件（DatabaseFailure/RecoveryCompleted），不得计入实际丢失样本。
            Assert.Equal(0, lossSummary.ActualLostSamples);
            Assert.True(lossSummary.DiagnosticEvents > 0, "数据库锁定/恢复诊断事件未写入缺口日志");
            Assert.Equal(0, finalDiag.Lost);
            Assert.True(finalDiag.Balanced, $"结束账目不平：{finalDiag}");
            Assert.Equal(0, finalDiag.Unaccounted);

            monitor.Counter("归档点数", tags.Count);
            monitor.Counter("故障循环次数", cycles);
            monitor.Counter("数据库锁定拒写次数", faultStore.RejectedWrites);
            monitor.Counter("预期/实际持久化样本", $"{expected.Count}/{actual.Count}");
            monitor.Counter("发布最大阻塞 ms", maxPublishMs);
            monitor.Gate("数据库锁定", "暂存并自动补传，无丢失", $"{cycles} 次锁定均转入 spool 并补传完成，丢失 0 条，Unaccounted=0", true);
            monitor.FinishAndAssert(unexpectedDataLoss: finalDiag.Unaccounted + duplicates, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await writer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    [Fact]
    public async Task DiskFullRaisesAlarmAndDegradesInControlledFashion()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-diskfull-");
        using var monitor = new EnduranceMonitor(nameof(DiskFullRaisesAlarmAndDegradesInControlledFashion), profile);

        var historyRoot = Path.Combine(temp.Path, "history");
        Directory.CreateDirectory(historyRoot);
        var settings = NewStorageSettings(historyRoot);
        // 缩小内存/暂存上限，保证在冒烟时长内触发“内存有界 + 明确记录损失”的受控降级。
        settings.HistoryMemoryMaxRecords = 24;
        settings.HistoryMemoryMaxBytes = 16 * 1024;
        settings.HistorySpoolMaxBytes = 512 * 1024;
        var options = Options.Create(settings);

        long diskFreeBytes = 1_000_000_000;
        var realFactory = new HistoryDbFactory(options);
        var realStore = new HistoryStore(realFactory, options);
        var faultStore = new FaultInjectingHistoryStore(realStore);
        var lossLog = new HistoryLossLog();
        var spool = new HistorySpool(historyRoot, maxBytes: 512 * 1024, segmentBytes: 128 * 1024, minFreeMb: 1,
            freeBytesProbe: () => Volatile.Read(ref diskFreeBytes), lossLog: lossLog);

        var tagCount = profile.Scale == EnduranceScale.Regression ? 8 : Math.Min(profile.HistoryTags, 24);
        var device = new Device { Id = 1, Name = "DISK-SRC", Enabled = true, AreaId = Area.DefaultId };
        var tags = Enumerable.Range(1, tagCount).Select(i => new Tag
        {
            Id = i, DeviceId = 1, Name = $"D{i:D4}", Kind = TagKind.Physical, Area = TagArea.HoldingRegister,
            Address = i, DataType = TagDataType.Float, ArchiveMode = ArchiveMode.OnChange
        }).ToList();
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var writer = new HistoryWriterService(bus, cache, snapshot, faultStore, options, spool,
            NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);
        var systemWatch = new SystemWatch(
            options, bus, spool, NullLogger<SystemWatch>.Instance,
            diskProbe: path => new DiskCapacity(path, 1_000_000_000, Volatile.Read(ref diskFreeBytes)),
            historyWriter: writer);

        long nextTs = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long accepted = 0;
        long sampleValue = 0;

        void PublishSamples(int perTag)
        {
            for (var s = 0; s < perTag; s++)
                foreach (var tag in tags)
                    bus.Publish(new TagValue(tag.Id, ++sampleValue, TagQuality.Good, nextTs++));
            accepted += (long)tags.Count * perTag;
        }

        try
        {
            await writer.StartAsync(CancellationToken.None);
            await Task.Delay(50);
            PublishSamples(2);
            await EnduranceWait.UntilAsync(
                () => writer.Diagnostics() is { Balanced: true } d && d.Accepted == accepted && d.Stored == accepted,
                TimeSpan.FromSeconds(20), "磁盘写满前基线样本未写入历史库", monitor);

            var cycles = Math.Min(profile.FaultCycles, 2);
            var alarmRaisedCycles = 0;
            long lostAtLastCycle = 0;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                var lostBefore = writer.Diagnostics().Lost;
                var lossEntriesBefore = lossLog.Summary().ActualLostSamples;

                // 磁盘写满：数据库写入报 SQLITE_FULL，同时 spool 可用空间低于拒收门槛（minFreeMb=1，探测值 64KB 为正数；
                // 探针返回 0 表示“未知”按 fail-open 处理，不会触发拒收）。
                Volatile.Write(ref diskFreeBytes, 64 * 1024);
                faultStore.Mode = HistoryFaultMode.DiskFull;
                monitor.FaultInjected("disk-full");
                PublishSamples(4);

                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        // Balanced 同时意味着没有在途批次（TakeSnapshot 后在途批次不计入 PendingMemory），
                        // 此时观测到的账目才是稳定快照；损失记录由每 20ms 的定时器从待写桶刷入损失日志。
                        return d.Accepted == accepted && d.Lost > lostBefore && d.Degraded && d.Balanced
                            && d.PendingMemoryRecords > 0 && d.PendingMemoryRecords <= settings.HistoryMemoryMaxRecords
                            && lossLog.Summary().ActualLostSamples > lossEntriesBefore;
                    },
                    TimeSpan.FromSeconds(30 + cycle * 5), $"第 {cycle + 1} 次磁盘写满未进入受控降级", monitor);

                var degraded = writer.Diagnostics();
                Assert.True(degraded.Balanced, $"受控降级期间账目不平：{degraded}");
                Assert.Equal(0, degraded.Unaccounted);
                Assert.True(degraded.PendingMemoryRecords <= settings.HistoryMemoryMaxRecords,
                    $"内存缓冲未受控：{degraded.PendingMemoryRecords}/{settings.HistoryMemoryMaxRecords}");
                Assert.True(lossLog.Summary().ActualLostSamples > lossEntriesBefore, "内存淘汰未写入明确损失记录");
                Assert.True(faultStore.RejectedWrites > 0, "未实际触发磁盘写满异常（SQLITE_FULL）");

                var watch = systemWatch.Evaluate();
                if (watch.Warnings.Any(x => x.Code == "history_writer_degraded")) alarmRaisedCycles++;
                Assert.Contains(watch.Warnings, x => x.Code == "history_writer_degraded");
                monitor.FaultTraced("disk-full");
                lostAtLastCycle = degraded.Lost;

                // 腾出磁盘空间：数据库与 spool 恢复可用，系统自动从降级中恢复并继续写入。
                faultStore.Mode = HistoryFaultMode.None;
                Volatile.Write(ref diskFreeBytes, 1_000_000_000);
                var recoverWatch = Stopwatch.StartNew();
                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        return d.Balanced && !d.Degraded && d.PendingMemoryRecords == 0 && spool.PendingSamples == 0
                            && d.Stored == d.Accepted - d.Lost;
                    },
                    TimeSpan.FromSeconds(60 + cycle * 5), $"第 {cycle + 1} 次磁盘恢复后未从降级中恢复", monitor);
                monitor.Counter($"第 {cycle + 1} 次恢复耗时 ms", recoverWatch.ElapsedMilliseconds);
                Assert.DoesNotContain(systemWatch.Evaluate().Warnings, x => x.Code == "history_writer_degraded");

                // 恢复后新样本继续正常落库。
                var storedBefore = writer.Diagnostics().Stored;
                PublishSamples(2);
                await EnduranceWait.UntilAsync(
                    () => writer.Diagnostics() is { } d && d.Stored == storedBefore + (long)tags.Count * 2,
                    TimeSpan.FromSeconds(30), "磁盘恢复后新样本未继续写入", monitor);
            }

            await EnduranceWait.WithTimeoutAsync(writer.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止历史写入器", monitor);
            var finalDiag = writer.Diagnostics();

            Assert.True(finalDiag.Lost > 0, "磁盘写满场景未产生任何明确记录的损失");
            Assert.Equal(0, finalDiag.Unaccounted);
            Assert.True(finalDiag.Balanced, $"结束账目不平：{finalDiag}");
            Assert.Equal(0, spool.PendingSamples);
            var finalLoss = lossLog.Summary();
            Assert.True(finalLoss.ActualLostSamples > 0, "损失日志为空，降级损失未明确记录");
            Assert.Equal(finalDiag.Lost, finalLoss.ActualLostSamples);

            monitor.Counter("归档点数", tags.Count);
            monitor.Counter("降级循环次数", cycles);
            monitor.Counter("磁盘写满拒写次数", faultStore.RejectedWrites);
            monitor.Counter("明确记录损失条数", finalDiag.Lost);
            monitor.Counter("内存峰值条数", finalDiag.PeakMemoryRecords);
            monitor.Gate("磁盘写满", "系统告警并进入受控降级",
                $"告警 {alarmRaisedCycles}/{cycles} 次，内存峰值 {finalDiag.PeakMemoryRecords}/{settings.HistoryMemoryMaxRecords}，明确损失 {finalDiag.Lost} 条、Unaccounted=0，恢复后继续写入",
                alarmRaisedCycles == cycles && finalDiag.Unaccounted == 0 && finalDiag.Balanced && finalDiag.Lost > 0);
            monitor.FinishAndAssert(unexpectedDataLoss: finalDiag.Unaccounted, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await writer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    private static ScadaSettings NewStorageSettings(string historyRoot) => new()
    {
        LocalCollectionEnabled = true,
        HistoryRoot = historyRoot,
        ArchiveFlushIntervalMs = 20,
        ArchiveBatchSize = 32,
        ArchiveRetryBaseMs = 40,
        ArchiveRetryMaxMs = 160,
        ArchiveDrainBudgetMs = 200,
        HistoryMemoryMaxRecords = 100_000,
        HistoryMemoryMaxBytes = 64L * 1024 * 1024,
        HistorySpoolMaxBytes = 128L * 1024 * 1024,
        DiskFreeWarnGb = 0,
        HistorySizeWarnGb = 0,
        HistorySpoolWarnBytes = long.MaxValue / 4,
        HistoryCapacityWarnDays = 0,
        HistoryCapacityCriticalDays = 0
    };

    private enum HistoryFaultMode
    {
        None,
        Locked,
        DiskFull
    }

    /// <summary>历史存储故障注入：按模式抛出 SQLITE_BUSY（数据库锁定）或 SQLITE_FULL（磁盘写满），恢复后走真实 SQLite。</summary>
    private sealed class FaultInjectingHistoryStore(IHistoryStore inner) : IHistoryStore
    {
        private int _mode;
        private long _rejectedWrites;

        public HistoryFaultMode Mode
        {
            get => (HistoryFaultMode)Volatile.Read(ref _mode);
            set => Volatile.Write(ref _mode, (int)value);
        }

        public long RejectedWrites => Interlocked.Read(ref _rejectedWrites);

        public Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            var mode = Mode;
            if (mode == HistoryFaultMode.Locked)
            {
                Interlocked.Increment(ref _rejectedWrites);
                throw new SqliteException("SQLite Error 5: 'database is locked'.", 5);
            }
            if (mode == HistoryFaultMode.DiskFull)
            {
                Interlocked.Increment(ref _rejectedWrites);
                throw new SqliteException("SQLite Error 13: 'database or disk is full'.", 13);
            }
            return inner.WriteRawAsync(values, cancellationToken);
        }

        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryRawAsync(tagIds, from, to, cancellationToken);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
            inner.WriteAggregate5MinAsync(values, cancellationToken);
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
            inner.WriteAggregateHourAsync(values, cancellationToken);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryAggregate5MinAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryAggregateHourAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
            inner.QueryRawAggregatesAsync(from, to, cancellationToken);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
            inner.Query5MinAggregatesAsync(from, to, cancellationToken);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
            inner.QueryHourAggregatePointsAsync(tagIds, from, to, cancellationToken);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, CancellationToken cancellationToken) =>
            inner.QueryAggregatePointsAsync(tagIds, from, to, resolution, cancellationToken);
    }
}