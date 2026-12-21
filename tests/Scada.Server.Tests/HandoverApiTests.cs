using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class HandoverApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public HandoverApiTests(AuthorizationTests.Site site) => _site = site;

    [Fact]
    public async Task DraftCanBeIncompleteButSubmitFreezesVersionAndAcceptRequiresThatVersion()
    {
        var admin = await _site.ClientAsync("admin");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var draft = await (await admin.PostAsJsonAsync("/api/handover/drafts", new
        {
            shiftName = "白班",
            areaName = "一线",
            handoverBy = "张三",
            draftJson = JsonSerializer.Serialize(new { schema = 1, complete = false, missing = new[] { "quality" }, items = Array.Empty<object>() })
        })).Content.ReadFromJsonAsync<JsonElement>();
        var id = draft.GetProperty("id").GetInt32();
        var version = draft.GetProperty("version").GetInt64();
        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal(1, version);

        var incomplete = await admin.PostAsJsonAsync($"/api/handover/{id}/submit", new
        {
            version,
            shiftName = "白班",
            areaName = "一线",
            handoverBy = "张三",
            cutoffTs = now,
            snapshotJson = JsonSerializer.Serialize(new { schema = 1, complete = false, missing = new[] { "quality" }, items = Array.Empty<object>() })
        });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        var completeSnapshot = JsonSerializer.Serialize(new
        {
            schema = 1,
            complete = true,
            missing = Array.Empty<string>(),
            items = new[] { new { key = "alarm-long-1", section = "longRunning", label = "持续报警", link = "/alarms?focus=1" } }
        });
        var submittedResponse = await admin.PostAsJsonAsync($"/api/handover/{id}/submit", new
        {
            version,
            shiftName = "白班",
            areaName = "一线",
            handoverBy = "张三",
            cutoffTs = now,
            snapshotJson = completeSnapshot
        });
        submittedResponse.EnsureSuccessStatusCode();
        var submitted = await submittedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var submittedVersion = submitted.GetProperty("version").GetInt64();
        Assert.Equal("Submitted", submitted.GetProperty("status").GetString());
        Assert.Equal(2, submittedVersion);
        Assert.Equal(now, submitted.GetProperty("cutoffTs").GetInt64());
        Assert.Equal("白班", submitted.GetProperty("shiftName").GetString());

        // 再次提交同一草稿必须被拒绝，冻结版本不能被覆盖
        var duplicateSubmit = await admin.PostAsJsonAsync($"/api/handover/{id}/submit", new
        {
            version = submittedVersion,
            shiftName = "白班",
            areaName = "一线",
            handoverBy = "张三",
            cutoffTs = now,
            snapshotJson = completeSnapshot
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicateSubmit.StatusCode);

        var staleAccept = await admin.PostAsJsonAsync($"/api/handover/{id}/accept", new { version = version });
        Assert.Equal(HttpStatusCode.Conflict, staleAccept.StatusCode);

        var acceptResponse = await admin.PostAsJsonAsync($"/api/handover/{id}/accept", new { version = submittedVersion, note = "已接手" });
        acceptResponse.EnsureSuccessStatusCode();
        var accepted = await acceptResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
        Assert.Equal(submittedVersion, accepted.GetProperty("acceptedVersion").GetInt64());
        Assert.Equal(completeSnapshot, accepted.GetProperty("snapshotJson").GetString());

        var duplicateAccept = await admin.PostAsJsonAsync($"/api/handover/{id}/accept", new { version = submittedVersion });
        Assert.Equal(HttpStatusCode.Conflict, duplicateAccept.StatusCode);
    }

    [Fact]
    public async Task FollowUpsPersistAcrossShiftsAndOnlyCloseExplicitly()
    {
        var admin = await _site.ClientAsync("admin");
        var bad = await admin.PostAsJsonAsync("/api/handover/follow-ups", new
        {
            sourceType = "workOrder",
            sourceId = "42",
            title = "逾期工单",
            linkPath = "/assets?tab=workOrders",
            owner = "",
            nextCheck = "核对备件"
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var createdResponse = await admin.PostAsJsonAsync("/api/handover/follow-ups", new
        {
            sourceType = "workOrder",
            sourceId = "42",
            title = "逾期工单 WO-42",
            linkPath = "/assets?tab=workOrders",
            owner = "李四",
            nextCheck = "核对备件到货",
            reviewDueTs = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeMilliseconds()
        });
        createdResponse.EnsureSuccessStatusCode();
        var created = await createdResponse.Content.ReadFromJsonAsync<JsonElement>();
        var followUpId = created.GetProperty("id").GetInt32();

        var state = await (await admin.GetAsync("/api/handover/state")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(state.GetProperty("followUps").EnumerateArray(), row =>
            row.GetProperty("id").GetInt32() == followUpId &&
            row.GetProperty("sourceType").GetString() == "workOrder" &&
            row.GetProperty("status").GetString() == "Open");

        var closed = await admin.PostAsJsonAsync($"/api/handover/follow-ups/{followUpId}/close", new { note = "备件已到" });
        closed.EnsureSuccessStatusCode();
        var closedView = await closed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Closed", closedView.GetProperty("status").GetString());

        var stateAfter = await (await admin.GetAsync("/api/handover/state")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(stateAfter.GetProperty("followUps").EnumerateArray(), row => row.GetProperty("id").GetInt32() == followUpId);
    }

    [Fact]
    public async Task AutoChecklistCarriesThreeItemsThenAcceptanceSnapshotStaysAtThreeAfterClosingOne()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var configFactory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var commandId = Guid.NewGuid();
        int alarmA, alarmB, orderA;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            var alarm = new AlarmEvent { TagId = _site.TagA, DeviceId = _site.DeviceA, Level = AlarmLevel.Critical, Message = "handover-critical-A", StartTs = now - 10 * 60_000, AckUser = "alice", ResponseTimeSec = 600 };
            var alarmFar = new AlarmEvent { TagId = _site.TagB, DeviceId = _site.DeviceB, Level = AlarmLevel.Critical, Message = "handover-critical-B", StartTs = now - 9 * 60_000 };
            runtime.AlarmEvents.AddRange(alarm, alarmFar);
            runtime.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = commandId, DeviceId = _site.DeviceA, TagId = _site.TagA, Value = 1, UserName = "opA", State = "Unknown",
                CreatedTs = now - 2 * 60_000, ResultJson = "{\"message\":\"result unknown\"}"
            });
            await runtime.SaveChangesAsync();
            alarmA = alarm.Id; alarmB = alarmFar.Id;
        }
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            var order = new MaintenanceWorkOrder
            {
                Number = "WO-9001", Title = "pump repair", AreaId = _site.AreaA, Status = WorkOrderStatus.Open,
                Assignee = "bob", PlannedEndTs = now + 3_600_000, CreatedTs = now - 60_000, UpdatedTs = now - 60_000
            };
            config.MaintenanceWorkOrders.Add(order);
            await config.SaveChangesAsync();
            orderA = order.Id;
        }

        var admin = await _site.ClientAsync("admin");
        var cutoff = now + 60_000;
        var checklistResponse = await admin.GetAsync($"/api/handover/checklist?areaId={_site.AreaA}&fromTs={now - 3_600_000}&cutoffTs={cutoff}");
        checklistResponse.EnsureSuccessStatusCode();
        var checklist = await checklistResponse.Content.ReadFromJsonAsync<JsonElement>();
        var items = checklist.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.Equal(3, checklist.GetProperty("total").GetInt32());
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "unrecoveredAlarm");
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "unknownCommand");
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "openWorkOrder");
        Assert.All(items, x =>
        {
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("originalEvent").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("owner").GetString()));
            Assert.True(x.GetProperty("dueTs").GetInt64() > 0);
            Assert.StartsWith("/", x.GetProperty("linkPath").GetString());
        });

        // 区域权限：区域内用户不能查看其他区域的清单，区域过滤不会混入其他区域的高优先级报警。
        var opA = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/handover/checklist?areaId={_site.AreaB}")).StatusCode);
        var scoped = await (await opA.GetAsync($"/api/handover/checklist?areaId={_site.AreaA}&fromTs={now - 3_600_000}&cutoffTs={cutoff}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, scoped.GetProperty("items").GetArrayLength());
        var areaB = await (await admin.GetAsync($"/api/handover/checklist?areaId={_site.AreaB}&fromTs={now - 3_600_000}&cutoffTs={cutoff}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(areaB.GetProperty("items").EnumerateArray(), x => x.GetProperty("title").GetString() == "handover-critical-B");
        Assert.DoesNotContain(areaB.GetProperty("items").EnumerateArray(), x => x.GetProperty("title").GetString() == "handover-critical-A");

        var completeSnapshot = JsonSerializer.Serialize(new
        {
            schema = 1, complete = true, missing = Array.Empty<string>(),
            items = new[] { new { key = "check-1", section = "summary", label = "three items", link = "/handover" } }
        });
        var draft = await (await admin.PostAsJsonAsync("/api/handover/drafts", new
        {
            shiftName = "白班", areaId = _site.AreaA, areaName = "A车间", handoverBy = "张三", draftJson = completeSnapshot
        })).Content.ReadFromJsonAsync<JsonElement>();
        var id = draft.GetProperty("id").GetInt32();
        var version = draft.GetProperty("version").GetInt64();
        var submittedResponse = await admin.PostAsJsonAsync($"/api/handover/{id}/submit", new
        {
            version, shiftName = "白班", areaId = _site.AreaA, areaName = "A车间", handoverBy = "张三", cutoffTs = cutoff, snapshotJson = completeSnapshot
        });
        submittedResponse.EnsureSuccessStatusCode();
        var submitted = await submittedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var submittedVersion = submitted.GetProperty("version").GetInt64();
        var frozenChecklist = JsonDocument.Parse(submitted.GetProperty("checklistJson").GetString()!).RootElement;
        Assert.Equal(3, frozenChecklist.GetProperty("items").GetArrayLength());

        var stateAfterSubmit = await (await admin.GetAsync("/api/handover/state")).Content.ReadFromJsonAsync<JsonElement>();
        var linked = stateAfterSubmit.GetProperty("followUps").EnumerateArray()
            .Where(x => x.GetProperty("originHandoverId").GetInt64() == id).ToList();
        Assert.Equal(3, linked.Count);
        Assert.All(linked, x =>
        {
            Assert.Equal("Open", x.GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("owner").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("nextCheck").GetString()));
            Assert.True(x.GetProperty("reviewDueTs").GetInt64() > 0);
        });
        // 跟进事项引用原始事件（sourceType/sourceId），不复制任务。
        Assert.Contains(linked, x => x.GetProperty("sourceType").GetString() == "alarm" && x.GetProperty("sourceId").GetString() == alarmA.ToString());
        Assert.Contains(linked, x => x.GetProperty("sourceType").GetString() == "command" && x.GetProperty("sourceId").GetString() == $"local:{commandId}");
        Assert.Contains(linked, x => x.GetProperty("sourceType").GetString() == "workOrder" && x.GetProperty("sourceId").GetString() == orderA.ToString());

        var acceptResponse = await admin.PostAsJsonAsync($"/api/handover/{id}/accept", new { version = submittedVersion, note = "已接手" });
        acceptResponse.EnsureSuccessStatusCode();
        var accepted = await acceptResponse.Content.ReadFromJsonAsync<JsonElement>();
        var acceptedSnapshot = JsonDocument.Parse(accepted.GetProperty("acceptedSnapshotJson").GetString()!).RootElement;
        Assert.Equal(3, acceptedSnapshot.GetProperty("checklist").GetProperty("items").GetArrayLength());
        Assert.Equal(3, acceptedSnapshot.GetProperty("followUps").GetArrayLength());

        // 签收后关闭一条：下一班只看到两条未结，但旧交班单仍保留签收时的三条快照。
        var closingId = linked[0].GetProperty("id").GetInt32();
        (await admin.PostAsJsonAsync($"/api/handover/follow-ups/{closingId}/close", new { note = "已处理" })).EnsureSuccessStatusCode();
        var stateAfterClose = await (await admin.GetAsync("/api/handover/state")).Content.ReadFromJsonAsync<JsonElement>();
        var stillOpen = stateAfterClose.GetProperty("followUps").EnumerateArray()
            .Where(x => x.GetProperty("originHandoverId").GetInt64() == id).ToList();
        Assert.Equal(2, stillOpen.Count);
        Assert.DoesNotContain(stillOpen, x => x.GetProperty("id").GetInt32() == closingId);

        var lookedBack = await (await admin.GetAsync($"/api/handover/records/{id}")).Content.ReadFromJsonAsync<JsonElement>();
        var oldSnapshot = JsonDocument.Parse(lookedBack.GetProperty("acceptedSnapshotJson").GetString()!).RootElement;
        Assert.Equal(3, oldSnapshot.GetProperty("checklist").GetProperty("items").GetArrayLength());
        Assert.Equal(3, oldSnapshot.GetProperty("followUps").GetArrayLength());
        Assert.All(oldSnapshot.GetProperty("followUps").EnumerateArray(), x => Assert.Equal("Open", x.GetProperty("status").GetString()));
        Assert.Equal(3, JsonDocument.Parse(lookedBack.GetProperty("checklistJson").GetString()!).RootElement.GetProperty("items").GetArrayLength());
        var records = await (await admin.GetAsync("/api/handover/records?take=100")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(records.EnumerateArray(), x => x.GetProperty("id").GetInt32() == id && x.GetProperty("acceptedSnapshotJson").GetString()!.Length > 0);

        // 清理现场，避免影响同夹具内其他交接用例。
        foreach (var row in stillOpen) await admin.PostAsJsonAsync($"/api/handover/follow-ups/{row.GetProperty("id").GetInt32()}/close", new { note = "清理" });
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            await runtime.AlarmEvents.Where(x => x.Id == alarmA || x.Id == alarmB).ExecuteUpdateAsync(u => u.SetProperty(x => x.EndTs, now));
            await runtime.LocalControlCommands.Where(x => x.Id == commandId).ExecuteUpdateAsync(u => u.SetProperty(x => x.State, "Completed"));
        }
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            await config.MaintenanceWorkOrders.Where(x => x.Id == orderA).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkOrderStatus.Completed));
        }
    }

    [Fact]
    public async Task ChecklistAggregatesRepeatedShelvedOfflineAndOtherSourcesWithOwnerAndDue()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var configFactory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        int shelfId, offlineDeviceId, workOrderId, ruleId;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            for (var i = 0; i < 3; i++)
                runtime.AlarmEvents.Add(new AlarmEvent
                {
                    TagId = _site.TagB, DeviceId = _site.DeviceB, Level = AlarmLevel.Warning, Message = "repeat-B",
                    StartTs = now - (4 - i) * 60_000, EndTs = now - (3 - i) * 60_000
                });
            await runtime.SaveChangesAsync();
        }
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            var rule = new AlarmRule { Key = "handover-shelf-" + Guid.NewGuid().ToString("N")[..6], TagId = _site.TagB, Message = "shelf-B", Level = AlarmLevel.Warning };
            config.AlarmRules.Add(rule);
            await config.SaveChangesAsync();
            ruleId = rule.Id;
            var shelf = new AlarmShelve { RuleId = ruleId, Reason = "maintenance", User = "carol", StartTs = now - 5 * 60_000, UntilTs = now + 3_600_000 };
            config.AlarmShelves.Add(shelf);
            var offlineDevice = new Device { Name = "offline-B", AreaId = _site.AreaB, Enabled = true, Protocol = ProtocolType.ModbusTcp };
            config.Devices.Add(offlineDevice);
            var order = new MaintenanceWorkOrder
            {
                Number = "WO-9002", Title = "valve check", AreaId = _site.AreaB, Status = WorkOrderStatus.InProgress,
                Assignee = "bob", PlannedEndTs = now + 1_800_000, CreatedTs = now - 120_000, UpdatedTs = now - 120_000
            };
            config.MaintenanceWorkOrders.Add(order);
            await config.SaveChangesAsync();
            shelfId = shelf.Id; offlineDeviceId = offlineDevice.Id; workOrderId = order.Id;
        }
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            runtime.GatewayDeviceHealth.Add(new GatewayDeviceHealth
            {
                DeviceId = offlineDeviceId, GatewayId = 1, Online = false, Error = "timeout",
                OfflineSinceTs = now - 30_000, LastPollTs = now - 60_000
            });
            runtime.LocalControlCommands.Add(new LocalControlCommand
            {
                Id = Guid.NewGuid(), DeviceId = _site.DeviceB, TagId = _site.TagB, Value = 1, UserName = "opB",
                State = "Unknown", CreatedTs = now - 60_000, ResultJson = "{\"message\":\"unknown-B\"}"
            });
            await runtime.SaveChangesAsync();
        }

        var admin = await _site.ClientAsync("admin");
        var cutoff = now + 60_000;
        var checklist = await (await admin.GetAsync($"/api/handover/checklist?areaId={_site.AreaB}&fromTs={now - 3_600_000}&cutoffTs={cutoff}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var items = checklist.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "repeatedAlarm" && x.GetProperty("title").GetString()!.Contains("repeat-B"));
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "shelvedAlarm" && x.GetProperty("sourceId").GetString() == shelfId.ToString() && x.GetProperty("owner").GetString() == "carol" && x.GetProperty("dueTs").GetInt64() == now + 3_600_000);
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "offlineDevice" && x.GetProperty("sourceId").GetString() == offlineDeviceId.ToString() && x.GetProperty("title").GetString() == "offline-B");
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "unknownCommand");
        Assert.Contains(items, x => x.GetProperty("category").GetString() == "openWorkOrder" && x.GetProperty("sourceId").GetString() == workOrderId.ToString() && x.GetProperty("owner").GetString() == "bob");
        Assert.All(items, x =>
        {
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("originalEvent").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("owner").GetString()));
            Assert.True(x.GetProperty("dueTs").GetInt64() > 0);
        });
        // 每类来源单独给出总数/返回数/是否截断/错误，便于界面区分“没有事项”和“读取失败”。
        var sources = checklist.GetProperty("sources").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x);
        Assert.Equal(6, sources.Count);
        Assert.Equal(1, sources["repeatedAlarm"].GetProperty("total").GetInt32());
        Assert.False(sources["repeatedAlarm"].GetProperty("truncated").GetBoolean());
        Assert.All(sources.Values, x => Assert.Equal(JsonValueKind.Null, x.GetProperty("error").ValueKind));

        // 清理：结束源数据，避免影响同夹具内其他用例。
        await using (var config = await configFactory.CreateDbContextAsync())
        {
            await config.AlarmShelves.Where(x => x.Id == shelfId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClearedTs, now));
            await config.AlarmRules.Where(x => x.Id == ruleId).ExecuteDeleteAsync();
            await config.Devices.Where(x => x.Id == offlineDeviceId).ExecuteDeleteAsync();
            await config.MaintenanceWorkOrders.Where(x => x.Id == workOrderId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkOrderStatus.Completed));
        }
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            await runtime.GatewayDeviceHealth.Where(x => x.DeviceId == offlineDeviceId).ExecuteDeleteAsync();
            await runtime.LocalControlCommands.Where(x => x.UserName == "opB" && x.State == "Unknown").ExecuteUpdateAsync(u => u.SetProperty(x => x.State, "Completed"));
        }
    }

    [Fact]
    public async Task AlarmPageSimulatedFilterKeepsHandoverCountsAndLinksAligned()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using (var runtime = await _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            runtime.AlarmEvents.AddRange(
                new AlarmEvent { TagId = _site.TagA, Level = AlarmLevel.Warning, Value = 1, StartTs = now - 1000, Message = "real-handover-warning", Simulated = false },
                new AlarmEvent { TagId = _site.TagA, Level = AlarmLevel.Warning, Value = 1, StartTs = now - 900, Message = "sim-handover-warning", Simulated = true });
            await runtime.SaveChangesAsync();
        }
        var admin = await _site.ClientAsync("admin");
        var real = await (await admin.GetAsync($"/api/alarms/page?live=true&state=unack&level=Warning&simulated=false&limit=1")).Content.ReadFromJsonAsync<JsonElement>();
        var realMessages = real.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("message").GetString()).ToList();
        Assert.Contains("real-handover-warning", realMessages);
        Assert.DoesNotContain("sim-handover-warning", realMessages);
        Assert.True(real.GetProperty("total").GetInt32() >= 1);

        var simulated = await (await admin.GetAsync($"/api/alarms/page?live=true&state=unack&level=Warning&simulated=true&limit=50")).Content.ReadFromJsonAsync<JsonElement>();
        var simulatedMessages = simulated.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("message").GetString()).ToList();
        Assert.Contains("sim-handover-warning", simulatedMessages);
        Assert.DoesNotContain("real-handover-warning", simulatedMessages);
    }
}
