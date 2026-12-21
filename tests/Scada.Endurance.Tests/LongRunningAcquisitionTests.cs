using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector;
using Scada.Collector.Simulation;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 长时间持续采集：按档位驱动多设备/多测点仿真采集、实时总线多客户端订阅与历史归档，
/// 验证持续运行期间数据流不断、无丢失、无异常退出/死锁，并采集 CPU、内存稳态与页面实时链路延迟 P95。
/// </summary>
public sealed class LongRunningAcquisitionTests
{
    [Fact]
    public async Task ContinuousAcquisitionStaysStableWithNoLossAndBoundedResources()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-acq-");
        using var monitor = new EnduranceMonitor(nameof(ContinuousAcquisitionStaysStableWithNoLossAndBoundedResources), profile);

        var settings = new ScadaSettings
        {
            LocalCollectionEnabled = true,
            CollectorWorkerStopGraceMs = 5_000,
            HistoryRoot = Path.Combine(temp.Path, "history"),
            ArchiveFlushIntervalMs = 50,
            ArchiveBatchSize = 256,
            ArchiveRetryBaseMs = 100,
            ArchiveRetryMaxMs = 500,
            ArchiveDrainBudgetMs = 500,
            HistoryMemoryMaxRecords = 200_000,
            HistoryMemoryMaxBytes = 128L * 1024 * 1024,
            HistorySpoolMaxBytes = 256L * 1024 * 1024
        };
        var options = Options.Create(settings);

        var tagsPerDevice = profile.TagsPerDevice;
        var devices = new List<Device>(profile.Devices);
        for (var d = 1; d <= profile.Devices; d++)
        {
            devices.Add(new Device
            {
                Id = d,
                Name = $"SIM-PLC-{d:D3}",
                Enabled = true,
                SimulationEnabled = true,
                Protocol = ProtocolType.ModbusTcp,
                PollIntervalMs = profile.PollIntervalMs,
                TimeoutMs = Math.Max(1_000, profile.PollIntervalMs * 2),
                AreaId = Area.DefaultId
            });
        }

        var tags = new List<Tag>(profile.EffectiveTagCount);
        for (var i = 0; i < profile.EffectiveTagCount; i++)
        {
            var deviceId = i / tagsPerDevice + 1;
            tags.Add(new Tag
            {
                Id = i + 1,
                DeviceId = deviceId,
                Name = $"T{i + 1:D6}",
                Kind = TagKind.Physical,
                Area = TagArea.HoldingRegister,
                Address = i % tagsPerDevice,
                DataType = TagDataType.Float,
                MinValue = 0,
                MaxValue = 100,
                ArchiveMode = i < Math.Min(profile.HistoryTags, profile.EffectiveTagCount) ? ArchiveMode.OnChange : ArchiveMode.None
            });
        }

        var snapshot = new EnduranceConfigSnapshot(devices, tags);
        var runtime = new SimulationRuntime();
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var alarmSink = new RecordingAlarmSink();
        var historyStore = new CountingHistoryStore();
        var lossLog = new HistoryLossLog();
        var spool = new HistorySpool(settings.HistoryRoot, lossLog: lossLog);

        var collector = new CollectorEngine(
            snapshot,
            new SimulationDriverFactory(runtime),
            new ReadPlanBuilder(),
            cache,
            bus,
            alarmSink,
            options,
            NullLogger<CollectorEngine>.Instance);
        var writer = new HistoryWriterService(
            bus, cache, snapshot, historyStore, options, spool,
            NullLogger<HistoryWriterService>.Instance, lossLog: lossLog);

        // 模拟 Web 客户端：订阅同一条 RealtimeBus UI 通道（Server 的 RealtimeHub 也从这里取数推送页面）。
        var stopClients = new CancellationTokenSource();
        var clientCounts = new long[profile.WebClients];
        var clientTasks = new List<Task>(profile.WebClients);
        for (var c = 0; c < profile.WebClients; c++)
        {
            var clientIndex = c;
            var reader = bus.Subscribe($"endurance-web-{clientIndex}", out var channel);
            var lastSequence = new Dictionary<int, long>();
            clientTasks.Add(Task.Run(async () =>
            {
                try
                {
                    await foreach (var value in channel.ReadAllAsync(stopClients.Token))
                    {
                        var count = Interlocked.Increment(ref clientCounts[clientIndex]);
                        if (value.Sequence is { } seq)
                        {
                            if (lastSequence.TryGetValue(value.TagId, out var last) && seq <= last)
                                monitor.TrackException(new InvalidOperationException($"测点 {value.TagId} 序列回退：{last} -> {seq}"), "realtime-subscriber");
                            lastSequence[value.TagId] = seq;
                        }
                        if (clientIndex == 0 && (count & 31) == 0)
                            monitor.RecordLatency(Math.Max(0, ScadaTime.NowMs() - value.Ts));
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    monitor.TrackException(ex, $"web-client-{clientIndex}");
                }
                finally
                {
                    reader.Dispose();
                }
            }, CancellationToken.None));
        }

        try
        {
            await writer.StartAsync(CancellationToken.None);
            await collector.StartAsync(CancellationToken.None);
            monitor.Beat();

            var deadline = Stopwatch.StartNew();
            var firstProgressAt = -1L;
            while (deadline.Elapsed < profile.Duration)
            {
                await Task.Delay(Math.Min(250, Math.Max(20, profile.PollIntervalMs)));
                monitor.CheckStall();
                var statuses = collector.GetStatuses();
                var allOnline = statuses.Count == profile.Devices && statuses.All(x => x.Online);
                if (allOnline && firstProgressAt < 0 && clientCounts.All(x => x > 0)) firstProgressAt = deadline.ElapsedMilliseconds;
                // 启动阶段允许短暂连接/首轮采集，之后要求所有设备持续在线且客户端持续收到新值。
                if (firstProgressAt >= 0 && deadline.ElapsedMilliseconds - firstProgressAt > Math.Max(3_000, profile.PollIntervalMs * 4))
                {
                    Assert.True(statuses.Count == profile.Devices && statuses.All(x => x.Online), $"运行中设备掉线：{string.Join(",", statuses.Where(x => !x.Online).Select(x => x.DeviceId))}");
                    Assert.True(clientCounts.All(x => x > 0), "运行中 Web 客户端未继续收到实时数据");
                }
            }

            var elapsedSeconds = deadline.Elapsed.TotalSeconds;
            Assert.True(firstProgressAt >= 0, "采集在运行窗口内未建立在线数据流");
            Assert.True(elapsedSeconds >= profile.Duration.TotalSeconds * 0.9, "连续运行窗口未达到档位时长");

            // 停采时采集器会按设计把测点标成 CommFailure 并触发设备离线报警，因此在线业务值与稳态无报警在停采前核对。
            Assert.Equal(0, alarmSink.Raised);
            var cacheValues = tags.Select(t => cache.Get(t.Id)).ToList();
            var allTagsHaveValues = cacheValues.All(v => v is not null && v.Quality == TagQuality.Good && v.Sequence is >= 2);
            if (!allTagsHaveValues)
            {
                var badTags = tags.Where((t, i) => cacheValues[i] is not { Quality: TagQuality.Good } v || v.Sequence is < 2).ToList();
                var sample = badTags.Take(5).Select(t => $"{t.Id}:{cacheValues[t.Id - 1]?.Quality}/{cacheValues[t.Id - 1]?.Sequence}");
                Assert.Fail($"存在未完成至少两轮刷新的测点：{badTags.Count}/{tags.Count} 个异常，样本 [{string.Join(", ", sample)}]");
            }

            await EnduranceWait.WithTimeoutAsync(collector.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(15), "停止采集引擎", monitor);
            await EnduranceWait.WithTimeoutAsync(writer.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(20), "停止历史写入器", monitor);
            stopClients.Cancel();
            await EnduranceWait.WithTimeoutAsync(Task.WhenAll(clientTasks), TimeSpan.FromSeconds(10), "关闭 Web 客户端订阅", monitor);

            var diagnostics = writer.Diagnostics();
            var minCount = clientCounts.Min();
            var maxCount = clientCounts.Max();
            var stored = historyStore.Written;
            var lost = diagnostics.Lost;
            var pending = diagnostics.PendingMemoryRecords + Math.Max(0, diagnostics.PendingSpoolRecords);

            Assert.True(minCount > 0 && minCount == maxCount, $"各 Web 客户端接收条数不一致：min={minCount}, max={maxCount}");
            Assert.Equal(0, bus.DroppedTotal);
            Assert.Equal(0, bus.HistoryRejected);
            Assert.Equal(0, historyStore.OutOfOrder);
            Assert.True(diagnostics.Balanced, $"历史写入账目不平：{diagnostics}");
            Assert.Equal(0, diagnostics.Lost);
            Assert.Equal(0, lossLog.Count);
            Assert.Equal(0, diagnostics.PendingMemoryRecords);
            Assert.True(diagnostics.Unaccounted == 0, $"历史归档出现未解释缺口：{diagnostics.Unaccounted}");
            Assert.True(stored > 0, "历史归档未写入任何样本");
            Assert.Equal(diagnostics.Accepted, stored + lost + pending);

            monitor.Counter("设备数量", profile.Devices);
            monitor.Counter("测点数", profile.EffectiveTagCount);
            monitor.Counter("Web 客户端数", profile.WebClients);
            monitor.Counter("归档测点数", Math.Min(profile.HistoryTags, profile.EffectiveTagCount));
            monitor.Counter("采集周期 ms", profile.PollIntervalMs);
            monitor.Counter("各客户端接收总数", string.Join("/", clientCounts));
            monitor.Counter("历史接收/落盘/丢失", $"{diagnostics.Accepted}/{stored}/{lost}");
            monitor.Counter("总线上限积压", bus.Backlog);
            monitor.FinishAndAssert(unexpectedDataLoss: lost + diagnostics.Unaccounted, duplicateControl: 0, requireLatency: true);
        }
        finally
        {
            stopClients.Cancel();
            try { await collector.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            try { await writer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            try { await Task.WhenAll(clientTasks).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            stopClients.Dispose();
        }
    }

    private sealed class SimulationDriverFactory(SimulationRuntime runtime) : IDeviceDriverFactory
    {
        public IDeviceDriver Create(Device device) => new SimulationDeviceDriver(runtime);
    }
}