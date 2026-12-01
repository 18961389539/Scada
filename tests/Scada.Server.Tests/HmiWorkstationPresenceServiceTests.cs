using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class HmiWorkstationPresenceServiceTests
{
    [Fact]
    public async Task HeartbeatStaysInMemoryUntilTheReportedDisplaysChange()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options;
        await using (var db = new ConfigDbContext(options)) await db.Database.EnsureCreatedAsync();
        await using (var db = new ConfigDbContext(options))
        {
            db.HmiWorkstations.Add(new HmiWorkstation { Name = "ws-1", UpdatedBy = "t" });
            await db.SaveChangesAsync();
        }

        var clock = new Clock();
        var factory = new CountingFactory(options);
        var warnings = new WarningLog();
        var service = new HmiWorkstationPresenceService(factory, warnings, clock);
        var before = factory.Creates;

        await service.TouchAsync(1, CancellationToken.None);
        await service.TouchAsync(1, CancellationToken.None);
        Assert.Equal(before, factory.Creates);
        await using (var db = new ConfigDbContext(options))
        {
            var stored = await db.HmiWorkstations.AsNoTracking().SingleAsync();
            Assert.Equal(0, stored.LastSeenTs);
            Assert.Null(stored.DisplaysJson);
            await service.StampAsync(db, [stored], CancellationToken.None);
            Assert.True(stored.Online);
            Assert.True(stored.LastSeenTs > 0);
        }

        var displays = new[] { new HmiReportedDisplay { DeviceName = "DISPLAY1", Width = 1920, Height = 1080, Primary = true } };
        await service.TouchAsync(1, CancellationToken.None, displays);
        var afterFirstReport = factory.Creates;
        Assert.True(afterFirstReport > before);
        await service.TouchAsync(1, CancellationToken.None, displays);
        Assert.Equal(afterFirstReport, factory.Creates);

        var moved = new[] { new HmiReportedDisplay { DeviceName = "DISPLAY1", X = 1920, Width = 1920, Height = 1080, Primary = true } };
        await service.TouchAsync(1, CancellationToken.None, moved);
        Assert.Equal(afterFirstReport, factory.Creates);

        clock.Utc = clock.Utc.AddMilliseconds(HmiWorkstationPresenceService.DisplayPersistIntervalMs + 1);
        await service.TouchAsync(1, CancellationToken.None, moved);
        Assert.True(factory.Creates > afterFirstReport);
        await using (var db = new ConfigDbContext(options))
        {
            var stored = await db.HmiWorkstations.AsNoTracking().SingleAsync();
            Assert.Equal(0, stored.LastSeenTs);
            Assert.Contains("1920", stored.DisplaysJson);
            await service.StampAsync(db, [stored], CancellationToken.None);
            Assert.Equal(1920, stored.ReportedDisplays![0].X);
        }

        var failing = new HmiWorkstationPresenceService(new ThrowingFactory(), warnings, clock);
        await failing.TouchAsync(1, CancellationToken.None, displays);
        await failing.TouchAsync(1, CancellationToken.None, moved);
        Assert.Equal(1, warnings.Count);
        clock.Utc = clock.Utc.AddMilliseconds(HmiWorkstationPresenceService.DisplayPersistIntervalMs + 1);
        await failing.TouchAsync(1, CancellationToken.None, displays);
        Assert.Equal(2, warnings.Count);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = DateTimeOffset.UnixEpoch.AddHours(1);
        public override DateTimeOffset GetUtcNow() => Utc;
    }

    private sealed class CountingFactory(DbContextOptions<ConfigDbContext> options) : IDbContextFactory<ConfigDbContext>
    {
        private int _creates;
        public int Creates => _creates;
        public ConfigDbContext CreateDbContext()
        {
            Interlocked.Increment(ref _creates);
            return new ConfigDbContext(options);
        }
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class ThrowingFactory : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => throw new IOException("database is locked");
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class WarningLog : ILogger<HmiWorkstationPresenceService>
    {
        public int Count;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Count++;
        }
    }
}
