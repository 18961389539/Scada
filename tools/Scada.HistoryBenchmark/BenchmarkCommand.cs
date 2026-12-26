using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 benchmark（默认）：同一数据集与操作顺序测量原始写入、聚合写入、范围查询、最后值回看与存储占用；
/// 可加 --evidence-dir 在 PostgreSQL 上写入 capacity-calibration 准入证据（固定机容量标定）。
/// </summary>
internal static class BenchmarkCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        var backendName = args.Get("backend", "sqlite").ToLowerInvariant();
        if (backendName is not ("sqlite" or "postgresql"))
        {
            Console.Error.WriteLine("--backend 只支持 sqlite 或 postgresql");
            return 2;
        }
        var rows = Math.Max(1, args.GetInt("rows", 50_000));
        var tags = Math.Max(1, args.GetInt("tags", 100));
        var batch = Math.Max(1, args.GetInt("batch", 500));
        var queries = Math.Max(1, args.GetInt("queries", 20));
        var sqliteRoot = args.Get("sqlite-root");
        var report = args.Get("report");
        var evidenceDir = args.Get("evidence-dir");
        var commit = args.Get("commit", "working-tree");
        var startedAt = DateTimeOffset.UtcNow;
        const long startTs = BackendFactory.DefaultBenchmarkBaseTs;

        var raw = new List<HistoryValue>(rows);
        for (var i = 0; i < rows; i++)
        {
            var tagId = i % tags + 1;
            var ts = startTs + (long)(i / tags) * 1000;
            raw.Add(new HistoryValue(tagId, ts, Math.Round(Math.Sin(i * 0.01) * 50 + 100, 3), i % 100 == 0 ? TagQuality.Uncertain : TagQuality.Good));
        }

        IHistoryBackend backend;
        string? cleanupRoot = null;
        string serverVersion;
        if (backendName == "sqlite")
        {
            cleanupRoot = sqliteRoot ?? Path.Combine(Path.GetTempPath(), "scada-history-bench-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cleanupRoot);
            var settings = Options.Create(new ScadaSettings { HistoryRoot = cleanupRoot, ShiftTimeZone = "UTC" });
            backend = new HistoryStore(new HistoryDbFactory(settings), settings);
            serverVersion = BackendFactory.SqliteVersion;
        }
        else
        {
            var connection = BackendFactory.PostgresConnection;
            if (string.IsNullOrWhiteSpace(connection))
            {
                Console.Error.WriteLine("SQLite 无需环境变量；PostgreSQL 需设置 SCADA_HISTORY_BENCH_POSTGRES 连接串。");
                return 2;
            }
            backend = BackendFactory.CreatePostgres(connection);
            await BackendFactory.TruncatePostgresAsync(connection);
            (_, serverVersion) = await BackendFactory.DetectPostgresAsync(connection);
        }

        Console.WriteLine($"[history-bench] mode=benchmark backend={backend.Capabilities.ProviderId} rows={rows} tags={tags} batch={batch} queries={queries}");
        var writeLatencies = new List<double>();
        var writeWatch = Stopwatch.StartNew();
        for (var offset = 0; offset < raw.Count; offset += batch)
        {
            var slice = raw.GetRange(offset, Math.Min(batch, raw.Count - offset));
            var one = Stopwatch.StartNew();
            await backend.WriteRawAsync(slice, default);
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
        for (var offset = 0; offset < aggregates.Count; offset += batch)
        {
            var slice = aggregates.GetRange(offset, Math.Min(batch, aggregates.Count - offset));
            var one = Stopwatch.StartNew();
            await backend.WriteAggregate5MinAsync(slice, default);
            one.Stop();
            aggLatencies.Add(one.Elapsed.TotalMilliseconds);
        }
        aggWatch.Stop();

        var queryTagIds = Enumerable.Range(1, Math.Min(tags, 20)).ToArray();
        var queryFrom = startTs;
        var queryTo = startTs + (long)(rows / tags) * 1000;
        var queryLatencies = new List<double>();
        long returnedPoints = 0;
        for (var i = 0; i < queries; i++)
        {
            var one = Stopwatch.StartNew();
            var series = await backend.QueryRawAsync(queryTagIds, queryFrom, queryTo, default);
            one.Stop();
            queryLatencies.Add(one.Elapsed.TotalMilliseconds);
            returnedPoints = series.Sum(x => x.Points.Count);
        }
        var lastBeforeLatencies = new List<double>();
        for (var i = 0; i < queries; i++)
        {
            var at = queryFrom + (long)(i + 1) * Math.Max(1000, (queryTo - queryFrom) / queries);
            var one = Stopwatch.StartNew();
            _ = await backend.LastBeforeAsync(queryTagIds, at, default);
            one.Stop();
            lastBeforeLatencies.Add(one.Elapsed.TotalMilliseconds);
        }
        var usage = backend.MeasureUsage();
        var rawSeconds = writeWatch.Elapsed.TotalSeconds;
        var rowsPerSecond = rawSeconds > 0 ? raw.Count / rawSeconds : 0;
        var p95QueryMs = Percentile(queryLatencies, 0.95);
        var result = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            commit,
            backend = backend.Capabilities.ProviderId,
            capabilities = backend.Capabilities,
            machine = new
            {
                name = Environment.MachineName,
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                logicalProcessors = Environment.ProcessorCount,
                runtime = RuntimeInformation.FrameworkDescription,
                serverVersion
            },
            workload = new { rawRows = raw.Count, aggregateRows = aggregates.Count, tags, batchSize = batch, queryCount = queries, queryTags = queryTagIds.Length, querySpanMs = queryTo - queryFrom, returnedPointsPerQuery = returnedPoints / Math.Max(1, queries) },
            rawWrite = Summarize(rawSeconds, raw.Count, writeLatencies),
            aggregateWrite = Summarize(aggWatch.Elapsed.TotalSeconds, aggregates.Count, aggLatencies),
            rawQuery = Summarize(null, returnedPoints / Math.Max(1, queries), queryLatencies),
            lastBefore = Summarize(null, queryTagIds.Length, lastBeforeLatencies),
            storage = new { usage.RawBytes, usage.AggregateBytes, usage.JournalBytes, usage.OtherBytes, usage.RawFiles, usage.AggregateFiles },
            storagePerRow = new
            {
                rawBytesPerRow = raw.Count > 0 ? Math.Round((double)usage.RawBytes / raw.Count, 2) : 0,
                aggregateBytesPerRow = aggregates.Count > 0 ? Math.Round((double)usage.AggregateBytes / aggregates.Count, 2) : 0
            }
        };
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        Console.WriteLine(json);
        if (!string.IsNullOrWhiteSpace(report))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
            await File.WriteAllTextAsync(report, json);
        }
        if (!string.IsNullOrWhiteSpace(evidenceDir))
        {
            if (backendName != "postgresql")
            {
                Console.Error.WriteLine("[history-bench] --evidence-dir 仅对 --backend postgresql 写入 capacity-calibration 证据；SQLite 基准只作参考。");
            }
            else
            {
                var bytesPerRaw = raw.Count > 0 ? (double)usage.RawBytes / raw.Count : 0;
                var bytesPerAgg = aggregates.Count > 0 ? (double)usage.AggregateBytes / aggregates.Count : 0;
                var ok = bytesPerRaw > 0 && bytesPerAgg > 0 && rowsPerSecond > 0 && p95QueryMs > 0;
                var evidence = new PostgresAdmissionEvidence(
                    PostgresProductionReadiness.EvidenceSchemaVersion,
                    PostgresProductionReadiness.GateCapacity,
                    PostgresProductionReadiness.ProviderId,
                    backend is PostgresHistoryBackend pg ? pg.ServerMajor ?? 0 : 0,
                    serverVersion,
                    ok,
                    startedAt,
                    DateTimeOffset.UtcNow,
                    new Dictionary<string, double>
                    {
                        ["rowsWritten"] = raw.Count,
                        ["aggregateRowsWritten"] = aggregates.Count,
                        ["tags"] = tags,
                        ["batchSize"] = batch,
                        ["bytesPerRawRow"] = Math.Round(bytesPerRaw, 3),
                        ["bytesPerAgg5MinRow"] = Math.Round(bytesPerAgg, 3),
                        ["rowsPerSecond"] = Math.Round(rowsPerSecond, 2),
                        ["p95QueryMs"] = p95QueryMs,
                        ["p95LastBeforeMs"] = Percentile(lastBeforeLatencies, 0.95),
                        ["rawWriteP95Ms"] = Percentile(writeLatencies, 0.95),
                        ["queryReturnedPoints"] = returnedPoints / Math.Max(1, queries)
                    },
                    new Dictionary<string, string>
                    {
                        ["backend"] = "postgresql",
                        ["machine"] = Environment.MachineName,
                        ["os"] = RuntimeInformation.OSDescription,
                        ["runtime"] = RuntimeInformation.FrameworkDescription,
                        ["serverVersion"] = serverVersion,
                        ["commit"] = commit
                    });
                var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, evidence);
                Console.Error.WriteLine($"[history-bench] capacity-calibration 证据已写入 {path}（ok={ok}）");
            }
        }
        if (cleanupRoot is not null && sqliteRoot is null) BackendFactory.TryDeleteDirectory(cleanupRoot);
        return 0;
    }

    private static double Percentile(List<double> latencies, double p)
    {
        if (latencies.Count == 0) return 0;
        var sorted = latencies.OrderBy(x => x).ToArray();
        return Math.Round(sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)], 3);
    }

    private static object Summarize(double? elapsedSeconds, long rowCount, List<double> latencies)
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
}
