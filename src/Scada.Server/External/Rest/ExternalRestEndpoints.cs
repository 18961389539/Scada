using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Control;
using Scada.Engine.History;
using Scada.Server.Auth;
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
        if (app.ServiceProvider.GetService<IOptionsMonitor<ExternalIntegrationOptions>>()?.CurrentValue.Rest.Enabled == false) return;
        var v1 = app.MapGroup("/api/v1")
            .RequireAuthorization(Policy)
            .AddEndpointFilter<ExternalRateLimitFilter>()
            .AddEndpointFilter<ExternalAuditFilter>()
            .WithTags("External API v1");

        v1.MapGet("/health", (INodeRole role) => Results.Ok(new ExternalHealthView("ok", role.IsActive, DateTimeOffset.UtcNow)))
            .Produces<ExternalHealthView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("健康检查");

        v1.MapGet("/tags", async (HttpContext http, TagQueryService tags, CancellationToken ct) =>
        {
            if (await RequireScopeAsync(http, ExternalApiScope.ReadTags) is { } denied) return denied;
            var access = await http.GetAccessAsync();
            var visible = await tags.ListVisibleAsync(access, ct);
            return Results.Ok(visible.Select(TagDto).ToList());
        }).Produces<IReadOnlyList<ExternalTagView>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("列出可见测点");

        v1.MapGet("/tags/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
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
            var take = Math.Clamp(limit ?? 200, 1, 2000);
            // 与站内报警列表一致：可见区域条件下推到查询层，受限 API Key 也能取满 limit。
            var list = await alarms.QueryAsync(fromMs, toMs, activeOnly ?? false, take, ct, false, true, realtime,
                filter: AlarmEndpoints.VisibilityFilter(access, Permission.View));
            return Results.Ok(list.Select(x => AlarmEndpoints.View(x, access)).ToList());
        }).Produces<IReadOnlyList<object>>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests)
            .WithSummary("报警列表");

        v1.MapPost("/commands", async (ExternalCommandRequest request, HttpContext http, ControlCommandService commands, CancellationToken ct) =>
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
            return Results.Ok(new ExternalCommandView(result.Success, result.Message, result.ReadBack, result.CommandId,
                result.Outcome, result.Pending, result.ApprovalId, result.Refusals, result.ErrorCode, result.CorrelationId));
        }).Produces<ExternalCommandView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests)
            .WithSummary("下发控制（走现场控制闭环；不可写测点返回 success=false 与 refusals）").RequireControlSession();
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
                rest = new { v.Rest.Enabled, v.Rest.AllowJwt, cors = v.Rest.CorsOrigins, v.Rest.DefaultRateLimitPerMinute },
                tcp = new { v.Tcp.Enabled, v.Tcp.ListenAddress, v.Tcp.Port, v.Tcp.Tls, v.Tcp.MaxConnections, v.Tcp.IpAllowlist, connections = tcpHost?.ConnectionCount ?? 0 },
                opcUa = new { v.OpcUa.Enabled, v.OpcUa.EndpointUrl, v.OpcUa.SecurityModes, v.OpcUa.AllowAnonymous, v.OpcUa.AllowUsernamePassword, v.OpcUa.AllowWrite, running = http.RequestServices.GetService<OpcUa.ExternalOpcUaHost>()?.IsRunning ?? false, endpoint = http.RequestServices.GetService<OpcUa.ExternalOpcUaHost>()?.EndpointUrl },
                // 反向下行：从站对外暴露的地址数量与当前连接数，供运维确认"上级主站到底连上没有"。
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
    }

    private static async Task<IResult?> RequireScopeAsync(HttpContext http, ExternalApiScope need)
    {
        var keyScopes = http.GetExternalScopes();
        if (keyScopes is ExternalApiScope scopes)
        {
            if (!ExternalApiKeyService.HasScope(scopes, need))
                return ApiProblem.FromStatus(403, $"API 密钥缺少权限：{need}");
            return null;
        }
        // JWT：按用户权限映射。
        var access = await http.GetAccessAsync();
        var mapped = ExternalApiKeyService.ScopesFromUser(access);
        http.Items[ApiKeyAuthenticationHandler.ScopesItemKey] = mapped;
        if (!ExternalApiKeyService.HasScope(mapped, need))
            return ApiProblem.FromStatus(403, $"当前用户缺少权限：{need}");
        return null;
    }

    private static ExternalApiScope ParseScopes(string[]? names)
    {
        if (names is null || names.Length == 0) return ExternalApiScope.None;
        ExternalApiScope scopes = ExternalApiScope.None;
        // 合法位 = REST 的 All 加上四项独立的 MCP 写授权；数值组合里出现其它位一律拒绝。
        var allowedBits = ExternalApiScope.All | ExternalApiScope.McpProductionRecordWrite
            | ExternalApiScope.McpMasterDataWrite | ExternalApiScope.McpEngineeringPublish | ExternalApiScope.McpFieldControl;
        foreach (var name in names)
            // Enum.TryParse 接受未定义的数值（"31"）与逗号组合；不校验 IsDefined 就会把
            // 越界的 flag 落库，之后 HasScope 的位判断仍可能意外放行。
            if (Enum.TryParse<ExternalApiScope>(name, true, out var s) && s != ExternalApiScope.None && s != ExternalApiScope.All
                && (Enum.IsDefined(s) || (s & ~allowedBits) == 0)) scopes |= s;
            else if (string.Equals(name, "All", StringComparison.OrdinalIgnoreCase)) scopes = ExternalApiScope.All;
        return scopes;
    }

    private static ExternalTagView TagDto(Tag t) => new(
        t.Id, t.Name, t.DeviceId, t.Kind, t.DataType, t.Writable, t.Unit, t.Description, t.Area.ToString(), t.Address);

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

    public sealed record ExternalHealthView(string Status, bool Active, DateTimeOffset Utc);
    public sealed record ExternalTagView(int Id, string Name, int? DeviceId, TagKind Kind, TagDataType DataType, bool Writable,
        string? Unit, string? Description, string Area, int Address);
    public sealed record ExternalValueView(int TagId, double Value, string Quality, long Ts, long? SourceTs, string? Error, string? Text = null, bool Simulated = false, bool Stale = false);
    public sealed record ExternalHistoryView(string Resolution, bool Downsampled, int PointLimit, IReadOnlyList<HistorySeries> Series);
    public sealed record ExternalCommandView(bool Success, string Message, double? ReadBack, Guid? CommandId,
        GatewayCommandOutcome? Outcome, bool Pending, Guid? ApprovalId, IReadOnlyList<string>? Refusals,
        string? ErrorCode = null, string? CorrelationId = null);

    public sealed record RealtimeBatchRequest(int[] TagIds);
    public sealed record ExternalCommandRequest(int TagId, double Value = 0, Guid? RequestId = null, bool Confirmed = false, string? Text = null,
        Guid? CommandId = null);
    public sealed record CreateKeyRequest(string Name, string[] Scopes, int[]? AreaIds, int? RateLimitPerMinute, string? Notes);
    public sealed record EnableKeyRequest(bool Enabled);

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
            // 旧合并开关仅为兼容保留；新部署按四个独立授权项判断。
            allowConfigurationWrites = options.AllowConfigurationWrites,
            previewTtlSeconds = options.PreviewTtlSeconds,
            authorizationItems = McpAuthorization.ScopeNames(McpAuthorization.GlobalScopes(options)),
            lastActivityTs = recent.Count > 0 ? recent[0].Ts : (long?)null,
            recent
        };
    }
}


public sealed class ExternalRateLimitFilter(ExternalApiKeyService keys) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Items.TryGetValue("scada.external.rateKey", out var obj) && obj is ExternalApiKey key)
        {
            if (!keys.TryAcquire(key, out var retryAfter))
            {
                http.Response.Headers.RetryAfter = retryAfter.ToString();
                return ApiProblem.FromStatus(429, "请求过于频繁");
            }
        }
        return await next(context);
    }
}

// 每个外部调用写一条审计（含密钥名/用户、路径、结果码）。
public sealed class ExternalAuditFilter(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var result = await next(context);
        try
        {
            var status = http.Response.StatusCode;
            if (result is IStatusCodeHttpResult scr) status = scr.StatusCode ?? status;
            await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(CancellationToken.None);
            var key = http.GetExternalKey();
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(),
                UserName = http.User.GetUserName(),
                Ts = ScadaTime.NowMs(),
                Action = $"{http.Request.Method} {http.Request.Path}",
                TargetType = "ExternalApi",
                TargetId = key?.Id.ToString() ?? http.User.GetUserId()?.ToString(),
                Details = JsonSerializer.Serialize(new { key = key?.Name, prefix = key?.KeyPrefix, query = AuditQuery.Scrub(http.Request.QueryString.Value) }),
                Result = status is >= 200 and < 400 ? "成功" : status == 429 ? "拒绝：限流" : status == 401 ? "拒绝：未认证" : status == 403 ? "拒绝：权限不足" : $"HTTP {status}"
            });
            await db.SaveChangesAsync(CancellationToken.None);
            await runtime.SaveChangesAsync(CancellationToken.None);
        }
        // 写失败不影响外部接口的响应，但必须留下可见的错误日志与计数。
        catch (Exception ex) { AuditFailures.Report(http.RequestServices, "external-rest", ex); }
        return result;
    }
}
