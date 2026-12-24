using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Maintenance;
using Scada.Engine.History;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 数据库容量预测与维护中心：聚合容量占用/日周增长/剩余天数预测、最近备份与完整性检查、
/// 保留策略预演与清理、维护前磁盘/负载检查、异常处理报告与单飞维护操作。
/// 所有操作都使用只读连接或短事务，不停止采集与历史写入服务。
/// </summary>
public sealed class MaintenanceCenterService(
    IOptions<ScadaSettings> options,
    ILogger<MaintenanceCenterService> logger,
    CapacityMonitorService capacityMonitor,
    IHistoryBackend history,
    MaintenancePrecheckService precheck,
    DatabaseIntegrityChecker integrity,
    MaintenanceService maintenance,
    BackupScheduler backupScheduler,
    BackupService backups,
    MaintenanceStateStore stateStore,
    DatabaseExceptionLog exceptionLog,
    Func<DateTimeOffset>? clock = null,
    IHistoryArchive? archive = null,
    IHistoryRetentionPolicy? policy = null,
    HistoryTierService? tiers = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ScadaSettings _settings = options.Value;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _previewSync = new();
    private HistoryRetentionPreview? _lastPreview;

    public bool IsBusy => _gate.CurrentCount == 0;

    public MaintenanceCenterOverview GetOverview()
    {
        var now = _clock();
        var sample = capacityMonitor.Measure(now);
        var forecast = capacityMonitor.ForecastWith(sample);
        var load = precheck.GetLoad(IsBusy);
        var report = precheck.Check(IsBusy, sample, forecast);
        var state = stateStore.Load();
        var lastCleanup = state.LastRetentionCleanup;
        var retention = new MaintenanceRetentionInfo(
            Math.Max(1, _settings.HistoryRetentionMonths),
            Math.Max(1, _settings.Agg5MinRetentionDays),
            Math.Max(0, _settings.AggHourRetentionDays),
            lastCleanup,
            lastCleanup?.FinishedAt);
        return new MaintenanceCenterOverview(
            now,
            sample,
            forecast,
            load,
            report,
            BuildBackupInfo(now),
            state.LastIntegrityCheck,
            retention,
            state.RecentOperations ?? [],
            exceptionLog.List(10, includeAcknowledged: false),
            BuildAlerts(forecast));
    }

    public IReadOnlyList<CapacitySample> GetHistory(double days) => capacityMonitor.History(days);

    public async Task<HistoryRetentionPreview?> PreviewRetentionAsync(CancellationToken cancellationToken = default)
    {
        var preview = await history.PreviewRetentionAsync(cancellationToken);
        if (preview is not null)
        {
            lock (_previewSync) _lastPreview = preview;
        }
        return preview;
    }

    public Task<HistoryTierReport> GetHistoryTierReportAsync(CancellationToken cancellationToken = default)
    {
        if (tiers is null) throw new InvalidOperationException("历史分层视图服务未注册");
        return tiers.GetReportAsync(_clock(), cancellationToken);
    }

    public HistoryRetentionPolicySnapshot? GetRetentionPolicy() => policy?.Describe(_clock());

    public IReadOnlyList<HistoryCleanupBackupInfo> ListCleanupBackups() => archive?.ListCleanupBackups() ?? [];

    // 删除前必须预览：预演令牌必须存在、未过期、与调用方令牌一致，且与当前重算的预演计划完全一致。
    private async Task RequireConfirmedPreviewAsync(string? previewId, CancellationToken cancellationToken)
    {
        HistoryRetentionPreview? last;
        lock (_previewSync) last = _lastPreview;
        if (last?.PreviewId is null)
            throw new MaintenancePreviewRequiredException("删除历史数据前必须先在维护中心预演影响范围（GET /api/maintenance/retention/preview）");
        if (last.ExpiresAt is { } expires && _clock() > expires)
        {
            lock (_previewSync) _lastPreview = null;
            throw new MaintenancePreviewRequiredException("保留清理预演已过期，请重新预演后再执行清理");
        }
        if (!string.IsNullOrWhiteSpace(previewId) && !string.Equals(previewId, last.PreviewId, StringComparison.Ordinal))
            throw new MaintenancePreviewStaleException("预演令牌与最近一次预演不匹配，请重新预演");
        var current = await history.PreviewRetentionAsync(cancellationToken);
        if (current is null || !SamePreviewPlan(last, current))
            throw new MaintenancePreviewStaleException("历史数据或保留策略在预演后发生变化，请重新预演后再清理");
    }

    private static bool SamePreviewPlan(HistoryRetentionPreview a, HistoryRetentionPreview b) =>
        string.Equals(a.RawCutoffMonth, b.RawCutoffMonth, StringComparison.Ordinal)
        && a.RawFilesToDelete == b.RawFilesToDelete
        && a.RawSamplesToDelete == b.RawSamplesToDelete
        && a.Agg5MinRowsToDelete == b.Agg5MinRowsToDelete
        && a.AggHourRowsToDelete == b.AggHourRowsToDelete
        && a.RawDeferredFiles.SequenceEqual(b.RawDeferredFiles, StringComparer.Ordinal);

    public IReadOnlyList<MaintenanceExceptionRecord> ListExceptions(int limit = 50) => exceptionLog.List(limit);

    public MaintenanceExceptionRecord? AcknowledgeException(string id, string by)
        => exceptionLog.Acknowledge(id, string.IsNullOrWhiteSpace(by) ? "system" : by.Trim(), _clock());

    public Task<MaintenanceOperationOutcome> CheckIntegrityAsync(CancellationToken cancellationToken = default)
        => WithGateAsync(async () =>
        {
            var started = _clock();
            var report = precheck.Check(false);
            try
            {
                var integrityReport = await integrity.CheckAsync(cancellationToken);
                stateStore.Update(state => state with { LastIntegrityCheck = integrityReport });
                var failed = integrityReport.Databases.Where(x => !x.Ok).ToArray();
                var ok = integrityReport.Ok;
                string? exceptionId = null;
                IReadOnlyList<string> recovery = [];
                if (!ok)
                {
                    var first = failed[0];
                    var (backupName, backupAt) = LatestBackup();
                    recovery = MaintenanceRecovery.Guide("完整性检查", first.Name, _settings, backupName, backupAt);
                    var exception = exceptionLog.Record(
                        "完整性检查",
                        first.Name,
                        "IntegrityCheckFailed",
                        string.Join("；", failed.Select(x => $"{x.Name}: {string.Join(", ", x.Problems)}")),
                        $"数据库 {first.Path}，共检查 {integrityReport.Databases.Count} 个数据库",
                        recovery);
                    exceptionId = exception.Id;
                }
                var summary = ok
                    ? $"完整性检查通过（{integrityReport.Databases.Count} 个数据库，{integrityReport.DurationMs} ms）"
                    : $"完整性检查发现 {failed.Length} 个异常数据库（{string.Join("、", failed.Select(x => x.Name))}）";
                var record = NewRecord("integrity-check", started, _clock(), ok, summary, ok ? null : summary,
                    exceptionId, recovery, report);
                RecordOperation(record);
                return new MaintenanceOperationOutcome(record.Id, record.Kind, ok, false, summary, record.Error,
                    exceptionId, recovery, report, Issues(report), integrityReport, started, record.FinishedAt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return Failure("integrity-check", started, "完整性检查", "check", ex, report);
            }
        }, cancellationToken);

    public Task<MaintenanceOperationOutcome> RunRetentionCleanupAsync(CancellationToken cancellationToken = default, string? previewId = null)
        => WithGateAsync(async () =>
        {
            var started = _clock();
            var report = precheck.Check(false);
            // 预览确认失败直接抛出（接口层转 409），不算作“清理执行失败”，更不会删任何数据。
            await RequireConfirmedPreviewAsync(previewId, cancellationToken);
            try
            {
                var result = await history.CleanupRetentionWithReportAsync(cancellationToken);
                lock (_previewSync) _lastPreview = null;
                if (result is null)
                {
                    const string message = "当前历史后端不支持带统计的保留策略清理";
                    var unsupportedRecovery = MaintenanceRecovery.Guide("历史保留清理", "unsupported", _settings, null, null);
                    var exception = exceptionLog.Record("历史保留清理", "unsupported", "NotSupported", message, null, unsupportedRecovery);
                    var failedRecord = NewRecord("retention-cleanup", started, _clock(), false, "保留清理失败", message,
                        exception.Id, unsupportedRecovery, report);
                    RecordOperation(failedRecord);
                    return new MaintenanceOperationOutcome(failedRecord.Id, failedRecord.Kind, false, false, failedRecord.Summary,
                        message, exception.Id, unsupportedRecovery, report, Issues(report), null, started, failedRecord.FinishedAt);
                }

                stateStore.Update(state => state with { LastRetentionCleanup = result });
                var failedFiles = result.FailedFiles.Count > 0 || !result.ScanComplete;
                var ok = !failedFiles;
                var archivedCount = result.Archived?.Count(x => x.Ok) ?? 0;
                var summary = $"删除原始历史 {result.RawFilesDeleted} 个文件（{result.RawSamplesDeleted} 条样本，{result.RawBytesDeleted} 字节），" +
                              $"5 分钟聚合 {result.Agg5MinRowsDeleted} 行、小时聚合 {result.AggHourRowsDeleted} 行" +
                              (result.RawFilesDeferred.Count > 0 ? $"；{result.RawFilesDeferred.Count} 个待聚合文件已保留" : "") +
                              (archivedCount > 0 ? $"；归档并校验 {archivedCount} 个原始月库" : "") +
                              (result.CleanupBackup is { } backup ? $"；清理前快照 {backup.FileName}（{backup.Bytes} 字节）" : "") +
                              (result.CapacityAfter is { } after ? $"；清理后历史总占用 {after.TotalBytes} 字节，净释放 {result.FreedBytes} 字节" : "");
                string? exceptionId = null;
                IReadOnlyList<string> recovery = [];
                if (!ok)
                {
                    var (backupName, backupAt) = LatestBackup();
                    recovery = MaintenanceRecovery.Guide("历史保留清理", "cleanup", _settings, backupName, backupAt);
                    var exception = exceptionLog.Record("历史保留清理", "cleanup", "RetentionCleanupPartialFailure",
                        result.FailedFiles.Count > 0 ? "部分历史分片清理失败：" + string.Join("、", result.FailedFiles) : "清理扫描不完整",
                        $"扫描不完整={!result.ScanComplete}；失败文件 {result.FailedFiles.Count} 个", recovery);
                    exceptionId = exception.Id;
                }
                var record = NewRecord("retention-cleanup", started, _clock(), ok, summary, ok ? null : summary,
                    exceptionId, recovery, report);
                RecordOperation(record);
                return new MaintenanceOperationOutcome(record.Id, record.Kind, ok, false, summary, record.Error,
                    exceptionId, recovery, report, Issues(report), result, started, record.FinishedAt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return Failure("retention-cleanup", started, "历史保留清理", "cleanup", ex, report);
            }
        }, cancellationToken);

    public Task<MaintenanceOperationOutcome> RunFullMaintenanceAsync(CancellationToken cancellationToken = default)
        => WithGateAsync(async () =>
        {
            var started = _clock();
            var report = precheck.Check(false);
            var issues = Issues(report);
            if (!report.CanRunHeavy)
            {
                var blocking = report.Items.Where(x => x.Blocking).Select(x => x.Message).ToArray();
                var reason = "维护前检查未通过：" + string.Join("；", blocking);
                var (backupName, backupAt) = LatestBackup();
                var recovery = MaintenanceRecovery.Guide("立即维护", "precheck", _settings, backupName, backupAt,
                    "先处理阻塞项（磁盘空间/运行负载）后再点击“立即维护”重试。");
                var exception = exceptionLog.Record("立即维护", "precheck", "PrecheckBlocked", reason,
                    string.Join("；", blocking), recovery);
                var record = NewRecord("full-maintenance", started, _clock(), false, "已阻止维护操作", reason,
                    exception.Id, recovery, report);
                RecordOperation(record, fullMaintenance: true);
                return new MaintenanceOperationOutcome(record.Id, record.Kind, false, true, record.Summary, reason,
                    exception.Id, recovery, report, issues, null, started, record.FinishedAt);
            }
            try
            {
                var run = await maintenance.RunOnceAsync(cancellationToken);
                var failedSteps = run.Steps.Where(x => !x.Ok).ToArray();
                var ok = run.Ok;
                IReadOnlyList<string> recovery = run.Exceptions.SelectMany(x => x.RecoveryPath).Distinct().ToArray();
                if (!ok && recovery.Count == 0)
                {
                    var (backupName, backupAt) = LatestBackup();
                    recovery = MaintenanceRecovery.Guide("立即维护", failedSteps.FirstOrDefault()?.Step ?? "run", _settings, backupName, backupAt);
                }
                var exceptionId = run.Exceptions.LastOrDefault()?.Id;
                var summary = ok
                    ? $"维护完成：{run.Steps.Count} 个步骤全部成功"
                    : $"维护部分失败：{string.Join("、", failedSteps.Select(x => x.Step))}";
                var record = NewRecord("full-maintenance", started, _clock(), ok, summary, ok ? null : summary,
                    exceptionId, recovery, report, JsonSerializer.Serialize(run.Steps, Json));
                RecordOperation(record, fullMaintenance: true);
                return new MaintenanceOperationOutcome(record.Id, record.Kind, ok, false, summary, record.Error,
                    exceptionId, recovery, report, issues, run, started, record.FinishedAt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return Failure("full-maintenance", started, "立即维护", "run", ex, report, fullMaintenance: true);
            }
        }, cancellationToken);

    private async Task<T> WithGateAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken))
            throw new MaintenanceBusyException("已有维护操作正在执行，请稍后重试");
        try { return await action(); }
        finally { _gate.Release(); }
    }

    private MaintenanceOperationOutcome Failure(string kind, DateTimeOffset started, string operation, string stage,
        Exception exception, MaintenancePrecheckReport report, bool fullMaintenance = false)
    {
        logger.LogError(exception, "维护中心操作失败：{Operation}/{Stage}", operation, stage);
        var (backupName, backupAt) = LatestBackup();
        var recovery = MaintenanceRecovery.Guide(operation, stage, _settings, backupName, backupAt);
        var record = exceptionLog.Record(operation, stage, exception, $"历史目录 {_settings.HistoryRoot}", recovery);
        var summary = $"{operation}失败：{exception.Message}";
        var operationRecord = NewRecord(kind, started, _clock(), false, summary, exception.Message, record.Id, recovery, report);
        RecordOperation(operationRecord, fullMaintenance);
        return new MaintenanceOperationOutcome(operationRecord.Id, operationRecord.Kind, false, false, summary,
            exception.Message, record.Id, recovery, report, Issues(report), null, started, operationRecord.FinishedAt);
    }

    private MaintenanceOperationRecord NewRecord(string kind, DateTimeOffset started, DateTimeOffset finished, bool ok,
        string summary, string? error, string? exceptionId, IReadOnlyList<string> recovery, MaintenancePrecheckReport report, string? details = null)
        => new(Guid.NewGuid().ToString("N"), kind, started, finished, ok, summary, error, exceptionId,
            recovery, Issues(report), details);

    private void RecordOperation(MaintenanceOperationRecord record, bool fullMaintenance = false)
    {
        stateStore.Update(state =>
        {
            var recent = new List<MaintenanceOperationRecord> { record };
            recent.AddRange(state.RecentOperations ?? []);
            return state with
            {
                RecentOperations = recent.Take(20).ToArray(),
                LastFullMaintenance = fullMaintenance ? record : state.LastFullMaintenance
            };
        });
    }

    private static IReadOnlyList<string> Issues(MaintenancePrecheckReport report)
        => report.Items.Where(x => !x.Ok).Select(x => x.Message).ToArray();

    private MaintenanceBackupInfo BuildBackupInfo(DateTimeOffset now)
    {
        try
        {
            var run = backupScheduler.Runs().OrderByDescending(x => x.FinishedAt).FirstOrDefault();
            if (run is not null)
            {
                return new MaintenanceBackupInfo(
                    run.FinishedAt,
                    run.FileName,
                    run.Ok,
                    Math.Max(0, (now - run.FinishedAt).TotalSeconds),
                    "run",
                    run.Drill?.Ok);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        try
        {
            var package = backups.List().OrderByDescending(x => x.CreatedAt).FirstOrDefault();
            if (package is not null)
            {
                return new MaintenanceBackupInfo(
                    package.CreatedAt,
                    package.FileName,
                    true,
                    Math.Max(0, (now - package.CreatedAt).TotalSeconds),
                    "package",
                    null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new MaintenanceBackupInfo(null, null, null, null, null, null);
    }

    private (string? FileName, DateTimeOffset? At) LatestBackup()
    {
        var info = BuildBackupInfo(_clock());
        return (info.FileName, info.At);
    }

    private IReadOnlyList<MaintenanceCapacityAlert> BuildAlerts(CapacityForecast forecast)
    {
        if (forecast.DaysRemaining is not { } days) return [];
        if (forecast.Severity == CapacitySeverity.Critical)
        {
            return [new("capacity_critical", CapacitySeverity.Critical,
                $"严重告警：预计剩余可用空间仅约 {days:F1} 天（严重告警阈值 {_settings.HistoryCapacityCriticalDays:F0} 天），请立即清理历史数据或扩容磁盘",
                days)];
        }
        if (forecast.Severity == CapacitySeverity.Warning)
        {
            return [new("capacity_warning", CapacitySeverity.Warning,
                $"预警：预计剩余可用空间约 {days:F1} 天（预警阈值 {_settings.HistoryCapacityWarnDays:F0} 天）",
                days)];
        }
        return [];
    }
}

/// <summary>删除历史数据前没有有效的保留清理预演：接口层应返回 409，要求先预演。</summary>
public sealed class MaintenancePreviewRequiredException(string message) : InvalidOperationException(message);

/// <summary>预演令牌不匹配，或预演后数据/策略发生变化：接口层应返回 409，要求重新预演。</summary>
public sealed class MaintenancePreviewStaleException(string message) : InvalidOperationException(message);