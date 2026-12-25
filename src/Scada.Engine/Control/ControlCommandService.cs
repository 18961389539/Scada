using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Licensing;
using Scada.Core.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Data;

namespace Scada.Engine.Control;

public enum ControlOrigin { Operator, Screen, Sequence, Script, Recipe, Annunciator, External, Traceability }

public sealed record ControlActor(int? UserId, string UserName);

// 一次控制提交。ConfirmationGrantTs：服务端确认凭据的签发时间，由 CheckAndGrant 产生并被一次性消费；
// 客户端传来的 Confirmed 只是界面声明，不能单独放行。PreApproved：已通过双人复核（复核批准或顺控启动已复核）。
// Text 非空表示字符串测点写入，此时 Value 不参与判断。
public sealed record ControlSubmission(int TagId, double Value, ControlActor Actor, ControlOrigin Origin, string Source,
    bool Confirmed = false, Guid? RequestId = null, bool PreApproved = false, string? ApprovedBy = null, string? Text = null,
    long? ConfirmationGrantTs = null, bool Service = false, string? CorrelationId = null,
    string? IdempotencyKey = null, long? ExpireAt = null, int? ExpiresInMs = null,
    string? ExpectedDeviceState = null, string? InterlockSnapshot = null);

public sealed record ControlSubmissionResult(bool Success, string Message, double? ReadBack = null, GatewayCommandOutcome? Outcome = null, Guid? CommandId = null,
    bool Pending = false, Guid? ApprovalId = null, IReadOnlyList<string>? Refusals = null, string? ReadBackText = null,
    string? ErrorCode = null, string? CorrelationId = null, string? ResultCode = null,
    long? ExecutedAt = null, ControlCommandStatus? CommandStatus = null, bool IdempotentReplay = false)
{
    public ControlErrorClassification? ErrorClassification =>
        string.IsNullOrWhiteSpace(ErrorCode ?? ResultCode)
            ? null
            : ControlErrorClassifier.Classify(ErrorCode ?? ResultCode, Outcome);

    public static ControlSubmissionResult From(CommandExecutionResult r) => new(r.Success, r.Message, r.ReadBack, r.Outcome, r.CommandId,
        ReadBackText: r.ReadBackText, ErrorCode: r.ErrorCode, CorrelationId: r.CorrelationId, ResultCode: r.ErrorCode);
    public CommandExecutionResult ToCommand() => new(Success, Message, ReadBack, Outcome, CommandId, ReadBackText: ReadBackText,
        ErrorCode: ErrorCode, CorrelationId: CorrelationId);
}

public sealed record ControlRefusal(string Code, string Message);

// 独立反馈等待的最终分类。写入已成功但反馈无法确认时，调用方必须按 Unknown 处理，绝不自动重发。
public enum ControlFeedbackStatus { Success, Timeout, InvalidQuality, Stale, Cancelled, Unknown }

public sealed record ControlFeedbackResult(
    ControlFeedbackStatus Status,
    string Reason,
    TimeSpan Elapsed,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc)
{
    public bool Ok => Status == ControlFeedbackStatus.Success;
    public long ElapsedMs => (long)Math.Round(Elapsed.TotalMilliseconds, MidpointRounding.AwayFromZero);
    public bool Indeterminate => Status is ControlFeedbackStatus.InvalidQuality or ControlFeedbackStatus.Stale or ControlFeedbackStatus.Unknown;
}

// 控制前检查结果（供界面确认框展示，也是下发前的强制检查）。
public sealed record ControlCheck(int TagId, string TagName, double? Current, IReadOnlyList<string> Refusals, bool RequireConfirm, bool DualApproval,
    double? LimitMin, double? LimitMax, double? MaxStep, string? Feedback, DeviceControlMode Mode, IReadOnlyList<string> Lockouts,
    TagQuality? CurrentQuality = null, string? QualityReason = null)
{
    public IReadOnlyList<ControlRefusal> RefusalItems { get; init; } = [];
}


/// <summary>点动按下时记下的现场目标。释放必须写回这些字段，不能跟随后改过的组态走。</summary>
public sealed record MomentaryReleaseTarget(
    int DeviceId,
    int Address,
    int DbNumber,
    int BitOffset,
    string? NodeId,
    TagDataType DataType,
    double Scale,
    double Offset,
    double? MinValue,
    double? MaxValue)
{
    public static MomentaryReleaseTarget? FromLease(MomentaryLease row) =>
        row.TargetDeviceId is int deviceId and > 0
            ? new(deviceId, row.TargetAddress ?? 0, row.TargetDbNumber ?? 1, row.TargetBitOffset ?? 0,
                row.TargetNodeId, (TagDataType)(row.TargetDataType ?? (int)TagDataType.Float),
                row.TargetScale ?? 1, row.TargetOffset ?? 0, row.TargetMinValue, row.TargetMaxValue)
            : null;

    public static MomentaryReleaseTarget? FromTag(Tag? tag) =>
        tag is { DeviceId: int deviceId and > 0 }
            ? new(deviceId, tag.Address, tag.DbNumber, tag.BitOffset, tag.NodeId, tag.DataType,
                tag.Scale, tag.Offset, tag.MinValue, tag.MaxValue)
            : null;

    public void CopyTo(MomentaryLease row)
    {
        row.TargetDeviceId = DeviceId;
        row.TargetAddress = Address;
        row.TargetDbNumber = DbNumber;
        row.TargetBitOffset = BitOffset;
        row.TargetNodeId = NodeId;
        row.TargetDataType = (int)DataType;
        row.TargetScale = Scale;
        row.TargetOffset = Offset;
        row.TargetMinValue = MinValue;
        row.TargetMaxValue = MaxValue;
    }

    public Tag ApplyTo(Tag? current)
    {
        var tag = current?.Clone() ?? new Tag { Id = 0, Name = $"#{DeviceId}", Kind = TagKind.Physical };
        tag.Kind = TagKind.Physical;
        tag.DeviceId = DeviceId;
        tag.Address = Address;
        tag.DbNumber = DbNumber;
        tag.BitOffset = BitOffset;
        tag.NodeId = NodeId ?? "";
        tag.DataType = DataType;
        tag.Scale = Scale;
        tag.Offset = Offset;
        tag.Writable = true;
        // 失电优先：释放不受事后收紧的限幅挡住。
        tag.MinValue = null;
        tag.MaxValue = null;
        return tag;
    }
}

// 现场控制闭环：检查（就地/远程、挂牌、限幅、变化率、许可互锁）→ 确认 → 双人复核 → 下发及同点回读 → 独立反馈等待 → 审计。
// 操作员接口、运行画面、顺控、计算脚本和追溯自动应答的写入都走这里。
public sealed class ControlCommandService
{
    private readonly IConfigSnapshot _config;
    private readonly ICollectorControl _collector;
    private readonly IRealtimeCache _cache;
    private readonly IDbContextFactory<ConfigDbContext> _contextFactory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly ILogger<ControlCommandService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly int _feedbackPollMs;
    public const int DefaultFeedbackPollMs = 100;
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly bool _confirmByDefault;
    private readonly INodeRole _role;
    private readonly ILicenseEnforcement _license;
    private readonly ControlConfirmationStore _confirmations;
    private readonly ControlConditionValidator _conditionValidator;
    private readonly ControlAuditService _auditService;
    private readonly ControlExecutionGuard? _guard;
    private readonly ControlCommandStore? _commandStore;

    public ControlCommandService(IConfigSnapshot config, ICollectorControl collector, IRealtimeCache cache, IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ILogger<ControlCommandService> logger, IOptions<ScadaSettings>? options = null, INodeRole? role = null, ILicenseEnforcement? license = null, ControlConfirmationStore? confirmations = null, ControlConditionValidator? conditionValidator = null, TimeProvider? timeProvider = null, ControlAuditService? auditService = null, ControlExecutionGuard? guard = null, ControlCommandStore? commandStore = null)
    {
        _role = role ?? new StandaloneNodeRole();
        _license = license ?? AllowAllLicense.Instance;
        _confirmations = confirmations ?? new ControlConfirmationStore();
        _conditionValidator = conditionValidator ?? new ControlConditionValidator(config, cache);
        _confirmByDefault = options?.Value.ControlRequireConfirmByDefault ?? true;
        _feedbackPollMs = Math.Clamp(options?.Value.ControlFeedbackPollMs ?? DefaultFeedbackPollMs, 1, 60_000);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditService = auditService ?? CreateFallbackAuditService(runtimeFactory, options?.Value);
        _config = config; _collector = collector; _cache = cache; _contextFactory = contextFactory; _runtimeFactory = runtimeFactory; _logger = logger;
        _guard = guard ?? (contextFactory is not null && runtimeFactory is not null
            ? new ControlExecutionGuard(config, cache, contextFactory, runtimeFactory, _conditionValidator, _role,
                collector is null ? null : () => collector.GetStatuses(), _timeProvider)
            : null);
        _commandStore = commandStore ?? (runtimeFactory is not null ? new ControlCommandStore(runtimeFactory, _timeProvider) : null);
    }

    public ControlAuditService AuditService => _auditService;

    private static ControlAuditService CreateFallbackAuditService(IDbContextFactory<RuntimeDbContext> runtimeFactory, ScadaSettings? settings)
    {
        // 非 DI 构造（测试/嵌入式调用）也保留真实持久化补偿能力：运行库路径可知时与运行库同级，否则用独立临时目录。
        var directory = !string.IsNullOrWhiteSpace(settings?.RuntimeDbPath)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.RuntimeDbPath)) ?? Path.GetTempPath(), "control-audit-outbox")
            : Path.Combine(Path.GetTempPath(), "scada-control-audit-outbox", Guid.NewGuid().ToString("N"));
        return new ControlAuditService(runtimeFactory, new ControlAuditOutbox(directory), NullLogger<ControlAuditService>.Instance);
    }

    public bool IsActive => _role.IsActive;
    public string StandbyMessage => _role.StandbyMessage;

    public MomentaryReleaseTarget? ResolveReleaseTarget(int tagId) =>
        _config.TryGetTag(tagId, out var tag) ? MomentaryReleaseTarget.FromTag(tag) : null;


    // 计算脚本等自动化写入：不需要界面确认，但同样受就地/远程、挂牌、限幅、互锁约束；需双人复核的测点拒绝自动写入。
    public async Task<CommandExecutionResult> ExecuteAsync(int tagId, double value, int? userId, string userName, CancellationToken cancellationToken = default, Guid? requestId = null) =>
        (await SubmitAsync(new ControlSubmission(tagId, value, new(userId, userName), ControlOrigin.Script, "计算脚本", true, requestId), cancellationToken)).ToCommand();

    // 声光输出专用写入：仍走采集回读与审计，跳过双人复核/确认/限幅/互锁/变化率。
    // 仍拒绝：备机、计算测点、不可写、设备未启用、就地、禁止操作牌。检修中牌允许系统账号写入（声光是公共输出）。
    private async Task<ControlSubmissionResult> MeasureAsync(Func<Task<ControlSubmissionResult>> action)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await action();
        ScadaMetrics.RecordControl(result.Success, result.Outcome, result.Pending, result.Refusals is { Count: > 0 },
            result.ErrorCode, result.Message, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return result;
    }

    public Task<ControlSubmissionResult> SubmitAnnunciatorAsync(int tagId, double value, string source, CancellationToken ct = default) =>
        MeasureAsync(() => SubmitAnnunciatorCoreAsync(tagId, value, source, ct));

    private async Task<ControlSubmissionResult> SubmitAnnunciatorCoreAsync(int tagId, double value, string source, CancellationToken ct = default)
    {
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? Scada.Core.Security.CorrelationContext.NewId();
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        if (OutputBlocked() is { } blocked) return blocked with { ErrorCode = "control.outputs_disabled", CorrelationId = correlationId };
        if (!_config.TryGetTag(tagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        if (!_role.IsActive) return new(false, _role.StandbyMessage, Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.standby", CorrelationId: correlationId);
        if (tag.Kind != TagKind.Physical) return new(false, "计算测点只读，不能下发声光输出", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_physical", CorrelationId: correlationId);
        if (tag.DeviceId is not int deviceId || !_config.TryGetDevice(deviceId, out var device) || !device.Enabled)
            return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.device_unavailable", CorrelationId: correlationId);
        if (!tag.Writable) return new(false, "测点不可写", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_writable", CorrelationId: correlationId);
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) return new(false, error, Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.value_invalid", CorrelationId: correlationId);
        await using (var runtime = await _runtimeFactory.CreateDbContextAsync(ct))
        {
            var mode = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
            if (mode == DeviceControlMode.Local) return new(false, $"设备 {device.Name} 处于就地控制，中心不能下发声光", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.device_local", CorrelationId: correlationId);
            if (await runtime.ControlLockouts.AsNoTracking().AnyAsync(x => x.RemovedTs == null
                    && (x.Kind == ControlLockoutKind.NoOperate || x.Kind == ControlLockoutKind.EmergencyStop)
                    && (x.DeviceId == deviceId || x.TagId == tag.Id), ct))
                return new(false, "输出测点或设备已挂禁止操作牌或处于急停状态", Outcome: GatewayCommandOutcome.NotSent,
                    ErrorCode: ControlResultCodes.LockoutNoOperate, CorrelationId: correlationId);
        }
        var actor = new ControlActor(null, "annunciator");
        var commandId = Guid.NewGuid();
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Annunciator, source, Confirmed: true, PreApproved: true, RequestId: commandId);
        var oldValue = _cache.Get(tag.Id)?.Value;
        // 声光输出属于报警安全通道：仍尽力写补偿队列，但审计持久化失败不阻断公共输出。
        await RecordIntentAsync(tag, submission, "声光输出意图", "声光输出", oldValue, null, null, required: false);
        var result = await ExecuteWriteAsync(tag, submission, id =>
            _collector.WriteIdentifiedAsync(device.Id, tag, value, new(id, null, "annunciator"), ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await RecordResultAsync(tag, submission, "声光输出", text, oldValue, outcome: result.Outcome);
        return result;
    }

    // 点动/瞬时按钮按下：执行完整检查（就地/远程、挂牌、限幅、变化率、许可、确认），但拒绝双人复核，
    // 且不等待独立反馈——保持时间本身就是反馈；释放由 MomentaryControlService 负责。
    public Task<ControlSubmissionResult> SubmitMomentaryPressAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, bool confirmed, string action, CancellationToken ct = default) =>
        MeasureAsync(() => SubmitMomentaryPressCoreAsync(tagId, value, actor, source, requestId, confirmed, action, ct));

    private async Task<ControlSubmissionResult> SubmitMomentaryPressCoreAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, bool confirmed, string action, CancellationToken ct = default)
    {
        if (requestId is null || requestId == Guid.Empty) requestId = Guid.NewGuid();
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? requestId.Value.ToString();
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        if (OutputBlocked() is { } blocked) return blocked with { ErrorCode = "control.outputs_disabled", CorrelationId = correlationId };
        if (!_config.TryGetTag(tagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        var check = await CheckAsync(tagId, value, actor, ct);
        if (check is null)
        {
            return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        }
        var refusals = check.Refusals.ToList();
        var refusalCode = check.RefusalItems.FirstOrDefault()?.Code;
        if (check.DualApproval) { refusals.Add("点动和瞬时按钮不支持需要双人复核的测点"); refusalCode ??= "control.dual_approval"; }
        long? grantTs = null;
        if (check.RequireConfirm && refusals.Count == 0)
        {
            if (!confirmed) { refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发"); refusalCode ??= "control.confirm_required"; }
            else if (_confirmations.TryConsume(actor.UserId, tagId, value, null, out var issuedTs)) grantTs = issuedTs;
            else { refusals.Add("该测点要求操作确认，请先调用检查接口后再下发"); refusalCode ??= "control.confirm_invalid"; }
        }
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Screen, source, confirmed, requestId, ConfirmationGrantTs: grantTs, CorrelationId: correlationId);
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            LogRefusal(tag, submission, message);
            await RecordResultAsync(tag, submission, action + "被拒绝", "拒绝：" + message, null, outcome: GatewayCommandOutcome.NotSent);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals, CommandId: requestId,
                ErrorCode: refusalCode ?? "control.rejected", CorrelationId: correlationId);
        }
        var device = _config.TryGetDevice(tag.DeviceId!.Value, out var d) ? d : throw new InvalidOperationException();
        var oldValue = _cache.Get(tag.Id)?.Value;
        if (!await RecordIntentAsync(tag, submission, action + "意图", action, oldValue, null, null, required: true))
            return new(false, "控制审计意图无法持久化，已拒绝下发", Outcome: GatewayCommandOutcome.NotSent, CommandId: requestId,
                ErrorCode: "control.audit_unavailable", CorrelationId: correlationId);
        var now = _guard?.NowMs() ?? _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var prepared = new PreparedCommand(null, null, requestId.Value.ToString("D"), now,
            _guard?.DefaultExpireAt() ?? now + ControlExecutionGuard.DefaultCommandTtlMs, null, null);
        // 点动租约在按下命令之前已落库；该租约正是本次按下的目标，不能把它误判为“设备忙”。
        var final = await FinalGuardAsync(tag, submission, prepared, null, ct, skipBusyCheck: true);
        if (!final.Allowed)
        {
            var code = final.ResultCode ?? ControlResultCodes.ValidationUnavailable;
            var message = final.Message ?? "执行前校验未通过";
            LogRefusal(tag, submission, message);
            await RecordResultAsync(tag, submission, action + "被拒绝", "拒绝：" + message, oldValue,
                outcome: GatewayCommandOutcome.NotSent, resultCode: code);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, CommandId: requestId,
                ErrorCode: code, CorrelationId: correlationId, ResultCode: code);
        }
        if (!await RecordExecutionAsync(tag, submission, oldValue, null, null))
            return new(false, "控制审计无法持久化执行阶段，命令未下发", Outcome: GatewayCommandOutcome.NotSent,
                CommandId: requestId, ErrorCode: ControlResultCodes.AuditUnavailable,
                CorrelationId: correlationId, ResultCode: ControlResultCodes.AuditUnavailable);
        var collectorContext = new CollectorCommandContext(
            requestId, actor.UserId, actor.UserName, ExpireAt: prepared.ExpireAt,
            IdempotencyKey: prepared.IdempotencyKey,
            ExpectedDeviceState: final.DeviceStateDescriptor,
            InterlockSnapshot: final.InterlockSnapshot);
        var result = await ExecuteWriteAsync(tag, submission, id =>
            _collector.WriteIdentifiedAsync(device.Id, tag, value, collectorContext with { RequestId = id }, ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await RecordResultAsync(tag, submission, action, text, oldValue, outcome: result.Outcome);
        return result;
    }

    // 点动/瞬时释放：失电优先。跳过确认、双人复核、限幅、互锁、就地限制，以及许可证输出开关。
    // 已有租约不因事后停用或改为不可写而拒绝；若租约记下了原设备/地址，按原目标写入，不跟当前组态走。
    public Task<ControlSubmissionResult> SubmitMomentaryReleaseAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, CancellationToken ct = default, MomentaryReleaseTarget? target = null) =>
        MeasureAsync(() => SubmitMomentaryReleaseCoreAsync(tagId, value, actor, source, requestId, ct, target));

    private async Task<ControlSubmissionResult> SubmitMomentaryReleaseCoreAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, CancellationToken ct = default, MomentaryReleaseTarget? target = null)
    {
        if (requestId is null || requestId == Guid.Empty) requestId = Guid.NewGuid();
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? requestId.Value.ToString();
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        _config.TryGetTag(tagId, out var current);
        int deviceId;
        Tag tag;
        if (target is { DeviceId: > 0 } recorded)
        {
            tag = recorded.ApplyTo(current);
            tag.Id = tagId;
            if (string.IsNullOrWhiteSpace(tag.Name)) tag.Name = current?.Name ?? $"#{tagId}";
            deviceId = recorded.DeviceId;
        }
        else
        {
            if (current is null) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
            if (current.Kind != TagKind.Physical) return new(false, "计算测点只读，不能下发现场控制", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_physical", CorrelationId: correlationId);
            if (current.DeviceId is not int currentDeviceId)
                return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.device_unavailable", CorrelationId: correlationId);
            tag = current.Clone();
            tag.Writable = true;
            tag.MinValue = null;
            tag.MaxValue = null;
            deviceId = currentDeviceId;
        }
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) return new(false, error, Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.value_invalid", CorrelationId: correlationId);
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Screen, source, Confirmed: true, requestId, CorrelationId: correlationId);
        var oldValue = _cache.Get(tagId)?.Value;
        // 紧急释放路径（失电优先）：仍先尝试持久化意图/结果，但审计存储不可用不能挡住释放。
        await RecordIntentAsync(tag, submission, "点动释放意图", "点动释放", oldValue, null, null, required: false);
        var result = await ExecuteWriteAsync(tag, submission, id =>
            _collector.WriteIdentifiedAsync(deviceId, tag, value, new(id, actor.UserId, actor.UserName, Priority: true), ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await RecordResultAsync(tag, submission, "点动释放", text, oldValue, outcome: result.Outcome);
        return result;
    }

    public async Task<ControlCheck?> CheckAsync(int tagId, double value, ControlActor actor, CancellationToken ct, ControlOrigin origin = ControlOrigin.Operator)
    {
        if (!_config.TryGetTag(tagId, out var tag)) return null;
        await using var db = await _contextFactory.CreateDbContextAsync(ct);
        await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
        var point = await db.ControlPoints.AsNoTracking().SingleOrDefaultAsync(x => x.TagId == tagId, ct);
        var refusals = new List<string>();
        var refusalItems = new List<ControlRefusal>();
        void Refuse(string code, string message) { refusalItems.Add(new(code, message)); refusals.Add(message); }
        if (!_role.IsActive) Refuse("node.standby", _role.StandbyMessage);
        var mode = DeviceControlMode.Remote; var lockoutTexts = new List<string>();
        var cached = _cache.Get(tag.Id);
        Device? targetDevice = tag.DeviceId is int currentDeviceId && _config.TryGetDevice(currentDeviceId, out var foundDevice) ? foundDevice : null;
        var current = UsableCurrentValue(cached, targetDevice);
        var (currentQuality, qualityReason) = DescribeQuality(cached, targetDevice);
        if (tag.Kind != TagKind.Physical) Refuse("tag.readonly", "计算测点只读，不能下发现场控制");
        else if (tag.DeviceId is not int deviceId || targetDevice is null || !targetDevice.Enabled) Refuse("device.disabled", "设备不存在或未启用");
        else
        {
            var device = targetDevice;
            if (QualityRefusal(cached) is string qualityRefusal) Refuse("quality.unavailable", qualityRefusal);
            if (SimulationWriteRefusal(device, origin) is string simulationRefusal) Refuse("quality.simulated", simulationRefusal);
            if (!tag.Writable) Refuse("tag.notWritable", "测点不可写");
            mode = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
            if (mode == DeviceControlMode.Local) Refuse("device.local", $"设备 {device.Name} 处于就地控制，中心不能下发");
            var lockouts = await runtime.ControlLockouts.AsNoTracking().Where(x => x.RemovedTs == null && (x.DeviceId == deviceId || x.TagId == tag.Id)).ToListAsync(ct);
            foreach (var l in lockouts)
            {
                var label = $"{(l.Kind == ControlLockoutKind.NoOperate ? "禁止操作" : l.Kind == ControlLockoutKind.EmergencyStop ? "急停" : "检修中")}（{l.PlacedBy}：{l.Reason}）";
                lockoutTexts.Add(label);
                if (l.Kind == ControlLockoutKind.EmergencyStop) Refuse("lockout.emergencyStop", $"设备或测点处于急停状态{label}");
                else if (l.Kind == ControlLockoutKind.NoOperate) Refuse("lockout.noOperate", $"已挂牌{label}");
                else if (actor.UserId is null || l.PlacedByUserId != actor.UserId) Refuse("lockout.maintenance", $"已挂牌{label}，仅挂牌人可操作");
            }
        }
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) Refuse("value.invalid", error);
        if (point is not null)
        {
            if (point.RequireFreshReference)
            {
                var reference = _conditionValidator.Validate(tag, targetDevice, cached, targetDevice is { SimulationEnabled: true });
                if (!reference.Ok)
                    Refuse("reference.unavailable", "参考值不可用（无有效读数或已过期），禁止下发：" + reference.Reason);
            }
            if (point.LimitMin is double min && value < min || point.LimitMax is double max && value > max)
                Refuse("limit.range", $"超出操作限幅 [{Fmt(point.LimitMin)}, {Fmt(point.LimitMax)}]");
            if (point.MaxStep is double step)
            {
                var currentCheck = _conditionValidator.Validate(tag, targetDevice, cached, targetDevice is { SimulationEnabled: true });
                if (current is not double now || !currentCheck.Ok)
                    Refuse("limit.step", currentCheck.Ok ? "当前值无效，无法校验变化率" : $"当前值无效，无法校验变化率：{currentCheck.Reason}");
                else if (Math.Abs(value - now) > step + 1e-9) Refuse("limit.step", $"单次变化 {Fmt(Math.Abs(value - now))} 超过限制 {Fmt(step)}（当前 {Fmt(now)}）");
            }
            if (!string.IsNullOrWhiteSpace(point.PermitExpression) && Evaluate(point.PermitExpression, AllowsSimulatedConditions(tag.DeviceId)) is var (ok, why) && !ok)
                Refuse("permit.condition", string.IsNullOrWhiteSpace(point.PermitMessage) ? $"许可条件不满足：{why}" : $"{point.PermitMessage}（{why}）");
        }
        return new ControlCheck(tag.Id, tag.Name, current, refusals, point?.RequireConfirm ?? _confirmByDefault, point?.DualApproval ?? false,
            point?.LimitMin, point?.LimitMax, point?.MaxStep, point?.FeedbackExpression, mode, lockoutTexts, currentQuality, qualityReason)
        { RefusalItems = refusalItems };
    }

    public async Task<ControlCheck?> CheckAndGrantAsync(int tagId, double value, ControlActor actor, CancellationToken ct)
    {
        var check = await CheckAsync(tagId, value, actor, ct);
        if (check is not null && check.Refusals.Count == 0 && check.RequireConfirm) _confirmations.Grant(actor.UserId, tagId, value, null);
        return check;
    }

    public async Task<ControlCheck?> CheckTextAsync(int tagId, string text, ControlActor actor, CancellationToken ct, ControlOrigin origin = ControlOrigin.Operator)
    {
        if (!_config.TryGetTag(tagId, out var tag)) return null;
        await using var db = await _contextFactory.CreateDbContextAsync(ct);
        await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
        var point = await db.ControlPoints.AsNoTracking().SingleOrDefaultAsync(x => x.TagId == tagId, ct);
        var refusals = new List<string>();
        var refusalItems = new List<ControlRefusal>();
        void Refuse(string code, string message) { refusalItems.Add(new(code, message)); refusals.Add(message); }
        var lockoutTexts = new List<string>();
        if (!_role.IsActive) Refuse("node.standby", _role.StandbyMessage);
        var mode = DeviceControlMode.Remote;
        var cached = _cache.Get(tag.Id);
        Device? textDevice = tag.DeviceId is int textDeviceId && _config.TryGetDevice(textDeviceId, out var foundTextDevice) ? foundTextDevice : null;
        var (currentQuality, qualityReason) = DescribeQuality(cached, textDevice);
        if (tag.DataType != TagDataType.String) Refuse("tag.notString", "测点不是字符串类型");
        if (tag.Kind != TagKind.Physical) Refuse("tag.readonly", "计算测点只读，不能下发现场控制");
        else if (tag.DeviceId is not int deviceId || !_config.TryGetDevice(deviceId, out var device) || !device.Enabled) Refuse("device.disabled", "设备不存在或未启用");
        else
        {
            if (QualityRefusal(cached) is string qualityRefusal) Refuse("quality.unavailable", qualityRefusal);
            if (SimulationWriteRefusal(device, origin) is string simulationRefusal) Refuse("quality.simulated", simulationRefusal);
            if (!tag.Writable) Refuse("tag.notWritable", "测点不可写");
            mode = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
            if (mode == DeviceControlMode.Local) Refuse("device.local", $"设备 {device.Name} 处于就地控制，中心不能下发");
            var lockouts = await runtime.ControlLockouts.AsNoTracking().Where(x => x.RemovedTs == null && (x.DeviceId == deviceId || x.TagId == tag.Id)).ToListAsync(ct);
            foreach (var l in lockouts)
            {
                var label = $"{(l.Kind == ControlLockoutKind.NoOperate ? "禁止操作" : l.Kind == ControlLockoutKind.EmergencyStop ? "急停" : "检修中")}（{l.PlacedBy}：{l.Reason}）";
                lockoutTexts.Add(label);
                if (l.Kind == ControlLockoutKind.EmergencyStop) Refuse("lockout.emergencyStop", $"设备或测点处于急停状态{label}");
                else if (l.Kind == ControlLockoutKind.NoOperate) Refuse("lockout.noOperate", $"已挂牌{label}");
                else if (actor.UserId is null || l.PlacedByUserId != actor.UserId) Refuse("lockout.maintenance", $"已挂牌{label}，仅挂牌人可操作");
            }
        }
        if (string.IsNullOrEmpty(text)) Refuse("value.textEmpty", "文本不能为空");
        else
        {
            var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
            if (bytes > tag.TextLength) Refuse("value.textTooLong", $"文本为 {bytes} 字节，超过测点长度 {tag.TextLength} 字节");
        }
        if (point is not null && !string.IsNullOrWhiteSpace(point.PermitExpression) && Evaluate(point.PermitExpression, AllowsSimulatedConditions(tag.DeviceId)) is var (ok, why) && !ok)
            Refuse("permit.condition", string.IsNullOrWhiteSpace(point.PermitMessage) ? $"许可条件不满足：{why}" : $"{point.PermitMessage}（{why}）");
        return new ControlCheck(tag.Id, tag.Name, null, refusals, point?.RequireConfirm ?? _confirmByDefault, point?.DualApproval ?? false,
            null, null, null, point?.FeedbackExpression, mode, lockoutTexts, currentQuality, qualityReason)
        { RefusalItems = refusalItems };
    }

    // 目标设备不在仿真时，仿真 Good 不能当作正式当前值展示或参与变化率校验。
    internal static double? UsableCurrentValue(TagValue? cached, Device? device)
    {
        if (cached is not { Quality: TagQuality.Good }) return null;
        if (device is { SimulationEnabled: true }) return cached.Value;
        return IsSimulatedInput(cached, device) ? null : cached.Value;
    }

    internal static (TagQuality? Quality, string? Reason) DescribeQuality(TagValue? cached, Device? device = null)
    {
        if (cached is null) return (null, "尚无采样值");
        if (cached.Quality == TagQuality.Good)
        {
            if (device is not { SimulationEnabled: true } && IsSimulatedInput(cached, device))
                return (null, "当前值为仿真，不能作为正式当前值");
            return (TagQuality.Good, null);
        }
        var detail = string.IsNullOrWhiteSpace(cached.Error) ? null : cached.Error.Trim();
        var reason = cached.Quality switch
        {
            TagQuality.CommFailure => detail is null ? "通讯中断" : $"通讯中断（{detail}）",
            TagQuality.Uncertain => detail is null ? "质量不确定" : $"质量不确定（{detail}）",
            _ => detail is null ? "质量无效" : $"质量无效（{detail}）"
        };
        return (cached.Quality, reason);
    }

    public static bool IsLocalSimulationWrite(ControlOrigin origin) =>
        origin is ControlOrigin.Operator or ControlOrigin.Screen or ControlOrigin.Sequence
            or ControlOrigin.Recipe or ControlOrigin.Script or ControlOrigin.Annunciator or ControlOrigin.Traceability;

    public static string? SimulationWriteRefusal(Device? device, ControlOrigin origin, bool sourceSimulated = false)
    {
        if (sourceSimulated && device is not { SimulationEnabled: true })
            return device is null
                ? "计算输出源自仿真，不能写入非仿真设备"
                : $"计算输出源自仿真，不能写入非仿真设备 {device.Name}";
        if (device is not { SimulationEnabled: true }) return null;
        if (IsLocalSimulationWrite(origin)) return null;
        return $"设备 {device.Name} 处于仿真，外部或自动化写入不会下到现场，已拒绝";
    }

    internal static string? QualityRefusal(TagValue? cached)
    {
        if (cached is null || cached.Quality == TagQuality.Good) return null;
        var (_, reason) = DescribeQuality(cached);
        return $"测点{reason}，不能下发";
    }

    public async Task<ControlCheck?> CheckTextAndGrantAsync(int tagId, string text, ControlActor actor, CancellationToken ct)
    {
        var check = await CheckTextAsync(tagId, text, actor, ct);
        if (check is not null && check.Refusals.Count == 0 && check.RequireConfirm) _confirmations.Grant(actor.UserId, tagId, 0, text);
        return check;
    }

    private ControlSubmissionResult? OutputBlocked() =>
        _license.OutputsAllowed ? null : new(false, _license.BlockMessage, Outcome: GatewayCommandOutcome.NotSent);

    private sealed record PreparedCommand(
        ControlCommand? Row,
        ControlSubmissionResult? Failure,
        string IdempotencyKey,
        long RequestedAt,
        long ExpireAt,
        string? ExpectedDeviceState,
        string? InterlockSnapshot);

    private async Task<PreparedCommand> ReserveCommandAsync(ControlSubmission s, Tag tag, string payloadType, CancellationToken ct)
    {
        var now = _guard?.NowMs() ?? _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var rawKey = string.IsNullOrWhiteSpace(s.IdempotencyKey) ? s.RequestId!.Value.ToString("D") : s.IdempotencyKey.Trim();
        var expireAt = s.ExpireAt is > 0
            ? s.ExpireAt.Value
            : s.ExpiresInMs is int expiresInMs
                ? ControlExecutionGuard.ClampExpiry(now, null, expiresInMs)
                : now + ControlExecutionGuard.DefaultCommandTtlMs;
        if (rawKey.Length > 128)
            return new PreparedCommand(null, new(false, "幂等键过长（最多 128 个字符）", Outcome: GatewayCommandOutcome.NotSent,
                CommandId: s.RequestId, ErrorCode: "control.invalid_idempotency_key", ResultCode: "control.invalid_idempotency_key",
                CorrelationId: s.CorrelationId), rawKey, now, expireAt, s.ExpectedDeviceState, s.InterlockSnapshot);

        var deviceId = tag.DeviceId.GetValueOrDefault();
        if (_guard is null || _commandStore is null || deviceId <= 0)
            return new PreparedCommand(null, null, rawKey, now, expireAt, s.ExpectedDeviceState, s.InterlockSnapshot);

        string? expected = string.IsNullOrWhiteSpace(s.ExpectedDeviceState) ? null : s.ExpectedDeviceState.Trim();
        string? snapshot = s.InterlockSnapshot;
        try
        {
            var captured = await _guard.CaptureContextAsync(deviceId, tag.Id, ct);
            expected ??= captured.DeviceState;
            snapshot ??= captured.InterlockSnapshot;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "捕获控制命令现场快照失败：CommandId={CommandId}, Tag={TagId}", s.RequestId, tag.Id);
            return new PreparedCommand(null, new(false, "无法读取当前设备状态，命令未接收：" + ex.Message,
                Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: ControlResultCodes.ValidationUnavailable, ResultCode: ControlResultCodes.ValidationUnavailable,
                CorrelationId: s.CorrelationId), rawKey, now, expireAt, expected, snapshot);
        }

        var draft = new ControlCommandDraft(
            s.RequestId!.Value, rawKey, ControlExecutionGuard.ScopeFor(s.Actor.UserId, s.Actor.UserName),
            s.Actor.UserId, s.Actor.UserName, deviceId, tag.Id, payloadType, s.Value,
            payloadType == CommandPayloadTypes.Text ? s.Text : null, now, expireAt, expected, snapshot, s.CorrelationId);
        var reservation = await _commandStore.BeginAsync(draft, ct);
        if (reservation.Replay || !reservation.Proceed)
            return new PreparedCommand(reservation.Command,
                ReservationFailure(reservation, s.RequestId, s.CorrelationId ?? reservation.CorrelationId, replay: reservation.Replay),
                rawKey, now, expireAt, expected, snapshot);
        var row = reservation.Command;
        var effectiveExpected = !string.IsNullOrWhiteSpace(row?.ExpectedDeviceState) ? row!.ExpectedDeviceState : expected;
        var effectiveSnapshot = !string.IsNullOrWhiteSpace(row?.InterlockSnapshot) ? row!.InterlockSnapshot : snapshot;
        return new PreparedCommand(row, null, rawKey, now, expireAt, effectiveExpected, effectiveSnapshot);
    }

    private static ControlSubmissionResult ReservationFailure(
        ControlCommandReservation reservation, Guid? fallbackCommandId, string? correlationId, bool replay)
    {
        var row = reservation.Command;
        var stored = reservation.Result;
        if (replay)
        {
            var outcome = stored?.Outcome
                ?? (row?.Status == ControlCommandStatus.Completed ? GatewayCommandOutcome.Confirmed
                    : row?.Status == ControlCommandStatus.Unknown ? GatewayCommandOutcome.Unknown
                    : GatewayCommandOutcome.NotSent);
            var code = reservation.ResultCode ?? row?.ResultCode
                ?? (outcome == GatewayCommandOutcome.Confirmed ? null : DefaultOutcomeCode(outcome));
            var message = stored?.Message ?? reservation.Message ?? row?.ResultMessage ?? "同幂等键命令已受理，回放首次结果";
            Guid? commandId = row?.Id;
            if (commandId is null && reservation.CommandId != Guid.Empty) commandId = reservation.CommandId;
            if (commandId is null) commandId = fallbackCommandId;
            return new(outcome == GatewayCommandOutcome.Confirmed, message, stored?.ReadBack, outcome,
                commandId,
                ReadBackText: stored?.ReadBackText, ErrorCode: code,
                CorrelationId: reservation.CorrelationId ?? row?.CorrelationId ?? correlationId,
                ResultCode: code, ExecutedAt: row?.ExecutedAt, CommandStatus: row?.Status, IdempotentReplay: true);
        }
        var failOutcome = reservation.ResultCode is ControlResultCodes.CommandInProgress or ControlResultCodes.CommandResultUnknown
            ? GatewayCommandOutcome.Unknown
            : GatewayCommandOutcome.NotSent;
        var failCode = reservation.ResultCode ?? ControlResultCodes.CommandInProgress;
        return new(false, reservation.Message ?? "命令未再次下发", Outcome: failOutcome,
            CommandId: row?.Id ?? fallbackCommandId, ErrorCode: failCode,
            CorrelationId: correlationId ?? reservation.CorrelationId, ResultCode: failCode,
            ExecutedAt: row?.ExecutedAt, CommandStatus: row?.Status);
    }

    private static string DefaultOutcomeCode(GatewayCommandOutcome outcome) => outcome switch
    {
        GatewayCommandOutcome.Unknown => ControlResultCodes.CommandResultUnknown,
        GatewayCommandOutcome.NotSent => "control.command.not_sent",
        _ => "control.command.failed"
    };

    private async Task<ControlGuardDecision> FinalGuardAsync(
        Tag tag, ControlSubmission s, PreparedCommand prepared, string? text, CancellationToken ct, bool skipBusyCheck = false)
    {
        if (_guard is null) return ControlGuardDecision.Allow(prepared.ExpectedDeviceState, prepared.InterlockSnapshot);
        var request = new ControlExecutionRequest(
            s.RequestId!.Value, prepared.IdempotencyKey, s.Actor.UserId, s.Actor.UserName,
            tag.DeviceId ?? prepared.Row?.DeviceId ?? 0, tag.Id, s.Value, text,
            prepared.RequestedAt, prepared.ExpireAt, prepared.ExpectedDeviceState,
            prepared.InterlockSnapshot, s.Service, SkipBusyCheck: skipBusyCheck);
        try { return await _guard.ValidateForExecutionAsync(request, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return ControlGuardDecision.Deny(ControlResultCodes.ValidationUnavailable,
                "执行前校验服务不可用，命令未下发：" + ex.Message);
        }
    }

    private async Task<bool> RecordExecutionAsync(Tag tag, ControlSubmission s, double? oldValue, string? oldText, string? newText)
    {
        var log = Log(tag, s, "控制执行", "最终执行校验通过，开始下发", oldValue, oldText, newText,
            phase: ControlAuditPhases.Execution, resultAction: "控制写入");
        return await _auditService.RecordIntentAsync(log, required: true, CancellationToken.None);
    }

    private async Task<ControlSubmissionResult?> TryBeginExecutionAsync(PreparedCommand prepared, int deviceId, CancellationToken ct)
    {
        if (prepared.Row is null || _commandStore is null) return null;
        var now = _guard?.NowMs() ?? _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var reservation = await _commandStore.TryBeginExecutionAsync(prepared.Row.Id, deviceId, now, ct);
        if (!reservation.Proceed)
            return ReservationFailure(reservation, prepared.Row.Id, prepared.Row.CorrelationId, reservation.Replay);
        prepared.Row.Status = ControlCommandStatus.Executing;
        prepared.Row.ExecutedAt = now;
        return null;
    }

    private async Task RejectStoreAsync(PreparedCommand prepared, string code, string message, bool expired = false)
    {
        if (prepared.Row is null || _commandStore is null) return;
        try { await _commandStore.RejectAsync(prepared.Row.Id, code, message, expired, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "写入控制命令拒绝结果失败：CommandId={CommandId}, ResultCode={ResultCode}", prepared.Row.Id, code);
        }
    }

    private async Task AbandonStoreAsync(PreparedCommand prepared)
    {
        if (prepared.Row is null || _commandStore is null) return;
        try { await _commandStore.AbandonPendingAsync(prepared.Row.Id, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "释放未执行控制命令占位失败：CommandId={CommandId}", prepared.Row.Id);
        }
    }

    private async Task AbortStoreBeforeWriteAsync(PreparedCommand prepared, string resultCode, string message)
    {
        if (prepared.Row is null || _commandStore is null) return;
        try { await _commandStore.AbortBeforeWriteAsync(prepared.Row.Id, resultCode, message, CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "撤销未写入控制命令执行占位失败：CommandId={CommandId}", prepared.Row.Id);
        }
    }

    private async Task FinalizeStoreAsync(PreparedCommand prepared, ControlSubmissionResult result, long? executedAt)
    {
        if (prepared.Row is null || _commandStore is null) return;
        try
        {
            await _commandStore.FinishAsync(prepared.Row.Id, result.ToCommand(), executedAt ?? prepared.Row.ExecutedAt, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "写入控制命令最终状态失败：CommandId={CommandId}", prepared.Row.Id);
        }
    }

    // 字符串测点写入：与数值路径共用就地/远程、挂牌、许可与确认凭据；仍不做数值限幅与变化率。
    public Task<ControlSubmissionResult> SubmitTextAsync(ControlSubmission s, CancellationToken ct) =>
        MeasureAsync(() => SubmitTextCoreAsync(s, ct));

    private async Task<ControlSubmissionResult> SubmitTextCoreAsync(ControlSubmission s, CancellationToken ct)
    {
        if (s.RequestId is null || s.RequestId == Guid.Empty) s = s with { RequestId = Guid.NewGuid() };
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? s.CorrelationId ?? s.RequestId.Value.ToString();
        s = s with { CorrelationId = correlationId };
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        if (OutputBlocked() is { } blocked) return blocked with { ErrorCode = "control.outputs_disabled", CorrelationId = correlationId };
        if (!_config.TryGetTag(s.TagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        var prepared = await ReserveCommandAsync(s, tag, CommandPayloadTypes.Text, ct);
        if (prepared.Failure is not null) return prepared.Failure with { CorrelationId = prepared.Failure.CorrelationId ?? correlationId };
        s = s with
        {
            IdempotencyKey = prepared.IdempotencyKey, ExpireAt = prepared.ExpireAt,
            ExpectedDeviceState = prepared.ExpectedDeviceState, InterlockSnapshot = prepared.InterlockSnapshot
        };
        var check = await CheckTextAsync(s.TagId, s.Text ?? "", s.Actor, ct, s.Origin);
        if (check is null) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent, ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        var interactive = s.Origin is ControlOrigin.Operator or ControlOrigin.Screen;
        var refusals = check.Refusals.ToList();
        var refusalCode = check.RefusalItems.FirstOrDefault()?.Code;
        long? grantTs = null;
        if (refusals.Count == 0 && check.RequireConfirm && interactive && !s.PreApproved)
        {
            if (!s.Confirmed) { refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发"); refusalCode ??= "control.confirm_required"; }
            else if (_confirmations.TryConsume(s.Actor.UserId, tag.Id, 0, s.Text, out var issuedTs)) grantTs = issuedTs;
            else { refusals.Add("该测点要求操作确认，请先调用检查接口后再下发"); refusalCode ??= "control.confirm_invalid"; }
        }
        s = s with { ConfirmationGrantTs = grantTs };
        if (refusals.Count == 0 && check.DualApproval && !s.PreApproved && !interactive)
        {
            refusals.Add("该测点要求双人复核，不能由自动化或未复核的顺控直接写入");
            refusalCode ??= "control.dual_approval";
        }
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            await AbandonStoreAsync(prepared);
            LogRefusal(tag, s, message);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + message, null, oldText: null, newText: s.Text, outcome: GatewayCommandOutcome.NotSent);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals, CommandId: s.RequestId,
                ErrorCode: refusalCode ?? "control.rejected", CorrelationId: correlationId);
        }
        if (check.DualApproval && !s.PreApproved)
        {
            if (s.Actor.UserId is not int requester)
            {
                await AbandonStoreAsync(prepared);
                return new(false, "双人复核需要登录用户发起", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                    ErrorCode: "control.dual_approval_user_required", CorrelationId: correlationId);
            }
            await using var db = await _contextFactory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            var timeout = (await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tag.Id, ct)).ApprovalTimeoutSec;
            var request = new ControlRequest
            {
                Id = s.RequestId!.Value, Kind = "command", TagId = tag.Id, Text = s.Text, Source = s.Source, RequestedByUserId = requester, RequestedBy = s.Actor.UserName,
                RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + Math.Clamp(timeout, 30, 3600) * 1000L, Status = ControlRequestStatus.Pending
            };
            if (await runtime.ControlRequests.AnyAsync(x => x.Id == request.Id, ct))
                return new(false, "该命令编号已提交复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id, CommandId: request.Id,
                    ErrorCode: "control.approval_duplicate", CorrelationId: correlationId);
            request.CorrelationId = correlationId;
            runtime.ControlRequests.Add(request);
            runtime.OperationLogs.Add(Log(tag, s, "发起控制（待双人复核）", $"待复核，编号 {request.Id}", null, null, s.Text, phase: ControlAuditPhases.ApprovalRequest));
            await runtime.SaveChangesAsync(ct);
            return new(false, "已提交，等待另一位有权限的用户复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id, CommandId: request.Id,
                ErrorCode: "control.approval_pending", CorrelationId: correlationId);
        }
        var deviceId = tag.DeviceId!.Value;
        if (!_config.TryGetDevice(deviceId, out var device))
        {
            await AbandonStoreAsync(prepared);
            return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: "control.device_unavailable", CorrelationId: correlationId);
        }

        var oldText = _cache.Get(tag.Id)?.Text;
        if (!await RecordIntentAsync(tag, s, "控制意图", "控制写入", null, oldText, s.Text, required: true))
        {
            await AbandonStoreAsync(prepared);
            return new(false, "控制审计意图无法持久化，已拒绝下发", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: "control.audit_unavailable", CorrelationId: correlationId);
        }
        var final = await FinalGuardAsync(tag, s, prepared, s.Text, ct);
        if (!final.Allowed)
        {
            var code = final.ResultCode ?? ControlResultCodes.ValidationUnavailable;
            var message = final.Message ?? "执行前校验未通过";
            LogRefusal(tag, s, message);
            await RejectStoreAsync(prepared, code, message, code == ControlResultCodes.CommandExpired);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + message, null, oldText, s.Text,
                outcome: GatewayCommandOutcome.NotSent, resultCode: code);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: code, CorrelationId: correlationId, ResultCode: code, CommandStatus: ControlCommandStatus.Rejected);
        }
        var beginFailure = await TryBeginExecutionAsync(prepared, device.Id, ct);
        if (beginFailure is not null)
        {
            if (beginFailure.IdempotentReplay) return beginFailure with { CorrelationId = beginFailure.CorrelationId ?? correlationId };
            var code = beginFailure.ErrorCode ?? ControlResultCodes.DeviceBusy;
            LogRefusal(tag, s, beginFailure.Message);
            await RejectStoreAsync(prepared, code, beginFailure.Message);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + beginFailure.Message, null, oldText, s.Text,
                outcome: beginFailure.Outcome, resultCode: code);
            return beginFailure with { CorrelationId = beginFailure.CorrelationId ?? correlationId };
        }
        var executedAt = prepared.Row?.ExecutedAt;
        if (!await RecordExecutionAsync(tag, s, null, oldText, s.Text))
        {
            await AbortStoreBeforeWriteAsync(prepared, ControlResultCodes.AuditUnavailable, "控制审计无法持久化执行阶段，命令未下发");
            return new(false, "控制审计无法持久化执行阶段，命令未下发", Outcome: GatewayCommandOutcome.NotSent,
                CommandId: s.RequestId, ErrorCode: ControlResultCodes.AuditUnavailable,
                CorrelationId: correlationId, ResultCode: ControlResultCodes.AuditUnavailable);
        }
        var collectorContext = new CollectorCommandContext(
            s.RequestId, s.Actor.UserId, s.Actor.UserName, Service: s.Service,
            ExpireAt: prepared.ExpireAt, IdempotencyKey: prepared.IdempotencyKey,
            ExpectedDeviceState: final.DeviceStateDescriptor ?? prepared.ExpectedDeviceState,
            InterlockSnapshot: final.InterlockSnapshot ?? prepared.InterlockSnapshot);
        var result = await ExecuteWriteAsync(tag, s, id =>
            _collector.WriteTextIdentifiedAsync(device.Id, tag, s.Text!, collectorContext with { RequestId = id }, ct));
        ControlFeedbackResult? feedback = null;
        if (result.Success && !string.IsNullOrWhiteSpace(check.Feedback))
        {
            try
            {
                var timeoutMs = await FeedbackTimeoutAsync(tag.Id, ct);
                feedback = await WaitAsync(check.Feedback!, TimeSpan.FromMilliseconds(timeoutMs), ct, device.SimulationEnabled);
                result = ApplyFeedback(result, feedback);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                feedback ??= CancelledFeedback();
                result = ApplyFeedback(result, feedback);
            }
        }
        var display = (result.ReadBackText ?? "").Length > 64 ? (result.ReadBackText ?? "")[..64] + "…" : result.ReadBackText;
        var resultText = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 \"{display}\"" : $"失败：{result.Message}";
        await FinalizeStoreAsync(prepared, result, executedAt);
        await RecordResultAsync(tag, s, "控制写入", resultText, null, oldText, s.Text, result.Outcome, feedback, result.ErrorCode);
        return result with
        {
            ResultCode = result.ErrorCode,
            ExecutedAt = prepared.Row?.ExecutedAt ?? executedAt,
            CommandStatus = result.Outcome == GatewayCommandOutcome.Confirmed ? ControlCommandStatus.Completed
                : result.Outcome == GatewayCommandOutcome.Unknown ? ControlCommandStatus.Unknown : ControlCommandStatus.Failed
        };
    }

    public Task<ControlSubmissionResult> SubmitAsync(ControlSubmission s, CancellationToken ct) =>
        MeasureAsync(() => SubmitCoreAsync(s, ct));

    private async Task<ControlSubmissionResult> SubmitCoreAsync(ControlSubmission s, CancellationToken ct)
    {
        if (s.RequestId is null || s.RequestId == Guid.Empty) s = s with { RequestId = Guid.NewGuid() };
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? s.CorrelationId ?? s.RequestId.Value.ToString();
        s = s with { CorrelationId = correlationId };
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        if (s.Text is not null) return await SubmitTextCoreAsync(s, ct);
        if (OutputBlocked() is { } blocked) return blocked with { ErrorCode = "control.outputs_disabled", CorrelationId = correlationId };
        if (!_config.TryGetTag(s.TagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent,
            ErrorCode: "control.tag_not_found", CorrelationId: correlationId);
        if (tag.DataType == TagDataType.String) return new(false, "字符串测点请使用文本写入", Outcome: GatewayCommandOutcome.NotSent,
            ErrorCode: "control.use_text_write", CorrelationId: correlationId);
        var prepared = await ReserveCommandAsync(s, tag, CommandPayloadTypes.Number, ct);
        if (prepared.Failure is not null) return prepared.Failure with { CorrelationId = prepared.Failure.CorrelationId ?? correlationId };
        s = s with
        {
            IdempotencyKey = prepared.IdempotencyKey, ExpireAt = prepared.ExpireAt,
            ExpectedDeviceState = prepared.ExpectedDeviceState, InterlockSnapshot = prepared.InterlockSnapshot
        };
        var check = (await CheckAsync(s.TagId, s.Value, s.Actor, ct, s.Origin))!;
        var refusals = check.Refusals.ToList();
        var refusalCode = check.RefusalItems.FirstOrDefault()?.Code;
        var interactive = s.Origin is ControlOrigin.Operator or ControlOrigin.Screen;
        long? grantTs = null;
        if (refusals.Count == 0 && check.RequireConfirm && interactive && !s.PreApproved)
        {
            if (!s.Confirmed) { refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发"); refusalCode ??= "control.confirm_required"; }
            else if (_confirmations.TryConsume(s.Actor.UserId, s.TagId, s.Value, null, out var issuedTs)) grantTs = issuedTs;
            else { refusals.Add("该测点要求操作确认，请先调用检查接口后再下发"); refusalCode ??= "control.confirm_invalid"; }
        }
        s = s with { ConfirmationGrantTs = grantTs };
        if (refusals.Count == 0 && check.DualApproval && !s.PreApproved && !interactive)
        {
            refusals.Add("该测点要求双人复核，不能由自动化或未复核的顺控直接写入");
            refusalCode ??= "control.dual_approval";
        }
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            await AbandonStoreAsync(prepared);
            LogRefusal(tag, s, message);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + message, null, outcome: GatewayCommandOutcome.NotSent);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals, CommandId: s.RequestId,
                ErrorCode: refusalCode ?? "control.rejected", CorrelationId: correlationId);
        }
        if (check.DualApproval && !s.PreApproved)
        {
            if (s.Actor.UserId is not int requester)
            {
                await AbandonStoreAsync(prepared);
                return new(false, "双人复核需要登录用户发起", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                    ErrorCode: "control.dual_approval_user_required", CorrelationId: correlationId);
            }
            await using var db = await _contextFactory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            var timeout = (await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tag.Id, ct)).ApprovalTimeoutSec;
            var request = new ControlRequest
            {
                Id = s.RequestId!.Value, Kind = "command", TagId = tag.Id, Value = s.Value, Source = s.Source, RequestedByUserId = requester, RequestedBy = s.Actor.UserName,
                RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + Math.Clamp(timeout, 30, 3600) * 1000L, Status = ControlRequestStatus.Pending
            };
            if (await runtime.ControlRequests.AnyAsync(x => x.Id == request.Id, ct))
                return new(false, "该命令编号已提交复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id, CommandId: request.Id,
                    ErrorCode: "control.approval_duplicate", CorrelationId: correlationId);
            request.CorrelationId = correlationId;
            runtime.ControlRequests.Add(request);
            runtime.OperationLogs.Add(Log(tag, s, "发起控制（待双人复核）", $"待复核，编号 {request.Id}", null, phase: ControlAuditPhases.ApprovalRequest));
            await runtime.SaveChangesAsync(ct);
            return new(false, "已提交，等待另一位有权限的用户复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id, CommandId: request.Id,
                ErrorCode: "control.approval_pending", CorrelationId: correlationId);
        }

        if (tag.DeviceId is not int deviceId || !_config.TryGetDevice(deviceId, out var device))
        {
            await AbandonStoreAsync(prepared);
            return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: "control.device_unavailable", CorrelationId: correlationId);
        }
        var oldValue = _cache.Get(tag.Id)?.Value;
        if (!await RecordIntentAsync(tag, s, "控制意图", "控制写入", oldValue, null, null, required: true))
        {
            await AbandonStoreAsync(prepared);
            return new(false, "控制审计意图无法持久化，已拒绝下发", Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: "control.audit_unavailable", CorrelationId: correlationId);
        }
        var final = await FinalGuardAsync(tag, s, prepared, null, ct);
        if (!final.Allowed)
        {
            var code = final.ResultCode ?? ControlResultCodes.ValidationUnavailable;
            var message = final.Message ?? "执行前校验未通过";
            LogRefusal(tag, s, message);
            await RejectStoreAsync(prepared, code, message, code == ControlResultCodes.CommandExpired);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + message, oldValue,
                outcome: GatewayCommandOutcome.NotSent, resultCode: code);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, CommandId: s.RequestId,
                ErrorCode: code, CorrelationId: correlationId, ResultCode: code, CommandStatus: ControlCommandStatus.Rejected);
        }
        var beginFailure = await TryBeginExecutionAsync(prepared, device.Id, ct);
        if (beginFailure is not null)
        {
            if (beginFailure.IdempotentReplay) return beginFailure with { CorrelationId = beginFailure.CorrelationId ?? correlationId };
            var code = beginFailure.ErrorCode ?? ControlResultCodes.DeviceBusy;
            LogRefusal(tag, s, beginFailure.Message);
            await RejectStoreAsync(prepared, code, beginFailure.Message);
            await RecordResultAsync(tag, s, "控制被拒绝", "拒绝：" + beginFailure.Message, oldValue,
                outcome: beginFailure.Outcome, resultCode: code);
            return beginFailure with { CorrelationId = beginFailure.CorrelationId ?? correlationId };
        }
        var executedAt = prepared.Row?.ExecutedAt;
        if (!await RecordExecutionAsync(tag, s, oldValue, null, null))
        {
            await AbortStoreBeforeWriteAsync(prepared, ControlResultCodes.AuditUnavailable, "控制审计无法持久化执行阶段，命令未下发");
            return new(false, "控制审计无法持久化执行阶段，命令未下发", Outcome: GatewayCommandOutcome.NotSent,
                CommandId: s.RequestId, ErrorCode: ControlResultCodes.AuditUnavailable,
                CorrelationId: correlationId, ResultCode: ControlResultCodes.AuditUnavailable);
        }
        var collectorContext = new CollectorCommandContext(
            s.RequestId, s.Actor.UserId, s.Actor.UserName, Service: s.Service,
            ExpireAt: prepared.ExpireAt, IdempotencyKey: prepared.IdempotencyKey,
            ExpectedDeviceState: final.DeviceStateDescriptor ?? prepared.ExpectedDeviceState,
            InterlockSnapshot: final.InterlockSnapshot ?? prepared.InterlockSnapshot);
        var result = await ExecuteWriteAsync(tag, s, id =>
            _collector.WriteIdentifiedAsync(device.Id, tag, s.Value, collectorContext with { RequestId = id }, ct));
        ControlFeedbackResult? feedback = null;
        if (result.Success && !string.IsNullOrWhiteSpace(check.Feedback))
        {
            try
            {
                var timeoutMs = await FeedbackTimeoutAsync(tag.Id, ct);
                feedback = await WaitAsync(check.Feedback!, TimeSpan.FromMilliseconds(timeoutMs), ct, device.SimulationEnabled);
                result = ApplyFeedback(result, feedback);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 命令已下发且回读成功；请求取消后立即停止反馈等待，结果标记未知并提示不要自动重发。
                feedback ??= CancelledFeedback();
                result = ApplyFeedback(result, feedback);
            }
        }
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}{(check.Feedback is null ? "" : "，反馈到位")}" : $"失败：{result.Message}";
        await FinalizeStoreAsync(prepared, result, executedAt);
        await RecordResultAsync(tag, s, "控制写入", text, oldValue,
            outcome: result.Outcome, feedback: feedback, resultCode: result.ErrorCode);
        return result with
        {
            ResultCode = result.ErrorCode,
            ExecutedAt = prepared.Row?.ExecutedAt ?? executedAt,
            CommandStatus = result.Outcome == GatewayCommandOutcome.Confirmed ? ControlCommandStatus.Completed
                : result.Outcome == GatewayCommandOutcome.Unknown ? ControlCommandStatus.Unknown : ControlCommandStatus.Failed
        };
    }

    private async Task<int> FeedbackTimeoutAsync(int tagId, CancellationToken ct)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct);
        return Math.Clamp((await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tagId, ct)).FeedbackTimeoutMs, 100, 600_000);
    }

    // 等待条件为真。使用 TimeProvider 的单调时间戳计算已等待时长，系统时间校准或手工改时不会提前/延长超时；
    // 起止 UTC 时间只写入结果和日志。表达式为假时继续等；引用测点质量异常或数据过期立即分类返回。
    public async Task<ControlFeedbackResult> WaitAsync(string expression, TimeSpan timeout, CancellationToken ct, bool allowSimulated = false)
    {
        if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
        var startedUtc = _timeProvider.GetUtcNow();
        var startedTimestamp = _timeProvider.GetTimestamp();
        ControlFeedbackResult Complete(ControlFeedbackStatus status, string reason)
        {
            var elapsed = _timeProvider.GetElapsedTime(startedTimestamp);
            var completedUtc = _timeProvider.GetUtcNow();
            var result = new ControlFeedbackResult(status, reason, elapsed, startedUtc, completedUtc);
            if (status != ControlFeedbackStatus.Success)
            {
                var level = status == ControlFeedbackStatus.Cancelled ? LogLevel.Information : LogLevel.Warning;
                _logger.Log(level, "控制反馈等待结束：状态={FeedbackStatus}，已等待={ElapsedMs}ms，开始UTC={StartedUtc:O}，结束UTC={CompletedUtc:O}，原因={Reason}",
                    status, result.ElapsedMs, startedUtc, completedUtc, reason);
            }
            return result;
        }

        TagExpression compiled;
        try { compiled = TagExpression.Compile(expression); }
        catch (TagExpressionException ex) { return Complete(ControlFeedbackStatus.Unknown, ex.Message); }

        // 每个引用测点首次观察时记录“数据年龄”，之后只随单调时间增长；
        // 避免等待期间系统时间前后跳变导致本来新鲜的反馈被误判过期。
        var freshness = new Dictionary<int, (long Ts, long AgeMs, TimeSpan Elapsed)>();
        while (true)
        {
            if (ct.IsCancellationRequested)
                return Complete(ControlFeedbackStatus.Cancelled, "等待反馈已取消");

            var elapsed = _timeProvider.GetElapsedTime(startedTimestamp);
            var wallNowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            ControlFeedbackStatus? failure = null;
            string? failureReason = null;
            var matched = false;
            try
            {
                var value = compiled.Evaluate(id =>
                {
                    var (input, status, reason) = ReadFeedbackInput(id, allowSimulated, wallNowMs, elapsed, freshness);
                    if (status is not null && failure is null)
                    {
                        failure = status;
                        failureReason = reason;
                    }
                    return input;
                });
                matched = value != 0;
            }
            catch (TagExpressionException ex)
            {
                if (failure is null)
                {
                    failure = ControlFeedbackStatus.Unknown;
                    failureReason = ex.Message;
                }
            }
            if (failure is not null)
                return Complete(failure.Value, failureReason ?? "反馈条件无法判定");

            if (matched)
                return Complete(ControlFeedbackStatus.Success, "");

            elapsed = _timeProvider.GetElapsedTime(startedTimestamp);
            if (elapsed >= timeout)
                return Complete(ControlFeedbackStatus.Timeout, $"{expression} 不成立，等待 {timeout.TotalMilliseconds:0} 毫秒超时");

            // 最后一次轮询等待不能超过剩余超时时间，避免超时后再多睡一个轮询周期。
            var remaining = timeout - elapsed;
            var delay = remaining < TimeSpan.FromMilliseconds(_feedbackPollMs)
                ? remaining
                : TimeSpan.FromMilliseconds(_feedbackPollMs);
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                else ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Complete(ControlFeedbackStatus.Cancelled, "等待反馈已取消");
            }
        }
    }

    // 读取反馈表达式引用测点并映射为明确的反馈结果分类：质量异常、数据过期、未知（测点缺失/仿真/非有限数）。
    private (double Value, ControlFeedbackStatus? Status, string? Reason) ReadFeedbackInput(int tagId, bool allowSimulated, long wallNowMs, TimeSpan elapsed,
        Dictionary<int, (long Ts, long AgeMs, TimeSpan Elapsed)> freshness)
    {
        if (!_config.TryGetTag(tagId, out var tag))
            return (double.NaN, ControlFeedbackStatus.Unknown, $"条件引用的测点 #{tagId} 不存在或已删除");
        Device? device = null;
        if (tag.DeviceId is int deviceId) _config.TryGetDevice(deviceId, out device);
        var cached = _cache.Get(tagId);
        var nowMs = wallNowMs;
        if (cached is not null)
        {
            var ageMs = AnchoredAgeMs(tagId, cached.Ts, wallNowMs, elapsed, freshness);
            nowMs = cached.Ts + ageMs;
        }
        var check = _conditionValidator.Validate(tag, device, cached, allowSimulated, nowMs);
        if (check.Ok && check.Value is double value) return (value, null, null);
        var status = check.Failure switch
        {
            ControlConditionFailure.NoValue or ControlConditionFailure.QualityBad or ControlConditionFailure.QualityUncertain or ControlConditionFailure.QualityUnavailable => ControlFeedbackStatus.InvalidQuality,
            ControlConditionFailure.Stale or ControlConditionFailure.FutureTimestamp => ControlFeedbackStatus.Stale,
            _ => ControlFeedbackStatus.Unknown
        };
        return (double.NaN, status, check.Reason ?? $"条件引用的测点 #{tagId} 无法判定");
    }

    // 同一份样本（时间戳未变）的数据年龄按单调时间推进；样本更新后才用墙钟重新锚定，兼容等待期间系统时间跳变。
    private static long AnchoredAgeMs(int tagId, long valueTs, long wallNowMs, TimeSpan elapsed,
        Dictionary<int, (long Ts, long AgeMs, TimeSpan Elapsed)> freshness)
    {
        var wallAgeMs = wallNowMs - valueTs;
        if (freshness.TryGetValue(tagId, out var anchor) && anchor.Ts == valueTs)
            return anchor.AgeMs + (long)Math.Max(0, (elapsed - anchor.Elapsed).TotalMilliseconds);
        freshness[tagId] = (valueTs, wallAgeMs, elapsed);
        return wallAgeMs;
    }

    private ControlFeedbackResult CancelledFeedback()
    {
        var now = _timeProvider.GetUtcNow();
        return new ControlFeedbackResult(ControlFeedbackStatus.Cancelled, "等待反馈已取消", TimeSpan.Zero, now, now);
    }

    private static ControlSubmissionResult ApplyFeedback(ControlSubmissionResult result, ControlFeedbackResult feedback) => feedback.Status switch
    {
        ControlFeedbackStatus.Success => result with { Message = result.Message + "，反馈到位" },
        ControlFeedbackStatus.Timeout => result with
        {
            Success = false, Outcome = GatewayCommandOutcome.Unknown,
            ErrorCode = "control.feedback_timeout",
            Message = $"写入及回读成功，但独立反馈超时未到位：{feedback.Reason}"
        },
        ControlFeedbackStatus.InvalidQuality => result with
        {
            Success = false, Outcome = GatewayCommandOutcome.Unknown,
            ErrorCode = "control.feedback_quality",
            Message = $"写入及回读成功，但独立反馈无法判定（数据质量异常）：{feedback.Reason}"
        },
        ControlFeedbackStatus.Stale => result with
        {
            Success = false, Outcome = GatewayCommandOutcome.Unknown,
            ErrorCode = "control.feedback_stale",
            Message = $"写入及回读成功，但独立反馈无法判定（数据过期）：{feedback.Reason}"
        },
        ControlFeedbackStatus.Cancelled => result with
        {
            Success = false, Outcome = GatewayCommandOutcome.Unknown,
            ErrorCode = "control.feedback_cancelled",
            Message = "写入及回读成功，但请求已取消，独立反馈未确认；请检查现场反馈，勿自动重发"
        },
        _ => result with
        {
            Success = false, Outcome = GatewayCommandOutcome.Unknown,
            ErrorCode = "control.feedback_unknown",
            Message = $"写入及回读成功，但独立反馈无法判定：{feedback.Reason}"
        }
    };

    // 用实时值计算条件表达式；引用测点无有效值、过期、时间戳超前、为仿真值或非有限数时视为不满足。
    public (bool Ok, string Why) Evaluate(string expression, bool allowSimulated = false)
    {
        string? missing = null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var value = compiled.Evaluate(id => ReadConditionInput(id, allowSimulated, ref missing));
            if (missing is not null) return (false, missing);
            if (!double.IsFinite(value)) return (false, $"{expression} 结果无效");
            return value != 0 ? (true, "") : (false, $"{expression} 不成立");
        }
        catch (TagExpressionException ex) { return (false, missing ?? ex.Message); }
    }

    // 条件分支用：区分“不成立”与“无法判定”（引用测点无有效值、过期、时间戳超前、为仿真值、非有限数或表达式错误时返回 null）。
    public (bool? Value, string Why) TryEvaluate(string expression, bool allowSimulated = false)
    {
        string? missing = null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var value = compiled.Evaluate(id => ReadConditionInput(id, allowSimulated, ref missing));
            if (missing is not null || !double.IsFinite(value)) return (null, missing ?? $"{expression} 结果无效");
            return (value != 0, value != 0 ? "" : $"{expression} 不成立");
        }
        catch (TagExpressionException ex) { return (null, missing ?? ex.Message); }
    }

    // 仿真输入视为无法判定；仅当相关目标设备本身也在仿真时才允许用仿真条件继续演练。
    public static string? SimulatedConditionReason(int tagId, bool simulated, bool allowSimulated) =>
        simulated && !allowSimulated ? $"条件引用的测点 #{tagId} 为仿真值，无法判定" : null;

    public bool AllowsSimulatedConditions(int? deviceId) =>
        deviceId is int id && _config.TryGetDevice(id, out var device) && device.SimulationEnabled;

    public bool AllowsSimulatedConditions(IEnumerable<int> writeTagIds)
    {
        var any = false;
        foreach (var tagId in writeTagIds)
        {
            any = true;
            if (!_config.TryGetTag(tagId, out var tag) || !AllowsSimulatedConditions(tag.DeviceId)) return false;
        }
        return any;
    }

    public static bool IsSimulatedInput(TagValue? cached, Device? device) =>
        ControlConditionValidator.IsSimulatedInput(cached, device);

    // 许可条件、独立反馈、顺控条件统一走条件校验：测点存在、质量 Good、未过期、时间戳未超前、非仿真、数值有限。
    private double ReadConditionInput(int id, bool allowSimulated, ref string? missing)
    {
        var result = _conditionValidator.Validate(id, allowSimulated);
        if (result.Ok && result.Value is double value) return value;
        missing ??= result.Reason ?? $"条件引用的测点 #{id} 无有效值";
        return double.NaN;
    }

    public static string? ValidateExpression(string? expression, Func<int, bool> tagExists)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var missing = compiled.Dependencies.FirstOrDefault(x => !tagExists(x));
            return missing != 0 ? $"条件引用的测点 #{missing} 不存在" : null;
        }
        catch (TagExpressionException ex) { return ex.Message; }
    }

    private static string Fmt(double? v) => v?.ToString("0.###", CultureInfo.InvariantCulture) ?? "-";

    // 控制被拒绝时同时写结构化日志与操作审计；拒绝原因内含引用测点名称、数据时间、有效期/超时与原因。
    private void LogRefusal(Tag tag, ControlSubmission s, string message) =>
        _logger.LogWarning("控制被拒绝：{TagName}(#{TagId})，来源 {Origin}/{Source}，操作人 {Actor}，原因：{Reason}",
            tag.Name, tag.Id, s.Origin, s.Source, s.Actor.UserName, message);

    private static string Clip(string? text) => text is null ? "" : text.Length > 200 ? text[..200] + "…" : text;

    private OperationLog Log(Tag tag, ControlSubmission s, string action, string result, double? oldValue, string? oldText = null, string? newText = null,
        ControlFeedbackResult? feedback = null, string? phase = null, string? resultAction = null, GatewayCommandOutcome? outcome = null,
        string? resultCode = null)
    {
        // 请求内（HTTP/界面/网关）沿用身份中间件给出的来源并附上界面入口；后台任务（脚本/配方/顺控）用业务来源。
        var contextSource = Scada.Core.Security.AuditContext.Current.Source;
        var source = contextSource == "system" ? s.Source : $"{contextSource} / {s.Source}";
        object? feedbackDetails = feedback is null ? null : new
        {
            status = feedback.Status.ToString(),
            elapsedMs = feedback.ElapsedMs,
            startedUtc = feedback.StartedUtc.ToString("O", CultureInfo.InvariantCulture),
            completedUtc = feedback.CompletedUtc.ToString("O", CultureInfo.InvariantCulture),
            reason = feedback.Reason
        };
        var fullResultAction = resultAction is null ? null : $"{resultAction} {tag.Name}";
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? s.CorrelationId ?? s.RequestId?.ToString();
        return new OperationLog
        {
            UserId = s.Actor.UserId, UserName = s.Actor.UserName, Ts = ScadaTime.NowMs(), Action = $"{action} {tag.Name}", TagId = tag.Id,
            OldValue = oldText is null ? oldValue?.ToString("0.###", CultureInfo.InvariantCulture) : Clip(oldText),
            NewValue = newText is null ? s.Value.ToString("0.###", CultureInfo.InvariantCulture) : Clip(newText),
            Result = result.Length > 1000 ? result[..1000] : result, TargetType = "Control", TargetId = tag.Id.ToString(CultureInfo.InvariantCulture),
            Source = source.Length > 100 ? source[..100] : source,
            Reason = Scada.Core.Security.AuditContext.CurrentReason,
            // 审计记录原始命令号：请求级上下文与本次提交命令号一致时沿用（保证同一次命令的意图/结果唯一键稳定）。
            CommandId = string.Equals(Scada.Core.Security.AuditContext.CurrentCommandId, s.RequestId?.ToString(), StringComparison.Ordinal)
                ? Scada.Core.Security.AuditContext.CurrentCommandId
                : s.RequestId?.ToString(),
            CorrelationId = correlationId,
            EventPhase = phase,
            Details = JsonSerializer.Serialize(new
            {
                origin = s.Origin.ToString(), source = s.Source, confirmed = s.Confirmed, confirmGrantTs = s.ConfirmationGrantTs,
                approvedBy = s.ApprovedBy, commandId = s.RequestId, eventPhase = phase, resultAction = fullResultAction,
                outcome = outcome?.ToString(), resultCode, correlationId,
                idempotencyKey = s.IdempotencyKey, expireAt = s.ExpireAt,
                expectedDeviceState = s.ExpectedDeviceState, interlockSnapshot = s.InterlockSnapshot,
                runId = phase == ControlAuditPhases.Intent ? _auditService.RunId : null, feedback = feedbackDetails
            }, AuditJson)
        };
    }

    // 写入前持久化控制意图；返回 false 时调用方必须拒绝下发（未能持久化意图的高风险操作不得执行设备写入）。
    private async Task<bool> RecordIntentAsync(Tag tag, ControlSubmission s, string intentAction, string resultAction, double? oldValue,
        string? oldText, string? newText, bool required)
    {
        var log = Log(tag, s, intentAction, "已持久化控制意图，等待执行", oldValue, oldText, newText,
            phase: ControlAuditPhases.Intent, resultAction: resultAction);
        return await _auditService.RecordIntentAsync(log, required, CancellationToken.None);
    }

    // 控制结果审计只写运行库（失败进入本地补偿队列），不再无意义地打开/保存配置库。
    private Task<bool> RecordResultAsync(Tag tag, ControlSubmission s, string action, string result, double? oldValue,
        string? oldText = null, string? newText = null, GatewayCommandOutcome? outcome = null, ControlFeedbackResult? feedback = null,
        string? resultCode = null)
    {
        var log = Log(tag, s, action, result, oldValue, oldText, newText, feedback, ControlAuditPhases.Result,
            outcome: outcome, resultCode: resultCode);
        return _auditService.RecordResultAsync(log, CancellationToken.None);
    }

    // 采集通道抛出异常时设备是否已动作无法确认：一律按 Unknown 记录，绝不自动重发。
    private async Task<ControlSubmissionResult> ExecuteWriteAsync(Tag tag, ControlSubmission s, Func<Guid?, Task<CommandExecutionResult>> write)
    {
        var correlationId = Scada.Core.Security.CorrelationContext.Current ?? s.CorrelationId ?? s.RequestId?.ToString();
        using var correlationScope = Scada.Core.Security.CorrelationContext.With(correlationId);
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Engine, "engine.control.write", ActivityKind.Internal);
        activity?.SetTag("scada.tag_id", tag.Id);
        activity?.SetTag("scada.correlation_id", correlationId);
        if (s.RequestId is { } commandId) activity?.SetTag("scada.command_id", commandId.ToString("D"));
        try
        {
            var result = ControlSubmissionResult.From(await write(s.RequestId));
            result = result with
            {
                CommandId = result.CommandId ?? s.RequestId,
                CorrelationId = result.CorrelationId ?? correlationId,
                ErrorCode = result.ErrorCode ?? (!result.Success ? result.Outcome switch
                {
                    GatewayCommandOutcome.NotSent => "control.command.not_sent",
                    GatewayCommandOutcome.Unknown => "control.command.result_unknown",
                    _ => "control.command.failed"
                } : null)
            };
            activity?.SetStatus(result.Success ? ActivityStatusCode.Ok : ActivityStatusCode.Error,
                result.Success ? null : result.ErrorCode ?? result.Outcome?.ToString());
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogError(ex, "控制下发异常，结果标记为 Unknown：CommandId={CommandId}, Tag={TagName}(#{TagId})", s.RequestId, tag.Name, tag.Id);
            return new(false, $"控制执行异常，结果未知：{ex.Message}；请核对现场状态，勿自动重发",
                Outcome: GatewayCommandOutcome.Unknown, CommandId: s.RequestId,
                ErrorCode: "control.execution_exception", CorrelationId: correlationId);
        }
    }
}
