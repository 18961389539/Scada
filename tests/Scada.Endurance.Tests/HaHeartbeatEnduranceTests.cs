using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Server.Ha;

namespace Scada.Endurance.Tests;

/// <summary>
/// 主备心跳与防脑裂耐久：两个主备协调器共享第三方文件仲裁，持续续租并按档位反复执行
/// “主机停机释放租约 → 备机接管 → 旧主机重启回备机”，全程高频采样双主状态，双主次数必须为 0。
/// </summary>
public sealed class HaHeartbeatEnduranceTests
{
    private const string SharedKey = "p0-21-ha-endurance-shared-key-0123456789abcdef";

    [Fact]
    public async Task HeartbeatLeasePreventsDualPrimaryAcrossRepeatedFailovers()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-ha-");
        using var monitor = new EnduranceMonitor(nameof(HeartbeatLeasePreventsDualPrimaryAcrossRepeatedFailovers), profile);

        var witness = Path.Combine(temp.Path, "witness");
        Directory.CreateDirectory(witness);
        await using var a = new NodeHost("node-a", preferPrimary: true, Path.Combine(temp.Path, "a"), witness);
        await using var b = new NodeHost("node-b", preferPrimary: false, Path.Combine(temp.Path, "b"), witness);

        long dualPrimary = 0;
        long heartbeatObservations = 0;
        long failovers = 0;
        using var monitorStop = new CancellationTokenSource();
        var gate = new object();

        void SampleRoles()
        {
            var aActive = a.Coordinator?.IsActive == true;
            var bActive = b.Coordinator?.IsActive == true;
            lock (gate)
            {
                heartbeatObservations++;
                if (aActive && bActive) dualPrimary++;
            }
        }

        var roleMonitor = Task.Run(async () =>
        {
            while (!monitorStop.IsCancellationRequested)
            {
                SampleRoles();
                await Task.Delay(20);
            }
        });

        async Task WaitForAsync(Func<bool> condition, string because, TimeSpan? timeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
            while (DateTime.UtcNow < deadline)
            {
                SampleRoles();
                if (condition()) return;
                monitor.Beat();
                await Task.Delay(20);
            }
            monitor.RecordDeadlock(because);
            throw new TimeoutException(because);
        }

        async Task WaitOnePrimaryAsync(string because)
        {
            await WaitForAsync(() =>
            {
                var count = (a.Coordinator?.IsActive == true ? 1 : 0) + (b.Coordinator?.IsActive == true ? 1 : 0);
                return count == 1;
            }, because);
        }

        try
        {
            await a.StartAsync();
            await b.StartAsync();
            await WaitForAsync(() => a.Coordinator?.IsActive == true && b.Coordinator?.IsActive == false,
                "主备初始选主未形成 A 主 B 备");

            var cycles = profile.FaultCycles;
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                await WaitOnePrimaryAsync($"第 {cycle + 1} 轮故障切换前无双主");
                await Task.Delay(250);
                await WaitOnePrimaryAsync($"第 {cycle + 1} 轮心跳续租期间无双主");

                var primary = a.Coordinator?.IsActive == true ? a : b;
                var standby = ReferenceEquals(primary, a) ? b : a;
                await primary.StopAsync();
                await WaitForAsync(() => standby.Coordinator?.IsActive == true,
                    $"第 {cycle + 1} 轮主机停机后备机未接管", TimeSpan.FromSeconds(8));
                await WaitOnePrimaryAsync($"第 {cycle + 1} 轮备机接管后无双主");

                await primary.StartAsync();
                await WaitForAsync(() => primary.Coordinator?.IsActive == false,
                    $"第 {cycle + 1} 轮旧主机恢复后未回到备机", TimeSpan.FromSeconds(8));
                await WaitOnePrimaryAsync($"第 {cycle + 1} 轮旧主机回备后无双主");
                failovers++;
            }

            monitorStop.Cancel();
            await roleMonitor.WaitAsync(TimeSpan.FromSeconds(5));

            monitor.Counter("故障切换循环数", cycles);
            monitor.Counter("主备自动切换次数", failovers);
            monitor.Counter("主备心跳观测次数", heartbeatObservations);
            monitor.Counter("主备双主次数", dualPrimary);
            monitor.Counter("切换后状态", $"A={(a.Coordinator?.IsActive == true ? "Primary" : "Standby")},B={(b.Coordinator?.IsActive == true ? "Primary" : "Standby")}");
            monitor.Gate("主备双主", "0 次", $"{dualPrimary} 次（{heartbeatObservations} 次角色采样）", dualPrimary == 0);
            monitor.Gate("主备心跳", "租约持续续期且切换后无双主",
                $"{failovers}/{cycles} 轮切换完成，双主 {dualPrimary} 次，采样 {heartbeatObservations} 次",
                failovers == cycles && dualPrimary == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            monitorStop.Cancel();
            try { await roleMonitor.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            await a.StopAsync();
            await b.StopAsync();
        }
    }

    private sealed class NodeHost : IAsyncDisposable
    {
        private readonly string _nodeId;
        private readonly bool _preferPrimary;
        private readonly string _root;
        private readonly string _witness;
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private ConfigFactory? _configFactory;
        private RuntimeFactory? _runtimeFactory;
        private HaCoordinator? _coordinator;

        public NodeHost(string nodeId, bool preferPrimary, string root, string witness)
        {
            _nodeId = nodeId;
            _preferPrimary = preferPrimary;
            _root = root;
            _witness = witness;
        }

        public HaCoordinator? Coordinator => _coordinator;

        public async Task StartAsync()
        {
            if (_coordinator is not null) return;
            Directory.CreateDirectory(_root);
            var configPath = Path.Combine(_root, "config", "scada.db");
            var runtimePath = Path.Combine(_root, "runtime", "runtime.db");
            var historyRoot = Path.Combine(_root, "history");
            Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(runtimePath)!);
            Directory.CreateDirectory(historyRoot);

            _configFactory ??= new ConfigFactory(configPath);
            await using (var db = await _configFactory.CreateDbContextAsync())
                await db.Database.MigrateAsync();
            _runtimeFactory ??= new RuntimeFactory(runtimePath);
            await using (var db = await _runtimeFactory.CreateDbContextAsync())
                await db.Database.MigrateAsync();

            var settings = new ScadaSettings
            {
                ConfigDbPath = configPath,
                RuntimeDbPath = runtimePath,
                HistoryRoot = historyRoot,
                BackupRoot = Path.Combine(_root, "backups"),
                ReportsRoot = Path.Combine(_root, "reports"),
                DiagnosticsRoot = Path.Combine(_root, "diagnostics")
            };
            var options = Options.Create(settings);
            var history = new HistoryStore(new HistoryDbFactory(options), options);
            var replication = new HaReplication(options, _configFactory, history, _services, NullLogger<HaReplication>.Instance);
            var ha = new HaOptions
            {
                Enabled = true,
                NodeId = _nodeId,
                SelfUrl = $"http://127.0.0.1:1/{_nodeId}/",
                PeerUrl = $"http://127.0.0.1:1/{(_nodeId == "node-a" ? "node-b" : "node-a")}/",
                SharedKey = SharedKey,
                WitnessPath = _witness,
                AutoFailover = true,
                PreferPrimary = _preferPrimary,
                HeartbeatMs = 100,
                LeaseMs = 500,
                PeerTimeoutMs = 100,
                ClockSkewMs = 100,
                ConfigSyncMs = 1000,
                HistorySyncMs = 500,
                RuntimeSyncMs = 500,
                StateDir = Path.Combine(_root, "ha")
            };
            _coordinator = new HaCoordinator(Options.Create(ha), options, _configFactory, _runtimeFactory,
                replication, NullLogger<HaCoordinator>.Instance);
            await _coordinator.StartAsync(CancellationToken.None);
        }

        public async Task StopAsync()
        {
            var coordinator = _coordinator;
            _coordinator = null;
            if (coordinator is null) return;
            try { await coordinator.StopAsync(CancellationToken.None); } catch (OperationCanceledException) { }
            coordinator.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            _services.Dispose();
        }
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30").Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string dbPath) : IDbContextFactory<RuntimeDbContext>
    {
        private readonly DbContextOptions<RuntimeDbContext> _options =
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30").Options;

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
