using System.Buffers.Binary;
using System.Text;
using Scada.Core.Protocols;
using Scada.Protocols.Modbus;

namespace Scada.ProtocolFuzz.Tests;

/// <summary>
/// 协议目录与模糊测试共用的有界线缆切帧辅助：只按标准头/长度字段切帧并校验边界，
/// 任何截断、超长或非法长度都只抛 <see cref="FormatException"/>，不允许 IndexOutOfRange/Overflow。
/// 生产编解码仍由 Scada.Protocols / Scada.Collector 内对应实现完成。
/// </summary>
internal static class ProtocolWireFraming
{
    public const int MaxReasonableFrameBytes = 1_048_576;

    public static int ScanModbusTcp(ReadOnlySpan<byte> data)
    {
        var buffer = data.ToArray();
        var count = buffer.Length;
        var frames = 0;
        while (count > 0)
        {
            var result = ModbusFrameCodec.ScanTcp(buffer, ref count, out var length, out var error);
            if (result == ModbusScanResult.NeedMore) throw new FormatException("Modbus TCP 截断");
            if (result != ModbusScanResult.Ready) throw new FormatException(error?.Message ?? "Modbus TCP 帧无效");
            frames++;
            var remaining = count - length;
            buffer.AsSpan(length, remaining).CopyTo(buffer);
            count = remaining;
        }
        return frames;
    }

    public static int ScanModbusRtu(ReadOnlySpan<byte> data, ModbusDirection direction)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 5) throw new FormatException("Modbus RTU 截断");
            var function = data[offset + 1];
            var length = function >= 0x80 ? 5 : direction switch
            {
                ModbusDirection.Request when function is 1 or 2 or 3 or 4 or 5 or 6 => 8,
                ModbusDirection.Request when (function is 15 or 16) && data.Length - offset >= 7 => 9 + data[offset + 6],
                ModbusDirection.Response when (function is 1 or 2 or 3 or 4) && data.Length - offset >= 3 => 5 + data[offset + 2],
                ModbusDirection.Response when function is 5 or 6 or 15 or 16 => 8,
                _ => throw new FormatException("未知 Modbus RTU 功能码或方向")
            };
            if (length < 5 || length > ModbusFrameCodec.MaxRtuFrameLength - 2 || data.Length - offset < length)
                throw new FormatException("Modbus RTU 长度越界或截断");
            if (!ModbusFrameCodec.TryParseRtu(data.Slice(offset, length), out _, out var error, direction))
                throw new FormatException(error?.Message ?? "Modbus RTU 帧无效");
            offset += length;
            frames++;
        }
        return frames;
    }

    public static List<byte[]> ExtractMqttPublishPayloads(ReadOnlySpan<byte> data)
    {
        var result = new List<byte[]>();
        var offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 2) throw new FormatException("MQTT 截断");
            var header = data[offset];
            var position = offset + 1;
            var remaining = 0;
            var multiplier = 1;
            var complete = false;
            for (var i = 0; i < 4; i++)
            {
                if (position >= data.Length) throw new FormatException("MQTT 剩余长度截断");
                var b = data[position++];
                remaining += (b & 0x7F) * multiplier;
                if (b < 0x80) { complete = true; break; }
                multiplier *= 128;
            }
            if (!complete || remaining < 0 || remaining > MaxReasonableFrameBytes) throw new FormatException("MQTT 剩余长度无效");
            if (data.Length - position < remaining) throw new FormatException("MQTT 报文截断");
            var payload = data.Slice(position, remaining);
            var type = header >> 4;
            if (type == 3)
            {
                if (payload.Length < 2) throw new FormatException("MQTT 主题长度截断");
                var topicLength = BinaryPrimitives.ReadUInt16BigEndian(payload);
                if (topicLength > payload.Length - 2) throw new FormatException("MQTT 主题越界");
                result.Add(payload[(2 + topicLength)..].ToArray());
            }
            offset = position + remaining;
        }
        return result;
    }

    public static int ScanUacp(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 8) throw new FormatException("UACP 截断");
            var type = data.Slice(offset, 4);
            var known = type.SequenceEqual("HELF"u8) || type.SequenceEqual("ACKF"u8) ||
                type.SequenceEqual("OPNF"u8) || type.SequenceEqual("CLOF"u8) ||
                type.SequenceEqual("MSGF"u8) || type.SequenceEqual("ERRF"u8) ||
                type.SequenceEqual("RHEF"u8);
            if (!known) throw new FormatException("UACP 消息类型无效");
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (length is < 8 or > MaxReasonableFrameBytes || data.Length - offset < length) throw new FormatException("UACP 长度越界或截断");
            offset += (int)length;
            frames++;
        }
        return frames;
    }

    public static int ScanBvlc(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 4 || data[offset] != 0x81) throw new FormatException("BVLC 头无效");
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            if (length < 4 || (int)length > MaxReasonableFrameBytes || data.Length - offset < length)
                throw new FormatException("BVLC 长度越界或截断");
            offset += length;
            frames++;
        }
        return frames;
    }

    public static int ScanEtherNetIpEncapsulation(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 24) throw new FormatException("EtherNet/IP 封装头截断");
            var command = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            if (command is not (0x0000 or 0x0004 or 0x0063 or 0x0064 or 0x0065 or 0x0066 or 0x006F or 0x0070 or 0x0072 or 0x0073))
                throw new FormatException("EtherNet/IP 封装命令无效");
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 2)..]);
            if (length > 0x4000 || data.Length - offset < 24 + length) throw new FormatException("EtherNet/IP 长度越界或截断");
            offset += 24 + length;
            frames++;
        }
        return frames;
    }

    public static int ScanFinsTcp(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            var rest = data[offset..];
            var total = Scada.Collector.Omron.FinsFrame.TcpLength(rest);
            if (total is not int length || length < 16 || length > MaxReasonableFrameBytes || rest.Length < length)
                throw new FormatException("FINS/TCP 长度越界或截断");
            _ = Scada.Collector.Omron.FinsFrame.TcpUnwrap(rest[..length]);
            offset += length;
            frames++;
        }
        return frames;
    }

    public static int ScanMcBinary(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var frames = 0;
        while (offset < data.Length)
        {
            var rest = data[offset..];
            var length = Scada.Collector.Mitsubishi.McFrame.ResponseLength(McFormat.Binary, rest);
            if (length is not int total || total < 11 || total > MaxReasonableFrameBytes || rest.Length < total)
                throw new FormatException("MC 应答长度越界或截断");
            offset += total;
            frames++;
        }
        return frames;
    }

    public static List<string> SplitS7Strings(ReadOnlySpan<byte> data)
    {
        var result = new List<string>();
        var offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 2) throw new FormatException("S7 STRING 头截断");
            var maxLength = data[offset];
            if (maxLength > 254) throw new FormatException("S7 STRING 最大长度超限");
            var total = 2 + maxLength;
            if (data.Length - offset < total) throw new FormatException("S7 STRING 块截断");
            result.Add(Scada.Protocols.S7.S7StringCodec.Decode(data.Slice(offset, total), maxLength));
            offset += total;
        }
        return result;
    }

    public static List<string> SplitKeyenceReplies(string text)
    {
        if (text.Length > 16_384) throw new FormatException("基恩士响应文本超过上限");
        var result = new List<string>();
        foreach (var part in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length > 4096) throw new FormatException("基恩士单条应答超过上限");
            result.Add(part);
        }
        return result;
    }
}
