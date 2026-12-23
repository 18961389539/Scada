using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Scada.Engine.IncidentReplay;

/// <summary>故障录制任务状态。任务状态可查询，并随待保存队列一起持久化以支持异常重启恢复。</summary>
public static class IncidentTaskStatuses
{
    public const string Recording = "recording";
    public const string PendingSave = "pending-save";
    public const string Saved = "saved";
    public const string Interrupted = "interrupted";
}

/// <summary>一条故障录制任务的可查询状态（持久化在任务目录，可在服务重启后恢复）。</summary>
public sealed record IncidentRecordingTask(
    string CaptureId,
    IncidentTrigger Trigger,
    long WindowFromTs,
    long WindowToTs,
    string Status,
    long CreatedTs,
    long UpdatedTs,
    long? SealedTs = null,
    long? SavedTs = null,
    string? IncidentId = null,
    int Attempts = 0,
    string? LastError = null,
    long? NextRetryTs = null,
    string? RunId = null);

/// <summary>待保存队列中的一份已封存原始捕获。保存成功前一直原子持久化在磁盘上，服务重启后重放。</summary>
public sealed record IncidentPendingCapture(
    string CaptureId,
    string IncidentId,
    IncidentCaptureData Data,
    int Attempts = 0,
    string? LastError = null,
    long? NextRetryTs = null,
    long PersistedTs = 0);

/// <summary>录制任务状态查询结果：各状态计数与任务列表。</summary>
public sealed record IncidentTaskOverview(
    int Total,
    int Recording,
    int PendingSave,
    int Saved,
    int Interrupted,
    IReadOnlyList<IncidentRecordingTask> Tasks);

/// <summary>
/// 故障录制任务与待保存队列的本地持久化存储：
/// - 任务元数据一条一个 JSON 文件，记录 recording / pending-save / saved / interrupted；
/// - 已封存的原始捕获单独写入待保存文件，保存为故障包成功后才删除；
/// - 所有写入都先写临时文件再原子改名，服务异常退出不会留下半截文件；
/// - 启动时扫描待保存文件重建队列，保存前按确定性故障包编号做幂等检查，保证一次录制只生成一个故障包。
/// </summary>
public sealed class IncidentTaskStore
{
    /// <summary>上次进程异常退出时仍在录制窗口内的任务：无原始样本可恢复，显式标记中断而不是伪造故障包。</summary>
    public const string RestartInterruptedReason = "服务异常重启，录制任务中断（未到封存窗口）";
    /// <summary>任务处于待保存状态但待保存数据文件缺失或损坏，无法安全恢复。</summary>
    public const string PendingDataMissingReason = "待保存数据文件缺失或损坏，无法恢复";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly object _gate = new();
    private readonly ILogger? _logger;
    private readonly Dictionary<string, IncidentRecordingTask> _tasks = new(StringComparer.Ordinal);
    private bool _loaded;

    public IncidentTaskStore(string directory, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Incident task directory is required", nameof(directory));
        Directory = Path.GetFullPath(directory);
        _logger = logger;
    }

    /// <summary>本进程实例标识：用于区分本进程正在录制的任务与上次异常退出遗留的录制中任务。</summary>
    public string RunId { get; } = Guid.NewGuid().ToString("N");

    public string Directory { get; }
    public string RecordsDirectory => Path.Combine(Directory, "records");
    public string PendingDirectory => Path.Combine(Directory, "pending");

    public void EnsureLoaded()
    {
        lock (_gate) EnsureLoadedLocked();
    }

    public IncidentRecordingTask? GetTask(string captureId)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _tasks.GetValueOrDefault(captureId);
        }
    }

    public IReadOnlyList<IncidentRecordingTask> ListTasks(string? status = null, int limit = 100)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            IEnumerable<IncidentRecordingTask> query = _tasks.Values;
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(x => string.Equals(x.Status, status, StringComparison.OrdinalIgnoreCase));
            return query.OrderByDescending(x => x.UpdatedTs).ThenByDescending(x => x.CreatedTs)
                .ThenBy(x => x.CaptureId, StringComparer.Ordinal)
                .Take(Math.Max(1, limit))
                .ToArray();
        }
    }

    public IReadOnlyList<IncidentRecordingTask> ListAllTasks()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _tasks.Values.ToArray();
        }
    }

    public IncidentTaskOverview BuildOverview(string? status = null, int limit = 100)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            var all = _tasks.Values;
            var tasks = ListTasksLocked(status, limit);
            return new IncidentTaskOverview(
                all.Count,
                all.Count(x => x.Status == IncidentTaskStatuses.Recording),
                all.Count(x => x.Status == IncidentTaskStatuses.PendingSave),
                all.Count(x => x.Status == IncidentTaskStatuses.Saved),
                all.Count(x => x.Status == IncidentTaskStatuses.Interrupted),
                tasks);
        }
    }

    public IncidentRecordingTask RecordStarted(IncidentTrigger trigger, string captureId, long windowFromTs, long windowToTs, long now)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            var task = new IncidentRecordingTask(
                captureId, trigger, windowFromTs, windowToTs, IncidentTaskStatuses.Recording, now, now, RunId: RunId);
            _tasks[captureId] = task;
            TryWriteTask(task);
            return task;
        }
    }

    public IncidentRecordingTask MarkPending(
        string captureId, string incidentId, IncidentCaptureData data, long now,
        int attempts = 0, string? lastError = null, long? nextRetryTs = null)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            _tasks.TryGetValue(captureId, out var existing);
            var task = new IncidentRecordingTask(
                captureId, data.Trigger, data.WindowFromTs, data.WindowToTs, IncidentTaskStatuses.PendingSave,
                existing?.CreatedTs ?? now, now,
                SealedTs: existing?.SealedTs ?? now, SavedTs: null, IncidentId: incidentId,
                Attempts: Math.Max(0, attempts), LastError: lastError, NextRetryTs: nextRetryTs,
                RunId: existing?.RunId ?? RunId);
            _tasks[captureId] = task;
            TryWriteTask(task);
            return task;
        }
    }

    public void MarkAttemptFailed(string captureId, string error, long now, long nextRetryTs)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            if (!_tasks.TryGetValue(captureId, out var task)) return;
            var updated = task with
            {
                Status = IncidentTaskStatuses.PendingSave,
                UpdatedTs = now,
                Attempts = task.Attempts + 1,
                LastError = Clip(error, 500),
                NextRetryTs = nextRetryTs
            };
            _tasks[captureId] = updated;
            TryWriteTask(updated);
        }
    }

    public void MarkSaved(string captureId, string incidentId, long now)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            if (!_tasks.TryGetValue(captureId, out var task)) return;
            var updated = task with
            {
                Status = IncidentTaskStatuses.Saved,
                IncidentId = incidentId,
                UpdatedTs = now,
                SavedTs = now,
                LastError = null,
                NextRetryTs = null
            };
            _tasks[captureId] = updated;
            TryWriteTask(updated);
        }
    }

    public void MarkInterrupted(string captureId, string reason, long now)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            if (!_tasks.TryGetValue(captureId, out var task)) return;
            var updated = task with
            {
                Status = IncidentTaskStatuses.Interrupted,
                UpdatedTs = now,
                LastError = Clip(reason, 500),
                NextRetryTs = null
            };
            _tasks[captureId] = updated;
            TryWriteTask(updated);
        }
    }

    /// <summary>原子写入待保存捕获；写盘失败时抛异常，由调用方保留内存队列并重试。</summary>
    public void SavePending(IncidentPendingCapture pending)
    {
        var captureId = IncidentSnapshotStore.RequireSafeId(pending.CaptureId);
        var normalized = pending with
        {
            CaptureId = captureId,
            Data = pending.Data.CaptureId == captureId ? pending.Data : pending.Data with { CaptureId = captureId }
        };
        var path = Path.Combine(PendingDirectory, captureId + ".json");
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(normalized, Json));
    }

    /// <summary>启动恢复：读取磁盘上所有完整的待保存捕获文件，损坏文件隔离并记录日志。</summary>
    public IReadOnlyList<IncidentPendingCapture> LoadPending()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            var result = new List<IncidentPendingCapture>();
            if (!System.IO.Directory.Exists(PendingDirectory)) return result;
            foreach (var path in System.IO.Directory.EnumerateFiles(PendingDirectory, "*.json"))
            {
                try
                {
                    var pending = JsonSerializer.Deserialize<IncidentPendingCapture>(File.ReadAllBytes(path), Json);
                    if (pending is null || string.IsNullOrWhiteSpace(pending.CaptureId) ||
                        string.IsNullOrWhiteSpace(pending.IncidentId) || pending.Data is null)
                        throw new JsonException("missing capture or incident id");
                    var captureId = IncidentSnapshotStore.RequireSafeId(pending.CaptureId);
                    result.Add(pending with
                    {
                        CaptureId = captureId,
                        Data = pending.Data.CaptureId == captureId ? pending.Data : pending.Data with { CaptureId = captureId }
                    });
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    _logger?.LogWarning(ex, "待保存故障数据文件损坏或不可读，已隔离：{Path}", path);
                    Quarantine(path);
                }
            }
            return result.OrderBy(x => x.PersistedTs).ThenBy(x => x.CaptureId, StringComparer.Ordinal).ToArray();
        }
    }

    public void DeletePending(string captureId)
    {
        lock (_gate)
        {
            try
            {
                var path = Path.Combine(PendingDirectory, IncidentSnapshotStore.RequireSafeId(captureId) + ".json");
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger?.LogWarning(ex, "待保存故障数据文件删除失败，将在下次恢复时按幂等编号清理：{CaptureId}", captureId);
            }
        }
    }

    private IReadOnlyList<IncidentRecordingTask> ListTasksLocked(string? status, int limit)
    {
        IEnumerable<IncidentRecordingTask> query = _tasks.Values;
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => string.Equals(x.Status, status, StringComparison.OrdinalIgnoreCase));
        return query.OrderByDescending(x => x.UpdatedTs).ThenByDescending(x => x.CreatedTs)
            .ThenBy(x => x.CaptureId, StringComparer.Ordinal)
            .Take(Math.Max(1, limit))
            .ToArray();
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        if (!System.IO.Directory.Exists(RecordsDirectory)) return;
        foreach (var path in System.IO.Directory.EnumerateFiles(RecordsDirectory, "*.json"))
        {
            try
            {
                var task = JsonSerializer.Deserialize<IncidentRecordingTask>(File.ReadAllBytes(path), Json);
                if (task is null || string.IsNullOrWhiteSpace(task.CaptureId))
                    throw new JsonException("missing capture id");
                _tasks[task.CaptureId] = task;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "故障录制任务文件损坏或不可读，已隔离：{Path}", path);
                Quarantine(path);
            }
        }
    }

    private void TryWriteTask(IncidentRecordingTask task)
    {
        try
        {
            var path = Path.Combine(RecordsDirectory, IncidentSnapshotStore.RequireSafeId(task.CaptureId) + ".json");
            WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(task, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 任务元数据写失败不影响待保存数据文件；恢复时会根据待保存文件补建任务状态。
            _logger?.LogWarning(ex, "故障录制任务状态写入失败：{CaptureId} {Status}", task.CaptureId, task.Status);
        }
    }

    private void Quarantine(string path)
    {
        try
        {
            var corrupt = Path.Combine(Directory, "corrupt");
            System.IO.Directory.CreateDirectory(corrupt);
            var target = Path.Combine(corrupt, $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Path.GetFileName(path)}");
            File.Move(path, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "隔离损坏的故障录制文件失败：{Path}", path);
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path) ?? ".";
        System.IO.Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: false);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理临时文件失败不覆盖原始异常 */ }
            throw;
        }
    }

    private static string Clip(string value, int max) =>
        value.Length <= max ? value : value[..max];
}