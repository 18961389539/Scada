using System.Globalization;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Protocols;

public sealed class KeyenceDeviceOptions
{
    /// <summary>连续软元件合并成一条 RDS 的个数上限。</summary>
    public int MaxBatch { get; set; } = 64;
}

public enum KeyenceDataFormat { Bit, U, S, D, L, F, Df }

/// <summary>
/// 基恩士 KV 上位链路地址：<c>DM100</c>、<c>DM100.U</c>、<c>DM100.0</c>、<c>MR200</c>。
/// 字格式可以省略，由测点数据类型决定。
/// </summary>
public sealed record KeyenceAddress(string Device, int Number, int? Bit, KeyenceDataFormat Format)
{
    // 长名字在前，避免 C 吃掉 CR、T 吃掉 TM。
    private static readonly string[] Devices =
    [
        "CTH", "CTC", "MR", "LR", "CR", "VB", "DM", "EM", "FM", "ZF", "TM", "CM", "TC", "TS", "CC", "CS", "AT", "R", "B", "W", "T", "C"
    ];

    private static readonly HashSet<string> BitDevices = new(StringComparer.Ordinal) { "R", "B", "MR", "LR", "CR", "VB", "T", "C" };

    public bool BitDevice => Format == KeyenceDataFormat.Bit;
    public int Stride => Format switch
    {
        KeyenceDataFormat.D or KeyenceDataFormat.L or KeyenceDataFormat.F => 2,
        KeyenceDataFormat.Df => 4,
        _ => 1
    };

    public string Operand => Format switch
    {
        KeyenceDataFormat.Bit => $"{Device}{Number}",
        KeyenceDataFormat.U => $"{Device}{Number}.U",
        KeyenceDataFormat.S => $"{Device}{Number}.S",
        KeyenceDataFormat.D => $"{Device}{Number}.D",
        KeyenceDataFormat.L => $"{Device}{Number}.L",
        KeyenceDataFormat.F => $"{Device}{Number}.F",
        _ => $"{Device}{Number}.DF"
    };

    public KeyenceAddress At(int number) => this with { Number = number, Bit = null };

    public static bool TryParse(string? text, TagDataType dataType, out KeyenceAddress address, out string? error)
    {
        address = null!;
        error = null;
        if (dataType == TagDataType.String) { error = "基恩士上位链路不支持字符串测点"; return false; }
        if (string.IsNullOrWhiteSpace(text)) { error = "基恩士地址不能为空"; return false; }
        if (text.Length > ProtocolLimits.MaxVendorAddressLength) { error = $"基恩士地址长度不能超过 {ProtocolLimits.MaxVendorAddressLength} 个字符"; return false; }
        var raw = text.Trim().ToUpperInvariant();
        if (raw.Any(char.IsWhiteSpace)) { error = "基恩士地址不能包含空格"; return false; }
        string? device = null;
        foreach (var candidate in Devices)
        {
            if (raw.StartsWith(candidate, StringComparison.Ordinal) && raw.Length > candidate.Length && char.IsDigit(raw[candidate.Length]))
            {
                device = candidate;
                break;
            }
        }
        if (device is null)
        {
            error = "不认识的基恩士软元件。位：R/B/MR/LR/CR/VB/T/C；字：DM/EM/FM/ZF/W/TM/CM/TC/TS/CC/CS/AT/CTH/CTC";
            return false;
        }
        var rest = raw[device.Length..];
        var dot = rest.IndexOf('.');
        var numberText = dot < 0 ? rest : rest[..dot];
        var suffix = dot < 0 ? null : rest[(dot + 1)..];
        if (suffix is "") { error = "基恩士地址的小数点后缺少格式或位号"; return false; }
        if (!int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 0 or > 9_999_999)
        {
            error = "软元件编号须为 0～9999999";
            return false;
        }
        var bitDevice = BitDevices.Contains(device);
        if (bitDevice)
        {
            if (suffix is not null) { error = "位软元件不带数据格式或位号"; return false; }
            if (dataType != TagDataType.Bool) { error = "继电器和触点须为 Bool"; return false; }
            address = new(device, number, null, KeyenceDataFormat.Bit);
            return true;
        }
        if (!ExpectedFormat(dataType, out var expected, out error)) return false;
        if (suffix is not null && int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var bit))
        {
            if (dataType != TagDataType.Bool) { error = "带位号的地址须为 Bool，如 DM100.0"; return false; }
            if (bit is < 0 or > 15) { error = "字位须为 0～15"; return false; }
            address = new(device, number, bit, KeyenceDataFormat.U);
            return true;
        }
        if (dataType == TagDataType.Bool) { error = "字软元件的 Bool 须写位号，如 DM100.0"; return false; }
        if (suffix is not null)
        {
            if (!TryFormat(suffix, out var written)) { error = "数据格式须为 U/S/D/L/F/DF"; return false; }
            if (written != expected) { error = $"数据类型 {dataType} 对应格式 {Suffix(expected)}，与地址中的 .{suffix} 不一致"; return false; }
        }
        address = new(device, number, null, expected);
        return true;
    }

    public static string Suffix(KeyenceDataFormat format) => format switch
    {
        KeyenceDataFormat.U => "U",
        KeyenceDataFormat.S => "S",
        KeyenceDataFormat.D => "D",
        KeyenceDataFormat.L => "L",
        KeyenceDataFormat.F => "F",
        KeyenceDataFormat.Df => "DF",
        _ => ""
    };

    private static bool ExpectedFormat(TagDataType dataType, out KeyenceDataFormat format, out string? error)
    {
        error = null;
        format = dataType switch
        {
            TagDataType.Bool or TagDataType.UInt16 => KeyenceDataFormat.U,
            TagDataType.Int16 => KeyenceDataFormat.S,
            TagDataType.UInt32 => KeyenceDataFormat.D,
            TagDataType.Int32 => KeyenceDataFormat.L,
            TagDataType.Float => KeyenceDataFormat.F,
            TagDataType.Double => KeyenceDataFormat.Df,
            _ => KeyenceDataFormat.Bit
        };
        if (format == KeyenceDataFormat.Bit && dataType != TagDataType.Bool)
        {
            error = "基恩士上位链路不支持该数据类型";
            return false;
        }
        return true;
    }

    private static bool TryFormat(string suffix, out KeyenceDataFormat format)
    {
        format = suffix switch
        {
            "U" => KeyenceDataFormat.U,
            "S" => KeyenceDataFormat.S,
            "D" => KeyenceDataFormat.D,
            "L" => KeyenceDataFormat.L,
            "F" => KeyenceDataFormat.F,
            "DF" => KeyenceDataFormat.Df,
            _ => KeyenceDataFormat.Bit
        };
        return format != KeyenceDataFormat.Bit;
    }
}

/// <summary>上位链路返回 E0 这类设备错误。连接仍在，只这一条命令失败。</summary>
public sealed class KeyenceReplyException : IOException
{
    public KeyenceReplyException(string message) : base(message) { }
}

/// <summary>KV 上位链路 ASCII 命令。帧以 CR 结束，批量值用空格分隔。</summary>
public static class KeyenceHostLink
{
    public static string ReadCommand(KeyenceAddress address, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return count == 1 ? $"RD {address.Operand}" : $"RDS {address.Operand} {count}";
    }

    public static string WriteCommand(KeyenceAddress address, IReadOnlyList<double> values)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(values.Count, 1, nameof(values));
        var body = string.Join(' ', values.Select(value => Format(value, address.Format)));
        return values.Count == 1 ? $"WR {address.Operand} {body}" : $"WRS {address.Operand} {values.Count} {body}";
    }

    public static double[] ParseValues(string reply, int count, KeyenceDataFormat format)
    {
        var text = Normalize(reply);
        if (TryError(text, out var error)) throw new KeyenceReplyException(error);
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count) throw new KeyenceReplyException($"上位链路应答个数不符：期望 {count}，实际 {parts.Length}");
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (!TryValue(parts[i], format, out values[i]))
                throw new KeyenceReplyException($"上位链路应答“{parts[i]}”无法按 {KeyenceAddress.Suffix(format)} 解析");
        }
        return values;
    }

    public static void EnsureOk(string reply)
    {
        var text = Normalize(reply);
        if (TryError(text, out var error)) throw new KeyenceReplyException(error);
        if (!text.Equals("OK", StringComparison.Ordinal)) throw new KeyenceReplyException($"上位链路写入未确认：{text}");
    }

    public static string Format(double value, KeyenceDataFormat format)
    {
        if (!double.IsFinite(value)) throw new InvalidOperationException("写入值必须是有限数值");
        return format switch
        {
            KeyenceDataFormat.Bit => value != 0 ? "1" : "0",
            KeyenceDataFormat.U => checked((ushort)value).ToString(CultureInfo.InvariantCulture),
            KeyenceDataFormat.S => checked((short)value).ToString(CultureInfo.InvariantCulture),
            KeyenceDataFormat.D => checked((uint)value).ToString(CultureInfo.InvariantCulture),
            KeyenceDataFormat.L => checked((int)value).ToString(CultureInfo.InvariantCulture),
            KeyenceDataFormat.F => ((float)value).ToString("G9", CultureInfo.InvariantCulture),
            KeyenceDataFormat.Df => value.ToString("G17", CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException("不支持的上位链路格式")
        };
    }

    private static string Normalize(string reply) => (reply ?? "").Trim().TrimEnd('\r', '\n').Trim();

    private static bool TryError(string text, out string message)
    {
        message = "";
        var code = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (code.Length < 2 || code[0] != 'E' || !code[1..].All(char.IsDigit)) return false;
        message = code switch
        {
            "E0" => "软元件编号无效（E0）",
            "E1" => "上位链路命令无效（E1）",
            "E2" => "PLC 程序未登录（E2）",
            "E4" => "PLC 禁止写入（E4）",
            _ => $"上位链路返回 {code}"
        };
        return true;
    }

    private static bool TryValue(string text, KeyenceDataFormat format, out double value)
    {
        value = 0;
        var styles = format is KeyenceDataFormat.F or KeyenceDataFormat.Df ? NumberStyles.Float : NumberStyles.Integer;
        if (!double.TryParse(text, styles, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed) || parsed != Math.Truncate(parsed) && format is not (KeyenceDataFormat.F or KeyenceDataFormat.Df))
            return false;
        try
        {
            value = format switch
            {
                KeyenceDataFormat.Bit => parsed is 0 or 1 ? parsed : throw new FormatException(),
                KeyenceDataFormat.U => checked((ushort)parsed),
                KeyenceDataFormat.S => checked((short)parsed),
                KeyenceDataFormat.D => checked((uint)parsed),
                KeyenceDataFormat.L => checked((int)parsed),
                _ => parsed
            };
            return true;
        }
        catch (Exception ex) when (ex is OverflowException or FormatException)
        {
            return false;
        }
    }
}

public sealed class KeyenceSpec : IProtocolSpec
{
    public ProtocolType Protocol => ProtocolType.Keyence;
    public bool UsesHostPort => true;
    public bool UsesCredentials => false;
    public ProtocolFormSpec Form => ProtocolForms.Keyence;

    public string? ValidateDevice(Device device)
    {
        if (ProtocolCatalog.TryOptions<KeyenceDeviceOptions>(device, out var options) is string error) return error;
        if (options.MaxBatch is < 1 or > 256) return "单次读取个数须为 1～256";
        return null;
    }

    public string? ValidateTag(Tag tag, Device? device)
    {
        if (!KeyenceAddress.TryParse(tag.NodeId, tag.DataType, out var address, out var error)) return error;
        if (tag.Writable && address.BitDevice && address.Device is "T" or "C") return "定时器触点 T 和计数器触点 C 只读";
        return null;
    }
}
