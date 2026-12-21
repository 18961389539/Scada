using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Server.Tests;

// 图元库/布局/工作台多屏版本管理：发布前清单、图元升级影响与预览、工作站期望/实际版本状态。
public sealed class HmiVersioningTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site site;
    public HmiVersioningTests(AuthorizationTests.Site site) => this.site = site;

    private static int Id(JsonElement x) => x.GetProperty("id").GetInt32();
    private static int Revision(JsonElement x) => x.GetProperty("revision").GetInt32();
    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static string Name(string prefix) => prefix + "-" + U();
    private static string SvgV1() => "<svg viewBox=\"0 0 100 100\"><circle cx=\"50\" cy=\"50\" r=\"40\" fill=\"currentColor\"/></svg>";
    private static string SvgV2() => "<svg viewBox=\"0 0 100 100\"><rect x=\"10\" y=\"10\" width=\"80\" height=\"80\" fill=\"currentColor\"/></svg>";

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.StatusCode == HttpStatusCode.NoContent ? default : await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object Display(string name, int x = 0, bool primary = false) => new { deviceName = name, x, y = 0, width = 1920, height = 1080, primary };

    private static HmiLayoutDocument SingleLayout(int screenId, int alarmAreaId, string? title = null) => new()
    {
        Monitors = [new HmiMonitor
        {
            Name = "主屏", Columns = 12, Rows = 12,
            Regions =
            [
                new HmiRegion { Id = "banner", Kind = "alarmBanner", Title = title ?? "报警横幅", Row = 1, Col = 1, RowSpan = 1, ColSpan = 12 },
                new HmiRegion { Id = "main", Kind = "screen", Title = "当前站点", ScreenId = screenId, Row = 2, Col = 1, RowSpan = 11, ColSpan = 8 },
                new HmiRegion { Id = "alarms", Kind = "alarmList", Title = "活动报警", AlarmAreaId = alarmAreaId, Row = 2, Col = 9, RowSpan = 11, ColSpan = 4 }
            ]
        }]
    };

    private static HmiLayoutDocument DualLayout(int screenId) => new()
    {
        Monitors =
        [
            new HmiMonitor { Name = "主屏", Columns = 12, Rows = 12, Regions = [new HmiRegion { Id = "main", Kind = "screen", Title = "当前站点", ScreenId = screenId, Row = 1, Col = 1, RowSpan = 12, ColSpan = 12 }] },
            new HmiMonitor { Name = "副屏", Columns = 12, Rows = 12, Regions = [new HmiRegion { Id = "aux", Kind = "alarmList", Title = "活动报警", Row = 1, Col = 1, RowSpan = 12, ColSpan = 12 }] }
        ]
    };

    private static async Task<JsonElement> CreateLayout(HttpClient admin, HmiLayoutDocument document) =>
        await Ok(await admin.PostAsJsonAsync("/api/hmi/layouts", new { name = Name("布局"), document }));

    private static async Task<JsonElement> SaveLayout(HttpClient admin, JsonElement layout, HmiLayoutDocument document) =>
        await Ok(await admin.PutAsJsonAsync($"/api/hmi/layouts/{Id(layout)}", new { name = layout.GetProperty("name").GetString(), document, revision = Revision(layout) }));

    private static async Task<JsonElement> PublishLayout(HttpClient admin, JsonElement layout, string note = "发布布局") =>
        await Ok(await admin.PostAsJsonAsync($"/api/hmi/layouts/{Id(layout)}/publish", new { revision = Revision(layout), note }));

    private static async Task<JsonElement> CreateSymbol(HttpClient admin, string key, string svg) =>
        (await Ok(await admin.PostAsJsonAsync("/api/hmi/library", new { key, name = key, category = "test", kind = "symbol", svg, width = 100, height = 100 }))).GetProperty("item");

    private static async Task<JsonElement> UpdateSymbol(HttpClient admin, JsonElement item, string svg) =>
        (await Ok(await admin.PutAsJsonAsync($"/api/hmi/library/{Id(item)}", new
        {
            key = item.GetProperty("key").GetString(), name = item.GetProperty("name").GetString(), category = "test", kind = "symbol", svg, width = 100, height = 100,
            revision = item.GetProperty("revision").GetInt32()
        }))).GetProperty("item");

    private static async Task<int> PublishLibrary(HttpClient admin, JsonElement item)
    {
        var result = await Ok(await admin.PostAsJsonAsync($"/api/hmi/library/{Id(item)}/publish", new { revision = item.GetProperty("revision").GetInt32(), changeNote = "发布版本" }));
        return result.GetProperty("version").GetProperty("version").GetInt32();
    }

    private static async Task<(int ScreenId, int PublishedRevision)> CreatePublishedScreen(HttpClient admin, string name, string symbolKey, int tagId)
    {
        var created = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name }));
        var screenId = Id(created);
        var document = new ScreenDocument
        {
            Width = 1200, Height = 720,
            Nodes =
            [
                new ScreenNode { Id = "sym1", Type = "symbol", X = 20, Y = 20, Width = 100, Height = 100, Symbol = $"user:{symbolKey}" },
                new ScreenNode { Id = "val1", Type = "value", X = 140, Y = 20, Width = 140, Height = 40, TagId = tagId, Text = "Value" }
            ]
        };
        var saved = await Ok(await admin.PutAsJsonAsync($"/api/screens/{screenId}", new { name, revision = Revision(created), document }));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision = Revision(saved) }));
        return (screenId, published.GetProperty("publishedRevision").GetInt32());
    }

    private static async Task<int> RepublishScreen(HttpClient admin, int screenId)
    {
        var draft = await Ok(await admin.GetAsync($"/api/screens/{screenId}?draft=true"));
        var published = await Ok(await admin.PostAsJsonAsync($"/api/screens/{screenId}/publish", new { revision = Revision(draft) }));
        return published.GetProperty("publishedRevision").GetInt32();
    }

    private static async Task<JsonElement> Heartbeat(HttpClient admin, int stationId, object? body) =>
        body is null
            ? await Ok(await admin.PostAsync($"/api/hmi/workstations/{stationId}/heartbeat", null))
            : await Ok(await admin.PostAsJsonAsync($"/api/hmi/workstations/{stationId}/heartbeat", body));

    private static async Task<JsonElement> Station(HttpClient admin, int stationId, string? name = null)
    {
        var list = await Ok(await admin.GetAsync("/api/hmi/workstations"));
        var matches = list.EnumerateArray().Where(x => x.GetProperty("id").GetInt32() == stationId).ToList();
        Assert.True(matches.Count == 1, $"workstation {stationId} ({name}) not returned by list");
        return matches[0];
    }

    private static string? FrozenAsset(JsonElement preview, string symbolKey) =>
        preview.GetProperty("document").TryGetProperty("symbolAssets", out var assets) && assets.TryGetProperty($"user:{symbolKey}", out var svg)
            ? svg.GetString() : null;

    [Fact]
    public void WorkstationVersionAssessmentDistinguishesFailureRestartAndTopology()
    {
        var map = new[] { new HmiMonitorMapping { LogicalIndex = 0, DeviceName = "DISPLAY1" } };
        var oneDisplay = new[] { new HmiReportedDisplay { DeviceName = "DISPLAY1", Width = 1920, Height = 1080, Primary = true } };
        var twoDisplays = new[]
        {
            new HmiReportedDisplay { DeviceName = "DISPLAY1", Width = 1920, Height = 1080, Primary = true },
            new HmiReportedDisplay { DeviceName = "DISPLAY2", X = 1920, Width = 1920, Height = 1080 }
        };
        var expected = new Dictionary<int, int> { [7] = 2 };
        var loaded = new Dictionary<int, int> { [7] = 2 };

        Assert.Equal(HmiWorkstationVersion.Unknown, HmiWorkstationVersion.Assess(null, 3, 1, 3, true, null, 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.Unknown, HmiWorkstationVersion.Assess(1, null, 1, 3, true, null, 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.Unknown, HmiWorkstationVersion.Assess(1, 3, null, null, false, null, 1, null, expected, null, null, null));
        Assert.Equal(HmiWorkstationVersion.InSync, HmiWorkstationVersion.Assess(1, 3, 1, 3, true, null, 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.InSync, HmiWorkstationVersion.Assess(1, 3, 1, 3, true, null, 2, 2, expected, loaded, twoDisplays, map));
        Assert.Equal(HmiWorkstationVersion.NotRestarted, HmiWorkstationVersion.Assess(1, 3, 1, 2, true, null, 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.NotRestarted, HmiWorkstationVersion.Assess(1, 3, 1, 3, true, null, 1, 1, expected, new Dictionary<int, int> { [7] = 1 }, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.NotRestarted, HmiWorkstationVersion.Assess(1, 3, 99, 3, true, null, 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.DownloadFailed, HmiWorkstationVersion.Assess(1, 3, 1, 2, true, "布局下载失败：network timeout", 1, 1, expected, loaded, oneDisplay, map));
        Assert.Equal(HmiWorkstationVersion.TopologyChanged, HmiWorkstationVersion.Assess(2, 1, 2, 1, true, null, 2, 2, expected, loaded, oneDisplay, null));
        Assert.Equal(HmiWorkstationVersion.TopologyChanged, HmiWorkstationVersion.Assess(1, 3, 1, 3, true, null, 1, 2, expected, loaded, oneDisplay, null));
        Assert.Equal(HmiWorkstationVersion.TopologyChanged, HmiWorkstationVersion.Assess(1, 3, 1, 3, true, null, 1, 1, expected, loaded, oneDisplay,
            [new HmiMonitorMapping { LogicalIndex = 0, DeviceName = "DISPLAY2" }]));
    }

    [Fact]
    public async Task AcceptanceTwoWorkstationsSymbolUpgradeAndLayoutRollbackKeepDependenciesConsistent()
    {
        var admin = await site.ClientAsync("admin");
        var tagId = site.TagA;
        var symbolKey = "sym" + U();
        var symbol = await CreateSymbol(admin, symbolKey, SvgV1());
        Assert.Equal(1, await PublishLibrary(admin, symbol));
        Assert.Equal(SvgV1(), (await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/versions/1"))).GetProperty("svg").GetString());

        var (screenId, screenRev1) = await CreatePublishedScreen(admin, Name("站点画面"), symbolKey, tagId);
        Assert.True(screenRev1 > 0);

        var singleDraft = await CreateLayout(admin, SingleLayout(screenId, site.AreaA));
        var singleId = Id(singleDraft);
        var singlePreview1 = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/manifest"));
        Assert.True(singlePreview1.GetProperty("fingerprint").GetString()!.Length == 64);
        Assert.Equal(Revision(singleDraft) + 1, singlePreview1.GetProperty("layout").GetProperty("revision").GetInt32());
        var screenView1 = singlePreview1.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == screenId);
        Assert.Equal(screenRev1, screenView1.GetProperty("publishedRevision").GetInt32());
        var symbolView1 = screenView1.GetProperty("symbols").EnumerateArray().Single(x => x.GetProperty("key").GetString() == symbolKey);
        Assert.Equal(1, symbolView1.GetProperty("version").GetInt32());
        Assert.True(symbolView1.GetProperty("upToDate").GetBoolean());
        Assert.Contains(singlePreview1.GetProperty("boundObjects").GetProperty("tags").EnumerateArray(), x => x.GetProperty("id").GetInt32() == tagId && x.GetProperty("exists").GetBoolean());
        Assert.Contains(singlePreview1.GetProperty("boundObjects").GetProperty("devices").EnumerateArray(), x => x.GetProperty("id").GetInt32() == site.DeviceA);
        Assert.Contains(singlePreview1.GetProperty("boundObjects").GetProperty("areas").EnumerateArray(), x => x.GetProperty("id").GetInt32() == site.AreaA);
        Assert.Equal(1, singlePreview1.GetProperty("counts").GetProperty("screens").GetInt32());
        Assert.Equal(1, singlePreview1.GetProperty("counts").GetProperty("symbols").GetInt32());
        Assert.Equal(1, singlePreview1.GetProperty("counts").GetProperty("tags").GetInt32());
        Assert.Empty(singlePreview1.GetProperty("issues").EnumerateArray());

        var singleR1Layout = await PublishLayout(admin, singleDraft, "首版单屏布局");
        var singleR1 = Revision(singleR1Layout);
        Assert.Equal(singlePreview1.GetProperty("fingerprint").GetString(), singleR1Layout.GetProperty("manifestFingerprint").GetString());
        var singleR1Detail = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/versions/{singleR1}"));
        Assert.Equal(singleR1Layout.GetProperty("manifestFingerprint").GetString(), singleR1Detail.GetProperty("manifestFingerprint").GetString());
        Assert.Equal(singlePreview1.GetProperty("fingerprint").GetString(), singleR1Detail.GetProperty("manifest").GetProperty("fingerprint").GetString());
        Assert.True(singleR1Detail.GetProperty("manifestMatchesCurrent").GetBoolean());
        var r1Manifest = singleR1Detail.GetProperty("manifest");
        var r1Versions = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/versions"));
        Assert.Contains(r1Versions.EnumerateArray(), x => x.GetProperty("revision").GetInt32() == singleR1 && x.GetProperty("manifestFingerprint").GetString() == singleR1Layout.GetProperty("manifestFingerprint").GetString());

        var dualDraft = await CreateLayout(admin, DualLayout(screenId));
        var dualId = Id(dualDraft);
        var dualPreview1 = await Ok(await admin.GetAsync($"/api/hmi/layouts/{dualId}/manifest"));
        Assert.Equal(2, dualPreview1.GetProperty("layout").GetProperty("monitorCount").GetInt32());
        var dualR1Layout = await PublishLayout(admin, dualDraft, "首版双屏布局");
        var dualR1 = Revision(dualR1Layout);
        Assert.Equal(dualPreview1.GetProperty("fingerprint").GetString(), dualR1Layout.GetProperty("manifestFingerprint").GetString());

        var singleStationName = "single-" + U();
        var singleStation = await Ok(await admin.PostAsJsonAsync("/api/hmi/workstations", new { name = singleStationName, layoutId = singleId, allowControl = true }));
        var singleStationId = Id(singleStation);
        var dualStationName = "dual-" + U();
        var dualStation = await Ok(await admin.PostAsJsonAsync("/api/hmi/workstations", new { name = dualStationName, layoutId = dualId, allowControl = true }));
        var dualStationId = Id(dualStation);
        var idleStationName = "idle-" + U();
        var idleStation = await Ok(await admin.PostAsJsonAsync("/api/hmi/workstations", new { name = idleStationName, layoutId = singleId, allowControl = false }));
        var idleStationId = Id(idleStation);

        var singleBeat = await Heartbeat(admin, singleStationId, new
        {
            layoutId = singleId, loadedLayoutRevision = singleR1, loadedMonitorCount = 1,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev1 },
            displays = new[] { Display("DISPLAY1", 0, true) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.InSync, singleBeat.GetProperty("versionStatus").GetString());
        Assert.Equal(singleR1, singleBeat.GetProperty("expectedLayoutRevision").GetInt32());
        Assert.Equal(singleR1, singleBeat.GetProperty("loadedLayoutRevision").GetInt32());
        Assert.True(singleBeat.GetProperty("runtimeReported").GetBoolean());
        Assert.Equal(1, singleBeat.GetProperty("expectedMonitorCount").GetInt32());
        var dualBeat = await Heartbeat(admin, dualStationId, new
        {
            layoutId = dualId, loadedLayoutRevision = dualR1, loadedMonitorCount = 2,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev1 },
            displays = new[] { Display("DISPLAY1", 0, true), Display("DISPLAY2", 1920) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.InSync, dualBeat.GetProperty("versionStatus").GetString());
        Assert.Equal(2, dualBeat.GetProperty("expectedMonitorCount").GetInt32());
        var idleList = await Station(admin, idleStationId, idleStationName);
        Assert.Equal(HmiWorkstationVersion.Unknown, idleList.GetProperty("versionStatus").GetString());

        // 更新公共图元到 v2：升级影响列出所有引用画面与布局/工作站，预览使用 v2 但当前已发布画面仍固化 v1。
        symbol = await UpdateSymbol(admin, symbol, SvgV2());
        Assert.Equal(2, await PublishLibrary(admin, symbol));
        var impact = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-impact"));
        Assert.Equal(2, impact.GetProperty("item").GetProperty("targetVersion").GetInt32());
        Assert.False(impact.GetProperty("item").GetProperty("hasUnpublishedChanges").GetBoolean());
        var affected = impact.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == screenId);
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.UpgradeAvailable, affected.GetProperty("status").GetString());
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.ChangeSvg, affected.GetProperty("change").GetString());
        Assert.Equal(1, affected.GetProperty("currentVersion").GetInt32());
        Assert.Equal(2, affected.GetProperty("targetVersion").GetInt32());
        Assert.Contains(singleR1Layout.GetProperty("name").GetString(), affected.GetProperty("layouts").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(dualR1Layout.GetProperty("name").GetString(), affected.GetProperty("layouts").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(singleStationName, affected.GetProperty("workstations").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(dualStationName, affected.GetProperty("workstations").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(idleStationName, affected.GetProperty("workstations").EnumerateArray().Select(x => x.GetString()));
        Assert.True(impact.GetProperty("summary").GetProperty("affectedScreens").GetInt32() >= 1);
        Assert.Equal(3, impact.GetProperty("summary").GetProperty("workstations").GetInt32());

        var previewV2 = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{screenId}"));
        Assert.Equal(SvgV2(), FrozenAsset(previewV2, symbolKey));
        Assert.False(previewV2.GetProperty("fromDraft").GetBoolean());
        Assert.Equal(screenRev1, previewV2.GetProperty("publishedRevision").GetInt32());
        Assert.Empty(previewV2.GetProperty("issues").EnumerateArray());

        var impactV1 = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-impact?version=1"));
        var affectedV1 = impactV1.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == screenId);
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.UpToDate, affectedV1.GetProperty("status").GetString());
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.ChangeUnchanged, affectedV1.GetProperty("change").GetString());
        var previewV1 = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{screenId}?version=1"));
        Assert.Equal(SvgV1(), FrozenAsset(previewV1, symbolKey));

        // 升级后重新发布画面：升级影响变为已是最新，预览固化的图元与正式发布一致。
        var screenRev2 = await RepublishScreen(admin, screenId);
        Assert.True(screenRev2 > screenRev1);
        var impactAfter = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-impact"));
        var affectedAfter = impactAfter.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == screenId);
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.UpToDate, affectedAfter.GetProperty("status").GetString());
        Assert.Equal(2, affectedAfter.GetProperty("currentVersion").GetInt32());
        var previewAfter = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{screenId}"));
        Assert.Equal(SvgV2(), FrozenAsset(previewAfter, symbolKey));
        Assert.Equal(screenRev2, previewAfter.GetProperty("publishedRevision").GetInt32());
        var frozenScreen = await Ok(await admin.GetAsync($"/api/screens/{screenId}"));
        Assert.Equal(SvgV2(), frozenScreen.GetProperty("document").GetProperty("symbolAssets").GetProperty($"user:{symbolKey}").GetString());

        // 已发布布局版本的清单记录公共图元已过期，重新发布布局时必须生成新的清单指纹。
        var r1DetailAfterUpgrade = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/versions/{singleR1}"));
        Assert.False(r1DetailAfterUpgrade.GetProperty("manifestMatchesCurrent").GetBoolean());
        var savedSingleDraft = await SaveLayout(admin, singleR1Layout, SingleLayout(screenId, site.AreaA, "回退前的第二版"));
        var singlePreview2 = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/manifest"));
        Assert.Equal(Revision(savedSingleDraft) + 1, singlePreview2.GetProperty("layout").GetProperty("revision").GetInt32());
        var preview2Symbol = singlePreview2.GetProperty("screens")[0].GetProperty("symbols")[0];
        Assert.Equal(2, preview2Symbol.GetProperty("version").GetInt32());
        Assert.True(preview2Symbol.GetProperty("upToDate").GetBoolean());
        Assert.Equal(screenRev2, singlePreview2.GetProperty("screens")[0].GetProperty("publishedRevision").GetInt32());
        var singleR2Layout = await PublishLayout(admin, savedSingleDraft, "第二版单屏布局");
        var singleR2 = Revision(singleR2Layout);
        Assert.Equal(singlePreview2.GetProperty("fingerprint").GetString(), singleR2Layout.GetProperty("manifestFingerprint").GetString());
        Assert.Equal(2, (await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/versions/{singleR2}"))).GetProperty("manifest").GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("version").GetInt32());

        // 回退布局到 r1：回退前预演清单（按当前依赖重算）与实际回退生成的新版本清单指纹/依赖保持一致。
        var rollbackPreview = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/manifest?targetRevision={singleR1}"));
        Assert.Equal(singleR2 + 1, rollbackPreview.GetProperty("layout").GetProperty("revision").GetInt32());
        Assert.Equal(2, rollbackPreview.GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("version").GetInt32());
        Assert.Equal(screenRev2, rollbackPreview.GetProperty("screens")[0].GetProperty("publishedRevision").GetInt32());
        var rollbackLayout = await Ok(await admin.PostAsJsonAsync($"/api/hmi/layouts/{singleId}/rollback", new { revision = singleR2, targetRevision = singleR1, note = "回退到首版单屏布局" }));
        var rollbackRevision = Revision(rollbackLayout);
        Assert.Equal(rollbackPreview.GetProperty("layout").GetProperty("revision").GetInt32(), rollbackRevision);
        Assert.Equal(rollbackPreview.GetProperty("fingerprint").GetString(), rollbackLayout.GetProperty("manifestFingerprint").GetString());
        var rollbackDetail = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}/versions/{rollbackRevision}"));
        Assert.Equal(rollbackPreview.GetProperty("fingerprint").GetString(), rollbackDetail.GetProperty("manifestFingerprint").GetString());
        Assert.Equal(rollbackPreview.GetProperty("fingerprint").GetString(), rollbackDetail.GetProperty("manifest").GetProperty("fingerprint").GetString());
        Assert.True(rollbackDetail.GetProperty("manifestMatchesCurrent").GetBoolean());
        Assert.Equal(rollbackRevision, rollbackDetail.GetProperty("manifest").GetProperty("layout").GetProperty("revision").GetInt32());
        Assert.Equal(
            rollbackPreview.GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("version").GetInt32(),
            rollbackDetail.GetProperty("manifest").GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("version").GetInt32());
        Assert.Equal(
            rollbackPreview.GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("frozenChecksum").GetString(),
            rollbackDetail.GetProperty("manifest").GetProperty("screens")[0].GetProperty("symbols")[0].GetProperty("frozenChecksum").GetString());
        Assert.Equal(
            rollbackPreview.GetProperty("boundObjects").GetProperty("tags")[0].GetProperty("checksum").GetString(),
            rollbackDetail.GetProperty("manifest").GetProperty("boundObjects").GetProperty("tags")[0].GetProperty("checksum").GetString());
        Assert.NotEqual(r1Manifest.GetProperty("fingerprint").GetString(), rollbackDetail.GetProperty("manifest").GetProperty("fingerprint").GetString());

        // 单屏站尚未重启：期望新回退版本，实际仍加载旧版本。
        var staleSingle = await Station(admin, singleStationId, singleStationName);
        Assert.Equal(rollbackRevision, staleSingle.GetProperty("expectedLayoutRevision").GetInt32());
        Assert.Equal(singleR1, staleSingle.GetProperty("loadedLayoutRevision").GetInt32());
        Assert.Equal(HmiWorkstationVersion.NotRestarted, staleSingle.GetProperty("versionStatus").GetString());
        var stillOld = await Heartbeat(admin, singleStationId, new
        {
            layoutId = singleId, loadedLayoutRevision = singleR1, loadedMonitorCount = 1,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev2 },
            displays = new[] { Display("DISPLAY1", 0, true) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.NotRestarted, stillOld.GetProperty("versionStatus").GetString());
        var singleSynced = await Heartbeat(admin, singleStationId, new
        {
            layoutId = singleId, loadedLayoutRevision = rollbackRevision, loadedMonitorCount = 1,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev2 },
            displays = new[] { Display("DISPLAY1", 0, true) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.InSync, singleSynced.GetProperty("versionStatus").GetString());
        Assert.Equal(rollbackRevision, singleSynced.GetProperty("loadedLayoutRevision").GetInt32());

        // 双屏站：公共图元升级后画面修订变化导致尚未重启；重新加载后一致；拔掉副屏后拓扑改变；下载失败优先归类。
        var dualStale = await Station(admin, dualStationId, dualStationName);
        Assert.Equal(dualR1, dualStale.GetProperty("expectedLayoutRevision").GetInt32());
        Assert.Equal(HmiWorkstationVersion.NotRestarted, dualStale.GetProperty("versionStatus").GetString());
        var dualSynced = await Heartbeat(admin, dualStationId, new
        {
            layoutId = dualId, loadedLayoutRevision = dualR1, loadedMonitorCount = 2,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev2 },
            displays = new[] { Display("DISPLAY1", 0, true), Display("DISPLAY2", 1920) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.InSync, dualSynced.GetProperty("versionStatus").GetString());
        var unplugged = await Heartbeat(admin, dualStationId, new
        {
            layoutId = dualId, loadedLayoutRevision = dualR1, loadedMonitorCount = 2,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev2 },
            displays = new[] { Display("DISPLAY1", 0, true) }, loadError = (string?)null
        });
        Assert.Equal(HmiWorkstationVersion.TopologyChanged, unplugged.GetProperty("versionStatus").GetString());
        var failed = await Heartbeat(admin, dualStationId, new
        {
            layoutId = dualId, loadedLayoutRevision = dualR1 - 1, loadedMonitorCount = 2,
            loadedScreenRevisions = new Dictionary<int, int> { [screenId] = screenRev1 },
            displays = new[] { Display("DISPLAY1", 0, true) }, loadError = "布局下载失败：connection timeout"
        });
        Assert.Equal(HmiWorkstationVersion.DownloadFailed, failed.GetProperty("versionStatus").GetString());
        Assert.Equal("布局下载失败：connection timeout", failed.GetProperty("runtimeLoadError").GetString());
        var persistedDual = await Station(admin, dualStationId, dualStationName);
        Assert.Equal(HmiWorkstationVersion.DownloadFailed, persistedDual.GetProperty("versionStatus").GetString());
        Assert.Equal(2, persistedDual.GetProperty("loadedMonitorCount").GetInt32());

        // 副屏拔掉/双屏站失败不影响主屏单屏工作站：仍一致，布局运行时仍包含报警列表和当前站点画面。
        var singleAfter = await Station(admin, singleStationId, singleStationName);
        Assert.Equal(HmiWorkstationVersion.InSync, singleAfter.GetProperty("versionStatus").GetString());
        var runtimeLayout = await Ok(await admin.GetAsync($"/api/hmi/layouts/{singleId}"));
        var regions = runtimeLayout.GetProperty("document").GetProperty("monitors")[0].GetProperty("regions").EnumerateArray().ToList();
        Assert.Contains(regions, x => x.GetProperty("kind").GetString() == "alarmList" && x.GetProperty("alarmAreaId").GetInt32() == site.AreaA);
        Assert.Contains(regions, x => x.GetProperty("kind").GetString() == "screen" && x.GetProperty("screenId").GetInt32() == screenId);
        var resolved = await Ok(await admin.GetAsync($"/api/hmi/workstations/resolve?id={singleStationId}"));
        Assert.Equal(singleId, resolved.GetProperty("layout").GetProperty("id").GetInt32());
        Assert.Equal(HmiWorkstationVersion.InSync, resolved.GetProperty("workstation").GetProperty("versionStatus").GetString());

        // 旧客户端裸心跳仍然兼容，但不会伪造运行态上报。
        var bare = await Heartbeat(admin, idleStationId, null);
        Assert.True(bare.GetProperty("online").GetBoolean());
        Assert.False(bare.GetProperty("runtimeReported").GetBoolean());
        Assert.Equal(HmiWorkstationVersion.Unknown, bare.GetProperty("versionStatus").GetString());
    }

    [Fact]
    public async Task TemplateIndirectSymbolImpactAndPreviewsCoverDraftAndPublishedScreens()
    {
        var admin = await site.ClientAsync("admin");
        var symbolKey = "sym" + U();
        var templateKey = "tpl" + U();
        var symbol = await CreateSymbol(admin, symbolKey, SvgV1());
        await PublishLibrary(admin, symbol);

        var templateDocument = new ScreenDocument
        {
            Width = 320, Height = 200,
            Nodes = [new ScreenNode { Id = "tpl-symbol", Type = "symbol", X = 0, Y = 0, Width = 100, Height = 100, Symbol = $"user:{symbolKey}" }]
        };
        var templateItem = (await Ok(await admin.PostAsJsonAsync("/api/hmi/library", new
        {
            key = templateKey, name = "模板" + templateKey, category = "test", kind = "template", document = templateDocument, placeholders = Array.Empty<string>(), width = 320, height = 200
        }))).GetProperty("item");
        Assert.Equal(1, await PublishLibrary(admin, templateItem));

        static ScreenDocument TemplateScreen(string templateKey) => new()
        {
            Width = 1200, Height = 720,
            Nodes = [new ScreenNode { Id = "inst", Type = "template", X = 40, Y = 40, Width = 320, Height = 200, TemplateKey = templateKey }]
        };
        var draftScreenName = Name("草稿模板画面");
        var draftCreated = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = draftScreenName }));
        var draftScreenId = Id(draftCreated);
        await Ok(await admin.PutAsJsonAsync($"/api/screens/{draftScreenId}", new { name = draftScreenName, revision = Revision(draftCreated), document = TemplateScreen(templateKey) }));

        var publishedScreenName = Name("发布模板画面");
        var publishedCreated = await Ok(await admin.PostAsJsonAsync("/api/screens", new { name = publishedScreenName }));
        var publishedScreenId = Id(publishedCreated);
        var savedPublished = await Ok(await admin.PutAsJsonAsync($"/api/screens/{publishedScreenId}", new { name = publishedScreenName, revision = Revision(publishedCreated), document = TemplateScreen(templateKey) }));
        var publishedScreen = await Ok(await admin.PostAsJsonAsync($"/api/screens/{publishedScreenId}/publish", new { revision = Revision(savedPublished) }));
        var publishedRev = publishedScreen.GetProperty("publishedRevision").GetInt32();

        var layoutDraft = await CreateLayout(admin, SingleLayout(publishedScreenId, site.AreaA));
        var layoutId = Id(layoutDraft);
        var manifestBefore = await Ok(await admin.GetAsync($"/api/hmi/layouts/{layoutId}/manifest"));
        var manifestScreen = manifestBefore.GetProperty("screens")[0];
        Assert.Equal(templateKey, manifestScreen.GetProperty("templates")[0].GetProperty("key").GetString());
        Assert.Equal(1, manifestScreen.GetProperty("templates")[0].GetProperty("version").GetInt32());
        Assert.True(manifestScreen.GetProperty("templates")[0].GetProperty("upToDate").GetBoolean());
        Assert.Equal(symbolKey, manifestScreen.GetProperty("symbols")[0].GetProperty("key").GetString());
        Assert.Equal(1, manifestScreen.GetProperty("symbols")[0].GetProperty("version").GetInt32());
        Assert.Equal(1, manifestBefore.GetProperty("counts").GetProperty("templates").GetInt32());

        symbol = await UpdateSymbol(admin, symbol, SvgV2());
        await PublishLibrary(admin, symbol);

        var impact = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-impact"));
        var affectedDraft = impact.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == draftScreenId);
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.DraftOnly, affectedDraft.GetProperty("status").GetString());
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.ChangeDraftOnly, affectedDraft.GetProperty("change").GetString());
        Assert.True(affectedDraft.GetProperty("indirect").GetBoolean());
        Assert.Contains(templateKey, affectedDraft.GetProperty("viaTemplates").EnumerateArray().Select(x => x.GetString()));
        var affectedPublished = impact.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == publishedScreenId);
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.UpgradeAvailable, affectedPublished.GetProperty("status").GetString());
        Assert.Equal(HmiLibraryUpgradeAnalyzerConstants.ChangeSvg, affectedPublished.GetProperty("change").GetString());
        Assert.Equal(1, affectedPublished.GetProperty("currentVersion").GetInt32());
        Assert.Equal(2, affectedPublished.GetProperty("targetVersion").GetInt32());
        Assert.Contains(templateKey, affectedPublished.GetProperty("viaTemplates").EnumerateArray().Select(x => x.GetString()));
        var templateView = impact.GetProperty("templates").EnumerateArray().Single(x => x.GetProperty("key").GetString() == templateKey);
        Assert.True(templateView.GetProperty("referencesSymbol").GetBoolean());
        Assert.Contains(draftScreenName, templateView.GetProperty("screens").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(publishedScreenName, templateView.GetProperty("screens").EnumerateArray().Select(x => x.GetString()));

        var draftPreview = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{draftScreenId}"));
        Assert.True(draftPreview.GetProperty("fromDraft").GetBoolean());
        Assert.Equal(SvgV2(), FrozenAsset(draftPreview, symbolKey));
        var expandedNodes = draftPreview.GetProperty("document").GetProperty("nodes").EnumerateArray().ToList();
        Assert.Contains(expandedNodes, x => x.GetProperty("symbol").GetString() == $"user:{symbolKey}");

        var publishedPreview = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{publishedScreenId}"));
        Assert.False(publishedPreview.GetProperty("fromDraft").GetBoolean());
        Assert.Equal(publishedRev, publishedPreview.GetProperty("publishedRevision").GetInt32());
        Assert.Equal(SvgV2(), FrozenAsset(publishedPreview, symbolKey));
        Assert.Empty(publishedPreview.GetProperty("issues").EnumerateArray());

        // 布局清单按当前图库比较，已固化的 v1 被标记为过期；升级预览与正式重新发布后的资产一致。
        var manifestAfterUpgrade = await Ok(await admin.GetAsync($"/api/hmi/layouts/{layoutId}/manifest"));
        var symbolAfterUpgrade = manifestAfterUpgrade.GetProperty("screens")[0].GetProperty("symbols")[0];
        Assert.Equal(1, symbolAfterUpgrade.GetProperty("version").GetInt32());
        Assert.False(symbolAfterUpgrade.GetProperty("upToDate").GetBoolean());
        var republishedRev = await RepublishScreen(admin, publishedScreenId);
        var previewAfterRepublish = await Ok(await admin.GetAsync($"/api/hmi/library/{Id(symbol)}/upgrade-preview/{publishedScreenId}"));
        Assert.Equal(republishedRev, previewAfterRepublish.GetProperty("publishedRevision").GetInt32());
        var frozen = await Ok(await admin.GetAsync($"/api/screens/{publishedScreenId}"));
        Assert.Equal(
            frozen.GetProperty("document").GetProperty("symbolAssets").GetProperty($"user:{symbolKey}").GetString(),
            FrozenAsset(previewAfterRepublish, symbolKey));
    }

    private static class HmiLibraryUpgradeAnalyzerConstants
    {
        public const string UpgradeAvailable = "upgradeAvailable";
        public const string UpToDate = "upToDate";
        public const string DraftOnly = "draftOnly";
        public const string ChangeSvg = "svgChanged";
        public const string ChangeUnchanged = "unchanged";
        public const string ChangeDraftOnly = "draftOnly";
    }
}