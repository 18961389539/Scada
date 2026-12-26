using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Engine.Health;

namespace Scada.Engine.Maintenance;

public sealed record BackupTargetResult(string Target, string Kind, bool Ok, string? Error, IReadOnlyList<string> Pruned);
public sealed record BackupRun(string Trigger, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string? FileName, long Bytes, bool Ok,
    string? Error, BackupDrill? Drill, IReadOnlyList<BackupTargetResult> Targets, IReadOnlyList<string> Pruned,
    BackupOfflineCopy? OfflineCopy = null, string? TicketId = null);

// 定时备份流水线：完整备份 → 恢复演练 → 异地拷贝（各目标独立，失败互不影响）→ 本地与异地保留策略。结果记入 backup-runs.json。
public sealed class BackupScheduler(BackupService backups, IOptions<ScadaSettings> options, ILogger<BackupScheduler> logger, INodeRole? role = null,
    Func<BackupTargetOptions, IBackupTarget>? targetFactory = null, BackupIssueTicketStore? tickets = null) : IHealthContributor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ScadaSettings _settings = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly BackupIssueTicketStore _tickets = tickets ?? new BackupIssueTicketStore(Path.Combine(backups.Root, "backup-issue-tickets.json"));
    private string RunsPath => Path.Combine(backups.Root, "backup-runs.json");

    public IReadOnlyList<BackupRun> Runs()
    {
        try { return File.Exists(RunsPath) ? JsonSerializer.Deserialize<List<BackupRun>>(File.ReadAllText(RunsPath), Json) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException) { logger.LogWarning(ex, "读取备份记录失败"); return []; }
    }

    public IReadOnlyList<BackupIssueTicket> Tickets() => _tickets.List();

    public BackupIssueTicket? AcknowledgeTicket(string id, string by, DateTimeOffset? now = null) => _tickets.Acknowledge(id, by, now);

    public IReadOnlyList<SystemWarning> Warnings()
    {
        var last = Runs().FirstOrDefault();
        var list = new List<SystemWarning>();
        if (last is not null)
        {
            if (last.FileName is null) list.Add(new("backup_failed", $"最近一次备份失败：{last.Error}"));
            else if (last.Drill is { Ok: false } drill) list.Add(new("backup_drill_failed", $"备份 {last.FileName} 恢复演练未通过：{string.Join("；", drill.Problems)}"));
            foreach (var t in last.Targets.Where(x => !x.Ok)) list.Add(new("backup_offsite_failed", $"异地备份 {t.Target} 失败：{t.Error}"));
            if (last.OfflineCopy is { Ok: false } offline) list.Add(new("backup_offline_failed", $"备份离线归档失败：{offline.Error}"));
            if (last.TicketId is not null && _tickets.List().Any(x => x.Id == last.TicketId && x.Status == BackupIssueTicketStatuses.Open))
                list.Add(new("backup_issue_ticket_open", $"最近一次备份失败已生成问题单 {last.TicketId}，请按恢复路径处置并确认关闭。"));
        }
        var latest = backups.List().FirstOrDefault();
        if (latest is not null && _settings.FullBackupIntervalHours > 0
            && DateTimeOffset.UtcNow - latest.CreatedAt > TimeSpan.FromHours(_settings.FullBackupIntervalHours))
        {
            list.Add(new("backup_overdue", $"最近一次完整备份已超过 {_settings.FullBackupIntervalHours} 小时（{latest.CreatedAt:yyyy-MM-dd HH:mm}）。"));
        }
        return list;
    }

    // 健康聚合通过接口收集，不再由聚合方按具体类型反查。
    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() => Warnings();

    public IReadOnlyList<(string Name, string Kind, int KeepLatest)> Targets() => _settings.BackupTargets.Select(o => (o.Name, o.Type, o.KeepLatest)).ToList();

    public async Task<BackupRun> RunAsync(string trigger, CancellationToken ct) => (await RunCoreAsync(trigger, false, ct))!;

    public Task<BackupRun?> RunScheduledAsync(CancellationToken ct) => RunCoreAsync("定时", true, ct);

    private async Task<BackupRun?> RunCoreAsync(string trigger, bool scheduled, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        var started = DateTimeOffset.UtcNow;
        BackupRun run;
        try
        {
            if (scheduled)
            {
                if (_settings.FullBackupIntervalHours <= 0 || role is { IsActive: false }) return null;
                var latest = backups.List().FirstOrDefault();
                if (latest is not null && DateTimeOffset.UtcNow - latest.CreatedAt < TimeSpan.FromHours(_settings.FullBackupIntervalHours)) return null;
            }
            BackupSummary summary;
            try { summary = await backups.CreateAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "完整备份失败");
                var ticketId = _settings.BackupIssueTicketEnabled
                    ? _tickets.Create("backup", null, "完整备份创建失败", [ex.Message], RecoveryPath("请检查备份目录权限/磁盘空间与备份口令配置后重试；必要时先手工创建并校验备份。"), now: DateTimeOffset.UtcNow).Id
                    : null;
                run = new(trigger, started, DateTimeOffset.UtcNow, null, 0, false, ex.Message, null, [], [], TicketId: ticketId);
                Save(run); return run;
            }
            var drill = _settings.BackupDrillEnabled ? await backups.DrillAsync(summary.FileName, ct) : null;
            var targets = new List<BackupTargetResult>();
            BackupOfflineCopy? offlineCopy = null;
            if (BackupOfflineArchive.Root(_settings) is not null && drill?.Ok != false)
            {
                try { offlineCopy = await BackupOfflineArchive.StoreAsync(_settings, summary, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "备份离线归档失败");
                    offlineCopy = new BackupOfflineCopy(summary.FileName, summary.Path, "", summary.Bytes, "", DateTimeOffset.UtcNow, false, ex.Message);
                }
            }
            foreach (var o in _settings.BackupTargets)
            {
                var name = string.IsNullOrWhiteSpace(o.Name) ? o.Type : o.Name;
                if (drill is { Ok: false }) { targets.Add(new(name, o.Type, false, "恢复演练未通过，未上传此备份", [])); continue; }
                IBackupTarget? target = null;
                try
                {
                    // Fail before constructing a target or making ANY remote call (including retention).
                    BackupSecurity.RequireEncryptedOffsite(summary.Path);
                    target = (targetFactory ?? (x => BackupTargetFactory.Create(x)))(o);
                    await target.UploadAsync(summary.Path, summary.FileName, ct);
                    var remote = await target.ListAsync(ct);
                    if (!remote.Any(x => x.FileName == summary.FileName && x.Bytes == summary.Bytes)) throw new IOException("上传后在目标中未找到大小一致的副本");
                    var pruned = new List<string>();
                    foreach (var old in remote.OrderByDescending(x => x.FileName, StringComparer.Ordinal).Skip(target.KeepLatest))
                    {
                        await target.DeleteAsync(old.FileName, ct); pruned.Add(old.FileName);
                    }
                    targets.Add(new(target.Name, target.Kind, true, null, pruned));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "异地备份到 {Target} 失败", name);
                    targets.Add(new(name, o.Type, false, ex.Message, []));
                }
                finally { (target as IDisposable)?.Dispose(); }
            }
            var prunedLocal = backups.Prune();
            var ok = drill?.Ok != false && targets.All(x => x.Ok) && offlineCopy?.Ok != false;
            string? ticketId2 = null;
            if (!ok && _settings.BackupIssueTicketEnabled)
            {
                var problems = new List<string>();
                if (drill is { Ok: false }) problems.AddRange(drill.Problems.Select(p => "恢复演练失败：" + p));
                problems.AddRange(targets.Where(x => !x.Ok).Select(x => $"异地目标 {x.Target} 失败：{x.Error}"));
                if (offlineCopy is { Ok: false }) problems.Add("离线归档失败：" + offlineCopy.Error);
                if (problems.Count == 0) problems.Add("备份流水线未全部成功");
                ticketId2 = _tickets.Create("backup-pipeline", summary.FileName, "备份流水线未全部成功", problems,
                    RecoveryPath("先核对本地备份 verify/drill 与口令，再修复异地/离线目标；修复后执行一次手工备份并确认问题单。"), now: DateTimeOffset.UtcNow).Id;
            }
            run = new(trigger, started, DateTimeOffset.UtcNow, summary.FileName, summary.Bytes, ok, ok ? null : "演练、异地拷贝或离线归档未全部成功", drill, targets, prunedLocal, offlineCopy, ticketId2);
            Save(run);
            return run;
        }
        finally { _gate.Release(); }
    }

    private static IReadOnlyList<string> RecoveryPath(string specific) =>
    [
        specific,
        "按 docs/recovery-checklist.md 与 docs/backup-recovery.md 核对备份口令/旧口令（BackupTool keycheck）、离线副本与站点恢复清单。",
        "修复后使用 Scada.BackupTool verify / drill 或维护中心“备份并演练”复测，通过后在问题单存储中确认关闭。"
    ];

    private void Save(BackupRun run)
    {
        try
        {
            Directory.CreateDirectory(backups.Root);
            var runs = Runs().Prepend(run).Take(100).ToList();
            File.WriteAllText(RunsPath + ".tmp", JsonSerializer.Serialize(runs, Json));
            File.Move(RunsPath + ".tmp", RunsPath, true);
        }
        catch (IOException ex) { logger.LogWarning(ex, "写入备份记录失败"); }
    }
}
