using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Engine.ActionTiming;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record ActionDegradationAnalyzeRequest(
    IReadOnlyList<ActionDefinition> Definitions,
    IReadOnlyList<ActionTimingRecord> Records,
    IReadOnlyList<ActionBaselineProfile>? Baselines = null,
    IReadOnlyList<ActionFactorSeries>? Factors = null,
    IReadOnlyDictionary<string, ActionOperatingContext>? Contexts = null,
    long? NowTs = null);

public sealed record ActionBaselineEstablishRequest(
    string ActionId,
    ActionOperatingContext? Context,
    IReadOnlyList<double>? SamplesMs,
    double? StandardMs = null);

public sealed record ActionBaselineRemoveResult(bool Removed);

/// <summary>
/// 设备动作劣化预测 API：分工况基准、健康评分、趋势 / 变化点 / 多变量关联与剩余寿命预测。
/// 实时查询与离线试算均为只读；基准配置写入独立的 action-baselines.json，不触碰 PLC。
/// </summary>
public static class ActionDegradationEndpoints
{
    public static void MapActionDegradationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/action-timing/degradation")
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read));

        group.MapGet("", async (
            HttpContext http, string? actionId, string? deviceModel, string? recipe, string? load, string? condition,
            ActionTimingRecorder recorder, ActionPredictionService prediction, CancellationToken cancellationToken) =>
        {
            var context = new ActionOperatingContext(deviceModel, recipe, load, condition);
            var contextError = context.Validate();
            if (contextError.Length > 0) return EndpointHelpers.BadRequest(contextError);
            var allowedIds = await AllowedActionIdsAsync(http, recorder.Definitions);
            var report = prediction.AnalyzeLive(actionId, context.IsEmpty ? null : context, factors: null, ScadaTime.NowMs());
            var items = report.Items.Where(i => allowedIds.Contains(i.ActionId)).ToArray();
            return Results.Ok(ActionPredictionService.BuildReport("live", items, report.GeneratedTs));
        }).Produces<ActionDegradationReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest)
            .WithSummary("Read action degradation prediction, health scores and remaining-life forecast (read-only)");

        group.MapGet("/example", () => Results.Ok(ActionPredictionService.BuildDemo(ScadaTime.NowMs())))
            .Produces<ActionDegradationReport>(StatusCodes.Status200OK)
            .WithSummary("Get synthetic demo degradation report matching the sample table (not field data)");

        group.MapGet("/{id}", async (
            string id, HttpContext http, ActionTimingRecorder recorder, ActionPredictionService prediction,
            CancellationToken cancellationToken) =>
        {
            var def = recorder.Definitions.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (def is null) return ApiProblem.NotFound("动作不存在");
            var allowed = await AllowedTagsAsync(http, [def], AccessAction.Read);
            if (!allowed.Contains(def.StartCondition.TagId) || !allowed.Contains(def.EndCondition.TagId))
                return ApiProblem.Forbidden("无权访问动作涉及的测点");
            var report = prediction.AnalyzeLive(def.Id, null, factors: null, ScadaTime.NowMs());
            var item = report.Items.FirstOrDefault(x => string.Equals(x.ActionId, def.Id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return ApiProblem.NotFound("动作不存在");
            var records = recorder.GetHistory(def.Id).TakeLast(200).ToArray();
            return Results.Ok(new ActionDegradationDetail(item, records, [], true));
        }).Produces<ActionDegradationDetail>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Read degradation diagnostics for one action (read-only)");

        // 离线试算：仅根据请求提供的定义、记录、基准与外部因素计算，不读实时、不读写基准文件、不写 PLC。
        group.MapPost("/analyze", (
            ActionDegradationAnalyzeRequest request) =>
        {
            if (request?.Definitions is null || request.Definitions.Count == 0)
                return EndpointHelpers.BadRequest("动作配置不能为空");
            if (request.Records is null || request.Records.Count == 0)
                return EndpointHelpers.BadRequest("分析记录不能为空");
            var defError = request.Definitions.Select(x => x.Validate()).FirstOrDefault(x => x.Length > 0);
            if (defError is not null && defError.Length > 0) return EndpointHelpers.BadRequest(defError);
            if (request.Contexts is not null)
            {
                foreach (var context in request.Contexts.Values)
                {
                    var error = (context ?? ActionOperatingContext.Empty).Validate();
                    if (error.Length > 0) return EndpointHelpers.BadRequest(error);
                }
            }
            if (request.Baselines is not null)
            {
                foreach (var baseline in request.Baselines)
                {
                    if (baseline is null || string.IsNullOrWhiteSpace(baseline.ActionId) ||
                        !double.IsFinite(baseline.BaselineMs) || baseline.BaselineMs <= 0)
                        return EndpointHelpers.BadRequest("基准数据非法");
                    var error = (baseline.Context ?? ActionOperatingContext.Empty).Validate();
                    if (error.Length > 0) return EndpointHelpers.BadRequest(error);
                }
            }
            var report = ActionPredictionService.AnalyzeOffline(
                request.Definitions, request.Records, request.Baselines, request.Factors, request.Contexts,
                request.NowTs, options: null, basis: "offline");
            return Results.Ok(report);
        }).Produces<ActionDegradationReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest)
            .MarkReadOnlyQuery()
            .WithSummary("Evaluate action degradation offline from supplied definitions, records and baselines (read-only)");

        var baselines = app.MapGroup("/api/action-timing/baselines")
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read));

        baselines.MapGet("", async (
            HttpContext http, string? actionId, ActionTimingRecorder recorder, ActionBaselineService store,
            CancellationToken cancellationToken) =>
        {
            var allowedIds = await AllowedActionIdsAsync(http, recorder.Definitions);
            return Results.Ok(store.List(actionId).Where(p => allowedIds.Contains(p.ActionId)).ToArray());
        }).Produces<IReadOnlyList<ActionBaselineProfile>>(StatusCodes.Status200OK)
            .WithSummary("List stored action health baselines by operating context (read-only)");

        baselines.MapPut("", async (
            ActionBaselineEstablishRequest request, HttpContext http, ActionTimingRecorder recorder,
            ActionBaselineService store, CancellationToken cancellationToken) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.ActionId))
                return EndpointHelpers.BadRequest("动作编号不能为空");
            var def = recorder.Definitions.FirstOrDefault(x =>
                string.Equals(x.Id, request.ActionId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (def is null) return ApiProblem.NotFound("动作不存在");
            if (await EndpointHelpers.RequireTagsAsync(http, [def.StartCondition.TagId, def.EndCondition.TagId],
                    AccessResource.Configuration, AccessAction.Configure, "配置动作基准") is { } denied)
                return denied;
            var context = request.Context ?? new ActionOperatingContext(DeviceModel: def.DeviceModel);
            if (string.IsNullOrWhiteSpace(context.DeviceModel) && !string.IsNullOrWhiteSpace(def.DeviceModel))
                context = context with { DeviceModel = def.DeviceModel };
            var contextError = context.Validate();
            if (contextError.Length > 0) return EndpointHelpers.BadRequest(contextError);
            try
            {
                var profile = store.Establish(
                    def.Id, def.Name, context, request.SamplesMs ?? [], request.StandardMs ?? def.StandardMs);
                return Results.Ok(profile);
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).Produces<ActionBaselineProfile>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Configuration, AccessAction.Configure))
            .MarkConfigurationWrite()
            .WithSummary("Establish an action health baseline for one operating context from measured samples");

        baselines.MapDelete("/{actionId}", async (
            string actionId, HttpContext http, string? deviceModel, string? recipe, string? load, string? condition,
            ActionTimingRecorder recorder, ActionBaselineService store, CancellationToken cancellationToken) =>
        {
            var def = recorder.Definitions.FirstOrDefault(x =>
                string.Equals(x.Id, actionId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (def is null) return ApiProblem.NotFound("动作不存在");
            if (await EndpointHelpers.RequireTagsAsync(http, [def.StartCondition.TagId, def.EndCondition.TagId],
                    AccessResource.Configuration, AccessAction.Configure, "配置动作基准") is { } denied)
                return denied;
            var context = new ActionOperatingContext(deviceModel, recipe, load, condition);
            var contextError = context.Validate();
            if (contextError.Length > 0) return EndpointHelpers.BadRequest(contextError);
            return Results.Ok(new ActionBaselineRemoveResult(store.Remove(def.Id, context)));
        }).Produces<ActionBaselineRemoveResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Configuration, AccessAction.Configure))
            .MarkConfigurationWrite()
            .WithSummary("Remove the stored action health baseline for one operating context");
    }

    private static async Task<HashSet<string>> AllowedActionIdsAsync(
        HttpContext http, IReadOnlyList<ActionDefinition> definitions)
    {
        var tags = definitions
            .SelectMany(x => new[] { x.StartCondition.TagId, x.EndCondition.TagId })
            .Distinct().ToArray();
        if (tags.Length == 0) return [];
        var access = await http.GetAccessAsync();
        var allowedTags = tags.Where(t => access.AllowsTag(AccessResource.History, AccessAction.Read, t)).ToHashSet();
        return definitions
            .Where(d => allowedTags.Contains(d.StartCondition.TagId) && allowedTags.Contains(d.EndCondition.TagId))
            .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<HashSet<int>> AllowedTagsAsync(
        HttpContext http, IEnumerable<ActionDefinition> definitions, AccessAction action)
    {
        var tags = definitions
            .SelectMany(x => new[] { x.StartCondition.TagId, x.EndCondition.TagId })
            .ToHashSet();
        if (tags.Count == 0) return [];
        var access = await http.GetAccessAsync();
        return tags.Where(t => access.AllowsTag(AccessResource.History, action, t)).ToHashSet();
    }
}