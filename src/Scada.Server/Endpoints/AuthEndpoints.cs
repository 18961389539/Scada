using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record LoginRequest(string UserName, string Password);
public sealed record LocaleRequest(string? Locale);
public sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword);
/// <summary>Public site identity and explicitly enabled demo presentation, without operational configuration.</summary>
public sealed record SiteInfoResponse(string SiteName, bool DemoMode);
public sealed record SessionUserView(int Id, string UserName, string DisplayName, string Role, string? Locale,
    bool MustChangePassword, AccessEndpoints.AccessView Access);
public sealed record SessionResponse(string Token, DateTimeOffset ExpiresAt, SessionUserView User);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").AllowAnonymous();

        group.MapGet("/site-info", (IOptions<ScadaSettings> options, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SiteInfoResponse(options.Value.SiteName.Trim(), options.Value.DemoMode));
        }).WithName("GetSiteInfo").WithSummary("Get public site identity and demo display mode").Produces<SiteInfoResponse>();

        group.MapPost("/login", async (
            LoginRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            JwtTokenService tokenService,
            LoginThrottle throttle,
            TokenUserCache tokenCache,
            KioskMonitorSessionStore kioskMonitors,
            Scada.Data.AccessModelProvider access,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Password))
            {
                return EndpointHelpers.BadRequest("用户名和密码不能为空");
            }

            var key = LoginThrottle.Key(request.UserName, http.Connection.RemoteIpAddress?.ToString());
            if (throttle.IsLocked(key, out var retryAfter))
            {
                var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                return ApiProblem.FromStatus(429, $"登录失败次数过多，请在 {seconds} 秒后重试");
            }

            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.AsNoTracking()
                .FirstOrDefaultAsync(x => x.UserName == request.UserName, cancellationToken);

            if (user is null || !user.Enabled || !PasswordHasher.Verify(request.Password, user.PasswordHash))
            {
                throttle.RecordFailure(key);
                if (user is not null)
                {
                    // 已知账号的失败尝试写入审计，供管理员发现异常登录；未知用户名只记日志，避免被刷量污染审计表。
                    runtime.OperationLogs.Add(new OperationLog
                    {
                        UserId = user.Id,
                        UserName = user.UserName,
                        Ts = ScadaTime.NowMs(),
                        Action = "登录",
                        Result = user.Enabled ? "失败：密码错误" : "失败：账号已停用",
                        Source = Audit.SourceOf(http),
                        TargetType = "User",
                        TargetId = user.Id.ToString(CultureInfo.InvariantCulture)
                    });
                    await db.SaveChangesAsync(cancellationToken);
                    await runtime.SaveChangesAsync(cancellationToken);
                }
                else
                {
                    loggerFactory.CreateLogger(nameof(AuthEndpoints)).LogWarning("登录失败：用户名 {UserName} 不存在，来源 {Address}", request.UserName, key);
                }

                return ApiProblem.FromStatus(401, "用户名或密码错误");
            }

            throttle.Reset(key);
            var sharedWorkstation = http.Request.Headers["X-Scada-Shared-Workstation"].ToString() is "1" or "true" or "True";
            // 存量口令哈希（旧三段式或迭代数低于当前标准）在登录成功后原地升级：
            // 用户无感，也不用一次性迁移全库；新标准（60 万次）只对新口令生效。
            if (PasswordHasher.NeedsRehash(user.PasswordHash))
            {
                var upgraded = PasswordHasher.Hash(request.Password);
                await db.Users.Where(x => x.Id == user.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PasswordHash, upgraded), cancellationToken);
                // AsNoTracking 实体不会跟着 UPDATE 变：令牌里的凭据版本必须按新哈希计算，否则签发后立刻被判定失效。
                user.PasswordHash = upgraded;
            }
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = user.Id,
                UserName = user.UserName,
                Ts = ScadaTime.NowMs(),
                Action = sharedWorkstation ? "登录（公共工位）" : "登录",
                Result = "成功",
                Source = Audit.SourceOf(http),
                TargetType = "User",
                TargetId = user.Id.ToString(CultureInfo.InvariantCulture)
            });
            await db.SaveChangesAsync(cancellationToken);
            await runtime.SaveChangesAsync(cancellationToken);

            // 登录成功意味着账号刚通过密码校验：清掉校验缓存，避免"刚被管理员启用"的账号
            // 因为 5 秒窗口内还留着旧的停用状态而拿到一个立刻被判失效的令牌。
            // 不在这里 LeaveUser：Invalidate 只清 5 秒校验缓存，不会作废其他客户端已签发的令牌；
            // 若解开全部监视锁，大屏上仍有效的令牌会重新能下发。改密/撤销/删除仍会清理。
            tokenCache.Invalidate(user.Id);
            var (token, expiresAt) = tokenService.Create(user, sharedWorkstation);
            return Results.Ok(new SessionResponse(token, expiresAt, new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword, AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)))));
        }).Produces<SessionResponse>().MarkConfigurationWrite();

        // 仅 DemoMode：为网页和桌面签发默认管理员会话，客户端不必保存或填写口令。
        // 非演示部署返回 404，避免把这条入口暴露成“免密登录”。
        group.MapPost("/demo-session", async (
            HttpContext http,
            IOptions<ScadaSettings> options,
            IDbContextFactory<ConfigDbContext> contextFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            JwtTokenService tokenService,
            TokenUserCache tokenCache,
            Scada.Data.AccessModelProvider access,
            CancellationToken cancellationToken) =>
        {
            if (!options.Value.DemoMode) return Results.NotFound();

            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.FirstOrDefaultAsync(x => x.UserName == "admin" && x.Enabled, cancellationToken);
            if (user is null || user.Role != Scada.Core.Enums.UserRole.Admin)
            {
                return ApiProblem.FromStatus(503, "演示环境未找到可用的默认管理员账号");
            }

            if (user.MustChangePassword)
            {
                user.MustChangePassword = false;
                await db.SaveChangesAsync(cancellationToken);
            }

            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = user.Id,
                UserName = user.UserName,
                Ts = ScadaTime.NowMs(),
                Action = "演示登录",
                Result = "成功",
                Source = Audit.SourceOf(http),
                TargetType = "User",
                TargetId = user.Id.ToString(CultureInfo.InvariantCulture)
            });
            await runtime.SaveChangesAsync(cancellationToken);

            tokenCache.Invalidate(user.Id);
            var (token, expiresAt) = tokenService.Create(user);
            return Results.Ok(new SessionResponse(token, expiresAt, new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword, AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)))));
        }).WithName("CreateDemoSession").WithSummary("Issue a default administrator session when DemoMode is enabled")
            .Produces<SessionResponse>().Produces(StatusCodes.Status404NotFound).MarkConfigurationWrite();

        app.MapGet("/api/auth/me", async (
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetUserId();
            if (userId is null)
            {
                return Results.Unauthorized();
            }

            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || !user.Enabled)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(new SessionUserView(user.Id, user.UserName, user.DisplayName, user.Role.ToString(), user.Locale,
                user.MustChangePassword, AccessEndpoints.Describe(await http.GetAccessAsync())));
        }).Produces<SessionUserView>();

        // 令牌续期：只接受仍然有效的令牌，重新读库后按当前账号状态签发。
        // 停用、删除、权限收回都会在下一次续期时生效（旧令牌仍受 CredentialsVersion 约束）。
        app.MapPost("/api/auth/refresh", async (
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory,
            JwtTokenService tokenService,
            RevokedSessionStore revokedSessions,
            SessionRegistry sessions,
            KioskMonitorSessionStore kioskMonitors,
            Scada.Data.AccessModelProvider access,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetUserId();
            if (userId is null) return Results.Unauthorized();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            var previousSession = http.User.GetSessionId();
            var previousExpires = http.User.GetTokenExpiresTs();
            // 公共工位签发的短会话续期后仍是短会话，不能借续期升级成 8 小时长会话。
            var sharedWorkstation = http.User.GetSharedWorkstation();
            var (token, expiresAt) = tokenService.Create(user, sharedWorkstation);
            var refreshed = new SessionResponse(token, expiresAt, new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword, AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken))));
            var principal = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token);
            http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(principal.Claims, "Bearer"));
            // 服务端续期：旧令牌立即作废（防重放），已建立的实时连接改挂到新会话号下。
            var newSession = principal.Claims.FirstOrDefault(c => c.Type == System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
            if (previousSession is not null && previousSession != newSession)
                revokedSessions.Revoke(previousSession, previousExpires is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
            sessions.RenameSession(previousSession, newSession);
            kioskMonitors.Transfer(previousSession, http);
            return Results.Ok(refreshed);
        }).Produces<SessionResponse>().RequireAuthorization().MarkConfigurationWrite();

        // 登出：当前令牌立即作废并断开它建立的实时连接，避免共用电脑上离开后旧页面/旧订阅继续收数据。
        app.MapPost("/api/auth/logout", async (
            HttpContext http,
            RevokedSessionStore revokedSessions,
            SessionRegistry sessions,
            IDbContextFactory<RuntimeDbContext> runtimeFactory) =>
        {
            var sessionId = http.User.GetSessionId();
            revokedSessions.Revoke(sessionId, http.User.GetTokenExpiresTs() is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
            sessions.RevokeSession(sessionId ?? string.Empty);
            try
            {
                await using var runtime = await runtimeFactory.CreateDbContextAsync();
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserId = http.User.GetUserId(),
                    UserName = http.User.GetUserName(),
                    Ts = ScadaTime.NowMs(),
                    Action = "退出登录",
                    Result = "成功",
                    Source = Audit.SourceOf(http)
                });
                await runtime.SaveChangesAsync();
            }
            catch (Exception ex) { AuditFailures.Report(http.RequestServices, "logout-audit", ex); }
            return Results.NoContent();
        }).RequireAuthorization().Produces(StatusCodes.Status204NoContent).MarkConfigurationWrite();

        // 自助改密：首装管理员与管理员重置过口令的账号必须由本人换掉，换完立刻签发新令牌。
        // 口令变了 CredentialsVersion 就变，旧令牌会失效，所以这里必须连新令牌一起返回，
        // 否则用户改完密码就被踢回登录页，体验上像是改失败了。
        app.MapPost("/api/auth/password", async (
            PasswordChangeRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory,
            JwtTokenService tokenService,
            Scada.Data.AccessModelProvider access,
            LoginThrottle throttle,
            TokenUserCache tokenCache,
            KioskMonitorSessionStore kioskMonitors,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetUserId();
            if (userId is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.CurrentPassword)) return EndpointHelpers.BadRequest("请输入当前密码");
            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 6)
                return EndpointHelpers.BadRequest("新密码至少需要 6 个字符");

            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            if (!PasswordHasher.Verify(request.CurrentPassword, user.PasswordHash))
                return EndpointHelpers.BadRequest("当前密码不正确");
            if (PasswordHasher.Verify(request.NewPassword, user.PasswordHash))
                return EndpointHelpers.BadRequest("新密码不能与当前密码相同");

            user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
            user.MustChangePassword = false;
            user.PasswordChangedTs = ScadaTime.NowMs();
            Audit.Enqueue(db, http, $"修改密码：{user.UserName}", "User", user.Id,
                new { password = "old" }, new { password = "new" });
            await db.SaveChangesAsync(cancellationToken);
            // 密码变了，凭据版本随之改变：清掉令牌校验缓存，否则旧缓存会让刚签发的新令牌在 5 秒窗口内被判为失效。
            tokenCache.Invalidate(user.Id);
            kioskMonitors.LeaveUser(user.Id);
            // 改密成功说明就是本人在操作，顺手解掉登录失败锁定，避免他刚解锁又被自己卡住。
            throttle.Reset(LoginThrottle.Key(user.UserName, http.Connection.RemoteIpAddress?.ToString()));

            var (token, expiresAt) = tokenService.Create(user);
            return Results.Ok(new SessionResponse(token, expiresAt, new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword, AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)))));
        }).Produces<SessionResponse>().RequireAuthorization().MarkConfigurationWrite();

        // 个人语言偏好（按用户保存在服务端，任何已登录用户可改自己的）。
        app.MapPut("/api/auth/me/locale", async (LocaleRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            if (request.Locale is not (Scada.Server.Localization.Localizer.ZhCn or Scada.Server.Localization.Localizer.EnUs))
                return EndpointHelpers.BadRequest("语言仅支持 zh-CN 或 en-US");
            var userId = http.User.GetUserId();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || !user.Enabled) return Results.Unauthorized();
            user.Locale = request.Locale;
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization().MarkConfigurationWrite();
    }
}
