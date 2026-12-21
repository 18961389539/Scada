using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Time;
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
            var criticalDb = alarms.Where(x => x.Level == AlarmLevel.Critical).ToList();
            var firstOutCount = alarms.Count(x => x.FirstOut);
            var openCount = alarms.Count(x => x.EndTs == null);
            var suppressNotifications = notifier.SuppressLevels.ToArray();
            var suppressedWarnings = suppressNotifications.Count(x => x <= AlarmLevel.Warning);
            var suppressedCritical = suppressNotifications.Count(x => x > AlarmLevel.Warning);

            Assert.Equal(totalAlarms, alarms.Count);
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
            monitor.Counter("报警事件总数", alarms.Count);
            monitor.Counter("关键报警数", criticalDb.Count);
            monitor.Counter("洪水抑制低等级报警通知数", suppressedWarnings);
            monitor.Counter("洪水抑制关键报警通知数", suppressedCritical);
            monitor.Counter("首出报警记录数", firstOutCount);
            monitor.Gate("洪水抑制", "仅抑制 ≤Warning，关键报警全部发声", $"抑制低等级 {suppressedWarnings}，关键被抑制 {suppressedCritical}", suppressedWarnings > 0 && suppressedCritical == 0);
            monitor.Gate("报警恢复", "全部闭环", $"未恢复 {openCount}", openCount == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: (int)Math.Abs(alarms.Count - totalAlarms), duplicateControl: 0, requireLatency: true);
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
        private static readonly FastSqlitePragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<RuntimeDbContext> _options;

        public RuntimeFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
                .AddInterceptors(Pragmas).Options;
        }

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class FloodNotifier(EnduranceMonitor monitor) : IAlarmNotifier
    {
        private readonly ConcurrentQueue<AlarmLevel> _suppressLevels = new();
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
                    throw new TimeoutException($"{because}（raise={Raises}, recover={Recovers}, suppress={Suppresses}）");
                }
                await _signal.WaitAsync(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100));
            }
        }

        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
        {
            if (action == "raise")
            {
                Interlocked.Increment(ref _raises);
                monitor.RecordLatency(Math.Max(0, ScadaTime.NowMs() - alarm.StartTs));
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