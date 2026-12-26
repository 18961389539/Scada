using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Options;

namespace Scada.Engine.Maintenance;

public sealed record BackupOfflineIndexEntry(
    string FileName,
    long Bytes,
    string Sha256,
    string SourcePath,
    DateTimeOffset CopiedAt,
    bool Encrypted,
    DateTimeOffset? VerifiedAt = null);

/// <summary>
/// 备份包离线保存：在独立磁盘/NAS/离线介质上保留加密备份包、SHA-256 旁路与索引；不清理由在线保留策略驱动的文件，
/// 周完整性校验同时复核最新离线副本（文件哈希 + 完整包 Verify + 加密口令可用性）。离线副本是空白机/隔离环境月度恢复的输入。
/// </summary>
public static class BackupOfflineArchive
{
    public const string SealedDirectoryName = "sealed";
    public const string IndexFileName = "offline-index.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string? Root(ScadaSettings settings) =>
        string.IsNullOrWhiteSpace(settings.BackupOfflineRoot) ? null : Path.GetFullPath(settings.BackupOfflineRoot);

    public static string SealedDirectory(ScadaSettings settings) => Path.Combine(Root(settings) ?? throw new InvalidOperationException("未配置 BackupOfflineRoot"), SealedDirectoryName);
    public static string IndexPath(ScadaSettings settings) => Path.Combine(Root(settings) ?? throw new InvalidOperationException("未配置 BackupOfflineRoot"), IndexFileName);

    public static async Task<BackupOfflineCopy> StoreAsync(ScadaSettings settings, BackupSummary summary, CancellationToken cancellationToken = default)
    {
        var root = Root(settings) ?? throw new InvalidOperationException("未配置 BackupOfflineRoot（备份离线归档目录），无法保存离线副本");
        BackupSecurity.RequireEncryptedOffsite(summary.Path);
        var source = Path.GetFullPath(summary.Path);
        var sealedDir = Path.Combine(root, SealedDirectoryName);
        Directory.CreateDirectory(sealedDir);
        var sha = await Sha256Async(source, cancellationToken);
        var target = Path.Combine(sealedDir, summary.FileName);
        var now = DateTimeOffset.UtcNow;
        if (File.Exists(target))
        {
            var existing = await Sha256Async(target, cancellationToken);
            if (!string.Equals(existing, sha, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"离线归档已存在同名但内容不同的文件（疑似篡改/命名冲突）：{target}");
            var entries = LoadIndex(settings);
            var existingEntry = entries.FirstOrDefault(x => string.Equals(x.FileName, summary.FileName, StringComparison.Ordinal));
            return new BackupOfflineCopy(summary.FileName, source, target, summary.Bytes, sha, existingEntry?.CopiedAt ?? now, true, VerifiedAt: existingEntry?.VerifiedAt);
        }
        var temp = target + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var from = File.OpenRead(source))
            await using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await from.CopyToAsync(to, cancellationToken);
                to.Flush(true);
            }
            if (new FileInfo(temp).Length != new FileInfo(source).Length) throw new IOException("离线副本大小与源备份不一致");
            File.Move(temp, target);
            await File.WriteAllTextAsync(target + ".sha256", $"{sha}  {summary.FileName}\n", Encoding.UTF8, cancellationToken);
            var list = LoadIndex(settings).Where(x => !string.Equals(x.FileName, summary.FileName, StringComparison.Ordinal)).ToList();
            list.Insert(0, new BackupOfflineIndexEntry(summary.FileName, summary.Bytes, sha, source, now, true));
            SaveIndex(settings, list);
            return new BackupOfflineCopy(summary.FileName, source, target, summary.Bytes, sha, now, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static BackupOfflineCopy? Latest(ScadaSettings settings)
    {
        var root = Root(settings);
        if (root is null) return null;
        var entry = LoadIndex(settings).OrderByDescending(x => x.CopiedAt).FirstOrDefault();
        if (entry is null) return null;
        var path = Path.Combine(root, SealedDirectoryName, entry.FileName);
        return new BackupOfflineCopy(entry.FileName, entry.SourcePath, path, entry.Bytes, entry.Sha256, entry.CopiedAt, File.Exists(path), File.Exists(path) ? null : "离线副本文件不存在", entry.VerifiedAt);
    }

    public static async Task<BackupOfflineVerification> VerifyLatestAsync(ScadaSettings settings, CancellationToken cancellationToken = default)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var root = Root(settings);
        if (root is null)
            return new BackupOfflineVerification("", "", 0, false, checkedAt, ["未配置 BackupOfflineRoot，无法校验离线副本"]);
        var entries = LoadIndex(settings);
        var entry = entries.OrderByDescending(x => x.CopiedAt).FirstOrDefault();
        if (entry is null)
            return new BackupOfflineVerification("", "", 0, false, checkedAt, [$"离线归档目录 {root} 尚无备份副本（offline-index.json 为空）"]);
        var sealedDir = Path.Combine(root, SealedDirectoryName);
        var path = Path.Combine(sealedDir, entry.FileName);
        var problems = new List<string>();
        if (!File.Exists(path))
        {
            problems.Add($"离线副本缺失：{path}");
            return new BackupOfflineVerification(entry.FileName, entry.Sha256, entry.Bytes, false, checkedAt, problems);
        }
        var file = new FileInfo(path);
        if (file.Length != entry.Bytes) problems.Add($"离线副本大小不一致：索引 {entry.Bytes}，实际 {file.Length}");
        var actual = await Sha256Async(path, cancellationToken);
        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            problems.Add($"离线副本 SHA-256 与索引不一致：索引 {entry.Sha256}，实际 {actual}");
        var sidecar = path + ".sha256";
        if (!File.Exists(sidecar)) problems.Add("离线副本缺少 .sha256 旁路文件");
        else
        {
            var declared = (await File.ReadAllTextAsync(sidecar, cancellationToken)).Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (!string.Equals(declared, actual, StringComparison.OrdinalIgnoreCase))
                problems.Add($"离线副本 .sha256 旁路与文件哈希不一致：旁路 {declared}，实际 {actual}");
        }
        BackupVerification? verification = null;
        if (problems.Count == 0)
        {
            try
            {
                var offlineService = new BackupService(Options.Create(new ScadaSettings
                {
                    BackupRoot = sealedDir,
                    ConfigDbPath = settings.ConfigDbPath,
                    HistoryRoot = settings.HistoryRoot,
                    ReportsRoot = settings.ReportsRoot,
                    BackupPassword = settings.BackupPassword,
                    BackupPasswordPrevious = settings.BackupPasswordPrevious
                }), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupService>.Instance);
                verification = await offlineService.VerifyAsync(entry.FileName, cancellationToken);
                if (!verification.Valid) problems.AddRange(verification.Problems.Select(x => "离线副本校验失败：" + x));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems.Add("离线副本校验异常：" + ex.Message);
            }
        }
        BackupKeyCheck? keyCheck = null;
        try { keyCheck = await BackupKeyRecovery.CheckAsync(path, settings.BackupPassword, settings.BackupPasswordPrevious, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { problems.Add("离线副本密钥检查异常：" + ex.Message); }
        if (keyCheck is { Ok: false }) problems.Add("离线副本密钥不可用：" + keyCheck.Detail);
        var ok = problems.Count == 0;
        if (ok)
        {
            var updated = entries.Select(x => string.Equals(x.FileName, entry.FileName, StringComparison.Ordinal) ? x with { VerifiedAt = checkedAt } : x).ToList();
            SaveIndex(settings, updated);
        }
        return new BackupOfflineVerification(entry.FileName, actual, file.Length, ok, checkedAt, problems, verification, keyCheck);
    }

    private static List<BackupOfflineIndexEntry> LoadIndex(ScadaSettings settings)
    {
        var root = Root(settings);
        if (root is null) return [];
        var path = Path.Combine(root, IndexFileName);
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<List<BackupOfflineIndexEntry>>(File.ReadAllText(path), Json) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static void SaveIndex(ScadaSettings settings, List<BackupOfflineIndexEntry> entries)
    {
        var path = IndexPath(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries, Json));
        File.Move(temp, path, true);
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
    }
}
