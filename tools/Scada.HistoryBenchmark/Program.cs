using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

// 历史后端可复现微基准：同一数据集与操作顺序测量原始写入、聚合写入、范围查询和最后值回看。
// PostgreSQL 连接串只从 SCADA_HISTORY_BENCH_POSTGRES 读取；结果是选定机器上的阶段基线，不是产品容量承诺。
Console.OutputEncoding = System.Text.Encoding.UTF8;
var options = Parse(args);
if (options is null) return 2;
const long startTs = 1_800_000_000_000L;
var rows = options.Rows;
var tags = options.Tags;
var raw = new List<HistoryValue>(rows);
for (var i = 0; i < rows; i++)
{
    var tagId = i % tags + 1;
    var ts = startTs + (long)(i / tags) * 1000;
    raw.Add(new HistoryValue(tagId, ts, Math.Round(Math.Sin(i * 0.01) * 50 + 100, 3), i % 100 == 0 ? TagQuality.Uncertain : TagQuality.Good));
}

IHistoryBackend backend;
string? cleanupRoot = null;
if (options.Backend == "sqlite")
{
    cleanupRoot = options.SqliteRoot ?? Path.Combine(Path.GetTempPath(), "scada-history-bench-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(cleanupRoot);
    var settings = Options.Create(new ScadaSettings { HistoryRoot = cleanupRoot, ShiftTimeZone = "UTC" });
    backend = new HistoryStore(new HistoryDbFactory(settings), settings);
}
else
{
    var connection = Environment.GetEnvironmentVariable("SCADA_HISTORY_BENCH_POSTGRES");
    if (string.IsNullOrWhiteSpace(connection))
    {
        Console.Error.WriteLine("SQLite 无需环境变量；PostgreSQL 需设置 SCADA_HISTORY_BENCH_POSTGRES 连接串。");
        return 2;
    }
    backend = new PostgresHistoryBackend(connection, Options.Create(new ScadaSettings()));
    await using var db = new NpgsqlConnection(connection);
    await db.OpenAsync();
    await using var truncate = new NpgsqlCommand("""
        TRUNCATE TABLE "HistoryValue", "Agg5Min", "AggHour", "PendingAggregation", "AggregateState", "HistoryAppliedBatch"
        """, db);
    await truncate.ExecuteNonQueryAsync();
}

Console.WriteLine($"[history-bench] backend={backend.Capabilities.ProviderId} rows={rows} tags={tags} batch={options.Batch} queries={options.Queries}");
var writeLatencies = new List<double>();
var writeWatch = Stopwatch.StartNew();
for (var offset = 0; offset < raw.Count; offset += options.Batch)
{
    var batch = raw.GetRange(offset, Math.Min(options.Batch, raw.Count - offset));
    var one = Stopwatch.StartNew();
    await backend.WriteRawAsync(batch, default);
    one.Stop();
    writeLatencies.Add(one.Elapsed.TotalMilliseconds);
}
writeWatch.Stop();

// 聚合样本按每测点每 5 分钟一个窗口生成（数据量约为原始行数的 1/3，保持小基准耗时可控）。
var aggregates = new List<AggregateValue>();
for (var i = 0; i < rows; i += Math.Max(1, tags / 5))
{
    var tagId = i % tags + 1;
    var ts = startTs + (long)(i / tags) * 300_000;
    aggregates.Add(new AggregateValue(tagId, ts, 100, 90, 110, 12, 0, 0));
}
var aggLatencies = new List<double>();
var aggWatch = Stopwatch.StartNew();
for (var offset = 0; offset < aggregates.Count; offset += options.Batch)
{
    var batch = aggregates.GetRange(offset, Math.Min(options.Batch, aggregates.Count - offset));
    var one = Stopwatch.StartNew();
    await backend.WriteAggregate5MinAsync(batch, default);
    one.Stop();
    aggLatencies.Add(one.Elapsed.TotalMilliseconds);
}
aggWatch.Stop();

var queryTagIds = Enumerable.Range(1, Math.Min(tags, 20)).ToArray();
var queryFrom = startTs;
var queryTo = startTs + (long)(rows / tags) * 1000;
var queryLatencies = new List<double>();
long returnedPoints = 0;
for (var i = 0; i < options.Queries; i++)
{
    var one = Stopwatch.StartNew();
    var series = await backend.QueryRawAsync(queryTagIds, queryFrom, queryTo, default);
    one.Stop();
    queryLatencies.Add(one.Elapsed.TotalMilliseconds);
    returnedPoints = series.Sum(x => x.Points.Count);
}
var lastBeforeLatencies = new List<double>();
for (var i = 0; i < options.Queries; i++)
{
    var at = queryFrom + (long)(i + 1) * Math.Max(1000, (queryTo - queryFrom) / options.Queries);
    var one = Stopwatch.StartNew();
    _ = await backend.LastBeforeAsync(queryTagIds, at, default);
    one.Stop();
    lastBeforeLatencies.Add(one.Elapsed.TotalMilliseconds);
}
var usage = backend.MeasureUsage();
var result = new
{
    generatedAt = DateTimeOffset.UtcNow,
    commit = options.Commit,
    backend = backend.Capabilities.ProviderId,
    capabilities = backend.Capabilities,
    machine = new
    {
        name = Environment.MachineName,
        os = RuntimeInformation.OSDescription,
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        logicalProcessors = Environment.ProcessorCount,
        runtime = RuntimeInformation.FrameworkDescription,
        serverVersion = options.Backend == "postgresql" ? "PostgreSQL 16.9 (local benchmark instance)" : "SQLite (Microsoft.Data.Sqlite 10.0.13)"
    },
    workload = new { rawRows = raw.Count, aggregateRows = aggregates.Count, tags, batchSize = options.Batch, queryCount = options.Queries, queryTags = queryTagIds.Length, querySpanMs = queryTo - queryFrom, returnedPointsPerQuery = returnedPoints / Math.Max(1, options.Queries) },
    rawWrite = Summarize(writeWatch.Elapsed.TotalSeconds, raw.Count, writeLatencies),
    aggregateWrite = Summarize(aggWatch.Elapsed.TotalSeconds, aggregates.Count, aggLatencies),
    rawQuery = Summarize(null, returnedPoints / Math.Max(1, options.Queries), queryLatencies),
    lastBefore = Summarize(null, queryTagIds.Length, lastBeforeLatencies),
    storage = new { usage.RawBytes, usage.AggregateBytes, usage.JournalBytes, usage.OtherBytes, usage.RawFiles, usage.AggregateFiles }
};
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
Console.WriteLine(json);
if (!string.IsNullOrWhiteSpace(options.Report))
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.Report))!);
    await File.WriteAllTextAsync(options.Report, json);
}
if (cleanupRoot is not null)
{
    try { Directory.Delete(cleanupRoot, true); } catch { /* SQLite 连接池可能延迟释放，临时目录留给系统清理 */ }
}
return 0;

static object Summarize(double? elapsedSeconds, long rowCount, List<double> latencies)
{
    var sorted = latencies.OrderBy(x => x).ToArray();
    double P(double p) => sorted.Length == 0 ? 0 : Math.Round(sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)], 3);
    return new
    {
        operations = latencies.Count,
        rows = rowCount,
        elapsedSeconds = elapsedSeconds is null ? (double?)null : Math.Round(elapsedSeconds.Value, 3),
        rowsPerSecond = elapsedSeconds is > 0 ? Math.Round(rowCount / elapsedSeconds.Value, 1) : (double?)null,
        p50Ms = P(0.50), p95Ms = P(0.95), p99Ms = P(0.99), maxMs = Math.Round(sorted.Length == 0 ? 0 : sorted[^1], 3)
    };
}

static BenchOptions? Parse(string[] args)
{
    var backend = "sqlite"; int rows = 50_000, tags = 100, batch = 500, queries = 20; string? root = null, report = null, commit = "working-tree";
    for (var i = 0; i < args.Length; i++)
    {
        if (i + 1 >= args.Length) { Console.Error.WriteLine("参数缺少值：" + args[i]); return null; }
        var value = args[++i];
        switch (args[i - 1])
        {
            case "--backend": backend = value.ToLowerInvariant(); break;
            case "--rows" when int.TryParse(value, out var r) && r > 0: rows = r; break;
            case "--tags" when int.TryParse(value, out var t) && t > 0: tags = t; break;
            case "--batch" when int.TryParse(value, out var b) && b > 0: batch = b; break;
            case "--queries" when int.TryParse(value, out var q) && q > 0: queries = q; break;
            case "--sqlite-root": root = value; break;
            case "--report": report = value; break;
            case "--commit": commit = value; break;
            default: Console.Error.WriteLine("无法识别参数：" + args[i - 1]); return null;
        }
    }
    if (backend is not ("sqlite" or "postgresql")) { Console.Error.WriteLine("--backend 只支持 sqlite 或 postgresql"); return null; }
    return new BenchOptions(backend, rows, tags, batch, queries, root, report, commit);
}

internal sealed record BenchOptions(string Backend, int Rows, int Tags, int Batch, int Queries, string? SqliteRoot, string? Report, string Commit);
