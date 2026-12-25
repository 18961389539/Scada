using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Control;
using Scada.Engine.History;
using Scada.Engine.Notifications;
using Scada.Server.Auth;
using Scada.Server.Control;
using Scada.Server.Endpoints;
using Scada.Server.Mcp;
using Scada.Server.Services;

namespace Scada.Server.External.Rest;

public static class ExternalRestEndpoints
{
    public const string Policy = "ExternalApi";

    public static void MapExternalRestEndpoints(this IEndpointRouteBuilder app)
    {
        // 独立开关必须真正决定路由是否注册；关闭后连 401/403 都不暴露，统一落到 404。
        if (app.ServiceProvider.GetService<IOptionsMonitor<ExternalIntegrationOptions>>()?.CurrentValue.Rest.Enabled == false)
        {
            // 独立开关关闭时显式返回 404，避免认证回退策略把未注册路由变成 401 暴露边界。
            app.Map("/api/v1/{**rest}", () => Results.NotFound()).AllowAnonymous();
            return;
        }
        var v1 = app.MapGroup("/api/v1")
            .RequireAuthorization(Policy)
            .AddEndpointFilter<ExternalRateLimitFilter>()
            .AddEndpointFilter<ExternalAuditFilter>()
            .AddEndpointFilter<ExternalResponseLimitFilter>()
            .AddEndpointFilter<ExternalDeprecationFilter>()
            .WithTags("External API v1");

        v1.MapGet("/meta", (HttpContext http, IOptionsMonitor<ExternalIntegrationOptions> opt) =>
        {
            var limits = opt.CurrentValue.Rest;
            return Results.Ok(new ExternalMetaView(
                ApiVersion: ExternalRestProtocol.Version,
                SupportedVersions: [ExternalRestProtocol.Version],
                Deprecated: false,
                ServerTime: DateTimeOffset.UtcNow,
                OpenApiUrl: "/openapi/external-v1.json",
                Sdk: new ExternalMetaSdk("javascript", "sdk/external-rest/scada-client.mjs", "1.0.0"),
                Headers: new ExternalMetaHeaders(
                    ExternalRestProtocol.VersionHeader, ApiProblem.VersionHeader, ExternalRestProtocol.TraceHeader,
                    CorrelationContext.HeaderName,
                    [ExternalRestProtocol.LimitHeader, ExternalRestProtocol.RemainingHeader, ExternalRestProtocol.ResetHeader],
                    "Retry-After", ExternalRestProtocol.MoreHeader, ExternalRestProtocol.NextHeader, "Idempotency-Key"),
                RateLimit: new ExternalMetaRateLimit(
                    http.GetExternalKey()?.RateLimitPerMinute ?? limits.DefaultRateLimitPerMinute, 60),
                Limits: new ExternalMetaLimits(limits.MaxRequestBytes, limits.MaxResponseBytes, 200, 200, 50, 366),
                DeprecationPolicy: new ExternalDeprecationPolicy(["Deprecation", "Sunset", "Link"], 180, "successor-version",
                    "A version or endpoint is retired only after a documented sunset window; responses carry Deprecation, Sunset and Link headers while deprecated."),
                Capabilities:
                [
                    "api-versioning", "openapi", "cursor-pagination", "idempotency-key", "webhooks",
                    "async-exports", "rate-limit-headers", "request-trace-id", "secret-rotation"
                ]));
        })
            .Produces<ExternalMetaView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("外部 API 能力、版本与弃用策略");

        v1.MapGet("/health", (INodeRole role) => Results.Ok(new ExternalHealthView("ok", role.IsActive, DateTimeOffset.UtcNow)))
            .Produces<ExternalHealthView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("健康检查");

        v1.MapGet("/tags", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            var visible = await VisibleTags(db, access).OrderBy(x => x.Id).ToListAsync(ct);
            return Results.Ok(visible.Select(TagDto).ToList());
        }).Produces<IReadOnlyList<ExternalTagView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("列出可见测点");

        v1.MapGet("/tags/page", async (string? cursor, int? limit, string? keyword, int? deviceId,
                TagDataType? dataType, string? unit, bool? writable, HttpContext http,
                IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            var take = limit ?? 50;
            if (take is < 1 or > 200) return ApiProblem.BadRequest("limit 须在 1～200 之间", code: "invalid_limit");
            if (keyword?.Length > 100 || unit?.Length > 50) return ApiProblem.BadRequest("查询参数过长", code: "invalid_query");
            if (deviceId is <= 0) return ApiProblem.BadRequest("deviceId 必须为正整数", code: "invalid_query");
            var fingerprint = ExternalCursor.Fingerprint("tags", CallerOwner(http), keyword?.Trim(), deviceId, dataType, unit?.Trim(), writable);
            long afterId = 0;
            if (!string.IsNullOrWhiteSpace(cursor) && !ExternalCursor.TryDecode(cursor, "tags", fingerprint, out afterId, out _))
                return ApiProblem.BadRequest("cursor 无效或与当前筛选条件不匹配", code: "invalid_cursor");
            var access = await http.GetAccessAsync();
            await using var db = await factory.CreateDbContextAsync(ct);
            IQueryable<Tag> query = VisibleTags(db, access).Where(x => x.Id > afterId);
            if (deviceId is int device) query = query.Where(x => x.DeviceId == device);
            if (dataType is not null) query = query.Where(x => x.DataType == dataType);
            if (writable is not null) query = query.Where(x => x.Writable == writable);
            if (!string.IsNullOrWhiteSpace(unit))
            {
                var exactUnit = unit.Trim();
                query = query.Where(x => x.Unit == exactUnit);
            }
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var text = keyword.Trim();
                query = query.Where(x => x.Name.Contains(text) || (x.Description != null && x.Description.Contains(text)));
            }
            var rows = await query.OrderBy(x => x.Id).Take(take + 1).ToListAsync(ct);
            var hasMore = rows.Count > take;
            var items = rows.Take(take).Select(TagDto).ToList();
            var next = hasMore && items.Count > 0
                ? ExternalCursor.Encode("tags", items[^1].Id, 0, fingerprint)
                : null;
            http.Response.Headers[ExternalRestProtocol.MoreHeader] = hasMore ? "true" : "false";
            if (next is not null) http.Response.Headers[ExternalRestProtocol.NextHeader] = next;
            return Results.Ok(new ExternalCursorPage<ExternalTagView>(items, next, hasMore));
        }).Produces<ExternalCursorPage<ExternalTagView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("游标分页列出可见测点");

        v1.MapGet("/tags/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.View, id)) return Results.NotFound();
            await using var db = await factory.CreateDbContextAsync(ct);
            var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            return tag is null ? Results.NotFound() : Results.Ok(TagDto(tag));
        }).Produces<ExternalTagView>(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("获取单个测点");

        v1.MapGet("/realtime", async (string? tagIds, HttpContext http, IRealtimeCache cache, IConfigSnapshot config) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var ids = EndpointHelpers.ParseIds(tagIds);
            var values = ids.Length == 0 ? cache.Snapshot().Values.OrderBy(x => x.TagId).ToList() : cache.GetMany(ids);
            var now = ScadaTime.NowMs();
            return Results.Ok(values.Where(x => access.CanTag(Permission.View, x.TagId)).Select(value => ValueDto(value, config, now)).ToList());
        }).Produces<IReadOnlyList<ExternalValueView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("当前值（查询参数；过期值质量降级为 Bad 并标记 stale）");

        v1.MapPost("/realtime/batch", async (RealtimeBatchRequest request, HttpContext http, IRealtimeCache cache, IConfigSnapshot config) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            if (request.TagIds is null || request.TagIds.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (request.TagIds.Length > 500) return EndpointHelpers.BadRequest("单次最多 500 个测点");
            if (request.TagIds.Any(id => id <= 0)) return EndpointHelpers.BadRequest("tagIds 必须为正整数");
            var access = await http.GetAccessAsync();
            var values = cache.GetMany(request.TagIds.Distinct().ToArray());
            var now = ScadaTime.NowMs();
            return Results.Ok(values.Where(x => access.CanTag(Permission.View, x.TagId)).Select(value => ValueDto(value, config, now)).ToList());
        }).Produces<IReadOnlyList<ExternalValueView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("当前值（批量；过期值质量降级为 Bad 并标记 stale）").MarkReadOnlyQuery();

        v1.MapGet("/history", async (string? tagIds, string? from, string? to, HttpContext http, HistoryQueryService query, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var ids = EndpointHelpers.ParseIds(tagIds);
            if (ids.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
            if (ids.Length > 50) return EndpointHelpers.BadRequest("单次最多查询 50 个测点");
            if (await EndpointHelpers.RequireTagsAsync(http, ids, Permission.View, "外部历史查询") is { } areaDenied) return areaDenied;
            var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromHours(1).TotalMilliseconds);
            if (toMs < fromMs) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (toMs - fromMs > (long)TimeSpan.FromDays(366).TotalMilliseconds) return EndpointHelpers.BadRequest("查询跨度不能超过一年");
            var result = await query.QueryAsync(ids, fromMs, toMs, ct, HistoryDownsampler.DefaultMaxPoints);
            return Results.Ok(new ExternalHistoryView(result.Resolution.ToString(), result.Downsampled, result.PointLimit, result.Series));
        }).Produces<ExternalHistoryView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout)
            .WithSummary("历史查询");

        v1.MapGet("/alarms", async (string? from, string? to, bool? activeOnly, int? limit, HttpContext http, AlarmService alarms, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadAlarms) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var realtime = activeOnly == true;
            long? toMs = realtime && string.IsNullOrWhiteSpace(to) ? null : EndpointHelpers.ParseTime(to, now);
            long? fromMs = realtime && string.IsNullOrWhiteSpace(from) ? null : EndpointHelpers.ParseTime(from, (toMs ?? now) - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            if (fromMs is long fromValue && toMs is long toValue)
            {
                if (toValue < fromValue) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
                if (toValue - fromValue > (long)TimeSpan.FromDays(366).TotalMilliseconds)
                    return EndpointHelpers.BadRequest("查询跨度不能超过一年");
            }
            var take = Math.Clamp(limit ?? 200, 1, 2000);
            // 与站内报警列表一致：可见区域条件下推到查询层，受限 API Key 也能取满 limit。
            var list = await alarms.QueryAsync(fromMs, toMs, activeOnly ?? false, take, ct, false, true, realtime,
                filter: AlarmEndpoints.VisibilityFilter(access, Permission.View));
            return Results.Ok(list.Select(x => AlarmEndpoints.View(x, access)).ToList());
        }).Produces<IReadOnlyList<object>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("报警列表");

        v1.MapGet("/alarms/page", async (string? cursor, int? limit, string? from, string? to, bool? activeOnly,
                HttpContext http, AlarmService alarms, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadAlarms) is { } denied) return denied;
            var take = limit ?? 50;
            if (take is < 1 or > 200) return ApiProblem.BadRequest("limit 须在 1～200 之间", code: "invalid_limit");
            var access = await http.GetAccessAsync();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var realtime = activeOnly == true;
            long? toMs = realtime && string.IsNullOrWhiteSpace(to) ? null : EndpointHelpers.ParseTime(to, now);
            long? fromMs = realtime && string.IsNullOrWhiteSpace(from) ? null : EndpointHelpers.ParseTime(from, (toMs ?? now) - (long)TimeSpan.FromDays(1).TotalMilliseconds);
            if (fromMs is long f && toMs is long t && t < f) return EndpointHelpers.BadRequest("结束时间不能早于开始时间");
            if (fromMs is long f2 && toMs is long t2 && t2 - f2 > (long)TimeSpan.FromDays(366).TotalMilliseconds)
                return EndpointHelpers.BadRequest("查询跨度不能超过一年");
            var fingerprint = ExternalCursor.Fingerprint("alarms", CallerOwner(http), activeOnly == true, fromMs, toMs);
            long beforeStart = 0;
            long beforeId = 0;
            if (!string.IsNullOrWhiteSpace(cursor) && !ExternalCursor.TryDecode(cursor, "alarms", fingerprint, out beforeStart, out beforeId))
                return ApiProblem.BadRequest("cursor 无效或与当前筛选条件不匹配", code: "invalid_cursor");
            var rows = await alarms.QueryAsync(fromMs, toMs, activeOnly ?? false, take + 1, ct, false, true, realtime,
                filter: AlarmEndpoints.VisibilityFilter(access, Permission.View),
                beforeStartTs: cursor is null ? null : beforeStart,
                beforeId: cursor is null ? null : checked((int)beforeId));
            var hasMore = rows.Count > take;
            var pageRows = rows.Take(take).ToList();
            var next = hasMore && pageRows.Count > 0
                ? ExternalCursor.Encode("alarms", pageRows[^1].StartTs, pageRows[^1].Id, fingerprint)
                : null;
            http.Response.Headers[ExternalRestProtocol.MoreHeader] = hasMore ? "true" : "false";
            if (next is not null) http.Response.Headers[ExternalRestProtocol.NextHeader] = next;
            return Results.Ok(new ExternalCursorPage<object>(pageRows.Select(x => AlarmEndpoints.View(x, access)).ToList(), next, hasMore));
        }).Produces<ExternalCursorPage<object>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("游标分页查询报警");

        v1.MapPost("/commands", async (ExternalCommandRequest request, HttpContext http, ControlCommandService commands, IConfigSnapshot config, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            if (request.TagId <= 0) return EndpointHelpers.BadRequest("请指定测点");
            Guid? resolved = request.RequestId == Guid.Empty || request.CommandId == Guid.Empty
                ? null
                : IdempotentWrite.ResolveCommandId(http, request.RequestId, request.CommandId);
            if (resolved is not Guid requestId || requestId == Guid.Empty)
                return EndpointHelpers.BadRequest("请提供命令号，重复提交须使用同一命令号");
            if (!(await http.GetAccessAsync()).CanTag(Permission.Control, request.TagId))
                return await Audit.ForbidAsync(http, request.Text is null ? $"外部控制：测点 #{request.TagId} = {request.Value}" : $"外部控制：测点 #{request.TagId} 写入文本", "无权控制该区域的测点", "Tag", request.TagId);
            var actor = new ControlActor(http.User.GetUserId(), http.User.GetUserName());
            var origin = actor.UserId is null ? ControlOrigin.External : ControlOrigin.Operator;
            using var commandScope = string.IsNullOrWhiteSpace(AuditContext.CurrentCommandId)
                ? AuditContext.WithMetadata(null, requestId.ToString())
                : null;
            var result = await commands.SubmitAsync(new ControlSubmission(request.TagId, request.Value, actor, origin,
                "外部 REST API", request.Confirmed, requestId, Text: request.Text), ct);
            var error = ControlHttp.MapError(http, result, request.TagId, config);
            return Results.Ok(new ExternalCommandView(result.Success, result.Message, result.ReadBack, result.CommandId,
                result.Outcome, result.Pending, result.ApprovalId, result.Refusals, result.ErrorCode, result.CorrelationId,
                error?.Category, error?.Retryable, error?.TraceId, error?.Details, error));
        }).Produces<ExternalCommandView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests)
            .WithSummary("下发控制（走现场控制闭环；不可写测点返回 success=false 与 refusals）").RequireControlSession();

        // ── 异步导出：复用 HistoryJobService 的持久化、配额、并发与结果大小上限 ──
        v1.MapPost("/exports", async (ExternalExportRequest request, HttpContext http, HistoryJobService historyJobs, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var validation = ValidateExportRequest(request);
            if (validation is not null) return validation;
            var ids = request.TagIds!.Distinct().ToArray();
            if (await EndpointHelpers.RequireTagsAsync(http, ids, Permission.View, "外部异步导出") is { } areaDenied) return areaDenied;
            var enqueued = await historyJobs.EnqueueAsync(
                new HistoryJobSpec(ids, request.From, request.To, request.Resolution, request.MaxPoints),
                ExportOwnerKey(http), http.User.GetUserId(), CreatedBy(http), CostTaskPriority.Low, ct);
            if (enqueued.Denial is { } denial) return CostControlHttp.Problem(denial, http.Response);
            var view = ExportView(http, enqueued.Job!);
            http.Response.Headers.Location = view.StatusUrl;
            http.Response.Headers.RetryAfter = "2";
            return Results.Json(view, statusCode: StatusCodes.Status202Accepted);
        }).Produces<ExternalExportView>(StatusCodes.Status202Accepted)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable)
            .WithSummary("提交异步历史导出").MarkReadOnlyQuery();

        v1.MapGet("/exports/{id}", async (string id, HttpContext http, HistoryJobService historyJobs, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var snapshot = await historyJobs.GetAsync(id, ExportOwnerKey(http), false, ct);
            return snapshot is null
                ? ApiProblem.NotFound("导出任务不存在", code: "export_not_found")
                : Results.Ok(ExportView(http, snapshot.Job));
        }).Produces<ExternalExportView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .WithSummary("查询异步导出状态");

        v1.MapGet("/exports/{id}/result", async (string id, string? format, HttpContext http, HistoryJobService historyJobs,
                IOptionsMonitor<ExternalIntegrationOptions> opt, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var snapshot = await historyJobs.GetAsync(id, ExportOwnerKey(http), false, ct);
            if (snapshot is null) return ApiProblem.NotFound("导出任务不存在", code: "export_not_found");
            var job = snapshot.Job;
            if (job.Status is HistoryJobStatuses.Queued or HistoryJobStatuses.Running)
            {
                http.Response.Headers.RetryAfter = "1";
                return Results.Json(ExportView(http, job), statusCode: StatusCodes.Status202Accepted);
            }
            if (job.Status == HistoryJobStatuses.Failed)
                return ApiProblem.Conflict(job.FailureReason ?? "导出任务失败", code: job.ErrorCode ?? "export_failed");
            if (job.Status == HistoryJobStatuses.Cancelled)
                return ApiProblem.Conflict("导出任务已取消", code: "export_cancelled");
            if (snapshot.Result is null)
                return ApiProblem.Conflict("导出任务没有可用结果", code: "export_no_result");
            var selected = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();
            if (selected == "json") return Results.Ok(snapshot.Result);
            if (selected != "csv") return ApiProblem.BadRequest("format 仅支持 json 或 csv", code: "invalid_format");
            var csv = BuildHistoryCsv(snapshot.Result);
            var limit = Math.Max(1024, opt.CurrentValue.Rest.MaxResponseBytes);
            var bytes = Encoding.UTF8.GetByteCount(csv);
            if (bytes > limit)
                return ApiProblem.Create(StatusCodes.Status413PayloadTooLarge, "output_limit_exceeded",
                    $"导出结果 {bytes} 字节超过上限 {limit} 字节，请缩小时间范围或减少测点。",
                    ScadaErrorCategory.Business, extra: [("bytes", bytes), ("maxResponseBytes", limit)]);
            return Results.Text(csv, "text/csv; charset=utf-8");
        }).Produces<HistoryRangeResponse>(StatusCodes.Status200OK)
            .Produces<ExternalExportView>(StatusCodes.Status202Accepted)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status413PayloadTooLarge)
            .WithSummary("获取异步导出结果（json 或 csv）");

        v1.MapPost("/exports/{id}/cancel", async (string id, HttpContext http, HistoryJobService historyJobs, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadHistory) is { } denied) return denied;
            var (job, error, found) = await historyJobs.CancelAsync(id, ExportOwnerKey(http), false, ct);
            if (!found) return ApiProblem.NotFound("导出任务不存在", code: "export_not_found");
            if (error is not null) return ApiProblem.Conflict(error, code: "export_not_cancellable");
            return Results.Ok(ExportView(http, job!));
        }).Produces<ExternalExportView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict)
            .WithSummary("取消排队或运行中的异步导出").MarkReadOnlyQuery();

        // ── Webhook：复用通知通道加密存储与持久化发件箱重试/幂等投递 ──
        v1.MapPost("/webhooks", async (CreateWebhookRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
                ISecretProtector secrets, IOptions<ScadaSettings> settings, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var areaError = await ValidateWebhookAreaAsync(access, request.AreaId, factory, ct);
            if (areaError.error is not null) return ApiProblem.BadRequest(areaError.error, code: "invalid_area");
            var areaId = areaError.areaId;
            if (!Enum.IsDefined(request.MinLevel)) return ApiProblem.BadRequest("minLevel 无效", code: "invalid_level");
            var timeout = request.TimeoutMs ?? 5000;
            if (timeout is < 500 or > 30_000) return ApiProblem.BadRequest("timeoutMs 须在 500～30000 之间", code: "invalid_timeout");
            var url = request.Url?.Trim();
            var outboundError = NotificationOutboundPolicy.ValidateHttpUrl(url, settings.Value);
            if (outboundError is not null) return ApiProblem.BadRequest(outboundError, code: "invalid_webhook_url");
            var secret = string.IsNullOrWhiteSpace(request.Secret)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()
                : request.Secret.Trim();
            if (secret.Length is < 16 or > 2000)
                return ApiProblem.BadRequest("Webhook 密钥须为 16～2000 字符", code: "invalid_webhook_secret");
            var prefix = WebhookPrefix(http);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var channelName = prefix + "ch-" + suffix;
            var requestedName = string.IsNullOrWhiteSpace(request.Name)
                ? "wh"
                : request.Name.Trim().Replace(":", "-", StringComparison.Ordinal);
            if (requestedName.Length > 32) requestedName = requestedName[..32];
            var routeName = prefix + "wh-" + requestedName + "-" + suffix;
            if (routeName.Length > 100) routeName = prefix + "wh-" + suffix;
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var channel = new NotificationChannel
            {
                Name = channelName,
                Type = NotificationChannelType.Webhook,
                Enabled = true,
                Revision = 1,
                SettingsJson = new NotificationChannelSettings
                {
                    Url = url,
                    HeaderName = "X-Scada-Webhook-Secret",
                    SupportsIdempotency = true,
                    TimeoutMs = timeout
                }.ToJson(),
                SecretProtected = secrets.Protect(secret)
            };
            db.NotificationChannels.Add(channel);
            await db.SaveChangesAsync(ct);
            var route = new NotificationRoute
            {
                Name = routeName,
                Enabled = true,
                ChannelId = channel.Id,
                AreaId = areaId,
                MinLevel = request.MinLevel,
                Recipients = "",
                OnRaise = true,
                OnRecover = request.OnRecover,
                Revision = 1
            };
            db.NotificationRoutes.Add(route);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            http.Response.Headers.Location = $"/api/v1/webhooks/{route.Id}";
            return Results.Json(new ExternalWebhookCreatedView(WebhookView(route, channel), secret, "X-Scada-Webhook-Secret"),
                statusCode: StatusCodes.Status201Created);
        }).Produces<ExternalWebhookCreatedView>(StatusCodes.Status201Created)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("创建报警 Webhook 订阅（密钥仅返回一次）").MarkConfigurationWrite();

        v1.MapGet("/webhooks", async (HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await LoadOwnedWebhooksAsync(db, http, ct);
            return Results.Ok(rows.Select(x => WebhookView(x.Route, x.Channel)).ToList());
        }).Produces<IReadOnlyList<ExternalWebhookView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("列出当前调用方的 Webhook 订阅");

        v1.MapGet("/webhooks/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            var row = await LoadOwnedWebhookAsync(factory, http, id, ct);
            return row is null ? Results.NotFound() : Results.Ok(WebhookView(row.Route, row.Channel));
        }).Produces<ExternalWebhookView>(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("获取单个 Webhook 订阅");

        v1.MapDelete("/webhooks/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = (await OwnedWebhookQuery(db, http, id).ToListAsync(ct)).FirstOrDefault();
            if (row is null) return Results.NotFound();
            db.NotificationRoutes.Remove(row.Route);
            db.NotificationChannels.Remove(row.Channel);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("删除当前调用方的 Webhook 订阅").MarkConfigurationWrite();

        v1.MapPost("/webhooks/{id:int}/test", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
                AlarmNotificationDispatcher dispatcher, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.Write) is { } denied) return denied;
            var row = await LoadOwnedWebhookAsync(factory, http, id, ct);
            if (row is null) return Results.NotFound();
            try
            {
                await dispatcher.SendTestAsync(row.Channel, [], ct);
                return Results.Ok(new { success = true, message = "Webhook test delivered." });
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return Results.Ok(new { success = false, message = ex.Message });
            }
        }).Produces(StatusCodes.Status200OK).Produces(StatusCodes.Status404NotFound)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .WithSummary("测试 Webhook 投递").MarkConfigurationWrite();
    }

    public static void MapExternalAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/external").RequireAuthorization(AccessPolicies.GlobalSystem).AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("/status", async (HttpContext http, IOptionsMonitor<ExternalIntegrationOptions> opt, IOptions<McpOptions> mcpOptions, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var v = opt.CurrentValue;
            var tcpHost = http.RequestServices.GetService<Tcp.ExternalTcpHost>();
            var modbusHost = http.RequestServices.GetService<Slave.ModbusSlaveHost>();
            var iec104Host = http.RequestServices.GetService<Slave.Iec104ServerHost>();
            return Results.Ok(new
            {
                rest = new
                {
                    v.Rest.Enabled, v.Rest.AllowApiKey, v.Rest.AllowJwt, cors = v.Rest.CorsOrigins, v.Rest.DefaultRateLimitPerMinute,
                    v.Rest.MaxRequestBytes, v.Rest.MaxResponseBytes, v.Rest.SecretRotationGraceMinutes
                },
                tcp = new { v.Tcp.Enabled, v.Tcp.ListenAddress, v.Tcp.Port, v.Tcp.Tls, v.Tcp.MaxConnections, v.Tcp.IpAllowlist, connections = tcpHost?.ConnectionCount ?? 0 },
                opcUa = new { v.OpcUa.Enabled, v.OpcUa.EndpointUrl, v.OpcUa.SecurityModes, v.OpcUa.AllowAnonymous, v.OpcUa.AllowUsernamePassword, v.OpcUa.AllowWrite, running = http.RequestServices.GetService<OpcUa.ExternalOpcUaHost>()?.IsRunning ?? false, endpoint = http.RequestServices.GetService<OpcUa.ExternalOpcUaHost>()?.EndpointUrl },
                modbusSlave = new
                {
                    v.ModbusSlave.Enabled, v.ModbusSlave.ListenAddress, v.ModbusSlave.Port, v.ModbusSlave.UnitIds,
                    v.ModbusSlave.AutoAddressing, v.ModbusSlave.AllowWrite, v.ModbusSlave.IpAllowlist,
                    badQualityValue = v.ModbusSlave.BadQualityValue,
                    keepLastGood = v.ModbusSlave.BadQualityValue is null,
                    simulationExportQuality = v.ModbusSlave.SimulationExportQuality.ToString(),
                    running = modbusHost?.IsRunning ?? false,
                    connections = modbusHost?.ConnectionCount ?? 0,
                    mappedPoints = modbusHost?.MappedPoints ?? 0,
                    warnings = modbusHost?.Warnings ?? []
                },
                iec104Server = new
                {
                    v.Iec104Server.Enabled, v.Iec104Server.ListenAddress, v.Iec104Server.Port, v.Iec104Server.CommonAddresses,
                    v.Iec104Server.K, v.Iec104Server.W, v.Iec104Server.AllowControl, v.Iec104Server.IpAllowlist,
                    simulationExportQuality = v.Iec104Server.SimulationExportQuality.ToString(),
                    running = iec104Host?.IsRunning ?? false,
                    connections = iec104Host?.ConnectionCount ?? 0,
                    mappedPoints = iec104Host?.MappedPoints ?? 0
                },
                mcp = await McpStatusAsync(mcpOptions.Value, runtimeFactory, ct)
            });
        }).ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);

        group.MapGet("/keys", async (ExternalApiKeyService keys, CancellationToken ct) => Results.Ok(await keys.ListAsync(ct)))
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);

        group.MapPost("/keys", async (CreateKeyRequest request, HttpContext http, ExternalApiKeyService keys, CancellationToken ct) =>
        {
            try
            {
                var scopes = ParseScopes(request.Scopes);
                var created = await keys.CreateAsync(request.Name, scopes, request.AreaIds, request.RateLimitPerMinute, request.Notes, http.User.GetUserName(), ct,
                    (db, key) => Audit.Enqueue(db, http, $"创建 API 密钥：{key.Name}", "ExternalApiKey", null, null,
                        new { key.Name, key.Scopes, AreaIds = ExternalApiKeyService.ParseAreas(key.AreaIdsJson) }, lateTargetId: () => key.Id));
                return Results.Ok(new { key = created.Key, secret = created.Secret });
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden).MarkConfigurationWrite();

        group.MapPost("/keys/{id:int}/revoke", async (int id, HttpContext http, ExternalApiKeyService keys, CancellationToken ct) =>
        {
            var key = await keys.RevokeAsync(id, http.User.GetUserName(), ct,
                (db, row) => Audit.Enqueue(db, http, $"吊销 API 密钥：{row.Name}", "ExternalApiKey", row.Id, new { enabled = true }, new { enabled = false, revoked = true }));
            if (key is null) return Results.NotFound();
            return Results.Ok(key);
        }).ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound).MarkConfigurationWrite();

        group.MapPut("/keys/{id:int}/enabled", async (int id, EnableKeyRequest request, HttpContext http, ExternalApiKeyService keys, CancellationToken ct) =>
        {
            var key = await keys.SetEnabledAsync(id, request.Enabled, ct,
                (db, row) => Audit.Enqueue(db, http, $"{(request.Enabled ? "启用" : "停用")} API 密钥：{row.Name}", "ExternalApiKey", row.Id, null, new { request.Enabled }));
            if (key is null) return Results.NotFound();
            return Results.Ok(key);
        }).ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound).MarkConfigurationWrite();

        group.MapPost("/keys/{id:int}/rotate", async (int id, RotateKeyRequest request, HttpContext http, ExternalApiKeyService keys,
                IOptionsMonitor<ExternalIntegrationOptions> opt, CancellationToken ct) =>
        {
            var grace = request.GracePeriodMinutes ?? opt.CurrentValue.Rest.SecretRotationGraceMinutes;
            if (grace is < 0 or > 1440) return EndpointHelpers.BadRequest("宽限期须在 0～1440 分钟之间");
            try
            {
                var rotated = await keys.RotateAsync(id, grace, http.User.GetUserName(), ct,
                    (db, row) => Audit.Enqueue(db, http, $"轮换 API 密钥：{row.Name}", "ExternalApiKey", row.Id,
                        new { keyVersion = Math.Max(1, row.KeyVersion - 1) },
                        new { row.KeyVersion, row.PreviousKeyExpiresTs }));
                if (rotated is null) return Results.NotFound();
                return Results.Ok(new ExternalApiKeyRotated(rotated.Key, rotated.Secret, rotated.PreviousSecretValidUntilTs));
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).Produces<ExternalApiKeyRotated>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkConfigurationWrite();
    }

    private static async Task<IResult?> RequireScopeAsync(HttpContext http, ExternalApiScope need)
    {
        var keyScopes = http.GetExternalScopes();
        if (keyScopes is ExternalApiScope scopes)
        {
            if (!ExternalApiKeyService.HasScope(scopes, need))
                return ApiProblem.Create(403, "forbidden", $"API 密钥缺少权限：{need}", ScadaErrorCategory.Business);
            return null;
        }
        var access = await http.GetAccessAsync();
        var mapped = ExternalApiKeyService.ScopesFromUser(access);
        http.Items[ApiKeyAuthenticationHandler.ScopesItemKey] = mapped;
        if (!ExternalApiKeyService.HasScope(mapped, need))
            return ApiProblem.Create(403, "forbidden", $"当前用户缺少权限：{need}", ScadaErrorCategory.Business);
        return null;
    }

    private static ExternalApiScope ParseScopes(string[]? names)
    {
        if (names is null || names.Length == 0) return ExternalApiScope.None;
        ExternalApiScope scopes = ExternalApiScope.None;
        var allowedBits = ExternalApiScope.All | ExternalApiScope.McpProductionRecordWrite
            | ExternalApiScope.McpMasterDataWrite | ExternalApiScope.McpEngineeringPublish | ExternalApiScope.McpFieldControl;
        foreach (var name in names)
            if (Enum.TryParse<ExternalApiScope>(name, true, out var s) && s != ExternalApiScope.None && s != ExternalApiScope.All
                && (Enum.IsDefined(s) || (s & ~allowedBits) == 0)) scopes |= s;
            else if (string.Equals(name, "All", StringComparison.OrdinalIgnoreCase)) scopes = ExternalApiScope.All;
        return scopes;
    }

    private static ExternalTagView TagDto(Tag t) => new(
        t.Id, t.Name, t.DeviceId, t.Kind, t.DataType, t.Writable, t.Unit, t.Description, t.Area.ToString(), t.Address);

    private static IQueryable<Tag> VisibleTags(ConfigDbContext db, AccessContext access)
    {
        if (access.HasGlobal(Permission.View)) return db.Tags.AsNoTracking();
        var visibleIds = access.Model.TagAreas.Keys.Where(id => access.CanTag(Permission.View, id)).ToArray();
        return visibleIds.Length == 0
            ? db.Tags.AsNoTracking().Where(_ => false)
            : db.Tags.AsNoTracking().Where(x => visibleIds.Contains(x.Id));
    }

    private static ExternalValueView ValueDto(TagValue raw, IConfigSnapshot config, long nowMs)
    {
        var value = raw;
        var stale = false;
        if (config.TryGetTag(raw.TagId, out var tag))
        {
            Device? device = tag.DeviceId is int deviceId && config.TryGetDevice(deviceId, out var found) ? found : null;
            stale = TagFreshness.IsStale(raw, nowMs, tag, device);
            value = TagFreshness.Apply(raw, nowMs, tag, device);
        }
        return new(value.TagId, value.Value, value.Quality.ToString(), value.Ts, value.SourceTs, value.Error, value.Text, value.Simulated, stale);
    }

    private static IResult? ValidateExportRequest(ExternalExportRequest request)
    {
        if (request.TagIds is null || request.TagIds.Length == 0) return EndpointHelpers.BadRequest("请指定 tagIds");
        if (request.TagIds.Length > 50 || request.TagIds.Any(id => id <= 0)) return EndpointHelpers.BadRequest("tagIds 须为 1～50 个正整数");
        if (request.From < 0 || request.To < request.From) return EndpointHelpers.BadRequest("时间范围无效");
        var span = request.To - request.From;
        if (span > (long)TimeSpan.FromDays(366).TotalMilliseconds) return EndpointHelpers.BadRequest("查询跨度不能超过一年");
        if (request.Resolution is not null && !Enum.TryParse<HistoryResolution>(request.Resolution, true, out _))
            return EndpointHelpers.BadRequest("resolution 仅支持 Raw、FiveMinute 或 Hour");
        if (string.Equals(request.Resolution, nameof(HistoryResolution.Raw), StringComparison.OrdinalIgnoreCase)
            && span > (long)TimeSpan.FromHours(6).TotalMilliseconds)
            return EndpointHelpers.BadRequest("原始数据导出区间不能超过 6 小时");
        if (request.MaxPoints is < 20 or > 5000) return EndpointHelpers.BadRequest("maxPoints 须在 20～5000 之间");
        return null;
    }

    private static string CallerOwner(HttpContext http) =>
        http.GetExternalKey() is { } key
            ? "key-" + key.Id.ToString(CultureInfo.InvariantCulture)
            : "user-" + (http.User.GetUserId()?.ToString(CultureInfo.InvariantCulture) ?? "anonymous");

    private static string ExportOwnerKey(HttpContext http) =>
        http.GetExternalKey() is { } key
            ? "apikey:" + key.Id.ToString(CultureInfo.InvariantCulture)
            : "user:" + (http.User.GetUserId()?.ToString(CultureInfo.InvariantCulture) ?? "anonymous");

    private static string CreatedBy(HttpContext http) =>
        http.GetExternalKey()?.Name ?? http.User.GetUserName();

    private static ExternalExportView ExportView(HttpContext http, HistoryJobView job)
    {
        var basePath = $"/api/v1/exports/{job.JobId}";
        return new(job.JobId, job.Status, job.Progress, job.TagIds, job.From, job.To, job.Resolution,
            job.CreatedAt, job.StartedAt, job.CompletedAt, job.EstimatedSourceRows, job.FailureReason,
            job.ErrorCode, job.ResultBytes, job.ResultRows, job.TraceId, job.ResultAvailable,
            basePath, basePath + "/result");
    }

    private static string BuildHistoryCsv(HistoryRangeResponse result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("tagId,ts,value,quality,text,simulated");
        foreach (var series in result.Series)
            foreach (var point in series.Points)
                sb.Append(series.TagId.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Ts.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Value.ToString("G17", CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Quality).Append(',')
                    .Append(Csv(point.Text)).Append(',')
                    .Append(point.Simulated ? "true" : "false").AppendLine();
        return sb.ToString();
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }

    private static string WebhookPrefix(HttpContext http) => $"external:{CallerOwner(http)}:";

    private static async Task<(int? areaId, string? error)> ValidateWebhookAreaAsync(
        AccessContext access, int? requestedAreaId, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var visible = access.AreasWith(Permission.Control);
        if (requestedAreaId is int area)
        {
            if (!access.Has(Permission.Control, area)) return (null, "无权配置该区域的 Webhook");
            await using var db = await factory.CreateDbContextAsync(ct);
            return await db.Areas.AsNoTracking().AnyAsync(x => x.Id == area, ct)
                ? (area, null)
                : (null, "区域不存在");
        }
        if (visible is null) return (null, null);
        if (visible.Count == 1) return (visible.First(), null);
        return (null, "区域受限的调用方必须明确指定 areaId");
    }

    private static IQueryable<OwnedWebhookRow> OwnedWebhookQuery(ConfigDbContext db, HttpContext http, int? id = null)
    {
        var prefix = WebhookPrefix(http);
        var query = from route in db.NotificationRoutes.AsNoTracking()
                    join channel in db.NotificationChannels.AsNoTracking() on route.ChannelId equals channel.Id
                    where route.Name.StartsWith(prefix) && channel.Name.StartsWith(prefix)
                          && channel.Type == NotificationChannelType.Webhook
                    select new { Route = route, Channel = channel };
        if (id is int routeId) query = query.Where(x => x.Route.Id == routeId);
        return query.Select(x => new OwnedWebhookRow(x.Route, x.Channel));
    }

    private static async Task<List<OwnedWebhookRow>> LoadOwnedWebhooksAsync(ConfigDbContext db, HttpContext http, CancellationToken ct) =>
        (await OwnedWebhookQuery(db, http)
            .Take(Scada.Server.Infrastructure.Paging.PageLimits.AdminMaxPageSize).ToListAsync(ct))
        .OrderBy(x => x.Route.Id).ToList();

    private static async Task<OwnedWebhookRow?> LoadOwnedWebhookAsync(IDbContextFactory<ConfigDbContext> factory,
        HttpContext http, int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await OwnedWebhookQuery(db, http, id).FirstOrDefaultAsync(ct);
    }

    private static ExternalWebhookView WebhookView(NotificationRoute route, NotificationChannel channel)
    {
        var settings = NotificationChannelSettings.Parse(channel.SettingsJson);
        return new(route.Id, route.Name, settings.Url ?? "", route.AreaId, route.MinLevel, route.OnRaise, route.OnRecover,
            route.Enabled && channel.Enabled, settings.HeaderName, settings.TimeoutMs, settings.SupportsIdempotency);
    }

    public sealed record ExternalHealthView(string Status, bool Active, DateTimeOffset Utc);
    public sealed record ExternalTagView(int Id, string Name, int? DeviceId, TagKind Kind, TagDataType DataType, bool Writable,
        string? Unit, string? Description, string Area, int Address);
    public sealed record ExternalValueView(int TagId, double Value, string Quality, long Ts, long? SourceTs, string? Error, string? Text = null, bool Simulated = false, bool Stale = false);
    public sealed record ExternalHistoryView(string Resolution, bool Downsampled, int PointLimit, IReadOnlyList<HistorySeries> Series);
    public sealed record ExternalCommandView(bool Success, string Message, double? ReadBack, Guid? CommandId,
        GatewayCommandOutcome? Outcome, bool Pending, Guid? ApprovalId, IReadOnlyList<string>? Refusals,
        string? ErrorCode = null, string? CorrelationId = null, string? Category = null, bool? Retryable = null,
        string? TraceId = null, IReadOnlyDictionary<string, object?>? Details = null, CommandErrorPayload? Error = null);
    public sealed record ExternalCursorPage<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);
    public sealed record ExternalExportRequest(int[]? TagIds, long From, long To, string? Resolution = null, int? MaxPoints = null);
    public sealed record ExternalExportView(string ExportId, string Status, int Progress, int[] TagIds, long From, long To,
        string? Resolution, long CreatedAt, long? StartedAt, long? CompletedAt, long EstimatedSourceRows,
        string? FailureReason, string? ErrorCode, long ResultBytes, int ResultRows, string TraceId,
        bool ResultAvailable, string StatusUrl, string ResultUrl);
    public sealed record CreateWebhookRequest(string Url, int? AreaId = null, AlarmLevel MinLevel = AlarmLevel.Warning,
        bool OnRecover = true, string? Secret = null, string? Name = null, int? TimeoutMs = null);
    public sealed record ExternalWebhookView(int Id, string Name, string Url, int? AreaId, AlarmLevel MinLevel,
        bool OnRaise, bool OnRecover, bool Enabled, string? HeaderName, int TimeoutMs, bool SupportsIdempotency);
    public sealed record ExternalWebhookCreatedView(ExternalWebhookView Webhook, string Secret, string SecretHeader);
    public sealed record ExternalMetaView(string ApiVersion, string[] SupportedVersions, bool Deprecated, DateTimeOffset ServerTime,
        string OpenApiUrl, ExternalMetaSdk Sdk, ExternalMetaHeaders Headers, ExternalMetaRateLimit RateLimit,
        ExternalMetaLimits Limits, ExternalDeprecationPolicy DeprecationPolicy, string[] Capabilities);
    public sealed record ExternalMetaSdk(string Language, string Module, string Version);
    public sealed record ExternalMetaHeaders(string Version, string ScadaVersion, string Trace, string Correlation,
        string[] RateLimit, string RetryAfter, string CursorMore, string CursorNext, string Idempotency);
    public sealed record ExternalMetaRateLimit(int Limit, int WindowSeconds);
    public sealed record ExternalMetaLimits(int MaxRequestBytes, int MaxResponseBytes, int MaxTagPageSize,
        int MaxAlarmPageSize, int MaxExportTags, int MaxExportRangeDays);
    public sealed record ExternalDeprecationPolicy(string[] Headers, int MinimumNoticeDays, string SuccessorLinkRel, string Rule);

    public sealed record RealtimeBatchRequest(int[] TagIds);
    public sealed record ExternalCommandRequest(int TagId, double Value = 0, Guid? RequestId = null, bool Confirmed = false, string? Text = null,
        Guid? CommandId = null);
    public sealed record CreateKeyRequest(string Name, string[] Scopes, int[]? AreaIds, int? RateLimitPerMinute, string? Notes);
    public sealed record EnableKeyRequest(bool Enabled);
    public sealed record RotateKeyRequest(int? GracePeriodMinutes = null);

    private sealed record OwnedWebhookRow(NotificationRoute Route, NotificationChannel Channel);

    private static async Task<object> McpStatusAsync(McpOptions options, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        var anySource = options.AllowedCidrs.Any(rule => string.Equals(rule, McpSourceGuard.AnySource, StringComparison.Ordinal));
        var sourceRestriction = anySource ? "any" : options.AllowedCidrs.Length == 0 ? "loopback" : "allowlist";
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var recent = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.UserName == "mcp:lan")
            .OrderByDescending(x => x.Ts)
            .Take(8)
            .Select(x => new { x.Ts, x.Action, x.TargetType, x.TargetId, x.Result })
            .ToListAsync(ct);
        return new
        {
            options.Enabled,
            path = McpEndpoints.Path,
            sourceRestriction,
            allowedCidrs = options.AllowedCidrs,
            allowControlWrites = options.AllowControlWrites,
            allowProductionRecordWrites = options.AllowConfigurationWrites || options.AllowProductionRecordWrites,
            allowMasterDataWrites = options.AllowConfigurationWrites || options.AllowMasterDataWrites,
            allowEngineeringPublishes = options.AllowConfigurationWrites || options.AllowEngineeringPublishes,
            allowConfigurationWrites = options.AllowConfigurationWrites,
            previewTtlSeconds = options.PreviewTtlSeconds,
            authorizationItems = McpAuthorization.ScopeNames(McpAuthorization.GlobalScopes(options)),
            lastActivityTs = recent.Count > 0 ? recent[0].Ts : (long?)null,
            recent
        };
    }
}
