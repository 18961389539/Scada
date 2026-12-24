using System.Text.Json;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Configuration;

/// <summary>
/// 版本化配置备份：每次保存和升级前把旧配置复制到独立时间戳文件，保留最近若干份。
/// 恢复前重新执行配置校验并再次备份当前配置；跨用户/跨机器时 DPAPI 密文无法解密，由设置窗口要求重新输入密码。
/// </summary>
internal sealed class ConfigSnapshotStore
{
    public const int DefaultRetain = 10;
    private readonly string _settingsFile;
    private readonly int _retain;
    private readonly object _gate = new();

    public ConfigSnapshotStore(string settingsFile, int retain = DefaultRetain)
    {
        _settingsFile = Path.GetFullPath(settingsFile);
        _retain = Math.Max(2, retain);
        var directory = Path.GetDirectoryName(_settingsFile) ?? ".";
        Directory = Path.Combine(directory, "config-backups");
    }

    public string Directory { get; }

    public string? Capture(string reason)
    {
        lock (_gate)
        {
            if (!File.Exists(_settingsFile)) return null;
            System.IO.Directory.CreateDirectory(Directory);
            var now = DateTime.UtcNow;
            var stamp = now.ToString("yyyyMMdd-HHmmssfff");
            var sequence = 0;
            var target = Path.Combine(Directory, $"settings-{stamp}-{sequence:D3}.json");
            while (File.Exists(target))
                target = Path.Combine(Directory, $"settings-{stamp}-{++sequence:D3}.json");
            var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                byte[] bytes;
                using (var source = new FileStream(_settingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var buffer = new MemoryStream())
                {
                    source.CopyTo(buffer);
                    bytes = buffer.ToArray();
                }
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, target);
                WriteMetadata(target, reason, now);
                Prune();
                DesktopLogger.Info("已创建配置版本备份：" + Path.GetFileName(target));
                return target;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时文件失败不影响备份结果 */ }
            }
        }
    }

    public IReadOnlyList<string> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        return new DirectoryInfo(Directory).EnumerateFiles("settings-*.json")
            .Where(file => !file.Name.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(file => file.Name, StringComparer.Ordinal)
            .Select(file => file.FullName)
            .ToList();
    }

    public string? Latest() => List().FirstOrDefault();

    public string Restore(string snapshotPath)
    {
        if (!File.Exists(snapshotPath)) throw new FileNotFoundException("配置备份不存在", snapshotPath);
        DesktopSettings? settings;
        try { settings = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(snapshotPath), DesktopSettings.JsonOptions); }
        catch (JsonException ex) { throw new InvalidDataException("配置备份不是有效 JSON，已拒绝恢复：" + ex.Message, ex); }
        if (settings is null) throw new InvalidDataException("配置备份内容为空，已拒绝恢复");
        var validation = SettingsValidator.Validate(settings, requirePassword: false);
        if (validation is not null) throw new InvalidDataException("配置备份校验失败，已拒绝恢复：" + validation);

        Capture("before-restore");
        var currentDirectory = Path.GetDirectoryName(_settingsFile)!;
        System.IO.Directory.CreateDirectory(currentDirectory);
        var temp = _settingsFile + ".restore-" + Guid.NewGuid().ToString("N");
        try
        {
            var json = JsonSerializer.Serialize(settings, DesktopSettings.JsonOptions);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_settingsFile))
            {
                var backup = _settingsFile + ".bak";
                File.Replace(temp, _settingsFile, backup, ignoreMetadataErrors: true);
            }
            else File.Move(temp, _settingsFile);
            DesktopLogger.Info("已从配置版本备份恢复：" + Path.GetFileName(snapshotPath));
            return _settingsFile;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理失败不影响恢复结果 */ }
        }
    }

    private void Prune()
    {
        var snapshots = List();
        foreach (var old in snapshots.Skip(_retain))
        {
            try { File.Delete(old); } catch { /* 删除旧备份失败不影响新备份 */ }
            try { var meta = Path.ChangeExtension(old, ".meta.json"); if (File.Exists(meta)) File.Delete(meta); } catch { /* 忽略元数据清理失败 */ }
        }
    }

    private static void WriteMetadata(string snapshot, string reason, DateTime utcNow)
    {
        try
        {
            var path = Path.ChangeExtension(snapshot, ".meta.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                createdAtUtc = utcNow, reason = string.IsNullOrWhiteSpace(reason) ? "save" : reason.Trim()
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 元数据仅便于诊断，写入失败不影响可用配置备份本身。
        }
    }
}
