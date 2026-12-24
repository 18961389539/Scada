using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Server.Auth;

/// <summary>证书与网关 ID 的绑定记录。Active 与 Pending 支持双阶段提前轮换。</summary>
public sealed class GatewayCertificateBinding
{
    public int GatewayId { get; set; }
    public string Thumbprint { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Subject { get; set; } = "";
    public DateTime NotAfter { get; set; }
    public long IssuedVersion { get; set; }
    public string? PendingThumbprint { get; set; }
    public string? PendingSerialNumber { get; set; }
    public string? PendingSubject { get; set; }
    public DateTime? PendingNotAfter { get; set; }
    public long PendingIssuedVersion { get; set; }
    public long PendingExpiresTs { get; set; }

    public bool MatchesActive(X509Certificate2 cert) =>
        string.Equals(Thumbprint, cert.Thumbprint, StringComparison.OrdinalIgnoreCase)
        && string.Equals(SerialNumber, cert.SerialNumber, StringComparison.OrdinalIgnoreCase);
}

/// <summary>不可变的信任库快照；认证热路径只读内存，不做文件 IO。</summary>
public sealed record GatewayMtlsSnapshot(
    int RevocationVersion,
    IReadOnlyDictionary<int, GatewayCertificateBinding> Gateways,
    IReadOnlySet<string> RevokedThumbprints,
    IReadOnlySet<string> RevokedSerials,
    string Source)
{
    public static GatewayMtlsSnapshot Empty(string source) => new(0,
        new Dictionary<int, GatewayCertificateBinding>(),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase), source);
}

/// <summary>
/// 网关客户端证书信任库：绑定证书指纹、网关编号、签发版本、吊销版本号与吊销列表。
/// 以原子替换的 JSON 文件持久化，避免为证书管理新增数据库迁移；后台定时刷新，主备需共享该文件目录。
/// </summary>
public sealed class GatewayMtlsTrustStore(
    IOptions<GatewaySettings> settings,
    IOptions<ScadaSettings> scada,
    ILogger<GatewayMtlsTrustStore>? logger = null,
    TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private GatewayMtlsSnapshot _snapshot = GatewayMtlsSnapshot.Empty("empty");
    private (long TrustTicks, long TrustLength, long CrlTicks, long CrlLength) _signature;

    public string TrustPath { get; } = !string.IsNullOrWhiteSpace(settings.Value.MtlsTrustPath)
        ? Path.GetFullPath(settings.Value.MtlsTrustPath)
        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scada.Value.ConfigDbPath))!, "gateway-mtls.json");

    public string? CrlPath => string.IsNullOrWhiteSpace(settings.Value.RevocationListPath)
        ? null : Path.GetFullPath(settings.Value.RevocationListPath);

    public GatewayMtlsSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>配置中的吊销版本号与信任库版本号取较大值，确保紧急吊销开关一步生效。</summary>
    public int EffectiveRevocationVersion => Math.Max(settings.Value.RevocationVersion, Snapshot.RevocationVersion);

    public GatewayMtlsTrustStore() : this(
        Microsoft.Extensions.Options.Options.Create(new GatewaySettings()),
        Microsoft.Extensions.Options.Options.Create(new ScadaSettings())) { }

    /// <summary>按文件签名刷新快照；文件未变化时不读盘，适合定时轮询。</summary>
    public void Refresh()
    {
        var trust = FileSignature(TrustPath);
        var crl = CrlPath is { } path ? FileSignature(path) : default;
        var next = (trust.Ticks, trust.Length, crl.Ticks, crl.Length);
        if (next.Equals(_signature)) return;
        _signature = next;
        try
        {
            var doc = ReadDocument(TrustPath);
            var revokedThumbprints = new HashSet<string>(doc.RevokedThumbprints, StringComparer.OrdinalIgnoreCase);
            var revokedSerials = new HashSet<string>(doc.RevokedSerials, StringComparer.OrdinalIgnoreCase);
            var version = doc.RevocationVersion;
            if (CrlPath is { } crlPath && File.Exists(crlPath))
            {
                var crlDoc = ReadDocument(crlPath);
                revokedThumbprints.UnionWith(crlDoc.RevokedThumbprints);
                revokedSerials.UnionWith(crlDoc.RevokedSerials);
                version = Math.Max(version, crlDoc.RevocationVersion);
            }
            var gateways = new Dictionary<int, GatewayCertificateBinding>();
            foreach (var item in doc.Gateways)
                if (item.GatewayId > 0 && !string.IsNullOrWhiteSpace(item.Thumbprint))
                    gateways[item.GatewayId] = item;
            Volatile.Write(ref _snapshot, new GatewayMtlsSnapshot(version, gateways, revokedThumbprints, revokedSerials, TrustPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger?.LogWarning(ex, "网关 mTLS 信任库读取失败，保持上一份快照：{Path}", TrustPath);
        }
    }

    public bool IsRevoked(X509Certificate2 cert, GatewayMtlsSnapshot? snapshot = null)
    {
        var current = snapshot ?? Snapshot;
        return current.RevokedThumbprints.Contains(cert.Thumbprint)
            || current.RevokedSerials.Contains(cert.SerialNumber);
    }

    /// <summary>业务入口复核：认证后到业务处理之间若证书被吊销，仍然拒绝。</summary>
    public bool IsAuthorizedStamp(int gatewayId, string keyStamp)
    {
        if (!keyStamp.StartsWith("cert:", StringComparison.Ordinal)) return false;
        Refresh();
        var thumbprint = keyStamp[5..];
        var snapshot = Snapshot;
        if (snapshot.RevokedThumbprints.Contains(thumbprint)) return false;
        if (!snapshot.Gateways.TryGetValue(gatewayId, out var binding)) return false;
        var version = EffectiveRevocationVersion;
        if (binding.IssuedVersion < version) return false;
        return string.Equals(binding.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase);
    }

    public Task BindCertificateAsync(int gatewayId, X509Certificate2 cert, CancellationToken ct) =>
        MutateAsync(doc =>
        {
            if (doc.Gateways.FirstOrDefault(x => x.GatewayId == gatewayId) is { } existing)
            {
                // 把被替换的旧证书写入吊销列表，避免旧证书在链未过期时继续被使用。
                AddRevoked(doc, existing.Thumbprint, existing.SerialNumber);
                if (existing.PendingThumbprint is { } pending)
                    AddRevoked(doc, pending, existing.PendingSerialNumber ?? "");
            }
            doc.Gateways.RemoveAll(x => x.GatewayId == gatewayId);
            doc.Gateways.Add(BindingOf(gatewayId, cert, doc.RevocationVersion));
            return $"绑定网关 #{gatewayId} 客户端证书（指纹 {cert.Thumbprint}）";
        }, ct);

    public Task StageRotationAsync(int gatewayId, X509Certificate2 cert, CancellationToken ct) =>
        MutateAsync(doc =>
        {
            var binding = doc.Gateways.FirstOrDefault(x => x.GatewayId == gatewayId)
                ?? throw new InvalidOperationException($"网关 #{gatewayId} 尚未绑定客户端证书");
            if (binding.MatchesActive(cert)) throw new InvalidOperationException("新证书与当前生效证书相同");
            var grace = TimeSpan.FromSeconds(Math.Clamp(settings.Value.CertRotationGraceSeconds, 60, 30 * 86400));
            var now = _clock.GetUtcNow();
            binding.PendingThumbprint = cert.Thumbprint;
            binding.PendingSerialNumber = cert.SerialNumber;
            binding.PendingSubject = cert.Subject;
            binding.PendingNotAfter = cert.NotAfter;
            binding.PendingIssuedVersion = doc.RevocationVersion;
            binding.PendingExpiresTs = (now + grace).ToUnixTimeMilliseconds();
            return $"为网关 #{gatewayId} 登记提前轮换证书（指纹 {cert.Thumbprint}，宽限至 {now + grace:u}）";
        }, ct);

    public Task CancelRotationAsync(int gatewayId, CancellationToken ct) =>
        MutateAsync(doc =>
        {
            var binding = doc.Gateways.FirstOrDefault(x => x.GatewayId == gatewayId)
                ?? throw new InvalidOperationException($"网关 #{gatewayId} 尚未绑定客户端证书");
            if (binding.PendingThumbprint is null) throw new InvalidOperationException($"网关 #{gatewayId} 没有进行中的证书轮换");
            binding.PendingThumbprint = null; binding.PendingSerialNumber = null;
            binding.PendingSubject = null; binding.PendingNotAfter = null; binding.PendingIssuedVersion = 0; binding.PendingExpiresTs = 0;
            return $"取消网关 #{gatewayId} 的证书轮换";
        }, ct);

    public Task PromotePendingAsync(int gatewayId, string? expectedThumbprint = null, CancellationToken ct = default) =>
        MutateAsync(doc =>
        {
            var binding = doc.Gateways.FirstOrDefault(x => x.GatewayId == gatewayId)
                ?? throw new InvalidOperationException($"网关 #{gatewayId} 尚未绑定客户端证书");
            if (binding.PendingThumbprint is null) throw new InvalidOperationException($"网关 #{gatewayId} 没有待生效证书");
            if (expectedThumbprint is not null && !string.Equals(binding.PendingThumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase))
                return null;
            AddRevoked(doc, binding.Thumbprint, binding.SerialNumber);
            binding.Thumbprint = binding.PendingThumbprint;
            binding.SerialNumber = binding.PendingSerialNumber ?? "";
            binding.Subject = binding.PendingSubject ?? binding.Subject;
            binding.NotAfter = binding.PendingNotAfter ?? binding.NotAfter;
            binding.IssuedVersion = binding.PendingIssuedVersion;
            binding.PendingThumbprint = null; binding.PendingSerialNumber = null;
            binding.PendingSubject = null; binding.PendingNotAfter = null; binding.PendingIssuedVersion = 0; binding.PendingExpiresTs = 0;
            return $"网关 #{gatewayId} 证书轮换转正（指纹 {binding.Thumbprint}）";
        }, ct);

    /// <summary>吊销网关证书：吊销版本递增 + 指纹/序列号进列表，旧证书立即失效。</summary>
    public Task RevokeAsync(int gatewayId, CancellationToken ct) =>
        MutateAsync(doc =>
        {
            var binding = doc.Gateways.FirstOrDefault(x => x.GatewayId == gatewayId);
            doc.RevocationVersion++;
            if (binding is not null)
            {
                AddRevoked(doc, binding.Thumbprint, binding.SerialNumber);
                if (binding.PendingThumbprint is { } pending)
                    AddRevoked(doc, pending, binding.PendingSerialNumber ?? "");
                doc.Gateways.Remove(binding);
            }
            return $"吊销网关 #{gatewayId} 客户端证书，吊销版本升至 {doc.RevocationVersion}";
        }, ct);

    public Task SetRevocationVersionAsync(int version, CancellationToken ct) =>
        MutateAsync(doc =>
        {
            if (version <= doc.RevocationVersion) throw new InvalidOperationException($"吊销版本号不能小于当前值 {doc.RevocationVersion}");
            doc.RevocationVersion = version;
            return $"吊销版本升至 {version}";
        }, ct);

    private async Task MutateAsync(Func<GatewayMtlsDocument, string?> mutate, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var doc = ReadDocument(TrustPath);
            var audit = mutate(doc);
            if (audit is null) return;
            doc.UpdatedTs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            var temp = TrustPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(doc, Json), new UTF8Encoding(false), ct);
                File.Move(temp, TrustPath, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            _signature = default;
            Refresh();
            logger?.LogInformation("网关 mTLS 信任库更新：{Change}", audit);
        }
        finally { _lock.Release(); }
    }

    private static GatewayMtlsDocument ReadDocument(string path)
    {
        if (!File.Exists(path)) return new GatewayMtlsDocument();
        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return new GatewayMtlsDocument();
        return JsonSerializer.Deserialize<GatewayMtlsDocument>(text, Json) ?? new GatewayMtlsDocument();
    }

    private static (long Ticks, long Length) FileSignature(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    private static GatewayCertificateBinding BindingOf(int gatewayId, X509Certificate2 cert, int version) =>
        new()
        {
            GatewayId = gatewayId,
            Thumbprint = cert.Thumbprint ?? "",
            SerialNumber = cert.SerialNumber ?? "",
            Subject = cert.Subject ?? "",
            NotAfter = cert.NotAfter,
            IssuedVersion = version
        };

    private static void AddRevoked(GatewayMtlsDocument doc, string? thumbprint, string? serial)
    {
        if (!string.IsNullOrWhiteSpace(thumbprint)) doc.RevokedThumbprints.Add(thumbprint);
        if (!string.IsNullOrWhiteSpace(serial)) doc.RevokedSerials.Add(serial);
    }

    private sealed class GatewayMtlsDocument
    {
        public int RevocationVersion { get; set; }
        public long UpdatedTs { get; set; }
        public List<GatewayCertificateBinding> Gateways { get; set; } = [];
        public List<string> RevokedThumbprints { get; set; } = [];
        public List<string> RevokedSerials { get; set; } = [];
    }
}
