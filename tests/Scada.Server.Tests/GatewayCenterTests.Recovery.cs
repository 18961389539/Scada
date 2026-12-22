using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Gateway;
using Scada.Server.Services;

namespace Scada.Server.Tests;

// 评审项 10 验收：断网 24 小时积压补传、再次断网续传、重复包幂等、重启待传准确、恢复报告与页面数据齐全。
public partial class GatewayCenterTests
{
    [Fact]
    public async Task TwentyFourHourOfflineBackfillSurvivesReconnectDropsRestartAndDuplicates()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-recovery-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var rig = await Rig.CreateAsync(maxInboxBytes: 16 * 1024 * 1024);
            var storePath = Path.Combine(root, "gateway.db");
            var budget = new GatewayUploadBudgetOptions(RealtimeIntervalMs: 0, BackfillIntervalMs: 0, BackfillBytesPerSecond: 0, BackfillThresholdMs: 1000);
            const int batches = 144; const long maxPendingBytes = 16 * 1024 * 1024;
            _ = new GatewayAgentStore(storePath, maxPendingBytes, uploadBudget: budget);
            using (var db = new SqliteConnection($"Data Source={storePath};Pooling=False"))
            {
                db.Open(); using var command = db.CreateCommand();
                command.CommandText = "UPDATE Meta SET Value=$stream WHERE Key='StreamId'";
                command.Parameters.AddWithValue("$stream", rig.Stream.ToString("D")); command.ExecuteNonQuery();
            }
            var store = new GatewayAgentStore(storePath, maxPendingBytes, uploadBudget: budget);
            var valueBase = rig.Clock.Now - 3_600_000L;
            // 按每 10 分钟 1 批压缩模拟断网 24 小时（144 批）；容量充足时全部落盘不丢失。
            for (var i = 0; i < batches; i++)
                await store.AppendAsync(rig.DeviceId, rig.Revision, [new TagValue(rig.TagId, 1000 + i, TagQuality.Good, valueBase + i * 20_000L)]);
            using (var db = new SqliteConnection($"Data Source={storePath};Pooling=False"))
            {
                db.Open(); using var command = db.CreateCommand();
                command.CommandText = "UPDATE Outbox SET CreatedTs=$start + Sequence * 600000";
                command.Parameters.AddWithValue("$start", rig.Clock.Now - 24 * 3_600_000L); command.ExecuteNonQuery();
            }
            var offlineReport = await store.GetStorageReportAsync();
            Assert.Equal(batches, offlineReport.PendingBatches);
            Assert.Equal(GatewayRecoveryStates.Waiting, offlineReport.Backfill!.State);
            Assert.Equal(offlineReport.MaxPendingBytes - offlineReport.PendingBytes, offlineReport.RemainingCapacityBytes);

            await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
                new GatewayHeartbeat(rig.Revision, offlineReport.PendingBatches, offlineReport.PendingBytes, offlineReport.OldestPendingTs, null, null, null, offlineReport), default);
            var waiting = await rig.Service.GetRecoveryReportAsync(rig.Caller.Id, default);
            Assert.Equal(GatewayRecoveryStates.Waiting, waiting.State);
            Assert.Equal(batches, waiting.PendingBatches);
            Assert.NotNull(waiting.EstimatedRecoverySeconds);
            Assert.Equal(offlineReport.RemainingCapacityBytes, waiting.RemainingCapacityBytes);
            Assert.NotNull(waiting.Backfill); Assert.NotNull(waiting.UploadBudget);
            Assert.NotEmpty(waiting.Notes); Assert.Contains(waiting.Notes, note => note.Contains("待补传"));
            Assert.NotNull(await store.EnsureRecoveryRunAsync());

            var firstPayloads = new List<(string Payload, string Hash)>(); long calls = 0;
            var mode = 0; // 0：首轮补传 40 批后再次断网；1：恢复续传并模拟一次确认丢失；2：正常
            var appBuilder = WebApplication.CreateBuilder(); appBuilder.Logging.ClearProviders();
            appBuilder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
            var app = appBuilder.Build();
            app.MapPost("/api/gateway-agent/telemetry", async (HttpContext http) =>
            {
                using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
                var payload = await reader.ReadToEndAsync();
                var hash = http.Request.Headers["X-Scada-Payload-Sha256"].ToString();
                var call = Interlocked.Increment(ref calls);
                if (mode == 0 && call > 40) { http.Response.StatusCode = 503; return Results.Empty; }
                var sessionId = Guid.Parse(http.Request.Headers["X-Scada-Session"].ToString());
                var ack = await rig.Service.AcceptAsync(rig.Caller, sessionId, payload, hash, default);
                lock (firstPayloads) if (firstPayloads.Count == 0) firstPayloads.Add((payload, hash));
                if (mode == 0 && call == 40) { http.Abort(); return Results.Empty; }
                if (mode == 1 && call == 42) { http.Abort(); return Results.Empty; }
                return Results.Json(ack, GatewayProtocol.Json);
            });
            await app.StartAsync();
            var reopened = new GatewayAgentStore(storePath, maxPendingBytes, uploadBudget: budget);
            try
            {
                var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First(x => x.StartsWith("http://127.0.0.1:", StringComparison.Ordinal));
                using var uploader = new GatewayTelemetryUploader(store, new Uri(url), rig.Caller.Id, rig.Token, rig.Session.SessionId, allowLoopbackHttp: true, budget: budget);
                var acknowledged = 0;
                while (acknowledged < 39) { Assert.True(await uploader.UploadNextAsync()); acknowledged++; }
                await Assert.ThrowsAnyAsync<Exception>(() => uploader.UploadNextAsync()); // 第 40 批中心已收件但确认响应丢失
                Assert.Equal(batches - acknowledged, (await store.StatusAsync()).PendingBatches);
                await Assert.ThrowsAnyAsync<Exception>(() => uploader.UploadNextAsync()); // 补传过程中再次断网
                Assert.Equal(batches - acknowledged, (await store.StatusAsync()).PendingBatches);

                // 网关重启：待补传数量与恢复进度从 SQLite 准确恢复，之后继续补传。
                Assert.Equal(batches - acknowledged, (await reopened.StatusAsync()).PendingBatches);
                var midProgress = await reopened.GetBackfillProgressAsync();
                Assert.Equal(GatewayRecoveryStates.Recovering, midProgress.State);
                Assert.Equal(acknowledged, midProgress.RecoveredBatches);
                Assert.Equal(batches - acknowledged, midProgress.PendingBatches);
                Assert.NotNull(midProgress.RemainingSeconds);
                using var resumedUploader = new GatewayTelemetryUploader(reopened, new Uri(url), rig.Caller.Id, rig.Token, rig.Session.SessionId, allowLoopbackHttp: true, budget: budget);
                mode = 1;
                await Assert.ThrowsAnyAsync<Exception>(() => resumedUploader.UploadNextAsync()); // 第 41 批再次确认丢失，保留重发
                Assert.Equal(batches - acknowledged, (await reopened.StatusAsync()).PendingBatches);
                mode = 2;
                while (await reopened.PeekAsync() is not null) Assert.True(await resumedUploader.UploadNextAsync());
                Assert.Equal(0, (await reopened.StatusAsync()).PendingBatches);
                Assert.Equal(batches, (await reopened.StatusAsync()).LastAcknowledged);
                var doneProgress = await reopened.GetBackfillProgressAsync();
                Assert.Equal(GatewayRecoveryStates.Completed, doneProgress.State);
                Assert.Equal(1, doneProgress.ProgressRatio); Assert.Equal(batches, doneProgress.RecoveredBatches);

                // 重复发送同一数据包返回原确认，不产生新的收件、轨迹或业务历史点。
                var duplicate = await rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, firstPayloads[0].Payload, firstPayloads[0].Hash, default);
                Assert.Equal(1, duplicate.Sequence);
            }
            finally { await app.StopAsync(); await app.DisposeAsync(); }

            await using (var rt = await rig.Runtime.CreateDbContextAsync())
                Assert.Equal(batches, await rt.GatewayInbox.CountAsync());
            while (await rig.Service.ProcessOneAsync(default)) { }
            var history = await rig.ReadHistoryAsync();
            Assert.Equal(batches, history.Count);
            Assert.Equal(Enumerable.Range(0, batches).Select(i => 1000d + i).ToArray(), history.OrderBy(x => x.Ts).Select(x => x.Value).ToArray());
            var traces = await rig.Service.ListBatchTracesAsync(rig.Caller.Id, 200, default);
            Assert.Equal(batches, traces.Count); Assert.Equal(batches, traces.Select(x => x.Sequence).Distinct().Count());
            Assert.All(traces, x => { Assert.NotNull(x.HistoryCompletedTs); Assert.Null(x.DeadLetteredTs); });

            var finalStorage = await reopened.GetStorageReportAsync();
            await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
                new GatewayHeartbeat(rig.Revision, 0, 0, null, null, null, null, finalStorage), default);
            var report = await rig.Service.GetRecoveryReportAsync(rig.Caller.Id, default);
            Assert.Equal(GatewayRecoveryStates.Completed, report.State);
            Assert.Equal(0, report.PendingBatches); Assert.Equal(batches, report.RecoveredBatches); Assert.Equal(1, report.ProgressRatio);
            Assert.Equal(0, report.CenterDeadLetterBatches); Assert.Equal(batches, report.RecentReceivedBatches); Assert.Equal(batches, report.RecentCompletedBatches);
            Assert.Contains(report.Notes, note => note.Contains("当前无待补传数据"));
            Assert.Equal(finalStorage.MaxPendingBytes, report.RemainingCapacityBytes);
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task GatewaySkippedSequenceHeaderMustMatchExactContiguousGap()
    {
        await using var rig = await Rig.CreateAsync();
        Assert.Equal(1, (await rig.AcceptAsync(rig.Packet(1, 1))).Sequence);
        var jump = JsonSerializer.Serialize(rig.Packet(4, 4), GatewayProtocol.Json); var jumpHash = GatewayCenterService.TokenHash(jump);
        Assert.Equal(409, (await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, jump, jumpHash, default))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, jump, jumpHash, default, "2"))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<GatewayRequestException>(() => rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, jump, jumpHash, default, "bad"))).StatusCode);
        Assert.Equal(4, (await rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, jump, jumpHash, default, "2,3")).Sequence);
        await using (var runtime = await rig.Runtime.CreateDbContextAsync())
        {
            Assert.Equal(4, (await runtime.GatewayStreams.SingleAsync()).ReceivedThrough);
            Assert.True(await runtime.OperationLogs.AnyAsync(x => x.Action.Contains("异常数据包已隔离，显式跳过序号：2～3")));
        }
        var again = await rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, jump, jumpHash, default, "2,3");
        Assert.Equal(4, again.Sequence);
        Assert.Equal(5, (await rig.AcceptAsync(rig.Packet(5, 5))).Sequence);
    }

    [Fact]
    public async Task CenterLoadRisesWithInboxPressureAndIsReturnedOnHeartbeat()
    {
        await using var probe = await Rig.CreateAsync();
        var packetBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(probe.Packet(1, 1), GatewayProtocol.Json));
        await using var rig = await Rig.CreateAsync(maxInboxBytes: packetBytes * 5);
        var normal = await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new GatewayHeartbeat(rig.Revision, 0, 0, null, null), default);
        Assert.NotNull(normal.ServerLoad); Assert.Equal(GatewayServerLoadLevels.Normal, normal.ServerLoad!.Level);
        for (var seq = 1; seq <= 4; seq++) await rig.AcceptAsync(rig.Packet(seq, seq));
        rig.Clock.Now += 2000;
        var busy = await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId, new GatewayHeartbeat(rig.Revision, 0, 0, null, null), default);
        Assert.NotNull(busy.ServerLoad);
        Assert.Equal(GatewayServerLoadLevels.Overloaded, busy.ServerLoad!.Level);
        Assert.True(busy.ServerLoad.Score >= 0.75);
        Assert.True(busy.ServerLoad.RecommendedBackfillIntervalMs >= 5000);
        Assert.True(busy.ServerLoad.RealtimeReservedRatio >= 0.75);
    }
}