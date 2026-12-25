using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.History;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

public static class HistoryJobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

public sealed record HistoryJobSpec(int[] TagIds, long From, long To, string? Resolution = null, int? MaxPoints = null, int? PixelWidth = null, bool? Exact = null);

public sealed class HistoryJobRecord
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = HistoryJobStatuses.Queued;
    public HistoryJobSpec Spec { get; set; } = new([], 0, 0);
    public string OwnerKey { get; set; } = "";
    public int? OwnerUserId { get; set; }
    public string CreatedBy { get; set; } = "";
    public long CreatedAt { get; set; }
    public long? StartedAt { get; set; }
    public long? CompletedAt { get; set; }
    public long? CancelledAt { get; set; }
    public int Priority { get; set; }
    public int Progress { get; set; }
    public long EstimatedSourceRows { get; set; }
    public int Attempts { get; set; }
    public string? FailureReason { get; set; }
    public string? ErrorCode { get; set; }
    public long ResultBytes { get; set; }
    public int ResultRows { get; set; }
    public string TraceId { get; set; } = "";
    public HistoryRangeResponse? Result { get; set; }
}

public sealed record HistoryJobView(
    string JobId,
    string Status,
    int Progress,
    int[] TagIds,
    long From,
    long To,
    string? Resolution,
    string Priority,
    string CreatedBy,
    long CreatedAt,
    long? StartedAt,
    long? CompletedAt,
    long? CancelledAt,
    long EstimatedSourceRows,
    int Attempts,
    string? FailureReason,
    string? ErrorCode,
    long ResultBytes,
    int ResultRows,
    string TraceId,
    bool ResultAvailable,
    string StatusUrl,
    string ResultUrl);

public sealed record HistoryJobSnapshot(HistoryJobView Job, HistoryRangeResponse? Result);

/// <summary>
/// 评审项 09：大范围历史查询后台作业。
///
/// - 由 <c>GET /api/history</c> 在跨度超过阈值（默认 7 天）或估算源行数超过阈值时自动入队，HTTP 返回 202 + jobId；
/// - 低优先级（Low）在后台执行，与前台/实时链路隔离，同时受 History 分区、单用户、单站点并发与每日配额约束；
/// - 单次作业有墙钟时间预算、结果行数上限（MaxResultRows）与结果大小上限（HistoryJobMaxResultBytes），超限以明确错误码失败；
/// - 排队上限（单用户/全站）与每日任务配额在入队时校验，持久化到 {configDir}/history-jobs/{id}.json；
/// - 服务重启时 queued 作业自动重新入队，running 作业标失败并保留原因与 traceId。
/// </summary>
public sealed class HistoryJobService : BackgroundService
{
    private const int MaxFailureReasonChars = 1000;
    private const int MaxStoredJobs = 4096;

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class JobExecution
    {
        public CancellationTokenSource Cts { get; } = new();
    }

    private readonly HistoryQueryService _query;
    private readonly CostControlService _cost;
    private readonly IOptions<ScadaSettings> _settings;
    private readonly ILogger<HistoryJobService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, HistoryJobRecord> _jobs = new(StringComparer.Ordinal);
    private readonly PriorityQueue<string, (int Rank, long Sequence)> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JobExecution> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0);
    private bool _loaded;
    private long _sequence;

    public HistoryJobService(
        HistoryQueryService query,
        CostControlService cost,
        IOptions<ScadaSettings> settings,
        ILogger<HistoryJobService> logger)
    {
        _query = query;
        _cost = cost;
        _settings = settings;
        _logger = logger;
    }

    public CostControlOptions Options => _cost.Options;

    private string JobsRoot => Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(_settings.Value.ConfigDbPath))!, "history-jobs");

    public async Task<HistoryJobEnqueueResult> EnqueueAsync(
        HistoryJobSpec spec, string ownerKey, int? ownerUserId, string createdBy,
        CostTaskPriority priority, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ownerKey)) ownerKey = "anonymous";
        var estimated = _cost.EstimateHistorySourceRows(spec.TagIds.Length, spec.From, spec.To, ResolveResolution(spec));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (_jobs.Count >= MaxStoredJobs)
                return new HistoryJobEnqueueResult(null, "历史查询后台任务数量已达上限，请稍后重试",
                    new CostDenial(CostLimitCodes.QueueLimit, "历史查询后台任务数量已达上限，请稍后重试",
                        CostLane.History, "site", MaxStoredJobs, _jobs.Count, RetryAfter()));

            var queuedByUser = _jobs.Values.Count(j => j.Status is HistoryJobStatuses.Queued or HistoryJobStatuses.Running
                && string.Equals(j.OwnerKey, ownerKey, StringComparison.Ordinal));
            var userQueueLimit = Options.UserMaxQueuedJobs;
            if (userQueueLimit > 0 && queuedByUser >= userQueueLimit)
            {
                var message = $"排队或执行中的历史查询任务已达单用户上限（{queuedByUser}/{userQueueLimit}），请等待现有任务完成后再查询";
                return new HistoryJobEnqueueResult(null, message,
                    new CostDenial(CostLimitCodes.QueueLimit, message, CostLane.History, "user", userQueueLimit, queuedByUser, RetryAfter()));
            }
            var queuedTotal = _jobs.Values.Count(j => j.Status is HistoryJobStatuses.Queued or HistoryJobStatuses.Running);
            var siteQueueLimit = Options.MaxQueuedJobs;
            if (siteQueueLimit > 0 && queuedTotal >= siteQueueLimit)
            {
                var message = $"全站排队或执行中的历史查询任务已达上限（{queuedTotal}/{siteQueueLimit}），请稍后重试";
                return new HistoryJobEnqueueResult(null, message,
                    new CostDenial(CostLimitCodes.QueueLimit, message, CostLane.History, "site", siteQueueLimit, queuedTotal, RetryAfter()));
            }
            if (!_cost.TryConsumeQuota(CostLane.History, ownerKey, out var denial))
                return new HistoryJobEnqueueResult(null, denial!.Message, denial);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var job = new HistoryJobRecord
            {
                Id = "HJ-" + Guid.NewGuid().ToString("N"),
                Status = HistoryJobStatuses.Queued,
                Spec = spec,
                OwnerKey = ownerKey,
                OwnerUserId = ownerUserId,
                CreatedBy = createdBy,
                CreatedAt = now,
                Priority = (int)priority,
                Progress = 0,
                EstimatedSourceRows = estimated,
                TraceId = Guid.NewGuid().ToString("N")
            };
            _jobs[job.Id] = job;
            Save(job);
            EnqueueCore(job);
            _logger.LogInformation("历史查询后台任务 {JobId} 已入队（tags={TagCount}, span={From}-{To}, priority={Priority}, traceId={TraceId}）",
                job.Id, spec.TagIds.Length, spec.From, spec.To, priority, job.TraceId);
            return new HistoryJobEnqueueResult(View(job), null, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<HistoryJobSnapshot?> GetAsync(string id, string ownerKey, bool canManageAll, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || !CanAccess(job, ownerKey, canManageAll)) return null;
            return new HistoryJobSnapshot(View(job), job.Status == HistoryJobStatuses.Succeeded ? job.Result : null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<HistoryJobView>> ListAsync(string ownerKey, bool canManageAll, int limit, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            return _jobs.Values.Where(job => CanAccess(job, ownerKey, canManageAll))
                .OrderByDescending(job => job.CreatedAt)
                .Take(Math.Clamp(limit, 1, 200))
                .Select(View).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(HistoryJobView? Job, string? Error, bool Found)> CancelAsync(string id, string ownerKey, bool canManageAll, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || !CanAccess(job, ownerKey, canManageAll)) return (null, null, false);
            if (job.Status == HistoryJobStatuses.Cancelled) return (View(job), null, true);
            if (job.Status is HistoryJobStatuses.Succeeded or HistoryJobStatuses.Failed)
                return (View(job), "任务已结束，不能取消", true);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            job.Status = HistoryJobStatuses.Cancelled;
            job.CompletedAt = now;
            job.CancelledAt = now;
            job.Result = null;
            job.FailureReason = null;
            job.ErrorCode = null;
            job.Progress = 0;
            Save(job);
            if (_running.TryGetValue(id, out var execution))
            {
                try { execution.Cts.Cancel(); }
                catch (ObjectDisposedException) { /* 任务恰好结束，状态已是终态 */ }
            }
            _logger.LogInformation("历史查询后台任务 {JobId} 已取消（traceId={TraceId}）", job.Id, job.TraceId);
            return (View(job), null, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
        try { EnsureLoadedCore(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "历史查询后台任务恢复失败");
        }
        finally { _gate.Release(); }

        var workers = Math.Clamp(Options.HistoryJobWorkers, 1, 4);
        var loops = Enumerable.Range(0, workers)
            .Select(_ => Task.Run(() => WorkerLoopAsync(stoppingToken), CancellationToken.None))
            .ToArray();
        try { await Task.WhenAll(loops).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task WorkerLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            string? id;
            try
            {
                await _signal.WaitAsync(stoppingToken).ConfigureAwait(false);
                await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
                try
                {
                    id = null;
                    while (_queue.TryDequeue(out var candidate, out _))
                    {
                        if (!_queued.Remove(candidate)) continue;
                        if (_jobs.TryGetValue(candidate, out var record) && record.Status == HistoryJobStatuses.Queued)
                        {
                            id = candidate;
                            break;
                        }
                    }
                }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            if (id is null) continue;
            try
            {
                await RunJobAsync(id, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "历史查询后台任务 {JobId} 执行循环异常", id);
                await FinalizeFailureAsync(id, "history_job_failed", "后台历史查询执行异常", CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task RunJobAsync(string id, CancellationToken stoppingToken)
    {
        HistoryJobSpec spec;
        string ownerKey;
        CostTaskPriority priority;
        string traceId;
        JobExecution execution;
        await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || job.Status != HistoryJobStatuses.Queued) return;
            job.Status = HistoryJobStatuses.Running;
            job.StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            job.Attempts++;
            job.Progress = 10;
            execution = new JobExecution();
            _running[id] = execution;
            spec = job.Spec;
            ownerKey = job.OwnerKey;
            priority = (CostTaskPriority)job.Priority;
            traceId = job.TraceId;
            Save(job);
        }
        finally { _gate.Release(); }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(execution.Cts.Token, stoppingToken);
        var timeoutSeconds = Math.Clamp(Options.HistoryJobTimeoutSeconds, 1, 3600);
        linked.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using ( _logger.BeginScope(new Dictionary<string, object?> { ["JobId"] = id, ["TraceId"] = traceId }))
        {
            try
            {
                // 配额已在入队时扣减；这里只做并发准入（单用户/分区/站点），低优先级让行前台查询与高优先级任务。
                using var lease = await _cost.AcquireAsync(CostLane.History, ownerKey, priority, linked.Token, consumeQuota: false).ConfigureAwait(false);
                await UpdateProgressAsync(id, 30).ConfigureAwait(false);
                var executed = await ExecuteAsync(spec, linked.Token).ConfigureAwait(false);
                await FinalizeSuccessAsync(id, executed.Result, executed.Rows, executed.Bytes).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                if (execution.Cts.IsCancellationRequested)
                {
                    // 已由取消接口置为 cancelled，这里不覆盖终态。
                    await FinalizeFailureAsync(id, "cancelled", "任务已取消", CancellationToken.None).ConfigureAwait(false);
                }
                else if (stoppingToken.IsCancellationRequested)
                {
                    await FinalizeFailureAsync(id, "interrupted", "服务停止，任务中断", CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    await FinalizeFailureAsync(id, CostLimitCodes.TimeBudget,
                        $"后台历史查询超过时间预算（{timeoutSeconds} 秒），已终止；请缩小时间范围或增加聚合粒度",
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (CostLimitExceededException ex)
            {
                await FinalizeFailureAsync(id, ex.Code, ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            catch (HistoryJobLimitException ex)
            {
                await FinalizeFailureAsync(id, ex.Code, ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            catch (HistoryQueryException ex)
            {
                await FinalizeFailureAsync(id, ex.Code, ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "历史查询后台任务 {JobId} 执行失败（traceId={TraceId}）", id, traceId);
                await FinalizeFailureAsync(id, "history_job_failed", ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try { _running.Remove(id); }
                finally { _gate.Release(); }
                execution.Cts.Dispose();
            }
        }
    }

    private async Task<(HistoryRangeResponse Result, long Rows, long Bytes)> ExecuteAsync(HistoryJobSpec spec, CancellationToken ct)
    {
        HistoryResolution? requestedResolution = null;
        if (!string.IsNullOrWhiteSpace(spec.Resolution))
        {
            if (!Enum.TryParse<HistoryResolution>(spec.Resolution, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                throw new HistoryQueryException("history_query_invalid_resolution", "resolution 仅支持 Raw / FiveMinute / Hour");
            requestedResolution = parsed;
        }
        HistoryQueryResult result;
        if (requestedResolution == HistoryResolution.Raw)
        {
            var rawLimit = spec.Exact == true ? Math.Max(1, _query.QueryMaxReadPoints) : 0;
            result = await _query.QueryRawExactResultAsync(spec.TagIds, spec.From, spec.To, ct, rawLimit).ConfigureAwait(false);
        }
        else
        {
            // P1-6：显式指定 FiveMinute/Hour 时严格按该聚合级别查询；null 时由服务按跨度自动选择。
            result = await _query.QueryAsync(spec.TagIds, spec.From, spec.To, ct, spec.MaxPoints ?? 0, spec.PixelWidth ?? 0, requestedResolution).ConfigureAwait(false);
        }

        var response = new HistoryRangeResponse(result.Resolution.ToString(), result.Downsampled, result.PointLimit,
            result.Series, result.Gaps ?? [], result.Holds ?? []);
        var rows = response.Series.Sum(series => (long)series.Points.Count);
        if (Options.MaxResultRows > 0 && rows > Options.MaxResultRows)
            throw new HistoryJobLimitException(CostLimitCodes.RowLimit,
                $"历史查询结果共 {rows} 个数据点，超过上限 {Options.MaxResultRows}，请缩小时间范围或增加聚合粒度", rows);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, FileJson).Length;
        if (Options.HistoryJobMaxResultBytes > 0 && bytes > Options.HistoryJobMaxResultBytes)
            throw new HistoryJobLimitException(CostLimitCodes.OutputLimit,
                $"历史查询结果大小 {bytes} 字节超过上限 {Options.HistoryJobMaxResultBytes} 字节，请缩小时间范围或减少测点", bytes);
        return (response, rows, bytes);
    }

    private async Task UpdateProgressAsync(string id, int progress)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_jobs.TryGetValue(id, out var job) && job.Status == HistoryJobStatuses.Running)
            {
                job.Progress = progress;
                Save(job);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task FinalizeSuccessAsync(string id, HistoryRangeResponse result, long rows, long bytes)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!_jobs.TryGetValue(id, out var job) || job.Status != HistoryJobStatuses.Running) return;
            job.Status = HistoryJobStatuses.Succeeded;
            job.Progress = 100;
            job.CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            job.Result = result;
            job.ResultRows = (int)Math.Min(int.MaxValue, rows);
            job.ResultBytes = bytes;
            job.FailureReason = null;
            job.ErrorCode = null;
            Save(job);
            _logger.LogInformation("历史查询后台任务 {JobId} 完成（rows={Rows}, bytes={Bytes}, traceId={TraceId}）", id, rows, bytes, job.TraceId);
        }
        finally { _gate.Release(); }
    }

    private async Task FinalizeFailureAsync(string id, string code, string reason, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_jobs.TryGetValue(id, out var job)) return;
            // 已取消或已终态：绝不覆盖。
            if (job.Status is HistoryJobStatuses.Cancelled or HistoryJobStatuses.Succeeded or HistoryJobStatuses.Failed) return;
            if (reason.Length > MaxFailureReasonChars) reason = reason[..MaxFailureReasonChars];
            job.Status = HistoryJobStatuses.Failed;
            job.ErrorCode = code;
            job.FailureReason = reason;
            job.Result = null;
            job.CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Save(job);
            _logger.LogWarning("历史查询后台任务 {JobId} 失败：{Code} {Reason}（traceId={TraceId}）", id, code, reason, job.TraceId);
        }
        finally { _gate.Release(); }
    }

    private void EnqueueCore(HistoryJobRecord job)
    {
        if (!_queued.Add(job.Id)) return;
        // PriorityQueue 按最小值先出：Rank = 2 - Priority，使 High 先于 Normal 先于 Low，同优先级按入队顺序。
        _queue.Enqueue(job.Id, (2 - Math.Clamp(job.Priority, 0, 2), Interlocked.Increment(ref _sequence)));
        _signal.Release();
    }

    private void EnsureLoadedCore()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            Directory.CreateDirectory(JobsRoot);
            foreach (var file in Directory.EnumerateFiles(JobsRoot, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                try
                {
                    var job = JsonSerializer.Deserialize<HistoryJobRecord>(File.ReadAllText(file), FileJson);
                    if (job is null || string.IsNullOrWhiteSpace(job.Id) || job.Spec is null) continue;
                    if (string.IsNullOrWhiteSpace(job.TraceId)) job.TraceId = Guid.NewGuid().ToString("N");
                    if (job.Status == HistoryJobStatuses.Running)
                    {
                        job.Status = HistoryJobStatuses.Failed;
                        job.ErrorCode = "interrupted";
                        job.FailureReason = "服务重启，任务中断";
                        job.Result = null;
                        job.CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        Save(job);
                    }
                    _jobs[job.Id] = job;
                    if (job.Status == HistoryJobStatuses.Queued) EnqueueCore(job);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "历史查询后台任务文件损坏，已跳过：{File}", file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "历史查询后台任务目录初始化失败");
        }
    }

    private void Save(HistoryJobRecord job)
    {
        try
        {
            Directory.CreateDirectory(JobsRoot);
            var path = Path.Combine(JobsRoot, job.Id + ".json");
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(job, FileJson), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "历史查询后台任务 {JobId} 持久化失败", job.Id);
        }
    }

    private static bool CanAccess(HistoryJobRecord job, string ownerKey, bool canManageAll) =>
        canManageAll || string.Equals(job.OwnerKey, ownerKey, StringComparison.Ordinal);

    private static HistoryResolution ResolveResolution(HistoryJobSpec spec)
    {
        if (Enum.TryParse<HistoryResolution>(spec.Resolution, ignoreCase: true, out var parsed)) return parsed;
        var span = Math.Max(0, spec.To - spec.From);
        return span <= (long)TimeSpan.FromHours(6).TotalMilliseconds ? HistoryResolution.Raw
            : span <= (long)TimeSpan.FromDays(7).TotalMilliseconds ? HistoryResolution.FiveMinute
            : HistoryResolution.Hour;
    }

    private static HistoryJobView View(HistoryJobRecord job) => new(
        job.Id, job.Status, job.Progress, job.Spec.TagIds, job.Spec.From, job.Spec.To, job.Spec.Resolution,
        ((CostTaskPriority)job.Priority).ToString(), job.CreatedBy, job.CreatedAt, job.StartedAt, job.CompletedAt,
        job.CancelledAt, job.EstimatedSourceRows, job.Attempts, job.FailureReason, job.ErrorCode, job.ResultBytes,
        job.ResultRows, job.TraceId, job.Status == HistoryJobStatuses.Succeeded && job.Result is not null,
        $"/api/history/jobs/{job.Id}", $"/api/history/jobs/{job.Id}/result");

    private int RetryAfter() => Math.Clamp(Options.RetryAfterSeconds, 1, 300);

    private sealed class HistoryJobLimitException(string code, string message, long value) : Exception(message)
    {
        public string Code { get; } = code;
        public long Value { get; } = value;
    }
}

public sealed record HistoryJobEnqueueResult(HistoryJobView? Job, string? Error, CostDenial? Denial);
