using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Ai;

/// <summary>诊断任务执行器：默认调用只读诊断引擎；测试可替换为慢速/故障实现以验证取消与失败路径。</summary>
public interface IAiDiagnosisJobRunner
{
    Task<AiFaultDiagnosisResult> RunAsync(AiDiagnosisJobSpec spec, AccessContext access, IServiceProvider services, CancellationToken ct);
}

public sealed class AiDiagnosisJobRunner : IAiDiagnosisJobRunner
{
    public Task<AiFaultDiagnosisResult> RunAsync(AiDiagnosisJobSpec spec, AccessContext access, IServiceProvider services, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(spec.Kind)
            ? AiFaultDiagnosis.AskAsync(spec.Question, access, services, ct)
            : AiFaultDiagnosis.RunAsync(spec.ToDiagnosisRequest(), access, services, ct);
}

/// <summary>
/// AI 故障诊断后台任务服务。
///
/// 解决的问题：诊断查询可能跨越数周历史数据，超过 HTTP 读请求超时（30s）会直接 504。
/// 这里把长耗时诊断移出请求线程：POST 只落一条任务记录并立即返回 jobId，由后台队列用独立的
/// CancellationTokenSource 执行（不受提交请求的 RequestAborted 影响）。
///
/// 关键语义：
/// - 状态：queued → running → completed / failed / cancelled；服务重启时遗留的 running 标为 failed 并保留 traceId，
///   queued 任务自动重新入队。
/// - 取消：取消接口先原子地把状态置为 cancelled 并触发 CancellationToken；执行完成时只有在任务仍为 running
///   且未被取消时才写入结果，因此取消后绝不会继续保存结果。
/// - 失败：保存失败原因（failureReason/error）、诊断引擎返回的失败状态码与 traceId。
/// - 幂等：Idempotency-Key 按调用者隔离，重复提交同一键 + 同一请求返回原任务；同键不同请求返回 409。
/// - 持久化：任务记录（含结果）写入 {configDir}/ai-diagnosis/jobs/{id}.json（临时文件 + 原子替换），不进入配置库。
/// </summary>
public sealed class AiDiagnosisJobService(
    IServiceScopeFactory scopeFactory,
    AccessModelProvider accessModelProvider,
    IAiDiagnosisJobRunner runner,
    IOptions<ScadaSettings> options,
    ILogger<AiDiagnosisJobService> logger,
    Scada.Server.Services.CostControlService? cost = null) : BackgroundService
{
    private const int WorkerCount = 2;
    private const int MaxFailureReasonChars = 1000;
    private const int MaxConcurrentJobs = 4096;

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions FingerprintJson = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly Dictionary<string, AiDiagnosisJobRecord> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Owner, string Key), string> _idempotency = new();
    private readonly Dictionary<string, JobExecution> _running = new(StringComparer.Ordinal);
    private bool _loaded;

    private string JobsRoot => Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!, "ai-diagnosis", "jobs");

    public async Task<AiDiagnosisJobEnqueueResult> EnqueueAsync(
        AiDiagnosisJobSpec spec, string? idempotencyKey, string ownerKey, int? ownerUserId, string createdBy,
        AccessGrant[] grants, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        FileStream? keyLock = null;
        try
        {
            EnsureLoadedCore();
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                keyLock = await AcquireIdempotencyLockAsync(ownerKey, idempotencyKey, ct).ConfigureAwait(false);
                // 另一个服务实例可能刚写完同键任务：持跨进程锁后重新扫描任务目录，避免并发重复建任务。
                ReloadJobsCore();
            }
            var fingerprint = Fingerprint(spec);
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                if (_idempotency.TryGetValue((ownerKey, idempotencyKey), out var existingId)
                    && _jobs.TryGetValue(existingId, out var existing))
                {
                    if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                        return new AiDiagnosisJobEnqueueResult(View(existing), false, true, "Idempotency-Key 已被不同的诊断请求使用");
                    return new AiDiagnosisJobEnqueueResult(View(existing), true, false, null);
                }
            }

            if (_jobs.Count >= MaxConcurrentJobs)
                return new AiDiagnosisJobEnqueueResult(null, false, true, "诊断任务数量已达上限，请稍后重试");

            // 评审项 09：排队数上限 + 每日任务/AI 配额（幂等重放不重复扣配额）。
            if (cost is not null)
            {
                var retryAfter = Math.Clamp(cost.Options.RetryAfterSeconds, 1, 300);
                var queuedByUser = _jobs.Values.Count(j => j.Status is AiDiagnosisJobStatuses.Queued or AiDiagnosisJobStatuses.Running
                    && string.Equals(j.OwnerKey, ownerKey, StringComparison.Ordinal));
                var userQueueLimit = cost.Options.UserMaxQueuedJobs;
                if (userQueueLimit > 0 && queuedByUser >= userQueueLimit)
                {
                    var message = $"排队或执行中的 AI 诊断任务已达单用户上限（{queuedByUser}/{userQueueLimit}），请等待现有任务完成后再提交";
                    return new AiDiagnosisJobEnqueueResult(null, false, true, message,
                        new Scada.Server.Services.CostDenial(Scada.Server.Services.CostLimitCodes.QueueLimit, message,
                            Scada.Server.Services.CostLane.Ai, "user", userQueueLimit, queuedByUser, retryAfter));
                }
                var queuedTotal = _jobs.Values.Count(j => j.Status is AiDiagnosisJobStatuses.Queued or AiDiagnosisJobStatuses.Running);
                var siteQueueLimit = cost.Options.MaxQueuedJobs;
                if (siteQueueLimit > 0 && queuedTotal >= siteQueueLimit)
                {
                    var message = $"全站排队或执行中的 AI 诊断任务已达上限（{queuedTotal}/{siteQueueLimit}），请稍后重试";
                    return new AiDiagnosisJobEnqueueResult(null, false, true, message,
                        new Scada.Server.Services.CostDenial(Scada.Server.Services.CostLimitCodes.QueueLimit, message,
                            Scada.Server.Services.CostLane.Ai, "site", siteQueueLimit, queuedTotal, retryAfter));
                }
                if (!cost.TryConsumeQuota(Scada.Server.Services.CostLane.Ai, ownerKey, out var quotaDenial))
                    return new AiDiagnosisJobEnqueueResult(null, false, true, quotaDenial!.Message, quotaDenial);
            }

            var now = ScadaTime.NowMs();
            var job = new AiDiagnosisJobRecord
            {
                Id = "DG-" + Guid.NewGuid().ToString("N"),
                Status = AiDiagnosisJobStatuses.Queued,
                Spec = spec,
                IdempotencyKey = string.IsNullOrEmpty(idempotencyKey) ? null : idempotencyKey,
                RequestFingerprint = string.IsNullOrEmpty(idempotencyKey) ? null : fingerprint,
                OwnerKey = ownerKey,
                OwnerUserId = ownerUserId,
                CreatedBy = createdBy,
                AccessGrants = grants,
                CreatedAt = now,
                TraceId = NewTraceId()
            };
            _jobs[job.Id] = job;
            if (job.IdempotencyKey is not null) _idempotency[(ownerKey, job.IdempotencyKey)] = job.Id;
            Save(job);
            _queue.Writer.TryWrite(job.Id);
            logger.LogInformation("诊断任务 {JobId} 已入队（kind={Kind}, traceId={TraceId}）", job.Id, spec.Kind, job.TraceId);
            return new AiDiagnosisJobEnqueueResult(View(job), false, false, null);
        }
        finally
        {
            keyLock?.Dispose();
            _gate.Release();
        }
    }

    private async Task<FileStream> AcquireIdempotencyLockAsync(string ownerKey, string key, CancellationToken ct)
    {
        var directory = Path.Combine(Path.GetDirectoryName(JobsRoot)!, "locks");
        Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ownerKey + "\n" + key)))[..32];
        var path = Path.Combine(directory, hash + ".lock");
        var deadline = Environment.TickCount64 + 15_000;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
        }
    }

    // 持锁后的增量加载：只合并磁盘上新增的任务文件，不重新入队别的实例正在执行的任务。
    private void ReloadJobsCore()
    {
        try
        {
            if (!Directory.Exists(JobsRoot)) return;
            foreach (var file in Directory.EnumerateFiles(JobsRoot, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (_jobs.ContainsKey(id)) continue;
                try
                {
                    var job = JsonSerializer.Deserialize<AiDiagnosisJobRecord>(File.ReadAllText(file), FileJson);
                    if (job is null || string.IsNullOrWhiteSpace(job.Id) || job.Spec is null) continue;
                    if (string.IsNullOrWhiteSpace(job.TraceId)) job.TraceId = NewTraceId();
                    _jobs[job.Id] = job;
                    if (!string.IsNullOrEmpty(job.IdempotencyKey) && !string.IsNullOrWhiteSpace(job.OwnerKey))
                        _idempotency[(job.OwnerKey, job.IdempotencyKey)] = job.Id;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "诊断任务文件 {File} 读取失败，已跳过", file);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "诊断任务目录重新加载失败：{Root}", JobsRoot);
        }
    }

    public async Task<AiDiagnosisJobSnapshot?> GetAsync(string id, string ownerKey, bool canManageAll, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || !CanAccess(job, ownerKey, canManageAll)) return null;
            var result = job.Status == AiDiagnosisJobStatuses.Completed ? job.Result : null;
            return new AiDiagnosisJobSnapshot(View(job), result, job.Spec.Format);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiDiagnosisJobCancelResult> CancelAsync(string id, string ownerKey, bool canManageAll, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || !CanAccess(job, ownerKey, canManageAll))
                return new AiDiagnosisJobCancelResult(null, null);
            if (job.Status == AiDiagnosisJobStatuses.Cancelled)
                return new AiDiagnosisJobCancelResult(View(job), null);
            if (job.Status is AiDiagnosisJobStatuses.Completed or AiDiagnosisJobStatuses.Failed)
                return new AiDiagnosisJobCancelResult(View(job), "任务已结束，不能取消");

            var now = ScadaTime.NowMs();
            job.Status = AiDiagnosisJobStatuses.Cancelled;
            job.CompletedAt = now;
            job.CancelledAt = now;
            job.Result = null;
            job.FailureReason = null;
            job.Error = null;
            job.FailureStatus = null;
            Save(job);
            if (_running.TryGetValue(id, out var execution))
            {
                try { execution.Cts.Cancel(); }
                catch (ObjectDisposedException) { /* 任务恰好结束，状态已是终态 */ }
            }
            logger.LogInformation("诊断任务 {JobId} 已取消（traceId={TraceId}）", job.Id, job.TraceId);
            return new AiDiagnosisJobCancelResult(View(job), null);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 先加载持久化任务并重排 queued 任务，再启动工作循环。
        await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "诊断任务恢复失败");
        }
        finally
        {
            _gate.Release();
        }

        var workers = Enumerable.Range(0, WorkerCount)
            .Select(_ => Task.Run(() => WorkerLoopAsync(stoppingToken), CancellationToken.None))
            .ToArray();
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 宿主正常停止。
        }
    }

    private async Task WorkerLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await RunJobAsync(id, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "诊断任务 {JobId} 执行循环异常", id);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 宿主正常停止。
        }
    }

    private async Task RunJobAsync(string id, CancellationToken stoppingToken)
    {
        // ── 1. 原子认领：仅 queued → running，已被取消或已结束的任务直接跳过 ──
        AiDiagnosisJobSpec spec;
        AccessGrant[] grants;
        int? ownerUserId;
        string ownerKey;
        string traceId;
        JobExecution execution;
        await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job) || job.Status != AiDiagnosisJobStatuses.Queued) return;
            job.Status = AiDiagnosisJobStatuses.Running;
            job.StartedAt = ScadaTime.NowMs();
            job.Attempts++;
            execution = new JobExecution();
            _running[id] = execution;
            spec = job.Spec;
            grants = job.AccessGrants;
            ownerUserId = job.OwnerUserId;
            ownerKey = job.OwnerKey ?? "anonymous";
            traceId = job.TraceId;
            Save(job);
        }
        finally
        {
            _gate.Release();
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(execution.Cts.Token, stoppingToken);
        using var activity = StartJobActivity(traceId, id);
        using (logger.BeginScope(new Dictionary<string, object?> { ["JobId"] = id, ["TraceId"] = traceId }))
        {
            try
            {
                var access = await BuildAccessAsync(ownerUserId, grants, linked.Token).ConfigureAwait(false);
                using var scope = scopeFactory.CreateScope();
                // 评审项 09：后台 AI 诊断与同步 AI 查询共用 AI 分区并发上限，以低优先级让行前台查询，
                // 避免诊断任务把 AI 分区占满导致实时/前台请求排队。
                using var costLease = cost is null
                    ? null
                    : await cost.AcquireAsync(Scada.Server.Services.CostLane.Ai, ownerKey,
                        Scada.Server.Services.CostTaskPriority.Low, linked.Token, consumeQuota: false).ConfigureAwait(false);
                var result = await runner.RunAsync(spec, access, scope.ServiceProvider, linked.Token).ConfigureAwait(false);
                await FinalizeAsync(id, result, null, null).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                await FinalizeAsync(id, null, null,
                    stoppingToken.IsCancellationRequested ? "服务停止，任务中断" : null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "诊断任务 {JobId} 执行异常（traceId={TraceId}）", id, traceId);
                await FinalizeAsync(id, null, ex, null).ConfigureAwait(false);
            }
            finally
            {
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try { _running.Remove(id); }
                finally { _gate.Release(); }
                execution.Dispose();
            }
        }
    }

    private async Task<AccessContext> BuildAccessAsync(int? ownerUserId, AccessGrant[] grants, CancellationToken ct)
    {
        // 提交人仍是登录用户时使用当前权限模型（权限被撤销后任务按新权限执行）；
        // API 密钥任务用提交时固化的授权范围重建 AccessContext。
        if (ownerUserId is int userId) return await accessModelProvider.ForUserAsync(userId, ct).ConfigureAwait(false);
        var model = await accessModelProvider.GetAsync(ct).ConfigureAwait(false);
        return new AccessContext(null, grants, model);
    }

    private async Task FinalizeAsync(string id, AiFaultDiagnosisResult? result, Exception? error, string? interruptReason)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            EnsureLoadedCore();
            if (!_jobs.TryGetValue(id, out var job)) return;
            // 取消（或已是终态）后到达的任何结果一律丢弃：绝不覆盖 cancelled，也绝不保存结果。
            if (job.Status != AiDiagnosisJobStatuses.Running) return;

            job.CompletedAt = ScadaTime.NowMs();
            if (interruptReason is null && error is null && result?.Report is not null)
            {
                job.Status = AiDiagnosisJobStatuses.Completed;
                job.Result = result.Report;
                job.FailureReason = null;
                job.Error = null;
                job.FailureStatus = null;
                if (string.IsNullOrWhiteSpace(job.Spec.Kind) && !string.IsNullOrWhiteSpace(result.Report.Diagnosis))
                    job.Spec = job.Spec with { Kind = result.Report.Diagnosis };
                Save(job);
                logger.LogInformation("诊断任务 {JobId} 完成（traceId={TraceId}）", id, job.TraceId);
            }
            else
            {
                var reason = interruptReason
                    ?? error?.Message
                    ?? result?.Error
                    ?? "诊断失败";
                if (string.IsNullOrWhiteSpace(reason)) reason = error?.GetType().Name ?? "诊断失败";
                if (reason.Length > MaxFailureReasonChars) reason = reason[..MaxFailureReasonChars];
                job.Status = AiDiagnosisJobStatuses.Failed;
                job.Result = null;
                job.FailureReason = reason;
                job.Error = reason;
                job.FailureStatus = result?.Status;
                Save(job);
                logger.LogWarning("诊断任务 {JobId} 失败：{Reason}（traceId={TraceId}）", id, reason, job.TraceId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureLoadedCore()
    {
        if (_loaded) return;
        try
        {
            Directory.CreateDirectory(JobsRoot);
            foreach (var file in Directory.EnumerateFiles(JobsRoot, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                try
                {
                    var job = JsonSerializer.Deserialize<AiDiagnosisJobRecord>(File.ReadAllText(file), FileJson);
                    if (job is null || string.IsNullOrWhiteSpace(job.Id) || job.Spec is null) continue;
                    if (string.IsNullOrWhiteSpace(job.TraceId)) job.TraceId = NewTraceId();
                    if (job.Status == AiDiagnosisJobStatuses.Running)
                    {
                        // 上次进程退出时仍在运行的任务无法恢复现场，明确标失败并保留失败原因与 traceId。
                        job.Status = AiDiagnosisJobStatuses.Failed;
                        job.Result = null;
                        job.FailureReason = "服务重启，任务中断";
                        job.Error = job.FailureReason;
                        job.CompletedAt = ScadaTime.NowMs();
                        Save(job);
                    }
                    if (job.Status == AiDiagnosisJobStatuses.Queued && _jobs.Count < MaxConcurrentJobs)
                        _queue.Writer.TryWrite(job.Id);
                    _jobs[job.Id] = job;
                    if (!string.IsNullOrEmpty(job.IdempotencyKey) && !string.IsNullOrWhiteSpace(job.OwnerKey))
                        _idempotency[(job.OwnerKey, job.IdempotencyKey)] = job.Id;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "诊断任务文件 {File} 读取失败，已跳过", file);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "诊断任务目录加载失败：{Root}", JobsRoot);
        }
        finally
        {
            _loaded = true;
        }
    }

    private void Save(AiDiagnosisJobRecord job)
    {
        try
        {
            Directory.CreateDirectory(JobsRoot);
            var path = Path.Combine(JobsRoot, job.Id + ".json");
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, JsonSerializer.Serialize(job, FileJson));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "诊断任务 {JobId} 持久化失败", job.Id);
        }
    }

    private static bool CanAccess(AiDiagnosisJobRecord job, string ownerKey, bool canManageAll) =>
        canManageAll || string.Equals(job.OwnerKey, ownerKey, StringComparison.Ordinal);

    private static AiDiagnosisJobView View(AiDiagnosisJobRecord job) => new(
        job.Id,
        job.Id,
        job.Status,
        job.Status,
        job.Spec.Kind,
        job.Spec.Question,
        job.IdempotencyKey,
        job.CreatedAt,
        job.StartedAt,
        job.CompletedAt,
        job.CancelledAt,
        job.Attempts,
        job.FailureReason,
        job.FailureReason ?? job.Error,
        job.FailureStatus,
        job.TraceId,
        job.Status == AiDiagnosisJobStatuses.Completed && job.Result is not null,
        $"/api/diagnosis/jobs/{job.Id}/result");

    private static string Fingerprint(AiDiagnosisJobSpec spec)
    {
        var json = JsonSerializer.Serialize(spec, FingerprintJson);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static string NewTraceId()
    {
        if (Activity.Current is { TraceId: var traceId } && traceId != default)
            return traceId.ToHexString();
        return ActivityTraceId.CreateRandom().ToHexString();
    }

    private static Activity? StartJobActivity(string traceId, string jobId)
    {
        var activity = new Activity($"diagnosis-job:{jobId}").SetIdFormat(ActivityIdFormat.W3C);
        if (traceId.Length == 32)
        {
            try { activity.SetParentId(ActivityTraceId.CreateFromString(traceId.AsSpan()), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded); }
            catch (FormatException) { /* traceId 非标准 W3C 格式时仅作为日志字段使用 */ }
        }
        activity.Start();
        return activity;
    }

    private sealed class JobExecution : IDisposable
    {
        public CancellationTokenSource Cts { get; } = new();

        public void Dispose()
        {
            try { Cts.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }
}
