using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scada.Engine.IncidentReplay;

public sealed class IncidentIntegrityException(string message) : Exception(message);

/// <summary>
/// 不可变故障包存储：每个故障一个独立目录，含清单、原始样本、时间线、上下文与报告。
/// 目录结构自包含，拷贝整个目录即可在另一台电脑离线查看（独立 zip 包见 <see cref="IncidentExportService"/>）。
/// </summary>
public sealed class IncidentSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly string _root;

    public IncidentSnapshotStore(string historyRoot)
    {
        _root = Path.Combine(historyRoot, "incidents");
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public string PackageDirectory(string incidentId) => Path.Combine(_root, RequireSafeId(incidentId));

    public static string NewId(long nowMs) =>
        $"inc-{DateTimeOffset.FromUnixTimeMilliseconds(nowMs):yyyyMMddTHHmmssZ}-{Guid.NewGuid():N}"[..32];

    /// <summary>按录制任务编号生成确定性故障包编号：同一捕获重试或崩溃恢复永远落到同一个包，保证只生成一个故障包。</summary>
    public static string NewIdForCapture(long nowMs, string captureId)
    {
        if (string.IsNullOrWhiteSpace(captureId)) throw new ArgumentException("capture id is required", nameof(captureId));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(captureId))).ToLowerInvariant();
        return $"inc-{DateTimeOffset.FromUnixTimeMilliseconds(nowMs):yyyyMMddTHHmmssZ}-{hash[..8]}";
    }

    /// <summary>读取已存在故障包的清单；不存在时返回 null。用于保存前幂等判定。</summary>
    public async Task<IncidentManifest?> FindManifestAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        var dir = PackageDirectory(incidentId);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) return null;
        var json = await File.ReadAllTextAsync(manifestPath, cancellationToken);
        try
        {
            var manifest = JsonSerializer.Deserialize<IncidentManifest>(json, JsonOptions);
            return manifest is null ? null : manifest with { ManifestSha256 = Sha256Hex(json) };
        }
        catch (JsonException ex)
        {
            throw new IncidentIntegrityException($"Incident package {incidentId} manifest is corrupt: {ex.Message}");
        }
    }

    /// <summary>原子落盘一份故障包，并返回带校验和的清单。已存在的完整 ID 拒绝覆盖（不可变）；写入先在暂存目录完成再整体改名。</summary>
    public async Task<IncidentManifest> SaveAsync(
        IncidentPackageData package, CancellationToken cancellationToken = default)
    {
        var dir = PackageDirectory(package.Manifest.Id);
        if (Directory.Exists(dir))
        {
            if (File.Exists(Path.Combine(dir, "manifest.json")))
                throw new InvalidOperationException($"故障包 {package.Manifest.Id} 已存在，故障包不可覆盖");
            // 清理旧版本或异常中断留下的不完整目录，避免永久卡在“目录已存在”。
            Directory.Delete(dir, recursive: true);
        }
        var stagingRoot = Path.Combine(_root, ".staging");
        var staging = Path.Combine(stagingRoot, $"{package.Manifest.Id}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var samplesJson = JsonSerializer.Serialize(package.Samples, JsonOptions);
            var timelineJson = JsonSerializer.Serialize(package.Timeline, JsonOptions);
            var contextJson = JsonSerializer.Serialize(package.Engineering, JsonOptions);
            var report = IncidentReportBuilder.Build(package);

            await WriteAtomicAsync(Path.Combine(staging, package.Manifest.SamplesPath), samplesJson, cancellationToken);
            await WriteAtomicAsync(Path.Combine(staging, package.Manifest.TimelinePath), timelineJson, cancellationToken);
            await WriteAtomicAsync(Path.Combine(staging, package.Manifest.ContextPath), contextJson, cancellationToken);
            await WriteAtomicAsync(Path.Combine(staging, package.Manifest.ReportPath), report, cancellationToken);

            var manifest = package.Manifest with
            {
                SampleCount = package.Samples.Count,
                TagCount = package.Samples.Select(x => x.TagId).Distinct().Count(),
                TimelineEventCount = package.Timeline.Count,
                SamplesSha256 = Sha256Hex(samplesJson)
            };
            var manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
            await WriteAtomicAsync(Path.Combine(staging, "manifest.json"), manifestJson, cancellationToken);
            Directory.Move(staging, dir);
            return manifest with { ManifestSha256 = Sha256Hex(manifestJson) };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { /* 暂存目录清理失败不覆盖原始异常 */ }
            throw;
        }
    }

    public async Task<IReadOnlyList<IncidentManifest>> ListAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<IncidentManifest>();
        foreach (var dir in Directory.EnumerateDirectories(_root, "inc-*"))
        {
            var path = Path.Combine(dir, "manifest.json");
            if (!File.Exists(path)) continue;
            try
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken);
                var manifest = JsonSerializer.Deserialize<IncidentManifest>(json, JsonOptions);
                if (manifest is not null) result.Add(manifest with { ManifestSha256 = Sha256Hex(json) });
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // 损坏清单以占位 manifest 暴露，明确标记不可用而不是从列表里消失。
                result.Add(new IncidentManifest(Path.GetFileName(dir), "unknown", true, 0, 0, 0,
                    new IncidentTrigger("corrupt", 0, "故障包清单损坏"),
                    new IncidentPrecision(), 0, 0, 0, [],
                    [new IncidentSourceStatus("manifest", false, ex.Message)],
                    new IncidentEngineeringSnapshot("", "", null, null, null, null, [], [], []),
                    "", ""));
            }
        }
        return result.OrderByDescending(x => x.CreatedTs).ToList();
    }

    /// <summary>读取磁盘上清单与样本文件的当前指纹，供回放缓存判断文件是否被篡改。</summary>
    public async Task<(string ManifestSha256, string SamplesSha256)> VerifyAsync(
        string incidentId, CancellationToken cancellationToken = default)
    {
        var dir = PackageDirectory(incidentId);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) throw new FileNotFoundException($"故障包 {incidentId} 不存在", manifestPath);
        var manifestJson = await File.ReadAllTextAsync(manifestPath, cancellationToken);
        var manifest = JsonSerializer.Deserialize<IncidentManifest>(manifestJson, JsonOptions)
            ?? throw new IncidentIntegrityException($"故障包 {incidentId} 清单为空");
        var samplesJson = await File.ReadAllTextAsync(Path.Combine(dir, manifest.SamplesPath), cancellationToken);
        var samplesHash = Sha256Hex(samplesJson);
        if (!string.Equals(samplesHash, manifest.SamplesSha256, StringComparison.OrdinalIgnoreCase))
            throw new IncidentIntegrityException($"故障包 {incidentId} 样本校验和不一致，已拒绝回放");
        return (Sha256Hex(manifestJson), samplesHash);
    }

    /// <summary>读取并校验故障包；样本校验和不一致时显式抛异常，不返回可能被篡改的数据。</summary>
    public async Task<IncidentPackageData> LoadAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        var dir = PackageDirectory(incidentId);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) throw new FileNotFoundException($"故障包 {incidentId} 不存在", manifestPath);
        var manifestJson = await File.ReadAllTextAsync(manifestPath, cancellationToken);
        var manifest = JsonSerializer.Deserialize<IncidentManifest>(manifestJson, JsonOptions)
            ?? throw new IncidentIntegrityException($"故障包 {incidentId} 清单为空");

        var samplesJson = await File.ReadAllTextAsync(Path.Combine(dir, manifest.SamplesPath), cancellationToken);
        var actualHash = Sha256Hex(samplesJson);
        if (!string.Equals(actualHash, manifest.SamplesSha256, StringComparison.OrdinalIgnoreCase))
            throw new IncidentIntegrityException($"故障包 {incidentId} 样本校验和不一致，已拒绝回放");

        var samples = JsonSerializer.Deserialize<List<IncidentSample>>(samplesJson, JsonOptions) ?? [];
        var timelinePath = Path.Combine(dir, manifest.TimelinePath);
        var timeline = File.Exists(timelinePath)
            ? JsonSerializer.Deserialize<List<IncidentTimelineEvent>>(await File.ReadAllTextAsync(timelinePath, cancellationToken), JsonOptions) ?? []
            : [];
        var contextPath = Path.Combine(dir, manifest.ContextPath);
        var engineering = File.Exists(contextPath)
            ? JsonSerializer.Deserialize<IncidentEngineeringSnapshot>(await File.ReadAllTextAsync(contextPath, cancellationToken), JsonOptions)
              ?? new IncidentEngineeringSnapshot("", "", null, null, null, null, [], [], [])
            : new IncidentEngineeringSnapshot("", "", null, null, null, null, [], [], []);

        return new IncidentPackageData(manifest with { ManifestSha256 = Sha256Hex(manifestJson) }, samples, timeline, engineering);
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadFilesAsync(
        string incidentId, CancellationToken cancellationToken = default)
    {
        var dir = PackageDirectory(incidentId);
        if (!Directory.Exists(dir)) throw new FileNotFoundException($"故障包 {incidentId} 不存在", dir);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(dir))
            files[Path.GetFileName(file)] = await File.ReadAllTextAsync(file, cancellationToken);
        return files;
    }

    internal static string RequireSafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 ||
            !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("故障包编号非法", nameof(id));
        return id;
    }

    internal static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(false), cancellationToken);
        File.Move(tmp, path, overwrite: true);
    }
}
