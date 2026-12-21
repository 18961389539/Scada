using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Gateway;

namespace Scada.Endurance.Tests;

/// <summary>
/// 网关恢复：中心不可达/间歇性故障期间的遥测批次（经 GatewayCollectorJournal 落盘）全部保留，
/// 网络恢复后自动重试并按序精确确认；进程重启后序列号与未确认队列保持连续，无丢失、无重复、无错序，
/// 重试报文与首次发送逐字节一致。
/// </summary>
public sealed class GatewayRecoveryTests
{
    [Fact]
    public async Task GatewaySpoolSurvivesCenterOutageIntermittentFaultsAndRestart()
    {
        var profile = EnduranceProfile.Current;
        using var temp = new TempDir("scada-endurance-gateway-");
        using var monitor = new EnduranceMonitor(nameof(GatewaySpoolSurvivesCenterOutageIntermittentFaultsAndRestart), profile);
        await using var center = await TestCenterServer.StartAsync();

        var dbPath = Path.Combine(temp.Path, "gateway.db");
        var revision = new string('a', 64);
        const string token = "endurance-token-0123456789abcdefghijklmnopqrstuvwxyz-ABCD";
        const int gatewayId = 7;
        var batches = profile.Scale switch
        {
            EnduranceScale.Regression => 30,
            EnduranceScale.Small => 500,
            EnduranceScale.Medium => 1500,
            _ => 4000
        };

        var expected = new Dictionary<long, double>();
        long nextTs = 1_800_000_000_000;
        long valueSeed = 0;
        var store = new GatewayAgentStore(dbPath, maxPendingBytes: 256L * 1024 * 1024);
        var streamId = store.StreamId;
        try
        {
            var journal = new GatewayCollectorJournal(store, revision);
            async Task AppendBatchesAsync(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    var value = ++valueSeed + i * 0.5;
                    await journal.AppendAsync(1, [new TagValue(1, value, TagQuality.Good, nextTs++)]);
                    expected[valueSeed] = value;
                }
            }

            // 1) 中心离线：采集批次持续写入网关存储，上传尝试全部失败但队列保持完整。
            center.Offline = true;
            await AppendBatchesAsync(batches);
            var offlineStatus = await store.StatusAsync();
            Assert.Equal(batches, offlineStatus.PendingBatches);
            Assert.Equal(0, offlineStatus.LastAcknowledged);
            Assert.Equal(batches + 1, offlineStatus.NextSequence);

            monitor.FaultInjected("gateway-center-offline");
            var offlineFailures = 0;
            using (var uploader = new GatewayTelemetryUploader(store, center.BaseUri, gatewayId, token, Guid.NewGuid(), allowLoopbackHttp: true))
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    try { await uploader.UploadNextAsync(); }
                    catch (HttpRequestException) { offlineFailures++; }
                }
            }
            Assert.Equal(2, offlineFailures);
            Assert.Equal(batches, (await store.StatusAsync()).PendingBatches);
            monitor.FaultTraced("gateway-center-offline");

            // 2) 网络恢复但中心间歇故障（连接中止 / 503 / 错误确认）：上传器必须自动重试、不跳过也不重复确认。
            center.Offline = false;
            center.AbortEveryN = 7;
            center.UnavailableEveryN = 11;
            center.WrongAckEveryN = 13;
            monitor.FaultInjected("gateway-intermittent-fault");
            var retries = 0;
            var drainWatch = Stopwatch.StartNew();
            using (var uploader = new GatewayTelemetryUploader(store, center.BaseUri, gatewayId, token, Guid.NewGuid(), allowLoopbackHttp: true, timeoutMs: 5_000))
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45 + batches * 0.15);
                while (true)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        monitor.RecordDeadlock("网关队列补传超时");
                        throw new TimeoutException($"网关队列补传超时：已确认 {await store.StatusAsync()}");
                    }
                    try
                    {
                        if (!await uploader.UploadNextAsync()) break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException or OperationCanceledException)
                    {
                        retries++;
                        if (retries == 1) monitor.FaultTraced("gateway-intermittent-fault");
                        await Task.Delay(5);
                    }
                    monitor.Beat();
                }
            }
            Assert.True(center.FaultCount > 0, "间歇性故障未实际触发");
            if (retries == 0) monitor.FaultTraced("gateway-intermittent-fault");

            var drained = await store.StatusAsync();
            Assert.Equal(0, drained.PendingBatches);
            Assert.Equal(batches, drained.LastAcknowledged);
            Assert.Equal(batches + 1, drained.NextSequence);
            Assert.Equal(streamId, drained.StreamId);

            // 3) 模拟进程重启：重新打开同一存储，序列号/确认位点延续，旧批次不会重传，新批次按序确认。
            store.Dispose();
            store = new GatewayAgentStore(dbPath, maxPendingBytes: 256L * 1024 * 1024);
            Assert.Equal(streamId, store.StreamId);
            var restartedStatus = await store.StatusAsync();
            Assert.Equal(batches, restartedStatus.LastAcknowledged);
            Assert.Equal(0, restartedStatus.PendingBatches);

            center.AbortEveryN = 0;
            center.UnavailableEveryN = 0;
            center.WrongAckEveryN = 0;
            var extraBatches = Math.Max(3, batches / 10);
            var journal2 = new GatewayCollectorJournal(store, revision);
            await AppendBatchesAsync(extraBatches);
            using (var uploader2 = new GatewayTelemetryUploader(store, center.BaseUri, gatewayId, token, Guid.NewGuid(), allowLoopbackHttp: true))
            {
                var uploaded = 0;
                while (await uploader2.UploadNextAsync()) uploaded++;
                Assert.Equal(extraBatches, uploaded);
            }

            var totalBatches = batches + extraBatches;
            var finalStatus = await store.StatusAsync();
            Assert.Equal(0, finalStatus.PendingBatches);
            Assert.Equal(totalBatches, finalStatus.LastAcknowledged);
            Assert.Equal(totalBatches + 1, finalStatus.NextSequence);

            // 服务端收到的确认记录：序号 1..total 各一次、顺序正确、值与首次报文一致。
            var acceptedSequences = center.AcceptedSequences.ToArray();
            Assert.Equal(totalBatches, acceptedSequences.Length);
            Assert.Equal(Enumerable.Range(1, totalBatches).Select(x => (long)x), acceptedSequences);
            Assert.Equal(totalBatches, center.AcceptedValues.Count);
            long mismatches = 0;
            for (long seq = 1; seq <= totalBatches; seq++)
            {
                if (!center.AcceptedValues.TryGetValue(seq, out var actual) || Math.Abs(actual - expected[seq]) > 1e-9) mismatches++;
                if (!center.FirstHashes.TryGetValue(seq, out var firstHash) || !center.AcceptedHashes.TryGetValue(seq, out var acceptedHash) || firstHash != acceptedHash) mismatches++;
            }

            Assert.Equal(0, mismatches);
            if (retries > 0) Assert.True(center.FaultCount > 0);

            monitor.Counter("离线期间积压批次数", batches);
            monitor.Counter("重启后新增批次数", extraBatches);
            monitor.Counter("重试次数", retries);
            monitor.Counter("服务端注入故障次数", center.FaultCount);
            monitor.Counter("补传总耗时 ms", drainWatch.ElapsedMilliseconds);
            monitor.Gate("网络恢复", "自动重连并补传", $"待传 0，确认 {finalStatus.LastAcknowledged}/{totalBatches}，重试 {retries} 次",
                finalStatus.PendingBatches == 0 && finalStatus.LastAcknowledged == totalBatches && center.FaultCount > 0);
            monitor.Gate("网关重启", "队列与序列连续", $"LastAcknowledged={restartedStatus.LastAcknowledged}, NextSequence={finalStatus.NextSequence}",
                restartedStatus.LastAcknowledged == batches && finalStatus.NextSequence == totalBatches + 1);
            monitor.FinishAndAssert(unexpectedDataLoss: mismatches, duplicateControl: 0, requireLatency: false);
        }
        finally
        {
            store.Dispose();
        }
    }

    /// <summary>本地回环模拟中心：可切换离线，并按固定节奏注入中止连接/503/错误确认。</summary>
    private sealed class TestCenterServer : IAsyncDisposable
    {
        private WebApplication? _app;
        private int _attempts;
        private int _faults;

        public volatile bool Offline;
        public int AbortEveryN;
        public int UnavailableEveryN;
        public int WrongAckEveryN;

        public Uri BaseUri { get; private set; } = null!;
        public ConcurrentQueue<long> AcceptedSequences { get; } = new();
        public ConcurrentDictionary<long, string> FirstHashes { get; } = new();
        public ConcurrentDictionary<long, string> AcceptedHashes { get; } = new();
        public ConcurrentDictionary<long, double> AcceptedValues { get; } = new();
        public int FaultCount => Volatile.Read(ref _faults);

        public static async Task<TestCenterServer> StartAsync()
        {
            var server = new TestCenterServer();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            app.MapPost("/api/gateway-agent/telemetry", async (HttpContext http) =>
            {
                var attempt = Interlocked.Increment(ref server._attempts);
                using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                GatewayTelemetry? packet;
                try { packet = JsonSerializer.Deserialize<GatewayTelemetry>(body, GatewayProtocol.Json); }
                catch (JsonException) { return Results.BadRequest(); }
                if (packet is null || packet.Values.Count == 0) return Results.BadRequest();

                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                server.FirstHashes.TryAdd(packet.Sequence, hash);

                if (server.Offline) return Results.StatusCode(503);
                if (server.AbortEveryN > 0 && attempt % server.AbortEveryN == 0)
                {
                    Interlocked.Increment(ref server._faults);
                    http.Abort();
                    return Results.Empty;
                }
                if (server.UnavailableEveryN > 0 && attempt % server.UnavailableEveryN == 0)
                {
                    Interlocked.Increment(ref server._faults);
                    return Results.StatusCode(503);
                }
                if (server.WrongAckEveryN > 0 && attempt % server.WrongAckEveryN == 0)
                {
                    Interlocked.Increment(ref server._faults);
                    var wrong = new GatewayAcknowledgement(packet.StreamId, packet.Sequence + 1);
                    return Results.Json(wrong, GatewayProtocol.Json);
                }

                server.AcceptedSequences.Enqueue(packet.Sequence);
                server.AcceptedHashes[packet.Sequence] = hash;
                server.AcceptedValues[packet.Sequence] = packet.Values[0].Value;
                return Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json);
            });
            server._app = app;
            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            server.BaseUri = new Uri(addresses.First());
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is null) return;
            try { await _app.StopAsync(); } catch { }
            await _app.DisposeAsync();
        }
    }
}