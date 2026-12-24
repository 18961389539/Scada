using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.External;
using Scada.Server.Endpoints;
using Scada.Server.Mcp;
using Scada.Server.Services;

namespace Scada.Server.Ai;

/// <summary>
/// AI 只读接口的鉴权辅助。
///
/// 复用对外 REST 的 API 密钥体系：密钥的 Scopes 决定能读什么，区域范围决定能看到哪些数据。
/// 这与 MCP 的行为一致——同一把密钥、同一个权限模型，两种协议都能用。
/// </summary>
public static class AiScopeGuard
{
    /// <summary>
    /// 校验调用者是否具备所需的外向读取范围。
    /// API 密钥按其 Scopes 判定；JWT 按用户权限映射后判定。返回非 null 表示拒绝。
    /// </summary>
    public static async Task<IResult?> RequireAsync(HttpContext http, ExternalApiScope need)
    {
        var keyScopes = http.GetExternalScopes();
        if (keyScopes is ExternalApiScope scopes)
        {
            if (!ExternalApiKeyService.HasScope(scopes, need))
            {
                return ApiProblem.FromStatus(403, $"API 密钥缺少权限：{need}");
            }
            return null;
        }

        // JWT：按用户权限映射成同样的范围，语义与外部 REST 保持一致。
        var access = await http.GetAccessAsync();
        var mapped = ExternalApiKeyService.ScopesFromUser(access);
        http.Items[ApiKeyAuthenticationHandler.ScopesItemKey] = mapped;
        if (!ExternalApiKeyService.HasScope(mapped, need))
        {
            return ApiProblem.FromStatus(403, $"当前用户缺少权限：{need}");
        }
        return null;
    }
}

/// <summary>
/// 限流：API 密钥走密钥自身的额度，JWT 走按用户/来源地址的内存令牌桶。
/// 目的是防止模型陷入重试循环把服务端打满，同时不让同一把密钥的额度被全局上限意外压制。
/// </summary>
public sealed class AiRateLimitFilter(
    ExternalApiKeyService keys,
    Microsoft.Extensions.Options.IOptionsMonitor<AiOptions> options) : IEndpointFilter
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bucket> Buckets = new();

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        // API 密钥：使用密钥自己的每分钟额度（管理界面可逐个调整）。
        if (http.Items.TryGetValue("scada.external.rateKey", out var obj) && obj is ExternalApiKey key)
        {
            if (!keys.TryAcquire(key, out var retryAfter))
            {
                http.Response.Headers.RetryAfter = retryAfter.ToString();
                return ApiProblem.FromStatus(429, "请求过于频繁");
            }
            return await next(context);
        }

        // JWT：按用户 ID 分桶；取不到用户时退回来源地址。
        var limit = Math.Clamp(options.CurrentValue.RequestsPerMinute, 1, 100_000);
        if (limit > 0)
        {
            var partition = http.User.GetUserId()?.ToString()
                ?? http.Connection.RemoteIpAddress?.MapToIPv6().ToString()
                ?? "unknown";
            if (!Buckets.GetOrAdd(partition, _ => new Bucket()).TryAcquire(limit, out var retryAfter))
            {
                http.Response.Headers.RetryAfter = retryAfter.ToString();
                return ApiProblem.FromStatus(429, "请求过于频繁");
            }
        }

        return await next(context);
    }

    private sealed class Bucket
    {
        private readonly Queue<long> _hits = new();
        private readonly object _gate = new();

        public bool TryAcquire(int limitPerMinute, out int retryAfterSec)
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var window = now - 60_000;
                while (_hits.Count > 0 && _hits.Peek() < window) _hits.Dequeue();
                if (_hits.Count >= limitPerMinute)
                {
                    retryAfterSec = Math.Max(1, (int)Math.Ceiling((_hits.Peek() + 60_000 - now) / 1000.0));
                    return false;
                }
                _hits.Enqueue(now);
                retryAfterSec = 0;
                return true;
            }
        }
    }
}

/// <summary>
/// 评审项 09：AI 查询成本限制过滤器。
/// - 准入：AI 分区并发 + 单用户并发 + 单站点并发 + 每日任务/AI 配额，超限返回 429 明确错误；
/// - 时间预算：单次查询超过 AiTimeoutSeconds 返回 504 time_budget_exceeded；
/// - 输出大小：响应 JSON 超过 AiMaxResponseBytes 返回 413 output_limit_exceeded。
/// 静态工具清单 /api/ai/tools 不占预算。AI 分区与实时采集/控制链路完全隔离。
/// </summary>
public sealed class AiCostControlFilter(CostControlService cost) : IEndpointFilter
{
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.Path.Equals("/api/ai/tools", StringComparison.OrdinalIgnoreCase)) return await next(context);

        var options = cost.Options;
        var userKey = CostControlIdentity.Resolve(http);
        if (!cost.TryAcquire(CostLane.Ai, userKey, CostTaskPriority.Normal, out var lease, out var denial))
            return CostControlHttp.Problem(denial!, http.Response);
        try
        {
            var clientAborted = http.RequestAborted;
            var timeoutSeconds = Math.Clamp(options.AiTimeoutSeconds, 1, 300);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(clientAborted);
            budget.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            http.RequestAborted = budget.Token;

            object? result;
            try
            {
                result = await next(context);
            }
            catch (OperationCanceledException) when (!clientAborted.IsCancellationRequested && budget.IsCancellationRequested)
            {
                cost.RecordTimeout(CostLane.Ai);
                http.RequestAborted = clientAborted;
                return ApiProblem.GatewayTimeout(
                    $"AI 查询超过单次时间预算（{timeoutSeconds} 秒），已中止；请缩小查询范围或减少测点后重试",
                    CostLimitCodes.TimeBudget,
                    ("lane", "ai"),
                    ("timeoutSeconds", timeoutSeconds));
            }
            finally
            {
                http.RequestAborted = clientAborted;
            }

            var statusCode = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
            if (statusCode is >= 200 and < 300 && result is IValueHttpResult { Value: not null } valueResult)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(valueResult.Value, valueResult.Value.GetType(), ResponseJson);
                if (bytes.Length > options.AiMaxResponseBytes)
                {
                    return ApiProblem.Create(
                        StatusCodes.Status413PayloadTooLarge,
                        CostLimitCodes.OutputLimit,
                        $"AI 查询响应大小 {bytes.Length} 字节超过上限 {options.AiMaxResponseBytes} 字节，请缩小查询范围或减少测点",
                        ScadaErrorCategory.Business,
                        extra: [("lane", "ai"), ("bytes", bytes.Length), ("limitBytes", options.AiMaxResponseBytes)]);
                }
            }
            return result;
        }
        finally
        {
            lease.Dispose();
        }
    }
}

/// <summary>
/// 审计：每次 AI 只读调用写一条统一治理审计信封，与 MCP 共用 TraceId / 九项字段，
/// 可在审计页面按 TraceId 聚合回放。TargetType 独立标记为 AiApi，便于按来源筛选。
/// AI 调用固定为 analysis 分级且 fieldChanged=false：不允许跨站点读取，更不产生控制审批豁免。
/// </summary>
public sealed class AiAuditFilter(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IOptions<McpOptions> mcpOptions,
    IOptions<ScadaSettings> settings) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var traceId = InvocationAudit.ResolveTraceId(http);
        http.Items[InvocationAudit.TraceItemKey] = traceId;
        http.Response.Headers[McpSiteScope.TraceHeaderName] = traceId;
        var siteId = McpSiteScope.Resolve(mcpOptions.Value, settings.Value);
        http.Response.Headers[McpSiteScope.HeaderName] = siteId;
        var crossSite = !McpSiteScope.IsHeaderAllowed(http.Request.Headers, siteId);
        var result = crossSite
            ? ApiProblem.FromStatus(403, "跨站点 AI 读取被拒绝。")
            : await next(context);
        try
        {
            var status = http.Response.StatusCode;
            if (result is IStatusCodeHttpResult scr) status = scr.StatusCode ?? status;
            var key = http.GetExternalKey();
            var address = http.Connection.RemoteIpAddress is { } ip
                ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString()
                : "unknown";
            var caller = key is not null ? $"apikey:{key.Name}#{key.Id}"
                : http.User.Identity?.IsAuthenticated == true ? $"user:{http.User.GetUserName()}"
                : $"anonymous:{address}";
            var areaScope = key is not null
                ? InvocationAudit.DescribeAreaScope(ExternalApiKeyService.ParseAreas(key.AreaIdsJson))
                : await UserAreaScopeAsync(http);
            var outcome = crossSite ? "拒绝：跨站点" :
                status is >= 200 and < 400 ? "成功" :
                status == 429 ? (http.Response.Headers.ContainsKey("X-Scada-Cost-Limit") ? "拒绝：成本限制" : "拒绝：限流") :
                status == 401 ? "拒绝：未认证" :
                status == 403 ? "拒绝：权限不足" : $"HTTP {status}";
            var envelope = new InvocationAudit(
                Ts: ScadaTime.NowMs(),
                TraceId: traceId,
                Caller: caller,
                ApiKeyOrSession: key is not null ? $"apikey:{key.Name}#{key.Id}" : $"session:{traceId}",
                SiteScope: siteId,
                AreaScope: areaScope,
                Tool: http.Request.Path.Value ?? "/api/ai",
                Tier: McpToolTiers.Describe(McpTier.Analysis),
                InputDigest: InvocationAudit.Digest(AuditQuery.Scrub(http.Request.QueryString.Value)),
                OutputDigest: InvocationAudit.Digest(result is IValueHttpResult { Value: not null } valueResult ? valueResult.Value : outcome),
                FieldChanged: false,
                Outcome: outcome,
                ExecutionIdentity: "ai:read",
                CallerKind: key is not null ? "api-key" : "session",
                CallerKeyId: key?.Id,
                CallerAddress: address,
                CallerName: key?.Name ?? http.User.GetUserName());
            await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(CancellationToken.None);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(),
                UserName = http.User.GetUserName() ?? "ai:read",
                Ts = envelope.Ts,
                Action = $"{http.Request.Method} {http.Request.Path}",
                TargetType = "AiApi",
                TargetId = key?.Id.ToString() ?? http.User.GetUserId()?.ToString(),
                Details = envelope.ToDetailsJson(),
                Result = outcome,
                Source = caller,
                CorrelationId = traceId
            });
            await db.SaveChangesAsync(CancellationToken.None);
            await runtime.SaveChangesAsync(CancellationToken.None);
        }
        // 写失败不影响响应，但必须留下可见的错误日志与计数，不能静默丢审计。
        catch (Exception ex) { AuditFailures.Report(http.RequestServices, "ai-api", ex); }
        return result;
    }

    private static async Task<string> UserAreaScopeAsync(HttpContext http)
    {
        try
        {
            var access = await http.GetAccessAsync();
            if (access.Grants.Count == 0) return "none";
            return access.Grants.Any(g => g.AreaId is null)
                ? "all"
                : InvocationAudit.DescribeAreaScope(access.Grants.Select(g => g.AreaId!.Value));
        }
        catch (Exception)
        {
            return "none";
        }
    }
}
