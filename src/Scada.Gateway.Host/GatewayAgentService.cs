using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;

namespace Scada.Gateway.Hosting;

public sealed class GatewayAgentService(GatewayAgentOptions options, GatewayAgentStore store, GatewayConfigurationCache cache,
    IGatewayAcquisitionRuntime runtime, GatewayAgentClient client, GatewayCommandRunner commands, GatewayEngineeringRunner engineering, IHostApplicationLifetime lifetime, ILogger<GatewayAgentService> logger) : BackgroundService
{
    private readonly Guid _instance = Guid.NewGuid();
    private readonly long _startedTs = ScadaTime.NowMs();
    private GatewaySavedState _saved = null!;
    private GatewaySession? _session;
    private GatewayTelemetryUploader? _uploader;
    private Task<GatewaySavedState>? _applying;
    private string? _applyingRevision;
    private bool _applyPreservesConfirmation;
    private CancellationTokenSource? _applyCancellation;
    private Task? _commandTask;
    private CancellationTokenSource? _commandCancellation;
    private long _commandsDue, _commandPruneDue;
    private GatewayEngineeringRequest? _engineeringRequest;
    private Guid _engineeringSession;
    private Task<GatewayEngineeringReply>? _engineeringTask;
    private CancellationTokenSource? _engineeringCancellation;
    private long _engineeringDue;
    private long _leaseDeadline, _heartbeatDue, _configurationDue, _retryDue, _statusDue, _workerRetryDue;
    private bool _checkedConfiguration, _online;
    private string? _error, _lastState;
    // 最近一次配置应用/启动失败原因、失败候选版本与拒绝重试窗口；以及"保留确认配置启动失败"后的重试时间。
    private string? _applyFailure, _failedRevision;
    private long _runtimeRetryDue, _rejectUntil;
    private static long Tick => Environment.TickCount64;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        GatewayProcessLease? lease = null;
        try
        {
            lease = store.AcquireProcessLease();
            await store.RecoverInterruptedCommandsAsync(lease, stoppingToken);
            _saved = await cache.LoadAsync(stoppingToken);
            // 已有确认配置时补写一份非敏感快照，升级前预检的目标机兼容性校验依赖它。
            if (_saved.Confirmed && !_saved.Blocked && _saved.KeyStamp == cache.KeyStamp && _saved.Configuration is not null)
                await TryWriteConfirmedSnapshotAsync(_saved.Configuration, ScadaTime.NowMs());
            while (!stoppingToken.IsCancellationRequested)
            {
                await CompleteApplyAsync();
                if (_commandTask?.IsCompleted == true) { var completed = _commandTask; _commandTask = null; await completed; }
                if (commands.TakeIdentityRejection()) { await BlockAsync("命令通道拒绝网关身份或会话，采集已停止"); _retryDue = Tick + Backoff.Jitter(options.RetryDelayMs); }
                if (_session is not null && Tick >= _leaseDeadline) ResetSession();
                if (Tick >= _retryDue)
                {
                    try { await ExchangeAsync(stoppingToken); _retryDue = 0; }
                    catch (GatewayHttpException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        || ex.StatusCode == HttpStatusCode.Conflict)
                    {
                        await BlockAsync("中心拒绝网关身份或会话，采集已停止");
                        _retryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        if (ex is GatewayHttpException { StatusCode: HttpStatusCode.BadRequest })
                        { _checkedConfiguration = false; _heartbeatDue = _configurationDue = 0; }
                        _online = false; _error = ex is GatewayHttpException http ? $"中心返回 HTTP {(int)http.StatusCode!}，待传数据保留" : "中心连接暂时不可用，待传数据保留";
                        if (options.HasFailover && (ex is not GatewayHttpException || ex is GatewayHttpException { StatusCode: HttpStatusCode.ServiceUnavailable }))
                        {
                            // 当前中心不可达或为备机：换到另一节点重新握手。
                            ResetSession();
                            logger.LogWarning("中心 {Server} 不可用或为备机，切换到 {Next}", options.CurrentServer, options.Rotate());
                        }
                        _retryDue = Tick + Backoff.Jitter(options.RetryDelayMs);
                    }
                }
                // Offline restart is allowed only after a previously acknowledged installation, with the same key.
                if (_session is null && _applying is null && runtime.Configuration is null && _saved.Confirmed && !_saved.Blocked
                    && _saved.KeyStamp == cache.KeyStamp && _saved.Configuration is not null && Tick >= _runtimeRetryDue)
                    BeginApply(_saved.Configuration, preserveConfirmation: true, stoppingToken);
                var spool = await store.StatusAsync(stoppingToken);
                if (_applying is null && runtime.HasFaultedWorker && spool.PendingBytes < options.MaxPendingBytes * options.CapacityWarnRatio && Tick >= _workerRetryDue)
                { runtime.RetryFaultedWorkers(); _workerRetryDue = Tick + 5000; }
                await WriteStatusAsync(spool, stoppingToken);
                await Task.Delay(_online && spool.PendingBatches > 0 ? 1 : 100, stoppingToken);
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
                _applyCancellation?.Cancel();
                try { await StopCommandAsync(); } catch (Exception) { Environment.ExitCode = 1; }
                try { await StopEngineeringAsync(); } catch (Exception) { Environment.ExitCode = 1; }
                try { if (_applying is not null) await _applying; } catch (Exception) { }
                // Hold the OS lease until the previous driver I/O has actually exited.
                await runtime.StopAsync();
                if (_session is not null)
                    try { await client.GoodbyeAsync(_session.SessionId, CancellationToken.None); } catch (Exception) { }
                _uploader?.Dispose(); _applyCancellation?.Dispose(); _commandCancellation?.Dispose(); _engineeringCancellation?.Dispose(); lease.Dispose();
            }
        }
    }

    private async Task ExchangeAsync(CancellationToken ct)
    {
        if (_session is null)
        {
            var session = await client.HelloAsync(_instance, store.StreamId, ct);
            var spool = await store.StatusAsync(ct);
            if (session.ReceivedThrough < spool.LastAcknowledged && options.HasFailover && session.ReceivedThrough < spool.NextSequence)
                // 主备切换：新主机复制到的接收序号可能落后于原主机已确认的序号；缺口数据已在原主机入库，新主机会接续并记审计。
                logger.LogWarning("中心 {Server} 的接收序号 {Received} 落后于已确认序号 {Acknowledged}（主备切换），从下一个未确认包继续", options.CurrentServer, session.ReceivedThrough, spool.LastAcknowledged);
            else if (session.ReceivedThrough < spool.LastAcknowledged || session.ReceivedThrough >= spool.NextSequence)
            {
                await BlockAsync("中心与本地的持久接收序号不一致，保留队列并停止采集");
                throw new InvalidDataException("中心接收序号不一致");
            }
            AcceptSession(session); _session = session; _checkedConfiguration = false;
            _uploader = new(store, options.CurrentServer, options.GatewayId, options.Token, session.SessionId, options.AllowLoopbackHttp, options.HttpTimeoutMs);
            _heartbeatDue = _configurationDue = 0;
        }
        if (Tick >= _heartbeatDue)
        {
            var spool = await store.StatusAsync(ct);
            var revision = _applying is null && _checkedConfiguration ? runtime.Configuration?.Revision : null;
            var storage = await store.GetStorageReportAsync(options.Thresholds(), ct: ct);
            var health = BuildHealth(spool, storage);
            var reportError = runtime.HasFaultedWorker ? "采集任务异常暂停，待传数据保留" : (_applyFailure is null ? null : Redact(_applyFailure));
            var reply = await client.HeartbeatAsync(_session.SessionId, new(revision, spool.PendingBatches, spool.PendingBytes, spool.OldestTs,
                reportError, revision is null ? [] : SafeStatuses(), GatewayProtocol.AgentCapabilities, storage, health), ct);
            AcceptSession(reply); _heartbeatDue = Tick + options.HeartbeatIntervalMs;
            if (revision is not null && (!_saved.Confirmed || _saved.Blocked || _saved.KeyStamp != cache.KeyStamp || _saved.Configuration?.Revision != revision))
            {
                // 只有心跳回执（中心核对通过）之后，当前运行的配置才成为"最后一次确认的配置"并覆盖缓存里的旧确认版本。
                _saved = _saved with { Configuration = runtime.Configuration, Confirmed = true, Blocked = false, KeyStamp = cache.KeyStamp };
                await cache.SaveAsync(_saved, ct);
                if (_applyFailure is not null || _failedRevision is not null || _rejectUntil != 0) { _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0; }
                await TryWriteConfirmedSnapshotAsync(runtime.Configuration!, ScadaTime.NowMs());
            }
        }
        if (_applying is null && Tick >= _configurationDue)
        {
            var known = _saved.Confirmed && !_saved.Blocked && _saved.KeyStamp == cache.KeyStamp ? runtime.Configuration?.Revision : null;
            GatewayConfiguration? configuration;
            try { configuration = await client.ConfigurationAsync(_session.SessionId, known, ct); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            { await BlockAsync("中心配置响应无效，采集已停止"); throw; }
            _checkedConfiguration = true; _configurationDue = Tick + options.ConfigurationPollMs;
            if (configuration is not null)
            {
                if (_saved.Configuration?.Revision == configuration.Revision)
                {
                    // 中心下发的仍是本地保留的最后一次确认配置：不覆盖确认版本，不当作新配置反复停启。
                    // 若当前程序暂时启动不了它（典型：升级后驱动加载失败），按重试间隔保留确认状态再试。
                    if (runtime.Configuration is null && _applying is null && Tick >= _runtimeRetryDue)
                        BeginApply(configuration, preserveConfirmation: true, ct);
                }
                else if (_failedRevision != configuration.Revision || Tick >= _rejectUntil)
                {
                    // Stop old acquisition before validating or persisting a newly issued configuration.
                    BeginApply(configuration, preserveConfirmation: false, ct);
                }
            }
            else _heartbeatDue = 0;
        }
        await commands.ReportPendingAsync(_session.SessionId, ct);
        if (_applying is null && _commandTask is null && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked && !runtime.HasFaultedWorker && Tick >= _commandsDue)
        {
            var pollStarted = Tick; var offers = await client.CommandsAsync(_session.SessionId, ct); _commandsDue = Tick + 250;
            if (offers.ServerTs < 1 || offers.Commands is null || offers.Commands.Count > 1) throw new InvalidDataException("命令领取响应无效");
            if (Tick >= _commandPruneDue) { await store.PruneAcknowledgedCommandsAsync(offers.ServerTs, ct: ct); _commandPruneDue = Tick + 60000; }
            if (offers.Commands.Count == 1)
            {
                _commandCancellation?.Dispose(); _commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _commandTask = commands.ExecuteAsync(offers.Commands[0], _session.SessionId, offers.ServerTs + Tick - pollStarted, _commandCancellation.Token);
            }
        }
        if (_session.Capabilities?.Contains(GatewayProtocol.EngineeringCapability) == true)
        {
            if (_engineeringTask is { IsCompleted: true } completedEngineering)
            {
                var reply = await completedEngineering;
                if (_engineeringSession == _session.SessionId)
                {
                    var ack = await client.ReportEngineeringAsync(_session.SessionId, reply, ct);
                    if (ack.Id != reply.Id) throw new InvalidDataException("工程回执确认标识不匹配");
                }
                _engineeringTask = null; _engineeringRequest = null;
            }
            if (_applying is null && _checkedConfiguration && _saved.Confirmed && !_saved.Blocked && Tick >= _engineeringDue)
            {
                var started = Tick; var offer = await client.EngineeringAsync(_session.SessionId, _engineeringRequest?.Id, ct); _engineeringDue = Tick + 250;
                if (offer.CancelledRequest is not null && offer.CancelledRequest == _engineeringRequest?.Id) _engineeringCancellation?.Cancel();
                if (offer.Request is { } request)
                {
                    if (_engineeringRequest is not null)
                    {
                        if (JsonSerializer.Serialize(_engineeringRequest, GatewayProtocol.Json) != JsonSerializer.Serialize(request, GatewayProtocol.Json)) throw new InvalidDataException("在途工程请求内容已变化");
                    }
                    else
                    {
                        _engineeringCancellation?.Dispose(); _engineeringCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct); _engineeringRequest = request; _engineeringSession = _session.SessionId;
                        _engineeringTask = engineering.ExecuteAsync(request, offer.ServerTs + Tick - started, _engineeringCancellation.Token);
                    }
                }
            }
        }
        if (_uploader is not null) await _uploader.UploadNextAsync(ct);
        _online = true; _error = null;
    }

    private void AcceptSession(GatewaySession reply)
    {
        var duration = reply.LeaseUntilTs - reply.ServerTs;
        if (reply.Version != GatewayProtocol.Version || reply.SessionId == Guid.Empty || duration is < 1000 or > 120000 || reply.ReceivedThrough < 0
            || _session is not null && _session.SessionId != reply.SessionId) throw new InvalidDataException("中心会话响应无效");
        _leaseDeadline = Tick + duration;
        _session = reply;
    }
    private void ResetSession()
    {
        _commandCancellation?.Cancel();
        _engineeringCancellation?.Cancel();
        _session = null; _checkedConfiguration = false; _online = false; _uploader?.Dispose(); _uploader = null;
    }
    private void BeginApply(GatewayConfiguration configuration, bool preserveConfirmation, CancellationToken ct)
    {
        _applyCancellation?.Dispose(); _applyCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _applyingRevision = configuration.Revision; _applyPreservesConfirmation = preserveConfirmation;
        _applying = ApplyAsync(configuration, preserveConfirmation, _applyCancellation.Token);
    }
    private async Task<GatewaySavedState> ApplyAsync(GatewayConfiguration configuration, bool preserveConfirmation, CancellationToken ct)
    {
        // Revoke offline restart permission before waiting for potentially slow old driver I/O.
        // 注意 Configuration（最后一次确认的配置）保持不变：只有新配置启动成功且被中心心跳确认后才覆盖它。
        if (!preserveConfirmation && _saved.Confirmed) { _saved = _saved with { Confirmed = false }; await cache.SaveAsync(_saved, ct); }
        await StopCommandAsync();
        await StopEngineeringAsync();
        await runtime.StopAsync();
        runtime.Validate(configuration);
        var saved = _saved with { KeyStamp = cache.KeyStamp };
        if (saved != _saved) await cache.SaveAsync(saved, ct);
        await runtime.StartAsync(configuration, ct);
        return saved;
    }
    private async Task CompleteApplyAsync()
    {
        if (_applying?.IsCompleted != true) return;
        var preserve = _applyPreservesConfirmation;
        try
        {
            _saved = await _applying;
            _heartbeatDue = 0; _error = null;
            _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or CryptographicException or InvalidOperationException or NotSupportedException)
        {
            await runtime.StopAsync();
            _applyFailure = Redact(ex.Message); _heartbeatDue = 0;
            if (preserve)
            {
                // 上次确认的配置被当前程序拒绝启动（典型：升级后驱动加载失败）：保留确认状态、未上传队列与命令记录并稍后重试；
                // 不能记成 Blocked，否则回退旧程序后无法离线冷启动，队列与命令记录也无法继续上传。
                _runtimeRetryDue = Tick + Math.Max(options.RetryDelayMs * 5, 1000);
            }
            else
            {
                // 中心新下发的配置无法应用：它已取代旧配置（可能停用了设备），不能继续沿用旧配置采集。
                _failedRevision = _applyingRevision; _rejectUntil = Tick + Math.Max(options.ConfigurationPollMs * 4, 2000);
                _saved = _saved with { Confirmed = false, Blocked = true }; await cache.SaveAsync(_saved, CancellationToken.None);
                _error = "中心配置无效或无法启动，采集已停止";
            }
        }
        finally { _applying = null; }
    }
    private async Task BlockAsync(string error)
    {
        ResetSession(); _applyCancellation?.Cancel();
        // Persist denial before waiting for a driver that may be slow to cancel.
        _saved = _saved with { Confirmed = false, Blocked = true };
        await cache.SaveAsync(_saved, CancellationToken.None); _error = error;
        _applyFailure = null; _failedRevision = null; _rejectUntil = 0; _runtimeRetryDue = 0;
        await StopCommandAsync();
        await StopEngineeringAsync();
        if (_applying is not null)
        { try { await _applying; } catch (Exception) { } finally { _applying = null; } }
        await runtime.StopAsync();
    }
    private async Task StopCommandAsync()
    {
        _commandCancellation?.Cancel();
        var task = _commandTask; _commandTask = null;
        if (task is not null) await task;
    }
    private async Task StopEngineeringAsync()
    {
        _engineeringCancellation?.Cancel(); var task = _engineeringTask;
        if (task is not null) await task;
        _engineeringTask = null; _engineeringRequest = null;
    }
    private string Redact(string? value)
    {
        var result = (value ?? "").Replace(options.Token, "[redacted]", StringComparison.Ordinal);
        foreach (var item in (_saved.Configuration?.Devices ?? []).Concat(runtime.Configuration?.Devices ?? []))
            if (!string.IsNullOrEmpty(item.OpcPassword)) result = result.Replace(item.OpcPassword, "[redacted]", StringComparison.Ordinal);
        return result.Length > 1000 ? result[..1000] : result;
    }
    private IReadOnlyList<CollectorDeviceStatus> SafeStatuses() => runtime.Statuses.Select(x => x with { Error = x.Error is null ? null : Redact(x.Error) }).ToArray();

    // 五态各自独立判定：进程活着（能写出状态即持有租约的当前进程）、配置可用、采集有效、上传畅通、允许下发。
    private GatewayHostHealth BuildHealth(GatewaySpoolStatus spool, GatewayStorageReport? storage)
    {
        var configOk = _applying is null && !_saved.Blocked && _saved.Confirmed && _saved.KeyStamp == cache.KeyStamp
            && _saved.Configuration is not null && (runtime.Configuration is null || runtime.Configuration.Revision == _saved.Configuration.Revision);
        var running = _applying is null && runtime.Configuration is not null;
        var faulted = runtime.HasFaultedWorker;
        var storagePaused = storage?.ActivePause is not null;
        var acquisitionOk = running && !faulted && !storagePaused;
        var uploadOk = _online && _session is not null && _uploader is not null && spool.PendingBytes < options.MaxPendingBytes;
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
        var uploadDetail = uploadOk ? null : !_online || _session is null ? "中心连接暂时不可用，待传数据保留" : "待传队列已满，上传受阻";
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
        var storage = await store.GetStorageReportAsync(options.Thresholds(), ct: ct);
        var storagePaused = storage.ActivePause is not null;
        var paused = _applying is null && runtime.HasFaultedWorker;
        var state = _applying is not null ? "ApplyingConfiguration" : _saved.Blocked ? "Blocked" : storagePaused ? "StoragePaused"
            : paused ? "AcquisitionPaused" : _applyFailure is not null && runtime.Configuration is null ? "AcquisitionStartFailed"
            : _online ? "Running" : runtime.Configuration is not null ? "OfflineCollecting" : "Connecting";
        if (state != _lastState) { logger.LogInformation("网关状态：{State}", state); _lastState = state; }
        var health = BuildHealth(spool, storage);
        var status = new { gatewayId = options.GatewayId, instanceId = _instance, processId = Environment.ProcessId, startedTs = _startedTs,
            state, revision = runtime.Configuration?.Revision, lastConfirmedRevision = _saved.Configuration?.Revision, streamId = spool.StreamId,
            confirmed = _applying is null && _saved.Confirmed, blocked = _saved.Blocked, centerReachable = _online, acquisitionPaused = paused,
            storagePaused, capacityLevel = storage.Level, storage, health,
            spool.PendingBatches, spool.PendingBytes, spool.LastAcknowledged, spool.NextSequence,
            devices = _applying is null ? SafeStatuses() : [], engineeringRequestId = _engineeringRequest?.Id, engineeringOperation = _engineeringRequest?.Operation,
            error = _error, updatedTs = ScadaTime.NowMs() };
        try
        {
            var path = Path.Combine(options.DataRoot, "status.json");
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(status, GatewayProtocol.Json), ct); File.Move(path + ".tmp", path, true);
        }
        catch (IOException) { /* The durable queue, rather than this optional diagnostic file, governs sampling. */ }
    }
}
