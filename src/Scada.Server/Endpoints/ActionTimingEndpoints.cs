using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Engine.ActionTiming;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record ActionTimingAnalyzeRequest(
    IReadOnlyList<ActionDefinition> Definitions,
    IReadOnlyList<TagValue> Samples,
    long? NowTs = null);

/// <summary>
/// 设备动作时序分析 API。配置写只落动作时序 JSON，不触碰 PLC；
/// 统计、异常、记录与试算全部只读，并显式声明时间与精度口径。
/// </summary>
public static class ActionTimingEndpoints
{
    public static void MapActionTimingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/action-timing")
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read));

        group.MapGet("", async (
            HttpContext http, ActionTimingRecorder recorder, CancellationToken cancellationToken) =>
        {
            var snapshot = recorder.Analyze(ScadaTime.NowMs());
            var allowed = await AllowedTagsAsync(http, snapshot.Definitions, AccessAction.Read);
            var allowedIds = snapshot.Definitions
                .Where(d => allowed.Contains(d.StartCondition.TagId) && allowed.Contains(d.EndCondition.TagId))
                .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            return Results.Ok(snapshot with
            {
                Definitions = snapshot.Definitions.Where(d => allowedIds.Contains(d.Id)).ToArray(),
                Stats = snapshot.Stats.Where(s => allowedIds.Contains(s.ActionId)).ToArray(),
                Anomalies = snapshot.Anomalies.Where(a => allowedIds.Contains(a.ActionId)).ToArray(),
                RecentRecords = snapshot.RecentRecords.Where(r => allowedIds.Contains(r.ActionId)).ToArray()
            });
        }).Produces<ActionTimingSnapshot>(StatusCodes.Status200OK)
            .WithSummary("Read action timing definitions, statistics, anomalies and recent records (read-only)");

        group.MapGet("/definitions", async (
            HttpContext http, ActionTimingRecorder recorder, CancellationToken cancellationToken) =>
        {
            var allowed = await AllowedTagsAsync(http, recorder.Definitions, AccessAction.Read);
            return Results.Ok(recorder.Definitions
                .Where(d => allowed.Contains(d.StartCondition.TagId) && allowed.Contains(d.EndCondition.TagId))
                .ToArray());
        }).Produces<IReadOnlyList<ActionDefinition>>(StatusCodes.Status200OK)
            .WithSummary("Read configured action definitions (read-only)");

        group.MapPut("/definitions", async (
            IReadOnlyList<ActionDefinition> request, HttpContext http,
            ActionTimingConfigStore store, ActionTimingRecorder recorder, ActionTimingService service,
            CancellationToken cancellationToken) =>
        {
            if (request is null || request.Count == 0) return EndpointHelpers.BadRequest("动作配置不能为空");
            var error = request.Select(x => x.Validate()).FirstOrDefault(x => x.Length > 0);
            if (error is not null && error.Length > 0) return EndpointHelpers.BadRequest(error);
            if (request.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != request.Count)
                return EndpointHelpers.BadRequest("动作编号不能重复");
            var tagIds = request.SelectMany(x => new[] { x.StartCondition.TagId, x.EndCondition.TagId }).Distinct().ToArray();
            if (await EndpointHelpers.RequireTagsAsync(http, tagIds, AccessResource.Configuration, AccessAction.Configure, "配置动作时序") is { } denied)
                return denied;
            store.Save(request);
            service.Reload();
            return Results.Ok(recorder.Definitions);
        }).Produces<IReadOnlyList<ActionDefinition>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Configuration, AccessAction.Configure))
            .MarkConfigurationWrite()
            .WithSummary("Save action timing definitions (configuration only, never writes to PLC)");

        group.MapGet("/example", () => Results.Ok(ActionTimingConfigStore.Example()))
            .Produces<IReadOnlyList<ActionDefinition>>(StatusCodes.Status200OK)
            .WithSummary("Get a robot loading station example configuration (read-only)");

        group.MapGet("/stats/{id}", async (
            string id, HttpContext http, ActionTimingRecorder recorder, CancellationToken cancellationToken) =>
        {
            var snapshot = recorder.Analyze(ScadaTime.NowMs());
            var def = snapshot.Definitions.FirstOrDefault(x => x.Id == id);
            if (def is null) return ApiProblem.NotFound("动作不存在");
            var allowed = await AllowedTagsAsync(http, [def], AccessAction.Read);
            if (!allowed.Contains(def.StartCondition.TagId) || !allowed.Contains(def.EndCondition.TagId))
                return ApiProblem.Forbidden("无权访问动作涉及的测点");
            var stat = snapshot.Stats.First(x => x.ActionId == id);
            return Results.Ok(new
            {
                Stat = stat,
                Anomalies = snapshot.Anomalies.Where(x => x.ActionId == id).ToArray(),
                Records = snapshot.RecentRecords.Where(x => x.ActionId == id).ToArray(),
                ReadOnly = true
            });
        }).ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Read duration distribution, P95/P99, trend and anomalies for one action (read-only)");

        group.MapGet("/anomalies", async (
            HttpContext http, ActionTimingRecorder recorder, CancellationToken cancellationToken) =>
        {
            var snapshot = recorder.Analyze(ScadaTime.NowMs());
            var allowedIds = await AllowedActionIdsAsync(http, snapshot.Definitions);
            return Results.Ok(new
            {
                Active = snapshot.Anomalies.Where(x => allowedIds.Contains(x.ActionId)).ToArray(),
                History = recorder.RecentAnomalies.Where(x => allowedIds.Contains(x.ActionId)).ToArray(),
                ReadOnly = true
            });
        }).ProducesProblems(StatusCodes.Status403Forbidden)
            .WithSummary("Read automatically detected action anomalies (read-only)");

        group.MapGet("/records", async (
            string? actionId, HttpContext http, ActionTimingRecorder recorder, CancellationToken cancellationToken) =>
        {
            var snapshot = recorder.Analyze(ScadaTime.NowMs());
            var allowedIds = await AllowedActionIdsAsync(http, snapshot.Definitions);
            var records = snapshot.RecentRecords
                .Where(x => allowedIds.Contains(x.ActionId) &&
                            (string.IsNullOrWhiteSpace(actionId) || x.ActionId == actionId))
                .ToArray();
            return Results.Ok(new { Records = records, ReadOnly = true });
        }).ProducesProblems(StatusCodes.Status403Forbidden)
            .WithSummary("Read recent raw action timing records (read-only)");

        // 试算：对给定定义与历史样本做纯内存统计，不落配置、不读实时、不写 PLC。
        app.MapPost("/api/action-timing/analyze", (
            ActionTimingAnalyzeRequest request, ActionTimingOptions options) =>
        {
            if (request?.Definitions is null || request.Definitions.Count == 0)
                return EndpointHelpers.BadRequest("动作配置不能为空");
            if (request.Samples is null || request.Samples.Count == 0)
                return EndpointHelpers.BadRequest("分析样本不能为空");
            var recorder = new ActionTimingRecorder(options);
            recorder.LoadDefinitions(request.Definitions);
            foreach (var sample in request.Samples) recorder.Observe(sample);
            var now = request.NowTs ?? ScadaTime.NowMs();
            recorder.ScanTimeouts(now);
            return Results.Ok(recorder.Analyze(now));
        }).Produces<ActionTimingSnapshot>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest)
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read))
            .MarkReadOnlyQuery()
            .WithSummary("Evaluate action definitions against supplied samples without touching the field (read-only)");
    }

    private static async Task<HashSet<string>> AllowedActionIdsAsync(
        HttpContext http, IReadOnlyList<ActionDefinition> definitions)
    {
        var allowed = await AllowedTagsAsync(http, definitions, AccessAction.Read);
        return definitions
            .Where(d => allowed.Contains(d.StartCondition.TagId) && allowed.Contains(d.EndCondition.TagId))
            .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<int> AllTags(IEnumerable<ActionDefinition> defs) =>
        defs.SelectMany(x => new[] { x.StartCondition.TagId, x.EndCondition.TagId }).ToHashSet();

    private static async Task<HashSet<int>> AllowedTagsAsync(
        HttpContext http, IEnumerable<ActionDefinition> defs, AccessAction action)
    {
        var tags = AllTags(defs);
        if (tags.Count == 0) return [];
        var access = await http.GetAccessAsync();
        return tags.Where(t => access.AllowsTag(AccessResource.History, action, t)).ToHashSet();
    }
}
