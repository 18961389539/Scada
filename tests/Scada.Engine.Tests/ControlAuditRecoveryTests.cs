using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class ControlAuditRecoveryTests
{
    [Fact]
    public async Task ControlWriteContinuesApiTraceAndRecordsCorrelationAndCommandId()
    {
        await using var fixture = await Fixture.CreateAsync();
        var commands = fixture.CreateCommands(fixture.NewAudit());
        var commandId = Guid.NewGuid();
        var stopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ScadaTelemetry.EngineSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "engine.control.write"
                    && Equals(activity.GetTagItem("scada.command_id"), commandId.ToString("D")))
                    stopped.TrySetResult(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var api = new Activity("api-control-request");
        api.SetIdFormat(ActivityIdFormat.W3C);
        api.Start();
        var traceId = api.TraceId.ToHexString();
        using var correlation = CorrelationContext.With(traceId);

        var result = await commands.SubmitAsync(
            new ControlSubmission(fixture.Tag.Id, 7, new ControlActor(1, "op"), ControlOrigin.Operator, "ops", RequestId: commandId), default);

        Assert.True(result.Success, result.Message);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var span = await stopped.Task.WaitAsync(timeout.Token);
        Assert.Equal(api.TraceId, span.TraceId);
        Assert.Equal(traceId, span.GetTagItem("scada.correlation_id"));
        Assert.Equal(commandId.ToString("D"), span.GetTagItem("scada.command_id"));
        Assert.Equal(traceId, result.CorrelationId);
    }

    [Fact]
    public async Task UnwritableRuntimeDb_KeepsPendingAudit_AndRecoveryWritesExactlyOnceWithoutDeviceWrite()
    {
        await using var fixture = await Fixture.CreateAsync();
        var commandId = Guid.NewGuid();
        var audit = fixture.NewAudit();
        var commands = fixture.CreateCommands(audit);

        fixture.Fault.Unwritable = true;
        var result = await commands.SubmitAsync(
            new ControlSubmission(fixture.Tag.Id, 7, new ControlActor(1, "op"), ControlOrigin.Operator, "ops", RequestId: commandId), default);

        Assert.True(result.Success);
        Assert.Equal(commandId, result.CommandId);
        Assert.Equal(1, fixture.Collector.Writes);
        Assert.Equal(0, await fixture.CountLogsAsync());

        var backlog = await audit.GetBacklogAsync();
        Assert.Equal(3, backlog.PendingCount);
        Assert.True(backlog.OldestPendingTs > 0);
        Assert.InRange(backlog.OldestPendingTs, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds());

        // 模拟服务重启：新进程使用同一补偿目录与新的 RunId。
        fixture.Fault.Unwritable = false;
        var restartedAudit = fixture.NewAudit();
        var recovery = new ControlAuditRecoveryService(restartedAudit);
        var delivered = await recovery.RecoverOnceAsync();

        Assert.Equal(3, delivered);
        Assert.Equal(0, (await restartedAudit.GetBacklogAsync()).PendingCount);
        var logs = await fixture.LoadLogsAsync();
        Assert.Equal(3, logs.Count);
        Assert.Contains(logs, x => x.CommandId == commandId.ToString() && x.EventPhase == ControlAuditPhases.Intent);
        Assert.Contains(logs, x => x.CommandId == commandId.ToString() && x.EventPhase == ControlAuditPhases.Execution);
        Assert.Contains(logs, x => x.CommandId == commandId.ToString() && x.EventPhase == ControlAuditPhases.Result && x.Result.Contains("成功"));
        Assert.Equal(1, fixture.Collector.Writes);

        // 重复补偿不会产生重复记录，补偿期间设备写入次数保持为 0。
        var again = await recovery.RecoverOnceAsync();
        Assert.Equal(0, again);
        Assert.Equal(3, await fixture.CountLogsAsync());
        Assert.Equal(1, fixture.Collector.Writes);
    }

    [Fact]
    public async Task RecoveryService_StartsDrainingAutomaticallyAfterDatabaseRecovers()
    {
        await using var fixture = await Fixture.CreateAsync();
        var audit = fixture.NewAudit();
        var commands = fixture.CreateCommands(audit);
        fixture.Fault.Unwritable = true;
        var result = await commands.SubmitAsync(new ControlSubmission(fixture.Tag.Id, 9, new ControlActor(1, "op"), ControlOrigin.Operator, "ops"), default);
        Assert.True(result.Success);
        Assert.Equal(3, (await audit.GetBacklogAsync()).PendingCount);

        fixture.Fault.Unwritable = false;
        var restartedAudit = fixture.NewAudit();
        using var recovery = new ControlAuditRecoveryService(restartedAudit, interval: TimeSpan.FromMilliseconds(150));
        await recovery.StartAsync(default);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (await fixture.CountLogsAsync() == 3 && (await restartedAudit.GetBacklogAsync()).PendingCount == 0) break;
                await Task.Delay(100);
            }
        }
        finally
        {
            await recovery.StopAsync(default);
        }

        Assert.Equal(3, await fixture.CountLogsAsync());
        Assert.Equal(0, (await restartedAudit.GetBacklogAsync()).PendingCount);
        Assert.Equal(1, fixture.Collector.Writes);
    }

    [Fact]
    public async Task LeftoverIntentFromPreviousRun_IsCompletedAsUnknown_WithoutExecutingDeviceAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        var commandId = Guid.NewGuid();
        var oldOutbox = new ControlAuditOutbox(fixture.OutboxDir);
        var intent = new OperationLog
        {
            UserName = "op",
            Ts = ScadaTime.NowMs(),
            Action = "控制意图 valve",
            TagId = fixture.Tag.Id,
            Result = "已持久化控制意图，等待执行",
            TargetType = "Control",
            TargetId = fixture.Tag.Id.ToString(),
            CommandId = commandId.ToString(),
            EventPhase = ControlAuditPhases.Intent,
            Details = JsonSerializer.Serialize(new { eventPhase = ControlAuditPhases.Intent, resultAction = "控制写入 valve", runId = oldOutbox.RunId })
        };
        await oldOutbox.EnqueueAsync(intent);

        var restartedAudit = fixture.NewAudit();
        var recovery = new ControlAuditRecoveryService(restartedAudit);
        var delivered = await recovery.RecoverOnceAsync();

        Assert.Equal(2, delivered);
        var logs = await fixture.LoadLogsAsync();
        Assert.Equal(2, logs.Count);
        var intentRow = Assert.Single(logs, x => x.EventPhase == ControlAuditPhases.Intent);
        Assert.Equal(commandId.ToString(), intentRow.CommandId);
        var resultRow = Assert.Single(logs, x => x.EventPhase == ControlAuditPhases.Result && x.CommandId == commandId.ToString());
        Assert.StartsWith("结果未知：", resultRow.Result);
        Assert.Contains("\"outcome\":\"Unknown\"", resultRow.Details);
        Assert.Equal(0, fixture.Collector.Writes);

        Assert.Equal(0, await recovery.RecoverOnceAsync());
        Assert.Equal(2, await fixture.CountLogsAsync());
    }

    [Fact]
    public async Task OrphanIntentAlreadyInRuntimeDb_IsCompletedAsUnknownOnce()
    {
        await using var fixture = await Fixture.CreateAsync();
        var commandId = Guid.NewGuid();
        await using (var runtime = await fixture.RuntimeFactory.CreateDbContextAsync())
        {
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = "op",
                Ts = ScadaTime.NowMs() - 10_000,
                Action = "控制意图 valve",
                TagId = fixture.Tag.Id,
                Result = "已持久化控制意图，等待执行",
                TargetType = "Control",
                TargetId = fixture.Tag.Id.ToString(),
                CommandId = commandId.ToString(),
                EventPhase = ControlAuditPhases.Intent,
                Details = JsonSerializer.Serialize(new { eventPhase = ControlAuditPhases.Intent, resultAction = "控制写入 valve", runId = "previous-run" })
            });
            await runtime.SaveChangesAsync();
        }

        var audit = fixture.NewAudit();
        var recovery = new ControlAuditRecoveryService(audit);
        Assert.Equal(1, await recovery.RecoverOnceAsync());
        Assert.Equal(0, await recovery.RecoverOnceAsync());

        var logs = await fixture.LoadLogsAsync();
        Assert.Equal(2, logs.Count);
        var resultRow = Assert.Single(logs, x => x.EventPhase == ControlAuditPhases.Result);
        Assert.StartsWith("结果未知：", resultRow.Result);
        Assert.Equal(0, fixture.Collector.Writes);
    }

    [Fact]
    public async Task UnpersistableIntent_RejectsHighRiskControl_ButEmergencyReleaseStillExecutes()
    {
        await using var fixture = await Fixture.CreateAsync();
        // 用一个普通文件占住补偿目录路径，模拟本地补偿队列不可写。
        var blockedOutboxPath = Path.Combine(fixture.Root, "blocked-outbox");
        await File.WriteAllTextAsync(blockedOutboxPath, "occupied");
        fixture.Fault.Unwritable = true;
        var audit = new ControlAuditService(fixture.RuntimeFactory, new ControlAuditOutbox(blockedOutboxPath), NullLogger<ControlAuditService>.Instance);
        var commands = fixture.CreateCommands(audit);

        var refused = await commands.SubmitAsync(
            new ControlSubmission(fixture.Tag.Id, 4, new ControlActor(1, "op"), ControlOrigin.Operator, "ops"), default);
        Assert.False(refused.Success);
        Assert.Equal(GatewayCommandOutcome.NotSent, refused.Outcome);
        Assert.Contains("控制审计意图无法持久化", refused.Message);
        Assert.Equal(0, fixture.Collector.Writes);

        // 失电优先释放属于紧急路径：审计存储不可用时仍要执行设备释放。
        var release = await commands.SubmitMomentaryReleaseAsync(
            fixture.Tag.Id, 0, new ControlActor(1, "op"), "ops", null, default);
        Assert.True(release.Success);
        Assert.Equal(1, fixture.Collector.Writes);
    }

    [Fact]
    public async Task CollectorException_RecordsUnknownResult_AndDoesNotAutoResend()
    {
        await using var fixture = await Fixture.CreateAsync();
        var audit = fixture.NewAudit();
        var commands = fixture.CreateCommands(audit);
        fixture.Collector.ThrowOnWrite = true;

        var result = await commands.SubmitAsync(
            new ControlSubmission(fixture.Tag.Id, 3, new ControlActor(1, "op"), ControlOrigin.Operator, "ops"), default);

        Assert.Equal(GatewayCommandOutcome.Unknown, result.Outcome);
        Assert.False(result.Success);
        var logs = await fixture.LoadLogsAsync();
        Assert.Equal(3, logs.Count);
        var resultRow = Assert.Single(logs, x => x.EventPhase == ControlAuditPhases.Result);
        Assert.StartsWith("结果未知：", resultRow.Result);
        Assert.Contains("\"outcome\":\"Unknown\"", resultRow.Details);
        Assert.Equal(0, await audit.DrainPendingAsync());
        Assert.Equal(0, fixture.Collector.Writes);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ConfigFactory _configFactory;

        private Fixture(string root, ConfigFactory configFactory, SwitchableRuntimeFactory runtimeFactory,
            ReadOnlyFaultInterceptor fault, ConfigSnapshot snapshot, RealtimeCache cache, RecordingCollector collector, Tag tag)
        {
            Root = root;
            _configFactory = configFactory;
            RuntimeFactory = runtimeFactory;
            Fault = fault;
            Snapshot = snapshot;
            Cache = cache;
            Collector = collector;
            Tag = tag;
            OutboxDir = Path.Combine(root, "control-audit-outbox");
        }

        public string Root { get; }
        public string OutboxDir { get; }
        public SwitchableRuntimeFactory RuntimeFactory { get; }
        public ReadOnlyFaultInterceptor Fault { get; }
        public ConfigSnapshot Snapshot { get; }
        public RealtimeCache Cache { get; }
        public RecordingCollector Collector { get; }
        public Tag Tag { get; }

        public ControlAuditService NewAudit(string? outboxDir = null) =>
            new(RuntimeFactory, new ControlAuditOutbox(outboxDir ?? OutboxDir), NullLogger<ControlAuditService>.Instance);

        public ControlCommandService CreateCommands(ControlAuditService audit) =>
            new(Snapshot, Collector, Cache, _configFactory, RuntimeFactory, NullLogger<ControlCommandService>.Instance,
                Options.Create(new ScadaSettings { ControlRequireConfirmByDefault = false }), role: new StandaloneNodeRole(), auditService: audit);

        public async Task<int> CountLogsAsync()
        {
            await using var runtime = await RuntimeFactory.CreateDbContextAsync();
            return await runtime.OperationLogs.CountAsync();
        }

        public async Task<List<OperationLog>> LoadLogsAsync()
        {
            await using var runtime = await RuntimeFactory.CreateDbContextAsync();
            return await runtime.OperationLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-control-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var configPath = Path.Combine(root, "config.db");
            var configFactory = new ConfigFactory(configPath);
            var device = new Device { Name = "PLC", Enabled = true, AreaId = Area.DefaultId };
            var tag = new Tag { Name = "valve", DeviceId = 0, DataType = TagDataType.UInt16, Writable = true, Address = 100, Scale = 1 };
            await using (var db = configFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new User { Id = 1, UserName = "op", Role = UserRole.Operator, Enabled = true });
                db.Devices.Add(device);
                await db.SaveChangesAsync();
                tag.DeviceId = device.Id;
                db.Tags.Add(tag);
                await db.SaveChangesAsync();
                db.ControlPoints.Add(new ControlPoint { TagId = tag.Id, RequireConfirm = false });
                await db.SaveChangesAsync();
            }

            var runtimePath = Path.Combine(root, "runtime.db");
            var fault = new ReadOnlyFaultInterceptor();
            var runtimeOptions = new DbContextOptionsBuilder<RuntimeDbContext>()
                .UseSqlite($"Data Source={runtimePath};Pooling=False")
                .AddInterceptors(fault)
                .Options;
            await using (var migrate = new RuntimeDbContext(runtimeOptions)) await migrate.Database.MigrateAsync();
            var runtimeFactory = new SwitchableRuntimeFactory(runtimeOptions);

            var snapshot = new ConfigSnapshot(configFactory);
            await snapshot.ReloadAsync();
            return new Fixture(root, configFactory, runtimeFactory, fault, snapshot, new RealtimeCache(), new RecordingCollector(), tag);
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 句柄释放失败不影响断言 */ }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False").Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class SwitchableRuntimeFactory(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    // 模拟运行库只读：SELECT 正常，任何写入命令直接报 SQLite readonly 错误。
    private sealed class ReadOnlyFaultInterceptor : DbCommandInterceptor
    {
        public volatile bool Unwritable;

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            ThrowIfWrite(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            ThrowIfWrite(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            if (Unwritable) throw ReadOnly();
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Unwritable) throw ReadOnly();
            return ValueTask.FromResult(result);
        }

        private void ThrowIfWrite(DbCommand command)
        {
            if (!Unwritable) return;
            var text = command.CommandText.TrimStart();
            if (text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("REPLACE", StringComparison.OrdinalIgnoreCase))
                throw ReadOnly();
        }

        private static SqliteException ReadOnly() => new("attempt to write a readonly database", 8);
    }

    private sealed class RecordingCollector : ICollectorControl
    {
        public int Writes { get; private set; }
        public bool ThrowOnWrite { get; set; }

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }

        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            WriteIdentifiedAsync(deviceId, tag, value, new CollectorCommandContext(null, null, "test"), cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite) throw new InvalidOperationException("simulated collector failure");
            Writes++;
            return Task.FromResult(new CommandExecutionResult(true, "ok", value, GatewayCommandOutcome.Confirmed, context.RequestId));
        }
    }
}
