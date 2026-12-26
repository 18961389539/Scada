using System.Buffers.Binary;
using System.Globalization;
using Scada.Core.Protocols;

namespace Scada.Protocols.Dnp3;

public enum Dnp3FrameScan { NeedMore, Ready, Invalid }

public readonly record struct Dnp3LinkFrame(byte Control, ushort Destination, ushort Source, byte[] UserData);

public readonly record struct Dnp3Point(
    Dnp3ObjectKind Kind, int Index, double Value, byte Flags, long? SourceTs);

/// <summary>自研有界 DNP3 链路/应用编解码，覆盖第一期主站常用对象。</summary>
public static class Dnp3Codec
{
    public const byte Start1 = 0x05;
    public const byte Start2 = 0x64;
    public const byte FnResetLink = 0x00;
    public const byte FnUnconfirmedUserData = 0x04;
    public const byte FnConfirmedUserData = 0x03;
    public const byte MasterUnconfirmed = 0x44; // DIR+PRM+UNCONFIRMED_USER_DATA
    public const byte MasterResetLink = 0x40;
    public const byte FcRead = 1;
    public const byte FcWrite = 2;
    public const byte FcOperate = 5;
    public const byte FcConfirm = 0;
    public const byte FcEnableUnsolicited = 20;
    public const byte FcResponse = 0x81;
    public const byte FcUnsolicited = 0x82;
    public const int MaxUserData = ProtocolLimits.MaxDnp3UserData;
    public const int MaxLinkFrameLength = ProtocolLimits.MaxDnp3LinkFrameLength;
    public const int MaxApplicationLength = ProtocolLimits.MaxDnp3ApplicationLength;

    private static ProtocolError FormatError(ProtocolErrorCode code, string message, int? offset = null) =>
        ProtocolError.ProtocolFault("DNP3", code, message, offset);

    public static DateTime UnixEpoch { get; } = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static byte[] BuildLink(byte control, ushort destination, ushort source, ReadOnlySpan<byte> userData)
    {
        if (userData.Length > MaxUserData)
            throw new ArgumentOutOfRangeException(nameof(userData), "DNP3 用户数据过长");
        var header = new byte[6];
        header[0] = (byte)(5 + userData.Length);
        header[1] = control;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2, 2), destination);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), source);
        var frame = new List<byte>(10 + userData.Length + 2 * ((userData.Length + 15) / 16))
        {
            Start1, Start2
        };
        Dnp3Crc.Append(frame, header);
        for (var i = 0; i < userData.Length; i += 16)
        {
            var n = Math.Min(16, userData.Length - i);
            Dnp3Crc.Append(frame, userData.Slice(i, n));
        }
        return frame.ToArray();
    }

    public static Dnp3FrameScan TryReadLink(ref ReadOnlySpan<byte> buffer, out Dnp3LinkFrame frame, out string? error)
    {
        var scan = TryReadLinkDetailed(ref buffer, out frame, out var fault);
        error = fault?.Message;
        return scan;
    }

    public static Dnp3FrameScan TryReadLinkDetailed(ref ReadOnlySpan<byte> buffer, out Dnp3LinkFrame frame, out ProtocolError? error)
    {
        frame = default; error = null;
        if (buffer.Length < 10) return Dnp3FrameScan.NeedMore;
        if (buffer[0] != Start1 || buffer[1] != Start2)
        {
            error = FormatError(ProtocolErrorCode.InvalidStartByte, "DNP3 帧起始字节无效", 0);
            return Dnp3FrameScan.Invalid;
        }
        var length = buffer[2];
        if (length < 5) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 帧长度无效", 2); return Dnp3FrameScan.Invalid; }
        var user = length - 5;
        if (user > MaxUserData) { error = FormatError(ProtocolErrorCode.OversizedFrame, "DNP3 用户数据过长", 2); return Dnp3FrameScan.Invalid; }
        var blocks = user == 0 ? 0 : (user + 15) / 16;
        var total = 10 + user + 2 * blocks;
        if (total > MaxLinkFrameLength) { error = FormatError(ProtocolErrorCode.OversizedFrame, "DNP3 帧超过长度上限", 2); return Dnp3FrameScan.Invalid; }
        if (buffer.Length < total) return Dnp3FrameScan.NeedMore;
        if (!Dnp3Crc.Check(buffer.Slice(2, 8)))
        {
            error = FormatError(ProtocolErrorCode.CrcMismatch, "DNP3 帧头校验失败", 8);
            return Dnp3FrameScan.Invalid;
        }
        var control = buffer[3];
        var dest = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        var src = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(6, 2));
        var userData = new byte[user];
        var offset = 10;
        var written = 0;
        for (var i = 0; i < blocks; i++)
        {
            var n = Math.Min(16, user - written);
            var slice = buffer.Slice(offset, n + 2);
            if (!Dnp3Crc.Check(slice))
            {
                error = FormatError(ProtocolErrorCode.CrcMismatch, "DNP3 数据块校验失败", offset + n);
                return Dnp3FrameScan.Invalid;
            }
            slice[..n].CopyTo(userData.AsSpan(written));
            written += n;
            offset += n + 2;
        }
        frame = new(control, dest, src, userData);
        buffer = buffer[total..];
        return Dnp3FrameScan.Ready;
    }

    public static byte TransportHeader(int sequence, bool fir = true, bool fin = true) =>
        (byte)((fir ? 0x80 : 0) | (fin ? 0x40 : 0) | (sequence & 0x3F));

    public static byte AppControl(int sequence, bool confirm = false, bool unsolicited = false) =>
        (byte)(0xC0 | (confirm ? 0x20 : 0) | (unsolicited ? 0x10 : 0) | (sequence & 0x0F));

    public static byte[] WrapUser(int transportSeq, ReadOnlySpan<byte> application)
    {
        var data = new byte[1 + application.Length];
        data[0] = TransportHeader(transportSeq);
        application.CopyTo(data.AsSpan(1));
        return data;
    }

    public static byte[] ReadClasses(int appSeq, params byte[] classVariations)
    {
        // g60 v1 = class 0，v2/v3/v4 = class 1/2/3。限定词 0x06 = 全部对象。
        var app = new List<byte> { AppControl(appSeq), FcRead };
        foreach (var variation in classVariations)
        {
            app.Add(60);
            app.Add(variation);
            app.Add(0x06);
        }
        return app.ToArray();
    }

    public static byte[] IntegrityRequest(int appSeq) => ReadClasses(appSeq, 1);
    public static byte[] EventRequest(int appSeq) => ReadClasses(appSeq, 2, 3, 4);

    public static byte[] ClockWrite(int appSeq, DateTime utc)
    {
        var app = new List<byte> { AppControl(appSeq), FcWrite, 50, 1, 0x07, 1 };
        app.AddRange(EncodeTime(utc.ToUniversalTime()));
        return app.ToArray();
    }

    public static byte[] EnableUnsolicited(int appSeq) =>
        [AppControl(appSeq), FcEnableUnsolicited, 60, 2, 0x06, 60, 3, 0x06, 60, 4, 0x06];

    /// <summary>确认一帧要求确认的非请求上送。序号与 UNS 位沿用被确认的那一帧，不再等待应答。</summary>
    public static byte[] Confirm(int appSeq) =>
        [AppControl(appSeq, unsolicited: true), FcConfirm];

    public static int ApplicationSequence(byte appControl) => appControl & 0x0F;

    public static bool RequestsConfirm(byte appControl) => (appControl & 0x20) != 0;

    public static byte[] CrobOperate(int appSeq, int index, bool on)
    {
        // g12v1，限定词 0x28：2 字节数量 + 2 字节索引前缀。控制码 0x03 合闸锁存 / 0x04 分闸锁存。
        var app = new List<byte> { AppControl(appSeq), FcOperate, 12, 1, 0x28, 0x01, 0x00 };
        app.Add((byte)index);
        app.Add((byte)(index >> 8));
        app.Add((byte)(on ? 0x03 : 0x04));
        app.Add(1);
        app.AddRange(new byte[8]); // on/off time
        app.Add(0); // status
        return app.ToArray();
    }

    public static byte[] AnalogOperate(int appSeq, int index, double value)
    {
        var app = new List<byte> { AppControl(appSeq), FcOperate, 41, 3, 0x28, 0x01, 0x00 };
        app.Add((byte)index);
        app.Add((byte)(index >> 8));
        var bits = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bits, (float)value);
        app.AddRange(bits);
        app.Add(0);
        return app.ToArray();
    }

    public static byte[] EncodeTime(DateTime utc)
    {
        var ms = (long)(utc.ToUniversalTime() - UnixEpoch).TotalMilliseconds;
        var bytes = new byte[6];
        bytes[0] = (byte)ms;
        bytes[1] = (byte)(ms >> 8);
        bytes[2] = (byte)(ms >> 16);
        bytes[3] = (byte)(ms >> 24);
        bytes[4] = (byte)(ms >> 32);
        bytes[5] = (byte)(ms >> 40);
        return bytes;
    }

    public static long? DecodeTime(ReadOnlySpan<byte> data, bool utc = true)
    {
        if (data.Length < 6) return null;
        long ms = data[0] | ((long)data[1] << 8) | ((long)data[2] << 16)
            | ((long)data[3] << 24) | ((long)data[4] << 32) | ((long)data[5] << 40);
        // 48 位原始值最大可到公元 10889 年，超出 DateTimeOffset 可表示范围（9999 年）：
        // 返回 null 表示时标不可用，不让 ArgumentOutOfRangeException 冒到解析器外。
        const long MaxSafeUnixMilliseconds = 253_402_128_000_000; // 9999-12-30T00:00:00Z，给本地时区偏移留出余量
        if (ms < 0 || ms > MaxSafeUnixMilliseconds) return null;
        var stamp = UnixEpoch.AddMilliseconds(ms);
        if (!utc) stamp = DateTime.SpecifyKind(stamp, DateTimeKind.Unspecified);
        var dto = utc ? new DateTimeOffset(stamp, TimeSpan.Zero) : new DateTimeOffset(stamp);
        return dto.ToUnixTimeMilliseconds();
    }

    public readonly record struct Dnp3ControlAck(byte Group, int Index, byte Status);

    public static string? RequestError(ushort iin)
    {
        var iin2 = (byte)(iin >> 8);
        if ((iin2 & 0x01) != 0) return "子站否定应答（功能码不支持）";
        if ((iin2 & 0x02) != 0) return "子站否定应答（对象未知）";
        if ((iin2 & 0x04) != 0) return "子站否定应答（参数无效）";
        if ((iin2 & 0x10) != 0) return "子站否定应答（请求已在执行）";
        if ((iin2 & 0x20) != 0) return "子站否定应答（配置损坏）";
        return null;
    }

    public static string? ControlStatusError(byte status) => status switch
    {
        0 => null,
        1 => "控制对象状态为失败（超时）",
        2 => "控制对象状态为失败（未先选择）",
        3 => "控制对象状态为失败（格式错误）",
        4 => "控制对象状态为失败（不支持）",
        5 => "控制对象状态为失败（已在动作）",
        6 => "控制对象状态为失败（硬件故障）",
        7 => "控制对象状态为失败（就地控制）",
        8 => "控制对象状态为失败（对象过多）",
        9 => "控制对象状态为失败（未授权）",
        _ => $"控制对象状态为失败（状态码 {status.ToString(CultureInfo.InvariantCulture)}）"
    };

    public static bool TryParseApplication(ReadOnlySpan<byte> application, out IReadOnlyList<Dnp3Point> points, out ushort iin, out bool unsolicited, out string? error) =>
        TryParseApplication(application, out points, out iin, out unsolicited, out _, out error);

    public static bool TryParseApplication(ReadOnlySpan<byte> application, out IReadOnlyList<Dnp3Point> points, out ushort iin, out bool unsolicited, out IReadOnlyList<Dnp3ControlAck> acks, out string? error)
    {
        var ok = TryParseApplicationDetailed(application, out points, out iin, out unsolicited, out acks, out var fault);
        error = fault?.Message;
        return ok;
    }

    public static bool TryParseApplicationDetailed(ReadOnlySpan<byte> application, out IReadOnlyList<Dnp3Point> points, out ushort iin, out bool unsolicited, out IReadOnlyList<Dnp3ControlAck> acks, out ProtocolError? error)
    {
        points = Array.Empty<Dnp3Point>(); acks = Array.Empty<Dnp3ControlAck>(); iin = 0; unsolicited = false; error = null;
        if (application.Length == 0) { error = FormatError(ProtocolErrorCode.EmptyFrame, "DNP3 应用层报文为空"); return false; }
        if (application.Length > MaxApplicationLength) { error = FormatError(ProtocolErrorCode.OversizedFrame, $"DNP3 应用层报文 {application.Length} 字节超过上限 {MaxApplicationLength} 字节"); return false; }
        if (application.Length < 4) { error = FormatError(ProtocolErrorCode.ShortFrame, "DNP3 应用层报文过短"); return false; }
        var fc = application[1];
        if (fc is not (FcResponse or FcUnsolicited)) { error = FormatError(ProtocolErrorCode.IllegalFunction, $"意外的 DNP3 功能码 {fc.ToString(CultureInfo.InvariantCulture)}"); return false; }
        unsolicited = fc == FcUnsolicited || (application[0] & 0x10) != 0;
        iin = BinaryPrimitives.ReadUInt16LittleEndian(application.Slice(2, 2));
        var list = new List<Dnp3Point>();
        var ackList = new List<Dnp3ControlAck>();
        var cursor = application[4..];
        while (!cursor.IsEmpty)
        {
            if (cursor.Length < 3) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象头不完整", 4 + application.Length - cursor.Length); return false; }
            var group = cursor[0];
            var variation = cursor[1];
            var qualifier = cursor[2];
            cursor = cursor[3..];
            if (!TryParseHeaderRange(ref cursor, qualifier, out var start, out var count, out var prefixed, out var prefixSize, out error))
                return false;
            if (group == 1 && variation == 1 && !prefixed)
            {
                var bytes = (count + 7) / 8;
                if (cursor.Length < bytes) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
                if (!TryAppendPackedBinaryCore(cursor[..bytes], start, count, list, out error)) return false;
                cursor = cursor[bytes..];
                continue;
            }
            for (var i = 0; i < count; i++)
            {
                var index = prefixed
                    ? ReadIndex(ref cursor, prefixSize, out error)
                    : start + i;
                if (error is not null) return false;
                if (!TryReadObject(ref cursor, group, variation, index, list, ackList, out error))
                    return false;
            }
        }
        points = list;
        acks = ackList;
        return true;
    }

    public static bool IsUserData(byte control)
    {
        var fn = (byte)(control & 0x0F);
        return fn is FnUnconfirmedUserData or FnConfirmedUserData;
    }

    public static bool IsLinkAck(byte control) => (control & 0x40) == 0 && (control & 0x0F) == 0;

    private static bool TryParseHeaderRange(ref ReadOnlySpan<byte> cursor, byte qualifier,
        out int start, out int count, out bool prefixed, out int prefixSize, out ProtocolError? error)
    {
        start = 0; count = 0; prefixed = false; prefixSize = 0; error = null;
        switch (qualifier)
        {
            case 0x00: // 1-octet start-stop
                if (cursor.Length < 2) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 范围不足"); return false; }
                start = cursor[0]; count = cursor[1] - cursor[0] + 1; cursor = cursor[2..];
                if (count <= 0) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 范围无效（stop < start）"); return false; }
                return true;
            case 0x01: // 2-octet start-stop
                if (cursor.Length < 4) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 范围不足"); return false; }
                start = BinaryPrimitives.ReadUInt16LittleEndian(cursor);
                var stop = BinaryPrimitives.ReadUInt16LittleEndian(cursor[2..]);
                count = stop - start + 1; cursor = cursor[4..];
                if (count <= 0) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 范围无效（stop < start）"); return false; }
                return true;
            case 0x06: // all objects — no range, no payload expected here (request style)
                count = 0;
                return true;
            case 0x07:
                if (cursor.Length < 1) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 数量不足"); return false; }
                count = cursor[0]; cursor = cursor[1..];
                return true;
            case 0x08:
                if (cursor.Length < 2) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 数量不足"); return false; }
                count = BinaryPrimitives.ReadUInt16LittleEndian(cursor); cursor = cursor[2..];
                return true;
            case 0x17:
                if (cursor.Length < 1) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 数量不足"); return false; }
                count = cursor[0]; cursor = cursor[1..]; prefixed = true; prefixSize = 1;
                return true;
            case 0x28:
                if (cursor.Length < 2) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 数量不足"); return false; }
                count = BinaryPrimitives.ReadUInt16LittleEndian(cursor); cursor = cursor[2..]; prefixed = true; prefixSize = 2;
                return true;
            default:
                error = FormatError(ProtocolErrorCode.UnsupportedType, $"不支持的 DNP3 限定词 0x{qualifier.ToString("X2", CultureInfo.InvariantCulture)}");
                return false;
        }
    }

    private static int ReadIndex(ref ReadOnlySpan<byte> cursor, int prefixSize, out ProtocolError? error)
    {
        error = null;
        if (cursor.Length < prefixSize) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 索引前缀不足"); return 0; }
        int index;
        if (prefixSize == 1) { index = cursor[0]; cursor = cursor[1..]; }
        else { index = BinaryPrimitives.ReadUInt16LittleEndian(cursor); cursor = cursor[2..]; }
        return index;
    }

    private static bool TryReadObject(ref ReadOnlySpan<byte> cursor, byte group, byte variation, int index,
        List<Dnp3Point> points, List<Dnp3ControlAck> acks, out ProtocolError? error)
    {
        error = null;
        switch (group, variation)
        {
            case (1, 2): return ReadFlagged(ref cursor, Dnp3ObjectKind.BinaryInput, index, 1, false, points, out error);
            case (2, 1): return ReadFlagged(ref cursor, Dnp3ObjectKind.BinaryInput, index, 1, false, points, out error);
            case (2, 2): return ReadFlagged(ref cursor, Dnp3ObjectKind.BinaryInput, index, 1, true, points, out error);
            case (2, 3):
                if (cursor.Length < 3) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
                points.Add(new(Dnp3ObjectKind.BinaryInput, index, Dnp3Quality.BinaryValue(cursor[0]), cursor[0], null));
                cursor = cursor[3..];
                return true;
            case (10, 2): return ReadFlagged(ref cursor, Dnp3ObjectKind.BinaryOutput, index, 1, false, points, out error);
            case (30, 1): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 4, true, false, points, out error);
            case (30, 2): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 2, true, false, points, out error);
            case (30, 3): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 4, false, false, points, out error);
            case (30, 4): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 2, false, false, points, out error);
            case (30, 5): return ReadFloat(ref cursor, Dnp3ObjectKind.AnalogInput, index, false, points, out error);
            case (32, 1): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 4, true, false, points, out error);
            case (32, 2): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 2, true, false, points, out error);
            case (32, 3): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 4, true, true, points, out error);
            case (32, 4): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogInput, index, 2, true, true, points, out error);
            case (32, 5): return ReadFloat(ref cursor, Dnp3ObjectKind.AnalogInput, index, false, points, out error);
            case (32, 7): return ReadFloat(ref cursor, Dnp3ObjectKind.AnalogInput, index, true, points, out error);
            case (40, 1): return ReadInteger(ref cursor, Dnp3ObjectKind.AnalogOutput, index, 4, true, false, points, out error);
            case (40, 3): return ReadFloat(ref cursor, Dnp3ObjectKind.AnalogOutput, index, false, points, out error);
            case (12, 1):
                if (cursor.Length < 11) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
                acks.Add(new Dnp3ControlAck(12, index, cursor[10]));
                cursor = cursor[11..];
                return true;
            case (41, 1):
            case (41, 2):
            case (41, 3):
            case (41, 4):
                var size = variation == 4 ? 9 : variation is 1 or 3 ? 5 : 3;
                if (cursor.Length < size) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
                acks.Add(new Dnp3ControlAck(41, index, cursor[size - 1]));
                cursor = cursor[size..];
                return true;
            case (50, 1):
            case (51, 1):
            case (51, 2):
            case (52, 1):
            case (52, 2):
                var tsize = variation == 2 && group == 52 ? 2 : 6;
                if (cursor.Length < tsize) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
                cursor = cursor[tsize..];
                return true;
            default:
                error = FormatError(ProtocolErrorCode.UnsupportedType, $"不支持的 DNP3 对象 g{group.ToString(CultureInfo.InvariantCulture)}v{variation.ToString(CultureInfo.InvariantCulture)}");
                return false;
        }
    }

    private static bool ReadFlagged(ref ReadOnlySpan<byte> cursor, Dnp3ObjectKind kind, int index, int flagSize, bool timed,
        List<Dnp3Point> points, out ProtocolError? error)
    {
        error = null;
        var need = flagSize + (timed ? 6 : 0);
        if (cursor.Length < need) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
        var flags = cursor[0];
        var ts = timed ? DecodeTime(cursor.Slice(flagSize, 6)) : null;
        var value = kind is Dnp3ObjectKind.BinaryInput or Dnp3ObjectKind.BinaryOutput
            ? Dnp3Quality.BinaryValue(flags) : 0;
        points.Add(new(kind, index, value, flags, ts));
        cursor = cursor[need..];
        return true;
    }

    private static bool ReadInteger(ref ReadOnlySpan<byte> cursor, Dnp3ObjectKind kind, int index, int width, bool flagged, bool timed,
        List<Dnp3Point> points, out ProtocolError? error)
    {
        error = null;
        var need = width + (flagged ? 1 : 0) + (timed ? 6 : 0);
        if (cursor.Length < need) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
        var rest = cursor;
        byte flags = Dnp3Quality.Online;
        if (flagged) { flags = rest[0]; rest = rest[1..]; }
        double value = width == 4
            ? BinaryPrimitives.ReadInt32LittleEndian(rest)
            : BinaryPrimitives.ReadInt16LittleEndian(rest);
        rest = rest[width..];
        var ts = timed ? DecodeTime(rest[..6]) : null;
        points.Add(new(kind, index, value, flags, ts));
        cursor = cursor[need..];
        return true;
    }

    private static bool ReadFloat(ref ReadOnlySpan<byte> cursor, Dnp3ObjectKind kind, int index, bool timed,
        List<Dnp3Point> points, out ProtocolError? error)
    {
        error = null;
        var need = 5 + (timed ? 6 : 0);
        if (cursor.Length < need) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
        var flags = cursor[0];
        var value = BinaryPrimitives.ReadSingleLittleEndian(cursor[1..]);
        var ts = timed ? DecodeTime(cursor.Slice(5, 6)) : null;
        points.Add(new(kind, index, value, flags, ts));
        cursor = cursor[need..];
        return true;
    }

    /// <summary>把 g1v1 打包位按 start–stop 一次性解开，供测试与模拟器用。</summary>
    public static bool TryAppendPackedBinary(ReadOnlySpan<byte> data, int start, int count, List<Dnp3Point> points, out string? error)
    {
        var ok = TryAppendPackedBinaryCore(data, start, count, points, out var fault);
        error = fault?.Message;
        return ok;
    }

    private static bool TryAppendPackedBinaryCore(ReadOnlySpan<byte> data, int start, int count, List<Dnp3Point> points, out ProtocolError? error)
    {
        error = null;
        if (start < 0 || count < 0 || (long)start + count > 0x10000)
        {
            error = FormatError(ProtocolErrorCode.QuantityOutOfRange, "DNP3 打包位范围无效");
            return false;
        }
        var bytes = (count + 7) / 8;
        if (data.Length < bytes) { error = FormatError(ProtocolErrorCode.LengthMismatch, "DNP3 对象数据不足"); return false; }
        for (var i = 0; i < count; i++)
        {
            var on = (data[i / 8] & (1 << (i % 8))) != 0;
            points.Add(new(Dnp3ObjectKind.BinaryInput, start + i, on ? 1 : 0, (byte)(Dnp3Quality.Online | (on ? Dnp3Quality.BinaryState : 0)), null));
        }
        return true;
    }

    public static byte[] Response(int appSeq, IEnumerable<(byte Group, byte Variation, int Index, byte[] Payload)> objects, bool unsolicited = false)
    {
        var app = new List<byte> { AppControl(appSeq, unsolicited: unsolicited), unsolicited ? FcUnsolicited : FcResponse, 0, 0 };
        foreach (var group in objects.GroupBy(x => (x.Group, x.Variation)))
        {
            var items = group.OrderBy(x => x.Index).ToList();
            if (items.Count == 0) continue;
            if (items.Any(x => x.Index is < 0 or > 0xFFFF))
                throw new ArgumentOutOfRangeException(nameof(objects), "DNP3 点号超出 0–65535");
            if (items.Count > 0xFFFF)
                throw new ArgumentOutOfRangeException(nameof(objects), "DNP3 单组对象数量超出 65535");
            app.Add(group.Key.Group);
            app.Add(group.Key.Variation);
            // 0x17（1 字节数量 + 1 字节索引）只能表达 0–255 的点号和最多 255 个对象；
            // 点号超过 255 或数量超过 255 时改用 0x28（2 字节数量 + 2 字节索引前缀）。
            var wideIndex = items.Count > 255 || items[^1].Index > 255;
            if (wideIndex)
            {
                app.Add(0x28);
                app.Add((byte)items.Count);
                app.Add((byte)(items.Count >> 8));
            }
            else
            {
                app.Add(0x17);
                app.Add((byte)items.Count);
            }
            foreach (var item in items)
            {
                if (item.Payload is null) throw new ArgumentNullException(nameof(objects), "DNP3 对象负载不能为空");
                if (wideIndex)
                {
                    app.Add((byte)item.Index);
                    app.Add((byte)(item.Index >> 8));
                }
                else
                {
                    app.Add((byte)item.Index);
                }
                app.AddRange(item.Payload);
            }
        }
        if (app.Count > MaxApplicationLength)
            throw new ArgumentOutOfRangeException(nameof(objects),
                $"DNP3 响应 {app.Count} 字节超过单应用报文上限 {MaxApplicationLength} 字节，需拆分多次上送");
        return app.ToArray();
    }
}
