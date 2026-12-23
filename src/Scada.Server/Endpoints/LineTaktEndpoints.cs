using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Engine.LineTakt;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record LineTaktAnalyzeRequest(
    IReadOnlyList<StationDefinition>? Definitions,
    IReadOnlyList<StationCycleSample>? Samples,
    long? From = null,
    long? To = null,
    long? GeneratedTs = null);

public sealed record LineTaktSampleImportRequest(IReadOnlyList<StationCycleSample> Samples);

/// <summary>
/// 生产节拍瓶颈分析 API。分析、试算、示例全部只读，样本导入与工站拓扑写入只落服务端内存/JSON，
/// 不触碰 PLC 或控制链路；所有产能收益均标注为仿真估算而非实际收益。
/// </summary>
public static class LineTaktEndpoints
{
    public static void MapLineTaktEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/line-takt")
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read));

        group.MapGet("", async (HttpContext http, long? from, long? to, LineTaktService service, CancellationToken ct) =>
        {
            var report = service.Analyze(from, to);
            var allowed = await AllowedStationIdsAsync(http, report.Stations);
            return Results.Ok(FilterReport(report, allowed));
        }).Produces<LineTaktReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery()
            .WithSummary("Read the station takt bottleneck analysis report (read-only)");

        group.MapGet("/definitions", async (HttpContext http, LineTaktService service) =>
        {
            var access = await http.GetAccessAsync();
            return Results.Ok(service.Definitions.Where(d => StationAllowed(access, d)).ToArray());
        }).Produces<IReadOnlyList<StationDefinition>>(StatusCodes.Status200OK)
            .WithSummary("Read configured production line station definitions (read-only)");

        group.MapPut("/definitions", async (
            IReadOnlyList<StationDefinition> request, HttpContext http, LineTaktService service,
            CancellationToken cancellationToken) =>
        {
            if (request is null || request.Count == 0) return EndpointHelpers.BadRequest("工站配置不能为空");
            var error = request.Select(x => x.Validate()).FirstOrDefault(x => x.Length > 0);
            if (error is not null && error.Length > 0) return EndpointHelpers.BadRequest(error);
            if (request.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != request.Count)
                return EndpointHelpers.BadRequest("工站编号不能重复");
            if (request.Select(x => x.Sequence).Distinct().Count() != request.Count)
                return EndpointHelpers.BadRequest("工站顺序不能重复");

            foreach (var def in request)
            {
                var denied = def.DeviceId is int dev
                    ? await EndpointHelpers.RequireDeviceAsync(http, dev, AccessResource.Configuration,
                        AccessAction.Configure, "配置节拍工站")
                    : def.AreaId is int area
                        ? await EndpointHelpers.RequireAreaAsync(http, area, AccessResource.Configuration,
                            AccessAction.Configure, "配置节拍工站")
                        : null;
                if (denied is not null) return denied;
            }
            service.Store.Save(request);
            service.Reload();
            return Results.Ok(service.Definitions);
        }).Produces<IReadOnlyList<StationDefinition>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .RequireAuthorization(AccessPolicies.For(AccessResource.Configuration, AccessAction.Configure))
            .MarkConfigurationWrite()
            .WithSummary("Save station topology and standard takt definitions (configuration only, never writes to PLC)");

        group.MapGet("/example", () => Results.Ok(new
        {
            Definitions = LineTaktConfigStore.Example(),
            Samples = LineTaktConfigStore.ExampleSamples(),
            Source = "demo-synthetic",
            Note = "演示拓扑与合成节拍样本，非现场实测；仅用于界面与算法演示。",
            ReadOnly = true
        })).ProducesProblems()
            .MarkReadOnlyQuery()
            .WithSummary("Get a synthetic 5-station example topology and demo samples (read-only)");

        group.MapPost("/samples", async (
            LineTaktSampleImportRequest request, HttpContext http, LineTaktService service, CancellationToken ct) =>
        {
            if (request?.Samples is null || request.Samples.Count == 0)
                return EndpointHelpers.BadRequest("节拍样本不能为空");
            var access = await http.GetAccessAsync();
            var defs = service.Definitions;
            var allowed = await AllowedStationIdsAsync(http, defs);
            var imported = service.ObserveRange(request.Samples.Where(s =>
                string.IsNullOrWhiteSpace(s.StationId) || allowed.Contains(s.StationId)));
            return Results.Ok(new { Imported = imported, TotalSampleCount = service.SampleCount, ReadOnly = true });
        }).ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read))
            .MarkConfigurationWrite()
            .WithSummary("Import station takt samples into the in-memory analysis buffer (never writes to PLC)");

        // 纯内存试算：给定工站拓扑与样本直接产出只读报告，不落配置、不改内存缓冲、不触现场。
        app.MapPost("/api/line-takt/analyze", async (
            LineTaktAnalyzeRequest request, HttpContext http, LineTaktOptions options, CancellationToken ct) =>
        {
            if (request?.Definitions is null || request.Definitions.Count == 0)
                return EndpointHelpers.BadRequest("工站配置不能为空");
            var error = request.Definitions.Select(x => x.Validate()).FirstOrDefault(x => x.Length > 0);
            if (error is not null && error.Length > 0) return EndpointHelpers.BadRequest(error);
            if (request.Samples is null || request.Samples.Count == 0)
                return EndpointHelpers.BadRequest("节拍样本不能为空");
            var allowed = await AllowedStationIdsAsync(http, request.Definitions);
            var report = LineTaktService.AnalyzeOffline(request.Definitions, request.Samples,
                request.From, request.To, request.GeneratedTs, options);
            return Results.Ok(FilterReport(report, allowed));
        }).Produces<LineTaktReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden)
            .RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Read))
            .MarkReadOnlyQuery()
            .WithSummary("Run a pure in-memory bottleneck analysis without touching the field (read-only)");
    }

    private static async Task<HashSet<string>> AllowedStationIdsAsync(
        HttpContext http, IReadOnlyList<StationDefinition> definitions)
    {
        var access = await http.GetAccessAsync();
        return definitions.Where(d => StationAllowed(access, d))
            .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static bool StationAllowed(AccessContext access, StationDefinition def)
    {
        if (def.DeviceId is int dev) return access.AllowsDevice(AccessResource.History, AccessAction.Read, dev);
        if (def.AreaId is int area) return access.Allows(AccessResource.History, AccessAction.Read, area);
        return access.HasAny(Permission.View);
    }

    private static LineTaktReport FilterReport(LineTaktReport report, HashSet<string> allowed)
    {
        var stats = report.Stats.Where(s => allowed.Contains(s.StationId)).ToArray();
        var defs = report.Stations.Where(d => allowed.Contains(d.Id)).ToArray();
        var allowedIds = stats.Select(s => s.StationId).ToHashSet(StringComparer.Ordinal);
        var constraintAllowed = report.Bottleneck.ConstraintStationId is not null &&
                                allowedIds.Contains(report.Bottleneck.ConstraintStationId);
        var bottleneck = constraintAllowed ? report.Bottleneck : report.Bottleneck with
        {
            ConstraintStationId = null,
            ConstraintStationName = null,
            ConstraintOccupiedMs = null,
            Basis = "no-permission",
            Confidence = "restricted",
            Explanation = "当前账号无权访问约束工站，瓶颈结论已隐藏",
            NextBottleneckAfterImprovementId = null,
            NextBottleneckAfterImprovementName = null,
            UpstreamStarvation = report.Bottleneck.UpstreamStarvation.Where(x => allowedIds.Contains(x.StationId)).ToArray(),
            DownstreamBlocking = report.Bottleneck.DownstreamBlocking.Where(x => allowedIds.Contains(x.StationId)).ToArray(),
            CandidateStationIds = report.Bottleneck.CandidateStationIds.Where(allowed.Contains).ToArray()
        };
        return report with
        {
            Stations = defs,
            Stats = stats,
            Bottleneck = bottleneck,
            Recommendations = report.Recommendations.Where(r => allowedIds.Contains(r.StationId)).ToArray(),
            DataGaps = report.DataGaps.Where(g => !stats.Any(s => g.StartsWith(s.Name + "：", StringComparison.Ordinal))).ToArray()
        };
    }
}
