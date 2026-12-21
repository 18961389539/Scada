using System.Buffers;
using System.Text;

namespace Scada.Engine.History;

/// <summary>
/// 流式读取到的一行暂存内容。行内容按 UTF-8 原始字节保存，只有需要生成隔离记录时才解码为字符串；
/// 超过单批上限的长行不会整行载入内存，只保留有界预览。
/// </summary>
public sealed class HistorySpoolLine
{
    public HistorySpoolLine(long offset, int lineNumber, long nextOffset, long byteLength, byte[] bytes, bool tooLarge, bool isTail)
    {
        Offset = offset;
        LineNumber = lineNumber;
        NextOffset = nextOffset;
        ByteLength = byteLength;
        Bytes = bytes;
        TooLarge = tooLarge;
        IsTail = isTail;
    }

    /// <summary>本行在文件中的起始字节偏移。</summary>
    public long Offset { get; }
    /// <summary>1 起始的行号。</summary>
    public int LineNumber { get; }
    /// <summary>下一行的起始字节偏移（包含本行换行符；文件末尾无换行时等于文件长度）。</summary>
    public long NextOffset { get; }
    /// <summary>本行原始字节数（不含换行符）。</summary>
    public long ByteLength { get; }
    /// <summary>行内容字节（去掉行尾 \r）。TooLarge 为 true 时仅包含前 <see cref="HistorySpoolReader.TooLargePreviewBytes"/> 字节预览。</summary>
    public byte[] Bytes { get; }
    /// <summary>原始行长超过单批上限，未完整载入内存。</summary>
    public bool TooLarge { get; }
    /// <summary>文件末尾缺少换行符的尾行。</summary>
    public bool IsTail { get; }

    public bool IsBlank
    {
        get
        {
            if (TooLarge) return false;
            if (Bytes.Length == 0) return true;
            foreach (var b in Bytes)
            {
                if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or 0x0B or 0x0C) continue;
                return false;
            }
            return true;
        }
    }

    public string GetText() => Encoding.UTF8.GetString(Bytes);
}

/// <summary>文件尾部缺少换行符的残片描述。</summary>
public sealed record HistorySpoolTail(long Offset, int LineNumber, long RawLength, byte[] Bytes, bool TooLarge, bool Empty);

/// <summary>
/// 历史暂存的流式行读取器：基于 FileStream 批量缓冲读取，支持异步/同步、取消、精确字节偏移与行号；
/// 单行内存占用受 maxLineBytes 限制，超长行会跳过剩余字节并只保留有界预览。
/// 同一时刻只占用固定大小的读缓冲和当前行缓冲，不会随文件总容量增长。
/// </summary>
public sealed class HistorySpoolReader : IDisposable, IAsyncDisposable
{
    public const int DefaultBufferBytes = 64 * 1024;
    public const int TooLargePreviewBytes = 4096;

    private readonly FileStream _stream;
    private readonly int _maxLineBytes;
    private readonly int _bufferSize;
    private readonly byte[] _buffer;
    private readonly byte[] _previewBuffer = new byte[TooLargePreviewBytes];
    private byte[]? _lineBuffer;
    private int _lineLength;
    private long _lineRawLength;
    private bool _lineTooLarge;
    private int _previewLength;
    private int _bufferPos;
    private int _bufferLen;
    private bool _eof;
    private long _nextOffset;
    private int _nextLineNumber;
    private int _disposed;

    public HistorySpoolReader(
        string path,
        long startOffset,
        int startLineNumber,
        int maxLineBytes,
        int bufferSize = DefaultBufferBytes,
        bool useAsync = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("暂存文件路径不能为空", nameof(path));
        if (startOffset < 0) throw new ArgumentOutOfRangeException(nameof(startOffset));
        if (startLineNumber < 1) throw new ArgumentOutOfRangeException(nameof(startLineNumber));
        if (maxLineBytes < 64) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));

        _maxLineBytes = maxLineBytes;
        _bufferSize = Math.Max(1024, bufferSize);
        _buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
        var options = useAsync
            ? FileOptions.Asynchronous | FileOptions.SequentialScan
            : FileOptions.SequentialScan;
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, options);
        try
        {
            if (startOffset > 0) _stream.Seek(startOffset, SeekOrigin.Begin);
            _nextOffset = startOffset;
            _nextLineNumber = startLineNumber;
        }
        catch
        {
            _stream.Dispose();
            ArrayPool<byte>.Shared.Return(_buffer);
            throw;
        }
    }

    /// <summary>下一行起始偏移，读取完最后一行后等于已读取到的文件末尾。</summary>
    public long Position => _nextOffset;
    /// <summary>下一行行号（1 起始）。</summary>
    public int NextLineNumber => _nextLineNumber;

    /// <summary>丢弃当前缓冲并跳到指定偏移继续读取（用于补传期间文件被实时追加后的续读）。</summary>
    public void RestartAt(long offset, int lineNumber)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (lineNumber < 1) throw new ArgumentOutOfRangeException(nameof(lineNumber));
        _stream.Seek(offset, SeekOrigin.Begin);
        _bufferPos = 0;
        _bufferLen = 0;
        _eof = false;
        _lineLength = 0;
        _lineRawLength = 0;
        _lineTooLarge = false;
        _previewLength = 0;
        _nextOffset = offset;
        _nextLineNumber = lineNumber;
    }

    public async ValueTask<HistorySpoolLine?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_bufferPos >= _bufferLen)
            {
                if (_eof) return CompleteAtEof();
                var read = await _stream.ReadAsync(_buffer.AsMemory(0, _bufferSize), cancellationToken).ConfigureAwait(false);
                _bufferPos = 0;
                _bufferLen = read;
                if (read == 0)
                {
                    _eof = true;
                    return CompleteAtEof();
                }
            }

            var span = _buffer.AsSpan(_bufferPos, _bufferLen - _bufferPos);
            var newline = span.IndexOf((byte)'\n');
            if (newline < 0)
            {
                Append(span);
                _bufferPos = _bufferLen;
                continue;
            }

            Append(span[..newline]);
            _bufferPos += newline + 1;
            return BuildLine(isTail: false);
        }
    }

    /// <summary>同步读取一行（供同步扫描待补传统计使用，避免在同步路径阻塞异步线程）。</summary>
    public HistorySpoolLine? ReadLine()
    {
        while (true)
        {
            if (_bufferPos >= _bufferLen)
            {
                if (_eof) return CompleteAtEof();
                var read = _stream.Read(_buffer, 0, _bufferSize);
                _bufferPos = 0;
                _bufferLen = read;
                if (read == 0)
                {
                    _eof = true;
                    return CompleteAtEof();
                }
            }

            var span = _buffer.AsSpan(_bufferPos, _bufferLen - _bufferPos);
            var newline = span.IndexOf((byte)'\n');
            if (newline < 0)
            {
                Append(span);
                _bufferPos = _bufferLen;
                continue;
            }

            Append(span[..newline]);
            _bufferPos += newline + 1;
            return BuildLine(isTail: false);
        }
    }

    private HistorySpoolLine? CompleteAtEof()
    {
        if (_lineRawLength == 0)
        {
            // 清掉可能的空缓冲状态，保持下一个文件/重启行为一致。
            _lineLength = 0;
            _lineTooLarge = false;
            _previewLength = 0;
            return null;
        }

        return BuildLine(isTail: true);
    }

    private void Append(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length == 0) return;
        if (_lineTooLarge)
        {
            AppendPreview(chunk);
            _lineRawLength += chunk.Length;
            return;
        }

        var needed = _lineRawLength + chunk.Length;
        if (needed > _maxLineBytes)
        {
            // 超过单批上限：释放行缓冲，只保留有界预览，后续字节只计数不保存。
            var keep = Math.Min(_lineLength, TooLargePreviewBytes);
            if (keep > 0 && _lineBuffer is not null)
                _lineBuffer.AsSpan(0, keep).CopyTo(_previewBuffer);
            _previewLength = keep;
            AppendPreview(chunk);
            ReleaseLineBuffer();
            _lineLength = 0;
            _lineTooLarge = true;
            _lineRawLength = needed;
            return;
        }

        EnsureLineCapacity((int)needed);
        chunk.CopyTo(_lineBuffer.AsSpan(_lineLength));
        _lineLength += chunk.Length;
        _lineRawLength = needed;
    }

    private void AppendPreview(ReadOnlySpan<byte> chunk)
    {
        var room = TooLargePreviewBytes - _previewLength;
        if (room <= 0) return;
        var take = Math.Min(room, chunk.Length);
        chunk[..take].CopyTo(_previewBuffer.AsSpan(_previewLength));
        _previewLength += take;
    }

    private void EnsureLineCapacity(int needed)
    {
        if (_lineBuffer is not null && _lineBuffer.Length >= needed) return;
        var capacity = Math.Max(256, _lineBuffer?.Length * 2 ?? 256);
        while (capacity < needed)
            capacity = (int)Math.Min((long)capacity * 2, _maxLineBytes);
        var next = ArrayPool<byte>.Shared.Rent(capacity);
        if (_lineBuffer is not null)
        {
            Buffer.BlockCopy(_lineBuffer, 0, next, 0, _lineLength);
            ArrayPool<byte>.Shared.Return(_lineBuffer);
        }
        _lineBuffer = next;
    }

    private HistorySpoolLine BuildLine(bool isTail)
    {
        var rawLength = _lineRawLength;
        var tooLarge = _lineTooLarge;
        byte[] bytes;
        if (tooLarge)
        {
            var length = _previewLength;
            if (length > 0 && _previewBuffer[length - 1] == (byte)'\r') length--;
            bytes = new byte[length];
            if (length > 0) Buffer.BlockCopy(_previewBuffer, 0, bytes, 0, length);
        }
        else
        {
            var length = _lineLength;
            if (length > 0 && _lineBuffer![length - 1] == (byte)'\r') length--;
            bytes = new byte[length];
            if (length > 0) Buffer.BlockCopy(_lineBuffer!, 0, bytes, 0, length);
        }

        var offset = _nextOffset;
        var lineNumber = _nextLineNumber;
        var nextOffset = offset + rawLength + (isTail ? 0 : 1);
        _nextOffset = nextOffset;
        _nextLineNumber = lineNumber + 1;
        _lineLength = 0;
        _lineRawLength = 0;
        _lineTooLarge = false;
        _previewLength = 0;
        return new HistorySpoolLine(offset, lineNumber, nextOffset, rawLength, bytes, tooLarge, isTail);
    }

    private void ReleaseLineBuffer()
    {
        if (_lineBuffer is null) return;
        ArrayPool<byte>.Shared.Return(_lineBuffer);
        _lineBuffer = null;
    }

    /// <summary>
    /// 在正式逐行补传前定位文件尾部缺少换行符的残片（只从文件末尾向前扫描定位起始位置，
    /// 仅在确实存在残片时才为计算行号流式计数换行符）。文件以换行结尾时只读最后 1 字节。
    /// </summary>
    public static async Task<HistorySpoolTail?> FindTruncatedTailAsync(
        string path,
        long startOffset,
        int startLineNumber,
        int maxTailBytes,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferBytes);
        try
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                DefaultBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = stream.Length;
            if (length <= 0) return null;

            var last = new byte[1];
            stream.Seek(length - 1, SeekOrigin.Begin);
            if (await stream.ReadAsync(last.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 1)
                return null;
            if (last[0] == (byte)'\n') return null;

            // 向前查找最后一个换行符；范围 [0, length-1)（最后一个字节已确认不是换行）。
            long scanEnd = length - 1;
            long tailOffset = 0;
            while (scanEnd > 0)
            {
                var chunkLength = (int)Math.Min(buffer.Length, scanEnd);
                var chunkStart = scanEnd - chunkLength;
                stream.Seek(chunkStart, SeekOrigin.Begin);
                await ReadExactlyAsync(stream, buffer.AsMemory(0, chunkLength), cancellationToken).ConfigureAwait(false);
                var index = buffer.AsSpan(0, chunkLength).LastIndexOf((byte)'\n');
                if (index >= 0)
                {
                    tailOffset = chunkStart + index + 1;
                    break;
                }
                scanEnd = chunkStart;
            }

            var tailLineNumber = startLineNumber;
            if (tailOffset > startOffset)
            {
                long remaining = tailOffset - startOffset;
                long newlines = 0;
                stream.Seek(startOffset, SeekOrigin.Begin);
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var want = (int)Math.Min(buffer.Length, remaining);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
                    if (read <= 0) break;
                    newlines += CountNewlines(buffer.AsSpan(0, read));
                    remaining -= read;
                }
                tailLineNumber = startLineNumber + (int)Math.Min(newlines, int.MaxValue - startLineNumber);
            }

            var rawLength = length - tailOffset;
            var captureLimit = Math.Max(64, maxTailBytes);
            byte[] bytes;
            var tooLarge = rawLength > captureLimit;
            if (!tooLarge)
            {
                bytes = new byte[rawLength];
                stream.Seek(tailOffset, SeekOrigin.Begin);
                await ReadExactlyAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                bytes = new byte[Math.Min(TooLargePreviewBytes, rawLength)];
                stream.Seek(tailOffset, SeekOrigin.Begin);
                await ReadExactlyAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
            }

            var trimmed = bytes.Length;
            if (trimmed > 0 && bytes[trimmed - 1] == (byte)'\r') trimmed--;
            if (trimmed != bytes.Length) Array.Resize(ref bytes, trimmed);
            var empty = bytes.Length == 0;
            return new HistorySpoolTail(tailOffset, tailLineNumber, rawLength, bytes, tooLarge, empty);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> destination, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < destination.Length)
        {
            var read = await stream.ReadAsync(destination[offset..], cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            offset += read;
        }
    }

    private static long CountNewlines(ReadOnlySpan<byte> data)
    {
        long count = 0;
        while (true)
        {
            var index = data.IndexOf((byte)'\n');
            if (index < 0) return count;
            count++;
            data = data[(index + 1)..];
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stream.Dispose();
        ArrayPool<byte>.Shared.Return(_buffer);
        ReleaseLineBuffer();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}