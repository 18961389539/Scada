using System.Globalization;
using System.Net.Sockets;

namespace Scada.Protocols;

/// <summary>
/// 协议层故障分类。调用方据此决定处置方式：
/// 协议错误 = 报文不合规（CRC/长度/功能码/地址等），通信错误 = 链路或事务异常（超时/迟到/重复响应），
/// 数据质量错误 = 报文结构合法但值不可信（非有限浮点、无效时标等），不能把三者都归成“通信失败”。
/// </summary>
public enum ProtocolErrorCategory
{
    Protocol = 0,
    Communication = 1,
    DataQuality = 2,
}

/// <summary>协议层稳定错误码：测试与样本按它断言，不依赖可读文案。</summary>
public enum ProtocolErrorCode
{
    None = 0,
    EmptyFrame,
    ShortFrame,
    OversizedFrame,
    LengthMismatch,
    ByteCountMismatch,
    CrcMismatch,
    LrcMismatch,
    InvalidStartByte,
    InvalidProtocolId,
    InvalidHex,
    InvalidFrame,
    InvalidValue,
    IllegalFunction,
    IllegalExceptionCode,
    AddressOutOfRange,
    QuantityOutOfRange,
    InvalidByteOrder,
    UnsupportedType,
    NonFiniteValue,
    InvalidTimestamp,
    DuplicateResponse,
    LateResponse,
    UnexpectedResponse,
    Timeout,
    StationMismatch,
}

/// <summary>结构化的协议层错误：分类 + 稳定错误码 + 协议名 + 可读消息 + 报文偏移。</summary>
public sealed record ProtocolError(
    ProtocolErrorCategory Category,
    ProtocolErrorCode Code,
    string Protocol,
    string Message,
    int? Offset = null)
{
    public static ProtocolError ProtocolFault(string protocol, ProtocolErrorCode code, string message, int? offset = null) =>
        new(ProtocolErrorCategory.Protocol, code, protocol, message, offset);

    public static ProtocolError CommunicationFault(string protocol, ProtocolErrorCode code, string message) =>
        new(ProtocolErrorCategory.Communication, code, protocol, message);

    public static ProtocolError DataQualityFault(string protocol, ProtocolErrorCode code, string message) =>
        new(ProtocolErrorCategory.DataQuality, code, protocol, message);

    public static string NameOf(ProtocolErrorCategory category) => category switch
    {
        ProtocolErrorCategory.Protocol => "protocol",
        ProtocolErrorCategory.Communication => "communication",
        _ => "data_quality",
    };
}

/// <summary>统一的协议层错误分类入口。</summary>
public static class ProtocolErrorClassifier
{
    /// <summary>
    /// 把异常归到协议/通信两类；无法识别（例如代码缺陷）返回 null。
    /// 数据质量错误不是异常路径，由 <see cref="ClassifyValue"/> 与 <see cref="InvalidTimestamp"/> 产出。
    /// </summary>
    public static ProtocolErrorCategory? Classify(Exception? exception)
    {
        if (exception is null) return null;
        ProtocolErrorCategory? fallback = null;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is ProtocolFormatException format) return format.Category;
            if (fallback is null && current is TimeoutException or OperationCanceledException or SocketException or IOException)
                fallback = ProtocolErrorCategory.Communication;
        }
        return fallback;
    }

    /// <summary>有限数值是正常值；NaN/Infinity 归数据质量错误。</summary>
    public static ProtocolError? ClassifyValue(double value, string protocol)
    {
        if (double.IsFinite(value)) return null;
        return ProtocolError.DataQualityFault(protocol, ProtocolErrorCode.NonFiniteValue,
            string.Create(CultureInfo.InvariantCulture, $"{protocol} 数值不是有限值：{value}"));
    }

    /// <summary>48 位 DNP3 时间戳或 7 字节 CP56Time2a 解码失败/越界时归数据质量错误。</summary>
    public static ProtocolError InvalidTimestamp(string protocol, long rawMilliseconds) =>
        InvalidTimestamp(protocol, string.Create(CultureInfo.InvariantCulture, $"{protocol} 时间戳 {rawMilliseconds} 超出可表示范围"));

    public static ProtocolError InvalidTimestamp(string protocol, string detail) =>
        ProtocolError.DataQualityFault(protocol, ProtocolErrorCode.InvalidTimestamp, detail);
}
