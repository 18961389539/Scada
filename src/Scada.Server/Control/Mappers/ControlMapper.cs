using System.Globalization;
using System.Text.Json;
using Scada.Core.Entities;
using Scada.Engine.Control;
using Scada.Server.Services;

namespace Scada.Server.Control.Mappers;

public static class ControlMapper
{
    public static string SequenceFingerprint(ControlSequence sequence) => BatchConfirmationStore.Fingerprint(
        sequence.Id.ToString(CultureInfo.InvariantCulture), sequence.Revision.ToString(CultureInfo.InvariantCulture),
        sequence.AreaId.ToString(CultureInfo.InvariantCulture), sequence.DualApproval ? "1" : "0",
        sequence.Name, sequence.Description, sequence.StepsJson);

    public static object SequenceView(ControlSequence x) => new
    {
        x.Id, x.Name, x.AreaId, x.UnitId, x.Description, x.DualApproval, x.Revision, x.UpdatedTs, x.UpdatedBy,
        steps = ControlWorkflowService.Steps(x)
    };

    // 列表不带定义快照：顺控页按秒轮询，一次最多 200 条，整图放进列表会把轮询撑大。
    public static object RunView(ControlSequenceRun x, bool includeDefinition = false, bool includePasses = false)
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
    public static List<ControlStepResult> ReadSteps(string json)
    {
        try { return JsonSerializer.Deserialize<List<ControlStepResult>>(json, ControlWorkflowService.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static List<ControlSequenceStep>? DefinitionOf(ControlSequenceRun x)
    {
        if (string.IsNullOrWhiteSpace(x.DefinitionJson)) return null;
        try { return JsonSerializer.Deserialize<List<ControlSequenceStep>>(x.DefinitionJson, ControlWorkflowService.Json); }
        catch (JsonException) { return null; }
    }

    public static ControlPoint Copy(ControlPoint p) => new()
    {
        Id = p.Id, TagId = p.TagId, RequireConfirm = p.RequireConfirm, RequireFreshReference = p.RequireFreshReference, DualApproval = p.DualApproval,
        ApprovalTimeoutSec = p.ApprovalTimeoutSec, PermitExpression = p.PermitExpression,
        PermitMessage = p.PermitMessage, LimitMin = p.LimitMin, LimitMax = p.LimitMax, MaxStep = p.MaxStep, FeedbackExpression = p.FeedbackExpression, FeedbackTimeoutMs = p.FeedbackTimeoutMs
    };
}
