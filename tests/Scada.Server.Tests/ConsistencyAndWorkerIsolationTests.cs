using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// P0-7 / P0-8 故障隔离与跨库一致性验收：Worker 分级熔断、readiness 降级、
/// 六类跨库故障中的审计发件箱积压、网关序号缺口、控制命令孤立与幂等修复审计。
/// </summary>
public sealed class ConsistencyAndWorkerIsolationTests
{
    private static WebApplicationFactory<Program> CreateHost(string root) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
            builder.UseSetting("Scada:RuntimeDbPath", Path.Combine(root, "runtime.db"));
            builder.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
            builder.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
            builder.UseSetting("Scada:SeedDemoData", "false");
            builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            builder.UseSetting("Scada:FullBackupIntervalHours", "0");
            builder.UseSetting("Jwt:Key", "consistency-worker-isolation-tests-signing-key-0123");
        });

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-b4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void NonCoreFailureDoesNotDegradeReadinessButCoreFailureDoesAndSafeStops()
    {
        var workers = new WorkerHealthRegistry();
        var safeStops = 0;
        workers.Register("AiDiagnosisJobService", WorkerTier.NonCore, retryLimit: 2);
        workers.Register("AlarmEngine", WorkerTier.CoreSafety, retryLimit: 2);
        workers.Register("DeviceAcquisitionPathService", WorkerTier.CoreSafety, retryLimit: 2, safeStop: () => safeStops++);

        for (var i = 0; i < 4; i++) workers.RecordFailure("AiDiagnosisJobService", "ai stuck");
        Assert.True(workers.IsCoreReady);
        Assert.Equal(WorkerHealthStatus.CircuitOpen, workers.Snapshot().Workers
            .Single(x => x.Name == "AiDiagnosisJobService").Status);

        for (var i = 0; i < 2; i++) workers.RecordFailure("DeviceAcquisitionPathService", "polling failed", safeStop: true);
        Assert.False(workers.IsCoreReady);
        Assert.Equal(1, safeStops);
        Assert.Contains("worker_deviceacquisitionpathservice_circuit_open",
            workers.HealthWarnings().Select(x => x.Code));
        Assert.Equal("error", workers.HealthWarnings()
            .First(x => x.Code == "worker_deviceacquisitionpathservice_circuit_open").Severity);

        workers.Reset("DeviceAcquisitionPathService");
        Assert.True(workers.IsCoreReady);
    }

    [Fact]
    public async Task SupervisedTickIsolatesExceptionAndRecordsFailure()
    {
        var workers = new WorkerHealthRegistry();
        workers.Register("AiDiagnosisJobService", WorkerTier.NonCore, retryLimit: 3);

        for (var i = 0; i < 3; i++)
            await workers.RunTickAsync("AiDiagnosisJobService", _ => throw new InvalidOperationException("simulated hang"), CancellationToken.None);

        var entry = Assert.Single(workers.Snapshot().Workers);
        Assert.Equal(3, entry.FailureCount);
        Assert.Equal(WorkerHealthStatus.CircuitOpen, entry.Status);
        Assert.True(workers.IsCoreReady);
    }

    [Fact]
    public void QueueFullEmitsWarningWithoutDegradingCoreReadiness()
    {
        var workers = new WorkerHealthRegistry();
        workers.Register("HistoryWriterService", WorkerTier.CoreData, queueCapacity: 10);
        workers.SetQueueDepth("HistoryWriterService", 10);
        Assert.True(workers.IsCoreReady);
        Assert.Contains("worker_historywriterservice_queue_full", workers.HealthWarnings().Select(x => x.Code));
    }

    [Fact]
    public async Task ReadinessEndpointReturns503OnCoreWorkerCircuitOpenAndRecovers()
    {
        var root = NewRoot();
        try
        {
            using var host = CreateHost(root);
            _ = host.Server;
            using var client = host.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ready")).StatusCode);

            var workers = host.Services.GetRequiredService<WorkerHealthRegistry>();
            // 默认重试上限 3（由 Program.cs 的 WorkerCatalog 登记），连续 3 次失败进入熔断。
            for (var i = 0; i < 3; i++) workers.RecordFailure("AlarmEngine", "simulated alarm engine down", safeStop: true);
            Assert.False(workers.IsCoreReady);

            var degraded = await client.GetAsync("/ready");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, degraded.StatusCode);
            using var body = JsonDocument.Parse(await degraded.Content.ReadAsStringAsync());
            Assert.False(body.RootElement.GetProperty("coreReady").GetBoolean());
            Assert.Contains("AlarmEngine", body.RootElement.GetProperty("failedWorkers").EnumerateArray().Select(x => x.GetString()));

            workers.Reset("AlarmEngine");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ready")).StatusCode);
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }

    [Fact]
    public async Task ConsistencyChecksDetectSeededFaultsAndRepairsAreIdempotent()
    {
        var root = NewRoot();
        try
        {
            using var host = CreateHost(root);
            _ = host.Server;
            var consistency = host.Services.GetRequiredService<ConsistencyService>();
            var now = ScadaTime.NowMs();

            await using (var config = host.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContext())
            {
                config.AuditOutbox.Add(new AuditOutboxEntry
                {
                    CreatedTs = now - 10 * 60_000, Attempts = 2, NextAttemptTs = now - 1000,
                    Payload = "{}"
                });
                await config.SaveChangesAsync();
            }
            await using (var runtime = host.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContext())
            {
                var stream = Guid.NewGuid();
                runtime.GatewayInbox.AddRange(
                    new GatewayInboxBatch { GatewayId = 1, StreamId = stream, Sequence = 1, ReceivedTs = now, NextAttemptTs = now },
                    new GatewayInboxBatch { GatewayId = 1, StreamId = stream, Sequence = 3, ReceivedTs = now, NextAttemptTs = now });
                runtime.LocalControlCommands.Add(new LocalControlCommand
                {
                    Id = Guid.NewGuid(), DeviceId = 1, TagId = 1, State = "Pending",
                    CreatedTs = now - 20 * 60_000, CorrelationId = "seed-orphan"
                });
                await runtime.SaveChangesAsync();
            }

            var checks = await consistency.CheckAllAsync();
            Assert.Equal(3, checks.Count(x => !x.Healthy));

            var correlation = "b4-repair-probe";
            var first = await consistency.RepairAsync(ConsistencyService.ControlCommandOrphan, correlation);
            var second = await consistency.RepairAsync(ConsistencyService.ControlCommandOrphan, correlation);
            Assert.True(first.Repaired);
            Assert.Equal("无需修复：检查已一致", second.Detail);

            var outboxRepair = await consistency.RepairAsync(ConsistencyService.AuditOutboxStale, correlation);
            Assert.True(outboxRepair.Repaired);
            var gapRepair = await consistency.RepairAsync(ConsistencyService.GatewayInboxSequenceGap, correlation);
            Assert.False(gapRepair.Repaired, "序号缺口只能报告等待网关重传，不能凭空补造数据");

            await using var verify = host.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContext();
            Assert.Equal(3, await verify.ConsistencyChecks.CountAsync());
            Assert.Equal(0, await verify.LocalControlCommands.CountAsync(x => x.State == "Pending" && x.CreatedTs < now - 10 * 60_000));
            // 同一 CorrelationId 的修复审计只落一行，重复执行不产生重复数据。
            Assert.Equal(1, await verify.OperationLogs.CountAsync(x =>
                x.CommandId == $"consistency-repair:{correlation}:{ConsistencyService.ControlCommandOrphan}"));
        }
        finally { TestSqlite.TryDeleteDirectory(root); }
    }
}
