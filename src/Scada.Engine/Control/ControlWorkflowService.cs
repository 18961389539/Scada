using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Engine.Control;

public sealed class ControlWorkflowException(string message, int status = 400, string? code = null) : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
}

// 双人复核与顺控执行。顺控在后台逐步执行：每步走完整控制检查与下发，再在超时内等待本步完成条件；任一步失败即停止，其余步骤记为跳过。
public sealed class ControlWorkflowService(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlCommandService commands, RecipeService recipes, ILogger<ControlWorkflowService> logger, INodeRole? role = null) : BackgroundService
{
    public const string RestartInterruptMessage = "服务重启，顺控中断；请核对现场状态后重新执行";
    public const string TakeoverUnknownMessage = "主备接管，顺控结果未知，不会自动续跑；请核对现场状态后重新执行";
    public const string DisconnectUnknownMessage = "写入后断线或回执丢失，结果未知；已停止本步，不会自动重发，请现场核对后由授权人员继续";
    public const string StandbyUnknownMessage = "步骤执行时主备切换，结果未知；已停止本步，不会自动重发，请现场核对后由授权人员继续";
    public const string TagoutUnknownMessage = "步骤执行期间被挂牌，结果未知；已停止本步，不会自动重发，请现场核对后由授权人员继续";
    public const string FeedbackLateMessage = "反馈迟到或无法判定；已停止本步，不会自动重发，请现场核对后由授权人员继续";
    // 上位机只提出控制请求；必要联锁由设备侧控制逻辑保持。失联后上位机不自行重试，责任在现场核对。
    public const string ResponsibilityBoundary = "上位机仅提出控制请求，必要联锁由设备侧控制逻辑保持；失联后不自动重发，须现场核对后再由授权人员发起新命令。";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly INodeRole _role = role ?? new StandaloneNodeRole();
    private long _reconciledGeneration = long.MinValue;
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<int, Task> _tasks = new();
    private readonly CancellationTokenSource _shutdown = new();

    // 宿主正常停止：打断正在等待的步骤，把运行记为中断后再退出（不留下 Running 状态）。
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _shutdown.Cancel();
        try { await Task.WhenAll(_tasks.Values).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken); } catch (Exception ex) { logger.LogWarning(ex, "等待顺控结束超时"); }
        await base.StopAsync(cancellationToken);
    }

    // 仅在主机上收口滞留 Running：备机启动时不把复制来的在途作业写成失败。提升并完成运行库追平后再按结果未知收口，不自动续跑。
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            if (_role.IsActive && _reconciledGeneration != _role.Generation)
            {
                var takeover = _role.Generation > 0;
                await ReconcileOrphanRunsAsync(takeover, stoppingToken);
                _reconciledGeneration = _role.Generation;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    internal async Task ReconcileOrphanRunsAsync(bool takeover, CancellationToken stoppingToken)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(stoppingToken);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(stoppingToken);
            var now = ScadaTime.NowMs();
            var message = takeover ? TakeoverUnknownMessage : RestartInterruptMessage;
            foreach (var run in await runtime.ControlSequenceRuns.Where(x => x.Status == ControlRunStatus.Running).ToListAsync(stoppingToken))
            {
                if (_running.ContainsKey(run.Id)) continue;
                var decision = ControlCommandStateMachine.DecideRun(run.Status, ControlRunEvent.Fail);
                if (!decision.Allowed) continue;
                run.Status = decision.To; run.EndedTs = now; run.Message = message;
                run.ErrorCode = takeover ? "control.run.takeover_unknown" : "control.run.restart_interrupted";
                run.CorrelationId ??= CorrelationContext.Current ?? run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var steps = ReadSteps(run.StepsJson);
                var running = steps.FirstOrDefault(x => x.Status == "running");
                if (running is not null)
                {
                    running.Status = "failed"; running.EndedTs = now; running.NeedsFieldCheck = true;
                    running.Events.Add(Event(now, "interruption", message, needsReview: true));
                    running.Events.Add(Event(now, takeover ? "takeover" : "restart", message, needsReview: true));
                    run.StepsJson = JsonSerializer.Serialize(steps, Json);
                }
                runtime.OperationLogs.Add(Audit(run.StartedByUserId, "system", $"顺控中断 {run.SequenceName}", run.Message, run.Id, correlationId: run.CorrelationId));
            }
            await db.SaveChangesAsync(stoppingToken);
            await runtime.SaveChangesAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "恢复顺控运行状态失败"); }
    }

    // 读取并规范化步骤（旧的线性步骤自动补齐编号与类型，按原顺序执行，行为不变）。
    public static IReadOnlyList<ControlSequenceStep> Steps(ControlSequence sequence) => SequenceGraph.Normalize(JsonSerializer.Deserialize<List<ControlSequenceStep>>(sequence.StepsJson, Json) ?? []);
    public static List<ControlStepResult> InitialResults(IReadOnlyList<ControlSequenceStep> steps) =>
        steps.Select((x, i) => new ControlStepResult { Index = i + 1, StepId = x.Id, Type = x.Type, Name = x.Name, TagId = x.TagId, Value = x.Value }).ToList();

    // 抢占后进程崩溃（或执行抛异常没走到终态）会留下 Executing：超过该时长转 Failed，
    // 由操作员核对现场后重新发起。不能留在 Executing 让界面看起来"正在执行"。
    private const long ExecutingTimeoutMs = 300_000;

    public async Task ExpireAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var expired = await runtime.ControlRequests.AsNoTracking().Where(x => x.Status == ControlRequestStatus.Pending && x.ExpiresTs < now).ToListAsync(ct);
        var expiredIds = new List<ControlRequest>();
        foreach (var r in expired)
        {
            var decision = ControlCommandStateMachine.DecideApproval(r.Status, ControlApprovalEvent.Expire);
            if (!decision.Allowed) continue;
            var correlationId = r.CorrelationId ?? CorrelationContext.Current;
            var updated = await runtime.ControlRequests
                .Where(x => x.Id == r.Id && x.Status == ControlRequestStatus.Pending)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.Status, decision.To)
                    .SetProperty(x => x.DecidedTs, now)
                    .SetProperty(x => x.ErrorCode, "control.approval.expired")
                    .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? correlationId), ct);
            if (updated == 0) continue;
            r.Status = decision.To;
            r.DecidedTs = now;
            expiredIds.Add(r);
            runtime.OperationLogs.Add(Audit(r.RequestedByUserId, r.RequestedBy, "控制复核超时", $"请求 {r.Id} 超时未复核", null, r.TagId, correlationId: correlationId));
        }
        var stuck = await runtime.ControlRequests.AsNoTracking()
            .Where(x => x.Status == ControlRequestStatus.Executing && x.DecidedTs != null && x.DecidedTs < now - ExecutingTimeoutMs)
            .ToListAsync(ct);
        foreach (var r in stuck)
        {
            var decision = ControlCommandStateMachine.DecideApproval(r.Status, ControlApprovalEvent.Timeout);
            if (!decision.Allowed) continue;
            var correlationId = r.CorrelationId ?? CorrelationContext.Current;
            const string resultMessage = "执行中断（服务重启或异常），请核对现场状态后重新发起";
            var updated = await runtime.ControlRequests
                .Where(x => x.Id == r.Id && x.Status == ControlRequestStatus.Executing && x.DecidedTs == r.DecidedTs)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.Status, decision.To)
                    .SetProperty(x => x.ResultMessage, resultMessage)
                    .SetProperty(x => x.ErrorCode, "control.approval.execute_timeout")
                    .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? correlationId), ct);
            if (updated == 0) continue;
            runtime.OperationLogs.Add(Audit(r.RequestedByUserId, "system", "控制请求执行中断", $"请求 {r.Id}：{resultMessage}", null, r.TagId, correlationId: correlationId));
        }
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        foreach (var r in expiredIds.Where(x => x.RecipeDownloadId is not null))
            await recipes.DecidedAsync(r.RecipeDownloadId!.Value, false, new(r.RequestedByUserId, r.RequestedBy), null, "复核超时", ct);
    }

    public async Task<ControlRequest> RequestSequenceAsync(ControlSequence sequence, ControlActor actor, CancellationToken ct)
    {
        if (actor.UserId is not int user) throw new ControlWorkflowException("需要登录用户发起");
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var request = new ControlRequest
        {
            Id = Guid.NewGuid(), Kind = "sequence", SequenceId = sequence.Id, Source = $"顺控 {sequence.Name}", RequestedByUserId = user, RequestedBy = actor.UserName,
            RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + 300_000, Status = ControlRequestStatus.Pending,
            CorrelationId = correlationId
        };
        runtime.ControlRequests.Add(request);
        runtime.OperationLogs.Add(Audit(user, actor.UserName, $"申请执行顺控 {sequence.Name}（待双人复核）", $"待复核，编号 {request.Id}", null,
            targetType: "ControlRequest", targetId: request.Id.ToString("D"), correlationId: correlationId));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        return request;
    }

    // 复核：批准人必须不同于申请人（权限由调用方按区域检查）；批准时重新做全部控制检查。
    public async Task<(ControlRequest Request, ControlSubmissionResult? Result, ControlSequenceRun? Run)> DecideAsync(Guid id, bool approve, ControlActor approver, string? comment, CancellationToken ct)
    {
        await ExpireAsync(ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        // 只读一次用于权限与自审判断；后续状态变更全部走条件更新，不依赖变更跟踪。
        var request = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new ControlWorkflowException("复核请求不存在", 404);
        var self = approver.UserId == request.RequestedByUserId;
        var approvalEvent = approve ? ControlApprovalEvent.Approve : self ? ControlApprovalEvent.Withdraw : ControlApprovalEvent.Reject;
        var approvalDecision = ControlCommandStateMachine.DecideApproval(request.Status, approvalEvent);
        if (!approvalDecision.Allowed)
            throw new ControlWorkflowException($"请求已处理（{request.Status}）", 409, approvalDecision.Reject?.Code);
        if (approve && self) throw new ControlWorkflowException("双人复核须由另一位用户批准", 403, "control.approval.self_approval");
        var correlationId = request.CorrelationId ?? CorrelationContext.Current ?? request.Id.ToString("D");
        using var correlationScope = CorrelationContext.With(correlationId);

        var now = ScadaTime.NowMs();
        var note = comment?.Trim();
        // 驳回与撤回都要留下原因，否则审计只剩「谁处理了」却看不出为什么。
        if (!approve && string.IsNullOrWhiteSpace(note))
            throw new ControlWorkflowException(self ? "请填写撤回原因" : "请填写驳回原因", 400, "control.approval.reason_required");
        var decided = approvalDecision.To;
        // 抢占用条件更新：并发复核时只有一个人能把 Pending 改掉，另一个人影响 0 行后返回 409。
        // 以前是无条件赋值，两人都能通过上面的状态检查，控制命令因此会下发两次。
        var claimed = await runtime.ControlRequests
            .Where(x => x.Id == id && x.Status == ControlRequestStatus.Pending)
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.Status, decided)
                .SetProperty(x => x.DecidedByUserId, approver.UserId)
                .SetProperty(x => x.DecidedBy, approver.UserName)
                .SetProperty(x => x.DecidedTs, now)
                .SetProperty(x => x.Comment, note)
                .SetProperty(x => x.ErrorCode, (string?)null)
                .SetProperty(x => x.CorrelationId, x => x.CorrelationId ?? correlationId)
                .SetProperty(x => x.ResultMessage, approve ? "执行中" : (string?)null), ct);
        if (claimed == 0) throw new ControlWorkflowException("请求已被其他复核人处理，请刷新后查看", 409, "control.approval.already_terminal");
        request.Status = decided; request.DecidedByUserId = approver.UserId; request.DecidedBy = approver.UserName;
        request.DecidedTs = now; request.Comment = note; request.ResultMessage = approve ? "执行中" : null; request.CorrelationId = correlationId;

        if (!approve)
        {
            runtime.OperationLogs.Add(Audit(approver.UserId, approver.UserName, self ? "撤回控制申请" : "驳回控制申请",
                $"请求 {request.Id}（申请人 {request.RequestedBy}）{comment}", null, request.TagId, "ControlRequest", request.Id.ToString("D"), correlationId: correlationId));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            if (request.RecipeDownloadId is int rejected)
                await recipes.DecidedAsync(rejected, false, new(request.RequestedByUserId, request.RequestedBy), null, self ? "申请人撤回" : $"复核人 {approver.UserName} 驳回", ct);
            return (request, null, null);
        }
        runtime.OperationLogs.Add(Audit(approver.UserId, approver.UserName, "批准控制申请", $"请求 {request.Id}（申请人 {request.RequestedBy}）{comment}", null, request.TagId, "ControlRequest", request.Id.ToString("D"), correlationId: correlationId));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        if (request.Kind == "recipe" && request.RecipeDownloadId is int downloadId)
        {
            try
            {
                await recipes.DecidedAsync(downloadId, true, new(request.RequestedByUserId, request.RequestedBy), approver.UserName, "", ct);
                var done = ControlCommandStateMachine.DecideApproval(ControlRequestStatus.Executing, ControlApprovalEvent.ExecuteSucceeded);
                request.Status = done.To; request.ErrorCode = null;
                request.ResultMessage = $"已开始下发 #{downloadId}";
            }
            catch (Exception ex)
            {
                var failed = ControlCommandStateMachine.DecideApproval(ControlRequestStatus.Executing, ControlApprovalEvent.ExecuteFailed);
                request.Status = failed.To; request.ErrorCode = "control.request.execution_failed"; request.ResultMessage = Trim(ex.Message);
            }
            await FinishAsync(runtime, request);
            return (request, null, null);
        }
        if (request.Kind == "sequence")
        {
            var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.SequenceId, ct);
            if (sequence is null)
            {
                var failed = ControlCommandStateMachine.DecideApproval(ControlRequestStatus.Executing, ControlApprovalEvent.ExecuteFailed);
                request.Status = failed.To; request.ErrorCode = "control.run.sequence_missing"; request.ResultMessage = "顺控已删除";
                await FinishAsync(runtime, request);
                return (request, null, null);
            }
            var run = await StartAsync(sequence, new(request.RequestedByUserId, request.RequestedBy), approver.UserName, ct);
            request.RunId = run.Id; request.ResultMessage = $"已启动运行 #{run.Id}";
            var started = ControlCommandStateMachine.DecideApproval(ControlRequestStatus.Executing, ControlApprovalEvent.ExecuteSucceeded);
            request.Status = started.To; request.ErrorCode = null;
            await FinishAsync(runtime, request);
            return (request, null, run);
        }
        var result = await commands.SubmitAsync(new ControlSubmission(request.TagId!.Value, request.Value ?? 0, new(request.RequestedByUserId, request.RequestedBy), ControlOrigin.Operator,
            request.Source, Confirmed: true, RequestId: request.Id, PreApproved: true, ApprovedBy: approver.UserName, Text: request.Text, CorrelationId: correlationId), ct);
        var outcome = ControlCommandStateMachine.DecideApproval(ControlRequestStatus.Executing,
            result.Success ? ControlApprovalEvent.ExecuteSucceeded : ControlApprovalEvent.ExecuteFailed);
        request.Status = outcome.To;
        request.ErrorCode = result.Success ? null : result.ErrorCode ?? "control.request.execution_failed";
        request.ResultMessage = Trim(result.Message);
        await FinishAsync(runtime, request);
        return (request, result, null);
    }

    // 终态写入：request 是 AsNoTracking 读出来的，SaveChanges 不会持久化它，必须显式更新。
    // 不受请求取消影响——走到这里控制可能已经下发，记录状态必须落库；写失败则靠 ExpireAsync 的超时回收兜底。
    private static Task<int> FinishAsync(RuntimeDbContext runtime, ControlRequest request) =>
        runtime.ControlRequests.Where(x => x.Id == request.Id && x.Status == ControlRequestStatus.Executing)
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.Status, request.Status)
                .SetProperty(x => x.ResultMessage, request.ResultMessage)
                .SetProperty(x => x.ErrorCode, request.ErrorCode)
                .SetProperty(x => x.RunId, request.RunId), CancellationToken.None);

    public async Task<(bool Ok, IReadOnlyList<string> Refusals)> CheckStartAsync(ControlSequence sequence, ControlActor actor, CancellationToken ct)
    {
        var refusals = new List<string>();
        foreach (var step in Steps(sequence))
        {
            if (step.Type != "write" || step.TagId is not int tagId) continue;
            var label = string.IsNullOrWhiteSpace(step.Name) ? (step.Id ?? $"#{tagId}") : step.Name;
            var check = await commands.CheckAsync(tagId, step.Value, actor, ct);
            if (check is null) refusals.Add($"{label}：测点不存在");
            else if (check.Refusals.Count > 0)
                refusals.AddRange(check.Refusals.Select(reason => $"{label}：{reason}"));
        }
        return (refusals.Count == 0, refusals);
    }

    // 同一区域是否有其他运行中的顺控：界面据此提示操作员确认，避免两条序列同时操作同一设备。
    public async Task<IReadOnlyList<ControlSequenceRun>> RunningInAreaAsync(int areaId, int? excludeSequenceId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return await runtime.ControlSequenceRuns.AsNoTracking()
            .Where(x => x.AreaId == areaId && x.Status == ControlRunStatus.Running && (excludeSequenceId == null || x.SequenceId != excludeSequenceId))
            .OrderByDescending(x => x.StartedTs)
            .Take(20)
            .ToListAsync(ct);
    }

    public async Task<ControlSequenceRun> StartAsync(ControlSequence sequence, ControlActor actor, string? approvedBy, CancellationToken ct)
    {
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        var steps = Steps(sequence);
        if (steps.Count == 0) throw new ControlWorkflowException("顺控没有步骤", 400, "control.run.no_steps");
        var preflight = await CheckStartAsync(sequence, actor, ct);
        if (!preflight.Ok) throw new ControlWorkflowException("顺控启动前复查未通过，未执行任何步骤：" + string.Join("；", preflight.Refusals), 400, "control.run.preflight_failed");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == sequence.Id && x.Status == ControlRunStatus.Running, ct))
            throw new ControlWorkflowException("该顺控正在运行", 409, "control.run.already_running");
        var start = ControlCommandStateMachine.DecideRun(ControlRunStatus.Running, ControlRunEvent.Start);
        if (!start.Allowed) throw new ControlWorkflowException(start.Reject?.Message ?? "顺控不能启动", 409, start.Reject?.Code);
        var run = new ControlSequenceRun
        {
            SequenceId = sequence.Id, SequenceName = sequence.Name, AreaId = sequence.AreaId, Status = start.To, StartedTs = ScadaTime.NowMs(),
            StartedByUserId = actor.UserId, StartedBy = actor.UserName, ApprovedBy = approvedBy,
            StepsJson = JsonSerializer.Serialize(InitialResults(steps), Json),
            DefinitionJson = JsonSerializer.Serialize(steps, Json), CorrelationId = correlationId
        };
        runtime.ControlSequenceRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"启动顺控 {sequence.Name}", approvedBy is null ? $"运行 #{run.Id}" : $"运行 #{run.Id}，复核人 {approvedBy}", run.Id,
            correlationId: correlationId));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        var cts = new CancellationTokenSource(); _running[run.Id] = cts;
        _tasks[run.Id] = Task.Run(() => RunAsync(run.Id, sequence, steps, actor, approvedBy, cts.Token));
        return run;
    }

    public async Task<bool> AbortAsync(int runId, ControlActor actor, CancellationToken ct)
    {
        if (!_running.TryGetValue(runId, out var cts)) return false;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(ct))
        {
            var run = await runtime.ControlSequenceRuns.AsNoTracking().Where(x => x.Id == runId).Select(x => new { x.CorrelationId }).FirstOrDefaultAsync(ct);
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"中止顺控运行 #{runId}", "已请求中止（当前步骤结束后停止）", runId,
                correlationId: run?.CorrelationId ?? CorrelationContext.Current));
            await runtime.SaveChangesAsync(ct);
        }
        cts.Cancel();
        return true;
    }

    // 测试用：等待某次运行结束。
    public Task WaitAsync(int runId) => _tasks.TryGetValue(runId, out var task) ? task : Task.CompletedTask;

    private sealed class RunContext
    {
        public required int RunId; public required ControlSequence Sequence; public required IReadOnlyList<ControlSequenceStep> Steps; public required Dictionary<string, int> Index;
        public required List<ControlStepResult> Results; public required ControlActor Actor; public string? ApprovedBy; public CancellationToken Abort;
        public string? CorrelationId;
        public readonly ConcurrentDictionary<string, int> Jumps = new();
        public readonly List<string> Continued = []; public string? Diverted; public int Executed;
        public readonly SemaphoreSlim SaveGate = new(1, 1);
        // 步骤中途的断线、切备、挂牌由监视器置位，等待被取消后转成“结果未知、转现场核对”。
        public volatile string? Interruption;
        public string ContinueAuthority => $"申请人 {Actor.UserName}" + (ApprovedBy is string a ? $"、批准人 {a}" : "") + " 或该顺控区域有控制权限的当班人员";
    }
    private enum PathOutcome { Ended, Joined, Failed, Aborted }
    private sealed record PathResult(PathOutcome Outcome, string? Message = null);
    public const int MaxExecutedSteps = 10_000;
    // 每步只保留这么多次最近记录。StepsJson 每次步骤结束都整份重写，不能按总步数上限去追加全量轨迹。
    public const int RecentPassLimit = 8;

    private async Task RunAsync(int runId, ControlSequence sequence, IReadOnlyList<ControlSequenceStep> steps, ControlActor actor, string? approvedBy, CancellationToken ct)
    {
        var ctx = new RunContext
        {
            RunId = runId, Sequence = sequence, Steps = steps, Index = steps.Select((x, i) => (x.Id!, i)).ToDictionary(x => x.Item1, x => x.i),
            Results = InitialResults(steps), Actor = actor, ApprovedBy = approvedBy, Abort = ct,
            CorrelationId = CorrelationContext.Current ?? runId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var status = ControlRunStatus.Completed; string? message = null;
        try
        {
            var result = await RunPathAsync(ctx, steps[0].Id!, null, CancellationToken.None);
            (status, message) = result.Outcome switch
            {
                PathOutcome.Aborted => (ControlRunStatus.Aborted, result.Message),
                PathOutcome.Failed => (ControlRunStatus.Failed, result.Message),
                _ when ctx.Diverted is not null => (ControlRunStatus.Failed, $"{ctx.Diverted}；失败处理步骤已执行完毕，请核对现场"),
                _ when ctx.Continued.Count > 0 => (ControlRunStatus.Completed, $"完成，但有 {ctx.Continued.Count} 处步骤失败已按配置继续：{string.Join("；", ctx.Continued.Take(5))}"),
                _ => (ControlRunStatus.Completed, null)
            };
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            status = ControlRunStatus.Failed; message = "服务停止，顺控中断；请核对现场状态后重新执行";
        }
        catch (Exception ex) { status = ControlRunStatus.Failed; message = Trim("顺控执行异常：" + ex.Message); logger.LogError(ex, "顺控 {Name} 执行异常", sequence.Name); }
        lock (ctx.Results)
        {
            foreach (var r in ctx.Results.Where(x => x.Status == "running"))
            {
                r.Status = "failed"; r.Message = _shutdown.IsCancellationRequested ? "服务停止，中断" : r.Message ?? "未完成";
                r.EndedTs = ScadaTime.NowMs(); r.NeedsFieldCheck = true; r.ContinueAuthority = ctx.ContinueAuthority;
                var why = ctx.Interruption ?? r.Message ?? "中断";
                r.Events.Add(Event(r.EndedTs.Value, "interruption", why, needsReview: true));
                Remember(ctx, r);
            }
            foreach (var r in ctx.Results.Where(x => x.Status is "pending")) r.Status = "skipped";
        }
        try
        {
            await SaveAsync(ctx, status, message);
            await using var db = await factory.CreateDbContextAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync();
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"顺控结束 {sequence.Name}", status switch
            {
                ControlRunStatus.Completed => message is null ? "完成" : message, ControlRunStatus.Aborted => "中止：" + message, _ => (message?.Contains("中断") == true ? "中断：" : "失败：") + message
            }, runId, correlationId: ctx.CorrelationId));
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
        finally { _running.TryRemove(runId, out var cts); cts?.Dispose(); }
    }

    private static string? Fallthrough(RunContext ctx, int i) => ctx.Steps[i].Next ?? (i + 1 < ctx.Steps.Count ? ctx.Steps[i + 1].Id : null);

    // 沿步骤图执行一条路径，直到结束、到达 stopAt（并行分支的汇合步骤）、失败或中止。
    private async Task<PathResult> RunPathAsync(RunContext ctx, string? id, string? stopAt, CancellationToken branch)
    {
        while (true)
        {
            if (id is null) return new(PathOutcome.Ended);
            if (id == stopAt) return new(PathOutcome.Joined);
            var i = ctx.Index[id]; var step = ctx.Steps[i]; var r = ctx.Results[i];
            if (_shutdown.IsCancellationRequested) return new(PathOutcome.Failed, $"服务停止，顺控在步骤“{step.Name}”之前中断；请核对现场状态后重新执行");
            if (ctx.Abort.IsCancellationRequested) return new(PathOutcome.Aborted, $"在步骤“{step.Name}”之前中止");
            if (branch.IsCancellationRequested) return new(PathOutcome.Aborted, "分支已停止（其他分支已满足汇合条件或已失败）");
            if (Interlocked.Increment(ref ctx.Executed) > MaxExecutedSteps) return new(PathOutcome.Failed, $"执行步数超过 {MaxExecutedSteps}，已停止");
            lock (ctx.Results)
            {
                r.Status = "running"; r.StartedTs = ScadaTime.NowMs(); r.EndedTs = null; r.Executions++;
                r.Message = null; r.ExitKind = null; r.ExitTo = null;
                r.Events = [Event(r.StartedTs.Value, "precondition", $"准备执行：{DescribePrecondition(step)}", tagId: step.TagId, value: step.Value,
                    expression: step.ConfirmExpression ?? step.Expression, timeoutMs: step.TimeoutMs)];
                r.NeedsFieldCheck = false; r.ContinueAuthority = null; r.FieldCheckBy = null; r.FieldCheckTs = null; r.FieldCheckResolution = null; r.FieldCheckNote = null;
            }
            // 写步骤在真正拿到命令结果后再首次落盘 running 状态：长反馈等待期间时间线已经能看到
            // “已发命令/回读”，也避免界面看到一个尚未完成下发的 running 步骤后抢先改变挂牌/切备。
            if (step.Type != "write") await SaveAsync(ctx, null, null);
            if (step.Type == "end") { Finish(ctx, r, "done", "结束"); Remember(ctx, r); return new(PathOutcome.Ended); }
            var outcome = await ExecuteStepAsync(ctx, i, step, branch);
            lock (ctx.Results)
            {
                r.NeedsFieldCheck = outcome.NeedsFieldCheck;
                if (outcome.NeedsFieldCheck) r.ContinueAuthority = ctx.ContinueAuthority;
            }
            if (outcome.Ok) { Finish(ctx, r, "done", outcome.Message); TakeExit(ctx, r, outcome.ExitKind, outcome.ExitTo); Remember(ctx, r); id = outcome.Next; continue; }
            Finish(ctx, r, "failed", outcome.Message);
            var failure = $"第 {i + 1} 步“{step.Name}”失败：{outcome.Message}";
            // 结果未知（断线/切备/挂牌/反馈迟到）必须转现场核对，不能按失败处理自动转入其他步骤继续下发。
            if (outcome.NeedsFieldCheck) { await SaveAsync(ctx, null, null); return new(PathOutcome.Failed, failure + "；已转现场核对，不自动续跑"); }
            // 中止与服务停止不走失败处理（不能因此转入其他步骤继续下发）。
            if (ctx.Abort.IsCancellationRequested) { Remember(ctx, r); return new(PathOutcome.Aborted, $"在步骤“{step.Name}”中止"); }
            if (_shutdown.IsCancellationRequested) { Remember(ctx, r); return new(PathOutcome.Failed, $"服务停止，顺控在步骤“{step.Name}”中断；请核对现场状态后重新执行"); }
            if (branch.IsCancellationRequested) { Remember(ctx, r); return new(PathOutcome.Aborted, "分支已停止（其他分支已满足汇合条件或已失败）"); }
            switch (step.OnFailure)
            {
                case "continue":
                    lock (ctx.Continued) ctx.Continued.Add(failure);
                    id = Fallthrough(ctx, i);
                    TakeExit(ctx, r, "next", id);
                    Remember(ctx, r);
                    continue;
                case "goto":
                    lock (ctx.Continued) ctx.Diverted ??= $"{failure}，已转入失败处理步骤 {step.OnFailureGoto}";
                    id = step.OnFailureGoto;
                    TakeExit(ctx, r, "fail", id);
                    Remember(ctx, r);
                    continue;
                default: Remember(ctx, r); return new(PathOutcome.Failed, failure);
            }
        }
    }

    private void Finish(RunContext ctx, ControlStepResult r, string status, string? message)
    {
        lock (ctx.Results)
        {
            r.Status = status; r.Message = message is null ? null : Trim(message); r.EndedTs = ScadaTime.NowMs();
            var kind = r.ExitKind ?? "end";
            r.Events.Add(Event(r.EndedTs.Value, "exit", $"退出：{status}" + (message is null ? "" : $"；{Trim(message)}") + (r.ExitTo is null ? "" : $"；转至 {r.ExitTo}"),
                tagId: r.TagId, value: r.Value, exitKind: kind, exitTo: r.ExitTo, needsReview: r.NeedsFieldCheck));
            if (r.Events.Count > 64) r.Events.RemoveRange(0, r.Events.Count - 64);
        }
    }

    // 记下本步这一次离开时走的边。目标为空表示没有边（例如已经是最后一步）。
    private static void TakeExit(RunContext ctx, ControlStepResult r, string? kind, string? to)
    {
        if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(to)) return;
        lock (ctx.Results) { r.ExitKind = kind; r.ExitTo = to; }
    }

    // 这一次已经结束（离开、失败或被中止）后记一笔。仍在执行的不记，最近若干次之外的丢掉。
    private static void Remember(RunContext ctx, ControlStepResult r)
    {
        lock (ctx.Results)
        {
            r.Recent.Add(new ControlStepPass
            {
                Execution = r.Executions, Status = r.Status, Message = r.Message,
                StartedTs = r.StartedTs, EndedTs = r.EndedTs, ExitKind = r.ExitKind, ExitTo = r.ExitTo,
                Events = [.. r.Events], NeedsFieldCheck = r.NeedsFieldCheck
            });
            if (r.Recent.Count > RecentPassLimit) r.Recent.RemoveRange(0, r.Recent.Count - RecentPassLimit);
        }
    }

    private readonly record struct StepOutcome(bool Ok, string Message, string? Next, string? ExitKind, string? ExitTo, bool NeedsFieldCheck = false)
    {
        public static StepOutcome Pass(string message, string? next, string kind) => new(true, message, next, next is null ? null : kind, next);
        public static StepOutcome Stop(string message) => new(false, message, null, null, null);
        public static StepOutcome Uncertain(string message) => new(false, message, null, null, null, true);
    }

    // 步骤执行期间持续监视：切备、新挂牌都让本步结果变成未知；监视只取消等待，不会打断已经发出的写。
    private async Task WatchInterruptionAsync(RunContext ctx, ControlSequenceStep step, CancellationTokenSource wait, CancellationToken ct)
    {
        var started = ScadaTime.NowMs();
        var deviceId = TagDevice(step);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_role.IsActive) { Interrupted(ctx, wait, StandbyUnknownMessage); return; }
                if (step.TagId is int tagId && deviceId is int dev)
                {
                    await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                    var changed = await runtime.ControlLockouts.AsNoTracking()
                        .AnyAsync(x => x.RemovedTs == null && x.PlacedTs >= started && (x.TagId == tagId || x.DeviceId == dev), ct);
                    if (changed) { Interrupted(ctx, wait, TagoutUnknownMessage); return; }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { logger.LogDebug(ex, "顺控步骤中断监视失败"); }
            try { await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return; }
        }
    }

    // 监视器只负责判定“不确定”，必须主动取消等待，否则步骤会一直等到超时才收口。
    private static void Interrupted(RunContext ctx, CancellationTokenSource wait, string reason)
    {
        ctx.Interruption = reason;
        try { wait.Cancel(); } catch (ObjectDisposedException) { }
    }

    private int? TagDevice(ControlSequenceStep step)
    {
        if (step.TagId is not int tagId) return null;
        using var db = factory.CreateDbContext();
        return db.Tags.AsNoTracking().Where(x => x.Id == tagId).Select(x => x.DeviceId).FirstOrDefault();
    }

    private static Scada.Core.Models.ControlStepEvent Event(long ts, string kind, string message, int? tagId = null, double? value = null,
        double? readBack = null, string? readBackText = null, Guid? commandId = null, string? outcome = null, string? actor = null,
        string? expression = null, int? timeoutMs = null, string? exitKind = null, string? exitTo = null, bool needsReview = false) => new()
    {
        Ts = ts, Kind = kind, Message = message is null ? "" : Trim(message), TagId = tagId, Value = value, ReadBack = readBack,
        ReadBackText = readBackText, CommandId = commandId, Outcome = outcome, Actor = actor, Expression = expression,
        TimeoutMs = timeoutMs, ExitKind = exitKind, ExitTo = exitTo, NeedsReview = needsReview
    };

    private static string DescribePrecondition(ControlSequenceStep step) => step.Type switch
    {
        "write" => $"写测点 #{step.TagId} = {step.Value}" + (step.DelayMs > 0 ? $"，写后延时 {step.DelayMs}ms" : ""),
        "wait" => $"等待条件 {step.Expression}",
        "condition" => $"判断条件 {step.Expression}",
        "parallel" => $"并行分支 {string.Join("、", step.Branches ?? [])}，汇合 {step.Join}（{step.JoinMode}）",
        "join" => $"汇合（{step.JoinMode}）",
        "jump" => $"跳转 {step.Target}，上限 {step.MaxIterations}",
        "end" => "结束",
        _ => step.Type
    };

    private static List<ControlStepResult> ReadSteps(string json)
    {
        try { return JsonSerializer.Deserialize<List<ControlStepResult>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private async Task<StepOutcome> ExecuteStepAsync(RunContext ctx, int i, ControlSequenceStep step, CancellationToken branch)
    {
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(step.TimeoutMs, 100, 600_000));
        // 等待可被服务停止、中止、并行分支停止或中断监视打断（写入本身不会被打断）。
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, branch, ctx.Abort);
        ctx.Interruption = null;
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(waitCts.Token);
        var watch = WatchInterruptionAsync(ctx, step, waitCts, watchCts.Token);
        try { return await ExecuteCoreAsync(ctx, i, step, branch, timeout, waitCts.Token); }
        catch (OperationCanceledException) when (ctx.Interruption is not null)
        {
            var reason = ctx.Interruption;
            lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "interruption", reason, needsReview: true));
            return StepOutcome.Uncertain(reason);
        }
        catch (OperationCanceledException) when (!_shutdown.IsCancellationRequested && (branch.IsCancellationRequested || ctx.Abort.IsCancellationRequested))
        {
            return StepOutcome.Stop(ctx.Abort.IsCancellationRequested ? "已中止" : "分支已停止");
        }
        finally { watchCts.Cancel(); try { await watch; } catch (OperationCanceledException) { } }
    }

    private async Task<StepOutcome> ExecuteCoreAsync(RunContext ctx, int i, ControlSequenceStep step, CancellationToken branch, TimeSpan timeout, CancellationToken wait)
    {
        var allowSimulated = commands.AllowsSimulatedConditions(ctx.Steps.Where(x => x.Type == "write" && x.TagId is int).Select(x => x.TagId!.Value));
        switch (step.Type)
        {
            case "write":
            {
                var result = await commands.SubmitAsync(new ControlSubmission(step.TagId!.Value, step.Value, ctx.Actor, ControlOrigin.Sequence, $"顺控 {ctx.Sequence.Name} 步骤 {step.Id} {step.Name}",
                    Confirmed: true, PreApproved: ctx.ApprovedBy is not null, ApprovedBy: ctx.ApprovedBy), CancellationToken.None);
                lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "command", result.Message, tagId: step.TagId, value: step.Value,
                    commandId: result.CommandId, outcome: result.Outcome?.ToString(), actor: ctx.Actor.UserName));
                await SaveAsync(ctx, null, null);
                if (!result.Success)
                {
                    var uncertain = result.Outcome == GatewayCommandOutcome.Unknown || ctx.Interruption is not null;
                    var message = uncertain ? ctx.Interruption ?? DisconnectUnknownMessage : result.Message;
                    if (uncertain) lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "interruption", message, needsReview: true));
                    return uncertain ? StepOutcome.Uncertain(message) : StepOutcome.Stop(result.Message);
                }
                lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "readback", $"回读 {result.ReadBack:0.###}{(result.ReadBackText is null ? "" : $" / {result.ReadBackText}")}",
                    tagId: step.TagId, value: step.Value, readBack: result.ReadBack, readBackText: result.ReadBackText, commandId: result.CommandId));
                await SaveAsync(ctx, null, null);
                if (step.DelayMs > 0) await Task.Delay(Math.Min(step.DelayMs, 600_000), wait);
                if (!string.IsNullOrWhiteSpace(step.ConfirmExpression))
                {
                    lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "feedback", $"等待反馈条件 {step.ConfirmExpression}，超时 {timeout.TotalMilliseconds:0} 毫秒",
                        expression: step.ConfirmExpression, timeoutMs: (int)timeout.TotalMilliseconds, tagId: step.TagId));
                    var waitResult = await commands.WaitAsync(step.ConfirmExpression, timeout, wait, allowSimulated);
                    lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), waitResult.Ok ? "feedback" : "timeout", waitResult.Ok ? "反馈条件成立" : waitResult.Reason,
                        expression: step.ConfirmExpression, timeoutMs: (int)timeout.TotalMilliseconds, tagId: step.TagId, needsReview: !waitResult.Ok));
                    if (!waitResult.Ok)
                    {
                        if (waitResult.Status == ControlFeedbackStatus.Cancelled) wait.ThrowIfCancellationRequested();
                        // 写命令已发出但反馈未确认：无论超时、质量异常、过期还是无法判定，都按结果未知转现场核对，绝不自动续跑/重发。
                        var message = ctx.Interruption ?? (waitResult.Indeterminate ? $"完成条件无法判定：{waitResult.Reason}" : $"完成条件未满足：{waitResult.Reason}");
                        return StepOutcome.Uncertain(message);
                    }
                }
                return StepOutcome.Pass(result.Message, Fallthrough(ctx, i), "next");
            }
            case "wait":
            {
                lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), "feedback", $"等待条件 {step.Expression}，超时 {timeout.TotalMilliseconds:0} 毫秒",
                    expression: step.Expression, timeoutMs: (int)timeout.TotalMilliseconds));
                var waitResult = await commands.WaitAsync(step.Expression!, timeout, wait, allowSimulated);
                lock (ctx.Results) ctx.Results[i].Events.Add(Event(ScadaTime.NowMs(), waitResult.Ok ? "feedback" : "timeout", waitResult.Ok ? "条件成立" : waitResult.Reason,
                    expression: step.Expression, timeoutMs: (int)timeout.TotalMilliseconds, needsReview: !waitResult.Ok));
                if (waitResult.Ok) return StepOutcome.Pass("条件成立", Fallthrough(ctx, i), "next");
                if (waitResult.Status == ControlFeedbackStatus.Cancelled) wait.ThrowIfCancellationRequested();
                var late = waitResult.Indeterminate || waitResult.Status == ControlFeedbackStatus.Cancelled;
                var text = ctx.Interruption ?? (late ? FeedbackLateMessage : $"等待条件超时：{waitResult.Reason}");
                return late || ctx.Interruption is not null ? StepOutcome.Uncertain(text) : StepOutcome.Stop(text);
            }
            case "condition":
            {
                var (value, why) = commands.TryEvaluate(step.Expression!, allowSimulated);
                if (value is null) return StepOutcome.Stop($"条件无法判定：{why}");
                return value.Value
                    ? StepOutcome.Pass($"条件成立 → {step.Then}", step.Then, "then")
                    : StepOutcome.Pass($"条件不成立 → {step.Else ?? Fallthrough(ctx, i) ?? "结束"}", step.Else ?? Fallthrough(ctx, i), "else");
            }
            case "jump":
            {
                var count = ctx.Jumps.AddOrUpdate(step.Id!, 1, (_, n) => n + 1);
                if (count > step.MaxIterations) return StepOutcome.Stop($"循环超过上限 {step.MaxIterations} 次");
                return StepOutcome.Pass($"第 {count} 次跳转 → {step.Target}", step.Target, "target");
            }
            case "parallel":
            {
                var join = ctx.Index[step.Join!]; var joinStep = ctx.Steps[join];
                using var siblings = CancellationTokenSource.CreateLinkedTokenSource(branch);
                var tasks = step.Branches!.Select(b => Task.Run(() => RunPathAsync(ctx, b, step.Join, siblings.Token))).ToList();
                var pending = tasks.ToList(); PathResult? winner = null; var failures = new List<string>();
                while (pending.Count > 0)
                {
                    var done = await Task.WhenAny(pending); pending.Remove(done);
                    PathResult outcome;
                    try { outcome = await done; }
                    catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                    {
                        // 服务停止：等其余分支也退出后再向上抛出，避免运行结束后仍有分支在下发。
                        siblings.Cancel();
                        try { await Task.WhenAll(pending); } catch { /* 同样是停止导致的取消 */ }
                        throw;
                    }
                    catch (Exception ex) { outcome = new(PathOutcome.Failed, Trim("分支执行异常：" + ex.Message)); logger.LogError(ex, "顺控 {Name} 分支异常", ctx.Sequence.Name); }
                    if (outcome.Outcome == PathOutcome.Joined)
                    {
                        if (joinStep.JoinMode == "any" && winner is null) { winner = outcome; siblings.Cancel(); }
                    }
                    else if (outcome.Outcome == PathOutcome.Failed || outcome.Outcome == PathOutcome.Aborted && !siblings.IsCancellationRequested)
                    {
                        failures.Add(outcome.Message ?? "分支失败");
                        if (joinStep.JoinMode != "any") siblings.Cancel(); // all：任一分支失败，其余分支在当前步骤结束后停止
                    }
                }
                var r = ctx.Results[join];
                lock (ctx.Results) { r.Executions++; r.StartedTs ??= ScadaTime.NowMs(); }
                if (_shutdown.IsCancellationRequested) { Finish(ctx, r, "failed", "服务停止，中断"); Remember(ctx, r); return StepOutcome.Stop("服务停止，中断"); }
                if (ctx.Abort.IsCancellationRequested) { Finish(ctx, r, "failed", "已中止"); Remember(ctx, r); return StepOutcome.Stop("已中止"); }
                var success = joinStep.JoinMode == "any" ? winner is not null : failures.Count == 0;
                if (!success)
                {
                    var why = joinStep.JoinMode == "any" ? $"所有分支均未成功：{string.Join("；", failures)}" : $"分支失败：{string.Join("；", failures)}";
                    Finish(ctx, r, "failed", why); Remember(ctx, r); return StepOutcome.Stop(why);
                }
                var after = Fallthrough(ctx, join);
                Finish(ctx, r, "done", joinStep.JoinMode == "any" ? "任一分支完成，已汇合" : "全部分支完成，已汇合");
                TakeExit(ctx, r, "next", after);
                Remember(ctx, r);
                return new StepOutcome(true, $"并行完成（{(joinStep.JoinMode == "any" ? "任一" : "全部")}）", after, "join", step.Join);
            }
            default: return StepOutcome.Stop($"步骤类型 {step.Type} 不能直接执行");
        }
    }

    private async Task SaveAsync(RunContext ctx, ControlRunStatus? status, string? message)
    {
        await ctx.SaveGate.WaitAsync();
        try
        {
            string json; lock (ctx.Results) json = JsonSerializer.Serialize(ctx.Results, Json);
            await using var db = await factory.CreateDbContextAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync();
            var run = await runtime.ControlSequenceRuns.SingleAsync(x => x.Id == ctx.RunId);
            run.StepsJson = json;
            run.CorrelationId ??= ctx.CorrelationId;
            if (status is ControlRunStatus s)
            {
                var evt = s switch
                {
                    ControlRunStatus.Completed => ControlRunEvent.Complete,
                    ControlRunStatus.Aborted => ControlRunEvent.Abort,
                    _ => ControlRunEvent.Fail
                };
                var decision = ControlCommandStateMachine.DecideRun(run.Status, evt);
                if (decision.Allowed)
                {
                    run.Status = decision.To;
                    run.EndedTs = ScadaTime.NowMs();
                    run.Message = message is null ? null : Trim(message);
                    run.ErrorCode = decision.To switch
                    {
                        ControlRunStatus.Completed => null,
                        ControlRunStatus.Aborted => "control.run.aborted",
                        _ => "control.run.failed"
                    };
                }
            }
            await db.SaveChangesAsync();
            await runtime.SaveChangesAsync();
        }
        finally { ctx.SaveGate.Release(); }
    }

    private static string Trim(string text) => text.Length > 500 ? text[..500] : text;

    private static OperationLog Audit(int? userId, string userName, string action, string result, int? runId, int? tagId = null,
        string? targetType = null, string? targetId = null, string? correlationId = null) => new()
    {
        UserId = userId, UserName = userName, Ts = ScadaTime.NowMs(), Action = action, Result = Trim(result), TagId = tagId,
        TargetType = targetType ?? (runId is null ? "Control" : "ControlSequenceRun"), TargetId = targetId ?? runId?.ToString(),
        CorrelationId = correlationId ?? CorrelationContext.Current
    };
}
