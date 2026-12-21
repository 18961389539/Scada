using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Notifications;
using Xunit.Abstractions;

namespace Scada.Engine.Tests;

// 通知路由快照/内存匹配：与旧逐条查库结果一致、每轮配置查询批量读取、修改配置下一轮生效。
public sealed class NotificationRoutingPerformanceTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Clock = new(2026, 10, 19, 10, 10, 0, TimeSpan.Zero); // 白班 08:00-20:00

    [Fact]
    public async Task MatcherProducesSameRoutesAsLegacyPerAlarmQueries()
    {
        var counter = new SqlCounter();
        await using var configConnection = new SqliteConnection("Data Source=:memory:"); await configConnection.OpenAsync();
        var configFactory = new CountingConfigFactory(configConnection, counter);
        await using (var seedDb = configFactory.CreateDbContext())
        {
            await seedDb.Database.EnsureCreatedAsync();
            seedDb.Areas.AddRange(new Area { Id = 2, Name = "A车间" }, new Area { Id = 3, Name = "B车间" }, new Area { Id = 4, Name = "C车间" });
            seedDb.Devices.AddRange(new Device { Id = 1, Name = "d1", AreaId = 2 }, new Device { Id = 2, Name = "d2", AreaId = 3 });
            seedDb.Tags.AddRange(
                new Tag { Id = 1, DeviceId = 1, Name = "物理1" },
                new Tag { Id = 2, DeviceId = 2, Name = "物理2" },
                new Tag { Id = 3, Kind = TagKind.Calculated, AreaId = 4, Name = "计算显式区域" },
                new Tag { Id = 4, Kind = TagKind.Calculated, Name = "计算跨区域" });
            seedDb.TagDependencies.AddRange(new TagDependency { TagId = 4, InputTagId = 1 }, new TagDependency { TagId = 4, InputTagId = 2 });
            seedDb.NotificationChannels.AddRange(
                new NotificationChannel { Id = 1, Name = "启用1", Type = NotificationChannelType.Webhook, SettingsJson = "{}" },
                new NotificationChannel { Id = 2, Name = "停用", Type = NotificationChannelType.Webhook, Enabled = false, SettingsJson = "{}" },
                new NotificationChannel { Id = 3, Name = "启用2", Type = NotificationChannelType.Email, SettingsJson = "{}" });
            seedDb.DutyShifts.AddRange(
                new DutyShift { Id = 1, Name = "白班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127 },
                new DutyShift { Id = 2, Name = "夜班", StartMinute = 20 * 60, EndMinute = 8 * 60, Days = 127 });
            seedDb.NotificationRoutes.AddRange(
                new NotificationRoute { Id = 1, Name = "A区白班", ChannelId = 1, AreaId = 2, ShiftId = 1, MinLevel = AlarmLevel.Warning, OnRaise = true },
                new NotificationRoute { Id = 2, Name = "全厂严重", ChannelId = 1, MinLevel = AlarmLevel.Critical, OnRaise = true },
                new NotificationRoute { Id = 3, Name = "B区含演练", ChannelId = 1, AreaId = 3, MinLevel = AlarmLevel.Info, OnRaise = true, IncludeSimulated = true },
                new NotificationRoute { Id = 4, Name = "停用通道", ChannelId = 2, AreaId = 2, MinLevel = AlarmLevel.Info, OnRaise = true },
                new NotificationRoute { Id = 5, Name = "A区夜班", ChannelId = 1, AreaId = 2, ShiftId = 2, MinLevel = AlarmLevel.Info, OnRaise = true },
                new NotificationRoute { Id = 6, Name = "A区升级", ChannelId = 3, AreaId = 2, MinLevel = AlarmLevel.Warning, EscalateAfterMinutes = 5 },
                new NotificationRoute { Id = 7, Name = "全厂升级含演练", ChannelId = 1, MinLevel = AlarmLevel.Info, EscalateAfterMinutes = 1, IncludeSimulated = true },
                new NotificationRoute { Id = 8, Name = "停用路由", ChannelId = 1, Enabled = false, MinLevel = AlarmLevel.Info, OnRaise = true, EscalateAfterMinutes = 1 });
            await seedDb.SaveChangesAsync();
        }
        var access = new AccessModelProvider(configFactory);
        var snapshot = await new NotificationRoutingCache(configFactory, access).RefreshAsync();
        var matcher = new NotificationRouteMatcher(snapshot, AlarmNotificationComposer.ToShiftTime(Clock, "UTC"));
        var alarms = new[]
        {
            new AlarmEvent { Id = 1, TagId = 1, Level = AlarmLevel.Warning, StartTs = 1 },
            new AlarmEvent { Id = 2, TagId = 2, Level = AlarmLevel.Critical, StartTs = 1 },
            new AlarmEvent { Id = 3, TagId = 2, Level = AlarmLevel.Critical, Simulated = true, StartTs = 1 },
            new AlarmEvent { Id = 4, TagId = 3, Level = AlarmLevel.Critical, StartTs = 1 },
            new AlarmEvent { Id = 5, TagId = 4, Level = AlarmLevel.Info, StartTs = 1 },
            new AlarmEvent { Id = 6, TagId = 99, Level = AlarmLevel.Warning, StartTs = 1 },
            new AlarmEvent { Id = 7, DeviceId = 1, Level = AlarmLevel.Warning, StartTs = 1 },
            new AlarmEvent { Id = 8, DeviceId = 2, Level = AlarmLevel.Critical, StartTs = 1 },
            new AlarmEvent { Id = 9, DeviceId = 99, Level = AlarmLevel.Critical, StartTs = 1 },
            new AlarmEvent { Id = 10, GatewayId = 1, Level = AlarmLevel.Critical, StartTs = 1 },
            new AlarmEvent { Id = 11, TagId = 1, Level = AlarmLevel.Info, Simulated = true, StartTs = 1 }
        };

        await using var db = configFactory.CreateDbContext();
        var model = await access.GetAsync();
        foreach (var escalation in new[] { false, true })
            foreach (var alarm in alarms)
            {
                var expected = await LegacyMatchAsync(db, model, alarm, escalation, Clock);
                var actual = matcher.Match(alarm, escalation).Select(x => (x.Route.Id, x.Channel.Id)).ToList();
                Assert.Equal(expected, actual);
                var legacyAreas = alarm.TagId is int tag ? model.AreasOfTag(tag)
                    : alarm.DeviceId is int device ? (model.DeviceAreas.TryGetValue(device, out var area) ? [area] : [Area.DefaultId]) : [];
                Assert.Equal(legacyAreas, snapshot.AreasOf(alarm));
            }
    }

    [Fact]
    public async Task TenThousandExistingAlarmScanDropsQueriesAndElapsedTimeOverNinetyAndSeventyPercent()
    {
        var counter = new SqlCounter();
        await using var configConnection = new SqliteConnection("Data Source=:memory:"); await configConnection.OpenAsync();
        await using var runtimeConnection = new SqliteConnection("Data Source=:memory:"); await runtimeConnection.OpenAsync();
        var configFactory = new CountingConfigFactory(configConnection, counter);
        var runtimeFactory = CreateCountingRuntimeFactory(runtimeConnection, counter);
        const string recipients = "ops@plant.local";
        const int alarmCount = 10_000;
        var start = Clock.ToUnixTimeMilliseconds() - 10 * 60_000L;

        await using (var db = configFactory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Areas.AddRange(new Area { Id = 2, Name = "A车间" }, new Area { Id = 3, Name = "B车间" });
            db.Devices.Add(new Device { Id = 1, Name = "d1", AreaId = 2 });
            db.Tags.Add(new Tag { Id = 1, DeviceId = 1, Name = "t1" });
            db.NotificationChannels.Add(new NotificationChannel { Id = 1, Name = "hook", Type = NotificationChannelType.Webhook, SettingsJson = """{"url":"http://127.0.0.1/"}""" });
            db.DutyShifts.Add(new DutyShift { Id = 1, Name = "白班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127 });
            db.NotificationRoutes.AddRange(
                new NotificationRoute { Id = 1, Name = "A区升级", ChannelId = 1, AreaId = 2, ShiftId = 1, MinLevel = AlarmLevel.Warning, EscalateAfterMinutes = 5, Recipients = recipients },
                new NotificationRoute { Id = 2, Name = "B区升级", ChannelId = 1, AreaId = 3, MinLevel = AlarmLevel.Warning, EscalateAfterMinutes = 5 });
            await db.SaveChangesAsync();
        }

        var alarms = new List<AlarmEvent>(alarmCount);
        await using (var db = runtimeFactory.CreateDbContext())
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = 0; i < alarmCount; i++)
                alarms.Add(new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = start + i, Message = $"报警{i}" });
            db.AlarmEvents.AddRange(alarms);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var recipientList = AlarmNotificationDispatcher.SplitRecipients(recipients);
            var outbox = new List<NotificationOutbox>(alarmCount);
            for (var i = 0; i < alarms.Count; i++)
            {
                var key = AlarmNotificationDispatcher.DeliveryKey(alarms[i].Id, "escalate", 1, recipientList);
                outbox.Add(new NotificationOutbox
                {
                    DedupKey = key, DeliveryKey = key, AlarmEventId = alarms[i].Id, RouteId = 1, ChannelId = 1, Action = "escalate",
                    Status = NotificationOutboxStatus.Sent, Attempts = 1, MaxAttempts = 3, NextAttemptTs = start, CreatedTs = start,
                    SentTs = start, AcceptedTs = start, FinishedTs = start
                });
            }
            db.NotificationOutbox.AddRange(outbox);
            await db.SaveChangesAsync();
        }

        var access = new AccessModelProvider(configFactory);
        var sender = new CountingSender();
        var dispatcher = new AlarmNotificationDispatcher(
            configFactory, runtimeFactory, access, new FakeProtector(), [sender],
            Options.Create(new ScadaSettings { ShiftTimeZone = "UTC" }), NullLogger<AlarmNotificationDispatcher>.Instance, () => Clock);

        // 预热一次（JIT/EF 查询编译），再测稳定状态下的扫描耗时；扫描幂等，第二轮仍只扫描不重复投递。
        await dispatcher.ScanEscalationsAsync();
        counter.Reset();
        var newWatch = Stopwatch.StartNew();
        var deliveries = await dispatcher.ScanEscalationsAsync();
        newWatch.Stop();
        var newReads = counter.Reads.ToList();
        Assert.Empty(deliveries);
        Assert.Equal(0, sender.Calls);
        var routeReads = CountTableReads(newReads, "NotificationRoute");
        Assert.True(routeReads is >= 1 and <= 2, $"routeReads={routeReads}, totalReads={newReads.Count}");
        Assert.InRange(CountTableReads(newReads, "NotificationChannel"), 1, 2);
        Assert.InRange(CountTableReads(newReads, "DutyShift"), 1, 2);
        Assert.InRange(CountTableReads(newReads, "Tag"), 1, 2);
        Assert.InRange(CountTableReads(newReads, "Device"), 1, 2);
        Assert.True(newReads.Count <= 300, $"新扫描读取 {newReads.Count} 条 SQL，超出批量预期");

        // 旧实现：同样 10000 条候选报警、全部已有升级投递记录，逐条匹配查路由/通道/班次。
        counter.Reset();
        var legacyWatch = Stopwatch.StartNew();
        var legacyMatches = await LegacyScanAsync(configFactory, runtimeFactory, access, Clock);
        legacyWatch.Stop();
        var legacyReads = counter.Reads.Count;
        Assert.Equal(0, legacyMatches);
        Assert.True(newReads.Count < legacyReads * 0.1, $"读取 SQL 减少不足 90%：new={newReads.Count}, legacy={legacyReads}");
        Assert.True(newWatch.Elapsed < legacyWatch.Elapsed * 0.3,
            $"扫描耗时降低不足 70%：new={newWatch.ElapsedMilliseconds}ms, legacy={legacyWatch.ElapsedMilliseconds}ms");
        output.WriteLine($"routing-scan-bench alarms={alarmCount} newReads={newReads.Count} legacyReads={legacyReads} " +
            $"newMs={newWatch.ElapsedMilliseconds} legacyMs={legacyWatch.ElapsedMilliseconds}");
    }

    [Fact]
    public async Task NextScanUsesUpdatedRouteChannelShiftConfiguration()
    {
        var counter = new SqlCounter();
        await using var configConnection = new SqliteConnection("Data Source=:memory:"); await configConnection.OpenAsync();
        await using var runtimeConnection = new SqliteConnection("Data Source=:memory:"); await runtimeConnection.OpenAsync();
        var configFactory = new CountingConfigFactory(configConnection, counter);
        var runtimeFactory = CreateCountingRuntimeFactory(runtimeConnection, counter);
        await using (var db = configFactory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Areas.Add(new Area { Id = 2, Name = "A车间" });
            db.Devices.Add(new Device { Id = 1, Name = "d1", AreaId = 2 });
            db.Tags.Add(new Tag { Id = 1, DeviceId = 1, Name = "t1" });
            db.NotificationChannels.AddRange(
                new NotificationChannel { Id = 1, Name = "旧通道", Type = NotificationChannelType.Webhook, SettingsJson = "{}" },
                new NotificationChannel { Id = 2, Name = "新通道", Type = NotificationChannelType.Webhook, SettingsJson = "{}" });
            db.DutyShifts.AddRange(
                new DutyShift { Id = 1, Name = "白班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127 },
                new DutyShift { Id = 2, Name = "停班", StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127, Enabled = false });
            db.NotificationRoutes.Add(new NotificationRoute { Id = 1, Name = "A区升级", ChannelId = 1, AreaId = 2, ShiftId = 1, MinLevel = AlarmLevel.Warning, EscalateAfterMinutes = 1 });
            await db.SaveChangesAsync();
        }
        var start = Clock.ToUnixTimeMilliseconds() - 10 * 60_000L;
        long firstId;
        await using (var db = runtimeFactory.CreateDbContext())
        {
            var a = new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = start, Message = "首条" };
            db.AlarmEvents.Add(a);
            await db.SaveChangesAsync();
            firstId = a.Id;
        }
        var access = new AccessModelProvider(configFactory);
        var sender = new CountingSender();
        var dispatcher = new AlarmNotificationDispatcher(
            configFactory, runtimeFactory, access, new FakeProtector(), [sender],
            Options.Create(new ScadaSettings { ShiftTimeZone = "UTC" }), NullLogger<AlarmNotificationDispatcher>.Instance, () => Clock);

        var first = await dispatcher.ScanEscalationsAsync();
        Assert.Contains(first, x => x.AlarmEventId == firstId && x.RouteId == 1 && x.ChannelId == 1 && x.Success);

        // 修改通知配置：通道切到 2、班次改为停用班次；下一轮扫描必须以新配置为准。
        long secondId;
        await using (var db = runtimeFactory.CreateDbContext())
        {
            var b = new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = start + 1, Message = "次条" };
            db.AlarmEvents.Add(b);
            await db.SaveChangesAsync();
            secondId = b.Id;
        }
        await using (var db = configFactory.CreateDbContext())
        {
            var route = await db.NotificationRoutes.SingleAsync(x => x.Id == 1);
            route.ChannelId = 2;
            await db.SaveChangesAsync();
        }
        var second = await dispatcher.ScanEscalationsAsync();
        Assert.Contains(second, x => x.AlarmEventId == secondId && x.RouteId == 1 && x.ChannelId == 2 && x.Success);
        Assert.Contains(second, x => x.AlarmEventId == firstId && x.RouteId == 1 && x.ChannelId == 2 && x.Success); // 路由目标变化产生新投递
        Assert.Equal(3, sender.Calls);

        // 再把班次切到当前不在值班时段的班次，并新增一条报警：下一轮不应命中该路由。
        long thirdId;
        await using (var db = runtimeFactory.CreateDbContext())
        {
            var c = new AlarmEvent { TagId = 1, Level = AlarmLevel.Warning, StartTs = start + 2, Message = "第三条" };
            db.AlarmEvents.Add(c);
            await db.SaveChangesAsync();
            thirdId = c.Id;
        }
        await using (var db = configFactory.CreateDbContext())
        {
            var route = await db.NotificationRoutes.SingleAsync(x => x.Id == 1);
            route.ShiftId = 2;
            await db.SaveChangesAsync();
        }
        var third = await dispatcher.ScanEscalationsAsync();
        Assert.DoesNotContain(third, x => x.AlarmEventId == thirdId);
        Assert.Equal(3, sender.Calls);
    }

    // ---- legacy reference implementation (for equivalence/perf baseline only) ----

    private static async Task<List<(int RouteId, int ChannelId)>> LegacyMatchAsync(
        ConfigDbContext db, AccessModel model, AlarmEvent alarm, bool escalation, DateTimeOffset clock)
    {
        var routes = await db.NotificationRoutes.AsNoTracking().Where(x => x.Enabled && (x.EscalateAfterMinutes != null) == escalation).ToListAsync();
        if (routes.Count == 0) return [];
        var channels = await db.NotificationChannels.AsNoTracking().Where(x => x.Enabled).ToDictionaryAsync(x => x.Id);
        var shifts = await db.DutyShifts.AsNoTracking().ToDictionaryAsync(x => x.Id);
        var areas = alarm.TagId is int tag ? model.AreasOfTag(tag)
            : alarm.DeviceId is int device ? (model.DeviceAreas.TryGetValue(device, out var area) ? [area] : [Area.DefaultId]) : [];
        var local = AlarmNotificationComposer.ToShiftTime(clock, "UTC");
        return routes
            .Where(r => alarm.Level >= r.MinLevel)
            .Where(r => r.AreaId is not int a || areas.Contains(a))
            .Where(r => r.ShiftId is not int s || (shifts.TryGetValue(s, out var shift) && AlarmNotificationDispatcher.ShiftActive(shift, local)))
            .Where(r => !alarm.Simulated || r.IncludeSimulated)
            .Where(r => channels.ContainsKey(r.ChannelId))
            .Select(r => (r.Id, channels[r.ChannelId].Id))
            .ToList();
    }

    private static async Task<int> LegacyScanAsync(
        CountingConfigFactory configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory, AccessModelProvider access, DateTimeOffset clock)
    {
        await using var db = await configFactory.CreateDbContextAsync();
        await using var runtime = await runtimeFactory.CreateDbContextAsync();
        var escalations = await db.NotificationRoutes.AsNoTracking().Where(x => x.Enabled && x.EscalateAfterMinutes != null).ToListAsync();
        if (escalations.Count == 0) return 0;
        var now = clock.ToUnixTimeMilliseconds();
        var minMs = escalations.Min(x => Math.Max(x.EscalateAfterMinutes!.Value, 0)) * 60_000L;
        var matches = 0;
        long? afterStart = null;
        var afterId = 0;
        for (var batch = 0; batch < AlarmNotificationDispatcher.EscalationScanMaxBatches; batch++)
        {
            var query = runtime.AlarmEvents.AsNoTracking()
                .Where(x => x.EndTs == null && x.AckTs == null && !x.Shelved && !x.Suppressed && !x.Chattering && x.StartTs <= now - minMs);
            if (afterStart is long start)
                query = query.Where(x => x.StartTs > start || x.StartTs == start && x.Id > afterId);
            var candidates = await query.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(AlarmNotificationDispatcher.EscalationScanBatchSize).ToListAsync();
            if (candidates.Count == 0) break;
            var ids = candidates.Select(x => x.Id).ToList();
            var existing = (await runtime.NotificationOutbox.AsNoTracking()
                .Where(x => x.Action == "escalate" && x.AlarmEventId != null && ids.Contains(x.AlarmEventId.Value))
                .Select(x => new { x.DedupKey, x.DeliveryKey })
                .ToListAsync())
                .SelectMany(x => new[] { x.DedupKey, x.DeliveryKey ?? "" })
                .ToHashSet(StringComparer.Ordinal);
            foreach (var alarm in candidates)
            {
                var model = await access.GetAsync();
                var routes = await LegacyMatchAsync(db, model, alarm, escalation: true, clock);
                foreach (var (routeId, channelId) in routes)
                {
                    var route = escalations.Single(x => x.Id == routeId);
                    if (now - alarm.StartTs < route.EscalateAfterMinutes!.Value * 60_000L) continue;
                    var key = AlarmNotificationDispatcher.DeliveryKey(alarm.Id, "escalate", channelId, AlarmNotificationDispatcher.SplitRecipients(route.Recipients));
                    if (!existing.Contains(key) && !existing.Contains($"escalate:{alarm.Id}:{routeId}")) matches++;
                }
            }
            afterStart = candidates[^1].StartTs;
            afterId = candidates[^1].Id;
            if (candidates.Count < AlarmNotificationDispatcher.EscalationScanBatchSize) break;
        }
        return matches;
    }

    private static int CountTableReads(IEnumerable<string> reads, string table) =>
        reads.Count(sql => sql.Contains($"\"{table}\"", StringComparison.OrdinalIgnoreCase));

    private static IDbContextFactory<RuntimeDbContext> CreateCountingRuntimeFactory(SqliteConnection connection, SqlCounter counter)
    {
        var options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite(connection).AddInterceptors(counter)
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options;
        using (var db = new RuntimeDbContext(options)) db.Database.Migrate();
        return new CountingRuntimeFactory(options);
    }

    private sealed class CountingConfigFactory(SqliteConnection connection, SqlCounter counter) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite(connection).AddInterceptors(counter).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class CountingRuntimeFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(options);
    }

    private sealed class SqlCounter : DbCommandInterceptor
    {
        private readonly object _gate = new();
        private readonly List<string> _reads = [];
        public IReadOnlyList<string> Reads { get { lock (_gate) return _reads.ToArray(); } }
        public void Reset() { lock (_gate) _reads.Clear(); }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                lock (_gate) _reads.Add(command.CommandText);
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FakeProtector : ISecretProtector
    {
        public string Protect(string plain) => "enc:" + plain;
        public string Unprotect(string value) => value.StartsWith("enc:") ? value[4..] : throw new InvalidOperationException();
    }

    private sealed class CountingSender : INotificationSender
    {
        public int Calls { get; private set; }
        public NotificationChannelType Type => NotificationChannelType.Webhook;
        public Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }
}