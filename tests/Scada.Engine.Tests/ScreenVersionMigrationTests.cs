using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Tests;

public sealed class ScreenVersionMigrationTests
{

    [Fact]
    public async Task MigratedHistoryEnforcesPerScreenRevisionUniquenessAndCascadingForeignKeys()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        var first = new ProcessScreen { Name = "first", UpdatedBy = "test" };
        var second = new ProcessScreen { Name = "second", UpdatedBy = "test" };
        db.ProcessScreens.AddRange(first, second);
        await db.SaveChangesAsync();
        ProcessScreenVersion Version(int screenId) => new()
        {
            ScreenId = screenId, Revision = 3, Name = "frozen", DocumentJson = "{}",
            PublishedTs = 1000, PublishedBy = "test", Note = "初始发布", Kind = "publish"
        };
        db.ProcessScreenVersions.AddRange(Version(first.Id), Version(second.Id));
        await db.SaveChangesAsync();

        db.ProcessScreenVersions.Add(Version(first.Id));
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(2067, Assert.IsType<SqliteException>(duplicate.InnerException).SqliteExtendedErrorCode);
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.ProcessScreenVersions.CountAsync());

        db.ProcessScreenVersions.Add(Version(int.MaxValue));
        var orphan = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(787, Assert.IsType<SqliteException>(orphan.InnerException).SqliteExtendedErrorCode);
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.ProcessScreenVersions.CountAsync());

        Assert.Equal(1, await db.ProcessScreens.Where(x => x.Id == first.Id).ExecuteDeleteAsync());
        var survivor = await db.ProcessScreenVersions.AsNoTracking().SingleAsync();
        Assert.Equal(second.Id, survivor.ScreenId);
        Assert.Null(survivor.RestoredFromRevision);
    }

    [Fact]
    public async Task DemoInitializationCreatesOneMatchingHistoryEntryPerPublicationAndDoesNotDuplicateIt()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        var root = Path.Combine(Directory.GetCurrentDirectory(), "screen-version-seed-" + Guid.NewGuid().ToString("N"));
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(factory)
            // DatabaseInitializer 会先迁移运行库：缺这个工厂时整个初始化直接抛，测试根本没跑到位。
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(new RuntimeFactory(Path.Combine(root, "runtime.db")))
            .AddSingleton<IConfigSnapshot, ConfigSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(new ScadaSettings
            {
                SeedDemoData = true, ConfigDbPath = Path.Combine(root, "config.db"),
                HistoryRoot = Path.Combine(root, "history"), BackupRoot = Path.Combine(root, "backups")
            })).BuildServiceProvider();
        try
        {
            await using (var existing = factory.CreateDbContext())
            {
                await existing.Database.MigrateAsync();
                var screen = new ProcessScreen
                {
                    Name = "existing", PublishedName = "existing", DraftJson = "{}", PublishedJson = "{}",
                    PublishedRevision = 1, UpdatedTs = 1000, UpdatedBy = "existing-publisher"
                };
                existing.ProcessScreens.Add(screen);
                await existing.SaveChangesAsync();
                ProcessScreenHistory.Record(existing, screen, 1000, "existing-publisher", "Existing publication", "publish");
                await existing.SaveChangesAsync();
            }
            await DatabaseInitializer.InitializeAsync(services);
            string historyBytes;
            await using (var db = factory.CreateDbContext())
            {
                var screens = await db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null && x.PublishedRevision != null).ToArrayAsync();
                Assert.NotEmpty(screens);
                var versions = await db.ProcessScreenVersions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync();
                Assert.Equal(screens.Length, versions.Length);
                foreach (var screen in screens)
                {
                    var version = Assert.Single(versions, x => x.ScreenId == screen.Id);
                    Assert.Equal(screen.PublishedRevision, version.Revision);
                    Assert.Equal(screen.PublishedName ?? screen.Name, version.Name);
                    Assert.Equal(screen.PublishedJson, version.DocumentJson);
                    Assert.True(version.PublishedTs > 0);
                    Assert.False(string.IsNullOrWhiteSpace(version.PublishedBy));
                    Assert.Null(version.RestoredFromRevision);
                }
                historyBytes = JsonSerializer.Serialize(versions);
            }
            await DatabaseInitializer.InitializeAsync(services);
            await using var reopened = factory.CreateDbContext();
            Assert.Equal(historyBytes, JsonSerializer.Serialize(await reopened.ProcessScreenVersions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
            Assert.False(reopened.Database.HasPendingModelChanges());
        }
        finally
        {
            // 运行库连接池会持有文件句柄，不清池在 Windows 上删不掉目录。
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class RuntimeFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
