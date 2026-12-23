using System.Security.Cryptography;
using System.Text.Json;
using Scada.Core.Licensing;

namespace Scada.Core.Tests;

/// <summary>B2-04 厂商离线签发台账：申请与响应关联、不存完整激活码、重复申请查询与损坏行处理。</summary>
public sealed class LicenseIssuanceLedgerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-ledger-" + Guid.NewGuid().ToString("N"));

    public LicenseIssuanceLedgerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void RecordAssociatesRequestWithResponseDigestOnly()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = new LicensePayload
        {
            KeyId = "k1", LicenseId = "SC-20261222", Customer = "客户甲", MachineId = "abcde-12345",
            IssuedAt = 1_800_000_000, ExpiresAt = 1_802_000_000, MaxDevices = 10, MaxTags = 500, Features = [LicenseFeatures.Ha]
        };
        var code = LicenseToken.Create(payload, key);
        var request = LicenseRenewalRequest.Sign(new LicenseRenewalRequest
        {
            RequestId = "LR-0001", Purpose = LicenseRenewalPurpose.MachineReplacement, SiteName = "一车间",
            MachineId = "NEWPC-00002", PreviousMachineId = "OLDPC-00001", LicenseId = "SC-OLD",
            Devices = 8, Tags = 420, RequestedAt = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)
        });

        var record = LicenseIssuanceLedger.FromRequest(request, payload, code, DateTimeOffset.FromUnixTimeSeconds(1_800_000_100));
        Assert.Equal("LR-0001", record.RequestId);
        Assert.Equal("MachineReplacement", record.Purpose);
        Assert.Equal(request.Checksum, record.RequestChecksum);
        Assert.Equal("客户甲", record.Customer);
        Assert.Equal("SC-20261222", record.LicenseId);
        Assert.Equal("ABCDE12345", record.MachineId);
        Assert.Equal("OLDPC00001", record.PreviousMachineId);
        Assert.Equal(10, record.MaxDevices);
        Assert.Equal(500, record.MaxTags);
        Assert.Equal([LicenseFeatures.Ha], record.Features);
        Assert.False(record.RecoveryDrill);
        Assert.Equal(LicenseIssuanceLedger.Sha256OfResponse(code), record.ResponseSha256);
        Assert.Equal(64, record.ResponseSha256.Length);
        Assert.NotEqual(code, record.ResponseSha256);
        Assert.False(JsonSerializer.Serialize(record).Contains(code, StringComparison.Ordinal));

        var drill = LicenseIssuanceLedger.FromRequest(request with { Purpose = LicenseRenewalPurpose.RecoveryDrill },
            payload with { RecoveryDrill = true }, code, DateTimeOffset.FromUnixTimeSeconds(1_800_000_200));
        Assert.True(drill.RecoveryDrill);
        Assert.Equal("RecoveryDrill", drill.Purpose);
    }

    [Fact]
    public void AppendReadAndFindByRequestRoundTrip()
    {
        var path = Path.Combine(_root, "nested", "ledger.jsonl");
        Assert.Empty(LicenseIssuanceLedger.Read(path));
        Assert.Null(LicenseIssuanceLedger.FindByRequest(path, "LR-0001"));

        var first = Sample("LR-0001", "SC-1");
        var second = Sample("LR-0002", "SC-2");
        LicenseIssuanceLedger.Append(path, first);
        LicenseIssuanceLedger.Append(path, second);
        LicenseIssuanceLedger.Append(path, Sample("", "SC-3"));

        var records = LicenseIssuanceLedger.Read(path);
        Assert.Equal(3, records.Count);
        Assert.Equal(("LR-0001", "SC-1"), (records[0].RequestId, records[0].LicenseId));
        Assert.Equal(("LR-0002", "SC-2"), (records[1].RequestId, records[1].LicenseId));
        var found = LicenseIssuanceLedger.FindByRequest(path, "LR-0002");
        Assert.NotNull(found);
        Assert.Equal("SC-2", found!.LicenseId);
        Assert.Null(LicenseIssuanceLedger.FindByRequest(path, "LR-9999"));
        Assert.Null(LicenseIssuanceLedger.FindByRequest(path, ""));

        // 文件损坏行必须报错而不是静默跳过，避免台账悄悄丢记录。
        var broken = Path.Combine(_root, "broken.jsonl");
        File.WriteAllText(broken, "{not-json}\n");
        Assert.Throws<InvalidDataException>(() => LicenseIssuanceLedger.Read(broken));
    }

    private static LicenseIssuanceRecord Sample(string requestId, string licenseId) => new(
        requestId, "Renewal", "ABCD1234", "客户", licenseId, "MACHINE-1", "", DateTimeOffset.FromUnixTimeSeconds(1_800_000_000),
        DateTimeOffset.FromUnixTimeSeconds(1_802_000_000), 10, 100, ["ha"], false, new string('a', 64), DateTimeOffset.FromUnixTimeSeconds(1_800_000_100));
}
