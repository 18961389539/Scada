using System.Diagnostics;
using System.Text;

namespace Scada.Data;

/// <summary>
/// 跨进程数据库迁移锁。锁文件放在配置库旁，文件句柄以 FileShare.None 独占打开：
/// 进程正常退出或崩溃时由操作系统释放，不会留下需要人工清理的“僵尸锁”。
/// 多实例同时启动时，后到实例等待前一个实例完成迁移/种子初始化后再继续，避免并发覆盖
/// upgrade-journal.json、重复生成迁移前备份或同时改写迁移状态。
/// </summary>
internal sealed class DatabaseMigrationLock : IAsyncDisposable, IDisposable
{
    public const string FileSuffix = ".migration.lock";
    private readonly FileStream _stream;

    private DatabaseMigrationLock(string path, FileStream stream, long waitedMs)
    {
        Path = path;
        _stream = stream;
        WaitedMs = waitedMs;
    }

    public string Path { get; }
    public long WaitedMs { get; }

    internal static async Task<DatabaseMigrationLock> AcquireAsync(
        string databasePath, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var path = System.IO.Path.GetFullPath(databasePath) + FileSuffix;
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stream = new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 256,
                    FileOptions.Asynchronous | FileOptions.WriteThrough);
                try
                {
                    // Windows 由 FileShare.None 强制；Unix 上再叠加 advisory 文件锁，保证跨进程/跨主机挂载下同样互斥。
                    if (!OperatingSystem.IsMacOS()) stream.Lock(0, 1);
                    stream.SetLength(0);
                    var payload = Encoding.UTF8.GetBytes(
                        $"{Environment.ProcessId}\n{Environment.MachineName}\n{DateTimeOffset.UtcNow:O}\n");
                    await stream.WriteAsync(payload, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
                catch
                {
                    await stream.DisposeAsync();
                    throw;
                }
                return new DatabaseMigrationLock(path, stream, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < timeout)
            {
                await Task.Delay(50, cancellationToken);
            }
            catch (IOException ex)
            {
                throw new TimeoutException(
                    $"等待数据库迁移锁超时（{timeout.TotalSeconds:0} 秒）：{path}。另一个实例可能仍在执行迁移。", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InvalidOperationException($"无法创建数据库迁移锁：{path}", ex);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
    public ValueTask DisposeAsync() => _stream.DisposeAsync();
}
