using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.Configuration;
using Scada.Server.External;
using Scada.Server.External.Rest;
using Scada.Server.Hubs;
using Scada.Server.Mcp;
using Scada.Server.Security;
using Scada.Server.Services;

namespace Scada.Server.Startup;

internal sealed record ScadaSecuritySetup(JwtOptions Jwt, bool TemporaryKey);

// 认证与鉴权组合根：DataProtection、JWT、策略、CORS 与异常处理。
// 业务服务注册在 ScadaServerServices；本方法返回 JWT 结果供启动日志与管道使用。
internal static class ScadaSecurityServices
{
    public static ScadaSecuritySetup AddScadaSecurity(this WebApplicationBuilder builder, ScadaSettings scadaOptions,
        ExternalRestOptions externalRest, SecurityOptions securityOptions, SecretResolver secretResolver, string? siteSettingsPath)
    {
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
        builder.Services.Configure<Scada.Server.Auth.MobileOptions>(builder.Configuration.GetSection("Mobile"));

        var ha = builder.Configuration.GetSection("Ha").Get<Scada.Server.Ha.HaOptions>() ?? new Scada.Server.Ha.HaOptions();
        var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
        var configurationLevel = ConfigurationLevelResolver.Resolve(builder.Environment.EnvironmentName);
        var jwtKeyIsTemporary = false;
        if (string.IsNullOrWhiteSpace(jwtOptions.Key))
        {
            if (configurationLevel.AllowsTemporaryJwtKey())
            {
                // 仓库里不保留固定密钥，开发/测试环境改用临时密钥；代价是重启后已签发的令牌失效。
                jwtOptions.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                jwtKeyIsTemporary = true;
            }
        }

        // 生产环境默认强制 Secure Cookie；只有显式配置值才覆盖默认，开发环境保持兼容的 false。
        var configuredSecureCookie = builder.Configuration["Jwt:RequireSecureCookies"];
        jwtOptions.RequireSecureCookies = bool.TryParse(configuredSecureCookie, out var parsedSecure)
            ? parsedSecure
            : configurationLevel.RequiresSecureCookiesByDefault();

        var mcpOptions = builder.Configuration.GetSection("Mcp").Get<McpOptions>() ?? new McpOptions();
        var aiOptions = builder.Configuration.GetSection("Scada:Ai").Get<Scada.Server.Ai.AiOptions>() ?? new Scada.Server.Ai.AiOptions();
        var externalOptions = builder.Configuration.GetSection("External").Get<ExternalIntegrationOptions>() ?? new ExternalIntegrationOptions();
        var securityReport = SecurityConfigurationEvaluator.Evaluate(
            builder.Environment.IsDevelopment(), builder.Environment.EnvironmentName, builder.Configuration, secretResolver, scadaOptions, securityOptions,
            jwtOptions, ha, mcpOptions, aiOptions, externalOptions, jwtKeyIsTemporary);
        if (!securityReport.Ready)
        {
            throw new SecurityConfigurationException(securityReport.Checks.Where(x => x.Severity == SecuritySeverity.Error).ToArray());
        }
        builder.Services.AddSingleton(securityReport);
        builder.Services.AddSingleton(secretResolver);
        builder.Services.AddHostedService<ProductionConfigurationValidator>();
        builder.Services.Configure<JwtOptions>(options =>
        {
            options.Key = jwtOptions.Key;
            options.RequireSecureCookies = jwtOptions.RequireSecureCookies;
        });

        var credentialKeys = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scadaOptions.ConfigDbPath))!, "keys"));
        Scada.Server.Ha.HaDataProtection.Configure(builder.Services.AddDataProtection(), credentialKeys, ha.Enabled, ha.SharedKey, ha.SharedKeyPrevious);
        builder.Services.AddSingleton<IDeviceCredentials, DeviceCredentials>();

        builder.Services.AddSingleton<JwtTokenService>();
        builder.Services.AddSingleton<TokenUserCache>();
        builder.Services.AddSingleton<IRevokedSessionStore, PersistentRevokedSessionStore>();
        builder.Services.AddSingleton<IRefreshTokenStore, PersistentRefreshTokenStore>();
        builder.Services.AddSingleton<ISessionEventBus, RuntimeDbSessionEventBus>();
        builder.Services.AddSingleton<SessionRevocationCoordinator>();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var id = context.Principal?.GetUserId();
                        if (id is not int userId) { context.Fail("登录状态已变更，请重新登录"); return; }
                        // 已登出或被续期轮换掉的令牌立即失效，不等自然过期。
                        var revoked = context.HttpContext.RequestServices.GetRequiredService<IRevokedSessionStore>();
                        if (await revoked.IsRevokedAsync(context.Principal?.GetSessionId(), context.HttpContext.RequestAborted))
                        { context.Fail("登录状态已变更，请重新登录"); return; }
                        // 账号状态走 5 秒缓存，避免每个请求都查一次 Users 表（见 TokenUserCache）。
                        var cache = context.HttpContext.RequestServices.GetRequiredService<TokenUserCache>();
                        var valid = await cache.IsValidAsync(
                            userId,
                            context.Principal?.FindFirstValue(ClaimTypes.Role),
                            context.Principal?.FindFirstValue("credentialsVersion"),
                            context.HttpContext.RequestAborted);
                        if (!valid) context.Fail("登录状态已变更，请重新登录");
                    },
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(accessToken) &&
                            context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        {
                            context.Token = accessToken;
                        }
                        // 对外 API 密钥也用 Bearer 头，前缀 scada_；交给 ApiKey 方案，不按 JWT 解析。
                        var auth = context.Request.Headers.Authorization.ToString();
                        if (auth.StartsWith("Bearer scada_", StringComparison.OrdinalIgnoreCase))
                            context.NoResult();

                        return Task.CompletedTask;
                    }
                };
            }).AddScheme<AuthenticationSchemeOptions, GatewayAuthenticationHandler>(GatewayAuthenticationHandler.SchemeName, _ => { })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, _ => { });

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("GatewayAgent", policy => policy.AddAuthenticationSchemes(GatewayAuthenticationHandler.SchemeName).RequireAuthenticatedUser().RequireClaim("gateway-id"));
            // 对外 REST：API 密钥 与（可选）登录 JWT 均可；具体 scope 在端点内再判。
            options.AddPolicy(ExternalRestEndpoints.Policy, policy =>
            {
                policy.AddAuthenticationSchemes(ExternalSchemes(externalRest)).RequireAuthenticatedUser();
            });
            // AI 只读接口：与对外 REST 同一套鉴权（API 密钥 / 可选 JWT），但只挂只读端点。
            options.AddPolicy(AiEndpoints.Policy, policy =>
            {
                policy.AddAuthenticationSchemes(ExternalSchemes(externalRest)).RequireAuthenticatedUser();
            });
            // AI 故障诊断后台任务：同时接受登录 JWT 与 API 密钥；端点内再检查 View/读取范围与任务归属。
            options.AddPolicy(AiDiagnosisJobEndpoints.Policy, policy =>
            {
                policy.AddAuthenticationSchemes(ExternalSchemes(externalRest)).RequireAuthenticatedUser();
            });
            AccessPolicies.Register(options);
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        builder.Services.AddExceptionHandler<Scada.Server.Middleware.HistoryQueryExceptionHandler>();
        // 顺序有意义：先由业务异常处理器筛选，未认领的异常落到兜底处理器记录并返回追踪号。
        builder.Services.AddExceptionHandler<Scada.Server.Middleware.UnhandledExceptionHandler>();
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("web", policy => policy
                .WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials());
            var externalOrigins = externalRest.CorsOrigins
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (externalOrigins.Length > 0)
            {
                options.AddPolicy("external", policy => policy
                    .WithOrigins(externalOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders(
                        "Retry-After", "X-RateLimit-Limit", "X-RateLimit-Remaining", "X-RateLimit-Reset",
                        "RateLimit-Limit", "RateLimit-Remaining", "RateLimit-Reset",
                        "X-Trace-Id", "X-Correlation-Id", "X-Api-Version", "X-Scada-Api-Version",
                        "Deprecation", "Sunset", "Link", "X-Scada-More", "X-Scada-Next", "Idempotency-Replayed"));
            }
        });

        builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, AuditingAuthorizationResultHandler>();
        builder.Services.AddSingleton<RealtimeSubscriptionStore>();
        builder.Services.AddSingleton<RealtimeContinuityStore>();
        builder.Services.AddSingleton<RealtimeOutboundDispatcher>();
        builder.Services.AddHostedService<RealtimeSubscriptionJanitor>();
        builder.Services.AddSingleton<LoginThrottle>();
        builder.Services.AddSingleton<KioskMonitorSessionStore>();
        builder.Services.AddSingleton<WorkerHealthRegistry>();
        builder.Services.AddSingleton<Scada.Engine.Health.IHealthContributor>(sp => sp.GetRequiredService<WorkerHealthRegistry>());
        builder.Services.AddSingleton<SessionRegistry>(sp =>
            new SessionRegistry(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Server.Ha.HaOptions>>().Value.NodeId));
        builder.Services.AddHostedService<SessionReaper>();
        builder.Services.AddHostedService<SessionRevocationEventWorker>();
        builder.Services.AddHostedService<SessionConnectionHeartbeatWorker>();

        return new ScadaSecuritySetup(jwtOptions, jwtKeyIsTemporary);
    }

    private static string[] ExternalSchemes(ExternalRestOptions externalRest)
    {
        var schemes = new List<string>();
        if (externalRest.AllowJwt) schemes.Add(JwtBearerDefaults.AuthenticationScheme);
        if (externalRest.AllowApiKey) schemes.Add(ApiKeyAuthenticationHandler.SchemeName);
        // 显式关闭所有认证方式时配置校验会阻断启动；保留 API Key 方案避免开发环境绕过校验后无 Scheme 可解析。
        if (schemes.Count == 0) schemes.Add(ApiKeyAuthenticationHandler.SchemeName);
        return schemes.ToArray();
    }
}
