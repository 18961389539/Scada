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
/// 数据库故障注入：历史库不可用期间 HistoryWriter 不得崩溃或丢样本（转入 spool），
/// 故障恢复后自动补写、账目平衡、真实 SQLite 中的行数与值完全一致，重复故障循环可反复自动恢复。
/// </summary>
public sealed class DatabaseFailureTests
{
    [Fact]
    public async Task HistoryDatabaseOutageSpoolsAndAutoRecoversWithoutLoss()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-db-");
        using var monitor = new EnduranceMonitor(nameof(HistoryDatabaseOutageSpoolsAndAutoRecoversWithoutLoss), profile);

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
        var spool = new HistorySpool(historyRoot, lossLog: lossLog);

        // 故障注入用例使用有代表性的归档点规模（小型=200 点；回归冒烟 16 点），
        // 全量归档点数由 LongRunningAcquisitionTests 覆盖。
        var tagCount = profile.Scale == EnduranceScale.Regression ? 16 : Math.Min(profile.HistoryTags, 200);
        var device = new Device { Id = 1, Name = "HIST-SRC", Enabled = true, AreaId = Area.DefaultId };
        var tags = Enumerable.Range(1, tagCount).Select(i => new Tag
        {
            Id = i,
            DeviceId = 1,
            Name = $"H{i:D5}",
            Kind = TagKind.Physical,
            Area = TagArea.HoldingRegister,
            Address = i,
            DataType = TagDataType.Float,
            ArchiveMode = ArchiveMode.OnChange
        }).ToList();
        var snapshot = new EnduranceConfigSnapshot([device], tags);
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var writer = new HistoryWriterService(bus, cache, snapshot, store, options, spool,
            NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);

        var expected = new Dictionary<(int TagId, long Ts), double>();
        long nextTs = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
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

            // 正常写入基线
            PublishSamples(2);
            await EnduranceWait.UntilAsync(
                () => writer.Diagnostics() is { Accepted: var a, Stored: var st, Balanced: true } && a == expectedTotal && st == expectedTotal,
                TimeSpan.FromSeconds(20), "基线样本未写入历史库", monitor);

            var maxPublishMs = 0d;
            var cycles = profile.FaultCycles;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                var spoolBefore = spool.PendingSamples;
                var failuresBefore = faultFactory.FailedRequests;
                var dBefore = writer.Diagnostics();
                var cycleSamples = (long)tags.Count * 2;

                faultFactory.Fail = true;
                monitor.FaultInjected("database-outage");
                var publishWatch = Stopwatch.StartNew();
                PublishSamples(2);
                maxPublishMs = Math.Max(maxPublishMs, publishWatch.Elapsed.TotalMilliseconds);

                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        return d.Accepted == expectedTotal
                            && spool.PendingSamples >= spoolBefore + cycleSamples
                            && d.PendingMemoryRecords == 0
                            && d.DbWriteFailures > dBefore.DbWriteFailures;
                    },
                    TimeSpan.FromSeconds(30 + cycle * 2), $"第 {cycle + 1} 次数据库故障期间样本未进入 spool", monitor);

                var degraded = writer.Diagnostics();
                Assert.True(degraded.Degraded, "数据库不可用期间 HistoryWriter 未进入降级状态");
                Assert.True(degraded.Balanced, $"降级期间账目不平：{degraded}");
                Assert.Equal(0, degraded.Unaccounted);
                Assert.Equal(0, degraded.Lost);
                Assert.True(faultFactory.FailedRequests > failuresBefore, "未实际触发数据库写失败");
                monitor.FaultTraced("database-outage");

                var holdWatch = Stopwatch.StartNew();
                while (holdWatch.ElapsedMilliseconds < 60)
                {
                    await Task.Delay(20);
                    monitor.Beat();
                }

                faultFactory.Fail = false;
                var recoverWatch = Stopwatch.StartNew();
                await EnduranceWait.UntilAsync(
                    () =>
                    {
                        var d = writer.Diagnostics();
                        return spool.PendingSamples == 0
                            && d.Stored == expectedTotal
                            && d.Accepted == expectedTotal
                            && d.Balanced
                            && d.Unaccounted == 0
                            && !d.Degraded;
                    },
                    TimeSpan.FromSeconds(60 + cycle * 5), $"第 {cycle + 1} 次数据库恢复后未自动补写完成", monitor);
                monitor.Counter($"第 {cycle + 1} 次恢复补写耗时 ms", recoverWatch.ElapsedMilliseconds);
                Assert.True(writer.Diagnostics().Recoveries >= cycle + 1, "未观察到自动恢复计数");
            }

            var finalDiag = writer.Diagnostics();
            await EnduranceWait.WithTimeoutAsync(writer.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止历史写入器", monitor);

            // 核对真实 SQLite 中的持久化结果：逐条值一致、无重复、无缺失。
            var allTagIds = tags.Select(t => t.Id).ToArray();
            var series = await store.QueryRawAsync(allTagIds, nextTs - expectedTotal - 10, nextTs + 10, CancellationToken.None);
            var actual = new Dictionary<(int TagId, long Ts), double>();
            long duplicates = 0;
            foreach (var item in series)
                foreach (var point in item.Points)
                    if (!actual.TryAdd((item.TagId, point.Ts), point.Value)) duplicates++;

            long mismatches = 0;
            foreach (var (key, value) in expected)
                if (!actual.TryGetValue(key, out var persisted) || Math.Abs(persisted - value) > 1e-9) mismatches++;
            var lost = expected.Count - actual.Count + mismatches;

            Assert.True(File.Exists(realFactory.GetRawPath(2026, 12)), "真实 SQLite 历史库文件未生成");
            // 数据库不可用/恢复属于诊断事件（DatabaseFailure/RecoveryCompleted），不计入实际丢失样本。
            var lossSummary = lossLog.Summary();
            Assert.Equal(0, lossSummary.ActualLostSamples);
            Assert.True(lossSummary.DiagnosticEvents > 0, "数据库故障/恢复诊断事件未写入缺口日志");
            Assert.Equal(0, finalDiag.Lost);
            Assert.True(finalDiag.Balanced, $"结束账目不平：{finalDiag}");
            Assert.True(finalDiag.Recoveries >= cycles, $"自动恢复次数不足：{finalDiag.Recoveries}/{cycles}");

            monitor.Counter("归档点数", tags.Count);
            monitor.Counter("故障循环次数", cycles);
            monitor.Counter("预期/实际持久化样本", $"{expected.Count}/{actual.Count}");
            monitor.Counter("数据库写失败次数", faultFactory.FailedRequests);
            monitor.Counter("自动恢复次数", finalDiag.Recoveries);
            monitor.Counter("发布最大阻塞 ms", $"{maxPublishMs:F1}");
            monitor.Gate("数据库恢复", "自动完成", $"{finalDiag.Recoveries} 次自动恢复，最终 Degraded={finalDiag.Degraded}",
                finalDiag.Recoveries >= cycles && !finalDiag.Degraded);
            monitor.FinishAndAssert(unexpectedDataLoss: lost + duplicates, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await writer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }
}