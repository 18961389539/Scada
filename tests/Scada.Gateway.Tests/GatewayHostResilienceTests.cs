using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Gateway;
using Scada.Gateway.Hosting;

namespace Scada.Gateway.Tests;

// 评审项 38：网关宿主五态、最后一次确认配置的保留、升级前驱动兼容性校验与单实例约束。
public class GatewayHostResilienceTests
{
    [Fact]
    public async Task CenterProtocolRejectionMovesGatewayToFailedInsteadOfSilentRetryLoop()
    {
        await using var rig = await HostRig.CreateAsync();
        rig.Incompatible = true;
        var agent = rig.NewAgent(); await agent.StartAsync(default);
        try
        {
            await Until(async () => await rig.StatusAsync() is { } s
                && s.TryGetProperty("lifecycleState", out var state) && state.GetString() == GatewayLifecycleStates.Failed);
            var status = (await rig.StatusAsync())!;
            Assert.Contains("不兼容", status.GetProperty("error").GetString());
            Assert.Contains("不兼容", status.GetProperty("lifecycle").GetProperty("reason").GetString());
            Assert.Equal(GatewayLifecycleStates.Failed, status.GetProperty("lifecycle").GetProperty("state").GetString());
            Assert.Equal(0, rig.Runtime.Starts);
        }
        finally { await agent.StopAsync(default); agent.Dispose(); }
    }

    [Fact]
    public async Task OfflineColdStartShowsFiveFacetsSeparatelyAndKeepsConfirmedConfiguration()
    {
        await using var rig = await HostRig.CreateAsync();
        var first = rig.NewAgent(); await first.StartAsync(default);
        await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
        await first.StopAsync(default); first.Dispose();

        rig.Offline = true; // 断网：中心不可达
        var second = rig.NewAgent(); await second.StartAsync(default);
        try
        {
            await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "OfflineCollecting");
            var status = (await rig.StatusAsync())!;
            var health = status.GetProperty("health");
            Assert.True(health.GetProperty("processAlive").GetProperty("ok").GetBoolean());
            Assert.True(health.GetProperty("configurationUsable").GetProperty("ok").GetBoolean());
            Assert.True(health.GetProperty("acquisitionValid").GetProperty("ok").GetBoolean());
            Assert.False(health.GetProperty("uploadSmooth").GetProperty("ok").GetBoolean());
            Assert.False(health.GetProperty("commandDispatchAllowed").GetProperty("ok").GetBoolean());
            Assert.Contains("中心", health.GetProperty("uploadSmooth").GetProperty("detail").GetString());
            Assert.Equal(rig.Revision, status.GetProperty("lastConfirmedRevision").GetString());
            Assert.Equal(rig.Revision, status.GetProperty("revision").GetString());
            Assert.Equal(rig.Revision, rig.Runtime.Configuration?.Revision);
            var saved = await rig.Cache.LoadAsync(default);
            Assert.True(saved.Confirmed); Assert.False(saved.Blocked); Assert.Equal(rig.Revision, saved.Configuration?.Revision);
        }
        finally { await second.StopAsync(default); second.Dispose(); }
    }

    [Fact]
    public async Task DisabledOldConfigurationStopsCachedAcquisitionAndIsNotReusedAfterOfflineRestart()
    {
        await using var rig = await HostRig.CreateAsync();
        var first = rig.NewAgent(); await first.StartAsync(default);
        await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
        await first.StopAsync(default); first.Dispose();

        rig.Offline = true;
        var second = rig.NewAgent(); await second.StartAsync(default);
        await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "OfflineCollecting");
        var secondInstance = (await rig.StatusAsync())!.GetProperty("instanceId").GetString();

        // 中心恢复后拒绝了这台网关（旧配置/身份被禁用）：停止采集并持久化阻止状态，而不是继续用缓存配置。
        rig.Offline = false; rig.Revoked = true;
        await Until(async () => (await rig.Cache.LoadAsync(default)).Blocked);
        await Until(() => Task.FromResult(rig.Runtime.Configuration is null));
        await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "Blocked");
        var blocked = (await rig.StatusAsync())!.GetProperty("health");
        Assert.True(blocked.GetProperty("processAlive").GetProperty("ok").GetBoolean());
        Assert.False(blocked.GetProperty("configurationUsable").GetProperty("ok").GetBoolean());
        Assert.False(blocked.GetProperty("acquisitionValid").GetProperty("ok").GetBoolean());
        Assert.False(blocked.GetProperty("commandDispatchAllowed").GetProperty("ok").GetBoolean());
        await second.StopAsync(default); second.Dispose();

        // 之后即使断网重启，也不能再用被禁用的旧配置离线冷启动。
        rig.Offline = true;
        var starts = rig.Runtime.Starts;
        var third = rig.NewAgent(); await third.StartAsync(default);
        try
        {
            await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "Blocked" && s.GetProperty("instanceId").GetString() != secondInstance);
            var status = (await rig.StatusAsync())!;
            Assert.Equal("Blocked", status.GetProperty("state").GetString());
            Assert.Null(rig.Runtime.Configuration); Assert.Equal(starts, rig.Runtime.Starts);
            var saved = await rig.Cache.LoadAsync(default);
            Assert.True(saved.Blocked); Assert.False(saved.Confirmed);
            Assert.False(status.GetProperty("health").GetProperty("configurationUsable").GetProperty("ok").GetBoolean());
        }
        finally { await third.StopAsync(default); third.Dispose(); }
    }

    [Fact]
    public async Task DriverLoadFailureAfterUpgradeKeepsConfirmedConfigQueueAndCommandRecordsForRollback()
    {
        await using var rig = await HostRig.CreateAsync();
        var first = rig.NewAgent(); await first.StartAsync(default);
        await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
        await first.StopAsync(default); first.Dispose();

        // 升级前已存在：未上传批次与命令记录。
        var now = ScadaTime.NowMs();
        await rig.Store.AppendAsync(1, rig.Revision, [new TagValue(1, 42, TagQuality.Good, now)]);
        await rig.Store.ReserveCommandAsync(new GatewayCommand(Guid.NewGuid(), 1, 1, 5, rig.Revision, now, now + 60000), now);

        // 升级到新程序后，当前版本的驱动加载不了上次确认的配置（例如缺少 IEC 61850 驱动插件）。
        rig.Runtime.ValidateFailure = _ => new InvalidDataException("驱动不可用：IEC 61850 驱动插件未安装");
        var upgraded = rig.NewAgent(); await upgraded.StartAsync(default);
        try
        {
            await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "AcquisitionStartFailed");
            var status = (await rig.StatusAsync())!;
            var health = status.GetProperty("health");
            Assert.True(health.GetProperty("processAlive").GetProperty("ok").GetBoolean());
            Assert.True(health.GetProperty("configurationUsable").GetProperty("ok").GetBoolean());
            Assert.False(health.GetProperty("acquisitionValid").GetProperty("ok").GetBoolean());
            Assert.Contains("驱动", health.GetProperty("acquisitionValid").GetProperty("detail").GetString());
            Assert.False(health.GetProperty("commandDispatchAllowed").GetProperty("ok").GetBoolean());
            Assert.Null(rig.Runtime.Configuration);

            // 确认状态没有被破坏：最后一次确认的配置仍在，未上传队列与命令记录原样保留。
            var saved = await rig.Cache.LoadAsync(default);
            Assert.True(saved.Confirmed); Assert.False(saved.Blocked); Assert.Equal(rig.Revision, saved.Configuration?.Revision);
            Assert.Equal(1, (await rig.Store.StatusAsync()).PendingBatches);
            Assert.Equal(1, (await rig.Store.GetCommandJournalStatusAsync()).Total);
            // 中心心跳收到的是"配置尚未应用"和明确的失败原因，而不是含糊的离线或成功。
            await Until(() => Task.FromResult(rig.Heartbeats.Any(x => x.Error is not null && x.Error.Contains("驱动"))));
            Assert.Contains(rig.Heartbeats, x => x.AppliedRevision is null && x.Health is { AcquisitionValid: { Ok: false }, ConfigurationUsable: { Ok: true } });
        }
        finally { await upgraded.StopAsync(default); upgraded.Dispose(); }

        // 回退到旧程序（离线）：旧程序用保留的最后一次确认配置恢复采集，未上传队列与命令记录仍在。
        rig.Runtime.ValidateFailure = null; rig.Offline = true;
        var rolledBack = rig.NewAgent(); await rolledBack.StartAsync(default);
        try
        {
            await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() == "OfflineCollecting");
            var status = (await rig.StatusAsync())!;
            var health = status.GetProperty("health");
            Assert.Equal(rig.Revision, rig.Runtime.Configuration?.Revision);
            Assert.True(health.GetProperty("configurationUsable").GetProperty("ok").GetBoolean());
            Assert.True(health.GetProperty("acquisitionValid").GetProperty("ok").GetBoolean());
            Assert.False(health.GetProperty("uploadSmooth").GetProperty("ok").GetBoolean());
            Assert.False(health.GetProperty("commandDispatchAllowed").GetProperty("ok").GetBoolean());
            Assert.Equal(1, (await rig.Store.StatusAsync()).PendingBatches);
            Assert.Equal(1, (await rig.Store.GetCommandJournalStatusAsync()).Total);
        }
        finally { await rolledBack.StopAsync(default); rolledBack.Dispose(); }
    }

    [Fact]
    public async Task SecondHostCannotStartWhileOldServiceStillHoldsTheLeaseAndCannotTouchState()
    {
        await using var rig = await HostRig.CreateAsync();
        var first = rig.NewAgent(); await first.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            await Until(async () => await rig.StatusAsync() is { } s && s.GetProperty("state").GetString() is { Length: > 0 });
            var before = (await rig.StatusAsync())!;
            var instanceBefore = before.GetProperty("instanceId").GetString();
            var startsBefore = rig.Runtime.Starts;
            var savedBefore = await rig.Cache.LoadAsync(default);

            Assert.Throws<IOException>(() => rig.Store.AcquireProcessLease());

            // 旧服务尚未退出时启动第二个宿主：拿不到进程租约，不启动采集、不写状态、不改配置缓存。
            var exitCode = Environment.ExitCode;
            var second = rig.NewAgent(); await second.StartAsync(default);
            try
            {
                await Until(() => Task.FromResult(second.ExecuteTask?.IsCompleted == true));
                Assert.Equal(startsBefore, rig.Runtime.Starts);
                Assert.Equal(instanceBefore, (await rig.StatusAsync())!.GetProperty("instanceId").GetString());
                var savedAfter = await rig.Cache.LoadAsync(default);
                Assert.Equal(savedBefore.Confirmed, savedAfter.Confirmed); Assert.Equal(savedBefore.Blocked, savedAfter.Blocked);
                Assert.Equal(savedBefore.KeyStamp, savedAfter.KeyStamp); Assert.Equal(savedBefore.Configuration?.Revision, savedAfter.Configuration?.Revision);
            }
            finally { second.Dispose(); Environment.ExitCode = exitCode; }

            // 旧服务正常退出后才释放租约，下一个实例才能成为唯一有效工作实例。
            await first.StopAsync(default);
            using var lease = rig.Store.AcquireProcessLease();
        }
        finally { await first.StopAsync(default); first.Dispose(); }
    }

    [Fact]
    public async Task UpgradeCheckRejectsDriverOrIdentityIncompatibleConfirmedConfiguration()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var options = new GatewayAgentOptions { ServerUrl = "https://center.example/", GatewayId = 1, Token = new string('t', 43), DataRoot = temp.Root };
        options.Validate();

        // 没有已确认配置（首次安装）：跳过兼容性检查，直接通过。
        Assert.Equal(GatewayUpgradeCheck.ExitOk, GatewayUpgradeCheck.Run(options));

        var revision = new string('c', 64);
        var incompatible = new GatewayConfiguration(revision,
            [new GatewayDeviceConfiguration(new Device { Id = 1, Name = "IED-1", GatewayId = 1, Protocol = ProtocolType.Iec61850, Enabled = true }, null)], []);
        await GatewayConfirmedSnapshotStore.WriteAsync(options, incompatible, ScadaTime.NowMs(), default);
        // 本机没有对应驱动插件：升级前必须拒绝，而不是升级后才发现采集起不来。
        Assert.Equal(GatewayUpgradeCheck.ExitIncompatible, GatewayUpgradeCheck.Run(options));

        // 身份不一致的快照（别的网关的配置）同样拒绝。
        await GatewayConfirmedSnapshotStore.WriteAsync(options, incompatible with { Devices = [], Tags = [] }, ScadaTime.NowMs(), default);
        var snapshotPath = GatewayConfirmedSnapshotStore.PathFor(options);
        var snapshotJson = await File.ReadAllTextAsync(snapshotPath);
        await File.WriteAllTextAsync(snapshotPath, snapshotJson.Replace("\"gatewayId\":1", "\"gatewayId\":99"));
        Assert.Equal(GatewayUpgradeCheck.ExitIncompatible, GatewayUpgradeCheck.Run(options));

        // 兼容的空配置通过，且快照不包含设备口令。
        var plain = new GatewayConfiguration(revision,
            [new GatewayDeviceConfiguration(new Device { Id = 1, Name = "PLC-1", GatewayId = 1, Protocol = ProtocolType.ModbusTcp, Host = "10.0.0.5", Enabled = true }, "secret-pass")], []);
        await GatewayConfirmedSnapshotStore.WriteAsync(options, plain, ScadaTime.NowMs(), default);
        var text = await File.ReadAllTextAsync(snapshotPath);
        Assert.DoesNotContain("secret-pass", text);
        Assert.Equal(GatewayUpgradeCheck.ExitOk, GatewayUpgradeCheck.Run(options));
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!await condition()) await Task.Delay(25, timeout.Token);
    }

    private sealed class HostRig : IAsyncDisposable
    {
        private readonly GatewayAgentStoreTests.StoreDirectory _temp = new();
        private WebApplication _server = null!;
        private GatewayAgentClient _client = null!;
        public GatewayAgentStore Store = null!;
        public GatewayConfigurationCache Cache = null!;
        public GatewayAgentOptions Options = null!;
        public readonly FakeRuntime Runtime = new();
        public GatewayConfiguration Configuration = new(new string('A', 64), [], []);
        public volatile bool Offline, Revoked, Incompatible;
        public readonly ConcurrentQueue<GatewayHeartbeat> Heartbeats = new();
        public string Revision => Configuration.Revision;
        private readonly List<GatewayAgentService> _agents = [];

        public static async Task<HostRig> CreateAsync()
        {
            var rig = new HostRig(); rig.Store = rig._temp.Open();
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
            rig._server = builder.Build(); var sessionId = Guid.NewGuid();
            rig._server.Map("/api/gateway-agent/{action}", async (HttpContext http, string action) =>
            {
                if (rig.Offline) return Results.StatusCode(503);
                if (rig.Revoked) return Results.Unauthorized();
                if (rig.Incompatible && action == "hello")
                    return Results.Json(new { code = "gateway.version_incompatible", message = "版本不兼容，拒绝连接" }, statusCode: 426);
                var now = ScadaTime.NowMs();
                switch (action)
                {
                    case "hello": return Results.Json(new GatewaySession(1, sessionId, now, now + 30000, 0), GatewayProtocol.Json);
                    case "configuration": return http.Request.Headers.IfNoneMatch == $"\"{rig.Configuration.Revision}\"" ? Results.StatusCode(304) : Results.Json(rig.Configuration, GatewayProtocol.Json);
                    case "commands": return Results.Json(new GatewayCommandOffers(now, []), GatewayProtocol.Json);
                    case "heartbeat":
                        var heartbeat = await http.Request.ReadFromJsonAsync<GatewayHeartbeat>(GatewayProtocol.Json);
                        rig.Heartbeats.Enqueue(heartbeat!);
                        return Results.Json(new GatewaySession(1, sessionId, now, now + 30000, 0), GatewayProtocol.Json);
                    case "goodbye": return Results.Json(new GatewayAcknowledgement(rig.Store.StreamId, 0), GatewayProtocol.Json);
                    default: return Results.NotFound();
                }
            });
            await rig._server.StartAsync();
            var url = rig._server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            rig.Options = new GatewayAgentOptions { ServerUrl = url, GatewayId = 1, Token = new string('x', 43), DataRoot = rig._temp.Root,
                AllowLoopbackHttp = true, HeartbeatIntervalMs = 500, ConfigurationPollMs = 500, HttpTimeoutMs = 1000, RetryDelayMs = 100 };
            rig.Options.Validate(); rig.Cache = new(rig.Store, new EphemeralDataProtectionProvider(), rig.Options); rig._client = new(rig.Options);
            await rig.Cache.LoadAsync(default);
            return rig;
        }

        public GatewayAgentService NewAgent()
        {
            var agent = new GatewayAgentService(Options, Store, Cache, Runtime, _client,
                new GatewayCommandRunner(Store, _client, Runtime, new EphemeralDataProtectionProvider()),
                new GatewayEngineeringRunner(Options, Runtime), new Lifetime(), NullLogger<GatewayAgentService>.Instance);
            _agents.Add(agent); return agent;
        }

        private static readonly JsonElement MissingStatus = JsonDocument.Parse("{\"state\":\"\",\"instanceId\":\"\"}").RootElement.Clone();

        public async Task<JsonElement> StatusAsync()
        {
            var path = Path.Combine(_temp.Root, "status.json");
            try
            {
                if (!File.Exists(path)) return MissingStatus;
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                return document.RootElement.Clone();
            }
            catch (IOException) { return MissingStatus; }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var agent in _agents) { try { await agent.StopAsync(default); } catch { } agent.Dispose(); }
            _client.Dispose(); await _server.DisposeAsync(); _temp.Dispose();
        }
    }

    private sealed class FakeRuntime : IGatewayAcquisitionRuntime
    {
        public GatewayConfiguration? Configuration { get; private set; }
        public IReadOnlyList<CollectorDeviceStatus> Statuses => [];
        public bool HasFaultedWorker => false;
        public int Starts;
        public Func<GatewayConfiguration, Exception?>? ValidateFailure;
        public void RetryFaultedWorkers() { }
        public void Validate(GatewayConfiguration configuration)
        { if (ValidateFailure?.Invoke(configuration) is { } failure) throw failure; }
        public Task StartAsync(GatewayConfiguration configuration, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Configuration = configuration; Starts++; return Task.CompletedTask; }
        public Task StopAsync() { Configuration = null; return Task.CompletedTask; }
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default; public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default; public void StopApplication() { }
    }
}
