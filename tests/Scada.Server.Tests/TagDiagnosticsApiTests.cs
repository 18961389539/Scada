using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Diagnostics;

namespace Scada.Server.Tests;

/// <summary>
/// 评审项 19「测点全链路诊断」端点验收：统一入口打开/轮询/关闭、跨区域不可见、限时临时跟踪校验、
/// 五类故障计数与链路阶段快照、脱敏导出文件以及关闭后释放会话。
/// </summary>
public sealed class TagDiagnosticsApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public TagDiagnosticsApiTests(AuthorizationTests.Site site) => _site = site;

    private TagDiagnosticsService Diagnostics => _site.Services.GetRequiredService<TagDiagnosticsService>();

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"期望 {(int)expected}，实际 {(int)response.StatusCode}：{body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement;
    }

    [Fact]
    public async Task Unified_entry_opens_polls_tracks_and_releases_session()
    {
        var client = await _site.ClientAsync("opA");
        var opened = await Json(await client.PostAsync($"/api/tags/{_site.TagA}/diagnostics/session", null));
        Assert.Equal(_site.TagA, opened.GetProperty("tagId").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(opened.GetProperty("tagName").GetString()));
        Assert.Equal(100, opened.GetProperty("session").GetProperty("sampleCapacity").GetInt32());
        var watchId = opened.GetProperty("session").GetProperty("watchSessionId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(watchId));
        Assert.True(opened.GetProperty("session").GetProperty("watching").GetBoolean());
        Assert.True(opened.GetProperty("session").GetProperty("recording").GetBoolean());

        var stages = opened.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(9, stages.Length);
        Assert.Equal("plcRaw", stages[0].GetProperty("key").GetString());
        Assert.Equal("protocolRead", stages[1].GetProperty("key").GetString());
        Assert.Equal("dataTypeConversion", stages[2].GetProperty("key").GetString());
        Assert.Equal("scaleOffset", stages[3].GetProperty("key").GetString());
        Assert.Equal("realtimeCache", stages[4].GetProperty("key").GetString());
        Assert.Equal("alarmEvaluation", stages[5].GetProperty("key").GetString());
        Assert.Equal("historyArchive", stages[6].GetProperty("key").GetString());
        Assert.Equal("webPush", stages[7].GetProperty("key").GetString());
        Assert.Equal("screenDisplay", stages[8].GetProperty("key").GetString());

        var faults = opened.GetProperty("faults");
        Assert.True(faults.TryGetProperty("communicationFailures", out _));
        Assert.True(faults.TryGetProperty("conversionFailures", out _));
        Assert.True(faults.TryGetProperty("qualityAnomalies", out _));
        Assert.True(faults.TryGetProperty("archiveFailures", out _));
        Assert.True(faults.TryGetProperty("pushFailures", out _));
        Assert.Equal(JsonValueKind.Array, faults.GetProperty("active").ValueKind);

        var polled = await Json(await client.GetAsync($"/api/tags/{_site.TagA}/diagnostics?sessionId={watchId}"));
        Assert.Equal(watchId, polled.GetProperty("session").GetProperty("watchSessionId").GetString());
        Assert.True(polled.GetProperty("session").GetProperty("watching").GetBoolean());

        var readOnly = await Json(await client.GetAsync($"/api/tags/{_site.TagA}/diagnostics"));
        Assert.Equal(JsonValueKind.Null, readOnly.GetProperty("session").GetProperty("watchSessionId").ValueKind);

        var invalidTrack = await client.PostAsJsonAsync($"/api/tags/{_site.TagA}/diagnostics/track", new { durationSec = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalidTrack.StatusCode);

        var tracked = await Json(await client.PostAsJsonAsync($"/api/tags/{_site.TagA}/diagnostics/track", new { durationSec = 600 }));
        Assert.True(tracked.GetProperty("session").GetProperty("tracking").GetBoolean());
        Assert.True(tracked.GetProperty("session").GetProperty("recording").GetBoolean());
        Assert.Equal(600, tracked.GetProperty("session").GetProperty("trackDurationSec").GetInt32());

        var stopped = await Json(await client.DeleteAsync($"/api/tags/{_site.TagA}/diagnostics/track"));
        Assert.False(stopped.GetProperty("session").GetProperty("tracking").GetBoolean());

        var closed = await client.DeleteAsync($"/api/tags/{_site.TagA}/diagnostics/session?sessionId={watchId}");
        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
        Assert.Equal(0, Diagnostics.ActiveTagCount);
        Assert.False(Diagnostics.HasActiveSessions);
    }

    [Fact]
    public async Task Cross_area_tag_diagnostics_returns_not_found()
    {
        var client = await _site.ClientAsync("opA");
        foreach (var request in new[]
        {
            () => client.PostAsync($"/api/tags/{_site.TagB}/diagnostics/session", null),
            () => client.GetAsync($"/api/tags/{_site.TagB}/diagnostics"),
            () => client.PostAsJsonAsync($"/api/tags/{_site.TagB}/diagnostics/track", new { durationSec = 30 }),
            () => client.DeleteAsync($"/api/tags/{_site.TagB}/diagnostics/session"),
            () => client.GetAsync($"/api/tags/{_site.TagB}/diagnostics/export")
        })
        {
            var response = await request();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.False(Diagnostics.HasActiveSessions);
    }

    [Fact]
    public async Task Export_returns_redacted_json_without_session_identifier()
    {
        var client = await _site.ClientAsync("opA");
        var opened = await Json(await client.PostAsync($"/api/tags/{_site.TagA}/diagnostics/session", null));
        var watchId = opened.GetProperty("session").GetProperty("watchSessionId").GetString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Diagnostics.RecordSample(new TagDiagnosticsSampleDraft(
            _site.TagA, now, 12, 2536, "secret-raw-code", 25.36, "secret-text-payload", TagQuality.Good,
            "connect 10.20.30.40 failed", TagDiagnosticsFaultKind.CommunicationFailure, TagDiagnosticsStageKeys.ProtocolRead));
        Diagnostics.RecordArchive(_site.TagA, now, TagDiagnosticsArchiveStatus.Failed, null, "spool io error 192.168.1.9", "disk detail");
        Diagnostics.RecordPush(_site.TagA, now, TagDiagnosticsPushStatus.Failed, 1, null, "hub failed fe80::1ff:fe23:4567:890a");

        var response = await client.GetAsync($"/api/tags/{_site.TagA}/diagnostics/export");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Content.Headers.ContentDisposition);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);

        var export = JsonDocument.Parse(body).RootElement;
        Assert.True(export.GetProperty("redacted").GetBoolean());
        Assert.Equal(1, export.GetProperty("schemaVersion").GetInt32());
        var snapshot = export.GetProperty("snapshot");
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("session").GetProperty("watchSessionId").ValueKind);
        var sample = snapshot.GetProperty("samples")[0];
        Assert.Equal("***", sample.GetProperty("rawText").GetString());
        Assert.Equal("***", sample.GetProperty("text").GetString());
        Assert.DoesNotContain("10.20.30.40", sample.GetProperty("error").GetString() ?? "");
        Assert.DoesNotContain("192.168.1.9", sample.GetProperty("archiveError").GetString() ?? "");
        Assert.DoesNotContain("fe80", sample.GetProperty("pushError").GetString() ?? "");
        Assert.DoesNotContain("secret-raw-code", body);
        Assert.DoesNotContain("secret-text-payload", body);

        var closed = await client.DeleteAsync($"/api/tags/{_site.TagA}/diagnostics/session?sessionId={watchId}");
        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
    }

    [Fact]
    public async Task Diagnostics_requires_authenticated_viewer_and_does_not_create_session_when_denied()
    {
        using var anonymous = _site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/tags/{_site.TagA}/diagnostics")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"/api/tags/{_site.TagA}/diagnostics/session", null)).StatusCode);
        Assert.False(Diagnostics.HasActiveSessions);
    }
}