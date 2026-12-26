using System.Collections.Concurrent;
using System.Diagnostics;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Server.Services;

public enum WorkerTier
{
    /// <summary>核心安全路径：采集、控制、报警、主备；故障进入安全状态，禁止重复执行。</summary>
    CoreSafety = 0,
    /// <summary>核心数据路径：历史、实时总线、审计；限流、重试、恢复。</summary>
    CoreData = 1,
    /// <summary>非核心任务：AI、报表、导出、归档；可暂停或延后。</summary>
    NonCore = 2
}

public enum WorkerHealthStatus
{
    Healthy = 0,
    Degraded = 1,
    CircuitOpen = 2,
    Stopped = 3
}

public sealed record WorkerHealthEntry(
    string Name,
    WorkerTier Tier,
    WorkerHealthStatus Status,
    int FailureCount,
    int ConsecutiveFailures,
    int RetryLimit,
    int QueueCapacity,
    int QueueDepth,
    long LastSuccessTs,
    long LastFailureTs,
    string? LastError,
    string? RunbookId = null,
    string? RunbookUrl = null,
    string? SuggestedAction = null,
    string? TraceId = null,
    string? DiagnosticBundleUrl = null);

public sealed record WorkerHealthSnapshot(
    long GeneratedTs,
    bool CoreReady,
    IReadOnlyList<string> FailedCoreWorkers,
    IReadOnlyList<WorkerHealthEntry> Workers);

/// <summary>
/// 后台服务故障边界登记：按核心安全 / 核心数据 / 非核心分级，记录失败计数、重试上限、
/// 熔断状态、最后成功时间与队列深度，并驱动 readiness 降级。
/// 未主动上报的已注册 Worker 默认视为健康（不做误报）；一旦上报失败即按分级处理。
/// </summary>
public sealed class WorkerHealthRegistry : IHealthContributor
{
    private static readonly TimeSpan CircuitCooldown = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, State> _workers = new(StringComparer.Ordinal);

    private sealed class State(string name, WorkerTier tier, int retryLimit, int queueCapacity, Action? safeStop)
    {
        public string Name { get; } = name;
        public WorkerTier Tier { get; } = tier;
        public int RetryLimit { get; } = Math.Max(1, retryLimit);
        public int QueueCapacity { get; } = Math.Max(0, queueCapacity);
        public Action? SafeStop { get; } = safeStop;
        public WorkerHealthStatus Status { get; set; } = WorkerHealthStatus.Healthy;
        public int FailureCount { get; set; }
        public int ConsecutiveFailures { get; set; }
        public int QueueDepth { get; set; }
        public long LastSuccessTs { get; set; }
        public long LastFailureTs { get; set; }
        public long OpenedTs { get; set; }
        public string? LastError { get; set; }
        public string? LastTraceId { get; set; }
        public int SafeStopCalls { get; set; }
    }

    public bool IsCoreReady => !_workers.Values.Any(IsCoreFailure);

    public void RegisterHostedServices(IEnumerable<string> hostedServiceNames)
    {
        foreach (var name in hostedServiceNames.Distinct(StringComparer.Ordinal))
            Register(name, WorkerCatalog.TierOf(name));
    }

    public void Register(string name, WorkerTier tier, int retryLimit = 3, int queueCapacity = 0, Action? safeStop = null) =>
        _workers.GetOrAdd(name, _ => new State(name, tier, retryLimit, queueCapacity, safeStop));

    public void RecordSuccess(string name)
    {
        if (!_workers.TryGetValue(name, out var state)) return;
        state.Status = WorkerHealthStatus.Healthy;
        state.ConsecutiveFailures = 0;
        state.LastSuccessTs = Scada.Core.Models.ScadaTime.NowMs();
        state.LastError = null;
    }

    public void RecordFailure(string name, string? error, bool safeStop = false)
    {
        if (!_workers.TryGetValue(name, out var state)) return;
        var now = Scada.Core.Models.ScadaTime.NowMs();
        state.FailureCount++;
        state.ConsecutiveFailures++;
        state.LastFailureTs = now;
        state.LastError = error;
        state.LastTraceId = Activity.Current is { TraceId: var trace } && trace != default
            ? trace.ToHexString()
            : ActivityTraceId.CreateRandom().ToHexString();
        if (state.ConsecutiveFailures >= state.RetryLimit)
        {
            if (state.Status != WorkerHealthStatus.CircuitOpen) state.OpenedTs = now;
            state.Status = WorkerHealthStatus.CircuitOpen;
            if (safeStop && state.SafeStopCalls == 0)
            {
                state.SafeStopCalls++;
                try { state.SafeStop?.Invoke(); } catch { }
            }
        }
        else state.Status = WorkerHealthStatus.Degraded;
    }

    public void SetQueueDepth(string name, int depth)
    {
        if (_workers.TryGetValue(name, out var state)) state.QueueDepth = Math.Max(0, depth);
    }

    public void Reset(string name)
    {
        if (!_workers.TryGetValue(name, out var state)) return;
        state.Status = WorkerHealthStatus.Healthy;
        state.ConsecutiveFailures = 0;
        state.LastError = null;
    }

    /// <summary>供后台 Worker 统一包裹单轮执行：成功记成功，异常记失败并进入安全/熔断路径。</summary>
    public async Task RunTickAsync(string name, Func<CancellationToken, Task> tick, CancellationToken cancellationToken)
    {
        try
        {
            await tick(cancellationToken);
            RecordSuccess(name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RecordFailure(name, ex.Message, safeStop: WorkerCatalog.TierOf(name) == WorkerTier.CoreSafety);
        }
    }

    public WorkerHealthSnapshot Snapshot()
    {
        var now = Scada.Core.Models.ScadaTime.NowMs();
        var entries = _workers.Values.Select(state =>
        {
            // 熔断冷却期满自动进入半开（Degraded），避免人工复位前永久卡死；
            // 仍未连续成功前 CoreReady 保持降级，直到下一次成功更新。
            if (state.Status == WorkerHealthStatus.CircuitOpen && now - state.OpenedTs > (long)CircuitCooldown.TotalMilliseconds)
                state.Status = WorkerHealthStatus.Degraded;
            var runbook = OperationalRunbooks.ForWorker(state.Name);
            var action = $"查看 /api/workers/health 与诊断包中该 Worker 的 LastError/TraceId，修复根因后等待冷却自动半开；核心安全路径故障时保持设备安全状态，不要重复下发控制。";
            return new WorkerHealthEntry(state.Name, state.Tier, state.Status, state.FailureCount,
                state.ConsecutiveFailures, state.RetryLimit, state.QueueCapacity, state.QueueDepth,
                state.LastSuccessTs, state.LastFailureTs, state.LastError,
                runbook.Id, runbook.Url, action, state.LastTraceId, OperationalRunbooks.DiagnosticBundleUrl);
        }).OrderBy(x => x.Tier).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        var failedCore = entries.Where(x => IsCoreFailure(x)).Select(x => x.Name).ToArray();
        return new WorkerHealthSnapshot(now, failedCore.Length == 0, failedCore, entries);
    }

    public IEnumerable<SystemWarning> HealthWarnings()
    {
        var snapshot = Snapshot();
        foreach (var worker in snapshot.Workers)
        {
            if (worker.Status == WorkerHealthStatus.CircuitOpen)
            {
                var runbook = OperationalRunbooks.ForWorker(worker.Name);
                yield return new SystemWarning($"worker_{worker.Name.ToLowerInvariant()}_circuit_open",
                    $"后台服务 {worker.Name} 已进入熔断（连续失败 {worker.ConsecutiveFailures} 次）：{worker.LastError}；处置建议：{worker.SuggestedAction}；处理手册：{runbook.Url}",
                    worker.Tier == WorkerTier.CoreSafety ? "error" : "warning",
                    worker.RunbookId, worker.RunbookUrl, worker.SuggestedAction, worker.TraceId, OperationalRunbooks.DiagnosticBundleUrl);
            }
            else if (worker.Tier == WorkerTier.CoreData && worker.QueueCapacity > 0 && worker.QueueDepth >= worker.QueueCapacity)
            {
                var runbook = OperationalRunbooks.ForWorker(worker.Name, "queue_full");
                yield return new SystemWarning($"worker_{worker.Name.ToLowerInvariant()}_queue_full",
                    $"后台服务 {worker.Name} 队列已满（{worker.QueueDepth}/{worker.QueueCapacity}）；处置建议：排查下游消费/数据库/网络是否变慢并查看对应模块手册；处理手册：{runbook.Url}",
                    "warning", runbook.Id, runbook.Url, runbook.SuggestedAction, worker.TraceId, OperationalRunbooks.DiagnosticBundleUrl);
            }
        }
    }

    private static bool IsCoreFailure(State state) =>
        state.Tier != WorkerTier.NonCore && (state.Status == WorkerHealthStatus.CircuitOpen || state.Status == WorkerHealthStatus.Stopped);

    private static bool IsCoreFailure(WorkerHealthEntry entry) =>
        entry.Tier != WorkerTier.NonCore && (entry.Status == WorkerHealthStatus.CircuitOpen || entry.Status == WorkerHealthStatus.Stopped);
}

/// <summary>既有 59 个后台服务的默认分级表：新增 Worker 未登记时归非核心，避免误触发核心降级。</summary>
public static class WorkerCatalog
{
    private static readonly string[] CoreSafety =
    [
        "DeviceAcquisitionPathService", "AlarmEngine", "ControlWorkflowService", "MomentaryControlService",
        "HaCoordinator", "TakeoverIntegrityWorker", "GatewayCenterService", "GatewayCollectorCoordinator",
        "ControlAuditRecoveryService", "LocalCommandLedgerReconciler"
    ];
    private static readonly string[] CoreData =
    [
        "HistoryWriterService", "AggregationService", "SignalRRealtimeBroadcaster", "AuditOutboxService",
        "ConsistencyReconciliationWorker", "SessionRevocationEventWorker", "SessionConnectionHeartbeatWorker",
        "SessionReaper", "BackupSchedulerService", "RealtimeBusCapacityMonitor"
    ];

    public static WorkerTier TierOf(string name)
    {
        if (CoreSafety.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase))) return WorkerTier.CoreSafety;
        if (CoreData.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase))) return WorkerTier.CoreData;
        return WorkerTier.NonCore;
    }
}
