using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;

namespace Scada.Core.Tests;

public class KeyenceSpecTests
{
    [Theory]
    [InlineData("dm100", TagDataType.UInt16, "DM100.U")]
    [InlineData("DM100.S", TagDataType.Int16, "DM100.S")]
    [InlineData("DM100.0", TagDataType.Bool, "DM100.U")]
    [InlineData("mr200", TagDataType.Bool, "MR200")]
    [InlineData("CTC12.D", TagDataType.UInt32, "CTC12.D")]
    public void AddressesUseTheHostLinkOperand(string text, TagDataType type, string operand)
    {
        Assert.True(KeyenceAddress.TryParse(text, type, out var address, out var error), error);
        Assert.Equal(operand, address.Operand);
    }

    [Fact]
    public void WordBoolWithoutABitAndTimerContactsAreRejected()
    {
        var device = new Device { Protocol = ProtocolType.Keyence, Host = "127.0.0.1", Port = 8501 };
        var spec = new KeyenceSpec();
        Assert.Equal("字软元件的 Bool 须写位号，如 DM100.0", spec.ValidateTag(Tag("DM100", TagDataType.Bool), device));
        Assert.Equal("定时器触点 T 和计数器触点 C 只读", spec.ValidateTag(Tag("T0", TagDataType.Bool, writable: true), device));
        Assert.Null(spec.ValidateTag(Tag("T0", TagDataType.Bool), device));
        Assert.Equal("数据类型 Int16 对应格式 S，与地址中的 .U 不一致", spec.ValidateTag(Tag("DM1.U", TagDataType.Int16), device));
    }

    [Fact]
    public void CommandsAndRepliesFollowTheHostLinkText()
    {
        Assert.True(KeyenceAddress.TryParse("DM100", TagDataType.UInt16, out var word, out _));
        Assert.Equal("RDS DM100.U 2", KeyenceHostLink.ReadCommand(word, 2));
        Assert.Equal("WR DM100.U 12", KeyenceHostLink.WriteCommand(word, [12]));
        Assert.Equal([12d, 34d], KeyenceHostLink.ParseValues("12 34\r", 2, KeyenceDataFormat.U));
        Assert.Equal("软元件编号无效（E0）", Assert.Throws<KeyenceReplyException>(() => KeyenceHostLink.ParseValues("E0\r", 1, KeyenceDataFormat.U)).Message);
        KeyenceHostLink.EnsureOk("OK\r");
    }

    [Fact]
    public void BatchSizeMustStayInsideTheHostLinkLimit()
    {
        var spec = new KeyenceSpec();
        var device = new Device { Protocol = ProtocolType.Keyence, Host = "127.0.0.1", Port = 8501, ProtocolOptions = """{"maxBatch":0}""" };
        Assert.Equal("单次读取个数须为 1～256", spec.ValidateDevice(device));
        device.ProtocolOptions = "";
        Assert.Null(spec.ValidateDevice(device));
    }

    private static Tag Tag(string node, TagDataType type, bool writable = false) =>
        new() { Area = TagArea.Address, NodeId = node, DataType = type, Writable = writable };
}
