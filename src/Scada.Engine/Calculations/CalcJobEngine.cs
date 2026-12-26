using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Observability;
using Scada.Core.Replay;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Calculations;

// 脚本写现场测点的出口：必须以任务的执行身份复核 Control 权限，并经控制命令服务下发与审计。
public interface ICalcTagWriter
{
    Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct);
    // 核对执行身份：用户存在且启用，并对全部可写测点有 Control；返回问题描述，正常返回 null。
    Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct);
}

public sealed record CalcWriteResult(bool Success, string? Error = null, GatewayCommandOutcome? Outcome = null);

// 授权功能位由服务端实现。未注册时视为允许，测试和未接许可证的宿主保持原行为。
public interface ICSharpScriptLicense
{
    bool AllowsCSharp { get; }
}

public sealed class ControlledCalcTagWriter(AccessModelProvider access, ControlCommandService commands, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory) : ICalcTagWriter
{
    public async Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct)
    {
        if (job.RunAsUserId is not int userId) return "任务没有执行身份";
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            var user = await db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.Enabled }).SingleOrDefaultAsync(ct);
            if (user is null) return $"执行身份 {job.RunAsUserName} 已被删除";
            if (!user.Enabled) return $"执行身份 {job.RunAsUserName} 已停用";
        }
        var context = await access.ForUserAsync(userId, ct);
        if (job.Kind == CalcJobKind.CSharp && !context.HasGlobal(Permission.Configure)) return "C# 脚本作者已不再拥有全局配置权限。";
        var hidden = CalcScript.ParseIds(job.ReadTags).Where(id => !context.CanTag(Permission.View, id)).ToArray();
        if (hidden.Length > 0) return $"脚本作者无法查看输入测点：{string.Join(",", hidden)}";
        var denied = writeTags.Where(id => !context.CanTag(Permission.Control, id)).ToArray();
        return denied.Length == 0 ? null : $"执行身份 {job.RunAsUserName} 对测点 {string.Join(",", denied.Select(x => "#" + x))} 已无控制权限";
    }

    public async Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct)
    {
        var who = $"{job.RunAsUserName}（计算任务 {job.Name}）";
        string? denied = null;
        if (job.RunAsUserId is not int userId) denied = "任务没有执行身份";
        else if (!(await access.ForUserAsync(userId, ct)).CanTag(Permission.Control, tagId)) denied = "执行身份无该测点区域的控制权限";
        if (denied is not null)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = job.RunAsUserId, UserName = who, TagId = tagId, Ts = ScadaTime.NowMs(), Action = $"计算任务写测点 #{tagId}",
                NewValue = value.ToString(System.Globalization.CultureInfo.InvariantCulture), Result = "拒绝：" + denied, TargetType = "CalcJob", TargetId = job.Id.ToString()
            });
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
            return new(false, denied, GatewayCommandOutcome.NotSent);
        }
        var result = await commands.ExecuteAsync(tagId, value, job.RunAsUserId, who, ct, commandId);
        return new(result.Success, result.Message, result.Outcome);
    }
}

public sealed record CalcJobStatus(int JobId, IReadOnlyDictionary<string, double> Values, string PeriodKey, long PeriodStartTs, long? LastRunTs, string? LastError, string? LastEvent, long? LastScriptSteps, double? LastScriptMs, bool IsRunning = false, IReadOnlyDictionary<int, PendingScriptWrite>? PendingWrites = null,
    long? LastGoodInputTs = null, double HoldSec = 0, double ZeroSec = 0, double SkipSec = 0,
    long ScriptRevision = 0, long? PublicationId = null, string? LastTerminationReason = null,
    string? PolicyVersion = null, string? ExecutorVersion = null, string? LibraryVersions = null,
    ScriptTaskState TaskState = ScriptTaskState.Idle, string? ErrorCode = null, string? CorrelationId = null)
{
    // 本周期累计量是否含估算（保持/按零）或跳过成分：列表与报表据此标注“含估算/跳过”。
    public bool ContainsEstimate => HoldSec > 0 || ZeroSec > 0 || SkipSec > 0;
}

// 计算任务引擎：按周期采样输入、积分/累计、周期复位留快照、定期落盘以便断电续算，并执行受限脚本。
public sealed class CalcJobEngine(
    IDbContextFactory<ConfigDbContext> factory,
    IConfigSnapshot configuration,
    IRealtimeCache cache,
    IRealtimeBus bus,
    ICalcTagWriter writer,
    IOptions<ScadaSettings> options,
    ILogger<CalcJobEngine> logger,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    INodeRole? role = null,
    ICSharpScriptRunner? csharp = null,
    IHistoryStore? history = null,
    ICSharpScriptLicense? license = null,
    CalculationExplanationStore? explanations = null,
    IFactoryCalendar? calendar = null,
    IReplayEventSink? replaySink = null,
    IOptions<CSharpScriptOptions>? scriptOptions = null) : BackgroundService, IHealthContributor
{
    private sealed record PublicationSecuritySnapshot(
        long Id, int JobId, long Revision, string ReadTags, string WriteTags, string Libraries,
        string LibraryVersions, string ScriptHash, string LibraryHash, string Signature,
        string SigningKeyId, string ApprovalStatus, string Approver, long? ApprovedTs);

    private sealed class Running
    {
        public required CalcJob Job;
        public JobRuntimeState State = new();
        public CalcScript? Script;
        public IReadOnlyList<TouPeriod> Tou = [];
        public Dictionary<string, int> Outputs = new();
  // 每个输出测点单调递增的样本序号（只在 gate 内访问）。
  public readonly Dictionary<int, long> Sequences = new();
  // 本运行实例的来源代次：任务重新加载为新的运行实例后递增，旧实例的迟到值不会覆盖当前值。
  public long Generation = SourceGeneration.Next();
        public Dictionary<string, int> TagNames = new(StringComparer.Ordinal);
        public long StartupGeneration = -1;
        public long StartupRevision = -1;
        public double? InvokeArgument;
        public long Due;
        public long? LastRunTs;
        public string? Error;
        public bool Dirty;
        public long? Steps; public double? Ms;
        public string? IdentityProblem; public long IdentityCheckedTs;
        public long? PublicationId;
        public string LibraryVersions = "";
        public string? LastTerminationReason;
        public string? LastPolicyVersion;
        public string? LastExecutorVersion;
        public ScriptTaskState TaskState = ScriptTaskState.Idle;
        public string? ErrorCode;
        public string? CorrelationId;
        // 快速路径在 gate 外读它判断"是否正在执行"，必须走 Volatile，否则可能读到陈旧引用
        // （陈旧 null 只会多走一次 gate，陈旧引用会漏跑一拍）。
        private Task? _execution;
        public Task? Execution { get => Volatile.Read(ref _execution); set => Volatile.Write(ref _execution, value); }
        public string? StateProblem;
        public PublicationSecuritySnapshot? PublicationSecurity;
        public string? ScriptHash;
        public string? InputDigest;
        public string? OutputDigest;
        public string? ApprovalStatus;
        public bool SignatureVerified;
    }

    private readonly CSharpScriptOptions? _scriptOptions = scriptOptions?.Value ?? (csharp as CSharpScriptHost)?.ScriptOptions;
    private readonly string[] _scriptVerificationKeys = BuildScriptVerificationKeys(
        scriptOptions?.Value ?? (csharp as CSharpScriptHost)?.ScriptOptions);
    public bool RequiresSignedExecution => _scriptOptions?.RequireScriptSignature == true;

    private static string[] BuildScriptVerificationKeys(CSharpScriptOptions? options)
    {
        var keys = new List<string>(options?.ScriptTrustedPublicKeys?.Where(key => !string.IsNullOrWhiteSpace(key)) ?? []);
        if (!string.IsNullOrWhiteSpace(options?.ScriptSigningPrivateKeyPath))
        {
            try { keys.Add(ScriptPublicationSignature.PublicKeyFromPrivate(File.ReadAllText(options.ScriptSigningPrivateKeyPath))); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Security.Cryptography.CryptographicException or ArgumentException) { }
        }
        return keys.Distinct(StringComparer.Ordinal).ToArray();
    }

    public void ProtectPublication(CalcJobPublication row, int jobId)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ScriptHash = ScriptAuditDigest.HashText(row.Script);
        row.LibraryHash = ScriptAuditDigest.HashText(row.LibrarySource);
        row.ApprovalStatus = string.IsNullOrWhiteSpace(row.Approver) || row.ApprovedTs is null
            ? ScriptPublicationSignature.ApprovalStatusPending
            : ScriptPublicationSignature.ApprovalStatusApproved;
        if (row.ApprovalStatus != ScriptPublicationSignature.ApprovalStatusApproved) return;
        var keyPath = _scriptOptions?.ScriptSigningPrivateKeyPath;
        if (string.IsNullOrWhiteSpace(keyPath))
        {
            if (RequiresSignedExecution)
                throw new CSharpScriptException("config", "已要求脚本签名，但未配置 ScriptSigningPrivateKeyPath。");
            return;
        }
        string privateKey;
        try { privateKey = File.ReadAllText(keyPath); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CSharpScriptException("config", "无法读取脚本签名私钥：" + exception.Message);
        }
        var manifest = new ScriptPublicationManifest(jobId, row.Revision, row.ScriptHash, row.LibraryHash,
            row.ReadTags, row.WriteTags, row.Libraries, row.LibraryVersions, row.Approver, row.ApprovedTs ?? 0);
        try { row.Signature = ScriptPublicationSignature.Sign(manifest, privateKey); }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or ArgumentException or FormatException)
        {
            throw new CSharpScriptException("config", "脚本签名失败：" + exception.Message);
        }
        row.SigningKeyId = string.IsNullOrWhiteSpace(_scriptOptions?.ScriptSigningKeyId)
            ? ScriptPublicationSignature.DefaultSigningKeyId : _scriptOptions!.ScriptSigningKeyId;
    }

    private bool VerifyPublication(CalcJob job, PublicationSecuritySnapshot? publication)
    {
        if (publication is null || publication.JobId != job.Id || publication.Revision != job.PublishedRevision
            || publication.ScriptHash.Length == 0 || publication.LibraryHash.Length == 0) return false;
        if (!string.Equals(ScriptAuditDigest.HashText(job.PublishedScript), publication.ScriptHash, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(ScriptAuditDigest.HashText(job.PublishedLibrarySource), publication.LibraryHash, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(job.PublishedReadTags, publication.ReadTags, StringComparison.Ordinal)
            || !string.Equals(job.PublishedWriteTags, publication.WriteTags, StringComparison.Ordinal)
            || !string.Equals(job.PublishedLibraries, publication.Libraries, StringComparison.Ordinal)) return false;
        if (!RequiresSignedExecution) return true;
        if (!string.Equals(publication.ApprovalStatus, ScriptPublicationSignature.ApprovalStatusApproved, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(publication.Approver) || publication.ApprovedTs is null or <= 0
            || string.IsNullOrWhiteSpace(publication.Signature)) return false;
        var manifest = new ScriptPublicationManifest(publication.JobId, publication.Revision,
            publication.ScriptHash, publication.LibraryHash, publication.ReadTags, publication.WriteTags,
            publication.Libraries, publication.LibraryVersions, publication.Approver, publication.ApprovedTs ?? 0);
        return ScriptPublicationSignature.Verify(manifest, publication.Signature, _scriptVerificationKeys);
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, Running> _jobs = new();
    // _jobs 只在本类里维护，但 tick 的"空转快速路径"要在 gate 外遍历它。
    // 直接遍历 _jobs.Values 会与 HTTP 线程（InvokeAsync/ResetAsync）持锁调用 LoadAsync 时的增删并发，
    // 触发 Collection was modified。这里改为在 gate 内发布不可变快照：遍历永远看到一致的集合。
    private volatile Running[] _view = [];
    // 区域测点集合只依赖配置库，与实时数据无关；每 tick 重算会变成全表扫描。
    // 执行线程（gate 外）与调度线程都会访问，用并发字典；版本不匹配时重复算一次是幂等的。
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (long Version, List<int> Ids)> _areaTags = new();
    private int _configVersion = -1;
    private volatile bool _reload = true;
    private long _lastPersist;

    private long _reloadRequests;
    public long ReloadRequestCount => Interlocked.Read(ref _reloadRequests);
    public void RequestReload() { Interlocked.Increment(ref _reloadRequests); _reload = true; }

    // 执行身份失效（用户删除/停用/权限收回）的脚本任务：作为系统诊断告警出现在 /health 与诊断包中。
    private volatile IReadOnlyList<string> _warnings = [];
    public IReadOnlyList<string> Warnings() => _warnings;
    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() =>
        _warnings.Select(message => new SystemWarning("calc_job_identity", message));
    private void UpdateWarnings() => _warnings = _jobs.Values.Where(x => x.Job.Enabled && x.IdentityProblem is not null)
        .Select(x => $"计算任务「{x.Job.Name}」无法写测点：{x.IdentityProblem}；请由有控制权限的人员重新保存任务").ToList();

    private TimeZoneInfo Zone => ResolveZone(options.Value.ShiftTimeZone);
    public static TimeZoneInfo ResolveZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Local;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception) { return TimeZoneInfo.Local; }
    }

    public async Task<IReadOnlyList<CalcJobStatus>> StatusAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return _jobs.Values.Select(r => new CalcJobStatus(r.Job.Id, new Dictionary<string, double>(r.State.Values), r.State.PeriodKey, r.State.PeriodStartTs, r.LastRunTs, r.Error, r.State.LastEvent, r.Steps, r.Ms, r.Execution is not null, new Dictionary<int, PendingScriptWrite>(r.State.PendingWrites),
                r.State.LastGoodInputTs, r.State.PeriodHoldSec, r.State.PeriodZeroSec, r.State.PeriodSkipSec,
                r.Job.PublishedRevision, r.PublicationId, r.LastTerminationReason, r.LastPolicyVersion, r.LastExecutorVersion, r.LibraryVersions,
                r.TaskState, r.ErrorCode, r.CorrelationId)).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task TickAsync(long now, CancellationToken ct = default)
    {
        // 空转快速路径：没有到期任务时不进 gate，避免每 50 毫秒与用户操作（复位/确认/维护）抢锁。
        // 需要重载时不能走这条路——首次启动 _jobs 还是空的，会被误判成"没有到期任务"而永远不加载。
        // 遍历的是 _view 快照而不是 _jobs.Values：后者会被持锁的 LoadAsync 并发增删。
        var hasDue = false;
        foreach (var candidate in _view)
        {
            if (candidate.Job.Enabled && Volatile.Read(ref candidate.Due) <= now && candidate.Execution is null) { hasDue = true; break; }
        }

        if (!hasDue && !_reload && configuration.Version == _configVersion)
        {
            if (now - Volatile.Read(ref _lastPersist) < Math.Max(1, options.Value.CalcStatePersistSec) * 1000L) return;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_reload || configuration.Version != _configVersion) await LoadAsync(ct);
            foreach (var running in _jobs.Values)
            {
                if (!running.Job.Enabled || running.Due > now) continue;
                if (running.Execution is not null) continue;
                // 周期按累加推进而不是"当前时刻 + 周期"：tick 与任务执行耗时都不为零，
                // 用 now + IntervalMs 会让实际周期变成 IntervalMs + 执行时间，200 毫秒的任务实测约 400 毫秒。
                // 落后超过两个周期时重新对齐，不做追赶——积压的任务不该在恢复瞬间连跑多次。
                var interval = Math.Max(200, running.Job.IntervalMs);
                running.Due = running.Due <= 0 || running.Due <= now - interval * 2 ? now + interval : running.Due + interval;
                if (running.Job.Kind == CalcJobKind.CSharp && license?.AllowsCSharp == false) { running.Error = "授权未包含 C# 脚本"; continue; }
                if (running.Error == "脚本尚未发布") continue;
                if (!await TriggerReadyAsync(running, now, ct)) continue;
                running.InvokeArgument = null;
                // 所有到期任务都在 gate 外执行：脚本、C# 和周期任务里的设备写回都可能耗时数秒，
                // 不能把采集周期调度和 Status/复位操作一起堵在全局锁后面。
                // 状态在副本上推进，完成后回到 gate 内合并（与 C# 任务同一机制）。
                running.Execution = RunDetachedAsync(running, now, ct);
            }
            if (now - _lastPersist >= Math.Max(1, options.Value.CalcStatePersistSec) * 1000L) await PersistAsync(now, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        _reload = false; _configVersion = configuration.Version;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var jobs = await db.CalcJobs.AsNoTracking().ToListAsync(ct);
        var states = await runtime.CalcJobStates.AsNoTracking().ToDictionaryAsync(x => x.JobId, ct);
        var outputs = await db.Tags.AsNoTracking().Where(x => x.Kind == TagKind.Derived && x.JobId != null)
            .Select(x => new { x.Id, JobId = x.JobId!.Value, x.JobOutput }).ToListAsync(ct);
        var catalog = await ScriptCatalogAsync(db, ct);
        var publicationRows = await db.CalcJobPublications.AsNoTracking()
            .Select(x => new
            {
                x.Id, x.JobId, x.Revision, x.ReadTags, x.WriteTags, x.Libraries, x.LibraryVersions,
                x.ScriptHash, x.LibraryHash, x.Signature, x.SigningKeyId, x.ApprovalStatus, x.Approver, x.ApprovedTs
            }).ToListAsync(ct);
        var publications = publicationRows.Select(x => new PublicationSecuritySnapshot(
            x.Id, x.JobId, x.Revision, x.ReadTags, x.WriteTags, x.Libraries, x.LibraryVersions,
            x.ScriptHash, x.LibraryHash, x.Signature, x.SigningKeyId, x.ApprovalStatus, x.Approver, x.ApprovedTs)).ToList();
        foreach (var removed in _jobs.Keys.Where(id => jobs.All(j => j.Id != id)).ToList())
            if (_jobs[removed].Execution is not null) _reload = true;
            else { _jobs.Remove(removed); _areaTags.TryRemove(removed, out _); }
        UpdateWarnings();
        foreach (var job in jobs)
        {
            if (_jobs.TryGetValue(job.Id, out var executing) && executing.Execution is not null) { _reload = true; continue; }
            var isNew = !_jobs.TryGetValue(job.Id, out var running);
            ScriptTaskState? restoredState = null;
            string? restoredError = null;
            if (isNew)
            {
                running = new Running { Job = job };
                if (states.TryGetValue(job.Id, out var saved))
                {
                    try { running.State = JsonSerializer.Deserialize<JobRuntimeState>(saved.StateJson) ?? new(); }
                    catch (JsonException ex)
                    {
                        if (job.IsScript) running.StateProblem = "脚本状态已损坏，恢复其持久化状态后再允许控制写入。";
                        logger.LogWarning(ex, "计算任务 {Job} 的持久化状态损坏", job.Name);
                    }
                    // 断电期间的时长不能当作运行/积分区间：清除上次采样时刻，下一次采样重新起算。
                    running.State.LastTs = null; running.State.LastValue = null;
                    if (running.State.LastRunning == true) running.State.LastRunning = null;
                    running.LastTerminationReason = saved.LastTerminationReason;
                    running.ErrorCode = saved.ErrorCode;
                    running.CorrelationId = saved.CorrelationId;
                    restoredError = saved.LastError;
                    if (!string.IsNullOrWhiteSpace(saved.TaskState) && Enum.TryParse<ScriptTaskState>(saved.TaskState, true, out var parsed))
                        restoredState = parsed;
                    if (restoredState == ScriptTaskState.Running)
                    {
                        // 重启前未收口的 Running 不能继续显示为运行中：按 Worker 退出收口为失败，等待下一轮明确启动。
                        restoredState = ScriptTaskState.Failed;
                        running.LastTerminationReason = ScriptTerminationReasons.WorkerExited;
                        running.ErrorCode = ScriptTaskStateMachine.ErrorCodeFor(running.LastTerminationReason);
                        restoredError = "服务重启，脚本执行中断；请核对现场状态";
                    }
                }
                _jobs[job.Id] = running;
            }
            if (running is null) continue;
            if (running.Job.Revision != job.Revision)
            {
                running.IdentityProblem = null; running.IdentityCheckedTs = 0;
                running.LastTerminationReason = null; running.ErrorCode = null; restoredState = null;
            }
            running.Job = job; running.Error = null; running.Script = null;
            CalcJobPublishedSync.UsePublished(job);
            var publication = publications.Where(x => x.JobId == job.Id && x.Revision == job.PublishedRevision)
                .OrderByDescending(x => x.Id).FirstOrDefault();
            running.PublicationId = publication?.Id;
            running.PublicationSecurity = publication;
            running.LibraryVersions = publication?.LibraryVersions ?? "";
            if (job.IsScript && job.PublishedRevision == 0) running.Error = "脚本尚未发布";
            if (isNew && restoredError is not null) running.Error ??= restoredError;
            running.Outputs = outputs.Where(x => x.JobId == job.Id && x.JobOutput != null).ToDictionary(x => x.JobOutput!, x => x.Id);
            running.TagNames = ScriptTagNames.ForScript(CalcScript.ParseIds(job.ReadTags).Concat(CalcScript.ParseIds(job.WriteTags)).Where(catalog.ContainsKey).Select(id => catalog[id]));
            try
            {
                running.Tou = job.Kind == CalcJobKind.Energy ? CalcJobMath.ParseTou(job.TouJson) : [];
                if (job.Kind == CalcJobKind.Script && job.PublishedRevision > 0) running.Script = CalcScript.Compile(job.Script, CalcScript.ParseIds(job.ReadTags), CalcScript.ParseIds(job.WriteTags), Limits());
            }
            catch (Exception ex) when (ex is TagExpressionException or JsonException) { running.Error = "配置无效：" + ex.Message; }
            if (job.IsScript)
            {
                var disabled = !job.Enabled || job.PublishedRevision == 0 || job.Kind == CalcJobKind.CSharp && license?.AllowsCSharp == false;
                if (isNew && restoredState is ScriptTaskState restored) running.TaskState = restored;
                else if (isNew) running.TaskState = ScriptTaskStateMachine.StateFor(false, running.LastTerminationReason, running.Error, disabled);
                if (disabled) running.TaskState = ScriptTaskState.Disabled;
                else if (running.TaskState == ScriptTaskState.Disabled)
                {
                    var enable = ScriptTaskStateMachine.Decide(running.TaskState, ScriptTaskEvent.Enable);
                    if (enable.Allowed) running.TaskState = enable.To;
                }
                if (running.TaskState == ScriptTaskState.Failed && running.ErrorCode is null)
                    running.ErrorCode = ScriptTaskStateMachine.ErrorCodeFor(running.LastTerminationReason) ?? "script.error";
            }
        }
        // 发布快照：必须在 gate 内（本方法的所有调用方都持锁），保证 tick 快速路径读到的是完整集合。
        _view = _jobs.Values.ToArray();
    }

    public ScriptLimits Limits() => new(MaxSteps: options.Value.CalcScriptMaxSteps, TimeoutMs: options.Value.CalcScriptTimeoutMs);
    public bool CSharpEnabled => csharp?.Enabled == true;
    public Task<CSharpScriptReply> CompileCSharpAsync(string source, string? librarySource = null, CancellationToken ct = default) => csharp is null
        ? Task.FromException<CSharpScriptReply>(new CSharpScriptException("disabled", "C# 脚本已关闭。")) : csharp.CompileAsync(source, librarySource, ct);

    public async Task<CSharpPreviewResult> PreviewCSharpAsync(CalcJob job, CancellationToken ct, double? argument = null, IReadOnlyList<ScriptPreviewOverride>? overrides = null)
    {
        if (csharp is null) throw new CSharpScriptException("disabled", "C# 脚本已关闭。");
        var now = ScadaTime.NowMs();
        var ids = CalcScript.ParseIds(job.ReadTags).ToArray();
        var writes = CalcScript.ParseIds(job.WriteTags).ToArray();
        var maxAge = Math.Max(1, job.MaxGapSec) * 1000L;
        var inputs = ids.ToDictionary(id => id, id => Capture(cache.Get(id), now, maxAge));
        if (overrides is not null)
        {
            foreach (var item in overrides.Take(64))
            {
                if (!inputs.TryGetValue(item.TagId, out var current) || !double.IsFinite(item.Value)) continue;
                var quality = item.Quality is "Good" or "Bad" or "Uncertain" or "CommFailure" or "Stale" ? item.Quality : current.Quality;
                var timestamp = item.Timestamp > 0 ? item.Timestamp : current.Timestamp;
                inputs[item.TagId] = new ScriptInput(item.Value, quality == "Good", timestamp, quality, current.Text, current.Simulated);
            }
        }
        var names = await LookupNamesAsync(ids.Concat(writes), ct);
        var plant = await PlantContextAsync(job, now, ct);
        var finiteArgument = argument is double value && double.IsFinite(value) ? value : (double?)null;
        var reply = await csharp.RunAsync(new CSharpScriptRequest("", "run", job.Script, inputs, writes, now, job.IntervalMs / 1000d,
            names, plant.History, plant.Alarms, finiteArgument, job.PublishedLibrarySource) { PreviewOnly = true }, ct);
        var samples = ids.Select(id =>
        {
            var input = inputs[id];
            var label = names.Where(pair => pair.Value == id).Select(pair => pair.Key).OrderBy(name => name.Contains('/') ? 1 : 0).ThenBy(name => name.Length).FirstOrDefault() ?? $"#{id}";
            return new ScriptPreviewSample(id, label, input.Value, input.Quality, input.Timestamp, input.Good, input.Simulated);
        }).ToArray();
        return new(reply, samples);
    }


    public async Task InvokeAsync(int jobId, double? argument, CancellationToken ct = default)
    {
        Task? pending = null;
        await _gate.WaitAsync(ct);
        try
        {
            if (_reload || configuration.Version != _configVersion) await LoadAsync(ct);
            if (!_jobs.TryGetValue(jobId, out var running) || !running.Job.IsScript || running.Job.PublishedRevision == 0)
                throw new CalculationRequestException(400, "脚本尚未发布");
            if (running.Execution is not null) throw new CalculationRequestException(409, "脚本正在执行");
            if (running.Job.Kind == CalcJobKind.CSharp && license?.AllowsCSharp == false)
                throw new CalculationRequestException(403, "授权未包含 C# 脚本");
            running.InvokeArgument = argument;
            var now = ScadaTime.NowMs();
            pending = running.Execution = RunDetachedAsync(running, now, ct);
        }
        finally { _gate.Release(); }
        if (pending is Task<string?> finished)
        {
            var error = await finished.WaitAsync(ct);
            if (!string.IsNullOrEmpty(error)) throw new CalculationRequestException(400, error);
        }
    }

    private async Task<(Dictionary<int, ScriptSample[]> History, ScriptAlarm[]? Alarms)> PlantContextAsync(CalcJob job, long now, CancellationToken ct)
    {
        var points = new Dictionary<int, ScriptSample[]>();
        if (job.HistoryWindowSec > 0)
        {
            if (history is null) throw new TagExpressionException("历史存储不可用");
            var ids = CalcScript.ParseIds(job.ReadTags).Take(8).ToArray();
            // P1-6：脚本上下文只需要最近 60 个样本，默认走流式读取并仅保留每测点 60 点环形队列，内存与历史窗口长度无关。
            var recent = ids.ToDictionary(id => id, _ => new Queue<HistoryPoint>(60));
            await foreach (var row in history.StreamRawAsync(ids, now - job.HistoryWindowSec * 1000L, now, ct).WithCancellation(ct))
            {
                if (!recent.TryGetValue(row.TagId, out var queue)) continue;
                queue.Enqueue(new HistoryPoint(row.Ts, row.Value, row.Quality, row.Text, row.Simulated));
                if (queue.Count > 60) queue.Dequeue();
            }
            foreach (var id in ids)
                points[id] = recent[id].Select(point => new ScriptSample(point.Value, point.Quality.ToString(), point.Ts, point.Quality == TagQuality.Good && double.IsFinite(point.Value), point.Simulated)).ToArray();
        }
        if (!job.AlarmSnapshot) return (points, null);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var tagIds = await AreaTagIdsCachedAsync(db, job, ct);
        if (tagIds.Count == 0) return (points, []);
        var alarms = await runtime.AlarmEvents.AsNoTracking()
            .Where(alarm => alarm.EndTs == null && !alarm.Simulated && alarm.Level >= job.AlarmMinLevel && alarm.TagId != null && tagIds.Contains(alarm.TagId.Value))
            .OrderByDescending(alarm => alarm.StartTs)
            .Select(alarm => new ScriptAlarm(alarm.Id, alarm.Level.ToString(), alarm.Message, alarm.AckTs != null, alarm.StartTs, alarm.Simulated))
            .Take(32).ToArrayAsync(ct);
        return (points, alarms);
    }

    // 报警触发和 context.Alarms() 共用区域口径：测点属于任务区域，或测点未分区且设备属于任务区域。
    // 报警在运行库，先从配置库取出测点编号，再按编号查报警。
    private static async Task<List<int>> AreaTagIdsAsync(ConfigDbContext db, CalcJob job, CancellationToken ct)
    {
        var tags = await db.Tags.AsNoTracking()
            .Where(tag => tag.AreaId == job.AreaId || tag.AreaId == null)
            .Select(tag => new { tag.Id, tag.AreaId, tag.DeviceId })
            .ToListAsync(ct);
        var deviceIds = tags.Where(tag => tag.AreaId == null && tag.DeviceId != null).Select(tag => tag.DeviceId!.Value).Distinct().ToArray();
        var deviceAreas = deviceIds.Length == 0
            ? new Dictionary<int, int>()
            : await db.Devices.AsNoTracking().Where(device => deviceIds.Contains(device.Id)).ToDictionaryAsync(device => device.Id, device => device.AreaId, ct);
        return tags.Where(tag => tag.AreaId == job.AreaId
                || (tag.AreaId == null && tag.DeviceId is int deviceId && deviceAreas.TryGetValue(deviceId, out var areaId) && areaId == job.AreaId))
            .Select(tag => tag.Id)
            .ToList();
    }

    // 缓存包装：AreaTagIdsAsync 要扫配置库的 Tags/Devices 两张表，而结果只随配置版本变化。
    // AlarmReadyAsync 每 tick（50ms）都会走到这里，不缓存就是每秒数十次全表读，而且这些读发生在全局 gate 内。
    private async Task<List<int>> AreaTagIdsCachedAsync(ConfigDbContext db, CalcJob job, CancellationToken ct)
    {
        var version = configuration.Version;
        if (_areaTags.TryGetValue(job.Id, out var hit) && hit.Version == version) return hit.Ids;
        var ids = await AreaTagIdsAsync(db, job, ct);
        _areaTags[job.Id] = (version, ids);
        return ids;
    }

    private static ScriptInput Capture(TagValue? value, long now, long maxAge)
    {
        if (value is null) return new(0, false, 0, "Bad");
        var good = value.Quality == TagQuality.Good && (value.Text is not null || double.IsFinite(value.Value));
        var fresh = good && now - value.Ts <= maxAge;
        var stale = good && !fresh;
        return new(value.Value, fresh, value.Ts, stale ? "Stale" : value.Quality.ToString(), value.Text, value.Simulated);
    }

    private async Task<Dictionary<string, int>> LookupNamesAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var catalog = await ScriptCatalogAsync(db, ct);
        return ScriptTagNames.ForScript(ids.Where(catalog.ContainsKey).Distinct().Select(id => catalog[id]));
    }

    private static async Task<Dictionary<int, ScriptTagRef>> ScriptCatalogAsync(ConfigDbContext db, CancellationToken ct)
    {
        var tags = await db.Tags.AsNoTracking().Select(x => new { x.Id, x.Name, x.DeviceId }).ToListAsync(ct);
        var deviceIds = tags.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        var devices = deviceIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return tags.ToDictionary(x => x.Id, x => new ScriptTagRef(x.Id, x.Name, x.DeviceId is int id && devices.TryGetValue(id, out var name) ? name : null));
    }

    private async Task<string?> RunDetachedAsync(Running original, long now, CancellationToken ct)
    {
        var running = new Running { Job = original.Job, Generation = original.Generation, Outputs = new(original.Outputs), TagNames = original.TagNames,
            Script = original.Script, Tou = original.Tou,
            State = JsonSerializer.Deserialize<JobRuntimeState>(JsonSerializer.Serialize(original.State))!,
            IdentityProblem = original.IdentityProblem, IdentityCheckedTs = original.IdentityCheckedTs, StateProblem = original.StateProblem,
            InvokeArgument = original.InvokeArgument, PublicationId = original.PublicationId, LibraryVersions = original.LibraryVersions,
            PublicationSecurity = original.PublicationSecurity,
            LastTerminationReason = original.LastTerminationReason, LastPolicyVersion = original.LastPolicyVersion, LastExecutorVersion = original.LastExecutorVersion,
            TaskState = original.TaskState, ErrorCode = original.ErrorCode, CorrelationId = original.CorrelationId };
        // 副本沿用同一来源代次与序号基线：脚本执行期间产出的值仍属于同一运行实例，
        // 否则副本会以新代次把原实例后续发布的值当作旧值拒绝。
        foreach (var pair in original.Sequences) running.Sequences[pair.Key] = pair.Value;
        original.InvokeArgument = null;
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        running.CorrelationId = correlationId;
        var started = true;
        if (running.Job.IsScript)
        {
            var start = ScriptTaskStateMachine.Decide(running.TaskState, ScriptTaskEvent.Start);
            if (!start.Allowed)
            {
                started = false;
                running.Error = start.Reject?.Message ?? "脚本任务状态不允许启动";
                running.ErrorCode = start.Reject?.Code ?? "script.task.already_running";
            }
            else
            {
                running.TaskState = start.To;
                running.ErrorCode = null;
                original.TaskState = running.TaskState;
                original.ErrorCode = null;
                original.CorrelationId = correlationId;
            }
        }
        var cancelled = false;
        try
        {
            if (started)
            {
                try { await RunAsync(running, now, ct); }
                catch (OperationCanceledException exception)
                {
                    cancelled = true;
                    running.Error = "任务已取消；恢复前请核对未确认的控制命令。";
                    running.LastTerminationReason = ScriptTerminationReasons.Canceled;
                    running.ErrorCode = ScriptTaskStateMachine.ErrorCodeFor(ScriptTerminationReasons.Canceled);
                    running.Dirty = true; PublishAll(running, now, TagQuality.Bad, inputs: BuildJobTrace(running.Job, now));
                    logger.LogWarning(exception, "计算任务 {Job} 已取消", running.Job.Name);
                }
                catch (Exception exception)
                {
                    running.Error = "任务执行失败：" + exception.Message;
                    if (running.Job.IsScript)
                    {
                        running.LastTerminationReason ??= ScriptTerminationReasons.ScriptError;
                        running.ErrorCode ??= ScriptTaskStateMachine.ErrorCodeFor(running.LastTerminationReason) ?? "script.error";
                    }
                    running.Dirty = true; PublishAll(running, now, TagQuality.Bad, inputs: BuildJobTrace(running.Job, now));
                    logger.LogWarning(exception, "计算任务 {Job} 执行失败", running.Job.Name);
                }
            }
            if (started && running.Job.IsScript)
            {
                var success = running.Error is null;
                var evt = cancelled ? ScriptTaskEvent.Cancel : success ? ScriptTaskEvent.Complete : ScriptTaskEvent.Fail;
                var decision = ScriptTaskStateMachine.Decide(running.TaskState, evt);
                if (decision.Allowed) running.TaskState = decision.To;
                else running.ErrorCode ??= decision.Reject?.Code;
                running.LastTerminationReason ??= success ? ScriptTerminationReasons.Completed
                    : cancelled ? ScriptTerminationReasons.Canceled : ScriptTerminationReasons.ScriptError;
                running.ErrorCode = success ? null : running.ErrorCode ?? ScriptTaskStateMachine.ErrorCodeFor(running.LastTerminationReason) ?? "script.error";
                await RecordExecutionAsync(running, success, running.LastTerminationReason, running.Ms ?? 0, running.Error, now, CancellationToken.None);
            }
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                if (_jobs.TryGetValue(original.Job.Id, out var current) && ReferenceEquals(current, original))
                {
                    original.State = running.State; original.LastRunTs = running.LastRunTs; original.Error = running.Error;
                    original.Steps = running.Steps; original.Ms = running.Ms; original.Dirty = true;
                    original.IdentityProblem = running.IdentityProblem; original.IdentityCheckedTs = running.IdentityCheckedTs;
                    original.LastTerminationReason = running.LastTerminationReason; original.LastPolicyVersion = running.LastPolicyVersion; original.LastExecutorVersion = running.LastExecutorVersion;
                    original.TaskState = running.TaskState; original.ErrorCode = running.ErrorCode; original.CorrelationId = running.CorrelationId;
                    foreach (var pair in running.Sequences)
                        if (pair.Value > original.Sequences.GetValueOrDefault(pair.Key)) original.Sequences[pair.Key] = pair.Value;
                    original.Execution = null; UpdateWarnings();
                }
            }
            finally { _gate.Release(); }
        }
        return running.Error;
    }

    public async Task WaitForScriptsAsync(CancellationToken ct = default)
    {
        Task[] pending;
        await _gate.WaitAsync(ct);
        try { pending = _jobs.Values.Where(item => item.Execution is not null).Select(item => item.Execution!).ToArray(); }
        finally { _gate.Release(); }
        await Task.WhenAll(pending).WaitAsync(ct);
    }

    private JobSample? Sample(int? tagId)
    {
        if (tagId is not int id || cache.Get(id) is not { } value) return null;
        return new JobSample(value.Value, value.Quality == TagQuality.Good, value.Ts, value.Simulated);
    }

    private async Task RunAsync(Running running, long now, CancellationToken ct)
    {
        var job = running.Job; var state = running.State;
        running.LastRunTs = now; running.Dirty = true;
        using var scriptActivity = job.IsScript
            ? ScadaTelemetry.StartActivity(ScadaTelemetry.Script,
                job.Kind == CalcJobKind.CSharp ? "script.task.csharp" : "script.task.expression",
                ActivityKind.Internal)
            : null;
        if (scriptActivity is not null)
        {
            scriptActivity.SetTag("scada.job_id", job.Id);
            scriptActivity.SetTag("scada.job_kind", job.Kind.ToString());
            scriptActivity.SetTag("scada.correlation_id", CorrelationContext.Current ?? ScadaTelemetry.CurrentTraceId);
        }
        var trace = BuildJobTrace(job, now);
        if (running.Error is not null && running.Error.StartsWith("配置无效", StringComparison.Ordinal)) { PublishAll(running, now, TagQuality.Bad, inputs: trace); return; }
        if (!job.IsScript)
        {
            var snapshot = CalcJobMath.Roll(job, state, now, Zone);
            if (snapshot is not null) await SaveSnapshotAsync(job.Id, "周期复位", snapshot, now, ct);
        }
        var quality = TagQuality.Good;
        try
        {
            var sample = Sample(job.InputTagId);
            if (sample is { Simulated: true }) state.PeriodIncludesSimulation = true;
            switch (job.Kind)
            {
                case CalcJobKind.Accumulator:
                    CalcJobMath.Accumulate(job, state, sample, now);
                    if (sample is not { Good: true }) quality = TagQuality.Uncertain;
                    break;
                case CalcJobKind.Energy:
                    CalcJobMath.Energy(job, state, sample, now, running.Tou, Zone);
                    if (state.LastValue is null) quality = TagQuality.Uncertain;
                    break;
                case CalcJobKind.RunHours:
                    CalcJobMath.RunHours(job, state, sample, now);
                    if (state.LastRunning is null) quality = TagQuality.Uncertain;
                    break;
                case CalcJobKind.Script:
                case CalcJobKind.CSharp:
                    await RunScriptAsync(running, now, ct);
                    break;
            }
            running.Error = null;
        }
        catch (Exception ex) when (ex is TagExpressionException or CSharpScriptException)
        {
            scriptActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            var isCSharp = job.Kind == CalcJobKind.CSharp;
            var message = isCSharp ? $"脚本版本 v{job.PublishedRevision}：{ex.Message}" : ex.Message;
            running.Error = message; quality = TagQuality.Bad;
            if (job.IsScript)
            {
                var reason = ex is CSharpScriptException scriptError ? scriptError.TerminationReason : ScriptTerminationReasons.ScriptError;
                running.LastTerminationReason = reason;
                running.ErrorCode = ScriptTaskStateMachine.ErrorCodeFor(reason) ?? "script.error";
            }
        }
        PublishAll(running, now, quality, running.State.PeriodIncludesSimulation, trace);
        if (running.Error is null) scriptActivity?.SetStatus(ActivityStatusCode.Ok);
    }

    private async Task RunScriptAsync(Running running, long now, CancellationToken ct)
    {
        var job = running.Job;
        if (job.IsScript && job.PublishedRevision == 0) throw new TagExpressionException("脚本尚未发布");
        if (running.StateProblem is not null) throw new TagExpressionException(running.StateProblem);
        var writeTags = CalcScript.ParseIds(job.WriteTags).ToArray();
        if ((job.Kind == CalcJobKind.CSharp || writeTags.Length > 0) && (running.IdentityProblem is not null || now - running.IdentityCheckedTs >= 60_000))
        {
            running.IdentityCheckedTs = now;
            running.IdentityProblem = await writer.CheckIdentityAsync(job, writeTags, ct);
            if (job.Kind != CalcJobKind.CSharp) UpdateWarnings();
        }
        if (running.IdentityProblem is not null) throw new TagExpressionException("执行身份无效：" + running.IdentityProblem);
        var maxAge = Math.Max(1, job.MaxGapSec) * 1000L;
        var inputs = CalcScript.ParseIds(job.ReadTags).ToDictionary(id => id, id => Capture(cache.Get(id), now, maxAge));
        running.ScriptHash = ScriptAuditDigest.HashText(job.PublishedScript);
        running.InputDigest = ScriptAuditDigest.Digest(inputs);
        running.OutputDigest = ScriptAuditDigest.EmptyOutputs;
        running.ApprovalStatus = "NotRequired";
        running.SignatureVerified = false;
        if (inputs.Values.Any(input => input.Simulated)) running.State.PeriodIncludesSimulation = true;
        double Read(int id)
        {
            if (!inputs.TryGetValue(id, out var value) || !value.Good)
                throw new TagExpressionException($"输入 #{id} 缺失、质量非正常或已过期");
            return value.Value;
        }
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(now), Zone);
        var builtIns = new Dictionary<string, double>
        {
            ["dt"] = running.State.LastTs is long last ? (now - last) / 1000.0 : 0,
            ["hour"] = local.Hour, ["minute"] = local.Minute, ["weekday"] = (int)local.DayOfWeek, ["day"] = local.Day, ["month"] = local.Month
        };
        running.State.LastTs = now;
        Dictionary<string, double> outputs;
        Dictionary<int, double> writes;
        if (job.Kind == CalcJobKind.CSharp)
        {
            if (csharp is null) throw new CSharpScriptException("disabled", "C# 脚本已关闭。");
            var plant = await PlantContextAsync(job, now, ct);
            if (plant.History.Values.Any(points => points.Any(point => point.Simulated))) running.State.PeriodIncludesSimulation = true;
            var argument = running.InvokeArgument;
            var request = new CSharpScriptRequest("", "run", job.Script, inputs, writeTags, now, builtIns["dt"],
                running.TagNames, plant.History, plant.Alarms, argument, job.PublishedLibrarySource);
            running.ScriptHash = ScriptAuditDigest.HashText(job.PublishedScript);
            running.InputDigest = ScriptAuditDigest.DigestInputs(request);
            running.OutputDigest = ScriptAuditDigest.EmptyOutputs;
            running.ApprovalStatus = running.PublicationSecurity?.ApprovalStatus ?? "Missing";
            running.SignatureVerified = false;
            if (RequiresSignedExecution || running.PublicationSecurity is { ScriptHash.Length: > 0 })
            {
                if (!VerifyPublication(job, running.PublicationSecurity))
                    throw new CSharpScriptException("policy", "脚本发布签名、脚本哈希或审批状态校验失败，拒绝执行。",
                        ScriptTerminationReasons.PolicyRejected);
                if (RequiresSignedExecution && running.PublicationSecurity is { } publication)
                {
                    running.SignatureVerified = true;
                    request = request with
                    {
                        RequireSignedExecution = true,
                        JobId = job.Id,
                        ScriptRevision = job.PublishedRevision,
                        PublicationId = publication.Id,
                        ScriptHash = publication.ScriptHash,
                        LibraryHash = publication.LibraryHash,
                        ScriptSignature = publication.Signature,
                        SigningKeyId = publication.SigningKeyId,
                        ApprovalStatus = publication.ApprovalStatus,
                        ApprovedBy = publication.Approver,
                        ApprovedTs = publication.ApprovedTs ?? 0,
                        ApprovedReadTags = job.PublishedReadTags,
                        ApprovedWriteTags = job.PublishedWriteTags,
                        ApprovedLibraries = job.PublishedLibraries,
                        LibraryVersions = publication.LibraryVersions
                    };
                }
            }
            var watch = Stopwatch.StartNew();
            CSharpScriptReply result;
            try
            {
                result = await csharp.RunAsync(request, ct);
                watch.Stop();
                running.OutputDigest = ScriptAuditDigest.DigestOutputs(result);
            }
            catch (CSharpScriptException)
            {
                watch.Stop();
                running.Steps = null; running.Ms = Math.Round(watch.Elapsed.TotalMilliseconds, 3);
                throw;
            }
            if (!result.Success)
            {
                running.Steps = null; running.Ms = result.ElapsedMs > 0 ? result.ElapsedMs : Math.Round(watch.Elapsed.TotalMilliseconds, 3);
                var reason = string.IsNullOrWhiteSpace(result.TerminationReason)
                    ? MapTerminationReason(result.ErrorDetail?.Code) : result.TerminationReason;
                running.LastPolicyVersion = string.IsNullOrEmpty(result.PolicyVersion) ? csharp.PolicyVersion : result.PolicyVersion;
                running.LastExecutorVersion = string.IsNullOrEmpty(result.ExecutorVersion) ? csharp.ExecutorVersion : result.ExecutorVersion;
                throw new CSharpScriptException(result.ErrorDetail?.Code ?? "script_error",
                    result.Error ?? string.Join("; ", result.Diagnostics), reason);
            }
            if (result.Outputs.Keys.Any(name => !running.Outputs.ContainsKey(name))) throw new TagExpressionException("C# 脚本返回了未声明的输出。");
            outputs = result.Outputs; writes = result.Writes; running.Steps = null; running.Ms = result.ElapsedMs;
            running.LastPolicyVersion = string.IsNullOrEmpty(result.PolicyVersion) ? csharp.PolicyVersion : result.PolicyVersion;
            running.LastExecutorVersion = string.IsNullOrEmpty(result.ExecutorVersion) ? csharp.ExecutorVersion : result.ExecutorVersion;
            foreach (var name in running.Outputs.Keys) running.State.Values.Remove(name);
            foreach (var message in result.Logs ?? []) logger.LogInformation("C# script {Job}: {Message}", job.Name, message);
        }
        else
        {
            var result = running.Script!.Execute(Read, builtIns);
            outputs = result.Outputs; writes = result.Writes; running.Steps = result.Steps; running.Ms = result.ElapsedMs;
            running.OutputDigest = ScriptAuditDigest.Digest(new { success = true, outputs, writes, steps = result.Steps, elapsedMs = result.ElapsedMs });
        }
        foreach (var (name, value) in outputs) running.State.Values[name] = value;
        var errors = new List<string>();
        foreach (var (tagId, value) in writes)
        {
            if (!writeTags.Contains(tagId)) throw new TagExpressionException($"不允许写入测点 #{tagId}。");
            if (running.State.PendingWrites.ContainsKey(tagId)) { errors.Add($"写 #{tagId} 结果未知，已暂停自动重发，请核实现场后确认"); continue; }
            // 只在目标值变化时下发，避免周期任务每次都刷写现场。
            if (running.State.LastWrites.TryGetValue(tagId, out var previous) && Math.Abs(previous - value) <= 1e-9) continue;
            if (running.State.PeriodIncludesSimulation)
            {
                Device? device = null;
                if (configuration.TryGetTag(tagId, out var target) && target.DeviceId is int deviceId && configuration.TryGetDevice(deviceId, out var found))
                    device = found;
                if (ControlCommandService.SimulationWriteRefusal(device, ControlOrigin.Script, sourceSimulated: true) is string refusal)
                { errors.Add(refusal); continue; }
            }
            var commandId = Guid.NewGuid();
            if (job.Kind == CalcJobKind.CSharp)
            {
                await using var check = await factory.CreateDbContextAsync(ct);
                if (!await check.CalcJobs.AsNoTracking().AnyAsync(current => current.Id == job.Id && current.Enabled && current.Revision == job.Revision, ct))
                    throw new TagExpressionException("任务在执行过程中被修改或停用，控制写入未下发。");
            }
            running.State.PendingWrites[tagId] = new(commandId, value);
            await using (var db = await factory.CreateDbContextAsync(ct))
            await using (var runtime = await runtimeFactory.CreateDbContextAsync(ct))
                await PersistOneAsync(db, runtime, running, now, ct);
            var result = await writer.WriteAsync(job, tagId, value, commandId, ct);
            if (result.Success) { running.State.LastWrites[tagId] = value; running.State.PendingWrites.Remove(tagId); }
            else
            {
                if (result.Outcome == GatewayCommandOutcome.NotSent) running.State.PendingWrites.Remove(tagId);
                errors.Add($"写 #{tagId} 失败：{result.Error}");
            }
            running.Dirty = true;
        }
        running.State.LastEvent = errors.Count == 0 ? null : string.Join("；", errors);
        if (errors.Count > 0) throw new TagExpressionException(running.State.LastEvent!);
    }

    public Task<bool> AcknowledgeWritesAsync(int jobId, CancellationToken ct = default, Func<int, bool>? canControl = null) => WithGate(async () =>
    {
        if (_reload) await LoadAsync(ct);
        if (!_jobs.TryGetValue(jobId, out var running) || !running.Job.IsScript || running.Execution is not null || running.StateProblem is not null) return false;
        if (canControl is not null && running.State.PendingWrites.Keys.Any(tagId => !canControl(tagId))) return false;
        foreach (var (tagId, pending) in running.State.PendingWrites) running.State.LastWrites[tagId] = pending.Value;
        running.State.PendingWrites.Clear(); running.Error = null; running.State.LastEvent = null; running.Dirty = true;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await PersistOneAsync(db, runtime, running, ScadaTime.NowMs(), ct);
        return true;
    }, ct);

    private static string MapTerminationReason(string? code) => code switch
    {
        ScriptProtocol.ErrorCanceled => ScriptTerminationReasons.Canceled,
        ScriptProtocol.ErrorCompile => ScriptTerminationReasons.CompileError,
        ScriptProtocol.ErrorLimits => ScriptTerminationReasons.Limits,
        ScriptProtocol.ErrorCpuLimit => ScriptTerminationReasons.CpuLimit,
        ScriptProtocol.ErrorMemoryLimit => ScriptTerminationReasons.MemoryLimit,
        ScriptProtocol.ErrorTimeout => ScriptTerminationReasons.Timeout,
        ScriptProtocol.ErrorProtocol => ScriptTerminationReasons.ProtocolError,
        ScriptProtocol.ErrorPolicy or "policy" => ScriptTerminationReasons.PolicyRejected,
        "worker_exited" or "unavailable" => ScriptTerminationReasons.WorkerExited,
        _ => ScriptTerminationReasons.ScriptError
    };

    private async Task RecordExecutionAsync(Running running, bool success, string reason, double elapsedMs, string? error, long now, CancellationToken ct)
    {
        var job = running.Job;
        running.LastTerminationReason = reason;
        running.ErrorCode = success ? null : ScriptTaskStateMachine.ErrorCodeFor(reason) ?? "script.error";
        running.LastPolicyVersion ??= csharp?.PolicyVersion;
        running.LastExecutorVersion ??= csharp?.ExecutorVersion;
        if (!job.IsScript) return;
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var errorText = error is { Length: > 1000 } ? error[..1000] : error;
            runtime.CalcJobExecutions.Add(new CalcJobExecution
            {
                JobId = job.Id, PublicationId = running.PublicationId, ScriptRevision = job.PublishedRevision,
                LibraryVersions = running.LibraryVersions, PolicyVersion = running.LastPolicyVersion ?? "",
                ExecutorVersion = running.LastExecutorVersion ?? "", TerminationReason = reason,
                ElapsedMs = Math.Round(elapsedMs, 3), Success = success,
                Error = errorText, ErrorCode = running.ErrorCode, CorrelationId = running.CorrelationId,
                ScriptHash = running.ScriptHash ?? "", InputDigest = running.InputDigest ?? "",
                OutputDigest = running.OutputDigest ?? ScriptAuditDigest.EmptyOutputs,
                ApprovalStatus = running.ApprovalStatus ?? "", SignatureVerified = running.SignatureVerified, Ts = now
            });
            if (running.StateProblem is null)
            {
                var json = JsonSerializer.Serialize(running.State);
                var updated = await runtime.CalcJobStates.Where(x => x.JobId == job.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.StateJson, json)
                    .SetProperty(x => x.UpdatedTs, now)
                    .SetProperty(x => x.Revision, job.Revision)
                    .SetProperty(x => x.LastError, errorText)
                    .SetProperty(x => x.TaskState, running.TaskState.ToString())
                    .SetProperty(x => x.LastTerminationReason, running.LastTerminationReason)
                    .SetProperty(x => x.ErrorCode, running.ErrorCode)
                    .SetProperty(x => x.CorrelationId, running.CorrelationId), ct);
                if (updated == 0)
                    runtime.CalcJobStates.Add(new CalcJobState
                    {
                        JobId = job.Id, StateJson = json, UpdatedTs = now, Revision = job.Revision, LastError = errorText,
                        TaskState = running.TaskState.ToString(), LastTerminationReason = running.LastTerminationReason,
                        ErrorCode = running.ErrorCode, CorrelationId = running.CorrelationId
                    });
            }
            await runtime.SaveChangesAsync(ct);
            var stale = await runtime.CalcJobExecutions.Where(x => x.JobId == job.Id).OrderByDescending(x => x.Id)
                .Skip(50).Select(x => x.Id).ToListAsync(ct);
            if (stale.Count > 0) await runtime.CalcJobExecutions.Where(x => stale.Contains(x.Id)).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            logger.LogWarning(ex, "计算任务 {Job} 执行记录写入失败", job.Name);
        }
    }

    private IReadOnlyList<CalculationInputTrace> BuildJobTrace(CalcJob job, long now)
    {
        var maxAge = Math.Max(1, job.MaxGapSec) * 1000;
        IReadOnlyList<int> ids;
        try
        {
            ids = job.IsScript
                ? CalcScript.ParseIds(job.ReadTags).Order().ToArray()
                : job.InputTagId is int input ? [input] : [];
        }
        catch (TagExpressionException) { return []; }
        var traces = new List<CalculationInputTrace>(ids.Count);
        foreach (var id in ids)
        {
            configuration.TryGetTag(id, out var tag);
            var value = cache.Get(id);
            string? treatment = null;
            if (!job.IsScript)
            {
                var good = value is not null && value.Quality == TagQuality.Good && double.IsFinite(value.Value) && now - value.Ts <= maxAge;
                treatment = good ? "Measured" : job.BadQuality switch
                {
                    BadQualityPolicy.Hold => "Hold",
                    BadQualityPolicy.Zero => "Zero",
                    _ => "Skip"
                };
            }
            traces.Add(CalculationExplanationBuilder.Input(id, tag, value, now, maxAge, treatment));
        }
        return traces;
    }

    private void PublishAll(Running running, long now, TagQuality quality, bool simulated = false, IReadOnlyList<CalculationInputTrace>? inputs = null)
    {
        var zone = calendar?.Zone ?? Zone;
        var calendarVersion = calendar?.CalendarVersion;
        var trace = inputs ?? [];
        foreach (var (name, tagId) in running.Outputs)
        {
            var hasValue = running.State.Values.TryGetValue(name, out var value);
            var q = hasValue ? quality : TagQuality.Uncertain;
            var old = cache.Get(tagId); if (old is not null && old.Ts >= now) continue;
            var sequence = running.Sequences[tagId] = running.Sequences.GetValueOrDefault(tagId) + 1;
            var error = quality == TagQuality.Good ? null : running.Error;
            var current = TagValueFactory.CalcJobOutput(tagId, running.Job.Id, running.Generation, sequence,
                hasValue ? value : 0, q, now, error: error, simulated: simulated);
            if (!TagValueOrdering.ShouldAccept(old, current)) continue;
            cache.Set(current); bus.Publish(current);
            try
            {
                replaySink?.RecordCalculation(new ReplayCalcSample
                {
                    TagId = tagId, Ts = now, Value = hasValue && double.IsFinite(value) ? value : null,
                    Quality = q, Error = error, Simulated = simulated
                });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "记录计算任务输出回放样本失败，测点 {TagId}", tagId);
            }
            configuration.TryGetTag(tagId, out var outputTag);
            explanations?.Record(CalculationExplanationBuilder.ForJob(running.Job, tagId, outputTag, name, trace,
                hasValue && double.IsFinite(value) ? value : null, q, simulated, error, now, zone.Id, calendarVersion,
                running.State.PeriodKey));
        }
    }

    private async Task SaveSnapshotAsync(int jobId, string reason, PeriodSnapshot snapshot, long now, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.CalcJobSnapshots.Add(new CalcJobSnapshot { JobId = jobId, Reason = reason, PeriodKey = snapshot.PeriodKey, PeriodStartTs = snapshot.PeriodStartTs, Ts = now, ValuesJson = JsonSerializer.Serialize(snapshot.Values), IncludesSimulation = snapshot.IncludesSimulation, HoldSec = snapshot.HoldSec, ZeroSec = snapshot.ZeroSec, SkipSec = snapshot.SkipSec });
        await runtime.SaveChangesAsync(ct);
        // 复位前状态立即落盘，避免快照已写但周期量未清零时掉电导致重复计入。
        await PersistOneAsync(db, runtime, _jobs[jobId], now, ct);
    }

    private async Task PersistAsync(long now, CancellationToken ct)
    {
        _lastPersist = now;
        var dirty = _jobs.Values.Where(x => x.Dirty && x.Execution is null && x.StateProblem is null).ToList();
        if (dirty.Count == 0) return;
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            foreach (var running in dirty) await PersistOneAsync(db, runtime, running, now, ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or Microsoft.Data.Sqlite.SqliteException) { logger.LogWarning(ex, "计算任务状态落盘失败"); }
    }

    private static async Task PersistOneAsync(ConfigDbContext db, RuntimeDbContext runtime, Running running, long now, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(running.State);
        var taskState = running.TaskState.ToString();
        var updated = await runtime.CalcJobStates.Where(x => x.JobId == running.Job.Id).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.StateJson, json).SetProperty(x => x.UpdatedTs, now).SetProperty(x => x.Revision, running.Job.Revision)
            .SetProperty(x => x.LastError, running.Error).SetProperty(x => x.TaskState, taskState)
            .SetProperty(x => x.LastTerminationReason, running.LastTerminationReason).SetProperty(x => x.ErrorCode, running.ErrorCode)
            .SetProperty(x => x.CorrelationId, running.CorrelationId), ct);
        if (updated == 0 && await db.CalcJobs.AnyAsync(x => x.Id == running.Job.Id, ct))
        {
            runtime.CalcJobStates.Add(new CalcJobState
            {
                JobId = running.Job.Id, StateJson = json, UpdatedTs = now, Revision = running.Job.Revision, LastError = running.Error,
                TaskState = taskState, LastTerminationReason = running.LastTerminationReason, ErrorCode = running.ErrorCode,
                CorrelationId = running.CorrelationId
            });
            await runtime.SaveChangesAsync(ct);
        }
        running.Dirty = false;
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        await WaitForScriptsAsync(ct);
        await WithGate(() => PersistAsync(ScadaTime.NowMs(), ct), ct);
    }

    // 手动复位周期量（留快照）。
    public Task<bool> ResetAsync(int jobId, string reason, CancellationToken ct = default) => WithGate(async () =>
    {
        if (_reload) await LoadAsync(ct);
        if (!_jobs.TryGetValue(jobId, out var running) || running.Job.IsScript || running.Execution is not null) return false;
        var now = ScadaTime.NowMs();
        var snapshot = CalcJobMath.ResetPeriod(running.State, running.State.PeriodKey);
        await SaveSnapshotAsync(jobId, reason, snapshot, now, ct);
        PublishAll(running, now + 1, TagQuality.Good, inputs: BuildJobTrace(running.Job, now + 1));
        return true;
    }, ct);

    // 维护确认：把“自上次维护起”的基准移到当前累计小时，并留快照。
    public Task<bool> MaintenanceDoneAsync(int jobId, CancellationToken ct = default) => WithGate(async () =>
    {
        if (_reload) await LoadAsync(ct);
        if (!_jobs.TryGetValue(jobId, out var running) || running.Job.Kind != CalcJobKind.RunHours || running.Execution is not null) return false;
        var now = ScadaTime.NowMs();
        var before = new PeriodSnapshot(running.State.PeriodKey, running.State.PeriodStartTs, new Dictionary<string, double>(running.State.Values), running.State.PeriodIncludesSimulation,
            running.State.PeriodHoldSec, running.State.PeriodZeroSec, running.State.PeriodSkipSec);
        running.State.MaintenanceBase = running.State.Get("hours");
        running.State.Values["sinceMaintenance"] = 0; running.State.Values["maintenanceDue"] = 0;
        await SaveSnapshotAsync(jobId, "维护确认", before, now, ct);
        PublishAll(running, now + 1, TagQuality.Good, inputs: BuildJobTrace(running.Job, now + 1));
        return true;
    }, ct);

    private async Task<T> WithGate<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await action(); } finally { _gate.Release(); }
    }
    private Task WithGate(Func<Task> action, CancellationToken ct) => WithGate(async () => { await action(); return true; }, ct);

    private async Task<bool> TriggerReadyAsync(Running running, long now, CancellationToken ct)
    {
        var job = running.Job;
        if (!job.IsScript || job.Trigger == CalcTrigger.Periodic) return true;
        if (job.Trigger == CalcTrigger.OnStartup)
        {
            var generation = role?.Generation ?? 0;
            if (running.StartupGeneration == generation && running.StartupRevision == job.PublishedRevision) return false;
            running.StartupGeneration = generation;
            running.StartupRevision = job.PublishedRevision;
            return true;
        }
        if (job.Trigger == CalcTrigger.OnChange) return ChangeReady(running, now);
        return await AlarmReadyAsync(running, now, ct);
    }

    private bool ChangeReady(Running running, long now)
    {
        var state = running.State;
        var deadband = Math.Max(0, running.Job.ChangeDeadband);
        foreach (var id in CalcScript.ParseIds(running.Job.ReadTags))
        {
            var value = cache.Get(id);
            if (value is null || value.Quality != TagQuality.Good || !double.IsFinite(value.Value)) continue;
            if (!state.Samples.TryGetValue(id, out var previous)) { state.Samples[id] = value.Value; running.Dirty = true; continue; }
            if (Math.Abs(value.Value - previous) <= deadband) continue;
            state.Samples[id] = value.Value;
            state.ChangePending = true;
            running.Dirty = true;
        }
        if (!state.ChangePending || now - state.LastFireTs < Math.Max(0, running.Job.ChangeCooldownMs)) return false;
        state.ChangePending = false;
        state.LastFireTs = now;
        running.Dirty = true;
        return true;
    }

    private async Task<bool> AlarmReadyAsync(Running running, long now, CancellationToken ct)
    {
        var state = running.State;
        if (state.AlarmCursor == 0) { state.AlarmCursor = now; running.Dirty = true; return false; }
        var job = running.Job;
        if (!job.AlarmOnRaise && !job.AlarmOnAck && !job.AlarmOnRecover) return false;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var tagIds = await AreaTagIdsCachedAsync(db, job, ct);
        if (tagIds.Count == 0) return false;
        var cursor = state.AlarmCursor;
        // 三类触发合并成一次往返：原来最多三次 AnyAsync，而这条路径整个跑在全局 gate 内。
        // AckTs/EndTs 为 NULL 时与 cursor 比较结果为 UNKNOWN，等价于原来的 "!= null && > cursor"。
        var hit = await runtime.AlarmEvents.AsNoTracking()
            .Where(x => !x.Simulated && x.Level >= job.AlarmMinLevel && x.TagId != null && tagIds.Contains(x.TagId.Value))
            .AnyAsync(x => (job.AlarmOnRaise && x.StartTs > cursor)
                        || (job.AlarmOnAck && x.AckTs > cursor)
                        || (job.AlarmOnRecover && x.EndTs > cursor), ct);
        if (!hit) return false;
        state.AlarmCursor = now;
        running.Dirty = true;
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // tick 必须显著小于最小任务周期（CalcJobConfiguration 允许 200 毫秒），否则最快速的任务也只能按 tick 节拍跑，
        // 200 毫秒的 tick 会把 200 毫秒的任务拖成 400 毫秒。空转由 TickAsync 的快速路径挡住，不会每 50 毫秒抢锁。
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (role is { IsActive: false }) continue; // 备机不运行计算任务，接管后从落盘状态续算
                try { await TickAsync(ScadaTime.NowMs(), stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "计算任务执行异常"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try { await FlushAsync(CancellationToken.None); } catch (Exception ex) { logger.LogWarning(ex, "停止时保存计算任务状态失败"); }
    }
}
