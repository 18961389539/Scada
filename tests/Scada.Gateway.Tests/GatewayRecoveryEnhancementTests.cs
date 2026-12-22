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
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Gateway.Tests;

[CollectionDefinition("gateway-recovery-serial", DisableParallelization = true)]
public sealed class GatewayRecoverySerialCollection;

[Collection("gateway-recovery-serial")]
public sealed class GatewayRecoveryEnhancementTests
{
    private const string Revision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Token = "gateway-test-token-abcdefghijklmnopqrstuvwxyz123456";
    private static TagValue Point(double value) => new(1, value, TagQuality.Good, ScadaTime.NowMs());

    // 把队列中数据包的落盘时间改早，用于模拟断网期间积压的历史包，并同步更新摘要避免触发隔离。
    private static void AgePackets(string dbPath, long ageMs)
    {
        var old = ScadaTime.NowMs() - ageMs;
        using var db = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        db.Open();
        var updates = new List<(long Sequence, string Payload, string Sha256)>();
        using (var query = db.CreateCommand())
        {
            query.CommandText = "SELECT Sequence,Payload FROM Outbox";
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                var sequence = reader.GetInt64(0);
                var packet = JsonSerializer.Deserialize<GatewayTelemetry>(reader.GetString(1), GatewayProtocol.Json)!;
                var payload = JsonSerializer.Serialize(packet with { CreatedTs = old }, GatewayProtocol.Json);
                updates.Add((sequence, payload, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))));
            }
        }
        foreach (var (sequence, payload, sha) in updates)
        {
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE Outbox SET CreatedTs=$old,Payload=$payload,Sha256=$sha WHERE Sequence=$seq";
            update.Parameters.AddWithValue("$old", old);
            update.Parameters.AddWithValue("$payload", payload);
            update.Parameters.AddWithValue("$sha", sha);
            update.Parameters.AddWithValue("$seq", sequence);
            update.ExecuteNonQuery();
        }
    }

    [Fact]
    public async Task RecoveryProgressSurvivesRestartAndReportsRemainingDataEtaAndCapacity()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 10, BackfillIntervalMs: 50, BackfillBytesPerSecond: 0, BackfillThresholdMs: 1000);
        var store = new GatewayAgentStore(temp.Path, 1024 * 1024, uploadBudget: budget);
        for (var i = 1; i <= 10; i++) await store.AppendAsync(1, Revision, [Point(i)]);
        var now = ScadaTime.NowMs();
        Assert.NotNull(await store.EnsureRecoveryRunAsync(now));
        for (var seq = 1L; seq <= 3; seq++) await store.AcknowledgeAsync(new GatewayAcknowledgement(store.StreamId, seq));
        var progress = await store.GetBackfillProgressAsync();
        Assert.Equal(GatewayRecoveryStates.Recovering, progress.State);
        Assert.Equal(10, progress.TotalBatches); Assert.Equal(3, progress.RecoveredBatches); Assert.Equal(7, progress.PendingBatches);
        Assert.Equal(0.3, progress.ProgressRatio, 3);
        Assert.NotNull(progress.RemainingSeconds); Assert.True(progress.EstimatedCompletionTs > now);
        var storage = await store.GetStorageReportAsync();
        Assert.NotNull(storage.Backfill); Assert.Equal(GatewayRecoveryStates.Recovering, storage.Backfill!.State);
        Assert.Equal(storage.MaxPendingBytes - storage.PendingBytes, storage.RemainingCapacityBytes);
        Assert.NotNull(storage.UploadBudget); Assert.NotNull(storage.UploadFlow);
        Assert.Equal(0, storage.Quarantine!.OpenCount);
        var lanes = await store.GetUploadLaneStatsAsync(60, now + 1000);
        Assert.Equal(3, lanes.BackfillBatches); Assert.Equal(0, lanes.RealtimeBatches);

        // 网关重启：未完成的一轮恢复、已确认数量与剩余量都从 SQLite 恢复。
        var reopened = new GatewayAgentStore(temp.Path, 1024 * 1024, uploadBudget: budget);
        Assert.Equal(7, (await reopened.StatusAsync()).PendingBatches);
        var resumed = await reopened.GetBackfillProgressAsync();
        Assert.Equal(GatewayRecoveryStates.Recovering, resumed.State);
        Assert.Equal(3, resumed.RecoveredBatches); Assert.Equal(7, resumed.PendingBatches);
        for (var seq = 4L; seq <= 10; seq++) await reopened.AcknowledgeAsync(new GatewayAcknowledgement(reopened.StreamId, seq));
        var completed = await reopened.GetBackfillProgressAsync();
        Assert.Equal(GatewayRecoveryStates.Completed, completed.State);
        Assert.Equal(1, completed.ProgressRatio); Assert.Equal(0, completed.PendingBatches); Assert.Null(completed.RemainingSeconds);
        var finalReport = await reopened.GetStorageReportAsync();
        Assert.Equal(finalReport.MaxPendingBytes, finalReport.RemainingCapacityBytes);
        Assert.Equal(GatewayRecoveryStates.Completed, finalReport.Backfill!.State);
        await reopened.AppendAsync(1, Revision, [Point(100)]);
        await reopened.AcknowledgeAsync(new GatewayAcknowledgement(reopened.StreamId, 11));
        var mixed = await reopened.GetUploadLaneStatsAsync(60);
        Assert.Equal(10, mixed.BackfillBatches); Assert.Equal(1, mixed.RealtimeBatches);
    }

    [Fact]
    public async Task CorruptedHeadPacketIsQuarantinedAndSkippedSequenceIsSentWithNextPacket()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 0, BackfillIntervalMs: 10, BackfillBytesPerSecond: 0, BackfillThresholdMs: 1000);
        var store = new GatewayAgentStore(temp.Path, 1024 * 1024, uploadBudget: budget);
        for (var i = 1; i <= 3; i++) await store.AppendAsync(1, Revision, [Point(i)]);
        using (var db = new SqliteConnection($"Data Source={temp.Path};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "UPDATE Outbox SET Sha256='0000' WHERE Sequence=1"; Assert.Equal(1, command.ExecuteNonQuery());
        }
        var pending = await store.PeekAsync();
        Assert.NotNull(pending); Assert.Equal(2, pending!.Sequence); Assert.Equal([1L], pending.SkippedSequences);
        var status = await store.GetQuarantineStatusAsync();
        Assert.Equal(1, status.OpenCount); Assert.Equal(1, status.TotalCount);
        Assert.Equal(2, (await store.StatusAsync()).PendingBatches);
        var item = Assert.Single(await store.ListQuarantineAsync());
        Assert.Equal(1, item.Sequence); Assert.Contains("摘要", item.Error);
        Assert.True(await store.ResolveQuarantineAsync(item.Id, "人工确认磁盘损坏，记录后丢弃"));
        Assert.Equal(0, (await store.GetQuarantineStatusAsync()).OpenCount);
        Assert.Equal(1, (await store.GetQuarantineStatusAsync()).TotalCount);

        var headers = new List<string?>();
        await using var server = await UploadServer.StartAsync(async http =>
        {
            headers.Add(http.Request.Headers["X-Scada-Skipped-Sequences"].ToString());
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var packet = JsonSerializer.Deserialize<GatewayTelemetry>(body, GatewayProtocol.Json)!;
            await Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json).ExecuteAsync(http);
        });
        using var sender = new GatewayTelemetryUploader(store, server.Url, 12, Token, Guid.NewGuid(), allowLoopbackHttp: true, budget: budget);
        Assert.True(await sender.UploadNextAsync());
        Assert.Equal("1", Assert.Single(headers));
        Assert.Empty((await store.PeekAsync())!.SkippedSequences!);
        Assert.True(await sender.UploadNextAsync());
        Assert.Equal("", headers[1]); Assert.Equal(0, (await store.StatusAsync()).PendingBatches);
    }

    [Fact]
    public async Task UploaderSeparatesRealtimeAndBackfillBudgetsAndThrottlesBackfillByCenterLoad()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 0, BackfillIntervalMs: 500, BackfillBytesPerSecond: 1_000_000, BackfillThresholdMs: 1_000);
        var store = new GatewayAgentStore(temp.Path, 1024 * 1024, uploadBudget: budget);
        for (var i = 1; i <= 2; i++) await store.AppendAsync(1, Revision, [Point(i)]);
        AgePackets(temp.Path, 60_000);
        var received = new List<long>();
        var clock = Stopwatch.StartNew();
        await using var server = await UploadServer.StartAsync(async http =>
        {
            received.Add(clock.ElapsedMilliseconds);
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var packet = JsonSerializer.Deserialize<GatewayTelemetry>(body, GatewayProtocol.Json)!;
            await Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json).ExecuteAsync(http);
        });
        using var sender = new GatewayTelemetryUploader(store, server.Url, 12, Token, Guid.NewGuid(), allowLoopbackHttp: true, budget: budget);
        Assert.True(await sender.UploadNextAsync());
        Assert.True(await sender.UploadNextAsync());
        Assert.Equal(2, received.Count);
        Assert.True(received[1] - received[0] >= 350, $"第二次补传应按补传间隔限速，两次请求实际间隔 {received[1] - received[0]} ms");
        Assert.Equal(2, (await store.StatusAsync()).LastAcknowledged);

        sender.SetServerLoad(new GatewayServerLoad(GatewayServerLoadLevels.Busy, 0.5, 250, 0.75, ScadaTime.NowMs()));
        var throttled = sender.GetBudgetStatus();
        Assert.Equal(GatewayServerLoadLevels.Busy, throttled.CenterLoadLevel);
        Assert.True(throttled.BackfillThrottled); Assert.True(throttled.EffectiveBackfillIntervalMs >= 250);
        Assert.Equal(500_000, throttled.EffectiveBackfillBytesPerSecond);

        // 实时上传使用独立预算：上一包补传的间隔等待不阻塞新到的实时包。
        await store.AppendAsync(1, Revision, [Point(4)]);
        var watch = Stopwatch.StartNew();
        Assert.True(await sender.UploadNextAsync()); watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 100, $"实时包不应等待补传间隔，实际 {watch.ElapsedMilliseconds} ms");
        Assert.Equal(1, (await store.GetUploadLaneStatsAsync(60)).RealtimeBatches);
    }

    [Fact]
    public async Task WrongAcknowledgementKeepsQuarantineSkipRecoveryProgressAndPendingPacket()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 0, BackfillIntervalMs: 10, BackfillBytesPerSecond: 0, BackfillThresholdMs: 1_000);
        var store = new GatewayAgentStore(temp.Path, 1024 * 1024, uploadBudget: budget);
        for (var i = 1; i <= 3; i++) await store.AppendAsync(1, Revision, [Point(i)]);
        using (var db = new SqliteConnection($"Data Source={temp.Path};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = "UPDATE Outbox SET Sha256='bad' WHERE Sequence=1"; command.ExecuteNonQuery();
        }
        await store.EnsureRecoveryRunAsync();
        var badAck = true;
        await using var server = await UploadServer.StartAsync(async http =>
        {
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var packet = JsonSerializer.Deserialize<GatewayTelemetry>(body, GatewayProtocol.Json)!;
            await Results.Json(new GatewayAcknowledgement(packet.StreamId, badAck ? packet.Sequence + 1 : packet.Sequence), GatewayProtocol.Json).ExecuteAsync(http);
        });
        using var sender = new GatewayTelemetryUploader(store, server.Url, 12, Token, Guid.NewGuid(), allowLoopbackHttp: true, budget: budget);
        await Assert.ThrowsAsync<InvalidDataException>(() => sender.UploadNextAsync());
        Assert.Equal(2, (await store.StatusAsync()).PendingBatches);
        var stillPending = await store.PeekAsync();
        Assert.Equal(2, stillPending!.Sequence); Assert.Equal([1L], stillPending.SkippedSequences);
        var progress = await store.GetBackfillProgressAsync();
        Assert.Equal(0, progress.RecoveredBatches); Assert.Equal(2, progress.PendingBatches);
        badAck = false;
        Assert.True(await sender.UploadNextAsync());
        Assert.Equal(2, (await store.StatusAsync()).LastAcknowledged); Assert.Equal(1, (await store.GetBackfillProgressAsync()).RecoveredBatches);
    }

    [Fact]
    public async Task BackfillUploadDoesNotDelayRealtimeAcquisitionCycleByMoreThanTenPercent()
    {
        using var temp = new GatewayAgentStoreTests.StoreDirectory();
        var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 0, BackfillIntervalMs: 1, BackfillBytesPerSecond: 0, BackfillThresholdMs: 1_000);
        var store = new GatewayAgentStore(temp.Path, 8 * 1024 * 1024, uploadBudget: budget);
        for (var i = 1; i <= 40; i++) await store.AppendAsync(1, Revision, [Point(i)]);
        AgePackets(temp.Path, 60_000);
        await using var server = await UploadServer.StartAsync(async http =>
        {
            await Task.Delay(400, http.RequestAborted);
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var packet = JsonSerializer.Deserialize<GatewayTelemetry>(body, GatewayProtocol.Json)!;
            await Results.Json(new GatewayAcknowledgement(packet.StreamId, packet.Sequence), GatewayProtocol.Json).ExecuteAsync(http);
        });
        static async Task<(long ElapsedMs, List<long> AppendMs)> AcquisitionLoop(GatewayAgentStore store, int cycles, double startValue)
        {
            var total = Stopwatch.StartNew(); var appends = new List<long>();
            for (var i = 0; i < cycles; i++)
            {
                var tick = Stopwatch.StartNew(); await store.AppendAsync(1, Revision, [Point(startValue + i)]); tick.Stop();
                appends.Add(tick.ElapsedMilliseconds);
                var rest = 200 - (int)tick.ElapsedMilliseconds; if (rest > 0) await Task.Delay(rest);
            }
            total.Stop(); return (total.ElapsedMilliseconds, appends);
        }
        using var sender = new GatewayTelemetryUploader(store, server.Url, 12, Token, Guid.NewGuid(), allowLoopbackHttp: true, budget: budget);
        var baseline = await AcquisitionLoop(store, 20, 1000);
        using var cts = new CancellationTokenSource();
        var backfill = Task.Run(async () => { try { while (!cts.IsCancellationRequested && await sender.UploadNextAsync(cts.Token)) { } } catch (OperationCanceledException) { } });
        await Task.Delay(60);
        var during = await AcquisitionLoop(store, 20, 2000);
        cts.Cancel(); try { await backfill; } catch (OperationCanceledException) { }
        during.AppendMs.Sort(); var median = during.AppendMs[during.AppendMs.Count / 2];
        Assert.True(median < 150, $"补传期间单次实时落盘中位耗时应远小于网络请求，实际 {median} ms");
        Assert.True(during.ElapsedMs <= baseline.ElapsedMs * 1.10 + 25, $"补传期间实时采集周期增幅应不超过 10%：基线 {baseline.ElapsedMs} ms，补传中 {during.ElapsedMs} ms，最慢落盘 {during.AppendMs[^1]} ms");
    }

    private sealed class UploadServer(WebApplication app, Uri url) : IAsyncDisposable
    {
        public Uri Url { get; } = url;
        public static async Task<UploadServer> StartAsync(Func<HttpContext, Task> handle)
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build(); app.MapPost("/api/gateway-agent/telemetry", handle); await app.StartAsync();
            return new(app, new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()));
        }
        public async ValueTask DisposeAsync() { await app.StopAsync(); await app.DisposeAsync(); }
    }
}