using System.Net.Sockets;
using Scada.Protocols;

namespace Scada.Protocols.Tests;

/// <summary>错误分类契约：协议错误 / 通信错误 / 数据质量错误必须可区分，且旧构造方式保持兼容。</summary>
public class ProtocolErrorClassificationTests
{
    [Fact]
    public void ExceptionClassification_SeparatesProtocolFromCommunication()
    {
        Assert.Equal(ProtocolErrorCategory.Protocol,
            ProtocolErrorClassifier.Classify(new ProtocolFormatException("ModbusRtu", "CRC 错误")));
        Assert.Equal(ProtocolErrorCategory.Communication,
            ProtocolErrorClassifier.Classify(new TimeoutException("响应超时")));
        Assert.Equal(ProtocolErrorCategory.Communication,
            ProtocolErrorClassifier.Classify(new IOException("链路断开")));
        Assert.Equal(ProtocolErrorCategory.Communication,
            ProtocolErrorClassifier.Classify(new SocketException()));
        Assert.Null(ProtocolErrorClassifier.Classify(new InvalidOperationException("代码缺陷不是协议错误")));
        Assert.Null(ProtocolErrorClassifier.Classify(null));

        // 协议异常被外层 IOException 包装时仍应识别为协议错误，而不是泛化成通信错误。
        var wrapped = new IOException("外层", new ProtocolFormatException("IEC104", "长度不符"));
        Assert.Equal(ProtocolErrorCategory.Protocol, ProtocolErrorClassifier.Classify(wrapped));
    }

    [Fact]
    public void ValueClassification_FiniteIsHealthy_NonFiniteIsDataQuality()
    {
        Assert.Null(ProtocolErrorClassifier.ClassifyValue(0, "Modbus"));
        Assert.Null(ProtocolErrorClassifier.ClassifyValue(-123.5, "Modbus"));
        Assert.Null(ProtocolErrorClassifier.ClassifyValue(double.MaxValue, "Modbus"));

        foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var error = ProtocolErrorClassifier.ClassifyValue(value, "Modbus");
            Assert.NotNull(error);
            Assert.Equal(ProtocolErrorCategory.DataQuality, error.Category);
            Assert.Equal(ProtocolErrorCode.NonFiniteValue, error.Code);
        }

        var timestamp = ProtocolErrorClassifier.InvalidTimestamp("DNP3", 281_474_976_710_655);
        Assert.Equal(ProtocolErrorCategory.DataQuality, timestamp.Category);
        Assert.Equal(ProtocolErrorCode.InvalidTimestamp, timestamp.Code);
        var cp56 = ProtocolErrorClassifier.InvalidTimestamp("IEC104", "CP56 字段非法");
        Assert.Equal(ProtocolErrorCategory.DataQuality, cp56.Category);
        Assert.Equal(ProtocolErrorCode.InvalidTimestamp, cp56.Code);
    }

    [Fact]
    public void ProtocolFormatException_CarriesCodeCategoryAndOffset()
    {
        var error = new ProtocolFormatException("IEC104", ProtocolErrorCode.LengthMismatch, "长度不符", 1);
        Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
        Assert.Equal(ProtocolErrorCode.LengthMismatch, error.Code);
        Assert.Equal("IEC104", error.Protocol);
        Assert.Equal(1, error.Offset);
        Assert.Contains("偏移 1", error.Message);
        Assert.Equal(ProtocolErrorCode.LengthMismatch, error.ToError().Code);

        // 旧的两参数构造方式仍然可用，默认错误码为 InvalidFrame。
        var legacy = new ProtocolFormatException("Modbus", "旧消息");
        Assert.Equal(ProtocolErrorCode.InvalidFrame, legacy.Code);
        Assert.Equal(ProtocolErrorCategory.Protocol, legacy.Category);
    }

    [Fact]
    public void CommunicationFaultFactory_IsDistinctFromProtocolAndDataQuality()
    {
        var communication = ProtocolError.CommunicationFault("Modbus", ProtocolErrorCode.DuplicateResponse, "重复响应");
        Assert.Equal(ProtocolErrorCategory.Communication, communication.Category);
        Assert.NotEqual(ProtocolErrorCategory.Protocol, communication.Category);
        Assert.NotEqual(ProtocolErrorCategory.DataQuality, communication.Category);

        var format = ProtocolError.ProtocolFault("Modbus", ProtocolErrorCode.CrcMismatch, "CRC 错误");
        Assert.Equal(ProtocolErrorCategory.Protocol, format.Category);
        var quality = ProtocolError.DataQualityFault("Modbus", ProtocolErrorCode.NonFiniteValue, "NaN");
        Assert.Equal(ProtocolErrorCategory.DataQuality, quality.Category);
    }
}