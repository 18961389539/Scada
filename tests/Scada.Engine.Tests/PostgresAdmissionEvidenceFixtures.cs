using Scada.Engine.History;

namespace Scada.Engine.Tests;

/// <summary>测试/集成共用的合法准入证据夹具（每个门禁的全部阈值取通过值，可按需改写字段验证拒绝路径）。</summary>
internal static class PostgresAdmissionEvidenceFixtures
{
    public static PostgresAdmissionEvidence Create(string gate, int serverMajor, string serverVersion, DateTimeOffset finishedAt, bool ok = true)
    {
        var startedAt = gate == PostgresProductionReadiness.GateSoak ? finishedAt.AddHours(-72) : finishedAt.AddMinutes(-10);
        var metrics = new Dictionary<string, double>();
        var facts = new Dictionary<string, string>();
        switch (gate)
        {
            case PostgresProductionReadiness.GateSoak:
                metrics["plannedHours"] = 72; metrics["completedHours"] = 72; metrics["cycles"] = 51840;
                metrics["samplesWritten"] = 2_000_000; metrics["samplesVerified"] = 2_000_000;
                metrics["missingOrDuplicate"] = 0; metrics["errorCount"] = 0; metrics["queryFailures"] = 0; metrics["p95WriteMs"] = 5.5;
                facts["backend"] = "postgresql"; facts["completed"] = "true"; facts["machine"] = "test-machine";
                break;
            case PostgresProductionReadiness.GateReplicationFailover:
                metrics["dataLossRows"] = 0; metrics["duplicateRows"] = 0; metrics["rpoSeconds"] = 2;
                metrics["failoverSeconds"] = 30; metrics["replicationLagBytesAtEnd"] = 0;
                facts["promotedNodeWritable"] = "true"; facts["oldPrimaryRejoined"] = "true"; facts["splitBrainObserved"] = "false";
                break;
            case PostgresProductionReadiness.GatePitr:
                metrics["rpoSeconds"] = 5; metrics["rtoSeconds"] = 600; metrics["restoredRows"] = 1000; metrics["hashMismatch"] = 0;
                facts["recoveryTargetReached"] = "true"; facts["walArchiveUsed"] = "true"; facts["restoreVerified"] = "true";
                break;
            case PostgresProductionReadiness.GateMigration:
                metrics["sourceRows"] = 1000; metrics["targetRows"] = 1000; metrics["mismatchCount"] = 0; metrics["durationSeconds"] = 12.5;
                facts["backend"] = "postgresql"; facts["status"] = "Completed"; facts["verified"] = "true";
                break;
            case PostgresProductionReadiness.GateDualWrite:
                metrics["datasetsCompared"] = 1; metrics["checks"] = 16; metrics["mismatchCount"] = 0; metrics["rowsCompared"] = 5000;
                facts["sqliteVersion"] = "SQLite 10"; facts["postgresVersion"] = "16.9";
                break;
            case PostgresProductionReadiness.GateCapacity:
                metrics["bytesPerRawRow"] = 130; metrics["bytesPerAgg5MinRow"] = 140; metrics["rowsPerSecond"] = 1000; metrics["p95QueryMs"] = 20;
                facts["backend"] = "postgresql"; facts["machine"] = "test-machine"; facts["serverVersion"] = serverVersion;
                break;
            default: throw new ArgumentException("未知门禁 " + gate);
        }
        if (gate != PostgresProductionReadiness.GateSoak && gate != PostgresProductionReadiness.GateDualWrite)
            facts.TryAdd("backend", "postgresql");
        facts.TryAdd("serverVersion", serverVersion);
        return new PostgresAdmissionEvidence(
            PostgresProductionReadiness.EvidenceSchemaVersion, gate, PostgresProductionReadiness.ProviderId,
            serverMajor, serverVersion, ok, startedAt, finishedAt, metrics, facts,
            ok ? null : ["simulated drill failure"]);
    }

    public static async Task WriteAllAsync(string evidenceRoot, int serverMajor, string serverVersion, DateTimeOffset now, bool ok = true)
    {
        foreach (var definition in PostgresProductionReadiness.Definitions)
            await PostgresProductionReadiness.WriteEvidenceAsync(evidenceRoot,
                Create(definition.Key, serverMajor, serverVersion, now, ok));
    }
}
