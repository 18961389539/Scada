using System.Net.Sockets;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Protocols.Dnp3;

namespace Scada.Collector.Dnp3;

/// <summary>内置 DNP3 TCP 主站（出站客户端）。写值只走当前连接；不做从站、安全认证或文件传输。</summary>
public sealed class Dnp3Driver : IDeviceDriver
{
    internal const int MaxReceiveBytes = 64 * 1024;
    internal const int MaxApplicationBytes = 64 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private Dnp3DeviceOptions _options = new();
    private Device? _device;
    private int _transportSeq;
    private int _appSeq;
    private readonly Dictionary<(Dnp3ObjectKind Kind, int Index), Dnp3Point> _points = new();
    private long _lastEventTs;
    private long _lastIntegrityTs;
    private bool _integrityComplete;
    private byte[] _rx = new byte[256];
    private int _rxCount;
    private int _unsyncedBytes;

    public bool IsConnected => _tcp is { Connected: true } && _stream is not null;
    public string? LastError { get; private set; }

    public async Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Disconnect();
            _options = ProtocolCatalog.Options<Dnp3DeviceOptions>(device);
            _device = device;
            _points.Clear();
            _rxCount = 0;
            _unsyncedBytes = 0;
            _integrityComplete = false;
            _transportSeq = 0;
            _appSeq = 0;
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(Math.Max(500, device.TimeoutMs));
                try { await tcp.ConnectAsync(device.Host, device.Port, deadline.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"连接 {device.Host}:{device.Port} 超时");
                }
                _tcp = tcp;
                _stream = tcp.GetStream();
                await TryResetLinkAsync(cancellationToken);
                await PollAsync(Dnp3Codec.IntegrityRequest(NextApp()), cancellationToken);
                _integrityComplete = true;
                _lastIntegrityTs = Environment.TickCount64;
                _lastEventTs = _lastIntegrityTs;
                if (_options.ClockSync)
                    await TryClockSyncAsync(cancellationToken);
                if (_options.EnableUnsolicited)
                    await TryEnableUnsolicitedAsync(cancellationToken);
                LastError = null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Close(ex.Message);
                tcp.Dispose();
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new IOException(LastError ?? "DNP3 连接已断开");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = Environment.TickCount64;
            if (_options.IntegrityIntervalSec > 0 && now - _lastIntegrityTs >= _options.IntegrityIntervalSec * 1000L)
            {
                await PollAsync(Dnp3Codec.IntegrityRequest(NextApp()), cancellationToken);
                _lastIntegrityTs = now;
            }
            if (_options.EventIntervalSec > 0 && now - _lastEventTs >= _options.EventIntervalSec * 1000L)
            {
                await PollAsync(Dnp3Codec.EventRequest(NextApp()), cancellationToken);
                _lastEventTs = now;
            }
            await DrainUnsolicitedAsync(cancellationToken);
            var values = new List<RawTagValue>(plan.Tags.Count);
            foreach (var tag in plan.Tags)
            {
                if (!Dnp3Address.TryParse(tag.NodeId, out var address, out var error))
                {
                    values.Add(new(tag.Id, 0, TagQuality.Bad, null, error));
                    continue;
                }
                if (!_points.TryGetValue((address.Kind, address.Index), out var point))
                {
                    values.Add(new(tag.Id, 0, TagQuality.Bad, null,
                        _integrityComplete ? "子站未上送该点（检查类型与点号）" : "等待完整性召唤完成"));
                    continue;
                }
                var analog = address.Kind is Dnp3ObjectKind.AnalogInput or Dnp3ObjectKind.AnalogOutput;
                var (quality, detail) = Dnp3Quality.FromFlags(point.Flags, analog);
                values.Add(new(tag.Id, point.Value, quality, point.SourceTs, detail));
            }
            return values;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or ObjectDisposedException)
        {
            Close(ex.Message);
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
    {
        if (!tag.Writable) throw new InvalidOperationException("测点只读");
        if (!Dnp3Address.TryParse(tag.NodeId, out var address, out var error))
            throw new InvalidOperationException(error);
        if (address.Command is null) throw new InvalidOperationException("测点未配置命令");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!IsConnected) throw new IOException("DNP3 连接已断开，命令未下发");
            var app = address.Command == Dnp3Command.Crob
                ? Dnp3Codec.CrobOperate(NextApp(), address.Index, value != 0)
                : Dnp3Codec.AnalogOperate(NextApp(), address.Index, value);
            await PollAsync(app, cancellationToken);
            LastError = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or ObjectDisposedException)
        {
            Close(ex.Message);
            throw;
        }
        finally { _gate.Release(); }
    }

    public void Disconnect() => Close("已断开");
    public ValueTask DisposeAsync() { Disconnect(); _gate.Dispose(); return ValueTask.CompletedTask; }

    private async Task TryResetLinkAsync(CancellationToken ct)
    {
        try
        {
            // 只发送、不等待：部分 TCP 出站设备不走链路复位。若有应答，后续读响应时会跳过非用户数据帧。
            await SendLinkAsync(Dnp3Codec.MasterResetLink, [], ct);
        }
        catch
        {
            // 完整性召唤才是连通性判定。
        }
    }

    private async Task TryClockSyncAsync(CancellationToken ct)
    {
        try
        {
            var utc = _options.DeviceTimeUtc ? DateTime.UtcNow : DateTime.Now;
            await PollAsync(Dnp3Codec.ClockWrite(NextApp(), utc), ct);
        }
        catch
        {
            // 时钟同步失败不拆连接。
        }
    }

    private async Task TryEnableUnsolicitedAsync(CancellationToken ct)
    {
        try { await PollAsync(Dnp3Codec.EnableUnsolicited(NextApp()), ct); }
        catch { }
    }

    // 应用层序号只在持有 _gate 时分配。应答必须序号一致且不是非请求上送；
    // 插进来的非请求上送先入库，需要确认时回确认，然后继续等本次请求。
    private async Task PollAsync(byte[] application, CancellationToken ct)
    {
        var seq = Dnp3Codec.ApplicationSequence(application[0]);
        var user = Dnp3Codec.WrapUser(NextTransport(), application);
        await SendLinkAsync(Dnp3Codec.MasterUnconfirmed, user, ct);
        var deadline = Environment.TickCount64 + Math.Max(500, _device?.TimeoutMs ?? 3000);
        while (true)
        {
            var apdu = await ReadApplicationAsync(ct, deadline);
            if (!Dnp3Codec.TryParseApplication(apdu, out var points, out var iin, out var unsolicited, out var acks, out var error))
                throw new IOException(error ?? "无法解析 DNP3 响应");
            if (unsolicited)
            {
                Apply(points);
                if (Dnp3Codec.RequestsConfirm(apdu[0]))
                    await SendConfirmAsync(Dnp3Codec.ApplicationSequence(apdu[0]), ct);
                continue;
            }
            if (Dnp3Codec.ApplicationSequence(apdu[0]) != seq)
                continue;
            Apply(points);
            if (Dnp3Codec.RequestError(iin) is string iinError)
                throw new IOException(iinError);
            if (acks.Select(ack => Dnp3Codec.ControlStatusError(ack.Status)).FirstOrDefault(item => item is not null) is string statusError)
                throw new IOException(statusError);
            return;
        }
    }

    private void Apply(IEnumerable<Dnp3Point> points)
    {
        foreach (var point in points)
            _points[(point.Kind, point.Index)] = point;
    }

    private async Task SendConfirmAsync(int seq, CancellationToken ct)
    {
        var user = Dnp3Codec.WrapUser(NextTransport(), Dnp3Codec.Confirm(seq));
        await SendLinkAsync(Dnp3Codec.MasterUnconfirmed, user, ct);
    }

    private async Task DrainUnsolicitedAsync(CancellationToken ct)
    {
        if (_stream is null) return;
        try
        {
            while (_stream.DataAvailable)
            {
                var deadline = Environment.TickCount64 + Math.Max(500, _device?.TimeoutMs ?? 3000);
                var apdu = await ReadApplicationAsync(ct, deadline);
                if (!Dnp3Codec.TryParseApplication(apdu, out var points, out _, out var unsolicited, out _, out _))
                    break;
                Apply(points);
                if (unsolicited && Dnp3Codec.RequestsConfirm(apdu[0]))
                    await SendConfirmAsync(Dnp3Codec.ApplicationSequence(apdu[0]), ct);
            }
        }
        catch { }
    }

    private async Task SendLinkAsync(byte control, byte[] user, CancellationToken ct)
    {
        if (_stream is null || _device is null) throw new IOException("DNP3 连接已断开");
        var dest = (ushort)_options.RemoteAddress;
        var src = (ushort)_options.LocalAddress;
        var frame = Dnp3Codec.BuildLink(control, dest, src, user);
        await _stream.WriteAsync(frame, ct);
        await _stream.FlushAsync(ct);
    }

    private async Task<byte[]> ReadApplicationAsync(CancellationToken ct, long deadline)
    {
        var assembled = new List<byte>();
        while (true)
        {
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException("等待 DNP3 响应超时");
            var remain = (int)Math.Min(int.MaxValue, deadline - Environment.TickCount64);
            using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct);
            slice.CancelAfter(remain);
            Dnp3LinkFrame frame;
            try { frame = await ReadLinkAsync(slice.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("等待 DNP3 响应超时");
            }
            if (!Dnp3Codec.IsUserData(frame.Control) || frame.UserData.Length == 0)
                continue;
            var transport = frame.UserData[0];
            var fir = (transport & 0x80) != 0;
            var fin = (transport & 0x40) != 0;
            if (fir) assembled.Clear();
            var payload = frame.UserData.AsSpan(1);
            if ((long)assembled.Count + payload.Length > MaxApplicationBytes)
            {
                Close("DNP3 应用层报文超过上限");
                throw new IOException("DNP3 应用层报文超过上限");
            }
            if (payload.Length > 0)
                assembled.AddRange(payload.ToArray());
            if (fin) return assembled.ToArray();
        }
    }

    private async Task<Dnp3LinkFrame> ReadLinkAsync(CancellationToken ct)
    {
        if (_stream is null) throw new IOException("DNP3 连接已断开");
        var chunk = new byte[256];
        while (true)
        {
            var scan = TryTakeFrame(out var frame, out var error);
            if (scan == Dnp3FrameScan.Ready)
            {
                _unsyncedBytes = 0;
                return frame;
            }
            if (scan == Dnp3FrameScan.Invalid)
            {
                if (_rxCount > 0)
                {
                    DiscardRx(1);
                    if (++_unsyncedBytes > MaxReceiveBytes)
                    {
                        Close("DNP3 接收缓冲超过上限");
                        throw new IOException("DNP3 接收缓冲超过上限");
                    }
                    continue;
                }
                throw new IOException(error ?? "DNP3 帧无效");
            }
            if (_rxCount >= MaxReceiveBytes)
            {
                Close("DNP3 接收缓冲超过上限");
                throw new IOException("DNP3 接收缓冲超过上限");
            }
            var space = MaxReceiveBytes - _rxCount;
            var n = await _stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, space)), ct);
            if (n == 0) throw new IOException("DNP3 连接已关闭");
            EnsureRx(_rxCount + n);
            chunk.AsSpan(0, n).CopyTo(_rx.AsSpan(_rxCount));
            _rxCount += n;
        }
    }

    private Dnp3FrameScan TryTakeFrame(out Dnp3LinkFrame frame, out string? error)
    {
        ReadOnlySpan<byte> span = _rx.AsSpan(0, _rxCount);
        var scan = Dnp3Codec.TryReadLink(ref span, out frame, out error);
        if (scan == Dnp3FrameScan.Ready)
            DiscardRx(_rxCount - span.Length);
        return scan;
    }

    private void EnsureRx(int needed)
    {
        if (_rx.Length >= needed) return;
        var size = Math.Max(256, _rx.Length);
        while (size < needed) size = Math.Min(MaxReceiveBytes, size * 2);
        var grown = new byte[Math.Max(size, needed)];
        _rx.AsSpan(0, _rxCount).CopyTo(grown);
        _rx = grown;
    }

    private void DiscardRx(int count)
    {
        if (count <= 0) return;
        if (count >= _rxCount) { _rxCount = 0; return; }
        Buffer.BlockCopy(_rx, count, _rx, 0, _rxCount - count);
        _rxCount -= count;
    }

    private int NextTransport() => _transportSeq++ & 0x3F;
    private int NextApp() => _appSeq++ & 0x0F;

    private void Close(string reason)
    {
        LastError = reason;
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
        _rxCount = 0;
        _unsyncedBytes = 0;
    }
}
