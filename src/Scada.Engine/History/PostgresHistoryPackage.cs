using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace Scada.Engine.History;

/// <summary>把写入字节流同时送入 SHA-256 与字节计数；压缩由外层 ZipArchive 完成。</summary>
internal sealed class HashingWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _bytes;

    public HashingWriteStream(Stream inner) => _inner = inner;

    public long Bytes => _bytes;
    public string Sha256Hex => Convert.ToHexStringLower(_hash.GetCurrentHash());
    public byte[] Sha256Bytes => _hash.GetCurrentHash();

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _bytes;
    public override long Position { get => _bytes; set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        _hash.AppendData(buffer, offset, count);
        _bytes += count;
        _inner.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _hash.AppendData(buffer);
        _bytes += buffer.Length;
        _inner.Write(buffer);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        _hash.AppendData(buffer, offset, count);
        _bytes += count;
        await _inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _hash.AppendData(buffer.Span);
        _bytes += buffer.Length;
        await _inner.WriteAsync(buffer, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hash.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>把读取字节流同时送入 SHA-256；供离线校验压缩载荷时边解压边核对。</summary>
internal sealed class HashingReadStream : Stream
{
    private readonly Stream _inner;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _bytes;

    public HashingReadStream(Stream inner) => _inner = inner;
    public long Bytes => _bytes;
    public string Sha256Hex => Convert.ToHexStringLower(_hash.GetCurrentHash());

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _bytes; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = _inner.Read(buffer, offset, count);
        if (read > 0) { _hash.AppendData(buffer, offset, read); _bytes += read; }
        return read;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _inner.ReadAsync(buffer, cancellationToken);
        if (read > 0) { _hash.AppendData(buffer.Span[..read]); _bytes += read; }
        return read;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
}

internal sealed record PostgresTableExport(long RowCount, long PayloadBytes, string Sha256);

/// <summary>PostgreSQL 归档与备份共用的 ZIP 容器读写：表载荷为压缩的 COPY BINARY 字节流。</summary>
internal static class PostgresHistoryPackage
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const string CopyEntryPrefix = "tables/";
    public const string ManifestEntry = "manifest.json";

    public static string CopyEntryName(string table) => $"{CopyEntryPrefix}{table}.copy";

    /// <summary>
    /// 在调用方事务快照内统计行数并用 COPY ... TO STDOUT (FORMAT BINARY) 流式写入 ZIP 条目。
    /// 时间边界来自 long 内部计算，不是外部字符串输入；归档包/备份事务内使用单一批次快照。
    /// </summary>
    public static async Task<PostgresTableExport> ExportTableToZipAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        PostgresTableDef table, ZipArchive zip, string entryName, long? fromTs, long? toTs, CancellationToken ct)
    {
        var range = fromTs.HasValue && toTs.HasValue;
        var f = fromTs.GetValueOrDefault();
        var t = toTs.GetValueOrDefault();
        await using var count = new NpgsqlCommand(range
            ? $"SELECT count(*) FROM {PostgresHistorySchema.Quote(table.Name)} WHERE \"Ts\" >= {f} AND \"Ts\" < {t}"
            : $"SELECT count(*) FROM {PostgresHistorySchema.Quote(table.Name)}", connection, transaction);
        var rowCount = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
        var copySql = $"COPY (SELECT {table.ColumnsCsv} FROM {PostgresHistorySchema.Quote(table.Name)}{(range ? $" WHERE \"Ts\" >= {f} AND \"Ts\" < {t}" : "")} ORDER BY {table.OrderBy}) TO STDOUT (FORMAT BINARY)";
        var entry = zip.CreateEntry(entryName, CompressionLevel.SmallestSize);
        await using var entryStream = entry.Open();
        var hashing = new HashingWriteStream(entryStream);
        await using (var raw = await connection.BeginRawBinaryCopyAsync(copySql, ct))
            await raw.CopyToAsync(hashing, ct);
        await entryStream.FlushAsync(ct);
        return new PostgresTableExport(rowCount, hashing.Bytes, hashing.Sha256Hex);
    }

    public static Stream? OpenEntryStream(ZipArchive zip, string entryName) => zip.GetEntry(entryName)?.Open();

    public static async Task ImportEntryAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string table, string columnsCsv, Stream payload, CancellationToken ct)
    {
        await using var raw = await connection.BeginRawBinaryCopyAsync($"COPY {PostgresHistorySchema.Quote(table)} ({columnsCsv}) FROM STDIN (FORMAT BINARY)", ct);
        await payload.CopyToAsync(raw, ct);
        await raw.FlushAsync(ct);
    }

    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hash);
    }

    public static async Task WriteAtomicTextAsync(string path, string content, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        await File.WriteAllTextAsync(temp, content, ct);
        File.Move(temp, path, overwrite: true);
    }

    public static async Task<T?> ReadZipJsonAsync<T>(ZipArchive zip, string entryName, CancellationToken ct)
    {
        var entry = zip.GetEntry(entryName);
        if (entry is null) return default;
        await using var stream = entry.Open();
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct);
    }

    public static async Task<string> ExportSha256Async(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        PostgresTableDef table, long? fromTs, long? toTs, CancellationToken ct)
    {
        var range = fromTs.HasValue && toTs.HasValue ? $" WHERE \"Ts\" >= {fromTs.GetValueOrDefault()} AND \"Ts\" < {toTs.GetValueOrDefault()}" : "";
        var copySql = $"COPY (SELECT {table.ColumnsCsv} FROM {PostgresHistorySchema.Quote(table.Name)}{range} ORDER BY {table.OrderBy}) TO STDOUT (FORMAT BINARY)";
        await using var raw = await connection.BeginRawBinaryCopyAsync(copySql, ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await raw.ReadAsync(buffer, ct)) > 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }
}
