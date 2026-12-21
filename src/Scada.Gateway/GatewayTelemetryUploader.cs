using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Gateway;

public sealed class GatewayTelemetryUploader : IDisposable
{
    private readonly GatewayAgentStore _store;
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly int _timeoutMs;
    private readonly int _minUploadIntervalMs;
    private readonly Func<bool>? _isSessionCurrent;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _nextUploadTick;

    public GatewayTelemetryUploader(GatewayAgentStore store, Uri server, int gatewayId, string token, Guid sessionId,
        bool allowLoopbackHttp = false, int timeoutMs = 15000, int minUploadIntervalMs = 0, Func<bool>? isSessionCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(server);
        server = GatewayHttp.Server(server, allowLoopbackHttp);
        if (gatewayId < 1 || string.IsNullOrEmpty(token) || token.Length is < 40 or > 256 || token.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not ('-' or '_')) || sessionId == Guid.Empty)
            throw new ArgumentException("网关身份或会话无效");
        if (timeoutMs is < 100 or > 60000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        if (minUploadIntervalMs is < 0 or > 60000) throw new ArgumentOutOfRangeException(nameof(minUploadIntervalMs));
        _store = store; _timeoutMs = timeoutMs; _minUploadIntervalMs = minUploadIntervalMs; _isSessionCurrent = isSessionCurrent;
        _endpoint = new Uri(new Uri(server.AbsoluteUri.TrimEnd('/') + "/"), "api/gateway-agent/telemetry");
        _client = new HttpClient(GatewayHttp.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Gateway", $"{gatewayId}:{token}");
        _client.DefaultRequestHeaders.Add("X-Scada-Session", sessionId.ToString("D"));
    }

    private bool IsSessionCurrent() => _isSessionCurrent?.Invoke() ?? true;

    // A single attempt always retains the packet unless an exact acknowledgement is received.
    public async Task<bool> UploadNextAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!IsSessionCurrent()) return false;
            var pending = await _store.PeekAsync(cancellationToken); if (pending is null) return false;
            var waitMs = _nextUploadTick - Environment.TickCount64;
            if (waitMs > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(waitMs), cancellationToken);
                if (!IsSessionCurrent()) return false;
            }
            _nextUploadTick = Environment.TickCount64 + _minUploadIntervalMs;
            if (!IsSessionCurrent()) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(_timeoutMs);
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = new StringContent(pending.Json, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Scada-Payload-Sha256", pending.Sha256);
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
            await _store.AcknowledgeAsync(acknowledgement, deadline.Token); return true;
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => _client.Dispose();
}
