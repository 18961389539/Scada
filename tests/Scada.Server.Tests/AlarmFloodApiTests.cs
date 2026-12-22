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

public sealed class AlarmFloodApiTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    private static readonly string[] ChainMessages = ["气源压力不足", "气缸动作超时", "夹具夹紧失败", "工站运行中断", "整线停止"];

    private async Task<List<int>> CreateChainDevicesAsync(HttpClient admin, string prefix)
    {
        var ids = new List<int>();
        foreach (var name in new[] { "气源", "气缸", "夹具", "工站", "整线" })
        {
            var response = await admin.PostAsJsonAsync("/api/devices",
                AuthorizationTests.Site.DeviceRequest($"{prefix}-{name}", site.AreaA));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await response.Content.ReadFromJsonAsync<JsonElement>();
            ids.Add(created.GetProperty("id").GetInt32());
        }
        return ids;
    }

    private async Task CreateChainDependenciesAsync(HttpClient admin, List<int> deviceIds)
    {
        for (var i = 0; i < deviceIds.Count - 1; i++)
        {
            var response = await admin.PostAsJsonAsync("/api/alarms/flood-dependencies", new
            {
                upstreamDeviceId = deviceIds[i], downstreamDeviceId = deviceIds[i + 1], relation = i == 0 ? "供气" : "工艺", note = "预设因果链", enabled = true
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    private async Task<List<AlarmEvent>> SeedChainEventsAsync(List<int> deviceIds)
    {
        var now = ScadaTime.NowMs();
        var t0 = now - 30 * 60_000;
        await using var db = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
        var events = new List<AlarmEvent>();
        for (var i = 0; i < deviceIds.Count; i++)
        {
            events.Add(new AlarmEvent
            {
                DeviceId = deviceIds[i],
                Level = i == 4 ? AlarmLevel.Critical : AlarmLevel.Warning,
                Category = AlarmCategory.Equipment,
                Message = ChainMessages[i],
                StartTs = t0 + i * 1000,
                EndTs = i < 2 ? t0 + i * 1000 + 500 : null,
                FirstOut = i == 0,
                Suppressed = i == 3,
                AckTs = null
            });
        }
        db.AlarmEvents.AddRange(events);
        await db.SaveChangesAsync();
        return events;
    }

    [Fact]
    public async Task AnalysisEndpointLocatesRootCauseFiltersByDeviceTimeAndGroupAndKeepsAllRawAlarms()
    {
        using var admin = await site.ClientAsync("admin");
        using var opA = await site.ClientAsync("opA");
        var prefix = "FC" + Guid.NewGuid().ToString("N")[..6];
        var deviceIds = await CreateChainDevicesAsync(admin, prefix);
        await CreateChainDependenciesAsync(admin, deviceIds);
        var events = await SeedChainEventsAsync(deviceIds);
        var t0 = events[0].StartTs;
        var now = ScadaTime.NowMs();

        // 依赖配置支持更新/删除与环/重复校验。
        var deps = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/flood-dependencies");
        var chainDep = deps.EnumerateArray().Single(x => x.GetProperty("upstreamDeviceId").GetInt32() == deviceIds[0]
            && x.GetProperty("downstreamDeviceId").GetInt32() == deviceIds[1]);
        var depId = chainDep.GetProperty("id").GetInt32();
        var updated = await admin.PutAsJsonAsync($"/api/alarms/flood-dependencies/{depId}",
            new { upstreamDeviceId = deviceIds[0], downstreamDeviceId = deviceIds[1], relation = "气源供给", note = "更新", enabled = true });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var cycle = await admin.PostAsJsonAsync("/api/alarms/flood-dependencies",
            new { upstreamDeviceId = deviceIds[4], downstreamDeviceId = deviceIds[0], relation = "反馈", note = "", enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, cycle.StatusCode);
        var duplicate = await admin.PostAsJsonAsync("/api/alarms/flood-dependencies",
            new { upstreamDeviceId = deviceIds[0], downstreamDeviceId = deviceIds[1], relation = "重复", note = "", enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var url = $"/api/alarms/flood-analysis?from={t0 - 1000}&to={now}&windowMinutes=10";
        var report = await admin.GetFromJsonAsync<JsonElement>(url);
        var group = report.GetProperty("groups").EnumerateArray().Single(g =>
            g.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("message").GetString() == "气源压力不足")
            && g.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("message").GetString() == "整线停止"));
        Assert.Equal(5, group.GetProperty("eventCount").GetInt32());
        Assert.Equal(events[0].Id, group.GetProperty("firstEventId").GetInt32());
        Assert.Equal(events[0].Id, group.GetProperty("primaryRootCauseEventId").GetInt32());
        Assert.Equal("气源压力不足", group.GetProperty("primaryRootCauseMessage").GetString());
        Assert.Equal("upstream_earliest", group.GetProperty("rootCauseBasis").GetString());
        Assert.Equal(1, group.GetProperty("rootCauseCandidateCount").GetInt32());
        Assert.Equal(4, group.GetProperty("derivedCount").GetInt32());
        Assert.Equal(new[] { events[0].Id, events[1].Id, events[2].Id, events[3].Id, events[4].Id },
            group.GetProperty("chainEventIds").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        var groupEvents = group.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(5, groupEvents.Count);
        Assert.Equal(1, group.GetProperty("criticalCount").GetInt32());
        Assert.Equal(1, group.GetProperty("suppressedCount").GetInt32());
        // 被抑制的低等级报警与关键报警都保留在原始记录里，没有自动确认。
        Assert.Contains(groupEvents, e => e.GetProperty("message").GetString() == "工站运行中断" && e.GetProperty("suppressed").GetBoolean());
        Assert.Contains(groupEvents, e => e.GetProperty("message").GetString() == "整线停止" && e.GetProperty("level").GetString() == "Critical");
        Assert.All(groupEvents, e => Assert.False(e.GetProperty("acknowledged").GetBoolean()));
        Assert.Equal("rootCandidate", groupEvents.Single(e => e.GetProperty("id").GetInt32() == events[0].Id).GetProperty("role").GetString());
        Assert.All(groupEvents.Skip(1), e => Assert.Equal("derived", e.GetProperty("role").GetString()));

        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            var stored = await db.AlarmEvents.AsNoTracking().Where(x => x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value)).OrderBy(x => x.Id).ToListAsync();
            Assert.Equal(5, stored.Count);
            Assert.All(stored, a => Assert.Null(a.AckTs));
        }

        // 按设备查看：保留关联上下文（其他设备事件仍在组内），返回包含该设备的组。
        var byDevice = await admin.GetFromJsonAsync<JsonElement>(url + $"&deviceId={deviceIds[1]}");
        Assert.Equal(5, byDevice.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("groupId").GetString() == group.GetProperty("groupId").GetString())
            .GetProperty("events").GetArrayLength());

        // 按关联组查看。
        var byGroup = await admin.GetFromJsonAsync<JsonElement>(url + $"&groupId={group.GetProperty("groupId").GetString()}");
        Assert.Single(byGroup.GetProperty("groups").EnumerateArray());
        Assert.Equal(group.GetProperty("groupId").GetString(), byGroup.GetProperty("groups")[0].GetProperty("groupId").GetString());

        // 按时间查看：截断掉前两条后，首发/根因随之变为夹具夹紧失败，证明分析按时间窗筛选而非写死。
        var later = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/flood-analysis?from={events[2].StartTs - 1}&to={now}&windowMinutes=10");
        var laterGroup = later.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("groupId").GetString() == $"g-{events[2].Id}");
        Assert.Equal("夹具夹紧失败", laterGroup.GetProperty("primaryRootCauseMessage").GetString());
        Assert.Equal(3, laterGroup.GetProperty("eventCount").GetInt32());

        // 区域可见性：opA 看不到外区（AreaB）报警。
        var otherEvent = new AlarmEvent { DeviceId = site.DeviceB, Level = AlarmLevel.Warning, Message = "外区洪水分析报警", StartTs = t0 + 500 };
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            db.AlarmEvents.Add(otherEvent);
            await db.SaveChangesAsync();
        }
        var adminReport = await admin.GetFromJsonAsync<JsonElement>(url);
        var opReport = await opA.GetFromJsonAsync<JsonElement>(url);
        Assert.Contains(adminReport.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("events").EnumerateArray()),
            e => e.GetProperty("message").GetString() == "外区洪水分析报警");
        Assert.DoesNotContain(opReport.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("events").EnumerateArray()),
            e => e.GetProperty("message").GetString() == "外区洪水分析报警");
        Assert.Contains(opReport.GetProperty("groups").EnumerateArray(), g =>
            g.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("message").GetString() == "气源压力不足"));

        // 删除依赖。
        var delete = await admin.DeleteAsync($"/api/alarms/flood-dependencies/{depId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var afterDelete = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/flood-dependencies");
        Assert.DoesNotContain(afterDelete.EnumerateArray(), x => x.GetProperty("id").GetInt32() == depId);
    }

    [Fact]
    public async Task MaintenanceKnowledgeCrudAttachesAdviceAndRespectsPermissions()
    {
        using var admin = await site.ClientAsync("admin");
        using var opA = await site.ClientAsync("opA");
        using var cfgA = await site.ClientAsync("cfgA");
        var prefix = "FK" + Guid.NewGuid().ToString("N")[..6];
        var deviceIds = await CreateChainDevicesAsync(admin, prefix);
        await CreateChainDependenciesAsync(admin, deviceIds);
        var events = await SeedChainEventsAsync(deviceIds);
        var t0 = events[0].StartTs;
        var now = ScadaTime.NowMs();

        // 校验：至少关联设备/规则/关键词之一，且原因与建议至少一项。
        var invalid = await admin.PostAsJsonAsync("/api/alarms/maintenance-knowledge", new { title = "无效知识", cause = "", action = "" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        // 普通查看用户无权维护维修知识。
        var denied = await opA.PostAsJsonAsync("/api/alarms/maintenance-knowledge",
            new { title = "越权知识", deviceId = deviceIds[0], keywords = "气源", cause = "x", action = "y", enabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var createdResponse = await admin.PostAsJsonAsync("/api/alarms/maintenance-knowledge", new
        {
            title = "气源压力异常处理", deviceId = deviceIds[0], ruleId = (int?)null, keywords = "压力，气压",
            cause = "气源压力低于设备要求", action = "先检查气源总阀与过滤器，再复测压力", reference = "维修手册 A-12", enabled = true
        });
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<JsonElement>();
        var knowledgeId = created.GetProperty("id").GetInt32();
        Assert.Equal("气源压力异常处理", created.GetProperty("title").GetString());
        Assert.False(string.IsNullOrEmpty(created.GetProperty("deviceName").GetString()));

        // cfgA 有本区域（AreaA）配置权限，可修改；对其它区域（AreaB）设备则应拒绝。
        var updated = await cfgA.PutAsJsonAsync($"/api/alarms/maintenance-knowledge/{knowledgeId}", new
        {
            title = "气源压力异常处理（更新）", deviceId = deviceIds[0], ruleId = (int?)null, keywords = "压力，气压",
            cause = "气源压力低", action = "检查气源总阀、过滤器和气管接头", reference = "维修手册 A-12", enabled = true
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var crossArea = await cfgA.PostAsJsonAsync("/api/alarms/maintenance-knowledge", new
        {
            title = "跨区知识", deviceId = site.DeviceB, keywords = "x", cause = "x", action = "y", enabled = true
        });
        Assert.Equal(HttpStatusCode.Forbidden, crossArea.StatusCode);

        // 分析结果的首发原因附上维修知识建议。
        var report = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/flood-analysis?from={t0 - 1000}&to={now}&deviceId={deviceIds[0]}");
        var group = report.GetProperty("groups").EnumerateArray().Single(g =>
            g.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("message").GetString() == "气源压力不足"));
        var rootEvent = group.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("primaryRootCause").GetBoolean());
        var advice = rootEvent.GetProperty("advice").EnumerateArray().ToList();
        Assert.Contains(advice, a => a.GetProperty("source").GetString() == "knowledge"
            && a.GetProperty("title").GetString() == "气源压力异常处理（更新）"
            && a.GetProperty("action").GetString()!.Contains("检查气源总阀")
            && a.GetProperty("reference").GetString() == "维修手册 A-12");

        // 列表可读且按设备区域过滤（opA 能看到 AreaA 设备的知识）。
        var listed = await opA.GetFromJsonAsync<JsonElement>("/api/alarms/maintenance-knowledge");
        Assert.Contains(listed.EnumerateArray(), x => x.GetProperty("id").GetInt32() == knowledgeId);
        var adminList = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/maintenance-knowledge");
        var listedItem = adminList.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == knowledgeId);
        Assert.True(listedItem.GetProperty("enabled").GetBoolean());
        Assert.Equal("气源压力异常处理（更新）", listedItem.GetProperty("title").GetString());

        var delete = await admin.DeleteAsync($"/api/alarms/maintenance-knowledge/{knowledgeId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var afterDelete = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/maintenance-knowledge");
        Assert.DoesNotContain(afterDelete.EnumerateArray(), x => x.GetProperty("id").GetInt32() == knowledgeId);
    }
}