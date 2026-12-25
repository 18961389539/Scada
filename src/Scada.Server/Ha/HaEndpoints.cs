using System.IO.Compression;
using Scada.Engine.History;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Microsoft.EntityFrameworkCore;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Ha;

public sealed record HaActionRequest(string? Reason, bool Force = false);
public sealed record HaVerifyCommandRequest(string? Result, string? Note);
public sealed record HaVerifyCommandResponse(Guid CommandId, string Result, string Note, long VerifiedTs, string VerifiedBy, int PendingUnknownCommands, int VerifiedCommands);
public sealed record HaIntegrityReviewRequest(string? ItemKey, string? Result, string? Note);

public static class HaEndpoints
{
    public static void MapHaEndpoints(this IEndpointRouteBuilder app)
    {
        // 角色摘要：登录页和顶部横幅使用，匿名可读，只含角色与主机地址。
        app.MapGet("/api/ha/role", (HaCoordinator ha) => Results.Ok(new { enabled = ha.Enabled, node = ha.Enabled ? ha.NodeId : null, role = ha.Status().Role, primaryUrl = ha.PrimaryUrl })).AllowAnonymous();

        var group = app.MapGroup("/api/ha").RequireAuthorization(AccessPolicies.GlobalSystem);
        group.MapGet("/status", async (HaCoordinator ha, TakeoverReviewService review, CancellationToken ct) => Results.Ok(await ha.BuildStatusAsync(review, ct))).Produces<HaStatus>();
        group.MapGet("/preflight", (HaPreflightService preflight) => Results.Ok(preflight.Evaluate())).Produces<HaPreflightReport>();
        // P1-18 故障演练报告归档：查询历史归档，或接收外部真实双机演练生成并已签名的报告。
        group.MapGet("/fault-drills", (HaFaultDrillArchive archive) => Results.Ok(archive.List()))
            .Produces<IReadOnlyList<HaFaultDrillArchiveEntry>>().MarkReadOnlyQuery();
        group.MapGet("/fault-drills/{id}", (string id, HaFaultDrillArchive archive) =>
        {
            var report = archive.Get(id);
            return report is null ? Results.NotFound() : Results.Ok(report);
        }).Produces<HaFaultDrillReport>().ProducesProblems(StatusCodes.Status404NotFound).MarkReadOnlyQuery();
        group.MapPost("/fault-drills/archive", async (HaFaultDrillReport report, HttpContext http, HaFaultDrillArchive archive,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, ILogger<HaFaultDrillArchive> logger, CancellationToken ct) =>
        {
            try
            {
                var entry = await archive.ArchiveAsync(report, ct);
                try
                {
                    await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
                    runtime.OperationLogs.Add(new Scada.Core.Entities.OperationLog
                    {
                        UserId = http.User.GetUserId(),
                        UserName = http.User.GetUserName(),
                        Ts = ScadaTime.NowMs(),
                        Action = "HA 故障演练报告归档",
                        Result = $"{(entry.Ok ? "通过" : "失败")}；场景 {entry.ScenarioCount} 项；覆盖完整矩阵={entry.CoversFullMatrix}；SHA-256 {entry.Sha256}",
                        TargetType = "HaFaultDrill",
                        TargetId = entry.Id
                    });
                    await runtime.SaveChangesAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "写入 HA 故障演练报告归档审计失败：{Id}", entry.Id);
                }
                return Results.Ok(entry);
            }
            catch (InvalidOperationException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).Produces<HaFaultDrillArchiveEntry>().ProducesProblems(StatusCodes.Status400BadRequest)
            .MarkConfigurationWrite();
        // 接管核对：授权人员逐条确认结果未知的本机控制命令（单条接口，不提供批量确认，不重发命令）。
        group.MapPost("/takeover-review/commands/{id:guid}/verify", async (Guid id, HaVerifyCommandRequest request, HttpContext http, TakeoverReviewService review,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, IDbContextFactory<ConfigDbContext> configFactory, CancellationToken ct) =>
        {
            int? areaId;
            await using (var runtime = await runtimeFactory.CreateDbContextAsync(ct))
            {
                var command = await runtime.LocalControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (command is null) return Results.NotFound();
                if (command.State != "Unknown") return ApiProblem.Conflict("仅结果未知的本机控制命令需要核对");
                await using var config = await configFactory.CreateDbContextAsync(ct);
                areaId = await config.Tags.AsNoTracking().Where(x => x.Id == command.TagId).Select(x => (int?)x.AreaId).FirstOrDefaultAsync(ct);
            }
            var access = await http.GetAccessAsync();
            if (areaId is int area ? !access.Has(Permission.Control, area) : !access.HasGlobal(Permission.Control))
                return await Audit.ForbidAsync(http, "核对接管未知命令", "无该命令所属区域的控制权限", "LocalControlCommand", id);
            var userId = http.User.GetUserId(); var userName = http.User.GetUserName();
            var result = await review.VerifyUnknownCommandAsync(id, request.Result, request.Note, userId, userName, ct);
            return result.Outcome switch
            {
                CommandReviewOutcome.Recorded => Results.Ok(new HaVerifyCommandResponse(id, result.Result, result.Note, result.Ts, userName, result.PendingUnknownCommands, result.VerifiedCommands)),
                CommandReviewOutcome.NotFound => Results.NotFound(),
                CommandReviewOutcome.NotUnknown => ApiProblem.Conflict(result.Message),
                CommandReviewOutcome.AlreadyConfirmed => ApiProblem.Conflict(result.Message),
                _ => EndpointHelpers.BadRequest(result.Message)
            };
        }).Produces<HaVerifyCommandResponse>().MarkConfigurationWrite();
        // 评审项 15：接管完整性核对报告（只读查询）与人工核实工作台接口。
        group.MapGet("/takeover-integrity", (TakeoverIntegrityService integrity) => Results.Ok(integrity.ListReports())).Produces<IReadOnlyList<TakeoverIntegrityReport>>();
        group.MapGet("/takeover-integrity/{id}", (string id, TakeoverIntegrityService integrity) =>
        {
            var report = integrity.GetReport(id);
            return report is null ? Results.NotFound() : Results.Ok(report);
        }).Produces<TakeoverIntegrityReport>();
        group.MapPost("/takeover-integrity/{id}/run", async (string id, HaCoordinator ha, TakeoverIntegrityService integrity, CancellationToken ct) =>
        {
            if (!ha.IsActive) return ApiProblem.Conflict("备机只读：请在主机上重新执行完整性核对");
            if (integrity.GetReport(id) is null) return Results.NotFound();
            var report = await integrity.RunAsync(id, ct);
            return report is null ? ApiProblem.Conflict("该接管记录没有完整性核对基线，无法重新核对") : Results.Ok(report);
        }).Produces<TakeoverIntegrityReport>().MarkConfigurationWrite();
        group.MapPost("/takeover-integrity/{id}/review", async (string id, HaIntegrityReviewRequest request, HttpContext http, HaCoordinator ha, TakeoverIntegrityService integrity, CancellationToken ct) =>
        {
            if (!ha.IsActive) return ApiProblem.Conflict("备机只读：请在主机上核实接管完整性差异项");
            var userId = http.User.GetUserId(); var userName = http.User.GetUserName();
            var (outcome, report, message) = await integrity.ReviewAsync(id, request.ItemKey, request.Result, request.Note, userId, userName, ct);
            return outcome switch
            {
                TakeoverIntegrityReviewOutcome.Recorded => Results.Ok(report),
                TakeoverIntegrityReviewOutcome.NotFound => Results.NotFound(),
                TakeoverIntegrityReviewOutcome.ItemNotFound => ApiProblem.FromStatus(404, message),
                _ => EndpointHelpers.BadRequest(message)
            };
        }).Produces<TakeoverIntegrityReport>().MarkConfigurationWrite();
        group.MapPost("/switchover", (HaActionRequest request, HttpContext http, HaCoordinator ha, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            RunAsync(http, factory, runtimeFactory, "主备手动切换", request, ct, (user, name, reason) => ha.SwitchoverAsync(user, name, reason, ct))).MarkConfigurationWrite();
        group.MapPost("/promote", (HaActionRequest request, HttpContext http, HaCoordinator ha, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            RunAsync(http, factory, runtimeFactory, request.Force ? "主备强制接管" : "主备人工接管", request, ct, (user, name, reason) => ha.PromoteManuallyAsync(user, name, reason, request.Force, ct))).MarkConfigurationWrite();
        group.MapPost("/trust-sessions", (HaActionRequest request, HttpContext http, HaCoordinator ha, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
            RunAsync(http, factory, runtimeFactory, "确认监视会话对齐并恢复下发", request, ct, (user, name, reason) => ha.TrustSessionsAsync(user, name, reason, ct))).MarkConfigurationWrite();

        var peer = app.MapGroup("/api/ha/peer").AllowAnonymous().AddEndpointFilter(async (context, next) =>
        {
            var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<HaOptions>>().Value;
            // 生产环境密钥环/设备凭据同步只允许 HTTPS（或同机回环开发实例）；证书由部署方在 Kestrel 终结。
            var environment = context.HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>();
            var remote = context.HttpContext.Connection.RemoteIpAddress;
            var loopback = remote is not null && System.Net.IPAddress.IsLoopback(remote);
            if (!environment.IsDevelopment() && !context.HttpContext.Request.IsHttps && !loopback)
                return ApiProblem.FromStatus(403, "主备对等接口要求 HTTPS");
            var key = context.HttpContext.Request.Headers[HaPeerClient.KeyHeader].ToString();
            if (!options.Enabled || !HaPeerKey.Matches(options, key))
                return ApiProblem.FromStatus(401, "节点密钥无效");
            return await next(context);
        });
        peer.MapGet("/status", (HaCoordinator ha) => Results.Ok(ha.Self()));
        peer.MapGet("/manifest", async (HaCoordinator ha, HaReplication replication, CancellationToken ct) =>
        {
            var (_, sha, bytes) = await replication.ConfigSnapshotAsync(ha.StateDir, ct);
            var self = ha.Self();
            // 清单不再对运行库做整库快照：日常同步只带变更水位。整库快照仅由 /runtime 在强制切换时提供。
            var secrets = replication.SecretsSnapshot(ha.StateDir);
            return Results.Ok(new HaManifest(self.NodeId, self.Role, self.Term, await replication.SchemaAsync(ct), sha, bytes, replication.HistoryCursors(), RuntimeWatermark: replication.RuntimeWatermark(), SecretsSha: secrets?.Sha, SecretsBytes: secrets?.Bytes ?? 0, Spool: replication.AdvertiseSpool(), HistoryLossSha: replication.HistoryLossSha()));
        });
        peer.MapGet("/runtime", async (HaCoordinator ha, HaReplication replication, CancellationToken ct) =>
        {
            var snapshot = await replication.RuntimeSnapshotAsync(ha.StateDir, ct);
            if (snapshot is null) return Results.NotFound();
            var bytes = await File.ReadAllBytesAsync(snapshot.Value.Path, ct);
            return Results.File(bytes, "application/octet-stream", "runtime.db");
        });
        peer.MapGet("/config", async (HaCoordinator ha, HaReplication replication, CancellationToken ct) =>
        {
            var (path, sha, _) = await replication.ConfigSnapshotAsync(ha.StateDir, ct);
            // 先读到内存再返回：避免传输中被下一次快照替换。
            var bytes = await File.ReadAllBytesAsync(path, ct);
            return Results.File(bytes, "application/octet-stream", "config.db");
        });
        peer.MapGet("/history", (string file, string table, long after, int? limit, HaReplication replication) =>
        {
            try { return Results.Ok(replication.ReadHistory(file, table, after, limit ?? 5000)); }
            catch (HaException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        });
        peer.MapGet("/runtime-changes", (long after, int? limit, HaReplication replication) =>
        {
            try { return Results.Ok(replication.ReadRuntimeChanges(after, limit ?? 2000)); }
            catch (HaException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        });
        peer.MapGet("/secrets", (HaCoordinator ha, HaReplication replication) =>
        {
            var snapshot = replication.SecretsSnapshot(ha.StateDir);
            if (snapshot is null) return Results.NotFound();
            var bytes = File.ReadAllBytes(snapshot.Value.Path);
            return Results.File(bytes, "application/zip", "secrets.zip");
        });
        peer.MapGet("/spool", async (HaReplication replication, HistorySpool spool, CancellationToken ct) =>
        {
            var pending = spool.DescribePending();
            if (pending.Segments == 0 && pending.Bytes == 0) return Results.NotFound();
            var staging = Path.Combine(Path.GetTempPath(), "ha-spool-" + Guid.NewGuid().ToString("N"));
            try
            {
                var copied = await spool.CopyDirectoryToAsync(staging, ct);
                if (copied.Count == 0) return Results.NotFound();
                var zip = staging + ".zip";
                System.IO.Compression.ZipFile.CreateFromDirectory(staging, zip, System.IO.Compression.CompressionLevel.Fastest, includeBaseDirectory: false);
                var bytes = await File.ReadAllBytesAsync(zip, ct);
                return Results.File(bytes, "application/zip", "spool.zip");
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                try { File.Delete(staging + ".zip"); } catch { }
            }
        });
        peer.MapGet("/history-loss", (HaReplication replication) =>
        {
            var path = replication.HistoryLossPath();
            if (!File.Exists(path)) return Results.NotFound();
            var bytes = File.ReadAllBytes(path);
            return Results.File(bytes, "application/x-ndjson", HistoryLossLog.FileName);
        });
        peer.MapPost("/handover", async (HaHandoverRequest request, HaCoordinator ha, CancellationToken ct) =>
        {
            try { await ha.AcceptHandoverAsync(request, ct); return Results.Ok(ha.Self()); }
            catch (Exception ex) when (ex is HaException or HttpRequestException) { return ApiProblem.FromStatus(409, ex.Message); }
        }).MarkConfigurationWrite();
        peer.MapPost("/switchover", async (HaForwardRequest request, HaCoordinator ha, CancellationToken ct) =>
        {
            try { await ha.SwitchoverAsync(null, request.Actor + "（经备机）", request.Reason, ct); return Results.Ok(ha.Self()); }
            catch (HaException ex) { return ApiProblem.FromStatus(409, ex.Message); }
        }).MarkConfigurationWrite();
    }

    private static async Task<IResult> RunAsync(HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, string action, HaActionRequest request, CancellationToken ct,
        Func<int?, string, string, Task> run)
    {
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 200) return EndpointHelpers.BadRequest("请填写切换原因（200 字以内）");
        var user = http.User.GetUserId(); var name = http.User.GetUserName();
        try
        {
            await run(user, name, reason);
            return Results.Ok(new { message = "已完成" });
        }
        catch (HaException ex)
        {
            await Audit.FailedAsync(runtimeFactory, http, action, ex.Message, CancellationToken.None, "HaNode");
            return ApiProblem.FromStatus(ex.Status, ex.Message);
        }
    }
}

// 备机只读：拒绝网关接入与写请求，并指明主机地址；登录、主备接口和节点间接口除外。
public sealed class HaStandbyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, HaCoordinator ha)
    {
        if (ha.Enabled && !ha.IsActive)
        {
            var path = http.Request.Path;
            var gateway = path.StartsWithSegments("/api/gateway-agent");
            var write = path.StartsWithSegments("/api") && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
                && !path.StartsWithSegments("/api/auth") && !path.StartsWithSegments("/api/ha");
            if (gateway || write)
            {
                http.Response.Headers["X-Scada-Ha-Role"] = "standby";
                if (ha.PrimaryUrl is { Length: > 0 } primary) http.Response.Headers["X-Scada-Primary"] = primary;
                http.Response.Headers.RetryAfter = "2";
                await ApiProblem.Create(
                    StatusCodes.Status503ServiceUnavailable,
                    ApiErrorCodes.StandbyReadOnly,
                    ha.StandbyMessage + "；备机只读",
                    Scada.Core.Models.ScadaErrorCategory.Communication,
                    details: new Dictionary<string, object?> { ["primaryUrl"] = ha.PrimaryUrl },
                    retryable: true,
                    // 兼容已读取顶层 primaryUrl 的主备切换逻辑。
                    extra: [("primaryUrl", ha.PrimaryUrl)]).ExecuteAsync(http);
                return;
            }
        }
        await next(http);
    }
}
