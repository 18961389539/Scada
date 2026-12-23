using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scada.Core.Licensing;

/// <summary>
/// 厂商离线签发台账中的一条记录：保存申请与响应的关联（不含完整激活码，只留响应摘要），
/// 供续期/换机对账、避免同一申请重复签发。
/// </summary>
public sealed record LicenseIssuanceRecord(
    string RequestId,
    string Purpose,
    string RequestChecksum,
    string Customer,
    string LicenseId,
    string MachineId,
    string PreviousMachineId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    int MaxDevices,
    int MaxTags,
    string[] Features,
    bool RecoveryDrill,
    string ResponseSha256,
    DateTimeOffset RecordedAt);

/// <summary>
/// 厂商签发台账（JSONL 追加文件）：一行一条签发记录。工具侧离线追加与查询；
/// 响应摘要只存激活码的 SHA-256，避免台账文件泄露可用激活码。
/// </summary>
public static class LicenseIssuanceLedger
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string Sha256OfResponse(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim()))).ToLowerInvariant();

    public static LicenseIssuanceRecord Create(
        string? requestId,
        string purpose,
        string requestChecksum,
        LicensePayload payload,
        string activationCode,
        DateTimeOffset recordedAt)
    {
        return new LicenseIssuanceRecord(
            (requestId ?? "").Trim(),
            string.IsNullOrWhiteSpace(purpose) ? "Direct" : purpose.Trim(),
            (requestChecksum ?? "").Trim(),
            payload.Customer ?? "",
            payload.LicenseId ?? "",
            LicenseEvaluation.NormalizeMachineId(payload.MachineId ?? "").ToUpperInvariant(),
            "",
            DateTimeOffset.FromUnixTimeSeconds(payload.IssuedAt),
            DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt),
            payload.MaxDevices,
            payload.MaxTags,
            payload.Features ?? [],
            payload.RecoveryDrill,
            Sha256OfResponse(activationCode),
            recordedAt);
    }

    /// <summary>由续期/换机申请与签发结果构造台账记录（保留原机器码与申请校验码关联）。</summary>
    public static LicenseIssuanceRecord FromRequest(
        LicenseRenewalRequest request,
        LicensePayload payload,
        string activationCode,
        DateTimeOffset recordedAt)
    {
        var record = Create(request.RequestId, request.Purpose.ToString(), request.Checksum, payload, activationCode, recordedAt);
        return record with
        {
            PreviousMachineId = LicenseEvaluation.NormalizeMachineId(request.PreviousMachineId ?? "").ToUpperInvariant()
        };
    }

    public static void Append(string path, LicenseIssuanceRecord record)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.AppendAllText(path, JsonSerializer.Serialize(record, Json) + "\n", Utf8NoBom);
    }

    public static IReadOnlyList<LicenseIssuanceRecord> Read(string path)
    {
        if (!File.Exists(path)) return [];
        var records = new List<LicenseIssuanceRecord>();
        var lineNumber = 0;
        foreach (var line in File.ReadLines(path))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            LicenseIssuanceRecord? record;
            try { record = JsonSerializer.Deserialize<LicenseIssuanceRecord>(line, Json); }
            catch (JsonException ex) { throw new InvalidDataException($"签发台账第 {lineNumber} 行无法解析：{ex.Message}"); }
            if (record is null) throw new InvalidDataException($"签发台账第 {lineNumber} 行为空记录");
            records.Add(record);
        }
        return records;
    }

    /// <summary>按申请编号查找已签发记录（用于阻止同一申请重复签发）；未找到返回 null。</summary>
    public static LicenseIssuanceRecord? FindByRequest(string path, string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return null;
        return Read(path).FirstOrDefault(record => string.Equals(record.RequestId, requestId.Trim(), StringComparison.Ordinal));
    }
}
