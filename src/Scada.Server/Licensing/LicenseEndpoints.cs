using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Licensing;

public sealed record LicenseActivateRequest(string Code);

public sealed record LicenseRenewalRequestBody(string? Purpose, string? PreviousMachineId, string? Note);

public static class LicenseEndpoints
{
    public static void MapLicenseEndpoints(this IEndpointRouteBuilder app)
    {
        // 过期后仍必须可读：前端靠它显示不可关闭的激活弹窗与影响范围。读取前按当前时间重新判定，保证不是上一分钟的缓存状态。
        app.MapGet("/api/license", (LicenseService license) =>
            {
                license.Reevaluate();
                return Results.Ok(license.Current);
            })
            .RequireAuthorization(AccessPolicies.View);

        app.MapPost("/api/license/preview", async (
                LicenseActivateRequest request,
                LicenseService license,
                IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
                CancellationToken cancellationToken) =>
            {
                await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
                await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
                var devices = await db.Devices.CountAsync(cancellationToken);
                var tags = await db.Tags.CountAsync(cancellationToken);
                var (preview, error) = license.Preview(request.Code ?? "", devices, tags);
                return preview is null ? EndpointHelpers.BadRequest(error ?? "激活码无效") : Results.Ok(preview);
            })
            .RequireAuthorization(AccessPolicies.GlobalManageUsers).MarkReadOnlyQuery();

        app.MapPost("/api/license/activate", async (
                LicenseActivateRequest request,
                LicenseService license,
                LicenseRecoveryVerifier recovery,
                ILogger<LicenseService> logger,
                HttpContext http,
                IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
                CancellationToken cancellationToken) =>
            {
                var wasBlocked = license.Current.Blocked;
                var (ok, error) = license.Activate(request.Code ?? "");
                await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
                await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserId = http.User.GetUserId(),
                    UserName = http.User.GetUserName(),
                    Ts = ScadaTime.NowMs(),
                    Action = "激活授权",
                    Result = ok ? "成功" : "失败：" + error
                });
                await db.SaveChangesAsync(cancellationToken);
                await runtime.SaveChangesAsync(cancellationToken);

                if (ok)
                {
                    // 恢复（受限 → 可用）或普通续期：重新校验会话与未决操作，报告写入授权状态与审计。
                    try
                    {
                        await recovery.VerifyAsync(wasBlocked ? "recovery" : "activate",
                            new LicenseRecoveryActor(http.User.GetUserId(), http.User.GetUserName()), cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "激活后恢复复核失败，可在授权页手动重新校验");
                    }
                }

                return ok
                    ? Results.Ok(license.Current)
                    : ApiProblem.BadRequest(error ?? "请求无效");
            })
            .RequireAuthorization(AccessPolicies.GlobalManageUsers)
            .AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();

        // 断网站点的离线续期/换机/恢复演练申请：生成后可复制或保存为 JSON 交给厂商，厂商用 Scada.LicenseTool renew 离线签发。
        app.MapPost("/api/license/renewal-request", async (
                LicenseRenewalRequestBody request,
                LicenseService license,
                HttpContext http,
                IDbContextFactory<RuntimeDbContext> runtimeFactory,
                CancellationToken cancellationToken) =>
            {
                var purposeText = request.Purpose ?? nameof(LicenseRenewalPurpose.Renewal);
                if (!Enum.TryParse<LicenseRenewalPurpose>(purposeText, ignoreCase: true, out var purpose))
                    return EndpointHelpers.BadRequest("续期申请用途无效");
                if ((request.Note?.Length ?? 0) > 300)
                    return EndpointHelpers.BadRequest("备注不能超过 300 个字符");
                var renewal = license.GenerateRenewalRequest(purpose, request.PreviousMachineId, request.Note);

                const string requestAction = "生成离线续期申请";
                var requestResult = $"{renewal.Purpose} / {renewal.RequestId} / {renewal.MachineId}";
                await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserId = http.User.GetUserId(),
                    UserName = http.User.GetUserName(),
                    Ts = ScadaTime.NowMs(),
                    Action = requestAction,
                    Result = requestResult
                });
                await runtime.SaveChangesAsync(cancellationToken);
                return Results.Ok(renewal);
            })
            .RequireAuthorization(AccessPolicies.GlobalManageUsers)
            .AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();

        app.MapGet("/api/license/history", (LicenseService license) => Results.Ok(license.History))
            .RequireAuthorization(AccessPolicies.GlobalManageUsers);

        app.MapGet("/api/license/recovery", (LicenseService license) => Results.Ok(license.LastRecovery))
            .RequireAuthorization(AccessPolicies.GlobalManageUsers);

        // 手动复核（恢复演练/现场验收用）：收口过期未决操作并返回当前待核对数量。
        app.MapPost("/api/license/recovery/verify", async (
                LicenseRecoveryVerifier recovery,
                HttpContext http,
                CancellationToken cancellationToken) =>
                Results.Ok(await recovery.VerifyAsync("manual",
                    new LicenseRecoveryActor(http.User.GetUserId(), http.User.GetUserName()), cancellationToken)))
            .RequireAuthorization(AccessPolicies.GlobalManageUsers)
            .AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();
    }
}