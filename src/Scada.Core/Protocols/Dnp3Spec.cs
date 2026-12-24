using System.Globalization;
using System.Text.RegularExpressions;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Protocols;

public sealed class Dnp3DeviceOptions
{
    /// <summary>主站链路地址，0～65535。</summary>
    public int LocalAddress { get; set; } = 1;
    /// <summary>子站（出站设备）链路地址，0～65535。</summary>
    public int RemoteAddress { get; set; } = 1;
    /// <summary>Class 1–3 事件轮询周期（秒）。0 = 仅随完整性召唤读取。</summary>
    public int EventIntervalSec { get; set; } = 5;
    /// <summary>完整性（Class 0）召唤周期（秒）。0 = 仅在连接建立时召唤。</summary>
    public int IntegrityIntervalSec { get; set; } = 900;
    /// <summary>连接后尝试写时钟；失败不作为连通性前置条件。</summary>
    public bool ClockSync { get; set; } = true;
    /// <summary>子站时标按 UTC 解释；false 按服务器本地时区解释。</summary>
    public bool DeviceTimeUtc { get; set; } = true;
    /// <summary>连接后请求允许 Class 1–3 自发上送。可选，不是演示必需。</summary>
    public bool EnableUnsolicited { get; set; }
}

public enum Dnp3ObjectKind { BinaryInput, AnalogInput, BinaryOutput, AnalogOutput }
public enum Dnp3Command { Crob, AnalogOutput }

/// <summary>
/// DNP3 测点地址，对标 104 的可解析 NodeId：
/// <c>BI:3</c>、<c>AI:10</c>、<c>BO:1;cmd=CROB</c>、<c>AO:2;cmd=AO</c>。点号为 0～65535。
/// </summary>
public sealed partial record Dnp3Address(Dnp3ObjectKind Kind, int Index, Dnp3Command? Command)
{
    [GeneratedRegex(@"^(BI|AI|BO|AO):(\d{1,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex PointPattern();

    public static bool TryParse(string text, out Dnp3Address address, out string? error)
    {
        address = null!; error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "DNP3 地址不能为空"; return false; }
        if (text.Length > ProtocolLimits.MaxDnp3AddressLength)
        {
            error = $"DNP3 地址长度不能超过 {ProtocolLimits.MaxDnp3AddressLength} 个字符";
            return false;
        }
        var parts = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var m = PointPattern().Match(parts[0]);
        if (!m.Success) { error = "DNP3 地址应为 BI|AI|BO|AO:点号，可写测点追加 ;cmd=CROB 或 ;cmd=AO"; return false; }
        var index = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (index is < 0 or > 65535) { error = "DNP3 点号须为 0～65535"; return false; }
        var kind = m.Groups[1].Value.ToUpperInvariant() switch
        {
            "BI" => Dnp3ObjectKind.BinaryInput,
            "AI" => Dnp3ObjectKind.AnalogInput,
            "BO" => Dnp3ObjectKind.BinaryOutput,
            _ => Dnp3ObjectKind.AnalogOutput
        };
        Dnp3Command? command = null;
        foreach (var part in parts.Skip(1))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("cmd", StringComparison.OrdinalIgnoreCase))
            {
                if (kv[1].Equals("CROB", StringComparison.OrdinalIgnoreCase)) command = Dnp3Command.Crob;
                else if (kv[1].Equals("AO", StringComparison.OrdinalIgnoreCase)) command = Dnp3Command.AnalogOutput;
                else { error = "命令须为 cmd=CROB 或 cmd=AO"; return false; }
            }
            else { error = $"未知地址参数“{part}”（支持 cmd=CROB 或 cmd=AO）"; return false; }
        }
        address = new(kind, index, command);
        return true;
    }
}

/// <summary>把 DNP3 品质标志映射到现有 <see cref="TagQuality"/>，并给出中文细节。</summary>
public static class Dnp3Quality
{
    public const byte Online = 0x01;
    public const byte Restart = 0x02;
    public const byte CommLost = 0x04;
    public const byte RemoteForced = 0x08;
    public const byte LocalForced = 0x10;
    public const byte OverRange = 0x20;
    public const byte ReferenceErr = 0x40;
    public const byte BinaryState = 0x80;

    public static (TagQuality Quality, string? Detail) FromFlags(byte flags, bool analog)
    {
        if ((flags & CommLost) != 0) return (TagQuality.CommFailure, "通信中断");
        if ((flags & Online) == 0) return (TagQuality.Bad, "品质未在线");
        if ((flags & Restart) != 0) return (TagQuality.Uncertain, "装置重启");
        if (analog && (flags & OverRange) != 0) return (TagQuality.Uncertain, "越限");
        if (analog && (flags & ReferenceErr) != 0) return (TagQuality.Uncertain, "基准错误");
        if ((flags & RemoteForced) != 0) return (TagQuality.Uncertain, "远方强制");
        if ((flags & LocalForced) != 0) return (TagQuality.Uncertain, "就地强制");
        return (TagQuality.Good, null);
    }

    public static double BinaryValue(byte flags) => (flags & BinaryState) != 0 ? 1 : 0;
}

public sealed class Dnp3Spec : IProtocolSpec
{
    public ProtocolType Protocol => ProtocolType.Dnp3;
    public bool UsesHostPort => true;
    public bool UsesCredentials => false;
    public ProtocolFormSpec Form => ProtocolForms.Dnp3;

    public string? ValidateDevice(Device device)
    {
        if (ProtocolCatalog.TryOptions<Dnp3DeviceOptions>(device, out var o) is string error) return error;
        if (o.LocalAddress is < 0 or > 65535) return "主站地址须为 0～65535";
        if (o.RemoteAddress is < 0 or > 65535) return "子站地址须为 0～65535";
        if (o.EventIntervalSec is < 0 or > 86400 || o.IntegrityIntervalSec is < 0 or > 86400)
            return "轮询周期须为 0～86400 秒";
        return null;
    }

    public string? ValidateTag(Tag tag, Device? device)
    {
        if (!Dnp3Address.TryParse(tag.NodeId, out var a, out var error)) return error;
        if (tag.Writable && a.Command is null) return "可写 DNP3 测点须用 ;cmd=CROB 或 ;cmd=AO 指定命令";
        if (!tag.Writable && a.Command is not null) return "配置了 cmd 的测点须设为可写";
        if (a.Kind == Dnp3ObjectKind.BinaryInput && tag.DataType != TagDataType.Bool)
            return "二进制输入（BI）须为 Bool 类型";
        if (a.Kind == Dnp3ObjectKind.BinaryOutput && a.Command == Dnp3Command.Crob && tag.DataType != TagDataType.Bool)
            return "二进制输出（CROB）须配合 Bool 测点";
        if (a.Kind is Dnp3ObjectKind.BinaryInput or Dnp3ObjectKind.BinaryOutput && a.Command is Dnp3Command.AnalogOutput)
            return "二进制测点不能使用 cmd=AO";
        if (a.Kind is Dnp3ObjectKind.AnalogInput or Dnp3ObjectKind.AnalogOutput && a.Command is Dnp3Command.Crob)
            return "模拟测点不能使用 cmd=CROB";
        if (a.Kind == Dnp3ObjectKind.AnalogOutput && tag.DataType == TagDataType.Bool)
            return "模拟输出（AO）不能用于 Bool 测点";
        if (a.Kind == Dnp3ObjectKind.AnalogInput && tag.DataType == TagDataType.Bool)
            return "模拟输入（AI）不能用于 Bool 测点";
        if (a.Command == Dnp3Command.Crob && a.Kind != Dnp3ObjectKind.BinaryOutput)
            return "cmd=CROB 只能用于 BO 测点";
        if (a.Command == Dnp3Command.AnalogOutput && a.Kind != Dnp3ObjectKind.AnalogOutput)
            return "cmd=AO 只能用于 AO 测点";
        return null;
    }
}
