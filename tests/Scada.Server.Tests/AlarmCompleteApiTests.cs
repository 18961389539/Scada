using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

/// <summary>
/// P1-9 报警完整状态机接口验收：人工抑制/解除、升级、确认人/时间/处理说明、关联查询、统一状态汇总、
/// 解除后历史查询与通知渠道状态/死信汇总。
/// </summary>
public sealed class AlarmCompleteApiTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site = site;
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private IDbContextFactory<ConfigDbContext> Config() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();

    private async Task<int> NewAlarmAsync(int tagId, int deviceId, AlarmLevel level = AlarmLevel.Warning, string message = "P1-9 报警")
    {
        await using var db = await Runtime().CreateDbContextAsync();
        var alarm = new AlarmEvent { TagId = tagId, DeviceId = deviceId, Level = level, Message = message, StartTs = ScadaTime.NowMs() };
        db.AlarmEvents.Add(alarm);
        await db.SaveChangesAsync();
        return alarm.Id;
    }

    [Fact]
    public async Task AlarmLifecycleEndpointsPersistSuppressEscalateAckAndExposeUnifiedHistory()
    {
        var op = await _site.ClientAsync("opA");
        var admin = await _site.ClientAsync("admin");
        var alarmId = await NewAlarmAsync(_site.TagA, _site.DeviceA, AlarmLevel.Critical, "反应釜超温-API");
        var otherAreaAlarm = await NewAlarmAsync(_site.TagB, _site.DeviceB, AlarmLevel.Warning, "B区报警-API");

        // 无原因抑制被拒绝；越权抑制返回 403。
        var missing = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/suppress", new { reason = " " });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var forbidden = await op.PostAsJsonAsync($"/api/alarms/{otherAreaAlarm}/suppress", new { reason = "越权" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // 人工抑制：统一状态 Suppressed，记录抑制人/来源/原因/到期时间，声光不外发。
        var suppressedResponse = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/suppress", new { reason = "计划检修旁路", minutes = 30 });
        Assert.Equal(HttpStatusCode.OK, suppressedResponse.StatusCode);
        var suppressed = (await suppressedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("alarm");
        Assert.True(suppressed.GetProperty("suppressed").GetBoolean());
        Assert.Equal("Manual", suppressed.GetProperty("suppressSource").GetString());
        Assert.Equal("opA", suppressed.GetProperty("suppressedBy").GetString());
        Assert.Equal("计划检修旁路", suppressed.GetProperty("suppressReason").GetString());
        Assert.Equal("Suppressed", suppressed.GetProperty("status").GetString());
        Assert.False(suppressed.GetProperty("annunciated").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, suppressed.GetProperty("suppressUntilTs").ValueKind);

        // 解除抑制：恢复 Active 并可重新发声。
        var unsuppressResponse = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/unsuppress", new { note = "检修完成" });
        Assert.Equal(HttpStatusCode.OK, unsuppressResponse.StatusCode);
        var active = (await unsuppressResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("alarm");
        Assert.False(active.GetProperty("suppressed").GetBoolean());
        Assert.Equal("Active", active.GetProperty("status").GetString());
        Assert.True(active.GetProperty("annunciated").GetBoolean());

        // 人工升级：Escalated 且累计次数。
        var escalateResponse = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/escalate", new { note = "联系值班长" });
        Assert.Equal(HttpStatusCode.OK, escalateResponse.StatusCode);
        var escalated = (await escalateResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("alarm");
        Assert.True(escalated.GetProperty("escalated").GetBoolean());
        Assert.Equal("Escalated", escalated.GetProperty("status").GetString());
        Assert.Equal(1, escalated.GetProperty("escalationCount").GetInt32());

        // 严重报警确认必须填写处理说明；填写后记录确认人、确认时间与处理说明。
        var noNote = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/ack", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noNote.StatusCode);
        var ackResponse = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/ack", new { note = "已现场处理并复位" });
        Assert.Equal(HttpStatusCode.OK, ackResponse.StatusCode);
        var acked = (await ackResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("alarm");
        Assert.Equal("opA", acked.GetProperty("ackUser").GetString());
        Assert.Equal("已现场处理并复位", acked.GetProperty("ackNote").GetString());
        Assert.NotEqual(JsonValueKind.Null, acked.GetProperty("ackTs").ValueKind);
        Assert.Equal("Acknowledged", acked.GetProperty("status").GetString());
        Assert.Equal("Acked", acked.GetProperty("state").GetString());
        var escalateAfterAck = await op.PostAsJsonAsync($"/api/alarms/{alarmId}/escalate", new { note = "迟到升级" });
        Assert.Equal(HttpStatusCode.BadRequest, escalateAfterAck.StatusCode);
        var unchanged = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/{alarmId}/timeline");
        Assert.Equal(1, unchanged.GetProperty("alarm").GetProperty("escalationCount").GetInt32());

        // 恢复后统一状态 Closed；报警解除后按历史查询仍可拿到确认人/时间/处理说明与完整时间线。
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var row = await db.AlarmEvents.SingleAsync(x => x.Id == alarmId);
            row.EndTs = row.AckTs + 100;
            row.EndReason = "温度恢复";
            await db.SaveChangesAsync();
        }
        var history = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms?from=0&to={ScadaTime.NowMs() + 60_000}&limit=100");
        var found = history.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == alarmId);
        Assert.Equal("Closed", found.GetProperty("status").GetString());
        Assert.Equal("opA", found.GetProperty("ackUser").GetString());
        Assert.Equal("已现场处理并复位", found.GetProperty("ackNote").GetString());
        Assert.True(found.GetProperty("mergedCount").GetInt32() >= 0);
        var timeline = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/{alarmId}/timeline");
        var actions = timeline.GetProperty("activities").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Contains("suppress", actions);
        Assert.Contains("unsuppress", actions);
        Assert.Contains("escalate", actions);
        Assert.Contains("ack", actions);

        // 关联查询：同一设备时间窗内的报警归入同一关联组并给出根因事件/合并次数。
        var sameDeviceId = await NewAlarmAsync(_site.TagA, _site.DeviceA, AlarmLevel.Warning, "同设备关联报警-API");
        var related = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/{alarmId}/related?windowMinutes=10");
        Assert.Equal(alarmId, related.GetProperty("alarmId").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(related.GetProperty("correlationGroup").GetString()));
        var relatedIds = related.GetProperty("related").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        Assert.Contains((long)alarmId, relatedIds);
        Assert.Contains((long)sameDeviceId, relatedIds);
        Assert.DoesNotContain(relatedIds, id => id == otherAreaAlarm);

        // 汇总暴露统一 9 态与完整转换表。
        var summary = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/summary");
        var unifiedStates = summary.GetProperty("stateMachine").GetProperty("unifiedStates").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Equal(new[] { "Normal", "Active", "Acknowledged", "Shelved", "Suppressed", "OutOfService", "Returned", "Escalated", "Closed" }, unifiedStates);
        Assert.True(summary.GetProperty("stateMachine").GetProperty("unifiedTable").GetArrayLength() >= 9 * 10);
        Assert.True(summary.GetProperty("statusCounts").TryGetProperty("escalated", out _));
    }

    [Fact]
    public async Task NotificationChannelStatusAndOutboxSummaryExposeRetryAndDeadLetterState()
    {
        var admin = await _site.ClientAsync("admin");
        var alarmId = await NewAlarmAsync(_site.TagA, _site.DeviceA, AlarmLevel.Warning, "通知死信测试");
        int channelId;
        var now = ScadaTime.NowMs();
        await using (var config = await Config().CreateDbContextAsync())
        {
            var channel = new NotificationChannel
            {
                Name = "运维邮件-" + Guid.NewGuid().ToString("N")[..6],
                Type = NotificationChannelType.Email, Enabled = true,
                SettingsJson = "{\"host\":\"smtp.example.com\",\"port\":25,\"useSsl\":false,\"from\":\"scada@example.com\"}"
            };
            config.NotificationChannels.Add(channel);
            await config.SaveChangesAsync();
            channelId = channel.Id;
        }
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                DedupKey = "p9-dead-" + alarmId, DeliveryKey = "p9-dead-" + alarmId, AlarmEventId = alarmId,
                RouteId = 0, ChannelId = channelId, Action = "raise", Status = NotificationOutboxStatus.Failed,
                Attempts = 5, MaxAttempts = 5, CreatedTs = now - 10_000, FinishedTs = now,
                LastError = "smtp timeout"
            });
            await db.SaveChangesAsync();
        }

        var statuses = await admin.GetFromJsonAsync<JsonElement>("/api/notification-channels/status");
        var row = statuses.EnumerateArray().Single(x => x.GetProperty("channelId").GetInt32() == channelId);
        Assert.Equal("Email", row.GetProperty("type").GetString());
        Assert.Equal("dead-letter", row.GetProperty("status").GetString());
        Assert.Equal(1, row.GetProperty("deadLetter").GetInt32());
        Assert.Contains("smtp timeout", row.GetProperty("lastError").GetString());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("lastFailureTs").ValueKind);

        // 渠道停用后状态为 disabled（仍然保留死信统计）。
        await using (var config = await Config().CreateDbContextAsync())
        {
            var channel = await config.NotificationChannels.SingleAsync(x => x.Id == channelId);
            channel.Enabled = false;
            await config.SaveChangesAsync();
        }
        var disabled = await admin.GetFromJsonAsync<JsonElement>("/api/notification-channels/status");
        Assert.Equal("disabled", disabled.EnumerateArray().Single(x => x.GetProperty("channelId").GetInt32() == channelId).GetProperty("status").GetString());

        var summary = await admin.GetFromJsonAsync<JsonElement>("/api/notification-outbox/summary");
        Assert.True(summary.GetProperty("deadLetter").GetInt32() >= 1);
        Assert.True(summary.GetProperty("finalFailed").GetInt32() >= 1);
        Assert.True(summary.GetProperty("maxAttempts").GetInt32() >= 1);
        Assert.True(summary.GetProperty("retryBaseSec").GetInt32() >= 0);
    }
}
