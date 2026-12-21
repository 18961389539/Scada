using System.Net;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Gateway.Hosting;

namespace Scada.Gateway.Tests;

public class GatewayAgentLifecycleTests
{
    [Fact]
    public async Task SlowOldIoCannotConfirmNewConfigOrLosePersistedRevocationDuringShutdown()
    {
        await using var rig = await Rig.CreateAsync(); await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            rig.Runtime.HoldStop = true; rig.Configuration = new(new string('B', 64), [], []);
            await rig.Runtime.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False((await rig.Cache.LoadAsync(default)).Confirmed);
            await Until(() => Task.FromResult(rig.Heartbeats.TryPeek(out _) && rig.LastApplied is null));
            Assert.DoesNotContain(rig.Configuration.Revision, rig.Heartbeats.Where(x => x is not null));
            rig.Revoked = true;
            await Until(async () => (await rig.Cache.LoadAsync(default)).Blocked);
            Assert.Throws<IOException>(() => rig.Store.AcquireProcessLease());
            var stopping = rig.Agent.StopAsync(default);
            Assert.False(stopping.IsCompleted); Assert.Throws<IOException>(() => rig.Store.AcquireProcessLease());
            rig.Runtime.ReleaseStop.TrySetResult(); await stopping.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(rig.Runtime.Configuration); Assert.Equal(1, rig.Runtime.Starts);
            Assert.True((await rig.Cache.LoadAsync(default)).Blocked);
            using var freeLease = rig.Store.AcquireProcessLease();
        }
        finally { rig.Runtime.ReleaseStop.TrySetResult(); await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task NormalStopQuiescesAcquisitionBeforeGoodbyeAndReleasesTheInstallationLease()
    {
        await using var rig = await Rig.CreateAsync(); await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            await rig.Agent.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(rig.Goodbye); Assert.Null(rig.Runtime.Configuration);
            using var freeLease = rig.Store.AcquireProcessLease();
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task LostEngineeringReplyAcknowledgementRetriesTheResultWithoutExecutingAgain()
    {
        await using var rig = await Rig.CreateAsync(true); rig.DropEngineeringReply = true;
        await rig.Agent.StartAsync(default);
        await Until(() => Task.FromResult(rig.EngineeringReplies.Count >= 2));
        Assert.Equal(1, rig.Runtime.EngineeringCalls);
        Assert.All(rig.EngineeringReplies, x => Assert.Equal(200, x.StatusCode));
        Assert.Single(rig.EngineeringReplies.Select(x => JsonSerializer.Serialize(x, GatewayProtocol.Json)).Distinct());
        Assert.NotNull(rig.Runtime.Configuration); Assert.True(rig.Heartbeats.Count >= 2);
    }
    [Fact]
    public async Task CancelledEngineeringRequestStopsWorkWhileAcquisitionRemainsRunning()
    {
        await using var rig = await Rig.CreateAsync(true); rig.Runtime.HoldEngineering = true;
        await rig.Agent.StartAsync(default);
        await rig.Runtime.EngineeringEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        rig.EngineeringRequest = null;
        await Until(() => Task.FromResult(rig.EngineeringReplies.Count > 0));
        Assert.Equal(504, rig.EngineeringReplies.Single().StatusCode);
        Assert.Equal(1, rig.Runtime.EngineeringCalls); Assert.NotNull(rig.Runtime.Configuration);
        Assert.True((await rig.Cache.LoadAsync(default)).Confirmed);
    }
    [Fact]
    public async Task ConfigurationChangeWaitsForActualEngineeringIoBeforeReplacingTheRuntime()
    {
        await using var rig = await Rig.CreateAsync(true);
        rig.Runtime.HoldEngineering = true; rig.Runtime.IgnoreEngineeringCancellation = true;
        await rig.Agent.StartAsync(default);
        try
        {
            await rig.Runtime.EngineeringEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            rig.EngineeringRequest = null; rig.Configuration = new(new string('B', 64), [], []);
            await rig.Runtime.EngineeringCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Until(async () => !(await rig.Cache.LoadAsync(default)).Confirmed);
            Assert.Equal(new string('A', 64), rig.Runtime.Configuration!.Revision);
            Assert.Equal(1, rig.Runtime.Starts); Assert.Throws<IOException>(() => rig.Store.AcquireProcessLease());
            rig.Runtime.ReleaseEngineering.TrySetResult();
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed && rig.Runtime.Configuration?.Revision == rig.Configuration.Revision);
            Assert.Equal(2, rig.Runtime.Starts); Assert.Equal(1, rig.Runtime.EngineeringCalls);
        }
        finally { rig.Runtime.ReleaseEngineering.TrySetResult(); }
    }
    [Fact]
    public async Task AgentRotatesFromStandbyCenterToPrimary()
    {
        await using var rig = await Rig.CreateAsync(standbyFirst: true); await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            Assert.True(rig.StandbyHits > 0);
            Assert.NotNull(rig.Runtime.Configuration);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task SlowTelemetryResponseDoesNotDelayHeartbeatOrConfigurationSync()
    {
        await using var rig = await Rig.CreateAsync(heartbeatIntervalMs: 500, configurationPollMs: 500, telemetryUploadIntervalMs: 10, httpTimeoutMs: 35000, retryDelayMs: 100);
        rig.TelemetryDelay = TimeSpan.FromSeconds(30);
        await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            await rig.Store.AppendAsync(1, rig.Configuration.Revision, [new TagValue(1, 1, TagQuality.Good, ScadaTime.NowMs())]);
            await rig.TelemetryEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var startedAt = ScadaTime.NowMs();
            // 遥测接口响应被延迟 30 秒期间，心跳仍按 500ms 配置周期独立推进。
            await Until(() => Task.FromResult(rig.HeartbeatLog.Count(x => x.Ts >= startedAt) >= 3));
            var beats = rig.HeartbeatLog.Where(x => x.Ts >= startedAt).Select(x => x.Ts).Order().ToArray();
            for (var i = 1; i < beats.Length; i++) Assert.True(beats[i] - beats[i - 1] < 2000, $"心跳间隔异常: {beats[i] - beats[i - 1]}ms");
            // 遥测上传仍被卡住时，配置同步仍独立调度并使新配置生效、被心跳确认。
            rig.Configuration = new(new string('B', 64), [], []);
            await Until(async () => { var saved = await rig.Cache.LoadAsync(default); return saved.Confirmed && saved.Configuration?.Revision == rig.Configuration.Revision; });
            Assert.Equal(rig.Configuration.Revision, rig.Runtime.Configuration?.Revision);
            Assert.Single(rig.TelemetryReceipts);
            Assert.Equal(1, (await rig.Store.StatusAsync()).PendingBatches);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task TelemetryErrorsDoNotInterruptHeartbeatAndPendingDataUploadsAfterRecovery()
    {
        await using var rig = await Rig.CreateAsync(heartbeatIntervalMs: 500, telemetryUploadIntervalMs: 10, retryDelayMs: 100);
        await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            rig.TelemetryStatus = 500;
            await rig.Store.AppendAsync(1, rig.Configuration.Revision, [new TagValue(1, 1, TagQuality.Good, ScadaTime.NowMs())]);
            await Until(() => Task.FromResult(rig.TelemetryReceipts.Count >= 2));
            Assert.Equal(1, (await rig.Store.StatusAsync()).PendingBatches);
            var startedAt = ScadaTime.NowMs();
            await Until(() => Task.FromResult(rig.HeartbeatLog.Count(x => x.Ts >= startedAt) >= 2));
            var saved = await rig.Cache.LoadAsync(default);
            Assert.True(saved.Confirmed); Assert.False(saved.Blocked);
            Assert.NotNull(rig.Runtime.Configuration);
            rig.TelemetryStatus = 200;
            await Until(async () => (await rig.Store.StatusAsync()).PendingBatches == 0);
            Assert.Equal(1, (await rig.Store.StatusAsync()).LastAcknowledged);
            Assert.True(rig.HeartbeatLog.Count > 0);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task OfflineCenterKeepsLocalCacheAndAutomaticallyUploadsBacklogAfterRecovery()
    {
        await using var rig = await Rig.CreateAsync(heartbeatIntervalMs: 500, telemetryUploadIntervalMs: 10, retryDelayMs: 100);
        await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            rig.Offline = true;
            // 中心断开 2 小时以 60 个持续本地缓冲批次压缩模拟：确认配置保留、采集运行时不停、缓存不丢。
            for (var i = 0; i < 60; i++)
                await rig.Store.AppendAsync(1, rig.Configuration.Revision, [new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs())]);
            await Until(async () => (await rig.Store.StatusAsync()).PendingBatches == 60);
            var offlineCache = await rig.Cache.LoadAsync(default);
            Assert.True(offlineCache.Confirmed); Assert.False(offlineCache.Blocked);
            Assert.NotNull(rig.Runtime.Configuration);
            Assert.Empty(rig.TelemetryReceipts);
            rig.Offline = false;
            await Until(async () => (await rig.Store.StatusAsync()).PendingBatches == 0);
            var status = await rig.Store.StatusAsync();
            Assert.Equal(60, status.LastAcknowledged); Assert.Equal(61, status.NextSequence);
            Assert.Equal(Enumerable.Range(1, 60).Select(x => (long)x), rig.TelemetryReceipts.Select(x => x.Sequence).Order());
            Assert.True((await rig.Cache.LoadAsync(default)).Confirmed);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task TelemetryUploadsAreRateLimitedWithoutDelayingHeartbeats()
    {
        await using var rig = await Rig.CreateAsync(heartbeatIntervalMs: 500, telemetryUploadIntervalMs: 200, retryDelayMs: 100);
        await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            for (var i = 0; i < 4; i++)
                await rig.Store.AppendAsync(1, rig.Configuration.Revision, [new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs())]);
            await Until(async () => (await rig.Store.StatusAsync()).PendingBatches == 0);
            var receipts = rig.TelemetryReceipts.ToArray();
            Assert.Equal(4, receipts.Length);
            Assert.Equal([1L, 2L, 3L, 4L], receipts.Select(x => x.Sequence));
            for (var i = 1; i < receipts.Length; i++)
                Assert.True(receipts[i].Ts - receipts[i - 1].Ts >= 150, $"遥测请求未按限速间隔发送: {receipts[i].Ts - receipts[i - 1].Ts}ms");
            Assert.NotEmpty(rig.HeartbeatLog);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task ExplicitIdentityRejectionBlocksAndStopsAcquisitionThenRecoversAfterReenabled()
    {
        await using var rig = await Rig.CreateAsync(heartbeatIntervalMs: 500, telemetryUploadIntervalMs: 10, retryDelayMs: 100);
        await rig.Agent.StartAsync(default);
        try
        {
            await Until(async () => (await rig.Cache.LoadAsync(default)).Confirmed);
            var starts = rig.Runtime.Starts;
            rig.Revoked = true;
            await rig.Store.AppendAsync(1, rig.Configuration.Revision, [new TagValue(1, 7, TagQuality.Good, ScadaTime.NowMs())]);
            await Until(async () => (await rig.Cache.LoadAsync(default)).Blocked);
            await Until(() => Task.FromResult(rig.Runtime.Configuration is null));
            var saved = await rig.Cache.LoadAsync(default);
            Assert.False(saved.Confirmed); Assert.True(saved.Blocked);
            Assert.Equal(starts, rig.Runtime.Starts);
            Assert.Equal(1, (await rig.Store.StatusAsync()).PendingBatches);
            await Task.Delay(600);
            Assert.Null(rig.Runtime.Configuration); Assert.Equal(starts, rig.Runtime.Starts);
            rig.Revoked = false;
            await Until(async () => { var current = await rig.Cache.LoadAsync(default); return current.Confirmed && !current.Blocked; });
            await Until(() => Task.FromResult(rig.Runtime.Configuration is not null));
            await Until(async () => (await rig.Store.StatusAsync()).PendingBatches == 0);
            Assert.True(rig.Runtime.Starts > starts);
        }
        finally { await rig.Agent.StopAsync(default); }
    }
    [Fact]
    public async Task HundredSessionSwitchesNeverLetAnOldSessionSubmitOrAcknowledgeNewData()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var store = temp.Open();
        var token = new string('x', 43);
        const string revision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
        await using var server = builder.Build();
        var requests = new ConcurrentQueue<(string Session, long Sequence)>();
        var gates = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
        server.MapPost("/api/gateway-agent/telemetry", async (HttpContext http) =>
        {
            var packet = await http.Request.ReadFromJsonAsync<GatewayTelemetry>(GatewayProtocol.Json);
            var session = http.Request.Headers["X-Scada-Session"].ToString();
            requests.Enqueue((session, packet!.Sequence));
            if (gates.TryGetValue(session, out var gate)) await gate.Task.WaitAsync(http.RequestAborted);
            return Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json);
        });
        await server.StartAsync();
        try
        {
            var url = new Uri(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            var holder = new SessionHolder();
            for (var i = 1; i <= 100; i++)
            {
                await store.AppendAsync(1, revision, [new TagValue(1, i, TagQuality.Good, ScadaTime.NowMs())]);
                var oldSession = Guid.NewGuid(); holder.Current = oldSession.ToString("D");
                var oldHeader = oldSession.ToString("D");
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                gates[oldHeader] = gate;
                using var oldUploader = new GatewayTelemetryUploader(store, url, 12, token, oldSession, allowLoopbackHttp: true, timeoutMs: 5000,
                    isSessionCurrent: () => Volatile.Read(ref holder.Current) == oldHeader);
                var oldTask = oldUploader.UploadNextAsync();
                await Until(() => Task.FromResult(requests.Any(x => x.Session == oldHeader)));
                // 切换会话：旧会话的成功响应仍在路上，旧会话令牌已失效。
                var newSession = Guid.NewGuid(); var newHeader = newSession.ToString("D"); holder.Current = newHeader;
                gate.SetResult();
                Assert.False(await oldTask); // 旧会话迟到响应不得确认/删除队首数据
                Assert.Equal(1, (await store.StatusAsync()).PendingBatches);
                var oldRequests = requests.Count(x => x.Session == oldHeader);
                Assert.False(await oldUploader.UploadNextAsync()); // 旧会话不得提交新数据
                Assert.Equal(oldRequests, requests.Count(x => x.Session == oldHeader));
                using var newUploader = new GatewayTelemetryUploader(store, url, 12, token, newSession, allowLoopbackHttp: true, timeoutMs: 5000,
                    isSessionCurrent: () => Volatile.Read(ref holder.Current) == newHeader);
                Assert.True(await newUploader.UploadNextAsync());
                Assert.Equal(0, (await store.StatusAsync()).PendingBatches);
            }
            var final = await store.StatusAsync();
            Assert.Equal(0, final.PendingBatches); Assert.Equal(100, final.LastAcknowledged);
            Assert.Equal(200, requests.Count);
            Assert.All(requests.GroupBy(x => x.Session), x => Assert.Single(x));
        }
        finally { await server.StopAsync(); }
    }
    private sealed class SessionHolder { public string Current = ""; }
    private sealed record TelemetryReceipt(string Session, long Sequence, long Ts);
    private static async Task Until(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition()) await Task.Delay(25, timeout.Token);
    }
    private sealed class Rig : IAsyncDisposable
    {
        private readonly GatewayAgentStoreTests.StoreDirectory _temp = new();
        private WebApplication _server = null!;
        private GatewayAgentClient _client = null!;
        public GatewayAgentStore Store = null!;
        public GatewayConfigurationCache Cache = null!;
        public GatewayAgentService Agent = null!;
        public readonly FakeRuntime Runtime = new();
        public GatewayConfiguration Configuration = new(new string('A', 64), [], []);
        public volatile bool Revoked;
        public volatile bool Offline;
        public volatile int TelemetryStatus = 200;
        public TimeSpan TelemetryDelay;
        public readonly ConcurrentQueue<TelemetryReceipt> TelemetryReceipts = new();
        public readonly TaskCompletionSource TelemetryEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentQueue<(long Ts, string? Revision)> HeartbeatLog = new();
        public bool Goodbye;
        public string? LastApplied;
        public readonly ConcurrentQueue<string?> Heartbeats = new();
        public GatewayEngineeringRequest? EngineeringRequest;
        public readonly ConcurrentQueue<GatewayEngineeringReply> EngineeringReplies = new();
        public bool DropEngineeringReply;
        private WebApplication? _standby;
        public int StandbyHits;
        public static async Task<Rig> CreateAsync(bool engineering = false, bool standbyFirst = false, int heartbeatIntervalMs = 500,
            int configurationPollMs = 500, int telemetryUploadIntervalMs = 100, int httpTimeoutMs = 1000, int retryDelayMs = 100)
        {
            var rig = new Rig(); rig.Store = rig._temp.Open();
            if (engineering) { var now = ScadaTime.NowMs(); rig.EngineeringRequest = new(Guid.NewGuid(), 1, GatewayEngineeringOperation.Probe, JsonSerializer.SerializeToElement(new { }), rig.Configuration.Revision, 1, now, now + 65000); }
            string[]? capabilities = engineering ? [GatewayProtocol.EngineeringCapability] : null;
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
            rig._server = builder.Build(); var sessionId = Guid.NewGuid();
            rig._server.Map("/api/gateway-agent/{action}", async (HttpContext http, string action) =>
            {
                if (rig.Revoked) return Results.Unauthorized();
                if (rig.Offline) return Results.StatusCode(503);
                var now = ScadaTime.NowMs();
                switch (action)
                {
                    case "hello": return Results.Json(new GatewaySession(1, sessionId, now, now + 30000, 0, capabilities), GatewayProtocol.Json);
                    case "configuration": return http.Request.Headers.IfNoneMatch == $"\"{rig.Configuration.Revision}\"" ? Results.StatusCode(304) : Results.Json(rig.Configuration, GatewayProtocol.Json);
                    case "commands": return Results.Json(new GatewayCommandOffers(now, []), GatewayProtocol.Json);
                    case "telemetry":
                        var packet = await http.Request.ReadFromJsonAsync<GatewayTelemetry>(GatewayProtocol.Json);
                        var telemetrySession = http.Request.Headers["X-Scada-Session"].ToString();
                        rig.TelemetryReceipts.Enqueue(new TelemetryReceipt(telemetrySession, packet!.Sequence, now));
                        rig.TelemetryEntered.TrySetResult();
                        if (rig.TelemetryDelay > TimeSpan.Zero)
                        {
                            try { await Task.Delay(rig.TelemetryDelay, http.RequestAborted); }
                            catch (OperationCanceledException) { return Results.Empty; }
                        }
                        if (rig.TelemetryStatus != 200) return Results.StatusCode(rig.TelemetryStatus);
                        return Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json);
                    case "engineering": return Results.Json(new GatewayEngineeringOffer(now, rig.EngineeringRequest,
                        rig.EngineeringRequest is null && Guid.TryParse(http.Request.Query["active"], out var active) ? active : null), GatewayProtocol.Json);
                    case "engineering-results":
                        rig.EngineeringReplies.Enqueue((await http.Request.ReadFromJsonAsync<GatewayEngineeringReply>(GatewayProtocol.Json))!);
                        if (rig.DropEngineeringReply && rig.EngineeringReplies.Count == 1) return Results.StatusCode(503);
                        rig.EngineeringRequest = null;
                        return Results.Json(new GatewayEngineeringAcknowledgement(rig.EngineeringReplies.Last().Id), GatewayProtocol.Json);
                    case "heartbeat":
                        var heartbeat = await http.Request.ReadFromJsonAsync<GatewayHeartbeat>(GatewayProtocol.Json);
                        rig.LastApplied = heartbeat!.AppliedRevision; rig.Heartbeats.Enqueue(heartbeat.AppliedRevision);
                        rig.HeartbeatLog.Enqueue((ScadaTime.NowMs(), heartbeat.AppliedRevision));
                        return Results.Json(new GatewaySession(1, sessionId, now, now + 30000, 0, capabilities), GatewayProtocol.Json);
                    case "goodbye":
                        Assert.Null(rig.Runtime.Configuration); rig.Goodbye = true;
                        return Results.Json(new GatewayAcknowledgement(rig.Store.StreamId, 0), GatewayProtocol.Json);
                    default: return Results.NotFound();
                }
            });
            await rig._server.StartAsync();
            var url = rig._server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            string? standbyUrl = null;
            if (standbyFirst)
            {
                // 主备中的备机：对网关一律答复 503 并指明角色，网关应轮换到下一个地址。
                var standby = WebApplication.CreateBuilder(); standby.Logging.ClearProviders();
                standby.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
                rig._standby = standby.Build();
                rig._standby.Map("/api/gateway-agent/{action}", (HttpContext http) =>
                {
                    Interlocked.Increment(ref rig.StandbyHits);
                    http.Response.Headers["X-Scada-Ha-Role"] = "standby";
                    return Results.Json(new { message = "备机只读" }, statusCode: 503);
                });
                await rig._standby.StartAsync();
                standbyUrl = rig._standby.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            }
            var options = new GatewayAgentOptions { ServerUrl = standbyUrl ?? url, FailoverServerUrls = standbyUrl is null ? [] : [url], GatewayId = 1, Token = new string('x', 43), DataRoot = rig._temp.Root,
                AllowLoopbackHttp = true, HeartbeatIntervalMs = heartbeatIntervalMs, ConfigurationPollMs = configurationPollMs,
                TelemetryUploadIntervalMs = telemetryUploadIntervalMs, HttpTimeoutMs = httpTimeoutMs, RetryDelayMs = retryDelayMs };
            options.Validate(); rig.Cache = new(rig.Store, new EphemeralDataProtectionProvider(), options); rig._client = new(options);
            // Initialize once before observations; LoadAsync creates an empty installation when none exists.
            await rig.Cache.LoadAsync(default);
            rig.Agent = new(options, rig.Store, rig.Cache, rig.Runtime, rig._client, new GatewayCommandRunner(rig.Store, rig._client, rig.Runtime, new EphemeralDataProtectionProvider()), new GatewayEngineeringRunner(options, rig.Runtime), new Lifetime(), NullLogger<GatewayAgentService>.Instance);
            return rig;
        }
        public async ValueTask DisposeAsync()
        {
            Runtime.ReleaseStop.TrySetResult(); Runtime.ReleaseEngineering.TrySetResult(); await Agent.StopAsync(default); Agent.Dispose(); _client.Dispose();
            await _server.DisposeAsync(); if (_standby is not null) await _standby.DisposeAsync(); _temp.Dispose();
        }
    }
    private sealed class FakeRuntime : IGatewayAcquisitionRuntime
    {
        public GatewayConfiguration? Configuration { get; private set; }
        public IReadOnlyList<CollectorDeviceStatus> Statuses => [];
        public bool HasFaultedWorker => false;
        public volatile bool HoldStop;
        public readonly TaskCompletionSource StopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Starts;
        public readonly ConcurrentQueue<string> StartTraces = new();
        public int EngineeringCalls;
        public bool HoldEngineering, IgnoreEngineeringCancellation;
        public readonly TaskCompletionSource EngineeringEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource EngineeringCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseEngineering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<JsonElement> EngineerAsync(GatewayEngineeringRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref EngineeringCalls); EngineeringEntered.TrySetResult();
            using var registration = ct.Register(() => EngineeringCancelled.TrySetResult());
            if (HoldEngineering) await ReleaseEngineering.Task.WaitAsync(IgnoreEngineeringCancellation ? CancellationToken.None : ct);
            ct.ThrowIfCancellationRequested(); return JsonSerializer.SerializeToElement(new { connected = true });
        }
        public void RetryFaultedWorkers() { }
        public void Validate(GatewayConfiguration configuration) { }
        public Task StartAsync(GatewayConfiguration configuration, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); StartTraces.Enqueue(configuration.Revision + "\n" + Environment.StackTrace); Configuration = configuration; Starts++; return Task.CompletedTask; }
        public async Task StopAsync()
        {
            if (Configuration is not null && HoldStop) { StopEntered.TrySetResult(); await ReleaseStop.Task; }
            Configuration = null;
        }
    }
    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default; public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default; public void StopApplication() { }
    }
}
