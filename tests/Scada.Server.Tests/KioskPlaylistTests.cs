using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Tests;

public sealed class KioskPlaylistTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private IDbContextFactory<ConfigDbContext> Factory() => site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> SeedPublishedScreenAsync(string name, int? tagId = null)
    {
        await using var db = await Factory().CreateDbContextAsync();
        var documentModel = new ScreenDocument();
        if (tagId is int boundTag)
            documentModel.Nodes.Add(new ScreenNode { Id = "n1", Type = "value", TagId = boundTag });
        var document = JsonSerializer.Serialize(documentModel, Json);
        var screen = new ProcessScreen
        {
            Name = name, PublishedName = name, DraftJson = document, PublishedJson = document,
            Revision = 1, PublishedRevision = 1, DraftDirty = false, UpdatedBy = "seed"
        };
        db.ProcessScreens.Add(screen);
        await db.SaveChangesAsync();
        db.ProcessScreenVersions.Add(new ProcessScreenVersion
        {
            ScreenId = screen.Id, Revision = 1, Name = name, DocumentJson = document,
            PublishedTs = 1000, PublishedBy = "seed", Kind = "publish"
        });
        await db.SaveChangesAsync();
        return screen.Id;
    }

    [Fact]
    public async Task TerminalAckTracksThePlayedRevisionWithoutChangingTheSavedRevision()
    {
        var admin = await site.ClientAsync("admin");
        var suffix = U();
        var screen = await SeedPublishedScreenAsync("回执画面" + suffix);
        var created = await Ok(await admin.PostAsJsonAsync("/api/kiosk-playlists", new
        {
            name = "回执列表" + suffix,
            screenIds = new[] { screen },
            intervalSeconds = 20
        }));
        var id = created.GetProperty("id").GetInt32();
        var revision = created.GetProperty("revision").GetInt64();
        // 人工确认必须持有当前账号在该终端上的有效值守资格。
        using (var ineligible = await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision }))
            Assert.Equal(HttpStatusCode.Conflict, ineligible.StatusCode);
        var duty = await Ok(await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/duty", new { terminalId = "wall-ack-" + suffix, screenId = screen, screenRevision = 1 }));
        var dutyId = duty.GetProperty("dutyId").GetString()!;

        var ack = await Ok(await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/ack", new { revision, dutyId, requestId = "ack-1-" + suffix }));
        Assert.Equal(revision, ack.GetProperty("ackRevision").GetInt64());
        Assert.True(ack.GetProperty("ackTs").GetInt64() > 0);
        Assert.False(string.IsNullOrWhiteSpace(ack.GetProperty("ackBy").GetString()));
        Assert.False(ack.GetProperty("alreadyConfirmed").GetBoolean());
        Assert.True(ack.GetProperty("confirmationId").GetInt64() > 0);

        var loaded = await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}"));
        Assert.Equal(revision, loaded.GetProperty("revision").GetInt64());
        Assert.Equal(revision, loaded.GetProperty("ackRevision").GetInt64());

        var saved = await Ok(await admin.PutAsJsonAsync($"/api/kiosk-playlists/{id}", new
        {
            name = "回执列表" + suffix,
            screenIds = new[] { screen },
            intervalSeconds = 30,
            revision
        }));
        var newer = saved.GetProperty("revision").GetInt64();
        Assert.True(newer > revision);
        var afterSave = await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}"));
        Assert.Equal(revision, afterSave.GetProperty("ackRevision").GetInt64());
        Assert.True(afterSave.GetProperty("revision").GetInt64() > afterSave.GetProperty("ackRevision").GetInt64());

        var reached = await Ok(await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/ack", new { revision = newer, dutyId, requestId = "ack-2-" + suffix }));
        Assert.Equal(newer, reached.GetProperty("ackRevision").GetInt64());
        using var invalid = await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/ack", new { revision = 0, dutyId });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task CarouselDutyDwellAndConfirmAreSeparateAndSurviveReconnectAccountSwitchAndRestart()
    {
        var admin = await site.ClientAsync("admin");
        var opA = await site.ClientAsync("opA");
        var opB = await site.ClientAsync("watchA");
        var suffix = U();
        var tag = site.TagA;
        var screen1 = await SeedPublishedScreenAsync("轮播画面A" + suffix, tag);
        var screen2 = await SeedPublishedScreenAsync("轮播画面B" + suffix);
        var terminal = "wall-1-" + suffix;

        // 报警暂停按配置选择级别；非法级别被拒绝。
        using (var badLevel = await admin.PostAsJsonAsync("/api/kiosk-playlists", new { name = "坏级别" + suffix, screenIds = new[] { screen1 }, pauseOnAlarm = true, pauseAlarmLevels = new[] { "Info" } }))
            Assert.Equal(HttpStatusCode.BadRequest, badLevel.StatusCode);
        var created = await Ok(await admin.PostAsJsonAsync("/api/kiosk-playlists", new
        {
            name = "值守轮播" + suffix,
            screenIds = new[] { screen1, screen2 },
            intervalSeconds = 15,
            pauseOnAlarm = true,
            pauseAlarmLevels = new[] { "Critical" }
        }));
        var id = created.GetProperty("id").GetInt32();
        var revision1 = created.GetProperty("revision").GetInt64();
        Assert.True(created.GetProperty("pauseOnAlarm").GetBoolean());
        Assert.Equal(new[] { "Critical" }, created.GetProperty("pauseAlarmLevels").EnumerateArray().Select(x => x.GetString()).ToArray());
        var createdScreens = created.GetProperty("screens").EnumerateArray().ToList();
        Assert.Equal(2, createdScreens.Count);
        Assert.Equal(1, createdScreens[0].GetProperty("publishedRevision").GetInt32());
        Assert.Contains(tag, createdScreens[0].GetProperty("tagIds").EnumerateArray().Select(x => x.GetInt32()));

        // A 登记值守并上报心跳：站点、画面版本、最后有效数据时间、在线状态可从服务端核对。
        var dutyA = await DutyAsync(opA, id, terminal, screen1, 3, 1700000000000L);
        var dutyAId = dutyA.GetProperty("dutyId").GetString()!;
        Assert.Equal("opA", dutyA.GetProperty("userName").GetString());
        var beat = await Ok(await opA.PutAsJsonAsync($"/api/kiosk-playlists/{id}/duty/{dutyAId}", new { screenId = screen1, screenRevision = 4, lastValidDataTs = 1700000005000L }));
        Assert.Equal(4, beat.GetProperty("screenRevision").GetInt32());
        var siteName = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/site-info")).GetProperty("siteName").GetString();
        var displays = (await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/displays"))).EnumerateArray().ToList();
        var display = displays.Single(x => x.GetProperty("terminalId").GetString() == terminal);
        Assert.Equal(siteName, display.GetProperty("siteName").GetString());
        Assert.Equal(4, display.GetProperty("screenRevision").GetInt32());
        Assert.Equal(1700000005000L, display.GetProperty("lastValidDataTs").GetInt64());
        Assert.True(display.GetProperty("online").GetBoolean());
        Assert.Equal("轮播画面A" + suffix, display.GetProperty("screenName").GetString());

        // 轮播停留单独记录，按 entryId 幂等（断网恢复重传不重复记账）。
        var dwellEntries = new[]
        {
            new { entryId = "d1-" + suffix, screenId = screen1, screenRevision = 4, playlistRevision = revision1, startedTs = 1000L, endedTs = 16000L, trigger = "carousel", endReason = "rotated" },
            new { entryId = "d2-" + suffix, screenId = screen2, screenRevision = 1, playlistRevision = revision1, startedTs = 16000L, endedTs = 31000L, trigger = "carousel", endReason = "rotated" }
        };
        var dwell1 = await Ok(await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/dwells", new { dutyId = dutyAId, entries = dwellEntries }));
        Assert.Equal(2, dwell1.GetProperty("recorded").GetInt32());
        Assert.Equal(0, dwell1.GetProperty("duplicates").GetInt32());
        var dwellReplay = await Ok(await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/dwells", new { dutyId = dutyAId, entries = dwellEntries }));
        Assert.Equal(0, dwellReplay.GetProperty("recorded").GetInt32());
        Assert.Equal(2, dwellReplay.GetProperty("duplicates").GetInt32());
        var dwells = (await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/dwells"))).EnumerateArray().ToList();
        Assert.Equal(2, dwells.Count);
        Assert.Contains(dwells, x => x.GetProperty("entryId").GetString() == "d1-" + suffix
            && x.GetProperty("durationMs").GetInt64() == 15000L && x.GetProperty("userName").GetString() == "opA");
        Assert.Empty((await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/confirmations"))).EnumerateArray());

        // A 人工确认：单独记一条；同 requestId 重传或同修订号再点都不重复签收。
        var confirm1 = await Ok(await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision1, dutyId = dutyAId, requestId = "c1-" + suffix, screenId = screen1, screenRevision = 4 }));
        Assert.False(confirm1.GetProperty("alreadyConfirmed").GetBoolean());
        var confirmationId = confirm1.GetProperty("confirmationId").GetInt64();
        Assert.Equal(revision1, confirm1.GetProperty("ackRevision").GetInt64());
        Assert.Contains("opA", confirm1.GetProperty("ackBy").GetString());
        var confirmReplay = await Ok(await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision1, dutyId = dutyAId, requestId = "c1-" + suffix }));
        Assert.True(confirmReplay.GetProperty("alreadyConfirmed").GetBoolean());
        Assert.Equal(confirmationId, confirmReplay.GetProperty("confirmationId").GetInt64());
        var confirmAgain = await Ok(await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision1, dutyId = dutyAId, requestId = "c2-" + suffix }));
        Assert.True(confirmAgain.GetProperty("alreadyConfirmed").GetBoolean());
        var confirmations = (await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/confirmations"))).EnumerateArray().ToList();
        Assert.Single(confirmations);
        Assert.Equal("opA", confirmations[0].GetProperty("userName").GetString());
        Assert.Equal(terminal, confirmations[0].GetProperty("terminalId").GetString());

        // 切换账号并重启客户端：同一终端以 B 重新登记，A 的确认资格立即失效。
        var saved = await Ok(await admin.PutAsJsonAsync($"/api/kiosk-playlists/{id}", new
        {
            name = "值守轮播" + suffix,
            screenIds = new[] { screen1, screen2 },
            intervalSeconds = 20,
            pauseOnAlarm = true,
            pauseAlarmLevels = new[] { "Critical" },
            revision = revision1
        }));
        var revision2 = saved.GetProperty("revision").GetInt64();
        var dutyB = await DutyAsync(opB, id, terminal, screen1, 1, null);
        var dutyBId = dutyB.GetProperty("dutyId").GetString()!;
        using (var stale = await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision2, dutyId = dutyAId, requestId = "stale-" + suffix }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("确认资格已失效", await stale.Content.ReadAsStringAsync());
        }
        using (var wrongUser = await opB.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision2, dutyId = dutyAId, requestId = "stale2-" + suffix }))
            Assert.Equal(HttpStatusCode.Conflict, wrongUser.StatusCode);
        using (var staleBeat = await opA.PutAsJsonAsync($"/api/kiosk-playlists/{id}/duty/{dutyAId}", new { screenId = screen1 }))
            Assert.Equal(HttpStatusCode.Conflict, staleBeat.StatusCode);
        using (var staleDwell = await opA.PostAsJsonAsync($"/api/kiosk-playlists/{id}/dwells", new { dutyId = dutyAId, entries = dwellEntries }))
            Assert.Equal(HttpStatusCode.Conflict, staleDwell.StatusCode);
        Assert.Single((await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/confirmations"))).EnumerateArray());

        // B 确认新修订号。
        var confirmB = await Ok(await opB.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision2, dutyId = dutyBId, requestId = "b1-" + suffix }));
        Assert.False(confirmB.GetProperty("alreadyConfirmed").GetBoolean());
        var confirmationB = confirmB.GetProperty("confirmationId").GetInt64();
        Assert.NotEqual(confirmationId, confirmationB);

        // 重启客户端（同账号 B 重新登记）：旧值守资格吊销；重新登记后同一修订号不重复签收，也不改写原签收人。
        var dutyB2 = await DutyAsync(opB, id, terminal, screen2, 1, null);
        var dutyB2Id = dutyB2.GetProperty("dutyId").GetString()!;
        using (var staleB = await opB.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision2, dutyId = dutyBId, requestId = "b-retry-" + suffix }))
            Assert.Equal(HttpStatusCode.Conflict, staleB.StatusCode);
        var replayAfterRestart = await Ok(await opB.PostAsJsonAsync($"/api/kiosk-playlists/{id}/confirm", new { revision = revision2, dutyId = dutyB2Id, requestId = "b2-" + suffix }));
        Assert.True(replayAfterRestart.GetProperty("alreadyConfirmed").GetBoolean());
        Assert.Equal(confirmationB, replayAfterRestart.GetProperty("confirmationId").GetInt64());
        var finalConfirmations = (await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/confirmations"))).EnumerateArray().ToList();
        Assert.Equal(2, finalConfirmations.Count);
        Assert.Equal(new[] { "watchA", "opA" }, finalConfirmations.Select(x => x.GetProperty("userName").GetString()).ToArray());
        var finalDisplays = (await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}/displays"))).EnumerateArray().ToList();
        var active = finalDisplays.Where(x => x.GetProperty("terminalId").GetString() == terminal).ToList();
        Assert.Single(active);
        Assert.Equal(dutyB2Id, active[0].GetProperty("dutyId").GetString());
        Assert.True(active[0].GetProperty("online").GetBoolean());
        Assert.Equal(screen2, active[0].GetProperty("screenId").GetInt32());

        // 工程包导出包含报警暂停配置。
        var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
        var exported = package["sections"]!["kioskPlaylists"]!.AsArray().OfType<JsonObject>()
            .Select(x => x["data"]!.AsObject()).Single(x => x["name"]!.GetValue<string>() == "值守轮播" + suffix);
        Assert.True(exported["pauseOnAlarm"]!.GetValue<bool>());
        Assert.Equal(new[] { "Critical" }, exported["pauseAlarmLevels"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
    }

    private static async Task<JsonElement> DutyAsync(HttpClient client, int playlistId, string terminalId, int? screenId = null, int? screenRevision = null, long? lastValidDataTs = null) =>
        await Ok(await client.PostAsJsonAsync($"/api/kiosk-playlists/{playlistId}/duty", new
        {
            terminalId,
            screenId,
            screenRevision,
            lastValidDataTs = lastValidDataTs
        }));

    [Fact]
    public async Task CanSaveStartAndExportPlaylistWithTwoScreens()
    {
        var admin = await site.ClientAsync("admin");
        var suffix = U();
        var first = await SeedPublishedScreenAsync("列表画面A" + suffix);
        var second = await SeedPublishedScreenAsync("列表画面B" + suffix);
        var created = await Ok(await admin.PostAsJsonAsync("/api/kiosk-playlists", new
        {
            name = "走廊轮播" + suffix,
            screenIds = new[] { first, second },
            intervalSeconds = 15,
            monitorOnly = true
        }));
        var id = created.GetProperty("id").GetInt32();
        // 播放列表实现 IAuditedEntity：一次保存只应留一条业务化审计，不能自动再来一条。
        await using (var runtime = await site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync())
            Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.TargetType == "KioskPlaylist" && x.TargetId == id.ToString()));
        Assert.Equal(new[] { first, second }, created.GetProperty("screenIds").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        Assert.Equal(15, created.GetProperty("intervalSeconds").GetInt32());
        Assert.True(created.GetProperty("monitorOnly").GetBoolean());

        var loaded = await Ok(await admin.GetAsync($"/api/kiosk-playlists/{id}"));
        Assert.Equal("走廊轮播" + suffix, loaded.GetProperty("name").GetString());
        Assert.Equal(2, loaded.GetProperty("screenIds").GetArrayLength());

        var package = JsonNode.Parse(await (await admin.GetAsync("/api/project/export")).Content.ReadAsStringAsync())!.AsObject();
        var items = package["sections"]!["kioskPlaylists"]!.AsArray().OfType<JsonObject>()
            .Select(x => x["data"]!.AsObject()).Single(x => x["name"]!.GetValue<string>() == "走廊轮播" + suffix);
        Assert.Equal(new[] { "列表画面A" + suffix, "列表画面B" + suffix }, items["screenRefs"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        Assert.True(items["monitorOnly"]!.GetValue<bool>());
    }

    [Fact]
    public async Task OperatorCanReadButNotWriteAndUnpublishedScreenIsRejected()
    {
        var admin = await site.ClientAsync("admin");
        var op = await site.ClientAsync("opA");
        var suffix = U();
        var published = await SeedPublishedScreenAsync("可见画面" + suffix);
        await using (var db = await Factory().CreateDbContextAsync())
        {
            db.ProcessScreens.Add(new ProcessScreen { Name = "草稿画面" + suffix, DraftJson = "{}", UpdatedBy = "seed" });
            await db.SaveChangesAsync();
        }
        await using var db2 = await Factory().CreateDbContextAsync();
        var draftId = await db2.ProcessScreens.Where(x => x.Name == "草稿画面" + suffix).Select(x => x.Id).SingleAsync();

        using var rejected = await admin.PostAsJsonAsync("/api/kiosk-playlists", new { name = "非法" + suffix, screenIds = new[] { published, draftId } });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var created = await Ok(await admin.PostAsJsonAsync("/api/kiosk-playlists", new { name = "只读列表" + suffix, screenIds = new[] { published }, intervalSeconds = 20 }));
        var list = await Ok(await op.GetAsync("/api/kiosk-playlists"));
        Assert.Contains(list.EnumerateArray(), item => item.GetProperty("id").GetInt32() == created.GetProperty("id").GetInt32());
        using var forbidden = await op.PostAsJsonAsync("/api/kiosk-playlists", new { name = "操作员新建" + suffix, screenIds = new[] { published } });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
    [Fact]
    public async Task EnteringMonitorPlaylistBlocksControlUntilLeave()
    {
        var admin = await site.ClientAsync("admin");
        var suffix = U();
        var screen = await SeedPublishedScreenAsync("监视画面" + suffix);
        var created = await Ok(await admin.PostAsJsonAsync("/api/kiosk-playlists", new
        {
            name = "监视列表" + suffix,
            screenIds = new[] { screen },
            intervalSeconds = 20,
            monitorOnly = true
        }));
        var id = created.GetProperty("id").GetInt32();

        try
        {
            using (var enter = await admin.PostAsJsonAsync($"/api/kiosk-playlists/{id}/enter-monitor", new { }))
                Assert.True(enter.IsSuccessStatusCode, await enter.Content.ReadAsStringAsync());

            using (var blocked = await admin.PostAsJsonAsync("/api/annunciators/silence-visible", new { }))
            {
                Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
                var body = await blocked.Content.ReadAsStringAsync();
                Assert.Contains("监视专用", body);
            }
        }
        finally
        {
            using var leave = await admin.PostAsync("/api/kiosk-playlists/leave-monitor", null);
            Assert.True(leave.IsSuccessStatusCode, await leave.Content.ReadAsStringAsync());
        }

        using var after = await admin.PostAsJsonAsync("/api/annunciators/silence-visible", new { });
        Assert.NotEqual(HttpStatusCode.Forbidden, after.StatusCode);
    }

    [Fact]
    public async Task ASecondLoginDoesNotUnlockAnotherTokensMonitorSession()
    {
        var wall = await site.ClientAsync("admin");
        var suffix = U();
        var screen = await SeedPublishedScreenAsync("监视画面" + suffix);
        var created = await Ok(await wall.PostAsJsonAsync("/api/kiosk-playlists", new
        {
            name = "监视列表" + suffix,
            screenIds = new[] { screen },
            intervalSeconds = 20,
            monitorOnly = true
        }));
        var id = created.GetProperty("id").GetInt32();

        try
        {
            using (var enter = await wall.PostAsJsonAsync($"/api/kiosk-playlists/{id}/enter-monitor", new { }))
                Assert.True(enter.IsSuccessStatusCode, await enter.Content.ReadAsStringAsync());

            using var anonymous = site.CreateClient();
            using var login = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "admin123" });
            Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
            var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
            using var engineer = site.CreateClient();
            engineer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using (var stillBlocked = await wall.PostAsJsonAsync("/api/annunciators/silence-visible", new { }))
            {
                Assert.Equal(HttpStatusCode.Forbidden, stillBlocked.StatusCode);
                Assert.Contains("监视专用", await stillBlocked.Content.ReadAsStringAsync());
            }

            using var allowed = await engineer.PostAsJsonAsync("/api/annunciators/silence-visible", new { });
            Assert.NotEqual(HttpStatusCode.Forbidden, allowed.StatusCode);
        }
        finally
        {
            using var leave = await wall.PostAsync("/api/kiosk-playlists/leave-monitor", null);
            Assert.True(leave.IsSuccessStatusCode, await leave.Content.ReadAsStringAsync());
        }
    }
}
