using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;

namespace Scada.Server.Licensing;

/// <summary>恢复复核的发起人：自动（system）或手动校验的管理员。</summary>
public readonly record struct LicenseRecoveryActor(int? UserId, string UserName)
{
    public static readonly LicenseRecoveryActor System = new(null, "system");
}

/// <summary>
/// 恢复后重新校验会话与未决操作：
/// 1) 会话：受限时已由 <see cref="LicenseService"/> 主动断开全部实时会话，恢复后客户端必须重新连接并经闸门与权限校验后重新订阅；
/// 2) 未决操作：先按原有效期收口待复核控制请求（过期作废，恢复后不会自动执行），再统计仍待复核的控制请求、
///    未完成的配方下载与未释放的点动保持租约，供现场逐项核对。
/// 报告写入授权快照（LastRecovery）与运行审计日志。
/// </summary>
public sealed class LicenseRecoveryVerifier(
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ControlWorkflowService workflow,
    SessionRegistry sessions,
    LicenseService license,
    TimeProvider time,
    ILogger<LicenseRecoveryVerifier> logger)
{
    public async Task<LicenseRecoveryReport> VerifyAsync(string trigger, LicenseRecoveryActor actor, CancellationToken ct)
    {
        // 先把状态按当前时间重新判定，避免拿着上一分钟的缓存状态做恢复判断。
        license.Reevaluate();

        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var pendingBefore = await runtime.ControlRequests.CountAsync(x => x.Status == ControlRequestStatus.Pending, ct);
        await workflow.ExpireAsync(ct);
        var pendingAfter = await runtime.ControlRequests.CountAsync(x => x.Status == ControlRequestStatus.Pending, ct);
        var expiredNow = Math.Max(0, pendingBefore - pendingAfter);
        var pendingRecipes = await runtime.RecipeDownloads.CountAsync(
            x => x.Status == RecipeDownloadStatus.Pending || x.Status == RecipeDownloadStatus.Running, ct);
        var activeLeases = await runtime.MomentaryLeases.CountAsync(
            x => x.State == MomentaryLeaseState.Starting || x.State == MomentaryLeaseState.Active, ct);

        var snapshot = license.Current;
        var activeSessions = sessions.Count;
        var aborted = license.SessionsAbortedOnBlock;
        var summary =
            $"实时会话 {activeSessions} 个（进入受限时断开 {aborted} 个）；待复核控制请求 {pendingAfter} 个（本次作废 {expiredNow} 个）；待处理配方下载 {pendingRecipes} 条；未释放点动租约 {activeLeases} 条";
        var report = new LicenseRecoveryReport(
            time.GetUtcNow(),
            trigger,
            snapshot.Status.ToString(),
            snapshot.LicenseId,
            snapshot.Customer,
            snapshot.ExpiresAt,
            activeSessions,
            aborted,
            pendingAfter,
            expiredNow,
            pendingRecipes,
            activeLeases,
            summary);

        const string auditAction = "授权恢复复核";
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = actor.UserId,
            UserName = actor.UserName,
            Ts = ScadaTime.NowMs(),
            Action = auditAction,
            Result = summary
        });
        await runtime.SaveChangesAsync(ct);

        license.RecordRecovery(report);
        logger.LogInformation("授权恢复复核（{Trigger}）：{Summary}", trigger, summary);
        return report;
    }
}