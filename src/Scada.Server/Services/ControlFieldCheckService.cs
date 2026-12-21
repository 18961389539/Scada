using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Services;

public enum ControlFieldCheckError { None, InvalidRequest, RunNotFound, StepNotFound, NotUncertain, AlreadyChecked, Forbidden }

public sealed record ControlFieldCheckResult(ControlFieldCheckError Error, string? Message = null, bool AlreadyChecked = false)
{
    public static ControlFieldCheckResult Ok { get; } = new(ControlFieldCheckError.None);
    public static ControlFieldCheckResult Fail(ControlFieldCheckError error, string? message = null) => new(error, message);
}

/// <summary>
/// 现场核对登记：只把“谁、何时、依据什么结论”追加到运行步骤时间线与审计，
/// 不恢复运行、不重发命令、不修改现场状态。结果未知的步骤由授权人员核对后才可重新发起新运行。
/// </summary>
public sealed class ControlFieldCheckService(IDbContextFactory<RuntimeDbContext> runtime)
{
    public const string VerifyAction = "顺控未确定步骤现场核对";
    public const string TargetType = "ControlFieldCheck";
    public const int NoteMaxLength = 500;
    private static readonly string[] Resolutions = ["confirmed", "not_performed", "unresolved"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ControlFieldCheckResult> RecordAsync(int runId, int stepIndex, string? resolution, string? note,
        int? userId, string userName, CancellationToken ct = default)
    {
        var outcome = (resolution ?? "").Trim().ToLowerInvariant();
        if (!Resolutions.Contains(outcome))
            return ControlFieldCheckResult.Fail(ControlFieldCheckError.InvalidRequest, "请选择核对结果（confirmed / not_performed / unresolved）");
        var text = note?.Trim() ?? "";
        if (text.Length == 0) return ControlFieldCheckResult.Fail(ControlFieldCheckError.InvalidRequest, "请填写现场核对依据");
        if (text.Length > NoteMaxLength) return ControlFieldCheckResult.Fail(ControlFieldCheckError.InvalidRequest, $"现场核对依据最多 {NoteMaxLength} 字");

        await using var db = await runtime.CreateDbContextAsync(ct);
        var run = await db.ControlSequenceRuns.SingleOrDefaultAsync(x => x.Id == runId, ct);
        if (run is null) return ControlFieldCheckResult.Fail(ControlFieldCheckError.RunNotFound, "顺控运行不存在");
        var steps = Deserialize(run.StepsJson);
        if (stepIndex < 1 || stepIndex > steps.Count) return ControlFieldCheckResult.Fail(ControlFieldCheckError.StepNotFound, "步骤不存在");
        var step = steps[stepIndex - 1];
        if (!step.NeedsFieldCheck) return ControlFieldCheckResult.Fail(ControlFieldCheckError.NotUncertain, "该步骤不需要现场核对");
        if (step.FieldCheckBy is not null && outcome != "unresolved")
            return new(ControlFieldCheckError.AlreadyChecked, "该步骤已完成现场核对，不会重复登记", true);

        var ts = ScadaTime.NowMs();
        step.FieldCheckBy = userName; step.FieldCheckTs = ts; step.FieldCheckResolution = outcome; step.FieldCheckNote = text;
        step.Events.Add(new ControlStepEvent
        {
            Ts = ts, Kind = "field-check", Message = $"{Label(outcome)}：{text}", Actor = userName, NeedsReview = outcome == "unresolved"
        });
        if (step.Events.Count > 64) step.Events.RemoveRange(0, step.Events.Count - 64);
        run.StepsJson = JsonSerializer.Serialize(steps, ControlWorkflowService.Json);
        db.OperationLogs.Add(new OperationLog
        {
            UserId = userId, UserName = userName, Ts = ts, Action = VerifyAction, Result = $"{Label(outcome)}：{text}",
            TargetType = TargetType, TargetId = $"{runId}:{stepIndex}", TagId = step.TagId,
            Details = JsonSerializer.Serialize(new { runId, stepIndex, stepId = step.StepId, stepName = step.Name, resolution = outcome, note = text }, Json)
        });
        await db.SaveChangesAsync(ct);
        return ControlFieldCheckResult.Ok;
    }

    public static async Task<IReadOnlyList<ControlStepResult>> StepsAsync(RuntimeDbContext db, int runId, CancellationToken ct)
    {
        var run = await db.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, ct);
        return run is null ? [] : Deserialize(run.StepsJson);
    }

    private static List<ControlStepResult> Deserialize(string json)
    {
        try { return JsonSerializer.Deserialize<List<ControlStepResult>>(json, ControlWorkflowService.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string Label(string outcome) => outcome switch
    {
        "confirmed" => "现场确认已执行", "not_performed" => "现场确认未执行", _ => "现场暂无法确认"
    };
}
