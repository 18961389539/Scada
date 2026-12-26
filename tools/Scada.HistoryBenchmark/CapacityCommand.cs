using System.Text.Json;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 capacity：输出生产容量推荐表计算模型的 JSON（内置 小/中/大 三个场景，或用 --tags/--sample-seconds/--raw-retention-months 等自定义）。
/// 结果与 docs/postgresql-history-operations.md 的容量推荐表同源；每行字节数须用 benchmark --evidence-dir 在目标机校准。
/// </summary>
internal static class CapacityCommand
{
    public static int RunAsync(CliArgs args)
    {
        IReadOnlyList<PostgresCapacityEstimate> estimates;
        if (args.Get("tags") is not null)
        {
            var input = new PostgresCapacityInput(
                args.Get("scenario", "自定义场景"),
                Math.Max(1, args.GetInt("tags", 1000)),
                Math.Max(0.001, args.GetDouble("sample-seconds", 5d)),
                Math.Max(0.01, args.GetDouble("raw-retention-months", 12d)),
                Math.Max(0, args.GetDouble("agg5-days", 180d)),
                Math.Max(0, args.GetDouble("agg-hour-days", 365d)),
                Math.Max(1, args.GetDouble("bytes-per-raw-row", 130d)),
                Math.Max(1, args.GetDouble("bytes-per-agg-row", 140d)),
                Math.Max(1, args.GetDouble("bytes-per-agg-row", 140d)),
                Math.Max(0, args.GetDouble("wal-factor", 0.35d)),
                Math.Clamp(args.GetDouble("backup-ratio", 0.25d), 0.01d, 1d),
                Math.Max(0, args.GetInt("backup-copies", 2)),
                Math.Max(0, args.GetInt("standbys", 1)),
                Math.Max(0, args.GetInt("wal-archive-days", 14)),
                Math.Max(1, args.GetDouble("safety", 1.25d)));
            estimates = [PostgresCapacityPlanner.Estimate(input)];
        }
        else
        {
            estimates = PostgresCapacityPlanner.EstimateRecommended();
        }
        var output = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            model = "PostgresCapacityPlanner v1（规划模型，不是硬件承诺；每行字节须用 benchmark --evidence-dir 在目标机校准）",
            estimates
        };
        var json = JsonSerializer.Serialize(output, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        Console.WriteLine(json);
        var report = args.Get("report");
        if (!string.IsNullOrWhiteSpace(report))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
            File.WriteAllText(report, json);
        }
        return 0;
    }
}
