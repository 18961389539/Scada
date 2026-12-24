using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Scada.Core.Enums;
using Scada.Protocols;
using Scada.Protocols.Dnp3;
using Scada.Protocols.Iec104;
using Scada.Protocols.Modbus;
using Scada.Protocols.S7;
using Scada.Tests;

namespace Scada.Protocols.Tests;

/// <summary>
/// 确定性随机模糊测试：随机种子固定、每轮迭代数固定（可用环境变量 SCADA_PROTOCOL_FUZZ_ITERATIONS 增大），
/// 不读系统时钟、不用随机时间，失败信息带 seed/iteration/hex 方便本地复现，CI 中结果可重复。
/// 验收底线：任何畸形输入只允许返回错误、NeedMore 或抛 ProtocolFormatException，不允许 IndexOutOfRange/
/// ArgumentOutOfRange/Overflow 等未预期异常；任何已识别报文长度不得超过协议上限。
/// </summary>
public class ProtocolFuzzTests
{
    private const int DefaultIterations = 1500;

    private static int Iterations
    {
        get
        {
            var text = Environment.GetEnvironmentVariable("SCADA_PROTOCOL_FUZZ_ITERATIONS");
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                ? Math.Min(value, 20000)
                : DefaultIterations;
        }
    }

    private sealed class DeterministicRandom
    {
        private ulong _state;

        public DeterministicRandom(ulong seed) => _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;

        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public int NextInt(int minInclusive, int maxExclusive) =>
            (int)(minInclusive + (long)(NextUInt64() % (ulong)(maxExclusive - minInclusive)));

        public byte[] NextBytes(int length)
        {
            var bytes = new byte[length];
            for (var i = 0; i < length; i++) bytes[i] = (byte)NextUInt64();
            return bytes;
        }
    }

    [Fact]
    public void DeterministicGenerator_RepeatsExactlyForSameSeed()
    {
        var first = new DeterministicRandom(0x5EED2026UL);
        var second = new DeterministicRandom(0x5EED2026UL);
        for (var i = 0; i < 128; i++)
            Assert.Equal(first.NextUInt64(), second.NextUInt64());
    }

    [Fact]
    public void Fuzz_Iec104_ScanAndDecode_NeverThrowUnexpectedly()
    {
        const ulong seed = 0x1EC1045EEDUL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < Iterations; i++)
        {
            var length = rng.NextInt(0, 320);
            var data = rng.NextBytes(length);
            if (length > 0 && i % 3 == 0) data[0] = Iec104Codec.StartByte;
            if (length > 1 && i % 3 == 0) data[1] = (byte)(i % 2 == 0 ? rng.NextInt(0, 260) : 0xFF);
            var buffer = new byte[512];
            data.CopyTo(buffer, 0);
            var count = length;
            FrameScan scan;
            int frameLength;
            int skipped;
            try
            {
                scan = Iec104Codec.Scan(buffer, ref count, out frameLength, out skipped);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("IEC104.Scan", seed, i, Convert.ToHexString(data), ex);
            }
            Assert.InRange(count, 0, length);
            Assert.InRange(skipped, 0, length);
            if (scan != FrameScan.Ready) continue;
            Assert.InRange(frameLength, Iec104Codec.ApciLength, Iec104Codec.MaxApduLength);
            Assert.True(frameLength <= count);
            try
            {
                _ = Iec104Codec.Decode(buffer.AsSpan(0, frameLength));
            }
            catch (ProtocolFormatException)
            {
                // 协议错误是预期结果。
            }
            catch (Exception ex)
            {
                throw FuzzFailure("IEC104.Decode", seed, i, Convert.ToHexString(data.AsSpan(0, frameLength)), ex);
            }
        }
    }

    [Fact]
    public void Fuzz_Dnp3_LinkAndApplication_NeverThrowUnexpectedly()
    {
        const ulong seed = 0xD9F35EED2026UL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < Iterations; i++)
        {
            var length = rng.NextInt(0, 360);
            var data = rng.NextBytes(length);
            if (i % 4 == 0 && length >= 2)
            {
                data[0] = 0x05;
                data[1] = 0x64;
            }
            if (i % 4 == 0 && length >= 3) data[2] = (byte)rng.NextInt(0, 256);
            ReadOnlySpan<byte> span = data;
            Dnp3FrameScan scan;
            Dnp3LinkFrame frame;
            ProtocolError? error;
            try
            {
                scan = Dnp3Codec.TryReadLinkDetailed(ref span, out frame, out error);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("DNP3.TryReadLink", seed, i, Convert.ToHexString(data), ex);
            }
            if (scan == Dnp3FrameScan.Ready)
            {
                Assert.Null(error);
                Assert.InRange(frame.UserData.Length, 0, Dnp3Codec.MaxUserData);
            }
            else if (scan == Dnp3FrameScan.Invalid)
            {
                Assert.NotNull(error);
                Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
            }
            else
            {
                Assert.Null(error);
            }

            var applicationLength = rng.NextInt(0, 420);
            var application = rng.NextBytes(applicationLength);
            try
            {
                var ok = Dnp3Codec.TryParseApplicationDetailed(application, out var points, out _, out _, out _, out var appError);
                if (ok)
                {
                    Assert.NotNull(points);
                }
                else
                {
                    Assert.NotNull(appError);
                    Assert.Equal(ProtocolErrorCategory.Protocol, appError.Category);
                }
            }
            catch (Exception ex)
            {
                throw FuzzFailure("DNP3.TryParseApplication", seed, i, Convert.ToHexString(application), ex);
            }
        }
    }

    [Fact]
    public void Fuzz_Modbus_ParsersAndScan_NeverThrowUnexpectedly()
    {
        const ulong seed = 0x30DB055EEDUL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < Iterations; i++)
        {
            var length = rng.NextInt(0, 300);
            var data = rng.NextBytes(length);
            if (i % 5 == 0 && length >= 8)
            {
                // 构造看似合法的 MBAP 头，让模糊测试深入到 PDU 校验分支。
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4, 2), (ushort)Math.Clamp(length - 6, 0, 65535));
            }
            foreach (var direction in new[] { ModbusDirection.Any, ModbusDirection.Request, ModbusDirection.Response })
            {
                try
                {
                    var ok = ModbusFrameCodec.TryParseTcp(data, out var parsed, out var error, direction);
                    Assert.Equal(ok, parsed is not null);
                    if (!ok)
                    {
                        Assert.NotNull(error);
                        Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
                    }
                    else
                    {
                        Assert.Null(error);
                        Assert.InRange(parsed!.Data.Length, 0, ModbusFrameCodec.MaxPduLength - 1);
                    }
                }
                catch (Exception ex)
                {
                    throw FuzzFailure("Modbus.TryParseTcp", seed, i, Convert.ToHexString(data), ex);
                }
                try
                {
                    var ok = ModbusFrameCodec.TryParseRtu(data, out var parsed, out var error, direction);
                    Assert.Equal(ok, parsed is not null);
                    if (!ok)
                    {
                        Assert.NotNull(error);
                        Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
                    }
                    else
                    {
                        Assert.Null(error);
                        Assert.InRange(data.Length, 4, ModbusFrameCodec.MaxRtuFrameLength);
                    }
                }
                catch (Exception ex)
                {
                    throw FuzzFailure("Modbus.TryParseRtu", seed, i, Convert.ToHexString(data), ex);
                }
            }

            var textLength = rng.NextInt(0, 120);
            var builder = new StringBuilder(textLength);
            const string alphabet = "0123456789ABCDEFabcdef:\r\nxyz";
            for (var c = 0; c < textLength; c++) builder.Append(alphabet[rng.NextInt(0, alphabet.Length)]);
            var text = builder.ToString();
            try
            {
                var ok = ModbusFrameCodec.TryParseAscii(text, out var parsed, out var error);
                Assert.Equal(ok, parsed is not null);
                if (!ok)
                {
                    Assert.NotNull(error);
                    Assert.Equal(ProtocolErrorCategory.Protocol, error.Category);
                }
            }
            catch (Exception ex)
            {
                throw FuzzFailure("Modbus.TryParseAscii", seed, i, text, ex);
            }

            var buffer = new byte[Math.Max(length, 300) + 16];
            data.CopyTo(buffer, 0);
            var count = rng.NextInt(0, Math.Min(buffer.Length, 320) + 1);
            try
            {
                var result = ModbusFrameCodec.ScanTcp(buffer, ref count, out var frameLength, out var scanError);
                if (result == ModbusScanResult.Ready)
                {
                    Assert.Null(scanError);
                    Assert.InRange(frameLength, 8, ModbusFrameCodec.MaxTcpFrameLength);
                    Assert.True(frameLength <= count);
                }
                else if (result == ModbusScanResult.Invalid)
                {
                    Assert.NotNull(scanError);
                    Assert.Equal(ProtocolErrorCategory.Protocol, scanError.Category);
                }
                else
                {
                    Assert.Null(scanError);
                    Assert.Equal(0, frameLength);
                }
            }
            catch (Exception ex)
            {
                throw FuzzFailure("Modbus.ScanTcp", seed, i, Convert.ToHexString(data), ex);
            }
        }
    }

    [Fact]
    public void Fuzz_RegisterValueCodec_NeverThrowsUnexpectedly()
    {
        const ulong seed = 0x5E6175EEDUL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < Iterations; i++)
        {
            var block = rng.NextBytes(rng.NextInt(0, 65));
            var offset = i % 17 == 0
                ? (i % 2 == 0 ? int.MaxValue : int.MinValue)
                : rng.NextInt(-10, 100);
            var dataType = (TagDataType)rng.NextInt(-2, 13);
            var byteOrder = (ByteOrder)rng.NextInt(-2, 8);
            try
            {
                var ok = RegisterValueCodec.TryDecodeRegisterFault(block, offset, dataType, byteOrder, out var value, out var fault);
                Assert.Equal(ok, fault is null);
                if (ok)
                {
                    var decoded = RegisterValueCodec.DecodeRegister(block, offset, dataType, byteOrder);
                    Assert.Equal(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(decoded));
                }
                else
                {
                    var exception = Assert.Throws<ProtocolFormatException>(() =>
                        RegisterValueCodec.DecodeRegister(block, offset, dataType, byteOrder));
                    Assert.Equal(fault!.Code, exception.Code);
                    Assert.Equal(ProtocolErrorCategory.Protocol, exception.Category);
                }
            }
            catch (Exception ex)
            {
                throw FuzzFailure("RegisterValueCodec.Decode", seed, i,
                    $"block={Convert.ToHexString(block)} offset={offset} type={dataType} order={byteOrder}", ex);
            }

            var bitOffset = i % 19 == 0 ? int.MaxValue : rng.NextInt(-10, 600);
            try
            {
                _ = RegisterValueCodec.DecodeCoil(block, bitOffset);
            }
            catch (ProtocolFormatException)
            {
            }
            catch (Exception ex)
            {
                throw FuzzFailure("RegisterValueCodec.DecodeCoil", seed, i,
                    $"block={Convert.ToHexString(block)} bitOffset={bitOffset}", ex);
            }

            var stringOffset = rng.NextInt(-5, 70);
            var stringLength = rng.NextInt(-5, 100);
            try
            {
                _ = RegisterValueCodec.DecodeString(block, stringOffset, stringLength);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("RegisterValueCodec.DecodeString", seed, i,
                    $"block={Convert.ToHexString(block)} offset={stringOffset} length={stringLength}", ex);
            }

            var destination = new byte[rng.NextInt(0, 10)];
            var valueToEncode = i % 11 == 0 ? double.NaN
                : i % 13 == 0 ? double.PositiveInfinity
                : i % 17 == 0 ? double.NegativeInfinity
                : (rng.NextUInt64() / (double)ulong.MaxValue) * 1e6 - 5e5;
            try
            {
                var encoded = RegisterValueCodec.TryEncodeRegister(valueToEncode, dataType, byteOrder, destination, out var encodeError);
                Assert.Equal(encoded, encodeError is null);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("RegisterValueCodec.TryEncodeRegister", seed, i,
                    $"value={valueToEncode} type={dataType} order={byteOrder}", ex);
            }
        }
    }

    [Fact]
    public void Fuzz_S7StringCodec_NeverThrowsUnexpectedly()
    {
        const ulong seed = 0x57F1A6E5EEDUL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < Iterations; i++)
        {
            var block = rng.NextBytes(rng.NextInt(0, 300));
            var maxLength = i % 7 == 0 ? int.MaxValue : rng.NextInt(-5, 300);
            string decoded;
            try
            {
                decoded = S7StringCodec.Decode(block, maxLength);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("S7StringCodec.Decode", seed, i,
                    $"block={Convert.ToHexString(block)} maxLength={maxLength}", ex);
            }
            Assert.NotNull(decoded);

            var maxEncode = rng.NextInt(0, 255);
            var textLength = rng.NextInt(0, 40);
            var chars = new char[textLength];
            for (var c = 0; c < textLength; c++) chars[c] = (char)rng.NextInt(32, 127);
            try
            {
                var encoded = S7StringCodec.Encode(new string(chars), maxEncode);
                Assert.Equal(maxEncode + S7StringCodec.HeaderLength, encoded.Length);
            }
            catch (Exception ex)
            {
                throw FuzzFailure("S7StringCodec.Encode", seed, i, $"textLength={textLength} max={maxEncode}", ex);
            }
        }
    }

    [Fact]
    public void Fuzz_TransactionTracker_StaysBoundedAndNeverThrows()
    {
        const ulong seed = 0x7AACEB5EEDUL;
        var rng = new DeterministicRandom(seed);
        for (var i = 0; i < 200; i++)
        {
            var tracker = new ModbusTransactionTracker(rng.NextInt(1, 1000));
            var now = 0L;
            for (var step = 0; step < 120; step++)
            {
                now += rng.NextInt(0, 50);
                var transactionId = rng.NextInt(0, 700);
                switch (rng.NextInt(0, 3))
                {
                    case 0:
                        tracker.TrackRequest(transactionId, now);
                        break;
                    case 1:
                        var result = tracker.Accept(transactionId, now);
                        if (result.Accepted) Assert.Null(result.Error);
                        else
                        {
                            Assert.NotNull(result.Error);
                            Assert.Equal(ProtocolErrorCategory.Communication, result.Error.Category);
                        }
                        break;
                    default:
                        var expired = tracker.Expire(now);
                        foreach (var error in expired)
                        {
                            Assert.Equal(ProtocolErrorCategory.Communication, error.Category);
                            Assert.Equal(ProtocolErrorCode.Timeout, error.Code);
                        }
                        break;
                }
                Assert.InRange(tracker.RememberedCount, 0, ModbusTransactionTracker.MaxRememberedTransactions);
                Assert.InRange(tracker.PendingCount, 0, tracker.RememberedCount);
            }
        }
    }

    [Fact]
    public void Fuzz_MutatedGoldenFrames_NeverThrowUnexpectedly()
    {
        const ulong seed = 0x5EEDC0DE2026UL;
        var rng = new DeterministicRandom(seed);
        var iec104 = ProtocolSamples.Hex("68 0E 00 00 00 00 01 01 03 00 07 00 E9 03 00 01");
        var dnp3 = ProtocolSamples.Hex("05 64 26 44 01 00 03 00 45 AB C0 C5 81 00 00 01 02 17 01 03 81 1E 01 17 01 0A 74 9E 01 2A 00 00 00 02 02 17 01 07 81 D2 87 00 93 A2 C8 11 01 A1 C9");
        var rtu = ProtocolSamples.Hex("01 03 02 30 39 6C 56");
        var tcp = ProtocolSamples.Hex("0001 0000 0006 01 03 00 64 00 02");
        var ascii = ":010302303991\r\n";

        for (var i = 0; i < Iterations; i++)
        {
            var target = i % 5;
            var mutated = Mutate(rng, target switch
            {
                0 => iec104,
                1 => dnp3,
                2 => rtu,
                3 => tcp,
                _ => Encoding.ASCII.GetBytes(ascii),
            });
            try
            {
                switch (target)
                {
                    case 0:
                        var iecBuffer = new byte[mutated.Length + 16];
                        mutated.CopyTo(iecBuffer, 0);
                        var count = mutated.Length;
                        var scan = Iec104Codec.Scan(iecBuffer, ref count, out var frameLength, out _);
                        if (scan == FrameScan.Ready)
                        {
                            Assert.InRange(frameLength, Iec104Codec.ApciLength, Iec104Codec.MaxApduLength);
                            try
                            {
                                _ = Iec104Codec.Decode(iecBuffer.AsSpan(0, frameLength));
                            }
                            catch (ProtocolFormatException)
                            {
                            }
                        }
                        break;
                    case 1:
                        ReadOnlySpan<byte> span = mutated;
                        var link = Dnp3Codec.TryReadLinkDetailed(ref span, out var frame, out _);
                        if (link == Dnp3FrameScan.Ready)
                        {
                            Assert.InRange(frame.UserData.Length, 0, Dnp3Codec.MaxUserData);
                            var app = frame.UserData.Length > 1 ? frame.UserData.AsSpan(1) : ReadOnlySpan<byte>.Empty;
                            _ = Dnp3Codec.TryParseApplicationDetailed(app, out _, out _, out _, out _, out _);
                        }
                        break;
                    case 2:
                        _ = ModbusFrameCodec.TryParseRtu(mutated, out _, out _);
                        break;
                    case 3:
                        _ = ModbusFrameCodec.TryParseTcp(mutated, out _, out _);
                        var tcpBuffer = new byte[Math.Max(mutated.Length, 260) + 8];
                        mutated.CopyTo(tcpBuffer, 0);
                        var tcpCount = mutated.Length;
                        var tcpScan = ModbusFrameCodec.ScanTcp(tcpBuffer, ref tcpCount, out var tcpFrameLength, out _);
                        if (tcpScan == ModbusScanResult.Ready)
                            Assert.InRange(tcpFrameLength, 8, ModbusFrameCodec.MaxTcpFrameLength);
                        break;
                    default:
                        var text = Encoding.ASCII.GetString(mutated);
                        _ = ModbusFrameCodec.TryParseAscii(text, out _, out _);
                        break;
                }
            }
            catch (Xunit.Sdk.XunitException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw FuzzFailure($"MutatedGolden(target={target})", seed, i, Convert.ToHexString(mutated), ex);
            }
        }
    }

    private static byte[] Mutate(DeterministicRandom rng, byte[] source)
    {
        var bytes = (byte[])source.Clone();
        var operations = rng.NextInt(1, 4);
        for (var operation = 0; operation < operations; operation++)
        {
            switch (rng.NextInt(0, 4))
            {
                case 0:
                    if (bytes.Length > 0)
                        bytes[rng.NextInt(0, bytes.Length)] ^= (byte)(1 << rng.NextInt(0, 8));
                    break;
                case 1:
                    if (bytes.Length > 0)
                        bytes[rng.NextInt(0, bytes.Length)] = (byte)rng.NextInt(0, 256);
                    break;
                case 2:
                    if (bytes.Length > 1)
                        Array.Resize(ref bytes, rng.NextInt(0, bytes.Length));
                    break;
                case 3:
                    var extra = rng.NextBytes(rng.NextInt(1, 40));
                    var combined = new byte[bytes.Length + extra.Length];
                    bytes.CopyTo(combined, 0);
                    extra.CopyTo(combined, bytes.Length);
                    bytes = combined;
                    break;
            }
        }
        return bytes;
    }

    private static Xunit.Sdk.XunitException FuzzFailure(string target, ulong seed, int iteration, string detail, Exception ex) =>
        new($"{target} 随机样本出现未预期异常（seed=0x{seed:X16}, iteration={iteration}）：{ex.GetType().Name}: {ex.Message}；样本：{detail}");
}