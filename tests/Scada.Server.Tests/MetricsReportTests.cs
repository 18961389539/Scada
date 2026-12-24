using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Observability;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using Scada.Server.Ha;
using Scada.Server.Reports;

namespace Scada.Server.Tests;

public sealed class MetricsReportTests
{
    [Fact]
    public async Task RenderIncludesRequiredOperationalMetricsAndStaysUnder500Ms()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scada-metrics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var settings = new ScadaSettings
            {
                ConfigDbPath = Path.Combine(directory, "config.db"),
                HistoryRoot = Path.Combine(directory, "history"),
                BackupRoot = Path.Combine(directory, "backups"),
            };
            var runtimeOptions = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={Path.Combine(directory, "runtime.db")}").Options;
            var configOptions = new DbContextOptionsBuilder<ConfigDbContext>()
                .UseSqlite($"Data Source={Path.Combine(directory, "config.db")}").Options;
            await using (var runtime = new RuntimeDbContext(runtimeOptions)) await runtime.Database.EnsureCreatedAsync();
            await using (var config = new ConfigDbContext(configOptions)) await config.Database.EnsureCreatedAsync();
            var runtimeFactory = new TestFactory<RuntimeDbContext>(runtimeOptions);
            var configFactory = new TestFactory<ConfigDbContext>(configOptions);
            var replication = new HaReplication(Options.Create(settings), configFactory, null!,
                new ServiceCollection().BuildServiceProvider(), NullLogger<HaReplication>.Instance);
            var ha = new HaCoordinator(Options.Create(new HaOptions { Enabled = false, StateDir = Path.Combine(directory, "ha") }),
                Options.Create(settings), configFactory, runtimeFactory, replication, NullLogger<HaCoordinator>.Instance);
            var spool = new HistorySpool(settings.HistoryRoot);
            using var bus = new RealtimeBus();
            var watch = new SystemWatch(Options.Create(settings), bus, spool, NullLogger<SystemWatch>.Instance);
            var backups = new BackupService(Options.Create(settings), NullLogger<BackupService>.Instance, spool);
            var scheduler = new BackupScheduler(backups, Options.Create(settings), NullLogger<BackupScheduler>.Instance);
            var report = new MetricsReport(ha, new EmptyCollector(), spool, bus, watch, scheduler, backups, [], configDb: configFactory);

            CollectorMetrics.Polled(ProtocolType.ModbusTcp, 12.5, 0);
            DatabaseMetrics.Record(DatabaseMetrics.HistoryWrite, true, 4.0);
            _ = await report.RenderAsync(settings, runtimeFactory, CancellationToken.None);
            var watchScrape = Stopwatch.StartNew();
            var text = await report.RenderAsync(settings, runtimeFactory, CancellationToken.None);
            watchScrape.Stop();

            Assert.True(watchScrape.ElapsedMilliseconds < 500,
                $"/metrics 渲染耗时 {watchScrape.ElapsedMilliseconds} ms，超过 500 ms");
            foreach (var expected in new[]
            {
                "scada_collector_latency_p50_ms", "scada_collector_latency_p95_ms", "scada_collector_latency_p99_ms",
                "scada_gateway_pending_batches", "scada_gateway_pending_bytes",
                "scada_history_write_failures_total", "scada_alarm_queue_rejected_total", "scada_db_operations_total",
            })
                Assert.Contains(expected, text);
            Assert.DoesNotContain("tag_name=", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tag=", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class TestFactory<TContext>(DbContextOptions<TContext> options) : IDbContextFactory<TContext>
        where TContext : DbContext
    {
        public TContext CreateDbContext() => (TContext)Activator.CreateInstance(typeof(TContext), options)!;
    }

    private sealed class EmptyCollector : ICollectorControl
    {
        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommandExecutionResult(false, "not supported"));
        public void RequestReload() { }
    }
}
