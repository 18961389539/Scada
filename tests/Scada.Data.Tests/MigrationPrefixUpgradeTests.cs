using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Scada.Data;

namespace Scada.Data.Tests;

/// <summary>
/// P1-23 迁移升级契约：不写死迁移数量，从 EF 模型动态读取每条迁移，
/// 依次把数据库停在每一个历史前缀后升级到最新，确认数据保留且 schema 完整。
/// </summary>
public sealed class MigrationPrefixUpgradeTests
{
    [Fact]
    public async Task EveryConfigMigrationPrefixUpgradesToLatestAndPreservesAreaRow()
    {
        using var root = new TempRoot();
        var migrations = KnownMigrations<ConfigDbContext>(root.Path("config-probe.db"));
        Assert.NotEmpty(migrations);

        for (var index = 0; index < migrations.Count - 1; index++)
        {
            var path = root.Path($"config-prefix-{index:D2}.db");
            var areaId = 100_000 + index;
            var marker = $"config-prefix-{index:D2}";
            await using var db = OpenConfig(path);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index]);
            Assert.Equal(migrations[..(index + 1)], (await db.Database.GetAppliedMigrationsAsync()).OrderBy(x => x, StringComparer.Ordinal));

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO "Area" ("Id","Name","Description","Revision") VALUES ({areaId},{marker},'migration-prefix',1)""");
            await db.GetService<IMigrator>().MigrateAsync(migrations[^1]);

            await AssertLatestAsync(db, path, migrations);
            var area = await db.Areas.AsNoTracking().SingleAsync(x => x.Id == areaId);
            Assert.Equal(marker, area.Name);
        }
    }

    [Fact]
    public async Task EveryRuntimeMigrationPrefixUpgradesToLatestAndPreservesCommandRow()
    {
        using var root = new TempRoot();
        var migrations = KnownMigrations<RuntimeDbContext>(root.Path("runtime-probe.db"));
        Assert.NotEmpty(migrations);

        for (var index = 0; index < migrations.Count - 1; index++)
        {
            var path = root.Path($"runtime-prefix-{index:D2}.db");
            var commandId = Guid.NewGuid();
            var marker = $"runtime-prefix-{index:D2}";
            await using var db = OpenRuntime(path);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index]);
            Assert.Equal(migrations[..(index + 1)], (await db.Database.GetAppliedMigrationsAsync()).OrderBy(x => x, StringComparer.Ordinal));

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "LocalControlCommand"
                    ("Id","DeviceId","TagId","Value","UserId","UserName","State","Attempt","CreatedTs")
                VALUES ({commandId},1,1,42.5,1,{marker},'Pending',1,1000)
                """);
            await db.GetService<IMigrator>().MigrateAsync(migrations[^1]);

            await AssertLatestAsync(db, path, migrations);
            var command = await db.LocalControlCommands.AsNoTracking().SingleAsync(x => x.Id == commandId);
            Assert.Equal(marker, command.UserName);
            Assert.Equal(42.5, command.Value);
        }
    }

    [Fact]
    public async Task EveryHistoryMigrationPrefixUpgradesToLatestAndPreservesRawRow()
    {
        using var root = new TempRoot();
        var migrations = KnownMigrations<HistoryDbContext>(root.Path("history-probe.db"));
        Assert.NotEmpty(migrations);

        for (var index = 0; index < migrations.Count - 1; index++)
        {
            var path = root.Path($"history-prefix-{index:D2}.db");
            await using var db = OpenHistory(path);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index]);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO "HistoryValue" ("TagId","Ts","Value","Quality","Text","Simulated") VALUES (1,1000,12.5,0,'marker',0)""");
            await db.GetService<IMigrator>().MigrateAsync(migrations[^1]);

            await AssertLatestAsync(db, path, migrations);
            var row = await db.HistoryValues.AsNoTracking().SingleAsync();
            Assert.Equal(12.5, row.Value);
            Assert.Equal("marker", row.Text);
        }

        // 目前 History 只有一个初始迁移；仍保留最新版本的独立冒烟，后续新增迁移时循环会自动覆盖。
        var freshPath = root.Path("history-fresh.db");
        await using var fresh = OpenHistory(freshPath);
        await fresh.Database.MigrateAsync();
        await AssertLatestAsync(fresh, freshPath, migrations);
    }

    private static List<string> KnownMigrations<TContext>(string path) where TContext : DbContext
    {
        using DbContext db = typeof(TContext) == typeof(ConfigDbContext) ? OpenConfig(path)
            : typeof(TContext) == typeof(RuntimeDbContext) ? OpenRuntime(path)
            : OpenHistory(path);
        return db.Database.GetMigrations().ToList();
    }

    private static async Task AssertLatestAsync(DbContext db, string path, IReadOnlyList<string> expected)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal).ToArray(), applied);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA quick_check";
        Assert.Equal("ok", Convert.ToString(await check.ExecuteScalarAsync()));
    }

    private static ConfigDbContext OpenConfig(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static RuntimeDbContext OpenRuntime(string path) =>
        new(new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    private static HistoryDbContext OpenHistory(string path) =>
        new(new DbContextOptionsBuilder<HistoryDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
}
