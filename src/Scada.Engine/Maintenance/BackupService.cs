using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

public sealed record BackupFile(string Path, long Bytes, string Sha256);
public sealed record BackupManifest(
    DateTimeOffset CreatedAt, string AppVersion, string ConfigDb,
    int Devices, int Tags, int AlarmRules, int HistoryFiles,
    IReadOnlyList<BackupFile> Files,
    // 追加在末尾并带默认值：旧包的 manifest.json 没有这些字段，反序列化时必须仍能读出设备/测点数量。
    bool Encrypted = false, string? Encryption = null, string? ReportsNote = null);
public sealed record BackupSummary(string FileName, string Path, long Bytes, DateTimeOffset CreatedAt, bool Encrypted = false);
public sealed record BackupVerification(bool Valid, IReadOnlyList<string> Problems, BackupManifest? Manifest);
public sealed record RestoreReport(string TargetRoot, int Files, int Devices, int Tags, int AlarmRules,
    // 追加在末尾并带默认值：还原耗时（毫秒）、恢复到的数据时间点（UTC 毫秒）、目标机仍需补齐的部署配置。
    long DurationMs = 0, long? DataThroughTs = null, IReadOnlyList<string>? DeploymentRemaining = null);
public sealed record BackupDrill(string FileName, bool Ok, IReadOnlyList<string> Problems, long DurationMs, int Devices, int Tags, int HistoryFiles, DateTimeOffset Ts,
    // 恢复演练的抽查结果（历史趋势、签批报告、完整 SN 链路、画面/权限）、数据时间点与仍需补齐的部署配置。
    BackupSpotChecks? SpotChecks = null, long? DataThroughTs = null, IReadOnlyList<string>? DeploymentRemaining = null);

// 完整备份包：配置库 + 运行库 + 历史库 + 历史暂存 + 报表归档 + Data Protection 密钥 + OPC PKI + 清单。
// 只做"可校验的备份"，恢复由运维在服务停止后按清单解包替换，避免运行中覆盖正在使用的库。
// 配置了 Scada:BackupPassword 时输出加密容器 .zip.enc（见 BackupArchive），否则保持明文 ZIP。
public sealed class BackupService(IOptions<ScadaSettings> options, ILogger<BackupService> logger, HistorySpool? spool = null, IHistoryBackend? history = null)
{
    public const string PlainSuffix = ".zip";
    public const string EncryptedSuffix = ".zip.enc";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ScadaSettings _settings = options.Value;
    private readonly HistorySpool _spool = spool ?? new HistorySpool(
        options.Value.HistoryRoot,
        options.Value.HistorySpoolMaxBytes,
        options.Value.HistorySpoolSegmentBytes,
        options.Value.HistorySpoolMinFreeMb,
        options.Value.HistorySpoolDropOldestOnFull);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Root => Path.GetFullPath(_settings.BackupRoot);

    /// <summary>文件名是否为一次完整备份（明文或加密）。列表、保留与异地复制共用同一判定。</summary>
    public static bool IsBackupFileName(string name) =>
        name.StartsWith("full_", StringComparison.Ordinal)
        && (name.EndsWith(PlainSuffix, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(EncryptedSuffix, StringComparison.OrdinalIgnoreCase));

    private bool EncryptionEnabled => !string.IsNullOrWhiteSpace(_settings.BackupPassword);

    public async Task<BackupSummary> CreateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        var staging = Path.Combine(Root, ".staging-" + Guid.NewGuid().ToString("N"));
        var archive = staging + ".partial";
        string? target = null;
        var completed = false;
        try
        {
            Directory.CreateDirectory(staging);
            var files = new List<BackupFile>();
            var configSource = Path.GetFullPath(_settings.ConfigDbPath);
            var configCopy = Path.Combine(staging, "config.db");
            var copied = CopyDatabase(configSource, configCopy);
            if (copied) files.Add(Describe(staging, configCopy));
            var runtimeSource = DataServiceCollectionExtensions.ResolveRuntimePath(_settings);
            var runtimeCopy = Path.Combine(staging, "runtime.db");
            if (File.Exists(runtimeSource) && CopyDatabase(runtimeSource, runtimeCopy)) files.Add(Describe(staging, runtimeCopy));

            var historyFiles = await CopyHistoryAsync(staging, files, cancellationToken);
            CopyDirectory(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(configSource)!, "keys")), Path.Combine(staging, "keys"), files, staging);
            if (!string.IsNullOrWhiteSpace(_settings.OpcPkiRoot))
            {
                CopyDirectory(new DirectoryInfo(_settings.OpcPkiRoot), Path.Combine(staging, "opc-pki"), files, staging);
            }
            var reportsNote = CopyReports(staging, files);

            var (devices, tags, rules) = copied ? await CountConfigurationAsync(configCopy, cancellationToken) : (0, 0, 0);
            var manifest = new BackupManifest(DateTimeOffset.UtcNow, AppVersion(), Path.GetFileName(configSource),
                devices, tags, rules, historyFiles, files,
                EncryptionEnabled, EncryptionEnabled ? "PBKDF2-SHA256/310000+AES-256-CBC+HMAC-SHA256" : null, reportsNote);
            await File.WriteAllTextAsync(Path.Combine(staging, "manifest.json"), JsonSerializer.Serialize(manifest, Json), cancellationToken);

            // 文件名与保留判定统一用 UTC：本地时间在 DST 回拨日会重复一小时，既可能撞名，
            // 也会让"保留 N 天"边界偏移一天。清单里的 CreatedAt 本来就是 UTC。
            var stem = $"full_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}";
            var fileName = stem + (EncryptionEnabled ? EncryptedSuffix : PlainSuffix);
            target = Path.Combine(Root, fileName);
            ZipFile.CreateFromDirectory(staging, archive, CompressionLevel.Optimal, includeBaseDirectory: false);
            if (EncryptionEnabled)
            {
                // 先加密到目标文件再删中间 ZIP：中途失败时目标文件不出现，保留策略不会把半成品当成备份。
                await BackupArchive.EncryptAsync(archive, target, _settings.BackupPassword!, cancellationToken);
                File.Delete(archive);
            }
            else
            {
                File.Move(archive, target);
            }
            // 保留策略在流水线里于恢复演练之后执行：新备份未验证前不删除旧备份。
            var bytes = new FileInfo(target).Length;
            logger.LogInformation("完整备份完成：{Path}（{Files} 个文件，{Bytes} 字节，{Mode}）",
                target, files.Count, bytes, EncryptionEnabled ? "已加密" : "明文");
            completed = true;
            return new BackupSummary(fileName, target, bytes, manifest.CreatedAt, EncryptionEnabled);
        }
        finally
        {
            _gate.Release();
            // 失败时不留半成品：List/Prune 只看文件名后缀，会把写了一半的 .enc 当成可用备份。
            if (!completed && target is not null)
            {
                try { if (File.Exists(target)) File.Delete(target); } catch (Exception ex) { logger.LogWarning(ex, "清理未完成的备份包失败：{Path}", target); }
            }
            try { File.Delete(archive); } catch (Exception ex) { logger.LogWarning(ex, "清理未完成的备份包失败"); }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) { logger.LogWarning(ex, "清理备份暂存目录失败：{Path}", staging); }
        }
    }

    public IReadOnlyList<BackupSummary> List()
    {
        if (!Directory.Exists(Root)) return Array.Empty<BackupSummary>();
        return Directory.EnumerateFiles(Root, "full_*")
            .Where(path => IsBackupFileName(Path.GetFileName(path)))
            .Select(path => new FileInfo(path))
            .OrderByDescending(x => x.Name, StringComparer.Ordinal)
            .Select(x => new BackupSummary(x.Name, x.FullName, x.Length, x.LastWriteTimeUtc, x.Name.EndsWith(EncryptedSuffix, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public async Task<BackupVerification> VerifyAsync(string fileName, CancellationToken cancellationToken)
    {
        // 先做文件名与存在性校验（抛 ArgumentException / FileNotFoundException），与 ExtractAsync 内部一致。
        _ = Resolve(fileName);
        var extract = Path.Combine(Path.GetTempPath(), "scada-backup-verify-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(extract);
            await ExtractAsync(fileName, extract, cancellationToken);
            var manifestPath = Path.Combine(extract, "manifest.json");
            if (!File.Exists(manifestPath)) return new BackupVerification(false, ["缺少 manifest.json"], null);

            var manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken), Json);
            if (manifest is null) return new BackupVerification(false, ["manifest.json 无法解析"], null);

            var problems = new List<string>();
            // manifest 里的路径不可信：../ 或绝对路径会让 Path.Combine 指向宿主任意文件，
            // 随后 Hash(full) 会把它读进内存（zip 自身的遍历防护管不到清单内容）。
            var root = Path.GetFullPath(extract) + Path.DirectorySeparatorChar;
            foreach (var file in manifest.Files)
            {
                if (string.IsNullOrWhiteSpace(file.Path)) { problems.Add("清单包含空路径"); continue; }
                var full = Path.GetFullPath(Path.Combine(extract, file.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { problems.Add($"清单路径越界：{file.Path}"); continue; }
                if (!File.Exists(full)) { problems.Add($"缺少文件：{file.Path}"); continue; }
                var info = new FileInfo(full);
                if (info.Length != file.Bytes) { problems.Add($"大小不符：{file.Path}（清单 {file.Bytes}，实际 {info.Length}）"); continue; }
                if (!string.Equals(Hash(full), file.Sha256, StringComparison.OrdinalIgnoreCase)) problems.Add($"哈希不符：{file.Path}");
            }

            var configCopy = Path.Combine(extract, "config.db");
            if (File.Exists(configCopy))
            {
                var (devices, tags, rules) = await CountConfigurationAsync(configCopy, cancellationToken);
                if (devices != manifest.Devices) problems.Add($"配置库设备数不符：清单 {manifest.Devices}，实际 {devices}");
                if (tags != manifest.Tags) problems.Add($"配置库测点数不符：清单 {manifest.Tags}，实际 {tags}");
                if (rules != manifest.AlarmRules) problems.Add($"配置库报警规则数不符：清单 {manifest.AlarmRules}，实际 {rules}");
            }
            else if (manifest.Files.Any(x => x.Path == "config.db"))
            {
                problems.Add("缺少 config.db");
            }

            VerifyReportArchive(extract, manifest, problems);

            return new BackupVerification(problems.Count == 0, problems, manifest);
        }
        catch (BackupArchiveException ex)
        {
            // 口令错误/篡改是预期内的运维问题，不当成"校验异常"刷堆栈。
            logger.LogWarning("校验加密备份 {File} 失败：{Reason}", fileName, ex.Message);
            return new BackupVerification(false, [ex.Message], null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "校验备份 {File} 失败", fileName);
            return new BackupVerification(false, [$"校验异常：{ex.Message}"], null);
        }
        finally
        {
            try { if (Directory.Exists(extract)) Directory.Delete(extract, true); } catch { }
        }
    }

    public string Resolve(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name) || name != fileName || !IsBackupFileName(name))
        {
            throw new ArgumentException("备份文件名无效", nameof(fileName));
        }

        var path = Path.Combine(Root, name);
        return File.Exists(path) ? path : throw new FileNotFoundException("备份不存在", name);
    }

    /// <summary>
    /// 把备份解开到空目录。加密包先解密到临时 ZIP 再解压；口令未配置时明确报错，
    /// 而不是让 ZipFile 抛"文件不是有效的 ZIP"。
    /// </summary>
    private async Task ExtractAsync(string fileName, string destination, CancellationToken cancellationToken)
    {
        var path = Resolve(fileName);
        if (!BackupArchive.IsEncrypted(path))
        {
            ZipFile.ExtractToDirectory(path, destination);
            return;
        }

        var secrets = new[] { _settings.BackupPassword, _settings.BackupPasswordPrevious }
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (secrets.Length == 0)
            throw new BackupArchiveException("备份包已加密，请先配置 Scada:BackupPassword 再校验或还原");

        var plain = Path.Combine(Path.GetTempPath(), "scada-backup-dec-" + Guid.NewGuid().ToString("N") + PlainSuffix);
        try
        {
            Exception? last = null;
            var opened = false;
            foreach (var secret in secrets)
            {
                try
                {
                    await BackupArchive.DecryptAsync(path, plain, secret!, cancellationToken);
                    opened = true;
                    break;
                }
                catch (BackupArchiveException ex)
                {
                    last = ex;
                }
            }
            if (!opened) throw last ?? new BackupArchiveException("备份包解密失败");
            ZipFile.ExtractToDirectory(plain, destination);
        }
        finally
        {
            try { File.Delete(plain); } catch { }
        }
    }

    // 还原到空目录，供演练或在停机窗口内替换现场数据。先校验整包，校验不过一律拒绝。
    // 不通过 HTTP 暴露：运行中覆盖正在使用的库会同时破坏写入与缓存。
    public async Task<RestoreReport> RestoreAsync(string fileName, string targetRoot, CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        var verification = await VerifyAsync(fileName, cancellationToken);
        if (!verification.Valid) throw new InvalidOperationException($"备份校验未通过，拒绝还原：{string.Join("；", verification.Problems)}");

        var target = Path.GetFullPath(targetRoot);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new InvalidOperationException($"目标目录非空，拒绝覆盖：{target}");
        }

        var extract = Path.Combine(Path.GetTempPath(), "scada-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(extract);
            await ExtractAsync(fileName, extract, cancellationToken);
            var config = Path.Combine(extract, "config.db");
            if (!File.Exists(config)) throw new InvalidOperationException("备份中缺少 config.db");

            Directory.CreateDirectory(target);
            File.Copy(config, Path.Combine(target, "scada.db"), true);
            var runtime = Path.Combine(extract, "runtime.db");
            if (File.Exists(runtime)) File.Copy(runtime, Path.Combine(target, "runtime.db"), true);
            CopyTree(Path.Combine(extract, "history"), Path.Combine(target, "history"));
            // Older packages flattened the spool into history/. Move it to the runtime path.
            var legacySpool = Path.Combine(target, "history", "history-spool.ndjson");
            if (File.Exists(legacySpool))
            {
                var spoolTarget = Path.Combine(target, "history", "_spool", "history-spool.ndjson");
                Directory.CreateDirectory(Path.GetDirectoryName(spoolTarget)!);
                File.Move(legacySpool, spoolTarget);
            }
            CopyTree(Path.Combine(extract, "keys"), Path.Combine(target, "keys"));
            CopyTree(Path.Combine(extract, "opc-pki"), Path.Combine(target, "opc-pki"));
            var packedReports = Directory.Exists(Path.Combine(extract, "reports"));
            CopyTree(Path.Combine(extract, "reports"), Path.Combine(target, "reports"));
            var reportProblems = new List<string>();
            var runtimeTarget = Path.Combine(target, "runtime.db");
            if (File.Exists(runtimeTarget) && (packedReports || Directory.Exists(Path.Combine(target, "reports"))))
                RewriteReportRuns(runtimeTarget, Path.Combine(target, "reports"), reportProblems);
            // 旧包没有报表归档时不因缺失文件拒绝整包还原；新包则必须哈希一致，且不会把缺失标成已清理。
            if (packedReports && reportProblems.Count > 0)
                throw new InvalidOperationException("报表归档校验未通过，拒绝还原：" + string.Join("；", reportProblems));

            var (devices, tags, rules) = await CountConfigurationAsync(Path.Combine(target, "scada.db"), cancellationToken);
            var files = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Count();
            logger.LogWarning("已从备份 {File} 还原到 {Target}，共 {Files} 个文件", fileName, target, files);
            // 空白机恢复的验收记录：耗时、恢复到的数据时间点、仍需补齐的部署配置（站点文件/口令/驱动包/网关身份/许可等）。
            var dataThroughTs = BackupSpotCheckRunner.FindLatestDataTs(target);
            var checklist = RecoveryChecklistBuilder.Build(_settings);
            return new RestoreReport(target, files, devices, tags, rules, Environment.TickCount64 - started, dataThroughTs, checklist.RemainingDeployment);
        }
        finally
        {
            try { if (Directory.Exists(extract)) Directory.Delete(extract, true); } catch { }
        }
    }

    private static void CopyTree(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, true);
        }
    }

    // 保留策略：最近 BackupKeepLatest 份一律保留（即使已过期，避免备份停摆时把仅存的备份删光）；其余超过 BackupRetentionDays 天的删除。
    public IReadOnlyList<string> Prune()
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(_settings.BackupRetentionDays, 1));
        var deleted = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Root, "full_*")
            .Where(x => IsBackupFileName(Path.GetFileName(x)))
            .OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal).Skip(Math.Max(_settings.BackupKeepLatest, 1)))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff) { File.Delete(file); deleted.Add(Path.GetFileName(file)); }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "删除过期完整备份 {File} 失败", file);
            }
        }
        return deleted;
    }

    // 恢复演练：校验整包 → 还原到临时空目录 → 对还原出的每个库做 quick_check、核对配置数量与迁移版本 → 删除临时目录。
    public async Task<BackupDrill> DrillAsync(string fileName, CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        var target = Path.Combine(Path.GetTempPath(), "scada-drill-" + Guid.NewGuid().ToString("N"));
        var problems = new List<string>();
        int devices = 0, tags = 0, historyFiles = 0;
        BackupSpotChecks? spotChecks = null;
        long? dataThroughTs = null;
        var deploymentRemaining = RecoveryChecklistBuilder.Build(_settings).RemainingDeployment;
        try
        {
            var verification = await VerifyAsync(fileName, cancellationToken);
            if (!verification.Valid) problems.AddRange(verification.Problems);
            else
            {
                var report = await RestoreAsync(fileName, target, cancellationToken);
                devices = report.Devices; tags = report.Tags;
                var manifest = verification.Manifest!;
                if (report.Devices != manifest.Devices || report.Tags != manifest.Tags || report.AlarmRules != manifest.AlarmRules)
                    problems.Add($"还原后数量不符：设备 {report.Devices}/{manifest.Devices}，测点 {report.Tags}/{manifest.Tags}，规则 {report.AlarmRules}/{manifest.AlarmRules}");
                var databases = new[] { Path.Combine(target, "scada.db") }
                    .Concat(File.Exists(Path.Combine(target, "runtime.db")) ? [Path.Combine(target, "runtime.db")] : [])
                    .Concat(Directory.Exists(Path.Combine(target, "history"))
                    ? Directory.EnumerateFiles(Path.Combine(target, "history"), "*.db") : []).ToList();
                historyFiles = databases.Count - 1 - (File.Exists(Path.Combine(target, "runtime.db")) ? 1 : 0);
                foreach (var db in databases)
                {
                    using var connection = new SqliteConnection($"Data Source={db};Pooling=False");
                    connection.Open();
                    using var cmd = connection.CreateCommand(); cmd.CommandText = "PRAGMA quick_check";
                    var result = Convert.ToString(cmd.ExecuteScalar());
                    if (result != "ok") problems.Add($"{Path.GetFileName(db)} 完整性检查失败：{result}");
                }
                var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={databases[0]};Pooling=False").Options;
                await using (var config = new ConfigDbContext(options))
                {
                    var applied = (await config.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
                    var known = config.Database.GetMigrations().ToList();
                    var unknown = applied.Except(known).ToList();
                    if (unknown.Count > 0) problems.Add($"备份的数据结构比当前程序新（{unknown[^1]}），当前版本不能直接还原");
                    if (applied.Count == 0) problems.Add("还原出的配置库没有迁移记录");
                }
                if (manifest.Files.Any(x => x.Path.StartsWith("keys/", StringComparison.Ordinal)) && !Directory.Exists(Path.Combine(target, "keys")))
                    problems.Add("缺少 Data Protection 密钥，设备口令与通知密钥将无法解密");

                // 样本核验：一张历史趋势、一份签批报告、一条完整 SN 链路，以及画面/权限计数；无样本时跳过不算失败。
                var spot = await BackupSpotCheckRunner.RunAsync(target, cancellationToken);
                spotChecks = spot.Checks;
                dataThroughTs = spot.DataThroughTs;
                problems.AddRange(spot.Problems);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add("演练异常：" + ex.Message);
        }
        finally
        {
            ClearStagingPools(target);
            try { if (Directory.Exists(target)) Directory.Delete(target, true); } catch { }
        }
        var drill = new BackupDrill(fileName, problems.Count == 0, problems, Environment.TickCount64 - started, devices, tags, historyFiles,
            DateTimeOffset.UtcNow, spotChecks, dataThroughTs, deploymentRemaining);
        if (drill.Ok) logger.LogInformation("备份 {File} 恢复演练通过（{Ms} 毫秒）", fileName, drill.DurationMs);
        else logger.LogError("备份 {File} 恢复演练失败：{Problems}", fileName, string.Join("；", problems));
        return drill;
    }

    /// <summary>
    /// 只清演练暂存目录里的库连接池。不要用进程级 ClearAllPools：那会把正在跑的配置库、运行库和历史库一起打掉。
    /// </summary>
    public static void ClearStagingPools(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory, "*.db", SearchOption.AllDirectories))
        {
            using var probe = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            SqliteConnection.ClearPool(probe);
        }
    }

    private async Task<int> CopyHistoryAsync(string staging, List<BackupFile> files, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_settings.HistoryRoot)) return 0;
        var target = Path.Combine(staging, "history");
        Directory.CreateDirectory(target);
        // Capture pending batches before the databases. A concurrent replay may then appear
        // in both copies (idempotent), but cannot disappear between the two snapshots.
        // 打包整个 _spool/（分段 + 遗留单文件），不再假定单一 history-spool.ndjson。
        var spoolDir = Path.Combine(target, "_spool");
        foreach (var copied in await _spool.CopyDirectoryToAsync(spoolDir, cancellationToken))
            files.Add(Describe(staging, copied));
        IReadOnlyList<string> packed;
        if (history is not null)
            packed = await history.PackBackupAsync(target, cancellationToken);
        else
        {
            packed = [];
            var fallback = new List<string>();
            foreach (var source in Directory.EnumerateFiles(_settings.HistoryRoot, "*.db"))
            {
                var copy = Path.Combine(target, Path.GetFileName(source));
                if (!CopyDatabase(source, copy)) continue;
                fallback.Add(copy);
            }
            packed = fallback;
        }
        var loss = Path.Combine(_settings.HistoryRoot, HistoryLossLog.FileName);
        if (File.Exists(loss) && packed.All(item => !string.Equals(Path.GetFileName(item), HistoryLossLog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            var copy = Path.Combine(target, HistoryLossLog.FileName);
            File.Copy(loss, copy, true);
            packed = packed.Append(copy).ToList();
        }
        foreach (var copy in packed)
            files.Add(Describe(staging, copy));
        return packed.Count;
    }


    public const string ReportsNoteText = "已按保留期打包尚未清理的报表归档；库内路径在还原时按新的 ReportsRoot 重写。不重签旧文件，也不提供在线一键恢复接口。";

    private string? CopyReports(string staging, List<BackupFile> files)
    {
        var root = Path.GetFullPath(_settings.ReportsRoot);
        if (!Directory.Exists(root)) return "未发现报表归档目录（可能尚无已生成报表）。";
        CopyDirectory(new DirectoryInfo(root), Path.Combine(staging, "reports"), files, staging);
        return ReportsNoteText;
    }

    private static void VerifyReportArchive(string extract, BackupManifest manifest, List<string> problems)
    {
        var hasReports = manifest.Files.Any(x => x.Path.StartsWith("reports/", StringComparison.OrdinalIgnoreCase))
                         || !string.IsNullOrEmpty(manifest.ReportsNote);
        if (!hasReports) return;
        var runtime = Path.Combine(extract, "runtime.db");
        var reportsRoot = Path.Combine(extract, "reports");
        if (!File.Exists(runtime)) return;
        InspectReportRuns(runtime, reportsRoot, problems, rewrite: false);
    }

    private static void RewriteReportRuns(string runtimeDb, string reportsRoot, List<string> problems) =>
        InspectReportRuns(runtimeDb, reportsRoot, problems, rewrite: true);

    private static void InspectReportRuns(string runtimeDb, string reportsRoot, List<string> problems, bool rewrite)
    {
        Directory.CreateDirectory(reportsRoot);
        using var connection = new SqliteConnection($"Data Source={runtimeDb};Pooling=False");
        connection.Open();
        using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='ReportRuns'";
            if (exists.ExecuteScalar() is null) return;
        }

        using var query = connection.CreateCommand();
        query.CommandText = "SELECT Id, XlsxPath, PdfPath, XlsxSha256, PdfSha256 FROM ReportRuns WHERE PurgedTs IS NULL";
        var updates = new List<(long Id, string Xlsx, string Pdf)>();
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var storedXlsx = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var storedPdf = reader.IsDBNull(2) ? "" : reader.GetString(2);
                var xlsx = LocateReportFile(reportsRoot, storedXlsx, reader.IsDBNull(3) ? "" : reader.GetString(3), "xlsx", id, problems);
                var pdf = LocateReportFile(reportsRoot, storedPdf, reader.IsDBNull(4) ? "" : reader.GetString(4), "pdf", id, problems);
                if (rewrite) updates.Add((id, xlsx ?? storedXlsx, pdf ?? storedPdf));
            }
        }
        if (!rewrite || updates.Count == 0) return;

        using var tx = connection.BeginTransaction();
        foreach (var (id, xlsx, pdf) in updates)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE ReportRuns SET XlsxPath = $xlsx, PdfPath = $pdf WHERE Id = $id";
            cmd.Parameters.AddWithValue("$xlsx", Path.IsPathRooted(xlsx) ? ReportArchivePaths.Relativize(reportsRoot, xlsx) : xlsx.Replace('\\', '/'));
            cmd.Parameters.AddWithValue("$pdf", Path.IsPathRooted(pdf) ? ReportArchivePaths.Relativize(reportsRoot, pdf) : pdf.Replace('\\', '/'));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static string? LocateReportFile(string reportsRoot, string stored, string sha, string format, long id, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(stored)) return stored;
        var resolved = ReportArchivePaths.Resolve(reportsRoot, stored);
        if (!File.Exists(resolved))
        {
            problems.Add($"报表 {id} 的 {format} 归档文件缺失：{stored}");
            return null;
        }
        if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(Hash(resolved), sha, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"报表 {id} 的 {format} 归档哈希不符：{Path.GetFileName(resolved)}");
            return null;
        }
        return resolved;
    }

    private void CopyDirectory(DirectoryInfo? source, string target, List<BackupFile> files, string staging)
    {
        if (source is null || !source.Exists) return;
        var destination = new DirectoryInfo(target);
        if (!destination.Exists) destination.Create();
        foreach (var file in source.GetFiles())
        {
            var copy = Path.Combine(target, file.Name);
            file.CopyTo(copy, true);
            files.Add(Describe(staging, copy));
        }

        foreach (var directory in source.GetDirectories())
        {
            CopyDirectory(directory, Path.Combine(target, directory.Name), files, staging);
        }
    }

    private static BackupFile Describe(string staging, string fullPath) =>
        new(Path.GetRelativePath(staging, fullPath).Replace(Path.DirectorySeparatorChar, '/'), new FileInfo(fullPath).Length, Hash(fullPath));

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool CopyDatabase(string source, string target)
    {
        if (!File.Exists(source)) return false;
        using var from = new SqliteConnection($"Data Source={source};Mode=ReadOnly;Pooling=False");
        using var to = new SqliteConnection($"Data Source={target};Pooling=False");
        from.Open(); to.Open();
        from.BackupDatabase(to);
        return true;
    }

    private static async Task<(int Devices, int Tags, int Rules)> CountConfigurationAsync(string path, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options;
        await using var db = new ConfigDbContext(options);
        return (await db.Devices.CountAsync(cancellationToken), await db.Tags.CountAsync(cancellationToken), await db.AlarmRules.CountAsync(cancellationToken));
    }

    private static string AppVersion() =>
        typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "unknown";
}
