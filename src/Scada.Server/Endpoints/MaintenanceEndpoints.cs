using Scada.Server.Auth;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Engine.Aggregation;
using Scada.Engine.History;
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

        // 数据库容量预测与维护中心：只读总览/历史/异常列表；写操作带前置检查并记录审计。
        maintenance.MapGet("/center", (MaintenanceCenterService center) => Results.Ok(center.GetOverview()));
        maintenance.MapGet("/capacity/history", (double? days, MaintenanceCenterService center) =>
            Results.Ok(center.GetHistory(days ?? 14)));
        maintenance.MapGet("/retention/preview", async (MaintenanceCenterService center, CancellationToken cancellationToken) =>
        {
            var preview = await center.PreviewRetentionAsync(cancellationToken);
            return preview is null
                ? EndpointHelpers.BadRequest("当前历史后端不支持保留策略预演")
                : Results.Ok(preview);
        });
        maintenance.MapGet("/exceptions", (int? limit, MaintenanceCenterService center) =>
            Results.Ok(center.ListExceptions(limit ?? 50)));
        maintenance.MapPost("/retention/cleanup", async (MaintenanceCenterService center, RetentionCleanupRequest? request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                // 删除前必须已预演：请求体可带 previewId；不带时也要求最近一次预演仍在有效期内且计划未变。
                var outcome = await center.RunRetentionCleanupAsync(cancellationToken, request?.PreviewId);
                await LogAsync(factory, runtimeFactory, http, "历史保留清理", outcome.OperationId, outcome.Summary, "Maintenance");
                return Results.Ok(outcome);
            }
            catch (MaintenancePreviewRequiredException ex)
            {
                return ApiProblem.Conflict(ex.Message, code: "retention_preview_required");
            }
            catch (MaintenancePreviewStaleException ex)
            {
                return ApiProblem.Conflict(ex.Message, code: "retention_preview_stale");
            }
            catch (MaintenanceBusyException ex)
            {
                return ApiProblem.Conflict(ex.Message, code: "maintenance_busy");
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();

        // 历史数据分层与容量治理：分层视图 / 保留策略 / 归档库列表 / 立即归档 / 校验 / 恢复 / 清理过期归档 / 清理前快照。
        maintenance.MapGet("/history/layers", async (MaintenanceCenterService center, CancellationToken cancellationToken) =>
            Results.Ok(await center.GetHistoryTierReportAsync(cancellationToken)));
        maintenance.MapGet("/history/retention-policy", (MaintenanceCenterService center) =>
        {
            var policy = center.GetRetentionPolicy();
            return policy is null ? EndpointHelpers.BadRequest("保留策略服务不可用") : Results.Ok(policy);
        });
        maintenance.MapGet("/history/archives", async (IHistoryArchive archive, CancellationToken cancellationToken) =>
            Results.Ok(await archive.ListAsync(cancellationToken)));
        maintenance.MapGet("/history/cleanup-backups", (MaintenanceCenterService center) => Results.Ok(center.ListCleanupBackups()));
        maintenance.MapPost("/history/archives", async (HistoryArchiveRequest? request, IHistoryArchive archive, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                if (request?.Year is int year && request.Month is int month)
                {
                    var result = await archive.ArchiveRawMonthAsync(year, month, cancellationToken);
                    await LogAsync(factory, runtimeFactory, http, "归档原始月库", result.ArchiveId,
                        result.Ok ? $"归档 {result.PackageCount} 个包，样本 {result.SampleCount}，压缩率 {result.CompressionRatio:0.###}" : "失败：" + string.Join("；", result.Problems), "Maintenance");
                    return result.Ok ? Results.Ok(new HistoryArchiveRunResponse([result], [])) : Results.Ok(new HistoryArchiveRunResponse([result], result.Problems));
                }
                var results = await archive.ArchiveEligibleAsync(DateTimeOffset.UtcNow, cancellationToken);
                await LogAsync(factory, runtimeFactory, http, "归档到期原始月库", "eligible",
                    $"处理 {results.Count} 个，成功 {results.Count(x => x.Ok)}，失败 {results.Count(x => !x.Ok)}", "Maintenance");
                return Results.Ok(new HistoryArchiveRunResponse(results, results.Where(x => !x.Ok).SelectMany(x => x.Problems).ToArray()));
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();
        maintenance.MapPost("/history/archives/prune", async (IHistoryArchive archive, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            var pruned = await archive.PruneAsync(DateTimeOffset.UtcNow, cancellationToken);
            await LogAsync(factory, runtimeFactory, http, "清理过期归档包", string.Join("、", pruned.RemovedArchives),
                $"删除 {pruned.Removed} 个归档包，释放 {pruned.FreedBytes} 字节", "Maintenance");
            return Results.Ok(pruned);
        }).MarkConfigurationWrite();
        maintenance.MapPost("/history/archives/{archiveId}/verify", async (string archiveId, IHistoryArchive archive, CancellationToken cancellationToken) =>
        {
            var verification = await archive.VerifyAsync(archiveId, cancellationToken);
            return verification.Problems.Contains("归档包不存在") && !verification.Ok
                ? ApiProblem.NotFound("归档包不存在")
                : Results.Ok(verification);
        }).MarkReadOnlyQuery();
        maintenance.MapPost("/history/archives/{archiveId}/restore", async (string archiveId, HistoryArchiveRestoreRequest? request, IHistoryArchive archive, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            var restored = await archive.RestoreAsync(archiveId, request?.TargetDirectory, request?.Overwrite ?? false, cancellationToken);
            if (File.Exists(Path.Combine(archive.ArchiveRoot, "packages", archiveId + SqliteHistoryArchive.PackageSuffix)) || restored.Ok)
            {
                await LogAsync(factory, runtimeFactory, http, "恢复归档包", archiveId,
                    restored.Ok ? $"恢复 {restored.RestoredSamples} 条样本到 {restored.TargetDirectory}" : "失败：" + string.Join("；", restored.Problems), "Maintenance");
            }
            return restored.Ok ? Results.Ok(restored) : ApiProblem.Conflict(string.Join("；", restored.Problems), code: "archive_restore_failed");
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();

        // P1-5 历史后端能力与定位：UI 与交付人员据此看到 SQLite 默认 / PostgreSQL 实验能力矩阵，不靠文档猜测。
        maintenance.MapGet("/history/backend", async (IHistoryBackend history, IHistoryArchive archive, CancellationToken cancellationToken) =>
            Results.Ok(await HistoryBackendStatusFactory.DescribeAsync(history, archive, cancellationToken)))
            .Produces<HistoryBackendStatusView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery()
            .WithSummary("Describe the active history backend, capability matrix, partitions, archives and backup freshness");

        // PostgreSQL 历史逻辑备份：立即备份 / 状态 / 校验 / 恢复到全新临时库的恢复演练。
        maintenance.MapGet("/history/backups", async (IHistoryBackend history, CancellationToken cancellationToken) =>
        {
            if (history is not PostgresHistoryBackend pg) return EndpointHelpers.BadRequest("当前历史后端不是 PostgreSQL；SQLite 请使用 /api/maintenance/backups 整库备份");
            return Results.Ok(await pg.Backups.GetStatusAsync(ct: cancellationToken));
        }).Produces<PostgresBackupStatusView>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery()
            .WithSummary("Get PostgreSQL history backup freshness, files and expiry warnings");

        maintenance.MapPost("/history/backups", async (IHistoryBackend history, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            if (history is not PostgresHistoryBackend pg) return EndpointHelpers.BadRequest("当前历史后端不是 PostgreSQL；SQLite 请使用 /api/maintenance/backups 整库备份");
            var result = await pg.Backups.CreateBackupAsync(ct: cancellationToken);
            await LogAsync(factory, runtimeFactory, http, "PostgreSQL 历史库备份", result.FileName,
                $"{result.TotalRows} 行，{result.Bytes} 字节，SHA-256 {result.Sha256}", "Maintenance");
            return Results.Ok(result);
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy))
            .Produces<PostgresBackupResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkConfigurationWrite()
            .WithSummary("Create a verified logical backup of the PostgreSQL history backend");

        maintenance.MapPost("/history/backups/{fileName}/verify", async (string fileName, IHistoryBackend history, CancellationToken cancellationToken) =>
        {
            if (history is not PostgresHistoryBackend pg) return EndpointHelpers.BadRequest("当前历史后端不是 PostgreSQL");
            try
            {
                return Results.Ok(await pg.Backups.VerifyBackupAsync(fileName, updateState: true, cancellationToken));
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy))
            .Produces<PostgresBackupVerification>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkReadOnlyQuery()
            .WithSummary("Verify a PostgreSQL history backup file (file SHA-256, table payload hashes and row counts)");

        maintenance.MapPost("/history/backups/{fileName}/restore-drill", async (string fileName, IHistoryBackend history, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            if (history is not PostgresHistoryBackend pg) return EndpointHelpers.BadRequest("当前历史后端不是 PostgreSQL");
            try
            {
                var result = await pg.Backups.RunRestoreDrillAsync(fileName, cancellationToken);
                await LogAsync(factory, runtimeFactory, http, "PostgreSQL 历史库恢复演练", fileName,
                    result.Ok ? $"恢复到临时库 {result.TemporaryDatabase} 并复核行数/校验和通过（{result.DurationMs} ms）" : "失败：" + string.Join("；", result.Problems), "Maintenance");
                return Results.Ok(result);
            }
            catch (ArgumentException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy))
            .Produces<PostgresRestoreDrillResult>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden)
            .MarkConfigurationWrite()
            .WithSummary("Run a PostgreSQL history backup restore drill into a temporary fresh database and verify counts/checksums");

        maintenance.MapPost("/integrity-check", async (MaintenanceCenterService center, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                var outcome = await center.CheckIntegrityAsync(cancellationToken);
                await LogAsync(factory, runtimeFactory, http, "数据库完整性检查", outcome.OperationId, outcome.Summary, "Maintenance");
                return Results.Ok(outcome);
            }
            catch (MaintenanceBusyException ex)
            {
                return ApiProblem.Conflict(ex.Message, code: "maintenance_busy");
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();
        maintenance.MapPost("/center/run", async (MaintenanceCenterService center, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                var outcome = await center.RunFullMaintenanceAsync(cancellationToken);
                await LogAsync(factory, runtimeFactory, http, "数据库维护", outcome.OperationId, outcome.Summary, "Maintenance");
                return Results.Ok(outcome);
            }
            catch (MaintenanceBusyException ex)
            {
                return ApiProblem.Conflict(ex.Message, code: "maintenance_busy");
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy)).MarkConfigurationWrite();
        maintenance.MapPost("/exceptions/{id}/ack", async (string id, AcknowledgeMaintenanceExceptionRequest? request, MaintenanceCenterService center, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory) =>
        {
            var acknowledged = center.AcknowledgeException(id, request?.Note ?? http.User.GetUserName());
            if (acknowledged is null) return ApiProblem.NotFound("维护异常记录不存在");
            await LogAsync(factory, runtimeFactory, http, "确认维护异常", id, acknowledged.Operation + "/" + acknowledged.Stage, "Maintenance");
            return Results.Ok(acknowledged);
        }).MarkConfigurationWrite();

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
                return ApiProblem.Conflict(ex.Message, code: AggregationStandbyException.Code);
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
            catch (FileNotFoundException ex) { return ApiProblem.NotFound(ex.Message); }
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
                return ApiProblem.NotFound(ex.Message);
            }
        }).MarkReadOnlyQuery();

        // P1-16 恢复预演：读取 manifest → 版本/数据库兼容 → 完整性 → 文件映射/迁移/健康检查计划。
        // 只读预演，不在运行中覆盖现网库；真正切换由离线 BackupTool restore --replace 或停机窗口执行。
        group.MapPost("/{fileName}/restore-plan", async (string fileName, BackupService backups, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await backups.PlanRestoreAsync(fileName, targetRoot: null, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return ApiProblem.NotFound(ex.Message);
            }
        }).WithMetadata(new RequestTimeoutAttribute(WriteTimeoutPolicy))
            .Produces<BackupRestorePreview>(StatusCodes.Status200OK)
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound)
            .MarkReadOnlyQuery()
            .WithSummary("Preview a full backup restore plan (version/database compatibility, integrity, mappings, migrations and health checks)");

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
                return ApiProblem.NotFound(ex.Message);
            }
        });
    }

    private static async Task LogAsync(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, string action, string target, string result, string targetType = "Backup")
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var runtime = await runtimeFactory.CreateDbContextAsync();
        runtime.OperationLogs.Add(new() { UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = Scada.Core.Models.ScadaTime.NowMs(), Action = action,
            Result = result.Length > 500 ? result[..500] : result, TargetType = targetType, TargetId = target });
        await db.SaveChangesAsync();
        await runtime.SaveChangesAsync();
    }
}

public sealed record AggregateRebuildRequest(long From, long To);

public sealed record AcknowledgeMaintenanceExceptionRequest(string? Note);

public sealed record RetentionCleanupRequest(string? PreviewId);

public sealed record HistoryArchiveRequest(int? Year, int? Month);

public sealed record HistoryArchiveRestoreRequest(string? TargetDirectory, bool? Overwrite);

public sealed record HistoryArchiveRunResponse(IReadOnlyList<HistoryArchiveResult> Results, IReadOnlyList<string> Problems);
