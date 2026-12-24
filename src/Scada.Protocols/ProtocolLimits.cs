namespace Scada.Protocols;

/// <summary>各协议报文的硬性长度/数量上限。解析器与流式扫描器共用同一份常量，避免出现“这里校验、那里不校验”。</summary>
public static class ProtocolLimits
{
    /// <summary>IEC 104 APDU 上限：APCI 6 字节 + ASDU 249 字节。</summary>
    public const int MaxIec104ApduLength = 255;
    public const int MaxIec104AsduLength = 249;

    /// <summary>IEC 104 长度字段（APDU 字节数减 2）的上限。</summary>
    public const int MaxIec104LengthField = MaxIec104ApduLength - 2;

    /// <summary>DNP3 链路层用户数据上限 250 字节；加上帧头与每 16 字节 2 字节 CRC 后整帧最大 292 字节。</summary>
    public const int MaxDnp3UserData = 250;
    public const int MaxDnp3LinkFrameLength = 292;

    /// <summary>DNP3 应用层响应上限：链路用户数据减去 1 字节传输头。</summary>
    public const int MaxDnp3ApplicationLength = MaxDnp3UserData - 1;

    /// <summary>Modbus TCP ADU 上限：MBAP 7 字节 + PDU 253 字节。</summary>
    public const int MaxModbusTcpFrameLength = 260;

    /// <summary>Modbus RTU ADU 上限：地址 1 + PDU 253 + CRC 2。</summary>
    public const int MaxModbusRtuFrameLength = 256;

    /// <summary>Modbus ASCII 文本上限：':' + 2×256 个十六进制字符 + LRC 2 + CRLF 2。</summary>
    public const int MaxModbusAsciiFrameLength = 515;

    /// <summary>Modbus PDU 上限 253 字节（功能码 1 字节 + 数据 252 字节）。</summary>
    public const int MaxModbusPduLength = 253;
}