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
