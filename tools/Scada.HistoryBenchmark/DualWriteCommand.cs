using System.Text.Json;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 dual-write：同一份确定性数据集分别写入 SQLite 与 PostgreSQL，逐接口比较结果并输出差异；
/// 可写 dual-write-parity 准入证据。PostgreSQL 目标表会被清空（仅用于专用基准库）。
/// </summary>
internal static class DualWriteCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        var connection = BackendFactory.PostgresConnection;
        if (string.IsNullOrWhiteSpace(connection))
        {
            Console.Error.WriteLine("dual-write 需要设置 SCADA_HISTORY_BENCH_POSTGRES 目标连接串（使用专用可清空的基准库）。");
            return 2;
        }
        var startedAt = DateTimeOffset.UtcNow;
        var tags = Math.Max(1, args.GetInt("tags", 5));
        var samplesPerTag = Math.Max(1, args.GetInt("samples-per-tag", 40));
        var batch = Math.Max(1, args.GetInt("batch", 500));
        var baseTs = args.GetLong("base-ts", 1_793_490_600_000L);
        var reportPath = args.Get("report");
        var evidenceDir = args.Get("evidence-dir");
        var commit = args.Get("commit", "working-tree");

        var root = Path.Combine(Path.GetTempPath(), "scada-history-dual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sqliteOptions = BackendFactory.SqliteOptions(root);
            var sqlite = new HistoryStore(new HistoryDbFactory(sqliteOptions), sqliteOptions);
            var pg = BackendFactory.CreatePostgres(connection);
            await BackendFactory.TruncatePostgresAsync(connection);
            var (serverMajor, serverVersion) = await BackendFactory.DetectPostgresAsync(connection);
            var dataset = HistoryDualWriteComparer.CreateDataset(baseTs, tags, samplesPerTag);
            Console.WriteLine($"[history-bench] mode=dual-write tags={tags} samplesPerTag={samplesPerTag} rawRows={dataset.RawRows} aggregateRows={dataset.AggregateRows}");
            await HistoryDualWriteComparer.SeedAsync(sqlite, dataset, batch);
            await HistoryDualWriteComparer.SeedAsync(pg, dataset, batch);
            var report = await HistoryDualWriteComparer.CompareAsync(sqlite, pg, dataset);
            var sqliteVersion = BackendFactory.SqliteVersion;
            var output = new
            {
                generatedAt = report.GeneratedAt,
                commit,
                backend = "sqlite+postgresql",
                sqliteVersion,
                postgresVersion = serverVersion,
                machine = new { name = Environment.MachineName, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription },
                dataset = new
                {
                    tags,
                    samplesPerTag,
                    baseTs,
                    rawRows = dataset.RawRows,
                    aggregateRows = dataset.AggregateRows,
                    idempotentBatchId = dataset.IdempotentBatchId,
                    fromTs = dataset.FromTs,
                    toTs = dataset.ToTs
                },
                ok = report.Ok,
                mismatchCount = report.MismatchCount,
                rowsCompared = report.RowsCompared,
                checks = report.Checks.Select(c => new
                {
                    c.Name,
                    c.Ok,
                    c.Detail,
                    c.ExpectedCount,
                    c.ActualCount,
                    c.ExpectedDigest,
                    c.ActualDigest
                })
            };
            var json = JsonSerializer.Serialize(output, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            Console.WriteLine(json);
            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                await File.WriteAllTextAsync(reportPath, json);
            }
            if (!string.IsNullOrWhiteSpace(evidenceDir))
            {
                var evidence = new PostgresAdmissionEvidence(
                    PostgresProductionReadiness.EvidenceSchemaVersion,
                    PostgresProductionReadiness.GateDualWrite,
                    PostgresProductionReadiness.ProviderId,
                    serverMajor,
                    serverVersion,
                    report.Ok,
                    startedAt,
                    DateTimeOffset.UtcNow,
                    new Dictionary<string, double>
                    {
                        ["datasetsCompared"] = 1,
                        ["checks"] = report.Checks.Count,
                        ["mismatchCount"] = report.MismatchCount,
                        ["rowsCompared"] = report.RowsCompared,
                        ["tags"] = tags,
                        ["samplesPerTag"] = samplesPerTag,
                        ["rawRowsPerBackend"] = dataset.RawRows,
                        ["aggregateRowsPerBackend"] = dataset.AggregateRows
                    },
                    new Dictionary<string, string>
                    {
                        ["backend"] = "sqlite+postgresql",
                        ["sqliteVersion"] = sqliteVersion,
                        ["postgresVersion"] = serverVersion,
                        ["serverVersion"] = serverVersion,
                        ["machine"] = Environment.MachineName,
                        ["commit"] = commit
                    },
                    report.Checks.Where(c => !c.Ok).Select(c => $"{c.Name}: {c.Detail}").ToList());
                var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, evidence);
                Console.Error.WriteLine($"[history-bench] dual-write-parity 证据已写入 {path}（ok={report.Ok}, mismatch={report.MismatchCount}）");
            }
            return report.Ok ? 0 : 1;
        }
        finally
        {
            BackendFactory.TryDeleteDirectory(root);
        }
    }
}
