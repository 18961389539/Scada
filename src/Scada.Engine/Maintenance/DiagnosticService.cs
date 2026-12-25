using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.Alarms;
using Scada.Engine.History;
using Scada.Engine.Realtime;

namespace Scada.Engine.Maintenance;

public sealed record DiagnosticBundle(string FileName, string Path, long Bytes, IReadOnlyList<string> Entries);

// 诊断包：现场出问题时一次性取走版本、配置规模、健康指标、数据库自检结果与最近日志。
// 只放计数与状态，不放设备凭据、令牌或任何密文/明文口令。
public sealed class DiagnosticService(
    IOptions<ScadaSettings> options,
    ICollectorControl collector,
    IRealtimeBus bus,
    HistorySpool spool,
    SystemWatch watch,
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ILogger<DiagnosticService> logger,
    AlarmEngine? alarmEngine = null,
    AlarmFloodGuard? floodGuard = null,
    HistoryWriterService? historyWriter = null,
    AuditOutboxHealthState? auditOutbox = null,
    ClockSkewMonitor? clockSkew = null,
    IDiagnosticMetricsProvider? metrics = null,
    IEnumerable<IDiagnosticBundleContributor>? contributors = null,
    HistoryLossLog? lossLog = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const long MaxLogBytes = 9L * 1024 * 1024;
    private const int MaxLogFiles = 3;
    private const int KeepBundles = 20;
    private const int MaxConfigChanges = 50;
    private const int MaxNotificationFailed = 50;
    private const int MaxCalcJobErrors = 50;

    private static readonly Regex SensitiveKeyValue = new(
        @"(?i)(?<key>(?<![A-Za-z0-9_])(?:scada[:_-]?secret[:_-]?(?:jwt[:_-]?key|ha[:_-]?shared[:_-]?key)|jwt[:_-]?key|(?:ha[:_-]?)?shared[:_-]?key|passwordhash|opcpasswordprotected|password|passwd|pwd|secret|token|api[_-]?key|apikey|credential|authorization|access[_-]?token|refresh[_-]?token|private[_-]?key|client[_-]?secret|connectionstring|密码|口令|令牌|密钥)""?\s*[:=：]\s*)(?<val>""(?:[^""\\]|\\.)*""|[^\s,;}\]\r\n""]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AuthorizationHeader = new(@"(?i)\b(authorization\s*[:=]\s*)(?:(?:bearer|basic|token)\s+)?[^\s,;}\]""]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BearerToken = new(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UriUserInfo = new(@"(?i)([a-z][a-z0-9+.-]*://[^/\s:@""]+:)([^/\s@""]+)(@)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string Root => Path.GetFullPath(options.Value.DiagnosticsRoot);

    // 诊断包内所有文本（日志、JSON、错误摘要）统一脱敏：只保留敏感字段名，值替换为 ***。
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var result = AuthorizationHeader.Replace(text, "$1***");
        result = BearerToken.Replace(result, "Bearer ***");
        result = SensitiveKeyValue.Replace(result, match =>
        {
            var value = match.Groups["val"].Value;
            var masked = value.StartsWith('"') ? "\"***\"" : "***";
            return match.Groups["key"].Value + masked;
        });
        return UriUserInfo.Replace(result, "$1***$3");
    }

    private static async Task WriteJsonAsync(string staging, string fileName, object content, CancellationToken cancellationToken)
    {
        var json = Redact(JsonSerializer.Serialize(content, Json));
        await File.WriteAllTextAsync(Path.Combine(staging, fileName), json, cancellationToken);
    }

    private sealed record DiagnosticExtras(
        object RecentConfigChanges, string? RecentConfigChangesError,
        object GatewayBacklog, string? GatewayBacklogError,
        object HistoryRejections, object AuditDelay, object TimeSkew);

    public async Task<DiagnosticBundle> CreateAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Root);
        var staging = Path.Combine(Root, ".staging-" + Guid.NewGuid().ToString("N"));
        var entries = new List<string>();
        try
        {
            Directory.CreateDirectory(staging);
            var extras = await CollectExtrasAsync(cancellationToken);

            await WriteManifestAsync(staging, extras, cancellationToken); entries.Add("manifest.json");
            await WriteHealthAsync(staging, extras, cancellationToken); entries.Add("health.json");
            await WriteDatabaseCheckAsync(staging, cancellationToken); entries.Add("db-check.json");
            await WriteNotificationsAsync(staging, cancellationToken); entries.Add("notifications.json");
            await WriteAlarmsAsync(staging, cancellationToken); entries.Add("alarms.json");
            if (lossLog is not null)
            {
                await WriteJsonAsync(staging, "history-gaps.json", new
                {
                    generatedAt = DateTimeOffset.UtcNow,
                    summary = lossLog.Summary(),
                    gaps = lossLog.DetailedSnapshot()
                }, cancellationToken);
                entries.Add("history-gaps.json");
            }
            if (metrics is not null)
            {
                var prometheus = await metrics.RenderPrometheusAsync(cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(staging, "metrics.prom"), prometheus, cancellationToken);
                entries.Add("metrics.prom");
            }
            foreach (var contributor in (contributors ?? []).GroupBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                var name = contributor.FileName;
                if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || Path.GetFileName(name) != name || name is "." or "..")
                    continue;
                var content = await contributor.RenderAsync(cancellationToken);
                if (content.Length > 8 * 1024 * 1024) content = content[..(8 * 1024 * 1024)];
                await File.WriteAllTextAsync(Path.Combine(staging, name), Redact(content), cancellationToken);
                entries.Add(name);
            }
            var logs = CopyLogs(staging); entries.AddRange(logs);

            var fileName = $"diag_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip";
            var target = Path.Combine(Root, fileName);
            ZipFile.CreateFromDirectory(staging, target, CompressionLevel.Optimal, includeBaseDirectory: false);
            Prune();
            logger.LogWarning("已生成诊断包 {File}（{Entries} 个文件）", fileName, entries.Count);
            return new DiagnosticBundle(fileName, target, new FileInfo(target).Length, entries);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) { logger.LogWarning(ex, "清理诊断暂存目录失败"); }
        }
    }

    private async Task WriteManifestAsync(string staging, DiagnosticExtras extras, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var counts = await CountsAsync(cancellationToken);
        var assembly = typeof(DiagnosticService).Assembly;
        var appVersion = assembly.GetName().Version?.ToString(3) ?? "unknown";
        var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? appVersion;
        var informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? appVersion;
        var manifest = new
        {
            createdAt = DateTimeOffset.UtcNow,
            version = appVersion,
            versionInfo = new
            {
                appVersion,
                fileVersion,
                informationalVersion,
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                processArchitecture = RuntimeInformation.ProcessArchitecture.ToString()
            },
            appVersion,
            machine = Environment.MachineName,
            os = RuntimeInformation.OSDescription,
            runtime = RuntimeInformation.FrameworkDescription,
            processorCount = Environment.ProcessorCount,
            uptimeSeconds = Environment.TickCount64 / 1000,
            counts,
            recentConfigChanges = extras.RecentConfigChanges,
            recentConfigChangesError = extras.RecentConfigChangesError,
            gatewayBacklog = extras.GatewayBacklog,
            gatewayBacklogError = extras.GatewayBacklogError,
            historyRejections = extras.HistoryRejections,
            historyRejected = extras.HistoryRejections,
            auditDelay = extras.AuditDelay,
            timeSkew = extras.TimeSkew,
            clockSkew = extras.TimeSkew,
            settings = new
            {
                settings.ConfigDbPath,
                settings.HistoryRoot,
                settings.BackupRoot,
                settings.DiagnosticsRoot,
                settings.HistoryRetentionMonths,
                settings.ArchiveBatchSize,
                settings.ArchiveFlushIntervalMs,
                settings.HistoryMemoryMaxRecords,
                settings.HistoryMemoryMaxBytes,
                settings.ArchiveRetryBaseMs,
                settings.ArchiveRetryMaxMs,
                settings.ArchiveDrainBudgetMs,
                settings.FullBackupIntervalHours,
                settings.BackupRetentionDays,
                settings.DiskFreeWarnGb,
                settings.HistorySpoolWarnBytes,
                settings.HistorySpoolMaxBytes,
                settings.HistorySpoolSegmentBytes,
                settings.HistorySpoolDropOldestOnFull,
                settings.HistorySpoolMinFreeMb,
                settings.BusBacklogWarn
            }
        };
        await WriteJsonAsync(staging, "manifest.json", manifest, cancellationToken);
    }

    private async Task WriteHealthAsync(string staging, DiagnosticExtras extras, CancellationToken cancellationToken)
    {
        var statuses = collector.GetStatuses();
        var snapshot = watch.Current;
        var capacityWarnings = RealtimeBusCapacityMonitor.SnapshotWarnings(bus);
        var warnings = snapshot.Warnings.Concat(capacityWarnings).ToArray();
        var alarmMetrics = bus.LaneMetrics(RealtimeLane.Alarm);
        var health = new
        {
            status = warnings.Length > 0 || (statuses.Count > 0 && statuses.All(x => !x.Online)) ? "degraded" : "ok",
            warnings,
            devices = statuses,
            onlineDevices = statuses.Count(x => x.Online),
            totalDevices = statuses.Count,
            busBacklog = bus.Backlog,
            busDropped = bus.DroppedTotal,
            busLanes = new[] { RealtimeLane.Alarm, RealtimeLane.Ui, RealtimeLane.History }.Select(lane =>
            {
                var metrics = bus.LaneMetrics(lane);
                return new
                {
                    lane = lane.ToString(),
                    depth = metrics.Depth,
                    capacity = metrics.Capacity,
                    usageRatio = metrics.UsageRatio,
                    capacityLevel = metrics.CapacityLevel.ToString(),
                    producedPerSecond = metrics.ProducedPerSecond,
                    consumedPerSecond = metrics.ConsumedPerSecond,
                    oldestPendingTs = metrics.OldestPendingTs,
                    oldestPendingAgeMs = metrics.OldestPendingAgeMs,
                    estimatedFullSeconds = metrics.EstimatedFullSeconds,
                    rejected = metrics.Rejected,
                    edgeJournalCapacity = metrics.EdgeJournalCapacity,
                    edgeJournalDepth = metrics.EdgeJournalDepth
                };
            }).ToArray(),
            busEdgeJournal = new
            {
                capacity = alarmMetrics.EdgeJournalCapacity,
                depth = alarmMetrics.EdgeJournalDepth,
                usageRatio = alarmMetrics.EdgeJournalCapacity > 0 ? (double)alarmMetrics.EdgeJournalDepth / alarmMetrics.EdgeJournalCapacity : 0,
                total = bus.EdgeCount,
                evictedThrough = bus.EdgeEvictedThrough
            },
            historySpool = new { pendingBytes = spool.PendingBytes, spilledBatches = spool.SpilledBatches, rejectedBatches = spool.DroppedBatches, segmentCount = spool.SegmentCount, corruptLines = spool.CorruptLines, isolateFailures = spool.IsolateFailures, quarantineRecords = spool.QuarantineRecordCount, quarantinePending = spool.QuarantinePendingCount, quarantineDirectory = spool.Quarantine.Root },
            historyWriter = historyWriter?.Diagnostics(),
            historyRejections = extras.HistoryRejections,
            historyRejected = extras.HistoryRejections,
            gatewayBacklog = extras.GatewayBacklog,
            gatewayBacklogError = extras.GatewayBacklogError,
            auditDelay = extras.AuditDelay,
            timeSkew = extras.TimeSkew,
            clockSkew = extras.TimeSkew,
            recentConfigChanges = extras.RecentConfigChanges,
            disk = new { freeGb = snapshot.FreeGb }
        };
        await WriteJsonAsync(staging, "health.json", health, cancellationToken);
    }

    // 汇总运行态诊断补充信息：最近配置变化、网关积压、历史拒收、审计延迟与时间偏差，各自独立容错。
    private async Task<DiagnosticExtras> CollectExtrasAsync(CancellationToken cancellationToken)
    {
        object changes = Array.Empty<object>();
        string? changesError = null;
        object backlog = new { pendingBatches = 0, pendingBytes = 0L, deadLetters = 0, oldestPendingTs = (long?)null, oldestPendingAgeMs = (long?)null, streamsBehind = 0, maxSequenceLag = 0L, queuedCommands = 0 };
        string? backlogError = null;
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var rows = await runtime.OperationLogs.AsNoTracking()
                .Where(x => x.TargetType != null && x.TargetType != "")
                .OrderByDescending(x => x.Id).Take(MaxConfigChanges)
                .Select(x => new { x.Id, x.Ts, x.UserName, x.Action, x.TargetType, x.TargetId, x.Result, x.Source })
                .ToListAsync(cancellationToken);
            changes = rows;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            changesError = Redact(ex.Message);
        }
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var now = ScadaTime.NowMs();
            var pending = runtime.GatewayInbox.AsNoTracking().Where(x => x.DeadLetteredTs == null);
            var pendingBatches = await pending.CountAsync(cancellationToken);
            var pendingBytes = await pending.SumAsync(x => (long?)x.PayloadBytes, cancellationToken) ?? 0;
            var oldestPendingTs = pendingBatches == 0 ? null : await pending.MinAsync(x => (long?)x.ReceivedTs, cancellationToken);
            var deadLetters = await runtime.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs != null, cancellationToken);
            var streamsBehind = await runtime.GatewayStreams.AsNoTracking().CountAsync(x => x.ReceivedThrough > x.ProcessedThrough, cancellationToken);
            var maxSequenceLag = await runtime.GatewayStreams.AsNoTracking()
                .Where(x => x.ReceivedThrough > x.ProcessedThrough)
                .MaxAsync(x => (long?)(x.ReceivedThrough - x.ProcessedThrough), cancellationToken) ?? 0;
            var queuedCommands = await runtime.GatewayCommands.AsNoTracking().CountAsync(x => x.State == "Queued", cancellationToken);
            backlog = new
            {
                pendingBatches,
                pendingBytes,
                deadLetters,
                oldestPendingTs,
                oldestPendingAgeMs = oldestPendingTs is long ts ? Math.Max(0, now - ts) : (long?)null,
                streamsBehind,
                maxSequenceLag,
                queuedCommands
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            backlogError = Redact(ex.Message);
        }
        var writer = historyWriter?.Diagnostics();
        var historyRejections = new
        {
            busHistoryRejected = bus.HistoryRejected,
            busHistoryGapRejected = bus.HistoryGapRejected,
            historyLaneRejected = bus.LaneMetrics(RealtimeLane.History).Rejected,
            spoolDroppedBatches = spool.DroppedBatches,
            spoolCorruptLines = spool.CorruptLines,
            spoolQuarantineRecords = spool.QuarantineRecordCount,
            spoolQuarantinePending = spool.QuarantinePendingCount,
            writerLost = writer?.Lost ?? 0,
            writerSpoolDroppedBatches = writer?.SpoolDroppedBatches ?? 0,
            writerDbWriteFailures = writer?.DbWriteFailures ?? 0,
            writerSpoolWriteFailures = writer?.SpoolWriteFailures ?? 0,
            writerRetryAttempts = writer?.RetryAttempts ?? 0,
            writerBalanced = writer?.Balanced
        };
        var auditDelay = await AuditDelayAsync(cancellationToken);
        var nowSkew = ScadaTime.NowMs();
        var skewWarning = watch.Current.Warnings.FirstOrDefault(x => x.Code == "clock_skew");
        var timeSkew = new
        {
            enabled = options.Value.ClockCheckEnabled,
            server = clockSkew?.LastServer ?? options.Value.ClockCheckServer,
            lastCheckedTs = clockSkew?.LastCheckedTs,
            skewMs = clockSkew?.LastSkewMs,
            warnThresholdMs = Math.Max(1000, options.Value.ClockSkewWarnMs),
            warning = skewWarning?.Message,
            observedTs = nowSkew
        };
        return new DiagnosticExtras(changes, changesError, backlog, backlogError, historyRejections, auditDelay, timeSkew);
    }

    private async Task<object> AuditDelayAsync(CancellationToken cancellationToken)
    {
        var now = ScadaTime.NowMs();
        if (auditOutbox is not null)
        {
            var snap = auditOutbox.Snapshot();
            return new
            {
                source = "outbox",
                pendingCount = snap.PendingCount,
                oldestPendingTs = snap.OldestPendingTs,
                oldestPendingAgeMs = snap.OldestPendingTs > 0 ? Math.Max(0, now - snap.OldestPendingTs) : 0,
                lastSuccessTs = snap.LastSuccessTs,
                lastSuccessAgeMs = snap.LastSuccessTs > 0 ? Math.Max(0, now - snap.LastSuccessTs) : (long?)null,
                lastFailureTs = snap.LastFailureTs,
                consecutiveFailures = snap.ConsecutiveFailures,
                lastError = snap.LastError
            };
        }
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var stats = await db.AuditOutbox.AsNoTracking().GroupBy(_ => 1)
                .Select(g => new { Count = g.Count(), Oldest = g.Min(x => x.CreatedTs) }).FirstOrDefaultAsync(cancellationToken);
            var pendingCount = stats?.Count ?? 0;
            var oldest = pendingCount == 0 ? 0 : stats!.Oldest;
            return new
            {
                source = "config",
                pendingCount,
                oldestPendingTs = oldest,
                oldestPendingAgeMs = oldest > 0 ? Math.Max(0, now - oldest) : 0,
                lastSuccessTs = 0L,
                lastSuccessAgeMs = (long?)null,
                lastFailureTs = 0L,
                consecutiveFailures = 0,
                lastError = (string?)null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new
            {
                source = "unavailable",
                pendingCount = 0,
                oldestPendingTs = 0L,
                oldestPendingAgeMs = 0L,
                lastSuccessTs = 0L,
                lastSuccessAgeMs = (long?)null,
                lastFailureTs = 0L,
                consecutiveFailures = 0,
                lastError = Redact(ex.Message)
            };
        }
    }

    // 报警引擎诊断：报警订阅自身拒收、边沿回放/丢失、监控缺口与最近未闭合记录；不含任何凭据。
    private async Task WriteAlarmsAsync(string staging, CancellationToken cancellationToken)
    {
        object content;
        try
        {
            var engine = alarmEngine?.Diagnostics();
            var flood = floodGuard?.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var gaps = await runtime.AlarmMonitoringGaps.AsNoTracking().OrderByDescending(x => x.Id).Take(50)
                .Select(x => new { x.Id, x.StartTs, x.EndTs, x.FromEdge, x.ToEdge, x.LostEdges, x.SubscriptionDropped, x.Reason, x.AreaIds, x.Detail, x.EndNote })
                .ToListAsync(cancellationToken);
            content = new { engine, flood, monitoringGaps = gaps };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            content = new { engine = alarmEngine?.Diagnostics(), error = Redact(ex.Message) };
        }
        await WriteJsonAsync(staging, "alarms.json", content, cancellationToken);
    }

    // 报警通知发件箱：各状态计数与最近的最终失败条目（只含编号、动作、次数和错误摘要，不含通道凭据）。
    // 通知统计与计算任务错误是两个独立子项，分别报告异常；配置库不可读时仍保留通知统计与计算错误记录。
    private async Task WriteNotificationsAsync(string staging, CancellationToken cancellationToken)
    {
        object counts = Array.Empty<object>();
        object recentFailed = Array.Empty<object>();
        string? notificationError = null;
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            counts = await runtime.NotificationOutbox.AsNoTracking().GroupBy(x => x.Status)
                .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(cancellationToken);
            recentFailed = await runtime.NotificationOutbox.AsNoTracking().Where(x => x.Status == NotificationOutboxStatus.Failed)
                .OrderByDescending(x => x.Id).Take(MaxNotificationFailed)
                .Select(x => new { x.Id, x.AlarmEventId, x.RouteId, x.ChannelId, x.Action, x.Attempts, x.CreatedTs, x.LastError }).ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            notificationError = Redact(ex.Message);
        }

        var calcJobErrors = new List<object>();
        string? calcJobError = null;
        try
        {
            // 先限量取出运行库错误状态，再单独查配置库任务信息，按 JobId 在内存合并，避免跨库 JOIN。
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var states = await runtime.CalcJobStates.AsNoTracking()
                .Where(x => x.LastError != null && x.LastError != "")
                .OrderByDescending(x => x.UpdatedTs).Take(MaxCalcJobErrors)
                .Select(x => new { x.JobId, x.LastError, x.UpdatedTs }).ToListAsync(cancellationToken);
            var jobs = new Dictionary<int, (string Name, string Kind, string RunAsUserName)>();
            if (states.Count > 0)
            {
                try
                {
                    await using var db = await factory.CreateDbContextAsync(cancellationToken);
                    var ids = states.Select(x => x.JobId).Distinct().ToArray();
                    var rows = await db.CalcJobs.AsNoTracking().Where(j => ids.Contains(j.Id))
                        .Select(j => new { j.Id, j.Name, j.Kind, j.RunAsUserName }).ToListAsync(cancellationToken);
                    foreach (var row in rows) jobs[row.Id] = (row.Name, row.Kind.ToString(), row.RunAsUserName);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    calcJobError = Redact(ex.Message);
                }
            }
            foreach (var state in states)
            {
                jobs.TryGetValue(state.JobId, out var job);
                calcJobErrors.Add(new
                {
                    Id = state.JobId,
                    Name = job.Name ?? "",
                    Kind = job.Kind ?? "",
                    RunAsUserName = job.RunAsUserName ?? "",
                    LastError = state.LastError,
                    UpdatedTs = state.UpdatedTs
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            calcJobError = calcJobError is null ? Redact(ex.Message) : calcJobError + "; " + Redact(ex.Message);
        }
        var content = new
        {
            counts,
            recentFailed,
            notificationError,
            notifications = new { counts, recentFailed, error = notificationError },
            calcJobErrors,
            calcJobError,
            calcJobs = new { errors = calcJobErrors, error = calcJobError },
            errors = new { notifications = notificationError, calcJobs = calcJobError }
        };
        await WriteJsonAsync(staging, "notifications.json", content, cancellationToken);
    }

    private async Task WriteDatabaseCheckAsync(string staging, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(options.Value.ConfigDbPath);
        var quickCheck = "skipped";
        string? error = null;
        if (File.Exists(path))
        {
            try
            {
                await using var db = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
                await db.OpenAsync(cancellationToken);
                await using var command = db.CreateCommand();
                command.CommandText = "PRAGMA quick_check";
                quickCheck = (string?)await command.ExecuteScalarAsync(cancellationToken) ?? "unknown";
            }
            catch (Exception ex)
            {
                error = Redact(ex.Message);
            }
        }

        var result = new { path = Path.GetFileName(path), exists = File.Exists(path), quickCheck, error };
        await WriteJsonAsync(staging, "db-check.json", result, cancellationToken);
    }

    private async Task<object> CountsAsync(CancellationToken cancellationToken)
    {
        var devices = 0; var tags = 0; var alarmRules = 0; var users = 0; var screens = 0; var objectTemplates = 0; var gateways = 0;
        string? configError = null;
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            devices = await db.Devices.CountAsync(cancellationToken);
            tags = await db.Tags.CountAsync(cancellationToken);
            alarmRules = await db.AlarmRules.CountAsync(cancellationToken);
            users = await db.Users.CountAsync(cancellationToken);
            screens = await db.ProcessScreens.CountAsync(cancellationToken);
            objectTemplates = await db.ObjectTemplates.CountAsync(cancellationToken);
            gateways = await db.Gateways.CountAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            configError = Redact(ex.Message);
        }
        var alarmEvents = 0;
        string? runtimeError = null;
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            alarmEvents = await runtime.AlarmEvents.CountAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            runtimeError = Redact(ex.Message);
        }
        return new
        {
            devices, tags, alarmRules, alarmEvents, users, screens, objectTemplates, gateways,
            configAvailable = configError is null,
            runtimeAvailable = runtimeError is null,
            configError, runtimeError
        };
    }

    private List<string> CopyLogs(string staging)
    {
        var copied = new List<string>();
        var logRoot = string.IsNullOrWhiteSpace(options.Value.LogRoot) ? Path.Combine(AppContext.BaseDirectory, "logs") : Path.GetFullPath(options.Value.LogRoot);
        if (!Directory.Exists(logRoot)) return copied;

        var target = Path.Combine(staging, "logs");
        Directory.CreateDirectory(target);
        long budget = MaxLogBytes;
        foreach (var file in new DirectoryInfo(logRoot).GetFiles("*.txt").OrderByDescending(x => x.LastWriteTimeUtc).Take(MaxLogFiles))
        {
            if (file.Length > budget) break;
            // 生产/测试运行中的 Serilog 文件可能仍被写句柄占用；诊断导出必须允许共享读写，不能因此整体失败。
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            File.WriteAllText(Path.Combine(target, file.Name), Redact(text));
            budget -= file.Length;
            copied.Add($"logs/{file.Name}");
        }

        return copied;
    }

    private void Prune()
    {
        foreach (var file in new DirectoryInfo(Root).GetFiles("diag_*.zip").OrderByDescending(x => x.LastWriteTimeUtc).Skip(KeepBundles))
        {
            try { file.Delete(); } catch (Exception ex) { logger.LogWarning(ex, "删除旧诊断包 {File} 失败", file.Name); }
        }
    }
}
