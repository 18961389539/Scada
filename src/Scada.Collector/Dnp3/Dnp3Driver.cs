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
    private byte[] _rx = [];

    public bool IsConnected => _tcp is { Connected: true } && _stream is not null;
    public string? LastError { get; private set; }

    public async Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
    {
        Disconnect();
        _options = ProtocolCatalog.Options<Dnp3DeviceOptions>(device);
        _device = device;
        _points.Clear();
        _rx = [];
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
        finally { _gate.Release(); }
    }

    public async Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
    {
        if (!tag.Writable) throw new InvalidOperationException("测点只读");
        if (!Dnp3Address.TryParse(tag.NodeId, out var address, out var error))
            throw new InvalidOperationException(error);
        if (address.Command is null) throw new InvalidOperationException("测点未配置命令");
        if (!IsConnected) throw new IOException("DNP3 连接已断开，命令未下发");
        var app = address.Command == Dnp3Command.Crob
            ? Dnp3Codec.CrobOperate(NextApp(), address.Index, value != 0)
            : Dnp3Codec.AnalogOperate(NextApp(), address.Index, value);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await PollAsync(app, cancellationToken);
            LastError = null;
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

    private async Task PollAsync(byte[] application, CancellationToken ct)
    {
        var user = Dnp3Codec.WrapUser(NextTransport(), application);
        await SendLinkAsync(Dnp3Codec.MasterUnconfirmed, user, ct);
        var apdu = await ReadApplicationAsync(ct);
        if (!Dnp3Codec.TryParseApplication(apdu, out var points, out var iin, out _, out var acks, out var error))
            throw new IOException(error ?? "无法解析 DNP3 响应");
        if (Dnp3Codec.RequestError(iin) is string iinError)
            throw new IOException(iinError);
        if (acks.Select(ack => Dnp3Codec.ControlStatusError(ack.Status)).FirstOrDefault(item => item is not null) is string statusError)
            throw new IOException(statusError);
        foreach (var point in points)
            _points[(point.Kind, point.Index)] = point;
    }

    private async Task DrainUnsolicitedAsync(CancellationToken ct)
    {
        if (_stream is null) return;
        try
        {
            while (_stream.DataAvailable)
            {
                var apdu = await ReadApplicationAsync(ct);
                if (!Dnp3Codec.TryParseApplication(apdu, out var points, out _, out _, out _))
                    break;
                foreach (var point in points)
                    _points[(point.Kind, point.Index)] = point;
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

    private async Task<byte[]> ReadApplicationAsync(CancellationToken ct)
    {
        var assembled = new List<byte>();
        var deadline = Environment.TickCount64 + Math.Max(500, _device?.TimeoutMs ?? 3000);
        while (true)
        {
            var remain = (int)Math.Max(1, deadline - Environment.TickCount64);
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
            assembled.AddRange(frame.UserData.AsSpan(1).ToArray());
            if (fin) return assembled.ToArray();
        }
    }

    private async Task<Dnp3LinkFrame> ReadLinkAsync(CancellationToken ct)
    {
        if (_stream is null) throw new IOException("DNP3 连接已断开");
        var chunk = new byte[256];
        while (true)
        {
            var scan = TryTakeFrame(ref _rx, out var frame, out var error);
            if (scan == Dnp3FrameScan.Ready) return frame;
            if (scan == Dnp3FrameScan.Invalid)
            {
                if (_rx.Length > 0) { _rx = _rx[1..]; continue; }
                throw new IOException(error ?? "DNP3 帧无效");
            }
            var n = await _stream.ReadAsync(chunk, ct);
            if (n == 0) throw new IOException("DNP3 连接已关闭");
            var next = new byte[_rx.Length + n];
            _rx.CopyTo(next, 0);
            chunk.AsSpan(0, n).CopyTo(next.AsSpan(_rx.Length));
            _rx = next;
        }
    }

    private static Dnp3FrameScan TryTakeFrame(ref byte[] buffer, out Dnp3LinkFrame frame, out string? error)
    {
        ReadOnlySpan<byte> span = buffer;
        var scan = Dnp3Codec.TryReadLink(ref span, out frame, out error);
        if (scan == Dnp3FrameScan.Ready) buffer = span.Length == 0 ? [] : span.ToArray();
        return scan;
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
    }
}
