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

public sealed class HistoryOutageResilienceTests
{
    [Fact]
    public async Task MemoryBufferCapsEvictByImportanceAndRecordExplicitLoss()
    {
        using var dir = new TempDir();
        var spoolPath = Path.Combine(dir.Path, "_spool");
        await File.WriteAllTextAsync(spoolPath, "blocked"); // 让暂存目录不可写（同名文件占位）
        var clock = new ManualClock(1_700_000_000_000);
        var store = new ScriptedStore { Fail = true };
        var bus = new RealtimeBus();
        var tags = new[]
        {
            new Tag { Id = 1, DeviceId = 1, Name = "normal", ArchiveMode = ArchiveMode.OnChange },
            new Tag { Id = 2, DeviceId = 2, Name = "critical-device", ArchiveMode = ArchiveMode.OnChange },
            new Tag { Id = 3, DeviceId = 1, Name = "critical-rule", ArchiveMode = ArchiveMode.OnChange }
        };
        var devices = new[]
        {
            new Device { Id = 1, Name = "d1", Enabled = true, Host = "127.0.0.1", Port = 502 },
            new Device { Id = 2, Name = "d2", Enabled = true, Host = "127.0.0.1", Port = 503, Critical = true }
        };
        var rules = new[]
        {
            new AlarmRule { Id = 1, TagId = 3, Enabled = true, Level = AlarmLevel.Critical }
        };
        var loss = new HistoryLossLog(Path.Combine(dir.Path, HistoryLossLog.FileName), () => 0);
        var settings = Options.Create(new ScadaSettings
        {
            HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10, ArchiveBatchSize = 100,
            HistoryMemoryMaxRecords = 3, HistoryMemoryMaxBytes = 64 * 1024,
            ArchiveRetryBaseMs = 1_000, ArchiveRetryMaxMs = 2_000
        });
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new TestSnapshot(devices, tags, rules), store,
            settings, new HistorySpool(dir.Path, lossLog: loss), NullLogger<HistoryWriterService>.Instance, lossLog: loss, clock: () => clock.Now);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(80); // 等写入循环完成订阅

            Publish(bus, clock, 1, 1);
            Publish(bus, clock, 1, 2);
            Publish(bus, clock, 1, 3);
            Publish(bus, clock, 2, 1);
            Publish(bus, clock, 3, 1);
            Publish(bus, clock, 1, 4);

            await WaitUntilAsync(() => writer.Diagnostics().Accepted == 6);
            await WaitUntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.Lost == 3 && d.PendingMemoryRecords == 3;
            });
            // 定时 Flush 会把批次短暂移出内存再放回；等本轮写入/暂存失败进入退避后再读取稳定诊断。
            await Task.Delay(60);
            var during = writer.Diagnostics();
            Assert.True(during.Degraded);
            Assert.Equal(6, during.Accepted);
            Assert.Equal(3, during.PendingMemoryRecords);
            Assert.Equal(3, during.PeakMemoryRecords);
            Assert.True(during.PeakMemoryRecords <= 3);
            Assert.True(during.PeakMemoryBytes <= settings.Value.HistoryMemoryMaxBytes);
            Assert.Equal(3, during.Lost);
            Assert.True(during.Balanced);
            Assert.Equal(0, during.Unaccounted);

            await WaitUntilAsync(() => loss.DetailedSnapshot().Sum(x => x.Count ?? 0) == 3);
            var losses = loss.DetailedSnapshot();
            Assert.Equal(3, losses.Sum(x => x.Count ?? 0));
            var mergedDetail = string.Join("；", losses.Select(x => x.Detail));
            Assert.Contains("淘汰最旧普通点以保留关键点", mergedDetail);
            Assert.Contains("内存缓冲满：淘汰最旧普通点", mergedDetail);
            Assert.All(losses, x => Assert.True(x.From <= x.To));

            // 恢复数据库：内存中应保留关键点与被留下的普通点，普通点新值已被明确丢弃。
            store.Fail = false;
            clock.Advance(10_000);
            await WaitUntilAsync(() => writer.Diagnostics().PendingMemoryRecords == 0 && writer.Diagnostics().Stored == 3);
            var after = writer.Diagnostics();
            Assert.Equal(3, after.Stored);
            Assert.True(after.Balanced);
            Assert.Equal(0, after.Unaccounted);
            Assert.Equal(0, after.PendingSpoolRecords);
            Assert.Equal(3, store.Written.Count);
            Assert.Contains(store.Written, x => x.TagId == 1 && x.Value == 4);
            Assert.Contains(store.Written, x => x.TagId == 2 && x.Value == 1);
            Assert.Contains(store.Written, x => x.TagId == 3 && x.Value == 1);
            Assert.Equal(3, loss.DetailedSnapshot().Sum(x => x.Count ?? 0));
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public async Task ThirtyMinuteOutageKeepsMemoryBoundedBacksOffAndReconcilesAfterRecovery()
    {
        using var dir = new TempDir();
        // 暂存目录用同名文件占位，使暂存始终不可写。
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "_spool"), "blocked");
        var start = 1_700_000_000_000L;
        var clock = new ManualClock(start);
        var store = new ScriptedStore { Fail = true };
        var bus = new RealtimeBus();
        var tags = new[]
        {
            new Tag { Id = 1, DeviceId = 1, Name = "normal", ArchiveMode = ArchiveMode.OnChange },
            new Tag { Id = 2, DeviceId = 2, Name = "critical", ArchiveMode = ArchiveMode.OnChange }
        };
        var devices = new[]
        {
            new Device { Id = 1, Name = "d1", Enabled = true, Host = "127.0.0.1", Port = 502 },
            new Device { Id = 2, Name = "d2", Enabled = true, Host = "127.0.0.1", Port = 503, Critical = true }
        };
        var loss = new HistoryLossLog(Path.Combine(dir.Path, HistoryLossLog.FileName), () => 0);
        var settings = Options.Create(new ScadaSettings
        {
            HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10, ArchiveBatchSize = 50,
            HistoryMemoryMaxRecords = 500, HistoryMemoryMaxBytes = 64 * 1024,
            ArchiveRetryBaseMs = 1_000, ArchiveRetryMaxMs = 30_000, ArchiveDrainBudgetMs = 50
        });
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new TestSnapshot(devices, tags), store,
            settings, new HistorySpool(dir.Path, lossLog: loss), NullLogger<HistoryWriterService>.Instance, lossLog: loss, clock: () => clock.Now);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(80); // 等写入循环订阅历史通道
            long published = 0;
            var publishMaxMs = 0d;
            const int steps = 180; // 30 分钟，每步 10 秒
            const int perStep = 10;
            for (var step = 0; step < steps; step++)
            {
                clock.Advance(10_000);
                for (var i = 0; i < perStep; i++)
                {
                    var tagId = (i % 2) + 1;
                    var value = (step * perStep + i + 1) % 1000 + 1;
                    var sw = Stopwatch.StartNew();
                    bus.Publish(new TagValue(tagId, value, TagQuality.Good, clock.Now, 0));
                    sw.Stop();
                    if (sw.Elapsed.TotalMilliseconds > publishMaxMs) publishMaxMs = sw.Elapsed.TotalMilliseconds;
                    published++;
                }
                await WaitUntilAsync(() => writer.Diagnostics().Accepted == published, timeoutMs: 5_000);
                await Task.Delay(12); // 给写入循环一个真实 tick 观察假时钟推进后的退避与重试时机
            }

            await Task.Delay(40);
            var d = writer.Diagnostics();
            Console.WriteLine($"[30min-outage] accepted={d.Accepted} stored={d.Stored} pendingMem={d.PendingMemoryRecords} pendingSpool={d.PendingSpoolRecords} lost={d.Lost} peakRecords={d.PeakMemoryRecords} peakBytes={d.PeakMemoryBytes} retries={d.RetryAttempts} maxRetriesPerMinute={d.MaxRetryAttemptsPerMinute} publishMaxMs={publishMaxMs:F3}");
            Assert.True(d.Degraded);
            Assert.Equal(published, d.Accepted);
            Assert.Equal(0, d.Stored);
            Assert.True(d.PeakMemoryRecords <= 500, $"内存峰值超限：{d.PeakMemoryRecords}");
            Assert.True(d.PeakMemoryBytes <= 64 * 1024, $"内存字节峰值超限：{d.PeakMemoryBytes}");
            Assert.True(d.PendingMemoryRecords <= 500);
            Assert.True(d.PendingMemoryRecords > 0, "退避期间应保留当前内存批次");
            Assert.Equal(0, d.PendingSpoolRecords);
            Assert.True(d.Lost > 0, "持续双写失败超过内存上限后应有明确损失记录");
            Assert.True(d.Balanced);
            Assert.Equal(0, d.Unaccounted);
            Assert.Equal(d.Accepted, d.Stored + d.PendingMemoryRecords + d.PendingSpoolRecords + d.Lost);
            Assert.True(d.RetryAttempts > 0, "应观察到失败重试");
            Assert.True(d.MaxRetryAttemptsPerMinute <= 8, $"每分钟重试次数过高：{d.MaxRetryAttemptsPerMinute}");
            Assert.True(publishMaxMs < 250, $"采集发布被历史写入阻塞：{publishMaxMs:F1} ms");

            var losses = loss.DetailedSnapshot().Where(x => HistoryLossLog.IsActualLossKind(x.Kind)).ToArray();
            Assert.NotEmpty(losses);
            Assert.Equal(d.Lost, losses.Sum(x => x.Count ?? 0));
            Assert.All(losses, x =>
            {
                Assert.True(x.Count > 0);
                Assert.True(x.From <= x.To);
                Assert.InRange(x.From, start, clock.Now + 1);
                Assert.InRange(x.To, start, clock.Now + 1);
                Assert.False(string.IsNullOrWhiteSpace(x.Detail));
                Assert.Equal(HistoryGapKind.SpoolDropped, x.Kind);
            });
            Assert.Contains(losses, x => x.Detail!.Contains("内存缓冲满"));
            Assert.Equal(0, d.SpoolDroppedBatches);

            // 恢复：数据库可写（暂存仍不可写也能直接落库），推进时钟越过最大退避。
            store.Fail = false;
            var restoreWatch = Stopwatch.StartNew();
            clock.Advance(60_000);
            await WaitUntilAsync(() =>
            {
                var x = writer.Diagnostics();
                return x.PendingMemoryRecords == 0 && x.PendingSpoolRecords == 0 && x.Recoveries >= 1;
            }, timeoutMs: 5_000);
            restoreWatch.Stop();
            var recovered = writer.Diagnostics();
            Console.WriteLine($"[30min-outage] recoveryWallMs={restoreWatch.Elapsed.TotalMilliseconds:F1} stored={recovered.Stored} lost={recovered.Lost} recoveryDurationMs={recovered.LastRecoveryDurationMs}");
            Assert.True(recovered.Balanced);
            Assert.Equal(0, recovered.Unaccounted);
            Assert.Equal(recovered.Accepted, recovered.Stored + recovered.Lost);
            Assert.Equal(recovered.Stored, store.Written.Count);
            Assert.True(recovered.LastRecoveryDurationMs >= 1_700_000);
            Assert.True(restoreWatch.Elapsed.TotalMilliseconds < 3_000, $"恢复耗时过长：{restoreWatch.Elapsed.TotalMilliseconds:F0} ms");
            var finalLoss = loss.DetailedSnapshot().Sum(x => x.Count ?? 0);
            Assert.Equal(recovered.Lost, finalLoss);
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public async Task BlockedHistoryStoreForThirtySecondsDoesNotBlockPublishAndDrainsAfterRecovery()
    {
        using var dir = new TempDir();
        var start = 1_700_000_000_000L;
        var clock = new ManualClock(start);
        var store = new BlockingStore();
        // 小容量总线模拟真实背压：历史队列 200、缺口队列 20，发布方默认不等待。
        using var bus = new RealtimeBus(new RealtimeBusCapacities(Subscriber: 500, History: 200, HistoryGap: 20, EdgeJournal: 1_024, HistoryDeferral: 0));
        var tags = new[] { new Tag { Id = 1, DeviceId = 1, Name = "p", ArchiveMode = ArchiveMode.OnChange } };
        var devices = new[] { new Device { Id = 1, Name = "d1", Enabled = true, Host = "127.0.0.1", Port = 502 } };
        var settings = Options.Create(new ScadaSettings
        {
            HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10, ArchiveBatchSize = 20,
            ArchiveRetryBaseMs = 1_000, ArchiveRetryMaxMs = 30_000, ArchiveDrainBudgetMs = 50
        });
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new TestSnapshot(devices, tags), store,
            settings, new HistorySpool(dir.Path), NullLogger<HistoryWriterService>.Instance, clock: () => clock.Now);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(80); // 等写入循环订阅历史通道
            for (var i = 0; i < 20; i++)
            {
                clock.Advance(20);
                bus.Publish(new TagValue(1, i + 1, TagQuality.Good, clock.Now, 0));
            }
            // 写入循环达到批大小后进入数据库写入，并被 BlockingStore 卡住。
            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

            // 数据库阻塞 30 秒期间持续采集：发布方不得被历史写入拖住，积压只留在历史通道里。
            var blockedAt = clock.Now;
            var publishMaxMs = 0d;
            for (var i = 0; i < 600; i++)
            {
                if (i % 20 == 0) clock.Advance(1_000); // 30 次推进 = 30 秒
                var sw = Stopwatch.StartNew();
                bus.Publish(new TagValue(1, 1_000 + i, TagQuality.Good, clock.Now, 0));
                sw.Stop();
                if (sw.Elapsed.TotalMilliseconds > publishMaxMs) publishMaxMs = sw.Elapsed.TotalMilliseconds;
            }
            Assert.Equal(30_000, clock.Now - blockedAt);
            Assert.True(publishMaxMs < 100, $"历史数据库阻塞期间发布被拖慢：{publishMaxMs:F1} ms");

            var blockedMetrics = bus.LaneMetrics(RealtimeLane.History);
            Assert.True(blockedMetrics.Depth <= blockedMetrics.Capacity);
            Assert.Equal(600 - 200, bus.HistoryRejected); // 200 条进历史队列，其余 400 条明确拒收
            Assert.Equal(20, blockedMetrics.Depth - 200); // 20 条缺口标记进入缺口队列，剩余 380 条缺口标记也计数
            Assert.Equal(380, bus.HistoryGapRejected);
            Assert.Equal(600 - 200 + 380, blockedMetrics.Rejected);
            Assert.Equal(RealtimeCapacityLevel.Critical, blockedMetrics.CapacityLevel);

            // 解除阻塞：积压逐步下降并清空，已写入的 20 + 200 条全部落库，拒收部分保持可对账。
            store.Release();
            await WaitUntilAsync(() => bus.LaneMetrics(RealtimeLane.History).Depth == 0, timeoutMs: 5_000);
            await WaitUntilAsync(() =>
            {
                var d = writer.Diagnostics();
                return d.PendingMemoryRecords == 0 && d.PendingSpoolRecords == 0 && d.Stored >= 220;
            }, timeoutMs: 5_000);
            var recovered = writer.Diagnostics();
            // 220 条原始样本 + 20 条 Uncertain 缺口标记（历史侧按原逻辑归档以保留数据断点）。
            Assert.Equal(240, recovered.Stored);
            Assert.Equal(0, recovered.PendingMemoryRecords);
            Assert.True(recovered.Balanced);
            Assert.Equal(0, recovered.Unaccounted);
            Assert.Equal(240, store.Written.Count);
            Assert.Equal(0, bus.LaneMetrics(RealtimeLane.History).Depth);
        }
        finally
        {
            store.Release();
            await writer.StopAsync(default);
        }
    }

    [Fact]
    public async Task DrainBudgetStopsBetweenBatchesWithoutFailure()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path);
        for (var i = 1; i <= 6; i++)
            await spool.AppendAsync([new HistoryValue(1, i * 1000, i, TagQuality.Good)], default);

        var written = new List<int>();
        await spool.DrainAsync(async batch =>
        {
            await Task.Delay(40);
            written.AddRange(batch.Select(x => (int)x.Value));
        }, default, TimeSpan.FromMilliseconds(70));

        Assert.InRange(written.Count, 1, 5);
        Assert.True(spool.PendingBytes > 0, "预算到点后应把剩余批次留在磁盘");
        Assert.True(spool.PendingSamples > 0);

        await spool.DrainAsync(batch => { written.AddRange(batch.Select(x => (int)x.Value)); return Task.CompletedTask; }, default);
        Assert.Equal(Enumerable.Range(1, 6), written);
        Assert.Equal(0, spool.PendingBytes);
        Assert.Equal(0, spool.PendingSamples);
    }

    [Fact]
    public async Task WriterLimitsSingleDrainAndKeepsServingNewSamples()
    {
        using var dir = new TempDir();
        var spool = new HistorySpool(dir.Path);
        for (var i = 1; i <= 10; i++)
            await spool.AppendAsync([new HistoryValue(1, i * 1000, i, TagQuality.Good)], default);
        var store = new ScriptedStore { DelayMs = 25 };
        var settings = Options.Create(new ScadaSettings
        {
            HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10, ArchiveBatchSize = 5,
            ArchiveDrainBudgetMs = 60, ArchiveRetryBaseMs = 100, ArchiveRetryMaxMs = 200
        });
        var tag = new Tag { Id = 1, ArchiveMode = ArchiveMode.OnChange };
        using var writer = new HistoryWriterService(new RealtimeBus(), new RealtimeCache(), new TestSnapshot([], [tag]), store,
            settings, spool, NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default);
        try
        {
            await WaitUntilAsync(() => writer.Diagnostics().Stored >= 1 || writer.Diagnostics().DrainBudgetStops >= 1);
            await WaitUntilAsync(() => writer.Diagnostics().DrainBudgetStops >= 1, timeoutMs: 5_000);
            Assert.True(writer.Diagnostics().DrainBudgetStops >= 1);
            // Stored 在批次写库回调内先递增，分段删除/暂存计数清零稍后完成；等待两者都收口后再断言，避免调度抖动。
            await WaitUntilAsync(() => writer.Diagnostics().Stored == 10 && spool.PendingBytes == 0, timeoutMs: 10_000);
            Assert.Equal(Enumerable.Range(1, 10), store.Written.Where(x => x.TagId == 1).Select(x => (int)x.Value).Take(10));
            Assert.Equal(0, spool.PendingBytes);
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public async Task PendingHistoryWaitTaskIsReusedWhileIdle()
    {
        using var dir = new TempDir();
        var reader = new CountingReader(Channel.CreateUnbounded<TagValue>().Reader);
        var bus = new CountingBus(reader);
        var settings = Options.Create(new ScadaSettings { HistoryRoot = dir.Path, ArchiveFlushIntervalMs = 10 });
        using var writer = new HistoryWriterService(bus, new RealtimeCache(), new TestSnapshot([], []), new ScriptedStore(),
            settings, new HistorySpool(dir.Path), NullLogger<HistoryWriterService>.Instance);
        await writer.StartAsync(default);
        try
        {
            await Task.Delay(350);
            // 旧的每轮新建 WaitToReadAsync 写法在 10ms tick 下会产生几十次等待；复用未完成任务后应接近 1 次。
            Assert.InRange(reader.WaitCalls, 1, 3);
        }
        finally { await writer.StopAsync(default); }
    }

    [Fact]
    public async Task LossLogKeepsWindowsWhenUnwritableAndPersistsCountsAfterRecovery()
    {
        using var dir = new TempDir();
        var blocked = Path.Combine(dir.Path, "history-as-file");
        await File.WriteAllTextAsync(blocked, "x");
        var logPath = Path.Combine(blocked, HistoryLossLog.FileName);
        var log = new HistoryLossLog(logPath, () => 0);
        log.Record(HistoryGapKind.SpoolDropped, 1_000, 2_000, detail: "内存缓冲满：淘汰最旧普通点，共 5 条", count: 5);
        log.Record(HistoryGapKind.Rejected, 1_500, 2_500, detail: "总线拒收 2 条", count: 2);

        Assert.True(log.PersistFailures >= 1);
        Assert.True(log.PersistPending);
        var windows = log.DetailedSnapshot();
        Assert.Equal(2, windows.Count);
        Assert.Contains(windows, x => x.Count == 5 && x.From == 1_000 && x.To == 2_000 && x.Detail!.Contains("淘汰最旧普通点"));
        Assert.Contains(windows, x => x.Count == 2 && x.From == 1_500 && x.To == 2_500);

        // 目录恢复可写后补写，并能从磁盘读回点数。
        File.Delete(blocked);
        Directory.CreateDirectory(blocked);
        log.RetryPersist();
        Assert.False(log.PersistPending);
        var reloaded = new HistoryLossLog(logPath, () => 0);
        var persisted = reloaded.DetailedSnapshot();
        Assert.Equal(2, persisted.Count);
        Assert.Contains(persisted, x => x.Count == 5 && x.Detail!.Contains("淘汰最旧普通点"));
        Assert.Contains(persisted, x => x.Count == 2);
    }

    private static void Publish(RealtimeBus bus, ManualClock clock, int tagId, double value) =>
        bus.Publish(new TagValue(tagId, value, TagQuality.Good, clock.Now, 0));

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

    private sealed class TestSnapshot(IReadOnlyList<Device> devices, IReadOnlyList<Tag> tags, IReadOnlyList<AlarmRule>? rules = null) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices => devices;
        public IReadOnlyList<Tag> Tags => tags;
        public IReadOnlyList<AlarmRule> AlarmRules { get; } = rules ?? [];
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

    private sealed class ScriptedStore : IHistoryStore
    {
        private volatile bool _fail;
        private int _failures;
        public bool Fail { get => _fail; set { if (_fail && !value) Interlocked.Increment(ref _recoveries); _fail = value; } }
        public int Failures => Volatile.Read(ref _failures);
        public int RecoveryCount => Volatile.Read(ref _recoveries);
        private int _recoveries;
        public int DelayMs { get; init; }
        public ConcurrentQueue<HistoryValue> Written { get; } = new();

        public async Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            if (DelayMs > 0) await Task.Delay(DelayMs, cancellationToken);
            if (Fail)
            {
                Interlocked.Increment(ref _failures);
                throw new IOException("history db unavailable");
            }
            foreach (var value in values) Written.Enqueue(value);
        }

        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }

    // 模拟"数据库阻塞 30 秒"：WriteRawAsync 一直等待 Release，期间不抛异常也不返回。
    private sealed class BlockingStore : IHistoryStore
    {
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<HistoryValue> Written { get; } = new();

        public void Release() => _release.TrySetResult(true);

        public async Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(true);
            await _release.Task.WaitAsync(cancellationToken);
            foreach (var value in values) Written.Enqueue(value);
        }

        public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HistorySeries>>([]);
        public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregateValue>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
        public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    }

    private sealed class CountingReader(ChannelReader<TagValue> inner) : ChannelReader<TagValue>
    {
        private int _waitCalls;
        public int WaitCalls => Volatile.Read(ref _waitCalls);
        public override bool CanCount => inner.CanCount;
        public override int Count => inner.Count;
        public override bool TryPeek(out TagValue item) => inner.TryPeek(out item!);
        public override bool TryRead(out TagValue item) => inner.TryRead(out item!);
        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _waitCalls);
            return inner.WaitToReadAsync(cancellationToken);
        }
        public override ValueTask<TagValue> ReadAsync(CancellationToken cancellationToken = default) => inner.ReadAsync(cancellationToken);
    }

    private sealed class CountingBus(CountingReader history) : IRealtimeBus
    {
        public int Backlog => 0;
        public long DroppedTotal => 0;
        public void Publish(TagValue value) { }
        public ChannelReader<TagValue> Subscribe() => Channel.CreateUnbounded<TagValue>().Reader;
        public ChannelReader<TagValue> SubscribeHistory() => history;
        public ChannelReader<TagValue> SubscribeHistoryGaps() => Channel.CreateUnbounded<TagValue>().Reader;
    }
}
