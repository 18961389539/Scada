using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Acquisition;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Control;
using Scada.Server.Endpoints;
using Scada.Server.Services;
using static Scada.Server.Mcp.McpActors;
using static Scada.Server.Mcp.McpAuditLog;
using static Scada.Server.Mcp.McpText;

namespace Scada.Server.Mcp;

// 写操作仍以 mcp:lan 留审计，双人复核继续拒绝（没有交互式登录用户）。
// 区域边界来自 Mcp:ControlUser：未配置、账号不存在，或该用户没有目标区域权限时，写操作不执行。
[McpServerToolType]
public sealed class McpControlTools(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    AlarmService alarms,
    AlarmShelfService alarmShelf,
    IOptions<ScadaSettings> settings,
    IOptions<McpOptions> mcpOptions,
    AccessModelProvider accessModel,
    ControlCommandService commands,
    ControlLockoutCommandService lockouts,
    ControlWorkflowService workflow,
    RecipeService recipes,
    ICollectorDiagnostics diagnostics,
    McpIdempotency idempotency,
    IDeviceAcquisitionPaths? paths = null)
{
    private readonly IDeviceAcquisitionPaths _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance;

    private const string AreaDenied = "MCP control user has no permission for this area.";

    private async Task<AccessContext> ControlAccessAsync(CancellationToken ct)
    {
        var name = mcpOptions.Value.ControlUser?.Trim();
        if (string.IsNullOrEmpty(name))
            throw new McpToolException(McpErrorCodes.InvalidArgument, "Mcp:ControlUser is required when control writes are enabled.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.UserName == name, ct);
        if (user is null || !user.Enabled)
            throw new McpToolException(McpErrorCodes.InvalidArgument, "MCP control user does not exist or is disabled.");
        return await accessModel.ForUserAsync(user.Id, ct);
    }
    [McpServerTool(Name = "acknowledge_alarm", ReadOnly = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Acknowledge one alarm as mcp:lan, optionally appending a note (max 1000 characters). Acknowledging twice only appends the note and keeps the first acknowledgement. Does not clear, shelve or suppress the alarm. Returns success=false when the alarm does not exist or the note is invalid.")]
    public async Task<McpAlarmAck> AcknowledgeAlarm(int alarmId, CancellationToken cancellationToken,
        [Description("Optional note, at most 1000 characters.")] string? note = null)
    {
        if (alarmId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "alarmId must be positive.");
        note = OptionalText(note, 1000, "note");
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken))
        {
            var existing = await runtime.AlarmEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == alarmId, cancellationToken)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
            if (!EndpointHelpers.CanAlarm(await ControlAccessAsync(cancellationToken), Permission.AckAlarm, existing))
                return new(alarmId, false, AreaDenied, null, null, ScadaTime.NowMs());
        }
        var alarm = await alarms.AckAsync(alarmId, McpActorName, note, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
        return new(alarm.Id, true, "Acknowledged.", alarm.AckUser, alarm.AckTs, ScadaTime.NowMs());
    }

    [McpServerTool(Name = "annotate_alarm", ReadOnly = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Append one note (1-1000 characters) to an alarm timeline as mcp:lan without changing its acknowledgement or alarm state.")]
    public async Task<McpAlarmNote> AnnotateAlarm(int alarmId, string note, CancellationToken cancellationToken)
    {
        if (alarmId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "alarmId must be positive.");
        var text = RequiredText(note, 1000, "note");
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken))
        {
            var existing = await runtime.AlarmEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == alarmId, cancellationToken)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
            if (!EndpointHelpers.CanAlarm(await ControlAccessAsync(cancellationToken), Permission.AckAlarm, existing))
                throw new McpToolException(McpErrorCodes.Unsupported, AreaDenied);
        }
        var activity = await alarms.AddNoteAsync(alarmId, McpActorName, text, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
        return new(alarmId, activity.Id, activity.Ts, ScadaTime.NowMs());
    }

    [McpServerTool(Name = "shelve_alarm_rule", ReadOnly = false, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Temporarily shelve one alarm rule as mcp:lan for 1 to AlarmShelveMaxMinutes minutes with a required reason. Shelved alarms are still recorded but not announced or forwarded; the shelf expires automatically. Not available for rules that do not exist.")]
    public async Task<McpAlarmShelf> ShelveAlarmRule(int ruleId, int minutes, string reason, CancellationToken cancellationToken)
    {
        if (ruleId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "ruleId must be positive.");
        var text = RequiredText(reason, 500, "reason");
        var max = Math.Max(settings.Value.AlarmShelveMaxMinutes, 1);
        if (minutes < 1 || minutes > max)
            throw new McpToolException(McpErrorCodes.InvalidArgument, $"minutes must be between 1 and {max}.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var rule = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        if (!(await ControlAccessAsync(cancellationToken)).CanTag(Permission.AckAlarm, rule.TagId))
            return new(ruleId, false, AreaDenied, null, null, null, ScadaTime.NowMs());
        var result = await alarmShelf.ShelveAsync(ruleId, minutes, text, McpActorName, max, cancellationToken);
        if (!result.Success || result.Shelve is null)
            return new(ruleId, false, result.Error ?? "Shelving failed.", null, null, null, ScadaTime.NowMs());
        return new(ruleId, true, "Shelved.", result.Shelve.Id, result.Shelve.StartTs, result.Shelve.UntilTs, ScadaTime.NowMs());
    }

    [McpServerTool(Name = "unshelve_alarm_rule", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Remove an active shelf from one alarm rule as mcp:lan. Active unacknowledged alarms that were shelved are re-announced. Returns success=false when the rule does not exist or is not shelved.")]
    public async Task<McpAlarmShelf> UnshelveAlarmRule(int ruleId, CancellationToken cancellationToken,
        [Description("Optional note recorded on affected alarms, at most 500 characters.")] string? reason = null)
    {
        if (ruleId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "ruleId must be positive.");
        var note = OptionalText(reason, 500, "reason") ?? "MCP 手动解除暂挂";
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var rule = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        if (!(await ControlAccessAsync(cancellationToken)).CanTag(Permission.AckAlarm, rule.TagId))
            return new(ruleId, false, AreaDenied, null, null, null, ScadaTime.NowMs());
        var ok = await alarmShelf.UnshelveAsync(ruleId, McpActorName, note, cancellationToken);
        return new(ruleId, ok, ok ? "Unshelved." : "Rule is not shelved.", null, null, null, ScadaTime.NowMs());
    }

    [McpServerTool(Name = "check_tag_write", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Dry-run the control pipeline for one tag value as mcp:lan: local/remote mode, lockouts, writability, limits, max step, permit expression and dual approval. Returns refusals without writing anything. Call this before write_tag_value.")]
    public async Task<McpControlCheckView> CheckTagWrite(int tagId, double value, CancellationToken cancellationToken)
    {
        if (tagId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "tagId must be positive.");
        if (!double.IsFinite(value)) throw new McpToolException(McpErrorCodes.InvalidArgument, "value must be finite.");
        if (!(await ControlAccessAsync(cancellationToken)).CanTag(Permission.Control, tagId))
            return new(tagId, "", null, [AreaDenied], false, false, null, null, null, "", [], ScadaTime.NowMs());
        var check = await commands.CheckAsync(tagId, value, McpActor, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        return new(check.TagId, check.TagName, check.Current, check.Refusals, check.RequireConfirm, check.DualApproval,
            check.LimitMin, check.LimitMax, check.MaxStep, check.Mode.ToString(), check.Lockouts, ScadaTime.NowMs());
    }

    [McpServerTool(Name = "write_tag_value", ReadOnly = false, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Write one physical, writable tag value through the existing control pipeline as mcp:lan, with read-back and audit. Local mode, lockouts, limits, max step, permit conditions and device state are enforced. Dual-approval tags are refused because MCP has no login user. success=false means no confirmed success; outcome Unknown means the command may have reached the device and must not be retried blindly.")]
    public async Task<McpControlWrite> WriteTagValue(int tagId, double value, CancellationToken cancellationToken,
        [Description("Optional idempotency ID; an empty GUID is rejected.")] Guid? requestId = null)
    {
        if (tagId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "tagId must be positive.");
        if (!double.IsFinite(value)) throw new McpToolException(McpErrorCodes.InvalidArgument, "value must be finite.");
        if (requestId == Guid.Empty) throw new McpToolException(McpErrorCodes.InvalidArgument, "requestId must not be an empty GUID.");
        if (!(await ControlAccessAsync(cancellationToken)).CanTag(Permission.Control, tagId))
            return new(tagId, value, false, AreaDenied, null, null, null, false, null, [], ScadaTime.NowMs());
        await using (var db = await factory.CreateDbContextAsync(cancellationToken))
            if (!await db.Tags.AnyAsync(x => x.Id == tagId, cancellationToken))
                throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var result = await commands.SubmitAsync(new ControlSubmission(tagId, value, McpActor, ControlOrigin.External,
            "MCP", Confirmed: true, RequestId: requestId), cancellationToken);
        return new(tagId, value, result.Success, result.Message, result.ReadBack, result.Outcome?.ToString(),
            result.CommandId, result.Pending, result.ApprovalId, result.Refusals ?? [], ScadaTime.NowMs());
    }

    [McpServerTool(Name = "write_tag_text", ReadOnly = false, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Write one physical, writable string tag through the existing control pipeline as mcp:lan, with read-back and audit. The text must fit the tag's configured byte length. Local mode and lockouts are enforced; dual-approval tags are refused because MCP has no login user. success=false means no confirmed success; outcome Unknown means the command may have reached the device and must not be retried blindly.")]
    public async Task<McpTextWrite> WriteTagText(int tagId, string text, CancellationToken cancellationToken,
        [Description("Optional idempotency ID; an empty GUID is rejected.")] Guid? requestId = null)
    {
        if (tagId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "tagId must be positive.");
        if (string.IsNullOrEmpty(text)) throw new McpToolException(McpErrorCodes.InvalidArgument, "text must not be empty.");
        if (requestId == Guid.Empty) throw new McpToolException(McpErrorCodes.InvalidArgument, "requestId must not be an empty GUID.");
        if (!(await ControlAccessAsync(cancellationToken)).CanTag(Permission.Control, tagId))
            return new(tagId, text, false, AreaDenied, null, null, null, false, null, [], ScadaTime.NowMs());
        await using (var db = await factory.CreateDbContextAsync(cancellationToken))
        {
            var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, cancellationToken)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
            if (tag.DataType != Scada.Core.Enums.TagDataType.String)
                throw new McpToolException(McpErrorCodes.InvalidArgument, "Tag is not a string tag.");
        }
        var result = await commands.SubmitTextAsync(new ControlSubmission(tagId, 0, McpActor, ControlOrigin.External,
            "MCP", Confirmed: true, RequestId: requestId, Text: text), cancellationToken);
        return new(tagId, text, result.Success, result.Message, result.ReadBackText, result.Outcome?.ToString(),
            result.CommandId, result.Pending, result.ApprovalId, result.Refusals ?? [], ScadaTime.NowMs());
    }

    [McpServerTool(Name = "start_control_sequence", ReadOnly = false, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Start one existing control sequence as mcp:lan. Each step still runs the full control checks; dual-approval sequences are refused because MCP has no login user. Returns the run ID, which can be aborted with abort_control_sequence and inspected with the existing REST run endpoints.")]
    public Task<McpSequenceStart> StartControlSequence(int sequenceId, CancellationToken cancellationToken,
        [Description(McpIdempotency.Hint)] Guid? requestId = null) =>
        idempotency.RunAsync("start_control_sequence", requestId,
            McpIdempotency.Fingerprint(new { sequenceId }), cancellationToken, async () =>
        {
            if (sequenceId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "sequenceId must be positive.");
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sequenceId, cancellationToken)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Control sequence does not exist.");
            if (!(await ControlAccessAsync(cancellationToken)).Has(Permission.Control, sequence.AreaId))
                return new McpSequenceStart(sequenceId, false, AreaDenied, null, ScadaTime.NowMs());
            if (sequence.DualApproval)
                return new McpSequenceStart(sequenceId, false, "Dual-approval sequences require a logged-in user and cannot be started through MCP.", null, ScadaTime.NowMs());
            try
            {
                var run = await workflow.StartAsync(sequence, McpActor, null, cancellationToken);
                return new McpSequenceStart(sequenceId, true, "Sequence started.", run.Id, ScadaTime.NowMs());
            }
            catch (ControlWorkflowException ex)
            {
                return new McpSequenceStart(sequenceId, false, ex.Message, null, ScadaTime.NowMs());
            }
        });

    [McpServerTool(Name = "abort_control_sequence", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Request an abort of one running control sequence as mcp:lan. The current step finishes before it stops. Returns success=false when the run is not executing.")]
    public async Task<McpSequenceAbort> AbortControlSequence(int runId, CancellationToken cancellationToken)
    {
        if (runId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "runId must be positive.");
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken))
        {
            var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, cancellationToken);
            if (run is not null && !(await ControlAccessAsync(cancellationToken)).Has(Permission.Control, run.AreaId))
                return new(runId, false, AreaDenied, ScadaTime.NowMs());
        }
        var ok = await workflow.AbortAsync(runId, McpActor, cancellationToken);
        return new(runId, ok, ok ? "Abort requested; the current step finishes before it stops." : "Run is not executing.", ScadaTime.NowMs());
    }

    [McpServerTool(Name = "check_recipe_download", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Dry-run a recipe download as mcp:lan: every parameter is checked against limits, lockouts, local/remote mode and its control policy. Returns refusals plus whether the recipe requires dual approval, without writing anything.")]
    public async Task<McpRecipeCheck> CheckRecipeDownload(int recipeId, CancellationToken cancellationToken,
        [Description("Recipe version; 0 uses the current version.")] int version = 0)
    {
        if (recipeId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "recipeId must be positive.");
        if (version < 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "version must not be negative.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var (template, recipe, selected) = await LoadRecipeAsync(db, recipeId, version, cancellationToken);
        if (!(await ControlAccessAsync(cancellationToken)).Has(Permission.Control, template.AreaId))
            return new(recipeId, selected.Version, false, false, [], [AreaDenied], ScadaTime.NowMs());
        var check = await recipes.CheckAsync(template, recipe, selected, McpActor, cancellationToken);
        return new(check.RecipeId, check.Version, check.Ok, check.DualApproval,
            check.Parameters.Select(x => new McpRecipeParameter(x.Key, x.Name, x.TagId, x.TagName, x.Target, x.Current, x.DualApproval, x.Refusals)).ToArray(),
            check.Refusals.ToArray(), ScadaTime.NowMs());
    }

    [McpServerTool(Name = "apply_recipe", ReadOnly = false, Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Download one recipe version as mcp:lan through the existing control pipeline. All parameters are pre-checked; any refusal rejects the whole batch. Dual-approval recipes are refused because MCP has no login user. Returns the download ID and status; writing continues in the background.")]
    public Task<McpRecipeDownload> ApplyRecipe(int recipeId, CancellationToken cancellationToken,
        [Description("Recipe version; 0 uses the current version.")] int version = 0,
        [Description(McpIdempotency.Hint)] Guid? requestId = null) =>
        idempotency.RunAsync("apply_recipe", requestId,
            McpIdempotency.Fingerprint(new { recipeId, version }), cancellationToken, async () =>
        {
            if (recipeId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "recipeId must be positive.");
            if (version < 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "version must not be negative.");
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var (template, recipe, selected) = await LoadRecipeAsync(db, recipeId, version, cancellationToken);
            if (!(await ControlAccessAsync(cancellationToken)).Has(Permission.Control, template.AreaId))
                return new McpRecipeDownload(recipe.Id, selected.Version, false, AreaDenied, null, null, null, 0, ScadaTime.NowMs());
            var check = await recipes.CheckAsync(template, recipe, selected, McpActor, cancellationToken);
            if (!check.Ok)
                return new McpRecipeDownload(recipe.Id, selected.Version, false, string.Join("；", check.Refusals), null, "Rejected", null, 0, ScadaTime.NowMs());
            if (check.DualApproval)
                return new McpRecipeDownload(recipe.Id, selected.Version, false, "Dual-approval recipes require a logged-in user and cannot be downloaded through MCP.", null, null, null, 0, ScadaTime.NowMs());
            try
            {
                var download = await recipes.RequestAsync(recipeId, selected.Version, McpActor, cancellationToken);
                var ok = download.Status != RecipeDownloadStatus.Rejected;
                return new McpRecipeDownload(download.RecipeId, download.Version, ok, download.Message ?? (ok ? "Download started." : "Download rejected."),
                    download.Id, download.Status.ToString(), download.ApprovalId, download.Written, ScadaTime.NowMs());
            }
            catch (ControlWorkflowException ex)
            {
                return new McpRecipeDownload(recipe.Id, selected.Version, false, ex.Message, null, null, null, 0, ScadaTime.NowMs());
            }
        });

    [McpServerTool(Name = "set_device_control_mode", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Refuses to switch Remote/Local. MCP has no area user, so it cannot change device control mode. Missing devices and an empty reason are still reported as errors.")]
    public async Task<McpDeviceModeResult> SetDeviceControlMode(int deviceId, DeviceControlMode mode, string reason, CancellationToken cancellationToken)
    {
        if (deviceId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "deviceId must be positive.");
        if (!Enum.IsDefined(mode)) throw new McpToolException(McpErrorCodes.InvalidArgument, "mode is invalid.");
        RequiredText(reason, 200, "reason");
        var access = await ControlAccessAsync(cancellationToken);
        if (!access.CanDevice(Permission.Control, deviceId))
            return new(deviceId, false, AreaDenied, "", "", ScadaTime.NowMs(), ScadaTime.NowMs());
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        _ = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        var before = (await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken))?.Mode ?? DeviceControlMode.Remote;
        var now = ScadaTime.NowMs();
        return new(deviceId, false, "MCP 没有区域用户，不能切换就地或远程。", before.ToString(), before.ToString(), now, now);
    }

    [McpServerTool(Name = "place_control_lockout", ReadOnly = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Place a NoOperate lockout, which blocks all central writes including MCP, on one device or tag as mcp:lan, with a required reason (max 200 characters). Maintenance lockouts are refused because they require a logged-in placer. Returns the new lockout ID.")]
    public Task<McpLockoutResult> PlaceControlLockout(ControlLockoutKind kind, CancellationToken cancellationToken,
        [Description("Exactly one of deviceId or tagId must be supplied.")] int? deviceId = null,
        [Description("Exactly one of deviceId or tagId must be supplied.")] int? tagId = null,
        [Description("Required reason, at most 200 characters.")] string? reason = null,
        [Description(McpIdempotency.Hint)] Guid? requestId = null) =>
        idempotency.RunAsync("place_control_lockout", requestId,
            McpIdempotency.Fingerprint(new { kind, deviceId, tagId, reason }), cancellationToken, async () =>
        {
            if ((deviceId is null) == (tagId is null))
                throw new McpToolException(McpErrorCodes.InvalidArgument, "Supply exactly one of deviceId or tagId.");
            if (deviceId is int d && d <= 0 || tagId is int t && t <= 0)
                throw new McpToolException(McpErrorCodes.InvalidArgument, "Target ID must be positive.");
            if (!Enum.IsDefined(kind)) throw new McpToolException(McpErrorCodes.InvalidArgument, "kind is invalid.");
            if (kind != ControlLockoutKind.NoOperate)
                return new McpLockoutResult(0, false, ControlLockoutCommandService.MaintenanceNotAllowedMessage, kind.ToString(), deviceId, tagId, null, null, ScadaTime.NowMs());
            var text = RequiredText(reason, ControlLockoutCommandService.ReasonMaxLength, "reason");
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var policy = ControlLockoutPolicy.Mcp();
            policy.AuthorizeAfterExistenceAsync = async (dev, tag, ct) =>
            {
                var access = await ControlAccessAsync(ct);
                return dev is int deviceTarget
                    ? access.CanDevice(Permission.Control, deviceTarget)
                    : access.CanTag(Permission.Control, tag!.Value);
            };
            var result = await lockouts.PlaceAsync(db, runtime, deviceId, tagId, kind, text,
                new ControlLockoutActor(null, McpActorName), policy, cancellationToken);
            return result.Error switch
            {
                ControlLockoutCommandError.None => new McpLockoutResult(result.Lockout!.Id, true, "Lockout placed.",
                    kind.ToString(), deviceId, tagId, result.Lockout.PlacedTs, null, result.Lockout.PlacedTs),
                ControlLockoutCommandError.MaintenanceNotAllowed => new McpLockoutResult(0, false, ControlLockoutCommandService.MaintenanceNotAllowedMessage,
                    kind.ToString(), deviceId, tagId, null, null, ScadaTime.NowMs()),
                ControlLockoutCommandError.TargetNotFound => throw new McpToolException(McpErrorCodes.NotFound, result.Message ?? "Target does not exist."),
                ControlLockoutCommandError.Forbidden => new McpLockoutResult(0, false, AreaDenied, kind.ToString(), deviceId, tagId, null, null, ScadaTime.NowMs()),
                ControlLockoutCommandError.InvalidReason => throw new McpToolException(McpErrorCodes.InvalidArgument, "reason must not exceed 200 characters."),
                _ => throw new McpToolException(McpErrorCodes.InvalidArgument, result.Message ?? result.Error.ToString())
            };
        });

    [McpServerTool(Name = "remove_control_lockout", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Remove one active NoOperate lockout that MCP itself placed. Other operators' lockouts and maintenance lockouts stay in place. success=false when the lockout was already removed or was not placed by MCP.")]
    public async Task<McpLockoutResult> RemoveControlLockout(int lockoutId, string reason, CancellationToken cancellationToken)
    {
        if (lockoutId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "lockoutId must be positive.");
        var text = RequiredText(reason, ControlLockoutCommandService.ReasonMaxLength, "reason");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var policy = ControlLockoutPolicy.Mcp();
        policy.AuthorizeAfterExistenceAsync = async (dev, tag, ct) =>
        {
            var access = await ControlAccessAsync(ct);
            return dev is int deviceTarget
                ? access.CanDevice(Permission.Control, deviceTarget)
                : access.CanTag(Permission.Control, tag!.Value);
        };
        var result = await lockouts.RemoveAsync(runtime, lockoutId, text,
            new ControlLockoutActor(null, McpActorName), policy, cancellationToken);
        var now = ScadaTime.NowMs();
        var row = result.Lockout;
        return result.Error switch
        {
            ControlLockoutCommandError.None => new McpLockoutResult(row!.Id, true, "Lockout removed.", row.Kind.ToString(),
                row.DeviceId, row.TagId, row.PlacedTs, row.RemovedTs, row.RemovedTs ?? now),
            ControlLockoutCommandError.LockoutNotFound => throw new McpToolException(McpErrorCodes.NotFound, "Lockout does not exist."),
            ControlLockoutCommandError.AlreadyRemoved => new McpLockoutResult(row!.Id, false, "Lockout was already removed.",
                row.Kind.ToString(), row.DeviceId, row.TagId, row.PlacedTs, row.RemovedTs, now),
            ControlLockoutCommandError.PolicyDenied => new McpLockoutResult(row!.Id, false, ControlLockoutCommandService.OwnProhibitOnlyMessage,
                row.Kind.ToString(), row.DeviceId, row.TagId, row.PlacedTs, null, now),
            ControlLockoutCommandError.Forbidden => new McpLockoutResult(row!.Id, false, AreaDenied,
                row.Kind.ToString(), row.DeviceId, row.TagId, row.PlacedTs, null, now),
            ControlLockoutCommandError.InvalidReason => throw new McpToolException(McpErrorCodes.InvalidArgument, "reason is required."),
            _ => throw new McpToolException(McpErrorCodes.InvalidArgument, result.Message ?? result.Error.ToString())
        };
    }

    [McpServerTool(Name = "reconnect_device", ReadOnly = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Request a collector reconnect for one locally collected device as mcp:lan. The reconnect runs after the current poll and queued commands. Remote-gateway devices return unsupported because MCP does not issue gateway engineering commands. Does not change device configuration.")]
    public async Task<McpReconnectResult> ReconnectDevice(int deviceId, CancellationToken cancellationToken)
    {
        if (deviceId <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "deviceId must be positive.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        var device = await db.Devices.AsNoTracking().Include(x => x.AcquisitionPaths).SingleOrDefaultAsync(x => x.Id == deviceId, cancellationToken)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        if (!(await ControlAccessAsync(cancellationToken)).CanDevice(Permission.Control, deviceId))
            return new(deviceId, false, AreaDenied, ScadaTime.NowMs());
        if (_paths.Resolve(device).GatewayId is not null)
            throw new McpToolException(McpErrorCodes.Unsupported,
                "Remote gateway devices require a logged-in operator; MCP does not issue gateway engineering commands.");
        var snapshot = diagnostics.GetDiagnostics(deviceId)
            ?? throw new McpToolException(McpErrorCodes.DataUnavailable, "No collector snapshot is available for this device.", true);
        var now = ScadaTime.NowMs();
        if (!snapshot.Enabled || snapshot.PointCount == 0)
            return new(deviceId, false, "Device is disabled or has no points to collect.", now);
        var reconnect = diagnostics.RequestReconnect(deviceId);
        var accepted = reconnect.Accepted;
        var message = accepted
            ? "Reconnect requested; it runs after the current poll and queued commands."
            : reconnect.LocalCollectionDisabled
                ? LocalCollection.DisabledMessage
                : "Device configuration changed; refresh and retry.";
        runtime.OperationLogs.Add(Audit($"请求采集重连：设备 #{deviceId} {device.Name}", "Device", deviceId,
            accepted ? "MCP 请求，等待采集引擎执行" : "MCP 请求被拒绝：" + message, null, null, now));
        await db.SaveChangesAsync(cancellationToken);
        await runtime.SaveChangesAsync(cancellationToken);
        return new(deviceId, accepted, message, now);
    }

    private static async Task<(RecipeTemplate Template, Recipe Recipe, RecipeVersion Version)> LoadRecipeAsync(
        ConfigDbContext db, int recipeId, int version, CancellationToken cancellationToken)
    {
        try
        {
            return await RecipeService.LoadAsync(db, recipeId, version, cancellationToken);
        }
        catch (ControlWorkflowException ex) when (ex.Status == 404)
        {
            throw new McpToolException(McpErrorCodes.NotFound, ex.Message);
        }
    }

    public sealed record McpAlarmAck(int AlarmId, bool Success, string Message, string? AckUser, long? AckTs, long DataAsOf);
    public sealed record McpAlarmNote(int AlarmId, long ActivityId, long Ts, long DataAsOf);
    public sealed record McpAlarmShelf(int RuleId, bool Success, string Message, int? ShelveId, long? StartTs, long? UntilTs, long DataAsOf);
    public sealed record McpControlCheckView(int TagId, string TagName, double? Current, IReadOnlyList<string> Refusals,
        bool RequireConfirm, bool DualApproval, double? LimitMin, double? LimitMax, double? MaxStep, string Mode,
        IReadOnlyList<string> Lockouts, long DataAsOf);
    public sealed record McpControlWrite(int TagId, double Value, bool Success, string Message, double? ReadBack, string? Outcome,
        Guid? CommandId, bool Pending, Guid? ApprovalId, IReadOnlyList<string> Refusals, long DataAsOf);
    public sealed record McpTextWrite(int TagId, string Text, bool Success, string Message, string? ReadBackText, string? Outcome,
        Guid? CommandId, bool Pending, Guid? ApprovalId, IReadOnlyList<string> Refusals, long DataAsOf);
    public sealed record McpSequenceStart(int SequenceId, bool Success, string Message, int? RunId, long DataAsOf);
    public sealed record McpSequenceAbort(int RunId, bool Success, string Message, long DataAsOf);
    public sealed record McpRecipeParameter(string Key, string Name, int TagId, string TagName, double Target, double? Current,
        bool DualApproval, IReadOnlyList<string> Refusals);
    public sealed record McpRecipeCheck(int RecipeId, int Version, bool Success, bool DualApproval,
        IReadOnlyList<McpRecipeParameter> Parameters, IReadOnlyList<string> Refusals, long DataAsOf);
    public sealed record McpRecipeDownload(int RecipeId, int Version, bool Success, string Message, int? DownloadId, string? Status,
        Guid? ApprovalId, int Written, long DataAsOf);
    public sealed record McpDeviceModeResult(int DeviceId, bool Success, string Message, string Mode, string? PreviousMode,
        long ChangedTs, long DataAsOf);
    public sealed record McpLockoutResult(int LockoutId, bool Success, string Message, string Kind, int? DeviceId, int? TagId,
        long? PlacedTs, long? RemovedTs, long DataAsOf);
    public sealed record McpReconnectResult(int DeviceId, bool Success, string Message, long DataAsOf);
}
