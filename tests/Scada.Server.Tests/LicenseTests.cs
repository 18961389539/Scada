using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Licensing;
using Scada.Core.Options;
using Scada.Server.Licensing;

namespace Scada.Server.Tests;

public sealed class LicenseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-license-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _publicKeyPem;

    public LicenseTests()
    {
        Directory.CreateDirectory(_root);
        _publicKeyPem = _signingKey.ExportSubjectPublicKeyInfoPem();
    }

    public void Dispose()
    {
        _signingKey.Dispose();
        TestSqlite.TryDeleteDirectory(_root);
    }

    [Fact]
    public void Token_RoundTrips_Payload()
    {
        var payload = Payload(expiresInDays: 30, machineId: "ABCDE-FGHIJ");
        var code = LicenseToken.Create(payload, _signingKey);

        var parsed = LicenseToken.Parse(code, _signingKey);

        Assert.True(parsed.Valid);
        Assert.Equal(payload.LicenseId, parsed.Payload!.LicenseId);
        Assert.Equal(payload.Customer, parsed.Payload.Customer);
        Assert.Equal(payload.MachineId, parsed.Payload.MachineId);
        Assert.Equal(payload.MaxDevices, parsed.Payload.MaxDevices);
    }

    [Fact]
    public void Token_Rejects_Tampered_Payload()
    {
        var code = LicenseToken.Create(Payload(expiresInDays: 30, machineId: "ABCDE-FGHIJ"), _signingKey);
        var parts = code.Split('.');
        var tampered = parts[1][..^2] + (parts[1][^2] == 'A' ? "BB" : "AA");
        var modified = $"{parts[0]}.{tampered}.{parts[2]}";

        var parsed = LicenseToken.Parse(modified, _signingKey);

        Assert.False(parsed.Valid);
        Assert.Contains("签名", parsed.Error);
    }

    [Fact]
    public void Token_Rejects_Code_Signed_By_Another_Key()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var code = LicenseToken.Create(Payload(expiresInDays: 30, machineId: "ABCDE-FGHIJ"), other);

        Assert.False(LicenseToken.Parse(code, _signingKey).Valid);
    }

    [Fact]
    public void Service_Starts_In_Trial_For_365_Days()
    {
        var service = Create(new MutableTimeProvider(DateTimeOffset.UtcNow));

        Assert.Equal(LicenseStatus.Trial, service.Current.Status);
        Assert.Equal(365, service.Current.TrialDays);
        Assert.False(service.Current.Blocked);
        Assert.InRange(service.Current.DaysRemaining, 364, 365);
    }

    [Fact]
    public void Service_Expires_After_Trial()
    {
        var start = DateTimeOffset.UtcNow;
        _ = Create(new MutableTimeProvider(start));

        var later = Create(new MutableTimeProvider(start.AddDays(366)));

        Assert.Equal(LicenseStatus.Expired, later.Current.Status);
        Assert.True(later.Current.Blocked);
    }

    [Fact]
    public void Service_Detects_Clock_Rollback()
    {
        var start = DateTimeOffset.UtcNow;
        _ = Create(new MutableTimeProvider(start));

        var rolledBack = Create(new MutableTimeProvider(start.AddHours(-2)));

        Assert.Equal(LicenseStatus.Tampered, rolledBack.Current.Status);
        Assert.True(rolledBack.Current.Blocked);
    }

    [Fact]
    public void Service_Activates_Valid_License()
    {
        // 到期时间与注入时钟取自同一时刻，避免 UtcNow 在两次读取之间跨 tick 导致剩余天数向上取整成 11。
        var now = DateTimeOffset.UtcNow;
        var service = Create(new MutableTimeProvider(now));
        var payload = Payload(expiresInDays: 10, machineId: service.Current.MachineId) with { ExpiresAt = now.AddDays(10).ToUnixTimeSeconds() };
        var code = LicenseToken.Create(payload, _signingKey);

        var (ok, error) = service.Activate(code);

        Assert.True(ok, error);
        Assert.Equal(LicenseStatus.ExpiringSoon, service.Current.Status);
        Assert.Equal("SC-TEST", service.Current.LicenseId);
        Assert.Equal(10, service.Current.DaysRemaining);
        Assert.False(service.Current.Blocked);
    }

    [Fact]
    public void Service_Rejects_Activation_For_Other_Machine()
    {
        var service = Create(new MutableTimeProvider(DateTimeOffset.UtcNow));
        var code = LicenseToken.Create(Payload(expiresInDays: 30, machineId: "OTHER-MACHINE"), _signingKey);

        var (ok, error) = service.Activate(code);

        Assert.False(ok);
        Assert.Contains("不属于本机", error);
        Assert.Equal(LicenseStatus.Trial, service.Current.Status);
    }

    [Fact]
    public void Service_Rejects_Expired_Activation()
    {
        var service = Create(new MutableTimeProvider(DateTimeOffset.UtcNow));
        var code = LicenseToken.Create(Payload(expiresInDays: -1, machineId: service.Current.MachineId), _signingKey);

        var (ok, error) = service.Activate(code);

        Assert.False(ok);
        Assert.Contains("已过期", error);
    }

    [Fact]
    public void Trial_Includes_CSharp_Scripts()
    {
        var service = Create(new MutableTimeProvider(DateTimeOffset.UtcNow));
        Assert.Equal(LicenseStatus.Trial, service.Current.Status);
        Assert.Contains(LicenseFeatures.CSharpScripts, service.Current.Features);
    }

    [Fact]
    public void Service_Reports_Device_And_Tag_Limits()
    {
        var service = Create(new MutableTimeProvider(DateTimeOffset.UtcNow));
        var payload = Payload(expiresInDays: 30, machineId: service.Current.MachineId) with { MaxDevices = 50, MaxTags = 800 };
        var code = LicenseToken.Create(payload, _signingKey);

        Assert.True(service.Activate(code).Ok);
        Assert.Equal(50, service.Current.MaxDevices);
        Assert.Equal(800, service.Current.MaxTags);
        Assert.Contains(LicenseFeatures.Ha, service.Current.Features);
    }

    [Fact]
    public async Task Expired_License_Blocks_Mcp_Before_Tool_Execution()
    {
        var start = DateTimeOffset.UtcNow;
        using var initial = Create(new MutableTimeProvider(start));
        using var expired = Create(new MutableTimeProvider(start.AddDays(366)));
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Path = Scada.Server.Mcp.McpEndpoints.Path;
        http.Request.Method = "POST";
        http.Response.Body = new MemoryStream();
        var called = false;
        var gate = new LicenseGateMiddleware(_ => { called = true; return Task.CompletedTask; });

        await gate.InvokeAsync(http, expired);

        Assert.False(called);
        Assert.Equal(403, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        using var json = await System.Text.Json.JsonDocument.ParseAsync(http.Response.Body);
        Assert.Equal("license_blocked", json.RootElement.GetProperty("code").GetString());
    }

    private LicenseService Create(TimeProvider time) =>
        new(
            Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(_root, "config.db") }),
            Options.Create(new LicenseOptions { PublicKey = _publicKeyPem }),
            NullLogger<LicenseService>.Instance,
            time);

    private static LicensePayload Payload(int expiresInDays, string machineId) => new()
    {
        KeyId = "test",
        LicenseId = "SC-TEST",
        Customer = "测试客户",
        MachineId = machineId,
        IssuedAt = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds(),
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(expiresInDays).ToUnixTimeSeconds(),
        MaxDevices = 100,
        MaxTags = 1000,
        Features = [LicenseFeatures.Ha]
    };

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}