using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;
using Scada.Core.Observability;

namespace Scada.Gateway.Hosting;

public sealed class GatewayAgentService(GatewayAgentOptions options, GatewayAgentStore store, GatewayConfigurationCache cache,
    IGatewayAcquisitionRuntime runtime, GatewayAgentClient client, GatewayCommandRunner commands, GatewayEngineeringRunner engineering, IHostApplicationLifetime lifetime, ILogger<GatewayAgentService> logger,
    GatewayReleaseManager? releases = null, GatewayClientCertificateSource? certificates = null) : BackgroundService
{
    private readonly Guid _instance = Guid.NewGuid();
    private readonly long _startedTs = ScadaTime.NowMs();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _stateWriteGate = new(1, 1);
    private readonly SemaphoreSlim _heartbeatWake = new(0, 1);
    private readonly List<SessionScope> _retiredScopes = [];
    private GatewaySavedState _saved = null!;
    private SessionScope? _scope;
    private GatewaySession? _session;
    private long _sessionEpoch;
    private Task<GatewaySavedState>? _applying;
    private string? _applyingRevision;
    private bool _applyPreservesConfirmation;
    private CancellationTokenSource? _applyCancellation;
    private Task? _commandTask;
    private SessionScope? _commandTaskScope;
    private CancellationTokenSource? _commandCancellation;
    private long _commandsDue, _commandPruneDue, _commandReportDue;
    private GatewayEngineeringRequest? _engineeringRequest;
    private long _engineeringEpoch;
    private Task<GatewayEngineeringReply>? _engineeringTask;
    private CancellationTokenSource? _engineeringCancellation;
    private long _engineeringDue;
    private GatewayReleaseOperation? _releaseOperation;
    private long _releaseEpoch, _releaseDue;
    private Task<GatewayReleaseRun>? _releaseTask;
    private CancellationTokenSource? _releaseCancellation;
    private string? _releasePhase, _releaseError, _versionIncompatible;
    private long _leaseDeadline, _heartbeatDue, _configurationDue, _sessionRetryDue, _statusDue, _workerRetryDue;
    private bool _checkedConfiguration, _online;
    private string? _error, _uploadError, _lastState, _lastLifecycle;
    // 最近一次配置应用/启动失败原因、失败候选版本与拒绝重试窗口；以及"保留确认配置启动失败"后的重试时间。
    private string? _applyFailure, _failedRevision;
    private long _runtimeRetryDue, _rejectUntil;
    private string? _blockReason;
    private int _blockPending, _blocking;
    private Exception? _fatalAfterBlock;
    private static long Tick => Environment.TickCount64;

    private sealed record GatewayReleaseRun(GatewayReleaseReport Report, bool Reported);

    private sealed class SessionScope : IDisposable
    {
        public SessionScope(Guid sessionId, long epoch, CancellationToken parentToken)
        { SessionId = sessionId; Epoch = epoch; Cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken); }
        public Guid SessionId { get; }
        public long Epoch { get; }
        public CancellationTokenSource Cts { get; }
        public GatewayTelemetryUploader? Uploader { get; set; }
        public void Dispose() { Uploader?.Dispose(); Uploader = null; Cts.Dispose(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        GatewayProcessLease? lease = null;
        using var loopsCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Task[]? loops = null;
        try
        {
            lease = store.AcquireProcessLease();
            await store.RecoverInterruptedCommandsAsync(lease, stoppingToken);
            _saved = await cache.LoadAsync(stoppingToken);
            // 已有确认配置时补写一份非敏感快照，升级前预检的目标机兼容性校验依赖它。
            if (_saved.Confirmed && !_saved.Blocked && _saved.KeyStamp == cache.KeyStamp && _saved.Configuration is not null)
                await TryWriteConfirmedSnapshotAsync(_saved.Configuration, ScadaTime.NowMs());
            var loopToken = loopsCts.Token;
            // 心跳、配置同步、遥测上传、命令与工程操作各自独立调度；共享状态只在短临界区内修改，旧会话响应由会话代次与取消令牌统一隔离。
            loops = [RunHeartbeatLoopAsync(loopToken), RunConfigurationLoopAsync(loopToken), RunTelemetryLoopAsync(loopToken),
                RunCommandsLoopAsync(loopToken), RunEngineeringLoopAsync(loopToken), RunReleaseLoopAsync(loopToken)];
            while (!stoppingToken.IsCancellationRequested)
            {
                await CompleteApplyAsync();
                if (TryTakeBlockRequest(out var blockReason, out var fatal))
                {
                    Volatile.Write(ref _blocking, 1);
                    try { await BlockAsync(blockReason!); }
                    finally { Volatile.Write(ref _blocking, 0); WakeHeartbeat(); }
                    if (fatal is not null) throw fatal;
                }
                var faulted = loops.FirstOrDefault(x => x.IsFaulted);
                if (faulted is not null) await faulted;
                GatewayConfiguration? offlineConfiguration = null;
                lock (_gate)
                {
                    // Offline restart is allowed only after a previously acknowledged installation, with the same key.
                    if (_scope is null && _applying is null && runtime.Configuration is null && _saved.Confirmed && !_saved.Blocked
                        && _saved.KeyStamp == cache.KeyStamp && _saved.Configuration is not null && Tick >= _runtimeRetryDue)
                    {
                        offlineConfiguration = _saved.Configuration;
                        BeginApplyLocked(offlineConfiguration, preserveConfirmation: true, stoppingToken);
                    }
                }
                var spool = await store.StatusAsync(stoppingToken);
                bool applying, faultedWorker;
                lock (_gate) { applying = _applying is not null; faultedWorker = runtime.HasFaultedWorker; }
                if (!applying && faultedWorker && spool.PendingBytes < options.MaxPendingBytes * options.CapacityWarnRatio && Tick >= _workerRetryDue)
                { runtime.RetryFaultedWorkers(); _workerRetryDue = Tick + 5000; }
                await WriteStatusAsync(spool, stoppingToken);
                await Task.Delay(50, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Do not log raw configuration, network bodies, or driver exceptions containing credentials.
            var location = string.Join(" > ", new System.Diagnostics.StackTrace(ex, false).GetFrames().Take(8).Select(x => x.GetMethod()?.DeclaringType?.FullName + "." + x.GetMethod()?.Name));
            Environment.ExitCode = 1; logger.LogError("网关无法安全启动或保存本地状态；保留数据目录，检查安装归属、密钥文件、磁盘及进程占用。失败类型 {FailureType}，位置 {FailureLocation}", ex.GetType().FullName, location);
            lifetime.StopApplication();
        }
        finally
        {
            if (lease is not null)
            {
                loopsCts.Cancel();
                if (loops is not null) { try { await Task.WhenAll(loops); } catch (Exception) { } }
                CancellationTokenSource? applyCancellation;
                lock (_gate) applyCancellation = _applyCancellation;
                applyCancellation?.Cancel();
                try { await StopCommandAsync(); } catch (Exception) { Environment.ExitCode = 1; }
                try { await StopEngineeringAsync(); } catch (Exception) { Environment.ExitCode = 1; }
                try { await StopReleaseAsync(); } catch (Exception) { Environment.ExitCode = 1; }
                Task<GatewaySavedState>? applying;
                lock (_gate) applying = _applying;
                try { if (applying is not null) await applying; } catch (Exception) { }
                // Hold the OS lease until the previous driver I/O has actually exited.
                await runtime.StopAsync();
                GatewaySession? session;
                lock (_gate) session = _session;
                if (session is not null)
                    try { await client.GoodbyeAsync(session.SessionId, CancellationToken.None); } catch (Exception) { }
                DisposeScopes();
                applyCancellation?.Dispose();
                _commandCancellation?.Dispose(); _engineeringCancellation?.Dispose(); _releaseCancellation?.Dispose(); lease.Dispose();
            }
        }
    }

    private bool IsScopeCurrent(SessionScope scope)
    {
        lock (_gate) return IsCurrentScopeLocked(scope);
    }

    private bool IsCurrentScopeLocked(SessionScope scope) => ReferenceEquals(_scope, scope) && _session?.SessionId == scope.SessionId;

    private static bool IsIdentityRejection(GatewayHttpException ex) =>
        ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || ex.StatusCode == HttpStatusCode.Conflict;

    private static string DescribeTransient(Exception ex) =>
        ex is GatewayHttpException http ? $"中心返回 HTTP {(int)http.StatusCode!}，待传数据保留" : "中心连接暂时不可用，待传数据保留";

    private void WakeHeartbeat()
    {
        try { if (_heartbeatWake.CurrentCount == 0) _heartbeatWake.Release(); }
        catch (SemaphoreFullException) { }
    }

    private async Task WaitHeartbeatAsync(long dueTick, CancellationToken ct)
    {
        var ms = dueTick - Tick;
        if (ms <= 0) return;
        await _heartbeatWake.WaitAsync((int)Math.Min(ms, int.MaxValue), ct);
    }

    private bool BlockBusy => Volatile.Read(ref _blockPending) != 0 || Volatile.Read(ref _blocking) != 0;

    // 心跳与会话生命周期独立运行：遥测、配置或命令通道的等待不会推迟租约续期与状态上报。
    private async Task RunHeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (BlockBusy) { await WaitHeartbeatAsync(Tick + 50, ct); continue; }
                SessionScope? scope; long leaseDeadline, heartbeatDue, retryDue;
                lock (_gate) { scope = _scope; leaseDeadline = _leaseDeadline; heartbeatDue = _heartbeatDue; retryDue = _sessionRetryDue; }
                if (scope is not null && Tick >= leaseDeadline)
                {
                    lock (_gate) { if (ReferenceEquals(_scope, scope)) _sessionRetryDue = Tick; }
                    InvalidateSession(scope);
                    continue;
                }
                if (scope is null || !IsScopeCurrent(scope))
                {
                    if (scope is not null) continue;
                    if (Tick < retryDue) { await WaitHeartbeatAsync(retryDue, ct); continue; }
                    await HelloAsync(ct);
                    continue;
                }
                if (Tick >= heartbeatDue)
                {
                    await SendHeartbeatAsync(scope, ct);
                    continue;
                }
                await WaitHeartbeatAsync(Math.Min(heartbeatDue, leaseDeadline), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private async Task HelloAsync(CancellationToken ct)
    {
        GatewaySession session;
        try { session = await client.HelloAsync(_instance, store.StreamId, ct); }
        catch (GatewayHttpException ex) when (ex.Code is "gateway.version_incompatible" or "gateway.data_version_incompatible")
        {
            var message = ex.Code == "gateway.data_version_incompatible"
                ? "网关数据版本与中心不兼容，中心已拒绝连接；请升级网关或中心使版本匹配"
                : "网关协议版本与中心不兼容，中心已拒绝连接；请升级网关或中心使版本匹配";
            lock (_gate)
            {
                _versionIncompatible = message; _online = false;
                _error = message; _sessionRetryDue = Tick + Math.Max(options.ConfigurationPollMs * 4, 10_000);
            }
            logger.LogError("网关版本不兼容，等待人工升级：{Code}", ex.Code);
            return;
        }
        catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
        {
            RequestBlock("中心拒绝网关身份或会话，采集已停止");
            lock (_gate) _sessionRetryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            HandleHelloTransient(ex);
            return;
        }
        if (!GatewayProtocol.IsProtocolCompatible(session.Version))
        {
            var message = $"中心会话协议版本 v{session.Version} 与网关不兼容，已拒绝使用该会话";
            lock (_gate)
            {
                _versionIncompatible = message; _online = false; _error = message;
                _sessionRetryDue = Tick + Math.Max(options.ConfigurationPollMs * 4, 10_000);
            }
            logger.LogError("中心会话协议版本不兼容：{Version}", session.Version);
            return;
        }
        var spool = await store.StatusAsync(ct);
        if (session.ReceivedThrough < spool.LastAcknowledged && options.HasFailover && session.ReceivedThrough < spool.NextSequence)
            // 主备切换：新主机复制到的接收序号可能落后于原主机已确认的序号；缺口数据已在原主机入库，新主机会接续并记审计。
            logger.LogWarning("中心 {Server} 的接收序号 {Received} 落后于已确认序号 {Acknowledged}（主备切换），从下一个未确认包继续", options.CurrentServer, session.ReceivedThrough, spool.LastAcknowledged);
        else if (session.ReceivedThrough < spool.LastAcknowledged || session.ReceivedThrough >= spool.NextSequence)
        {
            RequestBlockAndFail("中心与本地的持久接收序号不一致，保留队列并停止采集", new InvalidDataException("中心接收序号不一致"));
            return;
        }
        var duration = session.LeaseUntilTs - session.ServerTs;
        if (session.Version != GatewayProtocol.Version || session.SessionId == Guid.Empty || duration is < 1000 or > 120000 || session.ReceivedThrough < 0
            || session.ServerLoad is not null && !GatewayServerLoad.IsValid(session.ServerLoad, session.ServerTs))
            throw new InvalidDataException("中心会话响应无效");
        long epoch;
        lock (_gate) epoch = ++_sessionEpoch;
        var scope = new SessionScope(session.SessionId, epoch, ct);
        try
        {
            scope.Uploader = new GatewayTelemetryUploader(store, options.CurrentServer, options.GatewayId, options.Token, session.SessionId,
                options.AllowLoopbackHttp, options.HttpTimeoutMs, options.TelemetryUploadIntervalMs, () => IsScopeCurrent(scope),
                options.UploadBudget(), session.ServerLoad);
        }
        catch { scope.Dispose(); throw; }
        commands.TakeIdentityRejection();
        lock (_gate)
        {
            if (BlockBusy) { scope.Dispose(); return; }
            _scope = scope;
            _session = session;
            _checkedConfiguration = false;
            _leaseDeadline = Tick + duration;
            _heartbeatDue = 0; _configurationDue = 0;
            _uploadError = null;
            _versionIncompatible = null;
        }
    }

    private void HandleHelloTransient(Exception ex)
    {
        var rotate = options.HasFailover && (ex is not GatewayHttpException || ex is GatewayHttpException { StatusCode: HttpStatusCode.ServiceUnavailable });
        lock (_gate)
        {
            _online = false; _error = DescribeTransient(ex);
            _sessionRetryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
        }
        if (rotate)
        {
            // 当前中心不可达或为备机：换到另一节点重新握手。
            var previous = options.CurrentServer; var next = options.Rotate();
            logger.LogWarning("中心 {Server} 不可用或为备机，切换到 {Next}", previous, next);
        }
    }

    private async Task SendHeartbeatAsync(SessionScope scope, CancellationToken ct)
    {
        var spool = await store.StatusAsync(scope.Cts.Token);
        ScadaMetrics.RecordGatewayBacklog(options.GatewayId, spool.PendingBatches, spool.PendingBytes);
        var uploadBudget = scope.Uploader?.GetBudgetStatus();
        var storage = await store.GetStorageReportAsync(options.Thresholds(), ct: scope.Cts.Token, uploadBudget: uploadBudget);
        GatewayHeartbeat heartbeat; string? revision;
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            revision = _applying is null && _checkedConfiguration ? runtime.Configuration?.Revision : null;
            var reportError = _versionIncompatible
                ?? (runtime.HasFaultedWorker ? "采集任务异常暂停，待传数据保留" : (_applyFailure is null ? null : Redact(_applyFailure)));
            var health = BuildHealthLocked(spool, storage);
            var lifecycle = BuildLifecycleLocked(spool, storage, health);
            var capabilities = options.RemoteUpgradeEnabled ? GatewayProtocol.UpgradeAgentCapabilities : GatewayProtocol.AgentCapabilities;
            heartbeat = new(revision, spool.PendingBatches, spool.PendingBytes, spool.OldestTs,
                reportError, revision is null ? [] : SafeStatuses(), capabilities, storage, health, lifecycle, certificates?.Report());
        }
        GatewaySession reply;
        try { reply = await client.HeartbeatAsync(scope.SessionId, heartbeat, scope.Cts.Token); }
        catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
        {
            if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
            return;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) return;
            HandleHeartbeatTransient(scope, ex);
            return;
        }
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return; // 旧会话迟到的响应不得修改新会话状态
            AcceptSessionReplyLocked(scope, reply);
            _heartbeatDue = Tick + options.HeartbeatIntervalMs;
            _online = true; _error = null;
        }
        if (revision is not null) await TryConfirmAppliedRevisionAsync(scope, revision);
    }

    private void AcceptSessionReplyLocked(SessionScope scope, GatewaySession reply)
    {
        var duration = reply.LeaseUntilTs - reply.ServerTs;
        if (reply.Version != GatewayProtocol.Version || reply.SessionId != scope.SessionId || reply.SessionId == Guid.Empty
            || duration is < 1000 or > 120000 || reply.ReceivedThrough < 0
            || reply.ServerLoad is not null && !GatewayServerLoad.IsValid(reply.ServerLoad, reply.ServerTs)) throw new InvalidDataException("中心会话响应无效");
        _leaseDeadline = Tick + duration;
        _session = reply;
        scope.Uploader?.SetServerLoad(reply.ServerLoad);
    }

    private async Task TryConfirmAppliedRevisionAsync(SessionScope scope, string revision)
    {
        await _stateWriteGate.WaitAsync(CancellationToken.None);
        try
        {
            GatewayConfiguration? confirmed = null;
            lock (_gate)
            {
                if (!IsCurrentScopeLocked(scope) || _applying is not null || runtime.Configuration?.Revision != revision) return;
                var configuration = runtime.Configuration;
                if (configuration is null) return;
                if (!_saved.Confirmed || _saved.Blocked || _saved.KeyStamp != cache.KeyStamp || _saved.Configuration?.Revision != revision)
                {
                    // 只有心跳回执（中心核对通过）之后，当前运行的配置才成为"最后一次确认的配置"并覆盖缓存里的旧确认版本。
                    _saved = _saved with { Configuration = configuration, Confirmed = true, Blocked = false, KeyStamp = cache.KeyStamp };
                    if (_applyFailure is not null || _failedRevision is not null || _rejectUntil != 0) { _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0; }
                    confirmed = configuration;
                }
            }
            if (confirmed is not null)
            {
                GatewaySavedState snapshot; lock (_gate) snapshot = _saved;
                await cache.SaveAsync(snapshot, CancellationToken.None);
                await TryWriteConfirmedSnapshotAsync(confirmed, ScadaTime.NowMs());
            }
        }
        finally { _stateWriteGate.Release(); }
    }

    private void HandleHeartbeatTransient(SessionScope scope, Exception ex)
    {
        var retryAt = Tick + Backoff.Jitter(options.RetryDelayMs);
        var rotate = options.HasFailover && (ex is not GatewayHttpException || ex is GatewayHttpException { StatusCode: HttpStatusCode.ServiceUnavailable });
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            if (ex is GatewayHttpException { StatusCode: HttpStatusCode.BadRequest })
            { _checkedConfiguration = false; _configurationDue = retryAt; }
            _online = false; _error = DescribeTransient(ex);
            _heartbeatDue = retryAt;
        }
        if (rotate)
        {
            var previous = options.CurrentServer; var next = options.Rotate();
            if (InvalidateSession(scope))
            {
                lock (_gate) _sessionRetryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
                logger.LogWarning("中心 {Server} 不可用或为备机，切换到 {Next}", previous, next);
            }
        }
    }

    // 配置同步按配置周期独立调度：遥测上传卡顿或失败不会阻止新配置下发与生效。
    private async Task RunConfigurationLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SessionScope? scope; bool due;
                lock (_gate)
                {
                    scope = _scope;
                    due = scope is not null && IsCurrentScopeLocked(scope) && _applying is null && Tick >= _configurationDue;
                }
                if (scope is null || !due) { await Task.Delay(25, ct); continue; }
                string? known;
                lock (_gate)
                {
                    if (!IsCurrentScopeLocked(scope) || _applying is not null || Tick < _configurationDue) continue;
                    known = _saved.Confirmed && !_saved.Blocked && _saved.KeyStamp == cache.KeyStamp ? runtime.Configuration?.Revision : null;
                }
                GatewayConfiguration? configuration;
                try { configuration = await client.ConfigurationAsync(scope.SessionId, known, scope.Cts.Token); }
                catch (OperationCanceledException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleConfigurationTransient(scope, ex);
                    continue;
                }
                catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                {
                    if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                    continue;
                }
                catch (InvalidDataException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (!IsScopeCurrent(scope)) continue;
                    RequestBlockAndFail("中心配置响应无效，采集已停止", ex);
                    return;
                }
                catch (JsonException)
                {
                    if (!IsScopeCurrent(scope)) continue;
                    RequestBlock("中心配置响应无效，采集已停止");
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                {
                    if (ct.IsCancellationRequested) return;
                    if (!IsScopeCurrent(scope)) continue;
                    HandleConfigurationTransient(scope, ex);
                    continue;
                }
                bool wake = false;
                lock (_gate)
                {
                    if (!IsCurrentScopeLocked(scope)) continue; // 旧会话响应不得修改新会话或触发配置应用
                    _checkedConfiguration = true;
                    _configurationDue = Tick + options.ConfigurationPollMs;
                    if (configuration is null) { _heartbeatDue = 0; wake = true; }
                    else if (_saved.Configuration?.Revision == configuration.Revision || runtime.Configuration?.Revision == configuration.Revision)
                    {
                        // 中心下发的仍是本地保留的最后一次确认配置，或该配置刚应用成功、正在等待心跳确认：
                        // 不覆盖确认版本，也不在确认回执到达前重复停启。
                        // 若当前程序暂时启动不了它（典型：升级后驱动加载失败），按重试间隔保留确认状态再试。
                        if (runtime.Configuration is null && _applying is null && Tick >= _runtimeRetryDue)
                            BeginApplyLocked(configuration, preserveConfirmation: true, ct);
                    }
                    else if (_failedRevision != configuration.Revision || Tick >= _rejectUntil)
                    {
                        // Stop old acquisition before validating or persisting a newly issued configuration.
                        BeginApplyLocked(configuration, preserveConfirmation: false, ct);
                    }
                }
                if (wake) WakeHeartbeat();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private void HandleConfigurationTransient(SessionScope scope, Exception ex)
    {
        var retryAt = Tick + Backoff.Jitter(options.RetryDelayMs);
        var invalidRequest = ex is GatewayHttpException { StatusCode: HttpStatusCode.BadRequest };
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            if (invalidRequest) { _checkedConfiguration = false; _heartbeatDue = retryAt; }
            _error = DescribeTransient(ex);
            _configurationDue = retryAt;
        }
        if (invalidRequest) WakeHeartbeat();
    }

    // 遥测上传独立限速、独立重试；失败只影响上传队列，不阻塞心跳与配置同步。
    private async Task RunTelemetryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SessionScope? scope; GatewayTelemetryUploader? uploader;
                lock (_gate)
                {
                    scope = _scope; uploader = scope?.Uploader;
                    if (scope is null || uploader is null || !IsCurrentScopeLocked(scope)) { scope = null; uploader = null; }
                }
                if (scope is null || uploader is null) { await Task.Delay(25, ct); continue; }
                bool uploaded;
                try { uploaded = await uploader.UploadNextAsync(scope.Cts.Token); }
                catch (OperationCanceledException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleTelemetryTransient(scope, ex);
                    await DelayWithinSessionAsync(scope, ct);
                    continue;
                }
                catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                {
                    if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidDataException or ObjectDisposedException)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleTelemetryTransient(scope, ex);
                    await DelayWithinSessionAsync(scope, ct);
                    continue;
                }
                if (!IsScopeCurrent(scope)) continue; // 旧会话结果（含未确认响应）直接丢弃
                lock (_gate) { if (IsCurrentScopeLocked(scope)) _uploadError = null; }
                if (!uploaded) await Task.Delay(100, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private void HandleTelemetryTransient(SessionScope scope, Exception ex)
    {
        var message = ex is GatewayHttpException http
            ? $"遥测上传失败（中心返回 HTTP {(int)http.StatusCode!}），待传数据保留"
            : "遥测上传暂时不可用，待传数据保留";
        lock (_gate) { if (IsCurrentScopeLocked(scope)) _uploadError = Redact(message); }
    }

    private async Task DelayWithinSessionAsync(SessionScope scope, CancellationToken ct)
    {
        try { await Task.Delay(Backoff.Jitter(options.RetryDelayMs), scope.Cts.Token); }
        catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
    }

    private async Task RunCommandsLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Task? completed = null; SessionScope? completedScope = null;
                lock (_gate)
                {
                    if (_commandTask is { IsCompleted: true })
                    { completed = _commandTask; completedScope = _commandTaskScope; _commandTask = null; }
                }
                if (completed is not null)
                {
                    try { await completed; }
                    catch (OperationCanceledException) { }
                }
                if (commands.TakeIdentityRejection())
                {
                    SessionScope? rejected; SessionScope? ownerScope;
                    lock (_gate) { rejected = _scope; ownerScope = _commandTask is not null ? _commandTaskScope : completedScope; }
                    if (rejected is not null && IsScopeCurrent(rejected) && (ownerScope is null || ReferenceEquals(ownerScope, rejected)))
                    {
                        InvalidateSession(rejected);
                        RequestBlock("命令通道拒绝网关身份或会话，采集已停止");
                    }
                }
                SessionScope? scope; bool reportDue;
                lock (_gate)
                {
                    scope = _scope;
                    if (scope is not null && !IsCurrentScopeLocked(scope)) scope = null;
                    reportDue = scope is not null && Tick >= _commandReportDue;
                }
                if (scope is null) { await Task.Delay(25, ct); continue; }
                if (reportDue)
                {
                    try { await commands.ReportPendingAsync(scope.SessionId, scope.Cts.Token); }
                    catch (OperationCanceledException ex)
                    {
                        if (ct.IsCancellationRequested) return;
                        if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                        HandleCommandTransient(scope, ex);
                        continue;
                    }
                    catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                    {
                        if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                        continue;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                    {
                        if (ct.IsCancellationRequested) return;
                        if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                        HandleCommandTransient(scope, ex);
                        continue;
                    }
                }
                bool poll; long pollStarted = 0;
                lock (_gate)
                {
                    poll = IsCurrentScopeLocked(scope) && _applying is null && _commandTask is null && _checkedConfiguration && _saved.Confirmed
                        && !_saved.Blocked && !runtime.HasFaultedWorker && Tick >= _commandsDue;
                    if (poll) pollStarted = Tick;
                }
                if (!poll) { await Task.Delay(25, ct); continue; }
                GatewayCommandOffers offers;
                try { offers = await client.CommandsAsync(scope.SessionId, scope.Cts.Token); }
                catch (OperationCanceledException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleCommandTransient(scope, ex);
                    continue;
                }
                catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                {
                    if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleCommandTransient(scope, ex);
                    continue;
                }
                if (!IsScopeCurrent(scope)) continue;
                if (offers.ServerTs < 1 || offers.Commands is null || offers.Commands.Count > 1) throw new InvalidDataException("命令领取响应无效");
                bool prune;
                lock (_gate)
                {
                    if (!IsCurrentScopeLocked(scope)) continue;
                    _commandsDue = Tick + 250;
                    prune = Tick >= _commandPruneDue;
                }
                if (prune)
                {
                    await store.PruneAcknowledgedCommandsAsync(offers.ServerTs, ct: scope.Cts.Token);
                    lock (_gate) _commandPruneDue = Tick + 60000;
                }
                if (offers.Commands.Count == 1)
                {
                    lock (_gate)
                    {
                        if (IsCurrentScopeLocked(scope) && _applying is null && _commandTask is null && _checkedConfiguration && _saved.Confirmed
                            && !_saved.Blocked && !runtime.HasFaultedWorker)
                        {
                            _commandCancellation?.Dispose();
                            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(scope.Cts.Token);
                            _commandCancellation = cancellation; _commandTaskScope = scope;
                            var command = offers.Commands[0]; var sessionId = scope.SessionId; var token = cancellation.Token;
                            var serverNow = offers.ServerTs + Tick - pollStarted;
                            _commandTask = Task.Run(() => commands.ExecuteAsync(command, sessionId, serverNow, token), token);
                        }
                    }
                }
                await Task.Delay(25, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private void HandleCommandTransient(SessionScope scope, Exception ex)
    {
        var retryAt = Tick + Backoff.Jitter(options.RetryDelayMs);
        var invalidRequest = ex is GatewayHttpException { StatusCode: HttpStatusCode.BadRequest };
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            if (invalidRequest) { _checkedConfiguration = false; _heartbeatDue = retryAt; _configurationDue = retryAt; }
            _error = DescribeTransient(ex);
            _commandsDue = retryAt; _commandReportDue = retryAt;
        }
        if (invalidRequest) WakeHeartbeat();
    }

    private async Task RunEngineeringLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SessionScope? scope; bool capability;
                lock (_gate)
                {
                    scope = _scope;
                    capability = scope is not null && IsCurrentScopeLocked(scope) && _session?.Capabilities?.Contains(GatewayProtocol.EngineeringCapability) == true;
                }
                if (scope is null || !capability) { await Task.Delay(25, ct); continue; }
                Task<GatewayEngineeringReply>? completed = null; long completedEpoch = 0;
                lock (_gate)
                {
                    if (_engineeringTask is { IsCompleted: true }) { completed = _engineeringTask; completedEpoch = _engineeringEpoch; }
                }
                if (completed is not null)
                {
                    var reply = await completed;
                    bool report;
                    lock (_gate)
                    {
                        if (!ReferenceEquals(_engineeringTask, completed)) report = false;
                        else if (IsCurrentScopeLocked(scope) && completedEpoch != 0 && completedEpoch == scope.Epoch) report = true;
                        else { _engineeringTask = null; _engineeringRequest = null; _engineeringEpoch = 0; report = false; }
                    }
                    if (report)
                    {
                        try
                        {
                            var ack = await client.ReportEngineeringAsync(scope.SessionId, reply, scope.Cts.Token);
                            if (ack.Id != reply.Id) throw new InvalidDataException("工程回执确认标识不匹配");
                            lock (_gate)
                            {
                                if (ReferenceEquals(_engineeringTask, completed) && IsCurrentScopeLocked(scope))
                                { _engineeringTask = null; _engineeringRequest = null; _engineeringEpoch = 0; }
                            }
                        }
                        catch (OperationCanceledException ex)
                        {
                            if (ct.IsCancellationRequested) return;
                            if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                            lock (_gate) { if (IsCurrentScopeLocked(scope)) _error = DescribeTransient(ex); }
                            await DelayWithinSessionAsync(scope, ct);
                        }
                        catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                        {
                            if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                            continue;
                        }
                        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                        {
                            if (ct.IsCancellationRequested) return;
                            if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                            lock (_gate) { if (IsCurrentScopeLocked(scope)) _error = DescribeTransient(ex); }
                            await DelayWithinSessionAsync(scope, ct);
                            continue;
                        }
                    }
                    continue;
                }
                bool poll; Guid? active;
                lock (_gate)
                {
                    poll = IsCurrentScopeLocked(scope) && _applying is null && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked && Tick >= _engineeringDue;
                    active = IsCurrentScopeLocked(scope) && _engineeringEpoch != 0 && _engineeringEpoch == scope.Epoch ? _engineeringRequest?.Id : null;
                }
                if (!poll) { await Task.Delay(25, ct); continue; }
                var started = Tick;
                GatewayEngineeringOffer offer;
                try { offer = await client.EngineeringAsync(scope.SessionId, active, scope.Cts.Token); }
                catch (OperationCanceledException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleEngineeringTransient(scope, ex);
                    continue;
                }
                catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                {
                    if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleEngineeringTransient(scope, ex);
                    continue;
                }
                if (!IsScopeCurrent(scope)) continue;
                lock (_gate)
                {
                    if (!IsCurrentScopeLocked(scope)) continue;
                    _engineeringDue = Tick + 250;
                    if (offer.CancelledRequest is not null && _engineeringEpoch != 0 && _engineeringEpoch == scope.Epoch && offer.CancelledRequest == _engineeringRequest?.Id) _engineeringCancellation?.Cancel();
                    if (offer.Request is { } request)
                    {
                        if (_engineeringEpoch != 0 && _engineeringEpoch == scope.Epoch && _engineeringRequest is not null)
                        {
                            if (JsonSerializer.Serialize(_engineeringRequest, GatewayProtocol.Json) != JsonSerializer.Serialize(request, GatewayProtocol.Json)) throw new InvalidDataException("在途工程请求内容已变化");
                        }
                        else if (_engineeringTask is null && _applying is null && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked)
                        {
                            _engineeringCancellation?.Dispose(); _engineeringCancellation = CancellationTokenSource.CreateLinkedTokenSource(scope.Cts.Token);
                            _engineeringRequest = request; _engineeringEpoch = scope.Epoch;
                            var token = _engineeringCancellation.Token;
                            var serverNow = offer.ServerTs + Tick - started;
                            _engineeringTask = Task.Run(() => engineering.ExecuteAsync(request, serverNow, token), token);
                        }
                    }
                }
                await Task.Delay(25, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private void HandleEngineeringTransient(SessionScope scope, Exception ex)
    {
        var retryAt = Tick + Backoff.Jitter(options.RetryDelayMs);
        var invalidRequest = ex is GatewayHttpException { StatusCode: HttpStatusCode.BadRequest };
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            if (invalidRequest) { _checkedConfiguration = false; _heartbeatDue = retryAt; _configurationDue = retryAt; }
            _error = DescribeTransient(ex);
            _engineeringDue = retryAt;
        }
        if (invalidRequest) WakeHeartbeat();
    }

    // 远程升级/回退独立轮询。下载阶段跟随当前会话取消，真正进入本地升级/回退后由 GatewayReleaseManager
    // 持续落盘阶段并在失败时自动执行回退；最终结果在重连后通过本地终态记录幂等重报。
    private async Task RunReleaseLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Task<GatewayReleaseRun>? completed = null;
                lock (_gate)
                {
                    if (_releaseTask is { IsCompleted: true })
                    {
                        completed = _releaseTask; _releaseTask = null;
                        _releaseOperation = null; _releasePhase = null; _releaseEpoch = 0; _releaseError = null;
                    }
                }
                if (completed is not null)
                {
                    try
                    {
                        var run = await completed;
                        if (!run.Reported) { lock (_gate) _releaseDue = Tick + Backoff.Jitter(options.RetryDelayMs); }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        lock (_gate) { _releaseDue = Tick + Backoff.Jitter(options.RetryDelayMs); _error = Redact($"远程升级操作执行失败：{ex.Message}"); }
                    }
                    continue;
                }
                if (!options.RemoteUpgradeEnabled || releases is null) { await Task.Delay(100, ct); continue; }
                SessionScope? scope; bool poll; Guid? active;
                lock (_gate)
                {
                    scope = _scope;
                    poll = scope is not null && IsCurrentScopeLocked(scope) && _applying is null && _releaseTask is null
                        && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked && Tick >= _releaseDue;
                    active = scope is not null && IsCurrentScopeLocked(scope) && _releaseEpoch != 0 && _releaseEpoch == scope.Epoch
                        ? _releaseOperation?.Id : null;
                }
                if (scope is null || !poll) { await Task.Delay(25, ct); continue; }
                var started = Tick;
                GatewayReleaseOffer offer;
                try { offer = await client.ReleaseOperationAsync(scope.SessionId, active, scope.Cts.Token); }
                catch (OperationCanceledException ex)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleReleaseTransient(scope, ex);
                    continue;
                }
                catch (GatewayHttpException ex) when (IsIdentityRejection(ex))
                {
                    if (IsScopeCurrent(scope)) { InvalidateSession(scope); RequestBlock("中心拒绝网关身份或会话，采集已停止"); }
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
                {
                    if (ct.IsCancellationRequested) return;
                    if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) continue;
                    HandleReleaseTransient(scope, ex);
                    continue;
                }
                if (!IsScopeCurrent(scope)) continue;
                if (offer.ServerTs < 1) throw new InvalidDataException("升级操作领取响应无效");
                lock (_gate)
                {
                    if (!IsCurrentScopeLocked(scope)) continue;
                    _releaseDue = Tick + 500;
                    if (offer.Operation is { } operation)
                    {
                        if (_releaseOperation is not null && _releaseEpoch == scope.Epoch)
                        {
                            if (_releaseOperation.Id != operation.Id)
                                throw new InvalidDataException("在途升级操作已被替换");
                        }
                        else if (_releaseTask is null && _applying is null && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked)
                        {
                            _releaseCancellation?.Dispose();
                            _releaseCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            _releaseOperation = operation; _releaseEpoch = scope.Epoch; _releasePhase = "Accepted"; _releaseError = null;
                            var token = _releaseCancellation.Token;
                            var serverNow = offer.ServerTs + Tick - started;
                            _releaseTask = Task.Run(() => ProcessReleaseAsync(scope, operation, serverNow, token), token);
                        }
                    }
                }
                await Task.Delay(25, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
        }
    }

    private async Task<GatewayReleaseRun> ProcessReleaseAsync(SessionScope scope, GatewayReleaseOperation operation, long serverNow, CancellationToken ct)
    {
        if (operation.ExpiresTs < serverNow)
        {
            var expired = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.Failed, "升级操作已过期", null, "release_expired");
            return new(expired, await TryReportReleaseAsync(scope, expired, scope.Cts.Token));
        }
        if (releases is null)
        {
            var unsupported = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.Failed, "网关未安装远程升级执行器", null, "upgrade_disabled");
            return new(unsupported, await TryReportReleaseAsync(scope, unsupported, scope.Cts.Token));
        }
        try
        {
            // 新版本进程重启后在旧操作尚未上报结果前重新领取：当前程序版本已是目标版本，直接幂等补报成功，绝不重复升级或误回退。
            if (operation.Kind == GatewayReleaseOperationKinds.Upgrade
                && string.Equals(operation.TargetVersion, GatewayProtocol.AgentVersion, StringComparison.Ordinal))
            {
                var restarted = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.Succeeded,
                    "新版本已启动并重新握手，补报升级成功", GatewayProtocol.AgentVersion);
                UpdateReleasePhase(operation.Id, restarted.Phase, restarted.Message);
                return new(restarted, await TryReportReleaseAsync(scope, restarted, scope.Cts.Token));
            }
            var prior = await releases.TryGetFinishedAsync(operation.Id, ct);
            if (prior is not null)
            {
                UpdateReleasePhase(operation.Id, prior.Phase, prior.Message);
                return new(prior, await TryReportReleaseAsync(scope, prior, scope.Cts.Token));
            }
            UpdateReleasePhase(operation.Id, "Accepted", "网关已接受升级操作");
            var accepted = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.Accepted, "网关已接受升级操作");
            if (!await TryReportReleaseAsync(scope, accepted, scope.Cts.Token))
                return new(accepted, false);
            if (operation.Kind == GatewayReleaseOperationKinds.Upgrade)
            {
                if (string.IsNullOrWhiteSpace(operation.DownloadPath))
                    throw new InvalidDataException("升级操作缺少发布包下载路径");
                UpdateReleasePhase(operation.Id, "Downloading", "正在下载发布包");
                await client.DownloadReleaseAsync(scope.SessionId, operation.DownloadPath, releases.DownloadPath(operation.Id),
                    options.MaxRemoteReleaseBytes, scope.Cts.Token);
            }
            var report = await releases.ExecuteAsync(operation, async (progress, _) =>
            {
                UpdateReleasePhase(operation.Id, progress.Phase, progress.Message);
                await TryReportReleaseAsync(scope, progress, scope.Cts.Token);
            }, ct);
            UpdateReleasePhase(operation.Id, report.Phase, report.Message);
            return new(report, await TryReportReleaseAsync(scope, report, scope.Cts.Token));
        }
        catch (OperationCanceledException) when (scope.Cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // 下载期间会话断开：不上报终态，等重连后由中心重新提供同一操作。
            return new(new(operation.Id, GatewayReleaseReportPhases.Failed, "下载被会话中断，等待重连后续传", null, "download_interrupted"), false);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or InvalidDataException or UnauthorizedAccessException or GatewayHttpException)
        {
            // 发布包校验失败或下载永久错误：向中心报告失败；若已知进入过 Applying，则不得伪报为未执行。
            var phase = UnderLock(() => _releaseOperation?.Id == operation.Id ? _releasePhase : null);
            var interrupted = phase is GatewayReleaseReportPhases.Applying or GatewayReleaseReportPhases.RollingBack;
            var report = new GatewayReleaseReport(operation.Id,
                interrupted ? GatewayReleaseReportPhases.Failed : GatewayReleaseReportPhases.Failed,
                interrupted ? "升级通道中断，结果未知，请现场核对版本" : $"升级准备失败：{Redact(ex.Message)}",
                null, interrupted ? "upgrade_result_unknown" : "release_prepare_failed");
            var reported = !scope.Cts.IsCancellationRequested && await TryReportReleaseAsync(scope, report, scope.Cts.Token);
            return new(report, reported);
        }
    }

    private async Task<bool> TryReportReleaseAsync(SessionScope scope, GatewayReleaseReport report, CancellationToken ct)
    {
        if (scope.Cts.IsCancellationRequested || !IsScopeCurrent(scope)) return false;
        try
        {
            var safe = report.Message is null ? report : report with { Message = Redact(report.Message) };
            var ack = await client.ReportReleaseAsync(scope.SessionId, safe, ct);
            if (ack.OperationId != report.OperationId) throw new InvalidDataException("升级回执确认标识不匹配");
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (GatewayHttpException ex) when (IsIdentityRejection(ex)) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidDataException) { return false; }
    }

    private void UpdateReleasePhase(Guid operationId, string phase, string? error)
    {
        lock (_gate)
        {
            if (_releaseOperation?.Id != operationId) return;
            _releasePhase = phase; _releaseError = error is null ? null : Redact(error);
        }
    }

    private T UnderLock<T>(Func<T> read)
    {
        lock (_gate) return read();
    }

    private void HandleReleaseTransient(SessionScope scope, Exception ex)
    {
        var retryAt = Tick + Backoff.Jitter(options.RetryDelayMs);
        lock (_gate)
        {
            if (!IsCurrentScopeLocked(scope)) return;
            _error = DescribeTransient(ex);
            _releaseDue = retryAt;
        }
    }

    private bool InvalidateSession(SessionScope? expected = null)
    {
        SessionScope old;
        GatewayTelemetryUploader? uploader;
        CancellationTokenSource? commandCancellation, engineeringCancellation;
        lock (_gate)
        {
            if (_scope is null) return false;
            if (expected is not null && !ReferenceEquals(_scope, expected)) return false;
            old = _scope;
            _scope = null; _session = null; _checkedConfiguration = false; _online = false; _heartbeatDue = 0;
            uploader = old.Uploader; old.Uploader = null;
            commandCancellation = _commandCancellation; engineeringCancellation = _engineeringCancellation;
            _retiredScopes.Add(old);
        }
        // 会话失效时统一取消旧会话下的心跳、配置、遥测、命令与工程任务；任务完成前保留字段，供 Stop* 等待其真实退出。
        try { old.Cts.Cancel(); } catch (Exception ex) when (ex is AggregateException or ObjectDisposedException) { }
        try { commandCancellation?.Cancel(); } catch (Exception ex) when (ex is AggregateException or ObjectDisposedException) { }
        try { engineeringCancellation?.Cancel(); } catch (Exception ex) when (ex is AggregateException or ObjectDisposedException) { }
        uploader?.Dispose();
        commands.TakeIdentityRejection();
        WakeHeartbeat();
        return true;
    }

    private void DisposeScopes()
    {
        List<SessionScope> scopes;
        lock (_gate)
        {
            scopes = new(_retiredScopes); _retiredScopes.Clear();
            if (_scope is not null) { scopes.Add(_scope); _scope = null; }
        }
        foreach (var scope in scopes) { try { scope.Dispose(); } catch (Exception) { } }
    }

    private bool TryTakeBlockRequest(out string? reason, out Exception? fatal)
    {
        lock (_gate)
        {
            reason = null; fatal = null;
            if (Volatile.Read(ref _blockPending) == 0) return false;
            reason = _blockReason ?? "中心拒绝网关身份或会话，采集已停止";
            fatal = _fatalAfterBlock;
            _blockReason = null; _fatalAfterBlock = null;
            Volatile.Write(ref _blockPending, 0);
            return true;
        }
    }

    private void RequestBlock(string error)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _blocking) != 0) return;
            _blockReason ??= error; Volatile.Write(ref _blockPending, 1);
        }
        WakeHeartbeat();
    }

    private void RequestBlockAndFail(string error, Exception fatal)
    {
        lock (_gate)
        {
            _blockReason ??= error; _fatalAfterBlock ??= fatal; Volatile.Write(ref _blockPending, 1);
        }
        WakeHeartbeat();
    }

    private void BeginApplyLocked(GatewayConfiguration configuration, bool preserveConfirmation, CancellationToken ct)
    {
        _applyCancellation?.Dispose(); _applyCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _applyingRevision = configuration.Revision; _applyPreservesConfirmation = preserveConfirmation;
        var token = _applyCancellation.Token;
        _applying = Task.Run(() => ApplyAsync(configuration, preserveConfirmation, token));
    }

    private async Task<GatewaySavedState> ApplyAsync(GatewayConfiguration configuration, bool preserveConfirmation, CancellationToken ct)
    {
        // Revoke offline restart permission before waiting for potentially slow old driver I/O.
        // 注意 Configuration（最后一次确认的配置）保持不变：只有新配置启动成功且被中心心跳确认后才覆盖它。
        if (!preserveConfirmation) await SaveStateAsync(saved => saved.Confirmed ? saved with { Confirmed = false } : saved, ct);
        await StopCommandAsync();
        await StopEngineeringAsync();
        await runtime.StopAsync();
        runtime.Validate(configuration);
        await SaveStateAsync(saved => saved with { KeyStamp = cache.KeyStamp }, ct);
        await runtime.StartAsync(configuration, ct);
        lock (_gate) return _saved;
    }

    private async Task SaveStateAsync(Func<GatewaySavedState, GatewaySavedState> mutate, CancellationToken ct)
    {
        await _stateWriteGate.WaitAsync(ct);
        try
        {
            GatewaySavedState next;
            lock (_gate)
            {
                next = mutate(_saved);
                if (ReferenceEquals(next, _saved) || next == _saved) return;
                _saved = next;
            }
            await cache.SaveAsync(next, ct);
        }
        finally { _stateWriteGate.Release(); }
    }

    private async Task CompleteApplyAsync()
    {
        Task<GatewaySavedState>? task; bool preserve;
        lock (_gate) { task = _applying; preserve = _applyPreservesConfirmation; }
        if (task?.IsCompleted != true) return;
        try
        {
            var saved = await task;
            lock (_gate)
            {
                if (!ReferenceEquals(_applying, task)) return;
                _saved = saved;
                _heartbeatDue = 0; _error = null;
                _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0;
                _applying = null;
            }
            WakeHeartbeat();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or CryptographicException or InvalidOperationException or NotSupportedException)
        {
            await runtime.StopAsync();
            var detail = Redact(ex.Message);
            lock (_gate)
            {
                if (!ReferenceEquals(_applying, task)) return;
                _applyFailure = detail; _heartbeatDue = 0;
                if (preserve) _runtimeRetryDue = Tick + Math.Max(options.RetryDelayMs * 5, 1000);
                else { _failedRevision = _applyingRevision; _rejectUntil = Tick + Math.Max(options.ConfigurationPollMs * 4, 2000); }
            }
            if (!preserve)
            {
                // 中心新下发的配置无法应用：它已取代旧配置（可能停用了设备），不能继续沿用旧配置采集。
                await SaveStateAsync(saved => saved with { Confirmed = false, Blocked = true }, CancellationToken.None);
                lock (_gate) { if (ReferenceEquals(_applying, task)) _error = "中心配置无效或无法启动，采集已停止"; }
            }
            lock (_gate) { if (ReferenceEquals(_applying, task)) _applying = null; }
            WakeHeartbeat();
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { if (ReferenceEquals(_applying, task)) _applying = null; }
        }
    }

    private async Task BlockAsync(string error)
    {
        InvalidateSession();
        CancellationTokenSource? applyCancellation;
        lock (_gate) applyCancellation = _applyCancellation;
        applyCancellation?.Cancel();
        // Persist denial before waiting for a driver that may be slow to cancel.
        await SaveStateAsync(saved => saved with { Confirmed = false, Blocked = true }, CancellationToken.None);
        lock (_gate)
        {
            _error = error;
            _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0;
            _sessionRetryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
        }
        await StopCommandAsync();
        await StopEngineeringAsync();
        Task<GatewaySavedState>? applying;
        lock (_gate) applying = _applying;
        if (applying is not null)
        {
            try { await applying; } catch (Exception) { }
            lock (_gate) { if (ReferenceEquals(_applying, applying)) _applying = null; }
        }
        await runtime.StopAsync();
        WakeHeartbeat();
    }

    private async Task StopCommandAsync()
    {
        CancellationTokenSource? cancellation; Task? task;
        lock (_gate) { cancellation = _commandCancellation; _commandCancellation = null; task = _commandTask; _commandTask = null; }
        cancellation?.Cancel();
        if (task is not null) { try { await task; } catch (OperationCanceledException) { } }
        cancellation?.Dispose();
    }

    private async Task StopEngineeringAsync()
    {
        CancellationTokenSource? cancellation; Task? task;
        lock (_gate) { cancellation = _engineeringCancellation; _engineeringCancellation = null; task = _engineeringTask; }
        cancellation?.Cancel();
        if (task is not null) await task;
        lock (_gate)
        {
            if (task is null || ReferenceEquals(_engineeringTask, task)) { _engineeringTask = null; _engineeringRequest = null; _engineeringEpoch = 0; }
        }
        cancellation?.Dispose();
    }

    private async Task StopReleaseAsync()
    {
        CancellationTokenSource? cancellation; Task<GatewayReleaseRun>? task;
        lock (_gate) { cancellation = _releaseCancellation; _releaseCancellation = null; task = _releaseTask; }
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        if (task is not null)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }
        cancellation?.Dispose();
        lock (_gate)
        {
            if (task is null || ReferenceEquals(_releaseTask, task))
            { _releaseTask = null; _releaseOperation = null; _releasePhase = null; _releaseEpoch = 0; }
        }
    }

    private string Redact(string? value)
    {
        var result = (value ?? "").Replace(options.Token, "[redacted]", StringComparison.Ordinal);
        foreach (var item in (_saved.Configuration?.Devices ?? []).Concat(runtime.Configuration?.Devices ?? []))
            if (!string.IsNullOrEmpty(item.OpcPassword)) result = result.Replace(item.OpcPassword, "[redacted]", StringComparison.Ordinal);
        return result.Length > 1000 ? result[..1000] : result;
    }

    private IReadOnlyList<CollectorDeviceStatus> SafeStatuses() => runtime.Statuses.Select(x => x with { Error = x.Error is null ? null : Redact(x.Error) }).ToArray();

    private GatewayLifecycleStatus BuildLifecycleLocked(GatewaySpoolStatus spool, GatewayStorageReport storage, GatewayHostHealth health)
    {
        var certificate = certificates?.Report();
        var phase = _releasePhase;
        var operation = _releaseOperation;
        var upgradePending = operation?.Kind == GatewayReleaseOperationKinds.Upgrade && phase is null or "Accepted" or "Downloading" or "Staging";
        var upgradeActive = operation?.Kind == GatewayReleaseOperationKinds.Upgrade && phase == GatewayReleaseReportPhases.Applying;
        var rollbackActive = phase == GatewayReleaseReportPhases.RollingBack
            || operation?.Kind == GatewayReleaseOperationKinds.Rollback && phase is null or "Accepted" or GatewayReleaseReportPhases.Applying;
        var input = new GatewayLifecycleInput(
            HasConfirmedConfiguration: _saved.Confirmed && !_saved.Blocked && _saved.KeyStamp == cache.KeyStamp && _saved.Configuration is not null,
            Blocked: _saved.Blocked,
            VersionIncompatible: _versionIncompatible is not null,
            UpgradePending: upgradePending,
            UpgradeActive: upgradeActive,
            RollbackActive: rollbackActive,
            Connected: _online && _session is not null && _scope is not null,
            ConfigurationApplying: _applying is not null,
            AcquisitionValid: health.AcquisitionValid.Ok,
            UploadSmooth: health.UploadSmooth.Ok,
            CommandDispatchAllowed: health.CommandDispatchAllowed.Ok,
            StoragePaused: storage.ActivePause is not null,
            StorageWarning: storage.Level is GatewayCapacityLevels.Warning or GatewayCapacityLevels.Full,
            CertificateExpiring: certificate?.ExpiringSoon == true,
            CertificateExpired: certificate?.Expired == true,
            BackfillActive: storage.Backfill?.State == GatewayRecoveryStates.Recovering,
            PendingBatches: spool.PendingBatches,
            HasFaultedWorker: runtime.HasFaultedWorker);
        var state = GatewayLifecycleStateMachine.Resolve(input);
        var reason = state == GatewayLifecycleStates.Ready ? null
            : _versionIncompatible
            ?? _releaseError
            ?? (state == GatewayLifecycleStates.Failed && certificate?.Expired == true ? certificate.Warning : null)
            ?? _applyFailure
            ?? _error
            ?? _uploadError
            ?? (state switch
            {
                GatewayLifecycleStates.UpgradePending => "等待网关执行远程升级",
                GatewayLifecycleStates.Upgrading => "正在执行远程升级",
                GatewayLifecycleStates.Rollback => "正在回退到上一版本",
                GatewayLifecycleStates.Provisioning => "等待中心下发并确认初始配置",
                GatewayLifecycleStates.Offline => "中心暂不可达，按本地策略继续缓存数据",
                GatewayLifecycleStates.Syncing => "正在按补传预算恢复离线积压数据",
                GatewayLifecycleStates.Degraded => health.AcquisitionValid.Detail ?? health.UploadSmooth.Detail
                    ?? health.ConfigurationUsable.Detail ?? "网关部分能力降级",
                GatewayLifecycleStates.Failed => "网关进入失败保护状态",
                _ => null
            });
        var detailed = _applying is not null ? "ApplyingConfiguration" : _saved.Blocked ? "Blocked" : storage.ActivePause is not null ? "StoragePaused"
            : runtime.HasFaultedWorker ? "AcquisitionPaused" : _applyFailure is not null && runtime.Configuration is null ? "AcquisitionStartFailed"
            : _online ? "Running" : runtime.Configuration is not null ? "OfflineCollecting" : "Connecting";
        return GatewayLifecycleStateMachine.Build(input, ScadaTime.NowMs(), reason, GatewayProtocol.AgentVersion,
            operation?.TargetVersion, operation?.FromVersion, operation?.Id.ToString("D"), detailed);
    }

    // 五态各自独立判定：进程活着（能写出状态即持有租约的当前进程）、配置可用、采集有效、上传畅通、允许下发。
    private GatewayHostHealth BuildHealthLocked(GatewaySpoolStatus spool, GatewayStorageReport? storage)
    {
        var configOk = _applying is null && !_saved.Blocked && _saved.Confirmed && _saved.KeyStamp == cache.KeyStamp
            && _saved.Configuration is not null && (runtime.Configuration is null || runtime.Configuration.Revision == _saved.Configuration.Revision);
        var running = _applying is null && runtime.Configuration is not null;
        var faulted = runtime.HasFaultedWorker;
        var storagePaused = storage?.ActivePause is not null;
        var acquisitionOk = running && !faulted && !storagePaused;
        var uploadOk = _online && _session is not null && _scope?.Uploader is not null && spool.PendingBytes < options.MaxPendingBytes && _uploadError is null;
        var commandOk = configOk && acquisitionOk && _online && _session is not null && _checkedConfiguration;
        var configDetail = configOk ? null
            : _applying is not null ? "正在应用配置"
            : _saved.Blocked ? "配置已被阻止，等待中心重新确认"
            : _saved.Configuration is null ? "尚无经中心确认的配置"
            : _saved.KeyStamp != cache.KeyStamp ? "网关密钥已变化，等待重新确认配置"
            : !_saved.Confirmed ? "配置尚未被中心确认"
            : "当前运行配置与最后一次确认的配置不一致";
        var acquisitionDetail = acquisitionOk ? null
            : !running ? (_applyFailure ?? (_applying is not null ? "正在应用配置" : "采集尚未启动"))
            : faulted ? "设备采集任务启动失败，待传数据保留"
            : "存储空间不足，采集已暂停";
        var uploadDetail = uploadOk ? null
            : _uploadError is not null ? _uploadError
            : !_online || _session is null ? "中心连接暂时不可用，待传数据保留"
            : "待传队列已满，上传受阻";
        var commandDetail = commandOk ? null
            : !configOk ? configDetail
            : !acquisitionOk ? acquisitionDetail
            : "中心尚未连接或会话未建立";
        return new GatewayHostHealth(
            new(true, $"进程运行中，实例 {_instance:N}"),
            new(configOk, configDetail),
            new(acquisitionOk, acquisitionDetail),
            new(uploadOk, uploadDetail),
            new(commandOk, commandDetail),
            ScadaTime.NowMs());
    }

    private async Task TryWriteConfirmedSnapshotAsync(GatewayConfiguration configuration, long confirmedTs)
    {
        try { await GatewayConfirmedSnapshotStore.WriteAsync(options, configuration, confirmedTs, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { logger.LogWarning("写入最后一次确认配置快照失败：{FailureType}", ex.GetType().FullName); }
    }

    private async Task WriteStatusAsync(GatewaySpoolStatus spool, CancellationToken ct)
    {
        if (Tick < _statusDue) return; _statusDue = Tick + 1000;
        GatewayUploadBudgetStatus? uploadBudget = null;
        lock (_gate) { var scope = _scope; if (scope is not null && IsCurrentScopeLocked(scope)) uploadBudget = scope.Uploader?.GetBudgetStatus(); }
        var storage = await store.GetStorageReportAsync(options.Thresholds(), ct: ct, uploadBudget: uploadBudget);
        var storagePaused = storage.ActivePause is not null;
        object status;
        lock (_gate)
        {
            var paused = _applying is null && runtime.HasFaultedWorker;
            var state = _applying is not null ? "ApplyingConfiguration" : _saved.Blocked ? "Blocked" : storagePaused ? "StoragePaused"
                : paused ? "AcquisitionPaused" : _applyFailure is not null && runtime.Configuration is null ? "AcquisitionStartFailed"
                : _online ? "Running" : runtime.Configuration is not null ? "OfflineCollecting" : "Connecting";
            if (state != _lastState) { logger.LogInformation("网关状态：{State}", state); _lastState = state; }
            var health = BuildHealthLocked(spool, storage);
            var lifecycle = BuildLifecycleLocked(spool, storage, health);
            if (lifecycle.State != _lastLifecycle) { logger.LogInformation("网关生命周期状态：{LifecycleState}，原因：{Reason}", lifecycle.State, lifecycle.Reason); _lastLifecycle = lifecycle.State; }
            status = new { gatewayId = options.GatewayId, instanceId = _instance, processId = Environment.ProcessId, startedTs = _startedTs,
                state, detailedState = state, lifecycleState = lifecycle.State, lifecycle, agentVersion = GatewayProtocol.AgentVersion,
                certificate = certificates?.Report(), revision = runtime.Configuration?.Revision, lastConfirmedRevision = _saved.Configuration?.Revision, streamId = spool.StreamId,
                confirmed = _applying is null && _saved.Confirmed, blocked = _saved.Blocked, centerReachable = _online, acquisitionPaused = paused,
                storagePaused, capacityLevel = storage.Level, storage, health,
                spool.PendingBatches, spool.PendingBytes, spool.LastAcknowledged, spool.NextSequence,
                devices = _applying is null ? SafeStatuses() : [], engineeringRequestId = _engineeringRequest?.Id, engineeringOperation = _engineeringRequest?.Operation,
                error = _error ?? _uploadError, updatedTs = ScadaTime.NowMs() };
        }
        try
        {
            var path = Path.Combine(options.DataRoot, "status.json");
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(status, GatewayProtocol.Json), ct); File.Move(path + ".tmp", path, true);
        }
        catch (IOException) { /* The durable queue, rather than this optional diagnostic file, governs sampling. */ }
    }
}
