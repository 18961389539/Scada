using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Quality.Dtos;
using Scada.Server.Quality.Mappers;
using Scada.Server.Quality.Validators;

namespace Scada.Server.Quality.Queries;

public static class GetQualitySnTraceQuery
{
    public static async Task<IResult> ExecuteAsync(
        string? sn, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var targetSn = sn?.Trim() ?? "";
        if (targetSn.Length == 0) return EndpointHelpers.BadRequest("请提供 SN");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var access = await http.GetAccessAsync();
        var inspections = await AreaVisibility.WhereAreaVisible(
                runtime.QualityInspections.AsNoTracking().Where(x => x.Sn == targetSn),
                access, x => x.AreaId, Permission.View)
            .OrderBy(x => x.Ts).ThenBy(x => x.Id)
            .Take(PageLimits.MaxPageSize(access)).ToListAsync(ct);
        if (inspections.Count == 0) return Results.NotFound();
        var views = await QualityMapper.ViewManyAsync(db, runtime, inspections, ct);
        var inspectionIds = inspections.Select(x => x.Id).ToArray();
        var dispositions = await runtime.QualityDispositions.AsNoTracking()
            .Where(x => inspectionIds.Contains(x.InspectionId))
            .OrderBy(x => x.OpenedTs).ThenBy(x => x.Id).ToListAsync(ct);
        var dispositionIds = dispositions.Select(x => x.Id).ToArray();
        var dispositionEvents = dispositionIds.Length == 0
            ? []
            : await runtime.QualityDispositionEvents.AsNoTracking()
                .Where(x => dispositionIds.Contains(x.DispositionId))
                .OrderBy(x => x.Ts).ThenBy(x => x.Id).ToListAsync(ct);
        var eventsByDisposition = dispositionEvents.GroupBy(x => x.DispositionId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var dispositionViews = dispositions
            .Select(d => QualityDispositionEndpoints.View(d, eventsByDisposition.GetValueOrDefault(d.Id) ?? []))
            .ToList();

        var timeline = new List<(long Ts, int Order, QualityTraceEventView Event)>();
        foreach (var view in views)
        {
            var first = view.RecheckOfId is null;
            var resultText = view.Result switch
            {
                QualityResult.Passed => "合格",
                QualityResult.Failed => "不合格",
                QualityResult.Rework => "返工",
                QualityResult.Scrap => "报废",
                _ => view.Result.ToString()
            };
            timeline.Add((view.Ts, 0, new QualityTraceEventView(
                first ? "first" : "recheck", view.Ts,
                first ? $"首检{resultText}" : $"复检{resultText}",
                view.Id, null, view.Result.ToString(), view.Note, view.Inspector,
                view.StandardId, view.StandardVersion, view.StandardName, view.Items)));
        }
        foreach (var disposition in dispositions)
        {
            foreach (var ev in eventsByDisposition.GetValueOrDefault(disposition.Id) ?? [])
            {
                (string Kind, string Title, string? Result) traceAction = ev.Action switch
                {
                    "open" => ("disposition_open", "创建不合格处置", (string?)null),
                    "rework" => ("rework", "返工", nameof(QualityResult.Rework)),
                    "recheck-pass" => ("recheck_pass", "复检合格待结案", nameof(QualityResult.Passed)),
                    "recheck-fail" => ("recheck_fail", "复检不合格", nameof(QualityResult.Failed)),
                    "close" => ("final_release", "最终放行", nameof(QualityResult.Passed)),
                    "scrap-close" => ("scrap", "报废结案", nameof(QualityResult.Scrap)),
                    _ => (ev.Action, ev.Action, (string?)null)
                };
                var note = !string.IsNullOrWhiteSpace(ev.Note) ? ev.Note : ev.Basis;
                timeline.Add((ev.Ts, 1, new QualityTraceEventView(
                    traceAction.Kind, ev.Ts, traceAction.Title, disposition.InspectionId, disposition.Id, traceAction.Result,
                    note, ev.User, null, null, null, null)));
            }
        }
        var orderedTimeline = timeline.OrderBy(x => x.Ts).ThenBy(x => x.Order).Select(x => x.Event).ToList();

        var latest = inspections.OrderBy(x => x.Ts).ThenBy(x => x.Id).Last();
        var firstPassCount = inspections.Count(x => x.RecheckOfId is null);
        var firstInspection = inspections.FirstOrDefault(x => x.RecheckOfId is null) ?? inspections[0];
        var finalStatus = QualityInspectionRules.ResolveFinalStatus(dispositions, latest.Result);
        return Results.Ok(new QualitySnTraceView(
            targetSn, latest.Product, latest.BatchNo, finalStatus,
            firstInspection.Result == QualityResult.Passed, firstPassCount,
            inspections.Count - firstPassCount, dispositions.Count,
            orderedTimeline, views, dispositionViews));
    }
}
