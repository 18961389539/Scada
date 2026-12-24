using System.Buffers.Binary;
using System.Globalization;

namespace Scada.Protocols.Modbus;

public enum ModbusTransport
{
    Tcp = 0,
    Rtu = 1,
    Ascii = 2,
}

public enum ModbusDirection
{
    Any = 0,
    Request = 1,
    Response = 2,
}

public enum ModbusScanResult
{
    NeedMore = 0,
    Ready = 1,
    Invalid = 2,
}

/// <summary>解析后的 Modbus 帧。Function 为功能码（异常响应时是去掉 0x80 后的基础功能码）。</summary>
public sealed record ModbusFrame(
    ModbusTransport Transport,
    int TransactionId,
    byte Unit,
    byte Function,
    byte[] Data,
    bool IsExceptionResponse = false,
    byte ExceptionCode = 0);

/// <summary>
/// 协议库内的 Modbus 帧校验/流式扫描实现（不依赖 NModbus）：
/// CRC16/LRC、MBAP 长度、功能码、地址+数量越界、异常码及 TCP/RTU/ASCII 长度上限都在这一层拦住；
/// 正常帧的数据载荷读取仍由既有采集链路按原有方式完成，不改变正常样本的解析结果。
/// </summary>
public static class ModbusFrameCodec
{
    public const int MaxTcpFrameLength = ProtocolLimits.MaxModbusTcpFrameLength;
    public const int MaxRtuFrameLength = ProtocolLimits.MaxModbusRtuFrameLength;
    public const int MaxAsciiFrameLength = ProtocolLimits.MaxModbusAsciiFrameLength;
    public const int MaxPduLength = ProtocolLimits.MaxModbusPduLength;

    public const int MaxReadBits = 2000;
    public const int MaxReadRegisters = 125;
    public const int MaxWriteCoils = 1968;
    public const int MaxWriteRegisters = 123;

    public static bool IsKnownFunction(byte function) =>
        function is 1 or 2 or 3 or 4 or 5 or 6 or 15 or 16;

    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    public static byte Lrc(ReadOnlySpan<byte> data)
    {
        var sum = 0;
        foreach (var b in data) sum += b;
        return unchecked((byte)(0 - sum));
    }

    public static bool TryParseTcp(ReadOnlySpan<byte> frame, out ModbusFrame? parsed, out ProtocolError? error,
        ModbusDirection direction = ModbusDirection.Any, int? expectedUnit = null)
    {
        parsed = null;
        if (frame.Length == 0)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.EmptyFrame, "Modbus TCP 报文为空", 0);
            return false;
        }
        if (frame.Length < 8)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.ShortFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus TCP 报文 {frame.Length} 字节，不足最小 8 字节"), 0);
            return false;
        }
        if (frame.Length > MaxTcpFrameLength)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus TCP 报文 {frame.Length} 字节，超过上限 {MaxTcpFrameLength} 字节"), 0);
            return false;
        }
        var protocolId = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(2, 2));
        if (protocolId != 0)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.InvalidProtocolId,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 协议标识 {protocolId} 应为 0"), 2);
            return false;
        }
        var mbapLength = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(4, 2));
        if (mbapLength < 2)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.LengthMismatch,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 长度字段 {mbapLength} 小于最小 2"), 4);
            return false;
        }
        if (mbapLength > MaxPduLength + 1)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 长度字段 {mbapLength} 超过上限 {MaxPduLength + 1}"), 4);
            return false;
        }
        var expectedLength = 6 + mbapLength;
        if (frame.Length != expectedLength)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.LengthMismatch,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 长度字段推导总长 {expectedLength} 字节，实际 {frame.Length} 字节"), 4);
            return false;
        }
        var transactionId = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(0, 2));
        var unit = frame[6];
        if (expectedUnit is int expected && expected is >= 0 and <= 255 && unit != expected)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.StationMismatch,
                string.Create(CultureInfo.InvariantCulture, $"Modbus TCP 单元号 {unit} 与期望站号 {expected} 不一致"), 6);
            return false;
        }
        var pdu = frame[7..];
        if (!ValidatePdu(pdu, "ModbusTcp", 7, direction, out var function, out var data, out var isException, out var exceptionCode, out error))
            return false;
        parsed = new(ModbusTransport.Tcp, transactionId, unit, function, data, isException, exceptionCode);
        return true;
    }

    public static bool TryParseRtu(ReadOnlySpan<byte> frame, out ModbusFrame? parsed, out ProtocolError? error,
        ModbusDirection direction = ModbusDirection.Any, int? expectedStation = null)
    {
        parsed = null;
        if (frame.Length == 0)
        {
            error = ProtocolError.ProtocolFault("ModbusRtu", ProtocolErrorCode.EmptyFrame, "Modbus RTU 报文为空", 0);
            return false;
        }
        if (frame.Length < 4)
        {
            error = ProtocolError.ProtocolFault("ModbusRtu", ProtocolErrorCode.ShortFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus RTU 报文 {frame.Length} 字节，不足最小 4 字节"), 0);
            return false;
        }
        if (frame.Length > MaxRtuFrameLength)
        {
            error = ProtocolError.ProtocolFault("ModbusRtu", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus RTU 报文 {frame.Length} 字节，超过上限 {MaxRtuFrameLength} 字节"), 0);
            return false;
        }
        var body = frame[..^2];
        var expectedCrc = BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]);
        var actualCrc = Crc16(body);
        if (expectedCrc != actualCrc)
        {
            error = ProtocolError.ProtocolFault("ModbusRtu", ProtocolErrorCode.CrcMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"Modbus RTU CRC 校验失败：报文 0x{expectedCrc:X4}，计算 0x{actualCrc:X4}"), frame.Length - 2);
            return false;
        }
        var unit = body[0];
        if (expectedStation is int expected && expected is >= 0 and <= 255 && unit != expected)
        {
            error = ProtocolError.ProtocolFault("ModbusRtu", ProtocolErrorCode.StationMismatch,
                string.Create(CultureInfo.InvariantCulture, $"Modbus RTU 站号 {unit} 与期望站号 {expected} 不一致"), 0);
            return false;
        }
        var pdu = body[1..];
        if (!ValidatePdu(pdu, "ModbusRtu", 1, direction, out var function, out var data, out var isException, out var exceptionCode, out error))
            return false;
        parsed = new(ModbusTransport.Rtu, 0, unit, function, data, isException, exceptionCode);
        return true;
    }

    public static bool TryParseAscii(ReadOnlySpan<char> text, out ModbusFrame? parsed, out ProtocolError? error,
        ModbusDirection direction = ModbusDirection.Any, int? expectedStation = null)
    {
        parsed = null;
        if (text.IsEmpty)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.EmptyFrame, "Modbus ASCII 报文为空", 0);
            return false;
        }
        if (text.Length > MaxAsciiFrameLength)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus ASCII 报文 {text.Length} 字符，超过上限 {MaxAsciiFrameLength} 字符"), 0);
            return false;
        }
        if (text.Length < 7 || text[0] != ':' || text[^2] != '\r' || text[^1] != '\n')
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.InvalidFrame,
                "Modbus ASCII 报文须以 ':' 开头并以 CRLF 结尾", 0);
            return false;
        }
        var hex = text[1..^2];
        if (hex.Length % 2 != 0)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.InvalidHex,
                "Modbus ASCII 十六进制字符数为奇数", 1);
            return false;
        }
        Span<byte> bytes = stackalloc byte[257];
        var byteCount = 0;
        for (var i = 0; i < hex.Length; i += 2)
        {
            var high = HexValue(hex[i]);
            var low = HexValue(hex[i + 1]);
            if (high < 0 || low < 0)
            {
                error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.InvalidHex,
                    "Modbus ASCII 报文包含非法十六进制字符", 1 + i);
                return false;
            }
            bytes[byteCount++] = (byte)((high << 4) | low);
        }
        if (byteCount < 3)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.ShortFrame,
                "Modbus ASCII 报文长度不足", 1);
            return false;
        }
        var raw = bytes[..byteCount];
        var body = raw[..^1];
        var expectedLrc = raw[^1];
        var actualLrc = Lrc(body);
        if (expectedLrc != actualLrc)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.LrcMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"Modbus ASCII LRC 校验失败：报文 0x{expectedLrc:X2}，计算 0x{actualLrc:X2}"), text.Length - 4);
            return false;
        }
        var unit = body[0];
        if (expectedStation is int expected && expected is >= 0 and <= 255 && unit != expected)
        {
            error = ProtocolError.ProtocolFault("ModbusAscii", ProtocolErrorCode.StationMismatch,
                string.Create(CultureInfo.InvariantCulture, $"Modbus ASCII 站号 {unit} 与期望站号 {expected} 不一致"), 0);
            return false;
        }
        var pdu = body[1..];
        if (!ValidatePdu(pdu, "ModbusAscii", 1, direction, out var function, out var data, out var isException, out var exceptionCode, out error))
            return false;
        parsed = new(ModbusTransport.Ascii, 0, unit, function, data, isException, exceptionCode);
        return true;
    }

    /// <summary>
    /// 从 TCP 字节流缓冲区扫描一帧：不足一帧返回 NeedMore（不消耗任何字节），
    /// 完整且合法返回 Ready（frameLength 为帧长，调用方消费后再扫下一帧即可处理粘包），
    /// 帧头明显非法返回 Invalid（调用方丢弃 1 字节重同步）。长度严格受 MaxTcpFrameLength 限制。
    /// </summary>
    public static ModbusScanResult ScanTcp(Span<byte> buffer, ref int count, out int frameLength, out ProtocolError? error)
    {
        frameLength = 0;
        error = null;
        if (count <= 0) return ModbusScanResult.NeedMore;
        if (count > buffer.Length) count = buffer.Length;
        if (count < 6) return ModbusScanResult.NeedMore;
        var protocolId = BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(2, 2));
        if (protocolId != 0)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.InvalidProtocolId,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 协议标识 {protocolId} 应为 0"), 2);
            return ModbusScanResult.Invalid;
        }
        var mbapLength = BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(4, 2));
        if (mbapLength < 2)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.LengthMismatch,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 长度字段 {mbapLength} 小于最小 2"), 4);
            return ModbusScanResult.Invalid;
        }
        if (mbapLength > MaxPduLength + 1)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"MBAP 长度字段 {mbapLength} 超过上限 {MaxPduLength + 1}"), 4);
            return ModbusScanResult.Invalid;
        }
        var total = 6 + mbapLength;
        if (total > MaxTcpFrameLength)
        {
            error = ProtocolError.ProtocolFault("ModbusTcp", ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"Modbus TCP 帧长 {total} 字节超过上限 {MaxTcpFrameLength} 字节"), 4);
            return ModbusScanResult.Invalid;
        }
        if (count < total) return ModbusScanResult.NeedMore;
        if (!TryParseTcp(buffer[..total], out _, out error))
            return ModbusScanResult.Invalid;
        frameLength = total;
        return ModbusScanResult.Ready;
    }

    private static bool ValidatePdu(ReadOnlySpan<byte> pdu, string protocol, int baseOffset, ModbusDirection direction,
        out byte function, out byte[] data, out bool isException, out byte exceptionCode, out ProtocolError? error)
    {
        function = 0;
        data = [];
        isException = false;
        exceptionCode = 0;
        error = null;
        if (pdu.Length == 0)
        {
            error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.EmptyFrame, $"{protocol} PDU 为空报文", baseOffset);
            return false;
        }
        if (pdu.Length > MaxPduLength)
        {
            error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.OversizedFrame,
                string.Create(CultureInfo.InvariantCulture, $"{protocol} PDU {pdu.Length} 字节超过上限 {MaxPduLength} 字节"), baseOffset);
            return false;
        }
        var rawFunction = pdu[0];
        if ((rawFunction & 0x80) != 0)
        {
            var baseFunction = (byte)(rawFunction & 0x7F);
            if (!IsKnownFunction(baseFunction))
            {
                error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.IllegalFunction,
                    string.Create(CultureInfo.InvariantCulture, $"{protocol} 非法的 Modbus 功能码 0x{rawFunction:X2}"), baseOffset);
                return false;
            }
            if (pdu.Length != 2)
            {
                error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.LengthMismatch,
                    string.Create(CultureInfo.InvariantCulture, $"{protocol} 异常响应 PDU 应为 2 字节，实际 {pdu.Length} 字节"), baseOffset + 1);
                return false;
            }
            var code = pdu[1];
            if (code is < 1 or > 11)
            {
                error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.IllegalExceptionCode,
                    string.Create(CultureInfo.InvariantCulture, $"{protocol} 非法的 Modbus 异常码 {code}"), baseOffset + 1);
                return false;
            }
            function = baseFunction;
            isException = true;
            exceptionCode = code;
            return true;
        }

        if (!IsKnownFunction(rawFunction))
        {
            error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.IllegalFunction,
                string.Create(CultureInfo.InvariantCulture, $"{protocol} 非法的 Modbus 功能码 0x{rawFunction:X2}"), baseOffset);
            return false;
        }

        function = rawFunction;
        if (direction == ModbusDirection.Request)
        {
            if (!ValidateRequest(pdu, protocol, baseOffset, out error)) return false;
            data = pdu[1..].ToArray();
            return true;
        }
        if (direction == ModbusDirection.Response)
        {
            if (!ValidateResponse(pdu, protocol, baseOffset, out error)) return false;
            data = pdu[1..].ToArray();
            return true;
        }

        // 未指定方向时先按请求校验，失败再按响应校验；两者都失败时保留请求侧的更具体错误。
        if (ValidateRequest(pdu, protocol, baseOffset, out var requestError))
        {
            data = pdu[1..].ToArray();
            return true;
        }
        if (ValidateResponse(pdu, protocol, baseOffset, out _))
        {
            data = pdu[1..].ToArray();
            return true;
        }
        error = requestError;
        return false;
    }

    private static bool ValidateRequest(ReadOnlySpan<byte> pdu, string protocol, int baseOffset, out ProtocolError? error)
    {
        error = null;
        switch (pdu[0])
        {
            case 1 or 2:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "读位请求 PDU 应为 5 字节", pdu.Length, out error);
                return ValidateAddressQuantity(pdu, protocol, baseOffset, MaxReadBits, out error);
            case 3 or 4:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "读寄存器请求 PDU 应为 5 字节", pdu.Length, out error);
                return ValidateAddressQuantity(pdu, protocol, baseOffset, MaxReadRegisters, out error);
            case 5:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写单线圈请求 PDU 应为 5 字节", pdu.Length, out error);
                var coilValue = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
                if (coilValue is not (0x0000 or 0xFF00))
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.InvalidValue,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 线圈写值必须为 0x0000 或 0xFF00，实际 0x{coilValue:X4}"), baseOffset + 3);
                    return false;
                }
                return true;
            case 6:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写单寄存器请求 PDU 应为 5 字节", pdu.Length, out error);
                return true;
            case 15:
                if (pdu.Length < 6) return LengthError(protocol, baseOffset, "写多线圈请求 PDU 至少 6 字节", pdu.Length, out error);
                if (!ValidateAddressQuantity(pdu, protocol, baseOffset, MaxWriteCoils, out error)) return false;
                var coilQuantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
                var coilByteCount = pdu[5];
                if (coilByteCount != (coilQuantity + 7) / 8)
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.ByteCountMismatch,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 写多线圈字节数 {coilByteCount} 与数量 {coilQuantity} 不符"), baseOffset + 5);
                    return false;
                }
                if (pdu.Length != 6 + coilByteCount) return LengthError(protocol, baseOffset, "写多线圈请求长度与字节数不符", pdu.Length, out error);
                return true;
            case 16:
                if (pdu.Length < 6) return LengthError(protocol, baseOffset, "写多寄存器请求 PDU 至少 6 字节", pdu.Length, out error);
                if (!ValidateAddressQuantity(pdu, protocol, baseOffset, MaxWriteRegisters, out error)) return false;
                var registerQuantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
                var registerByteCount = pdu[5];
                if (registerByteCount != registerQuantity * 2)
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.ByteCountMismatch,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 写多寄存器字节数 {registerByteCount} 与数量 {registerQuantity} 不符"), baseOffset + 5);
                    return false;
                }
                if (pdu.Length != 6 + registerByteCount) return LengthError(protocol, baseOffset, "写多寄存器请求长度与字节数不符", pdu.Length, out error);
                return true;
            default:
                error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.IllegalFunction, $"{protocol} 非法功能码", baseOffset);
                return false;
        }
    }

    private static bool ValidateResponse(ReadOnlySpan<byte> pdu, string protocol, int baseOffset, out ProtocolError? error)
    {
        error = null;
        switch (pdu[0])
        {
            case 1 or 2:
                if (pdu.Length < 3) return LengthError(protocol, baseOffset, "读位响应 PDU 至少 3 字节", pdu.Length, out error);
                var bitBytes = pdu[1];
                if (bitBytes is < 1 or > 250)
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.ByteCountMismatch,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 读位响应字节数 {bitBytes} 超出 1～250"), baseOffset + 1);
                    return false;
                }
                if (pdu.Length != 2 + bitBytes) return LengthError(protocol, baseOffset, "读位响应长度与字节数不符", pdu.Length, out error);
                return true;
            case 3 or 4:
                if (pdu.Length < 3) return LengthError(protocol, baseOffset, "读寄存器响应 PDU 至少 3 字节", pdu.Length, out error);
                var registerBytes = pdu[1];
                if (registerBytes is < 2 or > 250 || registerBytes % 2 != 0)
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.ByteCountMismatch,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 读寄存器响应字节数 {registerBytes} 非法"), baseOffset + 1);
                    return false;
                }
                if (pdu.Length != 2 + registerBytes) return LengthError(protocol, baseOffset, "读寄存器响应长度与字节数不符", pdu.Length, out error);
                return true;
            case 5:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写单线圈响应 PDU 应为 5 字节", pdu.Length, out error);
                var coilValue = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
                if (coilValue is not (0x0000 or 0xFF00))
                {
                    error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.InvalidValue,
                        string.Create(CultureInfo.InvariantCulture, $"{protocol} 线圈写值必须为 0x0000 或 0xFF00，实际 0x{coilValue:X4}"), baseOffset + 3);
                    return false;
                }
                return true;
            case 6:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写单寄存器响应 PDU 应为 5 字节", pdu.Length, out error);
                return true;
            case 15:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写多线圈响应 PDU 应为 5 字节", pdu.Length, out error);
                return ValidateAddressQuantity(pdu, protocol, baseOffset, MaxWriteCoils, out error);
            case 16:
                if (pdu.Length != 5) return LengthError(protocol, baseOffset, "写多寄存器响应 PDU 应为 5 字节", pdu.Length, out error);
                return ValidateAddressQuantity(pdu, protocol, baseOffset, MaxWriteRegisters, out error);
            default:
                error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.IllegalFunction, $"{protocol} 非法功能码", baseOffset);
                return false;
        }
    }

    private static bool ValidateAddressQuantity(ReadOnlySpan<byte> pdu, string protocol, int baseOffset, int maxQuantity, out ProtocolError? error)
    {
        error = null;
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
        if (quantity < 1 || quantity > maxQuantity)
        {
            error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.QuantityOutOfRange,
                string.Create(CultureInfo.InvariantCulture, $"{protocol} 数量 {quantity} 超出 1～{maxQuantity}"), baseOffset + 3);
            return false;
        }
        if (address + quantity - 1 > ushort.MaxValue)
        {
            error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.AddressOutOfRange,
                string.Create(CultureInfo.InvariantCulture, $"{protocol} 起始地址 {address} + 数量 {quantity} 越过 65535"), baseOffset + 1);
            return false;
        }
        return true;
    }

    private static bool LengthError(string protocol, int baseOffset, string message, int actualLength, out ProtocolError? error)
    {
        error = ProtocolError.ProtocolFault(protocol, ProtocolErrorCode.LengthMismatch,
            string.Create(CultureInfo.InvariantCulture, $"{message}，实际 PDU {actualLength} 字节"), baseOffset);
        return false;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };
}
