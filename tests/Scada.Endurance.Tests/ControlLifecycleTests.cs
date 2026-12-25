using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Realtime;

namespace Scada.Endurance.Tests;

/// <summary>
/// 控制生命周期耐久：大量点动随机延迟、释放通信中断自动重试、进程重启恢复遗留租约。
/// 验收核心是“非预期重复控制 = 0、无未释放租约、无卡死”，每次按下只对应一次确认释放，重试必须使用不同命令号。
/// </summary>
public sealed class ControlLifecycleTests
{
    private static readonly ControlActor Operator = new(1, "op");

    [Fact]
    public async Task RepeatedPulsesWithRandomLatencyLeaveNoDuplicateOrOpenControl()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(RepeatedPulsesWithRandomLatencyLeaveNoDuplicateOrOpenControl), profile);
        await using var fx = await ControlFixture.CreateAsync(devices: 2, tagsPerDevice: 2);
        fx.Collector.DelaySelector = _ => Random.Shared.Next(0, 10);
        fx.Momentary.StartTimeoutForTest = TimeSpan.FromSeconds(5);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromSeconds(2);
        fx.Momentary.ReleaseRetryMsForTest = 50;

        var total = profile.ControlOperations;
        var tags = fx.Tags;
        var counts = new int[tags.Count];
        try
        {
            for (var i = 0; i < total; i++)
            {
                monitor.CheckStall();
                var tagIndex = Random.Shared.Next(tags.Count);
                var tag = tags[tagIndex];
                var pulseMs = Random.Shared.Next(1, 7);
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (true)
                {
                    var pulse = await fx.Momentary.PulseAsync(tag.Id, 1, 0, pulseMs, Operator, "endurance-pulse", Guid.NewGuid(), false, default);
                    if (pulse.Result.Success) break;
                    if (!pulse.Result.Message.Contains("旧点动租约") && !pulse.Result.Message.Contains("另一次点动保持"))
                        Assert.Fail($"第 {i + 1} 次点动失败：{pulse.Result.Message}");
                    if (DateTime.UtcNow >= deadline)
                    {
                        monitor.RecordDeadlock($"第 {i + 1} 次点动等待租约收口超时");
                        Assert.Fail($"第 {i + 1} 次点动等待租约收口超时：{pulse.Result.Message}");
                    }
                    SpinDelay(1, CancellationToken.None);
                }
                counts[tagIndex]++;
                SpinDelay(pulseMs, CancellationToken.None);
                await fx.Momentary.SweepAsync();
                var idle = await fx.Scheduler.WaitForIdleAsync(TimeSpan.FromSeconds(15));
                Assert.True(idle, $"第 {i + 1} 次点动释放调度器未在期限内空闲");
                Assert.True(fx.Collector.CompletedReleaseCountForTag(tag.Id) >= counts[tagIndex],
                    $"测点 {tag.Id} 第 {counts[tagIndex]} 次脉冲释放未完成");
            }

            await EnduranceWait.UntilAsync(
                () => fx.Momentary.ListOpen().Count == 0 && fx.Momentary.GetReleaseDiagnostics().PendingTags == 0
                    && fx.Momentary.GetReleaseDiagnostics().RunningNormal == 0
                    && fx.CountLeaseRowsAsync().GetAwaiter().GetResult() == 0,
                TimeSpan.FromSeconds(10), "等待全部租约收口", monitor);
            await EnduranceWait.UntilAsync(
                () => fx.Momentary.GetReleaseDiagnostics().Metrics.Succeeded >= total,
                TimeSpan.FromSeconds(10), "等待释放统计收口", monitor);
            var rows = await fx.CountLeaseRowsAsync();

            var completed = fx.Collector.CompletedWrites;
            var duplicates = 0L;
            for (var t = 0; t < tags.Count; t++)
            {
                var writes = fx.Collector.WritesForTag(tags[t].Id).Where(x => x.CompletedTs > 0).ToArray();
                if (writes.Length != counts[t] * 2) duplicates += Math.Abs(writes.Length - counts[t] * 2);
                for (var w = 0; w < writes.Length; w++)
                {
                    var expectedValue = w % 2 == 0 ? 1d : 0d;
                    if (!writes[w].Success || Math.Abs(writes[w].Value - expectedValue) > 1e-9) duplicates++;
                }
            }
            if (completed.Any(x => !x.Success)) duplicates += completed.Count(x => !x.Success);
            if (fx.Collector.TotalCompletedPressWrites != total) duplicates += Math.Abs(fx.Collector.TotalCompletedPressWrites - total);
            if (fx.Collector.TotalCompletedReleaseWrites != total) duplicates += Math.Abs(fx.Collector.TotalCompletedReleaseWrites - total);

            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.Equal(total, counts.Sum());
            Assert.Equal(0, rows);
            Assert.Equal(total, fx.Collector.TotalCompletedPressWrites);
            Assert.Equal(total, fx.Collector.TotalCompletedReleaseWrites);
            Assert.Equal(0, diag.PendingTags);
            Assert.Equal(0, diag.RunningNormal);
            Assert.Equal(0, diag.Metrics.Failed);
            Assert.True(diag.Metrics.Succeeded >= total);
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Empty(fx.Momentary.ListOpen());
            Assert.Empty(fx.Momentary.HealthWarnings());
            Assert.Equal(0, duplicates);

            monitor.Counter("点动次数", total);
            monitor.Counter("按下/释放完成次数", $"{fx.Collector.TotalCompletedPressWrites}/{fx.Collector.TotalCompletedReleaseWrites}");
            monitor.Counter("遗留租约行", rows);
            monitor.Counter("重复/异常控制写入", duplicates);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: duplicates, requireLatency: false);
        }
        finally
        {
            fx.Momentary.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseOutageRetriesUntilSingleConfirmedReleasePerCycle()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(ReleaseOutageRetriesUntilSingleConfirmedReleasePerCycle), profile);
        await using var fx = await ControlFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        fx.Collector.ReleaseDisconnected = true;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromMilliseconds(120);
        fx.Momentary.ReleaseRetryMsForTest = 60;

        var cycles = profile.FaultCycles;
        var duplicateControls = 0L;
        try
        {
            await fx.Momentary.StartAsync(CancellationToken.None);
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                monitor.CheckStall();
                fx.Collector.ReleaseDisconnected = true;
                var releaseWritesBefore = fx.Collector.ReleaseWritesForTag(tag.Id).Count;
                var leaseId = Guid.NewGuid();
                var press = await fx.Momentary.PressAsync(tag.Id, 1, 0, 60_000, Operator, $"outage-{cycle}", leaseId, false, default);
                if (!press.Result.Success)
                {
                    var rowsNow = await fx.CountLeaseRowsAsync();
                    var persistedNow = await fx.Momentary.ListPersistedAsync();
                    Assert.Fail($"第 {cycle + 1} 轮：{press.Result.Message}（库内租约行 {rowsNow}，持久化租约 {persistedNow.Count}）");
                }

                monitor.FaultInjected("release-comm-drop");
                var failed = await fx.Momentary.ReleaseAsync(leaseId, tag.Id, Operator, default);
                Assert.False(failed.Success);
                Assert.Equal(ReleaseStatus.ReleaseFailed, failed.Status);
                Assert.Contains("释放未完成", failed.Message);

                var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
                Assert.Equal(leaseId, persisted.Id);
                Assert.True(persisted.ReleaseRetrying);
                Assert.Equal(1, await fx.CountLeaseRowsAsync());

                // 看门狗在通信中断期间自动重试：每次尝试使用新的释放命令号。
                await EnduranceWait.UntilAsync(
                    () => fx.Collector.ReleaseWritesForTag(tag.Id).Count(x => x.CompletedTs > 0) > releaseWritesBefore + 1,
                    TimeSpan.FromSeconds(5), $"第 {cycle + 1} 轮释放失败后看门狗未自动重试", monitor);
                monitor.FaultTraced("release-comm-drop");
                Assert.Equal(1, await fx.CountLeaseRowsAsync());

                fx.Collector.ReleaseDisconnected = false;
                var cycleWrites = fx.Collector.ReleaseWritesForTag(tag.Id).Skip(releaseWritesBefore).ToArray();
                var cycleSuccesses = () => fx.Collector.ReleaseWritesForTag(tag.Id).Skip(releaseWritesBefore)
                    .Count(x => x.CompletedTs > 0 && x.Success && x.Outcome == GatewayCommandOutcome.Confirmed);
                await EnduranceWait.UntilAsync(() => cycleSuccesses() >= 1, TimeSpan.FromSeconds(6),
                    $"第 {cycle + 1} 轮通信恢复后释放未成功", monitor);
                await EnduranceWait.UntilAsync(() => fx.Momentary.ListOpen().Count == 0,
                    TimeSpan.FromSeconds(4), $"第 {cycle + 1} 轮释放成功后租约未收口", monitor);
                await EnduranceWait.UntilAsync(() => fx.CountLeaseRowsAsync().GetAwaiter().GetResult() == 0,
                    TimeSpan.FromSeconds(4), $"第 {cycle + 1} 轮释放成功后持久化租约行未清理", monitor);
                var rows = await fx.CountLeaseRowsAsync();
                Assert.Equal(0, rows);

                cycleWrites = fx.Collector.ReleaseWritesForTag(tag.Id).Skip(releaseWritesBefore).Where(x => x.CompletedTs > 0).ToArray();
                var confirmed = cycleWrites.Count(x => x.Success && x.Outcome == GatewayCommandOutcome.Confirmed);
                if (confirmed != 1) duplicateControls += Math.Abs(confirmed - 1);
                var ids = cycleWrites.Where(x => x.RequestId is not null).Select(x => x.RequestId!.Value).ToArray();
                if (ids.Length != ids.Distinct().Count()) duplicateControls++;
                if (!cycleWrites.Any(x => x.Outcome == GatewayCommandOutcome.Unknown)) duplicateControls++;
                Assert.Equal(1, confirmed);
                Assert.True(cycleWrites.Length >= 2, $"第 {cycle + 1} 轮释放尝试次数不足：{cycleWrites.Length}");
                Assert.Equal(ids.Length, ids.Distinct().Count());
                Assert.Empty(await fx.Momentary.ListPersistedAsync());
            }

            var diag = fx.Momentary.GetReleaseDiagnostics();
            Assert.Equal(0, diag.PendingTags);
            Assert.Equal(0, diag.RunningNormal);
            Assert.Empty(fx.Momentary.HealthWarnings());
            Assert.Equal(cycles, fx.Collector.TotalCompletedPressWrites);
            Assert.True(fx.Collector.TotalCompletedReleaseWrites >= cycles * 2);
            Assert.Equal(0, duplicateControls);

            monitor.Counter("故障循环次数", cycles);
            monitor.Counter("每轮确认释放次数", 1);
            monitor.Counter("重复控制/异常重试", duplicateControls);
            monitor.Gate("释放故障恢复", "通信恢复后自动重试且仅确认一次", $"{cycles} 轮全部成功，确认释放 {cycles} 次", duplicateControls == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: duplicateControls, requireLatency: false);
        }
        finally
        {
            await fx.Momentary.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            fx.Momentary.Dispose();
        }
    }

    [Fact]
    public async Task RestartRecoversPersistedLeaseAndReleasesExactlyOnce()
    {
        var profile = EnduranceProfile.Current;
        using var monitor = new EnduranceMonitor(nameof(RestartRecoversPersistedLeaseAndReleasesExactlyOnce), profile);
        await using var fx = await ControlFixture.CreateAsync(devices: 1, tagsPerDevice: 1);
        var tag = fx.Tags[0];
        var leaseId = Guid.NewGuid();
        await using (var db = fx.Runtime.CreateDbContext())
        {
            var now = ScadaTime.NowMs();
            var row = new MomentaryLease
            {
                Id = leaseId, TagId = tag.Id, ReleaseValue = 0, UserName = Operator.UserName, Source = "endurance-restart",
                Kind = MomentaryLeaseKind.Pulse, State = MomentaryLeaseState.Active, ReleaseId = Guid.NewGuid(),
                CreatedTs = now, StartDeadlineTs = now + 15_000, ExpiresTs = now + 30_000
            };
            MomentaryReleaseTarget.FromTag(tag)!.CopyTo(row);
            db.MomentaryLeases.Add(row);
            await db.SaveChangesAsync();
        }

        fx.Collector.ReleaseDisconnected = true;
        fx.Momentary.SweepIntervalForTest = TimeSpan.FromMilliseconds(15);
        fx.Momentary.ReleaseAttemptTimeoutForTest = TimeSpan.FromMilliseconds(120);
        fx.Momentary.RecoveryRetryMsForTest = 80;
        try
        {
            monitor.FaultInjected("restart-lease-with-comm-drop");
            await fx.Momentary.StartAsync(CancellationToken.None);
            await EnduranceWait.UntilAsync(
                () => fx.Collector.ReleaseWritesForTag(tag.Id).Count(x => x.CompletedTs > 0) >= 1,
                TimeSpan.FromSeconds(5), "重启恢复租约后未自动发起释放", monitor);
            monitor.FaultTraced("restart-lease-with-comm-drop");
            Assert.Equal(1, await fx.CountLeaseRowsAsync());
            var persisted = Assert.Single(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(leaseId, persisted.Id);
            Assert.True(persisted.ReleaseRetrying);

            fx.Collector.ReleaseDisconnected = false;
            await EnduranceWait.UntilAsync(
                () => fx.Collector.ReleaseWritesForTag(tag.Id).Any(x => x.CompletedTs > 0 && x.Success),
                TimeSpan.FromSeconds(5), "重启恢复租约在通信恢复后未释放成功", monitor);
            await EnduranceWait.UntilAsync(() => fx.Momentary.ListOpen().Count == 0, TimeSpan.FromSeconds(4), "重启恢复租约未收口", monitor);
            // 活动租约先移出内存、随后异步删除数据库行（删除失败会转后台重试），收口要以持久化记录真正清零为准。
            await EnduranceWait.UntilAsync(() => fx.CountLeaseRowsAsync().GetAwaiter().GetResult() == 0,
                TimeSpan.FromSeconds(4), "重启恢复租约的持久化记录未清理", monitor);
            var rows = await fx.CountLeaseRowsAsync();

            var releaseWrites = fx.Collector.ReleaseWritesForTag(tag.Id).Where(x => x.CompletedTs > 0).ToArray();
            var confirmed = releaseWrites.Count(x => x.Success && x.Outcome == GatewayCommandOutcome.Confirmed);
            var duplicateControls = confirmed == 1 ? 0 : Math.Abs(confirmed - 1);
            var ids = releaseWrites.Where(x => x.RequestId is not null).Select(x => x.RequestId!.Value).ToArray();
            if (ids.Length != ids.Distinct().Count()) duplicateControls++;
            var diag = fx.Momentary.GetReleaseDiagnostics();

            Assert.Equal(0, rows);
            Assert.Empty(await fx.Momentary.ListPersistedAsync());
            Assert.Equal(0, fx.Collector.TotalCompletedPressWrites); // 重启后绝不能重新下发按下
            Assert.Equal(1, confirmed);
            Assert.True(releaseWrites.Length >= 2);
            Assert.Equal(ids.Length, ids.Distinct().Count());
            Assert.True(diag.Metrics.EnqueuedRecovery >= 1);
            Assert.Equal(0, diag.PendingTags);
            Assert.Empty(fx.Momentary.HealthWarnings());
            Assert.Equal(0, duplicateControls);

            monitor.Counter("重启恢复租约数", 1);
            monitor.Counter("确认释放次数", confirmed);
            monitor.Counter("重启后重复按下次数", fx.Collector.TotalCompletedPressWrites);
            monitor.Counter("重复控制/异常重试", duplicateControls);
            monitor.Gate("控制重启恢复", "遗留租约自动释放且不重复下发", $"确认释放 {confirmed} 次，按下 {fx.Collector.TotalCompletedPressWrites} 次", duplicateControls == 0);
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: duplicateControls, requireLatency: false);
        }
        finally
        {
            await fx.Momentary.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            fx.Momentary.Dispose();
        }
    }

    private static void SpinDelay(int milliseconds, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Thread.SpinWait(200);
        }
    }

    private sealed class ControlFixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required IDbContextFactory<RuntimeDbContext> Runtime { get; init; }
        public required InjectableCollector Collector { get; init; }
        public required List<Tag> Tags { get; init; }
        public required MomentaryReleaseScheduler Scheduler { get; init; }
        public required MomentaryControlService Momentary { get; init; }

        public static async Task<ControlFixture> CreateAsync(int devices, int tagsPerDevice)
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-endurance-control-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var configPath = Path.Combine(root, "config.db");
            var configFactory = new ConfigFactory(configPath);
            var deviceList = new List<Device>();
            var tags = new List<Tag>();
            await using (var db = configFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                // 控制执行守卫会在下发前复核操作人仍存在、启用且具备控制权限；
                // 耐久夹具固定以 #1/op（Operator）发起命令，需在配置库登记同一账户。
                db.Users.Add(new User
                {
                    Id = 1, UserName = Operator.UserName, DisplayName = "耐久控制操作员",
                    PasswordHash = "endurance-test-only", Role = UserRole.Operator, Enabled = true
                });
                for (var d = 1; d <= devices; d++)
                    deviceList.Add(new Device { Name = $"PLC-{d}", Enabled = true, AreaId = Area.DefaultId });
                db.Devices.AddRange(deviceList);
                await db.SaveChangesAsync();
                var address = 100;
                var controlPoints = new List<ControlPoint>();
                foreach (var device in deviceList)
                for (var t = 1; t <= tagsPerDevice; t++)
                {
                    var tag = new Tag { Name = $"jog-{device.Id}-{t}", DeviceId = device.Id, DataType = TagDataType.UInt16, Writable = true, Address = address++, Scale = 1 };
                    tags.Add(tag);
                }
                db.Tags.AddRange(tags);
                await db.SaveChangesAsync();
                foreach (var tag in tags) controlPoints.Add(new ControlPoint { TagId = tag.Id, RequireConfirm = false });
                db.ControlPoints.AddRange(controlPoints);
                await db.SaveChangesAsync();
            }

            var runtimePath = Path.Combine(root, "runtime.db");
            var runtime = new RuntimeFactory(runtimePath);
            await using (var db = runtime.CreateDbContext())
                await db.Database.MigrateAsync();
            foreach (var path in new[] { configPath, runtimePath })
            {
                await using var wal = new SqliteConnection($"Data Source={path};Pooling=False");
                await wal.OpenAsync();
                await using var cmd = wal.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                await cmd.ExecuteScalarAsync();
            }

            var snapshot = new ConfigSnapshot(configFactory);
            await snapshot.ReloadAsync();
            var cache = new RealtimeCache();
            var collector = new InjectableCollector();
            var commands = new ControlCommandService(
                snapshot, collector, cache, configFactory, runtime, NullLogger<ControlCommandService>.Instance,
                Options.Create(new ScadaSettings { ControlRequireConfirmByDefault = false }), role: new StandaloneNodeRole());
            var scheduler = new MomentaryReleaseScheduler();
            var momentary = new MomentaryControlService(commands, runtime, NullLogger<MomentaryControlService>.Instance, scheduler);
            return new ControlFixture { Root = root, Runtime = runtime, Collector = collector, Tags = tags, Scheduler = scheduler, Momentary = momentary };
        }

        public async Task<int> CountLeaseRowsAsync()
        {
            await using var db = await Runtime.CreateDbContextAsync();
            return await db.MomentaryLeases.CountAsync();
        }

        public async ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 句柄释放失败不影响断言 */ }
        }
    }

    private sealed class ConfigFactory(string dbPath) : IDbContextFactory<ConfigDbContext>
    {
        private static readonly FastSqlitePragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<ConfigDbContext> _options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
            .AddInterceptors(Pragmas).Options;

        public ConfigDbContext CreateDbContext() => new(_options);
        public Task<ConfigDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class RuntimeFactory(string dbPath) : IDbContextFactory<RuntimeDbContext>
    {
        private static readonly FastSqlitePragmaInterceptor Pragmas = new();
        private readonly DbContextOptions<RuntimeDbContext> _options = new DbContextOptionsBuilder<RuntimeDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False;Default Timeout=30")
            .AddInterceptors(Pragmas).Options;

        public RuntimeDbContext CreateDbContext() => new(_options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class WriteRecord(int deviceId, int tagId, double value, Guid? requestId, long startedTs)
    {
        public int DeviceId { get; } = deviceId;
        public int TagId { get; } = tagId;
        public double Value { get; } = value;
        public Guid? RequestId { get; } = requestId;
        public long StartedTs { get; } = startedTs;
        public long CompletedTs { get; set; }
        public bool Success { get; set; }
        public GatewayCommandOutcome Outcome { get; set; }
        public WriteRecord Clone() => new(DeviceId, TagId, Value, RequestId, StartedTs)
        {
            CompletedTs = CompletedTs, Success = Success, Outcome = Outcome
        };
    }

    private sealed class InjectableCollector : ICollectorControl
    {
        private readonly object _gate = new();
        private readonly List<WriteRecord> _writes = [];
        private TaskCompletionSource _completedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ReleaseDisconnected { get; set; }
        public Func<double, int>? DelaySelector { get; set; }

        public IReadOnlyList<WriteRecord> CompletedWrites
        {
            get { lock (_gate) return _writes.Where(x => x.CompletedTs > 0).Select(x => x.Clone()).ToArray(); }
        }

        public int TotalCompletedPressWrites
        {
            get { lock (_gate) return _writes.Count(x => x.Value != 0 && x.CompletedTs > 0); }
        }

        public int TotalCompletedReleaseWrites
        {
            get { lock (_gate) return _writes.Count(x => x.Value == 0 && x.CompletedTs > 0); }
        }

        public IReadOnlyList<WriteRecord> WritesForTag(int tagId)
        {
            lock (_gate) return _writes.Where(x => x.TagId == tagId).Select(x => x.Clone()).ToArray();
        }

        public int CompletedReleaseCountForTag(int tagId)
        {
            lock (_gate) return _writes.Count(x => x.TagId == tagId && x.Value == 0 && x.CompletedTs > 0);
        }

        public IReadOnlyList<WriteRecord> ReleaseWritesForTag(int tagId) =>
            WritesForTag(tagId).Where(x => x.Value == 0).ToArray();

        public IReadOnlyList<CollectorDeviceStatus> GetStatuses() => [];
        public void RequestReload() { }
        public Task<IReadOnlyList<TagValue>> ReadAsync(int deviceId, IReadOnlyList<int> tagIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagValue>>([]);

        public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default) =>
            ExecuteWriteAsync(deviceId, tag, value, null, cancellationToken);

        public Task<CommandExecutionResult> WriteIdentifiedAsync(int deviceId, Tag tag, double value, CollectorCommandContext context, CancellationToken cancellationToken = default) =>
            ExecuteWriteAsync(deviceId, tag, value, context.RequestId, cancellationToken);

        private async Task<CommandExecutionResult> ExecuteWriteAsync(int deviceId, Tag tag, double value, Guid? requestId, CancellationToken cancellationToken)
        {
            var record = new WriteRecord(deviceId, tag.Id, value, requestId, ScadaTime.NowMs());
            int delayMs;
            bool disconnected;
            lock (_gate)
            {
                _writes.Add(record);
                delayMs = DelaySelector?.Invoke(value) ?? 0;
                disconnected = value == 0 && ReleaseDisconnected;
            }

            CommandExecutionResult result = new(false, "未执行", Outcome: GatewayCommandOutcome.Failed);
            try
            {
                if (disconnected)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    result = new CommandExecutionResult(true, "ok", value);
                }
                else
                {
                    if (delayMs > 0)
                    {
                        if (DelaySelector is not null && delayMs <= 20) SpinDelay(delayMs, cancellationToken);
                        else await Task.Delay(delayMs, cancellationToken);
                    }
                    result = new CommandExecutionResult(true, "ok", value);
                }
            }
            catch (OperationCanceledException)
            {
                result = new CommandExecutionResult(false, "通信超时，结果未知", Outcome: GatewayCommandOutcome.Unknown);
            }
            catch (Exception ex)
            {
                result = new CommandExecutionResult(false, ex.Message, Outcome: GatewayCommandOutcome.Failed);
            }
            finally
            {
                TaskCompletionSource signal;
                lock (_gate)
                {
                    record.CompletedTs = ScadaTime.NowMs();
                    record.Success = result.Success;
                    record.Outcome = result.Outcome ?? (result.Success ? GatewayCommandOutcome.Confirmed : GatewayCommandOutcome.Failed);
                    signal = _completedSignal;
                    _completedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                signal.TrySetResult();
            }
            return result;
        }
    }
}
