using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Data;
using Scada.Engine.Replay;

namespace Scada.Server.Tests;

public sealed class ReplayApiTests : IAsyncLifetime
{
    private ProjectAcceptanceSite _site = null!;

    public async Task InitializeAsync()
    {
        _site = new ProjectAcceptanceSite();
        await _site.InitializeAsync();
    }

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task RecorderExport_RequiresConfigurationPermission_AndReturnsSanitizedReplayPackage()
    {
        using (var anonymous = _site.CreateClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/replay/recorder")).StatusCode);
        var operatorClient = await _site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/replay/recorder")).StatusCode);

        var admin = await _site.ClientAsync("admin");
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/replay/recorder");
        Assert.True(status.TryGetProperty("maxSamples", out _));
        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        var recorder = _site.Services.GetRequiredService<ReplayTraceRecorder>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (var i = 0; i < 3; i++)
            bus.Publish(new TagValue(_site.TagA, 42.5 + i, TagQuality.Good, now + i * 100, now + i * 100, Source: "device:test", Sequence: i + 1));
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (utcNow() < deadline && recorder.BufferedSamples < 3) await Task.Delay(20);
        Assert.True(recorder.BufferedSamples >= 3);

        string deviceName;
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
            deviceName = await db.Devices.Where(x => x.Id == _site.DeviceA).Select(x => x.Name).FirstAsync();

        var response = await admin.PostAsJsonAsync("/api/replay/captures", new
        {
            fromTs = now - 1000, toTs = now + 5000, timeShiftMs = 3_600_000, sensitiveTerms = new[] { deviceName }
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(".scadareplay", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName ?? "x.scadareplay");
        var package = ReplayPackageCodec.Deserialize(text);
        Assert.Equal(ReplayFormat.KindFieldCapture, package.Manifest.Kind);
        Assert.True(package.Manifest.Redacted);
        Assert.Equal(3_600_000, package.Manifest.TimeShiftMs);
        Assert.Contains(package.Samples, x => x.TagId == _site.TagA && x.Value >= 42.5);
        Assert.DoesNotContain(deviceName, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ReplayFormat.Version, package.Manifest.FormatVersion);
        Assert.True(package.Manifest.ContentSha256.Length == 64);
    }

    private static DateTime utcNow() => DateTime.UtcNow;
}
