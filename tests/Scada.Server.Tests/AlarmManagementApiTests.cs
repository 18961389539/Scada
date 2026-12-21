using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Notifications;

namespace Scada.Server.Tests;

// 报警管理接口：暂挂/停用/备注时间线/通知配置/KPI 均按区域授权，配置变更有差分审计，凭据加密脱敏。
public sealed class AlarmManagementApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public AlarmManagementApiTests(AuthorizationTests.Site site) => _site = site;

    private async Task<int> RuleAsync(int tagId)
    {
        var admin = await _site.ClientAsync("admin");
        var response = await admin.PostAsJsonAsync("/api/alarm-rules", new { tagId, type = "High", threshold = 1000, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "规则" + Guid.NewGuid().ToString("N")[..4] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task RuleValidationReturnsStructuredIssues()
    {
        var admin = await _site.ClientAsync("admin");
        var response = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId = _site.TagA, type = "High", threshold = 1000, level = "Warning",
            delaySec = -1, recoverDeadband = 0, enabled = true, message = "结构化校验" + Guid.NewGuid().ToString("N")[..4]
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var (message, issues) = await BodyAsync(response);
        Assert.Contains("报警延时", message);
        Assert.Equal("alarm.delay.negative", issues[0].GetProperty("code").GetString());
        Assert.Equal("delaySec", issues[0].GetProperty("field").GetString());
    }

    private static async Task<(string Message, JsonElement Issues)> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("message").GetString() ?? "", body.GetProperty("issues"));
    }

    private async Task<int> ActiveAlarmAsync(int tagId, int? ruleId, long? start = null, Scada.Core.Enums.AlarmLevel level = Scada.Core.Enums.AlarmLevel.Warning)
    {
        await using var db = await Runtime().CreateDbContextAsync();
        var alarm = new AlarmEvent { TagId = tagId, RuleId = ruleId, DeviceId = tagId == _site.TagA ? _site.DeviceA : _site.DeviceB, Level = level, Message = "活动报警", StartTs = start ?? ScadaTime.NowMs() };
        db.AlarmEvents.Add(alarm); await db.SaveChangesAsync(); return alarm.Id;
    }

    private IDbContextFactory<ConfigDbContext> Factory() => _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> Runtime() => _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    [Fact]
    public async Task CsvExportImportRoundTripUpdatesByStableKey()
    {
        var admin = await _site.ClientAsync("admin");
        var ruleId = await RuleAsync(_site.TagA);
        var exported = await admin.GetAsync($"/api/alarm-rules/export?format=csv&tagId={_site.TagA}");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        var csv = await exported.Content.ReadAsStringAsync();
        Assert.Contains("规则键", csv);
        Assert.Contains($"\"{ruleId}\"", csv);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "alarm-rules.csv");
        var imported = await admin.PostAsync("/api/alarm-rules/import", form);
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        var result = await imported.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, result.GetProperty("created").GetInt32());
        Assert.True(result.GetProperty("updated").GetInt32() >= 1);
        Assert.Equal(0, result.GetProperty("skipped").GetInt32());
    }

    [Fact]
    public async Task CategoryFilterUsesEventSnapshotAndReturnsGovernanceFields()
    {
        var admin = await _site.ClientAsync("admin");
        var ruleId = await RuleAsync(_site.TagA);
        int alarmId;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var alarm = new AlarmEvent
            {
                TagId = _site.TagA, RuleId = ruleId, DeviceId = _site.DeviceA, Level = Scada.Core.Enums.AlarmLevel.Warning,
                Category = Scada.Core.Enums.AlarmCategory.Equipment, Consequence = Scada.Core.Enums.AlarmConsequence.Severe,
                ResponseTimeSec = 120, Message = "设备类别报警" + Guid.NewGuid().ToString("N")[..4], StartTs = ScadaTime.NowMs()
            };
            db.AlarmEvents.Add(alarm); await db.SaveChangesAsync(); alarmId = alarm.Id;
        }

        var equipment = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/page?live=true&category=Equipment&limit=500");
        var row = equipment.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == alarmId);
        Assert.Equal("Equipment", row.GetProperty("category").GetString());
        Assert.Equal("Severe", row.GetProperty("consequence").GetString());
        Assert.Equal(120, row.GetProperty("responseTimeSec").GetInt32());

        var process = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/page?live=true&category=Process&limit=500");
        Assert.DoesNotContain(process.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetInt32() == alarmId);
    }

    [Fact]
    public async Task SimulatePreviewsLevelAndExpressionRules()
    {
        var admin = await _site.ClientAsync("admin");
        var levelRule = await RuleAsync(_site.TagA);
        var raised = await admin.PostAsJsonAsync($"/api/alarm-rules/{levelRule}/simulate", new { value = 1100 });
        Assert.Equal(HttpStatusCode.OK, raised.StatusCode);
        var body = await raised.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("triggered").GetBoolean());
        Assert.Contains("当前 1100", body.GetProperty("message").GetString());
        Assert.Contains("High", body.GetProperty("messageEn").GetString());
        var clear = await admin.PostAsJsonAsync($"/api/alarm-rules/{levelRule}/simulate", new { value = 900 });
        Assert.False((await clear.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("triggered").GetBoolean());

        var expressionRule = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId = _site.TagA, type = "Expression", threshold = 0, level = "Warning", delaySec = 0,
            recoverDeadband = 0, enabled = true, expression = $"#{_site.TagB} > 10",
            message = "组合条件" + Guid.NewGuid().ToString("N")[..4]
        });
        Assert.Equal(HttpStatusCode.Created, expressionRule.StatusCode);
        var ruleId = (await expressionRule.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var simulated = await admin.PostAsJsonAsync($"/api/alarm-rules/{ruleId}/simulate", new
        {
            value = 0,
            references = new Dictionary<int, double> { [_site.TagB] = 20 }
        });
        Assert.Equal(HttpStatusCode.OK, simulated.StatusCode);
        var expressionBody = await simulated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(expressionBody.GetProperty("triggered").GetBoolean());
        Assert.Contains("组合条件", expressionBody.GetProperty("message").GetString());
        Assert.Contains("composite condition", expressionBody.GetProperty("messageEn").GetString());
    }

    [Fact]
    public async Task ShelveNeedsReasonIsAreaScopedAuditedAndListedPerArea()
    {
        var ruleA = await RuleAsync(_site.TagA); var ruleB = await RuleAsync(_site.TagB);
        var alarmA = await ActiveAlarmAsync(_site.TagA, ruleA);
        var op = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/shelve", new { minutes = 30, reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/shelve", new { minutes = 100000, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/shelve", new { minutes = 30, reason = "仪表校验" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleB}/shelve", new { minutes = 30, reason = "越权" })).StatusCode);
        Assert.StartsWith("拒绝", (await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == $"暂挂报警规则 #{ruleB}"))!.Result);
        var audit = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == $"暂挂报警规则 #{ruleA}");
        Assert.Contains("仪表校验", audit!.Details);

        var listed = await op.GetFromJsonAsync<JsonElement[]>($"/api/alarms?live=true");
        var row = listed!.Single(x => x.GetProperty("id").GetInt32() == alarmA);
        Assert.True(row.GetProperty("shelved").GetBoolean()); Assert.Equal("Unack", row.GetProperty("state").GetString());

        var admin = await _site.ClientAsync("admin");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/alarm-rules/{ruleB}/shelve", new { minutes = 10, reason = "B区检修" })).StatusCode);
        var shelves = await op.GetFromJsonAsync<JsonElement[]>("/api/alarm-shelves");
        Assert.Contains(shelves!, x => x.GetProperty("ruleId").GetInt32() == ruleA);
        Assert.DoesNotContain(shelves!, x => x.GetProperty("ruleId").GetInt32() == ruleB);

        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/unshelve", new { reason = "校验完成" })).StatusCode);
        var timeline = await op.GetFromJsonAsync<JsonElement>($"/api/alarms/{alarmA}/timeline");
        var actions = timeline.GetProperty("activities").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToArray();
        Assert.Equal(new[] { "shelve", "unshelve" }, actions);
        Assert.False(timeline.GetProperty("alarm").GetProperty("shelved").GetBoolean());
    }

    [Fact]
    public async Task AckNotesBuildTimelineAndCrossAreaNotesAreRejected()
    {
        var alarmA = await ActiveAlarmAsync(_site.TagA, null);
        var alarmB = await ActiveAlarmAsync(_site.TagB, null);
        var op = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/alarms/{alarmA}/ack", new { note = "已通知巡检" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/alarms/{alarmA}/notes", new { note = "现场确认阀门卡涩" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync($"/api/alarms/{alarmA}/notes", new { note = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/alarms/{alarmB}/notes", new { note = "越权" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await op.GetAsync($"/api/alarms/{alarmB}/timeline")).StatusCode);
        var timeline = await op.GetFromJsonAsync<JsonElement>($"/api/alarms/{alarmA}/timeline");
        var items = timeline.GetProperty("activities").EnumerateArray().Select(x => (x.GetProperty("action").GetString(), x.GetProperty("note").GetString(), x.GetProperty("user").GetString())).ToArray();
        Assert.Equal(("ack", "已通知巡检", "opA"), items[0]);
        Assert.Equal(("comment", "现场确认阀门卡涩", "opA"), items[1]);
        Assert.Equal("Acked", timeline.GetProperty("alarm").GetProperty("state").GetString());
        // 无请求体的旧式确认仍可用。
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsync($"/api/alarms/{await ActiveAlarmAsync(_site.TagA, null)}/ack", null)).StatusCode);
    }

    [Fact]
    public async Task FailedNotificationsCanBeAcknowledgedPerAreaWithAudit()
    {
        var alarmA = await ActiveAlarmAsync(_site.TagA, null); var alarmB = await ActiveAlarmAsync(_site.TagB, null);
        long idA, idB;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            var a = new NotificationOutbox { DedupKey = $"raise:{alarmA}:t", AlarmEventId = alarmA, RouteId = 1, ChannelId = 1, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 5, MaxAttempts = 5, CreatedTs = now, FinishedTs = now, LastError = "HTTP 500" };
            var b = new NotificationOutbox { DedupKey = $"raise:{alarmB}:t", AlarmEventId = alarmB, RouteId = 1, ChannelId = 1, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 5, MaxAttempts = 5, CreatedTs = now, FinishedTs = now, LastError = "HTTP 500" };
            db.NotificationOutbox.AddRange(a, b); await db.SaveChangesAsync(); idA = a.Id; idB = b.Id;
        }
        var cfg = await _site.ClientAsync("cfgA"); var op = await _site.ClientAsync("opA");
        var listed = await cfg.GetFromJsonAsync<JsonElement[]>("/api/notification-outbox/failed");
        Assert.Contains(listed!, x => x.GetProperty("id").GetInt64() == idA);
        Assert.DoesNotContain(listed!, x => x.GetProperty("id").GetInt64() == idB);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/notification-outbox/acknowledge", new { ids = new[] { idA } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/notification-outbox/acknowledge", new { ids = new[] { idB } })).StatusCode);
        var ok = await cfg.PostAsJsonAsync("/api/notification-outbox/acknowledge", new { ids = new[] { idA } });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledged").GetInt32());
        var audit = await _site.LastLogAsync(x => x.UserName == "cfgA" && x.Action == "知悉通知最终失败" && x.Result == "成功");
        Assert.Contains("acknowledged", audit!.Details);
        await using var check = await Runtime().CreateDbContextAsync();
        Assert.Equal("cfgA", (await check.NotificationOutbox.SingleAsync(x => x.Id == idA)).AcknowledgedBy);
        Assert.Null((await check.NotificationOutbox.SingleAsync(x => x.Id == idB)).AcknowledgedTs);
    }

    [Fact]
    public async Task OutboxDeliveryStagesAndPersonnelConfirmationStayDistinctFromAlarmAck()
    {
        var alarmA = await ActiveAlarmAsync(_site.TagA, null);
        var marker = "alarm:test:" + Guid.NewGuid().ToString("N");
        long outboxId;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            var row = new NotificationOutbox
            {
                DedupKey = marker, DeliveryKey = marker, AlarmEventId = alarmA, RouteId = 1, ChannelId = 1, Action = "raise",
                Status = NotificationOutboxStatus.Sent, Attempts = 1, MaxAttempts = 3, CreatedTs = now, AcceptedTs = now, SentTs = now, FinishedTs = now,
                MayDuplicate = true
            };
            db.NotificationOutbox.Add(row); await db.SaveChangesAsync(); outboxId = row.Id;
        }
        var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        // 只有确认报警权限的值班人员可以查看投递记录并做人员确认。
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.GetAsync("/api/notification-outbox/recent?take=200")).StatusCode);
        var recent = await op.GetFromJsonAsync<JsonElement[]>("/api/notification-outbox/recent?take=200");
        var mine = recent!.Single(x => x.GetProperty("deliveryKey").GetString() == marker);
        Assert.Equal("Accepted", mine.GetProperty("stage").GetString());
        Assert.Equal(1, mine.GetProperty("attempts").GetInt32());
        Assert.True(mine.GetProperty("mayDuplicate").GetBoolean());
        Assert.False(mine.GetProperty("outcomeUnknown").GetBoolean());
        Assert.True(mine.GetProperty("acceptedTs").GetInt64() > 0);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("confirmedTs").ValueKind);

        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync($"/api/notification-outbox/{outboxId}/confirm", new { note = "配置员无确认权" })).StatusCode);
        var confirmed = await op.PostAsJsonAsync($"/api/notification-outbox/{outboxId}/confirm", new { note = "已电话确认" });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var body = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Confirmed", body.GetProperty("stage").GetString());
        Assert.Equal("opA", body.GetProperty("confirmedBy").GetString());
        Assert.True(body.GetProperty("confirmedTs").GetInt64() > 0);

        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var alarm = await db.AlarmEvents.AsNoTracking().SingleAsync(x => x.Id == alarmA);
            Assert.Null(alarm.AckTs); // 人员确认通知不等于报警确认
            var activity = await db.AlarmActivities.SingleAsync(x => x.AlarmEventId == alarmA && x.Action == "notify-confirm");
            Assert.Equal("opA", activity.User);
            Assert.Contains(marker, activity.Note);
            Assert.Contains("已电话确认", activity.Note);
            Assert.False(await db.AlarmActivities.AnyAsync(x => x.AlarmEventId == alarmA && x.Action == "ack"));
        }
        var confirmAudit = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == $"人员确认通知 #{outboxId}" && x.TargetType == "NotificationOutbox");
        Assert.NotNull(confirmAudit);
        Assert.Contains(marker, confirmAudit!.Details);

        // 报警确认是另一条审计，与人员确认通知分开保留。
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/alarms/{alarmA}/ack", new { note = "现场已处理" })).StatusCode);
        var alarmAudit = await _site.LastLogAsync(x => x.UserName == "opA" && x.Action == $"报警确认 #{alarmA}" && x.TargetType == "AlarmEvent");
        Assert.NotNull(alarmAudit);
        await using var verify = await Runtime().CreateDbContextAsync();
        Assert.NotNull(await verify.OperationLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == confirmAudit.Id));
        Assert.NotNull((await verify.AlarmEvents.AsNoTracking().SingleAsync(x => x.Id == alarmA)).AckTs);
        Assert.NotNull((await verify.NotificationOutbox.AsNoTracking().SingleAsync(x => x.Id == outboxId)).ConfirmedTs);
    }

    [Fact]
    public async Task FailedNotificationsCanBeRetriedPerAreaWithAudit()
    {
        var alarmA = await ActiveAlarmAsync(_site.TagA, null); var alarmB = await ActiveAlarmAsync(_site.TagB, null);
        long idA, idB;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            var now = ScadaTime.NowMs();
            var a = new NotificationOutbox { DedupKey = $"raise:{alarmA}:retry", AlarmEventId = alarmA, RouteId = 1, ChannelId = 1, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 5, MaxAttempts = 5, CreatedTs = now, FinishedTs = now, LastError = "HTTP 500", AcknowledgedTs = now, AcknowledgedBy = "cfgA" };
            var b = new NotificationOutbox { DedupKey = $"raise:{alarmB}:retry", AlarmEventId = alarmB, RouteId = 1, ChannelId = 1, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 5, MaxAttempts = 5, CreatedTs = now, FinishedTs = now, LastError = "HTTP 500" };
            db.NotificationOutbox.AddRange(a, b); await db.SaveChangesAsync(); idA = a.Id; idB = b.Id;
        }
        var cfg = await _site.ClientAsync("cfgA"); var op = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/notification-outbox/retry", new { ids = new[] { idA } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/notification-outbox/retry", new { ids = new[] { idB } })).StatusCode);
        var ok = await cfg.PostAsJsonAsync("/api/notification-outbox/retry", new { ids = new[] { idA } });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("retried").GetInt32());
        Assert.Equal(0, body.GetProperty("skipped").GetInt32());
        var audit = await _site.LastLogAsync(x => x.UserName == "cfgA" && x.Action == "重试通知最终失败" && x.Result == "成功");
        Assert.Contains("retried", audit!.Details);
        await using var check = await Runtime().CreateDbContextAsync();
        var row = await check.NotificationOutbox.SingleAsync(x => x.Id == idA);
        Assert.Equal("cfgA", row.AcknowledgedBy);
        Assert.NotNull(row.AcknowledgedTs);
        Assert.Null((await check.NotificationOutbox.SingleAsync(x => x.Id == idB)).AcknowledgedTs);
        Assert.Equal(NotificationOutboxStatus.Failed, (await check.NotificationOutbox.SingleAsync(x => x.Id == idB)).Status);
    }

    [Fact]
    public async Task OutOfServiceNeedsConfigureAndReasonAndWritesDiff()
    {
        var ruleA = await RuleAsync(_site.TagA);
        var op = await _site.ClientAsync("opA"); var cfg = await _site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/out-of-service", new { outOfService = true, reason = "检修" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cfg.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/out-of-service", new { outOfService = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cfg.PostAsJsonAsync($"/api/alarm-rules/{ruleA}/out-of-service", new { outOfService = true, reason = "传感器更换" })).StatusCode);
        var log = await _site.LastLogAsync(x => x.UserName == "cfgA" && x.Action == $"停用报警规则 #{ruleA}");
        using var diff = JsonDocument.Parse(log!.Details!);
        Assert.True(diff.RootElement.GetProperty("changes").GetProperty("outOfService").GetProperty("new").GetBoolean());
        Assert.Equal("传感器更换", diff.RootElement.GetProperty("changes").GetProperty("outOfServiceReason").GetProperty("new").GetString());
        // 条件抑制引用无权区域的测点被拒绝。
        var bad = await cfg.PutAsJsonAsync($"/api/alarm-rules/{ruleA}", new { tagId = _site.TagA, type = "High", threshold = 1, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, suppressTagId = _site.TagB, suppressMode = "WhenOff" });
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
    }

    [Fact]
    public async Task ChannelSecretsAreEncryptedMaskedAndNeverAudited()
    {
        await using var runtime = await Runtime().CreateDbContextAsync();
        var admin = await _site.ClientAsync("admin");
        var create = await admin.PostAsJsonAsync("/api/notification-channels", new { name = "企业微信" + Guid.NewGuid().ToString("N")[..4], type = "Webhook", enabled = true, settings = new { url = "http://127.0.0.1:9/hook", headerName = "Authorization" }, secret = "Bearer super-secret-1" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var body = await create.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetInt32();
        Assert.Equal("***", body.GetProperty("secret").GetString());
        Assert.DoesNotContain("super-secret", await (await admin.GetAsync("/api/notification-channels")).Content.ReadAsStringAsync());

        await using (var db = await Factory().CreateDbContextAsync())
        {
            var stored = await db.NotificationChannels.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.DoesNotContain("super-secret", stored.SecretProtected);
            Assert.Equal("Bearer super-secret-1", _site.Services.GetRequiredService<ISecretProtector>().Unprotect(stored.SecretProtected!));
            Assert.DoesNotContain(await runtime.OperationLogs.AsNoTracking().Where(x => x.Details != null).Select(x => x.Details!).ToListAsync(), d => d.Contains("super-secret"));
        }

        // *** 表示保持原值；改其他字段后凭据不变。
        var update = await admin.PutAsJsonAsync($"/api/notification-channels/{id}", new { name = body.GetProperty("name").GetString(), type = "Webhook", enabled = false, settings = new { url = "http://127.0.0.1:9/hook2", headerName = "Authorization" }, secret = "***" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        await using (var db = await Factory().CreateDbContextAsync())
        {
            var stored = await db.NotificationChannels.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("Bearer super-secret-1", _site.Services.GetRequiredService<ISecretProtector>().Unprotect(stored.SecretProtected!));
        }
        var cfg = await _site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/notification-channels", new { name = "x", type = "Webhook", enabled = true, settings = new { url = "http://a/" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/notification-channels", new { name = "坏地址", type = "Webhook", enabled = true, settings = new { url = "http://u:p@host/" } })).StatusCode);
    }

    [Fact]
    public async Task RoutesAreAreaScopedAndWebhooksAreDeliveredPerAreaAndEscalated()
    {
        await using var receiver = await Receiver.StartAsync();
        var admin = await _site.ClientAsync("admin");
        async Task<int> Channel(string path) => (await (await admin.PostAsJsonAsync("/api/notification-channels", new { name = "hook" + Guid.NewGuid().ToString("N")[..6], type = "Webhook", enabled = true, settings = new { url = receiver.Url + path, headerName = "X-Token" }, secret = "t" + path })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var hookA = await Channel("a"); var hookB = await Channel("b");

        var cfg = await _site.ClientAsync("cfgA");
        object Route(int channel, int? area, int? escalate = null) => new { name = "路由" + Guid.NewGuid().ToString("N")[..4], enabled = true, channelId = channel, areaId = area, minLevel = "Warning", onRaise = escalate is null, onRecover = false, escalateAfterMinutes = escalate };
        Assert.Equal(HttpStatusCode.Created, (await cfg.PostAsJsonAsync("/api/notification-routes", Route(hookA, _site.AreaA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/notification-routes", Route(hookB, _site.AreaB))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/notification-routes", Route(hookB, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/notification-routes", Route(hookB, _site.AreaB))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/notification-routes", Route(hookB, _site.AreaA, escalate: 1))).StatusCode);
        var visible = await cfg.GetFromJsonAsync<JsonElement[]>("/api/notification-routes");
        Assert.All(visible!, x => Assert.Equal(_site.AreaA, x.GetProperty("areaId").GetInt32()));

        var dispatcher = _site.Services.GetRequiredService<AlarmNotificationDispatcher>();
        await using var db = await Runtime().CreateDbContextAsync();
        var alarmA = await db.AlarmEvents.FindAsync(await ActiveAlarmAsync(_site.TagA, null));
        var sent = await dispatcher.ProcessAsync(alarmA!, "raise");
        Assert.Single(sent, x => x.Success);
        var hit = Assert.Single(receiver.Hits);
        Assert.Equal(("/a", "ta"), (hit.Path, hit.Token));
        Assert.Contains("活动报警", hit.Body);

        // 未确认超过 1 分钟：A 区升级路由（发往 b 通道）只发一次。
        var old = await db.AlarmEvents.FindAsync(await ActiveAlarmAsync(_site.TagA, null, ScadaTime.NowMs() - 5 * 60_000));
        var escalated = await dispatcher.ScanEscalationsAsync();
        Assert.Contains(escalated, x => x.Action == "escalate" && x.Success);
        Assert.DoesNotContain(await dispatcher.ScanEscalationsAsync(), x => x.Success);
        Assert.Contains(receiver.Hits, x => x.Path == "/b" && x.Body.Contains("escalate"));
        var timeline = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/{old!.Id}/timeline");
        Assert.Contains(timeline.GetProperty("notifications").EnumerateArray(), x => x.GetProperty("action").GetString() == "escalate");
    }

    [Fact]
    public async Task KpiAndSummaryOnlyCountAuthorizedAreas()
    {
        var start = ScadaTime.NowMs() - 60_000;
        for (var i = 0; i < 3; i++) await ActiveAlarmAsync(_site.TagB, null, start + i);
        await ActiveAlarmAsync(_site.TagA, null, start);
        var op = await _site.ClientAsync("opA"); var admin = await _site.ClientAsync("admin");
        var mine = await op.GetFromJsonAsync<JsonElement>($"/api/alarms/kpi?from={start - 1}&to={start + 10_000}");
        var all = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/kpi?from={start - 1}&to={start + 10_000}");
        Assert.Equal(1, mine.GetProperty("total").GetInt32());
        Assert.Equal(4, all.GetProperty("total").GetInt32());
        var summary = await op.GetFromJsonAsync<JsonElement>("/api/alarms/summary");
        Assert.True(summary.GetProperty("flood").GetProperty("threshold").GetInt32() > 0);
        // 区域操作员能确认自己能看到的报警，两个数一致。
        Assert.Equal(summary.GetProperty("unack").GetInt32(), summary.GetProperty("ackableUnack").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/alarms/kpi?from=0&to={ScadaTime.NowMs()}")).StatusCode);
    }

    [Fact]
    public async Task SummaryAckableUnackStaysZeroWithoutAckPermission()
    {
        await ActiveAlarmAsync(_site.TagA, null);
        var cfg = await _site.ClientAsync("cfgA");
        var summary = await cfg.GetFromJsonAsync<JsonElement>("/api/alarms/summary");
        Assert.True(summary.GetProperty("unack").GetInt32() >= 1);
        Assert.Equal(0, summary.GetProperty("ackableUnack").GetInt32());
    }

    [Fact]
    public async Task CalculatedAlarmWithoutDeviceUsesTagAreas()
    {
        var admin = await _site.ClientAsync("admin");
        var viewRole = (await (await admin.PostAsJsonAsync("/api/roles", new { name = "只看" + Guid.NewGuid().ToString("N")[..6], permissions = new[] { "View" } })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var ackRole = (await (await admin.PostAsJsonAsync("/api/roles", new { name = "只确认" + Guid.NewGuid().ToString("N")[..6], permissions = new[] { "AckAlarm" } })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var userName = "ack" + Guid.NewGuid().ToString("N")[..8];
        var userId = (await (await admin.PostAsJsonAsync("/api/users", new { userName, password = "secret123", displayName = userName, role = "None", enabled = true })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{userId}/assignments", new { assignments = new[] { new { roleId = viewRole, areaId = _site.AreaB }, new { roleId = ackRole, areaId = _site.AreaA } } })).StatusCode);

        var created = await admin.PostAsJsonAsync("/api/calculated-tags", new { name = "B计算" + Guid.NewGuid().ToString("N")[..6], expression = "1", areaId = _site.AreaB });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var tagId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await using var db = await Runtime().CreateDbContextAsync();
        var calc = new AlarmEvent { TagId = tagId, DeviceId = null, Level = Scada.Core.Enums.AlarmLevel.Warning, Message = "计算报警" + tagId, StartTs = ScadaTime.NowMs() };
        var system = new AlarmEvent { TagId = null, DeviceId = null, Level = Scada.Core.Enums.AlarmLevel.Info, Message = "系统报警" + tagId, StartTs = ScadaTime.NowMs() };
        db.AlarmEvents.AddRange(calc, system);
        await db.SaveChangesAsync();

        var user = await _site.ClientAsync(userName);
        var rows = await user.GetFromJsonAsync<JsonElement[]>("/api/alarms?activeOnly=true&limit=5000");
        var calcRow = rows!.Single(x => x.GetProperty("id").GetInt32() == calc.Id);
        Assert.Equal(_site.AreaB, Assert.Single(calcRow.GetProperty("areas").EnumerateArray()).GetInt32());
        var systemRow = rows!.Single(x => x.GetProperty("id").GetInt32() == system.Id);
        Assert.Empty(systemRow.GetProperty("areas").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync($"/api/alarms/{calc.Id}/ack", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.PostAsync($"/api/alarms/{system.Id}/ack", null)).StatusCode);
    }

    [Fact]
    public async Task PriorityFirstKeepsAnOlderCriticalAheadOfANewerInfo()
    {
        var now = ScadaTime.NowMs();
        var critical = await ActiveAlarmAsync(_site.TagA, null, now - 5_000, Scada.Core.Enums.AlarmLevel.Critical);
        var info = await ActiveAlarmAsync(_site.TagA, null, now, Scada.Core.Enums.AlarmLevel.Info);
        var admin = await _site.ClientAsync("admin");
        var from = now - 10_000;
        var byPriority = await admin.GetFromJsonAsync<JsonElement[]>($"/api/alarms?activeOnly=true&priorityFirst=true&from={from}&limit=5000");
        var byTime = await admin.GetFromJsonAsync<JsonElement[]>($"/api/alarms?activeOnly=true&from={from}&limit=5000");
        static int Index(JsonElement[]? rows, int id) => Array.FindIndex(rows ?? [], x => x.GetProperty("id").GetInt32() == id);
        Assert.True(Index(byPriority, critical) >= 0 && Index(byPriority, info) > Index(byPriority, critical));
        Assert.True(Index(byTime, info) >= 0 && Index(byTime, info) < Index(byTime, critical));
    }

    [Fact]

    public async Task CauseAndActionRoundTripAndLabelOnlyMessagesAreRejected()
    {
        var admin = await _site.ClientAsync("admin");
        var label = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId = _site.TagA, type = "High", threshold = 10, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true, message = "高限"
        });
        Assert.Equal(HttpStatusCode.BadRequest, label.StatusCode);
        Assert.Contains("不能只写报警类型", await label.Content.ReadAsStringAsync());

        var created = await admin.PostAsJsonAsync("/api/alarm-rules", new
        {
            tagId = _site.TagA, type = "High", threshold = 10, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true,
            message = "排气温度高限，检查冷却水", cause = "冷却水不足", action = "检查冷却水泵与过滤器"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rule = await created.Content.ReadFromJsonAsync<JsonElement>();
        var ruleId = rule.GetProperty("id").GetInt32();
        Assert.Equal("冷却水不足", rule.GetProperty("cause").GetString());
        Assert.Equal("检查冷却水泵与过滤器", rule.GetProperty("action").GetString());

        var updated = await admin.PutAsJsonAsync($"/api/alarm-rules/{ruleId}", new
        {
            tagId = _site.TagA, type = "High", threshold = 10, level = "Warning", delaySec = 0, recoverDeadband = 0, enabled = true,
            message = "排气温度高限，检查冷却水", cause = "冷却水中断", action = "切换备用泵"
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("冷却水中断", after.GetProperty("cause").GetString());
        Assert.Equal("切换备用泵", after.GetProperty("action").GetString());
    }

    [Fact]
    public async Task OlderNotificationFailuresStayReachable()
    {
        var cfg = await _site.ClientAsync("cfgA");
        var marker = "fail" + Guid.NewGuid().ToString("N")[..6];
        long newer;
        await using (var db = await Runtime().CreateDbContextAsync())
        {
            db.NotificationOutbox.Add(new NotificationOutbox { DedupKey = marker + "-old", AlarmEventId = _site.AlarmA, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 1, MaxAttempts = 1, LastError = marker + "-old", FinishedTs = 1 });
            var row = new NotificationOutbox { DedupKey = marker + "-new", AlarmEventId = _site.AlarmA, Action = "raise", Status = NotificationOutboxStatus.Failed, Attempts = 1, MaxAttempts = 1, LastError = marker + "-new", FinishedTs = 2 };
            db.NotificationOutbox.Add(row);
            await db.SaveChangesAsync();
            newer = row.Id;
        }
        var page = await cfg.GetAsync($"/api/notification-outbox/failed?before={newer}");
        page.EnsureSuccessStatusCode();
        var rows = await page.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.Contains(rows!, x => x.GetProperty("lastError").GetString() == marker + "-old");
        Assert.DoesNotContain(rows!, x => x.GetProperty("id").GetInt64() == newer);
    }

    [Fact]
    public async Task ActiveShelveStaysListedWhenNewerForeignShelvesFillThePage()
    {
        var ruleA = await RuleAsync(_site.TagA);
        var ruleB = await RuleAsync(_site.TagB);
        var reason = "本区仍暂挂" + Guid.NewGuid().ToString("N")[..6];
        var factory = Factory();
        await using var db = await factory.CreateDbContextAsync();
        var own = new AlarmShelve { RuleId = ruleA, Reason = reason, User = "opA", StartTs = 1, UntilTs = 2 };
        var foreign = Enumerable.Range(0, 1000).Select(i => new AlarmShelve { RuleId = ruleB, Reason = "外区" + i, User = "admin", StartTs = 10 + i, UntilTs = 20 + i }).ToList();
        db.AlarmShelves.Add(own);
        db.AlarmShelves.AddRange(foreign);
        await db.SaveChangesAsync();
        try
        {
            var op = await _site.ClientAsync("opA");
            var listed = await op.GetFromJsonAsync<JsonElement[]>("/api/alarm-shelves");
            Assert.Contains(listed!, x => x.GetProperty("reason").GetString() == reason);
            Assert.DoesNotContain(listed!, x => x.GetProperty("ruleId").GetInt32() == ruleB);
        }
        finally
        {
            db.AlarmShelves.Remove(own);
            db.AlarmShelves.RemoveRange(foreign);
            await db.SaveChangesAsync();
        }
    }

    private sealed class Receiver : IAsyncDisposable
    {
        private WebApplication? _app;
        public ConcurrentQueue<(string Path, string? Token, string Body)> Hits { get; } = new();
        public string Url { get; private set; } = "";

        public static async Task<Receiver> StartAsync()
        {
            var receiver = new Receiver();
            var builder = WebApplication.CreateBuilder(); builder.Configuration.Sources.Clear(); builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(x => x.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            app.MapPost("/{name}", async (string name, HttpRequest request) =>
            {
                using var reader = new StreamReader(request.Body);
                receiver.Hits.Enqueue(("/" + name, request.Headers["X-Token"].FirstOrDefault(), await reader.ReadToEndAsync()));
                return Results.Ok();
            });
            await app.StartAsync();
            receiver._app = app;
            receiver.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/";
            return receiver;
        }

        public async ValueTask DisposeAsync() { if (_app is not null) await _app.DisposeAsync(); }
    }
}
