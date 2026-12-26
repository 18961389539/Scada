using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Traceability;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Mappers;
using Scada.Server.Traceability.Policies;
using Scada.Server.Traceability.Validators;

namespace Scada.Server.Traceability.Commands;

public static class TraceabilityManualRecordCommands
{
    public static async Task<IResult> CreateAsync(TraceabilityManualRecordRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        if (TraceabilityRules.ValidateManual(request) is { } message) return ApiProblem.BadRequest(message);
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.JobId, ct);
        if (job is null) return TypedResults.NotFound();
        if (!TraceabilityAccessPolicy.CanScan(access, job))
            return await Audit.ForbidAsync(http, "人工补录追溯记录", "需要控制权限", "TraceabilityJob", request.JobId);
        var parsedSn = TraceabilityCapture.NormalizeTextSn(request.Sn);
        var sn = parsedSn.Normalized;
        string? cycleNo;
        try { cycleNo = TraceabilityCapture.NormalizeCycleNo(request.CycleNo); }
        catch (InvalidOperationException ex) { return ApiProblem.BadRequest(ex.Message); }
        if (request.OriginalRecordId is long originalId)
        {
            var original = await runtime.TraceabilityRecords.AsNoTracking().SingleOrDefaultAsync(row => row.Id == originalId, ct);
            var originalSn = original is null ? null : string.IsNullOrEmpty(original.NormalizedSn) ? original.Sn : original.NormalizedSn;
            if (original is null || originalSn != sn)
                return ApiProblem.BadRequest("补录关联的原始记录不存在或 SN 不匹配。");
        }
        if (request.AttemptId is Guid attemptId)
        {
            var attempt = await runtime.TraceabilityAttempts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == attemptId, ct);
            var attemptSn = attempt is null ? null : string.IsNullOrEmpty(attempt.NormalizedSn) ? attempt.Sn : attempt.NormalizedSn;
            if (attempt is null || attempt.JobId != request.JobId || attemptSn is not null && attemptSn != sn)
                return ApiProblem.BadRequest("补录关联的采集尝试不存在或与任务/SN 不匹配。");
        }
        var row = new TraceabilityManualRecord
        {
            OriginalRecordId = request.OriginalRecordId, AttemptId = request.AttemptId, JobId = job.Id,
            AreaId = await ResolveJobAreaAsync(job, db, ct),
            JobName = job.Name, Sn = sn, RawSn = parsedSn.Raw, NormalizedSn = sn, CycleNo = cycleNo, Ts = request.Ts,
            ValuesJson = JsonSerializer.Serialize(request.Values, TraceabilityService.Json), Outcome = request.Outcome,
            Source = request.Source, Reason = request.Reason.Trim(),
            Status = request.RequireApproval ? CorrectionApprovalStatuses.Pending : CorrectionApprovalStatuses.Approved,
            RequiresApproval = request.RequireApproval,
            ApprovedBy = request.RequireApproval ? null : http.User.GetUserName(),
            ApprovedTs = request.RequireApproval ? null : ScadaTime.NowMs(),
            ApprovalNote = request.RequireApproval ? null : "auto-approved",
            OperatorUserId = http.User.GetUserId()?.ToString() ?? "",
            Operator = http.User.GetUserName(), CreatedTs = ScadaTime.NowMs()
        };
        runtime.TraceabilityManualRecords.Add(row);
        await runtime.SaveChangesAsync(ct);
        runtime.OperationLogs.Add(Audit.Change(http, "人工补录追溯记录", "TraceabilityManualRecord", row.Id, null,
            new { row.Sn, row.RawSn, row.CycleNo, row.JobId, row.Reason, row.Source }));
        await runtime.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/traceability/manual-records/{row.Id}", TraceabilityMapper.ManualView(row));
    }

    public static Task<IResult> ApproveAsync(long id, TraceabilityManualDecisionRequest? request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        DecideAsync(id, true, request, http, runtimeFactory, ct);

    public static Task<IResult> RejectAsync(long id, TraceabilityManualDecisionRequest? request, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        DecideAsync(id, false, request, http, runtimeFactory, ct);

    private static async Task<IResult> DecideAsync(long id, bool approve, TraceabilityManualDecisionRequest? request,
        HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.TraceabilityManualRecords.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return TypedResults.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, row.AreaId))
            return await Audit.ForbidAsync(http, approve ? "审批追溯人工补录" : "驳回追溯人工补录", "无该区域配置权限",
                "TraceabilityManualRecord", id);
        if (row.Status != CorrectionApprovalStatuses.Pending)
            return ApiProblem.Conflict("人工补录已处理，不能重复审批");
        var actor = http.User.GetUserName();
        if (string.Equals(row.Operator, actor, StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Conflict("人工补录须由录入人之外的配置员审批");
        var before = TraceabilityMapper.ManualView(row);
        var now = ScadaTime.NowMs();
        row.Status = approve ? CorrectionApprovalStatuses.Approved : CorrectionApprovalStatuses.Rejected;
        row.ApprovedBy = actor; row.ApprovedTs = now;
        row.ApprovalNote = string.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
        if (row.ApprovalNote?.Length > 500) row.ApprovalNote = row.ApprovalNote[..500];
        runtime.OperationLogs.Add(Audit.Change(http, approve ? $"审批通过追溯人工补录 #{id}" : $"驳回追溯人工补录 #{id}",
            "TraceabilityManualRecord", id, before, TraceabilityMapper.ManualView(row)));
        await runtime.SaveChangesAsync(ct);
        return TypedResults.Ok(TraceabilityMapper.ManualView(row));
    }

    private static async Task<int> ResolveJobAreaAsync(TraceabilityJob job, ConfigDbContext db, CancellationToken ct)
    {
        var deviceId = await db.Tags.AsNoTracking().Where(row => row.Id == job.TriggerTagId)
            .Select(row => (int?)row.DeviceId).FirstOrDefaultAsync(ct);
        if (deviceId is not int id) return Area.DefaultId;
        return await db.Devices.AsNoTracking().Where(row => row.Id == id)
            .Select(row => (int?)row.AreaId).FirstOrDefaultAsync(ct) ?? Area.DefaultId;
    }
}
