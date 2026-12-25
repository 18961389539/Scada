using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;

namespace Scada.Server.Ha;

public sealed record HaEvent(long Ts, string Kind, string Message, long Term, string? Actor = null);
public sealed record HaStatus(bool Enabled, string NodeId, string Role, long Term, long Generation, string? SelfUrl, string? PeerUrl, HaPeerStatus? Peer, long PeerSeenTs,
    string? Witness, HaLease? Lease, string? WitnessError, bool AutoFailover, long PromotedTs, long ConfigSyncTs, long HistorySyncTs, long HistoryRowsBehind,
    long ConfigApplied, long HistoryRowsApplied, long RuntimeSyncTs, long RuntimeRowsApplied, string? ReplicationError, long Switchovers, IReadOnlyList<HaEvent> Events,
    long RuntimeRowsBehind = 0, long PeerSpoolBytes = 0, long PeerSpoolApproxCount = 0, bool RuntimeSessionsTrusted = true,
    HaHostQualification? Qualification = null, HaControlPermissionFacet? Control = null, HaReplicationLagFacet? Replication = null,
    HaPendingFacet? Pending = null, HaUnreplayedHistoryFacet? HistoryBacklog = null, IReadOnlyList<HaTakeoverRecord>? Takeovers = null);

// 主备协调：心跳 + 仲裁租约（带任期）防双主；只有持有有效租约的节点是主机。
// 主机续租失败且本地租约期限已到 → 自我隔离降为备机；备机仅在租约过期（加时钟偏差余量）后才能接管。
public sealed class HaCoordinator : BackgroundService, INodeRole, IHealthContributor, IRuntimeReplicationStatus
{
    private readonly HaOptions _options;
    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly HaReplication _replication;
    private readonly ILogger<HaCoordinator> _logger;
    private readonly IHaWitness? _witness;
    private readonly HaPeerClient? _peerClient;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<(int, Guid), bool> _gapStreams = new();
    private readonly LinkedList<HaEvent> _events = new();
    private readonly string _stateDir;
    private HaNodeState _state = new();
    private volatile bool _primary;
    private long _generation, _promotedTs, _peerSeenTs, _switchovers, _localLeaseDeadline, _configDue, _historyDue, _runtimeDue;
    private long _startedTick;
    private readonly Func<long> _clockMs;
    private readonly Func<long> _monotonicMs;
    private HaPeerStatus? _peer;
    private SystemWarning? _peerClockSkew;
    private HaLease? _lease;
    private string? _witnessError;
    private bool _initialized;
    // 曾被自动/对端降级的旧主机不得在仲裁恢复后抢跑，必须观察到新主机或由授权人员显式接管/交接。
    private volatile bool _fencedFromPrimary;

    private readonly LivenessRegistry? _liveness;
    private readonly HistoryLossLog? _historyLoss;
    private readonly HistorySpool? _spool;
    private readonly HaTakeoverJournal _takeover;
    private readonly TakeoverIntegrityService? _integrity;
    // 最近一次看到对端自报 Primary 的时间 / 本机最近一次从主机降级的时间：接管记录用它们计算恢复耗时。
    private long _peerPrimarySeenTs, _demotedTs;

    public HaCoordinator(IOptions<HaOptions> options, IOptions<ScadaSettings> settings, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, HaReplication replication, ILogger<HaCoordinator> logger, LivenessRegistry? liveness = null, HistoryLossLog? historyLoss = null, HistorySpool? spool = null, HaTakeoverJournal? takeoverJournal = null, TakeoverIntegrityService? integrity = null, Func<long>? clockMs = null, Func<long>? monotonicMs = null)
    {
        _clockMs = clockMs ?? ScadaTime.NowMs;
        _monotonicMs = monotonicMs ?? (() => Environment.TickCount64);
        _liveness = liveness;
        _historyLoss = historyLoss;
        _spool = spool;
        _integrity = integrity;
        _options = options.Value; _options.Validate();
        _factory = factory;
        _runtimeFactory = runtimeFactory; _replication = replication; _logger = logger;
        _stateDir = HaPaths.ResolveStateDir(_options, settings.Value);
        _takeover = takeoverJournal ?? new HaTakeoverJournal(_stateDir, logger).Load();
        if (!_options.Enabled) { _primary = true; return; }
        Directory.CreateDirectory(_stateDir);
        HaDataProtection.RestrictDirectory(_stateDir);
        _state = LoadState();
        _runtimeSessionsTrusted = RuntimeSessionTrust.Initial(_state.RuntimeSessionsTrusted) ? 1 : 0;
        if (!string.IsNullOrWhiteSpace(_options.WitnessPath)) _witness = new FileHaWitness(Path.GetFullPath(_options.WitnessPath));
        _peerClient = new HaPeerClient(_options);
        foreach (var line in ReadEventLines()) _events.AddLast(line);
    }

    // 只读暴露当前仲裁实现：未配置 WitnessPath 时为 null；目前没有运行时调用方，留给测试与诊断使用。
    public IHaWitness? Witness => _witness;
    public bool Enabled => _options.Enabled;
    public bool IsActive => _primary;
    public long PromotedTs => Interlocked.Read(ref _promotedTs);
    public long Generation => Interlocked.Read(ref _generation);
    public long RuntimeRowsBehind => _replication.RuntimeRowsBehind;
    public bool RuntimeSessionsTrusted => !_options.Enabled || Volatile.Read(ref _runtimeSessionsTrusted) == 1;
    private int _runtimeSessionsTrusted = 1;
    public string StandbyMessage => $"本节点（{_options.NodeId}）为备机，不采集、不下发控制" + (string.IsNullOrEmpty(_peer?.SelfUrl) ? "" : $"；主机：{_peer!.SelfUrl}");
    public string? PrimaryUrl => _primary ? _options.SelfUrl : _peer?.Role == "Primary" ? _peer.SelfUrl ?? _options.PeerUrl : null;
    public string StateDir => _stateDir;
    public string NodeId => _options.NodeId;

    public bool ConsumeFailoverGap(int gatewayId, Guid streamId) => _options.Enabled && _primary && Interlocked.Read(ref _promotedTs) > 0 && _gapStreams.TryAdd((gatewayId, streamId), true);

    public HaPeerStatus Self() => new(_options.NodeId, _primary ? "Primary" : "Standby", _state.Term, _options.SelfUrl, _clockMs());

    public HaStatus Status()
    {
        HaEvent[] events; lock (_events) events = _events.Reverse().Take(50).ToArray();
        return new(_options.Enabled, _options.Enabled ? _options.NodeId : "standalone", _options.Enabled ? (_primary ? "Primary" : "Standby") : "Standalone", _state.Term, Generation,
            _options.SelfUrl, _options.Enabled ? _options.PeerUrl : null, _peer, _peerSeenTs, _witness?.Name, _lease, _witnessError, _options.AutoFailover && _witness is not null,
            _promotedTs, _replication.LastConfigSyncTs, _replication.LastHistorySyncTs, _replication.HistoryRowsBehind, _replication.ConfigApplied, _replication.HistoryRowsApplied,
            _replication.LastRuntimeSyncTs, _replication.RuntimeRowsApplied, _replication.LastError, Interlocked.Read(ref _switchovers), events, _replication.RuntimeRowsBehind, _replication.PeerSpool?.Bytes ?? 0, _replication.PeerSpool?.ApproxCount ?? 0, RuntimeSessionsTrusted,
            BuildQualification(), BuildControlPermission(), BuildReplicationLag(), null, null, _options.Enabled ? _takeover.Records : []);
    }

    /// <summary>
    /// /api/ha/status 的完整视图：在同步状态之外补上未决命令与未回放历史两个独立分面
    /// （它们查询运行库，由 TakeoverReviewService 提供，避免协调器与核对服务形成构造环）。
    /// </summary>
    public async Task<HaStatus> BuildStatusAsync(TakeoverReviewService review, CancellationToken ct = default)
    {
        var status = Status();
        var snapshot = await review.SnapshotAsync(ct);
        var spool = snapshot.UnreplayedSpool;
        return status with
        {
            Pending = new HaPendingFacet(
                snapshot.UnknownCommands,
                snapshot.VerifiedCommands,
                snapshot.InterruptedSequences,
                snapshot.InterruptedRecipes,
                snapshot.InterruptedBatches,
                snapshot.UnreleasedMomentary),
            HistoryBacklog = new HaUnreplayedHistoryFacet(
                spool?.ApproxCount ?? 0,
                spool?.Bytes ?? 0,
                spool?.Segments ?? 0,
                spool?.From,
                spool?.To,
                snapshot.LossWindows,
                snapshot.LossOldestFrom)
        };
    }

    private HaHostQualification BuildQualification()
    {
        if (!_options.Enabled)
            return new(true, "standalone", "单机部署：未启用主备", true, 0, _state.Term, null, null);
        var now = _clockMs();
        if (!_primary)
        {
            var reason = _witness is null
                ? "备机只读，等待人工切换或强制接管（未配置仲裁）"
                : _witnessError is not null
                    ? $"备机只读；仲裁不可用：{_witnessError}"
                    : "备机只读，等待租约过期或主机交接";
            return new(false, "standby", reason, false, _lease?.ExpiresTs ?? 0, _state.Term, _witness is null ? null : _witnessError is null, _witnessError);
        }
        if (_witness is null)
            return new(true, "primary", "主机（未配置仲裁，仅手动模式）", true, 0, _state.Term, null, null);
        var lease = _lease;
        var held = lease is not null && lease.Holder == _options.NodeId && lease.Term == _state.Term && lease.ExpiresTs > now;
        var qualificationReason = held
            ? $"持有任期 {lease!.Term} 的仲裁租约，至 {lease.ExpiresTs}"
            : lease is null ? "尚未读取到仲裁租约" : $"仲裁租约由 {lease.Holder} 持有（任期 {lease.Term}）";
        return new(held, held ? "primary" : "unqualified", qualificationReason, held, lease?.ExpiresTs ?? 0, _state.Term, _witnessError is null, _witnessError);
    }

    private HaControlPermissionFacet BuildControlPermission()
    {
        var runtimeCaughtUp = _replication.RuntimeRowsBehind == 0;
        var historyCaughtUp = _replication.HistoryRowsBehind == 0;
        var trusted = RuntimeSessionsTrusted;
        if (!_options.Enabled)
            return new(true, "单机部署：允许控制", true, true, true, true, Generation);
        if (!_primary)
            return new(false, "备机只读：不允许下发控制", false, trusted, runtimeCaughtUp, historyCaughtUp, Generation);
        if (!trusted)
            return new(false, "主备接管后监视会话尚未确认对齐，已暂停下发；运行库追平后自动恢复，或确认会话完整后手动恢复", true, false, runtimeCaughtUp, historyCaughtUp, Generation);
        return new(true, "主机且监视会话可信：允许控制", true, true, runtimeCaughtUp, historyCaughtUp, Generation);
    }

    private HaReplicationLagFacet BuildReplicationLag()
    {
        var now = _clockMs();
        long? Age(long ts) => ts > 0 ? Math.Max(0, now - ts) : null;
        return new(
            _replication.LastConfigSyncTs,
            _replication.LastHistorySyncTs,
            _replication.LastRuntimeSyncTs,
            Age(_replication.LastConfigSyncTs),
            Age(_replication.LastHistorySyncTs),
            Age(_replication.LastRuntimeSyncTs),
            _replication.HistoryRowsBehind,
            _replication.RuntimeRowsBehind,
            _replication.HistoryLagStreak,
            _replication.RuntimeLagStreak,
            _replication.RuntimeLag.Tables,
            _replication.ConfigApplied,
            _replication.HistoryRowsApplied,
            _replication.RuntimeRowsApplied,
            _replication.PeerSpool?.ApproxCount ?? 0,
            _replication.PeerSpool?.Bytes ?? 0,
            _replication.LastError);
    }

    public IEnumerable<SystemWarning> Warnings()
    {
        if (!_options.Enabled) yield break;
        if (HaPeerTransport.InsecureWarning(_options) is { } insecure) yield return insecure;
        var now = _clockMs();
        if (_peerClockSkew is { } skew) yield return skew;
        if (_peer is null) yield return new("ha_peer_down", $"主备对端 {_options.PeerUrl} 不可达" + (_primary ? "，当前无热备" : ""));
        if (_witnessError is not null) yield return new("ha_witness_unreachable", $"仲裁不可用：{_witnessError}");
        if (!_primary && _peer?.Role == "Primary" && _replication.LastError is { } error) yield return new("ha_replication_failed", $"主备复制失败：{error}");
        if (!_primary && _peer?.Role == "Primary" && _replication.LastConfigSyncTs > 0 && now - _replication.LastConfigSyncTs > Math.Max(_options.ConfigSyncMs * 6, 60000))
            yield return new("ha_replication_stalled", "备机配置复制已超过 1 分钟未成功");
        if (!_primary && _peer is { Role: not "Primary" }) yield return new("ha_no_primary", "主备两节点都不是主机");
        if (!_primary && _peer?.Role == "Primary" && _replication.HistoryLag.Warning() is { } lag)
            yield return new("ha_history_behind", lag);
        if (!_primary && _peer?.Role == "Primary" && _replication.RuntimeLag.Warning() is { } runtimeLag)
            yield return new("ha_runtime_behind", runtimeLag);
        if (!_primary && _peer?.Role == "Primary" && _replication.PeerSpool is { Bytes: >= HaReplication.SpoolUnreplicatedWarnBytes } spool)
            yield return new("ha_spool_unreplicated", $"主机历史暂存约 {spool.ApproxCount} 条（{spool.Bytes} 字节）尚未进入备机，接管时可能记为缺口");
        if (_primary && !RuntimeSessionsTrusted)
            yield return new("ha_sessions_untrusted", "主备接管后监视会话尚未确认对齐，已暂停下发。运行库追平后会自动恢复；也可在确认会话完整后手动恢复下发。");
    }

    // 健康聚合只认接口，不再按具体类型反查（见 IHealthContributor 的说明）。
    IEnumerable<SystemWarning> IHealthContributor.HealthWarnings() => Warnings();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled) return;
        // 初始选主的等待时间必须从协调循环真正开始运行算起；若从构造函数算起，
        // 应用启动/迁移较慢的非首选节点会在首个心跳就误判租约等待已满，抢走首选主机的初始选主。
        _startedTick = _monotonicMs();
        Record("start", $"节点 {_options.NodeId} 启动为备机，等待选主（仲裁：{_witness?.Name ?? "无，仅手动切换"}）");
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.HeartbeatMs));
        do
        {
            _liveness?.Beat("ha");
            try
            {
                await _gate.WaitAsync(stoppingToken);
                try
                {
                    await TickAsync(stoppingToken);
                    // 复制在同一把锁内进行：接管与复制互斥，避免接管后又被旧快照覆盖。
                    if (!_primary && _peer?.Role == "Primary")
                    {
                        await ReplicateAsync(false, stoppingToken);
                        if (!RuntimeSessionsTrusted && RuntimeSessionTrust.AfterReplicationCatchUp(_replication.RuntimeRowsBehind, RuntimeSessionsTrusted, _replication.LastRuntimeSyncTs > 0))
                            await WriteSessionTrustAsync(true, "运行库已追平，已恢复监视会话信任与下发");
                    }
                    if (_primary) ObserveFirstWrite();
                }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "主备协调异常"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // 正常停机时主动释放租约，备机无需等到租约过期即可接管。
        if (_options.Enabled && _primary && _witness is not null)
        {
            try
            {
                var term = _state.Term;
                await _witness.UpdateAsync(l => l is not null && l.Holder == _options.NodeId && l.Term == term ? l with { ExpiresTs = 0 } : l, cancellationToken);
                _primary = false; Interlocked.Increment(ref _generation);
                Record("stop", "服务停止，已释放主机租约");
            }
            catch (Exception ex) { _logger.LogWarning(ex, "停止时释放租约失败"); }
        }
        await base.StopAsync(cancellationToken);
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var peer = await _peerClient!.StatusAsync(ct);
        if (peer is not null)
        {
            var now = _clockMs();
            _peer = peer;
            _peerSeenTs = now;
            if (peer.Role == "Primary")
            {
                _peerPrimarySeenTs = now;
                _fencedFromPrimary = false;
            }
            _peerClockSkew = PeerClockSkewWarning(peer, now, _options.ClockSkewMs);
        }
        else if (_clockMs() - _peerSeenTs > _options.LeaseMs)
        {
            _peer = null;
            _peerClockSkew = null;
        }
        if (_witness is not null) await WitnessTickAsync(peer, ct);
        else await PeerOnlyTickAsync(peer, ct);
        _initialized = true;
    }


    /// <summary>
    /// 用心跳里的对端时间与本机时间比较。阈值为 ClockSkewMs 的 3 倍，避免把网络时延当成时钟故障。
    /// 只告警，不修改系统时钟。
    /// </summary>
    internal static SystemWarning? PeerClockSkewWarning(HaPeerStatus peer, long localTs, int clockSkewMs)
    {
        var skew = Math.Abs(peer.Ts - localTs);
        var limit = Math.Max(clockSkewMs, 0) * 3;
        if (limit < 1000) limit = 1000;
        if (skew <= limit) return null;
        return new SystemWarning("ha_clock_skew",
            $"主备时钟偏差 {skew} 毫秒，超过允许的 {limit} 毫秒。请检查两节点对时，应用不会自动修改系统时钟");
    }


    private async Task WitnessTickAsync(HaPeerStatus? peer, CancellationToken ct)
    {
        var now = _clockMs();
        var me = _options.NodeId;
        if (_primary)
        {
            var term = _state.Term;
            try
            {
                var lease = await _witness!.UpdateAsync(l => l is not null && l.Holder == me && l.Term == term && l.HandoverTo is null ? l with { ExpiresTs = now + _options.LeaseMs } : l, ct);
                _lease = lease; _witnessError = null;
                if (lease is not null && lease.Holder == me && lease.Term == term && lease.HandoverTo is null) _localLeaseDeadline = _monotonicMs() + _options.LeaseMs - _options.ClockSkewMs;
                else await DemoteAsync($"仲裁租约已由 {lease?.Holder ?? "无"}（任期 {lease?.Term}）持有，本机降为备机", null, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _witnessError = ex.Message;
                if (_monotonicMs() >= _localLeaseDeadline) await DemoteAsync($"无法续租仲裁（{ex.Message}），租约到期，自我隔离为备机", null, ct);
            }
            return;
        }

        HaLease? current;
        try { current = await _witness!.ReadAsync(ct); _lease = current; _witnessError = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _witnessError = ex.Message; return; }

        (string Reason, HaTakeoverKind Kind)? takeover = null;
        if (_fencedFromPrimary) return; // 旧主机恢复后保持备机，待新主机确认或人工显式接管
        if (current is null)
        {
            if (_options.PreferPrimary || _monotonicMs() - _startedTick > _options.LeaseMs) takeover = ("初始选主", HaTakeoverKind.InitialElection);
        }
        else if (current.Holder == me && current.HandoverTo is null && now <= current.ExpiresTs + _options.ClockSkewMs)
        {
            // 本机已拿到租约但上次 Promote 在安装运行库变更流/写接管记录时失败（如数据库暂时断开）：
            // 不能把租约攥在手里永远停在“有租约但非主机”；在租约有效期内继续完成升主，失败仍保持备机不抖动。
            // 沿用已取得的任期重试，不能在每次失败时递增任期造成仲裁状态抖动。
            if (peer?.Role != "Primary")
                await PromoteAsync(current.Term, "接管未完成，本机继续完成升主", null, ct, HaTakeoverKind.RestartRecovery);
            return;
        }
        else if (current.HandoverTo == me) { if (now > current.ExpiresTs + _options.LeaseMs) takeover = ("交接未完成，按交接目标接管", HaTakeoverKind.HandoverTimeout); }
        else if (current.HandoverTo is not null && now <= current.ExpiresTs + _options.LeaseMs * 2) takeover = null; // 正在交接给对端
        else if (now > current.ExpiresTs + _options.ClockSkewMs)
        {
            if (current.ExpiresTs == 0) takeover = ("主机正常停机，接管", HaTakeoverKind.PrimaryShutdown);
            else if (_options.AutoFailover) takeover = ($"主机 {current.Holder} 租约已过期（自动切换）", HaTakeoverKind.LeaseExpired);
        }
        if (takeover is null || peer?.Role == "Primary") return; // 对端仍自认为主机时等它自我隔离
        await AcquireAndPromoteAsync(takeover.Value.Reason, null, null, ct, takeover.Value.Kind);
    }

    private async Task PeerOnlyTickAsync(HaPeerStatus? peer, CancellationToken ct)
    {
        if (!_initialized && !_primary && _options.PreferPrimary && peer?.Role != "Primary")
        {
            await PromoteAsync(Math.Max(_state.Term, peer?.Term ?? 0) + 1, "启动选主（无仲裁，按配置为主机）", null, ct, HaTakeoverKind.InitialElection);
            return;
        }
        // 网络恢复后发现双主：任期低者降级，任期相同按节点名决定，保证只有一方继续。
        if (_primary && peer?.Role == "Primary" && (peer.Term > _state.Term || peer.Term == _state.Term && string.CompareOrdinal(peer.NodeId, _options.NodeId) < 0))
            await DemoteAsync($"检测到双主，对端 {peer.NodeId} 任期 {peer.Term} 优先，本机降为备机", null, ct);
    }

    private async Task<bool> AcquireAndPromoteAsync(string reason, int? userId, string? actor, CancellationToken ct, HaTakeoverKind kind = HaTakeoverKind.Unknown)
    {
        var me = _options.NodeId; var now = _clockMs(); var floor = Math.Max(_state.Term, _peer?.Term ?? 0);
        var lease = await _witness!.UpdateAsync(l =>
            l is null || l.HandoverTo == me || l.Holder == me && l.HandoverTo is null || now > l.ExpiresTs + _options.ClockSkewMs || l.ExpiresTs == 0
                ? new HaLease(me, Math.Max(l?.Term ?? 0, floor) + 1, now + _options.LeaseMs) : l, ct);
        _lease = lease;
        if (lease?.Holder != me || lease.HandoverTo is not null) return false;
        _localLeaseDeadline = _monotonicMs() + _options.LeaseMs - _options.ClockSkewMs;
        await PromoteAsync(lease.Term, reason, (userId, actor), ct, kind);
        return true;
    }

    private async Task PromoteAsync(long term, string reason, (int? Id, string? Name)? actor, CancellationToken ct, HaTakeoverKind kind = HaTakeoverKind.Unknown)
    {
        _state.Term = term; await SaveStateAsync();
        _gapStreams.Clear();
        var promotedAt = _clockMs();
        Interlocked.Exchange(ref _promotedTs, promotedAt);
        HaHistoryLagMonitor.RecordPromotionGap(_historyLoss, _replication.HistoryRowsBehind, _replication.LastHistorySyncTs, promotedAt, reason);
        if (_replication.RuntimeRowsBehind > 0)
        {
            var tables = _replication.RuntimeLag.Tables.Count == 0 ? "未知" : string.Join("、", _replication.RuntimeLag.Tables);
            Record("runtime-gap", $"主备接管时运行库未同步尾段 {_replication.RuntimeRowsBehind} 行（表：{tables}；{reason}）");
            // 尾段未到齐时不能把监视会话重载标成成功，否则缺行的锁会变成可下发。
            await WriteSessionTrustAsync(false, $"主备接管时运行库未同步尾段 {_replication.RuntimeRowsBehind} 行，已暂停下发");
        }
        else if (!RuntimeSessionTrust.AfterPromote(0, RuntimeSessionsTrusted))
            await WriteSessionTrustAsync(false, "主备接管时仍有未确认的监视会话缺口，已继续暂停下发");
        else
            await WriteSessionTrustAsync(true);
        if (!_replication.HistoryArtifactsImported && _replication.PeerSpool is { } spool && (spool.ApproxCount > 0 || spool.Bytes > 0))
        {
            var from = spool.From ?? promotedAt;
            var to = spool.To ?? promotedAt;
            if (to < from) to = from;
            _historyLoss?.Record(HistoryGapKind.SpoolDropped, from, to,
                detail: $"主备接管时主机未回放暂存约 {spool.ApproxCount} 条（{spool.Bytes} 字节；{reason}）",
                count: spool.ApproxCount, eventId: $"ha-spool:{promotedAt}", rangeConfidence: HistoryGapRangeConfidence.Exact);
        }
        // 先安装运行库变更触发器再置为主机：安装失败时保持备机，下一拍重新尝试接管，
        // 避免已经持有租约却没有变更流，也避免接管记录缺失。
        _replication.EnsureRuntimeChangeFeed();
        // 基线必须在写审计之前取：审计 OperationLog 不算业务数据写入，首次写入观察会跳过它。
        var baseline = SafeRuntimeWatermark();
        var takeover = _takeover.Record(BuildTakeoverRecord(promotedAt, term, kind, reason, actor, baseline));
        // 评审项 15：置主前记录各业务模块的接管前基线并生成完整性核对任务；置主后由后台循环自动核对并产出差异报告。
        // 核对只读，不修改任何业务数据，也不触碰结果未知的控制命令。
        if (_integrity is not null)
        {
            try { await _integrity.CreateTaskAsync(takeover, CancellationToken.None); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "接管后生成完整性核对任务失败"); }
        }
        _primary = true;
        Interlocked.Increment(ref _generation); Interlocked.Increment(ref _switchovers);
        Record("promote", $"本机成为主机：{reason}" + (takeover.RecoveryMs is long recoveryMs ? $"（恢复耗时 {recoveryMs} 毫秒）" : ""), actor?.Name);
        await AuditAsync(actor?.Id, actor?.Name ?? "system", "主备切换：本机成为主机", reason, ct);
        _logger.LogWarning("主备：节点 {Node} 成为主机（任期 {Term}）：{Reason}", _options.NodeId, term, reason);
    }

    private long SafeRuntimeWatermark()
    {
        try { return _replication.RuntimeWatermark(); }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning(ex, "读取运行库变更水位失败");
            return 0;
        }
    }

    private HaTakeoverRecord BuildTakeoverRecord(long promotedAt, long term, HaTakeoverKind kind, string reason, (int? Id, string? Name)? actor, long baseline)
    {
        var syncTimes = new[] { _replication.LastHistorySyncTs, _replication.LastRuntimeSyncTs }.Where(x => x > 0).ToArray();
        long? gapFrom = syncTimes.Length > 0 ? syncTimes.Min() : promotedAt;
        long? recoveryFrom = _peerPrimarySeenTs > 0 && _peerPrimarySeenTs <= promotedAt
            ? _peerPrimarySeenTs
            : _demotedTs > 0 && _demotedTs <= promotedAt ? _demotedTs : null;
        var cursors = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var pair in _state.Cursors) cursors[pair.Key] = pair.Value;
        return new HaTakeoverRecord
        {
            Ts = promotedAt,
            NodeId = _options.NodeId,
            Term = term,
            ReasonKind = HaTakeoverKinds.Code(kind),
            Reason = reason,
            Actor = actor?.Name,
            LastConfigSyncTs = _replication.LastConfigSyncTs,
            LastHistorySyncTs = _replication.LastHistorySyncTs,
            LastRuntimeSyncTs = _replication.LastRuntimeSyncTs,
            HistoryRowsBehind = _replication.HistoryRowsBehind,
            RuntimeRowsBehind = _replication.RuntimeRowsBehind,
            ConfigSha = _state.ConfigSha,
            SyncCursors = cursors,
            RuntimeWatermarkAtTakeover = baseline,
            RecoveryFromTs = recoveryFrom,
            RecoveryMs = recoveryFrom is long from ? Math.Max(0, promotedAt - from) : null,
            LastPeerContactTs = _peerSeenTs > 0 ? _peerSeenTs : null,
            GapFromTs = gapFrom,
            GapToTs = null
        };
    }

    private void ObserveFirstWrite()
    {
        var pending = _takeover.PendingFirstWrite;
        if (pending is null) return;
        var watermark = SafeRuntimeWatermark();
        if (watermark <= pending.RuntimeWatermarkAtTakeover) return;
        var table = _replication.FirstDataWriteTableAfter(pending.RuntimeWatermarkAtTakeover);
        if (table is null) return;
        var ts = _clockMs();
        if (!_takeover.RecordFirstWrite(ts, table, watermark)) return;
        Record("first-write", $"接管后首次写入运行库：表 {table}，水位 {watermark}，距接管 {Math.Max(0, ts - pending.Ts)} 毫秒");
    }

    private async Task DemoteAsync(string reason, (int? Id, string? Name)? actor, CancellationToken ct)
    {
        if (!_primary) return;
        await AuditAsync(actor?.Id, actor?.Name ?? "system", "主备切换：本机降为备机", reason, ct);
        _primary = false;
        _fencedFromPrimary = true;
        _demotedTs = _clockMs();
        Interlocked.Increment(ref _generation);
        Record("demote", $"本机降为备机：{reason}", actor?.Name);
        _logger.LogWarning("主备：节点 {Node} 降为备机：{Reason}", _options.NodeId, reason);
    }

    private async Task ReplicateAsync(bool force, CancellationToken ct)
    {
        var tick = _monotonicMs();
        var config = force || tick >= _configDue; var history = force || tick >= _historyDue; var runtime = force || tick >= _runtimeDue;
        if (!config && !history && !runtime) return;
        if (config) _configDue = tick + _options.ConfigSyncMs;
        if (history) _historyDue = tick + _options.HistorySyncMs;
        if (runtime) _runtimeDue = tick + _options.RuntimeSyncMs;
        await _replication.SyncAsync(_peerClient!, _state, SaveStateAsync, config, history, runtime, force, ct);
    }

    // 手动切换（在主机上发起）：先停止采集与控制，交接租约，等备机完成最终同步并接管；失败则恢复本机为主机。
    public async Task SwitchoverAsync(int? userId, string actor, string reason, CancellationToken ct)
    {
        if (!_options.Enabled) throw new HaException("未启用主备");
        await _gate.WaitAsync(ct);
        try
        {
            if (!_primary) throw new HaException("本节点不是主机，不能发起切换");
            var peer = await _peerClient!.StatusAsync(ct);
            if (peer is null) throw new HaException("备机不在线，不能切换");
            if (peer.Role != "Standby") throw new HaException($"对端角色为 {peer.Role}，不能切换");
            var term = _state.Term;
            await AuditAsync(userId, actor, "主备手动切换：发起", $"交给 {peer.NodeId}；原因：{reason}", ct);
            await DemoteAsync($"手动切换给 {peer.NodeId}（{actor}）", (userId, actor), ct);
            if (_witness is not null)
                _lease = await _witness.UpdateAsync(l => l is not null && l.Holder == _options.NodeId && l.Term == term ? l with { ExpiresTs = _clockMs(), HandoverTo = peer.NodeId } : l, ct);
            try
            {
                await _peerClient.PostAsync("handover", new HaHandoverRequest(_options.NodeId, term, actor, reason), 60000, ct);
                Record("handover", $"已交接给 {peer.NodeId}", actor);
            }
            catch (Exception ex) when (ex is HaException or HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                var recovered = _witness is null || (await _witness.UpdateAsync(l => l is not null && l.Holder == _options.NodeId && l.Term == term && l.HandoverTo is not null
                    ? new HaLease(_options.NodeId, term, _clockMs() + _options.LeaseMs) : l, ct))?.Holder == _options.NodeId;
                if (recovered)
                {
                    _localLeaseDeadline = _monotonicMs() + _options.LeaseMs - _options.ClockSkewMs;
                    _fencedFromPrimary = false;
                    await PromoteAsync(term, $"切换失败（{ex.Message}），恢复本机为主机", (userId, actor), ct, HaTakeoverKind.SwitchoverRecovered);
                }
                throw new HaException($"切换失败：{ex.Message}" + (recovered ? "；已恢复本机为主机" : ""), 502);
            }
        }
        finally { _gate.Release(); }
    }

    // 对端发起的交接：最终同步后接管。
    public async Task AcceptHandoverAsync(HaHandoverRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_primary) return;
            // 接管前刚整库替换过配置库/运行库，紧接着的写入可能撞上 WAL 恢复或 schema 变更
            // （SQLITE_BUSY / SQLITE_SCHEMA，扩展码 261）。这类错误是瞬时的：等一拍重试即可，
            // 不该让发起端回滚成"切换失败"——整库同步本身是幂等的。
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await AcceptHandoverCoreAsync(request, ct);
                    return;
                }
                catch (Microsoft.Data.Sqlite.SqliteException ex) when (attempt < 3 && ex.SqliteErrorCode is 5 or 17)
                {
                    _logger.LogWarning(ex, "主备：节点 {Node} 接管第 {Attempt} 次遇到瞬时数据库错误（code {Code}），重试",
                        _options.NodeId, attempt, ex.SqliteErrorCode);
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
                }
            }
        }
        catch (Exception ex) when (ex is not HaException and not OperationCanceledException)
        {
            // 同步/写租约/落审计任一步失败都会冒到接口兜底，发起端只看到"服务器内部错误（追踪号 …）"，
            // 主机据此恢复为主机，但运维看不出卡在哪。这里换成带原因的失败，发起端能直接读到。
            _logger.LogError(ex, "主备：节点 {Node} 接管失败（来自 {From}）", _options.NodeId, request.From);
            throw new HaException($"接管失败（{ex.GetType().Name}）：{ex.Message}", 500);
        }
        finally { _gate.Release(); }
    }

    private async Task AcceptHandoverCoreAsync(HaHandoverRequest request, CancellationToken ct)
    {
        await _replication.SyncAsync(_peerClient!, _state, SaveStateAsync, true, true, true, true, ct);
        _fencedFromPrimary = false;
        var reason = $"手动切换：{request.Actor} 在 {request.From} 发起；原因：{request.Reason}";
        if (_witness is not null)
        {
            if (!await AcquireAndPromoteAsync(reason, null, request.Actor, ct, HaTakeoverKind.ManualSwitchover)) throw new HaException("仲裁租约未交接给本节点");
        }
        else await PromoteAsync(Math.Max(_state.Term, request.Term) + 1, reason, (null, request.Actor), ct, HaTakeoverKind.ManualSwitchover);
    }

    // 在备机上人工接管：主机在线则转交主机执行正常切换；主机不在线时须仲裁确认租约已过期，无仲裁时必须显式强制。
    public async Task PromoteManuallyAsync(int? userId, string actor, string reason, bool force, CancellationToken ct)
    {
        if (!_options.Enabled) throw new HaException("未启用主备");
        var peer = await _peerClient!.StatusAsync(ct);
        if (_primary) throw new HaException("本节点已是主机");
        if (peer?.Role == "Primary")
        {
            await _peerClient.PostAsync("switchover", new HaForwardRequest(actor, reason), 90000, ct);
            return;
        }
        await _gate.WaitAsync(ct);
        try
        {
            if (_primary) return;
            _fencedFromPrimary = false; // 授权人员显式接管，可解除旧主机隔离标记
            if (_witness is not null)
            {
                var lease = await _witness.ReadAsync(ct);
                if (lease is not null && lease.Holder != _options.NodeId && lease.ExpiresTs + _options.ClockSkewMs >= _clockMs() && lease.ExpiresTs != 0)
                    throw new HaException($"主机 {lease.Holder} 的租约仍有效，不能接管；请检查主机状态或等待租约过期");
                if (!await AcquireAndPromoteAsync($"人工接管：{reason}", userId, actor, ct, HaTakeoverKind.ManualPromote)) throw new HaException("未能取得仲裁租约");
            }
            else
            {
                if (peer is null && !force) throw new HaException("无仲裁且无法联系主机：请确认原主机已停机后选择“强制接管”");
                await PromoteAsync(Math.Max(_state.Term, peer?.Term ?? 0) + 1, (peer is null ? "强制接管（无仲裁）：" : "人工接管：") + reason, (userId, actor), ct,
                    peer is null ? HaTakeoverKind.ForcedPromote : HaTakeoverKind.ManualPromote);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task AuditAsync(int? userId, string actor, string action, string result, CancellationToken ct)
    {
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = userId, UserName = actor, Ts = _clockMs(), Action = action, Result = result.Length > 500 ? result[..500] : result,
                TargetType = "HaNode", TargetId = _options.NodeId, Details = JsonSerializer.Serialize(new { node = _options.NodeId, term = _state.Term, peer = _peer?.NodeId })
            });
            await db.SaveChangesAsync(ct);
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "写主备审计失败"); }
    }

    private void Record(string kind, string message, string? actor = null)
    {
        var e = new HaEvent(_clockMs(), kind, message, _state.Term, actor);
        lock (_events) { _events.AddLast(e); while (_events.Count > 200) _events.RemoveFirst(); }
        try { File.AppendAllText(Path.Combine(_stateDir, "ha-events.ndjson"), JsonSerializer.Serialize(e, HaReplication.Json) + "\n"); }
        catch (IOException ex) { _logger.LogWarning(ex, "写主备事件日志失败"); }
    }

    private IEnumerable<HaEvent> ReadEventLines()
    {
        var path = Path.Combine(_stateDir, "ha-events.ndjson");
        if (!File.Exists(path)) return [];
        var list = new List<HaEvent>();
        foreach (var line in File.ReadLines(path).TakeLast(200))
            try { if (JsonSerializer.Deserialize<HaEvent>(line, HaReplication.Json) is { } e) list.Add(e); } catch (JsonException) { }
        return list;
    }

    public async Task TrustSessionsAsync(int? userId, string actor, string reason, CancellationToken ct)
    {
        if (!_options.Enabled) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (RuntimeSessionsTrusted) return;
            await WriteSessionTrustAsync(true, $"操作员确认监视会话已对齐并恢复下发（{actor}）：{reason}");
            await AuditAsync(userId, actor, "主备：确认监视会话对齐并恢复下发", reason, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task WriteSessionTrustAsync(bool trusted, string? reason = null)
    {
        Volatile.Write(ref _runtimeSessionsTrusted, trusted ? 1 : 0);
        _state.RuntimeSessionsTrusted = trusted;
        await SaveStateAsync();
        if (!string.IsNullOrEmpty(reason)) Record(trusted ? "sessions-trusted" : "sessions-untrusted", reason);
    }

    private HaNodeState LoadState()
    {
        var path = Path.Combine(_stateDir, "ha-node.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<HaNodeState>(File.ReadAllText(path), HaReplication.Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private async Task SaveStateAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            var path = Path.Combine(_stateDir, "ha-node.json");
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(_state, HaReplication.Json));
            File.Move(path + ".tmp", path, true);
        }
        finally { _saveGate.Release(); }
    }

    public override void Dispose() { _peerClient?.Dispose(); base.Dispose(); }
}

