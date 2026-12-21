using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Licensing;
using Scada.Core.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Control;

public enum ControlOrigin { Operator, Screen, Sequence, Script, Recipe, Annunciator, External, Traceability }

public sealed record ControlActor(int? UserId, string UserName);

// 一次控制提交。ConfirmationGrantTs：服务端确认凭据的签发时间，由 CheckAndGrant 产生并被一次性消费；
// 客户端传来的 Confirmed 只是界面声明，不能单独放行。PreApproved：已通过双人复核（复核批准或顺控启动已复核）。
// Text 非空表示字符串测点写入，此时 Value 不参与判断。
public sealed record ControlSubmission(int TagId, double Value, ControlActor Actor, ControlOrigin Origin, string Source,
    bool Confirmed = false, Guid? RequestId = null, bool PreApproved = false, string? ApprovedBy = null, string? Text = null,
    long? ConfirmationGrantTs = null, bool Service = false);

public sealed record ControlSubmissionResult(bool Success, string Message, double? ReadBack = null, GatewayCommandOutcome? Outcome = null, Guid? CommandId = null,
    bool Pending = false, Guid? ApprovalId = null, IReadOnlyList<string>? Refusals = null, string? ReadBackText = null)
{
    public static ControlSubmissionResult From(CommandExecutionResult r) => new(r.Success, r.Message, r.ReadBack, r.Outcome, r.CommandId, ReadBackText: r.ReadBackText);
    public CommandExecutionResult ToCommand() => new(Success, Message, ReadBack, Outcome, CommandId, ReadBackText: ReadBackText);
}

public sealed record ControlRefusal(string Code, string Message);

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
    public static int FeedbackPollMs { get; set; } = 100;
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly bool _confirmByDefault;
    private readonly INodeRole _role;
    private readonly ILicenseEnforcement _license;
    private readonly ControlConfirmationStore _confirmations;

    public ControlCommandService(IConfigSnapshot config, ICollectorControl collector, IRealtimeCache cache, IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ILogger<ControlCommandService> logger, IOptions<ScadaSettings>? options = null, INodeRole? role = null, ILicenseEnforcement? license = null, ControlConfirmationStore? confirmations = null)
    {
        _role = role ?? new StandaloneNodeRole();
        _license = license ?? AllowAllLicense.Instance;
        _confirmations = confirmations ?? new ControlConfirmationStore();
        _confirmByDefault = options?.Value.ControlRequireConfirmByDefault ?? true;
        _config = config; _collector = collector; _cache = cache; _contextFactory = contextFactory; _runtimeFactory = runtimeFactory; _logger = logger;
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
    public async Task<ControlSubmissionResult> SubmitAnnunciatorAsync(int tagId, double value, string source, CancellationToken ct = default)
    {
        if (OutputBlocked() is { } blocked) return blocked;
        if (!_config.TryGetTag(tagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        if (!_role.IsActive) return new(false, _role.StandbyMessage, Outcome: GatewayCommandOutcome.NotSent);
        if (tag.Kind != TagKind.Physical) return new(false, "计算测点只读，不能下发声光输出", Outcome: GatewayCommandOutcome.NotSent);
        if (tag.DeviceId is not int deviceId || !_config.TryGetDevice(deviceId, out var device) || !device.Enabled)
            return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent);
        if (!tag.Writable) return new(false, "测点不可写", Outcome: GatewayCommandOutcome.NotSent);
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) return new(false, error, Outcome: GatewayCommandOutcome.NotSent);
        await using (var runtime = await _runtimeFactory.CreateDbContextAsync(ct))
        {
            var mode = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
            if (mode == DeviceControlMode.Local) return new(false, $"设备 {device.Name} 处于就地控制，中心不能下发声光", Outcome: GatewayCommandOutcome.NotSent);
            if (await runtime.ControlLockouts.AsNoTracking().AnyAsync(x => x.RemovedTs == null && x.Kind == ControlLockoutKind.NoOperate && (x.DeviceId == deviceId || x.TagId == tag.Id), ct))
                return new(false, "输出测点或设备已挂禁止操作牌", Outcome: GatewayCommandOutcome.NotSent);
        }
        var actor = new ControlActor(null, "annunciator");
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Annunciator, source, Confirmed: true, PreApproved: true);
        var oldValue = _cache.Get(tag.Id)?.Value;
        var result = ControlSubmissionResult.From(await _collector.WriteIdentifiedAsync(device.Id, tag, value, new(null, null, "annunciator"), ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await AuditAsync(tag, submission, "声光输出", text, oldValue, CancellationToken.None);
        return result;
    }

    // 点动/瞬时按钮按下：执行完整检查（就地/远程、挂牌、限幅、变化率、许可、确认），但拒绝双人复核，
    // 且不等待独立反馈——保持时间本身就是反馈；释放由 MomentaryControlService 负责。
    public async Task<ControlSubmissionResult> SubmitMomentaryPressAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, bool confirmed, string action, CancellationToken ct = default)
    {
        if (OutputBlocked() is { } blocked) return blocked;
        if (!_config.TryGetTag(tagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        var check = await CheckAsync(tagId, value, actor, ct);
        if (check is null) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        var refusals = check.Refusals.ToList();
        if (check.DualApproval) refusals.Add("点动和瞬时按钮不支持需要双人复核的测点");
        long? grantTs = null;
        if (check.RequireConfirm && refusals.Count == 0)
        {
            if (!confirmed) refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发");
            else if (_confirmations.TryConsume(actor.UserId, tagId, value, null, out var issuedTs)) grantTs = issuedTs;
            else refusals.Add("该测点要求操作确认，请先调用检查接口后再下发");
        }
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Screen, source, confirmed, requestId, ConfirmationGrantTs: grantTs);
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            await AuditAsync(tag, submission, action + "被拒绝", "拒绝：" + message, null, ct);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals);
        }
        var device = _config.TryGetDevice(tag.DeviceId!.Value, out var d) ? d : throw new InvalidOperationException();
        var oldValue = _cache.Get(tag.Id)?.Value;
        var result = ControlSubmissionResult.From(await _collector.WriteIdentifiedAsync(device.Id, tag, value, new(requestId, actor.UserId, actor.UserName), ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await AuditAsync(tag, submission, action, text, oldValue, CancellationToken.None);
        return result;
    }

    // 点动/瞬时释放：失电优先。跳过确认、双人复核、限幅、互锁、就地限制，以及许可证输出开关。
    // 已有租约不因事后停用或改为不可写而拒绝；若租约记下了原设备/地址，按原目标写入，不跟当前组态走。
    public async Task<ControlSubmissionResult> SubmitMomentaryReleaseAsync(int tagId, double value, ControlActor actor, string source,
        Guid? requestId, CancellationToken ct = default, MomentaryReleaseTarget? target = null)
    {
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
            if (current is null) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
            if (current.Kind != TagKind.Physical) return new(false, "计算测点只读，不能下发现场控制", Outcome: GatewayCommandOutcome.NotSent);
            if (current.DeviceId is not int currentDeviceId)
                return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent);
            tag = current.Clone();
            tag.Writable = true;
            tag.MinValue = null;
            tag.MaxValue = null;
            deviceId = currentDeviceId;
        }
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) return new(false, error, Outcome: GatewayCommandOutcome.NotSent);
        var submission = new ControlSubmission(tagId, value, actor, ControlOrigin.Screen, source, Confirmed: true, requestId);
        var oldValue = _cache.Get(tagId)?.Value;
        var result = ControlSubmissionResult.From(await _collector.WriteIdentifiedAsync(deviceId, tag, value, new(requestId, actor.UserId, actor.UserName, Priority: true), ct));
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}" : $"失败：{result.Message}";
        await AuditAsync(tag, submission, "点动释放", text, oldValue, CancellationToken.None);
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
                var label = $"{(l.Kind == ControlLockoutKind.NoOperate ? "禁止操作" : "检修中")}（{l.PlacedBy}：{l.Reason}）";
                lockoutTexts.Add(label);
                if (l.Kind == ControlLockoutKind.NoOperate) Refuse("lockout.noOperate", $"已挂牌{label}");
                else if (actor.UserId is null || l.PlacedByUserId != actor.UserId) Refuse("lockout.maintenance", $"已挂牌{label}，仅挂牌人可操作");
            }
        }
        if (!CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) Refuse("value.invalid", error);
        if (point is not null)
        {
            if (point.RequireFreshReference)
            {
                var staleAfterMs = TagFreshness.StaleAfterMs(tag, targetDevice);
                var referenceStale = cached is not null && ScadaTime.NowMs() - cached.Ts > staleAfterMs;
                if (current is null || referenceStale)
                    Refuse("reference.unavailable", "参考值不可用（无有效读数或已过期），禁止下发");
            }
            if (point.LimitMin is double min && value < min || point.LimitMax is double max && value > max)
                Refuse("limit.range", $"超出操作限幅 [{Fmt(point.LimitMin)}, {Fmt(point.LimitMax)}]");
            if (point.MaxStep is double step)
            {
                if (current is not double now) Refuse("limit.step", "当前值无效，无法校验变化率");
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
        var lockoutTexts = new List<string>();
        if (!_role.IsActive) refusals.Add(_role.StandbyMessage);
        var mode = DeviceControlMode.Remote;
        var cached = _cache.Get(tag.Id);
        Device? textDevice = tag.DeviceId is int textDeviceId && _config.TryGetDevice(textDeviceId, out var foundTextDevice) ? foundTextDevice : null;
        var (currentQuality, qualityReason) = DescribeQuality(cached, textDevice);
        if (tag.DataType != TagDataType.String) refusals.Add("测点不是字符串类型");
        if (tag.Kind != TagKind.Physical) refusals.Add("计算测点只读，不能下发现场控制");
        else if (tag.DeviceId is not int deviceId || !_config.TryGetDevice(deviceId, out var device) || !device.Enabled) refusals.Add("设备不存在或未启用");
        else
        {
            if (QualityRefusal(cached) is string qualityRefusal) refusals.Add(qualityRefusal);
            if (SimulationWriteRefusal(device, origin) is string simulationRefusal) refusals.Add(simulationRefusal);
            if (!tag.Writable) refusals.Add("测点不可写");
            mode = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
            if (mode == DeviceControlMode.Local) refusals.Add($"设备 {device.Name} 处于就地控制，中心不能下发");
            var lockouts = await runtime.ControlLockouts.AsNoTracking().Where(x => x.RemovedTs == null && (x.DeviceId == deviceId || x.TagId == tag.Id)).ToListAsync(ct);
            foreach (var l in lockouts)
            {
                var label = $"{(l.Kind == ControlLockoutKind.NoOperate ? "禁止操作" : "检修中")}（{l.PlacedBy}：{l.Reason}）";
                lockoutTexts.Add(label);
                if (l.Kind == ControlLockoutKind.NoOperate) refusals.Add($"已挂牌{label}");
                else if (actor.UserId is null || l.PlacedByUserId != actor.UserId) refusals.Add($"已挂牌{label}，仅挂牌人可操作");
            }
        }
        if (string.IsNullOrEmpty(text)) refusals.Add("文本不能为空");
        else
        {
            var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
            if (bytes > tag.TextLength) refusals.Add($"文本为 {bytes} 字节，超过测点长度 {tag.TextLength} 字节");
        }
        if (point is not null && !string.IsNullOrWhiteSpace(point.PermitExpression) && Evaluate(point.PermitExpression, AllowsSimulatedConditions(tag.DeviceId)) is var (ok, why) && !ok)
            refusals.Add(string.IsNullOrWhiteSpace(point.PermitMessage) ? $"许可条件不满足：{why}" : $"{point.PermitMessage}（{why}）");
        return new ControlCheck(tag.Id, tag.Name, null, refusals, point?.RequireConfirm ?? _confirmByDefault, point?.DualApproval ?? false,
            null, null, null, point?.FeedbackExpression, mode, lockoutTexts, currentQuality, qualityReason);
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

    // 字符串测点写入：与数值路径共用就地/远程、挂牌、许可与确认凭据；仍不做数值限幅与变化率。
    public async Task<ControlSubmissionResult> SubmitTextAsync(ControlSubmission s, CancellationToken ct)
    {
        if (OutputBlocked() is { } blocked) return blocked;
        if (!_config.TryGetTag(s.TagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        var check = await CheckTextAsync(s.TagId, s.Text ?? "", s.Actor, ct, s.Origin);
        if (check is null) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        var interactive = s.Origin is ControlOrigin.Operator or ControlOrigin.Screen;
        var refusals = check.Refusals.ToList();
        long? grantTs = null;
        if (refusals.Count == 0 && check.RequireConfirm && interactive && !s.PreApproved)
        {
            if (!s.Confirmed) refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发");
            else if (_confirmations.TryConsume(s.Actor.UserId, tag.Id, 0, s.Text, out var issuedTs)) grantTs = issuedTs;
            else refusals.Add("该测点要求操作确认，请先调用检查接口后再下发");
        }
        s = s with { ConfirmationGrantTs = grantTs };
        if (refusals.Count == 0 && check.DualApproval && !s.PreApproved && !interactive) refusals.Add("该测点要求双人复核，不能由自动化或未复核的顺控直接写入");
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            await AuditAsync(tag, s, "控制被拒绝", "拒绝：" + message, null, ct);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals);
        }
        if (check.DualApproval && !s.PreApproved)
        {
            if (s.Actor.UserId is not int requester) return new(false, "双人复核需要登录用户发起", Outcome: GatewayCommandOutcome.NotSent);
            await using var db = await _contextFactory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            var timeout = (await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tag.Id, ct)).ApprovalTimeoutSec;
            var request = new ControlRequest
            {
                Id = s.RequestId ?? Guid.NewGuid(), Kind = "command", TagId = tag.Id, Text = s.Text, Source = s.Source, RequestedByUserId = requester, RequestedBy = s.Actor.UserName,
                RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + Math.Clamp(timeout, 30, 3600) * 1000L, Status = ControlRequestStatus.Pending
            };
            if (await runtime.ControlRequests.AnyAsync(x => x.Id == request.Id, ct)) return new(false, "该命令编号已提交复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id);
            runtime.ControlRequests.Add(request);
            runtime.OperationLogs.Add(Log(tag, s, "发起控制（待双人复核）", $"待复核，编号 {request.Id}", null, null, s.Text));
            await runtime.SaveChangesAsync(ct);
            return new(false, "已提交，等待另一位有权限的用户复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id);
        }
        var deviceId = tag.DeviceId!.Value;
        if (!_config.TryGetDevice(deviceId, out var device)) return new(false, "设备不存在或未启用", Outcome: GatewayCommandOutcome.NotSent);

        var oldText = _cache.Get(tag.Id)?.Text;
        var result = ControlSubmissionResult.From(await _collector.WriteTextIdentifiedAsync(device.Id, tag, s.Text!, new(s.RequestId, s.Actor.UserId, s.Actor.UserName, Service: s.Service), ct));
        if (result.Success && !string.IsNullOrWhiteSpace(check.Feedback))
        {
            try
            {
                var timeoutMs = await FeedbackTimeoutAsync(tag.Id, ct);
                var (ok, why) = await WaitAsync(check.Feedback!, TimeSpan.FromMilliseconds(timeoutMs), ct, device.SimulationEnabled);
                if (!ok) result = result with { Success = false, Outcome = GatewayCommandOutcome.Unknown, Message = $"写入及回读成功，但独立反馈超时未到位：{why}" };
                else result = result with { Message = result.Message + "，反馈到位" };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result = result with
                {
                    Success = false,
                    Outcome = GatewayCommandOutcome.Unknown,
                    Message = "写入及回读成功，但请求已取消，独立反馈未确认；请检查现场反馈，勿自动重发"
                };
            }
        }
        var display = (result.ReadBackText ?? "").Length > 64 ? (result.ReadBackText ?? "")[..64] + "…" : result.ReadBackText;
        var resultText = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 \"{display}\"" : $"失败：{result.Message}";
        await AuditAsync(tag, s, "控制写入", resultText, null, oldText, s.Text, CancellationToken.None);
        return result;
    }

    public async Task<ControlSubmissionResult> SubmitAsync(ControlSubmission s, CancellationToken ct)
    {
        if (s.Text is not null) return await SubmitTextAsync(s, ct);
        if (OutputBlocked() is { } blocked) return blocked;
        if (!_config.TryGetTag(s.TagId, out var tag)) return new(false, "测点不存在", Outcome: GatewayCommandOutcome.NotSent);
        if (tag.DataType == TagDataType.String) return new(false, "字符串测点请使用文本写入", Outcome: GatewayCommandOutcome.NotSent);
        var check = (await CheckAsync(s.TagId, s.Value, s.Actor, ct, s.Origin))!;
        var refusals = check.Refusals.ToList();
        var interactive = s.Origin is ControlOrigin.Operator or ControlOrigin.Screen;
        long? grantTs = null;
        if (refusals.Count == 0 && check.RequireConfirm && interactive && !s.PreApproved)
        {
            if (!s.Confirmed) refusals.Add("该测点要求操作确认，请先在确认框中确认后再下发");
            else if (_confirmations.TryConsume(s.Actor.UserId, s.TagId, s.Value, null, out var issuedTs)) grantTs = issuedTs;
            else refusals.Add("该测点要求操作确认，请先调用检查接口后再下发");
        }
        s = s with { ConfirmationGrantTs = grantTs };
        if (refusals.Count == 0 && check.DualApproval && !s.PreApproved && !interactive) refusals.Add("该测点要求双人复核，不能由自动化或未复核的顺控直接写入");
        if (refusals.Count > 0)
        {
            var message = string.Join("；", refusals);
            await AuditAsync(tag, s, "控制被拒绝", "拒绝：" + message, null, ct);
            return new(false, message, Outcome: GatewayCommandOutcome.NotSent, Refusals: refusals);
        }
        if (check.DualApproval && !s.PreApproved)
        {
            if (s.Actor.UserId is not int requester) return new(false, "双人复核需要登录用户发起", Outcome: GatewayCommandOutcome.NotSent);
            await using var db = await _contextFactory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            var timeout = (await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tag.Id, ct)).ApprovalTimeoutSec;
            var request = new ControlRequest
            {
                Id = s.RequestId ?? Guid.NewGuid(), Kind = "command", TagId = tag.Id, Value = s.Value, Source = s.Source, RequestedByUserId = requester, RequestedBy = s.Actor.UserName,
                RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + Math.Clamp(timeout, 30, 3600) * 1000L, Status = ControlRequestStatus.Pending
            };
            if (await runtime.ControlRequests.AnyAsync(x => x.Id == request.Id, ct)) return new(false, "该命令编号已提交复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id);
            runtime.ControlRequests.Add(request);
            runtime.OperationLogs.Add(Log(tag, s, "发起控制（待双人复核）", $"待复核，编号 {request.Id}", null));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            return new(false, "已提交，等待另一位有权限的用户复核", Outcome: GatewayCommandOutcome.NotSent, Pending: true, ApprovalId: request.Id);
        }

        var device = _config.TryGetDevice(tag.DeviceId!.Value, out var d) ? d : throw new InvalidOperationException();
        var oldValue = _cache.Get(tag.Id)?.Value;
        var result = ControlSubmissionResult.From(await _collector.WriteIdentifiedAsync(device.Id, tag, s.Value, new(s.RequestId, s.Actor.UserId, s.Actor.UserName, Service: s.Service), ct));
        if (result.Success && !string.IsNullOrWhiteSpace(check.Feedback))
        {
            try
            {
                var timeoutMs = await FeedbackTimeoutAsync(tag.Id, ct);
                var (ok, why) = await WaitAsync(check.Feedback!, TimeSpan.FromMilliseconds(timeoutMs), ct, device.SimulationEnabled);
                if (!ok) result = result with { Success = false, Outcome = GatewayCommandOutcome.Unknown, Message = $"写入及回读成功，但独立反馈超时未到位：{why}" };
                else result = result with { Message = result.Message + "，反馈到位" };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 命令已下发且回读成功；请求取消后立即停止反馈等待，结果标记未知并提示不要自动重发。
                result = result with
                {
                    Success = false,
                    Outcome = GatewayCommandOutcome.Unknown,
                    Message = "写入及回读成功，但请求已取消，独立反馈未确认；请检查现场反馈，勿自动重发"
                };
            }
        }
        var text = result.Outcome == GatewayCommandOutcome.Unknown ? $"结果未知：{result.Message}"
            : result.Outcome == GatewayCommandOutcome.NotSent ? $"未下发：{result.Message}"
            : result.Success ? $"成功，回读 {result.ReadBack:0.###}{(check.Feedback is null ? "" : "，反馈到位")}" : $"失败：{result.Message}";
        await AuditAsync(tag, s, "控制写入", text, oldValue, CancellationToken.None);
        return result;
    }

    private async Task<int> FeedbackTimeoutAsync(int tagId, CancellationToken ct)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct);
        await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
        return Math.Clamp((await db.ControlPoints.AsNoTracking().SingleAsync(x => x.TagId == tagId, ct)).FeedbackTimeoutMs, 100, 600_000);
    }

    // 等待条件为真。表达式为假时继续等；引用测点质量无效或结果非有限值时立即按无法判定失败，不再空等到超时。
    public async Task<(bool Ok, string Why)> WaitAsync(string expression, TimeSpan timeout, CancellationToken ct, bool allowSimulated = false)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var (value, why) = TryEvaluate(expression, allowSimulated);
            if (value is null) return (false, $"无法判定：{why}");
            if (value.Value) return (true, "");
            if (DateTime.UtcNow >= deadline) return (false, $"{why}，等待 {timeout.TotalMilliseconds:0} 毫秒超时");
            await Task.Delay(FeedbackPollMs, ct);
        }
    }

    // 用实时值计算条件表达式；引用测点无有效值视为不满足（许可条件等同步判定仍用此口径）。
    public (bool Ok, string Why) Evaluate(string expression, bool allowSimulated = false)
    {
        string? missing = null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var value = compiled.Evaluate(id => ReadConditionInput(id, allowSimulated, ref missing));
            return value != 0 && missing is null ? (true, "") : (false, missing ?? $"{expression} 不成立");
        }
        catch (TagExpressionException ex) { return (false, missing ?? ex.Message); }
    }

    // 条件分支用：区分“不成立”与“无法判定”（引用测点无有效值、为仿真值或表达式错误时返回 null）。
    public (bool? Value, string Why) TryEvaluate(string expression, bool allowSimulated = false)
    {
        string? missing = null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var value = compiled.Evaluate(id => ReadConditionInput(id, allowSimulated, ref missing));
            if (missing is not null || double.IsNaN(value)) return (null, missing ?? $"{expression} 结果无效");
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
        cached is { Simulated: true } || device is { SimulationEnabled: true };

    private double ReadConditionInput(int id, bool allowSimulated, ref string? missing)
    {
        var cached = _cache.Get(id);
        Device? device = null;
        if (_config.TryGetTag(id, out var tag) && tag.DeviceId is int deviceId)
            _config.TryGetDevice(deviceId, out device);
        if (cached is { Quality: TagQuality.Good } v)
        {
            if (SimulatedConditionReason(id, IsSimulatedInput(v, device), allowSimulated) is string reason)
            { missing ??= reason; return double.NaN; }
            return v.Value;
        }
        missing ??= $"条件引用的测点 #{id} 无有效值";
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

    private static string Clip(string? text) => text is null ? "" : text.Length > 200 ? text[..200] + "…" : text;

    private OperationLog Log(Tag tag, ControlSubmission s, string action, string result, double? oldValue, string? oldText = null, string? newText = null)
    {
        // 请求内（HTTP/界面/网关）沿用身份中间件给出的来源并附上界面入口；后台任务（脚本/配方/顺控）用业务来源。
        var contextSource = Scada.Core.Security.AuditContext.Current.Source;
        var source = contextSource == "system" ? s.Source : $"{contextSource} / {s.Source}";
        return new OperationLog
        {
            UserId = s.Actor.UserId, UserName = s.Actor.UserName, Ts = ScadaTime.NowMs(), Action = $"{action} {tag.Name}", TagId = tag.Id,
            OldValue = oldText is null ? oldValue?.ToString("0.###", CultureInfo.InvariantCulture) : Clip(oldText),
            NewValue = newText is null ? s.Value.ToString("0.###", CultureInfo.InvariantCulture) : Clip(newText),
            Result = result.Length > 1000 ? result[..1000] : result, TargetType = "Control", TargetId = tag.Id.ToString(CultureInfo.InvariantCulture),
            Source = source.Length > 100 ? source[..100] : source,
            Reason = Scada.Core.Security.AuditContext.CurrentReason,
            CommandId = s.RequestId?.ToString(),
            Details = JsonSerializer.Serialize(new { origin = s.Origin.ToString(), source = s.Source, confirmed = s.Confirmed, confirmGrantTs = s.ConfirmationGrantTs, approvedBy = s.ApprovedBy, commandId = s.RequestId }, AuditJson)
        };
    }

    private async Task AuditAsync(Tag tag, ControlSubmission s, string action, string result, double? oldValue, CancellationToken ct)
        => await AuditAsync(tag, s, action, result, oldValue, null, null, ct);

    private async Task AuditAsync(Tag tag, ControlSubmission s, string action, string result, double? oldValue, string? oldText, string? newText, CancellationToken ct)
    {
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(Log(tag, s, action, result, oldValue, oldText, newText));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception ex) { _logger.LogError(ex, "写操作日志失败"); }
    }
}
