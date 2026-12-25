using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

/// <summary>
/// P1-18 可重复的协调器故障演练：时钟偏移/租约边界、接管时数据库连接断开后的重试与不抖动、
/// 两实例在允许的时钟偏差内始终只有一个写入方。
/// </summary>
public sealed class HaCoordinatorFaultDrillTests
{
    [Fact]
    public async Task ClockSkewAndLeaseBoundaryDelayTakeoverUntilLeasePlusSkew()
    {
        var scenario = await RunClockSkewScenarioAsync();
        Assert.True(scenario.Passed);
        Assert.Contains(scenario.Checks, x => x.Code == "lease_plus_skew" && x.Passed);
    }

    internal static async Task<HaFaultDrillScenario> RunClockSkewScenarioAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var root = new TempRoot("scada-ha-clock-drill-");
        var witnessDir = Path.Combine(root.Path, "witness");
        Directory.CreateDirectory(witnessDir);
        var leasePath = Path.Combine(witnessDir, "lease.json");
        const long expires = 1_000_000;
        await File.WriteAllTextAsync(leasePath,
            JsonSerializer.Serialize(new HaLease("old-primary", 7, expires), HaReplication.Json));
        var clock = new MutableClock { NowMs = expires + 400, MonotonicMs = 10_000 };
        await using var host = await CoordinatorHost.CreateAsync(
            root.Path, "node-b", witnessDir, preferPrimary: false, clock,
            leaseMs: 1000, clockSkewMs: 500, heartbeatMs: 100);

        await host.StartAsync();
        await Task.Delay(350);
        Assert.False(host.Coordinator.IsActive);
        Assert.Equal("old-primary", (await host.Witness.ReadAsync(default))!.Holder);

        // 仅超过租约本身还不够：必须再越过 ClockSkewMs 余量才允许备机接管。
        clock.NowMs = expires + 501;
        await WaitAsync(() => host.Coordinator.IsActive, "时钟越过租约+偏差余量后接管", 5);
        var lease = await host.Witness.ReadAsync(default);
        Assert.NotNull(lease);
        Assert.Equal("node-b", lease!.Holder);
        Assert.Equal(8, lease.Term);
        Assert.Equal(clock.NowMs + 1000, lease.ExpiresTs);
        await host.StopAsync();
        return new HaFaultDrillScenario(
            "clock_skew",
            "时钟偏移与租约边界",
            "预置 old-primary 租约，先推进到租约过期但未超过 ClockSkewMs，再越过余量",
            "租约过期但未越过时钟余量时保持备机；越过租约+余量后以新任期接管",
            true,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            [
                new HaFaultDrillCheck("lease_plus_skew", "必须在租约到期且叠加 ClockSkewMs 后才接管", true,
                    $"expires={expires}, skew=500, 先验 now={expires + 400} 保持备机，再 now={clock.NowMs} 接管任期 {lease.Term}"),
                new HaFaultDrillCheck("single_writer", "时钟边界测试期间仅接管节点为唯一写入方", true, "old-primary 已过期，node-b 单方持有租约")
            ]);
    }

    [Fact]
    public async Task DatabaseConnectionUnavailableDuringPromotionRetriesWithoutRoleFlapping()
    {
        var scenario = await RunDatabaseDisconnectScenarioAsync();
        Assert.True(scenario.Passed);
        Assert.Contains(scenario.Checks, x => x.Code == "retry_without_flapping" && x.Passed);
    }

    internal static async Task<HaFaultDrillScenario> RunDatabaseDisconnectScenarioAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var root = new TempRoot("scada-ha-db-drill-");
        var witnessDir = Path.Combine(root.Path, "witness");
        Directory.CreateDirectory(witnessDir);
        await using var host = await CoordinatorHost.CreateAsync(
            root.Path, "node-a", witnessDir, preferPrimary: true, new MutableClock(),
            leaseMs: 500, clockSkewMs: 100, heartbeatMs: 100);

        // 用独占文件句柄模拟接管瞬间运行库连接断开/不可写；PromoteAsync 安装变更触发器时必须失败。
        await using var runtimeLock = new FileStream(
            host.Settings.RuntimeDbPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await host.StartAsync();
        await WaitAsync(async () =>
        {
            var lease = await host.Witness.ReadAsync(default);
            return lease?.Holder == "node-a";
        }, "节点已拿到租约但升主被数据库故障阻断", 5);
        await Task.Delay(500);
        var termDuringFault = (await host.Witness.ReadAsync(default))!.Term;
        Assert.False(host.Coordinator.IsActive);
        Assert.Equal(0, host.Coordinator.Generation);
        Assert.Equal("node-a", (await host.Witness.ReadAsync(default))!.Holder);
        await Task.Delay(300);
        Assert.Equal(termDuringFault, (await host.Witness.ReadAsync(default))!.Term);

        // 数据库恢复后必须继续完成升主；不能把租约攥在手里卡死，也不能反复升/降抖动。
        await runtimeLock.DisposeAsync();
        await WaitAsync(() => host.Coordinator.IsActive, "数据库恢复后完成接管", 8);
        Assert.Equal(1, host.Coordinator.Generation);
        await Task.Delay(500);
        Assert.True(host.Coordinator.IsActive);
        Assert.Equal(1, host.Coordinator.Generation);
        await host.StopAsync();
        return new HaFaultDrillScenario(
            "database_disconnect",
            "接管时数据库连接断开",
            "备机持有租约后，以 FileShare.None 独占运行库文件阻断 EnsureRuntimeChangeFeed；随后释放",
            "数据库断开期间保持备机不抖动；恢复后继续完成升主，代次仅增加一次",
            true,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            [
                new HaFaultDrillCheck("failed_promotion_stays_standby", "数据库不可用时不得宣称主机", true,
                    "租约已归 node-a，但 IsActive=false、Generation=0"),
                new HaFaultDrillCheck("retry_without_flapping", "数据库恢复后继续升主且不反复升/降", true,
                    "故障期间任期不变；恢复后 Generation=1；额外观察 500ms 仍为 Primary 且代次不变")
            ]);
    }

    [Fact]
    public async Task TwoInstancesWithinClockSkewBudgetNeverBothBecomePrimary()
    {
        using var root = new TempRoot("scada-ha-dual-drill-");
        var witnessDir = Path.Combine(root.Path, "witness");
        Directory.CreateDirectory(witnessDir);
        var clockA = new MutableClock { NowMs = 2_000_000, MonotonicMs = 0 };
        var clockB = new MutableClock { NowMs = 2_000_300, MonotonicMs = 0 }; // 允许的 300ms 偏差
        await using var a = await CoordinatorHost.CreateAsync(
            Path.Combine(root.Path, "a"), "node-a", witnessDir, preferPrimary: true, clockA,
            leaseMs: 1000, clockSkewMs: 500, heartbeatMs: 100);
        await using var b = await CoordinatorHost.CreateAsync(
            Path.Combine(root.Path, "b"), "node-b", witnessDir, preferPrimary: false, clockB,
            leaseMs: 1000, clockSkewMs: 500, heartbeatMs: 100);
        await a.StartAsync();
        await WaitAsync(() => a.Coordinator.IsActive, "A 先成为主机", 5);
        await b.StartAsync();

        var stop = false;
        var dual = 0;
        var monitor = Task.Run(async () =>
        {
            while (!Volatile.Read(ref stop))
            {
                if (a.Coordinator.IsActive && b.Coordinator.IsActive) Interlocked.Increment(ref dual);
                await Task.Delay(10);
            }
        });
        await Task.Delay(800);
        Assert.True(a.Coordinator.IsActive);
        Assert.False(b.Coordinator.IsActive);
        Assert.Equal(0, Volatile.Read(ref dual));

        await a.StopAsync();
        await WaitAsync(() => b.Coordinator.IsActive, "主机停止后 B 接管", 8);
        Assert.False(a.Coordinator.IsActive);
        Assert.Equal(0, Volatile.Read(ref dual));
        Volatile.Write(ref stop, true);
        await monitor;
        await b.StopAsync();
    }

    private static async Task WaitAsync(Func<bool> condition, string what, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("等待超时：" + what);
    }

    private static async Task WaitAsync(Func<Task<bool>> condition, string what, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("等待超时：" + what);
    }

    private sealed class MutableClock
    {
        public long NowMs = 10_000_000;
        public long MonotonicMs = 10_000;
    }

    private sealed class CoordinatorHost : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly ConfigFactory _config;
        private readonly RuntimeFactory _runtime;

        private CoordinatorHost(
            ScadaSettings settings, ServiceProvider services, ConfigFactory config, RuntimeFactory runtime,
            HaCoordinator coordinator, FileHaWitness witness)
        {
            Settings = settings;
            _services = services;
            _config = config;
            _runtime = runtime;
            Coordinator = coordinator;
            Witness = witness;
        }

        public ScadaSettings Settings { get; }
        public HaCoordinator Coordinator { get; }
        public FileHaWitness Witness { get; }

        public static async Task<CoordinatorHost> CreateAsync(
            string root, string nodeId, string witnessDir, bool preferPrimary, MutableClock clock,
            int leaseMs, int clockSkewMs, int heartbeatMs)
        {
            Directory.CreateDirectory(root);
            var configPath = Path.Combine(root, "config.db");
            var runtimePath = Path.Combine(root, "runtime.db");
            var historyRoot = Path.Combine(root, "history");
            Directory.CreateDirectory(historyRoot);
            var config = new ConfigFactory(configPath);
            var runtime = new RuntimeFactory(runtimePath);
            await using (var db = await config.CreateDbContextAsync()) await db.Database.MigrateAsync();
            await using (var db = await runtime.CreateDbContextAsync()) await db.Database.MigrateAsync();
            var settings = new ScadaSettings
            {
                ConfigDbPath = configPath,
                RuntimeDbPath = runtimePath,
                HistoryRoot = historyRoot,
                BackupRoot = Path.Combine(root, "backups"),
                ReportsRoot = Path.Combine(root, "reports"),
                DiagnosticsRoot = Path.Combine(root, "diagnostics")
            };
            var options = Options.Create(settings);
            var services = new ServiceCollection()
                .AddSingleton<IDbContextFactory<RuntimeDbContext>>(runtime)
                .BuildServiceProvider();
            var history = new HistoryStore(new HistoryDbFactory(options), options);
            var replication = new HaReplication(options, config, history, services, NullLogger<HaReplication>.Instance);
            var ha = new HaOptions
            {
                Enabled = true,
                NodeId = nodeId,
                SelfUrl = $"http://127.0.0.1:1/{nodeId}/",
                PeerUrl = "http://127.0.0.1:1/peer/",
                SharedKey = "ha-coordinator-drill-shared-key-0123456789",
                WitnessPath = witnessDir,
                AutoFailover = true,
                PreferPrimary = preferPrimary,
                HeartbeatMs = heartbeatMs,
                LeaseMs = leaseMs,
                PeerTimeoutMs = 100,
                ClockSkewMs = clockSkewMs,
                ConfigSyncMs = 500,
                HistorySyncMs = 200,
                RuntimeSyncMs = 200,
                StateDir = Path.Combine(root, "ha")
            };
            var coordinator = new HaCoordinator(
                Options.Create(ha), options, config, runtime, replication, NullLogger<HaCoordinator>.Instance,
                clockMs: () => Volatile.Read(ref clock.NowMs),
                monotonicMs: () => Volatile.Read(ref clock.MonotonicMs));
            return new CoordinatorHost(settings, services, config, runtime, coordinator, new FileHaWitness(witnessDir));
        }

        public Task StartAsync() => Coordinator.StartAsync(CancellationToken.None);
        public async Task StopAsync()
        {
            try { await Coordinator.StopAsync(CancellationToken.None); }
            catch (OperationCanceledException) { }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            Coordinator.Dispose();
            _services.Dispose();
        }
    }

    private sealed class ConfigFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string path) : IDbContextFactory<RuntimeDbContext>
    {
        private readonly DbContextOptions<RuntimeDbContext> _options =
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot(string prefix) => Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        public string Path { get; }
        public string Sub(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
