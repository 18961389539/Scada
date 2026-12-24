namespace Scada.Protocols;

/// <summary>
/// 兼容层：协议上限统一由 <see cref="Scada.Core.Protocols.ProtocolLimits"/> 定义，
/// 这里仅转发常量，保持既有 Scada.Protocols 调用方源码兼容。
/// </summary>
public static class ProtocolLimits
{
    /// <summary>IEC 104 APDU 上限：APCI 6 字节 + ASDU 249 字节。</summary>
    public const int MaxIec104ApduLength = Scada.Core.Protocols.ProtocolLimits.MaxIec104ApduLength;
    public const int MaxIec104AsduLength = Scada.Core.Protocols.ProtocolLimits.MaxIec104AsduLength;

    /// <summary>IEC 104 长度字段（APDU 字节数减 2）的上限。</summary>
    public const int MaxIec104LengthField = Scada.Core.Protocols.ProtocolLimits.MaxIec104LengthField;
    /// <summary>IEC 104 文本地址（含可选命令与 sbo 参数）上限。</summary>
    public const int MaxIec104AddressLength = Scada.Core.Protocols.ProtocolLimits.MaxIec104AddressLength;

    /// <summary>DNP3 链路层用户数据上限 250 字节；加上帧头与每 16 字节 2 字节 CRC 后整帧最大 292 字节。</summary>
    public const int MaxDnp3UserData = Scada.Core.Protocols.ProtocolLimits.MaxDnp3UserData;
    public const int MaxDnp3LinkFrameLength = Scada.Core.Protocols.ProtocolLimits.MaxDnp3LinkFrameLength;
    /// <summary>DNP3 文本地址（含可选命令参数）上限。</summary>
    public const int MaxDnp3AddressLength = Scada.Core.Protocols.ProtocolLimits.MaxDnp3AddressLength;

    /// <summary>DNP3 应用层响应上限：链路用户数据减去 1 字节传输头。</summary>
    public const int MaxDnp3ApplicationLength = Scada.Core.Protocols.ProtocolLimits.MaxDnp3ApplicationLength;

    /// <summary>Modbus TCP ADU 上限：MBAP 7 字节 + PDU 253 字节。</summary>
    public const int MaxModbusTcpFrameLength = Scada.Core.Protocols.ProtocolLimits.MaxModbusTcpFrameLength;

    /// <summary>Modbus RTU ADU 上限：地址 1 + PDU 253 + CRC 2。</summary>
    public const int MaxModbusRtuFrameLength = Scada.Core.Protocols.ProtocolLimits.MaxModbusRtuFrameLength;

    /// <summary>Modbus ASCII 文本上限：':' + 2×256 个十六进制字符 + LRC 2 + CRLF 2。</summary>
    public const int MaxModbusAsciiFrameLength = Scada.Core.Protocols.ProtocolLimits.MaxModbusAsciiFrameLength;

    /// <summary>Modbus PDU 上限 253 字节（功能码 1 字节 + 数据 252 字节）。</summary>
    public const int MaxModbusPduLength = Scada.Core.Protocols.ProtocolLimits.MaxModbusPduLength;

    /// <summary>Modbus 寄存器字符串上限：123 个写寄存器 / 125 个读寄存器对应 250 字节。</summary>
    public const int MaxModbusStringBytes = Scada.Core.Protocols.ProtocolLimits.MaxModbusStringBytes;

    /// <summary>S7 STRING 的声明长度与原文字节上限。</summary>
    public const int MaxS7StringLength = Scada.Core.Protocols.ProtocolLimits.MaxS7StringLength;

    /// <summary>OPC UA NodeId / 地址字符串上限（与 OpcNodeAddress 校验一致）。</summary>
    public const int MaxOpcNodeIdLength = Scada.Core.Protocols.ProtocolLimits.MaxOpcNodeIdLength;

    /// <summary>MQTT 主题与 JSON 路径分别有上限，防止异常地址在解析与订阅时无限扩张。</summary>
    public const int MaxMqttAddressLength = Scada.Core.Protocols.ProtocolLimits.MaxMqttAddressLength;
    public const int MaxMqttTopicLength = Scada.Core.Protocols.ProtocolLimits.MaxMqttTopicLength;
    public const int MaxMqttJsonPathLength = Scada.Core.Protocols.ProtocolLimits.MaxMqttJsonPathLength;

    /// <summary>Sparkplug B 度量名与单条载荷的上限。</summary>
    public const int MaxSparkplugMetricNameLength = Scada.Core.Protocols.ProtocolLimits.MaxSparkplugMetricNameLength;
    public const int MaxSparkplugPayloadBytes = Scada.Core.Protocols.ProtocolLimits.MaxSparkplugPayloadBytes;
    public const int MaxMqttPayloadBytes = Scada.Core.Protocols.ProtocolLimits.MaxMqttPayloadBytes;

    /// <summary>BACnet 对象实例号与地址文本上限；实例号范围 0～4194302。</summary>
    public const uint MaxBacnetInstance = Scada.Core.Protocols.ProtocolLimits.MaxBacnetInstance;
    public const int MaxBacnetAddressLength = Scada.Core.Protocols.ProtocolLimits.MaxBacnetAddressLength;

    /// <summary>EtherNet/IP 标签名与 ListIdentity 封装载荷上限。</summary>
    public const int MaxEtherNetIpTagLength = Scada.Core.Protocols.ProtocolLimits.MaxEtherNetIpTagLength;
    public const int MaxEtherNetIpPathLength = Scada.Core.Protocols.ProtocolLimits.MaxEtherNetIpPathLength;
    public const int MaxEtherNetIpIdentityPayloadBytes = Scada.Core.Protocols.ProtocolLimits.MaxEtherNetIpIdentityPayloadBytes;

    /// <summary>FINS / MC / 基恩士 / 汇川 / 信捷地址文本的最大长度。</summary>
    public const int MaxVendorAddressLength = Scada.Core.Protocols.ProtocolLimits.MaxVendorAddressLength;
}
