using System.Globalization;
using System.Text.Json;
using Scada.Core.Options;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史后端"生产可选"准入证据信封（落盘于 {BackupRoot}/postgresql-readiness/{gate}.json）。
/// 一条证据只绑定一个 PostgreSQL 主版本；升级数据库主版本后必须重新采集，旧证据自动变为 server-mismatch。
/// </summary>
public sealed record PostgresAdmissionEvidence(
    int SchemaVersion,
    string Gate,
    string ProviderId,
    int ServerMajor,
    string ServerVersion,
    bool Ok,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyDictionary<string, double> Metrics,
    IReadOnlyDictionary<string, string> Facts,
    IReadOnlyList<string>? Problems = null);

/// <summary>准入检查项：Status 为 pass / missing / invalid / failed / expired / server-mismatch / unknown-server。</summary>
public sealed record PostgresAdmissionGateView(
    string Key,
    string Title,
    string Status,
    string Requirement,
    string Detail,
    string EvidenceFile,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? ExpiresAt);

public sealed record PostgresProductionReadinessView(
    bool ProductionOptional,
    string SupportLevel,
    string Summary,
    string EvidenceRoot,
    int? ServerMajor,
    string? ServerVersion,
    DateTimeOffset EvaluatedAt,
    IReadOnlyList<PostgresAdmissionGateView> Gates,
    IReadOnlyList<string> BlockingReasons);

/// <summary>准入项静态定义（Key/证据文件名/标题/门槛/最长有效期），供文档、CLI 与状态接口共用。</summary>
public sealed record PostgresAdmissionGateDefinition(string Key, string FileName, string Title, string Requirement, int MaxAgeDays);

/// <summary>
/// PostgreSQL 历史后端从"实验能力"进入"生产可选（production-optional）"的证据门禁。
/// 规则全部是纯函数：读取证据目录 + 目标服务器主版本 + 当前时钟，返回每个门禁的状态。
/// 只有 6 项门禁全部通过（证据有效、未过期、主版本一致），后端状态才返回 Experimental=false / SupportLevel=production-optional；
/// 任何一项缺失、失败、过期或主版本不一致都会回到 experimental，SQLite 始终是默认后端。
/// 证据不是"自动化已覆盖"的同义词：72h 长稳、真实主从/切换、PITR 恢复必须在现场/固定测试环境真实执行后记录。
/// </summary>
public static class PostgresProductionReadiness
{
    public const int EvidenceSchemaVersion = 1;
    public const string EvidenceFolderName = "postgresql-readiness";
    public const string ProviderId = "postgresql";
    public const string SupportLevelExperimental = "experimental";
    public const string SupportLevelProductionOptional = "production-optional";
    public const double SoakHours = 72d;
    public const double MaxRpoSeconds = 60d;
    public const double MaxFailoverSeconds = 300d;
    public const double MaxPitrRtoSeconds = 3600d;
    public const double MaxReplicationLagBytes = 100d * 1024 * 1024;

    public const string GateSoak = "field-soak-72h";
    public const string GateReplicationFailover = "replication-failover";
    public const string GatePitr = "pitr-restore";
    public const string GateMigration = "sqlite-migration";
    public const string GateDualWrite = "dual-write-parity";
    public const string GateCapacity = "capacity-calibration";

    public static readonly JsonSerializerOptions EvidenceJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static readonly IReadOnlyList<PostgresAdmissionGateDefinition> Definitions =
    [
        new(GateSoak, "soak-72h.json", "72 小时现场/固定机长稳",
            "真实墙钟 ≥72h 的连续写入+聚合+校验；errorCount=0、missingOrDuplicate=0、queryFailures=0、samplesVerified≥samplesWritten", 180),
        new(GateReplicationFailover, "replication-failover.json", "主从复制与故障切换演练",
            "至少 1 主 1 备；提升后新主可写、旧主重新加入为备、无双主；dataLossRows=0、duplicateRows=0、RPO≤60s、切换≤300s", 180),
        new(GatePitr, "pitr-restore.json", "PITR 恢复到指定时间点",
            "WAL 归档 + 基础备份恢复到目标时间点并完成校验；recoveryTargetReached=true、hashMismatch=0、RPO≤60s、RTO≤3600s", 180),
        new(GateMigration, "sqlite-migration.json", "SQLite → PostgreSQL 迁移演练",
            "HistoryMigrate migrate 完成且 verify 通过：status=Completed、verified=true、sourceRows=targetRows、mismatchCount=0", 180),
        new(GateDualWrite, "dual-write-parity.json", "SQLite 与 PostgreSQL 双写结果对比",
            "同一输入分别写入 SQLite 与 PostgreSQL，逐接口对比原始/聚合/流式/最后值；mismatchCount=0、checks>0、rowsCompared>0", 180),
        new(GateCapacity, "capacity-calibration.json", "固定机容量标定",
            "在目标机型与 PostgreSQL 实例上实测写入/查询/存储并按结果校准容量推荐表；bytesPerRawRow>0、rowsPerSecond>0、p95QueryMs>0", 365),
    ];

    public static string ResolveEvidenceRoot(ScadaSettings settings)
    {
        var backupRoot = string.IsNullOrWhiteSpace(settings.BackupRoot) ? "data/backups" : settings.BackupRoot;
        return Path.Combine(backupRoot, EvidenceFolderName);
    }

    public static string? EvidenceFileName(string gate) =>
        Definitions.FirstOrDefault(d => string.Equals(d.Key, gate, StringComparison.Ordinal))?.FileName;

    /// <summary>把证据 JSON 原子写入证据目录（临时文件 + 替换），返回最终文件路径。</summary>
    public static async Task<string> WriteEvidenceAsync(string evidenceRoot, PostgresAdmissionEvidence evidence, CancellationToken ct = default)
    {
        var fileName = EvidenceFileName(evidence.Gate)
            ?? throw new ArgumentException($"未知的 PostgreSQL 准入门禁：{evidence.Gate}", nameof(evidence));
        var root = Path.GetFullPath(evidenceRoot);
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, fileName);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(evidence, EvidenceJsonOptions), ct);
        File.Move(temp, path, overwrite: true);
        return path;
    }

    public static PostgresProductionReadinessView Evaluate(string evidenceRoot, int? serverMajor, string? serverVersion, DateTimeOffset now)
    {
        var root = string.IsNullOrWhiteSpace(evidenceRoot) ? "data/backups/" + EvidenceFolderName : Path.GetFullPath(evidenceRoot);
        var gates = new List<PostgresAdmissionGateView>(Definitions.Count);
        foreach (var definition in Definitions)
            gates.Add(EvaluateGate(root, definition, serverMajor, serverVersion, now));
        var passed = gates.Count(g => g.Status == "pass");
        var productionOptional = passed == gates.Count;
        var blocking = gates.Where(g => g.Status != "pass")
            .Select(g => $"{g.Key}: {g.Status} — {g.Detail}").ToList();
        var summary = $"生产可选准入 {passed}/{gates.Count}（" +
                      string.Join(", ", gates.Select(g => $"{g.Key}={g.Status}")) + "）";
        return new PostgresProductionReadinessView(
            productionOptional,
            productionOptional ? SupportLevelProductionOptional : SupportLevelExperimental,
            summary,
            root,
            serverMajor,
            serverVersion,
            now,
            gates,
            blocking);
    }

    private static PostgresAdmissionGateView EvaluateGate(string root, PostgresAdmissionGateDefinition definition,
        int? serverMajor, string? serverVersion, DateTimeOffset now)
    {
        var path = Path.Combine(root, definition.FileName);
        PostgresAdmissionGateView View(string status, string detail, DateTimeOffset? observedAt = null, DateTimeOffset? expiresAt = null) =>
            new(definition.Key, definition.Title, status, definition.Requirement, detail, definition.FileName, observedAt, expiresAt);

        if (!File.Exists(path))
            return View("missing", $"缺少证据文件 {definition.FileName}；须在真实环境执行对应演练并写入证据目录 {root}");

        PostgresAdmissionEvidence? evidence;
        try
        {
            evidence = JsonSerializer.Deserialize<PostgresAdmissionEvidence>(File.ReadAllText(path), EvidenceJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return View("invalid", $"证据文件无法解析：{ex.Message}");
        }
        if (evidence is null) return View("invalid", "证据文件为空或不是 JSON 对象");
        if (evidence.Metrics is null || evidence.Facts is null)
            return View("invalid", "证据缺少 metrics 或 facts 字典");

        var expiresAt = evidence.FinishedAt == default ? (DateTimeOffset?)null : evidence.FinishedAt.AddDays(definition.MaxAgeDays);
        if (evidence.SchemaVersion != EvidenceSchemaVersion)
            return View("invalid", $"证据 schemaVersion={evidence.SchemaVersion}，期望 {EvidenceSchemaVersion}", evidence.FinishedAt, expiresAt);
        if (!string.Equals(evidence.Gate, definition.Key, StringComparison.Ordinal))
            return View("invalid", $"证据 gate={evidence.Gate} 与文件 {definition.FileName} 期望的 {definition.Key} 不一致", evidence.FinishedAt, expiresAt);
        if (!string.Equals(evidence.ProviderId, ProviderId, StringComparison.Ordinal))
            return View("invalid", $"证据 providerId={evidence.ProviderId}，期望 {ProviderId}", evidence.FinishedAt, expiresAt);
        if (evidence.ServerMajor <= 0 || string.IsNullOrWhiteSpace(evidence.ServerVersion))
            return View("invalid", "证据缺少 serverMajor/serverVersion，无法绑定 PostgreSQL 主版本", evidence.FinishedAt, expiresAt);
        if (evidence.StartedAt == default || evidence.FinishedAt == default)
            return View("invalid", "证据缺少 startedAt/finishedAt", evidence.FinishedAt, expiresAt);
        if (evidence.FinishedAt < evidence.StartedAt)
            return View("invalid", "证据 finishedAt 早于 startedAt", evidence.FinishedAt, expiresAt);
        if (evidence.FinishedAt > now.AddMinutes(5))
            return View("invalid", $"证据 finishedAt={evidence.FinishedAt:O} 晚于当前时间 {now:O}（时钟可疑）", evidence.FinishedAt, expiresAt);
        if (now - evidence.FinishedAt > TimeSpan.FromDays(definition.MaxAgeDays))
            return View("expired", $"证据采集于 {evidence.FinishedAt:O}，已超过 {definition.MaxAgeDays} 天有效期（{expiresAt:O} 过期），须重新演练", evidence.FinishedAt, expiresAt);
        if (serverMajor is null)
            return View("unknown-server", "尚未探测到目标 PostgreSQL 服务器主版本，证据无法与服务器绑定", evidence.FinishedAt, expiresAt);
        if (evidence.ServerMajor != serverMajor)
            return View("server-mismatch", $"证据绑定 PostgreSQL {evidence.ServerMajor}，当前服务器主版本为 {serverMajor}（{serverVersion ?? "unknown"}）；升级主版本后须重新完成全部演练", evidence.FinishedAt, expiresAt);
        if (!evidence.Ok)
        {
            var problems = evidence.Problems is { Count: > 0 } ? "：" + string.Join("；", evidence.Problems) : "";
            return View("failed", $"证据标记 ok=false{problems}", evidence.FinishedAt, expiresAt);
        }

        var (ok, detail) = definition.Key switch
        {
            GateSoak => CheckSoak(evidence),
            GateReplicationFailover => CheckReplicationFailover(evidence),
            GatePitr => CheckPitr(evidence),
            GateMigration => CheckMigration(evidence),
            GateDualWrite => CheckDualWrite(evidence),
            GateCapacity => CheckCapacity(evidence),
            _ => (false, "未知门禁")
        };
        return ok
            ? View("pass", $"证据满足门槛（{evidence.ServerVersion}，{evidence.FinishedAt:O}）", evidence.FinishedAt, expiresAt)
            : View("failed", "证据 ok=true 但未达门槛：" + detail, evidence.FinishedAt, expiresAt);
    }

    private static bool TryMetric(PostgresAdmissionEvidence e, string key, out double value)
    {
        if (e.Metrics.TryGetValue(key, out value) && double.IsFinite(value)) return true;
        value = double.NaN;
        return false;
    }

    private static bool TryFact(PostgresAdmissionEvidence e, string key, out string value)
    {
        if (e.Facts.TryGetValue(key, out var found) && !string.IsNullOrWhiteSpace(found))
        {
            value = found;
            return true;
        }
        value = "";
        return false;
    }

    private static bool FactIs(PostgresAdmissionEvidence e, string key, string expected) =>
        TryFact(e, key, out var value) && string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static (bool Ok, string Detail) CheckSoak(PostgresAdmissionEvidence e)
    {
        if (!FactIs(e, "backend", "postgresql")) return (false, "facts.backend 必须为 postgresql");
        if (!FactIs(e, "completed", "true")) return (false, "facts.completed 必须为 true");
        if (!TryMetric(e, "plannedHours", out var planned) || planned < SoakHours) return (false, $"plannedHours 必须 ≥ {SoakHours}");
        if (!TryMetric(e, "completedHours", out var completed) || completed < SoakHours) return (false, $"completedHours 必须 ≥ {SoakHours}");
        if (e.FinishedAt - e.StartedAt < TimeSpan.FromHours(SoakHours)) return (false, $"wall-clock 时长 {F((e.FinishedAt - e.StartedAt).TotalHours)}h 不足 {SoakHours}h（不允许压缩/加速时间）");
        if (!TryMetric(e, "errorCount", out var errors) || errors != 0) return (false, $"errorCount 必须为 0（实际 {F(errors)}）");
        if (!TryMetric(e, "missingOrDuplicate", out var missing) || missing != 0) return (false, $"missingOrDuplicate 必须为 0（实际 {F(missing)}）");
        if (!TryMetric(e, "queryFailures", out var queryFailures) || queryFailures != 0) return (false, $"queryFailures 必须为 0（实际 {F(queryFailures)}）");
        if (!TryMetric(e, "samplesWritten", out var written) || written <= 0) return (false, "samplesWritten 必须 > 0");
        if (!TryMetric(e, "samplesVerified", out var verified) || verified < written) return (false, $"samplesVerified({F(verified)}) 必须 ≥ samplesWritten({F(written)})");
        if (!TryMetric(e, "cycles", out var cycles) || cycles <= 0) return (false, "cycles 必须 > 0");
        if (!TryMetric(e, "p95WriteMs", out var p95) || p95 <= 0) return (false, "p95WriteMs 必须 > 0");
        return (true, "");
    }

    private static (bool Ok, string Detail) CheckReplicationFailover(PostgresAdmissionEvidence e)
    {
        if (!FactIs(e, "promotedNodeWritable", "true")) return (false, "promotedNodeWritable 必须为 true");
        if (!FactIs(e, "oldPrimaryRejoined", "true")) return (false, "oldPrimaryRejoined 必须为 true（旧主必须重新加入为备，不能继续独立写入）");
        if (!FactIs(e, "splitBrainObserved", "false")) return (false, "splitBrainObserved 必须为 false");
        if (!TryMetric(e, "dataLossRows", out var loss) || loss != 0) return (false, $"dataLossRows 必须为 0（实际 {F(loss)}）");
        if (!TryMetric(e, "duplicateRows", out var duplicates) || duplicates != 0) return (false, $"duplicateRows 必须为 0（实际 {F(duplicates)}）");
        if (!TryMetric(e, "rpoSeconds", out var rpo) || rpo < 0 || rpo > MaxRpoSeconds) return (false, $"rpoSeconds 必须在 0~{MaxRpoSeconds}");
        if (!TryMetric(e, "failoverSeconds", out var failover) || failover < 0 || failover > MaxFailoverSeconds) return (false, $"failoverSeconds 必须在 0~{MaxFailoverSeconds}");
        if (!TryMetric(e, "replicationLagBytesAtEnd", out var lag) || lag < 0 || lag > MaxReplicationLagBytes)
            return (false, $"replicationLagBytesAtEnd 必须在 0~{MaxReplicationLagBytes:0}");
        return (true, "");
    }

    private static (bool Ok, string Detail) CheckPitr(PostgresAdmissionEvidence e)
    {
        if (!FactIs(e, "recoveryTargetReached", "true")) return (false, "recoveryTargetReached 必须为 true");
        if (!FactIs(e, "walArchiveUsed", "true")) return (false, "walArchiveUsed 必须为 true（必须实际使用归档 WAL 恢复，而非仅热备）");
        if (!FactIs(e, "restoreVerified", "true")) return (false, "restoreVerified 必须为 true");
        if (!TryMetric(e, "rpoSeconds", out var rpo) || rpo < 0 || rpo > MaxRpoSeconds) return (false, $"rpoSeconds 必须在 0~{MaxRpoSeconds}");
        if (!TryMetric(e, "rtoSeconds", out var rto) || rto < 0 || rto > MaxPitrRtoSeconds) return (false, $"rtoSeconds 必须在 0~{MaxPitrRtoSeconds}");
        if (!TryMetric(e, "restoredRows", out var rows) || rows <= 0) return (false, "restoredRows 必须 > 0");
        if (!TryMetric(e, "hashMismatch", out var mismatch) || mismatch != 0) return (false, $"hashMismatch 必须为 0（实际 {F(mismatch)}）");
        return (true, "");
    }

    private static (bool Ok, string Detail) CheckMigration(PostgresAdmissionEvidence e)
    {
        if (!FactIs(e, "backend", "postgresql")) return (false, "facts.backend 必须为 postgresql");
        if (!FactIs(e, "status", "Completed")) return (false, "facts.status 必须为 Completed");
        if (!FactIs(e, "verified", "true")) return (false, "facts.verified 必须为 true");
        if (!TryMetric(e, "sourceRows", out var source) || source <= 0) return (false, "sourceRows 必须 > 0");
        if (!TryMetric(e, "targetRows", out var target) || Math.Abs(target - source) > 0.5) return (false, $"targetRows({F(target)}) 必须等于 sourceRows({F(source)})");
        if (!TryMetric(e, "mismatchCount", out var mismatch) || mismatch != 0) return (false, $"mismatchCount 必须为 0（实际 {F(mismatch)}）");
        if (!TryMetric(e, "durationSeconds", out var duration) || duration <= 0) return (false, "durationSeconds 必须 > 0");
        return (true, "");
    }

    private static (bool Ok, string Detail) CheckDualWrite(PostgresAdmissionEvidence e)
    {
        if (!TryMetric(e, "datasetsCompared", out var datasets) || datasets < 1) return (false, "datasetsCompared 必须 ≥ 1");
        if (!TryMetric(e, "checks", out var checks) || checks <= 0) return (false, "checks 必须 > 0");
        if (!TryMetric(e, "mismatchCount", out var mismatch) || mismatch != 0) return (false, $"mismatchCount 必须为 0（实际 {F(mismatch)}）");
        if (!TryMetric(e, "rowsCompared", out var rows) || rows <= 0) return (false, "rowsCompared 必须 > 0");
        if (!TryFact(e, "sqliteVersion", out _)) return (false, "facts.sqliteVersion 不能为空");
        if (!TryFact(e, "postgresVersion", out _)) return (false, "facts.postgresVersion 不能为空");
        return (true, "");
    }

    private static (bool Ok, string Detail) CheckCapacity(PostgresAdmissionEvidence e)
    {
        if (!FactIs(e, "backend", "postgresql")) return (false, "facts.backend 必须为 postgresql");
        if (!TryFact(e, "machine", out _)) return (false, "facts.machine 不能为空");
        if (!TryFact(e, "serverVersion", out _)) return (false, "facts.serverVersion 不能为空");
        if (!TryMetric(e, "bytesPerRawRow", out var rawBytes) || rawBytes <= 0 || rawBytes > 100000) return (false, "bytesPerRawRow 必须在 (0,100000]");
        if (!TryMetric(e, "bytesPerAgg5MinRow", out var aggBytes) || aggBytes <= 0 || aggBytes > 100000) return (false, "bytesPerAgg5MinRow 必须在 (0,100000]");
        if (!TryMetric(e, "rowsPerSecond", out var rps) || rps <= 0) return (false, "rowsPerSecond 必须 > 0");
        if (!TryMetric(e, "p95QueryMs", out var p95) || p95 <= 0) return (false, "p95QueryMs 必须 > 0");
        return (true, "");
    }
}
