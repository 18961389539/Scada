using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Realtime;
using Xunit;

namespace Scada.Engine.Tests;

/// <summary>
/// 用真实报警引擎 + 边沿总线 + 洪水首出标记跑一遍预设因果链，再用洪水分析定位首发原因；
/// 验证边沿回放后的原始报警完整、洪水不自动确认、高优先级不被隐藏、根因定位正确。
/// </summary>
public sealed class AlarmFloodEngineAnalysisTests
{
    [Fact]
    public async Task PresetCausalChain_ThroughEngineAndFloodFirstOut_LocatesRootCause()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var configFactory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open();
        var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        await using (var db = configFactory.CreateDbContext()) await db.Database.EnsureCreatedAsync();

        var messages = new[] { "气源压力不足", "气缸动作超时", "夹具夹紧失败", "工站运行中断", "整线停止" };
        var snapshot = new Snapshot(messages);
        using var bus = new RealtimeBus();
        var cache = new RealtimeCache();
        var notifier = new Recorder();
        var settings = new ScadaSettings
        {
            AlarmFloodThreshold = 2,
            AlarmFloodAutoSuppress = true,
            AlarmFloodFirstOut = true,
            AlarmFloodSuppressMaxLevel = AlarmLevel.Warning,
            AlarmChatterCount = 0
        };
        using var engine = new AlarmEngine(bus, snapshot, cache, configFactory, runtimeFactory, notifier,
            NullLogger<AlarmEngine>.Instance, options: Options.Create(settings), floodGuard: new AlarmFloodGuard(settings));
        await engine.StartAsync(CancellationToken.None);

        var ts = ScadaTime.NowMs();
        for (var i = 1; i <= 5; i++)
        {
            var value = new TagValue(i, 60, TagQuality.Good, ts + i);
            cache.Set(value);
            bus.Publish(value);
        }
        await notifier.WaitForAsync(x => x.Count(y => y.Action == "raise") == 5);
        await engine.StopAsync(CancellationToken.None);

        await using var check = runtimeFactory.CreateDbContext();
        var alarms = await check.AlarmEvents.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(5, alarms.Count);
        for (var i = 0; i < alarms.Count; i++) Assert.StartsWith(messages[i], alarms[i].Message);
        // 洪水触发后：首发被标记 FirstOut，低等级报警可能被抑制但仍完整留存，关键报警不被隐藏。
        Assert.True(alarms[0].FirstOut);
        Assert.All(alarms, a => Assert.Null(a.AckTs));
        var critical = alarms.Single(x => x.Level == AlarmLevel.Critical);
        Assert.False(critical.Suppressed);
        Assert.Equal(AlarmLevel.Critical, critical.Level);
        Assert.Contains(alarms, a => a.Suppressed);
        Assert.Contains(await check.AlarmActivities.AsNoTracking().ToListAsync(),
            x => x.Action == "firstout" && x.AlarmEventId == alarms[0].Id);

        var devices = messages.Select((name, i) => (Id: i + 1, Name: name))
            .ToDictionary(x => x.Id, x => new AlarmFloodDevice(x.Id, x.Name, 1));
        var dependencies = Enumerable.Range(1, 4)
            .Select(i => new AlarmFloodDependency(i, i, i + 1, "工艺", "", true)).ToList();
        var now = ScadaTime.NowMs();
        var result = AlarmFloodAnalyzer.Analyze(new AlarmFloodAnalyzerInput(
            alarms, dependencies, devices,
            new Dictionary<int, AlarmFloodRuleInfo>(), [], [], new Dictionary<int, int>(),
            new Dictionary<long, long>(), alarms[0].StartTs - 1, now + 1, now,
            WindowMinutes: 10, FloodThreshold: settings.AlarmFloodThreshold,
            ChatterCount: 3, ChatterWindowSec: 60));

        var group = Assert.Single(result.Groups);
        Assert.Equal(alarms.Count, group.EventCount);
        Assert.Equal(alarms[0].Id, group.FirstEventId);
        Assert.Equal(alarms[0].Id, group.PrimaryRootCauseEventId);
        Assert.StartsWith("气源压力不足", group.PrimaryRootCauseMessage);
        Assert.Equal("rootCandidate", group.Events.Single(e => e.Id == alarms[0].Id).Role);
        Assert.Equal(4, group.DerivedCount);
        Assert.Equal(alarms.Select(a => (long)a.Id).ToArray(), group.ChainEventIds.ToArray());
        // 原始报警仍未被确认；抑制/关键等级在分析结果中保持原样，不因聚合隐藏。
        Assert.All(group.Events, e => Assert.False(e.Acknowledged));
        Assert.Equal(alarms.Count(a => a.Suppressed), group.SuppressedCount);
        Assert.Equal(1, group.CriticalCount);
        Assert.Equal(5, result.Summary.TotalEvents);
        Assert.Equal(1, result.Summary.FirstOutMarked);
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class Recorder : IAlarmNotifier
    {
        private readonly List<(AlarmEvent Alarm, string Action)> _items = [];
        private readonly SemaphoreSlim _published = new(0, int.MaxValue);

        public IReadOnlyList<(AlarmEvent Alarm, string Action)> Snapshot()
        {
            lock (_items) return _items.ToList();
        }

        public async Task WaitForAsync(Func<IReadOnlyList<(AlarmEvent Alarm, string Action)>, bool> predicate, int timeoutSeconds = 30)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                var snapshot = Snapshot();
                if (predicate(snapshot)) return;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) Assert.Fail($"等待报警推送超时；已收到 {snapshot.Count} 条");
                await _published.WaitAsync(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100));
            }
        }

        public Task PublishAlarmAsync(AlarmEvent alarm, string action, CancellationToken cancellationToken = default)
        {
            lock (_items) _items.Add((alarm, action));
            _published.Release();
            return Task.CompletedTask;
        }
    }

    private sealed class Snapshot(IReadOnlyList<string> messages) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; } =
            Enumerable.Range(1, 5).Select(i => new Device { Id = i, Name = $"D{i}", AreaId = 1, Enabled = true, PollIntervalMs = 100 }).ToList();
        public IReadOnlyList<Tag> Tags { get; } =
            Enumerable.Range(1, 5).Select(i => new Tag { Id = i, DeviceId = i, Name = $"T{i}" }).ToList();
        public IReadOnlyList<AlarmRule> AlarmRules { get; } =
            Enumerable.Range(1, 5).Select(i => new AlarmRule
            {
                Id = i, TagId = i, Type = AlarmRuleType.High, Threshold = 50,
                Level = i == 5 ? AlarmLevel.Critical : AlarmLevel.Warning, Enabled = true,
                Message = messages[i - 1]
            }).ToList();
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int id, out Tag tag) => (tag = Tags.FirstOrDefault(x => x.Id == id)!) is not null;
        public bool TryGetDevice(int id, out Device device) => (device = Devices.FirstOrDefault(x => x.Id == id)!) is not null;
    }
}