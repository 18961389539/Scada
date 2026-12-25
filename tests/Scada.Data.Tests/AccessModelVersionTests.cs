using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Xunit.Abstractions;

namespace Scada.Data.Tests;

/// <summary>
/// P0-4 授权模型版本化缓存：数据库触发器递增、跨节点 &lt;1s 生效、命中率 &gt;95%、
/// 失效/重建指标、fail-closed 与授权写失败不放大权限、以及万级设备/十万级测点构建性能。
/// </summary>
public sealed class AccessModelVersionTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AuthorizationWritesBumpVersionAtomicallyAndFailedWritesDoNot()
    {
        using var root = new TempRoot();
        var path = root.Path("config.db");
        await using var db = Open(path);
        await db.Database.MigrateAsync();

        var source = new ConfigDbAuthorizationVersionSource(new ConfigFileFactory(path));
        var initial = await source.ReadAsync();
        Assert.Equal(1, initial.Version);
        Assert.Equal("init", initial.ChangeType);

        // 初始迁移已内置默认区域 Id=1，这里补建区域 Id=2。
        db.Areas.Add(new Area { Id = 2, Name = "B" });
        await InsertUserAsync(db, 1, "alice");
        db.AccessRoles.Add(new AccessRole { Id = 1, Name = "viewer", Permissions = Permission.View });
        await db.SaveChangesAsync();
        var afterSeed = await source.ReadAsync();
        Assert.True(afterSeed.Version > initial.Version);
        Assert.Equal("db-trigger", afterSeed.ChangedBy);

        db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = 1, RoleId = 1, AreaId = 1 });
        await db.SaveChangesAsync();
        var afterGrant = await source.ReadAsync();
        Assert.Equal(afterSeed.Version + 1, afterGrant.Version);
        Assert.Equal("UserRoleAssignment:Insert", afterGrant.ChangeType);

        // 显式标注操作人，不改变版本号，只补充 ChangedBy/ChangedAt。
        await AuthorizationModelVersionStore.MarkChangeAsync(db, "admin");
        var marked = await source.ReadAsync();
        Assert.Equal(afterGrant.Version, marked.Version);
        Assert.Equal("admin", marked.ChangedBy);
        Assert.Equal(afterGrant.ChangeType, marked.ChangeType);

        // 事务回滚：版本不能推进，避免无意义的缓存失效。
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = 1, RoleId = 1, AreaId = 2 });
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        Assert.Equal(marked.Version, (await source.ReadAsync()).Version);

        // 授权写入失败（违反外键）：版本与已提交数据均不变，绝不放大权限。
        db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = 999, RoleId = 1, AreaId = 1 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(marked.Version, (await source.ReadAsync()).Version);

        db.Devices.Add(new Device { Id = 1, Name = "d1", AreaId = 2 });
        await db.SaveChangesAsync();
        Assert.True((await source.ReadAsync()).Version > marked.Version);

        db.Tags.Add(new Tag { Id = 1, DeviceId = 1, Name = "t1", Kind = TagKind.Physical });
        await db.SaveChangesAsync();
        Assert.Equal("Tag:Insert", (await source.ReadAsync()).ChangeType);
    }

    [Fact]
    public async Task TwoNodesSeePermissionRevocationWithinOneSecondAndKeepHighHitRate()
    {
        using var root = new TempRoot();
        var path = root.Path("config.db");
        await using (var db = Open(path))
        {
            await db.Database.MigrateAsync();
            await SeedAccessAsync(db);
        }

        var source = new ConfigDbAuthorizationVersionSource(new ConfigFileFactory(path));
        var publisher = new DatabaseAuthorizationChangePublisher(new ConfigFileFactory(path));
        using var cts = new CancellationTokenSource();
        var nodeA = new AccessModelProvider(new ConfigFileFactory(path), source, [publisher], NullLogger<AccessModelProvider>.Instance);
        var nodeB = new AccessModelProvider(new ConfigFileFactory(path), source, [publisher], NullLogger<AccessModelProvider>.Instance);
        var watcherA = new AuthorizationModelVersionWatcher(nodeA, source, NullLogger<AuthorizationModelVersionWatcher>.Instance);
        var watcherB = new AuthorizationModelVersionWatcher(nodeB, source, NullLogger<AuthorizationModelVersionWatcher>.Instance);
        var taskA = watcherA.StartAsync(cts.Token);
        var taskB = watcherB.StartAsync(cts.Token);
        try
        {
            await taskA; await taskB;
            Assert.False((await nodeA.ForUserAsync(1)).Has(Permission.View, 1));
            Assert.False((await nodeB.ForUserAsync(1)).Has(Permission.View, 1));

            // A 节点授予权限；B 节点只能通过版本监听感知。
            await using (var db = Open(path))
            {
                db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = 1, RoleId = 1, AreaId = 1 });
                await db.SaveChangesAsync();
                await AuthorizationModelVersionStore.MarkChangeAsync(db, "admin");
            }
            nodeA.Invalidate("test:grant");
            var sw = Stopwatch.StartNew();
            while (!(await nodeB.ForUserAsync(1)).Has(Permission.View, 1) && sw.Elapsed < TimeSpan.FromSeconds(1))
                await Task.Delay(25, cts.Token);
            sw.Stop();
            Assert.True((await nodeB.ForUserAsync(1)).Has(Permission.View, 1), "B 节点未能在 1 秒内看到授权");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"跨节点授权生效耗时 {sw.ElapsedMilliseconds}ms 超过 1 秒");
            Assert.True((await nodeA.ForUserAsync(1)).Has(Permission.View, 1));

            // 撤权：两个节点都必须立即失效，不能继续使用旧模型。
            await using (var db = Open(path))
            {
                await db.UserRoleAssignments.ExecuteDeleteAsync(cts.Token);
                await AuthorizationModelVersionStore.MarkChangeAsync(db, "admin");
            }
            nodeA.Invalidate("test:revoke");
            sw.Restart();
            while ((await nodeB.ForUserAsync(1)).Has(Permission.View, 1) && sw.Elapsed < TimeSpan.FromSeconds(1))
                await Task.Delay(25, cts.Token);
            sw.Stop();
            Assert.False((await nodeB.ForUserAsync(1)).Has(Permission.View, 1), "B 节点仍在沿用旧权限模型");
            Assert.False((await nodeA.ForUserAsync(1)).Has(Permission.View, 1));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"跨节点撤权生效耗时 {sw.ElapsedMilliseconds}ms 超过 1 秒");

            for (var i = 0; i < 100; i++) _ = await nodeB.GetAsync(cts.Token);
            var d = nodeB.Diagnostics();
            var v = (await source.ReadAsync()).Version;
            Assert.Equal(AccessModelProvider.CacheKey("default", v), d.CacheKey);
            Assert.Equal(v, d.Version);
            Assert.True(d.HitRate > 0.95, $"命中率仅 {d.HitRate:P1}");
            Assert.True(d.BuildDurationMs >= 0);
            Assert.True(d.ItemCount > 0);
            Assert.NotEqual("none", d.LastInvalidationReason);
            Assert.False(d.Degraded);

            await using var check = Open(path);
            var events = await check.AuthorizationModelChangeEvents.AsNoTracking().CountAsync(cts.Token);
            Assert.True(events >= 2, "数据库通知表未记录失效事件");
        }
        finally
        {
            cts.Cancel();
            try { await Task.WhenAll(taskA, taskB); } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task VersionSourceFailureFailsClosedAndNeverExpandsPermissionsOnRecovery()
    {
        var version = new MutableVersionSource(new AuthorizationVersionSnapshot(5, 1000, "admin", "role:Update"));
        var restricted = false;
        var loaderCalls = 0;
        var provider = new AccessModelProvider(
            _ =>
            {
                Interlocked.Increment(ref loaderCalls);
                return Task.FromResult(AccessModel.Build(
                    [(1, 1)], [], [],
                    [restricted ? (1, UserRole.Viewer, false) : (1, UserRole.Admin, true)], [], 0));
            },
            version);

        var before = await provider.ForUserAsync(1);
        Assert.True(before.HasGlobal(Permission.All));

        version.Fail = true;
        provider.Invalidate("simulated-db-outage");
        var degraded = await provider.ForUserAsync(1);
        Assert.False(degraded.HasAny(Permission.View), "版本不可验证时不得沿用旧授权");
        Assert.True(provider.Diagnostics().Degraded);
        Assert.True(provider.Diagnostics().FailClosedCount > 0);
        Assert.Equal("version-source-unavailable", provider.Diagnostics().LastInvalidationReason);

        // 恢复后只能按数据库里的最新授权（受限）生效，不会把旧的管理员权限重新放大。
        version.Fail = false;
        version.Update(new AuthorizationVersionSnapshot(6, 2000, "admin", "assignment:Delete"));
        restricted = true;
        await Task.Delay(220);
        var recovered = await provider.ForUserAsync(1);
        Assert.False(recovered.HasAny(Permission.View));
        Assert.False(provider.Diagnostics().Degraded);
        Assert.Equal(6, provider.Diagnostics().Version);
    }

    [Fact]
    public async Task StableVersionKeepsHitRateAbove95PercentWithoutRepeatedLoads()
    {
        var version = new MutableVersionSource(new AuthorizationVersionSnapshot(3, 500, "system", "init"));
        var loads = 0;
        var provider = new AccessModelProvider(
            _ =>
            {
                Interlocked.Increment(ref loads);
                return Task.FromResult(AccessModel.Build([], [], [], [(1, UserRole.Admin, true)], [], 0));
            },
            version,
            versionCheckInterval: TimeSpan.FromMilliseconds(200));

        for (var i = 0; i < 500; i++) _ = await provider.GetAsync();
        Assert.Equal(1, loads);
        Assert.True(provider.Diagnostics().HitRate > 0.95);
        Assert.Equal("AccessModel:default:3", provider.Diagnostics().CacheKey);
        Assert.Equal(3, provider.Diagnostics().Version);
        Assert.True(provider.Diagnostics().VersionChecks < 5);
    }

    [Fact]
    public async Task VersionedPublisherIsIdempotentPerVersion()
    {
        using var root = new TempRoot();
        var path = root.Path("config.db");
        await using (var db = Open(path)) await db.Database.MigrateAsync();
        var publisher = new DatabaseAuthorizationChangePublisher(new ConfigFileFactory(path), "node-A");
        var snapshot = new AuthorizationVersionSnapshot(42, 1234, "admin", "assignment:Update");
        await publisher.PublishAsync(snapshot, "reason-a");
        await publisher.PublishAsync(snapshot, "reason-b");
        await using var db2 = Open(path);
        var rows = await db2.AuthorizationModelChangeEvents.AsNoTracking().ToListAsync();
        Assert.Single(rows);
        Assert.Equal(42, rows[0].Version);
        Assert.Equal("node-A", rows[0].SourceNodeId);
    }

    [Fact]
    public async Task AccessQueryFiltersPushAreaRestrictionsIntoSql()
    {
        using var root = new TempRoot();
        var path = root.Path("config.db");
        await using (var db = Open(path))
        {
            await db.Database.MigrateAsync();
            db.Areas.Add(new Area { Id = 2, Name = "B" });
            db.Devices.AddRange(
                new Device { Id = 1, Name = "d1", AreaId = 1 },
                new Device { Id = 2, Name = "d2", AreaId = 2 });
            db.Tags.AddRange(
                new Tag { Id = 1, DeviceId = 1, Name = "t1", Kind = TagKind.Physical },
                new Tag { Id = 2, DeviceId = 2, Name = "t2", Kind = TagKind.Physical });
            await db.SaveChangesAsync();
        }

        await using var context = Open(path);
        var access = AccessModel.Build(
            [(1, 1), (2, 2)],
            [(1, TagKind.Physical, 1, null), (2, TagKind.Physical, 2, null)],
            [],
            [(1, UserRole.None, true), (2, UserRole.Admin, true)],
            [(1, Permission.View, 1)],
            0).For(1);

        var deviceQuery = context.Devices.AsNoTracking().WhereAreaAllowed(access, x => x.AreaId);
        var sql = deviceQuery.ToQueryString();
        Assert.True(sql.Contains("WHERE", StringComparison.OrdinalIgnoreCase), $"未下推区域过滤：{sql}\n表达式：{deviceQuery.Expression}");
        Assert.Contains("\"d\".\"AreaId\"", sql);
        Assert.Equal(new[] { 1 }, await deviceQuery.Select(x => x.Id).ToListAsync());

        var tagQuery = context.Tags.AsNoTracking()
            .WhereDeviceAreaAllowed(context.Devices.AsNoTracking(), x => x.DeviceId, access.AreaIds);
        Assert.Equal(new[] { 1 }, await tagQuery.Select(x => x.Id).ToListAsync());
        Assert.Equal(new[] { 1, 2 }, await context.Devices.AsNoTracking().WhereAreaAllowed(AccessModel.Build([], [], [], [(2, UserRole.Admin, true)], [], 0).For(2), x => x.AreaId).Select(x => x.Id).ToListAsync());
    }

    [Fact]
    public async Task BuildsAccessModelFor10000DevicesAnd100000TagsWithinAcceptableTime()
    {
        using var root = new TempRoot();
        var path = root.Path("config.db");
        await using (var db = Open(path))
        {
            await db.Database.MigrateAsync();
            // 区域 Id=1 由初始迁移预置，不重复插入。
            await InsertUserAsync(db, 1, "scale");
            await db.SaveChangesAsync();

            for (var start = 1; start <= 10_000; start += 2_500)
            {
                var devices = new List<Device>(2_500);
                for (var id = start; id < start + 2_500; id++)
                    devices.Add(new Device { Id = id, Name = "d" + id, AreaId = (id % 2) + 1 });
                db.Devices.AddRange(devices);
                await db.SaveChangesAsync();
            }
            for (var start = 1; start <= 100_000; start += 10_000)
            {
                var tags = new List<Tag>(10_000);
                for (var id = start; id < start + 10_000; id++)
                    tags.Add(new Tag { Id = id, DeviceId = (id % 10_000) + 1, Name = "t" + id, Kind = TagKind.Physical });
                db.Tags.AddRange(tags);
                await db.SaveChangesAsync();
            }
        }

        await using var verify = Open(path);
        var sw = Stopwatch.StartNew();
        var model = await AccessModelProvider.BuildAsync(verify, CancellationToken.None);
        sw.Stop();
        output.WriteLine($"10000 设备 + 100000 测点：AccessModelProvider.BuildAsync = {sw.ElapsedMilliseconds}ms");
        Assert.Equal(10_000, model.DeviceAreas.Count);
        Assert.Equal(100_000, model.TagAreas.Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"十万测点模型构建耗时 {sw.ElapsedMilliseconds}ms 过长");
        var version = await new ConfigDbAuthorizationVersionSource(new ConfigFileFactory(path)).ReadAsync();
        Assert.True(version.Version > 10);
    }

    private static async Task SeedAccessAsync(ConfigDbContext db)
    {
        await InsertUserAsync(db, 1, "alice");
        db.AccessRoles.Add(new AccessRole { Id = 1, Name = "viewer", Permissions = Permission.View });
        db.Devices.Add(new Device { Id = 1, Name = "d1", AreaId = 1 });
        db.Tags.Add(new Tag { Id = 1, DeviceId = 1, Name = "t1", Kind = TagKind.Physical });
        await db.SaveChangesAsync();
    }

    private static ConfigDbContext Open(string path) =>
        new(new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            // 本测试只关心授权模型相关迁移；并行开发中的其它模型差异不应阻断本套验收用例。
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
            .Options);

    /// <summary>按迁移基线列写入用户，避免受并行开发中的 User 模型新增列影响。</summary>
    private static Task InsertUserAsync(ConfigDbContext db, int id, string name) =>
        db.Database.ExecuteSqlRawAsync(
            // Role=3 表示无内置全局角色，只能通过区域分配获得权限。
            "INSERT INTO \"User\" (\"Id\", \"UserName\", \"PasswordHash\", \"DisplayName\", \"Role\", \"Enabled\") VALUES ({0}, {1}, 'x', {2}, 3, 1)",
            id, name, name);

    private sealed class ConfigFileFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => Open(path);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class MutableVersionSource(AuthorizationVersionSnapshot initial) : IAuthorizationVersionSource
    {
        private AuthorizationVersionSnapshot _current = initial;
        public bool Fail { get; set; }

        public void Update(AuthorizationVersionSnapshot snapshot) => Volatile.Write(ref _current, snapshot);

        public Task<AuthorizationVersionSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
            Fail ? throw new InvalidOperationException("simulated config DB outage")
                : Task.FromResult(Volatile.Read(ref _current));
    }
}
