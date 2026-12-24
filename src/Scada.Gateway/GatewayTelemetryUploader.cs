using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Scada.Core.Models;
using Scada.Core.Observability;

namespace Scada.Gateway;

public sealed class GatewayTelemetryUploader : IDisposable
{
    private readonly GatewayAgentStore _store;
    private readonly int _gatewayId;
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly int _timeoutMs;
    private readonly GatewayUploadBudgetOptions _budget;
    private readonly Func<bool>? _isSessionCurrent;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _budgetLock = new();
    private GatewayServerLoad _serverLoad;
    private long _nextRealtimeTick, _nextBackfillTick, _lastTokenTick, _throttledWaitMs;
    private double _backfillTokens;
    private bool _tokensInitialized;

    public GatewayTelemetryUploader(GatewayAgentStore store, Uri server, int gatewayId, string token, Guid sessionId,
        bool allowLoopbackHttp = false, int timeoutMs = 15000, int minUploadIntervalMs = 0, Func<bool>? isSessionCurrent = null,
        GatewayUploadBudgetOptions? budget = null, GatewayServerLoad? serverLoad = null)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(server);
        server = GatewayHttp.Server(server, allowLoopbackHttp);
        if (gatewayId < 1 || string.IsNullOrEmpty(token) || token.Length is < 40 or > 256 || token.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_')) || sessionId == Guid.Empty)
            throw new ArgumentException("网关身份或会话无效");
        if (timeoutMs is < 100 or > 60000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        if (minUploadIntervalMs is < 0 or > 60000) throw new ArgumentOutOfRangeException(nameof(minUploadIntervalMs));
        _budget = budget ?? new GatewayUploadBudgetOptions(RealtimeIntervalMs: minUploadIntervalMs);
        _budget.Validate();
        if (serverLoad is not null && !GatewayServerLoad.IsValid(serverLoad)) throw new ArgumentException("中心负载信息无效");
        _serverLoad = serverLoad ?? GatewayServerLoad.NormalDefault();
        _store = store; _gatewayId = gatewayId; _timeoutMs = timeoutMs; _isSessionCurrent = isSessionCurrent;
        _endpoint = new Uri(new Uri(server.AbsoluteUri.TrimEnd('/') + "/"), "api/gateway-agent/telemetry");
        _client = new HttpClient(GatewayHttp.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Gateway", $"{gatewayId}:{token}");
        _client.DefaultRequestHeaders.Add("X-Scada-Session", sessionId.ToString("D"));
    }

    // 中心心跳回执携带的负载策略：Busy/Overloaded 时放大历史补传间隔并压缩补传字节预算。
    public void SetServerLoad(GatewayServerLoad? load)
    {
        if (load is null) return;
        if (!GatewayServerLoad.IsValid(load)) throw new ArgumentException("中心负载信息无效");
        lock (_budgetLock) _serverLoad = load;
    }

    public GatewayUploadBudgetStatus GetBudgetStatus()
    {
        lock (_budgetLock) return GatewayUploadBudgetPolicy.Status(_budget, _serverLoad, _throttledWaitMs);
    }

    private bool IsSessionCurrent() => _isSessionCurrent?.Invoke() ?? true;

    private int EffectiveBackfillIntervalMs()
    {
        lock (_budgetLock) return GatewayUploadBudgetPolicy.EffectiveIntervalMs(_budget, _serverLoad);
    }

    // 历史补传的独立预算：固定发送间隔 + 1 秒桶容量的字节令牌桶；实时上传只看自己的 RealtimeIntervalMs。
    private async Task WaitBackfillBudgetAsync(int bytes, CancellationToken ct)
    {
        while (true)
        {
            if (!IsSessionCurrent()) return;
            long waitMs;
            lock (_budgetLock)
            {
                var tick = Environment.TickCount64;
                waitMs = Math.Max(0, _nextBackfillTick - tick);
                var rate = GatewayUploadBudgetPolicy.EffectiveBytesPerSecond(_budget, _serverLoad);
                if (rate > 0)
                {
                    if (!_tokensInitialized) { _backfillTokens = Math.Max(rate, bytes); _lastTokenTick = tick; _tokensInitialized = true; }
                    var capacity = Math.Max((double)rate, bytes);
                    var elapsed = Math.Max(0, tick - _lastTokenTick);
                    _lastTokenTick = tick;
                    _backfillTokens = Math.Min(capacity, _backfillTokens + elapsed / 1000.0 * rate);
                    if (_backfillTokens < bytes)
                    {
                        var deficitMs = (long)Math.Ceiling((bytes - _backfillTokens) * 1000.0 / rate);
                        waitMs = Math.Max(waitMs, deficitMs);
                    }
                }
            }
            if (waitMs <= 0) break;
            var started = Environment.TickCount64;
            await Task.Delay((int)Math.Min(waitMs, int.MaxValue), ct);
            lock (_budgetLock) _throttledWaitMs += Math.Max(0, Environment.TickCount64 - started);
            if (!IsSessionCurrent()) return;
        }
        lock (_budgetLock)
        {
            var tick = Environment.TickCount64;
            var rate = GatewayUploadBudgetPolicy.EffectiveBytesPerSecond(_budget, _serverLoad);
            if (rate > 0)
            {
                var elapsed = Math.Max(0, tick - _lastTokenTick);
                _lastTokenTick = tick;
                var capacity = Math.Max((double)rate, bytes);
                _backfillTokens = Math.Max(0, Math.Min(capacity, _backfillTokens + elapsed / 1000.0 * rate) - bytes);
            }
        }
    }

    // A single attempt always retains the packet unless an exact acknowledgement is received.
    public async Task<bool> UploadNextAsync(CancellationToken cancellationToken = default)
    {
        using var activity = ScadaTelemetry.StartActivity(ScadaTelemetry.Gateway, "gateway.upload", ActivityKind.Client);
        activity?.SetTag("scada.gateway_id", _gatewayId);
        activity?.SetTag("scada.operation", "telemetry_upload");
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (!IsSessionCurrent()) return false;
                var pending = await _store.PeekAsync(cancellationToken); if (pending is null) return false;
                var bytes = Encoding.UTF8.GetByteCount(pending.Json);
                activity?.SetTag("scada.batch_bytes", bytes);
                var nowMs = ScadaTime.NowMs();
                // 已开始的恢复轮次后续批次都按历史补传计费；首次离线积压包按落盘时间是否超过阈值判定。
                var isBackfill = await _store.HasActiveRecoveryRunAsync(cancellationToken)
                    || nowMs - pending.Packet.CreatedTs >= _budget.BackfillThresholdMs;
                if (isBackfill)
                {
                    await _store.EnsureRecoveryRunAsync(nowMs, cancellationToken);
                    await WaitBackfillBudgetAsync(bytes, cancellationToken);
                    if (!IsSessionCurrent()) return false;
                    _nextBackfillTick = Environment.TickCount64 + EffectiveBackfillIntervalMs();
                }
                else
                {
                    var waitMs = _nextRealtimeTick - Environment.TickCount64;
                    if (waitMs > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(waitMs), cancellationToken);
                        if (!IsSessionCurrent()) return false;
                    }
                    _nextRealtimeTick = Environment.TickCount64 + _budget.RealtimeIntervalMs;
                }
                if (!IsSessionCurrent()) return false;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(_timeoutMs);
                using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = new StringContent(pending.Json, Encoding.UTF8, "application/json") };
                request.Headers.Add("X-Scada-Payload-Sha256", pending.Sha256);
                if (pending.SkippedSequences is { Count: > 0 } skipped)
                    request.Headers.Add("X-Scada-Skipped-Sequences", string.Join(',', skipped));
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (!response.IsSuccessStatusCode) throw await GatewayHttp.FailureAsync(response, deadline.Token);
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                var buffer = new byte[4097]; var count = 0;
                while (count < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(count), deadline.Token); if (read == 0) break; count += read;
                }
                if (count > 4096) throw new InvalidDataException("中心确认响应过大，队列数据仍保留");
                var acknowledgement = JsonSerializer.Deserialize<GatewayAcknowledgement>(buffer.AsSpan(0, count), GatewayProtocol.Json)
                    ?? throw new InvalidDataException("中心未返回数据确认，队列数据仍保留");
                if (acknowledgement.StreamId != _store.StreamId || acknowledgement.Sequence != pending.Sequence)
                    throw new InvalidDataException("中心确认的数据流或序号不匹配，队列数据仍保留");
                // 旧会话迟到的成功响应不得确认/删除新会话仍需上传的队首数据。
                if (!IsSessionCurrent()) return false;
                await _store.AcknowledgeAsync(acknowledgement, deadline.Token);
                activity?.SetStatus(ActivityStatusCode.Ok);
                return true;
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public void Dispose() => _client.Dispose();
}
