using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Control;

/// <summary>控制审计事件阶段。与命令编号组成幂等键，同一事件重复补偿不会写出第二条审计。</summary>
public static class ControlAuditPhases
{
    public const string Intent = "Intent";
    public const string Execution = "Execution";
    public const string Result = "Result";
    public const string ApprovalRequest = "ApprovalRequest";
}

/// <summary>控制审计补偿队列中的一条待投递事件（写入运行库失败后保留在本地磁盘）。</summary>
public sealed record ControlAuditOutboxEntry
{
    public string CommandId { get; init; } = string.Empty;
    public string Phase { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public long CreatedTs { get; init; }
    public int Attempts { get; init; }
    public long LastAttemptTs { get; init; }
    public string? LastError { get; init; }
    public OperationLog Log { get; init; } = new();
}

public sealed record ControlAuditOutboxItem(string Path, ControlAuditOutboxEntry Entry);

/// <summary>待补偿队列查询结果：当前待补偿条数与最早一条的积压时间（Unix 毫秒，0 表示无积压）。</summary>
public sealed record ControlAuditOutboxStatus(string Directory, int PendingCount, long OldestPendingTs, int CorruptCount);

/// <summary>
/// 控制审计持久化补偿队列：每条事件一个文件，临时文件写完并 Flush(true) 后原子改名，
/// 运行库不可写或服务异常退出都不会丢；补偿投递成功后删除文件。
/// 目录默认与运行库同级的 <c>control-audit-outbox</c>，不依赖配置库或运行库可写。
/// </summary>
public sealed class ControlAuditOutbox
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger;
    private readonly Dictionary<string, ControlAuditOutboxItem> _index = new(StringComparer.Ordinal);
    private bool _loaded;
    private int _corruptCount;

    public string DirectoryPath { get; }

    /// <summary>当前进程实例标识：用于区分本进程正在执行的意图与上一次异常退出遗留的意图。</summary>
    public string RunId { get; } = Guid.NewGuid().ToString("N");

    public ControlAuditOutbox(IOptions<ScadaSettings> options, ILogger<ControlAuditOutbox>? logger = null)
        : this(ResolveDirectory(options?.Value ?? new ScadaSettings()), logger)
    {
    }

    public ControlAuditOutbox(string directoryPath, ILogger<ControlAuditOutbox>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) throw new ArgumentException("控制审计补偿目录不能为空", nameof(directoryPath));
        DirectoryPath = Path.GetFullPath(directoryPath);
        _logger = logger ?? NullLogger<ControlAuditOutbox>.Instance;
    }

    public static string ResolveDirectory(ScadaSettings settings)
    {
        var runtimePath = DataServiceCollectionExtensions.ResolveRuntimePath(settings);
        var directory = Path.GetDirectoryName(runtimePath);
        if (string.IsNullOrWhiteSpace(directory)) directory = AppContext.BaseDirectory;
        return Path.Combine(directory, "control-audit-outbox");
    }

    public async Task<ControlAuditOutboxEntry> EnqueueAsync(OperationLog log, CancellationToken ct = default)
    {
        var commandId = log.CommandId;
        var phase = log.EventPhase;
        if (string.IsNullOrWhiteSpace(commandId)) throw new ArgumentException("控制审计事件缺少命令编号", nameof(log));
        if (string.IsNullOrWhiteSpace(phase)) throw new ArgumentException("控制审计事件缺少事件阶段", nameof(log));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedLockedAsync(ct).ConfigureAwait(false);
            var key = Key(commandId, phase);
            // 同一命令编号 + 事件阶段只保留第一条：重复补偿/重复入队严格幂等。
            if (_index.TryGetValue(key, out var existing) && File.Exists(existing.Path)) return existing.Entry;

            System.IO.Directory.CreateDirectory(DirectoryPath);
            var now = ScadaTime.NowMs();
            var entry = new ControlAuditOutboxEntry
            {
                CommandId = commandId,
                Phase = phase,
                RunId = RunId,
                CreatedTs = now,
                Log = log
            };
            var path = Path.Combine(DirectoryPath, FileName(now, commandId, phase));
            WriteAtomic(path, entry);
            var item = new ControlAuditOutboxItem(path, entry);
            _index[key] = item;
            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ControlAuditOutboxItem?> FindAsync(string commandId, string phase, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedLockedAsync(ct).ConfigureAwait(false);
            if (_index.TryGetValue(Key(commandId, phase), out var item) && File.Exists(item.Path)) return item;
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ControlAuditOutboxItem>> ListPendingAsync(int max = int.MaxValue, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReloadLockedAsync(ct).ConfigureAwait(false);
            return _index.Values
                .OrderBy(x => x.Entry.CreatedTs)
                .ThenBy(x => x.Entry.CommandId, StringComparer.Ordinal)
                .ThenBy(x => PhaseOrder(x.Entry.Phase))
                .Take(max)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ControlAuditOutboxStatus> GetStatusAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReloadLockedAsync(ct).ConfigureAwait(false);
            var oldest = _index.Count == 0 ? 0 : _index.Values.Min(x => x.Entry.CreatedTs);
            return new ControlAuditOutboxStatus(DirectoryPath, _index.Count, oldest, _corruptCount);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(ControlAuditOutboxItem item, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = Key(item.Entry.CommandId, item.Entry.Phase);
            try
            {
                if (File.Exists(item.Path)) File.Delete(item.Path);
                _index.Remove(key);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "控制审计补偿文件删除失败，将在下个周期重试：{Path}", item.Path);
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MarkFailedAsync(ControlAuditOutboxItem item, string error, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(item.Path)) return;
            var updated = item.Entry with
            {
                Attempts = item.Entry.Attempts + 1,
                LastAttemptTs = ScadaTime.NowMs(),
                LastError = Clip(error, 500)
            };
            WriteAtomic(item.Path, updated);
            _index[Key(updated.CommandId, updated.Phase)] = item with { Entry = updated };
        }
        catch (Exception ex)
        {
            // 记录失败次数只是运维信息，磁盘异常时不能影响主补偿流程。
            _logger.LogWarning(ex, "记录控制审计补偿失败次数失败：{Path}", item.Path);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureLoadedLockedAsync(CancellationToken ct)
    {
        if (_loaded) return;
        await ReloadLockedAsync(ct).ConfigureAwait(false);
    }

    private async Task ReloadLockedAsync(CancellationToken ct)
    {
        _index.Clear();
        _corruptCount = 0;
        _loaded = true;
        if (!System.IO.Directory.Exists(DirectoryPath)) return;

        foreach (var path in System.IO.Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                var entry = JsonSerializer.Deserialize<ControlAuditOutboxEntry>(bytes, Json);
                if (entry is null || string.IsNullOrWhiteSpace(entry.CommandId) || string.IsNullOrWhiteSpace(entry.Phase))
                    throw new JsonException("缺少命令编号或事件阶段");
                if (entry.Log.CommandId != entry.CommandId) entry.Log.CommandId = entry.CommandId;
                if (entry.Log.EventPhase != entry.Phase) entry.Log.EventPhase = entry.Phase;

                var key = Key(entry.CommandId, entry.Phase);
                if (_index.TryGetValue(key, out var duplicate))
                {
                    // 同一幂等键的重复文件不参与投递，保留最早一条。
                    _logger.LogWarning("发现重复的控制审计补偿文件，已忽略：{Path}", path);
                    if (entry.CreatedTs < duplicate.Entry.CreatedTs)
                    {
                        _index[key] = new ControlAuditOutboxItem(path, entry);
                        TryDelete(duplicate.Path);
                    }
                    else
                    {
                        TryDelete(path);
                    }
                    continue;
                }
                _index[key] = new ControlAuditOutboxItem(path, entry);
            }
            catch (JsonException ex)
            {
                _corruptCount++;
                _logger.LogWarning(ex, "控制审计补偿文件损坏，已隔离：{Path}", path);
                Quarantine(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _corruptCount++;
                _logger.LogWarning(ex, "控制审计补偿文件读取失败，保留待下次重试：{Path}", path);
            }
        }
    }

    private static void WriteAtomic(string path, ControlAuditOutboxEntry entry)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) System.IO.Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory ?? ".", $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, Json);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private void Quarantine(string path)
    {
        try
        {
            var directory = Path.Combine(DirectoryPath, "corrupt");
            System.IO.Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Path.GetFileName(path)}");
            File.Move(path, target, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "隔离损坏的控制审计补偿文件失败：{Path}", path);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 清理失败不影响主流程 */ }
    }

    private static string Key(string commandId, string phase) => $"{commandId}\u001f{phase}";

    private static int PhaseOrder(string phase) => phase switch
    {
        ControlAuditPhases.ApprovalRequest => 0,
        ControlAuditPhases.Intent => 1,
        ControlAuditPhases.Execution => 2,
        ControlAuditPhases.Result => 3,
        _ => 4
    };

    private static string FileName(long createdTs, string commandId, string phase) =>
        string.Create(CultureInfo.InvariantCulture, $"{createdTs:D13}-{SafeToken(commandId)}-{SafeToken(phase)}.json");

    private static string SafeToken(string value)
    {
        var chars = value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return chars.Length == 0 ? "0" : new string(chars);
    }

    private static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max];
    }
}
