using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class AlarmIncidentApiTests(ControlTests.ControlSite site) : IClassFixture<ControlTests.ControlSite>
{
    [Fact]
    public async Task WindowsSplitOnlyWhenGapExceedsConfiguredWindow()
    {
        using var admin = await site.ClientAsync("admin");
        var now = ScadaTime.NowMs();
        var t0 = now - 30 * 60_000;
        var deviceId = 900_000 + Random.Shared.Next(1, 100_000);
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            db.AlarmEvents.Add(new AlarmEvent { DeviceId = deviceId, Level = AlarmLevel.Warning, Message = "边界首发", StartTs = t0 });
            db.AlarmEvents.Add(new AlarmEvent { DeviceId = deviceId, Level = AlarmLevel.Warning, Message = "边界恰好十分钟", StartTs = t0 + 10 * 60_000 });
            db.AlarmEvents.Add(new AlarmEvent { DeviceId = deviceId, Level = AlarmLevel.Warning, Message = "边界超过十分钟", StartTs = t0 + 20 * 60_000 + 1 });
            await db.SaveChangesAsync();
        }
        var report = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/incidents?from={t0 - 1000}&to={now}&windowMinutes=10");
        var groups = report.GetProperty("groups").EnumerateArray()
            .Where(group => group.GetProperty("deviceId").ValueKind == JsonValueKind.Number
                && group.GetProperty("deviceId").GetInt32() == deviceId).ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups.Single(group => group.GetProperty("startTs").GetInt64() == t0).GetProperty("events").GetArrayLength());
        Assert.Equal(1, groups.Single(group => group.GetProperty("startTs").GetInt64() > t0).GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task GroupsSameDeviceWithinWindowAndHintsCommunicationRootCauseWithoutChangingKpi()
    {
        using var admin = await site.ClientAsync("admin");
        using var operatorA = await site.ClientAsync("opA");
        var now = ScadaTime.NowMs();
        var t0 = now - 30 * 60_000;
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
        {
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = site.DeviceA, Level = AlarmLevel.Warning, Category = AlarmCategory.Diagnostic,
                Message = "PLC 通讯中断", StartTs = t0
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = site.DeviceA, TagId = site.TagA, Level = AlarmLevel.Critical, Message = "点位1超时", StartTs = t0 + 1000
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = site.DeviceA, TagId = site.TagA, Level = AlarmLevel.Warning, Message = "点位2超时", StartTs = t0 + 2000
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = site.DeviceA, TagId = site.TagA, Level = AlarmLevel.Warning, Message = "隔窗报警", StartTs = t0 + 20 * 60_000
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                DeviceId = site.DeviceB, TagId = site.TagB, Level = AlarmLevel.Warning, Message = "B区报警", StartTs = t0 + 1000
            });
            await db.SaveChangesAsync();
        }

        var before = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/summary");
        var report = await admin.GetFromJsonAsync<JsonElement>($"/api/alarms/incidents?from={t0 - 1000}&to={now}&windowMinutes=10");
        var groups = report.GetProperty("groups").EnumerateArray().ToList();
        var deviceA = groups.Where(group => group.GetProperty("deviceId").ValueKind == JsonValueKind.Number
            && group.GetProperty("deviceId").GetInt32() == site.DeviceA).ToList();
        Assert.Equal(2, deviceA.Count);
        var first = deviceA.Single(group => group.GetProperty("startTs").GetInt64() == t0);
        Assert.Equal("communication", first.GetProperty("rootCause").GetProperty("code").GetString());
        Assert.Contains(first.GetProperty("rootCause").GetProperty("evidenceEventIds").EnumerateArray(),
            id => id.GetInt64() == first.GetProperty("events")[0].GetProperty("id").GetInt64());
        var events = first.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(3, events.Count);
        Assert.Equal("PLC 通讯中断", events[0].GetProperty("message").GetString());
        Assert.Equal("Unack", events[0].GetProperty("state").GetString());
        Assert.Equal("点位1超时", events[1].GetProperty("message").GetString());
        var isolated = deviceA.Single(group => group.GetProperty("startTs").GetInt64() != t0);
        Assert.Contains(isolated.GetProperty("events").EnumerateArray(), item => item.GetProperty("message").GetString() == "隔窗报警");
        Assert.DoesNotContain(isolated.GetProperty("events").EnumerateArray(), item => item.GetProperty("message").GetString() == "PLC 通讯中断");
        Assert.Equal(JsonValueKind.Null, isolated.GetProperty("rootCause").ValueKind);

        var after = await admin.GetFromJsonAsync<JsonElement>("/api/alarms/summary");
        foreach (var name in new[] { "unack", "ackableUnack", "acked", "rtnUnack", "shelved", "suppressed", "chattering" })
            Assert.Equal(before.GetProperty(name).ToString(), after.GetProperty(name).ToString());

        var limited = await operatorA.GetFromJsonAsync<JsonElement>($"/api/alarms/incidents?from={t0 - 1000}&to={now}&windowMinutes=10");
        Assert.DoesNotContain(limited.GetProperty("groups").EnumerateArray(), group =>
            group.GetProperty("deviceId").ValueKind == JsonValueKind.Number && group.GetProperty("deviceId").GetInt32() == site.DeviceB);
    }
}