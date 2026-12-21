using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Gateway;
using Scada.Server.Services;

namespace Scada.Server.Tests;

// 评审项 37 验收：按测试站正常吞吐断网 → 触发容量预警与满载暂停 → 恢复后首次确认丢失 → 已落盘数据补齐且不重复。
// 同时验证存储暂停区间独立于 PLC 离线：暂停期间不生成设备离线报警，暂停报告与批次三阶段可查询。
public partial class GatewayCenterTests
{
    [Fact]
    public async Task OfflineCacheWarnsPausesOnFullThenBackfillsOnceAfterLostFirstAck()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-offline-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var tagIds = new List<int>();
            await using var rig = await Rig.CreateAsync(configure: async r =>
            {
                await using var db = r.Factory.CreateDbContext();
                var extra = Enumerable.Range(1, 6).Select(i => new Tag
                {
                    DeviceId = r.DeviceId, Name = $"signal{i}", DataType = TagDataType.Float, ArchiveMode = ArchiveMode.Periodic, Deadband = .1
                }).ToList();
                db.Tags.AddRange(extra); await db.SaveChangesAsync();
                tagIds.Add(r.TagId); tagIds.AddRange(extra.Select(x => x.Id));
            });
            Assert.Equal(7, tagIds.Count);

            const long maxPendingBytes = 4096;
            var storePath = Path.Combine(root, "gateway.db");
            _ = new GatewayAgentStore(storePath, maxPendingBytes);
            using (var db = new SqliteConnection($"Data Source={storePath};Pooling=False"))
            {
                db.Open(); using var command = db.CreateCommand();
                command.CommandText = "UPDATE Meta SET Value=$stream WHERE Key='StreamId'";
                command.Parameters.AddWithValue("$stream", rig.Stream.ToString("D")); command.ExecuteNonQuery();
            }
            var store = new GatewayAgentStore(storePath, maxPendingBytes);
            Assert.Equal(rig.Stream, store.StreamId);
            var limits = new GatewayCapacityThresholds(0.8, 0, 600);

            // 断网期间按测试站正常吞吐每秒产生一批（7 个测点）；队列缩小到 4 KiB 以在验收中快速触发预警与满载。
            var appended = new List<long>(); var warned = false; GatewaySpoolFullException? full = null;
            for (var i = 0; i < 200 && full is null; i++)
            {
                rig.Clock.Now += 1000;
                var values = tagIds.Select((tagId, index) => new TagValue(tagId, 100 + i + index, TagQuality.Good, rig.Clock.Now, i)).ToArray();
                try
                {
                    appended.Add(await store.AppendAsync(rig.DeviceId, rig.Revision, values));
                    var report = await store.GetStorageReportAsync(limits);
                    warned |= report.Level == GatewayCapacityLevels.Warning;
                }
                catch (GatewaySpoolFullException ex) { full = ex; }
            }
            Assert.True(warned, "队列应在满载前先触发容量预警");
            Assert.NotNull(full); Assert.NotEmpty(appended);

            var fullReport = await store.GetStorageReportAsync(limits);
            Assert.Equal(GatewayCapacityLevels.Full, fullReport.Level);
            Assert.Contains("storage_pause_active", fullReport.Reasons);
            Assert.NotNull(fullReport.ActivePause);
            Assert.Equal("queue_full", fullReport.ActivePause!.Reason);
            Assert.Equal(1, fullReport.PauseCount);
            // 已保存待传与暂停未采集分开核算：暂停区间独立计数，不改写已落盘批次数与字节数。
            Assert.Equal(appended.Count, fullReport.PendingBatches);
            Assert.True(fullReport.PendingBytes > 0 && fullReport.PendingBytes <= fullReport.MaxPendingBytes);
            Assert.True(fullReport.NetBytesPerSecond > 0);
            Assert.NotNull(fullReport.EstimatedOfflineSeconds);
            Assert.NotNull(fullReport.OldestPendingTs);
            Assert.True(fullReport.DiskTotalBytes > 0);
            Assert.Equal(0, fullReport.CommandJournal.Total);

            // 容量报告随心跳上报；存储暂停期间设备状态是“采集持久记录失败”，不能升级为 PLC 设备离线报警。
            var failing = new CollectorDeviceStatus(rig.DeviceId, "remote", false,
                "采集持久记录失败，本轮数据不发布，稍后重试（累计 1 次）：网关持久队列已满", rig.Clock.Now - 1000, 1, tagIds.Count, 0, 0,
                rig.Clock.Now, DeviceErrorCause.GatewayQueueFull);
            await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
                new GatewayHeartbeat(rig.Revision, fullReport.PendingBatches, fullReport.PendingBytes, fullReport.OldestPendingTs, null, [failing], null, fullReport), default);
            var adminFull = (await rig.Service.ListAsync(default)).Single();
            Assert.NotNull(adminFull.Storage); Assert.Equal(GatewayCapacityLevels.Full, adminFull.Storage!.Level);
            Assert.NotNull(adminFull.Storage.ActivePause); Assert.Equal(1, adminFull.Storage.PauseCount);
            rig.Clock.Now += 4000;
            Assert.Equal(0, await rig.Service.ReconcileDeviceAlarmsAsync(default));
            await using (var rt = await rig.Runtime.CreateDbContextAsync())
                Assert.False(await rt.AlarmEvents.AnyAsync(x => x.DeviceId == rig.DeviceId && x.RuleId == null && x.EndTs == null));

            // 恢复联网：最小网关协议宿主调用真实中心服务受理遥测；首包中心已收件但响应丢失，迫使网关保留并重发同一包。
            var head = (await store.PeekAsync())!; var firstJson = head.Json; var firstHash = head.Sha256;
            var lostAck = new[] { 1 };
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            app.MapPost("/api/gateway-agent/telemetry", async (HttpContext http) =>
            {
                using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
                var payload = await reader.ReadToEndAsync();
                var sessionId = Guid.Parse(http.Request.Headers["X-Scada-Session"].ToString());
                var ack = await rig.Service.AcceptAsync(rig.Caller, sessionId, payload, http.Request.Headers["X-Scada-Payload-Sha256"].ToString(), default);
                if (Interlocked.Exchange(ref lostAck[0], 0) == 1) { http.Abort(); return Results.Empty; }
                return Results.Json(ack, GatewayProtocol.Json);
            });
            await app.StartAsync();
            try
            {
                var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First(x => x.StartsWith("http://127.0.0.1:", StringComparison.Ordinal));
                using var uploader = new GatewayTelemetryUploader(store, new Uri(url), rig.Caller.Id, new string('x', 43), rig.Session.SessionId, allowLoopbackHttp: true);
                await Assert.ThrowsAnyAsync<Exception>(() => uploader.UploadNextAsync());
                Assert.Equal(appended.Count, (await store.StatusAsync()).PendingBatches); // 首次确认丢失，队首未被删除
                var sent = 0;
                while (await store.PeekAsync() is not null)
                {
                    Assert.True(await uploader.UploadNextAsync()); sent++;
                    Assert.True(sent <= appended.Count, "重发不应无限循环");
                }
                Assert.Equal(appended.Count, sent);
            }
            finally { await app.StopAsync(); await app.DisposeAsync(); }

            await using (var rt = await rig.Runtime.CreateDbContextAsync())
            {
                Assert.Equal(appended.Count, await rt.GatewayInbox.CountAsync()); // 首包去重后每批只收件一次
                Assert.Equal(appended.Count, await rt.GatewayBatchTraces.CountAsync());
            }
            while (await rig.Service.ProcessOneAsync(default)) { }
            var history = await rig.ReadHistoryAsync();
            Assert.Equal(appended.Count, history.Count);
            Assert.Equal(appended.Select((_, i) => (double)(100 + i)).ToArray(), history.OrderBy(x => x.Ts).Select(x => x.Value).ToArray());

            // 每批展示三阶段：网关提交 → 中心收件 → 历史完成。
            var traces = await rig.Service.ListBatchTracesAsync(rig.Caller.Id, 200, default);
            Assert.Equal(appended.Count, traces.Count);
            Assert.Equal(appended.Count, traces.Select(x => x.Sequence).Distinct().Count());
            Assert.All(traces, trace =>
            {
                Assert.True(trace.SubmittedTs > 0); Assert.True(trace.ReceivedTs > 0);
                Assert.NotNull(trace.HistoryCompletedTs); Assert.True(trace.HistoryCompletedTs >= trace.ReceivedTs);
                Assert.Null(trace.DeadLetteredTs);
            });

            // 重复投递已完成的序号仍返回确认，但不会新增收件箱、轨迹或历史点。
            var duplicate = await rig.Service.AcceptAsync(rig.Caller, rig.Session.SessionId, firstJson, firstHash, default);
            Assert.Equal(1, duplicate.Sequence);
            await using (var rt = await rig.Runtime.CreateDbContextAsync())
            {
                Assert.Equal(0, await rt.GatewayInbox.CountAsync());
                Assert.Equal(appended.Count, await rt.GatewayBatchTraces.CountAsync());
            }
            Assert.Equal(appended.Count, (await rig.ReadHistoryAsync()).Count);

            // 空间释放后首条成功样本关闭存储暂停区间：区间终点明确为该样本时间，暂停区间与已保存待传分开统计。
            rig.Clock.Now += 1000;
            var resumedValues = tagIds.Select((tagId, index) => new TagValue(tagId, 500 + index, TagQuality.Good, rig.Clock.Now, 1000)).ToArray();
            var resumedSequence = await store.AppendAsync(rig.DeviceId, rig.Revision, resumedValues);
            var resumedPacket = (await store.PeekAsync())!;
            Assert.Equal(resumedSequence, resumedPacket.Sequence);
            var reopened = new GatewayAgentStore(storePath, maxPendingBytes);
            var closed = Assert.Single(await reopened.ListPauseIntervalsAsync());
            Assert.NotNull(closed.ResumedFirstSampleTs);
            Assert.Equal(resumedPacket.Packet.CreatedTs, closed.ResumedFirstSampleTs);
            Assert.True(closed.ResumedFirstSampleTs >= closed.StartTs);
            var resumedReport = await reopened.GetStorageReportAsync(limits);
            Assert.Null(resumedReport.ActivePause);
            Assert.Equal(1, resumedReport.PauseCount);
            Assert.Equal(closed.ResumedFirstSampleTs - closed.StartTs, resumedReport.PausedTotalMs);
            Assert.Equal(1, resumedReport.PendingBatches); // 恢复后的新样本进入待传；暂停期间未采集单独统计

            var healthy = new CollectorDeviceStatus(rig.DeviceId, "remote", true, null, rig.Clock.Now, 1, tagIds.Count, 0, 0, rig.Clock.Now);
            await rig.Service.HeartbeatAsync(rig.Caller, rig.Session.SessionId,
                new GatewayHeartbeat(rig.Revision, resumedReport.PendingBatches, resumedReport.PendingBytes, resumedReport.OldestPendingTs, null, [healthy], null, resumedReport), default);
            var adminResumed = (await rig.Service.ListAsync(default)).Single();
            Assert.NotNull(adminResumed.Storage); Assert.Null(adminResumed.Storage!.ActivePause);
            Assert.Equal(1, adminResumed.Storage.PauseCount);
            Assert.Single(adminResumed.Storage.RecentPauses);
            Assert.NotNull(adminResumed.Storage.RecentPauses[0].ResumedFirstSampleTs);
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}