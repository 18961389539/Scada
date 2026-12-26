using Scada.Core.Enums;
using Scada.Protocols;

namespace Scada.Protocols.Tests;

/// <summary>
/// P1-23 字节序契约：每个寄存器类型都以独立黄金 wire 字节校验 ABCD/BADC/CDAB/DCBA，
/// 覆盖 16 位类型只做字节交换、32/64 位类型按整段字节排列的稳定语义。
/// </summary>
public sealed class RegisterValueEndiannessContractTests
{
    [Fact]
    public void EveryRegisterTypeHasGoldenWireBytesForAllFourByteOrders()
    {
        var cases = new (TagDataType Type, double Value, byte[] Abcd, byte[] Badc, byte[] Cdab, byte[] Dcba)[]
        {
            // Int16 -12345 = 0xCFC7；16 位值只有 BADC 交换字节，其余顺序保持原序。
            (TagDataType.Int16, -12345, [0xCF, 0xC7], [0xC7, 0xCF], [0xCF, 0xC7], [0xCF, 0xC7]),
            // UInt16 4660 = 0x1234。
            (TagDataType.UInt16, 4660, [0x12, 0x34], [0x34, 0x12], [0x12, 0x34], [0x12, 0x34]),
            // Int32 -1234567 = 0xFFED2979。
            (TagDataType.Int32, -1234567, [0xFF, 0xED, 0x29, 0x79], [0xED, 0xFF, 0x79, 0x29],
                [0x29, 0x79, 0xFF, 0xED], [0x79, 0x29, 0xED, 0xFF]),
            // UInt32 305419896 = 0x12345678。
            (TagDataType.UInt32, 305_419_896, [0x12, 0x34, 0x56, 0x78], [0x34, 0x12, 0x78, 0x56],
                [0x56, 0x78, 0x12, 0x34], [0x78, 0x56, 0x34, 0x12]),
            // Float 103.0f = 0x42CE0000。
            (TagDataType.Float, 103, [0x42, 0xCE, 0x00, 0x00], [0xCE, 0x42, 0x00, 0x00],
                [0x00, 0x00, 0x42, 0xCE], [0x00, 0x00, 0xCE, 0x42]),
            // Double 123456.789 = 0x40FE240C9FBE76C9。
            (TagDataType.Double, 123456.789, [0x40, 0xFE, 0x24, 0x0C, 0x9F, 0xBE, 0x76, 0xC9],
                [0xFE, 0x40, 0x0C, 0x24, 0xBE, 0x9F, 0xC9, 0x76],
                [0x24, 0x0C, 0x40, 0xFE, 0x76, 0xC9, 0x9F, 0xBE],
                [0xC9, 0x76, 0xBE, 0x9F, 0x0C, 0x24, 0xFE, 0x40])
        };

        foreach (var item in cases)
        {
            Assert.Equal(item.Abcd.Length, RegisterValueCodec.ByteCount(item.Type));
            Assert.Equal(item.Abcd.Length / 2, RegisterValueCodec.RegisterCount(item.Type));
            AssertWire(item.Type, item.Value, ByteOrder.ABCD, item.Abcd);
            AssertWire(item.Type, item.Value, ByteOrder.BADC, item.Badc);
            AssertWire(item.Type, item.Value, ByteOrder.CDAB, item.Cdab);
            AssertWire(item.Type, item.Value, ByteOrder.DCBA, item.Dcba);
        }
    }

    [Fact]
    public void RegisterTypeCatalogAndSizesMatchTheSupportedMatrix()
    {
        var all = Enum.GetValues<TagDataType>();
        var registerTypes = all.Where(RegisterValueCodec.IsRegisterType).ToHashSet();
        Assert.Equal(new HashSet<TagDataType>
        {
            TagDataType.Bool, TagDataType.Int16, TagDataType.UInt16,
            TagDataType.Int32, TagDataType.UInt32, TagDataType.Float, TagDataType.Double
        }, registerTypes);

        foreach (var type in all)
            Assert.Equal(RegisterValueCodec.RegisterCount(type) * 2, RegisterValueCodec.ByteCount(type));
        foreach (var type in registerTypes.Where(type => type is TagDataType.Int32 or TagDataType.UInt32 or TagDataType.Float))
            Assert.Equal(2, RegisterValueCodec.RegisterCount(type));
        Assert.Equal(4, RegisterValueCodec.RegisterCount(TagDataType.Double));
        Assert.Equal(1, RegisterValueCodec.RegisterCount(TagDataType.Bool));
        Assert.Equal(1, RegisterValueCodec.RegisterCount(TagDataType.String));
    }

    [Fact]
    public void StringAndUnknownByteOrderAreRejectedInsteadOfSilentlyCoerced()
    {
        var unknownOrder = (ByteOrder)99;
        Assert.False(RegisterValueCodec.TryDecodeRegister([0, 1], 0, TagDataType.UInt16, unknownOrder, out _, out var decodeError));
        Assert.Contains("不支持的字节序", decodeError);
        Assert.False(RegisterValueCodec.TryEncodeRegister(1, TagDataType.UInt16, unknownOrder, new byte[2], out var encodeError));
        Assert.Contains("不支持的字节序", encodeError);

        Assert.False(RegisterValueCodec.TryDecodeRegister([0, 1], 0, TagDataType.String, ByteOrder.ABCD, out _, out var stringError));
        Assert.Contains("不是寄存器值", stringError);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RegisterValueCodec.EncodeRegister(1, TagDataType.String, ByteOrder.ABCD));
        Assert.Throws<ProtocolFormatException>(() =>
            RegisterValueCodec.DecodeRegister([0, 1], 0, TagDataType.String, ByteOrder.ABCD));
    }

    private static void AssertWire(TagDataType type, double value, ByteOrder order, byte[] golden)
    {
        var encoded = RegisterValueCodec.EncodeRegister(value, type, order);
        Assert.Equal(golden, encoded);
        Assert.Equal(value, RegisterValueCodec.DecodeRegister(golden, 0, type, order), 6);
    }
}
