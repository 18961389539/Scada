using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Server.Licensing;
using Scada.Server.Middleware;
using Scada.Server.Startup;

namespace Scada.Server.Tests;

/// <summary>
/// P0-6 平台能力矩阵：Windows 专属能力结构化标注、PlatformNotSupportedException 结构化错误、
/// 跨平台机器指纹稳定；本用例在 Windows 与 Linux CI 均可运行。
/// </summary>
public sealed class LinuxPlatformCapabilityTests
{
    [Fact]
    public void ProtocolCapabilitiesMatchCurrentOperatingSystem()
    {
        var snapshot = PlatformCapabilities.Snapshot();
        var windows = OperatingSystem.IsWindows();
        var opcDa = Assert.Single(snapshot.Capabilities, x => x.Protocol == "OpcDa");
        Assert.Equal(windows, opcDa.Supported);
        if (!windows) Assert.Contains("Windows", opcDa.Reason);
        Assert.All(snapshot.Capabilities.Where(x => x.Protocol is "ModbusTcp" or "OpcUa" or "S7" or "Iec104"),
            x => Assert.True(x.Supported));
    }

    [Fact]
    public void MachineFingerprintIsStableAndNonEmpty()
    {
        var first = MachineFingerprint.Compute();
        var second = MachineFingerprint.Compute();
        Assert.False(string.IsNullOrWhiteSpace(first));
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task PlatformNotSupportedReturnsStructured501ProblemDetails()
    {
        var handler = new UnhandledExceptionHandler(NullLogger<UnhandledExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/devices/opc-da/probe";
        context.Response.Body = new MemoryStream();

        var handled = await handler.TryHandleAsync(context,
            new PlatformNotSupportedException("OPC DA 依赖 Windows COM 自动化，Linux 不支持"), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status501NotImplemented, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("platform_not_supported", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(501, body.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task CapabilityEndpointIsAnonymousAndMatchesSnapshot()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            var root = Path.Combine(Path.GetTempPath(), "scada-cap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            builder.UseSetting("Scada:ConfigDbPath", Path.Combine(root, "config.db"));
            builder.UseSetting("Scada:RuntimeDbPath", Path.Combine(root, "runtime.db"));
            builder.UseSetting("Scada:HistoryRoot", Path.Combine(root, "history"));
            builder.UseSetting("Scada:BackupRoot", Path.Combine(root, "backups"));
            builder.UseSetting("Scada:SeedDemoData", "false");
            builder.UseSetting("Scada:RequirePasswordChangeOnFirstLogin", "false");
            builder.UseSetting("Jwt:Key", "platform-capability-tests-signing-key-0123456789");
        });
        try
        {
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/platform/capabilities");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<PlatformCapabilitiesSnapshot>();
            Assert.NotNull(body);
            Assert.Equal(PlatformCapabilities.Snapshot().Capabilities.Count, body.Capabilities.Count);
        }
        finally
        {
            await factory.DisposeAsync();
        }
    }
}
