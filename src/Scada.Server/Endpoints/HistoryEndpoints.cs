using Microsoft.EntityFrameworkCore;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.History;
using Scada.Server.Auth;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Endpoints;

public sealed record HistorySnapshotItem(int TagId, double? Value, TagQuality? Quality, long? SourceTs, string? Error, string? Text = null, bool Simulated = false);
public sealed record HistoryRangeResponse(string Resolution, bool Downsampled, int PointLimit, IReadOnlyList<HistorySeries> Series, IReadOnlyList<HistoryGap> Gaps, IReadOnlyList<HistoryHoldEvidence>? Holds = null);
public sealed record HistorySnapshotResponse(long Ts, int Found, IReadOnlyList<HistorySnapshotItem> Items);
public sealed record HistoryQuarantineRepairRequest(string? Content, string? Note);

public static class HistoryEndpoints
{
    public static void MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/history", async (
            string? tagIds,
            string? from,
            string? to,
            string? resolution,
            int? maxPoints,
            int? pixelWidth,
            bool? exact,
            HttpContext http,
            HistoryQueryService queryService,
            CancellationToken cancellationToken) =>
        {
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0)
            {
                return EndpointHelpers.BadRequest("请指定 tagIds");
            }

            if (ids.Length > 50)
            {
                return EndpointHelpers.BadRequest("单次最多查询 50 个测点");
            }

            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.History, AccessAction.Playback, "查询历史") is { } denied) return denied;

            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromHours(1).TotalMilliseconds);
            if (toMs < fromMs)
            {
                return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            }

            if (toMs - fromMs > (long)TimeSpan.FromDays(366).TotalMilliseconds)
            {
                return EndpointHelpers.BadRequest("查询跨度不能超过一年");
            }

            if (string.Equals(resolution, nameof(HistoryResolution.Raw), StringComparison.OrdinalIgnoreCase))
            {
                // 长时间窗局部核查：只读取框选区间内的原始记录；跨度限制与自动原始查询一致。
                if (toMs - fromMs > (long)TimeSpan.FromHours(6).TotalMilliseconds)
                {
                    return EndpointHelpers.BadRequest("原始数据查询区间不能超过 6 小时，请缩小框选范围");
                }
                var rawLimit = exact == true ? Math.Max(1, queryService.QueryMaxReadPoints) : 0;
                var raw = await queryService.QueryRawExactResultAsync(ids, fromMs, toMs, cancellationToken, rawLimit);
                return Results.Ok(new HistoryRangeResponse(raw.Resolution.ToString(), raw.Downsampled, raw.PointLimit, raw.Series, raw.Gaps ?? [], raw.Holds ?? []));
            }

            // 返回点数由服务端按时间跨度 + 绘图区像素宽度决定（单曲线默认 ≤ 5000 点，显式 maxPoints 按总预算解释）。
            var result = await queryService.QueryAsync(
                ids, fromMs, toMs, cancellationToken, maxPoints ?? 0, pixelWidth ?? 0);
            return Results.Ok(new HistoryRangeResponse(result.Resolution.ToString(), result.Downsampled, result.PointLimit, result.Series, result.Gaps ?? [], result.Holds ?? []));
        }).Produces<HistoryRangeResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);

        // 历史复盘：返回指定时刻之前每个测点的最后一条原始采样，用于还原整幅运行画面。
        // 原始与小时汇总对账：同一工厂时区小时边界逐桶比较，返回不一致桶及差异原因。
        app.MapGet("/api/history/reconcile", async (
            string? tagIds,
            string? from,
            string? to,
            HttpContext http,
            HistoryQueryService queryService,
            CancellationToken cancellationToken) =>
        {
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (ids.Length > 50) return EndpointHelpers.BadRequest("单次最多查询 50 个测点");
            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.History, AccessAction.Playback, "对账历史") is { } denied) return denied;
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromHours(24).TotalMilliseconds);
            if (toMs < fromMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (toMs - fromMs > (long)TimeSpan.FromDays(31).TotalMilliseconds) return EndpointHelpers.BadRequest("对账区间不能超过 31 天");
            return Results.Ok(await queryService.ReconcileHourlyAsync(ids, fromMs, toMs, cancellationToken));
        }).Produces<HistoryReconcileReport>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("Reconcile raw samples with hourly aggregates on identical hour boundaries");

        app.MapGet("/api/history/snapshot", async (
            string? tagIds,
            long? ts,
            HttpContext http,
            HistoryQueryService queryService,
            IDbContextFactory<ConfigDbContext> factory,
            CancellationToken cancellationToken) =>
        {
            if (ts is not long at || at <= 0) return EndpointHelpers.BadRequest("请指定复盘时刻 ts（毫秒时间戳）");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (at > now + 60000) return EndpointHelpers.BadRequest("复盘时刻不能晚于当前时间");

            var requested = EndpointHelpers.ParseIds(tagIds);
            if (requested.Length > 300) return EndpointHelpers.BadRequest("单次最多还原 300 个测点");
            var access = await http.GetAccessAsync();
            var visible = requested.Where(id => access.AllowsTag(AccessResource.History, AccessAction.Playback, id)).ToArray();
            if (visible.Length == 0) return Results.Ok(new HistorySnapshotResponse(at, 0, Array.Empty<HistorySnapshotItem>()));

            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var tags = await db.Tags.AsNoTracking()
                .Where(x => visible.Contains(x.Id))
                .Select(x => new { x.Id, x.ArchiveMode })
                .ToListAsync(cancellationToken);
            var archived = tags.Where(x => x.ArchiveMode != ArchiveMode.None).Select(x => x.Id).ToArray();
            var rows = archived.Length == 0
                ? Array.Empty<HistoryValue>()
                : (await queryService.SnapshotAsync(archived, at, cancellationToken)).ToArray();
            var values = rows.ToDictionary(x => x.TagId);
            var items = tags.Select(tag =>
            {
                if (tag.ArchiveMode == ArchiveMode.None) return new HistorySnapshotItem(tag.Id, null, null, null, "未配置历史存储");
                var row = values.GetValueOrDefault(tag.Id);
                return row is null
                    ? new HistorySnapshotItem(tag.Id, null, null, null, "该时刻之前没有历史数据")
                    : new HistorySnapshotItem(tag.Id, row.Value, row.Quality, row.Ts, null, row.Text, row.Simulated);
            }).OrderBy(x => x.TagId).ToArray();
            return Results.Ok(new HistorySnapshotResponse(at, values.Count, items));
        }).Produces<HistorySnapshotResponse>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("Restore the last historical sample of each tag before a timestamp");
        app.MapGet("/api/history/analysis", async (
            string? tagIds,
            string? from,
            string? to,
            HttpContext http,
            HistoryQueryService queryService,
            IDbContextFactory<ConfigDbContext> factory,
            CancellationToken cancellationToken) =>
        {
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (ids.Length > 20) return EndpointHelpers.BadRequest("单次最多分析 20 个测点");
            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.History, AccessAction.Playback, "查询历史分析") is { } denied) return denied;
            await using (var db = await factory.CreateDbContextAsync(cancellationToken))
            {
                if (await db.Tags.AsNoTracking().AnyAsync(x => ids.Contains(x.Id) && x.DataType == TagDataType.String, cancellationToken))
                    return EndpointHelpers.BadRequest("字符串测点不支持历史分析");
            }

            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromHours(1).TotalMilliseconds);
            if (toMs < fromMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (toMs - fromMs > (long)TimeSpan.FromHours(24).TotalMilliseconds) return EndpointHelpers.BadRequest("历史分析区间不能超过 24 小时");

            var raw = await queryService.QueryRawExactResultAsync(ids, fromMs, toMs, cancellationToken);
            var gaps = raw.Gaps ?? [];
            var analyzed = HistoryAnalysis.Analyze(raw.Series, fromMs, toMs, gaps: gaps, holds: raw.Holds).ToDictionary(x => x.TagId);
            var tags = ids.Select(id => analyzed.TryGetValue(id, out var item)
                ? item
                : new HistoryTagAnalysis(id, 0, 0, toMs - fromMs, 0, 0, null, null, null, 0, [], false)).ToList();
            return Results.Ok(new HistoryAnalysisResult(fromMs, toMs, nameof(HistoryResolution.Raw), tags, gaps, raw.Holds ?? []));
        }).Produces<HistoryAnalysisResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);

        app.MapGet("/api/history/drift", async (
            string? tagIds,
            string? from,
            string? to,
            int? baselineHours,
            int? recentHours,
            int? minSamples,
            HttpContext http,
            [Microsoft.AspNetCore.Mvc.FromServices] TrendDriftService drift,
            IDbContextFactory<ConfigDbContext> factory,
            CancellationToken cancellationToken) =>
        {
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (ids.Length > 20) return EndpointHelpers.BadRequest("单次最多分析 20 个测点");
            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.History, AccessAction.Playback, "查询趋势漂移") is { } denied) return denied;
            await using (var db = await factory.CreateDbContextAsync(cancellationToken))
            {
                if (await db.Tags.AsNoTracking().AnyAsync(x => ids.Contains(x.Id) && x.DataType == TagDataType.String, cancellationToken))
                    return EndpointHelpers.BadRequest("字符串测点不支持趋势漂移分析");
            }
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromHours(24).TotalMilliseconds);
            if (toMs < fromMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (toMs - fromMs > (long)TimeSpan.FromDays(31).TotalMilliseconds) return EndpointHelpers.BadRequest("趋势漂移区间不能超过 31 天");
            return Results.Ok(await drift.AnalyzeAsync(ids, fromMs, toMs, baselineHours ?? 72, recentHours ?? 24, minSamples ?? 20, cancellationToken));
        }).RequireAuthorization(AccessPolicies.View).Produces<TrendDriftReport>();

        app.MapGet("/api/history/drift/validation", async (
            string? tagIds,
            string? from,
            string? to,
            int? baselineHours,
            int? recentHours,
            int? minSamples,
            HttpContext http,
            [Microsoft.AspNetCore.Mvc.FromServices] TrendDriftService drift,
            IDbContextFactory<ConfigDbContext> factory,
            CancellationToken cancellationToken) =>
        {
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (ids.Length > 20) return EndpointHelpers.BadRequest("单次最多分析 20 个测点");
            if (await EndpointHelpers.RequireTagsAsync(http, ids, AccessResource.History, AccessAction.Playback, "校验趋势漂移") is { } denied) return denied;
            await using (var db = await factory.CreateDbContextAsync(cancellationToken))
            {
                if (await db.Tags.AsNoTracking().AnyAsync(x => ids.Contains(x.Id) && x.DataType == TagDataType.String, cancellationToken))
                    return EndpointHelpers.BadRequest("字符串测点不支持趋势漂移分析");
            }
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(7).TotalMilliseconds);
            if (toMs < fromMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (toMs - fromMs > (long)TimeSpan.FromDays(31).TotalMilliseconds) return EndpointHelpers.BadRequest("趋势漂移校验区间不能超过 31 天");
            return Results.Ok(await drift.ValidateAsync(ids, fromMs, toMs, baselineHours ?? 72, recentHours ?? 24, minSamples ?? 20, cancellationToken));
        }).RequireAuthorization(AccessPolicies.View).Produces<TrendDriftValidationReport>();

        // 历史暂存损坏隔离记录：查看哪一段、哪一行损坏、涉及哪些测点/时间、是否可修复及恢复状态。
        app.MapGet("/api/history/quarantine", (string? status, HistoryQuarantineService quarantine) =>
        {
            try { return Results.Ok(quarantine.List(status)); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Playback))
            .Produces<HistoryQuarantineList>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("List quarantined history corruption records");

        app.MapGet("/api/history/quarantine/{id}", (string id, HistoryQuarantineService quarantine) =>
        {
            try { return Results.Ok(quarantine.Get(id)); }
            catch (KeyNotFoundException) { return ApiProblem.NotFound("未找到历史隔离记录"); }
        }).RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Playback))
            .Produces<HistoryQuarantineDetail>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("Get one quarantined history corruption record with raw content");

        app.MapPost("/api/history/quarantine/{id}/validate", (string id, HistoryQuarantineRepairRequest? request, HistoryQuarantineService quarantine) =>
        {
            try { return Results.Ok(quarantine.Validate(id, request?.Content)); }
            catch (KeyNotFoundException) { return ApiProblem.NotFound("未找到历史隔离记录"); }
        }).RequireAuthorization(AccessPolicies.For(AccessResource.History, AccessAction.Playback))
            .Produces<HistoryQuarantineValidationResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkReadOnlyQuery()
            .WithSummary("Validate manually repaired content for a quarantined history record");

        app.MapPost("/api/history/quarantine/{id}/reimport", async (
            string id,
            HistoryQuarantineRepairRequest? request,
            HttpContext http,
            HistoryQuarantineService quarantine,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await quarantine.ReimportAsync(id, request?.Content, http.User.GetUserName(), request?.Note, cancellationToken);
                if (result.Ok) return Results.Ok(result);
                if (result.Record is { RecoveryStatus: HistoryQuarantineStatus.Reimported })
                    return ApiProblem.Conflict(result.Message, code: "already_reimported");
                return Results.Ok(result);
            }
            catch (KeyNotFoundException) { return ApiProblem.NotFound("未找到历史隔离记录"); }
        }).RequireAuthorization(AccessPolicies.GlobalSystem)
            .Produces<HistoryQuarantineReimportResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict)
            .MarkConfigurationWrite()
            .WithSummary("Validate and reimport manually repaired quarantined history data");
    }
}
