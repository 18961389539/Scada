using Scada.Server.Auth;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.Aggregation;
using Scada.Engine.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http.Timeouts;
using Scada.Data;
using static Scada.Server.Startup.ScadaResilience;

namespace Scada.Server.Endpoints;

public static class MaintenanceEndpoints
{
    public static void MapMaintenanceEndpoints(this IEndpointRouteBuilder app)
    {
        var maintenance = app.MapGroup("/api/maintenance").RequireAuthorization(AccessPolicies.GlobalSystem);
        // 备份、恢复演练与异地拷贝都是分钟级操作，默认读超时（30 秒）会中途掐断并留下半份文件。
        var group = maintenance.MapGroup("/backups").WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy));

        maintenance.MapPost("/diagnostics", async (DiagnosticService diagnostics, CancellationToken cancellationToken) =>
        {
            var bundle = await diagnostics.CreateAsync(cancellationToken);
            return Results.File(bundle.Path, "application/zip", bundle.FileName);
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();

        maintenance.MapPost("/aggregates/rebuild", async (AggregateRebuildRequest request, AggregationService aggregation, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                var (five, hour) = await aggregation.RebuildAsync(request.From, request.To, cancellationToken);
                await LogAsync(factory, runtimeFactory, http, "重建历史聚合", $"{request.From}-{request.To}", $"5分钟 {five} 窗，小时 {hour} 窗");
                return Results.Ok(new { fiveMinuteWindows = five, hourWindows = hour });
            }
            catch (AggregationStandbyException ex)
            {
                return Results.Conflict(new { message = ex.Message, code = AggregationStandbyException.Code });
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();

        group.MapGet("", (BackupService backups) => Results.Ok(backups.List()));

        group.MapPost("", async (BackupService backups, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            var summary = await backups.CreateAsync(cancellationToken);
            await LogAsync(factory, runtimeFactory, http, "创建完整备份", summary.FileName, $"{summary.Bytes} 字节");
            return Results.Ok(summary);
        }).MarkConfigurationWrite();

        // 完整流水线：备份 → 恢复演练 → 异地拷贝 → 保留策略（与定时任务相同）。
        group.MapPost("/run", async (BackupScheduler scheduler, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            var run = await scheduler.RunAsync("手动", cancellationToken);
            await LogAsync(factory, runtimeFactory, http, "备份并演练", run.FileName ?? "-", run.Ok ? "成功" : "失败：" + (run.Error ?? ""));
            return Results.Ok(run);
        }).MarkConfigurationWrite();
        group.MapGet("/runs", (BackupScheduler scheduler) => Results.Ok(scheduler.Runs()));
        group.MapGet("/targets", (BackupScheduler scheduler) => Results.Ok(scheduler.Targets().Select(x => new { name = x.Name, kind = x.Kind, keepLatest = x.KeepLatest })));
        group.MapGet("/security", (IHostEnvironment environment, IOptions<ScadaSettings> settings) =>
        {
            var development = environment.IsDevelopment();
            var configured = !string.IsNullOrWhiteSpace(settings.Value.BackupPassword);
            var warning = BackupSecurity.UnencryptedWarning(development, settings.Value);
            return Results.Ok(new
            {
                development,
                passwordConfigured = configured,
                plaintextRisk = warning is not null,
                warning = warning?.Message
            });
        });
        group.MapPost("/{fileName}/drill", async (string fileName, BackupService backups, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try { backups.Resolve(fileName); }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
            catch (FileNotFoundException ex) { return Results.NotFound(new { message = ex.Message }); }
            var drill = await backups.DrillAsync(fileName, cancellationToken);
            await LogAsync(factory, runtimeFactory, http, "备份恢复演练", fileName, drill.Ok ? "通过" : "失败：" + string.Join("；", drill.Problems));
            return Results.Ok(drill);
        }).MarkConfigurationWrite();

        group.MapPost("/{fileName}/verify", async (string fileName, BackupService backups, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await backups.VerifyAsync(fileName, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
        }).MarkReadOnlyQuery();

        group.MapGet("/{fileName}", (string fileName, BackupService backups) =>
        {
            try
            {
                var path = backups.Resolve(fileName);
                // 加密包不是 ZIP：别让浏览器/代理按 zip 类型去嗅探或预解压。
                var contentType = path.EndsWith(BackupService.EncryptedSuffix, StringComparison.OrdinalIgnoreCase)
                    ? "application/octet-stream"
                    : "application/zip";
                return Results.File(path, contentType, fileName);
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
        });
    }

    private static async Task LogAsync(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, string action, string target, string result)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var runtime = await runtimeFactory.CreateDbContextAsync();
        runtime.OperationLogs.Add(new() { UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = Scada.Core.Models.ScadaTime.NowMs(), Action = action,
            Result = result.Length > 500 ? result[..500] : result, TargetType = "Backup", TargetId = target });
        await db.SaveChangesAsync();
        await runtime.SaveChangesAsync();
    }
}

public sealed record AggregateRebuildRequest(long From, long To);
