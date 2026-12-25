using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 报警洪水长时耐久：按档位持续多轮多区域报警风暴，验证洪水抑制只压制低等级报警、
/// 关键报警全部正常发声、首出正确、全部恢复后数据库记录完整且无异常/死锁、内存与延迟受控。
/// </summary>
public sealed class AlarmFloodEnduranceTests
{
    [Fact]
    public async Task RepeatedAlarmFloodSuppressesLowLevelKeepsCriticalAndStaysBounded()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-alarm-");
        using var monitor = new EnduranceMonitor(nameof(RepeatedAlarmFloodSuppressesLowLevelKeepsCriticalAndStaysBounded), profile);

        await using var configConnection = EnduranceSqlite.OpenInMemory();
        var configFactory = new ConfigFactory(configConnection);
        await using (var db = configFactory.CreateDbContext()) await db.Database.EnsureCreatedAsync();

        var runtimePath = Path.Combine(temp.Path, "runtime.db");
        var runtimeFactory = new RuntimeFactory(runtimePath);
        await using (var db = runtimeFactory.CreateDbContext()) await db.Database.MigrateAsync();

        const int areas = 4;
        var rulesPerArea = profile.FloodRulesPerArea;
        var criticalPerArea = Math.Max(1, rulesPerArea / 5);
        var warningPerArea = rulesPerArea - 1 - criticalPerArea;

        var deviceList = new List<Device>();
        var tagList = new List<Tag>();
        var ruleList = new List<AlarmRule>();
        var tagId = 0;
        var ruleId = 0;
        for (var area = 1; area <= areas; area++)
        {
            deviceList.Add(new Device { Id = area, Name = $"AREA-{area}-PLC", AreaId = area, Enabled = true, PollIntervalMs = 1000 });
            for (var r = 0; r < rulesPerArea; r++)
            {
                tagId++;
                tagList.Add(new Tag { Id = tagId, DeviceId = area, Name = $"A{area}-T{r}", Kind = TagKind.Physical });
                var level = r == 0 ? AlarmLevel.Info : r <= warningPerArea ? AlarmLevel.Warning : AlarmLevel.Critical;
                ruleList.Add(new AlarmRule { Id = ++ruleId, TagId = tagId, Type = AlarmRuleType.High, Threshold = 50, Level = level, Enabled = true });
            }
        }
        var areaList = Enumerable.Range(1, areas).Select(id => new Area { Id = id, Name = $"区域{id}" }).ToList();
        var snapshot = new EnduranceConfigSnapshot(deviceList, tagList, ruleList, areaList);

        var settings = new ScadaSettings
        {
            AlarmFloodThreshold = 3,
            AlarmFloodAutoSuppress = true,
            AlarmFloodFirstOut = true,
            AlarmFloodSuppressMaxLevel = AlarmLevel.Warning,
            AlarmChatterCount = 0
        };
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var notifier = new FloodNotifier(monitor);
        using var engine = new AlarmEngine(bus, snapshot, cache, configFactory, runtimeFactory, notifier,
            NullLogger<AlarmEngine>.Instance, options: Options.Create(settings), floodGuard: new AlarmFloodGuard(settings));

        var totalRounds = profile.FloodRounds;
        var totalAlarms = (long)areas * rulesPerArea * totalRounds;
        var totalCritical = (long)areas * criticalPerArea * totalRounds;
        long ts = ScadaTime.NowMs();

        void PublishArea(int area, double value)
        {
            foreach (var rule in ruleList.Where(x => x.TagId > (area - 1) * rulesPerArea && x.TagId <= area * rulesPerArea))
            {
                var sampleTs = ++ts;
                var tagValue = new TagValue(rule.TagId, value, TagQuality.Good, sampleTs);
                cache.Set(tagValue);
                bus.Publish(tagValue);
            }
        }

        try
        {
            await engine.StartAsync(CancellationToken.None);
            // 必须在引擎完成边沿游标初始化后再发布，否则首批样本会被当成启动前历史跳过，
            // 之后由缓存重评测时时间戳变成墙钟时间，甚至打乱同批洪水首出判定。
            await EnduranceWait.UntilAsync(() => bus.Subscriptions.Any(x => x.Lane == "Alarm"),
                TimeSpan.FromSeconds(10), "报警引擎未订阅报警通道", monitor);
            for (var round = 0; round < totalRounds; round++)
            {
                monitor.CheckStall();
                for (var area = 1; area <= areas; area++)
                {
                    var expectedRaise = (long)(round * areas + area) * rulesPerArea;
                    PublishArea(area, 60);
                    await notifier.WaitForAsync(x => x.Raises >= expectedRaise, TimeSpan.FromSeconds(30), $"第 {round + 1} 轮区域 {area} 报警未全部推送", monitor);

                    var expectedRecover = expectedRaise;
                    PublishArea(area, 0);
                    await notifier.WaitForAsync(x => x.Recovers >= expectedRecover, TimeSpan.FromSeconds(30), $"第 {round + 1} 轮区域 {area} 报警未全部恢复", monitor);
                }
            }

            await EnduranceWait.WithTimeoutAsync(engine.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(20), "停止报警引擎", monitor);

            await using var check = runtimeFactory.CreateDbContext();
            var alarms = await check.AlarmEvents.AsNoTracking().ToListAsync();
            // 新报警状态机在进入洪水时额外产生“洪水系统级告警”（RuleId/DeviceId/TagId 为空），
            // 规则报警数量与关键报警丢失口径只统计规则驱动事件，系统级告警单独核对闭环。
            var ruleAlarms = alarms.Where(x => x.RuleId != null).ToList();
            var floodSystemAlarms = alarms.Where(x => x.RuleId == null && x.FloodAreaId != null).ToList();
            var criticalDb = ruleAlarms.Where(x => x.Level == AlarmLevel.Critical).ToList();
            var firstOutCount = alarms.Count(x => x.FirstOut);
            var openCount = ruleAlarms.Count(x => x.EndTs == null);
            var openFloodSystemCount = floodSystemAlarms.Count(x => x.EndTs == null);
            var suppressNotifications = notifier.SuppressLevels.ToArray();
            var suppressedWarnings = suppressNotifications.Count(x => x <= AlarmLevel.Warning);
            var suppressedCritical = suppressNotifications.Count(x => x > AlarmLevel.Warning);
            var criticalLoss = Math.Max(0, totalCritical - criticalDb.Count) + suppressedCritical;

            Assert.Equal(totalAlarms, ruleAlarms.Count);
            Assert.True(floodSystemAlarms.Count > 0 && floodSystemAlarms.Count <= areas,
                $"洪水系统级告警数量异常：{floodSystemAlarms.Count}（区域 {areas}）");
            Assert.Equal(totalCritical, criticalDb.Count);
            Assert.Equal(0, openCount);
            Assert.True(suppressedWarnings > 0, "洪水抑制未实际触发");
            Assert.Equal(0, suppressedCritical);
            Assert.True(firstOutCount >= areas, $"首出记录不足：{firstOutCount}");
            Assert.Equal(totalAlarms, notifier.Raises);
            Assert.Equal(totalAlarms, notifier.Recovers);

            monitor.Counter("区域数", areas);
            monitor.Counter("每区域规则数", rulesPerArea);
            monitor.Counter("洪水轮次", totalRounds);
            monitor.Counter("报警事件总数", ruleAlarms.Count);
            monitor.Counter("洪水系统级告警数", floodSystemAlarms.Count);
            monitor.Counter("未关闭洪水系统级告警数", openFloodSystemCount);
            monitor.Counter("关键报警数", criticalDb.Count);
            monitor.Counter("关键报警丢失", criticalLoss);
            monitor.Counter("洪水抑制低等级报警通知数", suppressedWarnings);
            monitor.Counter("洪水抑制关键报警通知数", suppressedCritical);
            monitor.Counter("首出报警记录数", firstOutCount);
            monitor.Gate("关键报警丢失", "0 条", $"{criticalLoss} 条（应产生 {totalCritical}，落库 {criticalDb.Count}，被抑制 {suppressedCritical}）", criticalLoss == 0);
            monitor.Gate("洪水抑制", "仅抑制 ≤Warning，关键报警全部发声", $"抑制低等级 {suppressedWarnings}，关键被抑制 {suppressedCritical}", suppressedWarnings > 0 && suppressedCritical == 0);
            monitor.Gate("报警恢复", "全部闭环", $"未恢复 {openCount}", openCount == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: (int)Math.Abs(ruleAlarms.Count - totalAlarms), duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await engine.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    /// <summary>
    /// 验收：10 秒内产生 1000 条报警不崩溃、全部应记录事件可追溯（事件 + raise 活动一一对应）、
    /// 洪水分析保留全部原始报警（关键报警不被聚合隐藏）、聚合不会自动确认原始报警。
    /// </summary>
    [Fact]
    public async Task ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis), profile);

        await using var configConnection = EnduranceSqlite.OpenInMemory();
        var configFactory = new ConfigFactory(configConnection);
        await using (var db = configFactory.CreateDbContext()) await db.Database.EnsureCreatedAsync();

        // 共享内存运行库：避免每条报警都新建文件连接，真实反映引擎在高频写入下的吞吐。
        await using var runtimeConnection = EnduranceSqlite.OpenInMemory();
        var runtimeFactory = new RuntimeFactory(runtimeConnection);
        await using (var db = runtimeFactory.CreateDbContext()) await db.Database.EnsureCreatedAsync();

        const int deviceCount = 10;
        const int rulesPerDevice = 100;
        const int totalAlarms = deviceCount * rulesPerDevice; // 1000 条报警

        var deviceList = Enumerable.Range(1, deviceCount)
            .Select(i => new Device { Id = i, Name = $"PLC-{i}", AreaId = 1, Enabled = true, PollIntervalMs = 1000 }).ToList();
        var tagList = new List<Tag>();
        var ruleList = new List<AlarmRule>();
        var tagId = 0;
        var ruleId = 0;
        for (var device = 1; device <= deviceCount; device++)
        {
            for (var r = 1; r <= rulesPerDevice; r++)
            {
                tagList.Add(new Tag { Id = ++tagId, DeviceId = device, Name = $"D{device}-T{r}", Kind = TagKind.Physical });
                var level = r % 10 == 0 ? AlarmLevel.Critical : AlarmLevel.Warning;
                ruleList.Add(new AlarmRule
                {
                    Id = ++ruleId, TagId = tagId, Type = AlarmRuleType.High, Threshold = 50, Level = level, Enabled = true,
                    Message = level == AlarmLevel.Critical ? $"D{device}-关键报警-{r}" : $"D{device}-报警-{r}"
                });
            }
        }
        var areaList = new List<Area> { new() { Id = 1, Name = "一车间" } };
        var snapshot = new EnduranceConfigSnapshot(deviceList, tagList, ruleList, areaList);

        var settings = new ScadaSettings
        {
            AlarmFloodThreshold = 5,
            AlarmFloodAutoSuppress = true,
            AlarmFloodFirstOut = true,
            AlarmFloodSuppressMaxLevel = AlarmLevel.Warning,
            AlarmChatterCount = 0
        };
        var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var notifier = new FloodNotifier(monitor);
        using var engine = new AlarmEngine(bus, snapshot, cache, configFactory, runtimeFactory, notifier,
            NullLogger<AlarmEngine>.Instance, options: Options.Create(settings), floodGuard: new AlarmFloodGuard(settings));

        var elapsed = TimeSpan.Zero;
        try
        {
            await engine.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(() => bus.Subscriptions.Any(x => x.Lane == "Alarm"),
                TimeSpan.FromSeconds(10), "报警引擎未订阅报警通道", monitor);
            var stopwatch = Stopwatch.StartNew();
            var sampleTs = ScadaTime.NowMs();
            foreach (var rule in ruleList)
            {
                var tagValue = new TagValue(rule.TagId, 60, TagQuality.Good, ++sampleTs);
                cache.Set(tagValue);
                bus.Publish(tagValue);
            }
            await notifier.WaitForAsync(x => x.Raises >= totalAlarms, TimeSpan.FromSeconds(15),
                "10 秒内产生 1000 条报警未完成", monitor);
            stopwatch.Stop();
            elapsed = stopwatch.Elapsed;
            Assert.True(elapsed <= TimeSpan.FromSeconds(10), $"1000 条报警产生耗时 {elapsed.TotalSeconds:F2}s，超过 10s 验收线");

            await EnduranceWait.WithTimeoutAsync(engine.StopAsync(CancellationToken.None), TimeSpan.FromSeconds(20), "停止报警引擎", monitor);

            await using var check = runtimeFactory.CreateDbContext();
            var alarms = await check.AlarmEvents.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            var ruleAlarms = alarms.Where(x => x.RuleId != null).ToList();
            var floodSystemAlarms = alarms.Where(x => x.RuleId == null && x.FloodAreaId != null).ToList();
            Assert.Equal(totalAlarms, ruleAlarms.Count);
            Assert.True(floodSystemAlarms.Count > 0, "1000 条报警触发洪水后未产生系统级洪水告警");
            Assert.Equal((long)totalAlarms, notifier.Raises);
            Assert.Equal(0, alarms.Count(x => x.AckTs != null));
            var expectedCritical = ruleList.Count(x => x.Level == AlarmLevel.Critical);
            var actualCritical = ruleAlarms.Count(x => x.Level == AlarmLevel.Critical && !x.Suppressed);
            var criticalLoss = Math.Max(0, expectedCritical - actualCritical);

            // 所有应记录报警均可追溯：每条报警都有一条同编号的 raise 活动记录，且事件与活动一一对应。
            var raiseActivities = await check.AlarmActivities.AsNoTracking()
                .Where(x => x.Action == "raise").OrderBy(x => x.AlarmEventId).ToListAsync();
            var alarmIds = alarms.Select(x => (long)x.Id).ToHashSet();
            var ruleAlarmIds = ruleAlarms.Select(x => (long)x.Id).ToHashSet();
            var ruleRaiseActivities = raiseActivities.Where(x => ruleAlarmIds.Contains(x.AlarmEventId)).ToList();
            Assert.Equal(totalAlarms, ruleRaiseActivities.Count);
            Assert.Equal(ruleAlarms.Select(x => (long)x.Id).ToArray(), ruleRaiseActivities.Select(x => (long)x.AlarmEventId).ToArray());
            Assert.Equal(alarms.Count, raiseActivities.Count);
            Assert.All(raiseActivities, x => Assert.Contains(x.AlarmEventId, alarmIds));

            Assert.True(notifier.Suppresses > 0, "洪水抑制未实际触发");
            Assert.True(ruleAlarms.Any(x => x.Level == AlarmLevel.Critical && !x.Suppressed), "关键报警不应被隐藏");

            // 洪水/根因分析：1000 条原始报警全部进入分析结果，关键报警全部保留，无自动确认。
            var deviceDict = deviceList.ToDictionary(d => d.Id, d => new AlarmFloodDevice(d.Id, d.Name, d.AreaId));
            var dependencies = Enumerable.Range(1, deviceCount - 1)
                .Select(i => new AlarmFloodDependency(i, i, i + 1, "产线", "", true)).ToList();
            var now = ScadaTime.NowMs();
            var analysis = AlarmFloodAnalyzer.Analyze(new AlarmFloodAnalyzerInput(
                ruleAlarms, dependencies, deviceDict,
                new Dictionary<int, AlarmFloodRuleInfo>(), [], [], new Dictionary<int, int>(),
                new Dictionary<long, long>(), ruleAlarms.Min(x => x.StartTs) - 1, now + 1, now,
                WindowMinutes: 10, FloodThreshold: settings.AlarmFloodThreshold,
                ChatterCount: 3, ChatterWindowSec: 60));
            Assert.Equal(totalAlarms, analysis.LoadedEvents);
            Assert.Equal(totalAlarms, analysis.Groups.Sum(g => g.EventCount));
            Assert.Equal(ruleAlarms.Count(x => x.Level == AlarmLevel.Critical), analysis.Summary.CriticalEvents);
            Assert.Equal(ruleAlarms.Count(x => x.Suppressed), analysis.Summary.SuppressedEvents);
            Assert.All(analysis.Groups.SelectMany(g => g.Events), e => Assert.False(e.Acknowledged));

            monitor.Counter("报警事件总数", ruleAlarms.Count);
            monitor.Counter("洪水系统级告警数", floodSystemAlarms.Count);
            monitor.Counter("raise 活动记录数", raiseActivities.Count);
            monitor.Counter("关键报警丢失", criticalLoss);
            monitor.Counter("洪水抑制低等级通知数", (int)notifier.Suppresses);
            monitor.Counter("关键报警数", analysis.Summary.CriticalEvents);
            monitor.Counter("分析事件总数", analysis.Summary.TotalEvents);
            monitor.Gate("关键报警丢失", "0 条", $"{criticalLoss} 条（应产生 {expectedCritical}，未被抑制且落库 {actualCritical}）", criticalLoss == 0);
            monitor.Gate("10 秒 1000 条报警", "墙钟耗时 ≤ 10s 且无崩溃",
                $"耗时 {elapsed.TotalSeconds:F2}s，事件 {alarms.Count}，活动 {raiseActivities.Count}",
                elapsed <= TimeSpan.FromSeconds(10) && ruleAlarms.Count == totalAlarms && floodSystemAlarms.Count > 0);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            try { await engine.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        }
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory : IDbContextFactory<RuntimeDbContext>
    {
        private static readonly MemoryJournalPragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<RuntimeDbContext> _options;

        public RuntimeFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
                .AddInterceptors(Pragmas)
                .Options;
        }

        public RuntimeFactory(SqliteConnection connection)
        {
            _options = new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite(connection).Options;
        }

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class MemoryJournalPragmaInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Apply(connection);

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Apply(connection);
            return Task.CompletedTask;
        }

        private static void Apply(DbConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=MEMORY; PRAGMA synchronous=OFF; PRAGMA temp_store=MEMORY;";
            command.ExecuteNonQuery();
        }
    }

    private sealed class FloodNotifier(EnduranceMonitor monitor) : IAlarmNotifier
    {
        private readonly ConcurrentQueue<AlarmLevel> _suppressLevels = new();
        private readonly ConcurrentQueue<string> _trace = new();
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
        private long _raises;
        private long _recovers;
        private long _suppresses;

        public long Raises => Interlocked.Read(ref _raises);
        public long Recovers => Interlocked.Read(ref _recovers);
        public long Suppresses => Interlocked.Read(ref _suppresses);
        public IEnumerable<AlarmLevel> SuppressLevels => _suppressLevels;

        public async Task WaitForAsync(Func<FloodNotifier, bool> predicate, TimeSpan timeout, string because, EnduranceMonitor owner)
        {
            owner.Beat();
            var deadline = DateTime.UtcNow + timeout;
            while (!predicate(this))
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    owner.RecordDeadlock(because);
                    var tail = _trace.Count > 40 ? _trace.Reverse().Take(40).Reverse() : _trace;
                    throw new TimeoutException($"{because}（raise={Raises}, recover={Recovers}, suppress={Suppresses}；轨迹：{string.Join(",", tail)}）");
                }
                await _signal.WaitAsync(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100));
            }
        }

        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
        {
            while (_trace.Count >= 200) _trace.TryDequeue(out _);
            _trace.Enqueue($"{alarm.RuleId?.ToString() ?? "system"}:{action}:{alarm.Level}");
            if (action == "raise")
            {
                Interlocked.Increment(ref _raises);
                monitor.RecordLatency(EnduranceLatencyMetric.Alarm, Math.Max(0, ScadaTime.NowMs() - alarm.StartTs));
            }
            else if (action == "recover")
            {
                Interlocked.Increment(ref _recovers);
            }
            else if (action == "suppress")
            {
                Interlocked.Increment(ref _suppresses);
                _suppressLevels.Enqueue(alarm.Level);
            }
            _signal.Release();
            return Task.CompletedTask;
        }
    }

}
