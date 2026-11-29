using System.Buffers.Binary;

namespace Scada.Protocols.Dnp3;

/// <summary>DNP3 CRC-16（CRC-16/DNP，reflected poly 0xA6BC，xorout 0xFFFF）。</summary>
public static class Dnp3Crc
{
    /// <summary>CRC-16/DNP 对 ASCII「123456789」的校验值。</summary>
    public const ushort Check123456789 = 0xEA82;

    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA6BC) : (ushort)(crc >> 1);
        }
        return (ushort)~crc;
    }

    public static bool Check(ReadOnlySpan<byte> dataWithCrc)
    {
        if (dataWithCrc.Length < 2) return false;
        var expected = BinaryPrimitives.ReadUInt16LittleEndian(dataWithCrc[^2..]);
        return expected == Compute(dataWithCrc[..^2]);
    }

    public static void Append(List<byte> buffer, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) buffer.Add(b);
        var crc = Compute(data);
        buffer.Add((byte)crc);
        buffer.Add((byte)(crc >> 8));
    }
}
