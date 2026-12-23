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

public sealed record LicenseWriteOffRequest(string? Proof, string? Note);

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
                IDbContextFactory<ConfigDbContext> contextFactory,
                CancellationToken cancellationToken) =>
            {
                var purposeText = request.Purpose ?? nameof(LicenseRenewalPurpose.Renewal);
                if (!Enum.TryParse<LicenseRenewalPurpose>(purposeText, ignoreCase: true, out var purpose))
                    return EndpointHelpers.BadRequest("续期申请用途无效");
                if ((request.Note?.Length ?? 0) > 300)
                    return EndpointHelpers.BadRequest("备注不能超过 300 个字符");
                await using var config = await contextFactory.CreateDbContextAsync(cancellationToken);
                var devices = await config.Devices.CountAsync(cancellationToken);
                var tags = await config.Tags.CountAsync(cancellationToken);
                var renewal = license.GenerateRenewalRequest(purpose, request.PreviousMachineId, request.Note, devices, tags);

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

        // 换机台账：新站激活换机许可只生成待核销记录；旧站停用凭证由线下核对后在此登记，系统不自动声称旧机已撤销。
        app.MapGet("/api/license/machine-replacements", (LicenseService license) => Results.Ok(license.MachineReplacements))
            .Produces<LicenseMachineReplacement[]>()
            .RequireAuthorization(AccessPolicies.GlobalManageUsers).MarkReadOnlyQuery();

        app.MapPost("/api/license/machine-replacements/{id}/writeoff", async (
                string id,
                LicenseWriteOffRequest request,
                LicenseService license,
                HttpContext http,
                IDbContextFactory<RuntimeDbContext> runtimeFactory,
                CancellationToken cancellationToken) =>
            {
                var (record, error) = license.RecordMachineWriteOffProof(id, request.Proof ?? "", http.User.GetUserName(), request.Note);
                if (record is null) return ApiProblem.BadRequest(error ?? "登记失败");
                await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserId = http.User.GetUserId(),
                    UserName = http.User.GetUserName(),
                    Ts = ScadaTime.NowMs(),
                    Action = "登记换机旧站停用凭证",
                    Result = $"换机记录 {record.Id} / 新站授权 {record.LicenseId} / 凭证 {record.OldSiteDeactivationProof}"
                });
                await runtime.SaveChangesAsync(cancellationToken);
                return Results.Ok(record);
            })
            .Produces<LicenseMachineReplacement>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(AccessPolicies.GlobalManageUsers)
            .AddEndpointFilter<AuditFailuresFilter>().MarkConfigurationWrite();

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