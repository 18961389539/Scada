using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Protocols;

/// <summary>
/// 驱动 SDK 的字节序、数据类型与质量码映射边界。
/// 协议插件必须把原始寄存器/字节翻译成平台规范 <see cref="TagDataType"/> 与 <see cref="TagQuality"/>；
/// 本类提供统一的非法值识别与编码/解码入口，避免每个第三方驱动自行发明一套规则。
/// </summary>
public static class DriverDataMapper
{
    public static bool IsValidByteOrder(ByteOrder byteOrder) =>
        byteOrder is ByteOrder.ABCD or ByteOrder.BADC or ByteOrder.CDAB or ByteOrder.DCBA;

    public static bool IsValidDataType(TagDataType dataType) => Enum.IsDefined(dataType);

    public static TagQuality NormalizeQuality(TagQuality quality) =>
        Enum.IsDefined(quality) ? quality : TagQuality.Bad;

    public static double DecodeRegister(ReadOnlySpan<byte> block, int registerOffset, TagDataType dataType, ByteOrder byteOrder) =>
        RegisterValueCodec.DecodeRegister(block, registerOffset, dataType, byteOrder);

    public static byte[] EncodeRegister(double value, TagDataType dataType, ByteOrder byteOrder) =>
        RegisterValueCodec.EncodeRegister(value, dataType, byteOrder);

    public static DriverSdkViolation? ValidateReadRequest(ReadRequest request, DriverCapabilities capabilities,
        ByteOrder? deviceByteOrder = null)
    {
        if (!Enum.IsDefined(request.DataType) || !capabilities.SupportsDataType(request.DataType))
            return new(DriverSdkErrorCodes.DataTypeUnsupported,
                $"测点 #{request.TagId} 的数据类型 {request.DataType} 不在驱动声明的支持范围内");
        var order = request.ByteOrder;
        if (!IsValidByteOrder(order) || !capabilities.SupportsByteOrder(order)
            || (deviceByteOrder is { } deviceOrder && !IsValidByteOrder(deviceOrder)))
            return new(DriverSdkErrorCodes.ByteOrderInvalid,
                $"请求字节序 {(int)order} 不受支持（测点 #{request.TagId}）");
        if (request.Length <= 0 || request.TextLength < 0)
            return new(DriverSdkErrorCodes.AddressInvalid, $"测点 #{request.TagId} 的读取长度无效");
        if (ValidateAddress(request.TagId, request.Address, request.AddressText, capabilities) is { } address)
            return address;
        return null;
    }

    public static DriverSdkViolation? ValidateWriteRequest(WriteRequest request, DriverCapabilities capabilities,
        ByteOrder? deviceByteOrder = null)
    {
        if (!Enum.IsDefined(request.DataType) || !capabilities.SupportsDataType(request.DataType))
            return new(DriverSdkErrorCodes.DataTypeUnsupported,
                $"测点 #{request.TagId} 的数据类型 {request.DataType} 不在驱动声明的支持范围内");
        var order = request.ByteOrder;
        if (!IsValidByteOrder(order) || !capabilities.SupportsByteOrder(order)
            || (deviceByteOrder is { } deviceOrder && !IsValidByteOrder(deviceOrder)))
            return new(DriverSdkErrorCodes.ByteOrderInvalid,
                $"请求字节序 {(int)order} 不受支持（测点 #{request.TagId}）");
        if (request.Length <= 0 || request.TextLength < 0)
            return new(DriverSdkErrorCodes.AddressInvalid, $"测点 #{request.TagId} 的写入长度无效");
        if (ValidateAddress(request.TagId, request.Address, request.AddressText, capabilities) is { } address)
            return address;
        return null;
    }

    public static DriverSdkViolation? ValidateAddress(int tagId, int address, string? addressText,
        DriverCapabilities capabilities)
    {
        if (!string.IsNullOrWhiteSpace(addressText))
        {
            if (address < 0)
                return new(DriverSdkErrorCodes.AddressInvalid, $"测点 #{tagId} 的文本地址偏移无效");
            return null;
        }
        if (address < 0)
            return new(DriverSdkErrorCodes.AddressInvalid, $"测点 #{tagId} 的地址 {address} 为负数");
        if (capabilities.MaxAddressRange > 0 && address > capabilities.MaxAddressRange)
            return new(DriverSdkErrorCodes.AddressInvalid,
                $"测点 #{tagId} 的地址 {address} 超过协议上限 {capabilities.MaxAddressRange}");
        return null;
    }
}
