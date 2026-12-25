using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scada.Engine.History;

/// <summary>
/// 历史暂存补传断点：记录某个分段已确认处理到的下一行偏移、行号、重放统计，
/// 以及源文件开头固定长度的 SHA-256 指纹（用于识别文件被替换/截断后续传失效）。
/// 只有对应批次已成功交给写入回调、或损坏行已可靠写入隔离目录后，断点才会推进。
/// 补传取消或进程重启后从断点继续，避免整文件重读与整文件重写。
/// </summary>
public sealed record HistorySpoolCheckpoint(
    string SourceFile,
    long NextOffset,
    int NextLineNumber,
    long FileLength,
    int FingerprintLength,
    string Fingerprint,
    long ReplayedBatches,
    long ReplayedSamples,
    long UpdatedAt)
{
    public const string FileSuffix = ".checkpoint.json";
    public const int FingerprintBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string PathFor(string spoolFile) => spoolFile + FileSuffix;
    public static string BackupPathFor(string spoolFile) => spoolFile + FileSuffix + ".bak";

    public static HistorySpoolCheckpoint? TryLoad(string spoolFile)
    {
        // 主文件损坏或写到一半时自动回退到上一次原子的备份，保证恢复最近可靠进度。
        return TryLoadFrom(PathFor(spoolFile), spoolFile)
               ?? TryLoadFrom(BackupPathFor(spoolFile), spoolFile);
    }

    private static HistorySpoolCheckpoint? TryLoadFrom(string path, string spoolFile)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
            var json = reader.ReadToEnd();
            var record = JsonSerializer.Deserialize<HistorySpoolCheckpoint>(json, Json);
            if (record is null) return null;
            if (record.NextOffset < 0 || record.NextLineNumber < 1) return null;
            if (record.FingerprintLength < 0 || record.FingerprintLength > FingerprintBytes) return null;
            if (record.Fingerprint is null) return null;
            if (!string.Equals(record.SourceFile, Path.GetFileName(spoolFile), StringComparison.OrdinalIgnoreCase)) return null;
            return record;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>校验断点是否仍适用于当前磁盘文件（长度未短于断点、开头指纹一致）。</summary>
    public async Task<bool> MatchesFileAsync(string spoolFile, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(spoolFile);
            if (!info.Exists || info.Length < NextOffset) return false;
            if (FingerprintLength > info.Length) return false;
            if (FingerprintLength == 0) return true;
            await using var stream = new FileStream(
                spoolFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[FingerprintLength];
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
                if (read <= 0) return false;
                offset += read;
            }
            var actual = Convert.ToHexString(SHA256.HashData(buffer));
            return string.Equals(actual, Fingerprint, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static (int Length, string Hash) ComputeFingerprint(string spoolFile)
    {
        try
        {
            using var stream = new FileStream(
                spoolFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.SequentialScan);
            var length = (int)Math.Min(FingerprintBytes, stream.Length);
            if (length <= 0) return (0, string.Empty);
            var buffer = new byte[length];
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = stream.Read(buffer, offset, buffer.Length - offset);
                if (read <= 0) break;
                offset += read;
            }
            return (length, Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, offset))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, string.Empty);
        }
    }

    /// <summary>原子写入断点：先写同目录临时文件并刷盘，再替换目标文件并保留上一版 .bak。失败返回 false，不抛异常（测试钩子除外）。</summary>
    public static bool TrySave(string spoolFile, HistorySpoolCheckpoint checkpoint, Action? beforeCommit = null)
    {
        var path = PathFor(spoolFile);
        var backup = BackupPathFor(spoolFile);
        var temp = path + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(checkpoint, Json);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDeleteFile(temp);
            return false;
        }

        // 在临时文件已完整落盘、正式提交（替换目标/备份）之前触发，供中断测试模拟写到一半进程退出。
        beforeCommit?.Invoke();

        // Windows 上杀毒/备份扫描可能短暂打开刚写出的临时文件，File.Replace 会报共享冲突；
        // 断点是补传幂等的关键，对短暂的 sharing/lock violation 做有界退避重试，避免把瞬时扫描误判为持久化失败。
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Replace(temp, path, backup, ignoreMetadataErrors: true);
                else
                    File.Move(temp, path);
                return true;
            }
            catch (IOException ex) when (attempt < 8 && (ex.HResult == unchecked((int)0x80070020) || ex.HResult == unchecked((int)0x80070021)))
            {
                Thread.Sleep(5 * (attempt + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                TryDeleteFile(temp);
                return false;
            }
        }
    }

    public static void TryDelete(string spoolFile)
    {
        TryDeleteFile(PathFor(spoolFile));
        TryDeleteFile(BackupPathFor(spoolFile));
        TryDeleteFile(PathFor(spoolFile) + ".tmp");
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
