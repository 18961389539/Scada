using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Engine.Health;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 定期备份演练调度：周完整性校验（VerifyAsync + 离线副本复核 + 加密口令检查）与月度隔离环境恢复（DrillAsync 完整还原+健康检查+抽查），
/// 不受全量备份周期影响；每次运行写 backup-drill-runs.json 与独立报告 JSON，失败时自动生成问题单 backup-issue-tickets.json。
/// RPO 取"演练时刻 - 所用备份创建时间"（当前备份可恢复点年龄），RTO 取恢复演练实测耗时（秒）。
/// </summary>
public sealed class BackupDrillScheduler(
    BackupService backups,
    IOptions<ScadaSettings> options,
    ILogger<BackupDrillScheduler> logger,
    INodeRole? role = null,
    Func<DateTimeOffset>? clock = null) : IHealthContributor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ScadaSettings _settings = options.Value;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly BackupIssueTicketStore _tickets = new(Path.Combine(backups.Root, "backup-issue-tickets.json"));

    private string RunsPath => Path.Combine(backups.Root, "backup-drill-runs.json");
    private string ReportsDirectory => Path.Combine(backups.Root, "backup-drill-reports");

    public IReadOnlyList<BackupDrillRun> Runs()
    {
        try
        {
            return File.Exists(RunsPath)
                ? JsonSerializer.Deserialize<List<BackupDrillRun>>(File.ReadAllText(RunsPath), Json) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "读取备份演练记录失败");
            return [];
        }
    }

    public IReadOnlyList<BackupIssueTicket> Tickets() => _tickets.List();

    public BackupIssueTicket? AcknowledgeTicket(string id, string by) => _tickets.Acknowledge(id, by, _clock());

    public async Task<BackupDrillRun> RunVerifyAsync(string trigger, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await VerifyCoreAsync(trigger, ct); }
        finally { _gate.Release(); }
    }

    public async Task<BackupDrillRun> RunIsolatedRestoreAsync(string trigger, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await IsolatedRestoreCoreAsync(trigger, ct); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<BackupDrillRun>> RunScheduledAsync(CancellationToken ct)
    {
        if (role is { IsActive: false }) return [];
        await _gate.WaitAsync(ct);
        try
        {
            // 首次部署还没有任何完整备份时，由 BackupScheduler 负责创建首个备份；定期演练不把“尚无备份”误报为恢复失败问题单。
            if (backups.List().Count == 0) return [];
            var now = _clock();
            var results = new List<BackupDrillRun>();
            var runs = Runs();
            var lastVerify = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.Verify);
            if (_settings.BackupVerifyIntervalDays > 0 &&
                (lastVerify is null || now - lastVerify.FinishedAt >= TimeSpan.FromDays(_settings.BackupVerifyIntervalDays)))
                results.Add(await VerifyCoreAsync("定时", ct));

            runs = Runs();
            var lastRestore = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.IsolatedRestore);
            if (_settings.BackupIsolatedRestoreIntervalDays > 0 &&
                (lastRestore is null || now - lastRestore.FinishedAt >= TimeSpan.FromDays(_settings.BackupIsolatedRestoreIntervalDays)))
                results.Add(await IsolatedRestoreCoreAsync("定时", ct));
            return results;
        }
        finally { _gate.Release(); }
    }

    private async Task<BackupDrillRun> VerifyCoreAsync(string trigger, CancellationToken ct)
    {
        var started = _clock();
        var watch = Stopwatch.StartNew();
        var problems = new List<string>();
        string? error = null;
        BackupSummary? latest = null;
        BackupVerification? verification = null;
        BackupKeyCheck? keyCheck = null;
        BackupOfflineVerification? offline = null;
        try
        {
            latest = backups.List().FirstOrDefault();
            if (latest is null)
            {
                problems.Add("没有可校验的本地备份包");
            }
            else
            {
                try
                {
                    verification = await backups.VerifyAsync(latest.FileName, ct);
                    if (!verification.Valid) problems.AddRange(verification.Problems);
                    keyCheck = await ResolveKeyCheckAsync(latest.FileName, verification is { Valid: true }, ct);
                    if (!keyCheck.Ok) problems.Add("加密备份口令检查失败：" + keyCheck.Detail);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    error = ex.Message;
                    problems.Add("校验异常：" + ex.Message);
                }
                if (BackupOfflineArchive.Root(_settings) is not null)
                {
                    try
                    {
                        offline = await BackupOfflineArchive.VerifyLatestAsync(_settings, ct);
                        if (!offline.Ok) problems.AddRange(offline.Problems);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        problems.Add("离线归档校验异常：" + ex.Message);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            problems.Add("定期备份完整性校验异常：" + ex.Message);
        }
        var ok = latest is not null && verification is { Valid: true } && (keyCheck is null || keyCheck.Ok) && (offline is null || offline.Ok) && problems.Count == 0;
        return Finish(BackupDrillKinds.Verify, trigger, started, watch, latest, ok, error, problems, null, verification, offline, keyCheck, null, null, null, ct);
    }

    private async Task<BackupDrillRun> IsolatedRestoreCoreAsync(string trigger, CancellationToken ct)
    {
        var started = _clock();
        var watch = Stopwatch.StartNew();
        var problems = new List<string>();
        string? error = null;
        BackupSummary? latest = null;
        BackupDrill? drill = null;
        BackupKeyCheck? keyCheck = null;
        try
        {
            latest = backups.List().FirstOrDefault();
            if (latest is null)
            {
                problems.Add("没有可用于隔离恢复演练的备份包");
            }
            else
            {
                try
                {
                    drill = await backups.DrillAsync(latest.FileName, ct);
                    if (!drill.Ok) problems.AddRange(drill.Problems);
                    keyCheck = await ResolveKeyCheckAsync(latest.FileName, drill is { Ok: true }, ct);
                    if (!keyCheck.Ok) problems.Add("加密备份口令检查失败：" + keyCheck.Detail);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    error = ex.Message;
                    problems.Add("隔离环境恢复异常：" + ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            problems.Add("隔离环境恢复调度异常：" + ex.Message);
        }
        var ok = latest is not null && drill is { Ok: true } && (keyCheck is null || keyCheck.Ok) && problems.Count == 0;
        double? rto = drill is null ? null : Math.Round(drill.DurationMs / 1000d, 3);
        double? rpo = drill is not null && latest is not null
            ? Math.Round(Math.Max(0, (drill.Ts - latest.CreatedAt).TotalSeconds), 3)
            : null;
        return Finish(BackupDrillKinds.IsolatedRestore, trigger, started, watch, latest, ok, error, problems, drill, null, null, keyCheck, drill?.DataThroughTs, rpo, rto, ct);
    }

    private BackupDrillRun Finish(string kind, string trigger, DateTimeOffset started, Stopwatch watch, BackupSummary? latest,
        bool ok, string? error, IReadOnlyList<string> problems, BackupDrill? drill, BackupVerification? verification,
        BackupOfflineVerification? offline, BackupKeyCheck? keyCheck, long? dataThroughTs, double? rpo, double? rto, CancellationToken ct)
    {
        var finished = _clock();
        var id = "drill-" + started.ToUniversalTime().ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var reportPath = Path.Combine(ReportsDirectory, id + ".json");
        var distinctProblems = problems.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        string? ticketId = null;
        if (!ok && _settings.BackupIssueTicketEnabled)
        {
            var recovery = new List<string>
            {
                $"查看演练报告 {reportPath} 与 backup-drill-runs.json 中的 Verification/Drill/OfflineVerification 字段定位失败步骤。",
                "按 docs/backup-recovery.md 的“加密密钥恢复流程”核对口令：从凭据保管人处取回 BackupPassword/BackupPasswordPrevious，使用 Scada.BackupTool keycheck 确认，必要时用 reencrypt 轮换并重新 verify/drill。",
                "核对离线归档副本（BackupOfflineRoot）与站点恢复清单 recovery-checklist.json；修复后再次执行校验/隔离恢复并确认问题单关闭。"
            };
            var ticket = _tickets.Create(kind, latest?.FileName, kind == BackupDrillKinds.Verify ? "定期备份完整性校验失败" : "定期隔离环境恢复演练失败",
                distinctProblems, recovery, reportPath, rpo, rto, _clock());
            ticketId = ticket.Id;
        }
        var run = new BackupDrillRun(id, kind, trigger, started, finished, Math.Max(0, (long)watch.Elapsed.TotalMilliseconds),
            latest?.FileName, latest?.Bytes, latest?.CreatedAt, ok, error, distinctProblems, dataThroughTs, rpo, rto,
            drill, verification, offline, keyCheck, ticketId, reportPath);
        try
        {
            Directory.CreateDirectory(ReportsDirectory);
            var temp = reportPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(run, Json));
            File.Move(temp, reportPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "写入备份演练报告失败：{Path}", reportPath);
        }
        Save(run);
        if (ok) logger.LogInformation("备份演练 {Kind} 通过：{File}（{Ms} ms，RPO={Rpo}s，RTO={Rto}s）", kind, run.FileName, run.DurationMs, run.RpoSeconds, run.RtoSeconds);
        else logger.LogError("备份演练 {Kind} 失败：{File}（问题单 {Ticket}）：{Problems}", kind, run.FileName, run.TicketId, string.Join("；", run.Problems));
        return run;
    }

    private async Task<BackupKeyCheck> ResolveKeyCheckAsync(string fileName, bool knownSuccess, CancellationToken ct)
    {
        // 正常轮换窗口外：当前口令已通过 Verify/Drill 验证，无需为记录“哪个口令可用”再整包解密一次（大包避免双倍 I/O）。
        if (knownSuccess && !string.IsNullOrWhiteSpace(_settings.BackupPassword) && string.IsNullOrWhiteSpace(_settings.BackupPasswordPrevious))
            return new BackupKeyCheck(true, true, false, true, false, true, "当前口令可打开加密包（由 VerifyAsync/DrillAsync 验证）");
        return await BackupKeyRecovery.CheckAsync(backups.Resolve(fileName), _settings.BackupPassword, _settings.BackupPasswordPrevious, ct);
    }

    private void Save(BackupDrillRun run)
    {
        try
        {
            Directory.CreateDirectory(backups.Root);
            var runs = Runs().Prepend(run).Take(200).ToList();
            var temp = RunsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(runs, Json));
            File.Move(temp, RunsPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "写入备份演练记录失败");
        }
    }

    public BackupRpoRtoSummary RpoRtoSummary()
    {
        var samples = Runs().Where(x => x.RtoSeconds is not null).ToList();
        double? Avg(Func<BackupDrillRun, double?> selector) => samples.Count == 0 ? null : Math.Round(samples.Average(x => selector(x) ?? 0), 3);
        var last = samples.FirstOrDefault();
        var rpoTarget = _settings.BackupRpoTargetMinutes * 60d;
        var rtoTarget = _settings.BackupRtoTargetMinutes * 60d;
        bool? within = last is null ? null
            : (_settings.BackupRpoTargetMinutes <= 0 || (last.RpoSeconds ?? 0) <= rpoTarget) &&
              (_settings.BackupRtoTargetMinutes <= 0 || (last.RtoSeconds ?? 0) <= rtoTarget);
        var rpos = samples.Where(x => x.RpoSeconds is not null).Select(x => x.RpoSeconds!.Value).ToList();
        var rtos = samples.Where(x => x.RtoSeconds is not null).Select(x => x.RtoSeconds!.Value).ToList();
        return new BackupRpoRtoSummary(
            samples.Count,
            last?.RpoSeconds, rpos.Count == 0 ? null : Math.Round(rpos.Min(), 3), rpos.Count == 0 ? null : Math.Round(rpos.Max(), 3), Avg(x => x.RpoSeconds),
            last?.RtoSeconds, rtos.Count == 0 ? null : Math.Round(rtos.Min(), 3), rtos.Count == 0 ? null : Math.Round(rtos.Max(), 3), Avg(x => x.RtoSeconds),
            _settings.BackupRpoTargetMinutes, _settings.BackupRtoTargetMinutes, within);
    }

    public BackupDrillStatusView Status()
    {
        var now = _clock();
        var runs = Runs();
        var lastVerify = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.Verify);
        var lastRestore = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.IsolatedRestore);
        DateTimeOffset? NextDue(BackupDrillRun? last, int days)
        {
            if (days <= 0) return null;
            if (last is not null) return last.FinishedAt.AddDays(days);
            var latestBackup = backups.List().FirstOrDefault();
            return latestBackup is null ? null : now;
        }
        return new BackupDrillStatusView(
            now,
            lastVerify?.FinishedAt,
            lastVerify?.Ok,
            NextDue(lastVerify, _settings.BackupVerifyIntervalDays),
            lastRestore?.FinishedAt,
            lastRestore?.Ok,
            NextDue(lastRestore, _settings.BackupIsolatedRestoreIntervalDays),
            RpoRtoSummary(),
            runs.Take(30).ToArray(),
            Tickets().Where(x => x.Status == BackupIssueTicketStatuses.Open).ToArray(),
            BackupOfflineArchive.Latest(_settings),
            Warnings().Select(x => $"{x.Code}: {x.Message}").ToArray());
    }

    public IEnumerable<SystemWarning> Warnings()
    {
        var now = _clock();
        var runs = Runs();
        var list = new List<SystemWarning>();
        var lastVerify = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.Verify);
        var lastRestore = runs.FirstOrDefault(x => x.Kind == BackupDrillKinds.IsolatedRestore);
        var latestBackup = backups.List().FirstOrDefault();
        if (_settings.BackupVerifyIntervalDays > 0)
        {
            var reference = lastVerify?.FinishedAt ?? latestBackup?.CreatedAt;
            if (reference is not null && now - reference > TimeSpan.FromDays(_settings.BackupVerifyIntervalDays))
                list.Add(new("backup_verify_overdue", $"已超过 {_settings.BackupVerifyIntervalDays} 天未完成备份完整性校验（最近校验 {(lastVerify is null ? "从未" : lastVerify.FinishedAt.ToString("yyyy-MM-dd HH:mm"))}）。"));
            if (lastVerify is { Ok: false })
                list.Add(new("backup_verify_failed", $"最近一次备份完整性校验失败：{string.Join("；", lastVerify.Problems.Take(3))}"));
        }
        if (_settings.BackupIsolatedRestoreIntervalDays > 0)
        {
            var reference = lastRestore?.FinishedAt ?? latestBackup?.CreatedAt;
            if (reference is not null && now - reference > TimeSpan.FromDays(_settings.BackupIsolatedRestoreIntervalDays))
                list.Add(new("backup_restore_drill_overdue", $"已超过 {_settings.BackupIsolatedRestoreIntervalDays} 天未完成隔离环境恢复演练（最近 {(lastRestore is null ? "从未" : lastRestore.FinishedAt.ToString("yyyy-MM-dd HH:mm"))}）。"));
            if (lastRestore is { Ok: false })
                list.Add(new("backup_restore_drill_failed", $"最近一次隔离环境恢复演练失败：{string.Join("；", lastRestore.Problems.Take(3))}"));
        }
        if (BackupOfflineArchive.Root(_settings) is not null && latestBackup is not null && BackupOfflineArchive.Latest(_settings) is null)
            list.Add(new("backup_offline_missing", "已配置备份离线归档目录但尚无离线副本：请确认备份流水线完成并检查 BackupOfflineRoot 权限。"));
        if (lastVerify?.OfflineVerification is { Ok: false } offline && offline.Problems.Count > 0)
            list.Add(new("backup_offline_verify_failed", $"最近一次离线副本校验失败：{string.Join("；", offline.Problems.Take(3))}"));
        var open = _tickets.List().Count(x => x.Status == BackupIssueTicketStatuses.Open);
        if (open > 0)
            list.Add(new("backup_issue_tickets_open", $"存在 {open} 个未关闭的备份恢复问题单：请按 backup-issue-tickets.json 中的恢复路径处置并确认。"));
        return list;
    }

    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() => Warnings();
}

/// <summary>备份演练定时驱动：默认每分钟探一次，是否真正执行由 BackupDrillScheduler 按周期判断。</summary>
public sealed class BackupDrillSchedulerService(
    BackupDrillScheduler drills,
    ILogger<BackupDrillSchedulerService> logger,
    TimeSpan? interval = null) : BackgroundService
{
    private readonly TimeSpan _interval = interval is { } value && value > TimeSpan.Zero ? value : TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var runs = await drills.RunScheduledAsync(stoppingToken);
                    foreach (var run in runs)
                        logger.LogInformation("定期备份演练 {Kind} 完成：{File}，结果 {Ok}，RPO {Rpo}s，RTO {Rto}s", run.Kind, run.FileName, run.Ok, run.RpoSeconds, run.RtoSeconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "定期备份演练调度异常");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
    }
}
