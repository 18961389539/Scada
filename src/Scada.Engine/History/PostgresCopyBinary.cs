using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL COPY BINARY（FORMAT BINARY）载荷的流式读取器。
/// 仅用于本项目自有的固定表结构（HistoryValue / Agg5Min / AggHour），不依赖 Npgsql 私有实现：
/// 11 字节签名 + 4 字节 flags + 4 字节扩展长度，随后每个元组为 int16 列数 + (int32 长度 + 字节)*，以 int16 -1 结束。
/// 归档/备份校验可离线解压并统计行数与解码；归档查询直接把载荷按 (TagId,Ts) 顺序流式转成领域模型。
/// </summary>
internal sealed class PostgresCopyBinaryReader
{
    private static readonly byte[] Signature = [0x50, 0x47, 0x43, 0x4F, 0x50, 0x59, 0x0A, 0xFF, 0x0D, 0x0A, 0x00];
    private const int BufferSize = 64 * 1024;
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[BufferSize];
    private int _position;
    private int _length;

    public PostgresCopyBinaryReader(Stream stream) => _stream = stream;

    public async Task ReadHeaderAsync(CancellationToken ct)
    {
        var header = new byte[19];
        await ReadExactIntoAsync(header.AsMemory(), ct);
        if (!header[..11].SequenceEqual(Signature))
            throw new InvalidDataException("COPY BINARY 载荷签名无效");
        // flags 与扩展区长度（Header extension area）必须为 0（本项目导出的标准 19 字节头）。
        if (BinaryPrimitives.ReadInt32BigEndian(header[11..15]) != 0 || BinaryPrimitives.ReadInt32BigEndian(header[15..19]) != 0)
            throw new InvalidDataException("COPY BINARY 载荷头包含不支持的 flags 或扩展字段");
    }

    /// <summary>读取下一行的列数；返回 null 表示已读到 -1 结束标记。调用方必须消费掉该行所有字段。</summary>
    public async Task<int?> ReadRowHeaderAsync(CancellationToken ct)
    {
        var count = await ReadInt16Async(ct);
        if (count == -1) return null;
        if (count < 0) throw new InvalidDataException("COPY BINARY 元组列数非法");
        return count;
    }

    public async Task<bool> ReadFieldIsNullAsync(CancellationToken ct)
    {
        var length = await ReadInt32Async(ct);
        if (length == -1) return true;
        if (length < 0) throw new InvalidDataException("COPY BINARY 字段长度非法");
        _pendingFieldLength = length;
        return false;
    }

    private int _pendingFieldLength;

    public async Task<int> ReadInt32FieldAsync(CancellationToken ct)
    {
        var length = _pendingFieldLength;
        if (length != 4) throw new InvalidDataException("COPY BINARY integer 字段长度应为 4");
        return await ReadInt32Async(ct);
    }

    public async Task<long> ReadInt64FieldAsync(CancellationToken ct)
    {
        if (_pendingFieldLength != 8) throw new InvalidDataException("COPY BINARY bigint 字段长度应为 8");
        return await ReadInt64Async(ct);
    }

    public async Task<double> ReadDoubleFieldAsync(CancellationToken ct)
    {
        if (_pendingFieldLength != 8) throw new InvalidDataException("COPY BINARY double precision 字段长度应为 8");
        var bits = await ReadInt64Async(ct);
        return BitConverter.Int64BitsToDouble(bits);
    }

    public async Task<bool> ReadBoolFieldAsync(CancellationToken ct)
    {
        if (_pendingFieldLength != 1) throw new InvalidDataException("COPY BINARY boolean 字段长度应为 1");
        return await ReadByteAsync(ct) != 0;
    }

    public async Task<string?> ReadTextFieldAsync(CancellationToken ct)
    {
        var length = _pendingFieldLength;
        if (length == 0) return string.Empty;
        if (length <= BufferSize)
        {
            if (_length - _position < length) await FillAsync(length, ct);
            if (_length - _position >= length)
            {
                var text = Encoding.UTF8.GetString(_buffer, _position, length);
                _position += length;
                return text;
            }
        }
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
        try
        {
            await ReadExactIntoAsync(rented.AsMemory(0, length), ct);
            return Encoding.UTF8.GetString(rented, 0, length);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(rented); }
    }

    public async Task SkipFieldAsync(CancellationToken ct)
    {
        var remaining = _pendingFieldLength;
        if (_length - _position >= remaining) { _position += remaining; return; }
        remaining -= _length - _position;
        _position = _length = 0;
        while (remaining > 0)
        {
            var take = Math.Min(BufferSize, remaining);
            await FillExactAsync(take, ct);
            _position = _length = 0;
            remaining -= take;
        }
    }

    private async Task<int> ReadInt16Async(CancellationToken ct)
    {
        if (_length - _position < 2) await FillAsync(2, ct);
        var value = BinaryPrimitives.ReadInt16BigEndian(_buffer.AsSpan(_position, 2));
        _position += 2;
        return value;
    }

    private async Task<int> ReadInt32Async(CancellationToken ct)
    {
        if (_length - _position < 4) await FillAsync(4, ct);
        var value = BinaryPrimitives.ReadInt32BigEndian(_buffer.AsSpan(_position, 4));
        _position += 4;
        return value;
    }

    private async Task<long> ReadInt64Async(CancellationToken ct)
    {
        if (_length - _position < 8) await FillAsync(8, ct);
        var value = BinaryPrimitives.ReadInt64BigEndian(_buffer.AsSpan(_position, 8));
        _position += 8;
        return value;
    }

    private async Task<byte> ReadByteAsync(CancellationToken ct)
    {
        if (_length - _position < 1) await FillAsync(1, ct);
        return _buffer[_position++];
    }

    private async ValueTask ReadExactIntoAsync(Memory<byte> destination, CancellationToken ct)
    {
        var written = 0;
        while (written < destination.Length)
        {
            var available = _length - _position;
            if (available > 0)
            {
                var take = Math.Min(available, destination.Length - written);
                _buffer.AsMemory(_position, take).CopyTo(destination[written..]);
                _position += take;
                written += take;
                continue;
            }
            if (destination.Length - written >= BufferSize)
            {
                var readDirect = await _stream.ReadAsync(destination[written..], ct);
                if (readDirect <= 0) throw new EndOfStreamException("COPY BINARY 载荷提前结束");
                written += readDirect;
                continue;
            }
            _position = 0;
            _length = await _stream.ReadAsync(_buffer.AsMemory(0, BufferSize), ct);
            if (_length <= 0) throw new EndOfStreamException("COPY BINARY 载荷提前结束");
        }
    }

    private async Task FillAsync(int needed, CancellationToken ct)
    {
        var available = _length - _position;
        if (available >= needed) return;
        var carry = available;
        if (carry > 0) Buffer.BlockCopy(_buffer, _position, _buffer, 0, carry);
        _position = 0;
        _length = carry;
        while (_length < needed)
        {
            var read = await _stream.ReadAsync(_buffer.AsMemory(_length, BufferSize - _length), ct);
            if (read <= 0) throw new EndOfStreamException("COPY BINARY 载荷提前结束");
            _length += read;
        }
    }

    private async Task FillExactAsync(int count, CancellationToken ct)
    {
        _position = 0;
        _length = 0;
        while (_length < count)
        {
            var read = await _stream.ReadAsync(_buffer.AsMemory(_length, count - _length), ct);
            if (read <= 0) throw new EndOfStreamException("COPY BINARY 载荷提前结束");
            _length += read;
        }
    }
}

internal static class PostgresCopyBinary
{
    /// <summary>离线校验载荷：完整读取到 -1 结束标记并统计行数，同时确认尾部没有多余数据。</summary>
    public static async Task<long> CountRowsAsync(Stream stream, CancellationToken ct)
    {
        var reader = new PostgresCopyBinaryReader(stream);
        await reader.ReadHeaderAsync(ct);
        long rows = 0;
        while (true)
        {
            var fields = await reader.ReadRowHeaderAsync(ct);
            if (fields is null) break;
            for (var i = 0; i < fields.Value; i++)
            {
                if (!await reader.ReadFieldIsNullAsync(ct)) await reader.SkipFieldAsync(ct);
            }
            rows++;
        }
        // 读取结束时流必须位于末尾；正常导出载荷在 -1 后无字节。
        var extra = new byte[1];
        if (await stream.ReadAsync(extra, ct) > 0) throw new InvalidDataException("COPY BINARY 载荷在结束标记后仍有数据");
        return rows;
    }

    public static async IAsyncEnumerable<HistoryValue> ReadHistoryValueRowsAsync(Stream stream,
        IReadOnlyCollection<int>? tagIds, long from, long to, [EnumeratorCancellation] CancellationToken ct)
    {
        var filterTags = tagIds is { Count: > 0 } ? tagIds.ToHashSet() : null;
        var reader = new PostgresCopyBinaryReader(stream);
        await reader.ReadHeaderAsync(ct);
        while (true)
        {
            var fields = await reader.ReadRowHeaderAsync(ct);
            if (fields is null) break;
            if (fields.Value != 6) throw new InvalidDataException($"HistoryValue COPY BINARY 列数应为 6，实际 {fields.Value}");
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("HistoryValue.TagId 不能为空");
            var tagId = await reader.ReadInt32FieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("HistoryValue.Ts 不能为空");
            var ts = await reader.ReadInt64FieldAsync(ct);
            var keep = (filterTags is null || filterTags.Contains(tagId)) && ts >= from && ts <= to;
            if (!keep)
            {
                for (var i = 0; i < 4; i++)
                    if (!await reader.ReadFieldIsNullAsync(ct)) await reader.SkipFieldAsync(ct);
                continue;
            }
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("HistoryValue.Value 不能为空");
            var value = await reader.ReadDoubleFieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("HistoryValue.Quality 不能为空");
            var quality = (TagQuality)await reader.ReadInt32FieldAsync(ct);
            string? text = null;
            if (!await reader.ReadFieldIsNullAsync(ct)) text = await reader.ReadTextFieldAsync(ct);
            var simulated = false;
            if (!await reader.ReadFieldIsNullAsync(ct)) simulated = await reader.ReadBoolFieldAsync(ct);
            yield return new HistoryValue(tagId, ts, value, quality, text, simulated);
        }
    }

    public static async IAsyncEnumerable<AggregatePoint> ReadAggregateRowsAsync(Stream stream,
        IReadOnlyCollection<int>? tagIds, long from, long to, [EnumeratorCancellation] CancellationToken ct)
    {
        var filterTags = tagIds is { Count: > 0 } ? tagIds.ToHashSet() : null;
        var reader = new PostgresCopyBinaryReader(stream);
        await reader.ReadHeaderAsync(ct);
        while (true)
        {
            var fields = await reader.ReadRowHeaderAsync(ct);
            if (fields is null) break;
            if (fields.Value != 8) throw new InvalidDataException($"聚合表 COPY BINARY 列数应为 8，实际 {fields.Value}");
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 TagId 不能为空");
            var tagId = await reader.ReadInt32FieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 Ts 不能为空");
            var ts = await reader.ReadInt64FieldAsync(ct);
            var keep = (filterTags is null || filterTags.Contains(tagId)) && ts >= from && ts <= to;
            if (!keep)
            {
                for (var i = 0; i < 6; i++)
                    if (!await reader.ReadFieldIsNullAsync(ct)) await reader.SkipFieldAsync(ct);
                continue;
            }
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 Avg 不能为空");
            var avg = await reader.ReadDoubleFieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 Min 不能为空");
            var min = await reader.ReadDoubleFieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 Max 不能为空");
            var max = await reader.ReadDoubleFieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 Count 不能为空");
            var count = await reader.ReadInt32FieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 BadCount 不能为空");
            var bad = await reader.ReadInt32FieldAsync(ct);
            if (await reader.ReadFieldIsNullAsync(ct)) throw new InvalidDataException("聚合表 SimulatedCount 不能为空");
            var simulated = await reader.ReadInt32FieldAsync(ct);
            yield return new AggregatePoint(tagId, ts, avg, min, max, count, simulated, bad);
        }
    }
}
