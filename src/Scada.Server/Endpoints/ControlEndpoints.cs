using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record ControlCheckRequest(int TagId, double Value);
public sealed record ControlTextCheckRequest(int TagId, string? Text);
public sealed record ControlPointRequest(bool RequireConfirm, bool RequireFreshReference, bool DualApproval, int ApprovalTimeoutSec, string? PermitExpression, string? PermitMessage,
    double? LimitMin, double? LimitMax, double? MaxStep, string? FeedbackExpression, int FeedbackTimeoutMs);
public sealed record DeviceModeRequest(DeviceControlMode Mode, string? Reason);
public sealed record LockoutRequest(int? DeviceId, int? TagId, ControlLockoutKind Kind, string? Reason);
public sealed record ReasonRequest(string? Reason);
public sealed record DecisionRequest(string? Comment);
public sealed record FieldCheckRequest(int StepIndex, string Resolution, string? Note);
public sealed record FieldCheckResponse(bool Ok, bool Recorded, string? Message = null);
public sealed record SequenceRequest(string Name, int AreaId, string? Description, bool DualApproval, List<ControlSequenceStep> Steps, long Revision = 0, int? UnitId = null);
public sealed record SequenceStartRequest(bool Confirmed, string? Challenge = null);

public sealed record ControlAuditItem(
    long Id, long Ts, string UserName, string Action, string Category, string? Result,
    int? AreaId, string? AreaName, string? TargetType, string? TargetId, string? OldValue, string? NewValue, string? Details);
public sealed record ControlAuditPage(int Total, int Page, int PageSize, IReadOnlyList<ControlAuditItem> Items);

// 现场操作控制：控制点策略、就地/远程、挂牌、双人复核、顺控。除 /sequences/validate（只校验不保存）外按区域授权并写审计。
public static class ControlEndpoints
{
    public static void MapControlEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/control").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        group.MapPost("/check", async (ControlCheckRequest request, HttpContext http, ControlCommandService commands, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId)) return Results.Forbid();
            var check = await commands.CheckAndGrantAsync(request.TagId, request.Value, Actor(http), ct);
            return check is null ? Results.NotFound() : Results.Ok(check);
        }).Produces<ControlCheck>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/check-text", async (ControlTextCheckRequest request, HttpContext http, ControlCommandService commands, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId)) return Results.Forbid();
            var check = await commands.CheckTextAndGrantAsync(request.TagId, request.Text ?? "", Actor(http), ct);
            return check is null ? Results.NotFound() : Results.Ok(check);
        }).Produces<ControlCheck>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();

        // ---- 控制点策略 ----
        group.MapGet("/points", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            return Results.Ok((await db.ControlPoints.AsNoTracking().OrderBy(x => x.TagId).ToListAsync(ct)).Where(x => access.CanTag(Permission.View, x.TagId)));
        });
        group.MapPut("/points/{tagId:int}", async (int tagId, ControlPointRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, IConfigSnapshot config, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).CanTag(Permission.Configure, tagId))
                return await Audit.ForbidAsync(http, $"配置控制策略：测点 #{tagId}", "无该测点区域的配置权限", "ControlPoint", tagId);
            await using var db = await factory.CreateDbContextAsync(ct);
            var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct);
            if (tag is null) return Results.NotFound();
            if (tag.Kind != TagKind.Physical || !tag.Writable) return EndpointHelpers.BadRequest("只有可写的采集测点可以配置控制策略");
            if (tag.DataType == TagDataType.String && (request.LimitMin is not null || request.LimitMax is not null || request.MaxStep is not null))
                return EndpointHelpers.BadRequest("字符串测点不支持数值限幅与变化率");
            if (request.LimitMin is double a && request.LimitMax is double b && a > b) return EndpointHelpers.BadRequest("限幅下限不能大于上限");
            if (request.MaxStep is double step && (!double.IsFinite(step) || step <= 0)) return EndpointHelpers.BadRequest("单次变化限制须为正数");
            if (request.ApprovalTimeoutSec is < 30 or > 3600) return EndpointHelpers.BadRequest("复核有效期须为 30～3600 秒");
            if (request.FeedbackTimeoutMs is < 100 or > 600_000) return EndpointHelpers.BadRequest("反馈超时须为 100～600000 毫秒");
            var ids = (await db.Tags.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            foreach (var (label, expr) in new[] { ("许可条件", request.PermitExpression), ("反馈条件", request.FeedbackExpression) })
                if (ControlCommandService.ValidateExpression(expr, ids.Contains) is string error) return EndpointHelpers.BadRequest($"{label}：{error}");
            var point = await db.ControlPoints.SingleOrDefaultAsync(x => x.TagId == tagId, ct);
            var before = point is null ? null : Copy(point);
            if (point is null) { point = new ControlPoint { TagId = tagId }; db.ControlPoints.Add(point); }
            point.RequireConfirm = request.RequireConfirm; point.RequireFreshReference = request.RequireFreshReference;
            point.DualApproval = request.DualApproval; point.ApprovalTimeoutSec = request.ApprovalTimeoutSec;
            point.PermitExpression = Blank(request.PermitExpression); point.PermitMessage = Blank(request.PermitMessage);
            point.LimitMin = request.LimitMin; point.LimitMax = request.LimitMax; point.MaxStep = request.MaxStep;
            point.FeedbackExpression = Blank(request.FeedbackExpression); point.FeedbackTimeoutMs = request.FeedbackTimeoutMs;
            point.UpdatedTs = ScadaTime.NowMs(); point.UpdatedBy = http.User.GetUserName();
            Audit.Enqueue(db, http, $"配置控制策略：{tag.Name}", "ControlPoint", tagId, before, Copy(point));
            await db.SaveChangesAsync(ct);
            return Results.Ok(point);
        }).MarkConfigurationWrite();
        group.MapDelete("/points/{tagId:int}", async (int tagId, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).CanTag(Permission.Configure, tagId))
                return await Audit.ForbidAsync(http, $"删除控制策略：测点 #{tagId}", "无该测点区域的配置权限", "ControlPoint", tagId);
            await using var db = await factory.CreateDbContextAsync(ct);
            var point = await db.ControlPoints.SingleOrDefaultAsync(x => x.TagId == tagId, ct);
            if (point is null) return Results.NotFound();
            db.ControlPoints.Remove(point);
            Audit.Enqueue(db, http, $"删除控制策略：测点 #{tagId}", "ControlPoint", tagId, Copy(point), null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).MarkConfigurationWrite();

        // ---- 就地/远程 ----
        group.MapGet("/modes", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            return Results.Ok((await runtime.DeviceControlStates.AsNoTracking().ToListAsync(ct)).Where(x => access.CanDevice(Permission.View, x.DeviceId)));
        });
        group.MapPut("/modes/{deviceId:int}", async (int deviceId, DeviceModeRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (!(await http.GetAccessAsync()).AllowsDevice(AccessResource.Device, AccessAction.Control, deviceId))
                return await Audit.ForbidAsync(http, $"切换就地/远程：设备 #{deviceId}", "无该设备区域的控制权限", "Device", deviceId);
            if (!Enum.IsDefined(request.Mode))
            {
                var modeOptions = string.Join("/", Enum.GetNames<DeviceControlMode>());
                return EndpointHelpers.BadRequest($"模式无效：{request.Mode}（可选 {modeOptions}）");
            }
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 200) return EndpointHelpers.BadRequest("请填写切换原因（最多 200 字）");
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct);
            if (device is null) return Results.NotFound();
            var state = await runtime.DeviceControlStates.SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct);
            var before = state?.Mode ?? DeviceControlMode.Remote;
            if (state is null) { state = new DeviceControlState { DeviceId = deviceId }; runtime.DeviceControlStates.Add(state); }
            state.Mode = request.Mode; state.Reason = request.Reason.Trim(); state.ChangedTs = ScadaTime.NowMs(); state.ChangedBy = http.User.GetUserName();
            runtime.OperationLogs.Add(Audit.Change(http, $"切换控制权：{device.Name} → {(request.Mode == DeviceControlMode.Local ? "就地" : "远程")}", "Device", deviceId,
                new { mode = before.ToString() }, new { mode = request.Mode.ToString(), reason = state.Reason }, reason: state.Reason));
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(state);
        }).RequireAuthorization(AccessPolicies.For(AccessResource.Device, AccessAction.Control)).RequireControlSession();

        // ---- 挂牌 ----
        group.MapGet("/lockouts", async (bool? all, int? before, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ControlLockouts.AsNoTracking();
            if (all != true) query = query.Where(x => x.RemovedTs == null);
            if (before is int cursor) query = query.Where(x => x.Id < cursor);
            // 先按当前用户能看的设备/测点收窄，再取最近 500。先截再按权限过滤时，别的区域的新挂牌会把本区域更早的挤掉。
            if (access.AreasWith(Permission.View) is { } areas)
            {
                var allowed = areas.ToArray();
                var deviceIds = access.Model.DeviceAreas.Where(pair => allowed.Contains(pair.Value)).Select(pair => pair.Key).ToArray();
                var tagIds = access.Model.TagAreas.Where(pair => pair.Value.All(area => allowed.Contains(area))).Select(pair => pair.Key).ToArray();
                if (deviceIds.Length == 0 && tagIds.Length == 0)
                {
                    EndpointHelpers.MarkPage(http, false, null);
                    return Results.Ok(Array.Empty<ControlLockout>());
                }
                if (deviceIds.Length == 0)
                    query = query.Where(x => x.DeviceId == null && x.TagId != null && tagIds.Contains(x.TagId.Value));
                else if (tagIds.Length == 0)
                    query = query.Where(x => x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value));
                else
                    query = query.Where(x => (x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value)) || (x.DeviceId == null && x.TagId != null && tagIds.Contains(x.TagId.Value)));
            }
            var rows = await query.OrderByDescending(x => x.Id).Take(501).ToListAsync(ct);
            var more = rows.Count > 500;
            if (more) rows.RemoveAt(rows.Count - 1);
            EndpointHelpers.MarkPage(http, more, rows.Count > 0 ? rows[^1].Id : null);
            return Results.Ok(rows);
        });
        group.MapPost("/lockouts", async (LockoutRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlLockoutCommandService lockouts, CancellationToken ct) =>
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
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/lockouts/{id:int}/remove", async (int id, ReasonRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlLockoutCommandService lockouts, CancellationToken ct) =>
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
        }).RequireControlSession();

        // ---- 双人复核 ----
        group.MapGet("/requests", async (string? status, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, CancellationToken ct) =>
        {
            await workflow.ExpireAsync(ct);
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ControlRequests.AsNoTracking();
            var filteredStatus = Enum.TryParse<ControlRequestStatus>(status, true, out var s);
            if (filteredStatus) query = query.Where(x => x.Status == s);
            // 先按能看的测点、顺控区域、配方区域收窄。先截再过滤时，别的区域的新请求会把本区域的挤掉。
            if (access.AreasWith(Permission.View) is { } areas)
            {
                var allowed = areas.ToArray();
                var tagIds = access.Model.TagAreas.Where(pair => pair.Value.All(area => allowed.Contains(area))).Select(pair => pair.Key).ToArray();
                var sequenceIds = await db.ControlSequences.AsNoTracking().Where(x => allowed.Contains(x.AreaId)).Select(x => x.Id).ToArrayAsync(ct);
                var visibleDownloads = runtime.RecipeDownloads.AsNoTracking().Where(x => allowed.Contains(x.AreaId)).Select(x => x.Id);
                IQueryable<ControlRequest>? visible = null;
                void Add(IQueryable<ControlRequest> part) => visible = visible is null ? part : visible.Concat(part);
                if (tagIds.Length > 0) Add(query.Where(x => x.TagId != null && tagIds.Contains(x.TagId.Value)));
                Add(query.Where(x => x.TagId == null && x.RecipeDownloadId != null && visibleDownloads.Contains(x.RecipeDownloadId.Value)));
                Add(query.Where(x => x.TagId == null && x.RecipeDownloadId == null && x.SequenceId != null && sequenceIds.Contains(x.SequenceId.Value)));
                query = visible ?? query.Where(x => false);
            }
            // 未指定状态时，待复核单独取出。否则本区域更新的已完成请求会把还没批的挤出最近 300 条。
            List<ControlRequest> list;
            if (filteredStatus)
                list = await query.OrderByDescending(x => x.RequestedTs).Take(300).ToListAsync(ct);
            else
            {
                var pending = await query.Where(x => x.Status == ControlRequestStatus.Pending).OrderByDescending(x => x.RequestedTs).Take(300).ToListAsync(ct);
                var rest = await query.Where(x => x.Status != ControlRequestStatus.Pending).OrderByDescending(x => x.RequestedTs).Take(300).ToListAsync(ct);
                list = pending.Concat(rest).OrderByDescending(x => x.RequestedTs).ToList();
            }
            var sequences = await db.ControlSequences.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            var downloadIds = list.Where(x => x.RecipeDownloadId is not null).Select(x => x.RecipeDownloadId!.Value).ToList();
            var downloads = await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var uid = http.User.GetUserId();
            bool Visible(ControlRequest x) => x.TagId is int t ? access.CanTag(Permission.View, t)
                : x.RecipeDownloadId is int d ? downloads.TryGetValue(d, out var dl) && access.Has(Permission.View, dl.AreaId)
                : sequences.TryGetValue(x.SequenceId ?? 0, out var q) && access.Has(Permission.View, q.AreaId);
            return Results.Ok(list.Where(Visible).Select(x => new
            {
                request = x, sequenceName = x.SequenceId is int q && sequences.TryGetValue(q, out var seq) ? seq.Name : null,
                recipe = x.RecipeDownloadId is int d && downloads.TryGetValue(d, out var dl) ? RecipeEndpoints.DownloadView(dl) : null, mine = x.RequestedByUserId == uid
            }));
        });
        group.MapPost("/requests/{id:guid}/approve", (Guid id, DecisionRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, CancellationToken ct) =>
            DecideAsync(id, true, request, http, factory, runtimeFactory, workflow, ct)).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/requests/{id:guid}/reject", (Guid id, DecisionRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, CancellationToken ct) =>
            DecideAsync(id, false, request, http, factory, runtimeFactory, workflow, ct)).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        // ---- 顺控 ----
        group.MapGet("/sequences", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            return Results.Ok((await db.ControlSequences.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct)).Where(x => access.Has(Permission.View, x.AreaId)).Select(View));
        });
        // 只校验不保存：图形编辑器据此在节点上标出错误（stepIds 为错误涉及的步骤）。
        group.MapPost("/sequences/validate", async (SequenceRequest request, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            if (request.Steps is null || request.Steps.Count is 0 or > SequenceGraph.MaxSteps) return Results.Ok(new { ok = false, message = $"步骤须为 1～{SequenceGraph.MaxSteps} 个", stepIds = Array.Empty<string>() });
            await using var db = await factory.CreateDbContextAsync(ct);
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            var steps = SequenceGraph.Normalize(request.Steps);
            var error = ValidateSteps(steps, tags);
            return Results.Ok(new { ok = error is null, message = error, stepIds = error is null ? [] : SequenceGraph.StepsInMessage(steps, error) });
        }).MarkReadOnlyQuery();
        group.MapPost("/sequences", (SequenceRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveSequenceAsync(null, request, http, factory, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapPut("/sequences/{id:int}", (int id, SequenceRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) => SaveSequenceAsync(id, request, http, factory, runtimeFactory, ct)).MarkConfigurationWrite();
        group.MapDelete("/sequences/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var sequence = await db.ControlSequences.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (sequence is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, sequence.AreaId)) return await Audit.ForbidAsync(http, $"删除顺控 {sequence.Name}", "无该区域的配置权限", "ControlSequence", id);
            if (await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == id && x.Status == ControlRunStatus.Running, ct)) return ApiProblem.Conflict("顺控正在运行");
            db.ControlSequences.Remove(sequence);
            Audit.Enqueue(db, http, $"删除顺控 {sequence.Name}", "ControlSequence", id, View(sequence), null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).MarkConfigurationWrite();
        group.MapPost("/sequences/{id:int}/check-start", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, BatchConfirmationStore confirmations, ControlWorkflowService workflow, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (sequence is null) return Results.NotFound();
            if (await CanRunAsync(http, sequence) is string denied) return await Audit.ForbidAsync(http, $"检查顺控 {sequence.Name}", denied, "ControlSequence", id);
            var preflight = await workflow.CheckStartAsync(sequence, Actor(http), ct);
            if (!preflight.Ok)
                return Results.Ok(new { ok = false, refusals = preflight.Refusals, revision = sequence.Revision, challenge = (string?)null, expiresTs = (long?)null });
            var grant = confirmations.Grant(Actor(http).UserId, "sequence", id, SequenceFingerprint(sequence));
            var runningInArea = await workflow.RunningInAreaAsync(sequence.AreaId, sequence.Id, ct);
            return Results.Ok(new
            {
                ok = true, refusals = Array.Empty<string>(), challenge = grant.Challenge, expiresTs = grant.ExpiresTs, revision = sequence.Revision,
                runningInArea = runningInArea.Select(x => new { x.Id, x.SequenceId, x.SequenceName, x.StartedBy, x.StartedTs })
            });
        }).RequireAuthorization(AccessPolicies.Control).MarkReadOnlyQuery();
        group.MapPost("/sequences/{id:int}/start", async (int id, SequenceStartRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, BatchConfirmationStore confirmations, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (sequence is null) return Results.NotFound();
            if (await CanRunAsync(http, sequence) is string denied) return await Audit.ForbidAsync(http, $"执行顺控 {sequence.Name}", denied, "ControlSequence", id);
            if (!request.Confirmed) return EndpointHelpers.BadRequest("执行顺控前须确认");
            if (!confirmations.TryConsume(Actor(http).UserId, "sequence", id, SequenceFingerprint(sequence), request.Challenge))
                return EndpointHelpers.BadRequest("执行顺控前须先调用检查接口并在确认框中确认");
            try
            {
                if (sequence.DualApproval)
                {
                    var pending = await workflow.RequestSequenceAsync(sequence, Actor(http), ct);
                    return Results.Ok(new { pending = true, approvalId = pending.Id, runId = (int?)null });
                }
                var run = await workflow.StartAsync(sequence, Actor(http), null, ct);
                return Results.Ok(new { pending = false, approvalId = (Guid?)null, runId = (int?)run.Id });
            }
            catch (ControlWorkflowException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code); }
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/runs", async (int? sequenceId, int? before, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.ControlSequenceRuns.AsNoTracking();
            if (sequenceId is int s) query = query.Where(x => x.SequenceId == s);
            if (access.AreasWith(Permission.View) is { } areas) { var allowed = areas.ToArray(); query = query.Where(x => allowed.Contains(x.AreaId)); }
            if (before is int cursor) query = query.Where(x => x.Id < cursor);
            var rows = await query.OrderByDescending(x => x.Id).Take(201).ToListAsync(ct);
            var more = rows.Count > 200;
            if (more) rows.RemoveAt(rows.Count - 1);
            EndpointHelpers.MarkPage(http, more, rows.Count > 0 ? rows[^1].Id : null);
            return Results.Ok(rows.Select(row => RunView(row)));
        });
        group.MapGet("/runs/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            return run is null || !(await http.GetAccessAsync()).Has(Permission.View, run.AreaId) ? Results.NotFound() : Results.Ok(RunView(run, includeDefinition: true, includePasses: true));
        });
        group.MapPost("/runs/{id:int}/abort", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (run is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, run.AreaId)) return await Audit.ForbidAsync(http, $"中止顺控运行 #{id}", "无该区域的控制权限", "ControlSequenceRun", id);
            return await workflow.AbortAsync(id, Actor(http), ct) ? Results.Accepted() : ApiProblem.Conflict("运行已结束");
        }).RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        // 现场核对：结果未知的步骤只能登记核对结论，绝不恢复运行/重发命令。必须有该区域控制权限。
        group.MapPost("/runs/{id:int}/field-check", async (int id, FieldCheckRequest request, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlFieldCheckService fieldChecks, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (run is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, run.AreaId))
                return await Audit.ForbidAsync(http, $"顺控现场核对 #{id}", "无该区域的控制权限", "ControlSequenceRun", id);
            var result = await fieldChecks.RecordAsync(id, request.StepIndex, request.Resolution, request.Note, http.User.GetUserId(), http.User.GetUserName(), ct);
            return result.Error switch
            {
                ControlFieldCheckError.None => Results.Ok(new { ok = true, recorded = true }),
                ControlFieldCheckError.InvalidRequest => EndpointHelpers.BadRequest(result.Message ?? "核对请求无效"),
                ControlFieldCheckError.RunNotFound or ControlFieldCheckError.StepNotFound => Results.NotFound(),
                ControlFieldCheckError.NotUncertain => ApiProblem.Conflict(result.Message ?? "该步骤不需要现场核对"),
                ControlFieldCheckError.AlreadyChecked => Results.Ok(new { ok = true, recorded = false, message = result.Message }),
                _ => throw new InvalidOperationException(result.Message ?? result.Error.ToString())
            };
        }).Produces<FieldCheckResponse>(StatusCodes.Status200OK)
            .RequireAuthorization(AccessPolicies.Control).RequireControlSession();

        // 操作许可审计：集中查询挂牌/摘牌、控制权切换、复核结果、顺控与写入审计，支持按区域与时间筛选。
        group.MapGet("/audit", async (
            string? from, string? to, int? areaId, string? category, string? keyword, int? page, int? pageSize,
            HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(7).TotalMilliseconds);
            var currentPage = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 50, 1, 1000);
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);

            IQueryable<OperationLog> query = runtime.OperationLogs.AsNoTracking().Where(x => x.Ts >= fromMs && x.Ts <= toMs);
            query = category?.Trim().ToLowerInvariant() switch
            {
                "lockout" => query.Where(x => x.TargetType == "ControlLockout"),
                "mode" => query.Where(x => x.TargetType == "Device" && x.Action.StartsWith("切换控制权")),
                "request" => query.Where(x => x.TargetType == "ControlRequest"
                    || (x.TargetType == "Control" && (x.Action.Contains("控制申请") || x.Action.Contains("控制复核") || x.Action.Contains("待双人复核")))),
                "sequence" => query.Where(x => x.TargetType == "ControlSequenceRun"),
                "control" => query.Where(x => x.TargetType == "Control" && !(x.Action.Contains("控制申请") || x.Action.Contains("控制复核") || x.Action.Contains("待双人复核"))),
                _ => query.Where(x => x.TargetType == "ControlLockout" || x.TargetType == "ControlRequest"
                    || (x.TargetType == "Device" && x.Action.StartsWith("切换控制权"))
                    || x.TargetType == "ControlSequenceRun" || x.TargetType == "Control")
            };
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var value = keyword.Trim();
                query = query.Where(x => x.UserName.Contains(value) || x.Action.Contains(value)
                    || x.Result.Contains(value) || (x.TargetId != null && x.TargetId.Contains(value)));
            }

            // 先取时间窗内最近一段候选，再按区域归属过滤；区域来自设备/测点/顺控/配方记录，不在日志行上重复存。
            var rows = await query.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id).Take(5000).ToListAsync(ct);
            var lockoutIds = rows.Where(x => x.TargetType == "ControlLockout")
                .Select(x => int.TryParse(x.TargetId, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
            var lockouts = await runtime.ControlLockouts.AsNoTracking().Where(x => lockoutIds.Contains(x.Id))
                .Select(x => new { x.Id, x.DeviceId, x.TagId }).ToDictionaryAsync(x => x.Id, ct);
            static Guid? GuidInText(string? text)
            {
                if (string.IsNullOrWhiteSpace(text)) return null;
                foreach (var token in text.Split([' ', '（', '）', '：', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
                    if (Guid.TryParse(token, out var id)) return id;
                return null;
            }
            var requestIds = rows.Where(x => x.TargetType == "ControlRequest" || x.TargetType == "Control")
                .Select(x => Guid.TryParse(x.TargetId, out var id) ? id : GuidInText(x.Result))
                .Where(id => id is not null && id != Guid.Empty).Select(id => id!.Value).Distinct().ToList();
            var requests = await runtime.ControlRequests.AsNoTracking().Where(x => requestIds.Contains(x.Id))
                .Select(x => new { x.Id, x.TagId, x.SequenceId, x.RecipeDownloadId }).ToDictionaryAsync(x => x.Id, ct);
            var downloadIds = requests.Values.Where(x => x.RecipeDownloadId != null).Select(x => x.RecipeDownloadId!.Value).Distinct().ToList();
            var downloads = await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id))
                .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
            var sequenceIds = requests.Values.Where(x => x.SequenceId != null).Select(x => x.SequenceId!.Value).Distinct().ToList();
            var sequences = await db.ControlSequences.AsNoTracking().Where(x => sequenceIds.Contains(x.Id))
                .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
            var runIds = rows.Where(x => x.TargetType == "ControlSequenceRun")
                .Select(x => int.TryParse(x.TargetId, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
            var runs = await runtime.ControlSequenceRuns.AsNoTracking().Where(x => runIds.Contains(x.Id))
                .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
            var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

            int? AreaOf(OperationLog row)
            {
                switch (row.TargetType)
                {
                    case "Device":
                        return int.TryParse(row.TargetId, out var deviceId) && access.Model.DeviceAreas.TryGetValue(deviceId, out var deviceArea) ? deviceArea : null;
                    case "ControlLockout":
                        if (int.TryParse(row.TargetId, out var lockoutId) && lockouts.TryGetValue(lockoutId, out var lockout))
                        {
                            if (lockout.DeviceId is int lockoutDevice && access.Model.DeviceAreas.TryGetValue(lockoutDevice, out var lockoutArea)) return lockoutArea;
                            if (lockout.TagId is int lockoutTag) return access.Model.AreasOfTag(lockoutTag).FirstOrDefault();
                        }
                        return null;
                    case "ControlRequest":
                        if (Guid.TryParse(row.TargetId, out var requestId) && requests.TryGetValue(requestId, out var request))
                        {
                            if (request.TagId is int requestTag) return access.Model.AreasOfTag(requestTag).FirstOrDefault();
                            if (request.SequenceId is int requestSequence && sequences.TryGetValue(requestSequence, out var sequence)) return sequence.AreaId;
                            if (request.RecipeDownloadId is int requestDownload && downloads.TryGetValue(requestDownload, out var download)) return download.AreaId;
                        }
                        return null;
                    case "ControlSequenceRun":
                        return int.TryParse(row.TargetId, out var runId) && runs.TryGetValue(runId, out var run) ? run.AreaId : null;
                    case "Control":
                        if (row.TagId is int tagId) return access.Model.AreasOfTag(tagId).FirstOrDefault();
                        if (GuidInText(row.Result) is Guid requestRef && requests.TryGetValue(requestRef, out var controlRequest))
                        {
                            if (controlRequest.TagId is int requestTag) return access.Model.AreasOfTag(requestTag).FirstOrDefault();
                            if (controlRequest.SequenceId is int requestSequence && sequences.TryGetValue(requestSequence, out var requestSeq)) return requestSeq.AreaId;
                            if (controlRequest.RecipeDownloadId is int requestDownload && downloads.TryGetValue(requestDownload, out var requestDownloadRow)) return requestDownloadRow.AreaId;
                        }
                        return int.TryParse(row.TargetId, out var controlTag) ? access.Model.AreasOfTag(controlTag).FirstOrDefault() : null;
                    default:
                        return null;
                }
            }

            string CategoryOf(OperationLog row) => row.TargetType switch
            {
                "ControlLockout" => "lockout",
                "Device" => "mode",
                "ControlRequest" => "request",
                "ControlSequenceRun" => "sequence",
                "Control" when row.Action.Contains("控制申请") || row.Action.Contains("控制复核") || row.Action.Contains("待双人复核") => "request",
                "Control" => "control",
                _ => "other"
            };

            var allowedAreas = access.AreasWith(Permission.View);
            var visible = new List<OperationLog>();
            foreach (var row in rows)
            {
                var rowArea = AreaOf(row);
                if (areaId is int filterArea && rowArea != filterArea) continue;
                if (allowedAreas is not null && (rowArea is null || !allowedAreas.Contains(rowArea.Value))) continue;
                visible.Add(row);
            }
            var total = visible.Count;
            var items = visible.Skip((currentPage - 1) * size).Take(size).Select(row =>
            {
                var rowArea = AreaOf(row);
                return new ControlAuditItem(row.Id, row.Ts, row.UserName, row.Action, CategoryOf(row), row.Result,
                    rowArea, rowArea is int id && areaNames.TryGetValue(id, out var name) ? name : null,
                    row.TargetType, row.TargetId, row.OldValue, row.NewValue, row.Details);
            }).ToList();
            return Results.Ok(new ControlAuditPage(total, currentPage, size, items));
        }).Produces<ControlAuditPage>(200).MarkReadOnlyQuery();

        group.MapGet("/external-writes", async (
            int? take, HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            IConfigSnapshot config, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var limit = Math.Clamp(take ?? 20, 1, 50);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var rows = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.TargetType == "Control" && x.Result.StartsWith("成功"))
                .OrderByDescending(x => x.Ts)
                .Take(400)
                .ToListAsync(ct);
            var items = new List<object>();
            foreach (var row in rows)
            {
                if (!TryReadExternalWrite(row.Details, out var origin, out var source)) continue;
                var tagId = row.TagId ?? (int.TryParse(row.TargetId, out var parsed) ? parsed : 0);
                if (tagId <= 0 || !access.CanTag(Permission.View, tagId)) continue;
                var tagName = config.TryGetTag(tagId, out var tag) ? tag.Name : $"#{tagId}";
                items.Add(new
                {
                    row.Id, row.Ts, tagId, tagName, row.UserName, row.Action, row.Result,
                    row.OldValue, row.NewValue, origin, source
                });
                if (items.Count >= limit) break;
            }
            return Results.Ok(items);
        });

        group.MapGet("/momentary-leases", async (
            HttpContext http, MomentaryControlService momentary, IConfigSnapshot config, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var rows = await momentary.ListPersistedAsync(ct);
            var items = new List<object>();
            foreach (var row in rows)
            {
                if (!access.CanTag(Permission.View, row.TagId)) continue;
                var tagName = config.TryGetTag(row.TagId, out var tag) ? tag.Name : $"#{row.TagId}";
                items.Add(new
                {
                    id = row.Id,
                    tagId = row.TagId,
                    tagName,
                    deviceId = row.DeviceId,
                    releaseValue = row.ReleaseValue,
                    source = row.Source,
                    userName = row.UserName,
                    kind = row.Kind.ToString(),
                    state = row.State.ToString(),
                    createdTs = row.CreatedTs,
                    expiresTs = row.ExpiresTs,
                    releaseRetrying = row.ReleaseRetrying,
                    persistenceOk = row.PersistenceState == MomentaryLeasePersistenceState.Persisted,
                    persistenceState = row.PersistenceState.ToString(),
                    persistenceError = row.PersistenceError
                });
            }
            return Results.Ok(items);
        });
    }

    public static ControlActor Actor(HttpContext http) => new(http.User.GetUserId(), http.User.GetUserName());

    private static bool TryReadExternalWrite(string? details, out string origin, out string? source)
    {
        origin = "";
        source = null;
        if (string.IsNullOrWhiteSpace(details)) return false;
        try
        {
            using var doc = JsonDocument.Parse(details);
            origin = doc.RootElement.TryGetProperty("origin", out var o) ? o.GetString() ?? "" : "";
            source = doc.RootElement.TryGetProperty("source", out var s) ? s.GetString() : null;
        }
        catch (JsonException) { return false; }
        if (string.Equals(origin, "External", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(source) && (source.StartsWith("外部", StringComparison.Ordinal) || source.Contains("MCP", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }


    private static string SequenceFingerprint(ControlSequence sequence) => BatchConfirmationStore.Fingerprint(
        sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Revision.ToString(CultureInfo.InvariantCulture),
        sequence.AreaId.ToString(CultureInfo.InvariantCulture), sequence.DualApproval ? "1" : "0",
        sequence.Name, sequence.Description, sequence.StepsJson);

    public static async Task<string?> CanRunAsync(HttpContext http, ControlSequence sequence)
    {
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Control, sequence.AreaId)) return "无该顺控所在区域的控制权限";
        var missing = ControlWorkflowService.Steps(sequence).Where(x => x.TagId is not null).Select(x => x.TagId!.Value).Distinct().FirstOrDefault(t => !access.CanTag(Permission.Control, t));
        return missing != 0 ? $"无步骤测点 #{missing} 所在区域的控制权限" : null;
    }

    private static async Task<IResult> DecideAsync(Guid id, bool approve, DecisionRequest body, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlWorkflowService workflow, CancellationToken ct)
    {
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var request = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (request is null) return Results.NotFound();
            var access = await http.GetAccessAsync();
            string? denied = null;
            if (request.TagId is int tag && !access.CanTag(Permission.Control, tag)) denied = "无该测点区域的控制权限";
            if (request.RecipeDownloadId is int did && await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == did, ct) is { } download
                && await db.RecipeTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == download.TemplateId, ct) is { } template
                && await RecipeEndpoints.CanDownloadAsync(http, template) is string recipeDenied) denied = recipeDenied;
            if (request.SequenceId is int sid && await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid, ct) is { } sequence && await CanRunAsync(http, sequence) is string why) denied = why;
            if (denied is not null) return await Audit.ForbidAsync(http, $"{(approve ? "批准" : "驳回")}控制申请 {id}", denied, "ControlRequest", id);
        }
        try
        {
            var (request, result, run) = await workflow.DecideAsync(id, approve, Actor(http), body.Comment, ct);
            return Results.Ok(new { request, result, runId = run?.Id });
        }
        catch (ControlWorkflowException ex)
        {
            if (ex.Status == 403) return await Audit.ForbidAsync(http, $"批准控制申请 {id}", ex.Message, "ControlRequest", id);
            return ApiProblem.FromStatus(ex.Status, ex.Message, code: ex.Code);
        }
    }

    private static async Task<IResult> SaveSequenceAsync(int? id, SequenceRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return EndpointHelpers.BadRequest("名称须为 1～100 个字符");
        if (request.Steps is null || request.Steps.Count is 0 or > SequenceGraph.MaxSteps) return EndpointHelpers.BadRequest($"步骤须为 1～{SequenceGraph.MaxSteps} 个");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        if (!await db.Areas.AnyAsync(x => x.Id == request.AreaId, ct)) return EndpointHelpers.BadRequest("区域不存在");
        var existing = id is int sid ? await db.ControlSequences.SingleOrDefaultAsync(x => x.Id == sid, ct) : null;
        if (id is not null && existing is null) return Results.NotFound();
        var action = existing is null ? $"新建顺控 {name}" : $"修改顺控 {existing.Name}";
        if (!access.Has(Permission.Configure, request.AreaId) || existing is not null && !access.Has(Permission.Configure, existing.AreaId))
            return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "ControlSequence", id);
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var steps = SequenceGraph.Normalize(request.Steps);
        var deniedTag = steps.Where(x => x.TagId is not null).Select(x => x.TagId!.Value).FirstOrDefault(t => tags.ContainsKey(t) && !access.CanTag(Permission.Configure, t));
        if (deniedTag != 0) return await Audit.ForbidAsync(http, action, $"步骤测点 #{deniedTag} 不在可配置区域", "ControlSequence", id);
        if (ValidateSteps(steps, tags) is string stepError) return EndpointHelpers.BadRequest(stepError);
        if (await db.ControlSequences.AnyAsync(x => x.Name == name && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("名称已存在");
        var before = existing is null ? null : View(existing);
        var sequence = existing ?? db.ControlSequences.Add(new ControlSequence()).Entity;
        if (existing is not null)
        {
            if (existing.Revision != request.Revision) return ApiProblem.Conflict("顺控已被他人修改，请刷新");
            if (await runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == existing.Id && x.Status == ControlRunStatus.Running, ct)) return ApiProblem.Conflict("顺控正在运行，不能修改");
            sequence.Revision++;
        }
        var (_, unitError) = await ProcessUnitRules.LoadBoundAsync(db, request.UnitId, request.AreaId, ct);
        if (unitError is not null) return EndpointHelpers.BadRequest(unitError);
        sequence.Name = name; sequence.AreaId = request.AreaId; sequence.UnitId = request.UnitId is > 0 ? request.UnitId : null; sequence.Description = Blank(request.Description); sequence.DualApproval = request.DualApproval;
        sequence.StepsJson = JsonSerializer.Serialize(steps, ControlWorkflowService.Json); sequence.UpdatedTs = ScadaTime.NowMs(); sequence.UpdatedBy = http.User.GetUserName();
        var auditAfter = View(sequence);
        Audit.Enqueue(db, http, action, "ControlSequence", existing is null ? null : sequence.Id, before, auditAfter,
            lateTargetId: existing is null ? () => sequence.Id : null);
        await db.SaveChangesAsync(ct);
        var after = View(sequence);
        return existing is null ? Results.Created($"/api/control/sequences/{sequence.Id}", after) : Results.Ok(after);
    }

    // 顺控步骤图校验（接口与工程导入共用）。
    public static string? ValidateSteps(IReadOnlyList<ControlSequenceStep> steps, IReadOnlyDictionary<int, Tag> tags) =>
        SequenceGraph.Validate(steps, expr => ControlCommandService.ValidateExpression(expr, tags.ContainsKey), step =>
        {
            if (!tags.TryGetValue(step.TagId!.Value, out var tag) || tag.Kind != TagKind.Physical || !tag.Writable) return "测点不存在或不可写";
            return CommandValuePolicy.TryGetRawValue(tag, step.Value, out _, out var error) ? null : error;
        });

    private static object View(ControlSequence x) => new { x.Id, x.Name, x.AreaId, x.UnitId, x.Description, x.DualApproval, x.Revision, x.UpdatedTs, x.UpdatedBy, steps = ControlWorkflowService.Steps(x) };
    // 列表不带定义快照：顺控页按秒轮询，一次最多 200 条，整图放进列表会把轮询撑大。打开流程图时走单条接口。
    // 列表接口每 1 秒被轮询一次，每次最多 200 条运行；历史明细只给详情接口，避免列表响应随循环次数膨胀。
    private static object RunView(ControlSequenceRun x, bool includeDefinition = false, bool includePasses = false)
    {
        var steps = ReadSteps(x.StepsJson);
        if (!includePasses)
            foreach (var step in steps) { step.Recent = []; step.Events = []; }
        var handoff = new
        {
            needsFieldCheck = steps.Any(s => s.NeedsFieldCheck && s.FieldCheckBy is null),
            stoppedAt = steps.Where(s => s.NeedsFieldCheck && s.FieldCheckBy is null).Select(s => new { s.Index, s.StepId, s.Name, s.Status, s.Message, s.ContinueAuthority }).ToList(),
            confirmedActions = steps.Where(s => s.Status == "done" && s.Events.Any(e => e.Kind == "command" && e.CommandId is not null))
                .Select(s => new { s.Index, s.StepId, s.Name, commandIds = s.Events.Where(e => e.Kind == "command" && e.CommandId is not null).Select(e => e.CommandId!.Value.ToString("D")).ToList() }).ToList(),
            responsibilityBoundary = ControlWorkflowService.ResponsibilityBoundary
        };
        if (!includeDefinition)
            return new { x.Id, x.SequenceId, x.SequenceName, x.AreaId, status = x.Status.ToString(), x.StartedTs, x.EndedTs, x.StartedBy, x.ApprovedBy, x.Message, x.ErrorCode, x.CorrelationId, steps, handoff };
        return new { x.Id, x.SequenceId, x.SequenceName, x.AreaId, status = x.Status.ToString(), x.StartedTs, x.EndedTs, x.StartedBy, x.ApprovedBy, x.Message, x.ErrorCode, x.CorrelationId, steps, definition = DefinitionOf(x), handoff };
    }

    // StepsJson 来自历史运行，可能为空或损坏：单条坏数据不能让整个运行列表 500，也不能让前端拿到 null。
    private static List<ControlStepResult> ReadSteps(string json)
    {
        try { return JsonSerializer.Deserialize<List<ControlStepResult>>(json, ControlWorkflowService.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<ControlSequenceStep>? DefinitionOf(ControlSequenceRun x)
    {
        if (string.IsNullOrWhiteSpace(x.DefinitionJson)) return null;
        try { return JsonSerializer.Deserialize<List<ControlSequenceStep>>(x.DefinitionJson, ControlWorkflowService.Json); }
        catch (JsonException) { return null; }
    }
    private static ControlPoint Copy(ControlPoint p) => new()
    {
        Id = p.Id, TagId = p.TagId, RequireConfirm = p.RequireConfirm, RequireFreshReference = p.RequireFreshReference, DualApproval = p.DualApproval,
        ApprovalTimeoutSec = p.ApprovalTimeoutSec, PermitExpression = p.PermitExpression,
        PermitMessage = p.PermitMessage, LimitMin = p.LimitMin, LimitMax = p.LimitMax, MaxStep = p.MaxStep, FeedbackExpression = p.FeedbackExpression, FeedbackTimeoutMs = p.FeedbackTimeoutMs
    };
    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
