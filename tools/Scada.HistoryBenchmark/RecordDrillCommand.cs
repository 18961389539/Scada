using System.Globalization;
using System.Text.Json;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 record-drill：把现场/固定测试环境按运维手册真实执行的主从切换或 PITR 演练结果，记录成结构化准入证据。
/// 该命令不执行切换/PITR 本身（由 DBA 按 docs/postgresql-history-operations.md 用 PostgreSQL 原生工具执行），
/// 只负责把操作者实测的指标与事实写入证据信封，并由 readiness 门禁按统一阈值复核。
/// 示例：record-drill --gate replication-failover --evidence-dir data/backups/postgresql-readiness --ok true
///       --metric dataLossRows=0 --metric duplicateRows=0 --metric rpoSeconds=2 --metric failoverSeconds=18
///       --metric replicationLagBytesAtEnd=0 --fact promotedNodeWritable=true --fact oldPrimaryRejoined=true --fact splitBrainObserved=false
/// </summary>
internal static class RecordDrillCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        var gate = args.Get("gate");
        if (gate is not (PostgresProductionReadiness.GateReplicationFailover or PostgresProductionReadiness.GatePitr))
        {
            Console.Error.WriteLine($"--gate 只支持 {PostgresProductionReadiness.GateReplicationFailover} 或 {PostgresProductionReadiness.GatePitr}");
            return 2;
        }
        var evidenceDir = args.Get("evidence-dir");
        if (string.IsNullOrWhiteSpace(evidenceDir))
        {
            Console.Error.WriteLine("record-drill 需要 --evidence-dir <证据目录>");
            return 2;
        }
        if (!args.Has("ok"))
        {
            Console.Error.WriteLine("record-drill 需要显式 --ok true|false（真实演练是否通过）");
            return 2;
        }
        var ok = args.GetBool("ok", false);
        var metrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in args.GetAll("metric"))
        {
            var parts = item.Split('=', 2);
            if (parts.Length != 2 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            {
                Console.Error.WriteLine($"--metric 须为 key=number：{item}");
                return 2;
            }
            metrics[parts[0].Trim()] = value;
        }
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in args.GetAll("fact"))
        {
            var parts = item.Split('=', 2);
            if (parts.Length != 2) { Console.Error.WriteLine($"--fact 须为 key=value：{item}"); return 2; }
            facts[parts[0].Trim()] = parts[1].Trim();
        }

        var finishedAt = ParseTime(args.Get("finished-at")) ?? DateTimeOffset.UtcNow;
        var startedAt = ParseTime(args.Get("started-at")) ?? finishedAt;
        var connection = BackendFactory.PostgresConnection;
        int serverMajor;
        string serverVersion;
        if (!string.IsNullOrWhiteSpace(connection))
        {
            (serverMajor, serverVersion) = await BackendFactory.DetectPostgresAsync(connection);
        }
        else
        {
            serverMajor = args.GetInt("server-major", 0);
            serverVersion = args.Get("server-version", "");
        }
        if (serverMajor <= 0 || string.IsNullOrWhiteSpace(serverVersion))
        {
            Console.Error.WriteLine("record-drill 需要可连接的 SCADA_HISTORY_BENCH_POSTGRES（推荐，指向演练后的新主/恢复库）或 --server-major/--server-version。");
            return 2;
        }
        var problems = new List<string>();
        if (!ok) problems.Add(args.Get("problem", "drill-failed"));
        if (args.Get("note") is { Length: > 0 } note) facts["note"] = note;
        if (!facts.ContainsKey("machine")) facts["machine"] = Environment.MachineName;
        facts["recordedBy"] = args.Get("recorded-by", Environment.UserName);
        var evidence = new PostgresAdmissionEvidence(
            PostgresProductionReadiness.EvidenceSchemaVersion,
            gate,
            PostgresProductionReadiness.ProviderId,
            serverMajor,
            serverVersion,
            ok,
            startedAt,
            finishedAt,
            metrics,
            facts,
            problems);
        var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, evidence);
        Console.WriteLine(JsonSerializer.Serialize(new { path, evidence }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return 0;
    }

    private static DateTimeOffset? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
}
