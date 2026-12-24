namespace Scada.Core.Protocols;

/// <summary>
/// 各协议报文的硬性长度/数量上限。解析器、采集器与测试共用同一份常量，
/// 避免出现“这里校验、那里不校验”。
/// </summary>
public static class ProtocolLimits
{
    /// <summary>IEC 104 APDU 上限：APCI 6 字节 + ASDU 249 字节。</summary>
    public const int MaxIec104ApduLength = 255;
    public const int MaxIec104AsduLength = 249;

    /// <summary>IEC 104 长度字段（APDU 字节数减 2）的上限。</summary>
    public const int MaxIec104LengthField = MaxIec104ApduLength - 2;
    /// <summary>IEC 104 文本地址（含可选命令与 sbo 参数）上限。</summary>
    public const int MaxIec104AddressLength = 64;

    /// <summary>DNP3 链路层用户数据上限 250 字节；加上帧头与每 16 字节 2 字节 CRC 后整帧最大 292 字节。</summary>
    public const int MaxDnp3UserData = 250;
    public const int MaxDnp3LinkFrameLength = 292;
    /// <summary>DNP3 文本地址（含可选命令参数）上限。</summary>
    public const int MaxDnp3AddressLength = 64;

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

    /// <summary>Modbus 寄存器字符串上限：123 个写寄存器 / 125 个读寄存器对应 250 字节。</summary>
    public const int MaxModbusStringBytes = 250;

    /// <summary>S7 STRING 的声明长度与原文字节上限。</summary>
    public const int MaxS7StringLength = 254;

    /// <summary>OPC UA NodeId / 地址字符串上限（与 OpcNodeAddress 校验一致）。</summary>
    public const int MaxOpcNodeIdLength = 2048;

    /// <summary>MQTT 主题与 JSON 路径分别有上限，防止异常地址在解析与订阅时无限扩张。</summary>
    public const int MaxMqttAddressLength = 2048;
    public const int MaxMqttTopicLength = 512;
    public const int MaxMqttJsonPathLength = 256;

    /// <summary>Sparkplug B 度量名与单条载荷的上限。</summary>
    public const int MaxSparkplugMetricNameLength = 256;
    public const int MaxSparkplugPayloadBytes = 1_048_576;
    public const int MaxMqttPayloadBytes = 1_048_576;

    /// <summary>BACnet 对象实例号与地址文本上限；实例号范围 0～4194302。</summary>
    public const uint MaxBacnetInstance = 4_194_302;
    public const int MaxBacnetAddressLength = 64;

    /// <summary>EtherNet/IP 标签名与 ListIdentity 封装载荷上限。</summary>
    public const int MaxEtherNetIpTagLength = 1024;
    public const int MaxEtherNetIpPathLength = 64;
    public const int MaxEtherNetIpIdentityPayloadBytes = 16_384;

    /// <summary>FINS / MC / 基恩士 / 汇川 / 信捷地址文本的最大长度。</summary>
    public const int MaxVendorAddressLength = 32;
}
