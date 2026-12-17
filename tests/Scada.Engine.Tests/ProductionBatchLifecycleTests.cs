using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Engine.Tests;

public class ProductionBatchLifecycleTests
{
    [Fact]
    public async Task BusyDatabaseDoesNotConsumeTheGeneration()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var role = new Role { Active = true, Generation = 1 };
        var service = Service(new ConfigFactory(TestRuntime.Open()), new BusyOnce(runtime), role);
        var id = await AddBatchAsync(runtime, "BN-busy", ProductionBatchStatus.Starting);

        Assert.False(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.Starting, await StatusAsync(runtime, id));

        Assert.True(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.NeedsConfirmation, await StatusAsync(runtime, id));
        await using (var db = await runtime.CreateDbContextAsync())
            Assert.Contains("不会自动续跑", (await db.ProductionBatches.SingleAsync(x => x.Id == id)).Message);

        Assert.False(await service.CatchUpAsync(CancellationToken.None));
        var later = await AddBatchAsync(runtime, "BN-later", ProductionBatchStatus.Starting);
        Assert.False(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.Starting, await StatusAsync(runtime, later));

        role.Generation = 2;
        Assert.True(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.NeedsConfirmation, await StatusAsync(runtime, later));
    }

    [Fact]
    public async Task InactiveNodeDoesNotReconcileAndCancellationPropagates()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var role = new Role { Active = false, Generation = 1 };
        var service = Service(new ConfigFactory(TestRuntime.Open()), runtime, role);
        var id = await AddBatchAsync(runtime, "BN-standby", ProductionBatchStatus.Starting);
        Assert.False(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.Starting, await StatusAsync(runtime, id));

        role.Active = true;
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CatchUpAsync(canceled.Token));
        Assert.Equal(ProductionBatchStatus.Starting, await StatusAsync(runtime, id));
        Assert.True(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.NeedsConfirmation, await StatusAsync(runtime, id));
    }

    [Fact]
    public async Task RunningBatchIsLeftForItsOrchestration()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var service = Service(new ConfigFactory(TestRuntime.Open()), runtime, new Role { Active = true, Generation = 1 });
        var tracked = await AddBatchAsync(runtime, "BN-live", ProductionBatchStatus.Running, 1);
        var orphan = await AddBatchAsync(runtime, "BN-orphan", ProductionBatchStatus.Starting, 2);
        var cts = new CancellationTokenSource();
        Running(service)[tracked] = cts;

        Assert.True(await service.CatchUpAsync(CancellationToken.None));
        Assert.Equal(ProductionBatchStatus.Running, await StatusAsync(runtime, tracked));
        Assert.Equal(ProductionBatchStatus.NeedsConfirmation, await StatusAsync(runtime, orphan));
        Assert.False(cts.IsCancellationRequested);
        cts.Dispose();
    }

    [Fact]
    public async Task FinishedOrchestrationDropsTheTaskAndCancellationSource()
    {
        await using var runtimeConnection = TestRuntime.Open();
        var runtime = TestRuntime.Factory(runtimeConnection);
        var service = Service(new ConfigFactory(TestRuntime.Open()), runtime, new Role { Active = true, Generation = 1 });
        var id = await AddBatchAsync(runtime, "BN-done", ProductionBatchStatus.Starting);
        var cts = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Running(service)[id] = cts;
        Tasks(service)[id] = gate.Task;
        var waited = service.WaitAsync(id);

        var work = Task.Run(() => (Task)typeof(ProductionBatchService)
            .GetMethod("OrchestrateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [id, new ControlActor(1, "op"), cts.Token])!);
        await work;

        Assert.False(waited.IsCompleted);
        Assert.False(Running(service).ContainsKey(id));
        Assert.False(Tasks(service).ContainsKey(id));
        Assert.Throws<ObjectDisposedException>(() => cts.Token);
        Assert.Equal(ProductionBatchStatus.NeedsConfirmation, await StatusAsync(runtime, id));
        gate.SetResult();
        await waited;
        Assert.True(service.WaitAsync(id).IsCompleted);
    }

    [Fact]
    public async Task DuplicateBatchNumberFromTheUniqueIndexIsRejected()
    {
        await using var configConnection = TestRuntime.Open();
        await using var runtimeConnection = TestRuntime.Open();
        var config = new ConfigFactory(configConnection);
        await using (var db = config.CreateDbContext()) await db.Database.MigrateAsync();
        int recipeId;
        int unitId;
        await using (var db = config.CreateDbContext())
        {
            var unit = new ProcessUnit { AreaId = Area.DefaultId, Name = "单元", EquipmentModulesJson = "[]", UpdatedBy = "t" };
            db.ProcessUnits.Add(unit);
            var template = new RecipeTemplate { Name = "模板", AreaId = Area.DefaultId, ParametersJson = "[]", UpdatedBy = "t" };
            db.RecipeTemplates.Add(template);
            await db.SaveChangesAsync();
            template.UnitId = unit.Id;
            var recipe = new Recipe { TemplateId = template.Id, Name = "产品", CurrentVersion = 1, PublishedVersion = 1, UpdatedBy = "t" };
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync();
            db.RecipeVersions.Add(new RecipeVersion
            {
                RecipeId = recipe.Id, Version = 1, ValuesJson = "[]", CreatedBy = "t",
                Status = RecipeVersionStatus.Published, PublishedTs = ScadaTime.NowMs()
            });
            await db.SaveChangesAsync();
            recipeId = recipe.Id;
            unitId = unit.Id;
        }

        var options = new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite(runtimeConnection).Options;
        await using (var db = new RuntimeDbContext(options)) await db.Database.MigrateAsync();
        var service = Service(config, new ConflictFactory(options), new Role { Active = true, Generation = 0 });
        var ex = await Assert.ThrowsAsync<ControlWorkflowException>(() =>
            service.StartAsync("BN-dup", recipeId, 0, null, unitId, new ControlActor(1, "op"), CancellationToken.None));
        Assert.Equal(400, ex.Status);
        Assert.Equal("批号已存在", ex.Message);
        await using var runtime = new RuntimeDbContext(options);
        Assert.Empty(await runtime.ProductionBatches.ToListAsync());
    }

    private static ProductionBatchService Service(IDbContextFactory<ConfigDbContext> config, IDbContextFactory<RuntimeDbContext> runtime, INodeRole role) =>
        new(config, runtime, null!, null!, NullLogger<ProductionBatchService>.Instance, role);

    private static async Task<int> AddBatchAsync(IDbContextFactory<RuntimeDbContext> runtime, string number, ProductionBatchStatus status, int unitId = 1)
    {
        await using var db = await runtime.CreateDbContextAsync();
        var batch = new ProductionBatch
        {
            BatchNumber = number,
            AreaId = Area.DefaultId,
            UnitId = unitId,
            UnitName = "单元",
            RecipeId = 1,
            RecipeName = "产品",
            RecipeVersion = 1,
            Status = status,
            StartedTs = ScadaTime.NowMs(),
            StartedBy = "op"
        };
        db.ProductionBatches.Add(batch);
        await db.SaveChangesAsync();
        return batch.Id;
    }

    private static async Task<ProductionBatchStatus> StatusAsync(IDbContextFactory<RuntimeDbContext> runtime, int id)
    {
        await using var db = await runtime.CreateDbContextAsync();
        return await db.ProductionBatches.Where(x => x.Id == id).Select(x => x.Status).SingleAsync();
    }

    private static ConcurrentDictionary<int, CancellationTokenSource> Running(ProductionBatchService service) =>
        (ConcurrentDictionary<int, CancellationTokenSource>)typeof(ProductionBatchService)
            .GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;

    private static ConcurrentDictionary<int, Task> Tasks(ProductionBatchService service) =>
        (ConcurrentDictionary<int, Task>)typeof(ProductionBatchService)
            .GetField("_tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;

    private sealed class Role : INodeRole
    {
        public bool Active { get; set; }
        public bool IsActive => Active;
        public long Generation { get; set; }
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class BusyOnce(IDbContextFactory<RuntimeDbContext> inner) : IDbContextFactory<RuntimeDbContext>
    {
        private int _remaining = 1;
        public RuntimeDbContext CreateDbContext() => inner.CreateDbContext();
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref _remaining) >= 0)
                throw new SqliteException("SQLite Error 5: 'database is locked'.", 5);
            return inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private sealed class ConflictFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new ConflictContext(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class ConflictContext(DbContextOptions<RuntimeDbContext> options) : RuntimeDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (ChangeTracker.Entries<ProductionBatch>().Any(entry => entry.State == EntityState.Added))
            {
                throw new DbUpdateException(
                    "An error occurred while saving the entity changes. See the inner exception for details.",
                    new SqliteException("SQLite Error 19: 'UNIQUE constraint failed: ProductionBatches.BatchNumber'.", 19));
            }
            return base.SaveChangesAsync(cancellationToken);
        }
    }
}
