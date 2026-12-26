using System.Text.Json;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 readiness：按 engine 同一套准入规则评估证据目录，输出每个门禁的状态与阻塞原因。
/// 设置 SCADA_HISTORY_BENCH_POSTGRES 时自动探测服务器主版本并绑定证据；退出码 0=已满足生产可选准入，3=仍为实验后端。
/// </summary>
internal static class ReadinessCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        var evidenceRoot = args.Get("evidence-dir", Path.Combine("data", "backups", PostgresProductionReadiness.EvidenceFolderName));
        int? serverMajor = null;
        string? serverVersion = null;
        var explicitMajor = args.GetInt("server-major", 0);
        if (explicitMajor > 0)
        {
            serverMajor = explicitMajor;
            serverVersion = args.Get("server-version");
        }
        else
        {
            var connection = BackendFactory.PostgresConnection;
            if (!string.IsNullOrWhiteSpace(connection))
            {
                try
                {
                    var (major, version) = await BackendFactory.DetectPostgresAsync(connection);
                    serverMajor = major;
                    serverVersion = version;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[history-bench] 探测 PostgreSQL 服务器版本失败：{ex.Message}");
                }
            }
        }
        var view = PostgresProductionReadiness.Evaluate(evidenceRoot, serverMajor, serverVersion, DateTimeOffset.UtcNow);
        var json = JsonSerializer.Serialize(view, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        Console.WriteLine(json);
        var report = args.Get("report");
        if (!string.IsNullOrWhiteSpace(report))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
            await File.WriteAllTextAsync(report, json);
        }
        return view.ProductionOptional ? 0 : 3;
    }
}
