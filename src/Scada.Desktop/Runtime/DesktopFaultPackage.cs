using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

/// <summary>
/// 客户端故障诊断包：把诊断清单、运行状态快照、稳定性/资源摘要和最近的桌面日志打包成单个 zip，
/// 现场只需回传一个文件。日志最多取最近 5 个、单个最多 512 KB（超出取末尾），
/// 不包含密码、密码密文、令牌或 WebView2 用户数据目录。
/// </summary>
internal static class DesktopFaultPackage
{
    public const int MaxLogFiles = 5;
    public const int MaxLogBytesPerFile = 512 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Export(DesktopPaths paths, DesktopDiagnosticsManifest manifest, DateTime? utcNow = null) =>
        ExportToDirectory(paths.DiagnosticsDirectory, paths, manifest, utcNow);

    public static string ExportToDirectory(string directory, DesktopPaths paths, DesktopDiagnosticsManifest manifest, DateTime? utcNow = null)
    {
        Directory.CreateDirectory(directory);
        var generated = utcNow ?? (manifest.GeneratedAtUtc == default ? DateTime.UtcNow : manifest.GeneratedAtUtc);
        var stamp = generated.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(directory, $"desktop-fault-{stamp}.zip");
        for (var i = 1; File.Exists(path); i++)
            path = Path.Combine(directory, $"desktop-fault-{stamp}-{i}.zip");
        ExportToFile(path, paths, manifest, generated);
        return path;
    }

    public static void ExportToFile(string path, DesktopPaths paths, DesktopDiagnosticsManifest manifest, DateTime? utcNow = null)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var generated = utcNow ?? (manifest.GeneratedAtUtc == default ? DateTime.UtcNow : manifest.GeneratedAtUtc);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                AddText(archive, "diagnostics.json", JsonSerializer.Serialize(manifest, Json));
                AddText(archive, "summary.txt", DesktopDiagnostics.FormatSummary(manifest));
                AddText(archive, "stability.json", JsonSerializer.Serialize(new FaultPackageStability(generated, manifest.Stability, manifest.Resources), Json));
                try
                {
                    if (File.Exists(paths.RuntimeStatusFile))
                        AddText(archive, "runtime-status.json", File.ReadAllText(paths.RuntimeStatusFile, Encoding.UTF8));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // 运行状态无法读取时仍导出其余部分。
                }
                AddLogs(archive, paths.LogsDirectory);
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时文件失败不影响导出结果 */ }
        }
    }

    private static void AddLogs(ZipArchive archive, string logsDirectory)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory) || !Directory.Exists(logsDirectory)) return;
        List<FileInfo> files;
        try
        {
            files = new DirectoryInfo(logsDirectory)
                .EnumerateFiles("desktop-*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(MaxLogFiles)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
        {
            try
            {
                var bytes = ReadTail(file, MaxLogBytesPerFile, out var truncated, out var totalLength);
                var text = Encoding.UTF8.GetString(bytes);
                if (truncated) text = $"[截断：仅保留末尾 {MaxLogBytesPerFile} 字节，原文件 {totalLength} 字节]{Environment.NewLine}" + text;
                AddText(archive, "logs/" + SafeEntryName(file.Name), text);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 单个日志正在写入被占用时跳过，其余日志继续打包。
            }
        }
    }

    private static byte[] ReadTail(FileInfo file, int maxBytes, out bool truncated, out long totalLength)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        totalLength = stream.Length;
        truncated = totalLength > maxBytes;
        var count = (int)Math.Min(totalLength, maxBytes);
        stream.Seek(-count, SeekOrigin.End);
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var current = stream.Read(buffer, read, count - read);
            if (current <= 0) break;
            read += current;
        }
        if (read == count) return buffer;
        return buffer[..read];
    }

    private static string SafeEntryName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name) builder.Append(invalid.Contains(ch) ? '_' : ch);
        return builder.Length == 0 ? "desktop.log" : builder.ToString();
    }

    private static void AddText(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content ?? string.Empty);
        stream.Write(bytes, 0, bytes.Length);
    }

    private sealed record FaultPackageStability(DateTime GeneratedAtUtc, StabilitySnapshot? Stability, ResourceMetricsSnapshot? Resources);
}