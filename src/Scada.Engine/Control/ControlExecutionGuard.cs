using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Engine.Control;

/// <summary>
/// 控制命令最后一道执行校验。入口校验只能证明“请求到达时条件满足”，真正动作前还必须重新读库与实时缓存：
/// 用户是否仍有效、是否仍有控制权限、设备是否仍在线且状态允许控制、当前控制模式、急停、联锁/许可、
/// 命令是否过期、目标值是否仍合法、设备是否被其他执行占用。所有拒绝返回稳定结果码。
///
/// 本机路径在 <see cref="Scada.Server.Services.LocalCommandLedger"/> 入库后和 DeviceWorker 真正写入前都会调用；
/// 网关路径在命令预留与授权回执前调用，两个路径与仿真/真实设备执行同一套判断。
/// </summary>
public sealed class ControlExecutionGuard
{
    public const long DefaultCommandTtlMs = 300_000;
    public const long MinCommandTtlMs = 100;
    public const long MaxCommandTtlMs = 3_600_000;

    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IConfigSnapshot _config;
    private readonly IRealtimeCache _cache;
    private readonly IDbContextFactory<ConfigDbContext> _configs;
    private readonly IDbContextFactory<RuntimeDbContext> _runtime;
    private readonly ControlConditionValidator _conditions;
    private readonly INodeRole _role;
    private readonly Func<IReadOnlyList<CollectorDeviceStatus>>? _statuses;
    private readonly TimeProvider _clock;

    public ControlExecutionGuard(
        IConfigSnapshot config,
        IRealtimeCache cache,
        IDbContextFactory<ConfigDbContext> configs,
        IDbContextFactory<RuntimeDbContext> runtime,
        ControlConditionValidator? conditions = null,
        INodeRole? role = null,
        Func<IReadOnlyList<CollectorDeviceStatus>>? statuses = null,
        TimeProvider? clock = null)
    {
        _config = config;
        _cache = cache;
        _configs = configs;
        _runtime = runtime;
        _conditions = conditions ?? new ControlConditionValidator(config, cache, () => NowMs());
        _role = role ?? new StandaloneNodeRole();
        _statuses = statuses;
        _clock = clock ?? TimeProvider.System;
    }

    public long NowMs() => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    public long DefaultExpireAt() => NowMs() + DefaultCommandTtlMs;

    public static long ClampExpiry(long now, long? expireAt, int? expiresInMs)
    {
        var target = expireAt is > 0
            ? expireAt.Value
            : expiresInMs is int ms
                ? ms <= 0 ? now : now + Math.Clamp(ms, MinCommandTtlMs, MaxCommandTtlMs)
                : now + DefaultCommandTtlMs;
        return target;
    }

    public static string ScopeFor(int? userId, string? userName) =>
        userId is int id ? $"user:{id.ToString(CultureInfo.InvariantCulture)}" : $"service:{(userName ?? "").Trim()}";

    public async Task<(string DeviceState, string InterlockSnapshot)> CaptureContextAsync(int deviceId, int tagId, CancellationToken ct = default)
    {
        await using var db = await _configs.CreateDbContextAsync(ct);
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        return await CaptureContextCoreAsync(deviceId, tagId, db, runtime, ct);
    }

    public Task<(string DeviceState, string InterlockSnapshot)> CaptureContextAsync(
        int deviceId, int tagId, ConfigDbContext db, RuntimeDbContext runtime, CancellationToken ct = default) =>
        CaptureContextCoreAsync(deviceId, tagId, db, runtime, ct);

    public async Task<ControlGuardDecision> ValidateForExecutionAsync(ControlExecutionRequest request, CancellationToken ct = default)
    {
        await using var db = await _configs.CreateDbContextAsync(ct);
        await using var runtime = await _runtime.CreateDbContextAsync(ct);
        return await ValidateForExecutionAsync(request, db, runtime, ct);
    }

    /// <summary>供 GatewayCenterService 在已有事务上下文中调用，避免再开一个运行库连接撞写锁。</summary>
    public async Task<ControlGuardDecision> ValidateForExecutionAsync(
        ControlExecutionRequest request, ConfigDbContext db, RuntimeDbContext runtime, CancellationToken ct = default)
    {
        var now = NowMs();
        if (request.ExpireAt > 0 && now >= request.ExpireAt)
            return ControlGuardDecision.Deny(ControlResultCodes.CommandExpired,
                $"命令已过期（请求 {request.RequestedAt}，有效期至 {request.ExpireAt}，当前 {now}），未下发");
        if (!_role.IsActive)
            return ControlGuardDecision.Deny(ControlResultCodes.NodeStandby, _role.StandbyMessage);

        if (request.UserId is int userId)
        {
            var user = await db.Users.AsNoTracking()
                .Where(x => x.Id == userId)
                .Select(x => new { x.Enabled, x.UserName })
                .SingleOrDefaultAsync(ct);
            if (user is null)
                return ControlGuardDecision.Deny(ControlResultCodes.UserInvalid, $"操作账户 #{userId} 不存在，旧命令作废");
            if (!user.Enabled)
                return ControlGuardDecision.Deny(ControlResultCodes.UserDisabled, $"操作账户 {user.UserName} 已停用，旧命令作废");
        }

        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TagId, ct);
        if (tag is null)
            return ControlGuardDecision.Deny(ControlResultCodes.TagNotFound, $"测点 #{request.TagId} 不存在或已删除");
        if (tag.Kind != TagKind.Physical)
            return ControlGuardDecision.Deny(ControlResultCodes.TagNotPhysical, "计算测点只读，不能下发现场控制");
        if (tag.DeviceId is not int actualDevice || actualDevice != request.DeviceId)
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceStateChanged,
                $"测点 #{tag.Id} 的设备已变化，旧命令不能继续执行");
        if (!tag.Writable)
            return ControlGuardDecision.Deny(ControlResultCodes.TagNotWritable, "测点已改为不可写，旧命令作废");

        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.DeviceId, ct);
        if (device is null || !device.Enabled)
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceUnavailable, "设备不存在或已停用");

        if (request.UserId is int actorId
            && !await AccessModelProvider.UserHasAsync(db, actorId, Permission.Control, device.AreaId, ct))
            return ControlGuardDecision.Deny(ControlResultCodes.PermissionRevoked,
                $"操作账户 #{actorId} 已不再具有设备 {device.Name} 所在区域的控制权限，旧命令作废");

        var valueDecision = ValidateValue(tag, request);
        if (valueDecision is not null) return valueDecision;

        var mode = (await runtime.DeviceControlStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DeviceId == device.Id, ct))?.Mode ?? DeviceControlMode.Remote;
        var status = FindStatus(device.Id);
        if (status is null && HasAnyStatus())
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceOffline,
                $"采集器未报告设备 {device.Name} 的在线状态，命令未下发");
        var (state, onlineKnown, isOnline) = ResolveDeviceState(status);
        if (onlineKnown)
        {
            if (!isOnline)
            {
                var code = state is DeviceState.Disabled or DeviceState.Faulted
                    ? ControlResultCodes.DeviceStateBlocked
                    : ControlResultCodes.DeviceOffline;
                return ControlGuardDecision.Deny(code,
                    $"设备 {device.Name} 当前状态为 {DeviceStateMachine.Label(state)}，不允许执行控制");
            }
            if (state is not (DeviceState.Connected or DeviceState.Degraded))
                return ControlGuardDecision.Deny(ControlResultCodes.DeviceStateBlocked,
                    $"设备 {device.Name} 当前状态为 {DeviceStateMachine.Label(state)}，不允许执行控制");
        }

        if (mode != DeviceControlMode.Remote)
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceLocal,
                $"设备 {device.Name} 处于就地控制，中心不能下发");

        var descriptor = $"{state}|{mode}";
        if (!string.IsNullOrWhiteSpace(request.ExpectedDeviceState)
            && !MatchesExpectedState(request.ExpectedDeviceState, state, mode))
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceStateChanged,
                $"设备 {device.Name} 状态已变化：请求时 {request.ExpectedDeviceState}，当前 {descriptor}");

        var lockouts = await runtime.ControlLockouts.AsNoTracking()
            .Where(x => x.RemovedTs == null && (x.DeviceId == device.Id || x.TagId == tag.Id))
            .ToListAsync(ct);
        if (lockouts.FirstOrDefault(x => x.Kind == ControlLockoutKind.EmergencyStop) is { } estopLockout)
            return ControlGuardDecision.Deny(ControlResultCodes.EmergencyStop,
                $"设备或测点处于急停状态（{estopLockout.PlacedBy}：{estopLockout.Reason}）");
        if (lockouts.FirstOrDefault(x => x.Kind == ControlLockoutKind.NoOperate) is { } noOperate)
            return ControlGuardDecision.Deny(ControlResultCodes.LockoutNoOperate,
                $"已挂牌禁止操作（{noOperate.PlacedBy}：{noOperate.Reason}）");
        if (lockouts.FirstOrDefault(x => x.Kind == ControlLockoutKind.Maintenance
                && (request.UserId is null || x.PlacedByUserId != request.UserId)) is { } maintenance)
            return ControlGuardDecision.Deny(ControlResultCodes.LockoutMaintenance,
                $"已挂牌检修中（{maintenance.PlacedBy}：{maintenance.Reason}），仅挂牌人可操作");

        var emergency = await CheckEmergencyStopAsync(db, device, ct);
        if (emergency is not null) return emergency;

        var point = await db.ControlPoints.AsNoTracking().SingleOrDefaultAsync(x => x.TagId == tag.Id, ct);
        var allowSimulated = device.SimulationEnabled;
        var cached = _cache.Get(tag.Id);
        if (point is not null && point.RequireFreshReference)
        {
            var reference = _conditions.Validate(tag, device, cached, allowSimulated);
            if (!reference.Ok)
                return ControlGuardDecision.Deny(ControlResultCodes.ReferenceUnavailable,
                    "参考值不可用（无有效读数或已过期），禁止下发：" + reference.Reason);
        }
        if (point is not null && !string.IsNullOrWhiteSpace(point.PermitExpression))
        {
            var (ok, why) = Evaluate(point.PermitExpression, allowSimulated);
            if (!ok)
                return ControlGuardDecision.Deny(ControlResultCodes.InterlockUnmet,
                    string.IsNullOrWhiteSpace(point.PermitMessage)
                        ? $"联锁/许可条件不满足：{why}"
                        : $"{point.PermitMessage}（{why}）");
        }
        if (point is not null && request.Text is null)
        {
            if (point.LimitMin is double min && request.Value < min
                || point.LimitMax is double max && request.Value > max)
                return ControlGuardDecision.Deny(ControlResultCodes.LimitExceeded,
                    $"目标值 {request.Value.ToString("0.###", CultureInfo.InvariantCulture)} 超出操作限幅 [{Format(point.LimitMin)}, {Format(point.LimitMax)}]");
            if (point.MaxStep is double step)
            {
                var current = ControlCommandService.UsableCurrentValue(cached, device);
                var currentCondition = _conditions.Validate(tag, device, cached, allowSimulated);
                if (current is not double nowValue || !currentCondition.Ok)
                    return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid,
                        currentCondition.Ok ? "当前值无效，无法校验变化率" : $"当前值无效，无法校验变化率：{currentCondition.Reason}");
                if (Math.Abs(request.Value - nowValue) > step + 1e-9)
                    return ControlGuardDecision.Deny(ControlResultCodes.RateExceeded,
                        $"单次变化 {Format(Math.Abs(request.Value - nowValue))} 超过限制 {Format(step)}（当前 {Format(nowValue)}）");
            }
        }

        var snapshot = point is null || string.IsNullOrWhiteSpace(point.PermitExpression)
            ? EmptyInterlockSnapshot(tag.Id, now)
            : CaptureInterlockSnapshot(point, allowSimulated, tag.Id, now);
        if (!request.SkipBusyCheck && await IsDeviceBusyAsync(runtime, request.DeviceId, request.TagId, request.CommandId, ct))
            return ControlGuardDecision.Deny(ControlResultCodes.DeviceBusy,
                $"设备 #{request.DeviceId} 正在执行其他控制命令或点动输出尚未释放");

        return ControlGuardDecision.Allow(descriptor, snapshot);
    }

    public override string ToString() => nameof(ControlExecutionGuard);

    private static ControlGuardDecision? ValidateValue(Tag tag, ControlExecutionRequest request)
    {
        if (request.Text is null)
        {
            if (tag.DataType == TagDataType.String)
                return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid, "字符串测点请使用文本写入");
            if (!CommandValuePolicy.TryGetRawValue(tag, request.Value, out _, out var error))
                return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid, error);
            return null;
        }
        if (tag.DataType != TagDataType.String)
            return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid, "测点不是字符串类型");
        if (request.Text.Length == 0)
            return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid, "文本不能为空");
        var bytes = Encoding.UTF8.GetByteCount(request.Text);
        if (bytes > tag.TextLength)
            return ControlGuardDecision.Deny(ControlResultCodes.ValueInvalid,
                $"文本为 {bytes} 字节，超过测点长度 {tag.TextLength} 字节");
        return null;
    }

    private async Task<ControlGuardDecision?> CheckEmergencyStopAsync(
        ConfigDbContext db, Device device, CancellationToken ct)
    {
        var candidates = await db.Tags.AsNoTracking()
            .Where(x => x.DeviceId == device.Id)
            .Select(x => new { x.Id, x.Name, x.Description })
            .ToListAsync(ct);
        foreach (var item in candidates.Where(x => LooksLikeEmergencyStop(x.Name, x.Description)))
        {
            var condition = _conditions.Validate(item.Id, device.SimulationEnabled);
            if (!condition.Ok)
                return ControlGuardDecision.Deny(ControlResultCodes.EmergencyStopUnknown,
                    $"急停状态无法判定（{condition.Reason}），拒绝执行控制");
            if (condition.Value is double value && Math.Abs(value) > 1e-9)
                return ControlGuardDecision.Deny(ControlResultCodes.EmergencyStop,
                    $"设备 {device.Name} 急停按钮处于动作状态（{item.Name}），禁止下发");
        }
        return null;
    }

    private static bool LooksLikeEmergencyStop(string? name, string? description)
    {
        var text = $"{name} {description}";
        if (text.Contains("急停", StringComparison.Ordinal)) return true;
        var lower = text.ToLowerInvariant();
        return lower.Contains("emergency stop", StringComparison.Ordinal)
            || lower.Contains("e-stop", StringComparison.Ordinal)
            || lower.Contains("estop", StringComparison.Ordinal);
    }

    private static (DeviceState State, bool Known, bool Online) ResolveDeviceState(CollectorDeviceStatus? status)
    {
        if (status is null) return (DeviceState.Created, false, false);
        var state = DeviceStateProjection.Resolve(status);
        return (state, true, status.Online && DeviceStateMachine.IsOnline(state));
    }

    private CollectorDeviceStatus? FindStatus(int deviceId)
    {
        if (_statuses is null) return null;
        IReadOnlyList<CollectorDeviceStatus> statuses;
        try { statuses = _statuses(); }
        catch { return null; }
        return statuses.FirstOrDefault(x => x.DeviceId == deviceId);
    }

    private bool HasAnyStatus()
    {
        if (_statuses is null) return false;
        try { return _statuses().Count > 0; }
        catch { return false; }
    }

    private static bool MatchesExpectedState(string expected, DeviceState state, DeviceControlMode mode)
    {
        var tokens = expected.Split(['|', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return true;
        foreach (var token in tokens)
        {
            if (token.Equals(state.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
            if (token.Equals(mode.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
            if (token.Equals("Online", StringComparison.OrdinalIgnoreCase) && DeviceStateMachine.IsOnline(state)) continue;
            return false;
        }
        return true;
    }

    private async Task<bool> IsDeviceBusyAsync(RuntimeDbContext runtime, int deviceId, int tagId, Guid commandId, CancellationToken ct)
    {
        if (await runtime.ControlCommands.AsNoTracking().AnyAsync(x =>
                x.Id != commandId && x.DeviceId == deviceId && x.Status == ControlCommandStatus.Executing, ct))
            return true;
        if (await runtime.LocalControlCommands.AsNoTracking().AnyAsync(x =>
                x.Id != commandId && x.DeviceId == deviceId && x.State == "Running", ct))
            return true;
        if (await runtime.GatewayCommands.AsNoTracking().AnyAsync(x =>
                x.Id != commandId && x.DeviceId == deviceId && x.State == "Authorized" && x.ResultJson == null, ct))
            return true;
        if (await runtime.MomentaryLeases.AsNoTracking().AnyAsync(x => x.TagId == tagId && x.Id != commandId, ct))
            return true;
        return false;
    }

    private async Task<(string DeviceState, string InterlockSnapshot)> CaptureContextCoreAsync(
        int deviceId, int tagId, ConfigDbContext db, RuntimeDbContext runtime, CancellationToken ct)
    {
        var mode = (await runtime.DeviceControlStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct))?.Mode ?? DeviceControlMode.Remote;
        var status = FindStatus(deviceId);
        var (state, _, _) = ResolveDeviceState(status);
        var descriptor = $"{state}|{mode}";
        var now = NowMs();
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct);
        var point = await db.ControlPoints.AsNoTracking().SingleOrDefaultAsync(x => x.TagId == tagId, ct);
        var snapshot = point is null || string.IsNullOrWhiteSpace(point.PermitExpression)
            ? EmptyInterlockSnapshot(tagId, now)
            : CaptureInterlockSnapshot(point, device?.SimulationEnabled == true, tagId, now);
        return (descriptor, snapshot);
    }

    private string CaptureInterlockSnapshot(ControlPoint point, bool allowSimulated, int tagId, long now)
    {
        var references = new List<object>();
        var satisfied = true;
        string? reason = null;
        try
        {
            var compiled = TagExpression.Compile(point.PermitExpression ?? "");
            foreach (var dependency in compiled.Dependencies)
            {
                var condition = _conditions.Validate(dependency, allowSimulated);
                var refTag = _config.TryGetTag(dependency, out var found) ? found : null;
                if (!condition.Ok)
                {
                    satisfied = false;
                    reason ??= condition.Reason;
                }
                references.Add(new
                {
                    tagId = dependency,
                    name = condition.TagName ?? refTag?.Name,
                    value = condition.Value is double v && double.IsFinite(v) ? v : (double?)null,
                    nonFinite = condition.Value is double raw && !double.IsFinite(raw),
                    quality = _cache.Get(dependency)?.Quality.ToString(),
                    timestamp = condition.DataTs,
                    simulated = _cache.Get(dependency)?.Simulated == true || (refTag?.DeviceId is int d && _config.TryGetDevice(d, out var dev) && dev.SimulationEnabled),
                    ok = condition.Ok,
                    reason = condition.Reason
                });
            }
            var (ok, why) = Evaluate(point.PermitExpression ?? "", allowSimulated);
            satisfied = satisfied && ok;
            if (!ok) reason ??= why;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            satisfied = false;
            reason = ex.Message;
        }
        return JsonSerializer.Serialize(new
        {
            tagId,
            expression = point.PermitExpression,
            permitMessage = point.PermitMessage,
            satisfied,
            reason,
            capturedAt = now,
            references
        }, SnapshotJson);
    }

    private static string EmptyInterlockSnapshot(int tagId, long now) =>
        JsonSerializer.Serialize(new { tagId, expression = (string?)null, satisfied = true, capturedAt = now, references = Array.Empty<object>() }, SnapshotJson);

    private (bool Ok, string Why) Evaluate(string expression, bool allowSimulated)
    {
        string? missing = null;
        try
        {
            var compiled = TagExpression.Compile(expression);
            var value = compiled.Evaluate(id =>
            {
                var result = _conditions.Validate(id, allowSimulated);
                if (result.Ok && result.Value is double number) return number;
                missing ??= result.Reason ?? $"条件引用的测点 #{id} 无有效值";
                return double.NaN;
            });
            if (missing is not null) return (false, missing);
            if (!double.IsFinite(value)) return (false, $"{expression} 结果无效");
            return value != 0 ? (true, "") : (false, $"{expression} 不成立");
        }
        catch (TagExpressionException ex) { return (false, missing ?? ex.Message); }
    }

    private static string Format(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "-";
}
