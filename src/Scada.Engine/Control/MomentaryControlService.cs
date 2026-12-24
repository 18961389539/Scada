using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Health;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Control;

// 点动租约的持久化状态：把设备执行结果与运行库同步结果分开表达。
// 已持久化：运行库行与内存租约一致；待同步：内存变更等待后台对账写入；同步失败：写入失败，保留内存租约并继续重试；
// 释放待确认：释放已请求或失败重试中，运行库行保留到设备确认释放；释放完成但记录待清理：设备已确认释放，残留行由后台继续清理。
public enum MomentaryLeasePersistenceState
{
    Persisted,
    PendingSync,
    SyncFailed,
    ReleasePending,
    ReleasedRowCleanupPending
}

// 持久化对账问题快照：同步异常与残留记录清理异常都保留原因、次数与下次重试时间，供健康中心与运维诊断使用。
public sealed record MomentaryPersistenceIssue(
    Guid LeaseId, int TagId, MomentaryLeasePersistenceState State, string? Error,
    long FirstFailedTs, long LastFailedTs, int Attempts, long NextRetryTs, bool RowMayRemain);

public sealed record MomentaryResult(
    ControlSubmissionResult Result, Guid? LeaseId = null,
    MomentaryLeasePersistenceState? PersistenceState = null, string? PersistenceError = null)
{
    // 设备执行结果与持久化结果分别判断：设备已动作但激活同步失败时，Result.Success 为 true 而 PersistenceOk 为 false。
    public bool PersistenceOk => PersistenceError is null && PersistenceState is null or MomentaryLeasePersistenceState.Persisted;
}

// 点动释放的明确结果：过期、重复、错配的释放请求只返回幂等/拒绝结果，绝不回退匹配同测点的新租约。
public enum ReleaseStatus
{
    Released,
    AlreadyReleased,
    LeaseExpired,
    LeaseMismatch,
    ReleasePending,
    ReleaseFailed
}

public sealed record MomentaryReleaseResult(
    bool Success, string Message, ReleaseStatus Status, Guid LeaseId, int TagId, int? LeaseTagId = null,
    double? ReadBack = null, GatewayCommandOutcome? Outcome = null, Guid? CommandId = null,
    MomentaryLeasePersistenceState? PersistenceState = null, string? PersistenceError = null,
    string? ErrorCode = null, string? CorrelationId = null);

public sealed record MomentaryReleaseBeforeDeleteResult(bool Success, string? Error, IReadOnlyList<int> FailedTagIds)
{
    public static MomentaryReleaseBeforeDeleteResult Ok { get; } = new(true, null, []);
}

// 点动与瞬时按钮的保持租约：按下成功后由看门狗按期释放，瞬时按钮在脉冲宽度后自动释放。
// 释放跳过联锁以保证失电优先；同一测点同时只允许一个点动租约。
// 租约写入运行库，进程崩溃或掉电后启动先补写释放值，避免现场输出停在“按下”状态。
public sealed record MomentaryLeaseStatus(
    Guid Id, int TagId, int? DeviceId, double ReleaseValue, string Source, string UserName,
    MomentaryLeaseKind Kind, MomentaryLeaseState State, long CreatedTs, long ExpiresTs, bool ReleaseRetrying,
    MomentaryLeasePersistenceState PersistenceState = MomentaryLeasePersistenceState.Persisted,
    string? PersistenceError = null);

public sealed class MomentaryControlService : BackgroundService, IHealthContributor
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShutdownReleaseBudget = TimeSpan.FromSeconds(10);
    private const long RecoveryRetryMs = 10_000;
    private const long ReleaseRetryMs = 1_000;
    private const long ReconcileIntervalMs = 1_000;
    private const long PersistenceRetryMs = 1_000;
    private static readonly TimeSpan PersistenceOpTimeout = TimeSpan.FromSeconds(3);
    private const int MaxEndedLeases = 4096;
    private const int MaxErrorLength = 300;
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public const string WarningCode = "momentary_lease_unreleased";
    public const string PersistenceWarningCode = "momentary_lease_persistence_failed";
    public const string CleanupWarningCode = "momentary_lease_cleanup_pending";
    private readonly ControlCommandService _commands;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly ILogger<MomentaryControlService> _logger;
    private readonly MomentaryReleaseScheduler _scheduler;
    // 按测点保证同一时刻只有一个活动租约；按租约编号严格定位，杜绝按测点兜底释放新租约。
    private readonly ConcurrentDictionary<int, Lease> _leases = new();
    private readonly ConcurrentDictionary<Guid, Lease> _leasesById = new();
    // 已结束租约的有界历史：用于区分幂等重复释放、已过期租约与从未存在的编号。
    private readonly ConcurrentDictionary<Guid, EndedLease> _ended = new();
    private readonly ConcurrentQueue<Guid> _endedOrder = new();
    private readonly object _endedGate = new();
    private readonly object _recoveryGate = new();
    private readonly List<Lease> _recoveryPending = [];
    // 释放已完成但运行库行删除失败的待清理记录：保留异常原因并持续后台重试，清理成功前不丢弃。
    private readonly Dictionary<Guid, PendingRowCleanup> _cleanupPending = new();
    private readonly object _cleanupGate = new();
    // 串行化开放租约/持久化问题快照发布，避免并发发布时旧快照覆盖新快照。
    private readonly object _snapshotGate = new();
    private TimeSpan _sweepInterval = SweepInterval;
    private TimeSpan _startTimeout = StartTimeout;
    private TimeSpan _releaseAttemptTimeout = TimeSpan.FromSeconds(5);
    private long _releaseRetryMs = ReleaseRetryMs;
    private long _recoveryRetryMs = RecoveryRetryMs;
    private long _reconcileIntervalMs = ReconcileIntervalMs;
    private long _persistenceRetryMs = PersistenceRetryMs;
    private TimeSpan _persistenceOpTimeout = PersistenceOpTimeout;
    private long _generationSeed;
    private volatile bool _recoveryLoaded;
    private long _nextRecoveryAttemptTs;
    private long _nextReconcileTs;
    private int _recoveryWorkRunning;
    private int _reconcileRunning;
    private volatile IReadOnlyList<MomentaryLeaseStatus> _openSnapshot = [];
    private volatile IReadOnlyList<MomentaryPersistenceIssue> _persistenceIssues = [];

    public MomentaryControlService(ControlCommandService commands, IDbContextFactory<RuntimeDbContext> runtimeFactory, ILogger<MomentaryControlService> logger,
        MomentaryReleaseScheduler? scheduler = null)
    {
        _commands = commands;
        _runtimeFactory = runtimeFactory;
        _logger = logger;
        _scheduler = scheduler ?? new MomentaryReleaseScheduler();
    }

    // 供故障注入/加速测试缩短超时与扫描周期；生产使用默认值（按下超时 15 秒、释放尝试 5 秒、重试 1 秒）。
    internal TimeSpan SweepIntervalForTest { get => _sweepInterval; set => _sweepInterval = value; }
    internal TimeSpan StartTimeoutForTest { get => _startTimeout; set => _startTimeout = value; }
    internal TimeSpan ReleaseAttemptTimeoutForTest { get => _releaseAttemptTimeout; set => _releaseAttemptTimeout = value; }
    internal long ReleaseRetryMsForTest { get => _releaseRetryMs; set => _releaseRetryMs = value; }
    internal long RecoveryRetryMsForTest { get => _recoveryRetryMs; set => _recoveryRetryMs = value; }
    internal long ReconcileIntervalMsForTest { get => _reconcileIntervalMs; set => _reconcileIntervalMs = value; }
    internal long PersistenceRetryMsForTest { get => _persistenceRetryMs; set => _persistenceRetryMs = value; }
    internal TimeSpan PersistenceOpTimeoutForTest { get => _persistenceOpTimeout; set => _persistenceOpTimeout = value; }

    public MomentaryReleaseDiagnosticsSnapshot GetReleaseDiagnostics() => _scheduler.Snapshot();

    // 当前未解决的持久化对账问题快照（同步失败/待同步租约与待清理残留记录）。
    public IReadOnlyList<MomentaryPersistenceIssue> ListPersistenceIssues() => _persistenceIssues;

    // 测试用：直接驱动一次后台对账（正常运行时由看门狗/失败触发自动执行）。
    internal Task ReconcilePersistenceForTestAsync() => ReconcilePersistenceOnceAsync();

    public Task<MomentaryResult> PressAsync(int tagId, double value, double releaseValue, int maxHoldMs, ControlActor actor,
        string source, Guid? requestId, bool confirmed, CancellationToken ct) =>
        StartLeaseAsync(MomentaryLeaseKind.Press, maxHoldMs, tagId, value, releaseValue, actor, source, requestId, confirmed, "点动按下", ct);

    public Task<MomentaryResult> PulseAsync(int tagId, double value, double releaseValue, int pulseMs, ControlActor actor,
        string source, Guid? requestId, bool confirmed, CancellationToken ct) =>
        StartLeaseAsync(MomentaryLeaseKind.Pulse, pulseMs, tagId, value, releaseValue, actor, source, requestId, confirmed, "瞬时按下", ct);

    // 普通点动与瞬时按钮统一入口：相同的登记、按下超时判定、释放请求优先、迟到响应识别与补偿释放规则。
    private async Task<MomentaryResult> StartLeaseAsync(MomentaryLeaseKind kind, int holdMs, int tagId, double value, double releaseValue,
        ControlActor actor, string source, Guid? requestId, bool confirmed, string action, CancellationToken ct)
    {
        var lease = NewLease(tagId, releaseValue, actor, source, kind, requestId);
        if (!TryRegisterLease(lease, out var duplicateId))
            return new(new(false, duplicateId ? "该命令编号已使用，请重新发起" : "该测点已由另一次点动保持，请先释放",
                Outcome: GatewayCommandOutcome.NotSent,
                ErrorCode: duplicateId ? "control.momentary.command_id_used" : "control.momentary.tag_busy",
                CorrelationId: Scada.Core.Security.CorrelationContext.Current));
        PublishOpenSnapshot();
        var persisted = await PersistNewAsync(lease, ct);
        if (!persisted.Success)
        {
            RemoveLease(lease);
            PublishOpenSnapshot();
            // 租约创建失败：绝不发送按下命令。旧行占用与运行库写入失败分别给出明确原因，并区分设备结果与持久化结果。
            if (persisted.Leftover)
                return new(new(false, "该测点存在未释放的旧点动租约，请先确认现场并完成释放", Outcome: GatewayCommandOutcome.NotSent,
                        ErrorCode: "control.momentary.lease_leftover", CorrelationId: Scada.Core.Security.CorrelationContext.Current),
                    PersistenceError: "该测点存在未释放的旧点动租约");
            return new(new(false, $"点动租约创建失败，未发送按下命令：{persisted.Error}", Outcome: GatewayCommandOutcome.NotSent,
                    ErrorCode: "control.momentary.persistence_failed", CorrelationId: Scada.Core.Security.CorrelationContext.Current),
                PersistenceState: MomentaryLeasePersistenceState.SyncFailed, PersistenceError: persisted.Error);
        }

        ControlSubmissionResult result;
        try { result = await _commands.SubmitMomentaryPressAsync(tagId, value, actor, source, lease.Id, confirmed, action, ct); }
        catch (Exception ex)
        {
            // 请求异常/取消无法证明按下没有下发：按结果未知继续追踪并确保释放，再向上抛出原异常。
            await CompletePressAsync(lease, new ControlSubmissionResult(false, $"按下结果未知：{ex.Message}", Outcome: GatewayCommandOutcome.Unknown, CommandId: lease.Id), holdMs);
            throw;
        }
        return await CompletePressAsync(lease, result, holdMs);
    }

    // 按下返回后的唯一收口入口：先校验代次/是否已结束，再决定激活、释放优先、失败补写或迟到响应补偿。
    private async Task<MomentaryResult> CompletePressAsync(Lease lease, ControlSubmissionResult result, int holdMs)
    {
        var mayHavePressed = result.Success || result.Outcome != GatewayCommandOutcome.NotSent;
        var isLate = false;
        var activated = false;
        var cleanNotSent = false;
        var releaseMode = "";
        var expiresTs = 0L;
        Task<ControlSubmissionResult>? releaseTask = null;
        lock (lease)
        {
            if (lease.Ended || !IsCurrentLeaseLocked(lease))
            {
                // 租约已被超时/人工/变更前释放/服务停止流程终止：迟到响应禁止重新激活。
                isLate = true;
            }
            else if (lease.Releasing)
            {
                // 在途释放可能早于这次按下写入落盘：成功后必须再补写一次释放，且不能把租约写回 Active。
                if (mayHavePressed) lease.NeedsExtraRelease = true;
                releaseTask = lease.ReleasingCompletion?.Task;
                releaseMode = mayHavePressed ? "late" : "notSentDuringRelease";
            }
            else if (!mayHavePressed)
            {
                // 确认未下发：从未产生输出，直接关闭租约；不写释放值。
                lease.Ended = true;
                lease.Starting = false;
                RemoveLease(lease);
                cleanNotSent = true;
            }
            else if (result.Success && lease.Starting && !lease.ReleaseRequested && lease.NextRetryTs == 0)
            {
                lease.Starting = false;
                expiresTs = ScadaTime.NowMs() + holdMs;
                lease.ExpiresTs = expiresTs;
                activated = true;
            }
            else
            {
                // 释放请求优先：不进入 Active；释放写安排在按下响应之后执行。
                if (!result.Success)
                {
                    releaseMode = "failure";
                    releaseTask = ReleaseClaimedOrWaitAsync(lease, result.Outcome == GatewayCommandOutcome.Unknown ? "按下结果未知" : "按下失败后释放", lease.Actor, ReleaseStatus.AlreadyReleased);
                }
                else if (lease.Starting && lease.ReleaseRequested)
                {
                    releaseMode = "early";
                    releaseTask = ReleaseClaimedOrWaitAsync(lease, "按下完成前已请求释放", lease.Actor, ReleaseStatus.AlreadyReleased);
                }
                else
                {
                    releaseMode = "late";
                    releaseTask = ReleaseClaimedOrWaitAsync(lease, "按下完成后补写释放", lease.Actor, ReleaseStatus.AlreadyReleased);
                }
            }
        }

        if (isLate)
        {
            if (!mayHavePressed) return new(result);
            var released = await CompensateLatePressAsync(lease, "迟到按下响应补写释放");
            return LateResult(result, released, lease.Id);
        }
        if (cleanNotSent)
        {
            var cleanupError = await DeleteLeaseRowAsync(lease.Id, lease.TagId);
            PublishOpenSnapshot();
            if (cleanupError is not null)
                return new(result with { Message = $"{result.Message}；租约记录删除失败，已登记后台清理：{cleanupError}" }, lease.Id,
                    MomentaryLeasePersistenceState.ReleasedRowCleanupPending, cleanupError);
            return new(result);
        }
        if (activated)
        {
            var persistence = await MarkActiveAsync(lease, expiresTs);
            PublishOpenSnapshot();
            var message = lease.Kind == MomentaryLeaseKind.Pulse ? $"{result.Message}，{holdMs} 毫秒后自动释放" : result.Message;
            // 设备执行结果与持久化结果分开返回：设备可能已按下，但激活记录同步失败时必须明确提示并交给后台对账。
            if (!persistence.Success)
                message = $"{message}；设备已按下，但租约激活记录同步失败，已转入后台对账，释放保障继续生效";
            return new(result with { Message = message }, lease.Id, persistence.State, persistence.Error);
        }
        if (releaseMode == "notSentDuringRelease")
        {
            PublishOpenSnapshot();
            return new(result);
        }
        if (releaseTask is null)
        {
            PublishOpenSnapshot();
            return new(result, lease.Id);
        }
        var done = await releaseTask;
        if (releaseMode == "late") return LateResult(result, done, lease.Id);
        if (releaseMode == "early")
            return new(result with { Success = done.Success, Message = $"已按下；收到提前释放请求并已释放{(done.Success ? "" : $"失败：{done.Message}")}" }, lease.Id);
        var failureMessage = done.Success ? $"{result.Message}；已补写释放值" : $"{result.Message}；补写释放未完成：{done.Message}";
        return new(result with { Message = failureMessage }, lease.Id);
    }

    private static MomentaryResult LateResult(ControlSubmissionResult pressResult, ControlSubmissionResult released, Guid leaseId) =>
        released.Success
            ? new(pressResult with { Success = pressResult.Success, Message = $"{pressResult.Message}；按下响应迟到，原租约已终止；已核对并补写释放值" }, leaseId)
            : new(pressResult with { Success = false, Message = $"{pressResult.Message}；按下响应迟到，原租约已终止；补写释放未完成：{released.Message}" }, leaseId);

    // 迟到按下响应到达时旧租约已关闭。若测点空闲，用新编号+新代次创建只承担释放的补偿租约并落库追踪；
    // 若测点已有新代次租约，则把补写释放并入当前租约（强制释放/成功后补写），绝不复活旧租约。
    private async Task<ControlSubmissionResult> CompensateLatePressAsync(Lease oldLease, string reason)
    {
        while (true)
        {
            if (_leases.TryGetValue(oldLease.TagId, out var current))
            {
                if (current.Ended)
                {
                    RemoveLease(current);
                    continue;
                }
                Task<ControlSubmissionResult>? sharedTask = null;
                lock (current)
                {
                    if (current.Ended || !IsCurrentLeaseLocked(current)) continue;
                    current.ReleaseRequested = true;
                    if (current.Releasing)
                    {
                        current.NeedsExtraRelease = true;
                        sharedTask = current.ReleasingCompletion?.Task;
                    }
                }
                if (sharedTask is null)
                    sharedTask = ReleaseClaimedOrWaitAsync(current, "迟到响应强制释放", current.Actor, ReleaseStatus.AlreadyReleased);
                PublishOpenSnapshot();
                var shared = await sharedTask;
                return shared.Success ? new(true, "点动已释放") : shared;
            }

            var compensation = NewCompensationLease(oldLease);
            if (!TryRegisterLease(compensation, out _)) continue;
            PublishOpenSnapshot();
            var persisted = await PersistNewAsync(compensation, CancellationToken.None);
            if (!persisted.Success)
            {
                // 极限竞态：旧租约行删除尚未落盘。先清理旧行再试一次，避免唯一索引冲突丢失补偿义务。
                await DeleteLeaseRowAsync(oldLease.Id, oldLease.TagId);
                persisted = await PersistNewAsync(compensation, CancellationToken.None);
            }
            if (!persisted.Success)
            {
                lock (compensation)
                {
                    compensation.Starting = false;
                    compensation.ReleaseRequested = true;
                    compensation.NextRetryTs = ScadaTime.NowMs();
                }
                RemoveLease(compensation);
                lock (_recoveryGate) { if (!_recoveryPending.Any(x => x.Id == compensation.Id)) _recoveryPending.Add(compensation); }
                PublishOpenSnapshot();
                return new(false, WithReleaseRetryHint("迟到按下响应的补写释放暂未落盘"), Outcome: GatewayCommandOutcome.Unknown,
                    ErrorCode: "control.release.unknown", CorrelationId: Scada.Core.Security.CorrelationContext.Current);
            }
            var released = await ReleaseClaimedOrWaitAsync(compensation, reason, compensation.Actor, ReleaseStatus.AlreadyReleased);
            PublishOpenSnapshot();
            return released;
        }
    }

    // 删除或改写点动目标前的失电优先释放：跳过联锁，释放成功后再允许变更。释放失败则拒绝本次变更。
    public Task<MomentaryReleaseBeforeDeleteResult> ReleaseBeforeDeleteAsync(IEnumerable<int> tagIds, CancellationToken ct) =>
        ReleaseBeforeChangeAsync(tagIds, "删除", ct);

    public async Task<MomentaryReleaseBeforeDeleteResult> ReleaseBeforeChangeAsync(IEnumerable<int> tagIds, string action, CancellationToken ct)
    {
        var ids = tagIds.Distinct().ToArray();
        if (ids.Length == 0) return MomentaryReleaseBeforeDeleteResult.Ok;

        List<MomentaryLease> rows;
        await using (var db = await _runtimeFactory.CreateDbContextAsync(ct))
            rows = await db.MomentaryLeases.AsNoTracking().Where(x => ids.Contains(x.TagId)).ToListAsync(ct);

        var failed = new List<(int TagId, string Message)>();
        var handled = new HashSet<int>();
        var pending = new List<(int TagId, Task<ControlSubmissionResult> Task)>();
        foreach (var id in ids)
        {
            if (!_leases.TryGetValue(id, out var lease)) continue;
            handled.Add(id);
            pending.Add((id, ReleaseClaimedOrWaitAsync(lease, "配置变更前失电优先释放", lease.Actor, ReleaseStatus.LeaseExpired, MomentaryReleaseKind.BeforeChange)));
        }

        foreach (var row in rows)
        {
            if (handled.Contains(row.TagId) || _leases.ContainsKey(row.TagId)) continue;
            var lease = LeaseFrom(row);
            var tagId = row.TagId;
            var item = NewWorkItem(lease, "配置变更前失电优先释放", MomentaryReleaseLane.Normal, MomentaryReleaseKind.BeforeChange, ScadaTime.NowMs(), async _ =>
            {
                var result = await ExecuteReleaseAsync(lease, "配置变更前失电优先释放", ct);
                if (result.Success)
                {
                    lock (_recoveryGate) _recoveryPending.RemoveAll(x => x.Id == lease.Id);
                    RememberEnded(lease, ReleaseStatus.LeaseExpired);
                    await DeleteLeaseRowAsync(lease.Id, lease.TagId);
                }
                return result;
            });
            pending.Add((tagId, _scheduler.Enqueue(item)));
        }

        if (pending.Count > 0)
        {
            await Task.WhenAll(pending.Select(x => x.Task));
            foreach (var (tagId, task) in pending)
            {
                var result = await task;
                if (!result.Success) failed.Add((tagId, result.Message));
            }
        }

        if (failed.Count == 0) return MomentaryReleaseBeforeDeleteResult.Ok;
        var tags = string.Join("、", failed.Select(item => $"#{item.TagId}").Distinct());
        return new(false, $"点动输出尚未释放（测点 {tags}），请核对现场后再{action}", failed.Select(item => item.TagId).Distinct().ToArray());
    }

    // 操作人释放：严格按租约编号匹配并校验租约所属测点，绝不回退按测点查找当前租约。
    // 已结束租约返回幂等结果；编号与测点不一致直接拒绝并记录诊断；未建立完成的租约只登记提前释放请求。
    public async Task<MomentaryReleaseResult> ReleaseAsync(Guid leaseId, int tagId, ControlActor actor, CancellationToken ct)
    {
        if (leaseId == Guid.Empty)
            return new(false, "点动释放缺少租约编号", ReleaseStatus.LeaseMismatch, leaseId, tagId,
                ErrorCode: "control.momentary.lease_missing", CorrelationId: Scada.Core.Security.CorrelationContext.Current);
        if (!_leasesById.TryGetValue(leaseId, out var lease))
        {
            if (FindRecoveryPending(leaseId) is { } pending)
            {
                if (pending.TagId != tagId) return await MismatchAsync(leaseId, tagId, pending.TagId, actor);
                return new(true, "该点动释放未完成，正在自动重试释放", ReleaseStatus.ReleasePending, leaseId, tagId, pending.TagId,
                    PersistenceState: MomentaryLeasePersistenceState.ReleasePending);
            }
            if (_ended.TryGetValue(leaseId, out var ended))
            {
                if (ended.TagId != tagId) return await MismatchAsync(leaseId, tagId, ended.TagId, actor);
                return WithPersistence(leaseId, EndedResult(leaseId, tagId, ended.TagId, ended.Status));
            }
            return new(true, "点动租约不存在或已失效，未执行任何释放", ReleaseStatus.LeaseExpired, leaseId, tagId);
        }
        if (lease.TagId != tagId) return await MismatchAsync(leaseId, tagId, lease.TagId, actor);

        Task<ControlSubmissionResult>? inProgress = null;
        lock (lease)
        {
            if (lease.Ended) return WithPersistence(leaseId, EndedResult(leaseId, tagId, lease.TagId, lease.EndStatus ?? ReleaseStatus.LeaseExpired));
            if (lease.Releasing)
            {
                inProgress = lease.ReleasingCompletion?.Task;
                if (inProgress is null) return new(true, "正在释放", ReleaseStatus.ReleasePending, leaseId, tagId, lease.TagId, PersistenceState: MomentaryLeasePersistenceState.ReleasePending);
            }
            else if (lease.Starting)
            {
                lease.ReleaseRequested = true;
                return new(true, "已请求释放，按下完成后立即释放", ReleaseStatus.ReleasePending, leaseId, tagId, lease.TagId, PersistenceState: MomentaryLeasePersistenceState.ReleasePending);
            }
            else
            {
                lease.Releasing = true;
                lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                lease.PersistenceError = null;
                lease.ReleasingCompletion = NewReleaseCompletion();
            }
        }
        if (inProgress is not null)
        {
            var shared = await inProgress;
            return WithPersistence(leaseId, shared.Success
                ? new(true, shared.Message, ReleaseStatus.Released, leaseId, tagId, lease.TagId, shared.ReadBack, shared.Outcome, shared.CommandId,
                    ErrorCode: shared.ErrorCode, CorrelationId: shared.CorrelationId)
                : new(false, shared.Message, ReleaseStatus.ReleaseFailed, leaseId, tagId, lease.TagId, shared.ReadBack, shared.Outcome, shared.CommandId,
                    ErrorCode: shared.ErrorCode, CorrelationId: shared.CorrelationId));
        }
        var result = await ReleaseLeaseCoreAsync(lease, "操作人释放", actor, ReleaseStatus.AlreadyReleased);
        return WithPersistence(leaseId, result.Success
            ? new(true, result.Message, ReleaseStatus.Released, leaseId, tagId, lease.TagId, result.ReadBack, result.Outcome, result.CommandId,
                ErrorCode: result.ErrorCode, CorrelationId: result.CorrelationId)
            : new(false, result.Message, ReleaseStatus.ReleaseFailed, leaseId, tagId, lease.TagId, result.ReadBack, result.Outcome, result.CommandId,
                ErrorCode: result.ErrorCode, CorrelationId: result.CorrelationId));
    }

    // 无租约的强制释放：与按租约编号匹配的普通释放完全分离，必须显式提供原因并写入操作审计。
    // 只用于无法提供租约编号、但核对现场后必须立即释放指定测点当前租约的运维场景，不得由画面释放请求隐式触发。
    public async Task<MomentaryReleaseResult> ForceReleaseAsync(int tagId, ControlActor actor, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return new(false, "强制释放必须填写原因", ReleaseStatus.ReleaseFailed, Guid.Empty, tagId,
                ErrorCode: "control.momentary.reason_required", CorrelationId: Scada.Core.Security.CorrelationContext.Current);
        if (!_leases.TryGetValue(tagId, out var lease))
        {
            var none = new MomentaryReleaseResult(true, "当前没有保持中的点动", ReleaseStatus.AlreadyReleased, Guid.Empty, tagId);
            await AuditForceAsync(tagId, actor, reason, none, null);
            return none;
        }

        MomentaryReleaseResult? immediate = null;
        lock (lease)
        {
            if (lease.Ended) immediate = new(true, "该点动租约已结束", ReleaseStatus.LeaseExpired, lease.Id, tagId, lease.TagId);
            else if (lease.Releasing) immediate = new(true, "正在释放", ReleaseStatus.ReleasePending, lease.Id, tagId, lease.TagId);
            else if (lease.Starting)
            {
                lease.ReleaseRequested = true;
                immediate = new(true, "已请求释放，按下完成后立即释放", ReleaseStatus.ReleasePending, lease.Id, tagId, lease.TagId);
            }
            else
            {
                lease.Starting = false;
                lease.Releasing = true;
                lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                lease.PersistenceError = null;
                lease.ReleasingCompletion = NewReleaseCompletion();
            }
        }
        if (immediate is not null)
        {
            if (immediate.Status == ReleaseStatus.ReleasePending)
                immediate = immediate with { PersistenceState = MomentaryLeasePersistenceState.ReleasePending };
            immediate = WithPersistence(lease.Id, immediate);
            await AuditForceAsync(tagId, actor, reason, immediate, lease.Id);
            return immediate;
        }

        var released = await ReleaseLeaseCoreAsync(lease, $"无租约强制释放：{reason}", actor, ReleaseStatus.AlreadyReleased);
        var mapped = WithPersistence(lease.Id, released.Success
            ? new MomentaryReleaseResult(true, released.Message, ReleaseStatus.Released, lease.Id, tagId, lease.TagId, released.ReadBack, released.Outcome, released.CommandId,
                ErrorCode: released.ErrorCode, CorrelationId: released.CorrelationId)
            : new MomentaryReleaseResult(false, released.Message, ReleaseStatus.ReleaseFailed, lease.Id, tagId, lease.TagId, released.ReadBack, released.Outcome, released.CommandId,
                ErrorCode: released.ErrorCode, CorrelationId: released.CorrelationId));
        await AuditForceAsync(tagId, actor, reason, mapped, lease.Id);
        return mapped;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_sweepInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            try { await SweepAsync(); }
            catch (Exception ex) { _logger.LogWarning(ex, "点动看门狗刷新失败"); }
        }
    }

    // 服务停止属于最后一道释放机会：忽略停止令牌并等待全部释放写入完成；
    // 未完成的租约行保留在运行库，下次启动继续补写。
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        var startedAt = Environment.TickCount64;
        var pending = new List<Task>();
        foreach (var lease in _leases.Values.ToArray())
            pending.Add(ReleaseClaimedOrWaitAsync(lease, "服务停止", lease.Actor, ReleaseStatus.LeaseExpired, MomentaryReleaseKind.Shutdown));
        Lease[] recovery;
        lock (_recoveryGate) recovery = _recoveryPending.ToArray();
        foreach (var lease in recovery)
        {
            if (_leases.ContainsKey(lease.TagId)) continue;
            pending.Add(ScheduleRecoveryReleaseAsync(lease, "服务停止", MomentaryReleaseKind.Shutdown, ScadaTime.NowMs()));
        }
        if (pending.Count > 0)
        {
            try { await Task.WhenAll(pending).WaitAsync(ShutdownReleaseBudget, CancellationToken.None); }
            catch (TimeoutException) { _logger.LogError("点动释放未在服务停止前全部完成，未完成租约保留在运行库，下次启动继续补写"); }
        }
        var remaining = ShutdownReleaseBudget - TimeSpan.FromMilliseconds(Environment.TickCount64 - startedAt);
        if (remaining > TimeSpan.Zero && !await _scheduler.WaitForIdleAsync(remaining))
            _logger.LogError("点动释放调度器未在服务停止前清空，未完成租约保留在运行库，下次启动继续补写");
    }

    private long NextGeneration() => Interlocked.Increment(ref _generationSeed);

    private Lease NewLease(int tagId, double releaseValue, ControlActor actor, string source, MomentaryLeaseKind kind, Guid? requestId)
    {
        var now = ScadaTime.NowMs();
        return new()
        {
            Id = requestId is Guid id && id != Guid.Empty ? id : Guid.NewGuid(), TagId = tagId, Generation = NextGeneration(), ReleaseValue = releaseValue,
            Actor = actor, Source = source, Kind = kind,
            CreatedTs = now, StartDeadlineTs = now + (long)_startTimeout.TotalMilliseconds,
            Target = _commands.ResolveReleaseTarget(tagId)
        };
    }

    // 迟到按下响应的补偿租约：新编号、新代次，只承担释放写入；绝不把已关闭的旧租约重新激活为保持中。
    private Lease NewCompensationLease(Lease old) => new()
    {
        Id = Guid.NewGuid(), TagId = old.TagId, Generation = NextGeneration(), ReleaseValue = old.ReleaseValue, Actor = old.Actor, Source = old.Source,
        Kind = old.Kind, CreatedTs = ScadaTime.NowMs(), StartDeadlineTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs(), Target = old.Target
    };

    // 先按编号登记再按测点占位：按下请求尚未返回时到达的提前释放可立即找到租约并登记释放请求。
    private bool TryRegisterLease(Lease lease, out bool duplicateId)
    {
        duplicateId = false;
        if (_ended.ContainsKey(lease.Id) || !_leasesById.TryAdd(lease.Id, lease))
        {
            duplicateId = true;
            return false;
        }
        if (_leases.TryAdd(lease.TagId, lease)) return true;
        _leasesById.TryRemove(new KeyValuePair<Guid, Lease>(lease.Id, lease));
        return false;
    }

    private void RemoveLease(Lease lease)
    {
        _leases.TryRemove(new KeyValuePair<int, Lease>(lease.TagId, lease));
        _leasesById.TryRemove(new KeyValuePair<Guid, Lease>(lease.Id, lease));
        lock (_recoveryGate) _recoveryPending.RemoveAll(x => x.Id == lease.Id);
    }

    private Lease? FindRecoveryPending(Guid id)
    {
        lock (_recoveryGate) return _recoveryPending.FirstOrDefault(x => x.Id == id);
    }

    private void RememberEnded(Lease lease, ReleaseStatus status)
    {
        var endedStatus = status == ReleaseStatus.AlreadyReleased ? ReleaseStatus.AlreadyReleased : ReleaseStatus.LeaseExpired;
        var enqueue = !_ended.ContainsKey(lease.Id);
        _ended[lease.Id] = new EndedLease(lease.TagId, endedStatus);
        if (!enqueue) return;
        lock (_endedGate)
        {
            _endedOrder.Enqueue(lease.Id);
            while (_endedOrder.Count > MaxEndedLeases && _endedOrder.TryDequeue(out var oldest)) _ended.TryRemove(oldest, out _);
        }
    }

    private static TaskCompletionSource<ControlSubmissionResult> NewReleaseCompletion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static MomentaryReleaseResult EndedResult(Guid leaseId, int tagId, int leaseTagId, ReleaseStatus status) =>
        status == ReleaseStatus.AlreadyReleased
            ? new(true, "该点动租约已释放，无需重复释放", ReleaseStatus.AlreadyReleased, leaseId, tagId, leaseTagId)
            : new(true, "该点动租约已结束，未执行释放", ReleaseStatus.LeaseExpired, leaseId, tagId, leaseTagId);

    private async Task<MomentaryReleaseResult> MismatchAsync(Guid leaseId, int tagId, int leaseTagId, ControlActor actor)
    {
        var message = $"租约 {leaseId} 属于测点 #{leaseTagId}，与请求测点 #{tagId} 不一致，已拒绝释放";
        _logger.LogWarning("点动释放请求被拒绝：租约 {LeaseId} 属于测点 #{LeaseTagId}，与请求测点 #{TagId} 不一致（操作者 {UserName}）", leaseId, leaseTagId, tagId, actor.UserName);
        await AuditAsync("点动释放被拒绝（租约与测点不一致）", tagId, actor, "拒绝：" + message, "租约编号与测点不匹配", leaseId, leaseTagId, ReleaseStatus.LeaseMismatch);
        return new(false, message, ReleaseStatus.LeaseMismatch, leaseId, tagId, leaseTagId,
            ErrorCode: "control.momentary.lease_mismatch", CorrelationId: Scada.Core.Security.CorrelationContext.Current);
    }

    private Task AuditForceAsync(int tagId, ControlActor actor, string reason, MomentaryReleaseResult result, Guid? leaseId) =>
        AuditAsync("点动强制释放", tagId, actor, $"{(result.Success ? "成功" : "失败")}：{result.Message}", reason, leaseId, result.LeaseTagId, result.Status);

    private async Task AuditAsync(string action, int tagId, ControlActor actor, string result, string? reason, Guid? leaseId, int? leaseTagId, ReleaseStatus? status)
    {
        try
        {
            var contextSource = Scada.Core.Security.AuditContext.Current.Source;
            var source = contextSource == "system" ? "点动控制" : $"{contextSource} / 点动控制";
            await using var db = await _runtimeFactory.CreateDbContextAsync(CancellationToken.None);
            db.OperationLogs.Add(new OperationLog
            {
                UserId = actor.UserId, UserName = actor.UserName, Ts = ScadaTime.NowMs(), Action = action, TagId = tagId,
                Result = result.Length > 1000 ? result[..1000] : result,
                TargetType = "Control", TargetId = tagId.ToString(CultureInfo.InvariantCulture),
                Source = source.Length > 100 ? source[..100] : source, Reason = reason, CommandId = leaseId?.ToString(),
                CorrelationId = Scada.Core.Security.CorrelationContext.Current,
                Details = JsonSerializer.Serialize(new { origin = "MomentaryRelease", action, leaseId, leaseTagId, requestTagId = tagId, releaseStatus = status?.ToString(), reason }, AuditJson)
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) { _logger.LogError(ex, "写点动释放审计失败：测点 #{TagId}", tagId); }
    }

    private static Lease LeaseFrom(MomentaryLease row) => new()
    {
        Id = row.Id, TagId = row.TagId, ReleaseValue = row.ReleaseValue, Actor = new(row.UserId, row.UserName), Source = row.Source,
        Kind = row.Kind, CreatedTs = row.CreatedTs, StartDeadlineTs = row.StartDeadlineTs, ExpiresTs = row.ExpiresTs, Starting = row.State == MomentaryLeaseState.Starting,
        ReleaseId = row.ReleaseId, Target = MomentaryReleaseTarget.FromLease(row), Generation = 0,
        PersistenceState = MomentaryLeasePersistenceState.Persisted
    };

    private static MomentaryLease BuildRow(Lease lease, MomentaryLeaseState state, long createdTs, long expiresTs)
    {
        var row = new MomentaryLease
        {
            Id = lease.Id, TagId = lease.TagId, ReleaseValue = lease.ReleaseValue, UserId = lease.Actor.UserId, UserName = lease.Actor.UserName,
            Source = lease.Source, Kind = lease.Kind, State = state, ReleaseId = lease.ReleaseId,
            CreatedTs = createdTs, StartDeadlineTs = lease.StartDeadlineTs, ExpiresTs = expiresTs
        };
        lease.Target?.CopyTo(row);
        return row;
    }

    private static string TruncateError(string? error) =>
        string.IsNullOrWhiteSpace(error) ? "未知错误" : error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

    private async Task<PersistAttempt> PersistNewAsync(Lease lease, CancellationToken ct)
    {
        var attemptTs = ScadaTime.NowMs();
        try
        {
            await using var db = await _runtimeFactory.CreateDbContextAsync(ct);
            var leftovers = await db.MomentaryLeases.Where(x => x.TagId == lease.TagId).ToListAsync(ct);
            if (leftovers.Count > 0)
            {
                lock (lease)
                {
                    lease.PersistenceState = MomentaryLeasePersistenceState.SyncFailed;
                    lease.PersistenceError = "该测点存在未释放的旧点动租约";
                    lease.PersistenceFailedTs = attemptTs;
                    lease.PersistenceLastAttemptTs = attemptTs;
                    lease.PersistenceAttempts++;
                }
                _logger.LogWarning("测点 #{TagId} 存在未释放的点动租约，拒绝新按下", lease.TagId);
                return new(false, Leftover: true);
            }
            db.MomentaryLeases.Add(BuildRow(lease, MomentaryLeaseState.Starting, lease.CreatedTs, lease.ExpiresTs));
            await db.SaveChangesAsync(ct);
            lock (lease)
            {
                lease.PersistenceState = MomentaryLeasePersistenceState.Persisted;
                lease.PersistenceError = null;
                lease.PersistenceFailedTs = 0;
                lease.NextPersistenceRetryTs = 0;
                lease.PersistenceLastAttemptTs = ScadaTime.NowMs();
                lease.PersistenceAttempts++;
            }
            return new(true);
        }
        catch (Exception ex)
        {
            var error = ex is OperationCanceledException ? "创建租约超时或已取消" : TruncateError(ex.Message);
            lock (lease)
            {
                lease.PersistenceState = MomentaryLeasePersistenceState.SyncFailed;
                lease.PersistenceError = error;
                if (lease.PersistenceFailedTs == 0) lease.PersistenceFailedTs = attemptTs;
                lease.PersistenceLastAttemptTs = attemptTs;
                lease.PersistenceAttempts++;
            }
            _logger.LogError(ex, "持久化点动保持租约失败：测点 #{TagId}", lease.TagId);
            return new(false, error);
        }
    }

    // 激活租约行：成功→已持久化；失败→保留内存租约、标记同步失败、启动后台对账并上报健康中心，绝不只记日志后当作正常。
    private async Task<MomentaryPersistenceAttempt> MarkActiveAsync(Lease lease, long expiresTs)
    {
        var startedTs = ScadaTime.NowMs();
        lock (lease)
        {
            if (lease.Ended || lease.Releasing)
                return new(true, lease.PersistenceState, lease.PersistenceError);
            lease.PersistenceState = MomentaryLeasePersistenceState.PendingSync;
            lease.PersistenceLastAttemptTs = startedTs;
            lease.NextPersistenceRetryTs = startedTs + _persistenceRetryMs;
            lease.PersistenceAttempts++;
            lease.PersistenceError = null;
        }
        PublishOpenSnapshot();
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(_persistenceOpTimeout);
            await using var db = await _runtimeFactory.CreateDbContextAsync(timeout.Token);
            // 只允许 Starting → Active 的条件更新：若行已被删除或已由其它路径收口，迟到的激活不能把行写回 Active。
            var updated = await db.MomentaryLeases.Where(x => x.Id == lease.Id && x.State == MomentaryLeaseState.Starting).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.State, MomentaryLeaseState.Active)
                .SetProperty(x => x.ExpiresTs, expiresTs), timeout.Token);
            if (updated == 0)
                error = "激活更新未命中租约行（行缺失或状态不一致）";
        }
        catch (OperationCanceledException)
        {
            error = "激活更新超时";
            _logger.LogError("更新点动保持租约失败：测点 #{TagId}，租约 {LeaseId}，原因 {Reason}", lease.TagId, lease.Id, error);
        }
        catch (Exception ex)
        {
            error = TruncateError(ex.Message);
            _logger.LogError(ex, "更新点动保持租约失败：测点 #{TagId}", lease.TagId);
        }
        var now = ScadaTime.NowMs();
        MomentaryPersistenceAttempt attempt;
        lock (lease)
        {
            lease.PersistenceLastAttemptTs = now;
            if (lease.Ended || lease.Releasing)
            {
                // 释放流程已接管该租约：保持 ReleasePending，不把激活同步失败覆盖到正在释放/已结束的租约上。
                attempt = new(true, lease.PersistenceState, lease.PersistenceError);
            }
            else if (error is null)
            {
                lease.PersistenceState = MomentaryLeasePersistenceState.Persisted;
                lease.PersistenceError = null;
                lease.PersistenceFailedTs = 0;
                lease.NextPersistenceRetryTs = 0;
                attempt = new(true, lease.PersistenceState, null);
            }
            else
            {
                if (lease.PersistenceFailedTs == 0) lease.PersistenceFailedTs = now;
                lease.PersistenceState = MomentaryLeasePersistenceState.SyncFailed;
                lease.PersistenceError = error;
                lease.NextPersistenceRetryTs = now + _persistenceRetryMs;
                attempt = new(false, lease.PersistenceState, error);
                _logger.LogWarning("点动租约激活同步失败，已保留内存租约并转后台对账：测点 #{TagId}，租约 {LeaseId}，原因 {Reason}", lease.TagId, lease.Id, error);
            }
        }
        PublishOpenSnapshot();
        if (!attempt.Success) TriggerPersistenceReconcile();
        return attempt;
    }

    // 后台对账：内存租约状态与运行库行不一致时以内存为准修复（行缺失则补建，状态/到期时间不一致则纠正）。
    private async Task<bool> SyncLeasePersistenceAsync(Lease lease, CancellationToken ct)
    {
        MomentaryLeaseState desiredState;
        long expiresTs;
        var startedTs = ScadaTime.NowMs();
        lock (lease)
        {
            if (lease.Ended || lease.Releasing || lease.PersistenceState == MomentaryLeasePersistenceState.Persisted) return true;
            desiredState = lease.Starting ? MomentaryLeaseState.Starting : MomentaryLeaseState.Active;
            expiresTs = lease.ExpiresTs;
            lease.PersistenceState = MomentaryLeasePersistenceState.PendingSync;
            lease.PersistenceLastAttemptTs = startedTs;
            lease.NextPersistenceRetryTs = startedTs + _persistenceRetryMs;
            lease.PersistenceAttempts++;
        }
        PublishOpenSnapshot();
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(_persistenceOpTimeout);
            await using var db = await _runtimeFactory.CreateDbContextAsync(timeout.Token);
            var row = await db.MomentaryLeases.SingleOrDefaultAsync(x => x.Id == lease.Id, timeout.Token);
            if (row is null)
            {
                db.MomentaryLeases.Add(BuildRow(lease, desiredState, lease.CreatedTs, expiresTs));
                await db.SaveChangesAsync(timeout.Token);
            }
            else
            {
                var changed = false;
                if (row.State != desiredState) { row.State = desiredState; changed = true; }
                if (row.ExpiresTs != expiresTs) { row.ExpiresTs = expiresTs; changed = true; }
                if (row.ReleaseId != lease.ReleaseId) { row.ReleaseId = lease.ReleaseId; changed = true; }
                if (changed) await db.SaveChangesAsync(timeout.Token);
            }
        }
        catch (OperationCanceledException) { error = "对账运行库操作超时"; }
        catch (Exception ex) { error = TruncateError(ex.Message); }
        var now = ScadaTime.NowMs();
        bool synced;
        lock (lease)
        {
            lease.PersistenceLastAttemptTs = now;
            if (lease.Ended || lease.Releasing)
            {
                synced = true;
            }
            else if (error is null)
            {
                lease.PersistenceState = MomentaryLeasePersistenceState.Persisted;
                lease.PersistenceError = null;
                lease.PersistenceFailedTs = 0;
                lease.NextPersistenceRetryTs = 0;
                synced = true;
                _logger.LogInformation("点动租约持久化对账完成：测点 #{TagId}，租约 {LeaseId}", lease.TagId, lease.Id);
            }
            else
            {
                if (lease.PersistenceFailedTs == 0) lease.PersistenceFailedTs = now;
                lease.PersistenceState = MomentaryLeasePersistenceState.SyncFailed;
                lease.PersistenceError = error;
                lease.NextPersistenceRetryTs = now + _persistenceRetryMs;
                synced = false;
            }
        }
        PublishOpenSnapshot();
        return synced;
    }

    // 删除租约行：失败时保留异常信息并登记待清理，由后台持续重试；返回 null 表示已删除或本就不存在。
    private async Task<string?> DeleteLeaseRowAsync(Guid id, int tagId)
    {
        var error = await TryDeleteLeaseRowAsync(id);
        if (error is null)
        {
            bool removed;
            lock (_cleanupGate) removed = _cleanupPending.Remove(id);
            if (removed)
            {
                _logger.LogInformation("点动租约残留记录清理完成：租约 {LeaseId}，测点 #{TagId}", id, tagId);
                PublishOpenSnapshot();
            }
            return null;
        }
        var now = ScadaTime.NowMs();
        lock (_cleanupGate)
        {
            if (_cleanupPending.TryGetValue(id, out var existing))
            {
                existing.Error = error;
                existing.LastFailedTs = now;
                existing.Attempts++;
                existing.NextRetryTs = now + _persistenceRetryMs;
            }
            else
            {
                _cleanupPending[id] = new PendingRowCleanup
                {
                    LeaseId = id, TagId = tagId, Error = error, FirstFailedTs = now, LastFailedTs = now,
                    Attempts = 1, NextRetryTs = now + _persistenceRetryMs
                };
            }
        }
        _logger.LogWarning("删除点动保持租约失败，已登记后台清理：租约 {LeaseId}，测点 #{TagId}，原因 {Error}", id, tagId, error);
        PublishOpenSnapshot();
        TriggerPersistenceReconcile();
        return error;
    }

    private async Task<string?> TryDeleteLeaseRowAsync(Guid id)
    {
        try
        {
            using var timeout = new CancellationTokenSource(_persistenceOpTimeout);
            await using var db = await _runtimeFactory.CreateDbContextAsync(timeout.Token);
            await db.MomentaryLeases.Where(x => x.Id == id).ExecuteDeleteAsync(timeout.Token);
            return null;
        }
        catch (OperationCanceledException) { return "删除租约记录超时"; }
        catch (Exception ex) { return TruncateError(ex.Message); }
    }

    // 后台对账一次：先清理已释放租约的残留行，再重试内存租约的持久化同步；全部异常只记录并保留重试状态。
    private async Task ReconcilePersistenceOnceAsync()
    {
        var now = ScadaTime.NowMs();
        List<PendingRowCleanup> dueCleanup;
        lock (_cleanupGate)
            dueCleanup = _cleanupPending.Values.Where(x => !x.InProgress && now >= x.NextRetryTs).ToList();
        foreach (var item in dueCleanup)
        {
            lock (_cleanupGate)
            {
                if (!_cleanupPending.ContainsKey(item.LeaseId) || item.InProgress) continue;
                item.InProgress = true;
                item.LastFailedTs = ScadaTime.NowMs();
                item.Attempts++;
            }
            var error = await TryDeleteLeaseRowAsync(item.LeaseId);
            var attemptTs = ScadaTime.NowMs();
            lock (_cleanupGate)
            {
                item.InProgress = false;
                if (error is null)
                {
                    _cleanupPending.Remove(item.LeaseId);
                    _logger.LogInformation("点动租约残留记录清理完成：租约 {LeaseId}，测点 #{TagId}", item.LeaseId, item.TagId);
                }
                else
                {
                    item.Error = error;
                    item.LastFailedTs = attemptTs;
                    item.NextRetryTs = attemptTs + _persistenceRetryMs;
                }
            }
            PublishOpenSnapshot();
        }

        Lease[] dueSync;
        var syncNow = ScadaTime.NowMs();
        dueSync = _leases.Values.Where(lease =>
        {
            lock (lease)
                return !lease.Ended && !lease.Releasing
                    && lease.PersistenceState is MomentaryLeasePersistenceState.PendingSync or MomentaryLeasePersistenceState.SyncFailed
                    && syncNow >= lease.NextPersistenceRetryTs;
        }).ToArray();
        foreach (var lease in dueSync)
            await SyncLeasePersistenceAsync(lease, CancellationToken.None);
        PublishOpenSnapshot();
    }

    // 启动后台对账：失败后异步重试，不阻塞请求线程、看门狗或释放写入。
    private void TriggerPersistenceReconcile(bool immediate = false)
    {
        if (Interlocked.CompareExchange(ref _reconcileRunning, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var delay = immediate ? 0 : (int)Math.Clamp(_persistenceRetryMs, 10, 1000);
                if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                await ReconcilePersistenceOnceAsync().ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "后台对账点动租约持久化状态失败"); }
            finally { Interlocked.Exchange(ref _reconcileRunning, 0); }
        });
    }

    private string? FindCleanupError(Guid leaseId)
    {
        lock (_cleanupGate) return _cleanupPending.TryGetValue(leaseId, out var item) ? item.Error : null;
    }

    private MomentaryReleaseResult WithPersistence(Guid leaseId, MomentaryReleaseResult result)
    {
        if (FindCleanupError(leaseId) is { } cleanup)
            return result with
            {
                Message = result.Message.Contains(cleanup, StringComparison.Ordinal)
                    ? result.Message
                    : $"{result.Message}；租约记录删除失败，已转后台清理：{cleanup}",
                PersistenceState = MomentaryLeasePersistenceState.ReleasedRowCleanupPending,
                PersistenceError = cleanup
            };
        if (result.Success)
            return result.PersistenceState is null ? result with { PersistenceState = MomentaryLeasePersistenceState.Persisted } : result;
        return result.PersistenceState is null ? result with { PersistenceState = MomentaryLeasePersistenceState.ReleasePending } : result;
    }

    // 启动恢复：只负责读表并投递到恢复通道，不在扫描循环里逐个等待设备超时。
    // State=Starting 的行说明上次进程在激活写入完成前退出（未完成租约），与 Active 行一样必须补写释放。
    private async Task RecoverAsync(CancellationToken ct)
    {
        List<MomentaryLease> rows;
        await using (var db = await _runtimeFactory.CreateDbContextAsync(ct))
            rows = await db.MomentaryLeases.AsNoTracking().ToListAsync(ct);
        foreach (var row in rows)
        {
            var lease = LeaseFrom(row);
            if (!_leases.TryAdd(lease.TagId, lease)) continue;
            if (row.State == MomentaryLeaseState.Starting)
                _logger.LogWarning("发现上次进程未完成的点动保持租约（激活记录未完成），补写释放值：测点 #{TagId}，租约 {LeaseId}", lease.TagId, lease.Id);
            else
                _logger.LogWarning("发现上次进程遗留的点动保持租约，补写释放值：测点 #{TagId}", lease.TagId);
            _ = ScheduleRecoveryReleaseAsync(lease, "服务重启恢复", MomentaryReleaseKind.Recovery, ScadaTime.NowMs());
        }
    }

    // 看门狗扫描：先发现到期租约并投递到调度器，再触发后台恢复/对账；不在扫描线程上等待数据库或单个慢设备。
    // 数据库异常或阻塞时，必要的到期释放和重试释放仍然按内存状态照常投递。
    internal Task SweepAsync()
    {
        var now = ScadaTime.NowMs();
        ScheduleRecoveryRetries();
        foreach (var lease in _leases.Values.ToArray())
        {
            string reason;
            long dueTs;
            MomentaryReleaseKind kind;
            lock (lease)
            {
                if (lease.Ended || lease.Releasing || now < lease.NextRetryTs) continue;
                if (lease.NextRetryTs > 0) { reason = "释放重试"; dueTs = lease.NextRetryTs; kind = MomentaryReleaseKind.Retry; }
                else if (lease.Starting && now >= lease.StartDeadlineTs) { lease.ReleaseRequested = true; reason = "按下超时"; dueTs = lease.StartDeadlineTs; kind = MomentaryReleaseKind.Expiry; }
                else if (!lease.Starting && now >= lease.ExpiresTs) { reason = lease.Kind == MomentaryLeaseKind.Pulse ? "脉冲结束" : "超过最长保持时间"; dueTs = lease.ExpiresTs; kind = MomentaryReleaseKind.Expiry; }
                else continue;
            }
            _ = WatchdogReleaseAsync(lease, reason, kind, dueTs);
        }
        ScheduleRecoveryWorkIfDue(now);
        SchedulePersistenceWorkIfDue(now);
        PublishOpenSnapshot();
        return Task.CompletedTask;
    }

    private async Task WatchdogReleaseAsync(Lease lease, string reason, MomentaryReleaseKind kind, long dueTs)
    {
        try { await ReleaseClaimedOrWaitAsync(lease, reason, lease.Actor, ReleaseStatus.LeaseExpired, kind, dueTs); }
        catch (Exception ex) { _logger.LogWarning(ex, "点动到期释放任务异常：测点 #{TagId}", lease.TagId); }
    }

    // 启动恢复与周期孤儿对账都在后台单飞执行：即使运行库卡住，也不会拖住看门狗扫描里的释放投递。
    private void ScheduleRecoveryWorkIfDue(long now)
    {
        if (!_commands.IsActive)
        {
            _recoveryLoaded = false;
            return;
        }
        if (!_recoveryLoaded)
        {
            if (now < _nextRecoveryAttemptTs) return;
            if (Interlocked.CompareExchange(ref _recoveryWorkRunning, 1, 0) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await RecoverAsync(CancellationToken.None).ConfigureAwait(false);
                    _recoveryLoaded = true;
                    _nextRecoveryAttemptTs = 0;
                    _nextReconcileTs = ScadaTime.NowMs() + _reconcileIntervalMs;
                }
                catch (Exception ex)
                {
                    _nextRecoveryAttemptTs = ScadaTime.NowMs() + _recoveryRetryMs;
                    _logger.LogError(ex, "恢复点动保持租约失败");
                }
                finally
                {
                    Interlocked.Exchange(ref _recoveryWorkRunning, 0);
                    PublishOpenSnapshot();
                }
            });
            return;
        }
        if (now < _nextReconcileTs) return;
        if (Interlocked.CompareExchange(ref _recoveryWorkRunning, 1, 0) != 0) return;
        _nextReconcileTs = now + _reconcileIntervalMs;
        _ = Task.Run(async () =>
        {
            try { await AdoptOrphanLeasesAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogError(ex, "对账点动保持租约失败"); }
            finally
            {
                Interlocked.Exchange(ref _recoveryWorkRunning, 0);
                PublishOpenSnapshot();
            }
        });
    }

    private void SchedulePersistenceWorkIfDue(long now)
    {
        var due = false;
        lock (_cleanupGate)
            due = _cleanupPending.Values.Any(x => !x.InProgress && now >= x.NextRetryTs);
        if (!due)
        {
            foreach (var lease in _leases.Values)
            {
                lock (lease)
                {
                    if (!lease.Ended && !lease.Releasing
                        && lease.PersistenceState is MomentaryLeasePersistenceState.PendingSync or MomentaryLeasePersistenceState.SyncFailed
                        && now >= lease.NextPersistenceRetryTs)
                    { due = true; break; }
                }
            }
        }
        if (due) TriggerPersistenceReconcile(immediate: true);
    }

    // 升主后不能只扫一次库：运行库同步迟到的租约行必须被看门狗接手并按恢复路径释放。
    // 恢复释放投递到恢复通道并在后台执行，不阻塞看门狗，也不占用正常到期通道的并发额度。
    internal async Task AdoptOrphanLeasesAsync(CancellationToken ct)
    {
        List<MomentaryLease> rows;
        await using (var db = await _runtimeFactory.CreateDbContextAsync(ct))
            rows = await db.MomentaryLeases.AsNoTracking().ToListAsync(ct);
        foreach (var row in rows)
        {
            bool cleanupPending;
            lock (_cleanupGate) cleanupPending = _cleanupPending.ContainsKey(row.Id);
            if (cleanupPending || _ended.ContainsKey(row.Id))
            {
                // 该租约已在本进程正常收口（释放成功并关闭），只剩尚未落盘的旧行：
                // 清理旧行即可，绝不能再当作孤儿租约重新拉起一次释放或占用测点。
                await DeleteLeaseRowAsync(row.Id, row.TagId);
                continue;
            }
            if (_leases.ContainsKey(row.TagId) || FindRecoveryPending(row.Id) is not null) continue;
            var lease = LeaseFrom(row);
            if (!_leases.TryAdd(lease.TagId, lease)) continue;
            bool alreadyClosed;
            lock (_cleanupGate) alreadyClosed = _cleanupPending.ContainsKey(row.Id);
            if (alreadyClosed || _ended.ContainsKey(row.Id))
            {
                // 读取行与释放收口并发：该行已在本进程结束，不能重新拉起释放或占位。
                _leases.TryRemove(new KeyValuePair<int, Lease>(lease.TagId, lease));
                continue;
            }
            _logger.LogWarning("发现运行库中尚未接手的点动保持租约，补写释放值：测点 #{TagId}", lease.TagId);
            _ = ScheduleRecoveryReleaseAsync(lease, "周期对账恢复", MomentaryReleaseKind.Recovery, ScadaTime.NowMs());
        }
    }

    public IReadOnlyList<MomentaryLeaseStatus> ListOpen() => _openSnapshot;

    public async Task<IReadOnlyList<MomentaryLeaseStatus>> ListPersistedAsync(CancellationToken ct = default)
    {
        List<MomentaryLease> rows;
        await using (var db = await _runtimeFactory.CreateDbContextAsync(ct))
            rows = await db.MomentaryLeases.AsNoTracking().OrderBy(x => x.ExpiresTs).ToListAsync(ct);
        HashSet<Guid> retrying;
        lock (_recoveryGate) retrying = _recoveryPending.Select(x => x.Id).ToHashSet();
        var held = _leases.Values.ToDictionary(x => x.Id);
        Dictionary<Guid, PendingRowCleanup> cleanup;
        lock (_cleanupGate) cleanup = _cleanupPending.ToDictionary(x => x.Key, x => x.Value);
        return rows.Select(row =>
        {
            var memory = held.GetValueOrDefault(row.Id);
            MomentaryLeasePersistenceState persistenceState;
            string? persistenceError;
            if (memory is not null)
            {
                lock (memory)
                {
                    persistenceState = memory.Releasing ? MomentaryLeasePersistenceState.ReleasePending : memory.PersistenceState;
                    persistenceError = memory.PersistenceError;
                }
            }
            else if (cleanup.TryGetValue(row.Id, out var cleanupItem))
            {
                persistenceState = MomentaryLeasePersistenceState.ReleasedRowCleanupPending;
                persistenceError = cleanupItem.Error;
            }
            else if (retrying.Contains(row.Id))
            {
                persistenceState = MomentaryLeasePersistenceState.ReleasePending;
                persistenceError = null;
            }
            else
            {
                // 只存在于运行库、尚未被内存租约接手对账的行：不能显示为已同步。
                persistenceState = MomentaryLeasePersistenceState.PendingSync;
                persistenceError = "租约行尚未被内存租约接手对账";
            }
            var isRetrying = retrying.Contains(row.Id) || memory is { NextRetryTs: > 0 };
            return new MomentaryLeaseStatus(
                row.Id, row.TagId, row.TargetDeviceId ?? memory?.Target?.DeviceId, row.ReleaseValue, row.Source, row.UserName,
                row.Kind, row.State, row.CreatedTs, row.ExpiresTs, isRetrying, persistenceState, persistenceError);
        }).ToList();
    }


    public IEnumerable<SystemWarning> HealthWarnings()
    {
        foreach (var item in _openSnapshot)
        {
            var retry = item.ReleaseRetrying ? "，释放失败正在重试" : "";
            var persistence = item.PersistenceState switch
            {
                MomentaryLeasePersistenceState.PendingSync => "，租约持久化待同步（后台对账中）",
                MomentaryLeasePersistenceState.SyncFailed => "，租约持久化同步失败（后台对账中，释放保障继续生效）",
                MomentaryLeasePersistenceState.ReleasePending => "，释放待确认",
                MomentaryLeasePersistenceState.ReleasedRowCleanupPending => "，租约记录待清理",
                _ => ""
            };
            yield return new SystemWarning(WarningCode,
                $"点动输出未释放：测点 #{item.TagId}，释放值 {item.ReleaseValue}，来源 {item.Source}{retry}{persistence}；请核对现场。此为运维告警，不计入官方工艺报警 KPI");
        }
        foreach (var issue in _persistenceIssues)
        {
            if (issue.State == MomentaryLeasePersistenceState.ReleasedRowCleanupPending)
                yield return new SystemWarning(CleanupWarningCode,
                    $"点动租约记录清理未完成：测点 #{issue.TagId}，租约 {issue.LeaseId}，原因 {issue.Error ?? "未知"}；设备释放已完成，后台对账已登记并持续重试，残留记录清理前该测点不能发起新点动。此为运维告警，不计入官方工艺报警 KPI");
            else
                yield return new SystemWarning(PersistenceWarningCode,
                    $"点动租约持久化异常：测点 #{issue.TagId}，租约 {issue.LeaseId}，状态 {PersistenceStateLabel(issue.State)}，原因 {issue.Error ?? "未知"}；内存租约与释放保障继续生效，已启动后台对账。此为运维告警，不计入官方工艺报警 KPI");
        }
    }

    private static string PersistenceStateLabel(MomentaryLeasePersistenceState state) => state switch
    {
        MomentaryLeasePersistenceState.Persisted => "已持久化",
        MomentaryLeasePersistenceState.PendingSync => "待同步",
        MomentaryLeasePersistenceState.SyncFailed => "同步失败",
        MomentaryLeasePersistenceState.ReleasePending => "释放待确认",
        MomentaryLeasePersistenceState.ReleasedRowCleanupPending => "释放完成但记录待清理",
        _ => state.ToString()
    };

    private void PublishOpenSnapshot()
    {
        lock (_snapshotGate)
        {
            var map = new Dictionary<Guid, MomentaryLeaseStatus>();
            var issues = new List<MomentaryPersistenceIssue>();
            Lease[] pending;
            lock (_recoveryGate) pending = _recoveryPending.ToArray();
            foreach (var lease in pending)
                map[lease.Id] = ToStatus(lease, retrying: true, state: MomentaryLeaseState.Active,
                    MomentaryLeasePersistenceState.ReleasePending, lease.PersistenceError);
            foreach (var lease in _leases.Values)
            {
                if (lease.Ended) continue;
                lock (lease)
                {
                    if (lease.Ended) continue;
                    var persistenceState = lease.Releasing ? MomentaryLeasePersistenceState.ReleasePending : lease.PersistenceState;
                    map.TryAdd(lease.Id, ToStatus(lease, retrying: lease.NextRetryTs > 0,
                        state: lease.Starting ? MomentaryLeaseState.Starting : MomentaryLeaseState.Active, persistenceState, lease.PersistenceError));
                    if (!lease.Releasing && lease.PersistenceState != MomentaryLeasePersistenceState.Persisted)
                        issues.Add(new MomentaryPersistenceIssue(lease.Id, lease.TagId, lease.PersistenceState, lease.PersistenceError,
                            lease.PersistenceFailedTs, lease.PersistenceLastAttemptTs, lease.PersistenceAttempts, lease.NextPersistenceRetryTs, RowMayRemain: true));
                }
            }
            lock (_cleanupGate)
            {
                foreach (var item in _cleanupPending.Values)
                    issues.Add(new MomentaryPersistenceIssue(item.LeaseId, item.TagId, MomentaryLeasePersistenceState.ReleasedRowCleanupPending, item.Error,
                        item.FirstFailedTs, item.LastFailedTs, item.Attempts, item.NextRetryTs, RowMayRemain: true));
            }
            _openSnapshot = map.Values.OrderBy(x => x.TagId).ToList();
            _persistenceIssues = issues.OrderBy(x => x.TagId).ThenBy(x => x.LeaseId).ToList();
        }
    }

    private static MomentaryLeaseStatus ToStatus(Lease lease, bool retrying, MomentaryLeaseState state,
        MomentaryLeasePersistenceState persistenceState, string? persistenceError) => new(
        lease.Id, lease.TagId, lease.Target?.DeviceId, lease.ReleaseValue, lease.Source, lease.Actor.UserName,
        lease.Kind, state, lease.CreatedTs, lease.ExpiresTs, retrying, persistenceState, persistenceError);

    // 恢复重试只投递到恢复通道，按恢复重试间隔再次到期，不阻塞正常到期任务。
    private void ScheduleRecoveryRetries()
    {
        if (!_commands.IsActive) return;
        Lease[] pending;
        lock (_recoveryGate) pending = _recoveryPending.ToArray();
        if (pending.Length == 0) return;
        var now = ScadaTime.NowMs();
        foreach (var lease in pending)
        {
            if (now < lease.NextRetryTs) continue;
            bool stillPending;
            lock (_recoveryGate) stillPending = _recoveryPending.Any(x => ReferenceEquals(x, lease));
            if (!stillPending) continue;
            lock (lease) { if (lease.Releasing) continue; }
            _ = ScheduleRecoveryReleaseAsync(lease, "恢复释放重试", MomentaryReleaseKind.RecoveryRetry, lease.NextRetryTs);
        }
    }

    // 原子取得租约的释放权；已有释放在进行时等待其结果，保证同一租约只写出一次有效释放。
    private async Task<ControlSubmissionResult> ReleaseClaimedOrWaitAsync(Lease lease, string reason, ControlActor actor, ReleaseStatus endStatus,
        MomentaryReleaseKind kind = MomentaryReleaseKind.Manual, long? dueTs = null)
    {
        Task<ControlSubmissionResult>? existing = null;
        lock (lease)
        {
            if (lease.Ended) return new(true, "该点动租约已结束");
            if (lease.Releasing)
            {
                existing = lease.ReleasingCompletion?.Task;
                if (existing is null) return new(true, "正在释放");
            }
            else
            {
                lease.Starting = false;
                lease.Releasing = true;
                lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                lease.PersistenceError = null;
                lease.ReleasingCompletion = NewReleaseCompletion();
            }
        }
        if (existing is not null)
        {
            var shared = await existing;
            return shared.Success
                ? new(true, "点动已释放", shared.ReadBack, shared.Outcome, shared.CommandId,
                    ErrorCode: shared.ErrorCode, CorrelationId: shared.CorrelationId)
                : shared;
        }
        return await ReleaseLeaseCoreAsync(lease, reason, actor, endStatus, kind, dueTs);
    }

    private Task<ControlSubmissionResult> ReleaseLeaseCoreAsync(Lease lease, string reason, ControlActor actor, ReleaseStatus endStatus,
        MomentaryReleaseKind kind = MomentaryReleaseKind.Manual, long? dueTs = null)
    {
        var item = NewWorkItem(lease, reason, MomentaryReleaseLane.Normal, kind, dueTs ?? ScadaTime.NowMs(), async _ =>
        {
            var result = await ExecuteReleaseAsync(lease, reason, CancellationToken.None);
            return await CompleteLeaseReleaseAsync(lease, reason, endStatus, result);
        });
        return _scheduler.Enqueue(item);
    }

    private async Task<ControlSubmissionResult> CompleteLeaseReleaseAsync(Lease lease, string reason, ReleaseStatus endStatus, ControlSubmissionResult result)
    {
        while (true)
        {
            TaskCompletionSource<ControlSubmissionResult>? completion = null;
            if (!result.Success)
            {
                var failed = result with { Message = WithReleaseRetryHint(result.Message) };
                lock (lease)
                {
                    lease.Releasing = false;
                    lease.NextRetryTs = ScadaTime.NowMs() + _releaseRetryMs;
                    // 本次失败发生在按下响应之前/期间；下一轮重试发生在按下响应之后即可覆盖补写，无需重复补写。
                    lease.NeedsExtraRelease = false;
                    lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                    lease.PersistenceError = null;
                    completion = lease.ReleasingCompletion;
                    lease.ReleasingCompletion = null;
                }
                _logger.LogError("点动释放失败：测点 #{TagId} 写入 {Value}，原因 {Reason}，结果 {Message}；将自动重试", lease.TagId, lease.ReleaseValue, reason, result.Message);
                completion?.TrySetResult(failed);
                PublishOpenSnapshot();
                return failed;
            }

            var followUp = false;
            lock (lease)
            {
                if (lease.NeedsExtraRelease)
                {
                    // 释放执行期间按下响应才返回：在途释放可能早于按下写入落盘，成功后必须再补写一次释放。
                    lease.NeedsExtraRelease = false;
                    followUp = true;
                }
                else
                {
                    lease.Ended = true;
                    lease.EndStatus = endStatus;
                    lease.Releasing = false;
                    lease.NextRetryTs = 0;
                    lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                    completion = lease.ReleasingCompletion;
                    lease.ReleasingCompletion = null;
                }
            }
            if (followUp)
            {
                reason = "迟到响应补写释放";
                PublishOpenSnapshot();
                result = await ExecuteReleaseAsync(lease, reason, CancellationToken.None);
                continue;
            }
            RememberEnded(lease, endStatus);
            RemoveLease(lease);
            // 设备已确认释放后才删除运行库行；删除失败不改变设备释放结果，但保留异常信息并转后台清理。
            var cleanupError = await DeleteLeaseRowAsync(lease.Id, lease.TagId);
            lock (lease)
            {
                lease.PersistenceState = cleanupError is null ? MomentaryLeasePersistenceState.Persisted : MomentaryLeasePersistenceState.ReleasedRowCleanupPending;
                lease.PersistenceError = cleanupError;
            }
            PublishOpenSnapshot();
            var final = cleanupError is null
                ? result
                : result with { Message = $"{result.Message}；租约记录删除失败，已转后台清理：{cleanupError}" };
            completion?.TrySetResult(final);
            return final;
        }
    }

    private static string WithReleaseRetryHint(string message) =>
        $"{message}；释放未完成，将自动重试；请核对现场，确认设备已停止后再操作";

    private MomentaryReleaseWorkItem NewWorkItem(Lease lease, string reason, MomentaryReleaseLane lane, MomentaryReleaseKind kind, long dueTs,
        Func<CancellationToken, Task<ControlSubmissionResult>> run)
    {
        var deviceId = lease.Target?.DeviceId ?? _commands.ResolveReleaseTarget(lease.TagId)?.DeviceId;
        return new MomentaryReleaseWorkItem(lease.TagId, deviceId, lease.Id, lane, kind, reason, dueTs, run);
    }

    private Task<ControlSubmissionResult> ScheduleRecoveryReleaseAsync(Lease lease, string reason, MomentaryReleaseKind kind, long dueTs)
    {
        lock (lease)
        {
            lease.Releasing = true;
            lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
            lease.PersistenceError = null;
        }
        var item = NewWorkItem(lease, reason, MomentaryReleaseLane.Recovery, kind, dueTs, async _ =>
        {
            var result = await ExecuteReleaseAsync(lease, reason, CancellationToken.None);
            return await CompleteRecoveryReleaseAsync(lease, reason, kind, result);
        });
        return _scheduler.Enqueue(item);
    }

    private async Task<ControlSubmissionResult> CompleteRecoveryReleaseAsync(Lease lease, string reason, MomentaryReleaseKind kind, ControlSubmissionResult result)
    {
        if (result.Success)
        {
            // 先登记结束并移出活动表再删除行：避免并发恢复对账把尚未清理的旧行误当新孤儿租约重新接手。
            lock (lease)
            {
                lease.Ended = true;
                lease.EndStatus = ReleaseStatus.LeaseExpired;
                lease.Releasing = false;
                lease.NextRetryTs = 0;
                lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
                lease.PersistenceError = null;
            }
            RememberEnded(lease, ReleaseStatus.LeaseExpired);
            _leases.TryRemove(new KeyValuePair<int, Lease>(lease.TagId, lease));
            lock (_recoveryGate) _recoveryPending.RemoveAll(x => x.Id == lease.Id);
            var cleanupError = await DeleteLeaseRowAsync(lease.Id, lease.TagId);
            lock (lease)
            {
                lease.PersistenceState = cleanupError is null ? MomentaryLeasePersistenceState.Persisted : MomentaryLeasePersistenceState.ReleasedRowCleanupPending;
                lease.PersistenceError = cleanupError;
            }
            PublishOpenSnapshot();
            return cleanupError is null ? result : result with { Message = $"{result.Message}；租约记录删除失败，已转后台清理：{cleanupError}" };
        }
        lock (lease)
        {
            lease.Releasing = false;
            lease.NextRetryTs = ScadaTime.NowMs() + _recoveryRetryMs;
            lease.PersistenceState = MomentaryLeasePersistenceState.ReleasePending;
            lease.PersistenceError = null;
        }
        lock (_recoveryGate) { if (!_recoveryPending.Any(x => x.Id == lease.Id)) _recoveryPending.Add(lease); }
        _leases.TryRemove(new KeyValuePair<int, Lease>(lease.TagId, lease));
        PublishOpenSnapshot();
        if (kind == MomentaryReleaseKind.RecoveryRetry)
            _logger.LogWarning("恢复释放重试失败：测点 #{TagId} 写入 {Value}，{Message}", lease.TagId, lease.ReleaseValue, result.Message);
        else
            _logger.LogError("{Reason}补写点动释放失败：测点 #{TagId} 写入 {Value}，{Message}", reason, lease.TagId, lease.ReleaseValue, result.Message);
        return result;
    }

    // 每次真实下发都使用新的释放命令号：同号重放会被本机账本/网关去重为上次结果，无法完成“持续重试”。
    private async Task<ControlSubmissionResult> ExecuteReleaseAsync(Lease lease, string reason, CancellationToken ct)
    {
        ControlSubmissionResult result = new(false, "未执行释放", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.release.not_sent");
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            lease.ReleaseId = Guid.NewGuid();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(_releaseAttemptTimeout);
                result = await _commands.SubmitMomentaryReleaseAsync(lease.TagId, lease.ReleaseValue, lease.Actor,
                    $"{lease.Source}（{reason}）", lease.ReleaseId, timeout.Token, lease.Target).WaitAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                result = new(false, ex.Message, Outcome: GatewayCommandOutcome.Unknown,
                    ErrorCode: "control.release.exception", CorrelationId: Scada.Core.Security.CorrelationContext.Current);
            }
            if (result.Success || result.Outcome is GatewayCommandOutcome.Unknown or GatewayCommandOutcome.Failed) break;
            if (result.Outcome != GatewayCommandOutcome.NotSent || attempt == 3) break;
            try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; }
        }
        return result;
    }

    private bool IsCurrentLeaseLocked(Lease lease) =>
        !lease.Ended
        && _leasesById.TryGetValue(lease.Id, out var byId) && ReferenceEquals(byId, lease)
        && _leases.TryGetValue(lease.TagId, out var byTag) && ReferenceEquals(byTag, lease)
        && byTag.Generation == lease.Generation;

    private sealed record PersistAttempt(bool Success, string? Error = null, bool Leftover = false);

    private sealed record MomentaryPersistenceAttempt(bool Success, MomentaryLeasePersistenceState State, string? Error);

    private sealed class PendingRowCleanup
    {
        public required Guid LeaseId { get; init; }
        public required int TagId { get; init; }
        public required long FirstFailedTs { get; init; }
        public string? Error { get; set; }
        public long LastFailedTs { get; set; }
        public int Attempts { get; set; }
        public long NextRetryTs { get; set; }
        public bool InProgress { get; set; }
    }

    private sealed record EndedLease(int TagId, ReleaseStatus Status);

    private sealed class Lease
    {
        public required Guid Id { get; init; }
        public required int TagId { get; init; }
        public required long Generation { get; init; }
        public required double ReleaseValue { get; init; }
        public required ControlActor Actor { get; init; }
        public required string Source { get; init; }
        public required MomentaryLeaseKind Kind { get; init; }
        public long CreatedTs { get; init; }
        public required long StartDeadlineTs { get; init; }
        public MomentaryReleaseTarget? Target { get; init; }
        public bool Starting { get; set; } = true;
        public bool ReleaseRequested { get; set; }
        public bool Releasing { get; set; }
        public bool Ended { get; set; }
        public bool NeedsExtraRelease { get; set; }
        public ReleaseStatus? EndStatus { get; set; }
        public TaskCompletionSource<ControlSubmissionResult>? ReleasingCompletion { get; set; }
        public long ExpiresTs { get; set; }
        public long NextRetryTs { get; set; }
        public Guid ReleaseId { get; set; } = Guid.NewGuid();
        public MomentaryLeasePersistenceState PersistenceState { get; set; } = MomentaryLeasePersistenceState.PendingSync;
        public string? PersistenceError { get; set; }
        public long PersistenceFailedTs { get; set; }
        public long PersistenceLastAttemptTs { get; set; }
        public int PersistenceAttempts { get; set; }
        // 新建租约在 PersistNewAsync 完成前不参与后台对账（避免对账补建与首次写入竞态）；成功写入后归零。
        public long NextPersistenceRetryTs { get; set; } = long.MaxValue;
    }
}
