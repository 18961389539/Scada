using Microsoft.EntityFrameworkCore;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Services;

// 兜底回收：管理员改角色/停用账号/删号后，即使没有走管理端点（例如直接改库），
// 也会在一个周期内断开旧的实时连接。
public sealed class SessionReaper(
    SessionRegistry registry,
    IDbContextFactory<ConfigDbContext> factory,
    ILogger<SessionReaper> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var revoked = await SweepAsync(stoppingToken);
                    if (revoked > 0) logger.LogWarning("已断开 {Count} 个失效的实时连接", revoked);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "实时连接有效性检查失败，下个周期重试");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        if (registry.Count == 0) return 0;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var users = await db.Users.AsNoTracking()
            .Select(x => new { x.Id, x.Enabled, x.Role, x.PasswordHash })
            .ToListAsync(cancellationToken);
        var assignments = await (from a in db.UserRoleAssignments.AsNoTracking()
                                 join r in db.AccessRoles.AsNoTracking() on a.RoleId equals r.Id
                                 select new { a.UserId, r.Permissions, a.AreaId }).ToListAsync(cancellationToken);
        var grantsByUser = assignments.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.ToList());
        var valid = new Dictionary<int, (string Role, string Version, string Signature)>();
        foreach (var user in users.Where(x => x.Enabled))
        {
            var grants = new List<AccessGrant>();
            var builtIn = Permissions.ForBuiltIn(user.Role);
            if (builtIn != Permission.None) grants.Add(new AccessGrant(builtIn, null));
            if (grantsByUser.TryGetValue(user.Id, out var own))
                grants.AddRange(own.Select(x => new AccessGrant(x.Permissions, x.AreaId)));
            valid[user.Id] = (user.Role.ToString(), JwtTokenService.CredentialsVersion(user.PasswordHash), AccessSignature.Of(grants));
        }

        return registry.AbortWhere(entry =>
            !valid.TryGetValue(entry.UserId, out var current)
            || current.Role != entry.Role
            || current.Version != entry.CredentialsVersion
            // 角色没变但区域/角色授权被改（直接改库或管理端撤销）：授权指纹变化即断开旧连接。
            || (!string.IsNullOrEmpty(entry.AccessSignature) && current.Signature != entry.AccessSignature));
    }
}
