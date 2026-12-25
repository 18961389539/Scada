using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Mappers;
using Scada.Server.Control.Policies;
using Scada.Server.Control.Queries;
using Scada.Server.Control.Validators;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Control.Commands;

public static class ControlSetupCommands
{
    public static async Task<IResult> SavePointAsync(int tagId, ControlPointRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IConfigSnapshot config, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        if (!access.CanTag(Permission.Configure, tagId))
            return await Audit.ForbidAsync(http, $"配置控制策略：测点 #{tagId}", "无该测点区域的配置权限", "ControlPoint", tagId);
        await using var db = await factory.CreateDbContextAsync(ct);
        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct);
        if (tag is null) return Results.NotFound();
        var ids = (await db.Tags.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        if (ControlRules.ValidatePointRequest(request, tag, ids.Contains) is { } error) return EndpointHelpers.BadRequest(error);
        var point = await db.ControlPoints.SingleOrDefaultAsync(x => x.TagId == tagId, ct);
        var before = point is null ? null : ControlMapper.Copy(point);
        if (point is null) { point = new ControlPoint { TagId = tagId }; db.ControlPoints.Add(point); }
        point.RequireConfirm = request.RequireConfirm; point.RequireFreshReference = request.RequireFreshReference;
        point.DualApproval = request.DualApproval; point.ApprovalTimeoutSec = request.ApprovalTimeoutSec;
        point.PermitExpression = Blank(request.PermitExpression); point.PermitMessage = Blank(request.PermitMessage);
        point.LimitMin = request.LimitMin; point.LimitMax = request.LimitMax; point.MaxStep = request.MaxStep;
        point.FeedbackExpression = Blank(request.FeedbackExpression); point.FeedbackTimeoutMs = request.FeedbackTimeoutMs;
        point.UpdatedTs = ScadaTime.NowMs(); point.UpdatedBy = http.User.GetUserName();
        Audit.Enqueue(db, http, $"配置控制策略：{tag.Name}", "ControlPoint", tagId, before, ControlMapper.Copy(point));
        await db.SaveChangesAsync(ct);
        return Results.Ok(point);
    }

    public static async Task<IResult> DeletePointAsync(int tagId, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).CanTag(Permission.Configure, tagId))
            return await Audit.ForbidAsync(http, $"删除控制策略：测点 #{tagId}", "无该测点区域的配置权限", "ControlPoint", tagId);
        await using var db = await factory.CreateDbContextAsync(ct);
        var point = await db.ControlPoints.SingleOrDefaultAsync(x => x.TagId == tagId, ct);
        if (point is null) return Results.NotFound();
        db.ControlPoints.Remove(point);
        Audit.Enqueue(db, http, $"删除控制策略：测点 #{tagId}", "ControlPoint", tagId, ControlMapper.Copy(point), null);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    public static async Task<IResult> SetModeAsync(int deviceId, DeviceModeRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        if (!access.AllowsDevice(AccessResource.Device, AccessAction.Control, deviceId))
            return await Audit.ForbidAsync(http, $"切换就地/远程：设备 #{deviceId}", "无该设备区域的控制权限", "Device", deviceId);
        if (ControlRules.ValidateModeRequest(request.Mode, request.Reason) is { } modeError)
            return EndpointHelpers.BadRequest(modeError);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct);
        if (device is null) return Results.NotFound();
        var state = await runtime.DeviceControlStates.SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct);
        var before = state?.Mode ?? DeviceControlMode.Remote;
        if (state is null) { state = new DeviceControlState { DeviceId = deviceId }; runtime.DeviceControlStates.Add(state); }
        state.Mode = request.Mode; state.Reason = request.Reason!.Trim(); state.ChangedTs = ScadaTime.NowMs(); state.ChangedBy = http.User.GetUserName();
        runtime.OperationLogs.Add(Audit.Change(http, $"切换控制权：{device.Name} → {(request.Mode == DeviceControlMode.Local ? "就地" : "远程")}", "Device", deviceId,
            new { mode = before.ToString() }, new { mode = request.Mode.ToString(), reason = state.Reason }, reason: state.Reason));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        return Results.Ok(state);
    }

    public static async Task<IResult> PlaceLockoutAsync(LockoutRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlLockoutCommandService lockouts, CancellationToken ct)
    {
        if ((request.DeviceId is null) == (request.TagId is null)) return EndpointHelpers.BadRequest(ControlLockoutCommandService.InvalidTargetMessage);
        if (!Enum.IsDefined(request.Kind)) return EndpointHelpers.BadRequest(ControlLockoutCommandService.InvalidKindMessage(request.Kind));
        var trimmed = request.Reason?.Trim() ?? "";
        if (trimmed.Length is 0 or > ControlLockoutCommandService.ReasonMaxLength) return EndpointHelpers.BadRequest(ControlLockoutCommandService.PlaceReasonMessage);
        var access = await http.GetAccessAsync();
        // 权限仍在存在性之前检查：区域用户对不存在的目标继续得到 403，而不是 404。
        if ((request.DeviceId is null) != (request.TagId is null))
        {
            var allowed = request.DeviceId is int d ? access.CanDevice(Permission.Control, d) : access.CanTag(Permission.Control, request.TagId!.Value);
            var target = request.DeviceId is int dd ? $"设备 #{dd}" : $"测点 #{request.TagId}";
            if (!allowed) return await Audit.ForbidAsync(http, $"挂牌：{target}", "无该区域的控制权限", "ControlLockout");
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var result = await lockouts.PlaceAsync(db, runtime, request.DeviceId, request.TagId, request.Kind, request.Reason,
            new ControlLockoutActor(http.User.GetUserId(), http.User.GetUserName()), ControlLockoutPolicy.Rest(), ct);
        return result.Error switch
        {
            ControlLockoutCommandError.None => Results.Created($"/api/control/lockouts/{result.Lockout!.Id}", result.Lockout),
            ControlLockoutCommandError.InvalidTarget => EndpointHelpers.BadRequest(ControlLockoutCommandService.InvalidTargetMessage),
            ControlLockoutCommandError.InvalidKind => EndpointHelpers.BadRequest(ControlLockoutCommandService.InvalidKindMessage(request.Kind)),
            ControlLockoutCommandError.InvalidReason => EndpointHelpers.BadRequest(result.Message!),
            ControlLockoutCommandError.TargetNotFound => Results.NotFound(),
            _ => throw new InvalidOperationException(result.Message ?? result.Error.ToString())
        };
    }

    public static async Task<IResult> RemoveLockoutAsync(int id, ReasonRequest request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlLockoutCommandService lockouts, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var policy = ControlLockoutPolicy.Rest();
        policy.CanControl = (deviceId, tagId) => deviceId is int d ? access.CanDevice(Permission.Control, d) : access.CanTag(Permission.Control, tagId!.Value);
        policy.CanConfigure = (deviceId, tagId) => deviceId is int d ? access.CanDevice(Permission.Configure, d) : access.CanTag(Permission.Configure, tagId!.Value);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var result = await lockouts.RemoveAsync(runtime, id, request.Reason,
            new ControlLockoutActor(http.User.GetUserId(), http.User.GetUserName()), policy, ct);
        return result.Error switch
        {
            ControlLockoutCommandError.None => Results.Ok(result.Lockout),
            ControlLockoutCommandError.InvalidReason => EndpointHelpers.BadRequest(result.Message!),
            ControlLockoutCommandError.LockoutNotFound => Results.NotFound(),
            ControlLockoutCommandError.AlreadyRemoved => ApiProblem.Conflict(ControlLockoutCommandService.AlreadyRemovedMessage),
            ControlLockoutCommandError.Forbidden or ControlLockoutCommandError.PolicyDenied =>
                await Audit.ForbidAsync(http, $"摘牌 #{id}", result.Message ?? ControlLockoutCommandService.OwnerOrAdminMessage, "ControlLockout", id),
            _ => throw new InvalidOperationException(result.Message ?? result.Error.ToString())
        };
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
