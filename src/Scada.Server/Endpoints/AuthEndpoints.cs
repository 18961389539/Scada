using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
/// <summary>
/// CsrfToken 仅在浏览器 Cookie 会话下返回：前端把它放进内存并随写请求回送 X-Scada-CSRF。
/// 桌面原生会话（X-Scada-Client: desktop）不签发 Cookie，CsrfToken 为 null。
/// </summary>
public sealed record SessionResponse(string Token, DateTimeOffset ExpiresAt, SessionUserView User,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? CsrfToken = null);

public static class AuthEndpoints
{
    private static bool IsDesktopClient(HttpContext http) =>
        string.Equals(http.Request.Headers[ClientControlPolicy.ClientHeader].FirstOrDefault(), "desktop", StringComparison.OrdinalIgnoreCase);

    private static bool SharedWorkstationHeader(HttpContext http) =>
        http.Request.Headers["X-Scada-Shared-Workstation"].ToString() is "1" or "true" or "True";

    private static TimeSpan RefreshLifetime(IOptions<JwtOptions> options, bool sharedWorkstation) =>
        sharedWorkstation
            ? TimeSpan.FromMinutes(Math.Max(options.Value.SharedWorkstationRefreshExpireMinutes, 1))
            : TimeSpan.FromHours(Math.Max(options.Value.RefreshExpireHours, 1));

    private static string ReadJti(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .First(c => c.Type == JwtRegisteredClaimNames.Jti).Value;

    /// <summary>签发浏览器会话：内存短期 Access Token + HttpOnly Refresh Cookie + 会话绑定 CSRF Cookie。</summary>
    private static async Task<(string Token, DateTimeOffset ExpiresAt, string CsrfToken, string SessionId)> IssueBrowserSession(
        HttpContext http, User user, bool sharedWorkstation, JwtTokenService tokenService,
        IRefreshTokenStore refreshTokens, IOptions<JwtOptions> jwtOptions, CancellationToken cancellationToken)
    {
        var (token, expiresAt) = tokenService.Create(user, sharedWorkstation);
        var sessionId = ReadJti(token);
        var issue = await refreshTokens.IssueAsync(user.Id, JwtTokenService.CredentialsVersion(user), sharedWorkstation,
            RefreshLifetime(jwtOptions, sharedWorkstation), accessSessionId: sessionId, cancellationToken: cancellationToken);
        var secure = SessionCookies.RequireSecure(http, jwtOptions);
        SessionCookies.IssueRefresh(http, issue.Token, issue.Session.ExpiresAt, secure);
        SessionCookies.IssueCsrf(http, issue.Session.CsrfToken, secure);
        return (token, expiresAt, issue.Session.CsrfToken, sessionId);
    }

    private static async Task RevokeRefreshFamily(string? familyId, IRefreshTokenStore refreshTokens,
        SessionRevocationCoordinator revocations, CancellationToken cancellationToken)
    {
        var jtis = await refreshTokens.RevokeFamilyAsync(familyId, cancellationToken);
        await revocations.RevokeJtisAsync(jtis, cancellationToken: cancellationToken);
    }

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
            IRefreshTokenStore refreshTokens,
            SessionRevocationCoordinator revocations,
            IOptions<JwtOptions> jwtOptions,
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

                return ApiProblem.FromStatus(401, "用户名或密码错误", ApiErrorCodes.InvalidCredentials);
            }

            throttle.Reset(key);
            var desktopSession = IsDesktopClient(http);
            var sharedWorkstation = SharedWorkstationHeader(http);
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
            var view = new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword,
                AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)));
            if (desktopSession)
            {
                // 可信桌面原生进程：令牌只在本机进程内存中，无需浏览器 Cookie 与 CSRF。
                var (token, expiresAt) = tokenService.Create(user, sharedWorkstation, desktopSession: true);
                return Results.Ok(new SessionResponse(token, expiresAt, view));
            }

            // 同一浏览器重新登录：旧刷新会话立即作废，避免切换账号后旧 Cookie 仍可续期。
            var previousCookie = http.Request.Cookies[RefreshTokenStore.CookieName];
            if (await refreshTokens.FindAsync(previousCookie, cancellationToken) is { } previous)
                await RevokeRefreshFamily(previous.FamilyId, refreshTokens, revocations, cancellationToken);
            var (accessToken, accessExpires, csrf, _) = await IssueBrowserSession(http, user, sharedWorkstation, tokenService, refreshTokens, jwtOptions, cancellationToken);
            return Results.Ok(new SessionResponse(accessToken, accessExpires, view, csrf));
        }).Produces<SessionResponse>().MarkConfigurationWrite();

        // 仅 DemoMode：为网页和桌面签发默认管理员会话，客户端不必保存或填写口令。
        // 非演示部署返回 404，避免把这条入口暴露成“免密登录”。
        group.MapPost("/demo-session", async (
            HttpContext http,
            IOptions<ScadaSettings> options,
            IOptions<JwtOptions> jwtOptions,
            IDbContextFactory<ConfigDbContext> contextFactory,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            JwtTokenService tokenService,
            TokenUserCache tokenCache,
            IRefreshTokenStore refreshTokens,
            SessionRevocationCoordinator revocations,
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
            var view = new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword,
                AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)));
            if (IsDesktopClient(http))
            {
                var (token, expiresAt) = tokenService.Create(user, desktopSession: true);
                return Results.Ok(new SessionResponse(token, expiresAt, view));
            }

            var previousCookie = http.Request.Cookies[RefreshTokenStore.CookieName];
            if (await refreshTokens.FindAsync(previousCookie, cancellationToken) is { } previous)
                await RevokeRefreshFamily(previous.FamilyId, refreshTokens, revocations, cancellationToken);
            var (accessToken, accessExpires, csrf, _) = await IssueBrowserSession(http, user, SharedWorkstationHeader(http), tokenService, refreshTokens, jwtOptions, cancellationToken);
            return Results.Ok(new SessionResponse(accessToken, accessExpires, view, csrf));
        }).WithName("CreateDemoSession").WithSummary("Issue a default administrator session when DemoMode is enabled")
            .Produces<SessionResponse>().Produces(StatusCodes.Status404NotFound).MarkConfigurationWrite();

        group.MapGet("/me", async (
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

        // 令牌续期：
        // 1) 浏览器走 HttpOnly Refresh Cookie + CSRF 双重提交，单轮换并校验账号状态/公共工位标记；
        //    旧 Access Token 立即作废，实时连接迁移到新会话号，Cookie 同时轮换。
        // 2) 无 Cookie 时兼容桌面原生与既有 Bearer 续期调用，按原令牌的会话类型签发。
        // 端点显式 AllowAnonymous（FallbackPolicy 会要求认证），由内部两条路径各自完成凭据校验。
        app.MapPost("/api/auth/refresh", async (
            HttpContext http,
            IOptions<JwtOptions> jwtOptions,
            IDbContextFactory<ConfigDbContext> contextFactory,
            JwtTokenService tokenService,
            SessionRevocationCoordinator revocations,
            SessionRegistry sessions,
            KioskMonitorSessionStore kioskMonitors,
            IRefreshTokenStore refreshTokens,
            TokenUserCache tokenCache,
            Scada.Data.AccessModelProvider access,
            CancellationToken cancellationToken) =>
        {
            var refreshCookie = http.Request.Cookies[RefreshTokenStore.CookieName];
            var secure = SessionCookies.RequireSecure(http, jwtOptions);
            if (!string.IsNullOrEmpty(refreshCookie))
            {
                var current = await refreshTokens.FindAsync(refreshCookie, cancellationToken);
                if (current is null)
                {
                    // 已轮换/失效的 Cookie 再次出现：走 Rotate 触发重用检测并整族吊销活令牌。
                    var replay = await refreshTokens.RotateAsync(refreshCookie, TimeSpan.FromMinutes(1), cancellationToken);
                    await revocations.RevokeJtisAsync(replay.RevokedAccessSessions, cancellationToken: cancellationToken);
                    SessionCookies.Clear(http, secure);
                    return Results.Unauthorized();
                }
                await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
                var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == current.UserId, cancellationToken);
                var valid = user is { Enabled: true } && await tokenCache.IsValidAsync(
                    user.Id, user.Role.ToString(), JwtTokenService.CredentialsVersion(user), cancellationToken);
                // 公共工位不能借续期升级成普通长会话；切换工位模式需重新登录。
                if (user is not { Enabled: true } || !valid || SharedWorkstationHeader(http) != current.SharedWorkstation)
                {
                    await RevokeRefreshFamily(current.FamilyId, refreshTokens, revocations, cancellationToken);
                    SessionCookies.Clear(http, secure);
                    return Results.Unauthorized();
                }

                var rotation = await refreshTokens.RotateAsync(refreshCookie, RefreshLifetime(jwtOptions, current.SharedWorkstation), cancellationToken);
                if (rotation.Issue is null)
                {
                    // 重用检测已吊销整族：同步作废该族仍存活的 Access Token 与实时连接，并清掉浏览器 Cookie。
                    await revocations.RevokeJtisAsync(rotation.RevokedAccessSessions, cancellationToken: cancellationToken);
                    SessionCookies.Clear(http, secure);
                    return Results.Unauthorized();
                }
                var rotated = rotation.Issue;
                var (token, expiresAt) = tokenService.Create(user, rotated.Session.SharedWorkstation);
                var newSession = ReadJti(token);
                await refreshTokens.BindAccessSessionAsync(rotated.Session.TokenHash, newSession, cancellationToken);
                var principal = new JwtSecurityTokenHandler().ReadJwtToken(token);
                http.User = new ClaimsPrincipal(new ClaimsIdentity(principal.Claims, "Bearer"));
                if (current.AccessSessionId is { Length: > 0 } previous && previous != newSession)
                {
                    await revocations.RevokeJtisAsync([previous],
                        DateTimeOffset.UtcNow.AddMinutes(Math.Max(jwtOptions.Value.AccessExpireMinutes, 1) + 1), cancellationToken);
                    sessions.RenameSession(previous, newSession);
                    kioskMonitors.Transfer(previous, http);
                }
                SessionCookies.IssueRefresh(http, rotated.Token, rotated.Session.ExpiresAt, secure);
                SessionCookies.IssueCsrf(http, rotated.Session.CsrfToken, secure);
                return Results.Ok(new SessionResponse(token, expiresAt, new SessionUserView(user.Id, user.UserName, user.DisplayName,
                    user.Role.ToString(), user.Locale, user.MustChangePassword,
                    AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken))), rotated.Session.CsrfToken));
            }

            var userId = http.User.GetUserId();
            if (userId is null) return Results.Unauthorized();
            await using var bearerDb = await contextFactory.CreateDbContextAsync(cancellationToken);
            var bearerUser = await bearerDb.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (bearerUser is null || !bearerUser.Enabled) return Results.Unauthorized();
            var previousSession = http.User.GetSessionId();
            var previousExpires = http.User.GetTokenExpiresTs();
            var sharedWorkstation = http.User.GetSharedWorkstation();
            var desktopSession = http.User.GetDesktopSession();
            var (bearerToken, bearerExpires) = tokenService.Create(bearerUser, sharedWorkstation, desktopSession);
            var refreshed = new SessionResponse(bearerToken, bearerExpires, new SessionUserView(bearerUser.Id, bearerUser.UserName, bearerUser.DisplayName,
                bearerUser.Role.ToString(), bearerUser.Locale, bearerUser.MustChangePassword,
                AccessEndpoints.Describe(await access.ForUserAsync(bearerUser.Id, cancellationToken))));
            var bearerPrincipal = new JwtSecurityTokenHandler().ReadJwtToken(bearerToken);
            http.User = new ClaimsPrincipal(new ClaimsIdentity(bearerPrincipal.Claims, "Bearer"));
            // 服务端续期：旧令牌立即作废（防重放），已建立的实时连接改挂到新会话号下。
            var newBearerSession = bearerPrincipal.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Jti)?.Value;
            if (previousSession is not null && previousSession != newBearerSession)
                await revocations.RevokeJtisAsync([previousSession],
                    previousExpires is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null, cancellationToken);
            sessions.RenameSession(previousSession, newBearerSession);
            kioskMonitors.Transfer(previousSession, http);
            return Results.Ok(refreshed);
        }).AllowAnonymous().Produces<SessionResponse>().MarkConfigurationWrite();

        // 登出：当前令牌立即作废并断开它建立的实时连接，避免共用电脑上离开后旧页面/旧订阅继续收数据。
        // 浏览器会话同时清理 Refresh Cookie 与整个会话家族（含当前的 Access Token jti）。
        app.MapPost("/api/auth/logout", async (
            HttpContext http,
            IOptions<JwtOptions> jwtOptions,
            SessionRevocationCoordinator revocations,
            IRefreshTokenStore refreshTokens,
            IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken cancellationToken) =>
        {
            var sessionId = http.User.GetSessionId();
            DateTimeOffset? expiresAt = http.User.GetTokenExpiresTs() is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            var familyJtis = await refreshTokens.RevokeByAccessSessionAsync(sessionId, cancellationToken);
            await revocations.RevokeJtisAsync([.. familyJtis, sessionId ?? string.Empty], expiresAt, cancellationToken);
            SessionCookies.Clear(http, SessionCookies.RequireSecure(http, jwtOptions));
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
            IOptions<JwtOptions> jwtOptions,
            IDbContextFactory<ConfigDbContext> contextFactory,
            JwtTokenService tokenService,
            Scada.Data.AccessModelProvider access,
            LoginThrottle throttle,
            TokenUserCache tokenCache,
            KioskMonitorSessionStore kioskMonitors,
            IRefreshTokenStore refreshTokens,
            SessionRevocationCoordinator revocations,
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
            // 口令变更后所有刷新会话一并作废，防止旧 Refresh Cookie 继续换发 Access Token。
            var revokedJtis = await refreshTokens.RevokeUserAsync(user.Id, cancellationToken);
            await revocations.RevokeJtisAsync(revokedJtis, cancellationToken: cancellationToken);
            await revocations.RevokeUserAsync(user.Id, cancellationToken);
            // 改密成功说明就是本人在操作，顺手解掉登录失败锁定，避免他刚解锁又被自己卡住。
            throttle.Reset(LoginThrottle.Key(user.UserName, http.Connection.RemoteIpAddress?.ToString()));

            var view = new SessionUserView(user.Id, user.UserName, user.DisplayName,
                user.Role.ToString(), user.Locale, user.MustChangePassword,
                AccessEndpoints.Describe(await access.ForUserAsync(user.Id, cancellationToken)));
            if (http.User.GetDesktopSession())
            {
                var (token, expiresAt) = tokenService.Create(user, desktopSession: true);
                return Results.Ok(new SessionResponse(token, expiresAt, view));
            }
            var (accessToken, accessExpires, csrf, _) = await IssueBrowserSession(http, user, http.User.GetSharedWorkstation(), tokenService, refreshTokens, jwtOptions, cancellationToken);
            return Results.Ok(new SessionResponse(accessToken, accessExpires, view, csrf));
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
