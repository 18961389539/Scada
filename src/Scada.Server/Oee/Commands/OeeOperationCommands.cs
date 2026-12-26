using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Oee.Dtos;
using Scada.Server.Oee.Mappers;
using Scada.Server.Oee.Validators;
using Scada.Server.Semantics;
using Scada.Server.Services;

namespace Scada.Server.Oee.Commands;

public static class OeeOperationCommands
{
    public static async Task<IResult> CreateDowntimeAsync(DowntimeEventRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.LineId, ct);
        if (line is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, line.AreaId))
            return await Audit.ForbidAsync(http, "录入停机", "无该区域的控制权限", "DowntimeEvent", null);
        if (OeeRules.ValidateDowntimeTime(r.StartTs, r.EndTs) is { } timeError) return EndpointHelpers.BadRequest(timeError);
        if (OeeRules.RequireConfirmedReason(r) is { } createReason) return EndpointHelpers.BadRequest(createReason);
        var row = new DowntimeEvent
        {
            LineId = r.LineId, StartTs = r.StartTs, EndTs = r.EndTs, ReasonId = r.ReasonId, State = r.State,
            Source = "manual", Note = OeeRules.TruncatedNote(r.Note), Confirmed = r.Confirmed,
            CreatedBy = http.User.GetUserName(), CreatedTs = ScadaTime.NowMs()
        };
        runtime.DowntimeEvents.Add(row);
        runtime.OperationLogs.Add(Audit.Change(http, $"录入停机 产线{line.Name}", "DowntimeEvent", null, null, OeeMapper.DowntimeView(row, line.Name)));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        return Results.Ok(OeeMapper.DowntimeView(row, line.Name));
    }

    public static async Task<IResult> UpdateDowntimeAsync(long id, DowntimeEventRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.DowntimeEvents.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.LineId, ct);
        if (line is null || !(await http.GetAccessAsync()).Has(Permission.Control, line.AreaId))
            return await Audit.ForbidAsync(http, "修改停机", "无该区域的控制权限", "DowntimeEvent", id);
        if (r.LineId != row.LineId) return EndpointHelpers.BadRequest("不能通过修改停机事件切换产线");
        if (OeeRules.ValidateDowntimeTime(r.StartTs, r.EndTs) is { } timeError) return EndpointHelpers.BadRequest(timeError);
        if (OeeRules.RequireConfirmedReason(r) is { } updateReason) return EndpointHelpers.BadRequest(updateReason);
        var before = OeeMapper.DowntimeView(row, line.Name);
        row.StartTs = r.StartTs; row.EndTs = r.EndTs; row.ReasonId = r.ReasonId; row.State = r.State;
        row.Note = OeeRules.TruncatedNote(r.Note);
        row.Confirmed = r.Confirmed; row.UpdatedBy = http.User.GetUserName(); row.UpdatedTs = ScadaTime.NowMs();
        runtime.OperationLogs.Add(Audit.Change(http, $"修改停机 产线{line.Name}", "DowntimeEvent", id, before, OeeMapper.DowntimeView(row, line.Name)));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        await rollups.RequestRebuildAsync(row.StartTs, ct);
        return Results.Ok(OeeMapper.DowntimeView(row, line.Name));
    }

    public static async Task<IResult> ConfirmDowntimeAsync(long id, DowntimeConfirmRequest? request, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, DowntimeCommandService downtimes, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var existing = await runtime.DowntimeEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (existing is null) return Results.NotFound();
        var existingLine = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == existing.LineId, ct);
        if (existingLine is null || !(await http.GetAccessAsync()).Has(Permission.Control, existingLine.AreaId))
            return await Audit.ForbidAsync(http, "确认停机", "无该区域的控制权限", "DowntimeEvent", id);
        if (request?.ReasonId is not int reasonId || reasonId <= 0)
            return EndpointHelpers.BadRequest(OeeRules.ConfirmedReasonRequired);
        var result = await downtimes.ConfirmAsync(db, runtime, rollups, id, reasonId, null, false, http.User.GetUserName(),
            (row, line, already, _, _, _) => runtime.OperationLogs.Add(Audit.Change(http, $"确认停机候选 #{id}", "DowntimeEvent", id,
                new { confirmed = already }, new { confirmed = true, reasonId })),
            ct);
        if (result.Error is DowntimeCommandError.NotFound) return Results.NotFound();
        if (result.Error is DowntimeCommandError.LineMissing)
            return await Audit.ForbidAsync(http, "确认停机", "无该区域的控制权限", "DowntimeEvent", id);
        if (result.Error is DowntimeCommandError.ReasonRequired)
            return EndpointHelpers.BadRequest(result.Message ?? OeeRules.ConfirmedReasonRequired);
        if (result.Error is DowntimeCommandError.ReasonMissing) return EndpointHelpers.BadRequest("停机原因不存在");
        return Results.Ok(OeeMapper.DowntimeView(result.Event!, result.Line!.Name));
    }

    public static async Task<IResult> DeleteDowntimeAsync(long id, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.DowntimeEvents.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.LineId, ct);
        if (line is null || !(await http.GetAccessAsync()).Has(Permission.Control, line.AreaId))
            return await Audit.ForbidAsync(http, "删除停机", "无该区域的控制权限", "DowntimeEvent", id);
        runtime.DowntimeEvents.Remove(row);
        runtime.OperationLogs.Add(Audit.Change(http, $"删除停机 #{id}", "DowntimeEvent", id, OeeMapper.DowntimeView(row, line.Name), null));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        await rollups.RequestRebuildAsync(row.StartTs, ct);
        return Results.NoContent();
    }

    public static async Task<IResult> ImportAlarmCandidatesAsync(long? from, long? to, HttpContext http,
        OeeCollectorService collector, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "导入报警停机候选", "需全局配置权限");
        var now = ScadaTime.NowMs();
        var n = await collector.ImportAlarmCandidatesAsync(from ?? now - OeeService.DayMs, to ?? now, ct);
        return Results.Ok(new { imported = n });
    }

    public static async Task<IResult> CreateCorrectionAsync(CountCorrectionRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.LineId, ct);
        if (line is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, line.AreaId))
            return await Audit.ForbidAsync(http, "产量修正", "无该区域的控制权限", "ProductionCountCorrection", null);
        if (OeeRules.ValidateCountCorrection(r) is { } validation) return EndpointHelpers.BadRequest(validation);
        var now = ScadaTime.NowMs();
        var reasonCode = r.ReasonCode?.Trim() ?? "Other";
        var status = r.RequireApproval ? CorrectionApprovalStatuses.Pending : CorrectionApprovalStatuses.Approved;
        long? ruleVersionId = status == CorrectionApprovalStatuses.Approved
            ? await db.BusinessRuleVersions.AsNoTracking()
                .Where(x => x.Domain == BusinessRuleDomains.Oee && x.Scope == "global" && x.Status == BusinessRuleVersionStatuses.Active)
                .OrderByDescending(x => x.Version).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct)
            : null;
        var row = new ProductionCountCorrection
        {
            LineId = r.LineId, ProductId = r.ProductId, PeriodFrom = r.PeriodFrom, PeriodTo = r.PeriodTo,
            GoodDelta = r.GoodDelta, RejectDelta = r.RejectDelta, ScrapDelta = r.ScrapDelta,
            Reason = OeeRules.TruncatedNote(r.Reason, 500)!, ReasonCode = reasonCode, Status = status,
            RequiresApproval = r.RequireApproval, CreatedBy = http.User.GetUserName(), CreatedTs = now,
            UpdatedTs = now, ApprovedBy = r.RequireApproval ? null : http.User.GetUserName(),
            ApprovedTs = r.RequireApproval ? null : now, ApprovalNote = r.RequireApproval ? null : "auto-approved",
            RuleVersionId = ruleVersionId
        };
        runtime.ProductionCountCorrections.Add(row);
        runtime.OperationLogs.Add(Audit.Change(http, $"产量修正 产线{line.Name}", "ProductionCountCorrection", null, null, row));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        if (status == CorrectionApprovalStatuses.Approved) await rollups.RequestRebuildAsync(r.PeriodFrom, ct);
        return Results.Ok(OeeMapper.CountCorrectionViewOf(row, line.Name));
    }

    public static async Task<IResult> ApproveCorrectionAsync(long id, CorrectionDecisionRequest? request, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct) =>
        await DecideCorrectionAsync(id, true, request, http, f, runtimeFactory, rollups, ct);

    public static async Task<IResult> RejectCorrectionAsync(long id, CorrectionDecisionRequest? request, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct) =>
        await DecideCorrectionAsync(id, false, request, http, f, runtimeFactory, rollups, ct);

    private static async Task<IResult> DecideCorrectionAsync(long id, bool approve, CorrectionDecisionRequest? request,
        HttpContext http, IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        OeeRollupService rollups, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.ProductionCountCorrections.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.LineId, ct);
        if (line is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, line.AreaId))
            return await Audit.ForbidAsync(http, approve ? "审批产量修正" : "驳回产量修正", "无该区域的配置权限",
                "ProductionCountCorrection", id);
        if (row.Status != CorrectionApprovalStatuses.Pending)
            return ApiProblem.Conflict("产量修正已处理，不能重复审批");
        var actor = http.User.GetUserName();
        if (string.Equals(row.CreatedBy, actor, StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Conflict("产量修正须由提交人之外的配置员审批");
        var before = OeeMapper.CountCorrectionViewOf(row, line.Name);
        var now = ScadaTime.NowMs();
        row.Status = approve ? CorrectionApprovalStatuses.Approved : CorrectionApprovalStatuses.Rejected;
        row.ApprovedBy = actor; row.ApprovedTs = now; row.UpdatedTs = now;
        row.ApprovalNote = OeeRules.TruncatedNote(request?.Note, 500);
        if (approve)
        {
            row.RuleVersionId = await db.BusinessRuleVersions.AsNoTracking()
                .Where(x => x.Domain == BusinessRuleDomains.Oee && x.Scope == "global" && x.Status == BusinessRuleVersionStatuses.Active)
                .OrderByDescending(x => x.Version).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        }
        runtime.OperationLogs.Add(Audit.Change(http, approve ? $"审批通过产量修正 #{id}" : $"驳回产量修正 #{id}",
            "ProductionCountCorrection", id, before, OeeMapper.CountCorrectionViewOf(row, line.Name)));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        if (approve) await rollups.RequestRebuildAsync(row.PeriodFrom, ct);
        return Results.Ok(OeeMapper.CountCorrectionViewOf(row, line.Name));
    }

    // 计数器复位声明：操作员声明复位后，采集器在下一拍计数下降时按复位事件核算（新值即复位后产量）。
    public static async Task<IResult> DeclareCounterResetAsync(CounterResetRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var line = await db.ProductionLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.LineId, ct);
        if (line is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, line.AreaId))
            return await Audit.ForbidAsync(http, "声明计数复位", "无该区域的控制权限", "OeeCounterReset", null);
        var now = ScadaTime.NowMs();
        var declaredTs = r.Ts ?? now;
        if (OeeRules.ValidateCounterReset(declaredTs, now) is { } validation) return EndpointHelpers.BadRequest(validation);
        var row = new OeeCounterReset
        {
            LineId = r.LineId, DeclaredTs = declaredTs, DeclaredBy = http.User.GetUserName(),
            Note = OeeRules.TruncatedNote(r.Note, 500)
        };
        runtime.OeeCounterResets.Add(row);
        runtime.OperationLogs.Add(Audit.Change(http, $"声明计数复位 产线{line.Name}", "OeeCounterReset", null, null,
            new { r.LineId, declaredTs, row.Note }));
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);
        return Results.Ok(OeeMapper.CounterResetViewOf(row, line.Name));
    }

    public static async Task<IResult> UpdateShiftTimeZoneAsync(ShiftTimeZoneRequest request, HttpContext http,
        ShiftTimeZoneService zones, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "修改班次时区", "修改班次时区需要全部区域的配置权限");
        try
        {
            var before = zones.Get();
            var after = zones.Set(request.TimeZone, http.User.GetUserName());
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(Audit.Change(http, "修改班次时区", "ShiftTimeZone", null, before.Configured, after.Configured));
            await runtime.SaveChangesAsync(ct);
            await semantics.CaptureCalendarVersionAsync(http.User.GetUserName(), "修改班次时区", ct);
            await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "修改班次时区", ct);
            return Results.Ok(after);
        }
        catch (ArgumentException ex)
        {
            return EndpointHelpers.BadRequest(ex.Message);
        }
    }

    public static async Task<IResult> UpdateThresholdsAsync(OeeThresholdsRequest req, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, OeeService oee, BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "修改 OEE 阈值", "需全局配置权限");
        if (req.Thresholds.Validate() is string err) return EndpointHelpers.BadRequest(err);
        await using var db = await f.CreateDbContextAsync(ct);
        var row = await db.OeeConfigs.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (row is null) { row = new OeeConfig { Id = 1 }; db.OeeConfigs.Add(row); }
        if (req.Revision != 0 && row.Revision != req.Revision)
            return ApiProblem.Conflict(ConfigRevision.ConflictMessage,
                new[] { new ValidationIssue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage).ToApiIssue() },
                extra: [("revision", row.Revision)]);
        var before = oee.Parse(row.ThresholdsJson);
        row.ThresholdsJson = OeeService.Serialize(req.Thresholds);
        row.Revision++; row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
        Audit.Enqueue(db, http, "修改 OEE 阈值", "OeeConfig", 1, before, req.Thresholds);
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "修改 OEE 阈值", ct);
        return Results.Ok(new { thresholds = req.Thresholds, revision = row.Revision });
    }

    public static async Task<IResult> RebuildRollupsAsync(OeeRollupRebuildRequest req, HttpContext http,
        OeeRollupService rollups, CancellationToken ct)
    {
        if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "重算 OEE 预聚合", "需全局配置权限");
        var days = Math.Clamp(req.Days, 1, 400);
        var from = ScadaTime.NowMs() - days * OeeService.DayMs;
        await rollups.RequestRebuildAsync(from, ct);
        return Results.Ok(new { scheduledFrom = from, days });
    }
}
