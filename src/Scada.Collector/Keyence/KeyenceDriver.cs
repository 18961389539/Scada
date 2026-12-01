using System.Text;
using Scada.Collector.Common;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;

namespace Scada.Collector.Keyence;

/// <summary>
/// 基恩士 KV 上位链路客户端（TCP，默认端口 8501）。
/// 命令为 ASCII，以 CR 结束：RD / RDS 读，WR / WRS 写。字位写入先读后改，不是 PLC 原子位操作。
/// </summary>
public sealed class KeyenceDriver : IDeviceDriver
{
    private static readonly Encoding Ascii = Encoding.ASCII;
    private IpChannel? _channel;
    private KeyenceDeviceOptions _options = new();
    public bool IsConnected => _channel?.IsOpen == true;
    public string? LastError { get; private set; }
    public int LastRequestCount { get; private set; }

    public async Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
    {
        Disconnect();
        _options = ProtocolCatalog.Options<KeyenceDeviceOptions>(device);
        if (_options.MaxBatch is < 1 or > 256) _options.MaxBatch = 64;
        try
        {
            _channel = await IpChannel.OpenAsync(device.Host, device.Port, udp: false, device.TimeoutMs, cancellationToken);
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            throw;
        }
    }

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        var values = new List<RawTagValue>();
        var words = new List<Item>();
        var bits = new List<Item>();
        foreach (var tag in plan.Tags)
        {
            if (!KeyenceAddress.TryParse(tag.NodeId, tag.DataType, out var address, out var error))
            {
                values.Add(new(tag.Id, 0, TagQuality.Bad, null, error));
                continue;
            }
            (address.Bit is null ? words : bits).Add(new(tag, address));
        }
        var requests = 0;
        try
        {
            foreach (var group in words.GroupBy(x => (x.Address.Device, x.Address.Format)))
            {
                var stride = group.First().Address.Stride;
                foreach (var span in SpanMerger.Merge(group.Select(x => (x, x.Address.Number, stride)), 0, _options.MaxBatch * stride))
                {
                    requests++;
                    var count = span.Length / stride;
                    try
                    {
                        var head = span.Items[0].Item.Address.At(span.Start);
                        var parsed = await ReadValuesAsync(device, head, count, cancellationToken);
                        foreach (var (item, offset, _) in span.Items)
                            values.Add(new(item.Tag.Id, parsed[offset / stride]));
                    }
                    catch (KeyenceReplyException ex)
                    {
                        foreach (var (item, _, _) in span.Items)
                            values.Add(new(item.Tag.Id, 0, TagQuality.Bad, null, ex.Message));
                    }
                }
            }
            foreach (var word in bits.GroupBy(x => (x.Address.Device, x.Address.Number)))
            {
                requests++;
                try
                {
                    var parsed = await ReadValuesAsync(device, word.First().Address.At(word.Key.Number), 1, cancellationToken);
                    var mask = (int)parsed[0];
                    foreach (var item in word)
                        values.Add(new(item.Tag.Id, (mask >> item.Address.Bit!.Value) & 1));
                }
                catch (KeyenceReplyException ex)
                {
                    foreach (var item in word)
                        values.Add(new(item.Tag.Id, 0, TagQuality.Bad, null, ex.Message));
                }
            }
            LastRequestCount = requests;
            LastError = null;
            return values;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            throw new IOException(ex.Message, ex);
        }
    }

    public async Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
    {
        if (!tag.Writable) throw new InvalidOperationException("测点只读");
        if (!KeyenceAddress.TryParse(tag.NodeId, tag.DataType, out var address, out var error)) throw new InvalidOperationException(error);
        try
        {
            if (address.Bit is int bit)
            {
                var word = address.At(address.Number);
                var current = (int)(await ReadValuesAsync(device, word, 1, cancellationToken))[0];
                var next = value != 0 ? current | (1 << bit) : current & ~(1 << bit);
                await ExchangeAsync(device, KeyenceHostLink.WriteCommand(word, [next]), cancellationToken, write: true);
            }
            else
            {
                await ExchangeAsync(device, KeyenceHostLink.WriteCommand(address, [value]), cancellationToken, write: true);
            }
            LastError = null;
        }
        catch (TimeoutException ex)
        {
            LastError = "基恩士写入超时，结果未知";
            throw CommandFailure.Tag(new TimeoutException(LastError, ex), GatewayCommandOutcome.Unknown);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException and not OverflowException)
        {
            LastError = ex.Message;
            throw;
        }
    }

    private async Task<double[]> ReadValuesAsync(Device device, KeyenceAddress address, int count, CancellationToken cancellationToken)
    {
        var reply = await ExchangeAsync(device, KeyenceHostLink.ReadCommand(address, count), cancellationToken, write: false);
        return KeyenceHostLink.ParseValues(reply, count, address.Format);
    }

    private async Task<string> ExchangeAsync(Device device, string command, CancellationToken cancellationToken, bool write)
    {
        var channel = _channel ?? throw new IOException("基恩士上位链路尚未连接");
        var reply = await channel.RequestAsync(Ascii.GetBytes(command + "\r"), FrameLength, device.TimeoutMs, cancellationToken);
        var text = Ascii.GetString(reply);
        if (write) KeyenceHostLink.EnsureOk(text);
        return text;
    }

    private static int? FrameLength(ReadOnlySpan<byte> buffer)
    {
        var end = buffer.IndexOf((byte)'\r');
        if (end < 0) return null;
        if (end + 1 < buffer.Length && buffer[end + 1] == (byte)'\n') return end + 2;
        return end + 1;
    }

    public void Disconnect() { _channel?.Close(); _channel = null; }
    public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }

    private sealed record Item(Tag Tag, KeyenceAddress Address);
}
