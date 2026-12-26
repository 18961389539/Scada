using Microsoft.Extensions.FileProviders;
using Scada.Core.Options;
using Scada.Server.Endpoints;
using Scada.Server.External.Rest;
using Scada.Server.Mcp;
using Serilog;

namespace Scada.Server.Startup;

// 请求管道与端点映射：中间件顺序即语义，调整前先读各中间件注释。
internal static class ScadaApiPipeline
{
    public static void UseScadaApi(this WebApplication app, ScadaSettings scadaSettings, ExternalRestOptions externalRest, bool jwtKeyIsTemporary)
    {
        if (jwtKeyIsTemporary)
        {
            app.Logger.LogWarning("Jwt:Key 未配置，本次使用临时签名密钥，重启后已签发的令牌全部失效");
        }

        // 反向代理必须先还原真实来源：限流分区、IP 白名单、审计与日志都读 RemoteIpAddress。
        // 未启用时只做一次提示——如果前面其实有代理，配额的合并不会静默发生。
        if (scadaSettings.ReverseProxy.Enabled)
        {
            app.UseForwardedHeaders();
        }
        else
        {
            app.UseMiddleware<Scada.Server.Middleware.ReverseProxyWarning>();
        }

        // 追踪号最先建立：后续认证拒绝、限流、版本错误、静态与健康响应都能返回同一个 X-Trace-Id。
        app.UseMiddleware<Scada.Server.Middleware.TraceIdMiddleware>();
        app.UseSerilogRequestLogging();
        // 安全头紧随其后：静态资源、API 与异常响应都要带上同一套，晚于静态文件就漏掉了首屏。
        app.UseMiddleware<Scada.Server.Middleware.SecurityHeaders>();
        // API 版本：/api 请求统一声明/校验 X-Scada-Api-Version，不支持的版本返回统一 ProblemDetails。
        app.UseMiddleware<Scada.Server.Middleware.ApiVersionMiddleware>();
        // 写请求允许重复读取请求体：Idempotency-Key 需要按请求内容生成指纹并持久化，模型绑定后仍可回放。
        app.Use(async (context, next) =>
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
                context.Request.EnableBuffering();
            await next();
        });
        // 压缩必须在本地化外层：本地化要读取明文 JSON 再翻译，翻译后的结果再交给压缩。
        app.UseResponseCompression();
        // 分页响应头与响应体积监控：排在压缩之后，统计的是未压缩 JSON 大小。
        app.UseMiddleware<Scada.Server.Infrastructure.Query.QueryGovernanceMiddleware>();
        // 英文界面：翻译 /api 响应中的提示文字（异常处理产生的提示也会被翻译）。
        app.UseMiddleware<Scada.Server.Localization.ResponseLocalization>();
        app.UseExceptionHandler();
        // 兜底空错误响应：Results.NotFound()/Forbid()/Unauthorized() 等历史端点不写 body，
        // 这里统一补成带稳定错误码、traceId、details 的 ProblemDetails。位于本地化外层以内，
        // 因此英文界面也会翻译这里生成的提示。
        app.UseStatusCodePages(Scada.Server.Endpoints.ApiProblem.HandleStatusCodeAsync);
        // 请求超时：默认策略保护读请求，长任务端点用 WriteTimeoutPolicy 单独放宽。
        app.UseRequestTimeouts();
        app.UseCors("web");
        if (externalRest.CorsOrigins.Length > 0)
            app.UseCors("external");
        // 写操作 CSRF 防护：只对携带浏览器会话 Cookie 的请求生效，排在认证前，
        // 外部 REST / MCP / 网关代理与显式 Bearer 客户端走各自凭据，不受影响。
        app.UseMiddleware<Scada.Server.Middleware.CsrfProtectionMiddleware>();
        // 静态文件只认一个根：WebApplicationBuilder 的 WebRootFileProvider 会同时包含
        // ContentRoot/wwwroot，导致即使指定了 --webroot 也仍命中程序目录下的陈旧副本（wwwroot 优先）。
        // 这里显式构造单一 FileProvider，让 DefaultFiles / StaticFiles / SPA fallback 用同一来源。
        var webRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
        if (!Directory.Exists(webRoot))
        {
            // 发布包必须自带 wwwroot。缺失时不要直接崩溃：双击启动没有控制台可看，
            // 建空目录让 API 与日志先可用，页面 404 时能通过日志定位。
            Directory.CreateDirectory(webRoot);
            app.Logger.LogWarning("静态文件根不存在，已创建空目录 {WebRoot}；发布包缺少 wwwroot 时前端不可用", webRoot);
        }
        var webRootFiles = new PhysicalFileProvider(webRoot);
        var staticFiles = new StaticFileOptions
        {
            FileProvider = webRootFiles,
            OnPrepareResponse = context =>
            {
                var headers = context.Context.Response.Headers;
                var path = context.Context.Request.Path.Value ?? string.Empty;
                // Vite 产出的 assets 文件名带内容哈希，可放心长缓存；入口 html 必须每次协商，才能及时切到新版本。
                headers["Cache-Control"] = path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
                headers["Vary"] = "Accept-Encoding";
            }
        };
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = webRootFiles });
        app.UseStaticFiles(staticFiles);
        if (File.Exists(Path.Combine(webRoot, "index.html")))
        {
            // SPA 路由匿名可达：没有命中任何接口的 GET/HEAD 返回 index.html。
            // 不用路由兜底，避免 catch-all 端点拖累 /api 的方法匹配，导致应得 405 的请求变成 404。
            var spa = ((IEndpointRouteBuilder)app).CreateApplicationBuilder();
            spa.UseStaticFiles(staticFiles);
            var spaFiles = spa.Build();
            app.Use(async (context, next) =>
            {
                var path = context.Request.Path.Value ?? string.Empty;
                if (context.GetEndpoint() is null && !path.Contains('.') && !context.Request.Path.StartsWithSegments("/api")
                    && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
                {
                    context.Request.Path = "/index.html";
                    await spaFiles(context);
                    return;
                }
                await next();
            });
        }
        app.UseMiddleware<Scada.Server.Ha.HaStandbyMiddleware>();
        // 外部 REST 在认证/模型绑定前统一加版本、追踪号并限制请求体大小。
        app.UseScadaExternalRestGuard(externalRest);
        app.UseAuthentication();
        // 限流排在认证之后：分区器要按 userId 分配配额。放在审计之前是刻意的——
        // 被拒绝的高频请求如果逐条写审计，等于用磁盘换攻击者的 CPU。
        app.UseRateLimiter();
        // 关联号先于审计身份建立：拒绝操作的审计、控制意图/结果与网关回执都使用同一个 CorrelationId。
        app.UseMiddleware<Scada.Server.Middleware.CorrelationMiddleware>();
        // 审计身份：拦截器与手工审计都从这里取操作者，必须排在认证之后、授权之前。
        app.UseMiddleware<Scada.Server.Auth.AuditActorMiddleware>();
        // 所有写操作统一幂等：Idempotency-Key / CommandId / RequestId 复用同一持久化记录与并发占位。
        // 排在授权之前：被拒绝的写操作也先在审计上下文记录原始 CommandId，失败响应仍不缓存。
        app.UseMiddleware<Scada.Server.Middleware.UnifiedIdempotencyMiddleware>();
        // 未改密会话先拦在授权之前：出厂口令不能靠“用户自觉”换掉。
        app.UseMiddleware<Scada.Server.Auth.MustChangePasswordMiddleware>();
        app.UseAuthorization();
        // 配置写请求 If-Match → 请求体 revision：在授权之后、模型绑定前统一转换，复用现有配置版本并发校验。
        app.UseMiddleware<Scada.Server.Endpoints.ApiPreconditionMiddleware>();
        app.UseMiddleware<Scada.Server.Licensing.LicenseGateMiddleware>();
        app.UseMiddleware<Scada.Server.Auth.ClientControlPolicy>();
        // /api 由 SPA 兜底排除在外：未匹配任何接口时补带路径的 404，已知接口的错误方法仍由路由框架返回 405。
        app.Use(async (context, next) =>
        {
            await next();
            if (context.Response.StatusCode == StatusCodes.Status404NotFound && !context.Response.HasStarted
                && context.GetEndpoint() is null && context.Request.Path.StartsWithSegments("/api"))
                await ApiProblem.Create(
                    StatusCodes.Status404NotFound,
                    ApiErrorCodes.RouteNotFound,
                    $"接口不存在：{context.Request.Path}",
                    Scada.Core.Models.ScadaErrorCategory.Business,
                    details: new Dictionary<string, object?> { ["path"] = context.Request.Path.Value }).ExecuteAsync(context);
        });
        app.UseScadaMcp();
        app.MapScadaMcp();

        // 端点清单见 Endpoints/EndpointRegistration.cs：集中一处便于核对每个领域都挂上了。
        app.MapScadaEndpoints(externalRest.Enabled, scadaSettings);
    }
}
