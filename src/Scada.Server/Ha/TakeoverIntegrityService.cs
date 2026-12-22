using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;

namespace Scada.Server.Ha;

/// <summary>
/// 主备接管后的业务完整性核对（评审项 15）。
///
/// 生命周期：
/// 1. <see cref="HaCoordinator"/> 在置为主机之前调用 <see cref="CreateTaskAsync"/>：记录最后同步位置并采集 7 个模块的接管前基线，
///    生成一条 pending 的核对任务（持久化在 takeover-integrity.json）。
/// 2. <see cref="TakeoverIntegrityWorker"/> 在接管后自动执行核对：逐模块把“当前数据”与“接管前基线”对比，
///    生成差异报告（一致 / 差异 / 待人工核实三类结论）。
/// 3. 人工在本工作台接口逐项核实差异（<see cref="ReviewAsync"/>，审计写入运行库 OperationLog）。
///
/// 本服务只读取业务数据，绝不改动控制命令、顺控、配方、批次或网关状态，尤其不会让 Unknown 控制命令自动续跑或重发。
/// </summary>
public sealed class TakeoverIntegrityService : IHealthContributor
{
    public const string ReviewAction = "接管核对：人工核实完整性项";
    public const string ReviewTargetType = "HaTakeoverIntegrity";
    public const int ReviewNoteMaxLength = 500;
    public const int MaxTrackedItems = 500;
    public const int MaxTrackerRefs = 200;
    public const int MaxLossItems = 20;

    private static readonly string[] ReviewResults = ["confirmed", "issue", "ignored"];
    private static readonly JsonSerializerOptions Json = HaReplication.Json;

    private readonly IDbContextFactory<ConfigDbContext> _config;
    private readonly IDbContextFactory<RuntimeDbContext> _runtime;
    private readonly TakeoverIntegrityJournal _journal;
    private readonly HaTakeoverJournal? _takeovers;
    private readonly HaReplication? _replication;
    private readonly HistoryLossLog? _historyLoss;
    private readonly HistorySpool? _spool;
    private readonly ILogger<TakeoverIntegrityService>? _logger;
    private readonly string _stateDir;
    private readonly string _historyRoot;
    private readonly string _configPath;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public TakeoverIntegrityService(
        IDbContextFactory<ConfigDbContext> config,
        IDbContextFactory<RuntimeDbContext> runtime,
        TakeoverIntegrityJournal journal,
        IOptions<HaOptions> options,
        IOptions<ScadaSettings> settings,
        HaReplication? replication = null,
        HaTakeoverJournal? takeovers = null,
        HistoryLossLog? historyLoss = null,
        HistorySpool? spool = null,
        ILogger<TakeoverIntegrityService>? logger = null)
    {
        _config = config;
        _runtime = runtime;
        _journal = journal;
        _replication = replication;
        _takeovers = takeovers;
        _historyLoss = historyLoss;
        _spool = spool;
        _logger = logger;
        var s = settings.Value;
        _configPath = Path.GetFullPath(s.ConfigDbPath);
        _historyRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(s.HistoryRoot) ? Path.Combine(Path.GetDirectoryName(_configPath) ?? ".", "history") : s.HistoryRoot);
        _stateDir = HaPaths.ResolveStateDir(options.Value, s);
    }

    public IReadOnlyList<TakeoverIntegrityReport> PendingReports => _journal.PendingReports;

    /// <summary>列出所有接管事件的完整性报告：历史接管（功能启用前）也会返回 not_recorded 占位报告，保证“每个接管事件都可查询”。</summary>
    public IReadOnlyList<TakeoverIntegrityReport> ListReports()
    {
        var reports = _journal.Records;
        if (_takeovers is null) return reports;
        var byTakeover = reports.ToDictionary(r => r.TakeoverId, StringComparer.Ordinal);
        var result = new List<TakeoverIntegrityReport>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var takeover in _takeovers.Records)
        {
            result.Add(byTakeover.TryGetValue(takeover.Id, out var report) ? report : SynthesizeLegacy(takeover));
            seen.Add(takeover.Id);
        }
        foreach (var report in reports)
            if (seen.Add(report.TakeoverId)) result.Add(report);
        return result.OrderBy(x => x.TakeoverTs).ThenBy(x => x.CreatedTs).ToArray();
    }

    public TakeoverIntegrityReport? GetReport(string takeoverId)
    {
        var report = _journal.Find(takeoverId);
        if (report is not null) return report;
        var takeover = _takeovers?.Find(takeoverId);
        return takeover is null ? null : SynthesizeLegacy(takeover);
    }

    /// <summary>接管置主前调用：采集基线并生成待执行的完整性核对任务（不修改任何业务数据）。</summary>
    public async Task<TakeoverIntegrityReport> CreateTaskAsync(HaTakeoverRecord takeover, CancellationToken ct = default)
    {
        var existing = _journal.Find(takeover.Id);
        if (existing is not null) return existing;
        var baseline = await CaptureBaselineAsync(takeover, ct).ConfigureAwait(false);
        var gap = BuildGap(takeover, baseline);
        return _journal.Create(takeover.Id, takeover.NodeId, takeover.Ts, baseline, gap);
    }

    /// <summary>执行所有待处理的核对任务；供后台工作循环调用。返回本次完成的数量。</summary>
    public async Task<int> RunPendingAsync(CancellationToken ct = default)
    {
        var completed = 0;
        foreach (var report in _journal.PendingReports)
        {
            if (ct.IsCancellationRequested) break;
            var updated = await RunAsync(report.TakeoverId, ct).ConfigureAwait(false);
            if (updated?.Status == TakeoverIntegrityKinds.Completed) completed++;
        }
        return completed;
    }

    /// <summary>执行（或重新执行）某次接管的完整性核对并保存差异报告。</summary>
    public async Task<TakeoverIntegrityReport?> RunAsync(string takeoverId, CancellationToken ct = default)
    {
        if (_journal.Find(takeoverId) is null) return null;
        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = _journal.Find(takeoverId);
            if (existing is null) return null;
            var baseline = existing.Baseline;
            if (baseline is null) return existing;
            var running = existing with
            {
                Status = TakeoverIntegrityKinds.Running,
                StartedTs = ScadaTime.NowMs(),
                CompletedTs = null,
                Error = null
            };
            _journal.Update(running);
            try
            {
                var gap = ResolveGap(running, baseline);
                var modules = new List<TakeoverIntegrityModule>();
                var diffs = new List<TakeoverIntegrityDiff>();
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleConfig,
                    () => CheckConfigAsync(baseline.Config, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleHistory,
                    () => CheckHistoryAsync(baseline.History, gap, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleAlarms,
                    () => CheckAlarmsAsync(baseline.Alarms, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleControl,
                    () => CheckControlAsync(baseline.Control, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleRecipes,
                    () => CheckRecipesAsync(baseline.Recipes, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleBatches,
                    () => CheckBatchesAsync(baseline.Batches, ct), ct).ConfigureAwait(false);
                await AddModuleAsync(modules, diffs, TakeoverIntegrityKinds.ModuleGateways,
                    () => CheckGatewaysAsync(baseline.Gateways, ct), ct).ConfigureAwait(false);

                var orderedModules = modules.OrderBy(m => Array.IndexOf(TakeoverIntegrityKinds.Modules, m.Module)).ToArray();
                var orderedDiffs = diffs.OrderBy(d => Array.IndexOf(TakeoverIntegrityKinds.Modules, d.Module)).ToArray();
                var completed = running with
                {
                    Status = TakeoverIntegrityKinds.Completed,
                    CompletedTs = ScadaTime.NowMs(),
                    RunCount = existing.RunCount + 1,
                    Gap = gap,
                    Modules = orderedModules,
                    Diffs = orderedDiffs,
                    Error = null,
                    Summary = BuildSummary(orderedModules, orderedDiffs)
                };
                _journal.Update(completed);
                return completed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "接管完整性核对执行失败：接管记录 {Id}", takeoverId);
                var failed = running with
                {
                    Status = TakeoverIntegrityKinds.Failed,
                    CompletedTs = ScadaTime.NowMs(),
                    RunCount = existing.RunCount + 1,
                    Error = ex.Message,
                    Summary = "完整性核对执行失败：" + ex.Message
                };
                _journal.Update(failed);
                return failed;
            }
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>人工核实一个差异项（confirmed / issue / ignored），写入报告并追加审计日志。</summary>
    public async Task<(TakeoverIntegrityReviewOutcome Outcome, TakeoverIntegrityReport? Report, string Message)> ReviewAsync(
        string takeoverId, string? itemKey, string? result, string? note, int? userId, string userName, CancellationToken ct = default)
    {
        var normalized = (result ?? "").Trim().ToLowerInvariant();
        if (!ReviewResults.Contains(normalized))
            return (TakeoverIntegrityReviewOutcome.InvalidRequest, null, "核实结果无效，请选择：confirmed（已核实）/ issue（确认有问题）/ ignored（已忽略）");
        note = note?.Trim();
        if (string.IsNullOrEmpty(note))
            return (TakeoverIntegrityReviewOutcome.InvalidRequest, null, "请填写核实说明");
        if (note.Length > ReviewNoteMaxLength)
            return (TakeoverIntegrityReviewOutcome.InvalidRequest, null, $"核实说明不能超过 {ReviewNoteMaxLength} 字");

        var report = _journal.Find(takeoverId);
        if (report is null) return (TakeoverIntegrityReviewOutcome.NotFound, null, "未找到该接管记录的完整性报告");
        if (report.Status is TakeoverIntegrityKinds.NotRecorded or TakeoverIntegrityKinds.Pending or TakeoverIntegrityKinds.Running)
            return (TakeoverIntegrityReviewOutcome.InvalidRequest, report, "该接管尚未完成完整性核对，暂不能核实差异项");
        var item = report.Diffs.FirstOrDefault(d => string.Equals(d.Key, itemKey, StringComparison.Ordinal));
        if (item is null) return (TakeoverIntegrityReviewOutcome.ItemNotFound, report, "未找到该待核实项");

        var now = ScadaTime.NowMs();
        var reviewer = string.IsNullOrWhiteSpace(userName) ? "system" : userName.Trim();
        var review = new TakeoverIntegrityReview(item.Key, normalized, note, reviewer, now);
        var updated = _journal.AddReview(takeoverId, review);
        if (updated is null) return (TakeoverIntegrityReviewOutcome.NotFound, null, "未找到该接管记录的完整性报告");

        try
        {
            await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
            db.OperationLogs.Add(new OperationLog
            {
                UserId = userId,
                UserName = reviewer,
                Ts = now,
                Action = ReviewAction,
                TargetType = ReviewTargetType,
                TargetId = $"{takeoverId}:{item.Key}",
                Result = $"{ReviewLabel(normalized)}：{note}",
                Details = JsonSerializer.Serialize(new { takeoverId, itemKey = item.Key, item.Module, result = normalized, note }, Json)
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqliteException or InvalidOperationException)
        {
            _logger?.LogWarning(ex, "写入接管完整性人工核实审计日志失败：{TakeoverId}", takeoverId);
        }
        return (TakeoverIntegrityReviewOutcome.Recorded, updated, "");
    }

    public IEnumerable<SystemWarning> HealthWarnings()
    {
        TakeoverIntegrityReport[] records;
        try { records = _journal.Records.ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        if (records.Length == 0) yield break;
        var latest = records[^1];
        if (latest.Status == TakeoverIntegrityKinds.Failed)
        {
            yield return new SystemWarning("ha_takeover_integrity", $"接管完整性核对失败：{latest.Error ?? "未知错误"}");
            yield break;
        }
        if (latest.Status is TakeoverIntegrityKinds.Pending or TakeoverIntegrityKinds.Running)
        {
            yield return new SystemWarning("ha_takeover_integrity", $"接管完整性核对任务尚未完成（接管时间 {FmtTs(latest.TakeoverTs)}）");
            yield break;
        }
        var unreviewed = latest.Diffs.Count(d => d.NeedsReview && !IsClosed(latest, d.Key));
        if (unreviewed > 0)
            yield return new SystemWarning("ha_takeover_integrity",
                $"最近一次接管（{FmtTs(latest.TakeoverTs)}）完整性核对有 {unreviewed} 项差异或待人工核实项，请在接管完整性工作台逐项核实");
    }

    private static bool IsClosed(TakeoverIntegrityReport report, string itemKey)
    {
        var last = report.Reviews.LastOrDefault(r => string.Equals(r.ItemKey, itemKey, StringComparison.Ordinal));
        return last is { Result: "confirmed" or "ignored" };
    }

    private static string ReviewLabel(string result) => result switch
    {
        "confirmed" => "已核实",
        "issue" => "确认有问题",
        "ignored" => "已忽略",
        _ => result
    };

    private static TakeoverIntegrityReport SynthesizeLegacy(HaTakeoverRecord takeover) => new()
    {
        TakeoverId = takeover.Id,
        NodeId = takeover.NodeId,
        TakeoverTs = takeover.Ts,
        CreatedTs = 0,
        Status = TakeoverIntegrityKinds.NotRecorded,
        Gap = new TakeoverIntegrityGap(
            takeover.GapFromTs,
            takeover.GapToTs,
            takeover.LastHistorySyncTs > 0 ? takeover.LastHistorySyncTs : null,
            takeover.LastRuntimeSyncTs > 0 ? takeover.LastRuntimeSyncTs : null,
            takeover.GapToTs is null,
            ["takeover-window"]),
        Summary = "该接管发生在完整性核对启用之前，仅有接管记录与可能丢失数据窗口，未执行模块级核对"
    };

    // ------------------------------------------------------------------ 基线采集（接管置主前，业务数据尚未开始写入）

    public async Task<TakeoverIntegrityBaseline> CaptureBaselineAsync(HaTakeoverRecord takeover, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        ConfigBaseline? config = null;
        HistoryBaseline? history = null;
        AlarmBaseline? alarms = null;
        ControlBaseline? control = null;
        RecipeBaseline? recipes = null;
        BatchBaseline? batches = null;
        GatewayBaseline? gateways = null;

        try { config = await CaptureConfigAsync(takeover, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleConfig] = ex.Message; }
        try { history = CaptureHistory(takeover); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleHistory] = ex.Message; }
        try { alarms = await CaptureAlarmsAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleAlarms] = ex.Message; }
        try { control = await CaptureControlAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleControl] = ex.Message; }
        try { recipes = await CaptureRecipesAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleRecipes] = ex.Message; }
        try { batches = await CaptureBatchesAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleBatches] = ex.Message; }
        try { gateways = await CaptureGatewaysAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { errors[TakeoverIntegrityKinds.ModuleGateways] = ex.Message; }
        if (errors.Count > 0) _logger?.LogWarning("接管完整性基线部分模块采集失败：{Errors}", string.Join("；", errors.Select(kv => $"{kv.Key}: {kv.Value}")));

        return new TakeoverIntegrityBaseline
        {
            CapturedTs = ScadaTime.NowMs(),
            CaptureErrors = errors.Count > 0 ? errors : null,
            Config = config,
            History = history,
            Alarms = alarms,
            Control = control,
            Recipes = recipes,
            Batches = batches,
            Gateways = gateways
        };
    }

    private async Task<ConfigBaseline> CaptureConfigAsync(HaTakeoverRecord takeover, CancellationToken ct)
    {
        await using var db = await _config.CreateDbContextAsync(ct).ConfigureAwait(false);
        var count = await db.ConfigVersions.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.ContentSha256, x.CreatedTs }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return new ConfigBaseline(count, latest?.Id, latest?.ContentSha256, latest?.CreatedTs, takeover.ConfigSha, takeover.LastConfigSyncTs);
    }

    private HistoryBaseline CaptureHistory(HaTakeoverRecord takeover)
    {
        var cursors = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var pair in takeover.SyncCursors)
            if (!string.Equals(pair.Key, "runtime", StringComparison.Ordinal) && pair.Value > 0) cursors[pair.Key] = pair.Value;

        var checks = new List<HistoryCursorBaseline>();
        foreach (var (key, cursor) in cursors)
        {
            var parts = key.Split('|');
            if (parts.Length != 2) { checks.Add(new HistoryCursorBaseline(key, "", cursor, null, null, 0, "同步游标键格式无效")); continue; }
            checks.Add(CaptureHistoryCursor(parts[0], parts[1], cursor));
        }

        var lossStatus = _historyLoss?.Status();
        var lossItems = _historyLoss?.DetailedSnapshot()
            .OrderByDescending(w => w.From).Take(MaxLossItems)
            .Select(w => new HistoryLossRef(w.Kind.ToString(), w.From, w.To, w.Detail, w.Count))
            .ToArray() ?? [];
        var spool = _spool?.DescribePending();
        return new HistoryBaseline(
            takeover.LastHistorySyncTs,
            takeover.HistoryRowsBehind,
            takeover.GapFromTs,
            cursors,
            checks.ToArray(),
            lossStatus?.Windows ?? 0,
            lossStatus?.OldestFrom,
            lossItems,
            spool?.ApproxCount ?? 0,
            spool?.Bytes ?? 0,
            spool?.From,
            spool?.To);
    }

    private HistoryCursorBaseline CaptureHistoryCursor(string file, string table, long cursor)
    {
        long? localMax = null;
        string? hash = null;
        var tailRows = 0;
        string? error = null;
        try
        {
            var path = Path.Combine(_historyRoot, file);
            if (!File.Exists(path)) error = "本机没有该历史分片文件";
            else
            {
                using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
                connection.Open();
                var position = SqliteHistoryReplica.Position(connection, file, table, cursor);
                localMax = position.MaxRowId;
                hash = position.TailHash;
                tailRows = (int)position.TailRows;
            }
        }
        catch (Exception ex) when (ex is SqliteException or HistoryReplicaException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
        }
        return new HistoryCursorBaseline(file, table, cursor, localMax, hash, tailRows, error);
    }

    private async Task<AlarmBaseline> CaptureAlarmsAsync(CancellationToken ct)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var activeCount = await db.AlarmEvents.AsNoTracking().CountAsync(x => x.EndTs == null, ct).ConfigureAwait(false);
        var unacked = await db.AlarmEvents.AsNoTracking().CountAsync(x => x.EndTs == null && x.AckTs == null, ct).ConfigureAwait(false);
        var active = await db.AlarmEvents.AsNoTracking().Where(x => x.EndTs == null)
            .OrderByDescending(x => x.Id).Take(MaxTrackedItems)
            .Select(x => new { x.Id, x.AckTs, x.StartTs }).ToListAsync(ct).ConfigureAwait(false);
        var refs = active.Select(x => new AlarmRef(x.Id, x.AckTs != null, x.StartTs)).ToArray();
        return new AlarmBaseline(activeCount, unacked, activeCount - unacked, refs, activeCount > refs.Length);
    }

    private async Task<ControlBaseline> CaptureControlAsync(CancellationToken ct)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var unfinishedCount = await db.LocalControlCommands.AsNoTracking()
            .CountAsync(x => x.State == "Pending" || x.State == "Running", ct).ConfigureAwait(false);
        var unfinished = await db.LocalControlCommands.AsNoTracking()
            .Where(x => x.State == "Pending" || x.State == "Running")
            .OrderByDescending(x => x.CreatedTs).Take(MaxTrackedItems)
            .Select(x => new { x.Id, x.State, x.DeviceId, x.TagId }).ToListAsync(ct).ConfigureAwait(false);
        var unknownCount = await db.LocalControlCommands.AsNoTracking().CountAsync(x => x.State == "Unknown", ct).ConfigureAwait(false);
        var unknown = await db.LocalControlCommands.AsNoTracking().Where(x => x.State == "Unknown")
            .OrderByDescending(x => x.CreatedTs).Take(MaxTrackedItems)
            .Select(x => new { x.Id, x.State, x.DeviceId, x.TagId }).ToListAsync(ct).ConfigureAwait(false);
        var runningSeqCount = await db.ControlSequenceRuns.AsNoTracking().CountAsync(x => x.Status == ControlRunStatus.Running, ct).ConfigureAwait(false);
        var runningSeq = await db.ControlSequenceRuns.AsNoTracking().Where(x => x.Status == ControlRunStatus.Running)
            .OrderByDescending(x => x.StartedTs).Take(MaxTrackerRefs)
            .Select(x => new { x.Id, x.SequenceName }).ToListAsync(ct).ConfigureAwait(false);
        var interruptedCount = await db.ControlSequenceRuns.AsNoTracking()
            .CountAsync(x => (x.Status == ControlRunStatus.Failed || x.Status == ControlRunStatus.Aborted) && x.Message != null
                && (x.Message.Contains("结果未知") || x.Message.Contains("顺控中断")), ct).ConfigureAwait(false);
        var interrupted = await db.ControlSequenceRuns.AsNoTracking()
            .Where(x => (x.Status == ControlRunStatus.Failed || x.Status == ControlRunStatus.Aborted) && x.Message != null
                && (x.Message.Contains("结果未知") || x.Message.Contains("顺控中断")))
            .OrderByDescending(x => x.EndedTs ?? x.StartedTs).Take(MaxTrackerRefs)
            .Select(x => new { x.Id, x.SequenceName }).ToListAsync(ct).ConfigureAwait(false);
        var unreleasedMomentary = await db.MomentaryLeases.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        return new ControlBaseline(
            unfinishedCount,
            unfinished.Select(x => new ControlCommandRef(x.Id, x.State, x.DeviceId, x.TagId)).ToArray(),
            unknownCount,
            unknown.Select(x => new ControlCommandRef(x.Id, x.State, x.DeviceId, x.TagId)).ToArray(),
            runningSeqCount,
            runningSeq.Select(x => new ControlSequenceRef(x.Id, x.SequenceName)).ToArray(),
            interruptedCount,
            interrupted.Select(x => new ControlSequenceRef(x.Id, x.SequenceName)).ToArray(),
            unreleasedMomentary);
    }

    private async Task<RecipeBaseline> CaptureRecipesAsync(CancellationToken ct)
    {
        RecipeVersionRef[] recipes;
        await using (var config = await _config.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            recipes = await config.Recipes.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new RecipeVersionRef(x.Id, x.Name, x.CurrentVersion, x.PublishedVersion))
                .ToArrayAsync(ct).ConfigureAwait(false);
        }
        await using var runtime = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var downloads = await runtime.RecipeDownloads.AsNoTracking()
            .Where(x => x.Status == RecipeDownloadStatus.Pending || x.Status == RecipeDownloadStatus.Running)
            .OrderByDescending(x => x.CreatedTs).Take(MaxTrackerRefs)
            .Select(x => new RecipeDownloadRef(x.Id, x.RecipeName, x.Version, (int)x.Status))
            .ToArrayAsync(ct).ConfigureAwait(false);
        return new RecipeBaseline(recipes.Length, recipes.Count(x => x.PublishedVersion != null), RecipeDigest(recipes), recipes, downloads);
    }

    private async Task<BatchBaseline> CaptureBatchesAsync(CancellationToken ct)
    {
        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var total = await db.ProductionBatches.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        var good = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.GoodCount, ct).ConfigureAwait(false) ?? 0;
        var scrap = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.ScrapCount, ct).ConfigureAwait(false) ?? 0;
        var rework = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.ReworkCount, ct).ConfigureAwait(false) ?? 0;
        var pending = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.PendingInspectionCount, ct).ConfigureAwait(false) ?? 0;
        var tracked = await db.ProductionBatches.AsNoTracking()
            .Where(x => x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running || x.Status == ProductionBatchStatus.NeedsConfirmation)
            .OrderByDescending(x => x.StartedTs).Take(MaxTrackerRefs)
            .Select(x => new BatchRef(x.Id, x.BatchNumber, (int)x.Status, x.GoodCount, x.ScrapCount, x.ReworkCount, x.PendingInspectionCount, x.ReviewResolved))
            .ToArrayAsync(ct).ConfigureAwait(false);
        return new BatchBaseline(total, good, scrap, rework, pending, tracked);
    }

    private async Task<GatewayBaseline> CaptureGatewaysAsync(CancellationToken ct)
    {
        GatewayRef[] gateways;
        await using (var config = await _config.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            gateways = await config.Gateways.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new GatewayRef(x.Id, x.Name)).ToArrayAsync(ct).ConfigureAwait(false);
        }
        await using var runtime = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var streams = await runtime.GatewayStreams.AsNoTracking().OrderBy(x => x.GatewayId).ThenBy(x => x.StreamId)
            .Select(x => new GatewayStreamRef(x.GatewayId, x.StreamId, x.ReceivedThrough, x.ProcessedThrough))
            .ToArrayAsync(ct).ConfigureAwait(false);
        var inboxPending = await runtime.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs == null, ct).ConfigureAwait(false);
        var inboxDead = await runtime.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs != null, ct).ConfigureAwait(false);
        return new GatewayBaseline(gateways.Length, gateways, streams, inboxPending, inboxDead);
    }

    // ------------------------------------------------------------------ 差异核对（接管后自动执行；只读）

    private async Task AddModuleAsync(
        List<TakeoverIntegrityModule> modules,
        List<TakeoverIntegrityDiff> diffs,
        string module,
        Func<Task<(TakeoverIntegrityModule Module, List<TakeoverIntegrityDiff> Diffs)>> check,
        CancellationToken ct)
    {
        try
        {
            var (result, moduleDiffs) = await check().ConfigureAwait(false);
            modules.Add(result);
            diffs.AddRange(moduleDiffs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "接管完整性核对模块 {Module} 失败", module);
            modules.Add(new TakeoverIntegrityModule(module, TakeoverIntegrityKinds.Error, "模块核对失败：" + ex.Message, []));
            diffs.Add(new TakeoverIntegrityDiff($"module:{module}:error", module, "模块完整性核对失败", ex.Message, null, null, TakeoverIntegrityKinds.SeverityReview));
        }
    }

    private static string ModuleStatus(IReadOnlyList<TakeoverIntegrityFact> facts, IReadOnlyList<TakeoverIntegrityDiff> diffs)
    {
        if (diffs.Any(d => d.Severity == TakeoverIntegrityKinds.SeverityDiff)) return TakeoverIntegrityKinds.Diff;
        if (diffs.Any(d => d.Severity == TakeoverIntegrityKinds.SeverityReview)) return TakeoverIntegrityKinds.Review;
        if (facts.Any(f => f.Status == TakeoverIntegrityKinds.Diff)) return TakeoverIntegrityKinds.Diff;
        if (facts.Any(f => f.Status == TakeoverIntegrityKinds.Review)) return TakeoverIntegrityKinds.Review;
        if (facts.Any(f => f.Status == TakeoverIntegrityKinds.Error)) return TakeoverIntegrityKinds.Error;
        return TakeoverIntegrityKinds.Match;
    }

    private static (TakeoverIntegrityModule Module, List<TakeoverIntegrityDiff> Diffs) MissingBaseline(string module, List<TakeoverIntegrityFact> facts)
    {
        var diffs = new List<TakeoverIntegrityDiff>
        {
            new($"module:{module}:baseline", module, "接管前基线缺失", "该模块在接管置主前未能采集基线（详见接管基线捕获错误），无法完成差异对比，请人工核对当前业务数据。", null, null, TakeoverIntegrityKinds.SeverityReview)
        };
        return (new TakeoverIntegrityModule(module, TakeoverIntegrityKinds.Error, "接管基线缺失，未能核对", facts.ToArray()), diffs);
    }

    // ---- 配置 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckConfigAsync(ConfigBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleConfig;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);

        await using var db = await _config.CreateDbContextAsync(ct).ConfigureAwait(false);
        var count = await db.ConfigVersions.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.ContentSha256, x.CreatedTs }).FirstOrDefaultAsync(ct).ConfigureAwait(false);

        string? currentSha = null;
        string? shaError = null;
        try { currentSha = await CurrentConfigShaAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException) { shaError = ex.Message; }

        if (b.ConfigSha is null)
        {
            facts.Add(new TakeoverIntegrityFact("config.sha", "配置快照校验值", "未记录（接管前未同步过配置）", currentSha ?? shaError ?? "—",
                TakeoverIntegrityKinds.Info, "接管前没有已应用的配置快照，仅记录当前快照校验值"));
        }
        else if (shaError is not null)
        {
            facts.Add(new TakeoverIntegrityFact("config.sha", "配置快照校验值", ShortSha(b.ConfigSha), "读取失败：" + shaError, TakeoverIntegrityKinds.Error));
            diffs.Add(new TakeoverIntegrityDiff("config:sha", module, "配置快照校验值无法读取", $"读取当前配置快照失败：{shaError}", b.ConfigSha, null, TakeoverIntegrityKinds.SeverityReview));
        }
        else
        {
            var same = string.Equals(b.ConfigSha, currentSha, StringComparison.OrdinalIgnoreCase);
            facts.Add(new TakeoverIntegrityFact("config.sha", "配置快照校验值", ShortSha(b.ConfigSha), ShortSha(currentSha), same ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));
            if (!same)
                diffs.Add(new TakeoverIntegrityDiff("config:sha", module, "配置快照校验值与接管前不一致",
                    $"接管前配置快照 {ShortSha(b.ConfigSha)}，当前 {ShortSha(currentSha)}。若接管后未发布过配置，说明本地配置库内容发生了变化，请人工核实。",
                    b.ConfigSha, currentSha, TakeoverIntegrityKinds.SeverityDiff));
        }

        var oldVersion = b.LatestVersionId is null ? "无配置版本记录" : $"#{b.LatestVersionId} / {ShortSha(b.LatestVersionSha)}（共 {b.VersionCount} 个版本）";
        var curVersion = latest is null ? "无配置版本记录" : $"#{latest.Id} / {ShortSha(latest.ContentSha256)}（共 {count} 个版本）";
        var versionSame = b.LatestVersionId == latest?.Id && string.Equals(b.LatestVersionSha ?? "", latest?.ContentSha256 ?? "", StringComparison.OrdinalIgnoreCase) && count == b.VersionCount;
        facts.Add(new TakeoverIntegrityFact("config.version", "最新配置版本与校验值", oldVersion, curVersion, versionSame ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));
        if (!versionSame)
        {
            var lost = count < b.VersionCount || (latest?.Id ?? 0) < (b.LatestVersionId ?? 0);
            diffs.Add(new TakeoverIntegrityDiff("config:version", module, lost ? "配置版本丢失或回退" : "配置版本与接管前不一致",
                $"接管前最新配置版本 {oldVersion}，当前 {curVersion}。", oldVersion, curVersion, TakeoverIntegrityKinds.SeverityDiff));
        }
        facts.Add(new TakeoverIntegrityFact("config.lastSyncTs", "最后配置同步时间", FmtTs(b.LastSyncTs), "—", TakeoverIntegrityKinds.Info, "接管前最后一次成功同步配置的时间"));

        var summary = diffs.Count == 0
            ? $"配置版本与校验值和接管前一致（{curVersion}）"
            : $"发现 {diffs.Count} 项配置差异，需人工核实";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    private async Task<string> CurrentConfigShaAsync(CancellationToken ct)
    {
        if (_replication is not null)
        {
            var snapshot = await _replication.ConfigSnapshotAsync(_stateDir, ct).ConfigureAwait(false);
            return snapshot.Sha;
        }
        Directory.CreateDirectory(_stateDir);
        var target = Path.Combine(_stateDir, "outgoing-config.db");
        var temp = target + ".integrity.tmp";
        if (File.Exists(temp)) File.Delete(temp);
        using (var from = new SqliteConnection($"Data Source={_configPath};Pooling=False"))
        using (var to = new SqliteConnection($"Data Source={temp};Pooling=False"))
        {
            from.Open();
            to.Open();
            from.BackupDatabase(to);
            using var cmd = to.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=DELETE";
            cmd.ExecuteNonQuery();
        }
        File.Move(temp, target, true);
        return HaReplication.Hash(target);
    }

    // ---- 历史 ----

    private Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckHistoryAsync(HistoryBaseline? b, TakeoverIntegrityGap gap, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleHistory;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return Task.FromResult(MissingBaseline(module, facts));

        facts.Add(new TakeoverIntegrityFact("history.lastSyncTs", "最后历史同步时间", FmtTs(b.LastSyncTs), "—", TakeoverIntegrityKinds.Info, "接管前最后一次成功同步历史的时间"));
        var rowsBehindStatus = b.RowsBehind > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match;
        facts.Add(new TakeoverIntegrityFact("history.rowsBehind", "接管前历史复制落后行数", b.RowsBehind.ToString(CultureInfo.InvariantCulture), "—", rowsBehindStatus));
        if (b.RowsBehind > 0)
            diffs.Add(new TakeoverIntegrityDiff("history:lag", module, "接管时历史复制存在未追平尾段",
                $"接管时历史副本落后主机 {b.RowsBehind} 行，尾段数据可能未同步到本机。", b.RowsBehind.ToString(CultureInfo.InvariantCulture), "0", TakeoverIntegrityKinds.SeverityReview));

        // 游标覆盖 + 游标前尾部摘要：证明“最后同步位置及之前”的历史数据完整落盘。
        var checks = b.CursorChecks.Length > 0
            ? b.CursorChecks
            : b.Cursors.Where(kv => !string.Equals(kv.Key, "runtime", StringComparison.Ordinal))
                .Select(kv => SplitCursor(kv.Key, kv.Value)).ToArray();
        var matched = 0;
        var mismatched = 0;
        foreach (var c in checks)
        {
            ct.ThrowIfCancellationRequested();
            var label = $"{c.File} / {c.Table}";
            var key = $"history:cursor:{c.File}|{c.Table}";
            if (c.Error is not null)
            {
                mismatched++;
                facts.Add(new TakeoverIntegrityFact($"history.cursor.{c.File}.{c.Table}", label, $"游标 {c.Cursor}", "基线采集失败：" + c.Error, TakeoverIntegrityKinds.Review));
                diffs.Add(new TakeoverIntegrityDiff(key, module, "历史游标核对基线缺失",
                    $"{label} 接管游标 {c.Cursor} 的基线采集失败：{c.Error}", c.Cursor.ToString(CultureInfo.InvariantCulture), null, TakeoverIntegrityKinds.SeverityReview));
                continue;
            }
            try
            {
                var path = Path.Combine(_historyRoot, c.File);
                if (!File.Exists(path))
                {
                    mismatched++;
                    facts.Add(new TakeoverIntegrityFact($"history.cursor.{c.File}.{c.Table}", label, $"游标 {c.Cursor}", "分片文件不存在", TakeoverIntegrityKinds.Diff));
                    diffs.Add(new TakeoverIntegrityDiff(key, module, "历史分片文件缺失",
                        $"{label}：本机没有历史分片文件 {c.File}，接管前已同步到游标 {c.Cursor} 的数据不可读。", $"游标 {c.Cursor}", "文件缺失", TakeoverIntegrityKinds.SeverityDiff));
                    continue;
                }
                HistoryReplicaPosition position;
                using (var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"))
                {
                    connection.Open();
                    position = SqliteHistoryReplica.Position(connection, c.File, c.Table, c.Cursor);
                }
                var baselineText = $"游标 {c.Cursor}，末尾 {c.TailRows} 行摘要 {ShortSha(c.TailHash)}";
                var currentText = $"最大 rowid {position.MaxRowId}，末尾 {position.TailRows} 行摘要 {ShortSha(position.TailHash)}";
                var ok = position.MaxRowId >= c.Cursor
                    && (c.TailHash is null || (position.TailRows == c.TailRows && string.Equals(position.TailHash, c.TailHash, StringComparison.OrdinalIgnoreCase)));
                facts.Add(new TakeoverIntegrityFact($"history.cursor.{c.File}.{c.Table}", label, baselineText, currentText, ok ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));
                if (ok) { matched++; continue; }
                mismatched++;
                var detail = position.MaxRowId < c.Cursor
                    ? $"{label} 本地最大 rowid {position.MaxRowId} 小于接管游标 {c.Cursor}，接管前已同步的历史数据存在缺口。"
                    : $"{label} 游标前最后 {c.TailRows} 行的摘要与接管时不一致（当前 {position.TailRows} 行），可能存在缺行或被改写。";
                diffs.Add(new TakeoverIntegrityDiff(key, module, "历史同步游标处数据不完整", detail, baselineText, currentText, TakeoverIntegrityKinds.SeverityDiff));
            }
            catch (Exception ex) when (ex is SqliteException or HistoryReplicaException or IOException or UnauthorizedAccessException)
            {
                mismatched++;
                facts.Add(new TakeoverIntegrityFact($"history.cursor.{c.File}.{c.Table}", label, $"游标 {c.Cursor}", "读取失败：" + ex.Message, TakeoverIntegrityKinds.Review));
                diffs.Add(new TakeoverIntegrityDiff(key, module, "历史游标核对失败",
                    $"{label} 游标 {c.Cursor} 读取失败：{ex.Message}", $"游标 {c.Cursor}", null, TakeoverIntegrityKinds.SeverityReview));
            }
        }
        if (checks.Length > 0)
            facts.Add(new TakeoverIntegrityFact("history.cursors", "历史同步游标完整性", $"{checks.Length} 个游标", $"完整 {matched}，异常 {mismatched}",
                mismatched == 0 ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));

        var currentLoss = _historyLoss?.Status();
        if (b.LossWindows > 0)
        {
            var detail = $"接管时历史缺口日志有 {b.LossWindows} 个窗口（最早 {FmtTs(b.LossOldestFrom)}）{LossItemsText(b.LossItems)}";
            facts.Add(new TakeoverIntegrityFact("history.loss", "历史缺口窗口", $"{b.LossWindows} 个（最早 {FmtTs(b.LossOldestFrom)}）",
                currentLoss is null ? "—" : $"{currentLoss.Windows} 个", TakeoverIntegrityKinds.Review));
            diffs.Add(new TakeoverIntegrityDiff("history:loss", module, "接管时存在历史缺口窗口", detail,
                b.LossWindows.ToString(CultureInfo.InvariantCulture), currentLoss?.Windows.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityReview));
        }
        else
        {
            facts.Add(new TakeoverIntegrityFact("history.loss", "历史缺口窗口", "0 个", currentLoss is null ? "—" : $"{currentLoss.Windows} 个", TakeoverIntegrityKinds.Match));
        }

        if (b.SpoolApproxCount > 0 || b.SpoolBytes > 0)
        {
            var window = b.SpoolFrom is long sf && b.SpoolTo is long st ? $"，时间窗 {FmtTs(sf)} → {FmtTs(st)}" : "";
            var detail = $"接管时主机未回放历史暂存约 {b.SpoolApproxCount} 条（{b.SpoolBytes} 字节）{window}";
            facts.Add(new TakeoverIntegrityFact("history.spool", "未回放历史暂存", $"{b.SpoolApproxCount} 条 / {b.SpoolBytes} 字节", "—", TakeoverIntegrityKinds.Review, detail));
            diffs.Add(new TakeoverIntegrityDiff("history:spool", module, "接管时存在未回放的历史暂存", detail,
                b.SpoolApproxCount.ToString(CultureInfo.InvariantCulture), null, TakeoverIntegrityKinds.SeverityReview));
        }

        if (gap.From is long from)
        {
            var toText = gap.To is long to ? FmtTs(to) : "尚未首次写入（窗口仍开放）";
            var sources = gap.Sources.Length == 0 ? "—" : string.Join("、", gap.Sources.Select(SourceLabel));
            var detail = $"可能丢失的数据窗口：{FmtTs(from)} → {toText}；依据：{sources}"
                + (gap.LastHistorySyncTs is long lh ? $"；最后历史同步 {FmtTs(lh)}" : "")
                + (gap.LastRuntimeSyncTs is long lr ? $"；最后运行库同步 {FmtTs(lr)}" : "");
            facts.Add(new TakeoverIntegrityFact("history.gapWindow", "可能丢失的数据窗口", FmtTs(from), toText, TakeoverIntegrityKinds.Review, detail));
            diffs.Add(new TakeoverIntegrityDiff("history:gap", module, "接管后可能丢失的数据窗口", detail, FmtTs(from), toText, TakeoverIntegrityKinds.SeverityReview));
        }

        var summary = diffs.Count == 0
            ? $"历史同步位置与游标完整（{checks.Length} 个游标全部一致）"
            : $"历史游标 {matched}/{checks.Length} 完整，{diffs.Count} 项差异或窗口需人工核实";
        return Task.FromResult((new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs));
    }

    private static HistoryCursorBaseline SplitCursor(string key, long cursor)
    {
        var parts = key.Split('|');
        return parts.Length == 2
            ? new HistoryCursorBaseline(parts[0], parts[1], cursor, null, null, 0)
            : new HistoryCursorBaseline(key, "", cursor, null, null, 0, "同步游标键格式无效");
    }

    private static string LossItemsText(HistoryLossRef[] items)
    {
        if (items.Length == 0) return "";
        var top = items.Take(5).Select(x => $"[{x.Kind}] {FmtTs(x.From)}→{FmtTs(x.To)}" + (x.Count is long n ? $"（{n} 条）" : ""));
        return "；窗口：" + string.Join("；", top) + (items.Length > 5 ? $" 等 {items.Length} 个" : "");
    }

    private static string SourceLabel(string source) => source switch
    {
        "takeover-window" => "接管窗口（最后同步→接管）",
        "history-lag" => "历史复制落后",
        "history-loss" => "历史缺口日志",
        "history-spool" => "历史暂存未回放",
        "history-gap" => "接管窗口",
        _ => source
    };

    // ---- 报警 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckAlarmsAsync(AlarmBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleAlarms;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);

        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var active = await db.AlarmEvents.AsNoTracking().Where(x => x.EndTs == null)
            .Select(x => new { x.Id, x.AckTs, x.StartTs }).ToListAsync(ct).ConfigureAwait(false);
        var currentById = active.ToDictionary(x => x.Id);
        var baselineIds = b.Active.Select(x => x.Id).ToHashSet();
        var baselineIdArray = b.Active.Select(x => x.Id).ToArray();

        // 逐条核对接管时活动报警的存在性、活动状态与确认状态。
        var missing = 0;
        var endedCount = 0;
        var ackChanged = 0;
        if (baselineIdArray.Length > 0)
        {
            var tracked = await db.AlarmEvents.AsNoTracking().Where(x => baselineIdArray.Contains(x.Id))
                .Select(x => new { x.Id, x.EndTs, x.AckTs, x.EndReason, x.AckUser }).ToListAsync(ct).ConfigureAwait(false);
            var trackedById = tracked.ToDictionary(x => x.Id);
            foreach (var baseline in b.Active)
            {
                if (!trackedById.TryGetValue(baseline.Id, out var cur))
                {
                    missing++;
                    diffs.Add(new TakeoverIntegrityDiff($"alarms:missing:{baseline.Id}", module, "接管时活动报警记录丢失",
                        $"报警 #{baseline.Id} 接管时处于活动状态，当前记录已不存在。", "活动", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                    continue;
                }
                if (cur.EndTs is not null)
                {
                    endedCount++;
                    var ack = cur.AckTs is not null ? "已确认" : "未确认";
                    diffs.Add(new TakeoverIntegrityDiff($"alarms:ended:{baseline.Id}", module, "接管时活动报警已恢复/结束",
                        $"报警 #{baseline.Id} 接管时为活动状态，当前已结束（原因：{cur.EndReason ?? "未知"}，确认状态：{ack}）。若接管后工艺未恢复，请人工核对。",
                        "活动", $"已结束 {FmtTs(cur.EndTs)}", TakeoverIntegrityKinds.SeverityReview));
                    continue;
                }
                var curAcked = cur.AckTs is not null;
                if (baseline.Acked && !curAcked)
                {
                    ackChanged++;
                    diffs.Add(new TakeoverIntegrityDiff($"alarms:ack:{baseline.Id}", module, "活动报警确认状态回退",
                        $"报警 #{baseline.Id} 接管时为已确认，当前为未确认（确认状态丢失）。", "已确认", "未确认", TakeoverIntegrityKinds.SeverityDiff));
                }
                else if (!baseline.Acked && curAcked)
                {
                    ackChanged++;
                    diffs.Add(new TakeoverIntegrityDiff($"alarms:ack:{baseline.Id}", module, "活动报警在接管后被确认",
                        $"报警 #{baseline.Id} 接管时为未确认，当前已被 {cur.AckUser ?? "未知用户"} 确认（{FmtTs(cur.AckTs)}），请核对确认是否有效。",
                        "未确认", $"已确认 {FmtTs(cur.AckTs)}", TakeoverIntegrityKinds.SeverityReview));
                }
            }
        }

        var activeCount = active.Count;
        var unacked = active.Count(x => x.AckTs == null);
        var acked = activeCount - unacked;
        var newActive = active.Count(x => !baselineIds.Contains(x.Id));
        var activeStatus = activeCount < b.ActiveCount ? TakeoverIntegrityKinds.Diff
            : ackChanged > 0 || endedCount > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match;
        facts.Add(new TakeoverIntegrityFact("alarms.active", "活动报警（未确认 / 已确认）",
            $"{b.ActiveCount}（{b.ActiveUnacked} / {b.ActiveAcked}）", $"{activeCount}（{unacked} / {acked}）", activeStatus,
            newActive > 0 ? $"接管后新增活动报警 {newActive} 条" : null));
        facts.Add(new TakeoverIntegrityFact("alarms.ack", "活动报警确认状态",
            $"未确认 {b.ActiveUnacked} / 已确认 {b.ActiveAcked}", $"未确认 {unacked} / 已确认 {acked}",
            ackChanged > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match,
            endedCount > 0 ? $"接管时活动报警有 {endedCount} 条已结束" : null));
        if (b.Truncated)
            facts.Add(new TakeoverIntegrityFact("alarms.truncated", "逐条核对范围", $"共 {b.ActiveCount} 条，仅记录前 {b.Active.Length} 条", "—", TakeoverIntegrityKinds.Info,
                "接管时活动报警超过逐条记录上限，超出部分按数量对比核对"));

        var summary = diffs.Count == 0
            ? $"活动报警 {activeCount} 条，确认状态与接管时一致"
            : $"活动报警 {activeCount} 条，{diffs.Count} 项需人工核实（丢失 {missing}，结束 {endedCount}，确认状态变化 {ackChanged}）";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    // ---- 控制 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckControlAsync(ControlBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleControl;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);
        if (b.UnfinishedCount > b.Unfinished.Length || b.UnknownCount > b.Unknown.Length)
            facts.Add(new TakeoverIntegrityFact("control.truncated", "逐条核对范围",
                $"未完成 {b.UnfinishedCount} / 未知 {b.UnknownCount}", $"逐条记录 {b.Unfinished.Length} / {b.Unknown.Length}", TakeoverIntegrityKinds.Info,
                "接管时未完成或未知命令超过逐条记录上限，超出部分按数量对比核对"));

        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var trackedIds = b.Unfinished.Select(x => x.Id).Concat(b.Unknown.Select(x => x.Id)).Distinct().ToArray();
        var tracked = await db.LocalControlCommands.AsNoTracking().Where(x => trackedIds.Contains(x.Id))
            .Select(x => new { x.Id, x.State, x.DeviceId, x.TagId }).ToListAsync(ct).ConfigureAwait(false);
        var trackedById = tracked.ToDictionary(x => x.Id);
        var stateCounts = await db.LocalControlCommands.AsNoTracking().GroupBy(x => x.State)
            .Select(g => new { State = g.Key, Count = g.Count() }).ToListAsync(ct).ConfigureAwait(false);
        var unfinishedNow = stateCounts.Where(x => x.State is "Pending" or "Running").Sum(x => x.Count);
        var unknownNow = stateCounts.FirstOrDefault(x => x.State == "Unknown")?.Count ?? 0;

        // 1) 接管时的 Unknown 命令：必须保持 Unknown，直到人工核实；任何状态变化都是违反“不自动续跑/不重发”约束的差异。
        foreach (var unknown in b.Unknown)
        {
            if (!trackedById.TryGetValue(unknown.Id, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"control:unknown-missing:{unknown.Id}", module, "接管时结果未知的控制命令记录丢失",
                    $"命令 {unknown.Id}（设备 {unknown.DeviceId}，测点 {unknown.TagId}）接管时状态 Unknown，当前记录不存在。",
                    "Unknown", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            if (!string.Equals(cur.State, "Unknown", StringComparison.Ordinal))
            {
                diffs.Add(new TakeoverIntegrityDiff($"control:unknown-changed:{unknown.Id}", module, "结果未知的控制命令状态被改变",
                    $"命令 {unknown.Id}（设备 {unknown.DeviceId}，测点 {unknown.TagId}）接管时为 Unknown，当前为 {cur.State}；结果未知命令必须保持未知并人工核实，不得自动续跑或重发。",
                    "Unknown", cur.State, TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            diffs.Add(new TakeoverIntegrityDiff($"control:unknown:{unknown.Id}", module, "结果未知的控制命令需要人工核实",
                $"命令 {unknown.Id}（设备 {unknown.DeviceId}，测点 {unknown.TagId}）接管时结果未知，当前保持 Unknown，核对过程不会自动续跑或重发；请结合现场设备状态人工确认。",
                "Unknown", "Unknown", TakeoverIntegrityKinds.SeverityReview));
        }

        // 2) 接管时未完成的命令：允许按收口规则转为 Unknown（需人工核实），不允许丢失或自行完成。
        foreach (var unfinished in b.Unfinished)
        {
            if (!trackedById.TryGetValue(unfinished.Id, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"control:unfinished-missing:{unfinished.Id}", module, "接管时未完成的控制命令记录丢失",
                    $"命令 {unfinished.Id}（设备 {unfinished.DeviceId}，测点 {unfinished.TagId}）接管时为 {unfinished.State}，当前记录不存在。",
                    unfinished.State, "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            var key = $"control:unfinished:{unfinished.Id}";
            if (string.Equals(cur.State, "Unknown", StringComparison.Ordinal))
                diffs.Add(new TakeoverIntegrityDiff(key, module, "接管时未完成的控制命令已收口为结果未知",
                    $"命令 {unfinished.Id}（设备 {unfinished.DeviceId}，测点 {unfinished.TagId}）接管时为 {unfinished.State}，接管后标记为 Unknown，不会自动续跑或重发，请核对现场后人工确认。",
                    unfinished.State, cur.State, TakeoverIntegrityKinds.SeverityReview));
            else if (string.Equals(cur.State, "Completed", StringComparison.Ordinal))
                diffs.Add(new TakeoverIntegrityDiff(key, module, "接管时未完成的控制命令已完成",
                    $"命令 {unfinished.Id}（设备 {unfinished.DeviceId}，测点 {unfinished.TagId}）接管时为 {unfinished.State}，当前为 Completed；请核对是否因主备切换发生重复执行。",
                    unfinished.State, cur.State, TakeoverIntegrityKinds.SeverityReview));
            else
                diffs.Add(new TakeoverIntegrityDiff(key, module, "接管时未完成的控制命令仍未收口",
                    $"命令 {unfinished.Id}（设备 {unfinished.DeviceId}，测点 {unfinished.TagId}）接管时为 {unfinished.State}，当前仍为 {cur.State}，请核对设备状态并等待收口。",
                    unfinished.State, cur.State, TakeoverIntegrityKinds.SeverityReview));
        }

        // 3) 顺控运行：接管后按中断收口，不自动续跑；已中断的顺控继续列为待核实。
        var sequenceIds = b.RunningSequenceRuns.Select(x => x.Id).Concat(b.InterruptedSequenceRuns.Select(x => x.Id)).Distinct().ToArray();
        var sequences = await db.ControlSequenceRuns.AsNoTracking().Where(x => sequenceIds.Contains(x.Id))
            .Select(x => new { x.Id, x.SequenceName, x.Status, x.Message, x.EndedTs }).ToListAsync(ct).ConfigureAwait(false);
        var sequenceById = sequences.ToDictionary(x => x.Id);
        foreach (var run in b.RunningSequenceRuns)
        {
            if (!sequenceById.TryGetValue(run.Id, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence-missing:{run.Id}", module, "接管时运行中的顺控记录丢失",
                    $"顺控运行 #{run.Id}（{run.Name}）接管时状态 Running，当前记录不存在。", "Running", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
            }
            else if (cur.Status == ControlRunStatus.Running)
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence:{run.Id}", module, "接管时运行中的顺控仍未收口",
                    $"顺控运行 #{run.Id}（{run.Name}）接管时为 Running，当前仍为 Running，请核对现场并手动中止或收口；顺控不会自动续跑。",
                    "Running", "Running", TakeoverIntegrityKinds.SeverityReview));
            else if (cur.Message?.Contains("结果未知") == true || cur.Message?.Contains("顺控中断") == true)
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence:{run.Id}", module, "接管时运行中的顺控已按中断收口",
                    $"顺控运行 #{run.Id}（{run.Name}）接管时为 Running，接管后按中断收口为 {cur.Status}（{cur.Message}），不会自动续跑，请核对已执行步骤。",
                    "Running", cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
            else
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence:{run.Id}", module, "接管时运行中的顺控状态已变化",
                    $"顺控运行 #{run.Id}（{run.Name}）接管时为 Running，当前为 {cur.Status}（{cur.Message ?? "无说明"}），请核对执行结果。",
                    "Running", cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
        }
        foreach (var run in b.InterruptedSequenceRuns)
        {
            if (!sequenceById.ContainsKey(run.Id))
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence-missing:{run.Id}", module, "接管时已中断的顺控记录丢失",
                    $"顺控运行 #{run.Id}（{run.Name}）接管时已按中断收口，当前记录不存在。", "已中断", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
            else
                diffs.Add(new TakeoverIntegrityDiff($"control:sequence:{run.Id}", module, "接管时已中断的顺控待人工核实",
                    $"顺控运行 #{run.Id}（{run.Name}）接管前已按中断收口，不会自动续跑；请结合现场确认已执行步骤。",
                    "已中断", sequenceById[run.Id].Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
        }

        // 4) 未释放的点动租约：接管后必须人工确认，不能自动续期或重发。
        var momentaryNow = await db.MomentaryLeases.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        if (b.UnreleasedMomentary > 0)
            diffs.Add(new TakeoverIntegrityDiff("control:momentary", module, "接管时存在未释放的点动租约",
                $"接管时有 {b.UnreleasedMomentary} 个点动租约未释放（当前 {momentaryNow} 个），请核对设备是否仍处于点动输出状态。",
                b.UnreleasedMomentary.ToString(CultureInfo.InvariantCulture), momentaryNow.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityReview));

        facts.Add(new TakeoverIntegrityFact("control.unfinished", "未完成控制命令", b.UnfinishedCount.ToString(CultureInfo.InvariantCulture), unfinishedNow.ToString(CultureInfo.InvariantCulture),
            unfinishedNow == 0 ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Review));
        facts.Add(new TakeoverIntegrityFact("control.unknown", "结果未知控制命令", b.UnknownCount.ToString(CultureInfo.InvariantCulture), unknownNow.ToString(CultureInfo.InvariantCulture),
            unknownNow < b.UnknownCount ? TakeoverIntegrityKinds.Diff : unknownNow > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match,
            unknownNow > 0 ? "结果未知命令保持 Unknown，不自动续跑、不自动重发，需人工逐条核实" : null));
        facts.Add(new TakeoverIntegrityFact("control.sequences", "顺控中断", b.InterruptedSequences.ToString(CultureInfo.InvariantCulture),
            $"运行中 {b.RunningSequenceRuns.Length} → 当前 {sequenceById.Values.Count(x => x.Status == ControlRunStatus.Running)}", b.InterruptedSequences > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Info));
        facts.Add(new TakeoverIntegrityFact("control.momentary", "未释放点动租约", b.UnreleasedMomentary.ToString(CultureInfo.InvariantCulture), momentaryNow.ToString(CultureInfo.InvariantCulture),
            b.UnreleasedMomentary > 0 || momentaryNow > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match));

        var summary = diffs.Count == 0
            ? $"未完成命令 {unfinishedNow} 条、未知命令 {unknownNow} 条，与接管时状态一致"
            : $"未完成 {unfinishedNow} / 未知 {unknownNow} 条命令，{diffs.Count} 项需人工核实（不会自动续跑）";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    // ---- 配方 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckRecipesAsync(RecipeBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleRecipes;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);

        RecipeVersionRef[] current;
        await using (var config = await _config.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            current = await config.Recipes.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new RecipeVersionRef(x.Id, x.Name, x.CurrentVersion, x.PublishedVersion))
                .ToArrayAsync(ct).ConfigureAwait(false);
        }
        var currentById = current.ToDictionary(x => x.RecipeId);
        var baselineIds = b.Recipes.Select(x => x.RecipeId).ToHashSet();
        foreach (var baseline in b.Recipes)
        {
            if (!currentById.TryGetValue(baseline.RecipeId, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"recipes:missing:{baseline.RecipeId}", module, "配方记录丢失",
                    $"配方 #{baseline.RecipeId}（{baseline.Name}，当前版本 {baseline.CurrentVersion}）接管时存在，当前不存在。",
                    $"v{baseline.CurrentVersion}", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            if (cur.CurrentVersion < baseline.CurrentVersion)
            {
                diffs.Add(new TakeoverIntegrityDiff($"recipes:version:{baseline.RecipeId}", module, "配方当前版本回退",
                    $"配方 #{baseline.RecipeId}（{baseline.Name}）接管时当前版本 v{baseline.CurrentVersion}，当前 v{cur.CurrentVersion}。",
                    $"v{baseline.CurrentVersion}", $"v{cur.CurrentVersion}", TakeoverIntegrityKinds.SeverityDiff));
            }
            else if (baseline.PublishedVersion is not null && cur.PublishedVersion is null)
            {
                diffs.Add(new TakeoverIntegrityDiff($"recipes:published:{baseline.RecipeId}", module, "已发布配方版本丢失",
                    $"配方 #{baseline.RecipeId}（{baseline.Name}）接管时已发布 v{baseline.PublishedVersion}，当前没有已发布版本。",
                    $"发布 v{baseline.PublishedVersion}", "未发布", TakeoverIntegrityKinds.SeverityDiff));
            }
            else if (cur.CurrentVersion != baseline.CurrentVersion || cur.PublishedVersion != baseline.PublishedVersion || !string.Equals(cur.Name, baseline.Name, StringComparison.Ordinal))
            {
                diffs.Add(new TakeoverIntegrityDiff($"recipes:changed:{baseline.RecipeId}", module, "配方版本在接管后发生变化",
                    $"配方 #{baseline.RecipeId}（{baseline.Name}）接管时 当前 v{baseline.CurrentVersion} / 发布 {VersionText(baseline.PublishedVersion)}，当前 当前 v{cur.CurrentVersion} / 发布 {VersionText(cur.PublishedVersion)}（{cur.Name}）。请确认变更符合预期。",
                    $"v{baseline.CurrentVersion} / 发布 {VersionText(baseline.PublishedVersion)}", $"v{cur.CurrentVersion} / 发布 {VersionText(cur.PublishedVersion)}", TakeoverIntegrityKinds.SeverityReview));
            }
        }
        var newRecipes = current.Count(x => !baselineIds.Contains(x.RecipeId));
        var currentDigest = RecipeDigest(current);
        var digestSame = string.Equals(currentDigest, b.Digest, StringComparison.OrdinalIgnoreCase);
        facts.Add(new TakeoverIntegrityFact("recipes.count", "配方数量（已发布）", $"{b.RecipeCount}（{b.PublishedCount}）", $"{current.Length}（{current.Count(x => x.PublishedVersion != null)}）",
            current.Length < b.RecipeCount ? TakeoverIntegrityKinds.Diff : TakeoverIntegrityKinds.Match, newRecipes > 0 ? $"接管后新增配方 {newRecipes} 个" : null));
        facts.Add(new TakeoverIntegrityFact("recipes.digest", "配方版本摘要", ShortSha(b.Digest), ShortSha(currentDigest),
            digestSame ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Review, digestSame ? null : "配方集合/版本与接管时不同，请逐条核对"));

        await using var runtime = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var downloadIds = b.PendingDownloads.Select(x => x.Id).ToArray();
        var downloads = await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id))
            .Select(x => new { x.Id, x.RecipeName, x.Version, x.Status, x.Message }).ToListAsync(ct).ConfigureAwait(false);
        var downloadById = downloads.ToDictionary(x => x.Id);
        foreach (var pending in b.PendingDownloads)
        {
            if (!downloadById.TryGetValue(pending.Id, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"recipes:download-missing:{pending.Id}", module, "接管时下发中的配方记录丢失",
                    $"配方下发 #{pending.Id}（{pending.RecipeName} v{pending.Version}）接管时为 {(RecipeDownloadStatus)pending.Status}，当前记录不存在。",
                    ((RecipeDownloadStatus)pending.Status).ToString(), "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            var interrupted = cur.Message?.Contains("结果未知") == true || cur.Message?.Contains("配方下发中断") == true || cur.Message?.Contains("中断") == true;
            var prior = ((RecipeDownloadStatus)pending.Status).ToString();
            if (cur.Status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.PartiallyApplied or RecipeDownloadStatus.Aborted)
                diffs.Add(new TakeoverIntegrityDiff($"recipes:download:{pending.Id}", module, interrupted ? "接管时下发中的配方已按中断收口" : "接管时下发中的配方已失败/中止",
                    $"配方下发 #{pending.Id}（{pending.RecipeName} v{pending.Version}）接管时为 {prior}，当前 {cur.Status}（{cur.Message ?? "无说明"}），不会自动续发，请核对已写入参数。",
                    prior, cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
            else if (cur.Status is RecipeDownloadStatus.Running or RecipeDownloadStatus.Pending)
                diffs.Add(new TakeoverIntegrityDiff($"recipes:download:{pending.Id}", module, "接管时下发中的配方仍未收口",
                    $"配方下发 #{pending.Id}（{pending.RecipeName} v{pending.Version}）接管时为 {prior}，当前仍为 {cur.Status}，请核对下发进度；不会自动重发。",
                    prior, cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
            else if (cur.Status == RecipeDownloadStatus.Completed)
                diffs.Add(new TakeoverIntegrityDiff($"recipes:download:{pending.Id}", module, "接管时下发中的配方已完成",
                    $"配方下发 #{pending.Id}（{pending.RecipeName} v{pending.Version}）接管时为 {prior}，当前 Completed，请核对是否重复下发。",
                    prior, cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
        }
        var runningNow = await runtime.RecipeDownloads.AsNoTracking()
            .CountAsync(x => x.Status == RecipeDownloadStatus.Pending || x.Status == RecipeDownloadStatus.Running, ct).ConfigureAwait(false);
        facts.Add(new TakeoverIntegrityFact("recipes.downloads", "未完成配方下发", b.PendingDownloads.Length.ToString(CultureInfo.InvariantCulture), runningNow.ToString(CultureInfo.InvariantCulture),
            b.PendingDownloads.Length > 0 || runningNow > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match));

        var summary = diffs.Count == 0
            ? $"配方 {current.Length} 个，版本与接管时一致"
            : $"配方 {current.Length} 个，{diffs.Count} 项差异或待人工核实";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    private static string VersionText(int? version) => version is null ? "无" : "v" + version.Value.ToString(CultureInfo.InvariantCulture);

    // ---- 生产批次 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckBatchesAsync(BatchBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleBatches;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);

        await using var db = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var totalCount = await db.ProductionBatches.AsNoTracking().CountAsync(ct).ConfigureAwait(false);
        var good = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.GoodCount, ct).ConfigureAwait(false) ?? 0;
        var scrap = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.ScrapCount, ct).ConfigureAwait(false) ?? 0;
        var rework = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.ReworkCount, ct).ConfigureAwait(false) ?? 0;
        var pending = await db.ProductionBatches.AsNoTracking().SumAsync(x => (long?)x.PendingInspectionCount, ct).ConfigureAwait(false) ?? 0;

        var decreased = new List<string>();
        if (good < b.GoodTotal) decreased.Add($"合格 {b.GoodTotal}→{good}");
        if (scrap < b.ScrapTotal) decreased.Add($"报废 {b.ScrapTotal}→{scrap}");
        if (rework < b.ReworkTotal) decreased.Add($"返工 {b.ReworkTotal}→{rework}");
        if (pending < b.PendingInspectionTotal) decreased.Add($"待检 {b.PendingInspectionTotal}→{pending}");
        var oldQty = $"合格 {b.GoodTotal} / 报废 {b.ScrapTotal} / 返工 {b.ReworkTotal} / 待检 {b.PendingInspectionTotal}";
        var curQty = $"合格 {good} / 报废 {scrap} / 返工 {rework} / 待检 {pending}";
        facts.Add(new TakeoverIntegrityFact("batches.quantities", "生产数量合计", oldQty, curQty, decreased.Count == 0 ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));
        if (decreased.Count > 0)
            diffs.Add(new TakeoverIntegrityDiff("batches:quantity-total", module, "生产数量合计减少",
                $"生产数量合计较接管时减少：{string.Join("；", decreased)}。", oldQty, curQty, TakeoverIntegrityKinds.SeverityDiff));

        facts.Add(new TakeoverIntegrityFact("batches.count", "生产批次数", b.TotalCount.ToString(CultureInfo.InvariantCulture), totalCount.ToString(CultureInfo.InvariantCulture),
            totalCount < b.TotalCount ? TakeoverIntegrityKinds.Diff : TakeoverIntegrityKinds.Match,
            totalCount > b.TotalCount ? $"接管后新增批次 {totalCount - b.TotalCount} 个" : null));
        if (totalCount < b.TotalCount)
            diffs.Add(new TakeoverIntegrityDiff("batches:count", module, "生产批次记录减少",
                $"生产批次数由接管时 {b.TotalCount} 减少到 {totalCount}，可能有批次记录丢失。",
                b.TotalCount.ToString(CultureInfo.InvariantCulture), totalCount.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityDiff));

        var trackedIds = b.TrackedBatches.Select(x => x.Id).ToArray();
        var tracked = await db.ProductionBatches.AsNoTracking().Where(x => trackedIds.Contains(x.Id))
            .Select(x => new { x.Id, x.BatchNumber, x.Status, x.GoodCount, x.ScrapCount, x.ReworkCount, x.PendingInspectionCount, x.ReviewResolved, x.Message })
            .ToListAsync(ct).ConfigureAwait(false);
        var trackedById = tracked.ToDictionary(x => x.Id);
        var activeNow = 0;
        foreach (var baseline in b.TrackedBatches)
        {
            if (!trackedById.TryGetValue(baseline.Id, out var cur))
            {
                diffs.Add(new TakeoverIntegrityDiff($"batches:missing:{baseline.Id}", module, "接管时进行中/待确认的生产批次丢失",
                    $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为 {(ProductionBatchStatus)baseline.Status}，当前记录不存在。",
                    ((ProductionBatchStatus)baseline.Status).ToString(), "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            var baselineStatus = (ProductionBatchStatus)baseline.Status;
            if (baselineStatus is ProductionBatchStatus.Starting or ProductionBatchStatus.Running)
            {
                activeNow++;
                var curStatus = cur.Status;
                if (curStatus == ProductionBatchStatus.NeedsConfirmation)
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时进行中的批次已转入待确认",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为 {baselineStatus}，接管后转为待确认（{cur.Message ?? "不自动续跑"}），请人工确认批次数量与状态。",
                        baselineStatus.ToString(), curStatus.ToString(), TakeoverIntegrityKinds.SeverityReview));
                else if (curStatus is ProductionBatchStatus.Failed or ProductionBatchStatus.Aborted)
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时进行中的批次已中断收口",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为 {baselineStatus}，当前 {curStatus}（{cur.Message ?? "无说明"}），不会自动续跑，请核对数量。",
                        baselineStatus.ToString(), curStatus.ToString(), TakeoverIntegrityKinds.SeverityReview));
                else if (curStatus == baselineStatus)
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时进行中的批次仍未收口",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为 {baselineStatus}，当前仍为 {curStatus}，请核对现场并人工收口；不会自动续跑。",
                        baselineStatus.ToString(), curStatus.ToString(), TakeoverIntegrityKinds.SeverityReview));
                else
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时进行中的批次状态已变化",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为 {baselineStatus}，当前为 {curStatus}（{cur.Message ?? "无说明"}），请核对是否重复执行或数量异常。",
                        baselineStatus.ToString(), curStatus.ToString(), TakeoverIntegrityKinds.SeverityReview));
            }
            else if (baselineStatus == ProductionBatchStatus.NeedsConfirmation)
            {
                if (cur.Status == ProductionBatchStatus.NeedsConfirmation && !cur.ReviewResolved)
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时待确认的生产批次仍待人工复核",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为待确认（未复核），当前仍待确认，请完成人工复核。",
                        "NeedsConfirmation", cur.ReviewResolved ? "NeedsConfirmation（已复核）" : "NeedsConfirmation", TakeoverIntegrityKinds.SeverityReview));
                else if (cur.ReviewResolved)
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时待确认的生产批次已人工复核",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为待确认，当前状态 {cur.Status}（已复核），请核对复核结论是否完整。",
                        "NeedsConfirmation", cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
                else
                    diffs.Add(new TakeoverIntegrityDiff($"batches:status:{baseline.Id}", module, "接管时待确认的生产批次状态已变化",
                        $"批次 #{baseline.Id}（{baseline.BatchNumber}）接管时为待确认，当前为 {cur.Status}，请核对复核与数量记录。",
                        "NeedsConfirmation", cur.Status.ToString(), TakeoverIntegrityKinds.SeverityReview));
            }

            if (cur.GoodCount < baseline.Good || cur.ScrapCount < baseline.Scrap || cur.ReworkCount < baseline.Rework || cur.PendingInspectionCount < baseline.PendingInspection)
                diffs.Add(new TakeoverIntegrityDiff($"batches:quantity:{baseline.Id}", module, "生产批次数量减少",
                    $"批次 #{baseline.Id}（{baseline.BatchNumber}）数量较接管时减少：合格 {baseline.Good}→{cur.GoodCount}，报废 {baseline.Scrap}→{cur.ScrapCount}，返工 {baseline.Rework}→{cur.ReworkCount}，待检 {baseline.PendingInspection}→{cur.PendingInspectionCount}。",
                    $"合格 {baseline.Good} / 报废 {baseline.Scrap} / 返工 {baseline.Rework} / 待检 {baseline.PendingInspection}",
                    $"合格 {cur.GoodCount} / 报废 {cur.ScrapCount} / 返工 {cur.ReworkCount} / 待检 {cur.PendingInspectionCount}",
                    TakeoverIntegrityKinds.SeverityDiff));
        }
        facts.Add(new TakeoverIntegrityFact("batches.tracked", "进行中/待确认批次", b.TrackedBatches.Length.ToString(CultureInfo.InvariantCulture), activeNow.ToString(CultureInfo.InvariantCulture),
            b.TrackedBatches.Length > 0 ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match));

        var summary = diffs.Count == 0
            ? $"共 {totalCount} 个批次，数量与状态和接管时一致"
            : $"共 {totalCount} 个批次，{diffs.Count} 项差异或待人工核实";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    // ---- 网关 ----

    private async Task<(TakeoverIntegrityModule, List<TakeoverIntegrityDiff>)> CheckGatewaysAsync(GatewayBaseline? b, CancellationToken ct)
    {
        var module = TakeoverIntegrityKinds.ModuleGateways;
        var facts = new List<TakeoverIntegrityFact>();
        var diffs = new List<TakeoverIntegrityDiff>();
        if (b is null) return MissingBaseline(module, facts);

        GatewayRef[] gateways;
        await using (var config = await _config.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            gateways = await config.Gateways.AsNoTracking().Select(x => new GatewayRef(x.Id, x.Name)).ToArrayAsync(ct).ConfigureAwait(false);
        }
        var gatewayById = gateways.ToDictionary(x => x.Id);
        foreach (var baseline in b.Gateways)
        {
            if (!gatewayById.ContainsKey(baseline.Id))
                diffs.Add(new TakeoverIntegrityDiff($"gateways:missing:{baseline.Id}", module, "网关配置记录丢失",
                    $"网关 #{baseline.Id}（{baseline.Name}）接管时存在，当前配置中不存在。", "存在", "记录缺失", TakeoverIntegrityKinds.SeverityDiff));
        }
        var newGateways = gateways.Count(x => b.Gateways.All(g => g.Id != x.Id));

        await using var runtime = await _runtime.CreateDbContextAsync(ct).ConfigureAwait(false);
        var streams = await runtime.GatewayStreams.AsNoTracking()
            .Select(x => new GatewayStreamRef(x.GatewayId, x.StreamId, x.ReceivedThrough, x.ProcessedThrough))
            .ToListAsync(ct).ConfigureAwait(false);
        var streamCount = 0;
        foreach (var baseline in b.Streams)
        {
            streamCount++;
            var cur = streams.FirstOrDefault(x => x.GatewayId == baseline.GatewayId && x.StreamId == baseline.StreamId);
            var keyBase = $"gateways:stream:{baseline.GatewayId}:{baseline.StreamId}";
            var baselineText = $"流 {baseline.StreamId.ToString()[..8]} 接收 {baseline.ReceivedThrough} / 确认 {baseline.ProcessedThrough}";
            if (cur is null)
            {
                var other = streams.Where(x => x.GatewayId == baseline.GatewayId).OrderByDescending(x => x.ProcessedThrough).FirstOrDefault();
                if (other is not null)
                    diffs.Add(new TakeoverIntegrityDiff(keyBase, module, "网关数据流已更换",
                        $"网关 #{baseline.GatewayId} 接管时的数据流 {baseline.StreamId}（最后确认序号 {baseline.ProcessedThrough}）不存在；当前为流 {other.StreamId}（最后确认序号 {other.ProcessedThrough}），通常由网关重连产生，请核对序号是否衔接。",
                        baselineText, $"流 {other.StreamId.ToString()[..8]} 接收 {other.ReceivedThrough} / 确认 {other.ProcessedThrough}", TakeoverIntegrityKinds.SeverityReview));
                else
                    diffs.Add(new TakeoverIntegrityDiff(keyBase, module, "网关数据流缺失",
                        $"网关 #{baseline.GatewayId} 接管时的数据流 {baseline.StreamId}（最后确认序号 {baseline.ProcessedThrough}）不存在，且没有替代数据流。",
                        baselineText, "缺失", TakeoverIntegrityKinds.SeverityDiff));
                continue;
            }
            if (cur.ProcessedThrough < baseline.ProcessedThrough)
                diffs.Add(new TakeoverIntegrityDiff($"{keyBase}:seq", module, "网关最后确认序号回退",
                    $"网关 #{baseline.GatewayId} 数据流 {baseline.StreamId} 最后确认序号由 {baseline.ProcessedThrough} 回退到 {cur.ProcessedThrough}，可能存在未处理数据丢失或重复确认。",
                    baseline.ProcessedThrough.ToString(CultureInfo.InvariantCulture), cur.ProcessedThrough.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityDiff));
            if (cur.ReceivedThrough < baseline.ReceivedThrough)
                diffs.Add(new TakeoverIntegrityDiff($"{keyBase}:recv", module, "网关已接收序号回退",
                    $"网关 #{baseline.GatewayId} 数据流 {baseline.StreamId} 已接收序号由 {baseline.ReceivedThrough} 回退到 {cur.ReceivedThrough}。",
                    baseline.ReceivedThrough.ToString(CultureInfo.InvariantCulture), cur.ReceivedThrough.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityDiff));
            var ok = cur.ProcessedThrough >= baseline.ProcessedThrough && cur.ReceivedThrough >= baseline.ReceivedThrough;
            facts.Add(new TakeoverIntegrityFact($"gateways.stream.{baseline.GatewayId}", $"网关 #{baseline.GatewayId} 数据流 / 最后确认序号", baselineText,
                $"流 {cur.StreamId.ToString()[..8]} 接收 {cur.ReceivedThrough} / 确认 {cur.ProcessedThrough}", ok ? TakeoverIntegrityKinds.Match : TakeoverIntegrityKinds.Diff));
        }
        if (b.Streams.Length == 0)
            facts.Add(new TakeoverIntegrityFact("gateways.streams", "网关数据流", "接管时无数据流记录", $"{streams.Count} 条", TakeoverIntegrityKinds.Info));

        var inboxPending = await runtime.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs == null, ct).ConfigureAwait(false);
        var inboxDead = await runtime.GatewayInbox.AsNoTracking().CountAsync(x => x.DeadLetteredTs != null, ct).ConfigureAwait(false);
        facts.Add(new TakeoverIntegrityFact("gateways.inbox", "网关收件箱（待处理 / 死信）",
            $"{b.InboxPending} / {b.InboxDeadLettered}", $"{inboxPending} / {inboxDead}",
            inboxDead > b.InboxDeadLettered ? TakeoverIntegrityKinds.Review : TakeoverIntegrityKinds.Match));
        if (inboxDead > b.InboxDeadLettered)
            diffs.Add(new TakeoverIntegrityDiff("gateways:inbox-dead", module, "网关收件箱新增死信",
                $"网关收件箱死信由接管时 {b.InboxDeadLettered} 条增加到 {inboxDead} 条，请核对这些批次的数据是否丢失。",
                b.InboxDeadLettered.ToString(CultureInfo.InvariantCulture), inboxDead.ToString(CultureInfo.InvariantCulture), TakeoverIntegrityKinds.SeverityReview));
        facts.Add(new TakeoverIntegrityFact("gateways.count", "网关数量", b.GatewayCount.ToString(CultureInfo.InvariantCulture), gateways.Length.ToString(CultureInfo.InvariantCulture),
            gateways.Length < b.GatewayCount ? TakeoverIntegrityKinds.Diff : TakeoverIntegrityKinds.Match,
            newGateways > 0 ? $"接管后新增网关 {newGateways} 个" : null));

        var summary = diffs.Count == 0
            ? $"{streamCount} 条数据流最后确认序号未回退，收件箱与接管时一致"
            : $"{streamCount} 条数据流，{diffs.Count} 项差异或待人工核实";
        return (new TakeoverIntegrityModule(module, ModuleStatus(facts, diffs), summary, facts.ToArray()), diffs);
    }

    // ------------------------------------------------------------------ 工具

    private TakeoverIntegrityGap ResolveGap(TakeoverIntegrityReport report, TakeoverIntegrityBaseline baseline)
    {
        var takeover = _takeovers?.Find(report.TakeoverId);
        if (takeover is not null) return BuildGap(takeover, baseline);
        return new TakeoverIntegrityGap(
            baseline.History?.GapFromTs ?? report.Gap?.From,
            report.Gap?.To,
            baseline.History is { LastSyncTs: > 0 } h ? h.LastSyncTs : report.Gap?.LastHistorySyncTs,
            report.Gap?.LastRuntimeSyncTs,
            report.Gap?.Open ?? true,
            report.Gap?.Sources ?? []);
    }

    private static TakeoverIntegrityGap BuildGap(HaTakeoverRecord takeover, TakeoverIntegrityBaseline baseline)
    {
        var history = baseline.History;
        var sources = new List<string>();
        if (takeover.GapFromTs is not null) sources.Add("takeover-window");
        if (history is not null)
        {
            if (history.RowsBehind > 0) sources.Add("history-lag");
            if (history.LossWindows > 0) sources.Add("history-loss");
            if (history.SpoolApproxCount > 0 || history.SpoolBytes > 0) sources.Add("history-spool");
        }
        var from = takeover.GapFromTs ?? history?.GapFromTs;
        var lastHistory = takeover.LastHistorySyncTs > 0 ? takeover.LastHistorySyncTs : history is { LastSyncTs: > 0 } ? history.LastSyncTs : (long?)null;
        var lastRuntime = takeover.LastRuntimeSyncTs > 0 ? takeover.LastRuntimeSyncTs : (long?)null;
        return new TakeoverIntegrityGap(from, takeover.GapToTs, lastHistory, lastRuntime, takeover.GapToTs is null, sources.ToArray());
    }

    private static string RecipeDigest(IEnumerable<RecipeVersionRef> recipes)
    {
        var text = string.Join("\n", recipes.OrderBy(r => r.RecipeId).Select(r =>
            FormattableString.Invariant($"{r.RecipeId}|{r.Name}|{r.CurrentVersion}|{(r.PublishedVersion is int v ? v.ToString(CultureInfo.InvariantCulture) : "")}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string BuildSummary(IReadOnlyList<TakeoverIntegrityModule> modules, IReadOnlyList<TakeoverIntegrityDiff> diffs)
    {
        var matched = modules.Count(m => m.Status == TakeoverIntegrityKinds.Match);
        var diffCount = diffs.Count(d => d.Severity == TakeoverIntegrityKinds.SeverityDiff);
        var reviewCount = diffs.Count(d => d.Severity == TakeoverIntegrityKinds.SeverityReview);
        return $"{modules.Count} 个模块：{matched} 个一致，{diffCount} 项差异，{reviewCount} 项待人工核实";
    }

    private static string FmtTs(long? ts) => ts is long value && value > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(value).ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        : "—";

    private static string ShortSha(string? sha)
    {
        if (string.IsNullOrEmpty(sha)) return "—";
        return sha.Length <= 12 ? sha : sha[..12] + "…";
    }
}