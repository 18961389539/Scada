using Scada.Core.Security;
using Scada.Engine.IncidentReplay;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record IncidentTriggerRequest(string Reason, string? Operator = null);
public sealed record IncidentReplayFrameResponse(
    long Ts, bool ReadOnly, double Speed, IReadOnlyList<double> SupportedSpeeds,
    IReadOnlyList<IncidentFrameItem> Items, IReadOnlyList<IncidentGap> ActiveGaps,
    IReadOnlyList<IncidentTimelineEvent> AlarmsSoFar, IncidentPrecision Precision,
    IReadOnlyList<IncidentTagProfile>? TagProfiles = null);
public sealed record IncidentTimelineResponse(
    IReadOnlyList<IncidentTimelineEvent> Events, IReadOnlyList<IncidentSourceStatus> SourceStatus,
    IncidentEngineeringSnapshot Engineering, bool ReadOnly = true);
public sealed record IncidentPackageResponse(
    IncidentManifest Manifest, IReadOnlyList<IncidentTimelineEvent> Timeline, bool ReadOnly = true);

/// <summary>
/// 故障现场回放只读 API。只有手动触发一个写端点（写故障包，不触碰 PLC）；
/// 回放帧/趋势/时间线/报告全部只读并显式声明 ReadOnly=true 与原始时间精度。
/// </summary>
public static class IncidentReplayEndpoints
{
    public static void MapIncidentReplayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/incidents")
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Playback));

        group.MapGet("", async (
            IncidentReplayService replay, CancellationToken cancellationToken) =>
        {
            var list = await replay.ListAsync(cancellationToken);
            return Results.Ok(list);
        }).Produces<IReadOnlyList<IncidentManifest>>(StatusCodes.Status200OK)
            .WithSummary("List frozen incident packages (read-only)");

        group.MapGet("/tasks", async (
            string? status, int? limit, IncidentTriggerService trigger, CancellationToken cancellationToken) =>
        {
            var overview = await trigger.QueryTasksAsync(status, limit ?? 100, cancellationToken);
            return Results.Ok(overview);
        }).Produces<IncidentTaskOverview>(StatusCodes.Status200OK)
            .WithSummary("Query incident recording task status (recording / pending-save / saved / interrupted)");

        group.MapGet("/tasks/{captureId}", async (
            string captureId, IncidentTriggerService trigger, CancellationToken cancellationToken) =>
        {
            var task = await trigger.GetTaskAsync(captureId, cancellationToken);
            return task is null ? Results.NotFound() : Results.Ok(task);
        }).Produces<IncidentRecordingTask>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Query one incident recording task status by capture id");

        group.MapGet("/{id}", async (
            string id, IncidentReplayService replay, CancellationToken cancellationToken) =>
        {
            try
            {
                var package = await replay.LoadAsync(id, cancellationToken);
                return Results.Ok(new IncidentPackageResponse(package.Manifest, package.Timeline));
            }
            catch (Exception ex) when (ex is IncidentIntegrityException or FileNotFoundException or ArgumentException) { return IncidentError(ex); }
        }).Produces<IncidentPackageResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Read incident manifest and timeline (read-only)");

        group.MapGet("/{id}/frame", async (
            string id, long? ts, double? speed, HttpContext http,
            IncidentReplayService replay, CancellationToken cancellationToken) =>
        {
            var playbackSpeed = speed ?? 1;
            if (!IncidentReplayService.IsSupportedSpeed(playbackSpeed))
                return EndpointHelpers.BadRequest("不支持的播放倍速，仅支持 0.1/0.5/1/5 倍");
            try
            {
                var package = await replay.LoadAsync(id, cancellationToken);
                var target = ts ?? package.Manifest.Trigger.TriggerTs;
                var frame = await replay.FrameAtAsync(id, target, cancellationToken);
                var allowed = await AllowedTagsAsync(http, frame.Items.Select(x => x.TagId));
                return Results.Ok(new IncidentReplayFrameResponse(
                    frame.Ts, true, playbackSpeed, replay.SupportedSpeeds,
                    frame.Items.Where(x => allowed.Contains(x.TagId)).ToList(),
                    frame.ActiveGaps, frame.AlarmsSoFar, frame.Precision, frame.TagProfiles));
            }
            catch (Exception ex) when (ex is IncidentIntegrityException or FileNotFoundException or ArgumentException) { return IncidentError(ex); }
        }).Produces<IncidentReplayFrameResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Restore screen state at an original sample timestamp (read-only, never writes to PLC)");

        group.MapGet("/{id}/timeline", async (
            string id, HttpContext http, IncidentReplayService replay, CancellationToken cancellationToken) =>
        {
            try
            {
                var package = await replay.LoadAsync(id, cancellationToken);
                var access = await http.GetAccessAsync();
                var events = package.Timeline.Where(x =>
                    x.MissingEvidence ||
                    (x.TagId is int tag && access.AllowsTag(AccessResource.History, AccessAction.Playback, tag)) ||
                    (x.TagId is null && x.DeviceId is int dev && access.AllowsDevice(AccessResource.History, AccessAction.Playback, dev)) ||
                    (x.TagId is null && x.DeviceId is null)).ToList();
                return Results.Ok(new IncidentTimelineResponse(events, package.Manifest.SourceStatus, package.Engineering));
            }
            catch (Exception ex) when (ex is IncidentIntegrityException or FileNotFoundException or ArgumentException) { return IncidentError(ex); }
        }).Produces<IncidentTimelineResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Read alarm order, operator actions, communication quality and recipe timeline (read-only)");

        group.MapGet("/{id}/trends", async (
            string id, string? tagIds, HttpContext http,
            IncidentReplayService replay, CancellationToken cancellationToken) =>
        {
            try
            {
                var package = await replay.LoadAsync(id, cancellationToken);
                var wanted = string.IsNullOrWhiteSpace(tagIds)
                    ? package.Samples.Select(x => x.TagId).Distinct().Take(50).ToArray()
                    : EndpointHelpers.ParseIds(tagIds);
                if (wanted.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
                if (wanted.Length > 50) return EndpointHelpers.BadRequest("单次最多查询 50 个测点");
                if (await EndpointHelpers.RequireTagsAsync(http, wanted, AccessResource.History, AccessAction.Playback, "回放故障趋势") is { } denied)
                    return denied;
                return Results.Ok(await replay.TrendsAsync(id, wanted, cancellationToken));
            }
            catch (Exception ex) when (ex is IncidentIntegrityException or FileNotFoundException or ArgumentException) { return IncidentError(ex); }
        }).Produces<IncidentTrendResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Synchronized multi-tag trends from original samples with explicit gaps (read-only)");

        group.MapGet("/{id}/report", async (
            string id, IncidentSnapshotStore store, CancellationToken cancellationToken) =>
        {
            try
            {
                var dir = store.PackageDirectory(id);
                var path = Path.Combine(dir, "report.md");
                if (!File.Exists(path)) return Results.NotFound();
                return Results.Text(await File.ReadAllTextAsync(path, cancellationToken), "text/markdown; charset=utf-8");
            }
            catch (ArgumentException ex) { return IncidentError(ex); }
        }).Produces<string>(StatusCodes.Status200OK, "text/markdown")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Get incident analysis report (Markdown, read-only)");

        group.MapGet("/{id}/export", async (
            string id, IncidentExportService exporter, CancellationToken cancellationToken) =>
        {
            try
            {
                var zip = await exporter.ExportAsync(id, cancellationToken);
                return Results.File(zip, "application/zip", $"{id}-offline.zip");
            }
            catch (Exception ex) when (ex is IncidentIntegrityException or FileNotFoundException or ArgumentException) { return IncidentError(ex); }
        }).Produces<byte[]>(StatusCodes.Status200OK, "application/zip")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
            .WithSummary("Export a self-contained incident package for offline viewing on another computer");

        app.MapPost("/api/incidents/trigger", (
            IncidentTriggerRequest request, HttpContext http, IncidentTriggerService trigger) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Reason))
                return EndpointHelpers.BadRequest("请填写故障触发原因");
            var accepted = trigger.TriggerManual(request.Reason,
                string.IsNullOrWhiteSpace(request.Operator) ? http.User.Identity?.Name : request.Operator);
            return accepted is null
                ? ApiProblem.Conflict("冷却期内已存在故障录制，请勿重复触发")
                : Results.Accepted("/api/incidents", accepted);
        }).Produces<IncidentTriggerAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict)
            .RequireAuthorization(AccessPolicies.Configure)
            .MarkConfigurationWrite()
            .WithSummary("Manually trigger incident recording (writes only the incident package, never sends control commands)");
    }

    private static IResult IncidentError(Exception ex) => ex switch
    {
        IncidentIntegrityException => ApiProblem.BadRequest("故障包校验失败，已拒绝回放", code: "incident_integrity_failed"),
        FileNotFoundException => Results.NotFound(),
        ArgumentException => ApiProblem.BadRequest("故障包编号非法"),
        _ => EndpointHelpers.BadRequest(ex.Message)
    };

    private static async Task<HashSet<int>> AllowedTagsAsync(HttpContext http, IEnumerable<int> tagIds)
    {
        var access = await http.GetAccessAsync();
        return tagIds.Distinct()
            .Where(id => access.AllowsTag(AccessResource.History, AccessAction.Playback, id))
            .ToHashSet();
    }
}
