using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Server.Services;

/// <summary>
/// 网关发布包与远程升级/回退操作的文件存储。发布包按 SHA-256 命名内容，元数据与操作队列原子替换落盘；
/// 不新增数据库迁移，主备共享同一配置目录时也能看到相同发布包与操作记录。
/// </summary>
public sealed class GatewayReleaseStore
{
    private static readonly JsonSerializerOptions Json = new(GatewayProtocol.Json) { WriteIndented = false };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock;
    private readonly TimeSpan _operationTimeout;

    public string Root { get; }
    public long MaxPackageBytes { get; }

    public GatewayReleaseStore(string root, TimeSpan operationTimeout, long maxPackageBytes = 512L * 1024 * 1024, TimeProvider? clock = null)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) throw new ArgumentException("网关发布包目录须为绝对路径");
        Root = Path.GetFullPath(root);
        _operationTimeout = operationTimeout <= TimeSpan.Zero ? throw new ArgumentOutOfRangeException(nameof(operationTimeout)) : operationTimeout;
        MaxPackageBytes = maxPackageBytes is >= 1024 * 1024 and <= 2L * 1024 * 1024 * 1024
            ? maxPackageBytes : throw new ArgumentOutOfRangeException(nameof(maxPackageBytes));
        _clock = clock ?? TimeProvider.System;
    }

    public GatewayReleaseStore(GatewaySettings settings, ScadaSettings scada, TimeProvider? clock = null)
        : this(ResolveRoot(settings, scada), TimeSpan.FromSeconds(settings.ReleaseOperationTimeoutSeconds), settings.MaxReleasePackageBytes, clock)
    { }

    private static string ResolveRoot(GatewaySettings settings, ScadaSettings scada)
    {
        if (!string.IsNullOrWhiteSpace(settings.ReleaseStorePath)) return Path.GetFullPath(settings.ReleaseStorePath);
        var configPath = Path.GetFullPath(scada.ConfigDbPath);
        return Path.Combine(Path.GetDirectoryName(configPath)!, "gateway-releases");
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();
    private string PackagesRoot => Path.Combine(Root, "packages");
    private string OperationsPath => Path.Combine(Root, "operations.json");

    public string PackageFilePath(string releaseId)
    {
        ValidateId(releaseId);
        return Path.Combine(PackagesRoot, releaseId + ".zip");
    }

    public async Task<GatewayReleasePackageInfo> SavePackageAsync(Stream input, string version, string expectedSha256,
        string uploadedBy, CancellationToken ct)
    {
        version = ValidateVersion(version);
        expectedSha256 = ValidateSha256(expectedSha256);
        uploadedBy = string.IsNullOrWhiteSpace(uploadedBy) ? "unknown" : uploadedBy.Trim()[..Math.Min(100, uploadedBy.Trim().Length)];
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(PackagesRoot);
        var final = PackageFilePath(id);
        var temp = final + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string actualSha;
        long total = 0;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxPackageBytes) throw new GatewayRequestException(413, "网关发布包超过大小限制");
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await output.FlushAsync(ct);
            }
            actualSha = Convert.ToHexString(sha.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualSha), Convert.FromHexString(expectedSha256)))
                throw new GatewayRequestException(400, "发布包 SHA-256 与声明不一致", "gateway.release_checksum_mismatch");
            var fileCount = ValidatePackageArchive(temp);
            var info = new GatewayReleasePackageInfo(id, version, actualSha, total, "Scada.Gateway", Now, uploadedBy, fileCount);
            await File.WriteAllBytesAsync(MetadataPath(id), JsonSerializer.SerializeToUtf8Bytes(info, Json), ct);
            File.Move(temp, final);
            return info;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public async Task<IReadOnlyList<GatewayReleasePackageInfo>> ListPackagesAsync(CancellationToken ct)
    {
        if (!Directory.Exists(PackagesRoot)) return [];
        var result = new List<GatewayReleasePackageInfo>();
        foreach (var path in Directory.EnumerateFiles(PackagesRoot, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = JsonSerializer.Deserialize<GatewayReleasePackageInfo>(await File.ReadAllBytesAsync(path, ct), Json);
                if (info is not null && File.Exists(PackageFilePath(info.Id))) result.Add(info);
            }
            catch (Exception ex) when (ex is IOException or JsonException or GatewayRequestException) { /* 损坏元数据不阻塞列表 */ }
        }
        return result.OrderByDescending(x => x.UploadedTs).ToArray();
    }

    public async Task<GatewayReleasePackageInfo?> GetPackageAsync(string id, CancellationToken ct)
    {
        ValidateId(id);
        var path = MetadataPath(id);
        if (!File.Exists(path) || !File.Exists(PackageFilePath(id))) return null;
        try
        {
            return JsonSerializer.Deserialize<GatewayReleasePackageInfo>(await File.ReadAllBytesAsync(path, ct), Json);
        }
        catch (JsonException) { return null; }
    }

    public async Task<GatewayReleaseOperationInfo> CreateOperationAsync(int gatewayId, string kind, string targetVersion,
        GatewayReleasePackageInfo? package, string? fromVersion, bool rollbackOnFailure, string requestedBy, CancellationToken ct)
    {
        if (gatewayId < 1 || !GatewayReleaseOperationKinds.IsValid(kind)) throw new GatewayRequestException(400, "发布操作参数无效");
        targetVersion = ValidateVersion(targetVersion);
        if (kind == GatewayReleaseOperationKinds.Upgrade && package is null) throw new GatewayRequestException(400, "升级操作缺少发布包");
        requestedBy = string.IsNullOrWhiteSpace(requestedBy) ? "unknown" : requestedBy.Trim()[..Math.Min(100, requestedBy.Trim().Length)];
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await LoadOperationsAsync(ct);
            var now = Now;
            ExpireStale(doc, now);
            if (doc.Operations.Any(x => x.GatewayId == gatewayId && !GatewayReleaseOperationStates.IsTerminal(x.State)))
                throw new GatewayRequestException(409, "此网关已有待处理或进行中的升级/回退操作", "gateway.release_operation_active");
            var operation = new GatewayReleaseOperationInfo(Guid.NewGuid(), gatewayId, kind, targetVersion,
                string.IsNullOrWhiteSpace(fromVersion) ? null : fromVersion[..Math.Min(64, fromVersion.Length)],
                package?.Id, package?.Sha256, package?.SizeBytes, GatewayReleaseOperationStates.Pending, null, null,
                rollbackOnFailure, now, now, requestedBy);
            doc.Operations.Add(operation);
            if (doc.Operations.Count > 5000) doc.Operations.RemoveAll(x => GatewayReleaseOperationStates.IsTerminal(x.State) && x.UpdatedTs < now - 30L * 86_400_000);
            await SaveOperationsAsync(doc, ct);
            return operation;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<GatewayReleaseOperationInfo>> ListOperationsAsync(int? gatewayId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await LoadOperationsAsync(ct);
            if (ExpireStale(doc, Now)) await SaveOperationsAsync(doc, ct);
            return doc.Operations.Where(x => gatewayId is null || x.GatewayId == gatewayId)
                .OrderByDescending(x => x.CreatedTs).ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task<GatewayReleaseOperationInfo?> GetOperationAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await LoadOperationsAsync(ct);
            ExpireStale(doc, Now);
            return doc.Operations.FirstOrDefault(x => x.Id == id);
        }
        finally { _gate.Release(); }
    }

    public async Task<GatewayReleaseOperationInfo?> GetActiveOperationAsync(int gatewayId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await LoadOperationsAsync(ct);
            var now = Now;
            var changed = ExpireStale(doc, now);
            var active = doc.Operations.Where(x => x.GatewayId == gatewayId && !GatewayReleaseOperationStates.IsTerminal(x.State))
                .OrderByDescending(x => x.CreatedTs).FirstOrDefault();
            if (changed) await SaveOperationsAsync(doc, ct);
            return active;
        }
        finally { _gate.Release(); }
    }

    public async Task<GatewayReleaseOperationInfo?> UpdateOperationAsync(Guid id, Func<GatewayReleaseOperationInfo, GatewayReleaseOperationInfo> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await LoadOperationsAsync(ct);
            ExpireStale(doc, Now);
            var index = doc.Operations.FindIndex(x => x.Id == id);
            if (index < 0) return null;
            var updated = update(doc.Operations[index]) with { UpdatedTs = Now };
            if (GatewayReleaseOperationStates.IsTerminal(updated.State) && updated.CompletedTs is null)
                updated = updated with { CompletedTs = Now };
            doc.Operations[index] = updated;
            await SaveOperationsAsync(doc, ct);
            return updated;
        }
        finally { _gate.Release(); }
    }

    private bool ExpireStale(OperationDocument doc, long now)
    {
        var changed = false;
        var cutoff = now - (long)_operationTimeout.TotalMilliseconds;
        for (var i = 0; i < doc.Operations.Count; i++)
        {
            var item = doc.Operations[i];
            if (GatewayReleaseOperationStates.IsTerminal(item.State) || item.CreatedTs > cutoff) continue;
            doc.Operations[i] = item with
            {
                State = GatewayReleaseOperationStates.Expired,
                Error = "等待网关领取或完成升级操作超时",
                ErrorCode = "gateway.release_timeout",
                UpdatedTs = now,
                CompletedTs = now
            };
            changed = true;
        }
        return changed;
    }

    private async Task<OperationDocument> LoadOperationsAsync(CancellationToken ct)
    {
        if (!File.Exists(OperationsPath)) return new OperationDocument();
        try
        {
            return JsonSerializer.Deserialize<OperationDocument>(await File.ReadAllBytesAsync(OperationsPath, ct), Json)
                ?? new OperationDocument();
        }
        catch (JsonException ex)
        {
            throw new GatewayRequestException(503, $"网关发布操作记录损坏：{ex.Message}", "gateway.release_store_corrupt");
        }
    }

    private async Task SaveOperationsAsync(OperationDocument doc, CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        var temp = OperationsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(doc, Json), ct);
            File.Move(temp, OperationsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private string MetadataPath(string id) => Path.Combine(PackagesRoot, id + ".json");

    private static int ValidatePackageArchive(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count is < 2 or > 50_000) throw new InvalidDataException("发布包文件数量无效");
            var count = 0;
            var hasHost = false;
            var hasRuntimeConfig = false;
            long extracted = 0;
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.StartsWith('/') || normalized.Contains("../", StringComparison.Ordinal) || Path.IsPathRooted(normalized))
                    throw new InvalidDataException("发布包包含非法路径");
                extracted += entry.Length;
                if (extracted > 8L * 1024 * 1024 * 1024) throw new InvalidDataException("发布包解压后超过 8 GiB 限制");
                if (string.IsNullOrEmpty(entry.Name)) continue;
                count++;
                hasHost |= entry.Name.Equals("Scada.Gateway.Host.dll", StringComparison.OrdinalIgnoreCase);
                hasRuntimeConfig |= entry.Name.Equals("Scada.Gateway.Host.runtimeconfig.json", StringComparison.OrdinalIgnoreCase);
            }
            if (!hasHost || !hasRuntimeConfig) throw new InvalidDataException("发布包缺少 Scada.Gateway.Host 程序或 runtimeconfig");
            return count;
        }
        catch (InvalidDataException ex)
        {
            throw new GatewayRequestException(400, $"网关发布包无效：{ex.Message}", "gateway.release_package_invalid");
        }
    }

    private static string ValidateVersion(string? version)
    {
        var value = version?.Trim() ?? "";
        if (value.Length is < 1 or > 64 || value.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('.' or '-' or '_' or '+')))
            throw new GatewayRequestException(400, "网关版本标识须为 1～64 位字母、数字或 . - _ +");
        return value;
    }

    private static string ValidateSha256(string? sha)
    {
        var value = sha?.Trim() ?? "";
        if (value.Length != 64 || !value.All(Uri.IsHexDigit)) throw new GatewayRequestException(400, "发布包 SHA-256 无效");
        return value.ToUpperInvariant();
    }

    private static void ValidateId(string? id)
    {
        if (id is null || id.Length != 32 || !id.All(Uri.IsHexDigit)) throw new GatewayRequestException(400, "发布包标识无效");
    }

    private sealed class OperationDocument
    {
        public int Format { get; set; } = 1;
        public List<GatewayReleaseOperationInfo> Operations { get; set; } = [];
    }
}
